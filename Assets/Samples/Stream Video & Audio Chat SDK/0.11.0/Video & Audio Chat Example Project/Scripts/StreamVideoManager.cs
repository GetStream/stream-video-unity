using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using StreamVideo.Core;
using StreamVideo.Core.Configs;
using StreamVideo.Core.DeviceManagers;
using StreamVideo.Core.Exceptions;
using StreamVideo.Core.Models;
using StreamVideo.Core.StatefulModels;
using StreamVideo.Core.StatefulModels.Tracks;
using StreamVideo.Libs;
using StreamVideo.Libs.Auth;
using StreamVideo.Libs.Utils;
using UnityEngine;
#if STREAM_DEBUG_ENABLED
using System.Linq;
#endif

[assembly: InternalsVisibleTo("StreamVideo.Tests.Editor")]

namespace StreamVideo.ExampleProject
{
    public class StreamVideoManager : MonoBehaviour
    {
        public event Action<IStreamCall> CallStarted;
        public event Action CallEnded;
        public event Action<IStreamVideoClient, IStreamVideoClient> ClientChanged;

        public IStreamVideoClient Client { get; private set; }
        public IStreamCall ActiveCall => _activeCall;

        public void Init()
        {
            if (Client != null)
            {
                return;
            }

            Client = CreateConfiguredClient();
        }

        internal void SetSenderVideoSettings(VideoResolution resolution, int fps)
        {
            _senderVideoResolution = resolution;
            _senderVideoFps = fps;
            _hasSenderVideoSettings = true;
        }

        internal Func<StreamClientConfig, IStreamVideoClient> ClientFactory { get; set; }
        internal Func<Task<AuthCredentials>> CredentialsResolver { get; set; }

        /// <summary>
        /// Check if we can use this call ID to create a new call or is it already taken
        /// </summary>
        public async Task<bool> IsCallIdAvailableToTake(string callId)
        {
            if (Client == null)
            {
                throw new InvalidOperationException($"{nameof(StreamVideoManager)} has not been initialized.");
            }

            if (_initialConnectTask != null)
            {
                await _initialConnectTask;
            }

            if (_isDestroyed || Client == null)
            {
                throw new OperationCanceledException($"{nameof(StreamVideoManager)} was destroyed.");
            }

            if (_needsReconnect && !Client.IsConnected)
            {
                await ConnectClientAsync(Client);
            }

            try
            {
                var call = await Client.GetCallAsync(CallType, callId);
                return call == null;
            }
            catch (StreamApiException streamApiException)
            {
                return streamApiException.StatusCode == StreamApiException.NotFoundHttpStatusCode &&
                       streamApiException.Code == StreamApiException.NotFoundStreamCode;
            }
        }

        /// <summary>
        /// Join the Call with a given ID. We can either create it or try to join only.
        /// </summary>
        /// <param name="callId">Call ID</param>
        /// <param name="create">Do we create this call before trying to join</param>
        public async Task JoinAsync(string callId, bool create = true)
        {
            if (string.IsNullOrEmpty(callId))
            {
                throw new Exception($"Call ID is required");
            }

            if (Client == null)
            {
                throw new InvalidOperationException($"{nameof(StreamVideoManager)} has not been initialized.");
            }

            await EnsureClientReadyForJoinAsync();

            Debug.Log($"Join call, create: {create}, callId: {callId}");
            await Client.JoinCallAsync(CallType, callId, new JoinCallOptions { Create = create });

            if (_autoEnableMicrophone)
            {
                Client.AudioDeviceManager.SetEnabled(true);
            }

            if (_autoEnableCamera)
            {
                Client.VideoDeviceManager.SetEnabled(true);
            }

            if (_playOnCallStart)
            {
                ToggleMusic();
            }
        }

        public void EndActiveCall()
        {
            if (_activeCall == null)
            {
                throw new InvalidOperationException("Tried to end the call but there is not active call.");
            }

            _activeCall.EndAsync().LogIfFailed();
            ToggleMusic(forceStop: true);
        }

