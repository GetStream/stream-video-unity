using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using StreamVideo.Core;
using StreamVideo.Core.Configs;
using StreamVideo.Core.DeviceManagers;
using StreamVideo.Core.Exceptions;
using StreamVideo.Core.Models;
using StreamVideo.Core.StatefulModels;
using StreamVideo.ExampleProject.UIToolkit.Screens;
using StreamVideo.ExampleProject.UIToolkit.Views;
using StreamVideo.Libs;
using StreamVideo.Libs.Auth;
using StreamVideo.Libs.Utils;
using UnityEngine;
using UnityEngine.UIElements;
#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine.SceneManagement;
#endif

namespace StreamVideo.ExampleProject.UIToolkit
{
    public enum CallTypeMode
    {
        Default,
        Livestream
    }

    public enum LivestreamRole
    {
        Host,
        Viewer
    }

    /// <summary>
    /// Entry point of the UI Toolkit sample. Owns the <see cref="IStreamVideoClient"/> and navigates between the Start Call, Lobby, and Call screens.
    /// </summary>
    public class VideoChatApp : MonoBehaviour
    {
        public IStreamVideoClient Client { get; private set; }

        public bool IsConnected => Client != null && Client.IsConnected;

        public string LocalUserName => Client?.LocalUser?.Id;

        public CallTypeMode SelectedCallType { get; set; } = CallTypeMode.Default;

        public LivestreamRole SelectedLivestreamRole { get; set; } = LivestreamRole.Host;

        public bool IsLivestream => SelectedCallType == CallTypeMode.Livestream;

        public bool IsLivestreamHost => SelectedCallType == CallTypeMode.Livestream &&
                                        SelectedLivestreamRole == LivestreamRole.Host;

        public bool IsLivestreamViewer => SelectedCallType == CallTypeMode.Livestream &&
                                          SelectedLivestreamRole == LivestreamRole.Viewer;

        public bool HintHighScalePublisher { get; set; }

        public bool AutoWatchOnStopLive { get; set; } = true;

        public AndroidAudioUsageMode SelectedAndroidAudioUsageMode { get; private set; } =
            AndroidAudioUsageMode.VoiceCommunication;

        internal bool IsAndroidAudioModeSupported => Application.platform == RuntimePlatform.Android;

        internal static bool IsCallEnded(IStreamCall call) => call != null && call.EndedAt != default;

        internal void SetKeepScreenAwake(bool keepAwake)
        {
            Screen.sleepTimeout = keepAwake ? SleepTimeout.NeverSleep : SleepTimeout.SystemSetting;
        }

        public void SetAndroidAudioUsageMode(AndroidAudioUsageMode usageMode)
        {
            SelectedAndroidAudioUsageMode = usageMode;
            ApplyAndroidAudioUsageMode(usageMode);
        }

        /// <summary>
        /// True after startup <see cref="ConnectAsync"/> has thrown. Cleared when that connect succeeds.
        /// </summary>
        internal bool ConnectFailed { get; private set; }

        internal string BuildNumber
        {
            get
            {
#if UNITY_EDITOR
                return BuildStamp.ForEditor();
#else
                return _buildNumber;
#endif
            }
        }

        public VideoResolution SenderVideoResolution => new VideoResolution(_senderVideoWidth, _senderVideoHeight);

        public VisualTreeAsset ParticipantTileAsset => _participantTileAsset;

        public float UIScale => _screenAdapter?.Scale ?? 1f;

        internal bool HasCameraCapturePermission { get; private set; }
        internal bool HasMicrophoneCapturePermission { get; private set; }

