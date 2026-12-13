using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using StreamVideo.Libs.Logs;

[assembly: InternalsVisibleTo("StreamVideo.Core")]
[assembly: InternalsVisibleTo("StreamVideo.Tests.Editor")]

namespace StreamVideo.Libs.Websockets
{
    /// <summary>
    /// Implementation of <see cref="IWebsocketClient"/>
    /// </summary>
    internal class WebsocketClient : IWebsocketClient
    {
        public event Action Connected;
        public event Action Disconnected;
        public event Action ConnectionFailed;

        public bool IsConnected => State == WebSocketState.Open;
        public bool IsConnecting => State == WebSocketState.Connecting;

        public WebSocketState State => _internalClient?.State ?? WebSocketState.None;

        public int ReceiveQueueCount => _receiveQueue.Count;
        public int SendQueueCount => _sendQueue.Count;

        /// <param name="isDebugMode">Additional logs will be printed</param>
        public WebsocketClient(ILogs logs, Encoding encoding = default, bool isDebugMode = false, string debugTag = "")
            : this(logs, null, DefaultMaxReceiveQueueSize, encoding, isDebugMode, debugTag)
        {
        }

        internal WebsocketClient(
            ILogs logs,
            Func<Uri, CancellationToken, Task<WebSocket>> connectSocketAsync,
            int maxReceiveQueueSize = DefaultMaxReceiveQueueSize,
            Encoding encoding = default,
            bool isDebugMode = false,
            string debugTag = "")
        {
            _logs = logs ?? throw new ArgumentNullException(nameof(logs));
            if (maxReceiveQueueSize <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(maxReceiveQueueSize));
            }

            _connectSocketAsync = connectSocketAsync;
            _maxReceiveQueueSize = maxReceiveQueueSize;
            _encoding = encoding ?? DefaultEncoding;
            _isDebugMode = isDebugMode;
            _debugTag = debugTag;
        }

        public bool TryDequeueMessage(out byte[] message)
        {
            if (!_receiveQueue.TryDequeue(out message))
            {
                return false;
            }

            if (_receiveQueue.Count < _maxReceiveQueueSize)
            {
                SignalReceiveQueueSpaceAvailable();
            }

            return true;
        }

        internal void AdvanceGeneration() => Interlocked.Increment(ref _socketGeneration);

        public async Task ConnectAsync(Uri serverUri, CancellationToken cancellationToken)
        {
            if (IsConnected || IsConnecting)
            {
                throw new InvalidOperationException(
                    $"Can't connect during `{State}` state. Please Disconnect() first to cleanup previous connection.");
            }

            _uri = serverUri ?? throw new ArgumentNullException(nameof(serverUri));
            var generation = Interlocked.Increment(ref _socketGeneration);
            WebSocket client = null;
            CancellationTokenSource connectionCts = null;
            CancellationToken connectionToken;

            try
            {
                await DisposeResourcesAsync(WebSocketCloseStatus.NormalClosure,
                    "Clean up resources before connecting");
                ThrowIfSuperseded(generation);
                ClearQueues();
                cancellationToken.ThrowIfCancellationRequested();
                connectionCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                connectionToken = connectionCts.Token;
                PublishForGeneration(ref _connectionCts, connectionCts, generation);

#if STREAM_DEBUG_ENABLED
                _logs.Warning($"[{_debugTag}] {nameof(ConnectAsync)} to `{serverUri}`");
#endif

                if (_connectSocketAsync != null)
                {
                    client = await _connectSocketAsync(_uri, connectionToken);
                    PublishForGeneration(ref _internalClient, client, generation);
                }
                else
                {
                    var clientWebSocket = new ClientWebSocket();
                    clientWebSocket.Options.SetRequestHeader("User-Agent", "unity-video-sdk-ws-client");
                    clientWebSocket.Options.SetRequestHeader("Host", serverUri.Host);
                    client = clientWebSocket;
                    PublishForGeneration(ref _internalClient, client, generation);
                    await clientWebSocket.ConnectAsync(_uri, connectionToken);
                }
            }
            catch (OperationCanceledException e)
            {
                LogExceptionIfDebugMode(e);
                await DisposeFailedConnectAsync(generation, connectionCts, client,
                    "Closing because operation was cancelled.");
                throw;
            }
            catch (WebSocketException e)
            {
                LogExceptionIfDebugMode(e);
                if (await DisposeFailedConnectAsync(generation, connectionCts, client,
                        "Closing because of exception: " + e.Message))
                {
                    OnConnectionFailed();
                }

                throw;
            }
            catch (SocketException e)
            {
                LogExceptionIfDebugMode(e);
                if (await DisposeFailedConnectAsync(generation, connectionCts, client,
                        "Closing because of exception: " + e.Message))
                {
                    OnConnectionFailed();
                }

                throw;
            }
            catch (Exception e)
            {
                LogExceptionIfDebugMode(e);
                if (await DisposeFailedConnectAsync(generation, connectionCts, client,
                        "Closing because of exception: " + e.Message))
                {
                    OnConnectionFailed();
                }

                throw;
            }

            // A disconnect or newer connect during the handshake owns the shared state now,
            // so this socket must not be published as connected.
            if (generation != Volatile.Read(ref _socketGeneration))
            {
                DisposeSupersededConnect(connectionCts, client);
                throw new OperationCanceledException("Connection was closed before the handshake completed.");
            }

            _backgroundSendTimer = new Timer(SendMessagesCallback, null, 0, UpdatePeriod);
            _backgroundReceiveTask = Task.Run(() => ReceiveMessagesLoopAsync(client, connectionToken, generation));

            Connected?.Invoke();
        }

