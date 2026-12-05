#if STREAM_TESTS_ENABLED
using System.Collections.Generic;
using System.Reflection;
using NSubstitute;
using NUnit.Framework;
using StreamVideo.Core;
using StreamVideo.Core.Models;
using StreamVideo.Core.State;
using StreamVideo.Core.State.Caches;
using StreamVideo.Core.StatefulModels;
using StreamVideo.Libs.Logs;
using StreamVideo.Libs.Serialization;
using StreamVideo.v1.Sfu.Events;
using PublicConnectionQuality = StreamVideo.Core.Models.Sfu.ConnectionQuality;
using SfuConnectionQuality = StreamVideo.v1.Sfu.Models.ConnectionQuality;
using SfuParticipant = StreamVideo.v1.Sfu.Models.Participant;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for <see cref="IStreamCall.DominantSpeaker"/> and
    /// <see cref="IStreamVideoCallParticipant.IsDominantSpeaker"/>.
    /// </summary>
    internal sealed class ParticipantIndicatorTests
    {
        [SetUp]
        public void SetUp()
        {
            _context = Substitute.For<IStatefulModelContext>();
            _context.Cache.Returns(Substitute.For<ICache>());
            _context.Client.Returns(Substitute.For<IInternalStreamVideoClient>());
            _context.Logs.Returns(Substitute.For<ILogs>());
            _context.Serializer.Returns(Substitute.For<ISerializer>());
        }

        [Test]
        public void When_no_dominant_speaker_event_yet_expect_first_participant_without_the_flag()
        {
            var first = CreateParticipant("session-a", "user-a");
            var call = CreateCall(first, CreateParticipant("session-b", "user-b"));

            Assert.That(call.DominantSpeaker, Is.SameAs(first),
                "DominantSpeaker falls back to the first participant before any speaker event.");
            Assert.That(first.IsDominantSpeaker, Is.False,
                "The fallback participant is not flagged before a DominantSpeakerChanged event.");
        }

        [Test]
        public void When_session_is_null_expect_dominant_speaker_null()
        {
            var call = new StreamCall("test:call",
                Substitute.For<ICacheRepository<StreamCall>>(),
                _context);

            Assert.That(call.DominantSpeaker, Is.Null,
                "DominantSpeaker is null when the call has no session.");
        }

        [Test]
        public void When_dominant_speaker_changes_expect_only_the_matching_participant_flagged()
        {
            var first = CreateParticipant("session-a", "user-a");
            var second = CreateParticipant("session-b", "user-b");
            var call = CreateCall(first, second);

            IStreamVideoCallParticipant current = null;
            IStreamVideoCallParticipant previous = null;
            call.DominantSpeakerChanged += (next, prev) =>
            {
                current = next;
                previous = prev;
            };

            Elect(call, first);
            Elect(call, second);

            Assert.That(first.IsDominantSpeaker, Is.False,
                "The previous dominant speaker flag must be cleared when someone else is elected.");
            Assert.That(second.IsDominantSpeaker, Is.True,
                "Only the participant from the latest DominantSpeakerChanged event is the dominant speaker.");
            Assert.That(call.DominantSpeaker, Is.SameAs(second),
                "IStreamCall.DominantSpeaker must be the participant from the latest event.");
            Assert.That(current, Is.SameAs(second),
                "DominantSpeakerChanged must report the newly elected participant.");
            Assert.That(previous, Is.SameAs(first),
                "DominantSpeakerChanged must report the participant who was dominant before.");
        }

        [Test]
        public void When_dominant_speaker_event_matches_nobody_expect_flags_cleared_and_getter_falls_back()
        {
            var first = CreateParticipant("session-a", "user-a");
            var second = CreateParticipant("session-b", "user-b");
            var call = CreateCall(first, second);
            Elect(call, second);

            IStreamVideoCallParticipant current = second;
            IStreamVideoCallParticipant previous = null;
            call.DominantSpeakerChanged += (next, prev) =>
            {
                current = next;
                previous = prev;
            };

            Elect(call, "missing-session", "missing-user");

            Assert.That(first.IsDominantSpeaker, Is.False,
                "An unknown dominant-speaker session must leave every participant not dominant.");
            Assert.That(second.IsDominantSpeaker, Is.False,
                "An unknown dominant-speaker session must clear the previous flag.");
            Assert.That(call.DominantSpeaker, Is.SameAs(first),
                "DominantSpeaker falls back to the first participant when the event refers to a session that is not in the call.");
            Assert.That(current, Is.Null,
                "The event argument stays null when the SFU refers to a session that is not in the call.");
            Assert.That(previous, Is.SameAs(second),
                "The event reports the previous backing value, not the getter fallback.");
        }

        [Test]
        public void When_participant_snapshot_says_dominant_expect_flag_unchanged_and_other_realtime_fields_copied()
        {
            var participant = CreateParticipant("joined-session", "joined-user");

            ApplySnapshot(participant, new SfuParticipant
            {
                SessionId = participant.SessionId,
                UserId = participant.UserId,
                Name = "Joined",
                IsSpeaking = true,
                IsDominantSpeaker = true,
                AudioLevel = 0.42f,
                ConnectionQuality = SfuConnectionQuality.Excellent,
            });

            Assert.That(participant.IsDominantSpeaker, Is.False,
                "A participant snapshot must not set IsDominantSpeaker.");
            Assert.That(participant.IsSpeaking, Is.True,
                "A participant snapshot must still initialize IsSpeaking.");
            Assert.That(participant.AudioLevel, Is.EqualTo(0.42f).Within(0.0001f),
                "A participant snapshot must still initialize AudioLevel.");
            Assert.That(participant.ConnectionQuality, Is.EqualTo(PublicConnectionQuality.Excellent),
                "A participant snapshot must still initialize ConnectionQuality.");
            Assert.That(participant.Name, Is.EqualTo("Joined"),
                "A participant snapshot must still copy identity fields.");
        }

        [Test]
        public void When_snapshot_arrives_after_election_expect_dominant_speaker_and_flag_unchanged()
        {
            var first = CreateParticipant("session-a", "user-a");
            var second = CreateParticipant("session-b", "user-b");
            var call = CreateCall(first, second);
            Elect(call, second);

            ApplySnapshot(first, new SfuParticipant
            {
                SessionId = first.SessionId,
                UserId = first.UserId,
                Name = "After",
                IsSpeaking = true,
                IsDominantSpeaker = true,
                AudioLevel = 0.9f,
                ConnectionQuality = SfuConnectionQuality.Poor,
            });

            Assert.That(first.IsDominantSpeaker, Is.False,
                "A later snapshot must not flag a participant the speaker event did not select.");
            Assert.That(second.IsDominantSpeaker, Is.True,
                "A later snapshot must not clear the participant selected by the latest DominantSpeakerChanged event.");
            Assert.That(call.DominantSpeaker, Is.SameAs(second),
                "A later snapshot must not change IStreamCall.DominantSpeaker.");
            Assert.That(first.IsSpeaking, Is.True,
                "The same snapshot must still refresh IsSpeaking.");
            Assert.That(first.Name, Is.EqualTo("After"),
                "The same snapshot must still refresh identity.");
        }

        private StreamVideoCallParticipant CreateParticipant(string sessionId, string userId)
        {
            var participant = new StreamVideoCallParticipant(
                sessionId,
                Substitute.For<ICacheRepository<StreamVideoCallParticipant>>(),
                _context);

            ApplySnapshot(participant, new SfuParticipant
            {
                SessionId = sessionId,
                UserId = userId,
            });

            return participant;
        }

        private void ApplySnapshot(StreamVideoCallParticipant participant, SfuParticipant snapshot)
        {
            ((IUpdateableFrom<SfuParticipant, StreamVideoCallParticipant>)participant)
                .UpdateFromDto(snapshot, _context.Cache);
        }

        private StreamCall CreateCall(params StreamVideoCallParticipant[] participants)
        {
            var call = new StreamCall("test:call",
                Substitute.For<ICacheRepository<StreamCall>>(),
                _context);
            var callSession = new CallSession();
            var participantsField = typeof(CallSession).GetField("_participants",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(participantsField, Is.Not.Null, "Expected CallSession._participants.");
            var participantList = (List<StreamVideoCallParticipant>)participantsField.GetValue(callSession);
            participantList.AddRange(participants);

            var sessionField = typeof(StreamCall).GetField("_session",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(sessionField, Is.Not.Null, "Expected StreamCall._session.");
            sessionField.SetValue(call, callSession);
            return call;
        }

        private static void Elect(StreamCall call, StreamVideoCallParticipant participant)
            => Elect(call, participant.SessionId, participant.UserId);

        private static void Elect(StreamCall call, string sessionId, string userId)
        {
            call.UpdateFromSfu(new DominantSpeakerChanged
            {
                SessionId = sessionId,
                UserId = userId,
            }, null);
        }

        private IStatefulModelContext _context;
    }
}
#endif