        internal void RefreshCapturePermissions()
        {
            if (Client == null)
            {
                HasCameraCapturePermission = false;
                HasMicrophoneCapturePermission = false;
                return;
            }

            var previousCamera = HasCameraCapturePermission;
            var previousMicrophone = HasMicrophoneCapturePermission;

            var hasCamera = Client.VideoDeviceManager.HasCapturePermission;
            var hasMicrophone = Client.AudioDeviceManager.HasCapturePermission;
            HasCameraCapturePermission = hasCamera;
            HasMicrophoneCapturePermission = hasMicrophone;
            _nextCapturePermissionPollTime = Time.unscaledTime + CapturePermissionPollIntervalSeconds;

            if (!hasCamera && Client.VideoDeviceManager.IsEnabled)
            {
                Client.VideoDeviceManager.SetEnabled(false);
            }

            if (!hasMicrophone && Client.AudioDeviceManager.IsEnabled)
            {
                Client.AudioDeviceManager.SetEnabled(false);
            }

            if ((hasCamera && !previousCamera) || (hasMicrophone && !previousMicrophone))
            {
                _deviceSelector?.EnsureSelectedDevices();
            }
        }

        internal void ToggleMicrophone()
        {
            if (Client == null)
            {
                return;
            }

            RefreshCapturePermissions();
            CallControls.TryToggleDevice(
                HasMicrophoneCapturePermission,
                Client.AudioDeviceManager.IsEnabled,
                Client.AudioDeviceManager.SetEnabled);
        }

        internal void ToggleCamera()
        {
            if (Client == null)
            {
                return;
            }

            RefreshCapturePermissions();
            CallControls.TryToggleDevice(
                HasCameraCapturePermission,
                Client.VideoDeviceManager.IsEnabled,
                Client.VideoDeviceManager.SetEnabled);
        }

        public void ShowStartCall()
        {
            SetKeepScreenAwake(false);
            _lobbyScreen.Hide();
            _callScreen.Hide();
            _startCallScreen.Show();
        }

        public void ShowLobby(string callId, bool isNewCall, string error = null)
        {
            if (IsLivestream)
            {
                SelectedLivestreamRole = LivestreamRole.Host;
            }

            RefreshCapturePermissions();

            if (!_devicesDefaultStateApplied || _devicesForcedOffForViewer)
            {
                _devicesDefaultStateApplied = true;
                _devicesForcedOffForViewer = false;
                Client.VideoDeviceManager.SetEnabled(_enableCameraByDefault && HasCameraCapturePermission);
                Client.AudioDeviceManager.SetEnabled(_enableMicrophoneByDefault && HasMicrophoneCapturePermission);
            }

            if (string.IsNullOrEmpty(error))
            {
                SetAndroidAudioUsageMode(AndroidAudioUsageMode.VoiceCommunication);
            }

            _startCallScreen.Hide();
            _callScreen.Hide();
            _lobbyScreen.Show(callId, isNewCall, error);
        }

        /// <summary>
        /// Watch a livestream via <see cref="IStreamVideoClient.GetCallAsync(StreamCallType, string, CancellationToken)"/>
        /// without joining WebRTC yet. Viewers bypass the lobby with camera/mic disabled and Android Media audio routing.
        /// </summary>
        public async Task<bool> WatchLivestreamAsync(string callId)
        {
            _joinCancellation?.Cancel();
            _watchCancellation?.Cancel();
            _watchCancellation = new CancellationTokenSource();
            var cancellationToken = _watchCancellation.Token;

            SelectedCallType = CallTypeMode.Livestream;
            SelectedLivestreamRole = LivestreamRole.Viewer;
            _watchedCallId = callId;
            _isLeavingManually = false;

            Client.VideoDeviceManager.SetEnabled(false);
            Client.AudioDeviceManager.SetEnabled(false);
            _devicesForcedOffForViewer = true;
            SetAndroidAudioUsageMode(AndroidAudioUsageMode.Media);

            var watchedCall = await Client.GetCallAsync(StreamCallType.Livestream, callId, cancellationToken);
            if (cancellationToken.IsCancellationRequested || watchedCall == null)
            {
                return false;
            }

            _startCallScreen.Hide();
            _lobbyScreen.Hide();
            if (IsCallEnded(watchedCall))
            {
                _callScreen.ShowEnded(watchedCall.Id);
                return true;
            }

            _callScreen.ShowWatching(watchedCall, autoJoinIfAlreadyLive: true);
            return true;
        }

