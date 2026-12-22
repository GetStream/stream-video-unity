#if STREAM_TESTS_ENABLED
using System.Collections;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Tests.Shared;
using StreamVideo.v1.Sfu.Models;
using UnityEngine.TestTools;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests the Editor/development seam on <see cref="RtcSession"/> that injects the production
    /// GoAway handler and the production unexpected SFU disconnect path.
    /// </summary>
    internal sealed class RtcSessionDebugRecoveryHookTests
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
        public IEnumerator When_debug_receive_go_away_from_joined_expect_migrating_and_same_session()
            => When_debug_receive_go_away_from_joined_expect_migrating_and_same_session_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_debug_receive_go_away_while_not_joined_expect_false_and_state_unchanged()
            => When_debug_receive_go_away_while_not_joined_expect_false_and_state_unchanged_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_debug_drop_sfu_socket_from_joined_expect_fast_or_rejoin_without_migrating()
            => When_debug_drop_sfu_socket_from_joined_expect_fast_or_rejoin_without_migrating_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_debug_drop_sfu_socket_from_joined_expect_no_leave_request()
            => When_debug_drop_sfu_socket_from_joined_expect_no_leave_request_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_debug_drop_sfu_socket_while_not_joined_expect_false_and_state_unchanged()
            => When_debug_drop_sfu_socket_while_not_joined_expect_false_and_state_unchanged_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        private async Task When_debug_receive_go_away_from_joined_expect_migrating_and_same_session_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var initialSessionId = _harness.Session.SessionId.ToString();

            Assert.That(_harness.Session.DebugReceiveGoAway(), Is.True,
                "DebugReceiveGoAway must accept a Joined call with a current SFU socket.");
            await _harness.SettleAsync();

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Migrating),
                "DebugReceiveGoAway must enter the production GoAway path and set Migrating.");
            Assert.That(_harness.Session.SessionId.ToString(), Is.EqualTo(initialSessionId),
                "The production GoAway path must keep the session id during the migration attempt.");
            Assert.That(_harness.Sfu.JoinRequests.Last().ReconnectDetails.Strategy,
                Is.EqualTo(WebsocketReconnectStrategy.Migrate),
                "DebugReceiveGoAway must join the new SFU with Strategy = Migrate.");
        }

        private async Task When_debug_receive_go_away_while_not_joined_expect_false_and_state_unchanged_Async()
        {
            await Task.Yield();
            var stateBefore = _harness.Session.CallState;

            Assert.That(_harness.Session.DebugReceiveGoAway(), Is.False,
                "DebugReceiveGoAway must fail closed when the call is not Joined.");
            Assert.That(_harness.Session.CallState, Is.EqualTo(stateBefore),
                "A rejected DebugReceiveGoAway must not change calling state.");
            Assert.That(_harness.StateTransitions, Is.Empty,
                "A rejected DebugReceiveGoAway must not start recovery.");
        }

        private async Task When_debug_drop_sfu_socket_from_joined_expect_fast_or_rejoin_without_migrating_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var initialSessionId = _harness.Session.SessionId.ToString();

            Assert.That(_harness.Session.DebugDropSfuSocket(), Is.True,
                "DebugDropSfuSocket must accept a Joined call with a current SFU socket.");
            await _harness.SettleAsync();

            Assert.That(_harness.StateTransitions.Any(t => t.current == CallingState.Migrating), Is.False,
                "Dropping the SFU socket must not enter Migrating.");
            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "An unexpected SFU drop must recover to Joined through FAST or REJOIN.");

            var lastJoin = _harness.Sfu.JoinRequests.Last();
            Assert.That(lastJoin.ReconnectDetails.Strategy,
                Is.EqualTo(WebsocketReconnectStrategy.Fast).Or.EqualTo(WebsocketReconnectStrategy.Rejoin),
                "DebugDropSfuSocket must start FAST or REJOIN, never MIGRATE.");

            if (lastJoin.ReconnectDetails.Strategy == WebsocketReconnectStrategy.Fast)
            {
                Assert.That(_harness.Session.SessionId.ToString(), Is.EqualTo(initialSessionId),
                    "FAST recovery must keep the session id.");
            }
        }

        private async Task When_debug_drop_sfu_socket_from_joined_expect_no_leave_request_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var droppedSocket = _harness.Sfu.CurrentSocket;
            var leaveRequestsBefore = _harness.Sfu.LeaveRequests.Count;

            Assert.That(_harness.Session.DebugDropSfuSocket(), Is.True,
                "DebugDropSfuSocket must accept a Joined call with a current SFU socket.");
            await _harness.SettleAsync();

            Assert.That(droppedSocket.LeaveRequestCount, Is.Zero,
                "DropConnection must not send LeaveCallRequest on the dropped socket.");
            Assert.That(_harness.Sfu.LeaveRequests.Count, Is.EqualTo(leaveRequestsBefore),
                "An unexpected SFU drop must not send a leave request.");
        }

        private async Task When_debug_drop_sfu_socket_while_not_joined_expect_false_and_state_unchanged_Async()
        {
            await Task.Yield();
            var stateBefore = _harness.Session.CallState;

            Assert.That(_harness.Session.DebugDropSfuSocket(), Is.False,
                "DebugDropSfuSocket must fail closed when the call is not Joined.");
            Assert.That(_harness.Session.CallState, Is.EqualTo(stateBefore),
                "A rejected DebugDropSfuSocket must not change calling state.");
            Assert.That(_harness.StateTransitions, Is.Empty,
                "A rejected DebugDropSfuSocket must not start recovery.");
        }

        private RtcSessionRecoveryHarness _harness;
        private bool _savedIgnoreFailingMessages;
    }
}
#endif
