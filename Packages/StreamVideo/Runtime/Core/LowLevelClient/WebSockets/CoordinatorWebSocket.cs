using System;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using StreamVideo.Core.Auth;
using StreamVideo.Core.Exceptions;
using StreamVideo.Core.InternalDTO.Events;
using StreamVideo.Core.InternalDTO.Models;
using StreamVideo.Core.InternalDTO.Requests;
using StreamVideo.Core.InternalDTO.Responses;
using StreamVideo.Core.Models;
using StreamVideo.Core.Utils;
using StreamVideo.Core.Web;
using StreamVideo.Libs.Logs;
using StreamVideo.Libs.Serialization;
using StreamVideo.Libs.Time;
using StreamVideo.Libs.Websockets;

namespace StreamVideo.Core.LowLevelClient.WebSockets
{
    /// <summary>
    /// Coordinator WS.
    ///
    /// Connected state is set after we receive the `connection.ok` event from the WS.
    /// So OnConnectAsync is not only establishing a WS connection but also waiting for the event
    /// </summary>
    internal class CoordinatorWebSocket : BasePersistentWebSocket<CoordinatorWebSocket.ConnectRequest, CoordinatorWebSocket.ConnectResponse>
    {
        public struct ConnectRequest
        {
            
        }

        public struct ConnectResponse
        {
            
        }
        
        public const float DefaultConnectTimeoutSeconds = 10f;

        public string ConnectionId { get; private set; }
        public OwnUserResponseInternalDTO LocalUserDto { get; private set; }

        /// <summary>
        /// Budget for opening the socket and receiving `connection.ok`. Measured with <see cref="ITimeService"/>
        /// and checked on <see cref="BasePersistentWebSocket{TConnectRequest,TConnectResponse}.Update"/>.
        /// </summary>
        public float ConnectTimeoutSeconds { get; set; } = DefaultConnectTimeoutSeconds;

        public CoordinatorWebSocket(IWebsocketClient websocketClient, IReconnectScheduler reconnectScheduler,
            IAuthProvider authProvider,
            IRequestUriFactory requestUriFactory, ISerializer serializer, ITimeService timeService, ILogs logs,
            IAuthTokenRefresher tokenRefresher = null)
            : base(websocketClient, reconnectScheduler, authProvider, requestUriFactory, serializer, timeService, logs)
        {
            _tokenRefresher = tokenRefresher;

            RegisterEventType<HealthCheckEventInternalDTO>(CoordinatorEventType.HealthCheck,
                HandleHealthCheckEvent);

            RegisterEventType<ConnectedEventInternalDTO>(CoordinatorEventType.ConnectionOk,
                HandleConnectedEvent);

            Disconnected += OnCoordinatorDisconnected;
            
            logs.WarningIfDebug("Coordinator instance created");
        }

        protected override string LogsPrefix { get; set; } = "Coordinator";
        protected override int HealthCheckMaxWaitingTime => 30;
        protected override int HealthCheckSendInterval => 10;

        protected override void ProcessMessages()
        {
            while (WebsocketClient.TryDequeueMessage(out var msg))
            {
                var decodedMessage = Encoding.UTF8.GetString(msg);

#if STREAM_DEBUG_ENABLED
                // Ignoring some messages for causing too much noise in logs
                var ignoredMessages = new[] { "health.check", "audioLevelChanged", "connectionQualityChanged", "call.session_participant_count_updated" };
                if(!ignoredMessages.Any(decodedMessage.Contains))
                {
                    Logs.Info($"{LogsPrefix} WS message: " + decodedMessage);
                }
#endif

                HandleNewWebsocketMessage(decodedMessage);
            }

            // After draining, so a queued connection.ok wins over a deadline that passed in the same frame.
            TryTimeOutPendingConnect();
        }

