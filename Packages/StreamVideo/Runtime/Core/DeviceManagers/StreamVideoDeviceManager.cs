#if UNITY_IOS && !UNITY_EDITOR && !STREAM_VIDEO_DISABLE_IOS_CAMERA_PAUSE_DEFERRAL
#define STREAM_IOS_CAMERA_PAUSE_DEFERRAL
#endif

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
#if STREAM_DEBUG_ENABLED
using StreamVideo.Core.BackgroundFilters;
#endif
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Core.Utils;
using StreamVideo.Libs.Logs;
using StreamVideo.Libs.Utils;
using UnityEngine;
using Object = UnityEngine.Object;

namespace StreamVideo.Core.DeviceManagers
{
    // StreamTodo: write tests:
    /* - change in video res & FPS needs to be reflected in sent video
- If you disable track before call it should stay disabled during the call
- disabling camera should disable the video track (same with mic)
- enabling the camera should enable the video track again (same with mic)
- changing a disabled camera should not enable it
- test that monitoring for video devices works and deviceAdded, deviceRemoved events are fired accordingly
- test that enabling device triggers capturing and disabling stops capturing
*/
    internal class StreamVideoDeviceManager : DeviceManagerBase<CameraDeviceInfo>, IStreamVideoDeviceManager
    {
        internal const float CameraStartTimeoutSeconds = 10f;

        public override event DeviceEnabledChangeHandler IsEnabledChanged;
        public event VideoDeviceErrorHandler DeviceError;

        public override bool IsEnabled
        {
            get => RtcSession.PublisherVideoTrackIsEnabled;
            protected set => RtcSession.TrySetPublisherVideoTrackEnabled(value);
        }

        /// <inheritdoc />
        public bool HasCapturePermission => _hasCapturePermission();

        /// <inheritdoc />
        public Task<CapturePermissionStatus> RequestCapturePermissionAsync(CancellationToken cancellationToken = default)
            => CapturePermissionRequests.RequestAsync(CapturePermissionKind.Camera, cancellationToken,
                Client.CaptureCoroutineRunner);

        internal bool IsWaitingForCameraStart => _isWaitingForCameraStart;
        internal bool IsCaptureActive => _isCaptureActive;

        //StreamTodo: user can add/remove devices, we might want to expose DeviceAdded, DeviceRemoved events
        public override IEnumerable<CameraDeviceInfo> EnumerateDevices()
        {
            foreach (var device in WebCamTexture.devices)
            {
                yield return new CameraDeviceInfo(device.name, device.isFrontFacing, this);
            }
        }

        public void SelectDevice(CameraDeviceInfo device, bool enable, int requestedFPS = 30)
            => SelectDevice(device, VideoResolution.Res_720p, enable, requestedFPS);

