#if STREAM_TESTS_ENABLED
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using NUnit.Framework;
using StreamVideo.Core;
using StreamVideo.Core.DeviceManagers;
using StreamVideo.Core.StatefulModels;
using StreamVideo.Core.StatefulModels.Tracks;
using StreamVideo.Libs;
using UnityEngine;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Guards the public surface of <see cref="IStreamVideoClient"/>'s assemblies against implementation types.
    /// </summary>
    internal sealed class PublicApiSurfaceTests
    {
        [Test]
        public void When_inspecting_public_api_expect_no_webrtc_protobuf_or_dto_types()
        {
            var violations = new List<string>();
            foreach (var type in PublicTypes())
            {
                foreach (var (member, referenced) in VisibleSignatureTypes(type))
                {
                    if (IsForbidden(referenced))
                    {
                        violations.Add($"{type.FullName}.{member} -> {referenced.FullName}");
                    }
                }
            }

            Assert.That(violations, Is.Empty,
                "Public or protected signatures must not expose WebRTC, protobuf, or internal DTO types:\n" +
                string.Join("\n", violations));
        }

        [TestCase(typeof(IStreamTrack))]
        [TestCase(typeof(IStreamVideoTrack))]
        [TestCase(typeof(IStreamAudioTrack))]
        [TestCase(typeof(IStreamVideoCallParticipant))]
        [TestCase(typeof(IStreamVideoDeviceManager))]
        [TestCase(typeof(IStreamAudioDeviceManager))]
        [TestCase(typeof(BaseStreamTrack))]
        [TestCase(typeof(BaseStreamVideoTrack))]
        [TestCase(typeof(BaseStreamAudioTrack))]
        [TestCase(typeof(StreamVideoTrack))]
        [TestCase(typeof(StreamScreenShareTrack))]
        [TestCase(typeof(StreamAudioTrack))]
        [TestCase(typeof(StreamScreenShareAudioTrack))]
        public void When_type_is_owned_by_the_sdk_expect_not_publicly_disposable(Type type)
        {
            Assert.That(typeof(IDisposable).IsAssignableFrom(type), Is.False,
                $"{type.Name} is created and disposed by the SDK and must not expose IDisposable.");
        }

        [TestCase(typeof(StreamVideoTrack))]
        [TestCase(typeof(StreamScreenShareTrack))]
        [TestCase(typeof(StreamAudioTrack))]
        [TestCase(typeof(StreamScreenShareAudioTrack))]
        public void When_track_type_inspected_expect_sealed_without_public_constructors(Type type)
        {
            Assert.That(type.IsSealed, Is.True, $"{type.Name} must be sealed.");
            Assert.That(type.GetConstructors(BindingFlags.Instance | BindingFlags.Public), Is.Empty,
                $"{type.Name} is created by the SDK and must not have public constructors.");
        }

        [Test]
        public void When_inspecting_track_hierarchy_expect_sibling_types_under_shared_media_interfaces()
        {
            Assert.That(typeof(IStreamVideoTrack).IsAssignableFrom(typeof(StreamVideoTrack)), Is.True,
                "Camera video track must implement IStreamVideoTrack.");
            Assert.That(typeof(IStreamVideoTrack).IsAssignableFrom(typeof(StreamScreenShareTrack)), Is.True,
                "Screen-share video track must implement IStreamVideoTrack.");
            Assert.That(typeof(StreamVideoTrack).IsAssignableFrom(typeof(StreamScreenShareTrack)), Is.False,
                "Screen-share track must be a sibling of StreamVideoTrack so camera switch arms do not catch it.");

            Assert.That(typeof(IStreamAudioTrack).IsAssignableFrom(typeof(StreamAudioTrack)), Is.True,
                "Microphone audio track must implement IStreamAudioTrack.");
            Assert.That(typeof(IStreamAudioTrack).IsAssignableFrom(typeof(StreamScreenShareAudioTrack)), Is.True,
                "Screen-share audio track must implement IStreamAudioTrack.");
            Assert.That(typeof(StreamAudioTrack).IsAssignableFrom(typeof(StreamScreenShareAudioTrack)), Is.False,
                "Screen-share audio track must be a sibling of StreamAudioTrack so mic switch arms do not catch it.");

            var participantType = typeof(IStreamVideoCallParticipant);
            Assert.That(participantType.GetProperty(nameof(IStreamVideoCallParticipant.VideoTrack))?.PropertyType,
                Is.EqualTo(typeof(StreamVideoTrack)),
                "IStreamVideoCallParticipant.VideoTrack must be typed as StreamVideoTrack.");
            Assert.That(participantType.GetProperty(nameof(IStreamVideoCallParticipant.AudioTrack))?.PropertyType,
                Is.EqualTo(typeof(StreamAudioTrack)),
                "IStreamVideoCallParticipant.AudioTrack must be typed as StreamAudioTrack.");
            Assert.That(participantType.GetProperty(nameof(IStreamVideoCallParticipant.ScreenShareTrack))?.PropertyType,
                Is.EqualTo(typeof(StreamScreenShareTrack)),
                "IStreamVideoCallParticipant.ScreenShareTrack must be typed as StreamScreenShareTrack.");
            Assert.That(
                participantType.GetProperty(nameof(IStreamVideoCallParticipant.ScreenShareAudioTrack))?.PropertyType,
                Is.EqualTo(typeof(StreamScreenShareAudioTrack)),
                "IStreamVideoCallParticipant.ScreenShareAudioTrack must be typed as StreamScreenShareAudioTrack.");
        }

        [Test]
        public void When_inspecting_screen_share_options_expect_no_include_audio_member()
        {
            const BindingFlags anyMember = BindingFlags.Instance | BindingFlags.Static |
                                           BindingFlags.Public | BindingFlags.NonPublic;
            var optionsType = typeof(ScreenShareOptions);
            Assert.That(optionsType.IsSealed, Is.True, "ScreenShareOptions must remain sealed.");
            Assert.That(optionsType.GetProperty("IncludeAudio", anyMember), Is.Null,
                "ScreenShareOptions must not expose IncludeAudio while screen-share audio publishing is unsupported.");
            Assert.That(optionsType.GetField("IncludeAudio", anyMember), Is.Null,
                "ScreenShareOptions must not declare an IncludeAudio field.");
        }

        [Test]
        public void When_inspecting_public_api_expect_no_webcam_texture_exposed()
        {
            var violations = new List<string>();
            foreach (var type in PublicTypes())
            {
                foreach (var (member, referenced) in VisibleSignatureTypes(type))
                {
                    if (referenced == typeof(WebCamTexture))
                    {
                        violations.Add($"{type.FullName}.{member} -> {referenced.FullName}");
                    }
                }
            }

            Assert.That(violations, Is.Empty,
                "Public or protected signatures must not expose UnityEngine.WebCamTexture:\n" +
                string.Join("\n", violations));

            const BindingFlags anyMember = BindingFlags.Instance | BindingFlags.Static |
                                           BindingFlags.Public | BindingFlags.NonPublic;
            var videoDeviceManagerType = typeof(IStreamVideoDeviceManager);
            Assert.That(videoDeviceManagerType.GetMethod("GetSelectedDeviceWebCamTexture", anyMember), Is.Null,
                "IStreamVideoDeviceManager must not declare GetSelectedDeviceWebCamTexture.");

            var localPreviewMethod = videoDeviceManagerType.GetMethod(
                nameof(IStreamVideoDeviceManager.GetLocalPreviewTexture),
                BindingFlags.Instance | BindingFlags.Public);
            Assert.That(localPreviewMethod, Is.Not.Null,
                "IStreamVideoDeviceManager must keep GetLocalPreviewTexture as the public local preview API.");
            Assert.That(localPreviewMethod.ReturnType, Is.EqualTo(typeof(Texture)),
                "IStreamVideoDeviceManager.GetLocalPreviewTexture must return Texture.");
        }

        [Test]
        public void When_inspecting_video_device_manager_expect_typed_device_error_event_mirroring_audio()
        {
            var videoErrorEvent = typeof(IStreamVideoDeviceManager).GetEvent(
                nameof(IStreamVideoDeviceManager.DeviceError),
                BindingFlags.Instance | BindingFlags.Public);
            Assert.That(videoErrorEvent, Is.Not.Null,
                "IStreamVideoDeviceManager must expose a public DeviceError event.");
            Assert.That(videoErrorEvent.EventHandlerType, Is.EqualTo(typeof(VideoDeviceErrorHandler)),
                "IStreamVideoDeviceManager.DeviceError must use VideoDeviceErrorHandler.");

            var audioErrorEvent = typeof(IStreamAudioDeviceManager).GetEvent(
                nameof(IStreamAudioDeviceManager.DeviceError),
                BindingFlags.Instance | BindingFlags.Public);
            Assert.That(audioErrorEvent, Is.Not.Null,
                "IStreamAudioDeviceManager must keep its public DeviceError event.");
            Assert.That(audioErrorEvent.EventHandlerType, Is.EqualTo(typeof(AudioDeviceErrorHandler)),
                "IStreamAudioDeviceManager.DeviceError must use AudioDeviceErrorHandler.");

            Assert.That(typeof(VideoDeviceError).IsValueType, Is.True,
                "VideoDeviceError must be a value type mirroring AudioDeviceError.");
            Assert.That(typeof(IEquatable<VideoDeviceError>).IsAssignableFrom(typeof(VideoDeviceError)), Is.True,
                "VideoDeviceError must implement IEquatable<VideoDeviceError>.");
            Assert.That(Enum.GetNames(typeof(VideoDeviceErrorKind)),
                Is.EqualTo(new[] { nameof(VideoDeviceErrorKind.StartFailed), nameof(VideoDeviceErrorKind.StartTimedOut) }),
                "VideoDeviceErrorKind must define StartFailed and StartTimedOut matching AudioDeviceErrorKind.");
        }

        [Test]
        public void When_inspecting_client_public_api_expect_no_send_debug_logs_member()
        {
            const BindingFlags anyMember = BindingFlags.Instance | BindingFlags.Static |
                                           BindingFlags.Public | BindingFlags.NonPublic;
            Assert.That(typeof(IStreamVideoClient).GetMethod("SendDebugLogs", anyMember), Is.Null,
                "IStreamVideoClient must not expose SendDebugLogs under any compilation symbol.");

            Assert.That(typeof(StreamVideoClient).GetMethod("SendDebugLogs",
                    BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public), Is.Null,
                "StreamVideoClient must not expose SendDebugLogs as a public method.");

            // CI compiles without STREAM_DEBUG_ENABLED, so also assert against source text to catch
            // preprocessor-guarded public declarations that reflection cannot see in default builds.
            var interfaceSource = File.ReadAllText(PackageFile("Runtime", "Core", "IStreamVideoClient.cs"));
            Assert.That(interfaceSource, Does.Not.Contain("SendDebugLogs"),
                "IStreamVideoClient.cs must not declare SendDebugLogs under any compilation symbol.");

            var clientSource = File.ReadAllText(PackageFile("Runtime", "Core", "StreamVideoClient.cs"));
            Assert.That(
                Regex.IsMatch(clientSource, @"\bpublic\s+(?:[\w<>\.\?,\[\]]+\s+)+SendDebugLogs\s*\("),
                Is.False,
                "StreamVideoClient.cs must not declare a public SendDebugLogs method under any compilation symbol.");
            Assert.That(
                Regex.IsMatch(clientSource, @"\bIStreamVideoClient\s*\.\s*SendDebugLogs\b"),
                Is.False,
                "StreamVideoClient.cs must not explicitly implement IStreamVideoClient.SendDebugLogs.");
        }

        [Test]
        public void When_inspecting_query_members_signature_expect_optional_cancellation_token_last()
        {
            var methods = typeof(IStreamCall)
                .GetMethods(BindingFlags.Instance | BindingFlags.Public)
                .Where(m => m.Name == nameof(IStreamCall.QueryMembersAsync))
                .ToArray();
            Assert.That(methods.Length, Is.EqualTo(1),
                "IStreamCall.QueryMembersAsync must remain a single method rather than adding an overload.");

            var parameters = methods[0].GetParameters();
            Assert.That(parameters.Length, Is.EqualTo(6),
                "IStreamCall.QueryMembersAsync must have 6 parameters (filters, sort, limit, prev, next, cancellationToken).");

            var lastParam = parameters[parameters.Length - 1];
            Assert.That(lastParam.ParameterType, Is.EqualTo(typeof(CancellationToken)),
                "The final parameter of IStreamCall.QueryMembersAsync must be CancellationToken.");
            Assert.That(lastParam.Name, Is.EqualTo("cancellationToken"),
                "The final parameter of IStreamCall.QueryMembersAsync must be named cancellationToken.");
            Assert.That(lastParam.IsOptional, Is.True,
                "The final CancellationToken parameter of IStreamCall.QueryMembersAsync must be optional.");
        }

        private static readonly string[] ForbiddenNamespacePrefixes =
        {
            "Unity.WebRTC",
            "Google.Protobuf",
            "StreamVideo.v1",
            "StreamVideo.Core.InternalDTO",
        };

        private static IEnumerable<Type> PublicTypes()
            => new[] { typeof(IStreamVideoClient).Assembly, typeof(StreamDependenciesFactory).Assembly }
                .SelectMany(a => a.GetTypes())
                .Where(t => t.IsVisible);

        private static bool IsForbidden(Type type)
        {
            var ns = type.Namespace ?? string.Empty;
            return ForbiddenNamespacePrefixes.Any(p => ns == p || ns.StartsWith(p + "."));
        }

        private static IEnumerable<(string member, Type referenced)> VisibleSignatureTypes(Type type)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance |
                                       BindingFlags.Static | BindingFlags.DeclaredOnly;
            var includeProtected = !type.IsSealed;

            bool IsVisible(MethodBase m)
                => m != null && (m.IsPublic || (includeProtected && (m.IsFamily || m.IsFamilyOrAssembly)));

            var references = new List<(string, Type)>();

            void Add(string member, Type t)
            {
                foreach (var flattened in Flatten(t))
                {
                    references.Add((member, flattened));
                }
            }

            if (type.BaseType != null)
            {
                Add("<base>", type.BaseType);
            }

            foreach (var i in type.GetInterfaces().Where(i => i.IsVisible))
            {
                Add("<interface>", i);
            }

            foreach (var c in type.GetConstructors(flags).Where(IsVisible))
            {
                foreach (var p in c.GetParameters())
                {
                    Add(".ctor", p.ParameterType);
                }
            }

            foreach (var m in type.GetMethods(flags).Where(IsVisible))
            {
                Add(m.Name, m.ReturnType);
                foreach (var p in m.GetParameters())
                {
                    Add(m.Name, p.ParameterType);
                }
            }

            foreach (var f in type.GetFields(flags)
                         .Where(f => f.IsPublic || (includeProtected && (f.IsFamily || f.IsFamilyOrAssembly))))
            {
                Add(f.Name, f.FieldType);
            }

            foreach (var p in type.GetProperties(flags)
                         .Where(p => IsVisible(p.GetGetMethod(true)) || IsVisible(p.GetSetMethod(true))))
            {
                Add(p.Name, p.PropertyType);
            }

            foreach (var e in type.GetEvents(flags).Where(e => IsVisible(e.GetAddMethod(true))))
            {
                Add(e.Name, e.EventHandlerType);
            }

            return references;
        }

        private static IEnumerable<Type> Flatten(Type type)
        {
            if (type.HasElementType)
            {
                return Flatten(type.GetElementType());
            }

            if (type.IsGenericType)
            {
                return new[] { type.GetGenericTypeDefinition() }
                    .Concat(type.GetGenericArguments().SelectMany(Flatten));
            }

            return type.IsGenericParameter ? Enumerable.Empty<Type>() : new[] { type };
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
