using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Core.Utils;
using StreamVideo.Libs.DeviceManagers;
using StreamVideo.Libs.Logs;
using StreamVideo.Libs.Utils;
using UnityEngine;

#pragma warning disable CS0162 // Disable unreachable code warning
namespace StreamVideo.Core.DeviceManagers
{
    internal interface IMicrophoneAdapter
    {
        string[] Devices { get; }
        int OutputSampleRate { get; }
        AudioClip Start(string deviceName, bool loop, int lengthSec, int frequency);
        void End(string deviceName);
        bool IsRecording(string deviceName);
        int GetPosition(string deviceName);
    }

    internal sealed class UnityMicrophoneAdapter : IMicrophoneAdapter
    {
        public static readonly UnityMicrophoneAdapter Instance = new UnityMicrophoneAdapter();

        public string[] Devices => Microphone.devices;
        public int OutputSampleRate => AudioSettings.outputSampleRate;

        public AudioClip Start(string deviceName, bool loop, int lengthSec, int frequency)
            => Microphone.Start(deviceName, loop, lengthSec, frequency);

        public void End(string deviceName) => Microphone.End(deviceName);

        public bool IsRecording(string deviceName) => Microphone.IsRecording(deviceName);

        public int GetPosition(string deviceName) => Microphone.GetPosition(deviceName);
    }

    internal class StreamAudioDeviceManager : DeviceManagerBase<MicrophoneDeviceInfo>, IStreamAudioDeviceManager
    {
        //StreamTodo: user can add/remove devices, we should detect this and expose DeviceAdded, DeviceRemoved events

        internal const float MicrophoneStartTimeoutSeconds = 2f;

        public override event DeviceEnabledChangeHandler IsEnabledChanged;
        public event AudioDeviceErrorHandler DeviceError;
        public event SelectedOutputRouteChangeHandler SelectedOutputRouteChanged;

        /// <inheritdoc />
        public IReadOnlyList<AudioOutputRoute> AvailableOutputRoutes
        {
            get
            {
                if (_outputRouteDisposed)
                {
                    return SpeakerOnlyRoutes;
                }

                SyncExternalOutputRouteChange();
                if (_outputRouteDisposed)
                {
                    return SpeakerOnlyRoutes;
                }

                EnsureHeadsetDisconnectFallback();
                if (_outputRouteDisposed)
                {
                    return SpeakerOnlyRoutes;
                }

                return AudioOutputRouteAvailability.BuildAvailableRoutes(_outputRouteBackend);
            }
        }

        /// <inheritdoc />
        public AudioOutputRoute SelectedOutputRoute
        {
            get
            {
                if (_outputRouteDisposed)
                {
                    return _selectedOutputRoute;
                }

                SyncExternalOutputRouteChange();
                if (_outputRouteDisposed)
                {
                    return _selectedOutputRoute;
                }

                EnsureHeadsetDisconnectFallback();
                return _selectedOutputRoute;
            }
        }

        public override bool IsEnabled
        {
            get => RtcSession.PublisherAudioTrackIsEnabled;
            protected set => RtcSession.TrySetPublisherAudioTrackEnabled(value);
        }

        /// <inheritdoc />
        public bool HasCapturePermission => _hasCapturePermission();

        /// <inheritdoc />
        public Task<CapturePermissionStatus> RequestCapturePermissionAsync(CancellationToken cancellationToken = default)
            => CapturePermissionRequests.RequestAsync(CapturePermissionKind.Microphone, cancellationToken,
                Client.CaptureCoroutineRunner);

        internal bool IsWaitingForMicrophoneStart => _isWaitingForMicrophoneStart;
        internal bool IsRecordingActive => _isRecordingActive;
        internal bool LastHardwareTrackEnabled => _lastHardwareTrackEnabled;
        internal AudioSource TargetAudioSource => _targetAudioSource;

        public override IEnumerable<MicrophoneDeviceInfo> EnumerateDevices()
        {
            // Dummy call to ensure Unity requests Android permissions for audio recording. StreamTODO: create AndroidManifest with proper permissions and ensure it's being composed into final manifest file.
            var devices = _microphone.Devices;
            if (devices != null)
            {
                foreach (var d in devices)
                {
                }
            }

#if (UNITY_ANDROID || UNITY_IOS) && !UNITY_EDITOR
            if (RtcSession.UseNativeAudioBindings)
            {
                NativeAudioDeviceManager.GetAudioInputDevices(ref _inputDevicesBuffer);
                foreach (var device in _inputDevicesBuffer)
                {
                    if (device == default)
                    {
                        continue;
                    }

                    yield return new MicrophoneDeviceInfo(device.Id, device.Name);
                }
                yield break;
            }
#endif

            if (devices == null)
            {
                yield break;
            }

            foreach (var deviceName in devices)
            {
                yield return new MicrophoneDeviceInfo(deviceName);
            }
        }