        public void SelectDevice(CameraDeviceInfo device, VideoResolution requestedResolution, bool enable, int requestedFPS = 30)
        {
            if (!device.IsValid)
            {
                throw new ArgumentException($"{nameof(device)} argument is not valid. The device name is empty.");
            }

            var deviceChanged = SelectedDevice != device;
            var newInstanceNeeded = IsNewInstanceNeeded(device, requestedResolution, requestedFPS);
            var effectiveEnable = enable && HasCapturePermission;
            var keepPlayingSameCamera = !newInstanceNeeded
                && !deviceChanged
                && _activeCamera != null
                && effectiveEnable
                && RtcSession.IsPublisherVideoPublished
                && _driver.IsPlaying(_activeCamera);

            // A new selection owns the camera. Keep pending resume recovery armed when re-selecting the
            // same already-playing camera without restarting it so a stalled post-resume camera still recovers.
            if (!keepPlayingSameCamera)
            {
                _resumeCameraRecoveryPending = false;
                CancelPendingCameraStart();
            }

            _selectedResolution = requestedResolution;
            _selectedFps = requestedFPS;

            var invalidated = false;
            if (!keepPlayingSameCamera && _activeCamera != null && _driver.IsPlaying(_activeCamera))
            {
                StopActiveCamera();
                invalidated = true;
            }

            WebCamTexture replacedCamera = null;
            try
            {
                if (newInstanceNeeded)
                {
                    replacedCamera = _activeCamera;
                    if (!TryCreateActiveCamera(device, requestedResolution, requestedFPS, out var createFailure))
                    {
                        DestroyCamera(replacedCamera);
                        replacedCamera = null;
                        SelectedDevice = device;
                        InvalidateLocalCameraCapture();
                        if (enable && HasCapturePermission)
                        {
                            FailCameraStart(device, VideoDeviceErrorKind.StartFailed, createFailure);
                        }
                        else
                        {
                            SetEnabled(enable);
                        }
                        return;
                    }

                    SelectedDevice = device;
                    invalidated = true;
                }
                else if (deviceChanged)
                {
                    _activeCamera.deviceName = device.Name;
                    SelectedDevice = device;
                    invalidated = true;
                }

                if (invalidated)
                {
                    InvalidateLocalCameraCapture();
                }

#if STREAM_DEBUG_ENABLED && STREAM_LOG_BG_FILTER
                CameraOrientationDebug.Log(Logs, "camera.select",
                    "device=" + device.Name + " front=" + device.IsFrontFacing + " enable=" + enable
                    + " requested=" + requestedResolution.Width + "x" + requestedResolution.Height + "@" + requestedFPS
                    + " | " + CameraOrientationDebug.DescribeWebCam(_activeCamera)
                    + " | " + CameraOrientationDebug.DescribeScreen());
#endif

                var wasEnabled = IsEnabled;
                SetEnabled(enable);

                if (wasEnabled == IsEnabled && IsEnabled)
                {
                    UpdateVideoHandling();
                }
            }
            finally
            {
                if (replacedCamera != null && !ReferenceEquals(replacedCamera, _activeCamera))
                {
                    DestroyCamera(replacedCamera);
                }
            }
        }

        /// <summary>
        /// Returns the internal <see cref="WebCamTexture"/> for the selected device.
        /// Internal for tests; public callers use <see cref="GetLocalPreviewTexture"/>.
        /// </summary>
        internal WebCamTexture GetSelectedDeviceWebCamTexture() => _activeCamera;

        public Texture GetLocalPreviewTexture() => RtcSession.LocalPreview.GetOrCreate();

        internal StreamVideoDeviceManager(
            RtcSession rtcSession,
            IInternalStreamVideoClient client,
            ILogs logs,
            ICameraCaptureDriver driver = null,
            Func<bool> hasCapturePermission = null)
            : base(rtcSession, client, logs)
        {
            _driver = driver ?? DefaultCameraCaptureDriver.Instance;
            _hasCapturePermission = hasCapturePermission
                ?? (() => CapturePermissionRequests.HasPermission(CapturePermissionKind.Camera));
            RtcSession.PublisherVideoTrackIsEnabledChanged += OnPublisherVideoTrackIsEnabledChanged;
            RtcSession.PublisherVideoTrackChanged += OnPublisherVideoTrackChanged;
            RtcSession.PublisherVideoSuspendedChanged += OnPublisherVideoSuspendedChanged;
#if STREAM_IOS_CAMERA_PAUSE_DEFERRAL
            RtcSession.CallStateChanged += OnCallStateChanged;
#endif
        }

        /// <summary>
        /// Disables the camera if it is currently enabled without capture permission.
        /// </summary>
        internal void SyncCapturePermissionState()
        {
            if (IsEnabled && !HasCapturePermission)
            {
                Logs.Warning("[Video] Disabling camera because capture permission is not granted.");
                IsEnabled = false;
            }
        }

        /// <summary>
        /// Installs a camera that was not started through <see cref="SelectDevice"/>.
        /// Resume tests use this because <see cref="WebCamTexture.Play"/> is not reliable in the Editor.
        /// </summary>
        internal void SetActiveCamera(WebCamTexture camera) => _activeCamera = camera;