        public void Send(string message)
        {
            var buffer = _encoding.GetBytes(message);
            var messageSegment = new ArraySegment<byte>(buffer);

            _sendQueue.Add(messageSegment);
        }

        public void Send(byte[] message)
        {
            var messageSegment = new ArraySegment<byte>(message);

            _sendQueue.Add(messageSegment);
        }

        public void Update()
        {
            var serverCloseGeneration = Volatile.Read(ref _serverCloseGeneration);
            if (serverCloseGeneration == Volatile.Read(ref _socketGeneration))
            {
                TryReportServerClose(serverCloseGeneration);
            }
            else
            {
                var disconnect = false;
                while (_threadWebsocketExceptionsLog.TryDequeue(out var webSocketException))
                {
                    LogExceptionIfDebugMode(webSocketException);

                    disconnect = true;
                }

                if (disconnect)
                {
                    DisconnectAsync(WebSocketCloseStatus.ProtocolError, "WebSocket thrown an exception")
                        .ContinueWith(_ => LogExceptionIfDebugMode(_.Exception), TaskContinuationOptions.OnlyOnFaulted);
                    return;
                }
            }

            while (_threadExceptionsLog.TryDequeue(out var exception))
            {
                LogExceptionIfDebugMode(exception);
            }
        }

        public async Task DisconnectAsync(WebSocketCloseStatus closeStatus, string closeMessage)
        {
            LogInfoIfDebugMode($"[{_debugTag}] Disconnect");
            // Late close or failure continuations from the disconnected socket must not raise Disconnected again.
            var generation = Interlocked.Increment(ref _socketGeneration);
            await DisposeResourcesAsync(closeStatus, closeMessage);

            if (Volatile.Read(ref _socketGeneration) != generation)
            {
                return;
            }

            ClearQueues();

            Disconnected?.Invoke();
        }

        public void ClearSendQueue()
        {
            while (_sendQueue.TryTake(out _))
            {
            }
        }

        private void ClearQueues()
        {
            Volatile.Write(ref _serverCloseGeneration, NoServerClose);
            _receiveQueue.Clear();
            SignalReceiveQueueSpaceAvailable();
            _threadWebsocketExceptionsLog.Clear();
            ClearSendQueue();
        }

        // A late failure from a replaced socket must not disconnect the current one.
        internal void EnqueueWebsocketException(WebSocketException exception, int generation)
        {
            if (generation != Volatile.Read(ref _socketGeneration))
            {
                LogThreadExceptionIfDebugMode(exception);
                return;
            }

            _threadWebsocketExceptionsLog.Enqueue(exception);
        }

        public void Dispose()
        {
            LogInfoIfDebugMode($"[{_debugTag}] Dispose");
            DisconnectAsync(WebSocketCloseStatus.NormalClosure, "WebSocket client is disposed")
                .ContinueWith(_ => LogExceptionIfDebugMode(_.Exception), TaskContinuationOptions.OnlyOnFaulted);
        }

        internal const int DefaultMaxReceiveQueueSize = 1024;
        private const int NoServerClose = -1;
        private const int ReceiveBufferSize = 4 * 1024;
        private const int UpdatesPerSecond = 20;
        private const int UpdatePeriod = 1000 / UpdatesPerSecond;