        protected override async Task<ConnectResponse> ExecuteConnectAsync(ConnectRequest request, CancellationToken cancellationToken = default)
        {
            //StreamTodo: 3. multiple attempts (should be covered by reconnect scheduler)

            _connectUserTaskSource?.TrySetCanceled();
            var connectUserTaskSource = new TaskCompletionSource<bool>();
            _connectUserTaskSource = connectUserTaskSource;

            var timeoutCts = new CancellationTokenSource();
            _connectTimeoutCts = timeoutCts;
            _connectDeadline = TimeService.Time + ConnectTimeoutSeconds;
            _refreshedTokenInAttempt = false;

            try
            {
                using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token))
                using (connectCts.Token.Register(() => connectUserTaskSource.TrySetCanceled()))
                {
                    _refreshedTokenInAttempt = await RefreshRejectedTokenAsync(connectUserTaskSource.Task, connectCts.Token);

                    var uri = UriFactory.CreateCoordinatorConnectionUri();

                    await WebsocketClient.ConnectAsync(uri, connectCts.Token);

#if STREAM_DEBUG_ENABLED
                    Logs.Info("Coordinator connected! Let's send the connect message");
#endif

                    _sentToken = AuthProvider.UserToken;
                    var authMessage = new WSAuthMessageInternalDTO()
                    {
                        Token = _sentToken,
                        UserDetails = new ConnectUserDetailsRequestInternalDTO
                        {
                            //StreamTodo: handle Image & Name
                            Id = AuthProvider.UserId,
                            //Image = null,
                            //Name = null
                        }
                    };

                    var serializedAuthMsg = Serializer.Serialize(authMessage);

#if STREAM_DEBUG_ENABLED
                    Logs.Info($"Coordinator auth message: {serializedAuthMsg}");
#endif

                    WebsocketClient.Send(serializedAuthMsg);

                    await connectUserTaskSource.Task;
                }

