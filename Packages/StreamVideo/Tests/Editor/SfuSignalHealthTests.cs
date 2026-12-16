#if STREAM_TESTS_ENABLED
using System.Net.WebSockets;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using StreamVideo.Core;
using StreamVideo.Core.Auth;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Core.LowLevelClient.WebSockets;
using StreamVideo.Core.Platform;
using StreamVideo.Core.Web;
using StreamVideo.Libs.Logs;
using StreamVideo.Libs.Serialization;
using StreamVideo.Libs.Time;
using StreamVideo.Libs.Websockets;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for <see cref="SfuSignalHealthLimits"/> and signal-loss handling in
    /// <see cref="BasePersistentWebSocket{TConnectRequest,TConnectResponse}"/>.
    /// </summary>
    internal sealed class SfuSignalHealthTests
    {
        [SetUp]
        public void SetUp()
        {
            _close = new TaskCompletionSource<bool>();
            _now = 0f;
            _time = Substitute.For<ITimeService>();
            _time.Time.Returns(0f);
            _websocket = Substitute.For<IWebsocketClient>();
            _websocket.DisconnectAsync(Arg.Any<WebSocketCloseStatus>(), Arg.Any<string>())
                .Returns(_close.Task);

            _socket = new HealthTestSocket(
                _websocket,
                Substitute.For<IReconnectScheduler>(),
                Substitute.For<IAuthProvider>(),
                Substitute.For<IRequestUriFactory>(),
                Substitute.For<ISerializer>(),
                _time,
                Substitute.For<ILogs>(),
                SfuSignalHealthLimits.SendIntervalSeconds,
                SfuSignalHealthLimits.LossAfterSeconds);
        }

        [Test]
        public void When_limits_are_read_expect_sfu_ping_every_5_seconds_and_loss_at_15()
        {
            Assert.That(SfuSignalHealthLimits.SendIntervalSeconds, Is.EqualTo(5),
                "The SFU health ping should be sent every 5 seconds.");
            Assert.That(SfuSignalHealthLimits.LossAfterSeconds, Is.EqualTo(15),
                "SFU signal loss should be declared 15 seconds after the last health response.");
        }

        [Test]
        public void When_coordinator_socket_is_created_expect_10_second_ping_and_30_second_timeout()
        {
            var coordinator = new CoordinatorLimitProbe(
                Substitute.For<IWebsocketClient>(),
                Substitute.For<IReconnectScheduler>(),
                Substitute.For<IAuthProvider>(),
                Substitute.For<IRequestUriFactory>(),
                Substitute.For<ISerializer>(),
                Substitute.For<ITimeService>(),
                Substitute.For<ILogs>());

            Assert.That(coordinator.SendInterval, Is.EqualTo(10),
                "The coordinator health ping stays at 10 seconds.");
            Assert.That(coordinator.LossAfter, Is.EqualTo(30),
                "The coordinator health timeout stays at 30 seconds.");
        }

        [Test]
        public void When_update_runs_expect_socket_exceptions_are_drained()
        {
            _socket.MarkConnected();

            _socket.Update();

            _websocket.Received(1).Update();
        }

        [Test]
        public void When_health_interval_elapses_expect_one_health_check_and_no_disconnect()
        {
            _socket.MarkConnected();

            RunFramesUntil(SfuSignalHealthLimits.SendIntervalSeconds + 0.1f);

            Assert.That(_socket.HealthChecksSent, Is.EqualTo(1),
                "One SFU health check should be sent after the ping interval.");
            Assert.That(_socket.ConnectionState, Is.EqualTo(ConnectionState.Connected),
                "A health ping is not signal loss.");
            _websocket.DidNotReceive().DisconnectAsync(Arg.Any<WebSocketCloseStatus>(), Arg.Any<string>());
        }

        [Test]
        public void When_health_response_is_missing_for_15_seconds_expect_disconnect_without_waiting_for_close()
        {
            var leavingWhenLost = true;
            _socket.Disconnected += () => leavingWhenLost = _socket.IsLeaving;
            _socket.MarkConnected();

            RunFramesUntil(SfuSignalHealthLimits.LossAfterSeconds);

            Assert.That(_socket.ConnectionState, Is.EqualTo(ConnectionState.Connected),
                "Loss is declared only after the timeout, not at the exact boundary.");

            RunFramesUntil(SfuSignalHealthLimits.LossAfterSeconds + 0.01f);

            Assert.That(_socket.ConnectionState, Is.EqualTo(ConnectionState.Disconnected),
                "A silent SFU socket should be declared lost within 15 seconds.");
            Assert.That(_close.Task.IsCompleted, Is.False,
                "Recovery must not wait for the close handshake to finish.");
            Assert.That(leavingWhenLost, Is.False,
                "Signal loss is not a user leave, so reconnect must still run.");
            Assert.That(_socket.IsClosingClean, Is.False,
                "Signal loss is not a clean close.");
            _websocket.Received(1).DisconnectAsync(WebSocketCloseStatus.InternalServerError, Arg.Any<string>());

            RunFramesUntil(SfuSignalHealthLimits.LossAfterSeconds + 5f);

            _websocket.Received(1).DisconnectAsync(WebSocketCloseStatus.InternalServerError, Arg.Any<string>());
        }

        [Test]
        public void When_pong_is_queued_during_frame_gap_expect_processed_before_health_timeout_check()
        {
            _socket.MarkConnected();
            RunFramesUntil(SfuSignalHealthLimits.LossAfterSeconds);
            _socket.QueueHealthCheckResponse();

            RunSingleFrameAt(SfuSignalHealthLimits.LossAfterSeconds + 1f);

            Assert.That(_socket.ConnectionState, Is.EqualTo(ConnectionState.Connected),
                "A queued health response must be processed before checking for signal loss.");
            _websocket.DidNotReceive().DisconnectAsync(Arg.Any<WebSocketCloseStatus>(), Arg.Any<string>());
        }

        [Test]
        public void When_main_thread_stalls_past_timeout_expect_health_probe_and_no_disconnect()
        {
            _socket.MarkConnected();
            RunFramesUntil(2f);
            var sentBeforeStall = _socket.HealthChecksSent;

            RunSingleFrameAt(2f + SfuSignalHealthLimits.LossAfterSeconds * 2);

            Assert.That(_socket.ConnectionState, Is.EqualTo(ConnectionState.Connected),
                "No health checks are sent while Update is not running, so a stall must not be declared signal loss.");
            Assert.That(_socket.HealthChecksSent, Is.EqualTo(sentBeforeStall + 1),
                "A health check should be sent on the first frame after a stall.");
            _websocket.DidNotReceive().DisconnectAsync(Arg.Any<WebSocketCloseStatus>(), Arg.Any<string>());
        }

        [Test]
        public void When_silent_after_main_thread_stall_expect_disconnect_after_timeout()
        {
            _socket.MarkConnected();
            RunFramesUntil(2f);
            var resumedAt = 2f + SfuSignalHealthLimits.LossAfterSeconds * 2;
            RunSingleFrameAt(resumedAt);

            RunFramesUntil(resumedAt + SfuSignalHealthLimits.LossAfterSeconds);

            Assert.That(_socket.ConnectionState, Is.EqualTo(ConnectionState.Connected),
                "The health check window restarts when Update resumes.");

            RunFramesUntil(resumedAt + SfuSignalHealthLimits.LossAfterSeconds + 0.01f);

            Assert.That(_socket.ConnectionState, Is.EqualTo(ConnectionState.Disconnected),
                "A socket that stays silent after the stall must still be declared lost.");
        }

        [Test]
        public void When_send_only_interval_elapses_expect_one_health_payload_and_no_disconnect()
        {
            _socket.ForwardHealthCheckToSocket = true;
            _socket.MarkConnected();
            _socket.ResetBackgroundHealthClock();

            Assert.That(_socket.TryEnqueueHealthCheck(0f), Is.False,
                "A health check is not due at the start of the pause clock.");
            Assert.That(_socket.TryEnqueueHealthCheck(SfuSignalHealthLimits.SendIntervalSeconds), Is.False,
                "The pause sender uses the same greater-than interval as the main-thread monitor.");
            Assert.That(_socket.TryEnqueueHealthCheck(SfuSignalHealthLimits.SendIntervalSeconds + 0.1f), Is.True,
                "One health check is due after the send interval.");
            Assert.That(_socket.TryEnqueueHealthCheck(SfuSignalHealthLimits.SendIntervalSeconds + 0.2f), Is.False,
                "A second call inside the interval must not send again.");

            Assert.That(_socket.HealthChecksSent, Is.EqualTo(1),
                "Exactly one health payload is enqueued for the elapsed interval.");
            _websocket.Received(1).Send(Arg.Any<byte[]>());
            Assert.That(_socket.ConnectionState, Is.EqualTo(ConnectionState.Connected),
                "Enqueueing a health check is not signal loss.");
            _websocket.DidNotReceive().DisconnectAsync(Arg.Any<WebSocketCloseStatus>(), Arg.Any<string>());
        }

        [Test]
        public void When_send_only_runs_past_the_loss_window_expect_no_disconnect()
        {
            _socket.MarkConnected();
            _socket.ResetBackgroundHealthClock();

            Assert.That(_socket.TryEnqueueHealthCheck(1000f), Is.True);
            Assert.That(_socket.ConnectionState, Is.EqualTo(ConnectionState.Connected),
                "The pause sender does not declare signal loss, even far past the loss window.");
            _websocket.DidNotReceive().DisconnectAsync(Arg.Any<WebSocketCloseStatus>(), Arg.Any<string>());
        }

        [Test]
        public void When_disconnected_expect_send_only_enqueues_nothing()
        {
            Assert.That(_socket.TryEnqueueHealthCheck(100f), Is.False,
                "A socket that is not connected does not enqueue a health check.");
            Assert.That(_socket.HealthChecksSent, Is.EqualTo(0));
        }

        [Test]
        public void When_send_only_does_not_move_receive_time_expect_unity_clock_still_declares_loss()
        {
            _socket.MarkConnected();
            _socket.ResetBackgroundHealthClock();
            Assert.That(_socket.TryEnqueueHealthCheck(SfuSignalHealthLimits.SendIntervalSeconds + 0.1f), Is.True);

            RunFramesUntil(SfuSignalHealthLimits.LossAfterSeconds);

            Assert.That(_socket.ConnectionState, Is.EqualTo(ConnectionState.Connected),
                "A background health send must not move the receive deadline forward.");

            RunFramesUntil(SfuSignalHealthLimits.LossAfterSeconds + 0.01f);

            Assert.That(_socket.ConnectionState, Is.EqualTo(ConnectionState.Disconnected),
                "Silence on the Unity clock still declares loss. The pause clock is not subtracted from it.");
        }

        [Test]
        public void When_paused_for_12_seconds_expect_two_sfu_and_one_coordinator_health_check()
        {
            var sfu = CreateSocket(SfuSignalHealthLimits.SendIntervalSeconds, SfuSignalHealthLimits.LossAfterSeconds);
            var coordinator = CreateSocket(10, 30);
            sfu.MarkConnected();
            coordinator.MarkConnected();
            var timer = new CallBackgroundHealthTimer(new TwoSocketHealthChecks(sfu, coordinator), useThreadingTimer: false);
            timer.SetRun(paused: true, keepAlive: true);

            for (var second = 1; second <= 12; second++)
            {
                timer.Tick(second);
            }

            Assert.That(sfu.HealthChecksSent, Is.EqualTo(2),
                "Twelve seconds of pause should enqueue two SFU health checks at a 5 second interval.");
            Assert.That(coordinator.HealthChecksSent, Is.EqualTo(1),
                "Twelve seconds of pause should enqueue one coordinator health check at a 10 second interval.");
            Assert.That(sfu.ConnectionState, Is.EqualTo(ConnectionState.Connected),
                "The pause timer must not disconnect the SFU socket.");
            Assert.That(coordinator.ConnectionState, Is.EqualTo(ConnectionState.Connected),
                "The pause timer must not disconnect the coordinator socket.");
            timer.Dispose();
        }

        [Test]
        public void When_pause_timer_is_not_running_expect_no_health_checks()
        {
            var sfu = CreateSocket(SfuSignalHealthLimits.SendIntervalSeconds, SfuSignalHealthLimits.LossAfterSeconds);
            var coordinator = CreateSocket(10, 30);
            sfu.MarkConnected();
            coordinator.MarkConnected();
            var health = new TwoSocketHealthChecks(sfu, coordinator);
            var timer = new CallBackgroundHealthTimer(health, useThreadingTimer: false);

            timer.SetRun(paused: false, keepAlive: true);
            for (var second = 1; second <= 12; second++)
            {
                timer.Tick(second);
            }

            Assert.That(sfu.HealthChecksSent, Is.EqualTo(0),
                "The pause timer does not send while the player is running. Update remains the sender.");
            Assert.That(coordinator.HealthChecksSent, Is.EqualTo(0),
                "The coordinator is not pinged by the pause timer while the player is running.");
            Assert.That(CallBackgroundHealthTimer.PeriodMilliseconds, Is.EqualTo(1000),
                "The production timer period is one second. Each socket then applies its own send interval.");
            timer.Dispose();
        }

        [Test]
        public void When_reconnected_at_later_time_expect_stale_disconnect_cleared_and_send_timer_reset()
        {
            _socket.MarkConnected();
            _websocket.Disconnected += Raise.Event<System.Action>();
            _time.Time.Returns(100f);

            _socket.SetConnecting();
            _socket.MarkConnected();
            _socket.Update();

            Assert.That(_socket.ConnectionState, Is.EqualTo(ConnectionState.Connected),
                "A stale pending disconnect from a previous socket generation must not drop the new connection.");
            Assert.That(_socket.HealthChecksSent, Is.EqualTo(0),
                "OnConnected should reset the send timer so a ping is not sent on the very first frame.");
        }

        [Test]
        public void When_socket_disconnects_while_connecting_just_before_on_connected_expect_disconnected_on_update()
        {
            _socket.SetConnecting();
            _websocket.Disconnected += Raise.Event<System.Action>();
            _socket.MarkConnected();

            _socket.Update();

            Assert.That(_socket.ConnectionState, Is.EqualTo(ConnectionState.Disconnected),
                "A genuine disconnect on the current socket generation before OnConnected must not be wiped.");
        }

        [Test]
        public void When_entering_connecting_expect_websocket_client_generation_advanced_before_connect_async()
        {
            var client = new WebsocketClient(Substitute.For<ILogs>());
            var socket = new HealthTestSocket(
                client,
                Substitute.For<IReconnectScheduler>(),
                Substitute.For<IAuthProvider>(),
                Substitute.For<IRequestUriFactory>(),
                Substitute.For<ISerializer>(),
                _time,
                Substitute.For<ILogs>(),
                SfuSignalHealthLimits.SendIntervalSeconds,
                SfuSignalHealthLimits.LossAfterSeconds);
            var generationField = typeof(WebsocketClient)
                .GetField("_socketGeneration", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var before = (int)generationField.GetValue(client);

            socket.SetConnecting();
            var after = (int)generationField.GetValue(client);

            Assert.That(after, Is.GreaterThan(before),
                "Entering Connecting must advance WebsocketClient generation immediately so an in-flight close cannot fire Disconnected in the gap before ConnectAsync.");
        }

        /// <summary>
        /// Advances time in one second frames, like a running main loop that keeps calling Update.
        /// </summary>
        private void RunFramesUntil(float time)
        {
            while (_now < time)
            {
                RunSingleFrameAt(System.Math.Min(_now + 1f, time));
            }
        }

        private void RunSingleFrameAt(float time)
        {
            _now = time;
            _time.Time.Returns(_now);
            _socket.Update();
        }

        private HealthTestSocket CreateSocket(int sendInterval, int lossAfter)
        {
            var time = Substitute.For<ITimeService>();
            time.Time.Returns(0f);
            return new HealthTestSocket(
                Substitute.For<IWebsocketClient>(),
                Substitute.For<IReconnectScheduler>(),
                Substitute.For<IAuthProvider>(),
                Substitute.For<IRequestUriFactory>(),
                Substitute.For<ISerializer>(),
                time,
                Substitute.For<ILogs>(),
                sendInterval,
                lossAfter);
        }

        private TaskCompletionSource<bool> _close;
        private float _now;
        private ITimeService _time;
        private IWebsocketClient _websocket;
        private HealthTestSocket _socket;

        private sealed class HealthTestSocket : BasePersistentWebSocket<string, string>
        {
            public HealthTestSocket(
                IWebsocketClient websocketClient,
                IReconnectScheduler reconnectScheduler,
                IAuthProvider authProvider,
                IRequestUriFactory requestUriFactory,
                ISerializer serializer,
                ITimeService timeService,
                ILogs logs,
                int sendInterval,
                int lossAfter)
                : base(websocketClient, reconnectScheduler, authProvider, requestUriFactory, serializer, timeService, logs)
            {
                _sendInterval = sendInterval;
                _lossAfter = lossAfter;
            }

            public int HealthChecksSent { get; private set; }

            public bool ForwardHealthCheckToSocket { get; set; }

            public void SetConnecting() => ConnectionState = ConnectionState.Connecting;
            public void MarkConnected() => ConnectionState = ConnectionState.Connected;
            public void QueueHealthCheckResponse() => _queuedHealthCheckResponse = true;

            protected override string LogsPrefix { get; set; } = "Test";
            protected override int HealthCheckMaxWaitingTime => _lossAfter;
            protected override int HealthCheckSendInterval => _sendInterval;

            protected override void ProcessMessages()
            {
                if (_queuedHealthCheckResponse)
                {
                    _queuedHealthCheckResponse = false;
                    OnHealthCheckReceived("test-connection");
                }
            }

            protected override void SendHealthCheck()
            {
                HealthChecksSent++;
                if (ForwardHealthCheckToSocket)
                {
                    WebsocketClient.Send(new byte[] { 1 });
                }
            }

            protected override Task<string> ExecuteConnectAsync(string request, System.Threading.CancellationToken cancellationToken = default)
                => Task.FromResult(string.Empty);

            private readonly int _sendInterval;
            private readonly int _lossAfter;
            private bool _queuedHealthCheckResponse;
        }

        private sealed class CoordinatorLimitProbe : CoordinatorWebSocket
        {
            public CoordinatorLimitProbe(
                IWebsocketClient websocketClient,
                IReconnectScheduler reconnectScheduler,
                IAuthProvider authProvider,
                IRequestUriFactory requestUriFactory,
                ISerializer serializer,
                ITimeService timeService,
                ILogs logs)
                : base(websocketClient, reconnectScheduler, authProvider, requestUriFactory, serializer, timeService, logs)
            {
            }

            public int SendInterval => HealthCheckSendInterval;
            public int LossAfter => HealthCheckMaxWaitingTime;
        }

        private sealed class TwoSocketHealthChecks : IBackgroundHealthChecks
        {
            public TwoSocketHealthChecks(HealthTestSocket sfu, HealthTestSocket coordinator)
            {
                _sfu = sfu;
                _coordinator = coordinator;
            }

            public void ResetClocks()
            {
                _sfu.ResetBackgroundHealthClock();
                _coordinator.ResetBackgroundHealthClock();
            }

            public void Enqueue(float monotonicSeconds)
            {
                _sfu.TryEnqueueHealthCheck(monotonicSeconds);
                _coordinator.TryEnqueueHealthCheck(monotonicSeconds);
            }

            private readonly HealthTestSocket _sfu;
            private readonly HealthTestSocket _coordinator;
        }
    }
}
#endif
