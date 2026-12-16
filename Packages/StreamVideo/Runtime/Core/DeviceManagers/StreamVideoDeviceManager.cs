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
        public bool HasCapturePermission => CapturePermissionRequests.HasPermission(CapturePermissionKind.Camera);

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

            // A new selection owns the camera. A pending resume replacement must not overwrite it.
            _resumeCameraRetryPending = false;
            
            var deviceChanged = SelectedDevice != device;
            var newInstanceNeeded = IsNewInstanceNeeded(device, requestedResolution);
            
            if (_activeCamera != null && _activeCamera.isPlaying)
            {
                _activeCamera.Stop();
            }

            if (newInstanceNeeded)
            {
                _activeCamera = new WebCamTexture(device.Name, (int)requestedResolution.Width, (int)requestedResolution.Height, requestedFPS);
                SelectedDevice = device;
            }
            else
            {
                if (deviceChanged)
                {
                    _activeCamera.deviceName = device.Name;
                    SelectedDevice = device;
                }
            }
            
            if (RtcSession.IsPublisherVideoPublished && enable && _activeCamera != null && !_activeCamera.isPlaying)
            {
                //OnSetEnabled will not trigger because IsEnabled value didn't change
                _activeCamera.Play();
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

        //StreamTodo: better to not expose this and make fake tracks for local user. This way every participant is processed exactly the same
        /// <summary>
        /// Get the instance of <see cref="WebCamTexture"/> for the selected device. This is useful if you want to 
        ///
        /// This can change whenever a selected device is changed. Subscribe to <see cref="DeviceManagerBase{TDeviceInfo}.SelectedDeviceChanged"/> to get notified when the selected device changes.
        /// </summary>
        public WebCamTexture GetSelectedDeviceWebCamTexture() => _activeCamera;

        public Texture GetLocalPreviewTexture() => RtcSession.LocalPreview.GetOrCreate();

        internal StreamVideoDeviceManager(RtcSession rtcSession, IInternalStreamVideoClient client, ILogs logs,
            Func<float> unscaledTime = null,
            Func<string, int, int, int, IResumeCameraCapture> createResumeCamera = null,
            Action<WebCamTexture> releaseCamera = null)
            : base(rtcSession, client, logs)
        {
            _unscaledTime = unscaledTime ?? (() => Time.unscaledTime);
            _createResumeCamera = createResumeCamera ?? CreateWebCamResumeCamera;
            _releaseCamera = releaseCamera ?? (texture => Object.Destroy(texture));
            RtcSession.PublisherVideoTrackIsEnabledChanged += OnPublisherVideoTrackIsEnabledChanged;
            RtcSession.PublisherVideoTrackChanged += OnPublisherVideoTrackChanged;
            RtcSession.PublisherVideoSuspendedChanged += OnPublisherVideoSuspendedChanged;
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

        protected override void OnDisposing()
        {
            RtcSession.PublisherVideoTrackIsEnabledChanged -= OnPublisherVideoTrackIsEnabledChanged;
            RtcSession.PublisherVideoTrackChanged -= OnPublisherVideoTrackChanged;
            RtcSession.PublisherVideoSuspendedChanged -= OnPublisherVideoSuspendedChanged;

            
            _resumeCameraRetryPending = false;
            if (_activeCamera != null)
            {
                ReleaseCamera(_activeCamera);
                _activeCamera = null;
            }
            
            base.OnDisposing();
        }

        internal const float ResumeCameraRetryWindowSeconds = 2f;

        private WebCamTexture _activeCamera;
        private Stopwatch _stopwatch;
        private readonly Func<float> _unscaledTime;
        private readonly Func<string, int, int, int, IResumeCameraCapture> _createResumeCamera;
        private readonly Action<WebCamTexture> _releaseCamera;
        private bool _resumeCameraRetryPending;
        private float _resumeCameraUnsuspendTime;

        private bool IsNewInstanceNeeded(CameraDeviceInfo device, VideoResolution resolution, int fps = 30)
        {
            return _activeCamera == null || _activeCamera.requestedWidth != resolution.Width ||
                   _activeCamera.requestedHeight != resolution.Height ||
                   Mathf.Abs(_activeCamera.requestedFPS - fps) < 0.01f;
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
        
        private void UpdateVideoHandling()
        {
            if (_activeCamera == null)
            {
                return;
            }
            
            var capture = RtcSession.IsPublisherVideoPublished;
            if (capture && !_activeCamera.isPlaying)
            {
                _activeCamera.Play();
                Client.SetCameraInputSource(_activeCamera);
            }

            if (!capture)
            {
                _activeCamera.Stop();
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
                _resumeCameraRetryPending = false;
            }

            UpdateVideoHandling();
            IsEnabledChanged.SafeInvoke(isEnabled, Logs);
        }

        private void OnPublisherVideoTrackChanged() => UpdateVideoHandling();

        private void OnPublisherVideoSuspendedChanged()
        {
            if (!RtcSession.IsPublisherVideoPublished)
            {
                _resumeCameraRetryPending = false;
                UpdateVideoHandling();
                return;
            }

            // Same-instance Play never raises VideoInputChanged, so the publisher track stays on the
            // camera the OS stopped. Allocate a new texture and let that path replace the track.
            _resumeCameraUnsuspendTime = _unscaledTime();
            _resumeCameraRetryPending = false;
            if (!TryReplaceCameraAfterUnsuspend())
            {
                _resumeCameraRetryPending = true;
            }
        }

        protected override void OnUpdate()
        {
            if (!_resumeCameraRetryPending)
            {
                return;
            }

            var windowExpired = _unscaledTime() - _resumeCameraUnsuspendTime > ResumeCameraRetryWindowSeconds;
            _resumeCameraRetryPending = false;
            if (windowExpired || !TryReplaceCameraAfterUnsuspend())
            {
                // The new camera never started. Play the one still assigned.
                UpdateVideoHandling();
            }
        }

        /// <summary>
        /// Returns false only when a new camera was created and did not start, so one later
        /// <see cref="OnUpdate"/> may try again.
        /// </summary>
        private bool TryReplaceCameraAfterUnsuspend()
        {
            if (_activeCamera == null || !RtcSession.IsPublisherVideoPublished)
            {
                return true;
            }

            var deviceName = _activeCamera.deviceName;
            var width = _activeCamera.requestedWidth;
            var height = _activeCamera.requestedHeight;
            var fps = Mathf.RoundToInt(_activeCamera.requestedFPS);
            var candidate = _createResumeCamera(deviceName, width, height, fps);
            candidate.Play();
            if (!candidate.IsPlaying)
            {
                candidate.Stop();
                candidate.Destroy();
                return false;
            }

            var previous = _activeCamera;
            // Assign before SetCameraInputSource. That call replaces the publisher track
            // synchronously, and the track-changed handler plays whatever camera is active.
            _activeCamera = candidate.Texture;
            Client.SetCameraInputSource(candidate.Texture);
            // Stop even when isPlaying is already false. Suspend stopped it, and Stop is safe to repeat.
            previous.Stop();
            _releaseCamera(previous);
            return true;
        }

        private void ReleaseCamera(WebCamTexture camera)
        {
            if (camera == null)
            {
                return;
            }

            if (camera.isPlaying)
            {
                camera.Stop();
            }

            _releaseCamera(camera);
        }

        private static IResumeCameraCapture CreateWebCamResumeCamera(string deviceName, int width, int height, int fps)
            => new WebCamResumeCameraCapture(deviceName, width, height, fps);

        internal interface IResumeCameraCapture
        {
            WebCamTexture Texture { get; }
            bool IsPlaying { get; }
            void Play();
            void Stop();
            void Destroy();
        }

        private sealed class WebCamResumeCameraCapture : IResumeCameraCapture
        {
            public WebCamResumeCameraCapture(string deviceName, int width, int height, int fps)
            {
                Texture = new WebCamTexture(deviceName, width, height, fps);
            }

            public WebCamTexture Texture { get; }

            public bool IsPlaying => Texture.isPlaying;

            public void Play() => Texture.Play();

            public void Stop()
            {
                if (Texture.isPlaying)
                {
                    Texture.Stop();
                }
            }

            public void Destroy()
            {
                Stop();
                Object.Destroy(Texture);
            }
        }
    }
}