        public void LeaveActiveCall()
        {
            if (_activeCall == null)
            {
                throw new InvalidOperationException("Tried to end the call but there is not active call.");
            }

            _activeCall.LeaveAsync().LogIfFailed();
            ToggleMusic(forceStop: true);
        }

        public void ToggleMusic(bool loop = true, bool forceStop = false)
        {
            if (_musicClip == null)
            {
                throw new ArgumentNullException($"{nameof(_musicClip)} is not assigned.");
            }

            var audioSource = gameObject.GetComponent<AudioSource>();
            if (audioSource == null)
            {
                audioSource = gameObject.AddComponent<AudioSource>();
            }

            if (audioSource.isPlaying || forceStop)
            {
                audioSource.Stop();
                return;
            }

            audioSource.clip = _musicClip;
            audioSource.loop = loop;
            audioSource.Play();
        }

        /// <summary>
        /// Read <see cref="StreamAudioConfig.EnableDtx"/>. Applied when the client is created or recreated before joining a call.
        /// </summary>
        /// <param name="value"></param>
        public void SetAudioDtx(bool value) => _enableAudioDtx = value;

        /// <summary>
        /// Read <see cref="StreamAudioConfig.EnableRed"/>. Applied when the client is created or recreated before joining a call.
        /// </summary>
        public void SetAudioREDundancyEncoding(bool value) => _enableAudioRed = value;

        public void MuteLocally(IStreamVideoCallParticipant participant)
        {
            _isUserMutedLocally[participant.UserId] = true;

            if (participant.AudioTrack != null && participant.AudioTrack is StreamAudioTrack streamAudioTrack)
            {
                streamAudioTrack.MuteLocally();
            }
        }

        public void UnmuteLocally(IStreamVideoCallParticipant participant)
        {
            if (!_isUserMutedLocally.ContainsKey(participant.UserId))
            {
                return;
            }

            _isUserMutedLocally.Remove(participant.UserId);

            if (participant.AudioTrack != null && participant.AudioTrack is StreamAudioTrack streamAudioTrack)
            {
                streamAudioTrack.UnmuteLocally();
            }
        }

        public bool IsParticipantMutedLocally(IStreamVideoCallParticipant participant)
            => _isUserMutedLocally.ContainsKey(participant.UserId) && _isUserMutedLocally[participant.UserId];

        protected async void Start()
        {
            _initialConnectTask = ConnectInitialClientAsync();
            await _initialConnectTask;
        }

        protected async void OnDestroy()
        {
            _isDestroyed = true;

            var client = Client;
            if (client == null)
            {
                return;
            }

            Client = null;
            client.CallJoined -= OnCallStarted;
            client.CallLeft -= OnCallLeft;

            try
            {
                await client.DisconnectAsync();
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }

            client.Dispose();
        }

#pragma warning disable CS0414 //Disable warning that _info is unused. It's purpose is to display info box in the Unity Inspector only

        [SerializeField]
        [TextArea]
        private string _info
            = "Get your credentials from https://dashboard.getstream.io/. If you leave the credentials empty then Stream's Demo credentials will be used automatically.";

#pragma warning restore CS0414

        [Header("Authorization Credentials")]
        [SerializeField]
        private string _apiKey = "";

        [SerializeField]
        private string _userId = "";

        [SerializeField]
        private string _userToken = "";

        [Header("Demo Credentials")]
        [SerializeField]
        private StreamEnvironment _environment = StreamEnvironment.Demo;

        [Header("Background Music in a call")]
        [SerializeField]
        private AudioClip _musicClip = null;

        [SerializeField]
        private bool _playOnCallStart = false;

        [Header("Auto-enable devices on joining a call")]
        [SerializeField]
        private bool _autoEnableCamera = false;

        [SerializeField]
        private bool _autoEnableMicrophone = false;

        [SerializeField]
        private bool _autoEnableBackgroundFilter = true;

        private IStreamCall _activeCall;
        private bool _enableAudioRed;
        private bool _enableAudioDtx;
        private bool _appliedEnableAudioRed;
        private bool _appliedEnableAudioDtx;
        private bool _hasSenderVideoSettings;
        private VideoResolution _senderVideoResolution;
        private int _senderVideoFps = 30;
        private AuthCredentials _resolvedCredentials;
        private bool _hasResolvedCredentials;
        private bool _needsReconnect;
        private bool _isRecreatingClient;
        private bool _isDestroyed;
        private Task _initialConnectTask;