        /// <summary>
        /// Returns false if the call does not exist
        /// </summary>
        public async Task<bool> CallExistsAsync(string callId)
        {
            try
            {
                var call = await Client.GetCallAsync(CallType, callId);
                return call != null;
            }
            catch (StreamApiException e) when (e.StatusCode == StreamApiException.NotFoundHttpStatusCode &&
                                               e.Code == StreamApiException.NotFoundStreamCode)
            {
                return false;
            }
        }

        /// <summary>
        /// Generate a short call ID that is easy to type on another device and is not taken yet
        /// </summary>
        public async Task<string> CreateCallIdAsync()
        {
            var length = 3;
            var smallSet = true;
            for (var i = 0; i < 10; i++)
            {
                var callId = GenerateShortId(length, smallSet);
                if (!await CallExistsAsync(callId))
                {
                    return callId;
                }

                if (i > 3)
                {
                    length = 6;
                }

                if (i > 5)
                {
                    length = 8;
                    smallSet = false;
                }
            }

            throw new Exception("Failed to generate a unique call ID");
        }

        public async Task JoinCallAsync(string callId, bool create)
        {
            _watchCancellation?.Cancel();
            _joinCancellation?.Cancel();
            _joinCancellation = new CancellationTokenSource();
            var cancellationToken = _joinCancellation.Token;
            _isLeavingManually = false;
            _watchedCallId = null;

            _startCallScreen.Hide();
            _lobbyScreen.Hide();
            _callScreen.ShowJoining(callId);

            ApplyAndroidAudioUsageMode(SelectedAndroidAudioUsageMode);
            var options = IsLivestreamHost && HintHighScalePublisher
                ? new JoinCallOptions { HintHighScaleLivestreamPublisher = true }
                : null;

            try
            {
                // The call screen is bound in OnCallStarted which is invoked before this call returns
                await Client.JoinCallAsync(CallType, callId, create, ring: false, notify: false, options,
                    cancellationToken);
            }
            catch (OperationCanceledException)
            {
                ShowStartCall();
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                if (!cancellationToken.IsCancellationRequested)
                {
                    ShowLobby(callId, create, "Could not join the call. Try again.");
                }
            }
        }

        /// <summary>
        /// Join a livestream that is currently being watched by a viewer on <see cref="CallScreen"/>.
        /// Exceptions (such as HTTP 403 early join during backstage) propagate to the caller so the waiting overlay
        /// can display the error without tearing down the watched call.
        /// </summary>
        public async Task JoinWatchedLivestreamAsync(IStreamCall watchedCall)
        {
            if (watchedCall == null)
            {
                return;
            }

            if (IsCallEnded(watchedCall))
            {
                _callScreen.ShowEnded(watchedCall.Id);
                return;
            }

            _joinCancellation?.Cancel();
            _joinCancellation = new CancellationTokenSource();
            var cancellationToken = _joinCancellation.Token;
            _isLeavingManually = false;
            _watchedCallId = watchedCall.Id;

            Client.VideoDeviceManager.SetEnabled(false);
            Client.AudioDeviceManager.SetEnabled(false);
            _devicesForcedOffForViewer = true;
            SetAndroidAudioUsageMode(AndroidAudioUsageMode.Media);

            await Client.JoinCallAsync(StreamCallType.Livestream, watchedCall.Id, create: false, ring: false,
                notify: false, options: null, cancellationToken);
        }

