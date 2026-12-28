#if STREAM_TESTS_ENABLED
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.Serialization;
using NSubstitute;
using NUnit.Framework;
using StreamVideo.Core;
using StreamVideo.Core.Configs;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Core.LowLevelClient.WebSockets;
using StreamVideo.Core.Models;
using StreamVideo.Core.Models.Sfu;
using StreamVideo.Core.State;
using StreamVideo.Core.State.Caches;
using StreamVideo.Core.StatefulModels;
using StreamVideo.Libs.Logs;
using StreamVideo.Libs.NetworkMonitors;
using StreamVideo.Libs.Serialization;
using StreamVideo.Libs.Time;
using StreamVideo.v1.Sfu.Events;
using StreamVideo.v1.Sfu.Models;
using StreamVideo.v1.Sfu.Signal;
using PublicConnectionQuality = StreamVideo.Core.Models.Sfu.ConnectionQuality;
using PublishTrackType = StreamVideo.Core.Models.Sfu.TrackType;
using SfuConnectionQuality = StreamVideo.v1.Sfu.Models.ConnectionQuality;
using SfuTrackType = StreamVideo.v1.Sfu.Models.TrackType;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for <see cref="TrackTypeExt"/> and <see cref="ConnectionQualityExt"/> handling of unknown SFU enum values.
    /// </summary>
    internal sealed class SfuEnumConversionTests
    {
        [Test]
        public void When_converting_unknown_sfu_track_type_expect_unspecified_without_throwing()
        {
            Assert.That(((SfuTrackType)99).ToPublicEnum(), Is.EqualTo(PublishTrackType.Unspecified),
                "Unknown positive SFU TrackType values must map to TrackType.Unspecified without throwing.");
            Assert.That(((SfuTrackType)(-1)).ToPublicEnum(), Is.EqualTo(PublishTrackType.Unspecified),
                "Unknown negative SFU TrackType values must map to TrackType.Unspecified without throwing.");

            Assert.That(SfuTrackType.Unspecified.ToPublicEnum(), Is.EqualTo(PublishTrackType.Unspecified),
                "Unspecified must map to TrackType.Unspecified.");
            Assert.That(SfuTrackType.Audio.ToPublicEnum(), Is.EqualTo(PublishTrackType.Audio),
                "Audio must map to TrackType.Audio.");
            Assert.That(SfuTrackType.Video.ToPublicEnum(), Is.EqualTo(PublishTrackType.Video),
                "Video must map to TrackType.Video.");
            Assert.That(SfuTrackType.ScreenShare.ToPublicEnum(), Is.EqualTo(PublishTrackType.ScreenShare),
                "ScreenShare must map to TrackType.ScreenShare.");
            Assert.That(SfuTrackType.ScreenShareAudio.ToPublicEnum(), Is.EqualTo(PublishTrackType.ScreenShareAudio),
                "ScreenShareAudio must map to TrackType.ScreenShareAudio.");
        }

        [Test]
        public void When_converting_unknown_sfu_connection_quality_expect_unspecified_without_throwing()
        {
            Assert.That(((SfuConnectionQuality)99).ToPublicEnum(), Is.EqualTo(PublicConnectionQuality.Unspecified),
                "Unknown positive SFU ConnectionQuality values must map to ConnectionQuality.Unspecified without throwing.");
            Assert.That(((SfuConnectionQuality)(-1)).ToPublicEnum(), Is.EqualTo(PublicConnectionQuality.Unspecified),
                "Unknown negative SFU ConnectionQuality values must map to ConnectionQuality.Unspecified without throwing.");

            Assert.That(SfuConnectionQuality.Unspecified.ToPublicEnum(), Is.EqualTo(PublicConnectionQuality.Unspecified),
                "Unspecified must map to ConnectionQuality.Unspecified.");
            Assert.That(SfuConnectionQuality.Poor.ToPublicEnum(), Is.EqualTo(PublicConnectionQuality.Poor),
                "Poor must map to ConnectionQuality.Poor.");
            Assert.That(SfuConnectionQuality.Good.ToPublicEnum(), Is.EqualTo(PublicConnectionQuality.Good),
                "Good must map to ConnectionQuality.Good.");
            Assert.That(SfuConnectionQuality.Excellent.ToPublicEnum(), Is.EqualTo(PublicConnectionQuality.Excellent),
                "Excellent must map to ConnectionQuality.Excellent.");
        }

        [Test]
        public void When_try_get_track_type_called_with_null_empty_or_unknown_expect_false_without_throwing()
        {
            Assert.That(TrackTypeExt.TryGetTrackType(null, out var nullResult), Is.False,
                "TryGetTrackType must return false for null without throwing NullReferenceException.");
            Assert.That(nullResult, Is.EqualTo(PublishTrackType.Unspecified),
                "TryGetTrackType must set out parameter to Unspecified for null.");

            Assert.That(TrackTypeExt.TryGetTrackType(string.Empty, out var emptyResult), Is.False,
                "TryGetTrackType must return false for empty string.");
            Assert.That(emptyResult, Is.EqualTo(PublishTrackType.Unspecified),
                "TryGetTrackType must set out parameter to Unspecified for empty string.");

            Assert.That(TrackTypeExt.TryGetTrackType("TRACK_TYPE_FUTURE_99", out var unknownResult), Is.False,
                "TryGetTrackType must return false for unknown track type names.");
            Assert.That(unknownResult, Is.EqualTo(PublishTrackType.Unspecified),
                "TryGetTrackType must set out parameter to Unspecified for unknown names.");

            Assert.That(TrackTypeExt.TryGetTrackType("TRACK_TYPE_VIDEO", out var upperVideo), Is.True,
                "TryGetTrackType must recognize uppercase proto OriginalName values.");
            Assert.That(upperVideo, Is.EqualTo(PublishTrackType.Video),
                "Uppercase TRACK_TYPE_VIDEO must resolve to TrackType.Video.");

            Assert.That(TrackTypeExt.TryGetTrackType("track_type_screen_share", out var lowerScreenShare), Is.True,
                "TryGetTrackType must recognize lowercase proto OriginalName values.");
            Assert.That(lowerScreenShare, Is.EqualTo(PublishTrackType.ScreenShare),
                "Lowercase track_type_screen_share must resolve to TrackType.ScreenShare.");
        }

        [Test]
        public void When_remote_participant_publishes_unknown_track_and_quality_expect_ignored_and_not_subscribed()
        {
            var factory = Substitute.For<ISfuWebSocketFactory>();
            factory.Create().Returns(Substitute.For<ISfuWebSocket>());

            using (var session = new RtcSession(
                factory,
                _ => null,
                Substitute.For<ILogs>(),
                Substitute.For<ISerializer>(),
                Substitute.For<ITimeService>(),
                null,
                StreamClientConfig.Default,
                Substitute.For<INetworkMonitor>()))
            {
                session.SessionId.Regenerate();

                var context = CreateContext(session);
                var call = new StreamCall("test:unknown-sfu-enums", Substitute.For<ICacheRepository<StreamCall>>(), context);
                var remote = new StreamVideoCallParticipant(
                    "remote-session",
                    Substitute.For<ICacheRepository<StreamVideoCallParticipant>>(),
                    context);

                var initialDto = new Participant
                {
                    SessionId = "remote-session",
                    UserId = "remote-user",
                    ConnectionQuality = SfuConnectionQuality.Poor
                };
                ((IUpdateableFrom<Participant, StreamVideoCallParticipant>)remote)
                    .UpdateFromDto(initialDto, Substitute.For<ICache>());
                Assert.That(remote.ConnectionQuality, Is.EqualTo(PublicConnectionQuality.Poor),
                    "Precondition: ConnectionQuality must start non-Unspecified before testing unknown DTO mapping.");

                var dto = new Participant
                {
                    SessionId = "remote-session",
                    UserId = "remote-user",
                    ConnectionQuality = (SfuConnectionQuality)99
                };
                dto.PublishedTracks.Add((SfuTrackType)99);

                Assert.DoesNotThrow(() =>
                    ((IUpdateableFrom<Participant, StreamVideoCallParticipant>)remote)
                        .UpdateFromDto(dto, Substitute.For<ICache>()),
                    "Updating a participant from a DTO with unknown SFU enums must not throw.");

                Assert.That(remote.ConnectionQuality, Is.EqualTo(PublicConnectionQuality.Unspecified),
                    "Unknown ConnectionQuality in Participant DTO must overwrite previous quality with ConnectionQuality.Unspecified.");
                Assert.That(remote.PublishedTracks, Is.EqualTo(new[] { PublishTrackType.Unspecified }),
                    "Unknown PublishedTracks entry in Participant DTO must map to TrackType.Unspecified.");

                remote.UpdateFromSfu(new ConnectionQualityInfo
                {
                    SessionId = "remote-session",
                    UserId = "remote-user",
                    ConnectionQuality = SfuConnectionQuality.Good
                });
                Assert.That(remote.ConnectionQuality, Is.EqualTo(PublicConnectionQuality.Good),
                    "Precondition: ConnectionQuality must be non-Unspecified before testing unknown ConnectionQualityInfo mapping.");

                Assert.DoesNotThrow(() =>
                    remote.UpdateFromSfu(new ConnectionQualityInfo
                    {
                        SessionId = "remote-session",
                        UserId = "remote-user",
                        ConnectionQuality = (SfuConnectionQuality)123
                    }),
                    "Updating connection quality from an unknown SFU ConnectionQualityInfo value must not throw.");

                Assert.That(remote.ConnectionQuality, Is.EqualTo(PublicConnectionQuality.Unspecified),
                    "Unknown ConnectionQuality in ConnectionQualityInfo must overwrite previous quality with ConnectionQuality.Unspecified.");

                AddParticipant(call, remote);
                session.ActiveCall = call;
                session.CallState = CallingState.Joined;

                var getDesiredTracksMethod = typeof(RtcSession).GetMethod("GetDesiredTracksDetails",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.That(getDesiredTracksMethod, Is.Not.Null,
                    "RtcSession.GetDesiredTracksDetails must be accessible for subscription verification.");

                var desiredTracks = (List<TrackSubscriptionDetails>)getDesiredTracksMethod.Invoke(session, null);
                Assert.That(desiredTracks, Is.Empty,
                    "Unknown published track types must be ignored and never added to subscription requests.");

                dto.PublishedTracks.Add(SfuTrackType.ScreenShare);
                ((IUpdateableFrom<Participant, StreamVideoCallParticipant>)remote)
                    .UpdateFromDto(dto, Substitute.For<ICache>());
                Assert.That(remote.PublishedTracks,
                    Is.EqualTo(new[] { PublishTrackType.Unspecified, PublishTrackType.ScreenShare }),
                    "Participant PublishedTracks must retain both mapped unknown and known track types.");

                var mixedDesiredTracks = (List<TrackSubscriptionDetails>)getDesiredTracksMethod.Invoke(session, null);
                Assert.That(mixedDesiredTracks.Count, Is.EqualTo(1),
                    "Subscription selection must subscribe only the known track and ignore TrackType.Unspecified.");
                Assert.That(mixedDesiredTracks[0].TrackType, Is.EqualTo(SfuTrackType.ScreenShare),
                    "Known ScreenShare track must still be selected alongside an unknown published track.");
            }
        }

        private static IStatefulModelContext CreateContext(RtcSession session)
        {
            var context = Substitute.For<IStatefulModelContext>();
            context.Cache.Returns(Substitute.For<ICache>());
            context.Logs.Returns(Substitute.For<ILogs>());
            context.Serializer.Returns(Substitute.For<ISerializer>());

            var client = Substitute.For<IInternalStreamVideoClient>();
            var lowLevel = (StreamVideoLowLevelClient)FormatterServices.GetUninitializedObject(
                typeof(StreamVideoLowLevelClient));
            typeof(StreamVideoLowLevelClient)
                .GetField("<RtcSession>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(lowLevel, session);
            client.InternalLowLevelClient.Returns(lowLevel);
            context.Client.Returns(client);
            return context;
        }

        private static void AddParticipant(StreamCall call, StreamVideoCallParticipant participant)
        {
            var callSession = new CallSession();
            typeof(StreamCall).GetField("_session", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(call, callSession);
            var participants = (List<StreamVideoCallParticipant>)typeof(CallSession)
                .GetField("_participants", BindingFlags.Instance | BindingFlags.NonPublic)
                .GetValue(callSession);
            participants.Add(participant);
        }
    }
}
#endif
