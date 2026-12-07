#if STREAM_TESTS_ENABLED
using System.Net.WebSockets;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using StreamVideo.Core;
using StreamVideo.Core.Auth;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Core.LowLevelClient.WebSockets;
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
            _time.Time.Returns(SfuSignalHealthLimits.SendIntervalSeconds + 0.1f);

            _socket.Update();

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
            _time.Time.Returns((float)SfuSignalHealthLimits.LossAfterSeconds);

            _socket.Update();

            Assert.That(_socket.ConnectionState, Is.EqualTo(ConnectionState.Connected),
                "Loss is declared only after the timeout, not at the exact boundary.");

            _time.Time.Returns(SfuSignalHealthLimits.LossAfterSeconds + 0.01f);
            _socket.Update();

            Assert.That(_socket.ConnectionState, Is.EqualTo(ConnectionState.Disconnected),
                "A silent SFU socket should be declared lost within 15 seconds.");
            Assert.That(_close.Task.IsCompleted, Is.False,
                "Recovery must not wait for the close handshake to finish.");
            Assert.That(leavingWhenLost, Is.False,
                "Signal loss is not a user leave, so reconnect must still run.");
            Assert.That(_socket.IsClosingClean, Is.False,
                "Signal loss is not a clean close.");
            _websocket.Received(1).DisconnectAsync(WebSocketCloseStatus.InternalServerError, Arg.Any<string>());

            _time.Time.Returns(SfuSignalHealthLimits.LossAfterSeconds + 5f);
            _socket.Update();

            _websocket.Received(1).DisconnectAsync(WebSocketCloseStatus.InternalServerError, Arg.Any<string>());
        }

        [Test]
        public void When_pong_is_queued_during_frame_gap_expect_processed_before_health_timeout_check()
        {
            _socket.MarkConnected();
            _time.Time.Returns(SfuSignalHealthLimits.LossAfterSeconds + 1f);
            _socket.QueueHealthCheckResponse();

            _socket.Update();

            Assert.That(_socket.ConnectionState, Is.EqualTo(ConnectionState.Connected),
                "A queued health response must be processed before checking for signal loss.");
            _websocket.DidNotReceive().DisconnectAsync(Arg.Any<WebSocketCloseStatus>(), Arg.Any<string>());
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

        private TaskCompletionSource<bool> _close;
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

            protected override void SendHealthCheck() => HealthChecksSent++;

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
    }
}
#endif
