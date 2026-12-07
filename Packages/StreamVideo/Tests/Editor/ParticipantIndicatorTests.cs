#if STREAM_TESTS_ENABLED
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using Google.Protobuf;
using NSubstitute;
using NUnit.Framework;
using StreamVideo.Core;
using StreamVideo.Core.Auth;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Core.LowLevelClient.WebSockets;
using StreamVideo.Core.Models;
using StreamVideo.Core.State;
using StreamVideo.Core.State.Caches;
using StreamVideo.Core.StatefulModels;
using StreamVideo.Core.Web;
using StreamVideo.Libs.AppInfo;
using StreamVideo.Libs.Logs;
using StreamVideo.Libs.Serialization;
using StreamVideo.Libs.Time;
using StreamVideo.Libs.Utils;
using StreamVideo.Libs.Websockets;
using StreamVideo.v1.Sfu.Events;
using PublicConnectionQuality = StreamVideo.Core.Models.Sfu.ConnectionQuality;
using SfuCallState = StreamVideo.v1.Sfu.Models.CallState;
using SfuConnectionQuality = StreamVideo.v1.Sfu.Models.ConnectionQuality;
using SfuParticipant = StreamVideo.v1.Sfu.Models.Participant;
using SfuParticipantCount = StreamVideo.v1.Sfu.Models.ParticipantCount;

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
            _context.Cache.CallParticipants.Returns(Substitute.For<ICacheRepository<StreamVideoCallParticipant>>());
            _context.Client.Returns(Substitute.For<IInternalStreamVideoClient>());
            _context.Logs.Returns(Substitute.For<ILogs>());
            _context.Serializer.Returns(Substitute.For<ISerializer>());
        }

        [Test]
        public void When_no_dominant_speaker_event_yet_expect_dominant_speaker_null()
        {
            var first = CreateParticipant("session-a", "user-a");
            var second = CreateParticipant("session-b", "user-b");
            var call = CreateCall(first, second);

            Assert.That(call.DominantSpeaker, Is.Null,
                "DominantSpeaker is null before a DominantSpeakerChanged event selects a participant.");
            Assert.That(first.IsDominantSpeaker, Is.False,
                "No participant is flagged before a DominantSpeakerChanged event.");
            Assert.That(second.IsDominantSpeaker, Is.False,
                "No participant is flagged before a DominantSpeakerChanged event.");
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
        public void When_dominant_speaker_event_matches_nobody_expect_flags_cleared_and_dominant_speaker_null()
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
            Assert.That(call.DominantSpeaker, Is.Null,
                "DominantSpeaker is null when the event refers to a session that is not in the call.");
            Assert.That(current, Is.Null,
                "The event argument stays null when the SFU refers to a session that is not in the call.");
            Assert.That(previous, Is.SameAs(second),
                "The event reports the previously selected participant.");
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

        [Test]
        public void When_dominant_speaker_leaves_expect_dominant_speaker_null_and_flag_cleared()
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

            Leave(call, second);

            Assert.That(call.DominantSpeaker, Is.Null,
                "DominantSpeaker is null after the selected participant leaves.");
            Assert.That(second.IsDominantSpeaker, Is.False,
                "The participant who left is no longer the dominant speaker.");
            Assert.That(first.IsDominantSpeaker, Is.False,
                "A departure does not elect another participant.");
            Assert.That(current, Is.Null,
                "DominantSpeakerChanged reports null when the selected participant leaves.");
            Assert.That(previous, Is.SameAs(second),
                "DominantSpeakerChanged reports the participant who left.");
        }

        [Test]
        public void When_another_participant_leaves_expect_dominant_speaker_unchanged()
        {
            var first = CreateParticipant("session-a", "user-a");
            var second = CreateParticipant("session-b", "user-b");
            var call = CreateCall(first, second);
            Elect(call, second);

            var eventFired = false;
            call.DominantSpeakerChanged += (_, __) => eventFired = true;

            Leave(call, first);

            Assert.That(call.DominantSpeaker, Is.SameAs(second),
                "Another participant leaving does not change DominantSpeaker.");
            Assert.That(second.IsDominantSpeaker, Is.True,
                "Another participant leaving does not clear the selected participant.");
            Assert.That(eventFired, Is.False,
                "DominantSpeakerChanged does not fire when someone else leaves.");
        }

        [Test]
        public void When_join_response_names_dominant_speaker_expect_that_participant_selected()
        {
            var first = CreateParticipant("session-a", "user-a");
            var second = CreateParticipant("session-b", "user-b");
            var call = CreateCall();

            IStreamVideoCallParticipant current = null;
            IStreamVideoCallParticipant previous = first;
            call.DominantSpeakerChanged += (next, prev) =>
            {
                current = next;
                previous = prev;
            };

            Join(call, new[] { first, second },
                Snapshot(first, isDominantSpeaker: false),
                Snapshot(second, isDominantSpeaker: true));

            Assert.That(call.DominantSpeaker, Is.SameAs(second),
                "The SFU join response selects the participant it flags, before any DominantSpeakerChanged event.");
            Assert.That(second.IsDominantSpeaker, Is.True,
                "The join response sets IsDominantSpeaker on the flagged participant.");
            Assert.That(first.IsDominantSpeaker, Is.False,
                "The join response leaves every other participant unflagged.");
            Assert.That(current, Is.SameAs(second),
                "Selecting a speaker from the join response reports that participant.");
            Assert.That(previous, Is.Null,
                "The first selection has no previous dominant speaker.");

            ApplySnapshot(first, Snapshot(first, isDominantSpeaker: true));

            Assert.That(call.DominantSpeaker, Is.SameAs(second),
                "A later participant snapshot does not replace the speaker selected from the join response.");
            Assert.That(second.IsDominantSpeaker, Is.True,
                "A later participant snapshot does not clear the speaker selected from the join response.");
        }

        [Test]
        public void When_join_response_names_nobody_expect_previous_dominant_speaker_cleared()
        {
            var first = CreateParticipant("session-a", "user-a");
            var second = CreateParticipant("session-b", "user-b");
            var call = CreateCall(first, second);
            Elect(call, second);

            Join(call, new[] { first, second },
                Snapshot(first, isDominantSpeaker: false),
                Snapshot(second, isDominantSpeaker: false));

            Assert.That(call.DominantSpeaker, Is.Null,
                "A join response that flags nobody clears DominantSpeaker. A reconnect sends the same response.");
            Assert.That(first.IsDominantSpeaker, Is.False,
                "A join response that flags nobody leaves every participant unflagged.");
            Assert.That(second.IsDominantSpeaker, Is.False,
                "A join response that flags nobody clears the previously selected participant.");

            Leave(call, second);
            Add(call, second);

            Assert.That(call.DominantSpeaker, Is.Null,
                "A join response that flags nobody forgets the previous session. That session joining again does not restore it.");
            Assert.That(second.IsDominantSpeaker, Is.False,
                "A join response that flags nobody does not flag the previous session when it joins again.");
        }

        [Test]
        public void When_dominant_speaker_event_arrives_before_participant_expect_participant_selected_once_added()
        {
            var first = CreateParticipant("session-a", "user-a");
            var second = CreateParticipant("session-b", "user-b");
            var call = CreateCall(first);
            Elect(call, second);

            Assert.That(call.DominantSpeaker, Is.Null,
                "DominantSpeaker stays null until the named session is in the call.");
            Assert.That(first.IsDominantSpeaker, Is.False,
                "An event for a missing session clears every participant who is already in the call.");

            IStreamVideoCallParticipant current = null;
            IStreamVideoCallParticipant previous = first;
            var flaggedWhenAnnounced = false;
            call.DominantSpeakerChanged += (next, prev) =>
            {
                current = next;
                previous = prev;
            };
            call.ParticipantJoined += participant => flaggedWhenAnnounced = participant.IsDominantSpeaker;

            Add(call, second);

            Assert.That(call.DominantSpeaker, Is.SameAs(second),
                "The saved session is selected when that participant joins.");
            Assert.That(second.IsDominantSpeaker, Is.True,
                "The participant who joins the saved session is flagged.");
            Assert.That(first.IsDominantSpeaker, Is.False,
                "Adding the saved session leaves every other participant unflagged.");
            Assert.That(current, Is.SameAs(second),
                "DominantSpeakerChanged reports the participant who joined the saved session.");
            Assert.That(previous, Is.Null,
                "DominantSpeakerChanged reports null as the previous speaker when nobody was selected.");
            Assert.That(flaggedWhenAnnounced, Is.True,
                "ParticipantJoined reports the participant with IsDominantSpeaker already set.");
        }

        [Test]
        public void When_other_participant_joins_after_missing_dominant_speaker_event_expect_dominant_speaker_null()
        {
            var first = CreateParticipant("session-a", "user-a");
            var second = CreateParticipant("session-b", "user-b");
            var call = CreateCall(first);
            Elect(call, "missing-session", "missing-user");

            var eventFired = false;
            call.DominantSpeakerChanged += (_, __) => eventFired = true;

            Add(call, second);

            Assert.That(call.DominantSpeaker, Is.Null,
                "A different participant joining does not claim a saved session.");
            Assert.That(second.IsDominantSpeaker, Is.False,
                "A different participant joining is not flagged.");
            Assert.That(eventFired, Is.False,
                "DominantSpeakerChanged does not fire when the added session is not the saved one.");
        }

        [Test]
        public void When_dominant_speaker_rejoins_same_session_expect_selection_restored()
        {
            var first = CreateParticipant("session-a", "user-a");
            var second = CreateParticipant("session-b", "user-b");
            var call = CreateCall(first, second);
            Elect(call, second);
            Leave(call, second);

            IStreamVideoCallParticipant current = null;
            IStreamVideoCallParticipant previous = first;
            call.DominantSpeakerChanged += (next, prev) =>
            {
                current = next;
                previous = prev;
            };

            Add(call, second);

            Assert.That(call.DominantSpeaker, Is.SameAs(second),
                "The same session is selected again when it rejoins, without another DominantSpeakerChanged event from the SFU.");
            Assert.That(second.IsDominantSpeaker, Is.True,
                "The rejoining session is flagged again.");
            Assert.That(first.IsDominantSpeaker, Is.False,
                "The other participant stays unflagged when the saved session rejoins.");
            Assert.That(current, Is.SameAs(second),
                "DominantSpeakerChanged reports the rejoining participant.");
            Assert.That(previous, Is.Null,
                "DominantSpeakerChanged reports null as the speaker while that session was absent.");
        }

        [Test]
        public void When_dominant_speaker_event_arrives_before_join_state_expect_event_kept()
        {
            var first = CreateParticipant("session-a", "user-a");
            var second = CreateParticipant("session-b", "user-b");
            var call = CreateCall();
            call.PrepareForSfuJoin();
            Elect(call, second);

            ApplyJoin(call, new[] { first, second },
                Snapshot(first, isDominantSpeaker: true),
                Snapshot(second, isDominantSpeaker: false));

            Assert.That(call.DominantSpeaker, Is.SameAs(second),
                "A DominantSpeakerChanged already handled on this connection wins over the join snapshot.");
            Assert.That(second.IsDominantSpeaker, Is.True,
                "The participant named by the earlier event is flagged after the roster loads.");
            Assert.That(first.IsDominantSpeaker, Is.False,
                "The participant flagged only by the older join snapshot stays unflagged.");
        }

        [Test]
        public void When_join_response_handler_throws_expect_original_exception_and_socket_unhealthy()
        {
            var websocketClient = Substitute.For<IWebsocketClient>();
            websocketClient.ConnectAsync(Arg.Any<Uri>(), Arg.Any<System.Threading.CancellationToken>())
                .Returns(Task.CompletedTask);

            var joinResponseBytes = new SfuEvent
            {
                JoinResponse = new JoinResponse
                {
                    CallState = new SfuCallState
                    {
                        ParticipantCount = new SfuParticipantCount(),
                    },
                },
            }.ToByteArray();

            var dequeued = false;
            websocketClient.TryDequeueMessage(out Arg.Any<byte[]>())
                .Returns(callInfo =>
                {
                    if (dequeued)
                    {
                        return false;
                    }

                    dequeued = true;
                    callInfo[0] = joinResponseBytes;
                    return true;
                });

            var appInfo = Substitute.For<IApplicationInfo>();
            appInfo.OperatingSystemFamily.Returns("macOS");
            appInfo.OperatingSystem.Returns("15.0");
            appInfo.CpuArchitecture.Returns("arm64");
            appInfo.DeviceName.Returns("Mac");
            appInfo.DeviceModel.Returns("Mac");

            var uriFactory = Substitute.For<IRequestUriFactory>();
            uriFactory.CreateSfuConnectionUri(Arg.Any<string>()).Returns(new Uri("wss://example.com"));

            var sfuWebSocket = new SfuWebSocket(
                websocketClient,
                Substitute.For<IReconnectScheduler>(),
                Substitute.For<IAuthProvider>(),
                uriFactory,
                Substitute.For<ISerializer>(),
                Substitute.For<ITimeService>(),
                Substitute.For<ILogs>(),
                appInfo,
                new Version(0, 11, 0));

            sfuWebSocket.InitNewSession("session-a", "wss://example.com", "token", "sub-sdp", "pub-sdp");

            var expected = new InvalidOperationException("Join handler failure");
            sfuWebSocket.JoinResponse += _ => throw expected;

            var connectTask = sfuWebSocket.ConnectAsync(new SfuConnectRequest());
            sfuWebSocket.Update();

            var thrown = Assert.Throws<InvalidOperationException>(() => connectTask.GetAwaiter().GetResult(),
                "A throwing JoinResponse handler must fault ConnectAsync with the original exception instead of NullReferenceException.");
            Assert.That(thrown, Is.SameAs(expected),
                "ConnectAsync must propagate the original handler exception.");
            Assert.That(sfuWebSocket.JoinReceived, Is.False,
                "JoinReceived must stay false when the join-response handler throws.");
            Assert.That(sfuWebSocket.IsHealthy, Is.False,
                "The socket must not report IsHealthy when the join-response handler fails.");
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

        private static SfuParticipant Snapshot(StreamVideoCallParticipant participant, bool isDominantSpeaker)
        {
            return new SfuParticipant
            {
                SessionId = participant.SessionId,
                UserId = participant.UserId,
                IsDominantSpeaker = isDominantSpeaker,
            };
        }

        private void Join(StreamCall call, IReadOnlyList<StreamVideoCallParticipant> participants,
            params SfuParticipant[] snapshots)
        {
            call.PrepareForSfuJoin();
            ApplyJoin(call, participants, snapshots);
        }

        private void ApplyJoin(StreamCall call, IReadOnlyList<StreamVideoCallParticipant> participants,
            params SfuParticipant[] snapshots)
        {
            var bySession = new Dictionary<string, StreamVideoCallParticipant>();
            for (var i = 0; i < participants.Count; i++)
            {
                bySession[participants[i].SessionId] = participants[i];
            }

            var repository = Substitute.For<ICacheRepository<StreamVideoCallParticipant>>();
            _context.Cache.CallParticipants.Returns(repository);
            repository
                .CreateOrUpdate<StreamVideoCallParticipant, SfuParticipant>(Arg.Any<SfuParticipant>(), out _)
                .Returns(callInfo =>
                {
                    var dto = callInfo.Arg<SfuParticipant>();
                    callInfo[1] = false;
                    return bySession[dto.SessionId];
                });

            var callState = new SfuCallState
            {
                ParticipantCount = new SfuParticipantCount(),
            };
            for (var i = 0; i < snapshots.Length; i++)
            {
                callState.Participants.Add(snapshots[i]);
            }

            call.UpdateFromSfu(new JoinResponse
            {
                CallState = callState,
            });
        }

        private static void Add(StreamCall call, StreamVideoCallParticipant participant)
        {
            var sessionField = typeof(StreamCall).GetField("_session",
                BindingFlags.Instance | BindingFlags.NonPublic);
            var session = (CallSession)sessionField.GetValue(call);
            var participantsField = typeof(CallSession).GetField("_participants",
                BindingFlags.Instance | BindingFlags.NonPublic);
            var participantList = (List<StreamVideoCallParticipant>)participantsField.GetValue(session);
            participantList.Add(participant);

            var method = typeof(StreamCall).GetMethod("OnSessionParticipantAdded",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(method, Is.Not.Null, "Expected StreamCall.OnSessionParticipantAdded.");
            method.Invoke(call, new object[] { participant });
        }

        private static void Leave(StreamCall call, StreamVideoCallParticipant participant)
        {
            var sessionField = typeof(StreamCall).GetField("_session",
                BindingFlags.Instance | BindingFlags.NonPublic);
            var session = (CallSession)sessionField.GetValue(call);
            var participantsField = typeof(CallSession).GetField("_participants",
                BindingFlags.Instance | BindingFlags.NonPublic);
            var participantList = (List<StreamVideoCallParticipant>)participantsField.GetValue(session);
            participantList.Remove(participant);

            var method = typeof(StreamCall).GetMethod("OnSessionParticipantRemoved",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(method, Is.Not.Null, "Expected StreamCall.OnSessionParticipantRemoved.");
            method.Invoke(call, new object[] { participant.SessionId, participant.UserId });
        }

        private IStatefulModelContext _context;
    }
}
#endif
