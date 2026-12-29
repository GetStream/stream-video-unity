#if STREAM_TESTS_ENABLED
using NUnit.Framework;
using StreamVideo.Core.BackgroundFilters;
using StreamVideo.Core.LowLevelClient;
using UnityEngine;
using UnityEngine.Rendering;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for <see cref="LocalPreviewRenderer"/>.
    /// </summary>
    internal sealed class LocalPreviewRendererTests
    {
        [SetUp]
        public void SetUp()
        {
            _renderer = new LocalPreviewRenderer();
            _camera = CreateSource(64, 48);
            _published = CreatePublished(64, 48);
        }

        [TearDown]
        public void TearDown()
        {
            _renderer.Dispose();
            Object.DestroyImmediate(_camera);
            DestroyPublished(_published);
        }

        [Test]
        public void When_get_or_create_before_camera_expect_non_null_texture()
        {
            var texture = _renderer.GetOrCreate();

            Assert.That(texture, Is.Not.Null,
                "Preview must exist before the camera delivers frames so callers can bind it once.");
            Assert.That(_renderer.GetOrCreate(), Is.SameAs(texture),
                "Repeated reads must return the same instance.");
        }

        [Test]
        public void When_render_before_get_or_create_expect_noop()
        {
            _renderer.Render(_camera, null);

            Assert.That(_renderer.LastSource, Is.Null,
                "Renderer must not allocate or blit until something reads the preview.");
        }

        [Test]
        public void When_switching_between_camera_and_published_source_expect_same_instance()
        {
            var texture = _renderer.GetOrCreate();

            _renderer.Render(_camera, null);
            Assert.That(_renderer.LastSource, Is.SameAs(_camera),
                "Without a published frame the preview must show the camera.");

            _renderer.Render(_camera, _published);
            Assert.That(_renderer.LastSource, Is.SameAs(_published),
                "With a published frame the preview must show what other participants receive.");

            _renderer.Render(_camera, null);
            Assert.That(_renderer.LastSource, Is.SameAs(_camera),
                "Losing the published frame must fall back to the camera.");

            Assert.That(_renderer.GetOrCreate(), Is.SameAs(texture),
                "Source switches must not replace the preview instance.");
        }

        [Test]
        public void When_camera_size_changes_expect_same_instance_resized()
        {
            var texture = _renderer.GetOrCreate();
            _renderer.Render(_camera, null);
            Assert.That(texture.width, Is.EqualTo(_camera.width), "Preview width must match the camera.");
            Assert.That(texture.height, Is.EqualTo(_camera.height), "Preview height must match the camera.");

            var otherCamera = CreateSource(32, 24);
            try
            {
                _renderer.Render(otherCamera, null);

                Assert.That(_renderer.GetOrCreate(), Is.SameAs(texture),
                    "A camera switch must not replace the preview instance.");
                Assert.That(texture.width, Is.EqualTo(otherCamera.width), "Preview must resize in place.");
                Assert.That(texture.height, Is.EqualTo(otherCamera.height), "Preview must resize in place.");
            }
            finally
            {
                Object.DestroyImmediate(otherCamera);
            }
        }

        [Test]
        public void When_published_frame_is_upright_portrait_expect_same_instance_sized_to_published_frame()
        {
            var texture = _renderer.GetOrCreate();
            var portrait = CreatePublished(48, 64);
            try
            {
                _renderer.Render(_camera, portrait);

                Assert.That(_renderer.GetOrCreate(), Is.SameAs(texture),
                    "An orientation change must not replace the preview instance.");
                Assert.That(texture.width, Is.EqualTo(portrait.width),
                    "Preview width must match the upright published frame, not the camera sensor.");
                Assert.That(texture.height, Is.EqualTo(portrait.height),
                    "Preview height must match the upright published frame, not the camera sensor.");
            }
            finally
            {
                DestroyPublished(portrait);
            }
        }

        [Test]
        public void When_released_expect_texture_destroyed_and_next_read_creates_new_instance()
        {
            var texture = _renderer.GetOrCreate();

            _renderer.Release();

            Assert.That(texture == null, Is.True, "Release must destroy the preview texture.");
            var next = _renderer.GetOrCreate();
            Assert.That(next, Is.Not.Null, "A read after release must create a new preview.");
            Assert.That(ReferenceEquals(next, texture), Is.False, "The destroyed instance must not be reused.");
        }

        [Test]
        public void When_frame_rendered_and_invalidated_expect_has_valid_frame_and_event_transitions()
        {
            var stateChangeCount = 0;
            _renderer.FrameStateChanged += () => stateChangeCount++;

            _renderer.GetOrCreate();
            Assert.That(_renderer.HasValidFrame, Is.False,
                "Preview must not report a valid frame before rendering a real camera frame.");
            Assert.That(stateChangeCount, Is.EqualTo(0),
                "Creating the warmup placeholder must not emit a frame-state change.");

            _renderer.Render(_camera, null);
            Assert.That(_renderer.HasValidFrame, Is.True,
                "Rendering a valid camera frame should mark HasValidFrame true.");
            Assert.That(stateChangeCount, Is.EqualTo(1),
                "First valid frame should raise FrameStateChanged.");

            // Repeated render at the same dimensions should not emit redundant notifications.
            _renderer.Render(_camera, null);
            Assert.That(stateChangeCount, Is.EqualTo(1),
                "Steady-state rendering at unchanged dimensions must not raise FrameStateChanged.");

            // Invalidation resets readiness and notifies listeners.
            _renderer.InvalidateFrame();
            Assert.That(_renderer.HasValidFrame, Is.False,
                "InvalidateFrame should clear HasValidFrame.");
            Assert.That(stateChangeCount, Is.EqualTo(2),
                "InvalidateFrame should raise FrameStateChanged when transitioning from valid to invalid.");

            // Repeated invalidation is a no-op.
            _renderer.InvalidateFrame();
            Assert.That(stateChangeCount, Is.EqualTo(2),
                "Repeated InvalidateFrame when already invalid should not raise FrameStateChanged.");
        }

        [Test]
        public void When_camera_startup_has_transitional_ios_orientations_expect_preview_waits_until_settled()
        {
            var currentSnapshot = new WebCamFrameSnapshot(true, true, 16, 16, 0, false);
            using (var gatedRenderer = new LocalPreviewRenderer(_ => currentSnapshot))
            {
                var stateChangeCount = 0;
                gatedRenderer.FrameStateChanged += () => stateChangeCount++;

                var texture = gatedRenderer.GetOrCreate();

                // Warmup 16x16 frame
                gatedRenderer.Render(_camera, null);
                Assert.That(gatedRenderer.HasValidFrame, Is.False,
                    "16x16 warmup frame must not mark local preview valid.");

                // First frame: default unrotated/unmirrored (0, false)
                currentSnapshot = new WebCamFrameSnapshot(true, true, 64, 48, 0, false);
                gatedRenderer.Render(_camera, null);
                Assert.That(gatedRenderer.HasValidFrame, Is.False,
                    "Transitional default-orientation frame must not be rendered to local preview.");

                // Second frame: rotated 90 but mirror still false (would flash horizontally mirrored)
                currentSnapshot = new WebCamFrameSnapshot(true, true, 64, 48, 90, false);
                gatedRenderer.Render(_camera, null);
                Assert.That(gatedRenderer.HasValidFrame, Is.False,
                    "Transitional unmirrored frame must not be rendered to local preview.");

                // Third frame: first sighting of final (90, true)
                currentSnapshot = new WebCamFrameSnapshot(true, true, 64, 48, 90, true);
                gatedRenderer.Render(_camera, null);
                Assert.That(gatedRenderer.HasValidFrame, Is.False,
                    "First sighting of final orientation must wait for one confirming frame.");
                Assert.That(stateChangeCount, Is.EqualTo(0),
                    "FrameStateChanged must not fire during transitional orientation frames.");

                // Fourth frame: confirming (90, true) settles and renders
                gatedRenderer.Render(_camera, null);
                Assert.That(gatedRenderer.HasValidFrame, Is.True,
                    "Settled orientation must mark local preview valid.");
                Assert.That(stateChangeCount, Is.EqualTo(1),
                    "FrameStateChanged must fire once when the first settled frame renders.");
                Assert.That(gatedRenderer.GetOrCreate(), Is.SameAs(texture),
                    "Settling must reuse the same preview texture instance.");
            }
        }

        [Test]
        public void When_invalidated_after_toggle_or_resume_expect_stale_frame_and_published_rt_held_until_settled()
        {
            var currentSnapshot = new WebCamFrameSnapshot(true, true, 64, 48, 270, true);
            using (var gatedRenderer = new LocalPreviewRenderer(_ => currentSnapshot))
            {
                var texture = gatedRenderer.GetOrCreate();
                var portraitPublished = CreatePublished(48, 64);
                try
                {
                    // Settle initially
                    gatedRenderer.Render(_camera, portraitPublished);
                    gatedRenderer.Render(_camera, portraitPublished);
                    Assert.That(gatedRenderer.HasValidFrame, Is.True,
                        "Precondition: preview is valid after initial settle.");

                    // Simulate toggle OFF -> ON or suspend -> resume
                    gatedRenderer.InvalidateFrame();
                    Assert.That(gatedRenderer.HasValidFrame, Is.False,
                        "InvalidateFrame must clear HasValidFrame.");

                    // Frame 0: stale didUpdateThisFrame=true with wrong (0, false) orientation
                    currentSnapshot = new WebCamFrameSnapshot(true, true, 64, 48, 0, false);
                    gatedRenderer.Render(_camera, portraitPublished);
                    Assert.That(gatedRenderer.HasValidFrame, Is.False,
                        "Stale first frame after invalidation must be dropped even when a published RT is passed.");

                    // Frame 1: real frame still with transitional (270, false)
                    currentSnapshot = new WebCamFrameSnapshot(true, true, 64, 48, 270, false);
                    gatedRenderer.Render(_camera, portraitPublished);
                    Assert.That(gatedRenderer.HasValidFrame, Is.False,
                        "Transitional unmirrored frame after toggle/resume must not mark preview valid.");

                    // Frame 2 & 3: settled (270, true)
                    currentSnapshot = new WebCamFrameSnapshot(true, true, 64, 48, 270, true);
                    gatedRenderer.Render(_camera, portraitPublished);
                    Assert.That(gatedRenderer.HasValidFrame, Is.False,
                        "First sighting of post-resume orientation must wait for confirmation.");

                    gatedRenderer.Render(_camera, portraitPublished);
                    Assert.That(gatedRenderer.HasValidFrame, Is.True,
                        "Preview must become valid once post-resume camera orientation settles.");
                    Assert.That(gatedRenderer.LastSource, Is.SameAs(portraitPublished),
                        "Settled preview must copy from the published RT when publishing.");
                    Assert.That(gatedRenderer.GetOrCreate(), Is.SameAs(texture),
                        "Toggle/resume must keep the same preview texture instance.");
                }
                finally
                {
                    DestroyPublished(portraitPublished);
                }
            }
        }

        [Test]
        public void When_leaving_call_from_published_to_camera_expect_camera_orientation_already_synced()
        {
            IgnoreIfRotationUnsupported();

            var currentSnapshot = new WebCamFrameSnapshot(true, true, 64, 48, 90, true);
            using (var gatedRenderer = new LocalPreviewRenderer(_ => currentSnapshot))
            {
                var texture = gatedRenderer.GetOrCreate();
                var portraitPublished = CreatePublished(48, 64);
                try
                {
                    // Enter call and render ONLY via published RT while camera orientation is (90, true)
                    gatedRenderer.Render(_camera, portraitPublished);
                    gatedRenderer.Render(_camera, portraitPublished);
                    Assert.That(gatedRenderer.HasValidFrame, Is.True,
                        "Precondition: preview is valid while publishing.");
                    Assert.That(gatedRenderer.AppliedCameraRotation, Is.EqualTo(90),
                        "Camera rotation must stay synced while rendering from the published RT.");
                    Assert.That(gatedRenderer.AppliedCameraVerticallyMirrored, Is.True,
                        "Camera mirror state must stay synced while rendering from the published RT.");

                    // Leave call: published becomes null and preview falls back to camera immediately
                    gatedRenderer.Render(_camera, null);
                    Assert.That(gatedRenderer.LastSource, Is.SameAs(_camera),
                        "Leaving a call must fall back to rendering the local camera.");
                    Assert.That(texture.width, Is.EqualTo(48),
                        "Fallback preview width must stay portrait instead of flashing landscape.");
                    Assert.That(texture.height, Is.EqualTo(64),
                        "Fallback preview height must stay portrait instead of flashing landscape.");
                    Assert.That(gatedRenderer.GetOrCreate(), Is.SameAs(texture),
                        "Leaving a call must preserve the single preview texture instance.");
                }
                finally
                {
                    DestroyPublished(portraitPublished);
                }
            }
        }

        [Test]
        public void When_camera_settles_with_ios_portrait_mirror_expect_pixels_upright_not_mirrored()
        {
            IgnoreIfRotationUnsupported();

            // 2x2 source in camera space:
            // bottom row (y=0): left=red, right=green
            // top row    (y=1): left=blue, right=yellow
            var source = new Texture2D(2, 2, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
            };
            source.SetPixels(new[] { Color.red, Color.green, Color.blue, Color.yellow });
            source.Apply();

            try
            {
                var currentSnapshot = new WebCamFrameSnapshot(true, true, 64, 48, 90, false);
                using (var gatedRenderer = new LocalPreviewRenderer(_ => currentSnapshot))
                {
                    var texture = gatedRenderer.GetOrCreate();

                    // Transitional unmirrored frame must be held back (preview stays black)
                    gatedRenderer.Render(source, null);
                    Assert.That(gatedRenderer.HasValidFrame, Is.False,
                        "Unmirrored transitional frame must not be blitted to the preview.");

                    // Settle at (90, verticallyMirrored: true)
                    currentSnapshot = new WebCamFrameSnapshot(true, true, 64, 48, 90, true);
                    gatedRenderer.Render(source, null);
                    Assert.That(gatedRenderer.HasValidFrame, Is.False,
                        "First frame of final orientation must wait for confirmation.");

                    gatedRenderer.Render(source, null);
                    Assert.That(gatedRenderer.HasValidFrame, Is.True,
                        "Preview must render once (90, true) settles.");
                    Assert.That(texture.width, Is.EqualTo(48),
                        "90-degree rotation must swap camera width and height.");
                    Assert.That(texture.height, Is.EqualTo(64),
                        "90-degree rotation must swap camera width and height.");

                    // With vertical flip in camera space then 90 CW:
                    // dest top-left (u=0, v=1) samples src (u=0, v=1) = blue (whereas unmirrored would sample src (0,0) = red).
                    var topLeft = ReadPixel(texture, 0, texture.height - 1);
                    Assert.That(topLeft, Is.EqualTo(Color.blue),
                        "Settled iOS portrait frame must apply vertical mirror correction so top-left is not horizontally mirrored.");
                }
            }
            finally
            {
                Object.DestroyImmediate(source);
            }
        }

        [Test]
        public void When_camera_fallback_disallowed_while_publisher_settling_expect_published_frame_held_and_orientation_synced()
        {
            var currentSnapshot = new WebCamFrameSnapshot(true, true, 64, 48, 90, true);
            using (var gatedRenderer = new LocalPreviewRenderer(_ => currentSnapshot))
            {
                var texture = gatedRenderer.GetOrCreate();
                var portraitPublished = CreatePublished(48, 64);
                try
                {
                    // Settle preview while copying the published RT
                    gatedRenderer.Render(_camera, portraitPublished);
                    gatedRenderer.Render(_camera, portraitPublished);
                    Assert.That(gatedRenderer.HasValidFrame, Is.True,
                        "Precondition: preview has a valid published frame.");
                    Assert.That(gatedRenderer.LastSource, Is.SameAs(portraitPublished),
                        "Precondition: preview is copying the published RT.");

                    // While a replacement publisher settles (published == null, allowCameraFallback: false),
                    // hold the last published preview without falling back to the raw unfiltered camera.
                    currentSnapshot = new WebCamFrameSnapshot(true, true, 64, 48, 0, false);
                    gatedRenderer.Render(_camera, null, allowCameraFallback: false);
                    Assert.That(gatedRenderer.LastSource, Is.SameAs(portraitPublished),
                        "Disallowing camera fallback must hold the published preview instead of blitting raw camera.");
                    Assert.That(texture.width, Is.EqualTo(48),
                        "Holding preview while publisher settles must not bounce texture width to raw camera size.");
                    Assert.That(texture.height, Is.EqualTo(64),
                        "Holding preview while publisher settles must not bounce texture height to raw camera size.");
                    Assert.That(gatedRenderer.AppliedCameraRotation, Is.EqualTo(0),
                        "Camera rotation must stay synced even while camera fallback is disallowed.");
                    Assert.That(gatedRenderer.AppliedCameraVerticallyMirrored, Is.False,
                        "Camera mirror state must stay synced even while camera fallback is disallowed.");

                    // Leaving the call re-enables camera fallback with the synced orientation
                    gatedRenderer.Render(_camera, null, allowCameraFallback: true);
                    Assert.That(gatedRenderer.LastSource, Is.SameAs(_camera),
                        "Re-enabling camera fallback must immediately render the local camera.");
                    Assert.That(texture.width, Is.EqualTo(64),
                        "Fallback preview width must reflect the synced landscape camera orientation.");
                    Assert.That(texture.height, Is.EqualTo(48),
                        "Fallback preview height must reflect the synced landscape camera orientation.");
                }
                finally
                {
                    DestroyPublished(portraitPublished);
                }
            }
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

        private static void IgnoreIfRotationUnsupported()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
            {
                Assert.Ignore("Rotation needs a GPU; the Editor is running without graphics.");
            }

            var shader = Shader.Find(PublisherVideoRotator.ShaderName)
                ?? Resources.Load<Shader>(PublisherVideoRotator.ShaderResourcesPath);
            if (shader == null || !shader.isSupported)
            {
                Assert.Ignore("Publisher video rotation shader is not available on this Editor GPU.");
            }
        }

        private static Texture2D CreateSource(int width, int height) => new Texture2D(width, height);

        private static RenderTexture CreatePublished(int width, int height)
        {
            var rt = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32);
            rt.Create();
            return rt;
        }

        private static void DestroyPublished(RenderTexture rt)
        {
            rt.Release();
            Object.DestroyImmediate(rt);
        }

        private LocalPreviewRenderer _renderer;
        private Texture2D _camera;
        private RenderTexture _published;
    }
}
#endif