        protected override async Task<bool> OnTestDeviceAsync(CameraDeviceInfo device, int msTimeout)
        {
            WebCamTexture camTexture = null;
            try
            {
                camTexture = new WebCamTexture(device.Name);
                
                // This can fail and the only result will be Unity logging "Could not start graph" and "Could not pause pControl" - these are logs and not exceptions.
                camTexture.Play();

                if (_stopwatch == null)
                {
                    _stopwatch = new Stopwatch();
                }

                _stopwatch.Stop();
                _stopwatch.Reset();
                _stopwatch.Start();

                var isCapturing = false;

                //StreamTodo: Investigate https://forum.unity.com/threads/get-webcamtexture-pixel-data-without-using-getpixels32.1315821/

                Color[] frame1 = null, frame2 = null;

                while (_stopwatch.ElapsedMilliseconds < msTimeout)
                {
                    //WebCamTexture.didUpdateThisFrame does not guarantee that camera is capturing data. We need to compare frames
                    if (camTexture.didUpdateThisFrame)
                    {
                        var frame = camTexture.GetPixels();
                        
                        if (frame1 == null)
                        {
                            if (!IsFrameBlack(frame))
                            {
                                frame1 = frame;
                                continue;
                            }
                        }
                        else
                        {
                            if (!IsFrameBlack(frame))
                            {
                                frame2 = frame;
                            }
                        }
                    }

                    if (frame1 != null && frame2 != null && !AreFramesEqual(frame1, frame2))
                    {
                        isCapturing = true;
                        break;
                    }

                    await Task.Delay(1);
                }
                
                return isCapturing;
            }
            catch (Exception e)
            {
                Logs.Error(e.Message);
                return false;
            }
            finally
            {
                if (camTexture != null)
                {
                    camTexture.Stop();
                    Object.Destroy(camTexture);
                }
            }
        }

        protected override bool CanEnable()
        {
            if (HasCapturePermission)
            {
                return true;
            }

            Logs.Warning("[Video] Cannot enable camera: capture permission is not granted.");
            return false;
        }

        protected override void OnEnableRequestedWhileEnabled() => RtcSession.TryCreateMissingPublisherVideoTrack();

        protected override void OnDisposing()
        {
            RtcSession.PublisherVideoTrackIsEnabledChanged -= OnPublisherVideoTrackIsEnabledChanged;
            RtcSession.PublisherVideoTrackChanged -= OnPublisherVideoTrackChanged;
            RtcSession.PublisherVideoSuspendedChanged -= OnPublisherVideoSuspendedChanged;
#if STREAM_IOS_CAMERA_PAUSE_DEFERRAL
            RtcSession.CallStateChanged -= OnCallStateChanged;
            SetCameraPublishing(false);
#endif

            _resumeCameraRecoveryPending = false;
            CancelPendingCameraStart();
            if (_activeCamera != null)
            {
                if (_driver.IsPlaying(_activeCamera))
                {
                    _driver.Stop(_activeCamera);
                }
                
                _driver.Destroy(_activeCamera);
                _activeCamera = null;
            }
            
            base.OnDisposing();
        }

        internal const float ResumeCameraRetryWindowSeconds = 2f;

        private readonly ICameraCaptureDriver _driver;
        private readonly Func<bool> _hasCapturePermission;
        private WebCamTexture _activeCamera;
        private VideoResolution _selectedResolution = VideoResolution.Res_720p;
        private int _selectedFps = 30;
        private Stopwatch _stopwatch;
        private bool _isWaitingForCameraStart;
        private bool _isCaptureActive;
        private float? _cameraStartTimestamp;
        private bool _resumeCameraRecoveryPending;
        private bool _resumeCameraRestarted;
        private float? _resumeCameraWindowStart;

        private bool IsNewInstanceNeeded(CameraDeviceInfo device, VideoResolution resolution, int fps = 30)
        {
            return _activeCamera == null ||
                   _activeCamera.deviceName != device.Name ||
                   _activeCamera.requestedWidth != resolution.Width ||
                   _activeCamera.requestedHeight != resolution.Height ||
                   Mathf.Abs(_activeCamera.requestedFPS - fps) >= 0.01f;
        }
        
        private static bool AreFramesEqual(IReadOnlyList<Color> frame1, IReadOnlyList<Color> frame2)
        {
            if (frame1.Count != frame2.Count)
            {
                return false;
            }

            for (var i = 0; i < frame1.Count; i++)
            {
                if (frame1[i] != frame2[i])
                {
                    return false;
                }
            }

            return true;
        }
        
#if STREAM_IOS_CAMERA_PAUSE_DEFERRAL
        [System.Runtime.InteropServices.DllImport("__Internal")]
        private static extern void StreamVideoChangeCameraPublisherCount(int delta);

