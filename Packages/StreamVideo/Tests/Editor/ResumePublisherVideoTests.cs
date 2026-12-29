#if STREAM_TESTS_ENABLED
using System.Collections.Generic;
using NSubstitute;
using NUnit.Framework;
using StreamVideo.Core;
using StreamVideo.Core.Configs;
using StreamVideo.Core.DeviceManagers;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Core.LowLevelClient.WebSockets;
using StreamVideo.Libs.Logs;
using StreamVideo.Libs.NetworkMonitors;
using StreamVideo.Libs.Serialization;
using StreamVideo.Libs.Time;
using UnityEngine;
using Object = UnityEngine.Object;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for <see cref="StreamVideoDeviceManager"/> recovering camera capture after video suspension clears.
    /// </summary>
    internal sealed class ResumePublisherVideoTests
    {
        [SetUp]
        public void SetUp()
        {
            _order = new List<string>();
            _driver = new FakeCameraCaptureDriver(_order);
            _activeDuringAssign = new List<WebCamTexture>();
            _logs = Substitute.For<ILogs>();
            _client = Substitute.For<IInternalStreamVideoClient>();

            var sfuFactory = Substitute.For<ISfuWebSocketFactory>();
            sfuFactory.Create().Returns(Substitute.For<ISfuWebSocket>());

            _rtcSession = new RtcSession(
                sfuWebSocketFactory: sfuFactory,
                httpClientFactory: _ => null,
                logs: _logs,
                serializer: Substitute.For<ISerializer>(),
                timeService: Substitute.For<ITimeService>(),
                lowLevelClient: null,
                config: new StreamClientConfig(),
                networkMonitor: Substitute.For<INetworkMonitor>());

            _manager = new StreamVideoDeviceManager(_rtcSession, _client, _logs, _driver);

            _client.When(client => client.SetCameraInputSource(Arg.Any<WebCamTexture>()))
                .Do(callInfo =>
                {
                    var texture = callInfo.Arg<WebCamTexture>();
                    _activeDuringAssign.Add(_manager.GetSelectedDeviceWebCamTexture());
                    _order.Add("assign");
                    _rtcSession.VideoInput = texture;
                });
        }

        [TearDown]
        public void TearDown()
        {
            _manager?.Dispose();
            _rtcSession?.Dispose();
            _driver?.DisposeAll();
        }

        [Test]
        public void When_unsuspend_and_existing_camera_delivers_frame_expect_same_texture_kept_without_replacement()
        {
            PublishVideo();
            var camera = InstallPlayingCamera();

            Suspend();

            Assert.That(_driver.IsPlaying(camera), Is.False,
                "Suspending video stops the active camera.");
            Assert.That(_driver.Created, Is.Empty,
                "Suspending video does not allocate a replacement camera.");

            Resume();

            Assert.That(_driver.IsPlaying(camera), Is.True,
                "Clearing suspension plays the existing camera instance.");
            Assert.That(_manager.GetSelectedDeviceWebCamTexture(), Is.SameAs(camera),
                "The existing WebCamTexture instance stays selected on resume.");

            UpdateAt(0f);
            _driver.SetDidUpdateThisFrame(camera, true);
            UpdateAt(0.2f);
            var playCountAfterFrame = _driver.GetPlayCount(camera);

            UpdateAt(Window);
            UpdateAt(2 * Window);
            UpdateAt(3 * Window);

            Assert.That(_driver.GetPlayCount(camera), Is.EqualTo(playCountAfterFrame),
                "A camera that delivers frames is not restarted.");
            Assert.That(_driver.Created, Is.Empty,
                "A camera that resumes and delivers frames is not replaced.");
            Assert.That(_driver.Destroyed, Is.Empty,
                "The resumed camera is not destroyed.");
            Assert.That(_manager.GetSelectedDeviceWebCamTexture(), Is.SameAs(camera),
                "GetSelectedDeviceWebCamTexture keeps returning the original instance.");
            _client.Received(1).SetCameraInputSource(camera);
        }

        [Test]
        public void When_unsuspend_play_fails_initially_then_starts_on_update_expect_same_texture_kept()
        {
            PublishVideo();
            var camera = InstallPlayingCamera();
            Suspend();

            _driver.NextPlaySucceeds = false;
            Resume();

            Assert.That(_driver.IsPlaying(camera), Is.False,
                "Precondition: Play inside OnApplicationPause failed while unlock was still in progress.");
            var playCountAfterResume = _driver.GetPlayCount(camera);

            _driver.NextPlaySucceeds = true;
            _driver.SetDidUpdateThisFrame(camera, true);
            UpdateAt(0.5f);

            Assert.That(_driver.GetPlayCount(camera), Is.EqualTo(playCountAfterResume + 1),
                "OnUpdate retries Play on the existing camera when the initial resume Play did not start it.");
            Assert.That(_driver.IsPlaying(camera), Is.True,
                "The retry starts the existing camera.");

            UpdateAt(3 * Window);

            Assert.That(_driver.Created, Is.Empty,
                "Once the existing camera starts and delivers a frame, no replacement is created.");
            Assert.That(_manager.GetSelectedDeviceWebCamTexture(), Is.SameAs(camera),
                "The existing camera texture is preserved.");
        }

        [Test]
        public void When_publisher_video_track_changes_during_resume_recovery_expect_camera_not_disabled_and_recovers_on_update()
        {
            var errors = new List<VideoDeviceError>();
            _manager.DeviceError += error => errors.Add(error);

            PublishVideo();
            var camera = InstallPlayingCamera();
            Suspend();

            _driver.NextPlaySucceeds = false;
            Resume();

            Assert.That(_driver.IsPlaying(camera), Is.False,
                "Precondition: Play inside OnApplicationPause failed while unlock was still in progress.");
            Assert.That(_manager.IsEnabled, Is.True,
                "Precondition: deferred resume start must keep IsEnabled true.");

            _rtcSession.OnPublisherVideoTrackChanged(null);

            Assert.That(_manager.IsEnabled, Is.True,
                "A publisher video track change during resume recovery must not disable the recovering camera.");
            Assert.That(errors, Is.Empty,
                "A publisher video track change during resume recovery must not raise a premature DeviceError.");

            _driver.NextPlaySucceeds = true;
            _driver.SetDidUpdateThisFrame(camera, true);
            UpdateAt(0.5f);
            UpdateAt(0.7f);

            Assert.That(_driver.IsPlaying(camera), Is.True,
                "Resume recovery must retry and start the existing camera on Update.");
            Assert.That(_manager.IsEnabled, Is.True,
                "Camera must stay enabled after resume recovery succeeds.");
            Assert.That(_manager.IsWaitingForCameraStart, Is.False,
                "Pending start must not remain active after resume recovery finishes.");
            Assert.That(_manager.IsCaptureActive, Is.True,
                "Capture must be active once resume recovery observes a frame.");
            Assert.That(errors, Is.Empty,
                "No DeviceError should be raised when resume recovery succeeds.");
        }

        [Test]
        public void When_publisher_video_track_changes_and_starts_camera_during_resume_recovery_expect_no_stale_pending_start()
        {
            var errors = new List<VideoDeviceError>();
            _manager.DeviceError += error => errors.Add(error);

            PublishVideo();
            var camera = InstallPlayingCamera();
            Suspend();

            _driver.NextPlaySucceeds = false;
            Resume();

            _driver.NextPlaySucceeds = true;
            _rtcSession.OnPublisherVideoTrackChanged(null);

            Assert.That(_driver.IsPlaying(camera), Is.True,
                "Track change during resume recovery should start the camera when Play succeeds.");
            Assert.That(_manager.IsWaitingForCameraStart, Is.False,
                "Track change during resume recovery must not arm a separate pending-start timer.");

            UpdateAt(0f);
            _driver.SetDidUpdateThisFrame(camera, true);
            UpdateAt(0.2f);

            _driver.SetDidUpdateThisFrame(camera, false);
            UpdateAt(StreamVideoDeviceManager.CameraStartTimeoutSeconds + 2f);

            Assert.That(_manager.IsEnabled, Is.True,
                "Camera must stay enabled after resume recovery completes without timing out later.");
            Assert.That(_manager.IsWaitingForCameraStart, Is.False,
                "Pending start must stay false after resume recovery completes.");
            Assert.That(_manager.IsCaptureActive, Is.True,
                "Capture must stay active after resume recovery completes.");
            Assert.That(errors, Is.Empty,
                "No DeviceError should fire after resume recovery succeeds.");
        }

        [Test]
        public void When_frame_flag_is_stale_through_resume_and_first_update_expect_same_texture_restarted()
        {
            PublishVideo();
            var camera = InstallPlayingCamera();
            _driver.SetDidUpdateThisFrame(camera, true);
            Suspend();
            Resume();
            var playCountAfterResume = _driver.GetPlayCount(camera);

            UpdateAt(0f);
            _driver.SetDidUpdateThisFrame(camera, false);
            UpdateAt(Window - 0.1f);

            Assert.That(_driver.GetPlayCount(camera), Is.EqualTo(playCountAfterResume),
                "Inside the window, Update waits for the playing camera instead of restarting it.");

            UpdateAt(Window);

            Assert.That(_driver.GetPlayCount(camera), Is.EqualTo(playCountAfterResume + 1),
                "A frame flag left over from before the pause, seen in the pause callback and the first Update, "
                + "does not cancel recovery, so the camera is restarted when no new frame arrives.");
            Assert.That(_manager.GetSelectedDeviceWebCamTexture(), Is.SameAs(camera),
                "The restart keeps the existing texture selected.");
        }

        [Test]
        public void When_first_update_comes_long_after_resume_callback_expect_window_to_start_on_first_update()
        {
            PublishVideo();
            var camera = InstallPlayingCamera();
            Suspend();
            _driver.SetDidUpdateThisFrame(camera, false);
            _driver.UnscaledTime = 0f;
            Resume();
            var playCountAfterResume = _driver.GetPlayCount(camera);

            UpdateAt(100f);
            UpdateAt(100f + Window - 0.1f);

            Assert.That(_driver.GetPlayCount(camera), Is.EqualTo(playCountAfterResume),
                "Time read in the pause callback does not count toward the window, so the camera is not restarted yet.");
            Assert.That(_driver.Created, Is.Empty,
                "Time read in the pause callback does not count toward the window, so no replacement is created.");
            Assert.That(_manager.GetSelectedDeviceWebCamTexture(), Is.SameAs(camera),
                "The existing camera stays selected while the window runs.");
        }

        [Test]
        public void When_camera_delivers_no_frames_within_window_expect_same_texture_restarted_once()
        {
            PublishVideo();
            var camera = InstallPlayingCamera();
            Suspend();
            _driver.SetDidUpdateThisFrame(camera, false);
            Resume();
            var playCountAfterResume = _driver.GetPlayCount(camera);

            UpdateAt(0f);
            UpdateAt(Window - 0.1f);

            Assert.That(_driver.GetPlayCount(camera), Is.EqualTo(playCountAfterResume),
                "Inside the window, Update waits for the playing camera instead of restarting it.");

            UpdateAt(Window);

            Assert.That(_driver.GetPlayCount(camera), Is.EqualTo(playCountAfterResume + 1),
                "When no frame arrives within the window, the same camera is restarted once.");
            Assert.That(_driver.IsPlaying(camera), Is.True,
                "The restarted camera is playing.");
            Assert.That(_driver.Created, Is.Empty,
                "The restart does not allocate a replacement texture.");
            Assert.That(_manager.GetSelectedDeviceWebCamTexture(), Is.SameAs(camera),
                "The restart keeps the existing texture selected.");

            _driver.SetDidUpdateThisFrame(camera, true);
            UpdateAt(Window + 0.1f);
            UpdateAt(3 * Window);

            Assert.That(_driver.GetPlayCount(camera), Is.EqualTo(playCountAfterResume + 1),
                "A restarted camera that delivers frames is not restarted again.");
            Assert.That(_driver.Created, Is.Empty,
                "A restarted camera that delivers frames is not replaced.");
            Assert.That(_driver.Destroyed, Is.Empty,
                "A restarted camera that delivers frames is not destroyed.");
        }

        [Test]
        public void When_restarted_camera_delivers_no_frames_expect_new_texture_assigned_after_second_window()
        {
            PublishVideo();
            var previous = InstallPlayingCamera();
            var deviceName = previous.deviceName;
            var width = previous.requestedWidth;
            var height = previous.requestedHeight;
            var fps = Mathf.RoundToInt(previous.requestedFPS);

            Suspend();
            _driver.SetDidUpdateThisFrame(previous, false);
            Resume();
            _order.Clear();
            _activeDuringAssign.Clear();

            UpdateAt(0f);
            UpdateAt(Window);
            UpdateAt(2 * Window - 0.1f);

            Assert.That(_driver.Created, Is.Empty,
                "Before the window after the restart expires, Update waits for the restarted camera.");
            Assert.That(_manager.GetSelectedDeviceWebCamTexture(), Is.SameAs(previous),
                "The existing camera remains active while the window after the restart runs.");

            UpdateAt(2 * Window);

            Assert.That(_driver.Created, Has.Count.EqualTo(1),
                "When the restarted camera delivers no frame within the window, one replacement texture is allocated.");
            var created = _driver.Created[0];
            Assert.That(created.DeviceName, Is.EqualTo(deviceName),
                "The replacement camera uses the stalled camera's device name.");
            Assert.That(created.Width, Is.EqualTo(width),
                "The replacement camera uses the stalled camera's requested width.");
            Assert.That(created.Height, Is.EqualTo(height),
                "The replacement camera uses the stalled camera's requested height.");
            Assert.That(created.Fps, Is.EqualTo(fps),
                "The replacement camera uses the stalled camera's requested FPS.");
            Assert.That(_driver.IsPlaying(created.Texture), Is.True,
                "The replacement camera is started before being assigned.");
            Assert.That(_manager.GetSelectedDeviceWebCamTexture(), Is.SameAs(created.Texture),
                "The playing replacement becomes the active camera.");
            Assert.That(_activeDuringAssign, Is.EqualTo(new[] { created.Texture }),
                "The replacement is assigned to _activeCamera before SetCameraInputSource runs, preventing re-entrant overwrite.");
            Assert.That(_rtcSession.VideoInput, Is.SameAs(created.Texture),
                "RtcSession.VideoInput receives the replacement texture.");
            Assert.That(_order, Is.EqualTo(new[] { "assign", "destroy" }),
                "The replacement camera is assigned before the previous texture is destroyed.");
            Assert.That(_driver.Destroyed, Is.EqualTo(new[] { previous }),
                "The stalled camera is destroyed after the replacement is assigned.");

            UpdateAt(3 * Window);
            UpdateAt(4 * Window);

            Assert.That(_driver.Created, Has.Count.EqualTo(1),
                "Later Updates do not allocate another replacement camera.");
        }

        [Test]
        public void When_fallback_replacement_camera_fails_to_start_expect_previous_texture_kept_and_played()
        {
            var errors = new List<VideoDeviceError>();
            _manager.DeviceError += error => errors.Add(error);

            PublishVideo();
            var previous = InstallPlayingCamera();
            Suspend();
            _driver.SetDidUpdateThisFrame(previous, false);
            Resume();
            UpdateAt(0f);
            UpdateAt(Window);
            _client.ClearReceivedCalls();

            _driver.FailNextPlayCount = 1;
            UpdateAt(2 * Window);

            Assert.That(_driver.Created, Has.Count.EqualTo(1),
                "The fallback allocates one candidate camera after the window following the restart expires.");
            var failedCandidate = _driver.Created[0].Texture;
            Assert.That(_driver.Destroyed, Is.EqualTo(new[] { failedCandidate }),
                "A replacement camera that fails to start is destroyed.");
            Assert.That(_driver.Destroyed, Has.No.Member(previous),
                "The previous camera is kept as fallback when the replacement fails to start.");
            Assert.That(_manager.GetSelectedDeviceWebCamTexture(), Is.SameAs(previous),
                "The previous camera remains the selected texture when replacement fails.");
            Assert.That(_driver.IsPlaying(previous), Is.True,
                "The previous camera must be played as fallback when the replacement fails to start.");
            Assert.That(_manager.IsEnabled, Is.True,
                "IsEnabled must stay true while the fallback previous camera is still playing.");
            Assert.That(_manager.IsWaitingForCameraStart, Is.True,
                "Fallback to the previous camera must monitor for a first frame instead of staying stuck silently.");
            Assert.That(errors, Is.Empty,
                "No DeviceError should be raised while the fallback previous camera is still within its start window.");
            _client.DidNotReceive().SetCameraInputSource(Arg.Any<WebCamTexture>());

            UpdateAt(3 * Window);
            UpdateAt(4 * Window);

            Assert.That(_driver.Created, Has.Count.EqualTo(1),
                "Fallback replacement is attempted at most once per resume.");
        }

        [Test]
        public void When_fallback_replacement_and_previous_camera_fail_to_start_expect_disabled_and_device_error_raised()
        {
            var errors = new List<VideoDeviceError>();
            _manager.DeviceError += error => errors.Add(error);

            PublishVideo();
            var previous = InstallPlayingCamera();
            Suspend();
            _driver.SetDidUpdateThisFrame(previous, false);
            Resume();
            UpdateAt(0f);
            UpdateAt(Window);

            _driver.NextPlaySucceeds = false;
            UpdateAt(2 * Window);

            Assert.That(_manager.IsEnabled, Is.False,
                "IsEnabled must revert to false when both replacement and fallback camera fail to play on resume.");
            Assert.That(errors.Count, Is.EqualTo(1),
                "Exactly one DeviceError must be raised when resume recovery fails completely.");
            Assert.That(errors[0].Kind, Is.EqualTo(VideoDeviceErrorKind.StartFailed),
                "Complete resume failure must report VideoDeviceErrorKind.StartFailed.");
            Assert.That(errors[0].Device.Name, Is.EqualTo(previous.deviceName),
                "VideoDeviceError must identify the camera that failed to resume.");
        }

        [Test]
        public void When_unsuspend_while_video_is_disabled_expect_camera_not_played_or_replaced()
        {
            var camera = InstallPlayingCamera();
            _driver.Stop(camera);
            var playCountBefore = _driver.GetPlayCount(camera);

            Suspend();
            Resume();
            UpdateAt(0f);
            UpdateAt(Window);
            UpdateAt(2 * Window);

            Assert.That(_rtcSession.IsPublisherVideoPublished, Is.False,
                "A camera the user had turned off stays unpublished across pause.");
            Assert.That(_driver.GetPlayCount(camera), Is.EqualTo(playCountBefore),
                "Resume does not play the camera when video is disabled.");
            Assert.That(_driver.Created, Is.Empty,
                "Resume does not allocate a replacement camera when video is disabled.");
            Assert.That(_manager.GetSelectedDeviceWebCamTexture(), Is.SameAs(camera),
                "The existing camera stays in place when video is disabled.");
            _client.DidNotReceive().SetCameraInputSource(Arg.Any<WebCamTexture>());
        }

        [Test]
        public void When_paused_again_before_window_expires_expect_no_restart_or_replacement_camera()
        {
            PublishVideo();
            var previous = InstallPlayingCamera();
            Suspend();
            _driver.SetDidUpdateThisFrame(previous, false);
            Resume();
            UpdateAt(0f);

            _driver.UnscaledTime = 1f;
            Suspend();

            UpdateAt(Window);
            UpdateAt(2 * Window);

            Assert.That(_driver.Created, Is.Empty,
                "Pausing again cancels the pending resume recovery.");
            Assert.That(_driver.IsPlaying(previous), Is.False,
                "The camera is not restarted while suspended.");
            Assert.That(_manager.GetSelectedDeviceWebCamTexture(), Is.SameAs(previous),
                "The existing camera stays selected.");
        }

        [Test]
        public void When_video_disabled_before_window_expires_expect_no_restart_or_replacement_camera()
        {
            PublishVideo();
            var previous = InstallPlayingCamera();
            Suspend();
            _driver.SetDidUpdateThisFrame(previous, false);
            Resume();
            UpdateAt(0f);
            var playCountBeforeDisable = _driver.GetPlayCount(previous);

            _driver.UnscaledTime = 1f;
            _rtcSession.TrySetPublisherVideoTrackEnabled(false);

            UpdateAt(Window);
            UpdateAt(2 * Window);

            Assert.That(_driver.GetPlayCount(previous), Is.EqualTo(playCountBeforeDisable),
                "Disabling video cancels the pending restart.");
            Assert.That(_driver.Created, Is.Empty,
                "Disabling video cancels the pending resume recovery.");
            Assert.That(_rtcSession.IsPublisherVideoPublished, Is.False,
                "Video remains unpublished after the user disables it.");
            Assert.That(_manager.GetSelectedDeviceWebCamTexture(), Is.SameAs(previous),
                "Disabling video keeps the current camera reference without replacing it.");
        }

        [Test]
        public void When_device_selected_before_window_expires_expect_no_restart_or_replacement_camera()
        {
            PublishVideo();
            var previous = InstallPlayingCamera();
            Suspend();
            _driver.SetDidUpdateThisFrame(previous, false);
            Resume();
            UpdateAt(0f);

            var device = new CameraDeviceInfo("Rear Camera", false, _manager);
            _driver.UnscaledTime = 1f;
            _manager.SelectDevice(device, enable: true);
            var chosen = _manager.GetSelectedDeviceWebCamTexture();
            var chosenPlayCount = _driver.GetPlayCount(chosen);

            Assert.That(_driver.Created, Has.Count.EqualTo(1),
                "SelectDevice creates one texture for the newly chosen device.");

            UpdateAt(Window);
            UpdateAt(2 * Window);
            UpdateAt(3 * Window);

            Assert.That(_driver.GetPlayCount(chosen), Is.EqualTo(chosenPlayCount),
                "Selecting a device cancels the pending resume restart.");
            Assert.That(_driver.Created, Has.Count.EqualTo(1),
                "Selecting a device cancels the pending resume fallback so Update does not allocate another texture.");
            Assert.That(chosen.deviceName, Is.EqualTo(device.Name),
                "SelectDevice installs a camera for the device the user chose.");
            Assert.That(_manager.GetSelectedDeviceWebCamTexture(), Is.SameAs(chosen),
                "A later Update must not overwrite the camera the user selected.");
        }

        [Test]
        public void When_same_playing_device_reselected_before_window_expires_expect_resume_recovery_remains_armed()
        {
            var front = new CameraDeviceInfo("Front Camera", true, _manager);
            _manager.SelectDevice(front, VideoResolution.Res_720p, enable: true, requestedFPS: 30);
            var camera = _manager.GetSelectedDeviceWebCamTexture();

            Suspend();
            _driver.SetDidUpdateThisFrame(camera, false);
            Resume();
            var playCountAfterResume = _driver.GetPlayCount(camera);
            var createdCountAfterResume = _driver.Created.Count;

            UpdateAt(0f);

            // Re-selecting the same already-playing device must neither restart capture immediately
            // nor cancel the pending resume recovery for a stalled camera.
            _driver.UnscaledTime = 1f;
            _manager.SelectDevice(front, VideoResolution.Res_720p, enable: true, requestedFPS: 30);

            Assert.That(_driver.GetPlayCount(camera), Is.EqualTo(playCountAfterResume),
                "Re-selecting the same playing device must not immediately restart capture.");
            Assert.That(_driver.Created.Count, Is.EqualTo(createdCountAfterResume),
                "Re-selecting the same playing device must not allocate a replacement camera.");

            // Because the resumed camera is still delivering no frames, recovery must still restart it at Window.
            UpdateAt(Window);
            Assert.That(_driver.GetPlayCount(camera), Is.EqualTo(playCountAfterResume + 1),
                "Pending resume recovery must remain armed after a no-op re-selection and restart the stalled camera.");

            // And replace it after the second window if it still produces no frames.
            UpdateAt(2 * Window);
            Assert.That(_driver.Created.Count, Is.EqualTo(createdCountAfterResume + 1),
                "Pending resume recovery must still replace a camera that remains stalled after restart.");
            Assert.That(_manager.GetSelectedDeviceWebCamTexture(), Is.Not.SameAs(camera),
                "Replacement camera must take over after the stalled camera fails to recover.");
        }

        private void PublishVideo() => _rtcSession.TrySetPublisherVideoTrackEnabled(true);

        private void Suspend() => _rtcSession.SetPublisherVideoSuspended(true);

        private void Resume() => _rtcSession.SetPublisherVideoSuspended(false);

        private void UpdateAt(float unscaledTime)
        {
            _driver.UnscaledTime = unscaledTime;
            _manager.Update();
        }

        private WebCamTexture InstallPlayingCamera()
        {
            var camera = _driver.TrackTexture(new WebCamTexture("Front Camera", 1280, 720, 30));
            _driver.Play(camera);
            _manager.SetActiveCamera(camera);
            _rtcSession.VideoInput = camera;
            _order.Clear();
            _activeDuringAssign.Clear();
            return camera;
        }

        private sealed class FakeCameraCaptureDriver : StreamVideoDeviceManager.ICameraCaptureDriver
        {
            public FakeCameraCaptureDriver(List<string> order) => _order = order;

            public float UnscaledTime { get; set; }
            public bool NextPlaySucceeds { get; set; } = true;
            public int FailNextPlayCount { get; set; }
            public List<CreatedCamera> Created { get; } = new List<CreatedCamera>();
            public List<WebCamTexture> Destroyed { get; } = new List<WebCamTexture>();

            public bool IsPlaying(WebCamTexture camera)
                => camera != null && _playing.Contains(camera);

            public bool DidUpdateThisFrame(WebCamTexture camera)
                => camera != null && _updatedThisFrame.Contains(camera);

            public void SetDidUpdateThisFrame(WebCamTexture camera, bool didUpdate)
            {
                if (didUpdate)
                {
                    _updatedThisFrame.Add(camera);
                }
                else
                {
                    _updatedThisFrame.Remove(camera);
                }
            }

            public int GetPlayCount(WebCamTexture camera)
                => _playCounts.TryGetValue(camera, out var count) ? count : 0;

            public void Play(WebCamTexture camera)
            {
                _playCounts[camera] = GetPlayCount(camera) + 1;
                if (FailNextPlayCount > 0)
                {
                    FailNextPlayCount--;
                    return;
                }

                if (NextPlaySucceeds)
                {
                    _playing.Add(camera);
                }
            }

            public void Stop(WebCamTexture camera) => _playing.Remove(camera);

            public WebCamTexture Create(string deviceName, int width, int height, int fps)
            {
                var texture = TrackTexture(new WebCamTexture(deviceName, width, height, fps));
                Created.Add(new CreatedCamera(texture, deviceName, width, height, fps));
                return texture;
            }

            public void Destroy(WebCamTexture camera)
            {
                _playing.Remove(camera);
                _updatedThisFrame.Remove(camera);
                _order.Add("destroy");
                Destroyed.Add(camera);
            }

            public WebCamTexture TrackTexture(WebCamTexture texture)
            {
                _ownedTextures.Add(texture);
                return texture;
            }

            public void DisposeAll()
            {
                for (var i = 0; i < _ownedTextures.Count; i++)
                {
                    if (_ownedTextures[i] != null)
                    {
                        Object.DestroyImmediate(_ownedTextures[i]);
                    }
                }

                _ownedTextures.Clear();
            }

            private readonly List<string> _order;
            private readonly HashSet<WebCamTexture> _playing = new HashSet<WebCamTexture>();
            private readonly HashSet<WebCamTexture> _updatedThisFrame = new HashSet<WebCamTexture>();
            private readonly Dictionary<WebCamTexture, int> _playCounts = new Dictionary<WebCamTexture, int>();
            private readonly List<WebCamTexture> _ownedTextures = new List<WebCamTexture>();
        }

        private sealed class CreatedCamera
        {
            public CreatedCamera(WebCamTexture texture, string deviceName, int width, int height, int fps)
            {
                Texture = texture;
                DeviceName = deviceName;
                Width = width;
                Height = height;
                Fps = fps;
            }

            public WebCamTexture Texture { get; }
            public string DeviceName { get; }
            public int Width { get; }
            public int Height { get; }
            public int Fps { get; }
        }

        private const float Window = StreamVideoDeviceManager.ResumeCameraRetryWindowSeconds;

        private FakeCameraCaptureDriver _driver;
        private List<string> _order;
        private List<WebCamTexture> _activeDuringAssign;
        private ILogs _logs;
        private IInternalStreamVideoClient _client;
        private RtcSession _rtcSession;
        private StreamVideoDeviceManager _manager;
    }
}
#endif