        private static Encoding DefaultEncoding { get; } = Encoding.UTF8;

        private static readonly WebSocketState[] _clientClosedStates = new[]
            { WebSocketState.Closed, WebSocketState.CloseSent, WebSocketState.CloseReceived, WebSocketState.Aborted };

        private readonly ConcurrentQueue<byte[]> _receiveQueue = new ConcurrentQueue<byte[]>();
        private readonly ConcurrentQueue<Exception> _threadExceptionsLog = new ConcurrentQueue<Exception>();

        private readonly ConcurrentQueue<WebSocketException> _threadWebsocketExceptionsLog =
            new ConcurrentQueue<WebSocketException>();

        private readonly BlockingCollection<ArraySegment<byte>> _sendQueue =
            new BlockingCollection<ArraySegment<byte>>();

        private readonly ILogs _logs;
        private readonly Func<Uri, CancellationToken, Task<WebSocket>> _connectSocketAsync;
        private readonly int _maxReceiveQueueSize;
        private readonly Encoding _encoding;
        private readonly bool _isDebugMode;
        private readonly string _debugTag;

        private readonly SemaphoreSlim _backgroundSendSemaphore = new SemaphoreSlim(1);
        private readonly SemaphoreSlim _receiveQueueSpaceSignal = new SemaphoreSlim(0, 1);
        private readonly object _publishLock = new object();

        private Timer _backgroundSendTimer;
        private Task _backgroundReceiveTask;

        private Uri _uri;
        private WebSocket _internalClient;
        private CancellationTokenSource _connectionCts;
        private int _socketGeneration;
        private int _serverCloseGeneration = NoServerClose;

        private void SignalReceiveQueueSpaceAvailable()
        {
            if (_receiveQueueSpaceSignal.CurrentCount == 0)
            {
                try
                {
                    _receiveQueueSpaceSignal.Release();
                }
                catch (SemaphoreFullException)
                {
                }
            }
        }