        private bool _cameraPublishing;

        private void OnCallStateChanged(CallingState previous, CallingState current) => UpdateCameraPublishing();

        private void UpdateCameraPublishing()
        {
            // A local preview can have an enabled camera without a published track.
            var state = RtcSession.CallState;
            SetCameraPublishing(_activeCamera != null && RtcSession.IsPublisherVideoPublished
                && (state == CallingState.Joined || state == CallingState.Migrating || state == CallingState.Reconnecting)
                && RtcSession.Publisher?.PublisherVideoTrack != null);
        }

        private void SetCameraPublishing(bool publishing)
        {
            if (_cameraPublishing == publishing)
            {
                return;
            }

            _cameraPublishing = publishing;
            StreamVideoChangeCameraPublisherCount(publishing ? 1 : -1);
        }
#endif

        private void InvalidateLocalCameraCapture()
        {
            RtcSession.Publisher?.InvalidateVideoOrientation();
            RtcSession.NotifyLocalCameraSourceChanged();
        }

        private void UpdateVideoHandling(bool allowDeferredStart = false)
        {
#if STREAM_IOS_CAMERA_PAUSE_DEFERRAL
            UpdateCameraPublishing();
#endif
            var capture = RtcSession.IsPublisherVideoPublished;
            if (_activeCamera == null)
            {
                if (!capture || !SelectedDevice.IsValid)
                {
                    return;
                }

                if (!TryCreateActiveCamera(SelectedDevice, _selectedResolution, _selectedFps, out var createFailure))
                {
                    FailCameraStart(SelectedDevice, VideoDeviceErrorKind.StartFailed, createFailure);
                    return;
                }

                InvalidateLocalCameraCapture();
#if STREAM_IOS_CAMERA_PAUSE_DEFERRAL
                UpdateCameraPublishing();
#endif
            }

            if (capture && !_driver.IsPlaying(_activeCamera))
            {
                InvalidateLocalCameraCapture();
                StartCameraCapture(allowDeferredStart);
                return;
            }

            if (!capture)
            {
                StopActiveCamera();
            }
        }

        // Callers replacing an existing _activeCamera own destroying the previous texture once replacement finishes.
        private bool TryCreateActiveCamera(CameraDeviceInfo device, VideoResolution resolution, int fps,
            out string failureReason)
        {
            WebCamTexture createdCamera;
            try
            {
                createdCamera = _driver.Create(device.Name, (int)resolution.Width, (int)resolution.Height, fps);
            }
            catch (Exception e)
            {
                Logs.Exception(e);
                _activeCamera = null;
                failureReason = $"Failed to create camera '{device.Name}': {e.Message}";
                return false;
            }

            if (createdCamera == null)
            {
                _activeCamera = null;
                failureReason = $"Failed to create camera '{device.Name}': driver returned null.";
                return false;
            }

            _activeCamera = createdCamera;
            failureReason = null;
            return true;
        }

        private void StartCameraCapture(bool allowDeferredStart = false)
        {
            var camera = _activeCamera;
            if (camera == null)
            {
                return;
            }

            var device = GetCurrentDeviceInfo(camera);
            try
            {
                _driver.Play(camera);
            }
            catch (Exception e)
            {
                Logs.Exception(e);
                if (!allowDeferredStart)
                {
                    FailCameraStart(device, VideoDeviceErrorKind.StartFailed,
                        $"Failed to start camera '{device.Name}': {e.Message}");
                }
                return;
            }

            bool isPlaying;
            try
            {
                isPlaying = _driver.IsPlaying(camera);
            }
            catch (Exception e)
            {
                Logs.Exception(e);
                if (!allowDeferredStart)
                {
                    FailCameraStart(device, VideoDeviceErrorKind.StartFailed,
                        $"Failed to query camera '{device.Name}' capture state: {e.Message}");
                }
                return;
            }

            if (!isPlaying)
            {
                if (!allowDeferredStart)
                {
                    FailCameraStart(device, VideoDeviceErrorKind.StartFailed,
                        $"Failed to start camera '{device.Name}': WebCamTexture.Play did not enter playing state.");
                }
                return;
            }

            Client.SetCameraInputSource(camera);

            if (!allowDeferredStart)
            {
                _isWaitingForCameraStart = true;
                _isCaptureActive = false;
                _cameraStartTimestamp = null;
            }
        }