        protected override async Task<bool> OnTestDeviceAsync(MicrophoneDeviceInfo device, int msTimeout)
        {
            if (RtcSession.UseNativeAudioBindings)
            {
                //StreamTODO: Implement device testing via native binding
                return false;
            }

            const int sampleRate = 44100;
            var maxRecordingTime = (int)Math.Ceiling(msTimeout / 1000f);

            var clip = _microphone.Start(device.Name, true, maxRecordingTime, sampleRate);
            if (clip == null)
            {
                return false;
            }

            //StreamTodo: check in loop and exit early if device is working already
            await Task.Delay(msTimeout);

            //StreamTodo: should we check Microphone.IsRecording? Also some sources add this after Mic.Start() while (!(Microphone.GetPosition(null) > 0)) { }

            var data = new float[clip.samples * clip.channels];
            clip.GetData(data, 0);
            var hasData = false;
            foreach (var sample in data)
            {
                if (sample != 0f)
                {
                    hasData = true;
                    break;
                }
            }

            return hasData;
        }

        /// <summary>
        /// Selects a microphone device to capture audio input and sets the requested <see cref="IsEnabled"/> state.
        /// Available microphone devices are listed in <see cref="EnumerateDevices"/>.
        /// You can check the currently selected audio device with <see cref="DeviceManagerBase{TDeviceInfo}.SelectedDevice"/>, and
        /// get notified when the selected device changes by subscribing to <see cref="DeviceManagerBase{TDeviceInfo}.SelectedDeviceChanged"/>.
        /// Output routing uses <see cref="SelectOutputRoute"/>.
        /// </summary>
        /// <param name="device">Device to set as currently selected one. Only devices obtained via <see cref="EnumerateDevices"/> are valid</param>
        /// <param name="enable">Requested enabled state. Capture starts asynchronously once a call's publisher audio track is active; passing <c>true</c> without capture permission does not enable capture and clears <see cref="IsEnabled"/> to <c>false</c> if it was already <c>true</c>.</param>
        /// <exception cref="ArgumentException">Thrown when the provided device has an invalid name</exception>
        public void SelectDevice(MicrophoneDeviceInfo device, bool enable)
        {
            Logs.WarningIfDebug(
                $"{nameof(SelectedDevice)} CALLED. SelectedDevice: {SelectedDevice}, IsEnabled: {IsEnabled}, New Device: {device}, Enable: {enable}");

            if (!device.IsValid)
            {
                throw new ArgumentException($"{nameof(device)} argument is not valid. The device name is empty.");
            }

            var effectiveEnable = enable && CanEnable();

            var isAlreadyRecordingOrWaiting = _isWaitingForMicrophoneStart || _isRecordingActive || !_hasActiveAudioTrack() || RtcSession.UseNativeAudioBindings;
            if (SelectedDevice == device && IsEnabled == effectiveEnable && (!effectiveEnable || isAlreadyRecordingOrWaiting))
            {
                Logs.WarningIfDebug(
                    $"{nameof(SelectedDevice)} call ignored. Nothing changed. SelectedDevice: {SelectedDevice}, IsEnabled: {IsEnabled}, New Device: {device}, Enable: {enable}");
                return;
            }

            TryStopRecording();

            SelectedDevice = device;

#if STREAM_DEBUG_ENABLED
            Logs.Info($"Changed microphone device to: {SelectedDevice}, Enable: {effectiveEnable}");
#endif

            //StreamTodo: in some cases starting the mic recording before the call was causing the recorded audio being played in speakers with Unity Audio API
            //I think the reason was that AudioSource was being captured by an AudioListener but once I've joined the call, this disappeared
            //Check if we can have this AudioSource to be ignored by AudioListener's or otherwise mute it when there is not active call session

            var wasEnabled = IsEnabled;
            IsEnabled = effectiveEnable;

            if (wasEnabled == effectiveEnable)
            {
                UpdateAudioHandling();
            }

#if UNITY_ANDROID && !UNITY_EDITOR
            if (RtcSession.UseNativeAudioBindings
                && !IsAndroidMediaUsageMode
                && !_outputRouteExplicitlySelected
                && !_outputRouteAppliedToBackend
                && !_outputRouteBackend.IsHeadsetAttached)
            {
                SetAudioRoutingAsync((NativeAudioDeviceManager.AudioRouting)SelectedDevice.IntId.Value).LogIfFailed();
            }
#endif
        }

        //StreamTodo: https://docs.unity3d.com/ScriptReference/AudioSource-ignoreListenerPause.html perhaps this should be enabled so that AudioListener doesn't affect recorded audio

