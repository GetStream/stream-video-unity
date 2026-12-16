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
            _nextStartSucceeds = true;
            _replacedFrom = new List<WebCamTexture>();
            _replacements = new List<WebCamTexture>();
            _ownedTextures = new List<WebCamTexture>();
            _activeDuringAssign = new List<WebCamTexture>();
            _installedAliveDuringAssign = new List<bool>();
            _logs = Substitute.For<ILogs>();
            _client = Substitute.For<IInternalStreamVideoClient>();
            _client.When(client => client.SetCameraInputSource(Arg.Any<WebCamTexture>()))
                .Do(_ =>
                {
                    // SetCameraInputSource replaces the publisher track synchronously, and that
                    // handler plays whichever camera is active.
                    _activeDuringAssign.Add(_manager.GetSelectedDeviceWebCamTexture());
                    _installedAliveDuringAssign.Add(_installedCamera != null);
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

            _manager = new StreamVideoDeviceManager(_rtcSession, _client, _logs, source =>
            {
                _replacedFrom.Add(source);
                if (!_nextStartSucceeds)
                {
                    return null;
                }

                var replacement = new WebCamTexture("replacement", 16, 16, 5);
                _replacements.Add(replacement);
                _ownedTextures.Add(replacement);
                return replacement;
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

            Assert.That(_replacedFrom, Is.Empty,
                "Suspending video stops the current camera and does not start a replacement.");
            Assert.That(previous != null, Is.True,
                "Suspending video keeps the current camera so a failed resume still has a fallback.");

            Resume();

            // SetCameraInputSource writes RtcSession.VideoInput. A different WebCamTexture raises
            // VideoInputChanged, and PublisherPeerConnection.OnVideoInputChanged calls
            // ReplacePublisherVideoTrack. When _videoTransceiver is already set, that method calls
            // ReplaceActiveVideoTrack and does not call CreatePublisherVideoTransceiver or Negotiate,
            // so an existing transceiver is replaced once and no new offer is sent.
            Assert.That(_replacedFrom, Has.Count.EqualTo(1),
                "Clearing video suspension while the camera should stay published starts one new texture.");
            Assert.That(_replacedFrom[0], Is.SameAs(previous),
                "The replacement copies the device and settings of the suspended camera.");
            Assert.That(_manager.GetSelectedDeviceWebCamTexture(), Is.SameAs(_replacements[0]),
                "The playing replacement becomes the active camera.");
            Assert.That(_activeDuringAssign, Is.EqualTo(new[] { _replacements[0] }),
                "The replacement is assigned once and is already active, so track setup cannot play the stopped camera.");
            Assert.That(_installedAliveDuringAssign, Is.EqualTo(new[] { true }),
                "The previous camera is released only after the replacement is assigned.");
            Assert.That(previous == null, Is.True,
                "The suspended camera is destroyed once the replacement is assigned.");

            _manager.Update();

            Assert.That(_replacedFrom, Has.Count.EqualTo(1),
                "A resume that already started the new camera does not start another from Update.");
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
            Assert.That(_replacedFrom, Is.Empty,
                "Resume does not start a camera when video is not published.");
            Assert.That(_manager.GetSelectedDeviceWebCamTexture(), Is.SameAs(camera),
                "The existing camera stays in place when video is disabled.");
            _client.DidNotReceive().SetCameraInputSource(Arg.Any<WebCamTexture>());
        }

        [Test]
        public void When_replacement_camera_does_not_start_expect_previous_texture_kept()
        {
            var previous = SuspendAndFailResume();

            Assert.That(_replacedFrom, Has.Count.EqualTo(1),
                "A failed start is attempted once on resume.");
            Assert.That(_manager.GetSelectedDeviceWebCamTexture(), Is.SameAs(previous),
                "The previous camera stays assigned when the new one does not start.");
            Assert.That(previous != null, Is.True,
                "The previous camera is not destroyed when the replacement fails.");
            _client.DidNotReceive().SetCameraInputSource(Arg.Any<WebCamTexture>());
        }

        [Test]
        public void When_retry_starts_expect_new_texture_assigned()
        {
            var previous = SuspendAndFailResume();
            _nextStartSucceeds = true;

            _manager.Update();

            Assert.That(_replacedFrom, Has.Count.EqualTo(2),
                "The next Update retries once.");
            Assert.That(_manager.GetSelectedDeviceWebCamTexture(), Is.SameAs(_replacements[0]),
                "A retry that starts replaces the suspended camera.");
            Assert.That(previous == null, Is.True,
                "The suspended camera is destroyed once the retry is assigned.");
            _client.Received(1).SetCameraInputSource(_replacements[0]);
        }

        [Test]
        public void When_retry_also_fails_expect_previous_camera_played_and_no_further_attempts()
        {
            var previous = SuspendAndFailResume();

            ExpectMissingCamera(previous.deviceName);
            _manager.Update();

            Assert.That(_replacedFrom, Has.Count.EqualTo(2),
                "The retry is attempted once.");
            Assert.That(_manager.GetSelectedDeviceWebCamTexture(), Is.SameAs(previous),
                "A retry that does not start leaves the previous camera assigned.");
            _client.Received(1).SetCameraInputSource(previous);

            _nextStartSucceeds = true;
            _manager.Update();
            _manager.Update();

            Assert.That(_replacedFrom, Has.Count.EqualTo(2),
                "Later Updates do not start cameras per frame.");
            _client.Received(1).SetCameraInputSource(Arg.Any<WebCamTexture>());
        }

        [Test]
        public void When_paused_again_before_retry_expect_no_retry()
        {
            var previous = SuspendAndFailResume();

            Suspend();
            _nextStartSucceeds = true;
            _manager.Update();

            Assert.That(_replacedFrom, Has.Count.EqualTo(1),
                "Pausing again cancels the pending camera retry.");
            Assert.That(_manager.GetSelectedDeviceWebCamTexture(), Is.SameAs(previous),
                "The suspended camera stays in place when the retry is cancelled.");
            _client.DidNotReceive().SetCameraInputSource(Arg.Any<WebCamTexture>());
        }

        [Test]
        public void When_video_disabled_before_retry_expect_no_retry()
        {
            var previous = SuspendAndFailResume();

            _rtcSession.TrySetPublisherVideoTrackEnabled(false);
            _nextStartSucceeds = true;
            _manager.Update();

            Assert.That(_replacedFrom, Has.Count.EqualTo(1),
                "Turning the camera off cancels the pending replacement.");
            Assert.That(_rtcSession.IsPublisherVideoPublished, Is.False,
                "The user's camera-off choice stays off.");
            Assert.That(_manager.GetSelectedDeviceWebCamTexture(), Is.SameAs(previous),
                "Disabling video does not swap the camera.");
            _client.DidNotReceive().SetCameraInputSource(Arg.Any<WebCamTexture>());
        }

        [Test]
        public void When_device_selected_before_retry_expect_no_retry()
        {
            SuspendAndFailResume();
            var device = new CameraDeviceInfo("stream-resume-test-camera", false, _manager);
            _nextStartSucceeds = true;

            ExpectMissingCamera(device.Name);
            _manager.SelectDevice(device, enable: true);
            var chosen = _manager.GetSelectedDeviceWebCamTexture();
            _manager.Update();

            Assert.That(_replacedFrom, Has.Count.EqualTo(1),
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
            _installedCamera = new WebCamTexture("Front Camera", 1280, 720, 30);
            _ownedTextures.Add(_installedCamera);
            _manager.SetActiveCamera(_installedCamera);
            return _installedCamera;
        }

        private WebCamTexture SuspendAndFailResume()
        {
            _nextStartSucceeds = false;
            PublishVideo();
            var camera = InstallCamera();
            Suspend();
            Resume();
            return camera;
        }

        private bool _nextStartSucceeds;
        private List<WebCamTexture> _replacedFrom;
        private List<WebCamTexture> _replacements;
        private List<WebCamTexture> _activeDuringAssign;
        private List<bool> _installedAliveDuringAssign;
        private List<WebCamTexture> _ownedTextures;
        private WebCamTexture _installedCamera;
        private ILogs _logs;
        private IInternalStreamVideoClient _client;
        private RtcSession _rtcSession;
        private StreamVideoDeviceManager _manager;
    }
}
#endif
