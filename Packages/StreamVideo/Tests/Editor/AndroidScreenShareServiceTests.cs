#if STREAM_TESTS_ENABLED
using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using NUnit.Framework;
using UnityEngine;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for the Android screen-share library manifest and capture sources.
    /// The microphone library stays separate.
    /// </summary>
    internal sealed class AndroidScreenShareServiceTests
    {
        [Test]
        public void When_reading_screenshare_manifest_expect_media_projection_service()
        {
            var document = XDocument.Load(PackageFile("Runtime", "Libs", "DeviceManagers", "Plugins", "Android",
                "StreamScreenShare.androidlib", "src", "main", "AndroidManifest.xml"));
            XNamespace android = "http://schemas.android.com/apk/res/android";

            var permissions = document.Descendants("uses-permission")
                .Select(element => (string)element.Attribute(android + "name"))
                .ToList();
            var activity = document.Descendants("activity").Single();
            var service = document.Descendants("service").Single();
            var receiver = document.Descendants("receiver").Single();

            Assert.That(permissions, Does.Contain("android.permission.FOREGROUND_SERVICE"),
                "The screen-share service needs the foreground-service permission.");
            Assert.That(permissions, Does.Contain("android.permission.FOREGROUND_SERVICE_MEDIA_PROJECTION"),
                "Android 14 requires the media-projection foreground-service permission.");
            Assert.That((string)activity.Attribute(android + "name"),
                Is.EqualTo("io.getstream.video.unity.screenshare.ScreenShareConsentActivity"),
                "The consent activity class must match the Java type the client starts.");
            Assert.That((string)activity.Attribute(android + "configChanges"),
                Does.Contain("orientation").And.Contain("screenSize").And.Contain("uiMode").And.Contain("density"),
                "Rotation and other listed config changes must not recreate the consent activity.");
            Assert.That((string)service.Attribute(android + "name"),
                Is.EqualTo("io.getstream.video.unity.screenshare.ScreenShareForegroundService"),
                "The service class must match the Java type the client starts.");
            Assert.That((string)service.Attribute(android + "exported"), Is.EqualTo("false"),
                "Other apps must not start the screen-share service.");
            Assert.That((string)service.Attribute(android + "foregroundServiceType"), Is.EqualTo("mediaProjection"),
                "The foreground service type is media projection.");
            Assert.That((string)receiver.Attribute(android + "exported"), Is.EqualTo("false"),
                "The stop receiver is not exported.");
        }

        [Test]
        public void When_reading_microphone_manifest_expect_no_media_projection_permission()
        {
            var document = XDocument.Load(PackageFile("Runtime", "Libs", "DeviceManagers", "Plugins", "Android",
                "StreamCallMicrophone.androidlib", "src", "main", "AndroidManifest.xml"));
            XNamespace android = "http://schemas.android.com/apk/res/android";
            var permissions = document.Descendants("uses-permission")
                .Select(element => (string)element.Attribute(android + "name"))
                .ToList();

            Assert.That(permissions, Does.Not.Contain("android.permission.FOREGROUND_SERVICE_MEDIA_PROJECTION"),
                "The microphone library must stay free of media projection.");
        }

        [Test]
        public void When_reading_android_capturer_expect_copy_without_waiting_for_frame_id()
        {
            var source = File.ReadAllText(PackageFile("Runtime", "Core", "ScreenShare", "AndroidScreenShareCapturer.cs"));

            Assert.That(source, Does.Contain("AndroidScreenShareBridge.CopyLatestFrame(_texture)"),
                "The Android capturer must copy frames from the native reader.");
            Assert.That(source, Does.Not.Contain("LatestFrameId"),
                "Gating the copy on LatestFrameId deadlocks because Java increments the id only inside copyLatestFrame.");
        }

        [Test]
        public void When_reading_android_capture_java_expect_null_when_no_new_image()
        {
            var source = File.ReadAllText(PackageFile("Runtime", "Libs", "DeviceManagers", "Plugins", "Android",
                "StreamScreenShare.androidlib", "src", "main", "java", "io", "getstream", "video", "unity",
                "screenshare", "ScreenShareCapture.java"));

            Assert.That(source, Does.Contain("imageReader.acquireLatestImage()"),
                "Capture must pull the latest MediaProjection image.");

            var nullImage = source.IndexOf("if (image == null)", StringComparison.Ordinal);
            Assert.That(nullImage, Is.GreaterThanOrEqualTo(0),
                "copyLatestFrame must handle a missing ImageReader frame.");
            var nullBranch = source.Substring(nullImage, Math.Min(80, source.Length - nullImage));
            Assert.That(nullBranch, Does.Contain("return null;"),
                "copyLatestFrame must return null when ImageReader has no new frame.");
            Assert.That(nullBranch, Does.Not.Contain("return latest;"),
                "Returning the previous buffer would marshal a redundant JNI copy.");
        }

        [Test]
        public void When_reading_android_bridge_expect_top_down_upload_flip()
        {
            var source = File.ReadAllText(PackageFile("Runtime", "Core", "ScreenShare", "AndroidScreenShareBridge.cs"));

            Assert.That(source, Does.Contain("ScreenShareTextureCopy.LoadTopDownRgba"),
                "MediaProjection frames are top-down and must be flipped into Unity texture orientation.");
            Assert.That(source, Does.Not.Contain("texture.LoadRawTextureData(bytes)"),
                "Uploading ImageReader rows unchanged publishes an upside-down screen share.");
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
