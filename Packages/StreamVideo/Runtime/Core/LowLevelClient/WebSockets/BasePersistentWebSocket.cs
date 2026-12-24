using System;
using System.Collections.Generic;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using StreamVideo.Core.Auth;
using StreamVideo.Core.Exceptions;
using StreamVideo.Core.Utils;
using StreamVideo.Core.Web;
using StreamVideo.Libs.Logs;
using StreamVideo.Libs.Serialization;
using StreamVideo.Libs.Time;
using StreamVideo.Libs.Utils;
using StreamVideo.Libs.Websockets;
using UnityEngine;

namespace StreamVideo.Core.LowLevelClient.WebSockets
{
    internal abstract class BasePersistentWebSocket<TConnectRequest, TConnectResponse> : IPersistentWebSocket<TConnectRequest, TConnectResponse>, IReconnectTarget
    {
        public event ConnectionStateChangeHandler ConnectionStateChanged;
        public event Action Connected;
        public event Action Disconnected;

        public bool IsLeaving { get; private set; }
        public bool IsClosingClean { get; private set; }

        public ConnectionState ConnectionState
        {
            get => _connectionState;
            protected set
            {
                if (_connectionState == value)
                {
                    return;
                }

                var previous = _connectionState;
                if (value == ConnectionState.Connecting ||
                    (value == ConnectionState.Connected && previous != ConnectionState.Connecting) ||
                    value == ConnectionState.Disconnected ||
                    value == ConnectionState.Closing)
                {
                    (WebsocketClient as WebsocketClient)?.AdvanceGeneration();
                    Interlocked.Increment(ref _socketGeneration);
                }

                _connectionState = value;
                
                if (value == ConnectionState.Connected)
                {
                    OnConnected();
                }
                
                ConnectionStateChanged?.Invoke(previous, _connectionState);

                if (value == ConnectionState.Connected)
                {
                    Connected?.Invoke();
                }
                else if (value == ConnectionState.Disconnected)
                {
                    Disconnected?.Invoke();
                }
            }
        }

        public double? NextReconnectTime => _reconnectScheduler.NextReconnectTime;

        internal bool PauseReconnectForTests { get; set; }

        public void Update()
        {
            // Background socket exceptions are queued until this runs. Nothing else calls it.
            WebsocketClient.Update();

            TryProcessPendingDisconnectedStateChange();
            TryHandleWebsocketsConnectionFailed();
            TryToReconnect();

            // Drain incoming pongs before checking the deadline so a main-thread hitch does not
            // declare loss while a valid health check response is already queued.
            ProcessMessages();

            MonitorHealthCheck();
        }

        protected abstract void ProcessMessages();

        private void TryToReconnect()
        {
            if (PauseReconnectForTests || !ConnectionState.IsValidToConnect() || !NextReconnectTime.HasValue)
            {
                return;
            }

            if (NextReconnectTime.Value > TimeService.Time)
            {
                return;
            }

            // StreamTODO: revise this. The wrapper state should be perfectly in sync with the inner WebSocket
            // Most likely this class should fully rely on WS state and not maintain it's own state
            // This check should be handled already by the ConnectionState.IsValidToConnect() above
            if (WebsocketClient != null && (WebsocketClient.IsConnecting || WebsocketClient.IsConnected))
            {
                return;
            }

            if (GetType() == typeof(SfuWebSocket))
            {
                // RtcSession controls SFU WS reconnections
                return;
            }

#if STREAM_DEBUG_ENABLED
            Logs.Info($"{LogsPrefix} TryToReconnect");
#endif
            
            // StreamTODO: this is not handling the original Cancellation Token passed from the user
            var cts = new CancellationTokenSource();
            ConnectInternalAsync(_lastConnectRequest, cts.Token)
                .ContinueWith(t => Logs.Exception(t.Exception), TaskContinuationOptions.OnlyOnFaulted);
        }