        private bool NeedsClientRecreationForAudioConfig
            => _appliedEnableAudioRed != _enableAudioRed || _appliedEnableAudioDtx != _enableAudioDtx;

        private StreamCallType CallType => _environment == StreamEnvironment.Pronto
            ? StreamCallType.Custom("default-no-recording")
            : StreamCallType.Default;

        // We mute by user ID because Session ID will change every time the user reconnects
        private readonly Dictionary<string, bool> _isUserMutedLocally = new Dictionary<string, bool>();

        private IStreamVideoClient CreateConfiguredClient()
        {
            var config = BuildClientConfig();
            var factory = ClientFactory ?? StreamVideoClient.CreateDefaultClient;
            var client = factory(config);
            _appliedEnableAudioRed = config.Audio.EnableRed;
            _appliedEnableAudioDtx = config.Audio.EnableDtx;
            client.CallJoined += OnCallStarted;
            client.CallLeft += OnCallLeft;
            return client;
        }

        private StreamClientConfig BuildClientConfig()
        {
            var config = new StreamClientConfig
            {
                LogLevel = StreamLogLevel.Debug,
            };
            config.Audio.EnableRed = _enableAudioRed;
            config.Audio.EnableDtx = _enableAudioDtx;
            return config;
        }

        private async Task ConnectInitialClientAsync()
        {
            if (_isDestroyed || Client == null)
            {
                return;
            }

            try
            {
                await ConnectClientAsync(Client);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }
        }

        private async Task EnsureClientReadyForJoinAsync()
        {
            if (_initialConnectTask != null)
            {
                await _initialConnectTask;
            }

            if (_isDestroyed || Client == null)
            {
                throw new OperationCanceledException($"{nameof(StreamVideoManager)} was destroyed.");
            }

            if (NeedsClientRecreationForAudioConfig)
            {
                var hasActiveCall = _activeCall != null || Client.ActiveCall != null;
                if (hasActiveCall)
                {
                    Debug.LogWarning("Cannot recreate client for updated audio config while a call is active.");
                }
                else
                {
                    await RecreateClientAsync();
                    return;
                }
            }

            if (_needsReconnect && !Client.IsConnected)
            {
                await ConnectClientAsync(Client);
            }
        }

        private async Task RecreateClientAsync()
        {
            if (_isRecreatingClient)
            {
                throw new InvalidOperationException("Client recreation is already in progress.");
            }

            _isRecreatingClient = true;
            try
            {
                var previousClient = Client;
                var wasConnected = previousClient.IsConnected;

                var selectedCamera = previousClient.VideoDeviceManager.SelectedDevice;
                var isCameraEnabled = previousClient.VideoDeviceManager.IsEnabled;
                var selectedMicrophone = previousClient.AudioDeviceManager.SelectedDevice;
                var isMicrophoneEnabled = previousClient.AudioDeviceManager.IsEnabled;
                var selectedOutputRoute = previousClient.AudioDeviceManager.SelectedOutputRoute;

                previousClient.CallJoined -= OnCallStarted;
                previousClient.CallLeft -= OnCallLeft;

                try
                {
                    if (wasConnected)
                    {
                        await previousClient.DisconnectAsync();
                    }
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                }

                previousClient.Dispose();

                if (_isDestroyed)
                {
                    Client = null;
                    throw new OperationCanceledException($"{nameof(StreamVideoManager)} was destroyed.");
                }

                var newClient = CreateConfiguredClient();
                RestoreDeviceState(
                    newClient,
                    selectedCamera,
                    isCameraEnabled,
                    selectedMicrophone,
                    isMicrophoneEnabled,
                    selectedOutputRoute);

                Client = newClient;
                var shouldReconnect = wasConnected || _hasResolvedCredentials || _needsReconnect;
                _needsReconnect = shouldReconnect;

                ClientChanged?.Invoke(previousClient, newClient);

                if (shouldReconnect)
                {
                    await ConnectClientAsync(newClient);
                }

                if (_isDestroyed || !ReferenceEquals(Client, newClient))
                {
                    throw new OperationCanceledException($"{nameof(StreamVideoManager)} was destroyed.");
                }
            }
            finally
            {
                _isRecreatingClient = false;
            }
        }