        /// <inheritdoc />
        public void SelectOutputRoute(AudioOutputRoute route)
        {
            if (!Enum.IsDefined(typeof(AudioOutputRoute), route))
            {
                throw new ArgumentOutOfRangeException(nameof(route), route, "Unknown audio output route.");
            }

            if (_outputRouteDisposed || IsAndroidMediaUsageMode)
            {
                return;
            }

            SyncExternalOutputRouteChange();
            if (_outputRouteDisposed)
            {
                return;
            }

            EnsureHeadsetDisconnectFallback();
            if (_outputRouteDisposed)
            {
                return;
            }

            if (_outputRouteBackend.IsSpeakerOnly)
            {
                return;
            }

            if (route == AudioOutputRoute.Headset && !_outputRouteBackend.IsHeadsetAttached)
            {
                throw new InvalidOperationException(
                    "Cannot select Headset because no wired, USB, or Bluetooth accessory is attached.");
            }

            if (route == AudioOutputRoute.Earpiece && !_outputRouteBackend.SupportsEarpiece)
            {
                throw new InvalidOperationException("Earpiece output is not available on this device.");
            }

            var alreadySelected = route == _selectedOutputRoute;
            if (alreadySelected && _outputRouteExplicitlySelected)
            {
                return;
            }

            // Default Speaker is reported before the app selects a route. The first
            // SelectOutputRoute(Speaker) still applies the loudspeaker force.
            _outputRouteExplicitlySelected = true;
            ApplySelectedOutputRoute(route, raiseEvent: !alreadySelected, restartAndroidAudio: true, isExplicit: true);
        }

        /// <summary>
        /// Reapplies the stored output route after resume or audio restart.
        /// If Headset was selected and the accessory is gone, falls back to Speaker.
        /// </summary>
        internal void ReapplySelectedOutputRoute()
        {
            if (_outputRouteDisposed || IsAndroidMediaUsageMode)
            {
                return;
            }

            SyncExternalOutputRouteChange();
            if (_outputRouteDisposed)
            {
                return;
            }

            if (EnsureHeadsetDisconnectFallback())
            {
                return;
            }

            if (!_outputRouteExplicitlySelected && !_outputRouteAppliedToBackend)
            {
                return;
            }

            if (_shouldRestartAndroidAudioAfterRouteChange()
                && ApplyRouteToBackend(_selectedOutputRoute, _outputRouteExplicitlySelected))
            {
                RestartAndroidAudioAfterRouteChange(_selectedOutputRoute);
            }
        }

        /// <summary>
        /// Cancels any delayed Android audio restart scheduled for an output-route change.
        /// </summary>
        internal void CancelPendingOutputRouteRestart()
        {
            _androidRouteRestartGeneration++;
            CancelPendingAndroidRouteRestart();
        }

        /// <summary>
        /// Tracks Android's WebRTC audio usage mode so Media playback does not enter communication
        /// routing (<c>MODE_IN_COMMUNICATION</c> / <c>setCommunicationDevice</c> / Bluetooth SCO).
        /// </summary>
        internal void SetAndroidAudioUsageMode(AndroidAudioUsageMode usageMode)
        {
            if (_androidAudioUsageMode == usageMode)
            {
                return;
            }

            _androidAudioUsageMode = usageMode;
            _androidHeadsetPollInitialized = false;

            if (usageMode != AndroidAudioUsageMode.Media || _outputRouteDisposed)
            {
                return;
            }

            CancelPendingOutputRouteRestart();

            if (_outputRouteExplicitlySelected || _outputRouteAppliedToBackend)
            {
                _outputRouteExplicitlySelected = false;
                _outputRouteAppliedToBackend = false;
                try
                {
                    _outputRouteBackend.Reset();
                }
                catch (Exception e)
                {
                    Logs.Exception(e);
                }
            }

            if (_selectedOutputRoute != AudioOutputRoute.Speaker)
            {
                var previous = _selectedOutputRoute;
                _selectedOutputRoute = AudioOutputRoute.Speaker;
                SelectedOutputRouteChanged.SafeInvoke(previous, AudioOutputRoute.Speaker, Logs);
            }
        }

        /// <summary>
        /// Disables the microphone if it is currently enabled without capture permission.
        /// </summary>
        internal void SyncCapturePermissionState()
        {
            if (IsEnabled && !HasCapturePermission)
            {
                Logs.Warning("[Audio] Disabling microphone because capture permission is not granted.");
                IsEnabled = false;
            }
        }

        internal StreamAudioDeviceManager(RtcSession rtcSession, IInternalStreamVideoClient client, ILogs logs)
            : this(rtcSession, client, logs, UnityMicrophoneAdapter.Instance, null, null)
        {
        }