        public Task<TConnectResponse> ConnectAsync(TConnectRequest request, CancellationToken cancellationToken = default)
        {
            // Keep auto-reconnect disabled until this caller-initiated connect reaches Connected,
            // so a handshake failure does not schedule a background reconnect behind the caller's back.
            StopReconnectScheduler();
            return ConnectInternalAsync(request, cancellationToken);
        }

        private async Task<TConnectResponse> ConnectInternalAsync(TConnectRequest request, CancellationToken cancellationToken)
        {
            _lastConnectRequest = request;
            //StreamTodo: TryCancelWaitingForUserConnection()
            ClearPendingConnectionFailedFlag();
            ConnectionState = ConnectionState.Connecting;
            var connectGeneration = Volatile.Read(ref _socketGeneration);
            try
            {
                IsLeaving = false;
                IsClosingClean = false;
                return await ExecuteConnectAsync(request, cancellationToken);
            }
            catch (Exception)
            {
                if (ConnectionState == ConnectionState.Connecting &&
                    Volatile.Read(ref _socketGeneration) == connectGeneration)
                {
                    ClearPendingConnectionFailedFlag();

                    if (WebsocketClient != null && (WebsocketClient.IsConnected || WebsocketClient.IsConnecting))
                    {
                        await WebsocketClient.DisconnectAsync(
                            WebSocketCloseStatus.NormalClosure,
                            "Connect failed before handshake completed");
                    }

                    if (ConnectionState == ConnectionState.Connecting &&
                        Volatile.Read(ref _socketGeneration) == connectGeneration)
                    {
                        ConnectionState = ConnectionState.Disconnected;
                    }
                }

                throw;
            }
        }

        public async Task DisconnectAsync(WebSocketCloseStatus closeStatus, string closeMessage)
        {
            if (ConnectionState == ConnectionState.Disconnected || ConnectionState == ConnectionState.Closing ||
                ConnectionState == ConnectionState.Disconnecting)
            {
                return;
            }

            ConnectionState = ConnectionState.Disconnecting;
            IsLeaving = true;

            if (closeStatus == WebSocketCloseStatus.NormalClosure)
            {
                IsClosingClean = true;
            }

            _reconnectScheduler.Stop();

            await OnDisconnectingAsync(closeMessage);

            if (WebsocketClient != null)
            {
                await WebsocketClient.DisconnectAsync(closeStatus, closeMessage);
            }

            if (ConnectionState == ConnectionState.Disconnecting)
            {
                ConnectionState = ConnectionState.Disconnected;
            }
        }

        //StreamTodo: either move to coordinator or make generic and pass TMessageType and abstract deserializer
        public void RegisterEventType<TDto, TEvent>(string key,
            Action<TEvent, TDto> handler, Action<TDto> internalHandler = null)
            where TEvent : ILoadableFrom<TDto, TEvent>, new()
        {
            if (_eventKeyToHandler.ContainsKey(key))
            {
                Logs.Warning($"Event handler with key `{key}` is already registered. Ignored");
                return;
            }

            _eventKeyToHandler.Add(key, serializedContent =>
            {
                try
                {
                    var eventObj = DeserializeEvent<TDto, TEvent>(serializedContent, out var dto);
                    handler?.Invoke(eventObj, dto);
                    internalHandler?.Invoke(dto);
                }
                catch (Exception e)
                {
                    Logs.Exception(e);
                }
            });
        }

        public void RegisterEventType<TDto>(string key,
            Action<TDto> internalHandler = null)
        {
            if (_eventKeyToHandler.ContainsKey(key))
            {
                Logs.Warning($"Event handler with key `{key}` is already registered. Ignored");
                return;
            }

            _eventKeyToHandler.Add(key, serializedContent =>
            {
                try
                {
                    var dto = Serializer.Deserialize<TDto>(serializedContent);
                    internalHandler?.Invoke(dto);
                }
                catch (Exception e)
                {
                    Logs.Exception(e);
                }
            });
        }

