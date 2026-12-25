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
        public void When_reading_android_capturer_expect_native_background_video_source_push()
        {
            var capturer = File.ReadAllText(PackageFile("Runtime", "Core", "ScreenShare", "AndroidScreenShareCapturer.cs"));
            var java = File.ReadAllText(PackageFile("Runtime", "Libs", "DeviceManagers", "Plugins", "Android",
                "StreamScreenShare.androidlib", "src", "main", "java", "io", "getstream", "video", "unity",
                "screenshare", "ScreenShareCapture.java"));
            var publisher = File.ReadAllText(PackageFile("Runtime", "Core", "LowLevelClient", "PublisherPeerConnection.cs"));
            var session = File.ReadAllText(PackageFile("Runtime", "Core", "LowLevelClient", "RtcSession.cs"));

            Assert.That(capturer, Does.Contain("INativeVideoScreenShareCapturer"),
                "Android screenshare must push frames through the native WebRTC source so background sharing continues when Unity pauses.");
            Assert.That(capturer, Does.Contain("AndroidScreenShareBridge.SetNativeSourceHandle"),
                "AndroidScreenShareCapturer must bind and clear the native source handle.");
            Assert.That(capturer, Does.Not.Contain("LatestFrameId"),
                "Gating capture on LatestFrameId deadlocks.");
            Assert.That(java, Does.Contain("HandlerThread"),
                "Android capture must run on a dedicated background HandlerThread independent of Unity's Update loop.");
            Assert.That(java, Does.Contain("setOnImageAvailableListener"),
                "ImageReader must push frames asynchronously as MediaProjection produces them.");
            Assert.That(java, Does.Contain("nativePushRgbaBuffer"),
                "Android capture should push direct ImageReader ByteBuffers into WebRTC without per-frame copies.");
            Assert.That(java, Does.Contain("onCapturedContentResize"),
                "Android 14+ single-app and rotation resizes must update VirtualDisplay and ImageReader in the background.");
            Assert.That(java, Does.Contain("unregisterCallback"),
                "Stopping MediaProjection must unregister its callback so a stale onStop cannot tear down a newer capture.");
            Assert.That(java, Does.Contain("projection != expectedProjection"),
                "MediaProjection onStop must verify projection identity before tearing down capture or the foreground service.");
            Assert.That(publisher, Does.Contain("VideoStreamTrack.CreateExternal(isScreencast: true)"),
                "Native screenshare publishing must create a screencast external VideoStreamTrack.");
            Assert.That(session, Does.Contain("BindNativeVideoSource(0)"),
                "Stopping or disabling screenshare must clear the native handle before tearing down the sender.");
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
        public void When_reading_android_consent_java_expect_cancel_finishes_activity_and_guards_stale_results()
        {
            var consent = File.ReadAllText(PackageFile("Runtime", "Libs", "DeviceManagers", "Plugins", "Android",
                "StreamScreenShare.androidlib", "src", "main", "java", "io", "getstream", "video", "unity",
                "screenshare", "ScreenShareConsent.java"));
            var activity = File.ReadAllText(PackageFile("Runtime", "Libs", "DeviceManagers", "Plugins", "Android",
                "StreamScreenShare.androidlib", "src", "main", "java", "io", "getstream", "video", "unity",
                "screenshare", "ScreenShareConsentActivity.java"));

            Assert.That(consent, Does.Contain("WeakReference<ScreenShareConsentActivity> activeActivity"),
                "ScreenShareConsent must track the live consent activity so cancel() can finish it.");

            var cancelBody = ExtractMethodBody(consent, "public static void cancel()");
            Assert.That(cancelBody, Does.Contain("generation++"),
                "cancel() must advance the consent generation so stale results cannot apply.");
            Assert.That(cancelBody, Does.Contain("takeActiveActivityLocked()"),
                "cancel() must claim the active consent activity.");
            Assert.That(cancelBody, Does.Contain("finishActivitySafely("),
                "cancel() must finish the open consent activity.");

            var attachBody = ExtractMethodBody(consent, "static boolean attach(");
            Assert.That(attachBody, Does.Contain("attemptGeneration != generation || state != STATE_PENDING"),
                "attach() must reject stale or cancelled consent attempts.");

            var completeBody = ExtractMethodBody(consent, "static void complete(");
            Assert.That(completeBody, Does.Contain("attemptGeneration != generation || state != STATE_PENDING"),
                "complete() must ignore late results from cancelled or older consent attempts.");

            var finishBody = ExtractMethodBody(consent, "private static void finishActivitySafely(");
            Assert.That(finishBody, Does.Contain("dismissConsentDialogAndFinish()"),
                "finishActivitySafely() must dismiss the open consent dialog and finish the activity.");

            var onCreateBody = ExtractMethodBody(activity, "protected void onCreate(");
            Assert.That(onCreateBody, Does.Contain("ScreenShareConsent.attach(this, attemptGeneration)"),
                "The consent activity must attach to the active consent generation and exit if already cancelled.");

            var onDestroyBody = ExtractMethodBody(activity, "protected void onDestroy()");
            Assert.That(onDestroyBody, Does.Contain("ScreenShareConsent.detach(this)"),
                "The consent activity must clear its static reference in onDestroy.");

            var dismissBody = ExtractMethodBody(activity, "void dismissConsentDialogAndFinish()");
            Assert.That(dismissBody, Does.Contain("finishActivity(REQUEST_CAPTURE)"),
                "Dismissing a cancelled consent activity must also close the child MediaProjection dialog.");
            Assert.That(dismissBody, Does.Contain("finish();"),
                "Dismissing a cancelled consent activity must finish the activity.");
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

        private static string ExtractMethodBody(string source, string methodSignature)
        {
            var signatureIndex = source.IndexOf(methodSignature, StringComparison.Ordinal);
            Assert.That(signatureIndex, Is.GreaterThanOrEqualTo(0),
                "Expected method `" + methodSignature + "` to exist.");

            var openBrace = source.IndexOf('{', signatureIndex + methodSignature.Length);
            Assert.That(openBrace, Is.GreaterThanOrEqualTo(0),
                "Expected opening brace for method `" + methodSignature + "`.");

            var depth = 0;
            for (var i = openBrace; i < source.Length; i++)
            {
                if (source[i] == '{')
                {
                    depth++;
                }
                else if (source[i] == '}')
                {
                    depth--;
                    if (depth == 0)
                    {
                        return source.Substring(openBrace, i - openBrace + 1);
                    }
                }
            }

            Assert.Fail("Expected matching closing brace for method `" + methodSignature + "`.");
            return string.Empty;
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