        private void RestoreDeviceState(
            IStreamVideoClient newClient,
            CameraDeviceInfo selectedCamera,
            bool isCameraEnabled,
            MicrophoneDeviceInfo selectedMicrophone,
            bool isMicrophoneEnabled,
            AudioOutputRoute selectedOutputRoute)
        {
            if (!selectedCamera.Equals(default))
            {
                var camera = ResolveDeviceForClient(newClient.VideoDeviceManager.EnumerateDevices(), selectedCamera);
                if (_hasSenderVideoSettings)
                {
                    newClient.VideoDeviceManager.SelectDevice(
                        camera,
                        _senderVideoResolution,
                        enable: isCameraEnabled,
                        requestedFPS: _senderVideoFps);
                }
                else
                {
                    newClient.VideoDeviceManager.SelectDevice(camera, enable: isCameraEnabled);
                }
            }
            else if (isCameraEnabled)
            {
                newClient.VideoDeviceManager.SetEnabled(true);
            }

            if (!selectedMicrophone.Equals(default))
            {
                var microphone = ResolveDeviceForClient(newClient.AudioDeviceManager.EnumerateDevices(), selectedMicrophone);
                newClient.AudioDeviceManager.SelectDevice(microphone, enable: isMicrophoneEnabled);
            }
            else if (isMicrophoneEnabled)
            {
                newClient.AudioDeviceManager.SetEnabled(true);
            }

            if (selectedOutputRoute != AudioOutputRoute.Speaker)
            {
                try
                {
                    newClient.AudioDeviceManager.SelectOutputRoute(selectedOutputRoute);
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"Failed to restore audio output route {selectedOutputRoute}: {e.Message}");
                }
            }
        }

        private static TDevice ResolveDeviceForClient<TDevice>(IEnumerable<TDevice> availableDevices, TDevice previousDevice)
            where TDevice : struct
        {
            if (availableDevices != null)
            {
                foreach (var candidate in availableDevices)
                {
                    if (EqualityComparer<TDevice>.Default.Equals(candidate, previousDevice))
                    {
                        return candidate;
                    }
                }
            }

            return previousDevice;
        }

        private async Task ConnectClientAsync(IStreamVideoClient client)
        {
            if (client == null)
            {
                throw new InvalidOperationException($"{nameof(StreamVideoManager)} has not been initialized.");
            }

            try
            {
                var credentials = await ResolveCredentialsAsync();
                if (_isDestroyed || !ReferenceEquals(Client, client))
                {
                    return;
                }

                await client.ConnectUserAsync(credentials);
                _needsReconnect = false;
            }
            catch
            {
                _needsReconnect = true;
                throw;
            }
        }

        private async Task<AuthCredentials> ResolveCredentialsAsync()
        {
            if (_hasResolvedCredentials)
            {
                return _resolvedCredentials;
            }

            AuthCredentials credentials;
            if (CredentialsResolver != null)
            {
                credentials = await CredentialsResolver();
            }
            else
            {
                credentials = new AuthCredentials(_apiKey, _userId, _userToken);
                var credentialsEmpty = string.IsNullOrEmpty(credentials.ApiKey) &&
                                       string.IsNullOrEmpty(credentials.UserId) &&
                                       string.IsNullOrEmpty(credentials.UserToken);

                if (credentialsEmpty)
                {
                    var userId = GetOrCreateDemoUserId();
                    Debug.Log("Authorization credentials were not provided. Using Stream's Demo Credentials for " +
                              userId + ".");

                    var factory = new StreamDependenciesFactory();
                    var provider = factory.CreateDemoCredentialsProvider();
                    credentials = await provider.GetDemoCredentialsAsync(userId, _environment);
                }
            }

            _resolvedCredentials = credentials;
            _hasResolvedCredentials = true;
            return credentials;
        }