        public async void LeaveCall()
        {
            _isLeavingManually = true;
            _watchedCallId = null;
            _watchCancellation?.Cancel();

            if (Client.ActiveCall == null)
            {
                // Still joining or watching. Cancelling brings the user back to the Start Call screen
                _joinCancellation?.Cancel();
                ShowStartCall();
                return;
            }

            try
            {
                await Client.ActiveCall.LeaveAsync();
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }
            finally
            {
                if (_callScreen.IsVisible)
                {
                    ShowStartCall();
                }
            }
        }

        /// <summary>
        /// Switch between front and back camera on mobile, or to the next available camera on desktop
        /// </summary>
        public void SwitchCamera()
        {
            var videoDeviceManager = Client.VideoDeviceManager;
            var devices = videoDeviceManager.EnumerateDevices().ToList();
            if (devices.Count < 2)
            {
                return;
            }

            var current = videoDeviceManager.SelectedDevice;
            var currentIndex = devices.IndexOf(current);

            var next = devices[(currentIndex + 1) % devices.Count];
            if (currentIndex >= 0 && Application.isMobilePlatform)
            {
                var opposite = devices.FirstOrDefault(d => d.IsFrontFacing != current.IsFrontFacing);
                if (opposite != default)
                {
                    next = opposite;
                }
            }

            SelectCamera(next);
        }

        /// <summary>
        /// Select the camera using the configured sender resolution and FPS. The camera enabled state is preserved.
        /// </summary>
        public void SelectCamera(CameraDeviceInfo device)
        {
            var videoDeviceManager = Client.VideoDeviceManager;
            videoDeviceManager.SelectDevice(device, SenderVideoResolution, videoDeviceManager.IsEnabled,
                _senderVideoFps);
        }

        public bool CanSwitchCamera()
            => HasCameraCapturePermission && Client.VideoDeviceManager.EnumerateDevices().Skip(1).Any();

        protected void Awake()
        {
            Client = StreamVideoClient.CreateDefaultClient(new StreamClientConfig
            {
                LogLevel = StreamLogLevel.All,
            });

            Client.CallStarted += OnCallStarted;
            Client.CallEnded += OnCallEnded;

            // Use a runtime copy so adjusting the UI scale does not modify the PanelSettings asset
            _uiDocument.panelSettings = Instantiate(_uiDocument.panelSettings);
        }

        protected async void Start()
        {
            var root = _uiDocument.rootVisualElement;
            _screenAdapter = new ScreenAdapter(_uiDocument.panelSettings, root.Q("app-root"), root.Q("safe-area"));

            _startCallScreen = new StartCallScreen(this, root.Q("start-call"));
            _lobbyScreen = new LobbyScreen(this, root.Q("lobby"));
            _callScreen = new CallScreen(this, root.Q("call"));

            ShowStartCall();

            _deviceSelector = new DeviceSelector(this, Client, _senderVideoFps);
            RefreshCapturePermissions();
            _deviceSelector.RequestPermissionsAndSelectDevices();

            try
            {
                await ConnectAsync();
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                ConnectFailed = true;
            }
        }

        protected void Update()
        {
            if (Time.unscaledTime >= _nextCapturePermissionPollTime)
            {
                RefreshCapturePermissions();
            }

            _screenAdapter?.Update();

            _startCallScreen?.Update();
            _lobbyScreen?.Update();
            _callScreen?.Update();
        }

        protected void OnApplicationFocus(bool hasFocus)
        {
            if (hasFocus)
            {
                RefreshCapturePermissions();
            }
        }

        protected void OnApplicationPause(bool pauseStatus)
        {
            if (!pauseStatus)
            {
                RefreshCapturePermissions();
            }
        }

