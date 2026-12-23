#if STREAM_TESTS_ENABLED
using System.IO;
using NUnit.Framework;
using UnityEngine;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for the iOS ReplayKit capture plugin and texture upload path.
    /// </summary>
    internal sealed class IosScreenShareCaptureTests
    {
        [Test]
        public void When_reading_ios_screenshare_plugin_expect_planar_conversion()
        {
            var source = File.ReadAllText(PackageFile("Runtime", "Core", "Platform", "iosScreenShare.mm"));

            Assert.That(source, Does.Contain("CVPixelBufferGetBaseAddressOfPlane"),
                "ReplayKit frames are bi-planar, so the Y and UV planes must be read separately.");
            Assert.That(source, Does.Contain("kCVPixelFormatType_420YpCbCr8BiPlanarFullRange"),
                "ReplayKit video frames use 420f and must be converted to RGBA.");
            Assert.That(source, Does.Contain("vImageConvert_420Yp8_CbCr8ToARGB8888"),
                "Planar ReplayKit frames must be converted instead of copied as packed BGRA.");
            Assert.That(source, Does.Not.Contain("memcpy(packed + y * width * 4, base + y * bytesPerRow, width * 4)"),
                "Copying width*4 bytes from a planar stride walks off the ReplayKit buffer.");
        }

        [Test]
        public void When_reading_ios_plugin_importer_expect_accelerate_framework()
        {
            var meta = File.ReadAllText(PackageFile("Runtime", "Core", "Platform", "iosScreenShare.mm.meta"));

            Assert.That(meta, Does.Contain("Accelerate"),
                "The iOS screenshare plugin needs Accelerate for NV12 to RGBA conversion.");
        }

        [Test]
        public void When_reading_ios_capturer_expect_top_down_upload_flip()
        {
            var source = File.ReadAllText(PackageFile("Runtime", "Core", "ScreenShare", "IosScreenShareCapturer.cs"));

            Assert.That(source, Does.Contain("ScreenShareTextureCopy.LoadTopDownRgba"),
                "ReplayKit frames are top-down and must be flipped into Unity texture orientation.");
        }

        [Test]
        public void When_reading_ios_screenshare_plugin_expect_high_quality_scale()
        {
            var source = File.ReadAllText(PackageFile("Runtime", "Core", "Platform", "iosScreenShare.mm"));

            Assert.That(source, Does.Contain("vImageScale_ARGB8888"),
                "A ReplayKit frame that still needs fitting must be scaled with a high-quality resampler.");
            Assert.That(source, Does.Contain("kvImageHighQualityResampling"),
                "Nearest-neighbor downscale makes screen text unreadable on the receiving client.");
            Assert.That(source, Does.Not.Contain("sourceY = y * sourceHeight / height"),
                "The old nearest-neighbor copy must not remain on the capture path.");
        }

        [Test]
        public void When_reading_ios_screenshare_plugin_expect_throttled_reusable_buffers()
        {
            var source = File.ReadAllText(PackageFile("Runtime", "Core", "Platform", "iosScreenShare.mm"));

            Assert.That(source, Does.Contain("MinConvertIntervalMs"),
                "ReplayKit callbacks must be throttled near the capture frame rate instead of converting at 60 fps.");
            Assert.That(source, Does.Contain("EnsureBuffer"),
                "Conversion buffers should be reused across frames instead of allocating and freeing per frame.");
        }

        private static string PackageFile(params string[] parts)
        {
            var path = Path.Combine(Directory.GetParent(Application.dataPath).FullName, "Packages", "StreamVideo");
            foreach (var part in parts)
            {
                path = Path.Combine(path, part);
            }

            Assert.That(File.Exists(path), Is.True, "Expected package file `" + path + "`.");
            return path;
        }
    }
}
#endif
