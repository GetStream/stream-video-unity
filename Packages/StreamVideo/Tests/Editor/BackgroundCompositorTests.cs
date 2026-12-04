#if STREAM_TESTS_ENABLED
using NUnit.Framework;
using StreamVideo.Core.BackgroundFilters;
using UnityEngine;
using UnityEngine.Rendering;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for <see cref="BackgroundCompositor"/>.
    /// </summary>
    internal sealed class BackgroundCompositorTests
    {
        [TearDown]
        public void TearDown()
        {
            _compositor?.Release();
            _compositor = null;

            if (_destination != null)
            {
                _destination.Release();
                UnityEngine.Object.DestroyImmediate(_destination);
                _destination = null;
            }
        }

        [Test]
        public void When_r8_unsupported_expect_mask_format_is_argb32()
        {
            Assert.That(BackgroundCompositor.ChooseMaskRtFormat(false), Is.EqualTo(RenderTextureFormat.ARGB32),
                "Mask RTs must fall back to ARGB32 when R8 is unavailable.");
        }

        [Test]
        public void When_r8_supported_expect_mask_format_is_r8()
        {
            Assert.That(BackgroundCompositor.ChooseMaskRtFormat(true), Is.EqualTo(RenderTextureFormat.R8),
                "Mask RTs must keep linear R8 when the GPU supports it.");
        }

        [Test]
        public void When_system_r8_support_matches_expect_default_mask_format()
        {
            var expected = SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.R8)
                ? RenderTextureFormat.R8
                : RenderTextureFormat.ARGB32;

            Assert.That(BackgroundCompositor.ChooseMaskRtFormat(), Is.EqualTo(expected),
                "Default mask format must stay linear R8 when supported and ARGB32 otherwise.");
        }

        [Test]
        public void When_shader_missing_expect_create_material_returns_null()
        {
            var material = BackgroundCompositor.CreateMaterial("Hidden/StreamVideo/DoesNotExist",
                "StreamVideo/BackgroundFilters/DoesNotExist");

            Assert.That(material, Is.Null,
                "Missing or unsupported shaders must not create a material so Apply can passthrough.");
        }

        [Test]
        public void When_render_texture_is_null_expect_is_usable_is_false()
        {
            Assert.That(BackgroundCompositor.IsUsable(null), Is.False,
                "A missing mask RT must be treated as unusable so Apply passthroughs.");
        }

        [Test]
        public void When_r8_forced_unavailable_expect_apply_does_not_passthrough()
        {
            IgnoreIfBackgroundFilterShadersUnsupported();

            _compositor = new BackgroundCompositor
            {
                MaskRtFormatOverride = RenderTextureFormat.ARGB32,
            };
            _destination = CreateDestination();

            _compositor.Apply(Texture2D.whiteTexture, _destination);

            Assert.That(_compositor.IsReady, Is.True,
                "ARGB32 Linear mask RTs must still allow compositing when R8 is unavailable.");
            Assert.That(_compositor.LastApplyWasPassthrough, Is.False,
                "R8 fallback must composite, not passthrough, when shaders and ARGB32 RTs work.");
        }

        [Test]
        public void When_default_mask_format_expect_apply_does_not_passthrough()
        {
            IgnoreIfBackgroundFilterShadersUnsupported();

            _compositor = new BackgroundCompositor();
            _destination = CreateDestination();

            _compositor.Apply(Texture2D.whiteTexture, _destination);

            Assert.That(_compositor.IsReady, Is.True,
                "Default mask format (linear R8 when supported) must create usable RTs.");
            Assert.That(_compositor.LastApplyWasPassthrough, Is.False,
                "Supported GPU must composite rather than passthrough.");
        }

        [Test]
        public void When_apply_expect_destination_size_is_unchanged()
        {
            IgnoreIfBackgroundFilterShadersUnsupported();

            _compositor = new BackgroundCompositor();
            _destination = CreateDestination();
            const int width = 16;
            const int height = 16;

            _compositor.Apply(Texture2D.whiteTexture, _destination);

            Assert.That(_destination.width, Is.EqualTo(width),
                "Composite must keep the camera-space RT width so the upright rotation pass maps it 1:1.");
            Assert.That(_destination.height, Is.EqualTo(height),
                "Composite must keep the camera-space RT height so the upright rotation pass maps it 1:1.");
            Assert.That(_compositor.LastApplyWasPassthrough, Is.False,
                "Size-preserving apply must still composite.");
        }

        [Test]
        public void When_mask_moves_expect_sharp_pixel_follows_it()
        {
            IgnoreIfBackgroundFilterShadersUnsupported();
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
            {
                Assert.Ignore("Compositing needs a GPU; the Editor is running without graphics.");
            }

            // Color bands as wide as the mask band, read at their centers, so a half-texel offset in
            // any blit cannot mix in the background color.
            const int width = 64;
            const int height = 32;
            _compositor = new BackgroundCompositor();
            _compositor.SetIntensity(StreamVideo.Core.BlurIntensity.Heavy);
            _destination = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32);
            _destination.Create();

            var source = new Texture2D(width, height, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
            };
            var mask = new Texture2D(width, height, TextureFormat.R8, false)
            {
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
            };
            try
            {
                var sourcePixels = new Color[width * height];
                for (var y = 0; y < height; y++)
                {
                    for (var x = 0; x < width; x++)
                    {
                        sourcePixels[(y * width) + x] = Color.green;
                    }
                }

                for (var y = 0; y < height; y++)
                {
                    for (var offset = -ColumnBandHalfWidth; offset <= ColumnBandHalfWidth; offset++)
                    {
                        sourcePixels[(y * width) + 10 + offset] = Color.red;
                        sourcePixels[(y * width) + 52 + offset] = Color.blue;
                    }
                }

                source.SetPixels(sourcePixels);
                source.Apply(false, false);

                UploadColumnMask(mask, width, height, 10);
                _compositor.SetMask(mask);
                _compositor.Apply(source, _destination);

                var left = ReadDestinationPixel(10, height / 2);
                var right = ReadDestinationPixel(52, height / 2);
                Assert.That(left.r, Is.GreaterThan(0.7f),
                    "The sharp cutout must keep the source color where the mask is.");
                Assert.That(left.g, Is.LessThan(0.3f),
                    "A masked source pixel must not be replaced by the blurred neighbors.");
                Assert.That(right.b, Is.LessThan(0.7f),
                    "A pixel outside the mask must be blurred rather than left sharp.");

                UploadColumnMask(mask, width, height, 52);
                _compositor.SetMask(mask);
                _compositor.Apply(source, _destination);

                left = ReadDestinationPixel(10, height / 2);
                right = ReadDestinationPixel(52, height / 2);
                Assert.That(right.b, Is.GreaterThan(0.7f),
                    "The sharp cutout must move when the mask moves.");
                Assert.That(right.g, Is.LessThan(0.3f),
                    "The new mask position must show the original pixel, not the blur.");
                Assert.That(left.r, Is.LessThan(0.7f),
                    "The previous mask position must not stay sharp.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(source);
                UnityEngine.Object.DestroyImmediate(mask);
            }
        }

        [Test]
        public void When_copy_args_missing_expect_can_copy_texture_is_false()
        {
            Assert.That(BackgroundCompositor.CanCopyTexture(null, null), Is.False,
                "CopyTexture requires both RTs.");

            _destination = CreateDestination();
            Assert.That(BackgroundCompositor.CanCopyTexture(null, _destination), Is.False,
                "CopyTexture requires a source RT.");
            Assert.That(BackgroundCompositor.CanCopyTexture(_destination, null), Is.False,
                "CopyTexture requires a destination RT.");
        }

        [Test]
        public void When_copy_args_not_created_expect_can_copy_texture_is_false()
        {
            _destination = CreateDestination();
            var released = CreateDestination();
            released.Release();

            Assert.That(BackgroundCompositor.CanCopyTexture(released, _destination), Is.False,
                "CopyTexture must not run on a released source so Apply can blit after GPU context loss.");
            Assert.That(BackgroundCompositor.CanCopyTexture(_destination, released), Is.False,
                "CopyTexture must not run on a released destination so Apply can blit after GPU context loss.");

            UnityEngine.Object.DestroyImmediate(released);
        }

        private static void UploadColumnMask(Texture2D mask, int width, int height, int column)
        {
            var pixels = new byte[width * height];
            for (var y = 0; y < height; y++)
            {
                for (var x = column - ColumnBandHalfWidth; x <= column + ColumnBandHalfWidth; x++)
                {
                    if (x < 0 || x >= width)
                    {
                        continue;
                    }

                    pixels[(y * width) + x] = 255;
                }
            }

            mask.SetPixelData(pixels, 0);
            mask.Apply(false, false);
        }

        private Color ReadDestinationPixel(int x, int y)
        {
            var previous = RenderTexture.active;
            var readback = new Texture2D(_destination.width, _destination.height, TextureFormat.RGBA32, false);
            try
            {
                RenderTexture.active = _destination;
                readback.ReadPixels(new Rect(0, 0, _destination.width, _destination.height), 0, 0);
                readback.Apply(false, false);
                return readback.GetPixel(x, y);
            }
            finally
            {
                RenderTexture.active = previous;
                UnityEngine.Object.DestroyImmediate(readback);
            }
        }

        private static void IgnoreIfBackgroundFilterShadersUnsupported()
        {
            var shader = Shader.Find("Hidden/StreamVideo/BackgroundMaskBlend")
                ?? Resources.Load<Shader>("StreamVideo/BackgroundFilters/BackgroundMaskBlend");
            if (shader == null || !shader.isSupported)
            {
                Assert.Ignore("Background filter shaders are not available on this Editor GPU.");
            }
        }

        private static RenderTexture CreateDestination()
        {
            var destination = new RenderTexture(16, 16, 0, RenderTextureFormat.ARGB32);
            destination.Create();
            return destination;
        }

        private const int ColumnBandHalfWidth = 2;

        private BackgroundCompositor _compositor;
        private RenderTexture _destination;
    }
}
#endif
