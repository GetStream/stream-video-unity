#if STREAM_TESTS_ENABLED
using System.Collections;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Core.Sfu;
using StreamVideo.Tests.Shared;
using StreamVideo.v1.Sfu.Models;
using StreamVideo.v1.Sfu.Signal;
using UnityEngine.TestTools;
using SfuTrackType = StreamVideo.v1.Sfu.Models.TrackType;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Regression tests for <see cref="RtcSession"/> mid-call recovery when an SFU edge becomes
    /// unreachable or blackholes HTTP RPCs during <see cref="RtcSession.DoJoin"/> and
    /// <see cref="RtcSession.Reconnect"/>.
    /// </summary>
    internal sealed class RtcSessionReconnectRecoveryTests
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
        public IEnumerator When_sfu_edge_stays_unreachable_during_rejoin_expect_exclusion_and_recovery_on_fallback_edge()
            => When_sfu_edge_stays_unreachable_during_rejoin_expect_exclusion_and_recovery_on_fallback_edge_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_coordinator_fails_transiently_during_rejoin_expect_sfu_not_excluded()
            => When_coordinator_fails_transiently_during_rejoin_expect_sfu_not_excluded_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_sfu_rejects_rejoin_with_capacity_error_expect_immediate_exclusion_on_next_rejoin()
            => When_sfu_rejects_rejoin_with_capacity_error_expect_immediate_exclusion_on_next_rejoin_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_sfu_rejects_fast_with_capacity_error_expect_escalated_rejoin_excludes_sfu()
            => When_sfu_rejects_fast_with_capacity_error_expect_escalated_rejoin_excludes_sfu_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_migration_target_edge_also_fails_twice_expect_both_edges_in_migrating_from_list()
            => When_migration_target_edge_also_fails_twice_expect_both_edges_in_migrating_from_list_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_update_mute_states_stalls_during_rejoin_and_sfu_ws_disconnects_expect_join_aborts_immediately_and_recovers()
            => When_update_mute_states_stalls_during_rejoin_and_sfu_ws_disconnects_expect_join_aborts_immediately_and_recovers_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_update_mute_states_stalls_during_fast_and_sfu_ws_disconnects_expect_join_aborts_immediately_and_recovers()
            => When_update_mute_states_stalls_during_fast_and_sfu_ws_disconnects_expect_join_aborts_immediately_and_recovers_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_update_mute_states_stalls_without_ws_disconnect_expect_rpc_timeout_and_join_completes()
            => When_update_mute_states_stalls_without_ws_disconnect_expect_rpc_timeout_and_join_completes_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_set_publisher_stalls_during_rejoin_expect_rpc_timeout_and_retry_recovers()
            => When_set_publisher_stalls_during_rejoin_expect_rpc_timeout_and_retry_recovers_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_set_publisher_stalls_during_rejoin_and_sfu_ws_disconnects_expect_immediate_abort_and_recovery()
            => When_set_publisher_stalls_during_rejoin_and_sfu_ws_disconnects_expect_immediate_abort_and_recovery_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        private async Task When_sfu_edge_stays_unreachable_during_rejoin_expect_exclusion_and_recovery_on_fallback_edge_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var joinsBeforeDrop = _harness.Coordinator.JoinRequests.Count;

            // Simulate the assigned SFU edge dying while the coordinator remains reachable.
            _harness.Sfu.BrokenEdges.Add("sfu-a");
            _harness.Sfu.SimulateUnexpectedDisconnect();

            await _harness.AdvanceSecondsAsync(45);

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "Reconnect must exclude the unreachable SFU edge and recover instead of hitting the 10-rejoin cap.");
            Assert.That(_harness.Session.SfuHost, Does.Contain("sfu-b"),
                "Session must move to the fallback SFU edge assigned by the coordinator.");

            var reconnectJoins = _harness.Coordinator.JoinRequests.Skip(joinsBeforeDrop).ToList();
            Assert.That(reconnectJoins.Count, Is.EqualTo(RtcSession.SfuFailuresBeforeExclusion + 1),
                "Two failed REJOIN attempts on sfu-a must trigger exclusion on the third coordinator join.");
            Assert.That(reconnectJoins[0].MigratingFrom, Is.Null,
                "First REJOIN attempt must not exclude sfu-a before it fails.");
            Assert.That(reconnectJoins[1].MigratingFrom, Is.Null,
                "Second REJOIN attempt must still retry sfu-a before reaching SfuFailuresBeforeExclusion.");
            Assert.That(reconnectJoins[2].MigratingFrom, Is.EqualTo("sfu-a"),
                "Third REJOIN attempt must carry migrating_from = sfu-a.");
            Assert.That(reconnectJoins[2].MigratingFromList, Is.EqualTo(new[] { "sfu-a" }),
                "Third REJOIN attempt must carry migrating_from_list = [sfu-a].");
            Assert.That(_harness.Session.CurrentJoinCallData.MigratingFromSfu, Is.Empty,
                "Migration fields must be cleared after recovery succeeds.");
        }

        private async Task When_coordinator_fails_transiently_during_rejoin_expect_sfu_not_excluded_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var joinsBeforeDrop = _harness.Coordinator.JoinRequests.Count;

            _harness.Coordinator.FailNextJoinRequests(3, code: 500, unrecoverable: false, message: "Coordinator 500");
            _harness.Sfu.SendError(ErrorCode.ParticipantNotFound, WebsocketReconnectStrategy.Rejoin);

            await _harness.AdvanceSecondsAsync(20);

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "REJOIN must recover once the coordinator becomes healthy again.");
            Assert.That(_harness.Session.SfuHost, Does.Contain("sfu-a"),
                "Coordinator failures must not blame or exclude the SFU edge.");
            var reconnectJoins = _harness.Coordinator.JoinRequests.Skip(joinsBeforeDrop).ToList();
            Assert.That(reconnectJoins.All(r => string.IsNullOrEmpty(r.MigratingFrom)), Is.True,
                "No coordinator join during a coordinator outage should carry migrating_from.");
        }

        private async Task When_sfu_rejects_rejoin_with_capacity_error_expect_immediate_exclusion_on_next_rejoin_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var joinsBeforeDrop = _harness.Coordinator.JoinRequests.Count;

            _harness.Sfu.RejectNextJoinsWithSfuError(1, ErrorCode.SfuFull, WebsocketReconnectStrategy.Rejoin);
            _harness.Sfu.SendError(ErrorCode.ParticipantNotFound, WebsocketReconnectStrategy.Rejoin);

            await _harness.AdvanceSecondsAsync(10);

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "REJOIN must recover on the replacement edge after SfuFull.");
            var reconnectJoins = _harness.Coordinator.JoinRequests.Skip(joinsBeforeDrop).ToList();
            Assert.That(reconnectJoins.Count, Is.EqualTo(2),
                "SfuFull must exclude sfu-a immediately on the second REJOIN attempt.");
            Assert.That(reconnectJoins[1].MigratingFrom, Is.EqualTo("sfu-a"),
                "The retry after SfuFull must carry migrating_from = sfu-a.");
            Assert.That(_harness.Session.SfuHost, Does.Contain("sfu-b"),
                "Session must connect to the replacement SFU edge.");
        }

        private async Task When_sfu_rejects_fast_with_capacity_error_expect_escalated_rejoin_excludes_sfu_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var joinsBeforeDrop = _harness.Coordinator.JoinRequests.Count;

            _harness.Sfu.RejectNextJoinsWithSfuError(1, ErrorCode.SfuShuttingDown, WebsocketReconnectStrategy.Rejoin);
            _harness.Sfu.SimulateUnexpectedDisconnect();

            await _harness.AdvanceSecondsAsync(10);

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "Escalated REJOIN must recover on the replacement edge.");
            var reconnectJoins = _harness.Coordinator.JoinRequests.Skip(joinsBeforeDrop).ToList();
            Assert.That(reconnectJoins.Count, Is.EqualTo(1),
                "Escalated REJOIN after FAST SfuShuttingDown must exclude sfu-a on its first coordinator join.");
            Assert.That(reconnectJoins[0].MigratingFrom, Is.EqualTo("sfu-a"),
                "Escalated REJOIN must carry migrating_from = sfu-a.");
            Assert.That(_harness.Session.SfuHost, Does.Contain("sfu-b"),
                "Session must move to the replacement SFU edge.");
        }

        private async Task When_migration_target_edge_also_fails_twice_expect_both_edges_in_migrating_from_list_Async()
        {
            _harness.Coordinator.EdgeSelector = (request, _) =>
            {
                var excluded = request?.MigratingFromList;
                if (excluded != null && excluded.Contains("sfu-a") && excluded.Contains("sfu-b"))
                {
                    return "sfu-c";
                }

                if (request?.MigratingFrom == "sfu-a" || (excluded != null && excluded.Contains("sfu-a")))
                {
                    return "sfu-b";
                }

                return "sfu-a";
            };

            await _harness.ConnectAndJoinAsync();
            var joinsBeforeMigration = _harness.Coordinator.JoinRequests.Count;

            // sfu-a drains (GoAway), coordinator assigns sfu-b, and sfu-b is unreachable.
            _harness.Sfu.BrokenEdges.Add("sfu-b");
            _harness.Sfu.SendGoAway();

            await _harness.AdvanceSecondsAsync(30);

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "Recovery must move past both the draining edge and the unreachable replacement edge.");
            Assert.That(_harness.Session.SfuHost, Does.Contain("sfu-c"),
                "Session must land on sfu-c after excluding both sfu-a and sfu-b.");

            var migrationJoins = _harness.Coordinator.JoinRequests.Skip(joinsBeforeMigration).ToList();
            Assert.That(migrationJoins.Count, Is.EqualTo(3),
                "Expected 1 failed MIGRATE on sfu-b, 1 failed fallback REJOIN on sfu-b, then 1 REJOIN to sfu-c.");
            Assert.That(migrationJoins[1].MigratingFrom, Is.EqualTo("sfu-a"),
                "First fallback REJOIN after one sfu-b failure must keep excluding draining sfu-a.");
            Assert.That(migrationJoins[2].MigratingFrom, Is.EqualTo("sfu-b"),
                "Second failure on sfu-b must exclude sfu-b.");
            Assert.That(migrationJoins[2].MigratingFromList, Is.EqualTo(new[] { "sfu-a", "sfu-b" }),
                "Exclusion list must retain draining sfu-a alongside failed sfu-b.");
        }

        private async Task When_update_mute_states_stalls_during_rejoin_and_sfu_ws_disconnects_expect_join_aborts_immediately_and_recovers_Async()
        {
            await _harness.ConnectAndJoinAsync();
            _harness.Sfu.StallNextUpdateMuteStates(1);

            // Start REJOIN: JoinResponse arrives, then Audio UpdateMuteStates stalls inside DoJoin.
            _harness.Sfu.SendError(ErrorCode.ParticipantNotFound, WebsocketReconnectStrategy.Rejoin);
            await _harness.SettleAsync(4);

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joining),
                "Precondition: DoJoin must be blocked in Joining awaiting the stalled UpdateMuteStates RPC.");
            var muteRequestsBeforeWsDrop = _harness.Sfu.UpdateMuteStatesRequests.Count;

            // Simulate SFU WS dying (e.g., 15s health-check timeout) while DoJoin is still blocked.
            _harness.Sfu.SimulateUnexpectedDisconnect();

            // Must abort immediately (well before SfuRpcTimeoutSeconds) and recover on retry.
            await _harness.AdvanceSecondsAsync(3);

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "SFU WS disconnect during post-join UpdateMuteStates must cancel DoJoin promptly and allow REJOIN retry to succeed.");
            Assert.That(_harness.Sfu.JoinRequests.Count, Is.EqualTo(3),
                "Expected initial join, aborted rejoin, and recovered rejoin.");
            var abortedSessionId = _harness.Sfu.JoinRequests[1].SessionId;
            var videoMutesOnAbortedSession = _harness.Sfu.UpdateMuteStatesRequests
                .Skip(muteRequestsBeforeWsDrop)
                .Count(r => r.SessionId == abortedSessionId && r.MuteStates.Any(m => m.TrackType == SfuTrackType.Video));
            Assert.That(videoMutesOnAbortedSession, Is.Zero,
                "Aborted rejoin must not start a second mute RPC on the already-disconnected SFU session.");
        }

        private async Task When_update_mute_states_stalls_during_fast_and_sfu_ws_disconnects_expect_join_aborts_immediately_and_recovers_Async()
        {
            await _harness.ConnectAndJoinAsync();
            _harness.Sfu.StallNextUpdateMuteStates(1);

            _harness.Sfu.SimulateUnexpectedDisconnect();
            await _harness.SettleAsync(4);

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joining),
                "Precondition: FAST DoJoin must be blocked in Joining awaiting the stalled UpdateMuteStates RPC.");

            _harness.Sfu.SimulateUnexpectedDisconnect();
            await _harness.AdvanceSecondsAsync(3);

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "SFU WS disconnect during FAST post-join UpdateMuteStates must abort promptly and recover.");
            Assert.That(_harness.Sfu.JoinRequests.Count, Is.EqualTo(3),
                "Expected initial join, aborted FAST reconnect, and recovered FAST reconnect.");
        }

        private async Task When_update_mute_states_stalls_without_ws_disconnect_expect_rpc_timeout_and_join_completes_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var muteRequestsBefore = _harness.Sfu.UpdateMuteStatesRequests.Count;
            _harness.Sfu.StallNextUpdateMuteStates(1);

            _harness.Sfu.SendError(ErrorCode.ParticipantNotFound, WebsocketReconnectStrategy.Rejoin);
            await _harness.SettleAsync(4);

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joining),
                "Precondition: REJOIN must be awaiting the stalled Audio UpdateMuteStates RPC.");

            // Advance just past SfuRpcTimeoutSeconds (10s), nowhere near HttpClient's 100s default.
            await _harness.AdvanceSecondsAsync(_harness.Session.SfuRpcTimeoutSeconds + 1);

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "A stalled best-effort UpdateMuteStates RPC must time out at SfuRpcTimeoutSeconds and let the join complete.");
            var sentAfter = _harness.Sfu.UpdateMuteStatesRequests.Skip(muteRequestsBefore).ToList();
            Assert.That(sentAfter.Any(r => r.MuteStates.Any(m => m.TrackType == SfuTrackType.Video)), Is.True,
                "After Audio UpdateMuteStates times out, Video mute state must still be sent.");
        }

        private async Task When_set_publisher_stalls_during_rejoin_expect_rpc_timeout_and_retry_recovers_Async()
        {
            await _harness.ConnectAndJoinAsync();

            _harness.PeerConnections.PublisherInitTracksAsyncHook = sfuClient =>
                sfuClient.RpcCallAsync(
                    new SetPublisherRequest
                    {
                        SessionId = sfuClient.SessionId.ToString(),
                        Sdp = "v=0\r\ns=pub-offer\r\n"
                    },
                    GeneratedAPI.SetPublisher,
                    nameof(GeneratedAPI.SetPublisher),
                    default,
                    response => response.Error);
            _harness.Sfu.StallNextSetPublisher(1);

            _harness.Sfu.SendError(ErrorCode.ParticipantNotFound, WebsocketReconnectStrategy.Rejoin);
            await _harness.SettleAsync(4);

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joining),
                "Precondition: REJOIN must be awaiting the stalled SetPublisher RPC.");

            await _harness.AdvanceSecondsAsync(_harness.Session.SfuRpcTimeoutSeconds + 5);

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "A stalled SetPublisher RPC must time out at SfuRpcTimeoutSeconds so REJOIN retries and recovers.");
            Assert.That(_harness.Sfu.SetPublisherRequests.Count, Is.EqualTo(2),
                "Timeout must not retry SetPublisher inside the same DoJoin; the second request must come from the REJOIN retry.");
        }

        private async Task When_set_publisher_stalls_during_rejoin_and_sfu_ws_disconnects_expect_immediate_abort_and_recovery_Async()
        {
            await _harness.ConnectAndJoinAsync();

            _harness.PeerConnections.PublisherInitTracksAsyncHook = sfuClient =>
                sfuClient.RpcCallAsync(
                    new SetPublisherRequest
                    {
                        SessionId = sfuClient.SessionId.ToString(),
                        Sdp = "v=0\r\ns=pub-offer\r\n"
                    },
                    GeneratedAPI.SetPublisher,
                    nameof(GeneratedAPI.SetPublisher),
                    default,
                    response => response.Error);
            _harness.Sfu.StallNextSetPublisher(1);

            _harness.Sfu.SendError(ErrorCode.ParticipantNotFound, WebsocketReconnectStrategy.Rejoin);
            await _harness.SettleAsync(4);

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joining),
                "Precondition: REJOIN must be awaiting the stalled SetPublisher RPC.");

            _harness.Sfu.SimulateUnexpectedDisconnect();
            await _harness.AdvanceSecondsAsync(3);

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "SFU WS disconnect while awaiting SetPublisher in Joining must cancel immediately without waiting for SfuRpcTimeoutSeconds.");
            Assert.That(_harness.Sfu.JoinRequests.Count, Is.EqualTo(3),
                "Expected initial join, aborted rejoin, and recovered rejoin.");
        }

        private bool _savedIgnoreFailingMessages;
        private RtcSessionRecoveryHarness _harness;
    }
}
#endif
