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
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for <see cref="StreamVideoDeviceManager"/> replacing the publisher camera when video suspension clears.
    /// </summary>
    internal sealed class ResumePublisherVideoTests
    {
        [SetUp]
        public void SetUp()
        {
            _now = 0f;
            _nextPlaySucceeds = true;
            _created = new List<FakeResumeCamera>();
            _released = new List<WebCamTexture>();
            _order = new List<string>();
            _ownedTextures = new List<WebCamTexture>();
            _logs = Substitute.For<ILogs>();
            _client = Substitute.For<IInternalStreamVideoClient>();
            _activeDuringAssign = new List<WebCamTexture>();
            _client.When(client => client.SetCameraInputSource(Arg.Any<WebCamTexture>()))
                .Do(_ =>
                {
                    // Read before any later work. SetCameraInputSource replaces the publisher
                    // track synchronously, and that handler plays whichever camera is active.
                    _activeDuringAssign.Add(_manager.GetSelectedDeviceWebCamTexture());
                    _order.Add("assign");
                });

            var sfuFactory = Substitute.For<ISfuWebSocketFactory>();
            sfuFactory.Create().Returns(Substitute.For<ISfuWebSocket>());

            _rtcSession = new RtcSession(
                sfuWebSocketFactory: sfuFactory,
                httpClientFactory: _ => null,
                logs: _logs,
                serializer: Substitute.For<ISerializer>(),
                timeService: Substitute.For<ITimeService>(),
                lowLevelClient: null,
                config: Substitute.For<IStreamClientConfig>(),
                networkMonitor: Substitute.For<INetworkMonitor>());

            _manager = new StreamVideoDeviceManager(
                _rtcSession,
                _client,
                _logs,
                () => _now,
                (name, width, height, fps) =>
                {
                    var capture = new FakeResumeCamera(_nextPlaySucceeds, name, width, height, fps);
                    _created.Add(capture);
                    _ownedTextures.Add(capture.Texture);
                    return capture;
                },
                texture =>
                {
                    _order.Add("release");
                    _released.Add(texture);
                    if (texture != null)
                    {
                        Object.DestroyImmediate(texture);
                    }
                });
        }

        [TearDown]
        public void TearDown()
        {
            _manager?.Dispose();
            _rtcSession?.Dispose();

            for (var i = 0; i < _ownedTextures.Count; i++)
            {
                if (_ownedTextures[i] != null)
                {
                    Object.DestroyImmediate(_ownedTextures[i]);
                }
            }
        }

        [Test]
        public void When_unsuspend_while_video_is_published_expect_new_texture_assigned()
        {
            PublishVideo();
            var previous = InstallCamera();
            Suspend();

            Assert.That(_created, Is.Empty,
                "Suspending video stops the current camera and does not allocate a replacement.");
            Assert.That(_released, Is.Empty,
                "Suspending video keeps the current camera so a failed resume still has a fallback.");

            var deviceName = previous.deviceName;
            var width = previous.requestedWidth;
            var height = previous.requestedHeight;
            var fps = Mathf.RoundToInt(previous.requestedFPS);
            Assert.That(deviceName, Is.EqualTo("Front Camera"),
                "The suspended camera must still report the device it was created with.");
            Assert.That(width, Is.EqualTo(1280),
                "The suspended camera must still report its requested width.");
            Assert.That(height, Is.EqualTo(720),
                "The suspended camera must still report its requested height.");
            Assert.That(fps, Is.EqualTo(30),
                "The suspended camera must still report its requested FPS.");

            _now = 0f;
            Resume();

            // SetCameraInputSource writes RtcSession.VideoInput. A different WebCamTexture raises
            // VideoInputChanged, and PublisherPeerConnection.OnVideoInputChanged calls
            // ReplacePublisherVideoTrack. When _videoTransceiver is already set, that method calls
            // ReplaceActiveVideoTrack and does not call CreatePublisherVideoTransceiver or Negotiate,
            // so an existing transceiver is replaced once and no new offer is sent.
            //
            // BlitPublisherVideoFrame reads the current VideoInput and the publisher render texture
            // created by that replace. BackgroundFilterController.Composite receives that webcam and
            // that texture. Resume does not change ActiveFilter. UpdatePublisherVideoOrientation runs
            // from CreatePublisherVideoTrack and from the blit, using the new webcam.
            Assert.That(_created, Has.Count.EqualTo(1),
                "Clearing video suspension while the camera should stay published allocates one new texture.");
            Assert.That(_created[0].DeviceName, Is.EqualTo(deviceName),
                "The replacement camera must use the suspended camera's device name.");
            Assert.That(_created[0].Width, Is.EqualTo(width),
                "The replacement camera must use the suspended camera's requested width.");
            Assert.That(_created[0].Height, Is.EqualTo(height),
                "The replacement camera must use the suspended camera's requested height.");
            Assert.That(_created[0].Fps, Is.EqualTo(fps),
                "The replacement camera must use the suspended camera's requested FPS.");
            Assert.That(_created[0].PlayCalled, Is.True,
                "The new camera is started before it can be assigned.");
            Assert.That(_created[0].DestroyCalled, Is.False,
                "A camera that reports it is playing is kept.");
            Assert.That(_manager.GetSelectedDeviceWebCamTexture(), Is.SameAs(_created[0].Texture),
                "The playing replacement becomes the active camera.");
            Assert.That(_manager.GetSelectedDeviceWebCamTexture(), Is.Not.SameAs(previous),
                "Resume must not keep the camera instance that was stopped for background.");
            Assert.That(_activeDuringAssign, Has.Count.EqualTo(1),
                "Resume assigns the replacement camera once.");
            Assert.That(_activeDuringAssign[0], Is.SameAs(_created[0].Texture),
                "The replacement is already active when it is assigned, so track setup cannot play the stopped camera.");
            _client.Received(1).SetCameraInputSource(_created[0].Texture);
            Assert.That(_order, Is.EqualTo(new[] { "assign", "release" }),
                "The new camera is assigned before the previous texture is released.");
            Assert.That(_released, Has.Count.EqualTo(1),
                "The previous camera is released once the replacement is playing.");
            Assert.That(_released[0], Is.SameAs(previous),
                "The camera that was suspended is the one released.");

            _manager.Update();

            Assert.That(_created, Has.Count.EqualTo(1),
                "A resume that already started the new camera does not allocate again from Update.");
        }

        [Test]
        public void When_unsuspend_while_video_is_disabled_expect_no_new_texture()
        {
            var camera = InstallCamera();

            Suspend();
            Resume();
            _manager.Update();

            Assert.That(_rtcSession.IsPublisherVideoPublished, Is.False,
                "A camera the user had turned off stays unpublished across pause.");
            Assert.That(_created, Is.Empty,
                "Resume does not allocate a camera when video is not published.");
            Assert.That(_manager.GetSelectedDeviceWebCamTexture(), Is.SameAs(camera),
                "The existing camera stays in place when video is disabled.");
            _client.DidNotReceive().SetCameraInputSource(Arg.Any<WebCamTexture>());
        }

        [Test]
        public void When_replacement_camera_is_not_playing_expect_previous_texture_kept()
        {
            var previous = SuspendAndFailResume();

            Assert.That(_created, Has.Count.EqualTo(1),
                "A failed start still allocates the candidate once.");
            Assert.That(_created[0].PlayCalled, Is.True,
                "The candidate is played so isPlaying can be checked.");
            Assert.That(_created[0].StopCalled, Is.True,
                "A candidate that is not playing is stopped.");
            Assert.That(_created[0].DestroyCalled, Is.True,
                "A candidate that is not playing is destroyed.");
            Assert.That(_manager.GetSelectedDeviceWebCamTexture(), Is.SameAs(previous),
                "The previous camera stays assigned when the new one does not start.");
            Assert.That(_released, Is.Empty,
                "The previous camera is not released when the replacement fails.");
            _client.DidNotReceive().SetCameraInputSource(Arg.Any<WebCamTexture>());
        }

        [Test]
        public void When_retry_is_inside_two_seconds_expect_one_more_camera()
        {
            var previous = SuspendAndFailResume();
            _nextPlaySucceeds = true;
            _now = StreamVideoDeviceManager.ResumeCameraRetryWindowSeconds;

            _manager.Update();

            Assert.That(_created, Has.Count.EqualTo(2),
                "One Update inside the 2 second window allocates a second camera.");
            Assert.That(_created[1].PlayCalled, Is.True,
                "The retry plays the second camera.");
            Assert.That(_manager.GetSelectedDeviceWebCamTexture(), Is.SameAs(_created[1].Texture),
                "A retry that starts playing replaces the suspended camera.");
            Assert.That(_manager.GetSelectedDeviceWebCamTexture(), Is.Not.SameAs(previous),
                "The retry must not keep the camera that was suspended.");
            _client.Received(1).SetCameraInputSource(_created[1].Texture);
        }

        [Test]
        public void When_retry_is_past_two_seconds_expect_no_second_camera()
        {
            var previous = SuspendAndFailResume();
            _nextPlaySucceeds = true;
            _now = StreamVideoDeviceManager.ResumeCameraRetryWindowSeconds + 0.01f;

            ExpectMissingCamera(previous.deviceName);
            _manager.Update();

            Assert.That(_created, Has.Count.EqualTo(1),
                "An Update after 2 seconds must not allocate another camera.");
            Assert.That(_manager.GetSelectedDeviceWebCamTexture(), Is.SameAs(previous),
                "The previous camera stays assigned once the retry window has passed.");
            _client.Received(1).SetCameraInputSource(previous);

            _manager.Update();

            Assert.That(_created, Has.Count.EqualTo(1),
                "A second Update after the window must not allocate another camera.");
            _client.Received(1).SetCameraInputSource(Arg.Any<WebCamTexture>());
        }

        [Test]
        public void When_retry_already_ran_expect_no_further_camera()
        {
            var previous = SuspendAndFailResume();
            _nextPlaySucceeds = false;
            _now = 1f;

            ExpectMissingCamera(previous.deviceName);
            _manager.Update();

            Assert.That(_created, Has.Count.EqualTo(2),
                "The retry allocates once.");
            Assert.That(_manager.GetSelectedDeviceWebCamTexture(), Is.SameAs(previous),
                "A retry that does not start leaves the previous camera assigned.");
            _client.Received(1).SetCameraInputSource(previous);

            _now = 1.5f;
            _manager.Update();

            Assert.That(_created, Has.Count.EqualTo(2),
                "Later Updates inside the window must not allocate per frame.");
            _client.Received(1).SetCameraInputSource(Arg.Any<WebCamTexture>());
        }

        [Test]
        public void When_paused_again_before_retry_expect_no_second_camera()
        {
            var previous = SuspendAndFailResume();

            Suspend();
            _nextPlaySucceeds = true;
            _now = 1f;
            _manager.Update();

            Assert.That(_created, Has.Count.EqualTo(1),
                "Pausing again cancels the pending camera retry.");
            Assert.That(_manager.GetSelectedDeviceWebCamTexture(), Is.SameAs(previous),
                "The suspended camera stays in place when the retry is cancelled.");
            _client.DidNotReceive().SetCameraInputSource(Arg.Any<WebCamTexture>());
        }

        [Test]
        public void When_video_disabled_before_retry_expect_no_second_camera()
        {
            var previous = SuspendAndFailResume();

            _rtcSession.TrySetPublisherVideoTrackEnabled(false);
            _nextPlaySucceeds = true;
            _now = 1f;
            _manager.Update();

            Assert.That(_created, Has.Count.EqualTo(1),
                "Turning the camera off cancels the pending replacement.");
            Assert.That(_rtcSession.IsPublisherVideoPublished, Is.False,
                "The user's camera-off choice stays off.");
            Assert.That(_manager.GetSelectedDeviceWebCamTexture(), Is.SameAs(previous),
                "Disabling video does not swap the camera.");
            _client.DidNotReceive().SetCameraInputSource(Arg.Any<WebCamTexture>());
        }

        [Test]
        public void When_device_selected_before_retry_expect_no_second_camera()
        {
            SuspendAndFailResume();
            var device = new CameraDeviceInfo("stream-resume-test-camera", false, _manager);
            _nextPlaySucceeds = true;

            ExpectMissingCamera(device.Name);
            _manager.SelectDevice(device, enable: true);
            var chosen = _manager.GetSelectedDeviceWebCamTexture();
            _now = 1f;
            _manager.Update();

            Assert.That(_created, Has.Count.EqualTo(1),
                "Selecting a camera cancels the pending resume replacement.");
            Assert.That(chosen.deviceName, Is.EqualTo(device.Name),
                "SelectDevice installs a camera for the device the user chose.");
            Assert.That(_manager.GetSelectedDeviceWebCamTexture(), Is.SameAs(chosen),
                "A later Update must not replace the camera the user just selected.");
        }

        private static void ExpectMissingCamera(string deviceName)
            => LogAssert.Expect(LogType.Error, $"Cannot find webcam device {deviceName}.");

        private void PublishVideo() => _rtcSession.TrySetPublisherVideoTrackEnabled(true);

        private void Suspend() => _rtcSession.SetPublisherVideoSuspended(true);

        private void Resume() => _rtcSession.SetPublisherVideoSuspended(false);

        private WebCamTexture InstallCamera()
        {
            var camera = new WebCamTexture("Front Camera", 1280, 720, 30);
            _ownedTextures.Add(camera);
            _manager.SetActiveCamera(camera);
            return camera;
        }

        private WebCamTexture SuspendAndFailResume()
        {
            _nextPlaySucceeds = false;
            PublishVideo();
            var camera = InstallCamera();
            _now = 0f;
            Suspend();
            Resume();
            return camera;
        }

        private sealed class FakeResumeCamera : StreamVideoDeviceManager.IResumeCameraCapture
        {
            public FakeResumeCamera(bool playSucceeds, string deviceName, int width, int height, int fps)
            {
                PlaySucceeds = playSucceeds;
                DeviceName = deviceName;
                Width = width;
                Height = height;
                Fps = fps;
                Texture = new WebCamTexture("replacement", 16, 16, 5);
            }

            public WebCamTexture Texture { get; }
            public string DeviceName { get; }
            public int Width { get; }
            public int Height { get; }
            public int Fps { get; }
            public bool PlayCalled { get; private set; }
            public bool StopCalled { get; private set; }
            public bool DestroyCalled { get; private set; }
            public bool IsPlaying { get; private set; }
            public bool PlaySucceeds { get; }

            public void Play()
            {
                PlayCalled = true;
                IsPlaying = PlaySucceeds;
            }

            public void Stop()
            {
                StopCalled = true;
                IsPlaying = false;
            }

            public void Destroy()
            {
                DestroyCalled = true;
                Stop();
                if (Texture != null)
                {
                    Object.DestroyImmediate(Texture);
                }
            }
        }

        private float _now;
        private bool _nextPlaySucceeds;
        private List<FakeResumeCamera> _created;
        private List<WebCamTexture> _released;
        private List<string> _order;
        private List<WebCamTexture> _activeDuringAssign;
        private List<WebCamTexture> _ownedTextures;
        private ILogs _logs;
        private IInternalStreamVideoClient _client;
        private RtcSession _rtcSession;
        private StreamVideoDeviceManager _manager;
    }
}
#endif