        public void Dispose()
        {
            //StreamTodo: Cancel waiting for connected task
            _reconnectScheduler.Stop();
            _reconnectScheduler.ReconnectionScheduled -= OnReconnectionScheduled;
            (_reconnectScheduler as IDisposable)?.Dispose();

            ConnectionState = ConnectionState.Closing;
            OnDisposing();

            WebsocketClient.ConnectionFailed -= OnConnectionFailed;
            WebsocketClient.Disconnected -= OnDisconnected;

            //StreamTodo: we're disposing the WS but we're not the owner, would be better to receive a factory method so we own the obj
            WebsocketClient.Dispose();
        }

        protected IWebsocketClient WebsocketClient { get; private set; }
        protected abstract string LogsPrefix { get; set; }
        protected ILogs Logs { get; }
        protected ITimeService TimeService { get; }
        protected ISerializer Serializer { get; }
        protected IRequestUriFactory UriFactory { get; }
        protected IAuthProvider AuthProvider { get; }
        protected IReadOnlyDictionary<string, Action<string>> EventHandlers => _eventKeyToHandler;

        protected abstract int HealthCheckMaxWaitingTime { get; }
        protected abstract int HealthCheckSendInterval { get; }

        protected BasePersistentWebSocket(IWebsocketClient websocketClient, IReconnectScheduler reconnectScheduler,
            IAuthProvider authProvider,
            IRequestUriFactory requestUriFactory, ISerializer serializer, ITimeService timeService, ILogs logs)
        {
            AuthProvider = authProvider;
            //StreamTodo: assert
            UriFactory = requestUriFactory;
            _reconnectScheduler = reconnectScheduler;
            Serializer = serializer;
            TimeService = timeService;
            Logs = logs;
            WebsocketClient = websocketClient ?? throw new ArgumentNullException(nameof(websocketClient));

            _reconnectScheduler.SetTarget(this);

            WebsocketClient.ConnectionFailed += OnConnectionFailed;
            WebsocketClient.Disconnected += OnDisconnected;

            _reconnectScheduler.ReconnectionScheduled += OnReconnectionScheduled;
        }

        protected abstract void SendHealthCheck();

        /// <summary>
        /// Enqueues one health check when <paramref name="monotonicSeconds"/> is past this socket's
        /// send interval. Safe to call off the main thread. Does not read <see cref="ITimeService"/>,
        /// does not move the receive deadline, and does not declare signal loss.
        /// The clock must not be mixed with <see cref="ITimeService.Time"/>.
        /// </summary>
        internal bool TryEnqueueHealthCheck(float monotonicSeconds)
        {
            lock (_healthLock)
            {
                if (_connectionState != ConnectionState.Connected)
                {
                    return false;
                }

                if (monotonicSeconds - _backgroundHealthSendAt <= HealthCheckSendInterval)
                {
                    return false;
                }

                SendHealthCheck();
                _backgroundHealthSendAt = monotonicSeconds;
                return true;
            }
        }

        internal void ResetBackgroundHealthClock()
        {
            lock (_healthLock)
            {
                _backgroundHealthSendAt = 0f;
            }
        }

        protected abstract Task<TConnectResponse> ExecuteConnectAsync(TConnectRequest request, CancellationToken cancellationToken = default);

        protected void OnHealthCheckReceived(string connectionId)
        {
            var now = TimeService.Time;
#if STREAM_DEBUG_ENABLED && STREAM_LOG_HEALTH_EVENTS
            float previous;
#endif
            lock (_healthLock)
            {
#if STREAM_DEBUG_ENABLED && STREAM_LOG_HEALTH_EVENTS
                previous = _lastHealthCheckReceivedTime;
#endif
                _lastHealthCheckReceivedTime = now;
            }

#if STREAM_DEBUG_ENABLED && STREAM_LOG_HEALTH_EVENTS
            var timeSinceLast = Mathf.Round(now - previous);
            Logs.Info($"{LogsPrefix} Health check RECEIVED. Time since last: {timeSinceLast} seconds. Connection: {connectionId}. Current: " + now);
#endif
        }