        protected async void OnDestroy()
        {
            _isLeavingManually = true;
            _joinCancellation?.Cancel();
            _watchCancellation?.Cancel();
            SetKeepScreenAwake(false);

            _startCallScreen?.Hide();
            _startCallScreen?.Dispose();
            _callScreen?.Hide();
            _lobbyScreen?.Hide();

            if (Client == null)
            {
                return;
            }

            Client.CallStarted -= OnCallStarted;
            Client.CallEnded -= OnCallEnded;

            var client = Client;
            Client = null;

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

#pragma warning disable CS0414 // Displayed in the Unity Inspector only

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

        [Header("UI")]
        [SerializeField]
        private UIDocument _uiDocument;

        [SerializeField]
        private VisualTreeAsset _participantTileAsset;

        [Header("Devices")]
        [SerializeField]
        private bool _enableCameraByDefault = true;

        [SerializeField]
        private bool _enableMicrophoneByDefault = true;

        [SerializeField]
        private int _senderVideoWidth = 1280;

        [SerializeField]
        private int _senderVideoHeight = 720;

        [SerializeField]
        private int _senderVideoFps = 30;

        [SerializeField, HideInInspector]
        private string _buildNumber = "";

#if UNITY_EDITOR
        internal void SetBuildNumber(string buildNumber) => _buildNumber = buildNumber ?? "";
#endif

        private const float CapturePermissionPollIntervalSeconds = 1f;

        private ScreenAdapter _screenAdapter;
        private StartCallScreen _startCallScreen;
        private LobbyScreen _lobbyScreen;
        private CallScreen _callScreen;
        private DeviceSelector _deviceSelector;
        private CancellationTokenSource _joinCancellation;
        private CancellationTokenSource _watchCancellation;
        private bool _devicesDefaultStateApplied;
        private bool _devicesForcedOffForViewer;
        private bool _isLeavingManually;
        private string _watchedCallId;
        private float _nextCapturePermissionPollTime;

        private StreamCallType CallType
        {
            get
            {
                if (SelectedCallType == CallTypeMode.Livestream)
                {
                    return StreamCallType.Livestream;
                }

                return _environment == StreamEnvironment.Pronto
                    ? StreamCallType.Custom("default-no-recording")
                    : StreamCallType.Default;
            }
        }

        private void ApplyAndroidAudioUsageMode(AndroidAudioUsageMode usageMode)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                Client?.SetAndroidAudioUsageMode(usageMode);
            }
            catch (Exception e)
            {
                Debug.LogWarning("Could not set Android audio usage mode: " + e.Message);
            }
#endif
        }

        private async Task ConnectAsync()
        {
            var credentials = new AuthCredentials(_apiKey, _userId, _userToken);

            var credentialsEmpty = string.IsNullOrEmpty(credentials.ApiKey) &&
                                   string.IsNullOrEmpty(credentials.UserId) &&
                                   string.IsNullOrEmpty(credentials.UserToken);

            if (credentialsEmpty)
            {
                var userId = GetOrCreateDemoUserId();
                Debug.Log("Authorization credentials were not provided. Using Stream's Demo Credentials for " +
                          userId + ".");

                var provider = new StreamDependenciesFactory().CreateDemoCredentialsProvider();
                credentials = await provider.GetDemoCredentialsAsync(userId, _environment);
            }

            await Client.ConnectUserAsync(credentials);
            ConnectFailed = false;
        }

        private void OnCallStarted(IStreamCall call)
        {
            if (_joinCancellation != null && _joinCancellation.IsCancellationRequested)
            {
                // The user hung up while the join was still in progress
                call.LeaveAsync().LogIfFailed();
                return;
            }

            SetKeepScreenAwake(true);
            _callScreen.Bind(call);
        }

        private void OnCallEnded(IStreamCall call)
        {
            SetKeepScreenAwake(false);

            if (!_isLeavingManually && IsLivestreamViewer && _callScreen.IsVisible)
            {
                var callId = !string.IsNullOrEmpty(_watchedCallId) ? _watchedCallId : call?.Id;
                if (IsCallEnded(call))
                {
                    _callScreen.ShowEnded(callId);
                    return;
                }

                if (!string.IsNullOrEmpty(callId))
                {
                    if (AutoWatchOnStopLive)
                    {
                        RewatchAfterStopLiveAsync(callId).LogIfFailed();
                        return;
                    }

                    if (call == null || !call.Backstage)
                    {
                        CheckEndedAfterViewerLeaveAsync(callId).LogIfFailed();
                        return;
                    }
                }
            }

            if (_callScreen.IsVisible)
            {
                ShowStartCall();
            }
        }