        private void PollPendingCameraStart()
        {
            if (!_isWaitingForCameraStart)
            {
                return;
            }

            if (_activeCamera == null || !RtcSession.IsPublisherVideoPublished)
            {
                CancelPendingCameraStart();
                return;
            }

            bool isPlaying;
            bool didUpdate;
            try
            {
                isPlaying = _driver.IsPlaying(_activeCamera);
                didUpdate = isPlaying && _driver.DidUpdateThisFrame(_activeCamera);
            }
            catch (Exception e)
            {
                Logs.Exception(e);
                var device = GetCurrentDeviceInfo(_activeCamera);
                FailCameraStart(device, VideoDeviceErrorKind.StartFailed,
                    $"Failed to query camera '{device.Name}' capture state: {e.Message}");
                return;
            }

            if (!isPlaying)
            {
                var device = GetCurrentDeviceInfo(_activeCamera);
                FailCameraStart(device, VideoDeviceErrorKind.StartFailed,
                    $"Camera '{device.Name}' stopped before delivering a video frame.");
                return;
            }

            if (didUpdate)
            {
                _isWaitingForCameraStart = false;
                _cameraStartTimestamp = null;
                _isCaptureActive = true;
                return;
            }

            // Anchor the timeout on the first Update poll so a startup hitch or scene load between
            // StartCameraCapture and the next frame cannot expire the window before polling begins.
            var now = _driver.UnscaledTime;
            if (!_cameraStartTimestamp.HasValue)
            {
                _cameraStartTimestamp = now;
                return;
            }

            if (now - _cameraStartTimestamp.Value >= CameraStartTimeoutSeconds)
            {
                var timedOutDevice = GetCurrentDeviceInfo(_activeCamera);
                FailCameraStart(timedOutDevice, VideoDeviceErrorKind.StartTimedOut,
                    $"Timed out after {CameraStartTimeoutSeconds:0.##}s waiting for camera '{timedOutDevice.Name}' to deliver a video frame.");
            }
        }

        private void FailCameraStart(CameraDeviceInfo device, VideoDeviceErrorKind kind, string message)
        {
            Logs.Error($"[Video] {message}");
            _resumeCameraRecoveryPending = false;
            StopActiveCamera();
            IsEnabled = false;
            RaiseDeviceError(new VideoDeviceError(device, kind, message));
        }

