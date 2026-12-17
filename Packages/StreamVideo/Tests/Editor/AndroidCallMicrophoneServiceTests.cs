#if STREAM_TESTS_ENABLED
using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using NUnit.Framework;
using StreamVideo.Core.Platform;
using UnityEditor;
using UnityEngine;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for the Android call microphone foreground service shipped with the package.
    /// </summary>
    internal sealed class AndroidCallMicrophoneServiceTests
    {
        [Test]
        public void When_reading_gradle_library_manifest_expect_microphone_foreground_service_only()
        {
            var document = XDocument.Load(PackageFile("Runtime", "Libs", "DeviceManagers", "Plugins", "Android",
                "StreamCallMicrophone.androidlib", "src", "main", "AndroidManifest.xml"));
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
            Assert.That(service.Attribute(android + "stopWithTask"), Is.Null,
                "stopWithTask would stop the service without onTaskRemoved, so a start already in flight could stay up.");
        }

        [Test]
        public void When_background_audio_disabled_expect_microphone_plugin_excluded()
        {
            var importer = AssetImporter.GetAtPath("Packages/io.getstream.video/Runtime/Libs/DeviceManagers/" +
                "Plugins/Android/StreamCallMicrophone.androidlib") as PluginImporter;
            Assert.That(importer, Is.Not.Null, "The microphone library must be imported as an Android plugin.");
            Assert.That(importer.DefineConstraints, Does.Contain("!" + MobileBackgroundAudio.DisableDefine),
                "Opting out must exclude the service and its permissions from the app.");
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
            Assert.That(java, Does.Contain("R.drawable.ic_stream_call_mic"),
                "The notification uses the shipped white status icon.");
            Assert.That(java, Does.Not.Contain("getApplicationInfo"),
                "The launcher icon is not a valid notification small icon.");
            Assert.That(java, Does.Contain("void onTaskRemoved"),
                "Removing the task must stop the service.");
            Assert.That(java, Does.Contain("requestStop"),
                "A stop requested before onStartCommand must be visible to that callback.");
            Assert.That(java, Does.Contain("if (!keepAlive)"),
                "A late onStartCommand after stop must not leave the service running.");
            Assert.That(java, Does.Contain("if (taskRemoved)"),
                "A start after the task is removed must not bring the service back.");
            Assert.That(java, Does.Contain("clearTaskRemoved"),
                "Returning to the app clears the task-removed block.");
            Assert.That(java, Does.Contain("boolean requestStart(Context context)"),
                "Unity needs an unambiguous boolean result for the service start request.");
            Assert.That(java, Does.Contain("context.startForegroundService(intent)"),
                "Java must resolve Android's ComponentName-returning API instead of a void JNI call.");
            Assert.That(java, Does.Contain("context.startService(intent)"),
                "Android versions before API 26 still need the legacy service start.");
            Assert.That(java, Does.Contain("if (component == null)"),
                "A missing service is not an accepted start.");
            Assert.That(client, Does.Contain("clearTaskRemoved"),
                "Resume clears the task-removed block before the service can start again.");
            Assert.That(java.IndexOf("startForeground(NOTIFICATION_ID", StringComparison.Ordinal),
                Is.LessThan(java.IndexOf("if (!keepAlive)", StringComparison.Ordinal)),
                "onStartCommand must call startForeground before it can stop, or Android kills the process.");
            Assert.That(java, Does.Contain("boolean hasStartFailed()"),
                "C# must distinguish a startForeground failure from a start that has not reported running yet.");
            Assert.That(java.IndexOf("startFailed = true", StringComparison.Ordinal),
                Is.GreaterThan(java.IndexOf("Unable to keep the microphone running in the background.", StringComparison.Ordinal)),
                "startForeground failing records the failure so the keeper can stop retrying it.");
            Assert.That(java.IndexOf("startFailed = false", StringComparison.Ordinal),
                Is.LessThan(java.IndexOf("keepAlive = true", StringComparison.Ordinal)),
                "A new start clears a previous failure before the service is asked to stay up.");
            Assert.That(client, Does.Contain("hasStartFailed"),
                "C# reads the failed-start flag before it starts the service again.");
            Assert.That(client, Does.Contain("service.CallStatic<bool>(\"requestStart\", activity)"),
                "The keeper needs the Java start result before onStartCommand runs.");
            Assert.That(client, Does.Contain("requestStop"),
                "C# stops the service without waiting for isRunning.");
            Assert.That(client, Does.Not.Contain("return running"),
                "Start must not treat a still-false isRunning as a rejected start.");
            var icon = File.ReadAllText(PackageFile(
                "Runtime", "Libs", "DeviceManagers", "Plugins", "Android",
                "StreamCallMicrophone.androidlib", "src", "main", "res", "drawable", "ic_stream_call_mic.xml"));
            Assert.That(icon, Does.Contain("#FFFFFFFF"),
                "The status icon is a white silhouette on a transparent background.");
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