        internal StreamAudioDeviceManager(
            RtcSession rtcSession,
            IInternalStreamVideoClient client,
            ILogs logs,
            IMicrophoneAdapter microphone,
            Func<float> getTime = null,
            Func<bool> hasActiveAudioTrack = null,
            IAudioOutputRouteBackend outputRouteBackend = null,
            Func<bool> shouldRestartAndroidAudioAfterRouteChange = null,
            Func<CancellationToken, Task> androidRouteRestartDelay = null,
            Func<bool> hasCapturePermission = null,
            Func<int, CancellationToken, Task> androidRoutePollDelay = null)
            : base(rtcSession, client, logs)
        {
            _microphone = microphone ?? throw new ArgumentNullException(nameof(microphone));
            _getTime = getTime ?? (() => Time.realtimeSinceStartup);
            _hasActiveAudioTrack = hasActiveAudioTrack ?? (() => RtcSession.HasPublisherAudioTrack);
            _outputRouteBackend = outputRouteBackend ?? AudioOutputRouteBackendFactory.CreateDefault();
            _hasCapturePermission = hasCapturePermission
                ?? (() => CapturePermissionRequests.HasPermission(CapturePermissionKind.Microphone));
            _shouldRestartAndroidAudioAfterRouteChange = shouldRestartAndroidAudioAfterRouteChange
                ?? (() =>
                {
#if UNITY_ANDROID && !UNITY_EDITOR
                    return RtcSession.UseNativeAudioBindings;
#else
                    return false;
#endif
                });
            _androidRouteRestartDelay = androidRouteRestartDelay;
            _androidRoutePollDelay = androidRoutePollDelay ?? ((ms, ct) => Task.Delay(ms, ct));
            _selectedOutputRoute = AudioOutputRoute.Speaker;

            RtcSession.PublisherAudioTrackIsEnabledChanged += OnPublisherAudioTrackIsEnabledChanged;
            RtcSession.PublisherAudioTrackChanged += OnPublisherAudioTrackChanged;

            logs.WarningIfDebug($"[Audio] StreamAudioDeviceManager initialized. Native Audio: {RtcSession.UseNativeAudioBindings}");

            GetOrCreateTargetAudioSource();
        }

        protected override void OnDeviceChanging(MicrophoneDeviceInfo prev, MicrophoneDeviceInfo current)
        {
            base.OnDeviceChanging(prev, current);
            RtcSession.SetAudioRecordingDevice(current);
        }

        protected override void OnUpdate()
        {
            base.OnUpdate();

            SyncExternalOutputRouteChange();
            PollAndroidHeadsetConnectionChanges();
            PollPendingMicrophoneStart();
            TrySyncMicrophoneAudioSourceReadPosWithMicrophoneWritePos();

            // Check audio route every second on Android with native audio bindings
#if UNITY_ANDROID && STREAM_DEBUG_ENABLED
            if (RtcSession.UseNativeAudioBindings)
            {
                var currentTime = Time.time;
                if (currentTime - _lastAudioRouteCheckTime >= AudioRouteCheckInterval)
                {
                    _lastAudioRouteCheckTime = currentTime;
                    NativeAudioDeviceManager.GetAudioRoute();
                }
            }
#endif
        }

        protected override bool CanEnable()
        {
            if (HasCapturePermission)
            {
                return true;
            }

            Logs.Warning("[Audio] Cannot enable microphone: capture permission is not granted.");
            return false;
        }

        protected override void OnEnableRequestedWhileEnabled() => RtcSession.TryCreateMissingPublisherAudioTrack();

        protected override void OnDisposing()
        {
            _outputRouteDisposed = true;
            _selectedOutputRoute = AudioOutputRoute.Speaker;
            _androidRouteRestartGeneration++;
            CancelPendingAndroidRouteRestart();

            RtcSession.PublisherAudioTrackIsEnabledChanged -= OnPublisherAudioTrackIsEnabledChanged;
            RtcSession.PublisherAudioTrackChanged -= OnPublisherAudioTrackChanged;

            TryStopRecording();

            if (_targetAudioSourceContainer != null)
            {
                _targetAudioSourceContainer.SmartDestroy();
                _targetAudioSourceContainer = null;
            }

            if (_outputRouteExplicitlySelected || _outputRouteAppliedToBackend)
            {
                _outputRouteExplicitlySelected = false;
                _outputRouteAppliedToBackend = false;
                try
                {
                    _outputRouteBackend.Reset();
                }
                catch (Exception e)
                {
                    Logs.Exception(e);
                }
            }

            base.OnDisposing();
        }

        //StreamTodo: wrap all operations on the Microphone devices + monitor for devices list changes
        //We could also allow to smart pick device -> sample each device and check which of them are actually gathering any input

        private static readonly IReadOnlyList<AudioOutputRoute> SpeakerOnlyRoutes
            = Array.AsReadOnly(new[] { AudioOutputRoute.Speaker });

        private readonly IMicrophoneAdapter _microphone;
        private readonly Func<float> _getTime;
        private readonly Func<bool> _hasActiveAudioTrack;
        private readonly Func<bool> _hasCapturePermission;
        private readonly IAudioOutputRouteBackend _outputRouteBackend;
        private readonly Func<bool> _shouldRestartAndroidAudioAfterRouteChange;
        private readonly Func<CancellationToken, Task> _androidRouteRestartDelay;
        private readonly Func<int, CancellationToken, Task> _androidRoutePollDelay;

        internal const int AndroidRoutePollIntervalMs = 100;
        internal const int AndroidRouteReadyTimeoutMs = 1500;
        internal const int AndroidRoutePostReadySettleMs = 150;
        internal const int AndroidMediaRouteSettleMs = 500;
        internal const float AndroidHeadsetPollIntervalSeconds = 0.5f;
        private AndroidAudioUsageMode _androidAudioUsageMode = AndroidAudioUsageMode.VoiceCommunication;
        private AudioOutputRoute _selectedOutputRoute = AudioOutputRoute.Speaker;
        private bool _outputRouteExplicitlySelected;
        private bool _outputRouteAppliedToBackend;
        private bool _outputRouteDisposed;
        private bool _androidHeadsetPollInitialized;
        private bool _androidLastHeadsetAttached;
        private float _androidNextHeadsetPollTime;
        private int _androidRouteRestartGeneration;
        private CancellationTokenSource _androidRouteRestartCts;