        protected virtual Task OnDisconnectingAsync(string closeMessage)
        {
            return Task.CompletedTask;
        }

        protected virtual void OnDisposing()
        {
        }

        protected virtual void StopReconnectScheduler() => _reconnectScheduler.Stop();

        private readonly object _websocketConnectionFailedFlagLock = new object();
        private readonly IReconnectScheduler _reconnectScheduler;

        private readonly Dictionary<string, Action<string>> _eventKeyToHandler =
            new Dictionary<string, Action<string>>();

        private readonly StringBuilder _logSb = new StringBuilder();

        private ConnectionState _connectionState;
        private bool _websocketConnectionFailed;
        private readonly object _healthLock = new object();
        private float _lastHealthCheckReceivedTime;
        private float _lastHealthCheckSendTime;
        private float _lastHealthMonitorTime;
        private float _backgroundHealthSendAt;
        private bool _signalLossDeclared;

        private TConnectRequest _lastConnectRequest;
        private int _socketGeneration;
        private int _pendingDisconnectGeneration = -1;

        private void ClearPendingConnectionFailedFlag()
        {
            lock (_websocketConnectionFailedFlagLock)
            {
                _websocketConnectionFailed = false;
            }
        }

        private void TryHandleWebsocketsConnectionFailed()
        {
            lock (_websocketConnectionFailedFlagLock)
            {
                if (!_websocketConnectionFailed)
                {
                    return;
                }

                _websocketConnectionFailed = false;
            }

#if STREAM_DEBUG_ENABLED
            Logs.Warning($"{LogsPrefix} Websocket connection failed");
#endif

            ConnectionState = ConnectionState.Disconnected;
        }

        private void MonitorHealthCheck()
        {
            var now = TimeService.Time;
            string stallWarning = null;
            var declareLoss = false;
            var timeSinceLastHealthCheck = 0f;

            lock (_healthLock)
            {
                var timeSinceLastMonitor = now - _lastHealthMonitorTime;
                _lastHealthMonitorTime = now;

                if (_connectionState != ConnectionState.Connected)
                {
                    return;
                }

                // No health checks are sent while the main thread is stalled or the app is in the background,
                // so the missing responses are not evidence of signal loss. Probe now and restart the window.
                if (timeSinceLastMonitor > HealthCheckSendInterval)
                {
                    stallWarning =
                        $"{LogsPrefix} Health monitor did not run for {timeSinceLastMonitor} seconds. Restarting the health check window.";
                    SendHealthCheck();
                    _lastHealthCheckSendTime = now;
                    _lastHealthCheckReceivedTime = now;
                }
                else
                {
                    var timeSinceLastHealthCheckSent = now - _lastHealthCheckSendTime;
                    if (timeSinceLastHealthCheckSent > HealthCheckSendInterval)
                    {
                        SendHealthCheck();
                        _lastHealthCheckSendTime = now;

#if STREAM_DEBUG_ENABLED
                        //Logs.Info($"{LogsPrefix} Health check SENT. Time since last: {Mathf.Round(timeSinceLastHealthCheckSent)} seconds. Current: {now}");
#endif
                    }

                    timeSinceLastHealthCheck = now - _lastHealthCheckReceivedTime;
                    declareLoss = timeSinceLastHealthCheck > HealthCheckMaxWaitingTime;
                }
            }

            if (stallWarning != null)
            {
                Logs.WarningIfDebug(stallWarning);
            }

            if (declareLoss)
            {
                DeclareSignalLoss(timeSinceLastHealthCheck);
            }
        }

        /// <summary>
        /// Marks the socket lost on this thread. Closing a blackholed socket can block until the OS
        /// times out, so recovery must not wait for <see cref="IWebsocketClient.DisconnectAsync"/>.
        /// </summary>
        private void DeclareSignalLoss(float timeSinceLastHealthCheck)
        {
            if (_signalLossDeclared)
            {
                return;
            }

            _signalLossDeclared = true;
            var reason =
                $"{LogsPrefix} Health check was not received since: {timeSinceLastHealthCheck}, reset connection. Last: {_lastHealthCheckReceivedTime}, Current: {TimeService.Time}";
            Logs.Warning(reason);

            DropConnection(reason);
        }

