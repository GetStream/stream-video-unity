#if STREAM_TESTS_ENABLED
using NUnit.Framework;
using StreamVideo.Core;
using StreamVideo.Core.LowLevelClient;
using UnityEngine;
using UnityEngine.Rendering;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for <see cref="PublisherVideoRotator"/>.
    /// </summary>
    internal sealed class PublisherVideoRotatorTests
    {
        [TearDown]
        public void TearDown()
        {
            _rotator?.Dispose();
            _rotator = null;

            if (_destination != null)
            {
                _destination.Release();
                Object.DestroyImmediate(_destination);
                _destination = null;
            }

            if (_source != null)
            {
                Object.DestroyImmediate(_source);
                _source = null;
            }
        }

        [TestCase(90)]
        [TestCase(270)]
        public void When_rotation_is_sideways_expect_resolution_swapped(int rotation)
        {
            var rotated = PublisherVideoRotator.Rotate(new VideoResolution(1280, 720), rotation);

            Assert.That(rotated.Width, Is.EqualTo(720u), "Sideways rotation must publish the camera height as width.");
            Assert.That(rotated.Height, Is.EqualTo(1280u),
                "Sideways rotation must publish the camera width as height.");
        }

        [TestCase(0)]
        [TestCase(180)]
        public void When_rotation_is_not_sideways_expect_resolution_unchanged(int rotation)
        {
            var rotated = PublisherVideoRotator.Rotate(new VideoResolution(1280, 720), rotation);

            Assert.That(rotated.Width, Is.EqualTo(1280u), "0 and 180 degree rotations must keep the width.");
            Assert.That(rotated.Height, Is.EqualTo(720u), "0 and 180 degree rotations must keep the height.");
        }

        [TestCase(0, 0f, 1f, 0f, 1f)]
        [TestCase(90, 0f, 1f, 0f, 0f)]
        [TestCase(180, 0f, 1f, 1f, 0f)]
        [TestCase(270, 0f, 1f, 1f, 1f)]
        [TestCase(-90, 0f, 1f, 1f, 1f)]
        public void When_uv_transform_maps_destination_uv_expect_clockwise_source_uv(int rotation, float destU,
            float destV, float expectedSourceU, float expectedSourceV)
        {
            var source = MapUv(PublisherVideoRotator.GetUvTransform(rotation), new Vector2(destU, destV));

            Assert.That(source.x, Is.EqualTo(expectedSourceU).Within(0.0001f),
                $"Destination top-left must sample the expected source U for {rotation} degrees clockwise.");
            Assert.That(source.y, Is.EqualTo(expectedSourceV).Within(0.0001f),
                $"Destination top-left must sample the expected source V for {rotation} degrees clockwise.");
        }

        [TestCase(0, 0f, 1f, 0f, 0f)]
        [TestCase(90, 0f, 1f, 0f, 1f)]
        [TestCase(270, 0f, 1f, 1f, 0f)]
        public void When_uv_transform_is_vertically_mirrored_expect_source_v_flipped_before_rotation(int rotation,
            float destU, float destV, float expectedSourceU, float expectedSourceV)
        {
            var source = MapUv(PublisherVideoRotator.GetUvTransform(rotation, verticallyMirrored: true),
                new Vector2(destU, destV));

            Assert.That(source.x, Is.EqualTo(expectedSourceU).Within(0.0001f),
                $"Mirroring must not change the source U for {rotation} degrees clockwise.");
            Assert.That(source.y, Is.EqualTo(expectedSourceV).Within(0.0001f),
                $"Mirroring must flip the source V in camera space for {rotation} degrees clockwise.");
        }

        [Test]
        public void When_vertically_mirrored_without_rotation_expect_bottom_and_top_swapped()
        {
            IgnoreIfRotationUnsupported();

            _rotator = new PublisherVideoRotator();
            _source = new Texture2D(1, 2, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
            };
            _source.SetPixels(new[] { Color.red, Color.green });
            _source.Apply();
            _destination = CreateRt(1, 2);

            Assert.That(_rotator.TryRotate(_source, _destination, 0, verticallyMirrored: true), Is.True,
                "Mirroring must succeed when the shader is supported.");
            Assert.That(ReadPixel(0, 0), Is.EqualTo(Color.green), "Mirroring must move the top row to the bottom.");
            Assert.That(ReadPixel(0, 1), Is.EqualTo(Color.red), "Mirroring must move the bottom row to the top.");
        }

        [Test]
        public void When_rotating_90_clockwise_expect_left_edge_on_top()
        {
            RotateLeftRedRightGreen(90, 1, 2);

            Assert.That(ReadPixel(0, 1), Is.EqualTo(Color.red), "Rotating 90 clockwise must move the left edge to the top.");
            Assert.That(ReadPixel(0, 0), Is.EqualTo(Color.green),
                "Rotating 90 clockwise must move the right edge to the bottom.");
        }

        [Test]
        public void When_rotating_270_clockwise_expect_left_edge_on_bottom()
        {
            RotateLeftRedRightGreen(270, 1, 2);

            Assert.That(ReadPixel(0, 0), Is.EqualTo(Color.red),
                "Rotating 270 clockwise must move the left edge to the bottom.");
            Assert.That(ReadPixel(0, 1), Is.EqualTo(Color.green),
                "Rotating 270 clockwise must move the right edge to the top.");
        }

        [Test]
        public void When_rotating_180_expect_left_and_right_swapped()
        {
            RotateLeftRedRightGreen(180, 2, 1);

            Assert.That(ReadPixel(0, 0), Is.EqualTo(Color.green), "Rotating 180 must move the right edge to the left.");
            Assert.That(ReadPixel(1, 0), Is.EqualTo(Color.red), "Rotating 180 must move the left edge to the right.");
        }

        [Test]
        public void When_destination_is_sideways_expect_camera_space_texture_has_unrotated_size()
        {
            IgnoreIfRotationUnsupported();

            _rotator = new PublisherVideoRotator();
            _destination = CreateRt(720, 1280);

            var cameraSpace = _rotator.GetCameraSpaceTexture(_destination, 90);

            Assert.That(cameraSpace, Is.Not.Null, "Camera-space RT must be created.");
            Assert.That(cameraSpace.width, Is.EqualTo(1280), "Camera-space RT must keep the camera width.");
            Assert.That(cameraSpace.height, Is.EqualTo(720), "Camera-space RT must keep the camera height.");
        }

        [Test]
        public void When_webcam_reports_transient_ios_orientation_on_startup_expect_gate_waits_until_settled()
        {
            var gate = new WebCamOrientationGate();
            var camera = new object();

            // 16x16 warmup placeholder before first hardware buffer arrives
            Assert.That(gate.TryObserve(camera,
                new WebCamFrameSnapshot(true, true, 16, 16, 0, false), out _, out _), Is.False,
                "Placeholder 16x16 camera frames must never settle the orientation gate.");

            // First real frame with default (0, false) orientation
            Assert.That(gate.TryObserve(camera,
                new WebCamFrameSnapshot(true, true, 1280, 720, 0, false), out _, out _), Is.False,
                "First real frame with default orientation must be held back.");

            // Second frame updates rotation but videoVerticallyMirrored has not settled yet (would flash mirrored)
            Assert.That(gate.TryObserve(camera,
                new WebCamFrameSnapshot(true, true, 1280, 720, 90, false), out _, out _), Is.False,
                "Transitional frame with rotation updated but mirror still false must not settle.");

            // Third frame updates mirror to true (first sighting of final orientation)
            Assert.That(gate.TryObserve(camera,
                new WebCamFrameSnapshot(true, true, 1280, 720, 90, true), out _, out _), Is.False,
                "First frame of the final orientation must wait for a confirming frame.");

            // Non-updating frame in between must not advance or reset stability
            Assert.That(gate.TryObserve(camera,
                new WebCamFrameSnapshot(true, false, 1280, 720, 90, true), out _, out _), Is.False,
                "A frame with didUpdateThisFrame=false must not prematurely settle the gate.");

            // Confirming fresh frame settles the gate with the final upright orientation
            Assert.That(gate.TryObserve(camera,
                new WebCamFrameSnapshot(true, true, 1280, 720, 90, true), out var rotation, out var mirrored), Is.True,
                "Second consecutive matching fresh frame must settle the orientation gate.");
            Assert.That(rotation, Is.EqualTo(90), "Settled rotation must match the stabilized camera angle.");
            Assert.That(mirrored, Is.True, "Settled mirror flag must match the stabilized iOS camera mirror state.");
            Assert.That(gate.IsSettled, Is.True, "Gate must report IsSettled once confirmed.");
        }

        [Test]
        public void When_reset_after_toggle_or_resume_with_stale_did_update_expect_first_observation_ignored()
        {
            var gate = new WebCamOrientationGate();
            var camera = new object();
            var settledSnapshot = new WebCamFrameSnapshot(true, true, 1280, 720, 270, true);

            Assert.That(gate.TryObserve(camera, settledSnapshot, out _, out _), Is.False,
                "Precondition: first frame starts settling.");
            Assert.That(gate.TryObserve(camera, settledSnapshot, out _, out _), Is.True,
                "Precondition: second frame settles the gate.");

            // Toggle OFF -> ON or pause -> resume with stale didUpdateThisFrame=true on frame 0
            gate.Reset(ignoreNextUpdate: true);
            var staleOrDefault = new WebCamFrameSnapshot(true, true, 1280, 720, 0, false);

            // Frame 0: stale didUpdateThisFrame=true on same frame as resume/enable is discarded
            Assert.That(gate.TryObserve(camera, staleOrDefault, out _, out _), Is.False,
                "First observation after Reset(ignoreNextUpdate: true) must be dropped.");

            // Frame 1: real frame still carrying transient (0, false) is only candidate #1, not settled
            Assert.That(gate.TryObserve(camera, staleOrDefault, out _, out _), Is.False,
                "First post-resume real frame with transient orientation must not settle even if it matched the dropped stale frame.");

            // Frame 2 & 3: real iOS orientation settles
            Assert.That(gate.TryObserve(camera, settledSnapshot, out _, out _), Is.False,
                "First frame at the corrected orientation must wait for confirmation.");
            Assert.That(gate.TryObserve(camera, settledSnapshot, out var rotation, out var mirrored), Is.True,
                "Second matching frame at the corrected orientation must settle.");
            Assert.That(rotation, Is.EqualTo(270), "Settled rotation must be the final post-resume angle.");
            Assert.That(mirrored, Is.True, "Settled mirror flag must be the final post-resume mirror state.");
        }

        [Test]
        public void When_camera_instance_switches_from_front_to_rear_expect_gate_resets_automatically()
        {
            var gate = new WebCamOrientationGate();
            var frontCamera = new object();
            var rearCamera = new object();

            var frontFrame = new WebCamFrameSnapshot(true, true, 1280, 720, 270, true);
            Assert.That(gate.TryObserve(frontCamera, frontFrame, out _, out _), Is.False,
                "Precondition: front camera frame 1 starts settling.");
            Assert.That(gate.TryObserve(frontCamera, frontFrame, out _, out _), Is.True,
                "Precondition: front camera frame 2 settles.");

            // Switch to rear camera whose first frame has unmirrored/wrong angle
            Assert.That(gate.TryObserve(rearCamera,
                new WebCamFrameSnapshot(true, true, 1280, 720, 90, false), out _, out _), Is.False,
                "Switching to a new camera instance must reset the gate and hold back its first frame.");
            Assert.That(gate.IsSettled, Is.False,
                "Gate must remain unsettled while the new camera's orientation is still changing.");

            var rearSettled = new WebCamFrameSnapshot(true, true, 1280, 720, 90, true);
            Assert.That(gate.TryObserve(rearCamera, rearSettled, out _, out _), Is.False,
                "First frame of rear camera's final orientation must wait for confirmation.");
            Assert.That(gate.TryObserve(rearCamera, rearSettled, out var rotation, out var mirrored), Is.True,
                "Second confirming frame of rear camera must settle.");
            Assert.That(rotation, Is.EqualTo(90), "Rear camera rotation must replace the old front camera angle.");
            Assert.That(mirrored, Is.True, "Rear camera mirror flag must match the settled rear camera state.");
        }

        [Test]
        public void When_camera_stops_playing_expect_gate_resets_and_requires_resettling_on_restart()
        {
            var gate = new WebCamOrientationGate();
            var camera = new object();
            var frame = new WebCamFrameSnapshot(true, true, 1280, 720, 0, false);

            Assert.That(gate.TryObserve(camera, frame, out _, out _), Is.False,
                "Precondition: first frame starts settling.");
            Assert.That(gate.TryObserve(camera, frame, out _, out _), Is.True,
                "Precondition: desktop/zero-rotation camera settles in two fresh frames.");

            // Camera stops
            Assert.That(gate.TryObserve(camera,
                new WebCamFrameSnapshot(false, false, 1280, 720, 0, false), out _, out _), Is.False,
                "Stopped camera must immediately unsettle the gate.");
            Assert.That(gate.IsSettled, Is.False, "IsSettled must be false after camera stops.");

            // Camera restarts
            Assert.That(gate.TryObserve(camera, frame, out _, out _), Is.False,
                "First frame after restart must not settle immediately.");
            Assert.That(gate.TryObserve(camera, frame, out var rotation, out var mirrored), Is.True,
                "Second matching frame after restart must settle.");
            Assert.That(rotation, Is.EqualTo(0), "Desktop camera rotation must stay 0.");
            Assert.That(mirrored, Is.False, "Desktop camera mirror flag must stay false.");
        }

        [Test]
        public void When_already_settled_and_device_rotates_expect_immediate_update_without_unsettling()
        {
            var gate = new WebCamOrientationGate();
            var camera = new object();
            var portrait = new WebCamFrameSnapshot(true, true, 1280, 720, 90, true);

            gate.TryObserve(camera, portrait, out _, out _);
            Assert.That(gate.TryObserve(camera, portrait, out _, out _), Is.True,
                "Precondition: camera is settled in portrait.");

            var landscape = new WebCamFrameSnapshot(true, false, 1280, 720, 0, true);
            Assert.That(gate.TryObserve(camera, landscape, out var rotation, out var mirrored), Is.True,
                "Steady-state device rotation must update immediately without hiding the preview.");
            Assert.That(rotation, Is.EqualTo(0), "Rotation must update immediately to landscape.");
            Assert.That(mirrored, Is.True, "Mirror state must be preserved during steady-state rotation.");
        }

        [Test]
        public void When_seeding_gate_from_settled_gate_for_same_camera_expect_immediately_settled_without_regating()
        {
            var sourceGate = new WebCamOrientationGate();
            var targetGate = new WebCamOrientationGate();
            var camera = new object();
            var portrait = new WebCamFrameSnapshot(true, true, 1280, 720, 90, true);

            sourceGate.TryObserve(camera, portrait, out _, out _);
            Assert.That(sourceGate.TryObserve(camera, portrait, out _, out _), Is.True,
                "Precondition: source gate is settled for the active camera.");

            Assert.That(targetGate.TrySeedFromSettled(sourceGate, camera), Is.True,
                "Seeding from a settled gate for the same camera instance must succeed.");
            Assert.That(targetGate.IsSettled, Is.True,
                "Seeded gate must already be settled so join/rejoin/migration does not drop frames.");
            Assert.That(targetGate.TryObserve(camera,
                new WebCamFrameSnapshot(true, false, 1280, 720, 90, true), out var rotation, out var mirrored), Is.True,
                "Seeded gate must allow rendering immediately on the next frame even when didUpdateThisFrame is false.");
            Assert.That(rotation, Is.EqualTo(90), "Seeded gate must preserve the settled rotation.");
            Assert.That(mirrored, Is.True, "Seeded gate must preserve the settled mirror state.");
        }

        [Test]
        public void When_seeding_gate_from_unsettled_or_different_camera_expect_seed_rejected()
        {
            var sourceGate = new WebCamOrientationGate();
            var targetGate = new WebCamOrientationGate();
            var frontCamera = new object();
            var rearCamera = new object();
            var portrait = new WebCamFrameSnapshot(true, true, 1280, 720, 90, true);

            sourceGate.TryObserve(frontCamera, portrait, out _, out _);
            Assert.That(targetGate.TrySeedFromSettled(sourceGate, frontCamera), Is.False,
                "An unsettled source gate must not seed a target gate.");

            Assert.That(sourceGate.TryObserve(frontCamera, portrait, out _, out _), Is.True,
                "Precondition: source gate settles for frontCamera.");
            Assert.That(targetGate.TrySeedFromSettled(sourceGate, rearCamera), Is.False,
                "A gate settled for a different camera instance must not seed a newly switched camera.");
            Assert.That(targetGate.IsSettled, Is.False,
                "Rejected seed must keep the target gate unsettled.");
        }

        private PublisherVideoRotator _rotator;
        private RenderTexture _destination;
        private Texture2D _source;

        private static Vector2 MapUv(Vector4 transform, Vector2 uv)
        {
            var centered = uv - new Vector2(0.5f, 0.5f);
            return new Vector2(
                transform.x * centered.x + transform.y * centered.y + 0.5f,
                transform.z * centered.x + transform.w * centered.y + 0.5f);
        }

        private void RotateLeftRedRightGreen(int rotation, int destinationWidth, int destinationHeight)
        {
            IgnoreIfRotationUnsupported();

            _rotator = new PublisherVideoRotator();
            _source = new Texture2D(2, 1, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
            };
            _source.SetPixels(new[] { Color.red, Color.green });
            _source.Apply();
            _destination = CreateRt(destinationWidth, destinationHeight);

            Assert.That(_rotator.TryRotate(_source, _destination, rotation), Is.True,
                "Rotation must succeed when the shader is supported.");
        }

        private Color ReadPixel(int x, int y)
        {
            var previous = RenderTexture.active;
            var readback = new Texture2D(_destination.width, _destination.height, TextureFormat.RGBA32, false);
            try
            {
                RenderTexture.active = _destination;
                readback.ReadPixels(new Rect(0, 0, _destination.width, _destination.height), 0, 0);
                readback.Apply();
                return readback.GetPixel(x, y);
            }
            finally
            {
                RenderTexture.active = previous;
                Object.DestroyImmediate(readback);
            }
        }

        private static RenderTexture CreateRt(int width, int height)
        {
            var rt = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32);
            rt.Create();
            return rt;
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
    }
}
#endif