        private bool IsAndroidMediaUsageMode => _androidAudioUsageMode == AndroidAudioUsageMode.Media;

        private AudioSource _targetAudioSource;
        private GameObject _targetAudioSourceContainer;
        private string _recordingDeviceName;
        private bool _isWaitingForMicrophoneStart;
        private bool _isRecordingActive;
        private bool _lastHardwareTrackEnabled;
        private float _microphoneStartTimestamp;

        private NativeAudioDeviceManager.AudioDeviceInfo[] _inputDevicesBuffer
            = new NativeAudioDeviceManager.AudioDeviceInfo[128];

        private float _lastAudioRouteCheckTime;
        private const float AudioRouteCheckInterval = 5.0f;

        private AudioSource GetOrCreateTargetAudioSource()
        {
            if (_targetAudioSource != null)
            {
                return _targetAudioSource;
            }

            _targetAudioSourceContainer = new GameObject
            {
                name = $"[Stream][{nameof(StreamAudioDeviceManager)}] Microphone Buffer",
#if STREAM_DEBUG_ENABLED
                hideFlags = HideFlags.DontSave
#else
                hideFlags = HideFlags.HideInHierarchy | HideFlags.DontSave
#endif
            };

            _targetAudioSource = _targetAudioSourceContainer.AddComponent<AudioSource>();
            Client.SetAudioInputSource(_targetAudioSource);
            return _targetAudioSource;
        }

        private async Task SetAudioRoutingAsync(NativeAudioDeviceManager.AudioRouting audioRoute)
        {
            Logs.WarningIfDebug($"{nameof(SelectedDevice)}. Setting preferred audio route to: " + SelectedDevice.Name);
            NativeAudioDeviceManager.SetPreferredAudioRoute(audioRoute);

            // StreamTODO: fix this. The audio route change takes some time. We need a callback or polling to know when to restart the native audio playback and recording
            // This has currently no impact because the Android implementation only exposes a single routing so it won't be changed
            await Task.Delay(500);
            Logs.WarningIfDebug($"{nameof(SelectedDevice)}. Setting preferred audio route to: " + SelectedDevice.Name +
                                " RESTARTING OBOE");
            RtcSession.TryRestartAudioRecording();
            RtcSession.TryRestartAudioPlayback();
        }

        private void SyncExternalOutputRouteChange()
        {
            if (_outputRouteDisposed || _outputRouteBackend.IsSpeakerOnly)
            {
                return;
            }

            AudioOutputRoute externalRoute;
            try
            {
                if (!_outputRouteBackend.TryConsumeExternalRouteChange(out externalRoute))
                {
                    return;
                }
            }
            catch (Exception e)
            {
                Logs.Exception(e);
                return;
            }

            if (!Enum.IsDefined(typeof(AudioOutputRoute), externalRoute))
            {
                return;
            }

            // Native clears its explicit-route flag whenever it records an external route change.
            // Mirror that even when the consumed route is stale or matches _selectedOutputRoute so
            // a subsequent SelectOutputRoute(...) still reapplies native state (e.g. loudspeaker force).
            _outputRouteExplicitlySelected = false;

            if (externalRoute == AudioOutputRoute.Headset && !_outputRouteBackend.IsHeadsetAttached)
            {
                return;
            }

            if (externalRoute == AudioOutputRoute.Earpiece && !_outputRouteBackend.SupportsEarpiece)
            {
                return;
            }

            if (externalRoute == _selectedOutputRoute)
            {
                return;
            }

            var previous = _selectedOutputRoute;
            _selectedOutputRoute = externalRoute;
            SelectedOutputRouteChanged.SafeInvoke(previous, externalRoute, Logs);
        }

