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
            Assert.That(source, Does.Contain("resolvedWidth &= ~(size_t)1;"),
                "Odd-width bi-planar ReplayKit frames (e.g. 1125px / 1179px iPhones) must be cropped to even rather than dropped.");
            Assert.That(source, Does.Contain("resolvedHeight &= ~(size_t)1;"),
                "Odd-height bi-planar ReplayKit frames (e.g. landscape 2436x1125 / 2556x1179) must be cropped to even so vImage does not overread the Y plane.");
            Assert.That(source, Does.Contain("const uint8_t permuteMap[4] = { 1, 2, 3, 0 };"),
                "vImage ARGB8888 is byte-order [A,R,G,B] and must permute with {1,2,3,0} to Unity RGBA32 [R,G,B,A].");
            Assert.That(source, Does.Contain("pixelRange.YpMin = 0;"),
                "Full-range YpCbCr pixel range should assign fields explicitly with YpMin = 0.");
            Assert.That(source, Does.Contain("startState.load() == StartFailed"),
                "A stale ReplayKit start completion must only force-stop when no newer start is pending or live.");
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

        [Test]
        public void When_reading_ios_screenshare_plugin_expect_swift_parity_lifecycle_and_recovery_guards()
        {
            var source = File.ReadAllText(PackageFile("Runtime", "Core", "Platform", "iosScreenShare.mm"));
            var capturer = File.ReadAllText(PackageFile("Runtime", "Core", "ScreenShare", "IosScreenShareCapturer.cs"));
            var client = File.ReadAllText(PackageFile("Runtime", "Core", "StreamVideoClient.cs"));
            var meta = File.ReadAllText(PackageFile("Runtime", "Core", "Platform", "iosScreenShare.mm.meta"));

            Assert.That(client, Does.Not.Contain("rtcSession.StopScreenShareAsync()"),
                "Matching stream-video-swift, backgrounding on iOS must not force-stop in-app ReplayKit capture.");
            Assert.That(source, Does.Not.Contain("UIApplicationWillResignActiveNotification"),
                "In-app ReplayKit capture should pause/resume natively instead of force-stopping on WillResignActive.");
            Assert.That(source, Does.Contain("UIApplicationDidBecomeActiveNotification"),
                "Foreground resume should verify ReplayKit is still recording in case iOS terminated capture silently.");
            Assert.That(source, Does.Contain("beginBackgroundTaskWithName:"),
                "An explicit ReplayKit stop needs a UIBackgroundTask if the app backgrounds while stop is in flight.");
            Assert.That(source, Does.Contain("recorder.cameraEnabled = NO;"),
                "ReplayKit camera PiP must be disabled alongside microphone capture, matching stream-video-swift.");
            Assert.That(source, Does.Contain("CMSampleBufferIsValid(sampleBuffer)"),
                "Sample buffers must be validated before reading the pixel buffer, matching stream-video-swift.");
            Assert.That(source, Does.Contain("CMSampleBufferDataIsReady(sampleBuffer)"),
                "Sample buffers must be ready before reading the pixel buffer, matching stream-video-swift.");
            Assert.That(source, Does.Contain("RPRecordingErrorAttemptToStartInRecordingState"),
                "Start must recover automatically if ReplayKit rejects a start with -5830.");
            Assert.That(source, Does.Contain("RPScreenRecorderDelegate"),
                "System-initiated ReplayKit stops and availability changes must update capture state.");
            Assert.That(source, Does.Contain("StreamVideoScreenShareGetLastErrorCode"),
                "Native start failures should expose the ReplayKit error code to managed code.");
            Assert.That(capturer, Does.Contain("StreamVideoScreenShareGetLastErrorCode"),
                "IosScreenShareCapturer should inspect the native error code instead of reporting every failure as user denial.");
            Assert.That(meta, Does.Contain("UIKit"),
                "The iOS screenshare plugin uses UIApplication lifecycle and background task APIs.");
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
