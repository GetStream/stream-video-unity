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
    /// Tests for camera instance reuse and recreation in <see cref="StreamVideoDeviceManager"/>.
    /// </summary>
    internal sealed class StreamVideoDeviceManagerTests
    {
        [SetUp]
        public void SetUp()
        {
            _driver = new FakeCameraCaptureDriver();
            var logs = Substitute.For<ILogs>();
            var client = Substitute.For<IInternalStreamVideoClient>();
            var sfuFactory = Substitute.For<ISfuWebSocketFactory>();
            sfuFactory.Create().Returns(Substitute.For<ISfuWebSocket>());

            _rtcSession = new RtcSession(
                sfuWebSocketFactory: sfuFactory,
                httpClientFactory: _ => null,
                logs: logs,
                serializer: Substitute.For<ISerializer>(),
                timeService: Substitute.For<ITimeService>(),
                lowLevelClient: null,
                config: StreamClientConfig.Default,
                networkMonitor: Substitute.For<INetworkMonitor>());

            _manager = new StreamVideoDeviceManager(
                _rtcSession,
                client,
                logs,
                _driver,
                hasCapturePermission: () => true);
        }

        [TearDown]
        public void TearDown()
        {
            _manager?.Dispose();
            _rtcSession?.Dispose();
            _driver?.DisposeAll();
        }

        [Test]
        public void When_selecting_same_device_resolution_and_fps_expect_existing_camera_reused()
        {
            var front = new CameraDeviceInfo("Front Camera", true, _manager);
            _manager.SelectDevice(front, VideoResolution.Res_720p, enable: false, requestedFPS: 30);
            var firstCamera = _manager.GetSelectedDeviceWebCamTexture();

            _manager.SelectDevice(front, VideoResolution.Res_720p, enable: false, requestedFPS: 30);

            Assert.That(_driver.CreatedCount, Is.EqualTo(1),
                "Selecting the same camera with identical resolution and FPS must not recreate the WebCamTexture.");
            Assert.That(_manager.GetSelectedDeviceWebCamTexture(), Is.SameAs(firstCamera),
                "The existing WebCamTexture instance must be reused when device, resolution, and FPS are unchanged.");
        }

        [Test]
        public void When_selecting_different_device_name_at_same_resolution_and_fps_expect_new_camera_created()
        {
            var front = new CameraDeviceInfo("Front Camera", true, _manager);
            var rear = new CameraDeviceInfo("Rear Camera", false, _manager);
            _manager.SelectDevice(front, VideoResolution.Res_720p, enable: false, requestedFPS: 30);
            var firstCamera = _manager.GetSelectedDeviceWebCamTexture();

            _manager.SelectDevice(rear, VideoResolution.Res_720p, enable: false, requestedFPS: 30);
            var secondCamera = _manager.GetSelectedDeviceWebCamTexture();

            Assert.That(_driver.CreatedCount, Is.EqualTo(2),
                "Switching to a different camera device name must create a new WebCamTexture.");
            Assert.That(secondCamera, Is.Not.SameAs(firstCamera),
                "A new WebCamTexture instance must replace the previous one when the device name changes.");
            Assert.That(secondCamera.deviceName, Is.EqualTo("Rear Camera"),
                "The newly created WebCamTexture must target the newly selected device.");
        }

        [Test]
        public void When_selecting_same_device_with_different_fps_expect_new_camera_created()
        {
            var front = new CameraDeviceInfo("Front Camera", true, _manager);
            _manager.SelectDevice(front, VideoResolution.Res_720p, enable: false, requestedFPS: 30);
            var firstCamera = _manager.GetSelectedDeviceWebCamTexture();

            _manager.SelectDevice(front, VideoResolution.Res_720p, enable: false, requestedFPS: 60);
            var secondCamera = _manager.GetSelectedDeviceWebCamTexture();

            Assert.That(_driver.CreatedCount, Is.EqualTo(2),
                "Changing requested FPS on the same camera must create a new WebCamTexture.");
            Assert.That(secondCamera, Is.Not.SameAs(firstCamera),
                "A new WebCamTexture instance must be created when FPS changes.");
            Assert.That(secondCamera.requestedFPS, Is.EqualTo(60f).Within(0.01f),
                "The newly created WebCamTexture must use the updated FPS.");
        }

        [Test]
        public void When_selecting_same_device_with_different_resolution_expect_new_camera_created()
        {
            var front = new CameraDeviceInfo("Front Camera", true, _manager);
            _manager.SelectDevice(front, VideoResolution.Res_720p, enable: false, requestedFPS: 30);
            var firstCamera = _manager.GetSelectedDeviceWebCamTexture();

            _manager.SelectDevice(front, VideoResolution.Res_1080p, enable: false, requestedFPS: 30);
            var secondCamera = _manager.GetSelectedDeviceWebCamTexture();

            Assert.That(_driver.CreatedCount, Is.EqualTo(2),
                "Changing requested resolution on the same camera must create a new WebCamTexture.");
            Assert.That(secondCamera, Is.Not.SameAs(firstCamera),
                "A new WebCamTexture instance must be created when resolution changes.");
            Assert.That(secondCamera.requestedWidth, Is.EqualTo(1920),
                "The newly created WebCamTexture must use the updated width.");
            Assert.That(secondCamera.requestedHeight, Is.EqualTo(1080),
                "The newly created WebCamTexture must use the updated height.");
        }

        [Test]
        public void When_reselecting_same_playing_device_resolution_and_fps_expect_camera_not_restarted()
        {
            var front = new CameraDeviceInfo("Front Camera", true, _manager);
            _manager.SelectDevice(front, VideoResolution.Res_720p, enable: true, requestedFPS: 30);
            var camera = _manager.GetSelectedDeviceWebCamTexture();
            var playCountAfterFirstSelect = _driver.PlayCount;
            var stopCountAfterFirstSelect = _driver.StopCount;

            _manager.SelectDevice(front, VideoResolution.Res_720p, enable: true, requestedFPS: 30);

            Assert.That(_manager.GetSelectedDeviceWebCamTexture(), Is.SameAs(camera),
                "Reselecting the already-playing camera must keep the same WebCamTexture instance.");
            Assert.That(_driver.StopCount, Is.EqualTo(stopCountAfterFirstSelect),
                "Reselecting the same playing camera must not stop capture.");
            Assert.That(_driver.PlayCount, Is.EqualTo(playCountAfterFirstSelect),
                "Reselecting the same playing camera must not restart capture.");
        }

        [Test]
        public void When_switching_camera_while_preview_has_valid_frame_expect_preview_invalidated()
        {
            var front = new CameraDeviceInfo("Front Camera", true, _manager);
            var rear = new CameraDeviceInfo("Rear Camera", false, _manager);
            _manager.SelectDevice(front, VideoResolution.Res_720p, enable: true, requestedFPS: 30);

            var frame = new Texture2D(64, 48);
            try
            {
                _rtcSession.LocalPreview.GetOrCreate();
                _rtcSession.LocalPreview.Render(frame, null);
                Assert.That(_rtcSession.LocalPreview.HasValidFrame, Is.True,
                    "Precondition: local preview has a valid frame before camera switch.");

                _manager.SelectDevice(rear, VideoResolution.Res_720p, enable: true, requestedFPS: 30);

                Assert.That(_rtcSession.LocalPreview.HasValidFrame, Is.False,
                    "Switching cameras must invalidate the local preview until the new camera settles.");
            }
            finally
            {
                Object.DestroyImmediate(frame);
            }
        }

        private sealed class FakeCameraCaptureDriver : StreamVideoDeviceManager.ICameraCaptureDriver
        {
            public float UnscaledTime => 0f;
            public int CreatedCount => _ownedTextures.Count;
            public int PlayCount { get; private set; }
            public int StopCount { get; private set; }

            public bool IsPlaying(WebCamTexture camera) => camera != null && _playing.Contains(camera);

            public bool DidUpdateThisFrame(WebCamTexture camera) => false;

            public void Play(WebCamTexture camera)
            {
                PlayCount++;
                _playing.Add(camera);
            }

            public void Stop(WebCamTexture camera)
            {
                StopCount++;
                _playing.Remove(camera);
            }

            public WebCamTexture Create(string deviceName, int width, int height, int fps)
            {
                var texture = new WebCamTexture(deviceName, width, height, fps);
                _ownedTextures.Add(texture);
                return texture;
            }

            public void Destroy(WebCamTexture camera) => _playing.Remove(camera);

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

            private readonly HashSet<WebCamTexture> _playing = new HashSet<WebCamTexture>();
            private readonly List<WebCamTexture> _ownedTextures = new List<WebCamTexture>();
        }

        private FakeCameraCaptureDriver _driver;
        private RtcSession _rtcSession;
        private StreamVideoDeviceManager _manager;
    }
}
#endif