        private void PollAndroidHeadsetConnectionChanges()
        {
            if (_outputRouteDisposed
                || _outputRouteBackend.IsSpeakerOnly
                || !_shouldRestartAndroidAudioAfterRouteChange())
            {
                return;
            }

            if (!RtcSession.HasActiveNativeAudio)
            {
                _androidHeadsetPollInitialized = false;
                return;
            }

            var now = _getTime();
            if (_androidHeadsetPollInitialized && now < _androidNextHeadsetPollTime)
            {
                return;
            }

            _androidNextHeadsetPollTime = now + AndroidHeadsetPollIntervalSeconds;

            bool isHeadsetAttached;
            try
            {
                isHeadsetAttached = IsAndroidMediaUsageMode
                    ? _outputRouteBackend.IsMediaHeadsetAttached
                    : _outputRouteBackend.IsHeadsetAttached;
            }
            catch (Exception e)
            {
                Logs.Exception(e);
                return;
            }

            if (!_androidHeadsetPollInitialized)
            {
                _androidHeadsetPollInitialized = true;
                _androidLastHeadsetAttached = isHeadsetAttached;

                if (IsAndroidMediaUsageMode)
                {
                    return;
                }

                if (isHeadsetAttached)
                {
                    if (!_outputRouteExplicitlySelected && _selectedOutputRoute != AudioOutputRoute.Headset)
                    {
                        ApplySelectedOutputRoute(
                            AudioOutputRoute.Headset,
                            raiseEvent: true,
                            restartAndroidAudio: true,
                            isExplicit: false);
                    }
                }
                else
                {
                    EnsureHeadsetDisconnectFallback();
                }

                return;
            }

            if (isHeadsetAttached == _androidLastHeadsetAttached)
            {
                return;
            }

            _androidLastHeadsetAttached = isHeadsetAttached;
            if (IsAndroidMediaUsageMode)
            {
                // Android routes USAGE_MEDIA natively across Speaker and A2DP/wired headsets in MODE_NORMAL.
                // Reopen native Oboe playback after the OS route settles so AAudio does not stall on disconnect.
                RestartAndroidMediaAudioAfterRouteChange();
                return;
            }

            if (isHeadsetAttached)
            {
                // A newly attached headset mid-call takes over even after an earlier explicit
                // Speaker/Earpiece choice, matching iOS AVAudioSession NewDeviceAvailable behavior.
                // Choosing Speaker/Earpiece while the headset stays attached is preserved because
                // isHeadsetAttached == _androidLastHeadsetAttached returns early above.
                if (_selectedOutputRoute != AudioOutputRoute.Headset)
                {
                    _outputRouteExplicitlySelected = false;
                    ApplySelectedOutputRoute(
                        AudioOutputRoute.Headset,
                        raiseEvent: true,
                        restartAndroidAudio: true,
                        isExplicit: false);
                }
            }
            else
            {
                EnsureHeadsetDisconnectFallback();
            }
        }

        private bool EnsureHeadsetDisconnectFallback()
        {
            if (_outputRouteDisposed
                || IsAndroidMediaUsageMode
                || _selectedOutputRoute != AudioOutputRoute.Headset
                || _outputRouteBackend.IsHeadsetAttached)
            {
                return false;
            }

            _outputRouteExplicitlySelected = false;
            ApplySelectedOutputRoute(
                AudioOutputRoute.Speaker,
                raiseEvent: true,
                restartAndroidAudio: true,
                isExplicit: false);
            return true;
        }

        private void ApplySelectedOutputRoute(
            AudioOutputRoute route,
            bool raiseEvent,
            bool restartAndroidAudio,
            bool isExplicit)
        {
            var previous = _selectedOutputRoute;
            var routeChanged = ApplyRouteToBackend(route, isExplicit);
            _selectedOutputRoute = route;

            if (restartAndroidAudio && routeChanged)
            {
                RestartAndroidAudioAfterRouteChange(route);
            }

            if (raiseEvent && previous != route)
            {
                SelectedOutputRouteChanged.SafeInvoke(previous, route, Logs);
            }
        }

        private bool ApplyRouteToBackend(AudioOutputRoute route, bool isExplicit)
        {
            _outputRouteAppliedToBackend = true;
            try
            {
                return _outputRouteBackend.Apply(route, isExplicit);
            }
            catch (Exception e)
            {
                Logs.Exception(e);
                return false;
            }
        }

        private void RestartAndroidAudioAfterRouteChange(AudioOutputRoute route)
        {
            if (_outputRouteDisposed
                || !_shouldRestartAndroidAudioAfterRouteChange()
                || !RtcSession.HasActiveNativeAudio)
            {
                return;
            }

            CancelPendingAndroidRouteRestart();
            var generation = ++_androidRouteRestartGeneration;
            var cts = new CancellationTokenSource();
            _androidRouteRestartCts = cts;
            RestartAndroidAudioAfterRouteChangeAsync(route, generation, cts, cts.Token).LogIfFailed();
        }

        private void RestartAndroidMediaAudioAfterRouteChange()
        {
            if (_outputRouteDisposed
                || !_shouldRestartAndroidAudioAfterRouteChange()
                || !RtcSession.HasActiveNativeAudio)
            {
                return;
            }

            CancelPendingAndroidRouteRestart();
            var generation = ++_androidRouteRestartGeneration;
            var cts = new CancellationTokenSource();
            _androidRouteRestartCts = cts;
            RestartAndroidMediaAudioAfterRouteChangeAsync(generation, cts, cts.Token).LogIfFailed();
        }