        private async void SendMessagesCallback(object state)
        {
            var generation = Volatile.Read(ref _socketGeneration);
            var client = _internalClient;
            var connectionCts = _connectionCts;
            if (!IsConnected || client == null || connectionCts == null || connectionCts.IsCancellationRequested)
            {
                return;
            }

            if (!_backgroundSendSemaphore.Wait(0))
            {
                return;
            }

            try
            {
                var cancellationToken = connectionCts.Token;
                while (_sendQueue.TryTake(out var msg))
                {
                    try
                    {
                        await client.SendAsync(msg, WebSocketMessageType.Text, true, cancellationToken);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                    catch (WebSocketException webSocketException)
                    {
                        EnqueueWebsocketException(webSocketException, generation);
                        return;
                    }
                    catch (Exception e)
                    {
                        _threadExceptionsLog.Enqueue(e);
                    }
                }
            }
            finally
            {
                _backgroundSendSemaphore.Release();
            }
        }

        // Runs on a background thread and drains all available inbound frames while connected.
        private async Task ReceiveMessagesLoopAsync(
            WebSocket client,
            CancellationToken cancellationToken,
            int generation)
        {
            var bufferSegment = new ArraySegment<byte>(new byte[ReceiveBufferSize]);
            var closeReceived = false;

            try
            {
                while (client.State == WebSocketState.Open &&
                       !cancellationToken.IsCancellationRequested &&
                       generation == Volatile.Read(ref _socketGeneration))
                {
                    while (_receiveQueue.Count >= _maxReceiveQueueSize &&
                           !cancellationToken.IsCancellationRequested &&
                           generation == Volatile.Read(ref _socketGeneration))
                    {
                        await _receiveQueueSpaceSignal
                            .WaitAsync(UpdatePeriod, cancellationToken)
                            .ConfigureAwait(false);
                    }

                    if (client.State != WebSocketState.Open ||
                        cancellationToken.IsCancellationRequested ||
                        generation != Volatile.Read(ref _socketGeneration))
                    {
                        break;
                    }

                    var (message, receivedClose) = await TryReceiveSingleMessageAsync(
                            client,
                            bufferSegment,
                            cancellationToken)
                        .ConfigureAwait(false);

                    if (receivedClose)
                    {
                        closeReceived = true;
                        break;
                    }

                    if (message == null ||
                        cancellationToken.IsCancellationRequested ||
                        generation != Volatile.Read(ref _socketGeneration))
                    {
                        break;
                    }

                    _receiveQueue.Enqueue(message);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (ObjectDisposedException) when (
                cancellationToken.IsCancellationRequested ||
                generation != Volatile.Read(ref _socketGeneration))
            {
                return;
            }
            catch (WebSocketException webSocketException)
            {
                if (!cancellationToken.IsCancellationRequested)
                {
                    EnqueueWebsocketException(webSocketException, generation);
                }

                return;
            }
            catch (Exception e)
            {
                if (!cancellationToken.IsCancellationRequested)
                {
                    EnqueueWebsocketException(new WebSocketException("WebSocket receive failed: " + e.Message, e),
                        generation);
                }

                return;
            }

            if (cancellationToken.IsCancellationRequested ||
                generation != Volatile.Read(ref _socketGeneration))
            {
                return;
            }

            if (closeReceived)
            {
                OnReceivedCloseMessage(generation);
                return;
            }

            // Nothing restarts this loop, so a socket that stopped receiving must be disconnected.
            EnqueueWebsocketException(
                new WebSocketException($"WebSocket stopped receiving in `{client.State}` state"), generation);
        }

        // Without the lock a superseded connect could pass the check and then overwrite a newer connect's value.
        private void PublishForGeneration<T>(ref T field, T value, int generation) where T : class
        {
            lock (_publishLock)
            {
                ThrowIfSuperseded(generation);
                Volatile.Write(ref field, value);
            }
        }

        private void ThrowIfSuperseded(int generation)
        {
            if (generation != Volatile.Read(ref _socketGeneration))
            {
                throw new OperationCanceledException("Connection was superseded by a newer connect or disconnect.");
            }
        }

        // Returns false when the connect was superseded, because the shared state and the failure then belong to the newer owner.
        private async Task<bool> DisposeFailedConnectAsync(
            int generation,
            CancellationTokenSource connectionCts,
            WebSocket client,
            string closeMessage)
        {
            if (generation != Volatile.Read(ref _socketGeneration))
            {
                DisposeSupersededConnect(connectionCts, client);
                return false;
            }

            await DisposeResourcesAsync(WebSocketCloseStatus.NormalClosure, closeMessage);
            return generation == Volatile.Read(ref _socketGeneration);
        }

        // The newer owner may already have replaced these fields, so the local instances are disposed regardless.
        private void DisposeSupersededConnect(CancellationTokenSource connectionCts, WebSocket client)
        {
            if (connectionCts != null)
            {
                Interlocked.CompareExchange(ref _connectionCts, null, connectionCts);
                connectionCts.Dispose();
            }

            if (client != null)
            {
                Interlocked.CompareExchange(ref _internalClient, null, client);
                client.Dispose();
            }
        }

        private async Task DisposeResourcesAsync(WebSocketCloseStatus closeStatus, string closeMessage)
        {
            var receiveTask = Interlocked.Exchange(ref _backgroundReceiveTask, null);
            var sendTimer = Interlocked.Exchange(ref _backgroundSendTimer, null);
            var connectionCts = Interlocked.Exchange(ref _connectionCts, null);
            var internalClient = Interlocked.Exchange(ref _internalClient, null);

            try
            {
                if (sendTimer != null)
                {
                    await sendTimer.DisposeAsync();
                }
            }
            catch (Exception e)
            {
                LogExceptionIfDebugMode(e);
            }

            try
            {
                if (connectionCts != null)
                {
#if STREAM_DEBUG_ENABLED
                    _logs.Warning($"[{_debugTag}] TryDisposeResourcesAsync - Cancel Connection Token");
#endif
                    connectionCts.Cancel();
                    SignalReceiveQueueSpaceAvailable();
                    if (receiveTask == null || receiveTask.IsCompleted)
                    {
                        connectionCts.Dispose();
                    }
                    else
                    {
                        _ = receiveTask.ContinueWith(
                            _ =>
                            {
                                try
                                {
                                    connectionCts.Dispose();
                                }
                                catch (Exception e)
                                {
                                    LogThreadExceptionIfDebugMode(e);
                                }
                            },
                            CancellationToken.None,
                            TaskContinuationOptions.ExecuteSynchronously,
                            TaskScheduler.Default);
                    }
                }
            }
            catch (Exception e)
            {
                LogExceptionIfDebugMode(e);
            }

            if (internalClient == null)
            {
                return;
            }

            try
            {
                if (!_clientClosedStates.Contains(internalClient.State))
                {
#if STREAM_DEBUG_ENABLED
                    _logs.Warning($"[{_debugTag}] TryDisposeResourcesAsync - Close open client");
#endif
                    await internalClient.CloseOutputAsync(closeStatus, closeMessage, CancellationToken.None);
                }
            }
            catch (Exception e)
            {
                LogExceptionIfDebugMode(e);
            }
            finally
            {
#if STREAM_DEBUG_ENABLED
                _logs.Warning($"[{_debugTag}] TryDisposeResourcesAsync - Dispose Client");
#endif
                internalClient.Dispose();
            }
        }

        private void OnConnectionFailed() => ConnectionFailed?.Invoke();

        // Called from a background thread when the server initiates a WebSocket close.
        private void OnReceivedCloseMessage(int generation)
            => CloseOnServerCloseAsync(generation)
                .ContinueWith(_ => LogThreadExceptionIfDebugMode(_.Exception), TaskContinuationOptions.OnlyOnFaulted);

        private async Task CloseOnServerCloseAsync(int generation)
        {
            LogInfoIfDebugMode($"[{_debugTag}] Server closed the connection");
            if (Volatile.Read(ref _socketGeneration) != generation)
            {
                return;
            }

            await DisposeResourcesAsync(WebSocketCloseStatus.NormalClosure, "Server closed the connection");

            if (Volatile.Read(ref _socketGeneration) != generation)
            {
                return;
            }

            Volatile.Write(ref _serverCloseGeneration, generation);
        }

        // Messages received before the server close must be dequeued before Disconnected is raised,
        // so the owner processes them while it still treats the connection as open.
        private void TryReportServerClose(int generation)
        {
            // The socket is already closed, so later send or receive failures must not clear the queue.
            _threadWebsocketExceptionsLog.Clear();

            if (!_receiveQueue.IsEmpty)
            {
                return;
            }

            if (Interlocked.CompareExchange(ref _serverCloseGeneration, NoServerClose, generation) != generation)
            {
                return;
            }

            ClearSendQueue();

            Disconnected?.Invoke();
        }

        private async Task<(byte[] Message, bool CloseReceived)> TryReceiveSingleMessageAsync(
            WebSocket client,
            ArraySegment<byte> bufferSegment,
            CancellationToken cancellationToken)
        {
            if (client.State != WebSocketState.Open)
            {
                return (null, false);
            }

            var chunkResult = await client
                .ReceiveAsync(bufferSegment, cancellationToken)
                .ConfigureAwait(false);

            if (chunkResult.MessageType == WebSocketMessageType.Close)
            {
                return (null, true);
            }

            if (chunkResult.EndOfMessage)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ValidateMessageType(chunkResult.MessageType);

                var message = new byte[chunkResult.Count];
                if (chunkResult.Count > 0)
                {
                    Buffer.BlockCopy(bufferSegment.Array, bufferSegment.Offset, message, 0, chunkResult.Count);
                }

                return (message, false);
            }

            using (var ms = new MemoryStream())
            {
                ms.Write(bufferSegment.Array, bufferSegment.Offset, chunkResult.Count);

                do
                {
                    chunkResult = await client
                        .ReceiveAsync(bufferSegment, cancellationToken)
                        .ConfigureAwait(false);

                    if (chunkResult.MessageType == WebSocketMessageType.Close)
                    {
                        return (null, true);
                    }

                    ms.Write(bufferSegment.Array, bufferSegment.Offset, chunkResult.Count);
                } while (!chunkResult.EndOfMessage && !cancellationToken.IsCancellationRequested);

                cancellationToken.ThrowIfCancellationRequested();
                ValidateMessageType(chunkResult.MessageType);

                return (ms.ToArray(), false);
            }
        }

        private static void ValidateMessageType(WebSocketMessageType messageType)
        {
            switch (messageType)
            {
                case WebSocketMessageType.Text:
                case WebSocketMessageType.Binary:
                    return;
                default:
                    throw new ArgumentOutOfRangeException(nameof(messageType), messageType, null);
            }
        }

        private void LogExceptionIfDebugMode(Exception exception)
        {
            if (_isDebugMode)
            {
                _logs.Exception(exception);
            }
        }

        private void LogThreadExceptionIfDebugMode(Exception exception)
        {
            if (_isDebugMode)
            {
                _threadExceptionsLog.Enqueue(exception);
            }
        }

        private void LogInfoIfDebugMode(string info)
        {
            if (_isDebugMode)
            {
                _logs.Info(info);
            }
        }
    }
}