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
    public class WebsocketClient : IWebsocketClient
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
        {
            _logs = logs ?? throw new ArgumentNullException(nameof(logs));
            _encoding = encoding ?? DefaultEncoding;
            _isDebugMode = isDebugMode;
            _debugTag = debugTag;
        }

        public bool TryDequeueMessage(out byte[] message) => _receiveQueue.TryDequeue(out message);

        internal void AdvanceGeneration() => Interlocked.Increment(ref _socketGeneration);

        public async Task ConnectAsync(Uri serverUri, CancellationToken cancellationToken)
        {
            if (IsConnected || IsConnecting)
            {
                throw new InvalidOperationException(
                    $"Can't connect during `{State}` state. Please Disconnect() first to cleanup previous connection.");
            }

            _uri = serverUri ?? throw new ArgumentNullException(nameof(serverUri));
            AdvanceGeneration();

            try
            {
                await DisposeResourcesAsync(WebSocketCloseStatus.NormalClosure,
                    "Clean up resources before connecting");
                ClearQueues();
                cancellationToken.ThrowIfCancellationRequested();
                _connectionCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                
#if STREAM_DEBUG_ENABLED
                _logs.Warning($"[{_debugTag}] {nameof(ConnectAsync)} to `{serverUri}`");
#endif

                _internalClient = new ClientWebSocket();
                _internalClient.Options.SetRequestHeader("User-Agent", "unity-video-sdk-ws-client");
                _internalClient.Options.SetRequestHeader("Host", serverUri.Host);
                await _internalClient.ConnectAsync(_uri, _connectionCts.Token);
            }
            catch (OperationCanceledException e)
            {
                LogExceptionIfDebugMode(e);
                await DisposeResourcesAsync(WebSocketCloseStatus.NormalClosure,
                    "Closing because operation was cancelled.");
                throw;
            }
            catch (WebSocketException e)
            {
                LogExceptionIfDebugMode(e);
                await DisposeResourcesAsync(WebSocketCloseStatus.NormalClosure,
                    "Closing because of exception: " + e.Message);
                OnConnectionFailed();
                throw;
            }
            catch (SocketException e)
            {
                LogExceptionIfDebugMode(e);
                await DisposeResourcesAsync(WebSocketCloseStatus.NormalClosure,
                    "Closing because of exception: " + e.Message);
                OnConnectionFailed();
                throw;
            }
            catch (Exception e)
            {
                LogExceptionIfDebugMode(e);
                await DisposeResourcesAsync(WebSocketCloseStatus.NormalClosure,
                    "Closing because of exception: " + e.Message);
                OnConnectionFailed();
                throw;
            }

            _backgroundSendTimer = new Timer(SendMessagesCallback, null, 0, UpdatePeriod);
            _backgroundReceiveTimer = new Timer(ReceiveMessagesCallback, null, UpdatePeriodOffset, UpdatePeriod);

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

            while (_threadExceptionsLog.TryDequeue(out var exception))
            {
                LogExceptionIfDebugMode(exception);
            }
        }

        public async Task DisconnectAsync(WebSocketCloseStatus closeStatus, string closeMessage)
        {
            LogInfoIfDebugMode($"[{_debugTag}] Disconnect");
            var generation = Volatile.Read(ref _socketGeneration);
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
            _receiveQueue.Clear();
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

        private const int UpdatesPerSecond = 20;
        private const int UpdatePeriod = 1000 / UpdatesPerSecond;
        private const int UpdatePeriodOffset = UpdatePeriod / 2;

        private static Encoding DefaultEncoding { get; } = Encoding.UTF8;

        private static readonly WebSocketState[] _clientClosedStates = new[]
            { WebSocketState.Closed, WebSocketState.CloseSent, WebSocketState.CloseReceived, WebSocketState.Aborted };

        private readonly ConcurrentQueue<byte[]> _receiveQueue = new ConcurrentQueue<byte[]>();
        private readonly ConcurrentQueue<Exception> _threadExceptionsLog = new ConcurrentQueue<Exception>();

        private readonly ConcurrentQueue<WebSocketException> _threadWebsocketExceptionsLog =
            new ConcurrentQueue<WebSocketException>();

        private readonly BlockingCollection<ArraySegment<byte>> _sendQueue =
            new BlockingCollection<ArraySegment<byte>>();

        private readonly ArraySegment<byte> _bufferSegment = new ArraySegment<byte>(new byte[4 * 1024]);

        private readonly ILogs _logs;
        private readonly Encoding _encoding;
        private readonly bool _isDebugMode;
        private readonly string _debugTag;

        private readonly SemaphoreSlim _backgroundSendSemaphore = new SemaphoreSlim(1);
        private readonly SemaphoreSlim _backgroundReceiveSemaphore = new SemaphoreSlim(1);

        private Timer _backgroundSendTimer;
        private Timer _backgroundReceiveTimer;

        private Uri _uri;
        private ClientWebSocket _internalClient;
        private CancellationTokenSource _connectionCts;
        private int _socketGeneration;

        private async void SendMessagesCallback(object state)
        {
            var generation = Volatile.Read(ref _socketGeneration);
            if (!IsConnected || _connectionCts == null || _connectionCts.IsCancellationRequested)
            {
                return;
            }

            if (!_backgroundSendSemaphore.Wait(0))
            {
                return;
            }

            try
            {
                while (_sendQueue.TryTake(out var msg))
                {
                    try
                    {
                        await _internalClient.SendAsync(msg, WebSocketMessageType.Text, true, _connectionCts.Token);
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

        // Runs on a background thread
        private async void ReceiveMessagesCallback(object state)
        {
            var generation = Volatile.Read(ref _socketGeneration);
            if (!IsConnected || _connectionCts == null || _connectionCts.IsCancellationRequested)
            {
                return;
            }

            if (!_backgroundReceiveSemaphore.Wait(0))
            {
                return;
            }

            try
            {
                var result = await TryReceiveSingleMessageAsync();
                if (result != null)
                {
                    _receiveQueue.Enqueue(result);
                }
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
            finally
            {
                _backgroundReceiveSemaphore.Release();
            }
        }

        private async Task DisposeResourcesAsync(WebSocketCloseStatus closeStatus, string closeMessage)
        {
            var receiveTimer = Interlocked.Exchange(ref _backgroundReceiveTimer, null);
            var sendTimer = Interlocked.Exchange(ref _backgroundSendTimer, null);
            var connectionCts = Interlocked.Exchange(ref _connectionCts, null);
            var internalClient = Interlocked.Exchange(ref _internalClient, null);

            try
            {
                if (receiveTimer != null)
                {
                    await receiveTimer.DisposeAsync();
                }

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
                    connectionCts.Dispose();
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

        // Called from a background thread
        private void OnReceivedCloseMessage()
            => DisconnectAsync(WebSocketCloseStatus.InternalServerError, "Server closed the connection")
                .ContinueWith(_ => LogThreadExceptionIfDebugMode(_.Exception), TaskContinuationOptions.OnlyOnFaulted);

        private async Task<byte[]> TryReceiveSingleMessageAsync()
        {
            using (var ms = new MemoryStream())
            {
                if (_internalClient.State != WebSocketState.Open)
                {
                    throw new InvalidOperationException(
                        "Tried to receive WebSocket message but connection is not Open");
                }

                WebSocketReceiveResult chunkResult;
                do
                {
                    chunkResult = await _internalClient.ReceiveAsync(_bufferSegment, _connectionCts.Token);

                    if (chunkResult.MessageType == WebSocketMessageType.Close)
                    {
                        OnReceivedCloseMessage();
                        return null;
                    }

                    ms.Write(_bufferSegment.Array, _bufferSegment.Offset, chunkResult.Count);
                } while (!chunkResult.EndOfMessage && !_connectionCts.IsCancellationRequested);

                _connectionCts.Token.ThrowIfCancellationRequested();

                //reset position before reading from stream
                ms.Seek(0, SeekOrigin.Begin);

                switch (chunkResult.MessageType)
                {
                    case WebSocketMessageType.Text:
                    case WebSocketMessageType.Binary:
                        return ms.ToArray();
                    case WebSocketMessageType.Close:
                        // Handled above
                        break;
                    default:
                        throw new ArgumentOutOfRangeException();
                }

                if (chunkResult.MessageType == WebSocketMessageType.Binary)
                {
                    var exception = new Exception("Unhandled WebSocket message type: " + WebSocketMessageType.Binary);
                    LogThreadExceptionIfDebugMode(exception);
                    throw exception;
                }

                return null;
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