        /// <summary>
        /// Marks the socket lost without waiting for the close, so the reconnect scheduler opens a new one.
        /// </summary>
        protected internal void DropConnection(string reason)
        {
            try
            {
                WebsocketClient
                    .DisconnectAsync(WebSocketCloseStatus.InternalServerError, reason)
                    ?.ContinueWith(_ => Logs.Exception(_.Exception), TaskContinuationOptions.OnlyOnFaulted);
            }
            finally
            {
                // IsLeaving stays false. A user leave is the only path that sets it.
                ConnectionState = ConnectionState.Disconnected;
            }
        }

        /// <summary>
        /// This event can be called by a background thread and we must propagate it on the main thread
        /// Otherwise any call to Unity API would result in Exception. Unity API can only be called from the main thread
        /// </summary>
        private void OnConnectionFailed()
        {
            lock (_websocketConnectionFailedFlagLock)
            {
                _websocketConnectionFailed = true;
            }
        }

        // Can be called from the background thread
        private void OnDisconnected()
        {
#if STREAM_DEBUG_ENABLED
            Logs.Warning($"[{LogsPrefix}] Websocket Disconnected. Messages left: {WebsocketClient.ReceiveQueueCount}");
#endif
            var state = _connectionState;
            if (state != ConnectionState.Connecting &&
                state != ConnectionState.Connected &&
                state != ConnectionState.Disconnecting)
            {
                return;
            }

            Volatile.Write(ref _pendingDisconnectGeneration, Volatile.Read(ref _socketGeneration));
        }

        private void TryProcessPendingDisconnectedStateChange()
        {
            var pendingGeneration = Interlocked.Exchange(ref _pendingDisconnectGeneration, -1);
            if (pendingGeneration == Volatile.Read(ref _socketGeneration))
            {
                ConnectionState = ConnectionState.Disconnected;
            }
        }

        private void OnConnected()
        {
            var now = TimeService.Time;
            lock (_healthLock)
            {
                _signalLossDeclared = false;
                _lastHealthCheckReceivedTime = now;
                _lastHealthCheckSendTime = now;
                _lastHealthMonitorTime = now;
                _backgroundHealthSendAt = 0f;
            }

            Logs.WarningIfDebug($"[{LogsPrefix}] OnConnected - Reset _lastHealthCheckReceivedTime to " + now);
        }

        private TEvent DeserializeEvent<TDto, TEvent>(string content, out TDto dto)
            where TEvent : ILoadableFrom<TDto, TEvent>, new()
        {
            try
            {
                dto = Serializer.Deserialize<TDto>(content);
            }
            catch (Exception e)
            {
                throw new StreamDeserializationException(content, typeof(TDto), e);
            }

            var response = new TEvent();
            response.LoadFromDto(dto);

            return response;
        }

        private void OnReconnectionScheduled()
        {
            if (!NextReconnectTime.HasValue)
            {
                throw new ArgumentNullException(nameof(NextReconnectTime));
            }

            ConnectionState = ConnectionState.WaitToReconnect;
            var timeLeft = NextReconnectTime.Value - TimeService.Time;

            _logSb.Append("[");
            _logSb.Append(LogsPrefix);
            _logSb.Append("] ");
            _logSb.Append("Reconnect scheduled to time: <b>");
            _logSb.Append(Math.Round(NextReconnectTime.Value));
            _logSb.Append(" seconds</b>, current time: <b>");
            _logSb.Append(Math.Round(TimeService.Time));
            _logSb.Append(" seconds</b>, time left: <b>");
            _logSb.Append(Math.Round(timeLeft));
            _logSb.Append(" seconds</b>");

            Logs.Info(_logSb.ToString());
            _logSb.Clear();
        }
    }
}