        private async Task RestartAndroidMediaAudioAfterRouteChangeAsync(
            int generation,
            CancellationTokenSource cts,
            CancellationToken cancellationToken)
        {
            try
            {
                if (_androidRouteRestartDelay != null)
                {
                    await _androidRouteRestartDelay(cancellationToken);
                }
                else
                {
                    await _androidRoutePollDelay(AndroidMediaRouteSettleMs, cancellationToken);
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            finally
            {
                if (ReferenceEquals(_androidRouteRestartCts, cts))
                {
                    _androidRouteRestartCts = null;
                    cts.Dispose();
                }
            }

            if (_outputRouteDisposed
                || cancellationToken.IsCancellationRequested
                || generation != _androidRouteRestartGeneration
                || !RtcSession.HasActiveNativeAudio)
            {
                return;
            }

            RtcSession.RestartAudioDevicesAfterResume();
        }

        private async Task RestartAndroidAudioAfterRouteChangeAsync(
            AudioOutputRoute route,
            int generation,
            CancellationTokenSource cts,
            CancellationToken cancellationToken)
        {
            try
            {
                if (_androidRouteRestartDelay != null)
                {
                    await _androidRouteRestartDelay(cancellationToken);
                }
                else
                {
                    await WaitForAndroidRouteReadyAsync(route, cancellationToken);
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            finally
            {
                if (ReferenceEquals(_androidRouteRestartCts, cts))
                {
                    _androidRouteRestartCts = null;
                    cts.Dispose();
                }
            }

            if (_outputRouteDisposed
                || cancellationToken.IsCancellationRequested
                || generation != _androidRouteRestartGeneration
                || !RtcSession.HasActiveNativeAudio)
            {
                return;
            }

            RtcSession.RestartAudioDevicesAfterResume();
        }

        private async Task WaitForAndroidRouteReadyAsync(AudioOutputRoute route, CancellationToken cancellationToken)
        {
            var elapsedMs = 0;
            while (elapsedMs < AndroidRouteReadyTimeoutMs)
            {
                if (IsRouteReadySafe(route))
                {
                    break;
                }

                await _androidRoutePollDelay(AndroidRoutePollIntervalMs, cancellationToken);
                elapsedMs += AndroidRoutePollIntervalMs;
            }

            await _androidRoutePollDelay(AndroidRoutePostReadySettleMs, cancellationToken);
        }

        private bool IsRouteReadySafe(AudioOutputRoute route)
        {
            try
            {
                return _outputRouteBackend.IsRouteReady(route);
            }
            catch (Exception e)
            {
                Logs.Exception(e);
                return true;
            }
        }

        private void CancelPendingAndroidRouteRestart()
        {
            var cts = _androidRouteRestartCts;
            _androidRouteRestartCts = null;
            if (cts == null)
            {
                return;
            }

            try
            {
                cts.Cancel();
            }
            finally
            {
                cts.Dispose();
            }
        }

        private void UpdateAudioHandling()
        {
            var isEnabled = RtcSession.PublisherAudioTrackIsEnabled && _hasActiveAudioTrack();
            if (isEnabled && SelectedDevice.IsValid && !string.Equals(SelectedDevice.Name, _recordingDeviceName, StringComparison.Ordinal))
            {
                TryStopRecording();

                StartRecording(SelectedDevice);
            }

            if (_isWaitingForMicrophoneStart)
            {
                SetPublisherAudioTrackHardwareEnabled(false);
            }

            if (!isEnabled)
            {
                TryStopRecording();
            }
        }

        private void StartRecording(MicrophoneDeviceInfo device)
        {
            if (!device.IsValid)
            {
                Logs.Error("Cannot start recording: the selected microphone device is not valid.");
                return;
            }

            //StreamTODO: We currently need this because in StreamPeerConnection ctor we check for audio source to create audio track. Refactor this dependency because we're progressively moving towards native audio handling
            var targetAudioSource = GetOrCreateTargetAudioSource();

            if (RtcSession.UseNativeAudioBindings)
            {
                return;
            }

            // StreamTodo: use Microphone.GetDeviceCaps to get min/max frequency -> validate it and pass to Microphone.Start

            // Sample rate must probably match the one used in AudioCustomFilter (this is what's being sent to webRTC). It's currently using AudioSettings.outputSampleRate
            _recordingDeviceName = device.Name;

            AudioClip clip;
            try
            {
                clip = _microphone.Start(_recordingDeviceName, loop: true, lengthSec: 1, _microphone.OutputSampleRate);
            }
            catch (Exception e)
            {
                Logs.Exception(e);
                FailMicrophoneStart(device, AudioDeviceErrorKind.StartFailed,
                    $"Failed to start microphone '{device.Name}': {e.Message}");
                return;
            }

            if (clip == null)
            {
                FailMicrophoneStart(device, AudioDeviceErrorKind.StartFailed,
                    $"Failed to start microphone '{device.Name}': Microphone.Start returned null.");
                return;
            }

            targetAudioSource.clip = clip;
            targetAudioSource.loop = true;

            int initialPosition;
            try
            {
                initialPosition = _microphone.GetPosition(_recordingDeviceName);
            }
            catch (Exception e)
            {
                Logs.Exception(e);
                FailMicrophoneStart(device, AudioDeviceErrorKind.StartFailed,
                    $"Failed to query microphone '{device.Name}' position: {e.Message}");
                return;
            }

            if (initialPosition > 0)
            {
                CompleteMicrophoneStart(device, targetAudioSource);
                return;
            }

            _isWaitingForMicrophoneStart = true;
            _microphoneStartTimestamp = _getTime();
            SetPublisherAudioTrackHardwareEnabled(false);
        }

        private void PollPendingMicrophoneStart()
        {
            if (RtcSession.UseNativeAudioBindings || !_isWaitingForMicrophoneStart)
            {
                return;
            }

            if (!IsEnabled || !_hasActiveAudioTrack() || !SelectedDevice.IsValid || string.IsNullOrEmpty(_recordingDeviceName))
            {
                TryStopRecording();
                return;
            }

            int position;
            try
            {
                position = _microphone.GetPosition(_recordingDeviceName);
            }
            catch (Exception e)
            {
                Logs.Exception(e);
                FailMicrophoneStart(SelectedDevice, AudioDeviceErrorKind.StartFailed,
                    $"Failed to query microphone '{SelectedDevice.Name}' position: {e.Message}");
                return;
            }

            if (position > 0)
            {
                CompleteMicrophoneStart(SelectedDevice, GetOrCreateTargetAudioSource());
                return;
            }

            if (_getTime() - _microphoneStartTimestamp >= MicrophoneStartTimeoutSeconds)
            {
                var timedOutDevice = SelectedDevice;
                FailMicrophoneStart(timedOutDevice, AudioDeviceErrorKind.StartTimedOut,
                    $"Timed out after {MicrophoneStartTimeoutSeconds:0.##}s waiting for microphone '{timedOutDevice.Name}' to start recording.");
            }
        }

        private void CompleteMicrophoneStart(MicrophoneDeviceInfo device, AudioSource targetAudioSource)
        {
            _isWaitingForMicrophoneStart = false;
            _isRecordingActive = true;
            SetPublisherAudioTrackHardwareEnabled(RtcSession.IsPublisherAudioPublished);
            targetAudioSource.Play();
            Logs.WarningIfDebug("[Audio] Started recording from microphone: " + device);
        }

        private void FailMicrophoneStart(MicrophoneDeviceInfo device, AudioDeviceErrorKind kind, string message)
        {
            Logs.Error($"[Audio] {message}");
            TryStopRecording();
            IsEnabled = false;
            RaiseDeviceError(new AudioDeviceError(device, kind, message));
        }

        private void RaiseDeviceError(AudioDeviceError error)
        {
            var handler = DeviceError;
            if (handler == null)
            {
                return;
            }

            foreach (var subscriber in handler.GetInvocationList())
            {
                try
                {
                    ((AudioDeviceErrorHandler)subscriber).Invoke(error);
                }
                catch (Exception e)
                {
                    Logs.Exception(e);
                }
            }
        }

        private void SetPublisherAudioTrackHardwareEnabled(bool enabled)
        {
            _lastHardwareTrackEnabled = enabled;
            if (RtcSession.Publisher?.PublisherAudioTrack != null)
            {
                RtcSession.Publisher.PublisherAudioTrack.Enabled = enabled;
            }
        }

        private void TryStopRecording()
        {
            if (RtcSession.UseNativeAudioBindings)
            {
                return;
            }

            _isWaitingForMicrophoneStart = false;
            _isRecordingActive = false;

            if (_targetAudioSource != null)
            {
                _targetAudioSource.Stop();
                _targetAudioSource.clip = null;
            }

            if (string.IsNullOrEmpty(_recordingDeviceName))
            {
                return;
            }

            try
            {
                if (_microphone.IsRecording(_recordingDeviceName))
                {
                    _microphone.End(_recordingDeviceName);
                }
            }
            catch (Exception e)
            {
                Logs.Exception(e);
            }

            Logs.WarningIfDebug("[Audio] Stopped recording from microphone: " + _recordingDeviceName);
            _recordingDeviceName = null;
        }

        private void TrySyncMicrophoneAudioSourceReadPosWithMicrophoneWritePos()
        {
            if (RtcSession.UseNativeAudioBindings || _isWaitingForMicrophoneStart || !_isRecordingActive)
            {
                return;
            }

            if (!IsEnabled || !_hasActiveAudioTrack() || !SelectedDevice.IsValid)
            {
                TryStopRecording();
                return;
            }

            var isRecording = _microphone.IsRecording(SelectedDevice.Name) &&
                              _targetAudioSource != null;
            if (!isRecording)
            {
                return;
            }

            var microphonePosition = _microphone.GetPosition(SelectedDevice.Name);
            if (microphonePosition >= 0 && _targetAudioSource.timeSamples > microphonePosition)
            {
                _targetAudioSource.timeSamples = microphonePosition;
            }
        }

        private void OnPublisherAudioTrackIsEnabledChanged(bool isEnabled)
        {
            // IsEnabledChanged reports the requested state transition first; if capture startup fails
            // synchronously or times out later, FailMicrophoneStart reverts IsEnabled to false (raising
            // IsEnabledChanged(false)) and then raises DeviceError.
            IsEnabledChanged.SafeInvoke(isEnabled, Logs);

            UpdateAudioHandling();
        }

        private void OnPublisherAudioTrackChanged()
        {
            Logs.WarningIfDebug("[Audio] PublisherAudioTrackChanged event received");
            UpdateAudioHandling();
        }
    }
}
#pragma warning restore CS0162 // Re-enable unreachable code warning