                return default;
            }
            catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested &&
                                                      !cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException(
                    $"Coordinator connect timed out after {ConnectTimeoutSeconds:0.##}s.");
            }
            finally
            {
                if (_connectUserTaskSource == connectUserTaskSource)
                {
                    _connectUserTaskSource = null;
                }

                if (_connectTimeoutCts == timeoutCts)
                {
                    _connectTimeoutCts = null;
                }

                timeoutCts.Dispose();
            }
        }

        protected override async Task OnDisconnectingAsync(string closeMessage)
        {
            _connectTimeoutCts = null;
            _connectUserTaskSource?.TrySetCanceled();
            _connectUserTaskSource = null;
            
            await base.OnDisconnectingAsync(closeMessage);
        }

        protected override void OnDisposing()
        {
            Logs.WarningIfDebug("Disposing coordinator instance");
            Disconnected -= OnCoordinatorDisconnected;
            _connectTimeoutCts = null;
            _connectUserTaskSource?.TrySetCanceled();
            _connectUserTaskSource = null;
            
            base.OnDisposing();
        }

        protected override void SendHealthCheck()
        {
            try
            {
                WebsocketClient.Send(Serializer.Serialize(new HealthCheckEventInternalDTO()
                {
                    ConnectionId = ConnectionId
                }));
            }
            catch (Exception e)
            {
                Logs.ErrorIfDebug($"[{GetType().Name}] Failed to send health check. Error: " + e.Message);
            }
        }

        protected override void StopReconnectScheduler()
        {
            _rejectedToken = null;
            base.StopReconnectScheduler();
        }

        private readonly StringBuilder _errorSb = new StringBuilder();
        private readonly IAuthTokenRefresher _tokenRefresher;
        private TaskCompletionSource<bool> _connectUserTaskSource;
        private CancellationTokenSource _connectTimeoutCts;
        private float _connectDeadline;
        private string _sentToken;
        private string _rejectedToken;
        private bool _refreshedTokenInAttempt;

        private bool CanRefreshToken => _tokenRefresher != null && _tokenRefresher.CanRefreshToken;

        /// <summary>
        /// Replaces the token the server rejected as expired before the next connect sends it again.
        /// A provider failure fails this attempt, and the reconnect scheduler retries it with backoff.
        /// </summary>
        private async Task<bool> RefreshRejectedTokenAsync(Task connectUserTask, CancellationToken cancellationToken)
        {
            var rejectedToken = _rejectedToken;
            if (rejectedToken == null || !CanRefreshToken)
            {
                return false;
            }

            var refreshTask = _tokenRefresher.RefreshTokenAsync(rejectedToken, cancellationToken);

            // A disconnect cancels the pending connect without cancelling the token
            if (await Task.WhenAny(refreshTask, connectUserTask) != refreshTask)
            {
                await connectUserTask;
                throw new OperationCanceledException("Coordinator connect was superseded during token refresh.");
            }

            await refreshTask;

            if (_rejectedToken == rejectedToken)
            {
                _rejectedToken = null;
            }

            if (AuthProvider.UserToken == rejectedToken)
            {
                StopReconnectScheduler();
                throw new InvalidOperationException(
                    $"{LogsPrefix} Token provider returned the already-rejected token.");
            }

            return true;
        }

        private void TryTimeOutPendingConnect()
        {
            var timeoutCts = _connectTimeoutCts;
            if (timeoutCts == null || ConnectTimeoutSeconds <= 0 || TimeService.Time < _connectDeadline)
            {
                return;
            }

            _connectTimeoutCts = null;
            Logs.Warning($"{LogsPrefix} Connect timed out after {ConnectTimeoutSeconds:0.##}s.");
            timeoutCts.Cancel();
        }

        private void HandleHealthCheckEvent(HealthCheckEventInternalDTO healthCheckEvent) => OnHealthCheckReceived(healthCheckEvent.ConnectionId);

        private void OnCoordinatorDisconnected()
        {
            _connectTimeoutCts = null;
            _connectUserTaskSource?.TrySetCanceled();
            _connectUserTaskSource = null;
        }

        private void HandleConnectedEvent(ConnectedEventInternalDTO connectedEvent)
        {
            ConnectionId = connectedEvent.ConnectionId;
            // Assign before ConnectionState. Setting Connected raises ConnectionStateChanged synchronously.
            LocalUserDto = connectedEvent.Me;
            _rejectedToken = null;

            ConnectionState = ConnectionState.Connected;

            var connectUserTaskSource = _connectUserTaskSource;
            _connectUserTaskSource = null;
            _connectTimeoutCts = null;
            connectUserTaskSource?.TrySetResult(true);

#if STREAM_DEBUG_ENABLED
            Logs.Info($"[{TimeService.Time}] Connected to the coordinator. Connection id: " + ConnectionId);
#endif
        }

        private void HandleNewWebsocketMessage(string msg)
        {
            const string errorKey = "error";
            const string typeKey = "type";

            if (Serializer.TryPeekValue<APIErrorInternalDTO>(msg, errorKey, out var apiErrorDto))
            {
                _errorSb.Length = 0;
                new APIError().TryCreateOrLoadFromDto(apiErrorDto)?.AppendFullLog(_errorSb);

                Logs.Error($"{nameof(APIError)} returned: {_errorSb}");

                var isRefreshableTokenError = apiErrorDto != null &&
                                              apiErrorDto.Code == StreamApiException.TokenExpiredStreamCode &&
                                              CanRefreshToken;

                // Before connection.ok, an error means the server rejected the connect (e.g. an invalid token).
                var connectUserTaskSource = _connectUserTaskSource;
                if (connectUserTaskSource != null && apiErrorDto != null)
                {
                    _connectUserTaskSource = null;
                    _connectTimeoutCts = null;
                    if (isRefreshableTokenError && !_refreshedTokenInAttempt)
                    {
                        // Keep the reconnect scheduler running. The next attempt refreshes the token first.
                        _rejectedToken = _sentToken;
                    }
                    else if (ShouldStopReconnecting(apiErrorDto))
                    {
                        StopReconnectScheduler();
                    }

                    connectUserTaskSource.TrySetException(new StreamApiException(apiErrorDto));
                }
                else if (isRefreshableTokenError && ConnectionState == ConnectionState.Connected)
                {
                    _rejectedToken = _sentToken;
                    DropConnection($"{LogsPrefix} Token expired. Reconnect with a refreshed token.");
                }

                return;
            }

            if (!Serializer.TryPeekValue<string>(msg, typeKey, out var type))
            {
                Logs.Error($"Failed to find `{typeKey}` in msg: " + msg);
                return;
            }

            if (!EventHandlers.TryGetValue(type, out var handler))
            {
#if STREAM_DEBUG_ENABLED
                Logs.Warning($"No message handler registered for `{type}`. Message not handled: " + msg);
#endif
                return;
            }

            handler(msg);
        }

        private static bool ShouldStopReconnecting(APIErrorInternalDTO apiError)
        {
            if (apiError.Unrecoverable)
            {
                return true;
            }

            if (apiError.Code == StreamApiException.RateLimitErrorStreamCode ||
                apiError.StatusCode == StreamApiException.RateLimitErrorHttpStatusCode)
            {
                return false;
            }

            return apiError.StatusCode > 0 && apiError.StatusCode < 500 && apiError.StatusCode != 408;
        }
    }
}