        private async Task RewatchAfterStopLiveAsync(string callId)
        {
            _watchCancellation?.Cancel();
            _watchCancellation = new CancellationTokenSource();
            var cancellationToken = _watchCancellation.Token;

            _callScreen.ShowRewatching(callId);

            try
            {
                var watchedCall = await Client.GetCallAsync(StreamCallType.Livestream, callId, cancellationToken);
                if (cancellationToken.IsCancellationRequested || !_callScreen.IsVisible)
                {
                    return;
                }

                if (watchedCall == null)
                {
                    ShowStartCall();
                    return;
                }

                if (IsCallEnded(watchedCall))
                {
                    _callScreen.ShowEnded(watchedCall.Id);
                    return;
                }

                _callScreen.ShowWatching(
                    watchedCall,
                    autoJoinIfAlreadyLive: true,
                    notice: "Host stopped the livestream. Waiting for host to go live...");
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                if (!cancellationToken.IsCancellationRequested && _callScreen.IsVisible)
                {
                    ShowStartCall();
                }
            }
        }

        private async Task CheckEndedAfterViewerLeaveAsync(string callId)
        {
            _watchCancellation?.Cancel();
            _watchCancellation = new CancellationTokenSource();
            var cancellationToken = _watchCancellation.Token;

            _callScreen.ShowRewatching(callId, "Checking livestream status...");

            try
            {
                var watchedCall = await Client.GetCallAsync(StreamCallType.Livestream, callId, cancellationToken);
                if (cancellationToken.IsCancellationRequested || !_callScreen.IsVisible)
                {
                    return;
                }

                if (IsCallEnded(watchedCall))
                {
                    _callScreen.ShowEnded(watchedCall.Id);
                    return;
                }

                ShowStartCall();
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                if (!cancellationToken.IsCancellationRequested && _callScreen.IsVisible)
                {
                    ShowStartCall();
                }
            }
        }

        // One install stays one participant across launches. Release builds keep this so each device trying a call is its own user.
        // Samples render this id as the user name, so it is a short name plus a suffix instead of a platform guid.
        // Keep in sync with StreamVideoManager. Both samples share this PlayerPrefs key.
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

        private static string GenerateShortId(int length, bool smallSet)
        {
            // Some visually similar symbols are removed, like: (1, l, I) or (O, 0)
            const string chars = "ABCDEFGHJKMNPQRSTUVWXYZabcdefghjkmnpqrstuvwxyz23456789";
            const string charsSmallSet = "abcdefghjkmnpqrstuvwxyz23456789";

            var symbols = smallSet ? charsSmallSet : chars;
            var random = new System.Random();

            return new string(Enumerable.Repeat(symbols, length).Select(s => s[random.Next(s.Length)]).ToArray());
        }
    }

#if UNITY_EDITOR
    // Unity has no runtime API for a build id that matches across platforms, so stamp one onto the
    // temporary build scene during build processing without touching the scene asset on disk.
    internal sealed class BuildNumberSceneProcessor : IProcessSceneWithReport
    {
        public int callbackOrder => 0;

        public void OnProcessScene(Scene scene, BuildReport report)
        {
            if (report == null)
            {
                return;
            }

            string buildNumber = null;
            foreach (var root in scene.GetRootGameObjects())
            {
                foreach (var app in root.GetComponentsInChildren<VideoChatApp>(true))
                {
                    if (buildNumber == null)
                    {
                        buildNumber = BuildStamp.ForPlayerBuild();
                    }

                    app.SetBuildNumber(buildNumber);
                    EditorUtility.SetDirty(app);
                }
            }
        }
    }
#endif
}
