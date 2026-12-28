#if STREAM_TESTS_ENABLED
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using StreamVideo.Core.Configs;
using StreamVideo.Core.Exceptions;
using StreamVideo.Core.InternalDTO.Models;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Core.LowLevelClient.WebSockets;
using StreamVideo.Core.State;
using StreamVideo.Core.StatefulModels;
using StreamVideo.Libs.Logs;
using StreamVideo.Libs.NetworkMonitors;
using StreamVideo.Libs.Serialization;
using StreamVideo.Libs.Time;
using StreamVideo.Tests.Shared;
using StreamVideo.v1.Sfu.Models;
using UnityEngine.TestTools;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for the retry-loop escalation logic inside <see cref="RtcSession.Reconnect"/>.
    /// Validates that the loop correctly escalates from FAST to REJOIN based on
    /// attempt count, peer connection health, fast-reconnect deadline, and error severity,
    /// and that the loop terminates on offline state or unrecoverable errors.
    /// </summary>
    internal sealed class ReconnectRetryTests
    {
        [SetUp]
        public void SetUp()
        {
            _timeService = Substitute.For<ITimeService>();
            _timeService.UtcNow.Returns(new DateTime(2025, 1, 1, 12, 0, 0, DateTimeKind.Utc));

            _networkMonitor = Substitute.For<INetworkMonitor>();
            _networkMonitor.IsNetworkAvailable.Returns(true);

            var factory = Substitute.For<ISfuWebSocketFactory>();
            factory.Create().Returns(Substitute.For<ISfuWebSocket>());
            _sfuWebSocketFactory = factory;

            CreateSession(new StreamClientConfig());
        }

        private void CreateSession(StreamClientConfig config)
        {
            _session?.Dispose();

            _session = new RetryTestableRtcSession(
                sfuWebSocketFactory: _sfuWebSocketFactory,
                httpClientFactory: _ => null,
                logs: Substitute.For<ILogs>(),
                serializer: Substitute.For<ISerializer>(),
                timeService: _timeService,
                lowLevelClient: null,
                config: config,
                networkMonitor: _networkMonitor
            );
            _session.SessionId.Regenerate();
            _session.CallStateChanged += (_, current) => _session.RecordedStates.Add(current);
        }

        [TearDown]
        public void TearDown()
        {
            _session?.Dispose();
        }

        [UnityTest]
        public IEnumerator When_fast_reconnect_fails_max_allowed_times_expect_escalation_to_rejoin()
            => When_fast_reconnect_fails_max_allowed_times_expect_escalation_to_rejoin_Async().RunAsIEnumerator();

        private async Task When_fast_reconnect_fails_max_allowed_times_expect_escalation_to_rejoin_Async()
        {
            _session.CallState = CallingState.Joined;
            _session._fastReconnectDeadlineSeconds = 999;
            _session.PeerConnectionsHealthy = true;

            await _session.CallReconnect(WebsocketReconnectStrategy.Fast, "test");

            Assert.That(_session.FastReconnectCallCount,
                Is.GreaterThanOrEqualTo(RtcSession.CallRejoinMaxFastAttempts),
                "FAST should be attempted at least CallRejoinMaxFastAttempts times before escalating.");
            Assert.That(_session.FastReconnectCallCount,
                Is.LessThanOrEqualTo(RtcSession.CallRejoinMaxFastAttempts + 1),
                "FAST attempts should be bounded by CallRejoinMaxFastAttempts.");
            Assert.That(_session.RejoinCallCount, Is.EqualTo(1),
                "After exhausting FAST attempts, exactly one REJOIN should be triggered to complete the reconnection.");
        }

        [UnityTest]
        public IEnumerator When_fast_reconnect_fails_and_peer_connections_unhealthy_expect_immediate_rejoin()
            => When_fast_reconnect_fails_and_peer_connections_unhealthy_expect_immediate_rejoin_Async().RunAsIEnumerator();

        private async Task When_fast_reconnect_fails_and_peer_connections_unhealthy_expect_immediate_rejoin_Async()
        {
            _session.CallState = CallingState.Joined;
            _session._fastReconnectDeadlineSeconds = 999;
            _session.PeerConnectionsHealthy = true;
            _session.OnFastReconnectCalled = session => session.PeerConnectionsHealthy = false;

            await _session.CallReconnect(WebsocketReconnectStrategy.Fast, "test");

            Assert.That(_session.FastReconnectCallCount, Is.EqualTo(1),
                "FAST should be attempted exactly once; when peer connections become unhealthy " +
                "during the attempt, there is no point retrying FAST.");
            Assert.That(_session.RejoinCallCount, Is.EqualTo(1),
                "Unhealthy peer connections should cause immediate escalation to REJOIN " +
                "without waiting for CallRejoinMaxFastAttempts.");
        }

        [UnityTest]
        public IEnumerator When_fast_reconnect_deadline_exceeded_expect_escalation_to_rejoin()
            => When_fast_reconnect_deadline_exceeded_expect_escalation_to_rejoin_Async().RunAsIEnumerator();

        private async Task When_fast_reconnect_deadline_exceeded_expect_escalation_to_rejoin_Async()
        {
            _session.CallState = CallingState.Joined;
            _session._fastReconnectDeadlineSeconds = 30;
            _session.PeerConnectionsHealthy = true;

            var baseTime = new DateTime(2025, 1, 1, 12, 0, 0, DateTimeKind.Utc);
            _timeService.UtcNow.Returns(baseTime, baseTime.AddSeconds(31));

            await _session.CallReconnect(WebsocketReconnectStrategy.Fast, "test");

            Assert.That(_session.FastReconnectCallCount, Is.EqualTo(1),
                "FAST should be attempted exactly once; after the first failure the elapsed time " +
                "exceeds the 30-second deadline, triggering immediate escalation.");
            Assert.That(_session.RejoinCallCount, Is.EqualTo(1),
                "Exceeding the fast reconnect deadline should escalate to REJOIN " +
                "because the SFU session has likely expired.");
        }

        [UnityTest]
        public IEnumerator When_device_goes_offline_during_reconnect_expect_loop_stops()
            => When_device_goes_offline_during_reconnect_expect_loop_stops_Async().RunAsIEnumerator();

        private async Task When_device_goes_offline_during_reconnect_expect_loop_stops_Async()
        {
            _session.CallState = CallingState.Joined;
            _session._fastReconnectDeadlineSeconds = 999;
            _session.OnFastReconnectCalled = _ => _networkMonitor.IsNetworkAvailable.Returns(false);

            await _session.CallReconnect(WebsocketReconnectStrategy.Fast, "test");

            Assert.That(_session.FastReconnectCallCount, Is.EqualTo(1),
                "Reconnection should stop after detecting network is down without additional retry attempts.");
            Assert.That(_session.RejoinCallCount, Is.EqualTo(0),
                "Going offline should stop the reconnection loop entirely, not escalate to REJOIN.");
        }

        [UnityTest]
        public IEnumerator When_migrate_reconnect_fails_expect_immediate_escalation_to_rejoin()
            => When_migrate_reconnect_fails_expect_immediate_escalation_to_rejoin_Async().RunAsIEnumerator();

        private async Task When_migrate_reconnect_fails_expect_immediate_escalation_to_rejoin_Async()
        {
            _session.CallState = CallingState.Joined;
            _session._fastReconnectDeadlineSeconds = 999;
            _session.PeerConnectionsHealthy = true;

            await _session.CallReconnect(WebsocketReconnectStrategy.Migrate, "test");

            Assert.That(_session.FastReconnectCallCount, Is.EqualTo(0),
                "Migration failure should escalate directly to REJOIN, never to FAST.");
            Assert.That(_session.RejoinCallCount, Is.EqualTo(1),
                "When Migrate reconnect fails, wasMigrating=true " +
                "should cause immediate escalation to REJOIN.");
        }

        [UnityTest]
        public IEnumerator When_unrecoverable_api_error_during_reconnect_expect_reconnecting_failed_then_left()
            => When_unrecoverable_api_error_during_reconnect_expect_reconnecting_failed_then_left_Async().RunAsIEnumerator();

        private async Task When_unrecoverable_api_error_during_reconnect_expect_reconnecting_failed_then_left_Async()
        {
            _session.CallState = CallingState.Joined;
            _session._fastReconnectDeadlineSeconds = 999;
            _session.FastReconnectException = new StreamApiException(
                new APIErrorInternalDTO { Unrecoverable = true, Message = "Unrecoverable test error" });

            await _session.CallReconnect(WebsocketReconnectStrategy.Fast, "test");

            AssertGaveUpAndLeft("An unrecoverable API error during reconnection");
            Assert.That(_session.FastReconnectCallCount, Is.EqualTo(1),
                "Reconnection should stop after the first unrecoverable error without retrying.");
            Assert.That(_session.RejoinCallCount, Is.EqualTo(0),
                "Unrecoverable errors should not escalate to REJOIN — there is no point retrying.");
        }

        [UnityTest]
        public IEnumerator When_rejoin_keeps_failing_expect_give_up_after_rejoin_attempt_limit()
            => When_rejoin_keeps_failing_expect_give_up_after_rejoin_attempt_limit_Async().RunAsIEnumerator();

        private async Task When_rejoin_keeps_failing_expect_give_up_after_rejoin_attempt_limit_Async()
        {
            _session.CallState = CallingState.Joined;
            _session.RejoinException = new Exception("Simulated REJOIN failure");

            await _session.CallReconnect(WebsocketReconnectStrategy.Rejoin, "test");

            Assert.That(_session.RejoinCallCount, Is.EqualTo(RtcSession.MaxRejoinAttemptsPerWindow),
                "REJOIN must be attempted exactly MaxRejoinAttemptsPerWindow times within the window before giving up.");
            AssertGaveUpAndLeft("Exceeding the rejoin attempt limit");
            Assert.That(_session.IsReconnectInProgress, Is.False,
                "The reconnect guard must be released after giving up.");
        }

        [UnityTest]
        public IEnumerator When_fast_reconnect_keeps_failing_expect_no_rejoin_attempt_limit()
            => When_fast_reconnect_keeps_failing_expect_no_rejoin_attempt_limit_Async().RunAsIEnumerator();

        private async Task When_fast_reconnect_keeps_failing_expect_no_rejoin_attempt_limit_Async()
        {
            _session.CallState = CallingState.Joined;
            _session.EnableFastToRejoinEscalation = false;
            var fastAttemptsToFail = RtcSession.MaxRejoinAttemptsPerWindow * 2;
            _session.OnFastReconnectCalled = session =>
            {
                if (session.FastReconnectCallCount > fastAttemptsToFail)
                {
                    session.FastReconnectException = null;
                }
            };

            await _session.CallReconnect(WebsocketReconnectStrategy.Fast, "test");

            Assert.That(_session.FastReconnectCallCount, Is.EqualTo(fastAttemptsToFail + 1),
                "FAST attempts must not count toward the rejoin attempt limit.");
            Assert.That(_session.CallState, Is.EqualTo(CallingState.Joined),
                "FAST recovery must succeed after more failed FAST attempts than the rejoin attempt limit.");
            Assert.That(_session.RecordedStates, Has.No.Member(CallingState.ReconnectingFailed),
                "Failed FAST attempts alone must not trigger giving up.");
        }

        [UnityTest]
        public IEnumerator When_reconnect_timeout_elapses_expect_give_up_before_next_attempt()
            => When_reconnect_timeout_elapses_expect_give_up_before_next_attempt_Async().RunAsIEnumerator();

        private async Task When_reconnect_timeout_elapses_expect_give_up_before_next_attempt_Async()
        {
            var baseTime = new DateTime(2025, 1, 1, 12, 0, 0, DateTimeKind.Utc);
            CreateSession(new StreamClientConfig { ReconnectTimeoutSeconds = 10f });
            _session.CallState = CallingState.Joined;
            _session._fastReconnectDeadlineSeconds = 999;
            _session.OnFastReconnectCalled = _ => _timeService.UtcNow.Returns(baseTime.AddSeconds(11));

            await _session.CallReconnect(WebsocketReconnectStrategy.Fast, "test");

            Assert.That(_session.FastReconnectCallCount, Is.EqualTo(1),
                "No further attempt may start once the reconnect timeout has elapsed.");
            Assert.That(_session.RejoinCallCount, Is.EqualTo(0),
                "No REJOIN may start once the reconnect timeout has elapsed.");
            AssertGaveUpAndLeft("Reaching the reconnect timeout");
        }

        [UnityTest]
        public IEnumerator When_reconnect_timeout_is_zero_expect_no_give_up_on_elapsed_time()
            => When_reconnect_timeout_is_zero_expect_no_give_up_on_elapsed_time_Async().RunAsIEnumerator();

        private async Task When_reconnect_timeout_is_zero_expect_no_give_up_on_elapsed_time_Async()
        {
            var baseTime = new DateTime(2025, 1, 1, 12, 0, 0, DateTimeKind.Utc);
            CreateSession(new StreamClientConfig { ReconnectTimeoutSeconds = 0f });
            _session.CallState = CallingState.Joined;
            _session._fastReconnectDeadlineSeconds = 999;
            _session.OnFastReconnectCalled = _ => _timeService.UtcNow.Returns(baseTime.AddHours(1));

            await _session.CallReconnect(WebsocketReconnectStrategy.Fast, "test");

            Assert.That(_session.RejoinCallCount, Is.EqualTo(1),
                "With a timeout of 0, elapsed time alone must not stop the reconnect.");
            Assert.That(_session.CallState, Is.EqualTo(CallingState.Joined),
                "With a timeout of 0, the reconnect must complete.");
        }

        [TestCase(0, 250, 500)]
        [TestCase(1, 250, 2500)]
        [TestCase(2, 2000, 4500)]
        [TestCase(3, 4000, 5000)]
        [TestCase(4, 5000, 5000)]
        [TestCase(50, 5000, 5000)]
        public void When_computing_reconnect_retry_interval_expect_jittered_backoff_capped_at_5_seconds(
            int failedAttempts, int expectedMinMs, int expectedMaxMs)
        {
            Assert.That(RtcSession.GetReconnectRetryInterval(failedAttempts, 0).TotalMilliseconds,
                Is.EqualTo(expectedMinMs).Within(0.001),
                $"Lowest retry interval after {failedAttempts} failed attempts.");
            Assert.That(RtcSession.GetReconnectRetryInterval(failedAttempts, 1).TotalMilliseconds,
                Is.EqualTo(expectedMaxMs).Within(0.001),
                $"Highest retry interval after {failedAttempts} failed attempts.");
            Assert.That(RtcSession.GetReconnectRetryInterval(failedAttempts, 0.5).TotalMilliseconds,
                Is.InRange(expectedMinMs, expectedMaxMs),
                $"Retry interval after {failedAttempts} failed attempts must stay within its bounds.");
        }

        private void AssertGaveUpAndLeft(string cause)
        {
            var failedIndex = _session.RecordedStates.IndexOf(CallingState.ReconnectingFailed);
            Assert.That(failedIndex, Is.GreaterThanOrEqualTo(0),
                $"{cause} must transition CallState to ReconnectingFailed.");
            Assert.That(_session.RecordedStates.Skip(failedIndex + 1),
                Is.EqualTo(new[] { CallingState.Leaving, CallingState.Left }),
                $"{cause} must leave the call right after ReconnectingFailed.");
        }

        private ITimeService _timeService;
        private INetworkMonitor _networkMonitor;
        private ISfuWebSocketFactory _sfuWebSocketFactory;
        private RetryTestableRtcSession _session;

        /// <summary>
        /// Test subclass of <see cref="RtcSession"/> that lets the real
        /// <see cref="RtcSession.Reconnect"/> retry loop run, but stubs out the
        /// actual FAST / REJOIN operations and the inter-retry delay. This allows
        /// tests to verify the escalation logic (attempt counting, deadline, PC health)
        /// in isolation without real networking, WebRTC, or wall-clock delays.
        /// </summary>
        private class RetryTestableRtcSession : RtcSession
        {
            public bool PeerConnectionsHealthy { get; set; } = true;
            public int FastReconnectCallCount { get; private set; }
            public int RejoinCallCount { get; private set; }
            public int MigrateCallCount { get; private set; }
            public Action<RetryTestableRtcSession> OnFastReconnectCalled { get; set; }
            public Exception FastReconnectException { get; set; } = new Exception("Simulated FAST reconnect failure");
            public Exception RejoinException { get; set; }
            public List<CallingState> RecordedStates { get; } = new List<CallingState>();

            public RetryTestableRtcSession(ISfuWebSocketFactory sfuWebSocketFactory,
                Func<IStreamCall, HttpClient> httpClientFactory,
                ILogs logs, ISerializer serializer, ITimeService timeService,
                StreamVideoLowLevelClient lowLevelClient,
                StreamClientConfig config, INetworkMonitor networkMonitor)
                : base(sfuWebSocketFactory, httpClientFactory, logs, serializer,
                    timeService, lowLevelClient, config, networkMonitor)
            {
            }

            public Task CallReconnect(WebsocketReconnectStrategy strategy, string reason)
                => Reconnect(strategy, reason);

            protected override bool ArePeerConnectionsHealthy() => PeerConnectionsHealthy;

            protected override Task ReconnectRetryDelay(int failedAttempts) => Task.CompletedTask;

            protected override Task ReconnectFast()
            {
                FastReconnectCallCount++;
                CallState = CallingState.Reconnecting;
                OnFastReconnectCalled?.Invoke(this);
                if (FastReconnectException != null)
                {
                    throw FastReconnectException;
                }

                CallState = CallingState.Joined;
                return Task.CompletedTask;
            }

            protected override Task ReconnectRejoin()
            {
                RejoinCallCount++;
                CallState = CallingState.Reconnecting;
                if (RejoinException != null)
                {
                    throw RejoinException;
                }

                CallState = CallingState.Joined;
                return Task.CompletedTask;
            }

            protected override Task ReconnectMigrate()
            {
                MigrateCallCount++;
                CallState = CallingState.Migrating;
                throw new NotImplementedException("Simulated Migrate failure");
            }
        }
    }
}
#endif
