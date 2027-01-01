#if STREAM_TESTS_ENABLED
using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using StreamVideo.Core;
using StreamVideo.Core.Configs;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Core.LowLevelClient.WebSockets;
using StreamVideo.Core.Platform;
using StreamVideo.Core.State;
using StreamVideo.Core.StatefulModels;
using StreamVideo.Libs.Websockets;
using StreamVideo.Tests.Shared;
using UnityEngine.TestTools;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for <see cref="StreamClientConfig"/> snapshotting and <see cref="StreamClientConfig.Default"/> isolation.
    /// </summary>
    internal sealed class StreamClientConfigTests
    {
        [Test]
        public void When_accessing_default_repeatedly_expect_fresh_isolated_instances()
        {
            var first = StreamClientConfig.Default;
            MutateAllFields(
                first,
                StreamLogLevel.Debug,
                reconnectTimeoutSeconds: 42f,
                enableRed: true,
                enableDtx: true,
                suspendAudioOnBackground: true,
                iosMixWithOthers: false,
                defaultResolution: VideoResolution.Res_240p);

            var second = StreamClientConfig.Default;

            Assert.That(second, Is.Not.SameAs(first),
                "StreamClientConfig.Default must return a fresh instance on each access.");
            Assert.That(second.Audio, Is.Not.SameAs(first.Audio),
                "StreamClientConfig.Default must not share a mutable Audio config.");
            Assert.That(second.Video, Is.Not.SameAs(first.Video),
                "StreamClientConfig.Default must not share a mutable Video config.");
            AssertConfigValues(
                second,
                StreamLogLevel.FailureOnly,
                reconnectTimeoutSeconds: 0f,
                enableRed: false,
                enableDtx: false,
                suspendAudioOnBackground: false,
                iosMixWithOthers: true,
                defaultResolution: VideoResolution.Res_1080p,
                "Mutating a previously fetched StreamClientConfig.Default must not affect subsequent reads.");
        }

        [Test]
        public void When_cloning_config_expect_deep_copy_isolated_from_source()
        {
            var source = new StreamClientConfig();
            MutateAllFields(
                source,
                StreamLogLevel.Debug,
                reconnectTimeoutSeconds: 30f,
                enableRed: true,
                enableDtx: true,
                suspendAudioOnBackground: true,
                iosMixWithOthers: false,
                defaultResolution: VideoResolution.Res_720p);

            var clone = source.Clone();

            Assert.That(clone, Is.Not.SameAs(source),
                "Clone must return a new StreamClientConfig instance.");
            Assert.That(clone.Audio, Is.Not.SameAs(source.Audio),
                "Clone must return a new StreamAudioConfig instance.");
            Assert.That(clone.Video, Is.Not.SameAs(source.Video),
                "Clone must return a new StreamVideoConfig instance.");

            MutateAllFields(
                source,
                StreamLogLevel.Disabled,
                reconnectTimeoutSeconds: 99f,
                enableRed: false,
                enableDtx: false,
                suspendAudioOnBackground: false,
                iosMixWithOthers: true,
                defaultResolution: VideoResolution.Res_144p);

            AssertConfigValues(
                clone,
                StreamLogLevel.Debug,
                reconnectTimeoutSeconds: 30f,
                enableRed: true,
                enableDtx: true,
                suspendAudioOnBackground: true,
                iosMixWithOthers: false,
                defaultResolution: VideoResolution.Res_720p,
                "Mutating the source config after Clone must not affect the snapshot.");
        }

        [Test]
        public void When_inspecting_config_types_expect_clone_covers_every_public_property()
        {
            AssertPublicPropertiesMatch(typeof(StreamClientConfig), new[]
            {
                nameof(StreamClientConfig.LogLevel),
                nameof(StreamClientConfig.Audio),
                nameof(StreamClientConfig.Video),
                nameof(StreamClientConfig.ReconnectTimeoutSeconds),
            });
            AssertPublicPropertiesMatch(typeof(StreamAudioConfig), new[]
            {
                nameof(StreamAudioConfig.EnableRed),
                nameof(StreamAudioConfig.EnableDtx),
                nameof(StreamAudioConfig.SuspendAudioOnBackground),
                nameof(StreamAudioConfig.IosMixWithOthers),
            });
            AssertPublicPropertiesMatch(typeof(StreamVideoConfig), new[]
            {
                nameof(StreamVideoConfig.DefaultParticipantVideoResolution),
            });
        }

        [Test]
        public void When_creating_two_clients_from_default_and_mutating_default_expect_neither_client_changes()
        {
            var defaultConfig = StreamClientConfig.Default;
            using (var clientA = (StreamVideoClient)StreamVideoClient.CreateDefaultClient())
            using (var clientB = (StreamVideoClient)StreamVideoClient.CreateDefaultClient(defaultConfig))
            {
                MutateAllFields(
                    defaultConfig,
                    StreamLogLevel.Debug,
                    reconnectTimeoutSeconds: 25f,
                    enableRed: true,
                    enableDtx: true,
                    suspendAudioOnBackground: true,
                    iosMixWithOthers: false,
                    defaultResolution: VideoResolution.Res_240p);

                MutateAllFields(
                    StreamClientConfig.Default,
                    StreamLogLevel.All,
                    reconnectTimeoutSeconds: 50f,
                    enableRed: true,
                    enableDtx: true,
                    suspendAudioOnBackground: true,
                    iosMixWithOthers: false,
                    defaultResolution: VideoResolution.Res_360p);

                var clientAConfig = GetClientConfig(clientA);
                var clientBConfig = GetClientConfig(clientB);
                var rtcAConfig = GetRtcSessionConfig(((IInternalStreamVideoClient)clientA).InternalLowLevelClient.RtcSession);
                var rtcBConfig = GetRtcSessionConfig(((IInternalStreamVideoClient)clientB).InternalLowLevelClient.RtcSession);

                Assert.That(clientAConfig, Is.Not.SameAs(clientBConfig),
                    "Two clients created from defaults must not share a StreamClientConfig instance.");
                Assert.That(clientBConfig, Is.Not.SameAs(defaultConfig),
                    "Client must not retain a live reference to the caller's config instance.");
                Assert.That(rtcAConfig, Is.Not.SameAs(rtcBConfig),
                    "RtcSessions across clients must not share a StreamClientConfig instance.");
                Assert.That(rtcBConfig, Is.Not.SameAs(defaultConfig),
                    "RtcSession must not retain a live reference to the caller's config instance.");

                AssertConfigValues(
                    clientAConfig,
                    StreamLogLevel.FailureOnly,
                    reconnectTimeoutSeconds: 0f,
                    enableRed: false,
                    enableDtx: false,
                    suspendAudioOnBackground: false,
                    iosMixWithOthers: true,
                    defaultResolution: VideoResolution.Res_1080p,
                    "Client A must retain default configuration values after Default is mutated.");
                AssertConfigValues(
                    clientBConfig,
                    StreamLogLevel.FailureOnly,
                    reconnectTimeoutSeconds: 0f,
                    enableRed: false,
                    enableDtx: false,
                    suspendAudioOnBackground: false,
                    iosMixWithOthers: true,
                    defaultResolution: VideoResolution.Res_1080p,
                    "Client B must retain default configuration values after its original config and Default are mutated.");
                AssertConfigValues(
                    rtcAConfig,
                    StreamLogLevel.FailureOnly,
                    reconnectTimeoutSeconds: 0f,
                    enableRed: false,
                    enableDtx: false,
                    suspendAudioOnBackground: false,
                    iosMixWithOthers: true,
                    defaultResolution: VideoResolution.Res_1080p,
                    "Client A RtcSession must retain default configuration values.");
                AssertConfigValues(
                    rtcBConfig,
                    StreamLogLevel.FailureOnly,
                    reconnectTimeoutSeconds: 0f,
                    enableRed: false,
                    enableDtx: false,
                    suspendAudioOnBackground: false,
                    iosMixWithOthers: true,
                    defaultResolution: VideoResolution.Res_1080p,
                    "Client B RtcSession must retain default configuration values.");
            }
        }

        [Test]
        public void When_creating_two_clients_from_same_config_and_mutating_original_expect_clients_keep_snapshot()
        {
            var sharedConfig = new StreamClientConfig();
            MutateAllFields(
                sharedConfig,
                StreamLogLevel.Debug,
                reconnectTimeoutSeconds: 15f,
                enableRed: true,
                enableDtx: true,
                suspendAudioOnBackground: true,
                iosMixWithOthers: false,
                defaultResolution: VideoResolution.Res_720p);

            using (var clientA = (StreamVideoClient)StreamVideoClient.CreateDefaultClient(sharedConfig))
            using (var clientB = (StreamVideoClient)StreamVideoClient.CreateDefaultClient(sharedConfig))
            {
                MutateAllFields(
                    sharedConfig,
                    StreamLogLevel.Disabled,
                    reconnectTimeoutSeconds: 99f,
                    enableRed: false,
                    enableDtx: false,
                    suspendAudioOnBackground: false,
                    iosMixWithOthers: true,
                    defaultResolution: VideoResolution.Res_144p);

                AssertConfigValues(
                    GetClientConfig(clientA),
                    StreamLogLevel.Debug,
                    reconnectTimeoutSeconds: 15f,
                    enableRed: true,
                    enableDtx: true,
                    suspendAudioOnBackground: true,
                    iosMixWithOthers: false,
                    defaultResolution: VideoResolution.Res_720p,
                    "Client A must keep its snapshotted config after the shared caller config is mutated.");
                AssertConfigValues(
                    GetClientConfig(clientB),
                    StreamLogLevel.Debug,
                    reconnectTimeoutSeconds: 15f,
                    enableRed: true,
                    enableDtx: true,
                    suspendAudioOnBackground: true,
                    iosMixWithOthers: false,
                    defaultResolution: VideoResolution.Res_720p,
                    "Client B must keep its snapshotted config after the shared caller config is mutated.");

                Assert.That(CreateSfuWebsocketIsDebugMode(clientA), Is.True,
                    "Client A SFU WebSocket factory must use the snapshotted LogLevel rather than the mutated caller config.");
                Assert.That(CreateSfuWebsocketIsDebugMode(clientB), Is.True,
                    "Client B SFU WebSocket factory must use the snapshotted LogLevel rather than the mutated caller config.");
            }
        }

        [UnityTest]
        public IEnumerator When_mutating_reconnect_timeout_after_client_creation_expect_recovery_uses_snapshotted_timeout()
            => When_mutating_reconnect_timeout_after_client_creation_expect_recovery_uses_snapshotted_timeout_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        private async Task When_mutating_reconnect_timeout_after_client_creation_expect_recovery_uses_snapshotted_timeout_Async()
        {
            var config = new StreamClientConfig { ReconnectTimeoutSeconds = 0f };
            using (var harness = new RtcSessionRecoveryHarness(config))
            {
                // Mutating the caller's config after client construction must not enable a timeout.
                config.ReconnectTimeoutSeconds = 5f;
                await harness.ConnectAndJoinAsync();

                harness.Network.SetOnline(false);
                await harness.AdvanceSecondsAsync(15);

                Assert.That(harness.Session.CallState, Is.EqualTo(CallingState.Offline),
                    "Mutating ReconnectTimeoutSeconds on the caller config after creation must not cause an offline call to time out.");
                Assert.That(harness.StateTransitions.Select(t => t.current), Has.No.Member(CallingState.ReconnectingFailed),
                    "Mutating ReconnectTimeoutSeconds after creation must not trigger ReconnectingFailed.");
            }
        }

        [UnityTest]
        public IEnumerator When_mutating_audio_and_video_config_after_client_creation_expect_runtime_uses_snapshotted_values()
            => When_mutating_audio_and_video_config_after_client_creation_expect_runtime_uses_snapshotted_values_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        private async Task When_mutating_audio_and_video_config_after_client_creation_expect_runtime_uses_snapshotted_values_Async()
        {
            var config = new StreamClientConfig
            {
                LogLevel = StreamLogLevel.FailureOnly,
                Audio =
                {
                    EnableRed = true,
                    EnableDtx = true,
                    SuspendAudioOnBackground = false,
                    IosMixWithOthers = false,
                },
                Video =
                {
                    DefaultParticipantVideoResolution = VideoResolution.Res_720p,
                },
            };

            using (var harness = new RtcSessionRecoveryHarness(config))
            {
                MutateAllFields(
                    config,
                    StreamLogLevel.Debug,
                    reconnectTimeoutSeconds: 5f,
                    enableRed: false,
                    enableDtx: false,
                    suspendAudioOnBackground: true,
                    iosMixWithOthers: true,
                    defaultResolution: VideoResolution.Res_144p);

                await harness.ConnectAndJoinAsync();

                var publisher = harness.PeerConnections.CreatedPublishers.Last();
                var publisherAudioConfig = GetPrivateField<StreamAudioConfig>(publisher, "_audioConfig");
                var sessionAudioConfig = GetRtcSessionConfig(harness.Session).Audio;
                Assert.That(publisherAudioConfig, Is.Not.SameAs(config.Audio),
                    "PublisherPeerConnection must not alias the caller's StreamAudioConfig.");
                Assert.That(publisherAudioConfig, Is.Not.SameAs(sessionAudioConfig),
                    "PublisherPeerConnection must snapshot its audio config rather than share RtcSession's.");
                Assert.That(publisherAudioConfig.EnableRed, Is.True,
                    "PublisherPeerConnection must observe the snapshotted EnableRed value.");
                Assert.That(publisherAudioConfig.EnableDtx, Is.True,
                    "PublisherPeerConnection must observe the snapshotted EnableDtx value.");
                Assert.That(sessionAudioConfig.IosMixWithOthers, Is.False,
                    "RtcSession must observe the snapshotted IosMixWithOthers value rather than post-construction mutations.");

                var requestedResolution = InvokeGetRequestedVideoResolution(harness.Session, participant: null);
                Assert.That(requestedResolution, Is.EqualTo(VideoResolution.Res_720p),
                    "RtcSession must observe the snapshotted DefaultParticipantVideoResolution rather than post-construction mutations.");

                harness.Client.EnableMobilePauseForTests();
                ReplaceBackgroundSession(harness.Client, new CallBackgroundAudioSession(
                    backgroundAudioEnabled: true,
                    new CallMicrophoneBackgroundKeeper(Substitute.For<ICallMicrophoneForegroundService>()),
                    healthTimer: null));
                harness.Client.OnApplicationPause(true);

                Assert.That(GetPrivateField<bool>(harness.Session, "_publisherAudioSuspended"), Is.False,
                    "OnApplicationPause must observe the snapshotted SuspendAudioOnBackground value (false) rather than post-construction mutations (true).");
            }
        }

        private static void MutateAllFields(
            StreamClientConfig config,
            StreamLogLevel logLevel,
            float reconnectTimeoutSeconds,
            bool enableRed,
            bool enableDtx,
            bool suspendAudioOnBackground,
            bool iosMixWithOthers,
            VideoResolution defaultResolution)
        {
            config.LogLevel = logLevel;
            config.ReconnectTimeoutSeconds = reconnectTimeoutSeconds;
            config.Audio.EnableRed = enableRed;
            config.Audio.EnableDtx = enableDtx;
            config.Audio.SuspendAudioOnBackground = suspendAudioOnBackground;
            config.Audio.IosMixWithOthers = iosMixWithOthers;
            config.Video.DefaultParticipantVideoResolution = defaultResolution;
        }

        private static void AssertConfigValues(
            StreamClientConfig config,
            StreamLogLevel logLevel,
            float reconnectTimeoutSeconds,
            bool enableRed,
            bool enableDtx,
            bool suspendAudioOnBackground,
            bool iosMixWithOthers,
            VideoResolution defaultResolution,
            string context)
        {
            Assert.That(config.LogLevel, Is.EqualTo(logLevel),
                $"{context} (LogLevel mismatch)");
            Assert.That(config.ReconnectTimeoutSeconds, Is.EqualTo(reconnectTimeoutSeconds),
                $"{context} (ReconnectTimeoutSeconds mismatch)");
            Assert.That(config.Audio.EnableRed, Is.EqualTo(enableRed),
                $"{context} (Audio.EnableRed mismatch)");
            Assert.That(config.Audio.EnableDtx, Is.EqualTo(enableDtx),
                $"{context} (Audio.EnableDtx mismatch)");
            Assert.That(config.Audio.SuspendAudioOnBackground, Is.EqualTo(suspendAudioOnBackground),
                $"{context} (Audio.SuspendAudioOnBackground mismatch)");
            Assert.That(config.Audio.IosMixWithOthers, Is.EqualTo(iosMixWithOthers),
                $"{context} (Audio.IosMixWithOthers mismatch)");
            Assert.That(config.Video.DefaultParticipantVideoResolution, Is.EqualTo(defaultResolution),
                $"{context} (Video.DefaultParticipantVideoResolution mismatch)");
        }

        private static void AssertPublicPropertiesMatch(Type configType, string[] expectedProperties)
        {
            var actualProperties = configType
                .GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Select(p => p.Name)
                .ToArray();

            Assert.That(actualProperties, Is.EquivalentTo(expectedProperties),
                $"{configType.Name} properties changed. Update Clone() and StreamClientConfigTests to snapshot every new property.");
        }

        private static StreamClientConfig GetClientConfig(StreamVideoClient client)
            => GetPrivateField<StreamClientConfig>(client, "_config");

        private static StreamClientConfig GetRtcSessionConfig(RtcSession session)
            => GetPrivateField<StreamClientConfig>(session, "_config");

        private static bool CreateSfuWebsocketIsDebugMode(StreamVideoClient client)
        {
            var rtcSession = ((IInternalStreamVideoClient)client).InternalLowLevelClient.RtcSession;
            var sfuFactory = GetPrivateField<SfuWebSocketFactory>(rtcSession, "_sfuWebSocketFactory");
            var socketFactory = GetPrivateField<Func<IWebsocketClient>>(sfuFactory, "_websocketClientFactory");
            using (var ws = socketFactory())
            {
                return GetPrivateField<bool>(ws, "_isDebugMode");
            }
        }

        private static VideoResolution InvokeGetRequestedVideoResolution(
            RtcSession session,
            IStreamVideoCallParticipant participant)
        {
            var method = typeof(RtcSession).GetMethod(
                "GetRequestedVideoResolution",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(method, Is.Not.Null, "RtcSession.GetRequestedVideoResolution should exist.");
            return (VideoResolution)method.Invoke(session, new object[] { participant });
        }

        private static void ReplaceBackgroundSession(StreamVideoClient client, CallBackgroundAudioSession session)
        {
            var field = typeof(StreamVideoClient).GetField(
                "_backgroundAudio", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, "StreamVideoClient._backgroundAudio should exist.");
            var previous = (CallBackgroundAudioSession)field.GetValue(client);
            previous.Dispose();
            field.SetValue(client, session);
        }

        private static T GetPrivateField<T>(object target, string fieldName)
        {
            var type = target.GetType();
            FieldInfo field = null;
            while (type != null && field == null)
            {
                field = type.GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                type = type.BaseType;
            }

            Assert.That(field, Is.Not.Null, $"{target.GetType().Name}.{fieldName} should exist.");
            return (T)field.GetValue(target);
        }
    }
}
#endif
