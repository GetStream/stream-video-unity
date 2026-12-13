#if STREAM_TESTS_ENABLED
using System.Collections;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using StreamVideo.Core;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Tests.Shared;
using StreamVideo.v1.Sfu.Events;
using StreamVideo.v1.Sfu.Models;
using UnityEngine.TestTools;
using SfuICETrickle = StreamVideo.v1.Sfu.Models.ICETrickle;
using SfuParticipant = StreamVideo.v1.Sfu.Models.Participant;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests SFU migration (MIGRATE) in <see cref="RtcSession"/>: GoAway or a Migrate SFU error moves the session to
    /// a new SFU and keeps the old one up until <see cref="ParticipantMigrationComplete"/>, or falls back to REJOIN.
    /// </summary>
    internal sealed class RtcSessionMigrationTests
    {
        [SetUp]
        public void SetUp()
        {
            _savedIgnoreFailingMessages = LogAssert.ignoreFailingMessages;
            LogAssert.ignoreFailingMessages = true;
            _harness = new RtcSessionRecoveryHarness();
        }

        [TearDown]
        public void TearDown()
        {
            LogAssert.ignoreFailingMessages = _savedIgnoreFailingMessages;
            _harness?.Dispose();
            _harness = null;
        }

        [UnityTest]
        public IEnumerator When_go_away_received_expect_migration_keeps_session_and_old_sfu_until_complete()
            => When_go_away_received_expect_migration_keeps_session_and_old_sfu_until_complete_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_migration_completes_expect_participants_kept()
            => When_migration_completes_expect_participants_kept_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_migration_complete_never_arrives_expect_fallback_rejoin_within_10_seconds()
            => When_migration_complete_never_arrives_expect_fallback_rejoin_within_10_seconds_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_new_sfu_socket_drops_during_migration_expect_immediate_fallback_rejoin()
            => When_new_sfu_socket_drops_during_migration_expect_immediate_fallback_rejoin_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_joining_new_sfu_fails_during_migration_expect_old_sfu_released_and_fallback_rejoin()
            => When_joining_new_sfu_fails_during_migration_expect_old_sfu_released_and_fallback_rejoin_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_old_sfu_sends_events_during_migration_expect_only_completion_handled()
            => When_old_sfu_sends_events_during_migration_expect_only_completion_handled_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_call_left_during_migration_expect_old_sfu_released_and_no_recovery()
            => When_call_left_during_migration_expect_old_sfu_released_and_no_recovery_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_three_migrations_within_10_minutes_expect_all_succeed()
            => When_three_migrations_within_10_minutes_expect_all_succeed_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_recovered_after_failed_migration_expect_next_fast_reconnect_skips_coordinator()
            => When_recovered_after_failed_migration_expect_next_fast_reconnect_skips_coordinator_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_ice_candidates_gathered_during_migration_expect_sent_to_new_sfu()
            => When_ice_candidates_gathered_during_migration_expect_sent_to_new_sfu_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_ice_candidate_gathered_while_joined_and_sfu_socket_down_expect_sent()
            => When_ice_candidate_gathered_while_joined_and_sfu_socket_down_expect_sent_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_failed_migration_stops_offline_expect_next_reconnect_announces_old_tracks()
            => When_failed_migration_stops_offline_expect_next_reconnect_announces_old_tracks_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        private async Task When_go_away_received_expect_migration_keeps_session_and_old_sfu_until_complete_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var initialSessionId = _harness.Session.SessionId.ToString();
            var oldSocket = _harness.Sfu.CurrentSocket;
            var oldPublisher = _harness.PeerConnections.CurrentPublisher;
            var oldSubscriber = _harness.PeerConnections.CurrentSubscriber;

            _harness.Sfu.SendGoAway(GoAwayReason.ShuttingDown);
            await _harness.SettleAsync();

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Migrating),
                "The call must stay Migrating until the new SFU confirms the migration.");
            Assert.That(_harness.Session.SessionId.ToString(), Is.EqualTo(initialSessionId),
                "Migration must keep the session id.");
            Assert.That(_harness.Coordinator.JoinRequests.Last().MigratingFrom, Is.EqualTo("sfu-a"),
                "The coordinator join must send migrating_from = sfu-a.");
            Assert.That(_harness.Session.SfuHost, Does.Contain("sfu-b"),
                "The session must connect to the SFU assigned by the coordinator.");

            var joinRequest = _harness.Sfu.JoinRequests.Last();
            Assert.That(joinRequest.SessionId, Is.EqualTo(initialSessionId),
                "The new SFU join must use the kept session id.");
            Assert.That(joinRequest.ReconnectDetails.Strategy, Is.EqualTo(WebsocketReconnectStrategy.Migrate),
                "The new SFU join must send Strategy = Migrate.");
            Assert.That(joinRequest.ReconnectDetails.FromSfuId, Is.EqualTo("sfu-a"),
                "The new SFU join must send FromSfuId = sfu-a.");
            Assert.That(joinRequest.ReconnectDetails.PreviousSessionId, Is.Empty,
                "Migration keeps the session id, so PreviousSessionId must be empty.");
            Assert.That(joinRequest.ReconnectDetails.AnnouncedTracks.Select(t => t.TrackId),
                Is.EqualTo(new[] { "audio-1", "video-1" }),
                "Migration must announce the tracks published on the old publisher.");

            Assert.That(_harness.Sfu.CurrentSocket, Is.Not.SameAs(oldSocket),
                "Migration must open a new SFU socket.");
            Assert.That(oldSocket.IsConnected, Is.True,
                "The old SFU socket must stay open until the migration completes.");
            Assert.That(oldPublisher.IsDisposed || oldSubscriber.IsDisposed, Is.False,
                "The old peer connections must keep media flowing until the migration completes.");
            Assert.That(oldPublisher.IsDetached && oldSubscriber.IsDetached, Is.True,
                "The old peer connections must be detached so they never signal to the new SFU.");
            Assert.That(_harness.PeerConnections.CurrentPublisher, Is.Not.SameAs(oldPublisher),
                "Migration must create a new publisher for the new SFU.");

            _harness.Sfu.SendParticipantMigrationComplete();
            await _harness.SettleAsync();

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "ParticipantMigrationComplete must finish the migration.");
            Assert.That(oldPublisher.IsDisposed && oldSubscriber.IsDisposed, Is.True,
                "The old peer connections must be disposed after the migration completes.");
            Assert.That(_harness.PeerConnections.CurrentPublisher.IsDisposed, Is.False,
                "The new publisher must stay active.");
            Assert.That(oldSocket.WasCleanlyDisconnected, Is.True,
                "The old SFU socket must close after the migration completes.");
            Assert.That(oldSocket.LeaveRequestCount, Is.Zero,
                "The old SFU must not get a leave request for the session that moved to the new SFU.");
            Assert.That(_harness.Sfu.LeaveRequests, Is.Empty,
                "A completed migration must not send any leave request.");
            Assert.That(_harness.Session.CurrentJoinCallData.MigratingFromSfu, Is.Empty,
                "migrating_from must be cleared once the migration completes.");
        }

        private async Task When_migration_completes_expect_participants_kept_Async()
        {
            _harness.Sfu.InitialParticipants.Add(RemoteParticipant());
            await _harness.ConnectAndJoinAsync();
            var participantsBefore = _harness.Session.ActiveCall.Participants.ToList();
            Assert.That(participantsBefore.Count, Is.EqualTo(2),
                "Precondition: the local and the remote participant are in the call.");

            _harness.Sfu.SendGoAway();
            await _harness.SettleAsync();
            _harness.Sfu.SendParticipantMigrationComplete();
            await _harness.SettleAsync();

            var participantsAfter = _harness.Session.ActiveCall.Participants.ToList();
            Assert.That(participantsAfter.Count, Is.EqualTo(participantsBefore.Count),
                "Migration must not add or remove participants.");
            foreach (var before in participantsBefore)
            {
                Assert.That(participantsAfter.Any(after => ReferenceEquals(after, before)), Is.True,
                    $"Participant {before.SessionId} must be the same instance after migration, so its tile does not flicker.");
            }
        }

        private async Task When_migration_complete_never_arrives_expect_fallback_rejoin_within_10_seconds_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var initialSessionId = _harness.Session.SessionId.ToString();
            var oldSocket = _harness.Sfu.CurrentSocket;
            var oldPublisher = _harness.PeerConnections.CurrentPublisher;

            _harness.Sfu.SendGoAway();
            await _harness.SettleAsync();
            var sfuJoinsAfterMigrate = _harness.Sfu.JoinRequests.Count;

            await _harness.AdvanceSecondsAsync(RtcSession.MigrationCompleteTimeout.TotalSeconds - 1);
            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Migrating),
                "The migration must keep waiting until the completion timeout.");
            Assert.That(_harness.Sfu.JoinRequests.Count, Is.EqualTo(sfuJoinsAfterMigrate),
                "No fallback may start before the completion timeout.");

            await _harness.AdvanceSecondsAsync(10 - (RtcSession.MigrationCompleteTimeout.TotalSeconds - 1));

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "An unconfirmed migration must recover to Joined through REJOIN within 10 seconds.");
            var lastJoin = _harness.Sfu.JoinRequests.Last();
            Assert.That(lastJoin.ReconnectDetails.Strategy, Is.EqualTo(WebsocketReconnectStrategy.Rejoin),
                "The fallback must use Strategy = Rejoin.");
            Assert.That(_harness.Session.SessionId.ToString(), Is.Not.EqualTo(initialSessionId),
                "The fallback REJOIN must use a new session id.");
            Assert.That(_harness.Coordinator.JoinRequests.Last().MigratingFrom, Is.EqualTo("sfu-a"),
                "The fallback REJOIN must still avoid the draining SFU.");
            Assert.That(oldPublisher.IsDisposed, Is.True,
                "The old publisher must be released after a failed migration.");
            Assert.That(oldSocket.WasCleanlyDisconnected, Is.True,
                "The old SFU socket must close after a failed migration.");
            Assert.That(oldSocket.LeaveRequestCount, Is.EqualTo(1),
                "The old session must leave the old SFU, because REJOIN replaces it with a new session.");
        }

        private async Task When_new_sfu_socket_drops_during_migration_expect_immediate_fallback_rejoin_Async()
        {
            await _harness.ConnectAndJoinAsync();

            _harness.Sfu.SendGoAway();
            await _harness.SettleAsync();
            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Migrating),
                "Precondition: the migration is waiting for completion.");

            _harness.Sfu.SimulateUnexpectedDisconnect();
            await _harness.SettleAsync();

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "A dropped new SFU socket must fall back to REJOIN without waiting for the completion timeout.");
            Assert.That(_harness.Sfu.JoinRequests.Last().ReconnectDetails.Strategy,
                Is.EqualTo(WebsocketReconnectStrategy.Rejoin),
                "The fallback must use Strategy = Rejoin.");
        }

        private async Task When_joining_new_sfu_fails_during_migration_expect_old_sfu_released_and_fallback_rejoin_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var oldSocket = _harness.Sfu.CurrentSocket;
            var oldPublisher = _harness.PeerConnections.CurrentPublisher;
            var oldSubscriber = _harness.PeerConnections.CurrentSubscriber;

            _harness.Coordinator.FailNextJoinRequests(1);
            _harness.Sfu.SendGoAway();
            await _harness.SettleAsync();

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "A failed migration join must recover to Joined through REJOIN.");
            var lastJoin = _harness.Sfu.JoinRequests.Last();
            Assert.That(lastJoin.ReconnectDetails.Strategy,
                Is.EqualTo(WebsocketReconnectStrategy.Rejoin),
                "The fallback must use Strategy = Rejoin.");
            Assert.That(lastJoin.ReconnectDetails.AnnouncedTracks.Select(t => t.TrackId),
                Is.EqualTo(new[] { "audio-1", "video-1" }),
                "The fallback REJOIN must still announce the tracks published before the failed migration.");
            Assert.That(oldPublisher.IsDisposed && oldSubscriber.IsDisposed, Is.True,
                "The old peer connections must be released after a failed migration.");
            Assert.That(oldSocket.WasCleanlyDisconnected, Is.True,
                "The old SFU socket must close after a failed migration.");
            Assert.That(oldSocket.LeaveRequestCount, Is.EqualTo(1),
                "The old session must leave the old SFU, because REJOIN replaces it with a new session.");
        }

        private async Task When_old_sfu_sends_events_during_migration_expect_only_completion_handled_Async()
        {
            var remote = RemoteParticipant();
            _harness.Sfu.InitialParticipants.Add(remote);
            await _harness.ConnectAndJoinAsync();
            var oldSocket = _harness.Sfu.CurrentSocket;

            _harness.Sfu.SendGoAway();
            await _harness.SettleAsync();

            _harness.Sfu.EnqueueEvent(new SfuEvent
            {
                ParticipantLeft = new ParticipantLeft
                {
                    CallCid = _harness.Session.ActiveCall.Cid,
                    Participant = remote.Clone()
                }
            }, oldSocket);
            await _harness.SettleAsync();

            Assert.That(_harness.Session.ActiveCall.Participants.Any(p => p.SessionId == remote.SessionId), Is.True,
                "Events from the old SFU must be ignored once the migration starts.");
            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Migrating),
                "Precondition: the migration is still waiting for completion.");

            _harness.Sfu.SendParticipantMigrationComplete(oldSocket);
            await _harness.SettleAsync();

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "ParticipantMigrationComplete must be accepted from the old SFU socket too.");
        }

        private async Task When_call_left_during_migration_expect_old_sfu_released_and_no_recovery_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var oldSocket = _harness.Sfu.CurrentSocket;
            var oldPublisher = _harness.PeerConnections.CurrentPublisher;

            _harness.Sfu.SendGoAway();
            await _harness.SettleAsync();
            var sfuJoins = _harness.Sfu.JoinRequests.Count;
            _harness.StateTransitions.Clear();

            // Complete the migration on the socket right before StopAsync so the async continuation
            // of WaitForMigrationCompleteAsync resumes while the call is Leaving.
            _harness.Sfu.SendParticipantMigrationComplete();
            _harness.Session.Update();

            await _harness.Session.StopAsync("User left during migration");
            await _harness.AdvanceSecondsAsync(RtcSession.MigrationCompleteTimeout.TotalSeconds + 3);

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Left),
                "Leaving during migration must end in Left.");
            Assert.That(_harness.StateTransitions.Select(t => t.current),
                Is.EqualTo(new[] { CallingState.Leaving, CallingState.Left }),
                "Leaving during migration must not overwrite Leaving with Migrating or Joined.");
            Assert.That(_harness.Sfu.JoinRequests.Count, Is.EqualTo(sfuJoins),
                "Leaving during migration must not start another recovery.");
            Assert.That(oldPublisher.IsDisposed, Is.True,
                "Leaving during migration must release the old publisher.");
            Assert.That(oldSocket.WasCleanlyDisconnected, Is.True,
                "Leaving during migration must close the old SFU socket.");
        }

        private async Task When_three_migrations_within_10_minutes_expect_all_succeed_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var initialSessionId = _harness.Session.SessionId.ToString();

            for (var i = 0; i < 3; i++)
            {
                var expectedFrom = i % 2 == 0 ? "sfu-a" : "sfu-b";
                var expectedTo = i % 2 == 0 ? "sfu-b" : "sfu-a";

                _harness.Sfu.SendGoAway(GoAwayReason.Rebalance);
                await _harness.SettleAsync();
                _harness.Sfu.SendParticipantMigrationComplete();
                await _harness.SettleAsync();

                Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                    $"Migration {i + 1} must succeed.");
                Assert.That(_harness.Coordinator.JoinRequests.Last().MigratingFrom, Is.EqualTo(expectedFrom),
                    $"Migration {i + 1} must exclude the SFU it moves away from.");
                Assert.That(_harness.Session.SfuHost, Does.Contain(expectedTo),
                    $"Migration {i + 1} must connect to the newly assigned SFU.");
                Assert.That(_harness.Session.SessionId.ToString(), Is.EqualTo(initialSessionId),
                    $"Migration {i + 1} must keep the session id.");

                await _harness.AdvanceSecondsAsync(180);
            }

            Assert.That(_harness.Sfu.JoinRequests.Skip(1).All(
                    r => r.ReconnectDetails.Strategy == WebsocketReconnectStrategy.Migrate), Is.True,
                "No migration may fall back to REJOIN.");
        }

        private async Task When_recovered_after_failed_migration_expect_next_fast_reconnect_skips_coordinator_Async()
        {
            await _harness.ConnectAndJoinAsync();

            _harness.Sfu.SendGoAway();
            await _harness.SettleAsync();
            await _harness.AdvanceSecondsAsync(RtcSession.MigrationCompleteTimeout.TotalSeconds + 1);
            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "Precondition: the fallback REJOIN recovered the call.");
            Assert.That(_harness.Session.CurrentJoinCallData.MigratingFromSfu, Is.Empty,
                "migrating_from must be cleared once a recovery join succeeds.");

            var coordinatorJoins = _harness.Coordinator.JoinRequests.Count;
            _harness.Sfu.SimulateUnexpectedDisconnect();
            await _harness.SettleAsync();

            Assert.That(_harness.Sfu.JoinRequests.Last().ReconnectDetails.Strategy,
                Is.EqualTo(WebsocketReconnectStrategy.Fast),
                "Precondition: a dropped socket with healthy peer connections recovers with FAST.");
            Assert.That(_harness.Coordinator.JoinRequests.Count, Is.EqualTo(coordinatorJoins),
                "FAST must reuse the current SFU instead of asking the coordinator to exclude a stale one.");
            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "FAST must recover the call.");
        }

        private async Task When_ice_candidates_gathered_during_migration_expect_sent_to_new_sfu_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var duringPublisherInit = IceTrickle("candidate:1 1 udp 1 10.0.0.1 5000 typ host");
            var whileWaitingForCompletion = IceTrickle("candidate:2 1 udp 1 10.0.0.1 5001 typ host");
            _harness.PeerConnections.PublisherInitTracksHook
                = () => _harness.Session.SendIceTrickleAsync(duringPublisherInit);

            _harness.Sfu.SendGoAway();
            await _harness.SettleAsync();
            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Migrating),
                "Precondition: the migration is waiting for completion.");

            await _harness.Session.SendIceTrickleAsync(whileWaitingForCompletion);
            await _harness.SettleAsync();

            var sentCandidates = _harness.Sfu.IceTrickleRequests.Select(r => r.IceCandidate).ToList();
            Assert.That(sentCandidates, Does.Contain(duringPublisherInit.IceCandidate),
                "A candidate gathered after the new SFU join response, while the new publisher starts, must be sent.");
            Assert.That(sentCandidates, Does.Contain(whileWaitingForCompletion.IceCandidate),
                "A candidate gathered while waiting for ParticipantMigrationComplete must be sent.");
        }

        private async Task When_ice_candidate_gathered_while_joined_and_sfu_socket_down_expect_sent_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var candidate = IceTrickle("candidate:3 1 udp 1 10.0.0.1 5002 typ host");
            var callStateWhenSent = CallingState.Unknown;

            // Raised while the call is still Joined and the dropped socket is no longer healthy
            _harness.Session.SfuDisconnected += () =>
            {
                callStateWhenSent = _harness.Session.CallState;
                _ = _harness.Session.SendIceTrickleAsync(candidate);
            };

            _harness.Sfu.SimulateUnexpectedDisconnect();
            await _harness.SettleAsync();

            Assert.That(callStateWhenSent, Is.EqualTo(CallingState.Joined),
                "Precondition: the candidate is gathered while the call is Joined.");
            Assert.That(_harness.Sfu.IceTrickleRequests.Select(r => r.IceCandidate),
                Does.Contain(candidate.IceCandidate),
                "A candidate gathered while Joined must be sent over HTTP even if the SFU socket is down.");
        }

        private async Task When_failed_migration_stops_offline_expect_next_reconnect_announces_old_tracks_Async()
        {
            await _harness.ConnectAndJoinAsync();

            _harness.Sfu.StallNextJoinResponses(1);
            _harness.Sfu.SendGoAway();
            await _harness.SettleAsync();
            Assert.That(_harness.Sfu.JoinRequests.Last().ReconnectDetails.Strategy,
                Is.EqualTo(WebsocketReconnectStrategy.Migrate),
                "Precondition: the migration sent its join to the new SFU.");
            Assert.That(_harness.Session.IsReconnectInProgress, Is.True,
                "Precondition: the migration is waiting for the new SFU join response.");

            _harness.Network.SetOnline(false);
            await _harness.AdvanceSecondsAsync(_harness.Session.SfuJoinTimeoutSeconds + 1);
            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Offline),
                "Precondition: the failed migration stopped the reconnect because the network is down.");
            Assert.That(_harness.Session.IsReconnectInProgress, Is.False,
                "Precondition: the reconnect loop exited.");
            Assert.That(_harness.PeerConnections.CurrentPublisher.InitTracksCount, Is.Zero,
                "Precondition: the publisher created for the new SFU has no tracks yet.");

            _harness.Network.SetOnline(true);
            await _harness.SettleAsync();

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "Going back online must recover the call.");
            Assert.That(_harness.Sfu.JoinRequests.Last().ReconnectDetails.AnnouncedTracks.Select(t => t.TrackId),
                Is.EqualTo(new[] { "audio-1", "video-1" }),
                "The reconnect after going back online must still announce the tracks published before the migration.");
        }

        private SfuICETrickle IceTrickle(string candidate)
            => new SfuICETrickle
            {
                PeerType = PeerType.PublisherUnspecified,
                IceCandidate = "{\"candidate\":\"" + candidate + "\",\"sdpMid\":\"0\",\"sdpMLineIndex\":0}",
                SessionId = _harness.Session.SessionId.ToString()
            };

        private static SfuParticipant RemoteParticipant()
            => new SfuParticipant
            {
                UserId = "remote-user",
                SessionId = "remote-session-1",
                TrackLookupPrefix = "remote-prefix"
            };

        private RtcSessionRecoveryHarness _harness;
        private bool _savedIgnoreFailingMessages;
    }
}
#endif
