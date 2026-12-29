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
        public override event DeviceEnabledChangeHandler IsEnabledChanged;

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
            }

            var invalidated = false;
            if (!keepPlayingSameCamera && _activeCamera != null && _driver.IsPlaying(_activeCamera))
            {
                _driver.Stop(_activeCamera);
                invalidated = true;
            }

            if (newInstanceNeeded)
            {
                _activeCamera = _driver.Create(device.Name, (int)requestedResolution.Width, (int)requestedResolution.Height, requestedFPS);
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

            if (RtcSession.IsPublisherVideoPublished && effectiveEnable && _activeCamera != null && !_driver.IsPlaying(_activeCamera))
            {
                //OnSetEnabled will not trigger because IsEnabled value didn't change
                if (!invalidated)
                {
                    InvalidateLocalCameraCapture();
                }

                _driver.Play(_activeCamera);
                Client.SetCameraInputSource(_activeCamera);
            }

#if STREAM_DEBUG_ENABLED && STREAM_LOG_BG_FILTER
            CameraOrientationDebug.Log(Logs, "camera.select",
                "device=" + device.Name + " front=" + device.IsFrontFacing + " enable=" + enable
                + " requested=" + requestedResolution.Width + "x" + requestedResolution.Height + "@" + requestedFPS
                + " | " + CameraOrientationDebug.DescribeWebCam(_activeCamera)
                + " | " + CameraOrientationDebug.DescribeScreen());
#endif

            SetEnabled(enable);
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
        private Stopwatch _stopwatch;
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

        private void UpdateVideoHandling()
        {
#if STREAM_IOS_CAMERA_PAUSE_DEFERRAL
            UpdateCameraPublishing();
#endif
            if (_activeCamera == null)
            {
                return;
            }
            
            var capture = RtcSession.IsPublisherVideoPublished;
            if (capture && !_driver.IsPlaying(_activeCamera))
            {
                InvalidateLocalCameraCapture();
                _driver.Play(_activeCamera);
                Client.SetCameraInputSource(_activeCamera);
            }

            if (!capture)
            {
                RtcSession.Publisher?.InvalidateVideoOrientation();
                _driver.Stop(_activeCamera);
            }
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

            UpdateVideoHandling();
            IsEnabledChanged.SafeInvoke(isEnabled, Logs);
        }

        private void OnPublisherVideoTrackChanged() => UpdateVideoHandling();

        private void OnPublisherVideoSuspendedChanged()
        {
            if (_activeCamera == null || !RtcSession.IsPublisherVideoPublished)
            {
                _resumeCameraRecoveryPending = false;
                UpdateVideoHandling();
                return;
            }

            UpdateVideoHandling();

            // Neither time nor didUpdateThisFrame is trustworthy inside OnApplicationPause: both can still
            // describe the frame before backgrounding. The window starts on the first Update after resume.
            _resumeCameraWindowStart = null;
            _resumeCameraRestarted = false;
            _resumeCameraRecoveryPending = true;
        }

        protected override void OnUpdate()
        {
            if (!_resumeCameraRecoveryPending)
            {
                return;
            }

            if (_activeCamera == null || !RtcSession.IsPublisherVideoPublished)
            {
                _resumeCameraRecoveryPending = false;
                return;
            }

            if (!_driver.IsPlaying(_activeCamera))
            {
                InvalidateLocalCameraCapture();
                _driver.Play(_activeCamera);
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
                _driver.Stop(_activeCamera);
                InvalidateLocalCameraCapture();
                _driver.Play(_activeCamera);
                return;
            }

            _resumeCameraRecoveryPending = false;
            TryReplaceCameraAfterUnsuspend();
        }

        /// <summary>
        /// Recreates the camera texture once when the resumed instance, restarted once, still failed to deliver
        /// frames within <see cref="ResumeCameraRetryWindowSeconds"/>. Keeps the previous instance if the
        /// replacement does not start.
        /// </summary>
        private void TryReplaceCameraAfterUnsuspend()
        {
            var previous = _activeCamera;
            if (_driver.IsPlaying(previous))
            {
                _driver.Stop(previous);
            }

            var deviceName = previous.deviceName;
            var width = previous.requestedWidth;
            var height = previous.requestedHeight;
            var fps = Mathf.RoundToInt(previous.requestedFPS);
            var replacement = _driver.Create(deviceName, width, height, fps);
            _driver.Play(replacement);
            if (!_driver.IsPlaying(replacement))
            {
                _driver.Stop(replacement);
                _driver.Destroy(replacement);
                InvalidateLocalCameraCapture();
                _driver.Play(previous);
                return;
            }

            // Assign before SetCameraInputSource. That call replaces the publisher track
            // synchronously, and the track-changed handler plays whichever camera is active.
            _activeCamera = replacement;
            Client.SetCameraInputSource(replacement);
            _driver.Destroy(previous);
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