        private void OnCallStarted(IStreamCall call)
        {
            _activeCall = call;
            Screen.sleepTimeout = SleepTimeout.NeverSleep;

            if (_autoEnableBackgroundFilter && call.IsBackgroundFilterSupported)
            {
#if STREAM_DEBUG_ENABLED
                // P1-2: owner will delete this block before merge. Uncheck Auto Enable Background Filter to skip it while testing.
                call.SetBackgroundFilter(BackgroundFilter.Blur(BlurIntensity.Heavy));
#endif
            }

            CallStarted?.Invoke(call);
        }

        private void OnCallLeft(IStreamCall call, CallLeaveReason reason)
        {
#if STREAM_DEBUG_ENABLED
            try
            {
                if (_activeCall == null)
                {
                    Debug.LogError("Active call was null when trying to end it. call is null " + (call == null));
                    return;
                }

                if (_activeCall.Participants == null)
                {
                    Debug.LogError("Active call participants were null when trying to end it. call is null " +
                                   (call == null));
                    return;
                }

                var callId = _activeCall.Id;
                var localParticipant = _activeCall.Participants.FirstOrDefault(p => p.IsLocalParticipant);
                if (localParticipant != null)
                {
                    Client.SendDebugLogs(call.Id, localParticipant.SessionId);
                }
                else
                {
                    Debug.LogWarning("[Debug] Failed to find local participant in active call to send debug stats.");
                }
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }
#endif

            _activeCall = null;
            Screen.sleepTimeout = SleepTimeout.SystemSetting;

            CallEnded?.Invoke();
        }

        // One install stays one participant across launches. Release builds keep this so each device trying a call is its own user.
        // Samples render this id as the user name, so it is a short name plus a suffix instead of a platform guid.
        // Keep in sync with VideoChatApp. Both samples share this PlayerPrefs key.
        private static string GetOrCreateDemoUserId()
        {
            const string prefsKey = "stream.video.sample.demo-user-id";
            var userId = PlayerPrefs.GetString(prefsKey, string.Empty);
            if (!string.IsNullOrEmpty(userId) && !IsLegacyPlatformGuidUserId(userId))
            {
                return userId;
            }

            userId = CreateReadableDemoUserId();
            PlayerPrefs.SetString(prefsKey, userId);
            PlayerPrefs.Save();
            return userId;
        }

        private static string CreateReadableDemoUserId()
        {
            var random = new System.Random();
            var name = DemoUserNames[random.Next(DemoUserNames.Length)];
            var suffix = new char[DemoUserSuffixLength];
            for (var i = 0; i < suffix.Length; i++)
            {
                suffix[i] = DemoUserSuffixAlphabet[random.Next(DemoUserSuffixAlphabet.Length)];
            }

            return name + "-" + new string(suffix);
        }

        // `{platform}-{32 hex}` was the first stored form. Replace it so an existing install does not keep showing that guid.
        private static bool IsLegacyPlatformGuidUserId(string userId)
        {
            var separator = userId.IndexOf('-');
            if (separator <= 0 || separator != userId.LastIndexOf('-'))
            {
                return false;
            }

            if (userId.Length != separator + 1 + 32)
            {
                return false;
            }

            for (var i = separator + 1; i < userId.Length; i++)
            {
                var c = userId[i];
                var isHex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f');
                if (!isHex)
                {
                    return false;
                }
            }

            return true;
        }

        private const string DemoUserSuffixAlphabet = "abcdefghjkmnpqrstuvwxyz23456789";
        private const int DemoUserSuffixLength = 4;

        private static readonly string[] DemoUserNames =
        {
            "Ada", "Amir", "Aria", "Ash", "Blake", "Cam", "Drew", "Eden",
            "Finn", "Gray", "Harper", "Indie", "Jules", "Kai", "Lane", "Leo",
            "Lux", "Milo", "Nia", "Nova", "Owen", "Quinn", "Remy", "Rio",
            "Sage", "Sam", "Sky", "Sloan", "Theo", "Vale"
        };
    }
}
