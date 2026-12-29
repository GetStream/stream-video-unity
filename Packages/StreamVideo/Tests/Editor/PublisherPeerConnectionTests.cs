#if STREAM_TESTS_ENABLED
using System.Linq;
using NSubstitute;
using NUnit.Framework;
using StreamVideo.Core;
using StreamVideo.Core.Configs;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Core.LowLevelClient.WebSockets;
using StreamVideo.Core.Trace;
using StreamVideo.Libs.Logs;
using StreamVideo.Libs.NetworkMonitors;
using StreamVideo.Libs.Serialization;
using StreamVideo.Libs.Time;
using Unity.WebRTC;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;
using SfuTrackType = StreamVideo.v1.Sfu.Models.TrackType;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for <see cref="PublisherPeerConnection"/>.
    /// </summary>
    internal sealed class PublisherPeerConnectionTests
    {
        [TestCase(1280, 720, 1280, 720)]
        [TestCase(1920, 1080, 1280, 720)]
        [TestCase(1280, 960, 960, 720)]
        [TestCase(1280, 800, 1152, 720)]
        [TestCase(720, 1280, 720, 1280)]
        [TestCase(1080, 1920, 720, 1280)]
        public void When_fitting_camera_resolution_expect_aspect_ratio_kept_within_max(int cameraWidth,
            int cameraHeight, int expectedWidth, int expectedHeight)
        {
            var fitted = PublisherPeerConnection.FitCameraResolution(new VideoResolution(cameraWidth, cameraHeight),
                VideoResolution.Res_720p, PublisherPeerConnection.MinimumSafeTargetResolution);

            AssertResolution(fitted, expectedWidth, expectedHeight,
                $"Camera {cameraWidth}x{cameraHeight} must be scaled down to fit 720p without distortion.");
        }

        [TestCase(640, 480, 768, 576)]
        [TestCase(352, 288, 704, 576)]
        [TestCase(480, 640, 576, 768)]
        public void When_camera_is_below_minimum_expect_scaled_up_with_aspect_ratio_kept(int cameraWidth,
            int cameraHeight, int expectedWidth, int expectedHeight)
        {
            var fitted = PublisherPeerConnection.FitCameraResolution(new VideoResolution(cameraWidth, cameraHeight),
                VideoResolution.Res_720p, PublisherPeerConnection.MinimumSafeTargetResolution);

            AssertResolution(fitted, expectedWidth, expectedHeight,
                $"Camera {cameraWidth}x{cameraHeight} must be scaled up to the encoder-safe minimum without distortion.");
        }

        [Test]
        public void When_aspect_ratio_cannot_fit_between_min_and_max_expect_edges_clamped()
        {
            var fitted = PublisherPeerConnection.FitCameraResolution(new VideoResolution(2560, 720),
                VideoResolution.Res_720p, PublisherPeerConnection.MinimumSafeTargetResolution);

            AssertResolution(fitted, 1280, 576, "Ultra-wide camera must be clamped into the min and max bounds.");
        }

        [Test]
        public void When_max_is_below_min_expect_min()
        {
            var fitted = PublisherPeerConnection.FitCameraResolution(new VideoResolution(1280, 720),
                new VideoResolution(640, 360), PublisherPeerConnection.MinimumSafeTargetResolution);

            AssertResolution(fitted, 704, 576, "The encoder-safe minimum must win over a smaller max.");
        }

        [Test]
        public void When_sdp_has_two_video_msids_expect_each_stream_id_resolves()
        {
            const string sdp = "v=0\r\n" +
                               "a=msid:camera-stream camera-track\r\n" +
                               "a=msid:share-stream share-track\r\n";

            Assert.That(PublisherPeerConnection.ExtractTrackId(sdp, "camera-stream"), Is.EqualTo("camera-track"),
                "Camera lookup must stay on the camera media stream.");
            Assert.That(PublisherPeerConnection.ExtractTrackId(sdp, "share-stream"), Is.EqualTo("share-track"),
                "Screenshare lookup must use the screenshare media stream and must not throw.");
        }

        [Test]
        public void When_quality_target_is_screenshare_expect_screenshare_sender_selected()
        {
            Assert.That(PublisherPeerConnection.TrySelectPublishQualityTarget(SfuTrackType.ScreenShare, out var share),
                Is.True, "Screenshare quality updates are applied.");
            Assert.That(share, Is.True, "The screenshare sender is the quality target.");

            Assert.That(PublisherPeerConnection.TrySelectPublishQualityTarget(SfuTrackType.Video, out var camera),
                Is.True);
            Assert.That(camera, Is.False, "Camera quality updates stay on the camera sender.");

            Assert.That(PublisherPeerConnection.TrySelectPublishQualityTarget(SfuTrackType.Audio, out _), Is.False,
                "Audio quality updates are ignored.");
        }

        [Test]
        public void When_building_screenshare_encodings_expect_single_full_resolution_layer()
        {
            var settings = new PublisherVideoSettings
            {
                FrameRate = 15,
                MaxResolution = new VideoResolution(888, 1920)
            };

            var encodings = PublisherPeerConnection
                .GetVideoEncodingParameters(TrackKind.Video, settings, screenShare: true)
                .ToArray();

            Assert.That(encodings.Length, Is.EqualTo(1),
                "Screen share must publish a single full-resolution layer so small viewports cannot drop it to a quarter/half simulcast layer.");
            Assert.That(encodings[0].active, Is.True, "The screen share encoding must be active.");
            Assert.That(encodings[0].scaleResolutionDownBy, Is.EqualTo(1.0),
                "The screen share encoding must keep native resolution.");
            Assert.That(encodings[0].maxBitrate, Is.EqualTo(PublisherPeerConnection.FullPublishScreenShareBitrate),
                "The screen share encoding must use the screen share bitrate.");
            Assert.That(encodings[0].maxFramerate, Is.EqualTo(15u),
                "The screen share encoding must keep the configured frame rate.");
            Assert.That(encodings[0].rid, Is.EqualTo("f"),
                "The single screen share layer uses the full-quality rid.");
        }

        [Test]
        public void When_building_camera_encodings_expect_three_simulcast_layers()
        {
            var settings = new PublisherVideoSettings
            {
                FrameRate = 30,
                MaxResolution = VideoResolution.Res_720p
            };

            var encodings = PublisherPeerConnection
                .GetVideoEncodingParameters(TrackKind.Video, settings, screenShare: false)
                .ToArray();

            Assert.That(encodings.Select(e => e.rid).ToArray(), Is.EqualTo(new[] { "q", "h", "f" }),
                "Camera video keeps its three-layer q/h/f simulcast ladder.");
        }

        [TestCase(true, true, false)]
        [TestCase(true, false, true)]
        [TestCase(false, true, true)]
        [TestCase(false, false, true)]
        public void When_evaluating_announced_track_muted_state_expect_muted_unless_live_and_enabled(
            bool isTrackLive, bool isTrackEnabled, bool expectedMuted)
        {
            Assert.That(PublisherPeerConnection.ShouldAnnounceTrackMuted(isTrackLive, isTrackEnabled),
                Is.EqualTo(expectedMuted),
                "A live track that was disabled before negotiation must be announced as muted in SetPublisher.");
        }

        [Test]
        public void When_preparing_new_track_for_unreadable_camera_after_portrait_expect_previous_rotation_preserved()
        {
            var rtcSession = CreateTestRtcSession();
            var publisher = CreateTestPublisher(rtcSession);
            var camera = new WebCamTexture("Rear Camera", 1280, 720, 30);
            try
            {
                rtcSession.TrySetPublisherVideoTrackEnabled(true);
                rtcSession.VideoInput = camera;

                // Simulate prior portrait camera orientation before switching to a freshly started 16x16 camera.
                publisher.SeedPublishedVideoFrameForTests(null, rotation: 90, verticallyMirrored: true);
                publisher.PrepareVideoOrientationForNewTrack(camera,
                    new WebCamFrameSnapshot(true, false, 16, 16, 0, false));

                Assert.That(publisher.AppliedPublisherVideoRotation, Is.EqualTo(90),
                    "Switching to a newly started 16x16 camera must preserve the previous portrait rotation hint instead of resetting to landscape.");
                Assert.That(publisher.AppliedPublisherVideoVerticallyMirrored, Is.True,
                    "Switching to a newly started 16x16 camera must preserve the previous vertical-mirror hint.");
                AssertResolution(publisher.PublisherTargetResolution, 720, 1280,
                    "Initial track RT size for an unreadable portrait camera must stay portrait to avoid an extra resize and renegotiation.");
                Assert.That(publisher.OrientationGate.IsSettled, Is.False,
                    "Gate must still require the switched camera to settle before blitting.");
            }
            finally
            {
                publisher.Dispose();
                rtcSession.Dispose();
                Object.DestroyImmediate(camera);
            }
        }

        [Test]
        public void When_invalidating_valid_published_video_frame_expect_published_texture_null_and_gate_unsettled()
        {
            var rtcSession = CreateTestRtcSession();
            var publisher = CreateTestPublisher(rtcSession);
            var rt = new RenderTexture(64, 48, 0, RenderTextureFormat.ARGB32);
            rt.Create();
            try
            {
                var settled = new WebCamFrameSnapshot(true, true, 1280, 720, 0, false);
                var cameraKey = new object();
                publisher.OrientationGate.TryObserve(cameraKey, settled, out _, out _);
                publisher.OrientationGate.TryObserve(cameraKey, settled, out _, out _);
                publisher.SeedPublishedVideoFrameForTests(rt);

                Assert.That(publisher.PublishedVideoTexture, Is.SameAs(rt),
                    "Precondition: valid published texture is exposed.");
                Assert.That(publisher.OrientationGate.IsSettled, Is.True,
                    "Precondition: publisher orientation gate is settled.");

                publisher.InvalidateVideoOrientation();

                Assert.That(publisher.PublishedVideoTexture, Is.Null,
                    "InvalidateVideoOrientation must hide the texture from PublishedVideoTexture.");
                Assert.That(publisher.HasValidPublishedVideoFrame, Is.False,
                    "InvalidateVideoOrientation must mark HasValidPublishedVideoFrame false.");
                Assert.That(publisher.OrientationGate.IsSettled, Is.False,
                    "InvalidateVideoOrientation must unsettle the orientation gate.");
            }
            finally
            {
                publisher.Dispose();
                rtcSession.Dispose();
                if (rt != null)
                {
                    rt.Release();
                    Object.DestroyImmediate(rt);
                }
            }
        }

        [Test]
        public void When_invalidating_valid_published_video_frame_with_gpu_expect_texture_cleared_to_black_once()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
            {
                Assert.Ignore("RenderTexture pixel readback requires a GPU; the Editor is running without graphics.");
            }

            var rtcSession = CreateTestRtcSession();
            var publisher = CreateTestPublisher(rtcSession);
            var rt = new RenderTexture(8, 8, 0, RenderTextureFormat.ARGB32);
            rt.Create();
            try
            {
                ClearRt(rt, Color.red);
                publisher.SeedPublishedVideoFrameForTests(rt);

                publisher.InvalidateVideoOrientation();

                Assert.That(ReadPixel(rt, 0, 0), Is.EqualTo(Color.black),
                    "Transitioning from a valid frame to invalid must clear the reused publisher RT to black so stale pre-mute/pre-pause frames are not encoded.");

                // Repeated per-frame invalidation while already invalid must not redundantly clear.
                ClearRt(rt, Color.green);
                publisher.InvalidateVideoOrientation();
                Assert.That(ReadPixel(rt, 0, 0), Is.EqualTo(Color.green),
                    "Repeated InvalidateVideoOrientation when already invalid must not redundantly re-clear the RT.");
            }
            finally
            {
                publisher.Dispose();
                rtcSession.Dispose();
                if (rt != null)
                {
                    rt.Release();
                    Object.DestroyImmediate(rt);
                }
            }
        }

        [Test]
        public void When_preparing_new_track_for_already_settled_session_camera_expect_gate_seeded_without_regating()
        {
            var rtcSession = CreateTestRtcSession();
            var publisher = CreateTestPublisher(rtcSession);
            var camera = new WebCamTexture("Front Camera", 1280, 720, 30);
            try
            {
                rtcSession.TrySetPublisherVideoTrackEnabled(true);
                rtcSession.VideoInput = camera;

                // Simulate camera already settled in LocalPreview before joining/rejoining/migrating
                // (assigning VideoInput invalidates LocalPreview with ignoreNextUpdate=true, so 3 observations settle).
                var settledSnapshot = new WebCamFrameSnapshot(true, true, 1280, 720, 90, true);
                rtcSession.LocalPreview.OrientationGate.TryObserve(camera, settledSnapshot, out _, out _);
                rtcSession.LocalPreview.OrientationGate.TryObserve(camera, settledSnapshot, out _, out _);
                Assert.That(rtcSession.LocalPreview.OrientationGate.TryObserve(camera, settledSnapshot, out _, out _),
                    Is.True, "Precondition: session LocalPreview orientation gate is settled for the active camera.");

                publisher.PrepareVideoOrientationForNewTrack(camera,
                    new WebCamFrameSnapshot(true, false, 1280, 720, 90, true));

                Assert.That(publisher.OrientationGate.IsSettled, Is.True,
                    "A new publisher taking over an already-settled camera must seed its gate immediately so it does not flash black or unfiltered preview.");
                Assert.That(publisher.OrientationGate.Rotation, Is.EqualTo(90),
                    "Seeded publisher gate must carry the settled camera rotation.");
                Assert.That(publisher.OrientationGate.VerticallyMirrored, Is.True,
                    "Seeded publisher gate must carry the settled camera mirror state.");

                // After invalidation (e.g. camera stop/switch), a new publisher must re-settle rather than seeding.
                rtcSession.NotifyLocalCameraSourceChanged();
                var postInvalidationPublisher = CreateTestPublisher(rtcSession);
                try
                {
                    postInvalidationPublisher.PrepareVideoOrientationForNewTrack(camera,
                        new WebCamFrameSnapshot(true, false, 1280, 720, 90, true));

                    Assert.That(postInvalidationPublisher.OrientationGate.IsSettled, Is.False,
                        "After camera invalidation, a new publisher must not seed from stale orientation state.");
                }
                finally
                {
                    postInvalidationPublisher.Dispose();
                }
            }
            finally
            {
                publisher.Dispose();
                rtcSession.Dispose();
                Object.DestroyImmediate(camera);
            }
        }

        private static RtcSession CreateTestRtcSession()
        {
            var sfuFactory = Substitute.For<ISfuWebSocketFactory>();
            sfuFactory.Create().Returns(Substitute.For<ISfuWebSocket>());
            return new RtcSession(
                sfuWebSocketFactory: sfuFactory,
                httpClientFactory: _ => null,
                logs: Substitute.For<ILogs>(),
                serializer: Substitute.For<ISerializer>(),
                timeService: Substitute.For<ITimeService>(),
                lowLevelClient: null,
                config: StreamClientConfig.Default,
                networkMonitor: Substitute.For<INetworkMonitor>());
        }

        private static FakePublisherPeerConnection CreateTestPublisher(RtcSession rtcSession)
            => new FakePublisherPeerConnection(
                logs: Substitute.For<ILogs>(),
                mediaInputProvider: rtcSession,
                audioConfig: new StreamAudioConfig(),
                publisherVideoSettings: new PublisherVideoSettings(),
                sfuClient: rtcSession,
                tracer: new Tracer("test-publisher"),
                serializer: Substitute.For<ISerializer>(),
                backgroundFilterController: null);

        private static void ClearRt(RenderTexture rt, Color color)
        {
            var previous = RenderTexture.active;
            RenderTexture.active = rt;
            GL.Clear(false, true, color);
            RenderTexture.active = previous;
        }

        private static Color ReadPixel(RenderTexture rt, int x, int y)
        {
            var previous = RenderTexture.active;
            var readback = new Texture2D(rt.width, rt.height, TextureFormat.RGBA32, false);
            try
            {
                RenderTexture.active = rt;
                readback.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
                readback.Apply();
                return readback.GetPixel(x, y);
            }
            finally
            {
                RenderTexture.active = previous;
                Object.DestroyImmediate(readback);
            }
        }

        private static void AssertResolution(VideoResolution actual, int expectedWidth, int expectedHeight,
            string message)
        {
            Assert.That(actual.Width, Is.EqualTo((uint)expectedWidth), message);
            Assert.That(actual.Height, Is.EqualTo((uint)expectedHeight), message);
        }
    }
}
#endif