        private void RaiseDeviceError(VideoDeviceError error)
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
                    ((VideoDeviceErrorHandler)subscriber).Invoke(error);
                }
                catch (Exception e)
                {
                    Logs.Exception(e);
                }
            }
        }

        private void StopActiveCamera()
        {
            CancelPendingCameraStart();
            if (_activeCamera == null)
            {
                return;
            }

            try
            {
                RtcSession.Publisher?.InvalidateVideoOrientation();
                _driver.Stop(_activeCamera);
            }
            catch (Exception e)
            {
                Logs.Exception(e);
            }
        }

        private void DestroyCamera(WebCamTexture camera)
        {
            if (camera == null)
            {
                return;
            }

            try
            {
                _driver.Destroy(camera);
            }
            catch (Exception e)
            {
                Logs.Exception(e);
            }
        }

        private void CancelPendingCameraStart()
        {
            _isWaitingForCameraStart = false;
            _isCaptureActive = false;
            _cameraStartTimestamp = null;
        }

        private CameraDeviceInfo GetCurrentDeviceInfo(WebCamTexture camera)
        {
            if (SelectedDevice.IsValid)
            {
                return SelectedDevice;
            }

            if (camera != null && !string.IsNullOrEmpty(camera.deviceName))
            {
                return new CameraDeviceInfo(camera.deviceName, false, this);
            }

            return SelectedDevice;
        }

        private static bool IsFrameBlack(IReadOnlyList<Color> frame1)
        {
            for (var i = 0; i < frame1.Count; i++)
            {
                //StreamTodo: perhaps check if the whole frame is same color. In one case a virtual camera was solid orange
                if (frame1[i] != Color.black)
                {
                    return false;
                }
            }

            return true;
        }

        private void OnPublisherVideoTrackIsEnabledChanged(bool isEnabled)
        {
            if (!RtcSession.IsPublisherVideoPublished)
            {
                _resumeCameraRecoveryPending = false;
            }

            if (!isEnabled)
            {
                // Stop capture before notifying listeners so handlers that hand off the camera
                // hardware on disable do not race with an active WebCamTexture.
                UpdateVideoHandling();
                IsEnabledChanged.SafeInvoke(false, Logs);
                return;
            }

            // IsEnabledChanged reports the requested state transition first; if capture startup fails
            // synchronously or times out later, FailCameraStart reverts IsEnabled to false (raising
            // IsEnabledChanged(false)) and then raises DeviceError.
            IsEnabledChanged.SafeInvoke(true, Logs);
            UpdateVideoHandling();
        }

        private void OnPublisherVideoTrackChanged()
            => UpdateVideoHandling(allowDeferredStart: _resumeCameraRecoveryPending);

        private void OnPublisherVideoSuspendedChanged()
        {
            if (!RtcSession.IsPublisherVideoPublished || (_activeCamera == null && !SelectedDevice.IsValid))
            {
                _resumeCameraRecoveryPending = false;
                UpdateVideoHandling();
                return;
            }

            CancelPendingCameraStart();
            // Neither time nor didUpdateThisFrame is trustworthy inside OnApplicationPause: both can still
            // describe the frame before backgrounding. The window starts on the first Update after resume.
            _resumeCameraWindowStart = null;
            _resumeCameraRestarted = false;
            _resumeCameraRecoveryPending = true;

            UpdateVideoHandling(allowDeferredStart: true);
            if (_activeCamera == null || !RtcSession.IsPublisherVideoPublished)
            {
                _resumeCameraRecoveryPending = false;
            }
        }

        protected override void OnUpdate()
        {
            if (_resumeCameraRecoveryPending)
            {
                PollResumeCameraRecovery();
                return;
            }

            PollPendingCameraStart();
        }

        private void PollResumeCameraRecovery()
        {
            if (_activeCamera == null || !RtcSession.IsPublisherVideoPublished)
            {
                _resumeCameraRecoveryPending = false;
                return;
            }

            if (!_driver.IsPlaying(_activeCamera))
            {
                try
                {
                    InvalidateLocalCameraCapture();
                    _driver.Play(_activeCamera);
                }
                catch (Exception e)
                {
                    Logs.Exception(e);
                }

                if (_driver.IsPlaying(_activeCamera) && RtcSession.VideoInput != _activeCamera)
                {
                    Client.SetCameraInputSource(_activeCamera);
                }
            }

            // didUpdateThisFrame is refreshed late in the frame, so on the first Update after resume
            // it can still be the stale value from before backgrounding.
            var now = _driver.UnscaledTime;
            if (!_resumeCameraWindowStart.HasValue)
            {
                _resumeCameraWindowStart = now;
                return;
            }

            if (_driver.IsPlaying(_activeCamera) && _driver.DidUpdateThisFrame(_activeCamera))
            {
                _resumeCameraRecoveryPending = false;
                _isWaitingForCameraStart = false;
                _isCaptureActive = true;
                return;
            }

            if (now - _resumeCameraWindowStart.Value < ResumeCameraRetryWindowSeconds)
            {
                return;
            }

            // Restart the same instance first to avoid recreating the camera texture and replacing
            // the publisher track unless a simple restart fails to deliver frames.
            if (!_resumeCameraRestarted)
            {
                _resumeCameraRestarted = true;
                _resumeCameraWindowStart = now;
                try
                {
                    _driver.Stop(_activeCamera);
                    InvalidateLocalCameraCapture();
                    _driver.Play(_activeCamera);
                }
                catch (Exception e)
                {
                    Logs.Exception(e);
                }
                return;
            }

            _resumeCameraRecoveryPending = false;
            TryReplaceCameraAfterUnsuspend();
        }

        /// <summary>
        /// Recreates the camera texture once when the resumed instance, restarted once, still failed to deliver
        /// frames within <see cref="ResumeCameraRetryWindowSeconds"/>. Keeps the previous instance if the
        /// replacement does not start, and fails capture with <see cref="DeviceError"/> if neither instance can play.
        /// </summary>
        private void TryReplaceCameraAfterUnsuspend()
        {
            var previous = _activeCamera;
            if (previous == null)
            {
                return;
            }

            if (_driver.IsPlaying(previous))
            {
                _driver.Stop(previous);
            }

            var device = GetCurrentDeviceInfo(previous);
            var deviceName = previous.deviceName;
            var width = previous.requestedWidth;
            var height = previous.requestedHeight;
            var fps = Mathf.RoundToInt(previous.requestedFPS);

            WebCamTexture replacement;
            try
            {
                replacement = _driver.Create(deviceName, width, height, fps);
            }
            catch (Exception e)
            {
                Logs.Exception(e);
                FailCameraStart(device, VideoDeviceErrorKind.StartFailed,
                    $"Failed to recreate camera '{device.Name}' after resume: {e.Message}");
                return;
            }

            if (replacement == null)
            {
                FailCameraStart(device, VideoDeviceErrorKind.StartFailed,
                    $"Failed to recreate camera '{device.Name}' after resume: driver returned null.");
                return;
            }

            var replacementStarted = false;
            try
            {
                _driver.Play(replacement);
                replacementStarted = _driver.IsPlaying(replacement);
            }
            catch (Exception e)
            {
                Logs.Exception(e);
            }

            if (!replacementStarted)
            {
                try
                {
                    _driver.Stop(replacement);
                }
                catch (Exception e)
                {
                    Logs.Exception(e);
                }

                _driver.Destroy(replacement);

                var previousStarted = false;
                try
                {
                    InvalidateLocalCameraCapture();
                    _driver.Play(previous);
                    previousStarted = _driver.IsPlaying(previous);
                }
                catch (Exception e)
                {
                    Logs.Exception(e);
                }

                if (!previousStarted)
                {
                    FailCameraStart(device, VideoDeviceErrorKind.StartFailed,
                        $"Failed to resume camera '{device.Name}' after suspension.");
                }
                else
                {
                    if (RtcSession.VideoInput != previous)
                    {
                        Client.SetCameraInputSource(previous);
                    }

                    _isWaitingForCameraStart = true;
                    _isCaptureActive = false;
                    _cameraStartTimestamp = null;
                }
                return;
            }

            // Assign before SetCameraInputSource. That call replaces the publisher track
            // synchronously, and the track-changed handler plays whichever camera is active.
            _activeCamera = replacement;
            Client.SetCameraInputSource(replacement);
            _driver.Destroy(previous);

            _isWaitingForCameraStart = true;
            _isCaptureActive = false;
            _cameraStartTimestamp = null;
        }

        internal interface ICameraCaptureDriver
        {
            float UnscaledTime { get; }
            bool IsPlaying(WebCamTexture camera);
            bool DidUpdateThisFrame(WebCamTexture camera);
            void Play(WebCamTexture camera);
            void Stop(WebCamTexture camera);
            WebCamTexture Create(string deviceName, int width, int height, int fps);
            void Destroy(WebCamTexture camera);
        }

        private sealed class DefaultCameraCaptureDriver : ICameraCaptureDriver
        {
            public static readonly DefaultCameraCaptureDriver Instance = new DefaultCameraCaptureDriver();

            public float UnscaledTime => Time.unscaledTime;

            public bool IsPlaying(WebCamTexture camera) => camera != null && camera.isPlaying;

            public bool DidUpdateThisFrame(WebCamTexture camera) => camera != null && camera.didUpdateThisFrame;

            public void Play(WebCamTexture camera) => camera.Play();

            public void Stop(WebCamTexture camera)
            {
                if (camera.isPlaying)
                {
                    camera.Stop();
                }
            }

            public WebCamTexture Create(string deviceName, int width, int height, int fps)
                => new WebCamTexture(deviceName, width, height, fps);

            public void Destroy(WebCamTexture camera)
            {
                if (camera != null)
                {
                    camera.SmartDestroy();
                }
            }
        }
    }
}
