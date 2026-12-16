#if STREAM_TESTS_ENABLED
using System.IO;
using System.Linq;
using System.Xml.Linq;
using NUnit.Framework;
using UnityEngine;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for the Android call microphone foreground service shipped with the package.
    /// </summary>
    internal sealed class AndroidCallMicrophoneServiceTests
    {
        [Test]
        public void When_manifest_merged_expect_microphone_foreground_service_only()
        {
            var document = XDocument.Load(PackageFile("Runtime", "Libs", "DeviceManagers", "Plugins", "Android",
                "AndroidManifest.xml"));
            XNamespace android = "http://schemas.android.com/apk/res/android";

            var permissions = document.Descendants("uses-permission")
                .Select(element => (string)element.Attribute(android + "name"))
                .ToList();
            var service = document.Descendants("service").Single();

            Assert.That(permissions, Does.Contain("android.permission.RECORD_AUDIO"),
                "Microphone capture still requires RECORD_AUDIO.");
            Assert.That(permissions, Does.Contain("android.permission.FOREGROUND_SERVICE"),
                "A foreground service requires FOREGROUND_SERVICE.");
            Assert.That(permissions, Does.Contain("android.permission.FOREGROUND_SERVICE_MICROPHONE"),
                "Android 14 requires the microphone foreground-service permission.");
            Assert.That(permissions, Does.Not.Contain("android.permission.FOREGROUND_SERVICE_PHONE_CALL"),
                "The call service is not a Telecom phone-call service.");
            Assert.That(permissions, Does.Not.Contain("android.permission.FOREGROUND_SERVICE_CAMERA"),
                "Video keeps suspending in the background, so the service does not use the camera type.");
            Assert.That(permissions, Does.Not.Contain("android.permission.FOREGROUND_SERVICE_MEDIA_PROJECTION"),
                "Screen share is not part of the background microphone service.");

            Assert.That((string)service.Attribute(android + "name"), Is.EqualTo(ServiceClass),
                "The service class must match the Java type the client starts.");
            Assert.That((string)service.Attribute(android + "exported"), Is.EqualTo("false"),
                "Other apps must not start the call microphone service.");
            Assert.That((string)service.Attribute(android + "foregroundServiceType"), Is.EqualTo("microphone"),
                "The foreground service type is microphone only.");
        }

        [Test]
        public void When_service_sources_expect_microphone_type_and_no_telecom()
        {
            var java = File.ReadAllText(PackageFile(
                "Runtime", "Libs", "DeviceManagers", "Plugins", "Android",
                "StreamCallMicrophone.androidlib", "src", "main", "java", "io", "getstream", "video", "unity",
                "CallMicrophoneForegroundService.java"));
            var client = File.ReadAllText(PackageFile(
                "Runtime", "Core", "Platform", "AndroidCallMicrophoneForegroundService.cs"));
            var proguard = File.ReadAllText(PackageFile(
                "Runtime", "Libs", "DeviceManagers", "Plugins", "Android",
                "StreamCallMicrophone.androidlib", "proguard-rules.pro"));

            Assert.That(java, Does.Contain("class CallMicrophoneForegroundService"),
                "The Java service class must exist.");
            Assert.That(java, Does.Contain("FOREGROUND_SERVICE_TYPE_MICROPHONE = 128"),
                "startForeground must use the microphone service type.");
            Assert.That(java, Does.Contain("startForeground"),
                "The service has to promote itself to the foreground.");
            Assert.That(java, Does.Not.Contain("phoneCall"),
                "The service must not request the phone-call type.");
            Assert.That(java, Does.Not.Contain("Telecom"),
                "Telecom is not part of background microphone capture.");
            Assert.That(client, Does.Contain(ServiceClass),
                "C# must start the same service class the manifest declares.");
            Assert.That(proguard, Does.Contain(ServiceClass),
                "R8 must keep the service class referenced from the manifest and from C#.");
        }

        private const string ServiceClass = "io.getstream.video.unity.CallMicrophoneForegroundService";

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
