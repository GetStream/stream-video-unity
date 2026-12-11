#if STREAM_TESTS_ENABLED
using System.Collections;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using StreamVideo.Core;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Tests.Shared;
using StreamVideo.v1.Sfu.Models;
using Unity.WebRTC;
using UnityEngine.TestTools;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for how <see cref="RtcSession"/> recovery attempts treat one-time join actions, user mute intent,
    /// ICE disconnects, and queued reconnect requests (UNI-248).
    /// </summary>
    internal sealed class RtcSessionRecoveryAttemptTests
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
        public IEnumerator When_rejoin_after_ringing_join_expect_coordinator_join_without_ring_and_notify()
            => When_rejoin_after_ringing_join_expect_coordinator_join_without_ring_and_notify_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_join_retries_after_ringing_coordinator_join_expect_ring_and_notify_sent_once()
            => When_join_retries_after_ringing_coordinator_join_expect_ring_and_notify_sent_once_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_user_mutes_while_rejoin_is_in_flight_expect_mute_kept_after_rejoin()
            => When_user_mutes_while_rejoin_is_in_flight_expect_mute_kept_after_rejoin_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_fast_attempt_fails_expect_next_fast_attempt_keeps_peer_connections()
            => When_fast_attempt_fails_expect_next_fast_attempt_keeps_peer_connections_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_ice_disconnects_for_one_second_expect_no_ice_restart()
            => When_ice_disconnects_for_one_second_expect_no_ice_restart_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_ice_stays_disconnected_past_grace_period_expect_single_ice_restart()
            => When_ice_stays_disconnected_past_grace_period_expect_single_ice_restart_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_ice_disconnects_repeatedly_without_connecting_expect_restart_after_first_grace_period()
            => When_ice_disconnects_repeatedly_without_connecting_expect_restart_after_first_grace_period_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_publisher_ice_restart_fails_with_signal_lost_expect_fast_reconnect()
            => When_publisher_ice_restart_fails_with_signal_lost_expect_fast_reconnect_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_fast_request_queued_after_pending_rejoin_expect_rejoin_runs()
            => When_fast_request_queued_after_pending_rejoin_expect_rejoin_runs_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        private async Task When_rejoin_after_ringing_join_expect_coordinator_join_without_ring_and_notify_Async()
        {
            await _harness.ConnectAndJoinAsync(ring: true, notify: true);
            var firstJoin = _harness.Coordinator.JoinRequests.Single();
            Assert.That(firstJoin.Ring && firstJoin.Notify, Is.True,
                "Precondition: the initial coordinator join must carry ring and notify.");

            _harness.Sfu.SendError(ErrorCode.ParticipantNotFound, WebsocketReconnectStrategy.Rejoin);
            await _harness.SettleAsync(16);

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "REJOIN must recover the call.");
            Assert.That(_harness.Coordinator.JoinRequests.Count, Is.EqualTo(2),
                "REJOIN must send one coordinator join.");
            var rejoin = _harness.Coordinator.JoinRequests.Last();
            Assert.That(rejoin.Ring, Is.False, "REJOIN must not ring the call members again.");
            Assert.That(rejoin.Notify, Is.False, "REJOIN must not notify the call members again.");
        }

        private async Task When_join_retries_after_ringing_coordinator_join_expect_ring_and_notify_sent_once_Async()
        {
            // Two SFU failures on the same edge make the third attempt send another coordinator join
            _harness.Sfu.FailNextSocketConnects(RtcSession.SfuFailuresBeforeExclusion);

            await _harness.ConnectAndJoinAsync(ring: true, notify: true);

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "The join must succeed after the retries.");
            Assert.That(_harness.Coordinator.JoinRequests.Count, Is.EqualTo(2),
                "Precondition: excluding the failing SFU must send a second coordinator join.");
            Assert.That(_harness.Coordinator.JoinRequests.Count(r => r.Ring), Is.EqualTo(1),
                "Ring must be sent only with the first successful coordinator join.");
            Assert.That(_harness.Coordinator.JoinRequests.Count(r => r.Notify), Is.EqualTo(1),
                "Notify must be sent only with the first successful coordinator join.");
            Assert.That(_harness.Coordinator.JoinRequests.First().Ring, Is.True,
                "The first coordinator join must carry ring.");
        }

        private async Task When_user_mutes_while_rejoin_is_in_flight_expect_mute_kept_after_rejoin_Async()
        {
            await _harness.ConnectAndJoinAsync();
            _harness.Session.TrySetPublisherAudioTrackEnabled(true);
            _harness.Session.TrySetPublisherVideoTrackEnabled(true);

            // The new publisher is set up with both tracks, then the user mutes before the rejoin completes
            _harness.PeerConnections.PublisherInitTracksHook
                = () => _harness.Session.TrySetPublisherAudioTrackEnabled(false);

            _harness.Sfu.SendError(ErrorCode.ParticipantNotFound, WebsocketReconnectStrategy.Rejoin);
            await _harness.SettleAsync(16);

            Assert.That(_harness.PeerConnections.CreatedPublishers.Count, Is.EqualTo(2),
                "Precondition: REJOIN must create a new publisher.");
            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "REJOIN must recover the call.");
            Assert.That(_harness.Session.PublisherAudioTrackIsEnabled, Is.False,
                "A mute made while the rejoin was in flight must not be undone.");
            Assert.That(_harness.Session.PublisherVideoTrackIsEnabled, Is.True,
                "Video the user left enabled must stay enabled.");
        }

        private async Task When_fast_attempt_fails_expect_next_fast_attempt_keeps_peer_connections_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var initialSessionId = _harness.Session.SessionId.ToString();
            var publisher = _harness.PeerConnections.CurrentPublisher;
            var subscriber = _harness.PeerConnections.CurrentSubscriber;
            var coordinatorJoinsBefore = _harness.Coordinator.JoinRequests.Count;
            var socketsBefore = _harness.Sfu.CreatedSockets.Count;

            _harness.Sfu.FailNextSocketConnects(1);
            _harness.Sfu.SimulateUnexpectedDisconnect();
            await _harness.AdvanceSecondsAsync(5);

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "The second FAST attempt must recover the call.");
            Assert.That(_harness.Sfu.CreatedSockets.Count - socketsBefore, Is.GreaterThanOrEqualTo(2),
                "Precondition: one failed and one successful FAST attempt must each open a socket.");
            Assert.That(_harness.Sfu.JoinRequests.Last().ReconnectDetails.Strategy,
                Is.EqualTo(WebsocketReconnectStrategy.Fast),
                "A single failed FAST attempt must be followed by another FAST attempt.");
            Assert.That(_harness.Coordinator.JoinRequests.Count, Is.EqualTo(coordinatorJoinsBefore),
                "FAST attempts must not escalate to a coordinator join.");
            Assert.That(_harness.PeerConnections.CurrentPublisher, Is.SameAs(publisher),
                "A failed FAST attempt must keep the publisher.");
            Assert.That(_harness.PeerConnections.CurrentSubscriber, Is.SameAs(subscriber),
                "A failed FAST attempt must keep the subscriber.");
            Assert.That(publisher.IsDisposed || subscriber.IsDisposed, Is.False,
                "A failed FAST attempt must not dispose the peer connections.");
            Assert.That(_harness.Session.SessionId.ToString(), Is.EqualTo(initialSessionId),
                "A failed FAST attempt must keep the session id.");
            Assert.That(_harness.Sfu.LeaveRequests.Any(r => r.SessionId == initialSessionId), Is.False,
                "A failed FAST attempt must not send a leave request for the resumed session.");
        }

        private async Task When_ice_disconnects_for_one_second_expect_no_ice_restart_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var publisher = _harness.PeerConnections.CurrentPublisher;
            var subscriber = _harness.PeerConnections.CurrentSubscriber;

            publisher.SimulateIceState(RTCIceConnectionState.Disconnected);
            subscriber.SimulateIceState(RTCIceConnectionState.Disconnected);
            await _harness.AdvanceSecondsAsync(1);
            publisher.SimulateIceState(RTCIceConnectionState.Connected);
            subscriber.SimulateIceState(RTCIceConnectionState.Connected);
            await _harness.AdvanceSecondsAsync(PeerConnectionBase.IceRestartDelaySeconds * 2);

            Assert.That(publisher.RestartIceCount, Is.Zero,
                "A publisher ICE blip that recovers within the grace period must not restart ICE.");
            Assert.That(_harness.Sfu.IceRestartRequests, Is.Empty,
                "A subscriber ICE blip that recovers within the grace period must not request an ICE restart.");
            Assert.That(_harness.Sfu.JoinRequests.Count, Is.EqualTo(1),
                "An ICE blip must not start a reconnect.");
        }

        private async Task When_ice_stays_disconnected_past_grace_period_expect_single_ice_restart_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var publisher = _harness.PeerConnections.CurrentPublisher;

            publisher.SimulateIceState(RTCIceConnectionState.Disconnected);
            await _harness.AdvanceSecondsAsync(PeerConnectionBase.IceRestartDelaySeconds - 0.5);

            Assert.That(publisher.RestartIceCount, Is.Zero,
                "ICE must not restart before the grace period elapses.");

            await _harness.AdvanceSecondsAsync(PeerConnectionBase.IceRestartDelaySeconds * 2);

            Assert.That(publisher.RestartIceCount, Is.EqualTo(1),
                "ICE that stays disconnected past the grace period must restart exactly once.");
        }

        private async Task When_ice_disconnects_repeatedly_without_connecting_expect_restart_after_first_grace_period_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var publisher = _harness.PeerConnections.CurrentPublisher;

            publisher.SimulateIceState(RTCIceConnectionState.Disconnected);
            await _harness.AdvanceSecondsAsync(1.5);
            publisher.SimulateIceState(RTCIceConnectionState.Checking);
            publisher.SimulateIceState(RTCIceConnectionState.Disconnected);
            publisher.SimulateConnectionState(RTCPeerConnectionState.Disconnected);
            await _harness.AdvanceSecondsAsync(1.5);

            Assert.That(publisher.RestartIceCount, Is.EqualTo(1),
                "Repeated Disconnected events without reaching Connected must not postpone the ICE restart past the first grace period.");
        }

        private async Task When_publisher_ice_restart_fails_with_signal_lost_expect_fast_reconnect_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var initialSessionId = _harness.Session.SessionId.ToString();
            var publisher = _harness.PeerConnections.CurrentPublisher;
            publisher.NextRestartIceException = new NegotiationException(ErrorCode.ParticipantSignalLost,
                "SetPublisher request failed with: ParticipantSignalLost");

            publisher.SimulateIceState(RTCIceConnectionState.Disconnected);
            await _harness.AdvanceSecondsAsync(PeerConnectionBase.IceRestartDelaySeconds + 0.5);
            publisher.SimulateIceState(RTCIceConnectionState.Connected);
            await _harness.SettleAsync(16);

            Assert.That(_harness.Sfu.JoinRequests.Count, Is.EqualTo(2),
                "A publisher ICE restart failing with ParticipantSignalLost must start one reconnect.");
            Assert.That(_harness.Sfu.JoinRequests.Last().ReconnectDetails.Strategy,
                Is.EqualTo(WebsocketReconnectStrategy.Fast),
                "ParticipantSignalLost from the publisher must map to FAST, as it does for the subscriber.");
            Assert.That(_harness.Session.SessionId.ToString(), Is.EqualTo(initialSessionId),
                "FAST recovery must keep the session id.");
            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "FAST recovery must return to Joined.");
        }

        private async Task When_fast_request_queued_after_pending_rejoin_expect_rejoin_runs_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var initialSessionId = _harness.Session.SessionId.ToString();

            _harness.Session.QueuePendingReconnectRequest(WebsocketReconnectStrategy.Rejoin, "Connection failed");
            _harness.Session.QueuePendingReconnectRequest(WebsocketReconnectStrategy.Fast, "SFU WS was disconnected");
            await _harness.SettleAsync(16);

            Assert.That(_harness.Sfu.JoinRequests.Count, Is.EqualTo(2),
                "The queued request must run exactly one reconnect.");
            var lastJoin = _harness.Sfu.JoinRequests.Last();
            Assert.That(lastJoin.ReconnectDetails.Strategy, Is.EqualTo(WebsocketReconnectStrategy.Rejoin),
                "A later FAST request must not replace a pending REJOIN.");
            Assert.That(lastJoin.ReconnectDetails.PreviousSessionId, Is.EqualTo(initialSessionId),
                "The REJOIN must carry the original session id.");
        }

        private bool _savedIgnoreFailingMessages;
        private RtcSessionRecoveryHarness _harness;
    }
}
#endif
