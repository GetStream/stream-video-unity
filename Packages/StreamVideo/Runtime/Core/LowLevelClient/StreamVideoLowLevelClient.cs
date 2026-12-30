using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using StreamVideo.Core.Auth;
using StreamVideo.Core.Configs;
using StreamVideo.Core.Exceptions;
using StreamVideo.Core.InternalDTO.Events;
using StreamVideo.Core.InternalDTO.Requests;
using StreamVideo.Core.InternalDTO.Responses;
using StreamVideo.Core.LowLevelClient.API.Internal;
using StreamVideo.Core.LowLevelClient.WebSockets;
using StreamVideo.Core.State;
using StreamVideo.Core.State.Caches;
using StreamVideo.Core.StatefulModels;
using StreamVideo.Core.Web;
using StreamVideo.Libs;
using StreamVideo.Libs.AppInfo;
using StreamVideo.Libs.Auth;
using StreamVideo.Libs.Http;
using StreamVideo.Libs.Logs;
using StreamVideo.Libs.NetworkMonitors;
using StreamVideo.Libs.Serialization;
using StreamVideo.Libs.Time;
using StreamVideo.Libs.Utils;
using StreamVideo.Libs.Websockets;

namespace StreamVideo.Core.LowLevelClient
{
    /// <summary>
    /// Stream Chat Client - maintains WebSockets connection, executes API calls and exposes Stream events to which you can subscribe.
    /// There should be only one instance of this client in your application.
    /// </summary>
    internal sealed class StreamVideoLowLevelClient : IStreamVideoLowLevelClient, IAuthTokenRefresher
    {
        public const string MenuPrefix = "Stream/";

        public event ConnectionHandler Connected;

        //StreamTodo: investigate if this is needed. Check BasePersistentWebSocket and TaskScheduler
        //public event Action Reconnecting;
        public event Action Disconnected;
        
        public event Action SfuDisconnected;
        public event ConnectionStateChangeHandler ConnectionStateChanged;

        //StreamTodo: review exposed state, we should probably take into account that coordinator is only 1 of the things we connect to
        public ConnectionState ConnectionState => _coordinatorWS.ConnectionState;

        /// <summary>
        /// SDK Version number
        /// </summary>
        public static readonly Version SDKVersion = SdkVersionWrapper.SDKVersion;

        /// <summary>
        /// Local user DTO - only available when the coordinator is connected
        /// </summary>
        public OwnUserResponseInternalDTO LocalUserDto { get; private set; }

        /// <summary>
        /// Use this method to create the main client instance or use StreamChatClient constructor to create a client instance with custom dependencies
        /// </summary>
        /// <param name="authCredentials">Authorization data with ApiKey, UserToken and UserId</param>
        public static IStreamVideoLowLevelClient CreateDefaultClient(StreamClientConfig config = default)
        {
            var factory = new StreamDependenciesFactory();

            var snapshot = config?.Clone() ?? StreamClientConfig.Default;
            var isDebugMode = snapshot.LogLevel.IsDebugEnabled();
            var logs = factory.CreateLogger(snapshot.LogLevel.ToLogLevel());
            var applicationInfo = factory.CreateApplicationInfo();
            var coordinatorWebSocket
                = factory.CreateWebsocketClient(logs, isDebugMode: isDebugMode, debugTag: "Coordinator");

            var httpClient = factory.CreateHttpClient();
            var serializer = factory.CreateSerializer();
            var timeService = factory.CreateTimeService();
            var networkMonitor = factory.CreateNetworkMonitor();

            return new StreamVideoLowLevelClient(coordinatorWebSocket, SfuWebSocketFactory, httpClient,
                serializer, timeService, networkMonitor, applicationInfo, logs, snapshot);

            IWebsocketClient SfuWebSocketFactory()
                => factory.CreateWebsocketClient(logs, isDebugMode: isDebugMode, debugTag: "SFU");
        }

        //StreamTodo: add video SDK docs link
        /// <summary>
        /// Create Development Authorization Token. Dev tokens work only if you enable "Disable Auth Checks" in your project's Dashboard.
        /// Dev tokens bypasses authorization and should only be used during development and never in production!
        /// More info <see cref="https://getstream.io/chat/docs/unity/tokens_and_authentication/?language=unity#developer-tokens"/>
        /// </summary>
        public static string CreateDeveloperAuthToken(string userId)
        {
            if (!IsUserIdValid(userId))
            {
                throw new ArgumentException($"{nameof(userId)} can only contain: a-z, 0-9, @, _ and - ");
            }

            var header = "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9"; //  header content = {"alg": "HS256", "typ": "JWT"}
            var devSignature = "devToken";

            var payloadBytes = Encoding.UTF8.GetBytes("{\"user_id\":\"" + userId + "\"}");
            var payload = Base64UrlEncode(payloadBytes);
            return $"{header}.{payload}.{devSignature}";
        }

        /// <summary>
        /// Strip invalid characters from a given Stream user id. The only allowed characters are: a-z, 0-9, @, _ and -
        /// </summary>
        public static string SanitizeUserId(string userId)
        {
            if (IsUserIdValid(userId))
            {
                return userId;
            }

            return Regex.Replace(userId, @"[^\w\.@_-]", "", RegexOptions.None, TimeSpan.FromSeconds(1));
        }

        public StreamVideoLowLevelClient(IWebsocketClient coordinatorWebSocket,
            Func<IWebsocketClient> webSocketFactory,
            IHttpClient httpClient, ISerializer serializer, ITimeService timeService, INetworkMonitor networkMonitor,
            IApplicationInfo applicationInfo, ILogs logs, StreamClientConfig config,
            Func<StreamVideoLowLevelClient, RtcSession> rtcSessionFactory = null)
        {
            _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
            _serializer = serializer ?? throw new ArgumentNullException(nameof(serializer));
            _timeService = timeService ?? throw new ArgumentNullException(nameof(timeService));
            _networkMonitor = networkMonitor ?? throw new ArgumentNullException(nameof(networkMonitor));
            _applicationInfo = applicationInfo ?? throw new ArgumentNullException(nameof(applicationInfo));
            _logs = logs ?? throw new ArgumentNullException(nameof(logs));
            _config = (config ?? throw new ArgumentNullException(nameof(config))).Clone();

            _logs.Prefix = "[Stream Video] ";

            _requestUriFactory = new RequestUriFactory(authProvider: this, connectionProvider: this, () =>
                BuildStreamClientHeader(new UnityApplicationInfo()));

            _defaultHttpRequestHeaders.AddRange(GenerateDefaultHttpRequestHeaders());

            foreach (var header in _defaultHttpRequestHeaders)
            {
                _httpClient.AddDefaultCustomHeader(header.Key, header.Value);
            }

            //StreamTodo: move to factory
            var coordinatorReconnect
                = new ReconnectScheduler(_timeService, _networkMonitor,
                    shouldReconnect: () => !_authCredentials.IsAnyEmpty());
            coordinatorReconnect.Stop();

            //StreamTodo: move to factory
            _coordinatorWS = new CoordinatorWebSocket(coordinatorWebSocket, coordinatorReconnect, authProvider: this,
                _requestUriFactory, _serializer, _timeService, _logs, tokenRefresher: this);

            _coordinatorWS.ConnectionStateChanged += OnCoordinatorConnectionStateChanged;

            InternalVideoClientApi = new InternalVideoClientApi(httpClient, serializer, logs, _requestUriFactory,
                lowLevelClient: this);

            var sfuWebSocketFactory = new SfuWebSocketFactory(webSocketFactory, authProvider: this,
                _requestUriFactory, _serializer, _timeService, _networkMonitor, _logs, _applicationInfo, SDKVersion);

            RtcSession = rtcSessionFactory != null
                ? rtcSessionFactory(this)
                : new RtcSession(sfuWebSocketFactory, CreateSessionHttpClient, _logs, _serializer, _timeService,
                    lowLevelClient: this, _config, _networkMonitor);

            RtcSession.SfuDisconnected += OnSfuWebSocketDisconnected;

            RegisterCoordinatorEventHandlers();

            LogErrorIfUpdateIsNotBeingCalled();
        }

        //StreamTodo: perhaps remove this overload, more != better
        public Task ConnectUserAsync(AuthCredentials authCredentials, CancellationToken cancellationToken = default)
            => ConnectUserAsync(authCredentials.ApiKey, authCredentials.UserId, authCredentials.UserToken,
                cancellationToken);

        public async Task ConnectUserAsync(string apiKey, string userId, string userToken,
            CancellationToken cancellationToken = default)
        {
            EnsureValidToConnect();
            SetConnectionCredentials(new AuthCredentials(apiKey, userId, userToken));
            _tokenProvider = null;
            await ConnectCoordinatorAsync(cancellationToken);
        }

        // StreamTodo: Remove this overload and allow setting TokenProvider via CreateDefaultClient (config?)
        public async Task ConnectUserAsync(string apiKey, string userId, ITokenProvider tokenProvider,
            CancellationToken cancellationToken = default)
        {
            if (tokenProvider == null)
            {
                throw new ArgumentNullException(nameof(tokenProvider));
            }

            EnsureValidToConnect();
            SetPartialConnectionCredentials(apiKey, userId);
            _tokenProvider = tokenProvider;

            await RefreshAuthTokenFromProviderAsync(tokenProvider, cancellationToken);
            await ConnectCoordinatorAsync(cancellationToken);
        }

        public async Task DisconnectAsync()
        {
            await _coordinatorWS.DisconnectAsync(WebSocketCloseStatus.NormalClosure, "User called Disconnect");
            await RtcSession.StopAsync("User called Disconnect", CallLeaveReason.ClientDisconnected);
        }

        public void Update()
        {
#if !STREAM_TESTS_ENABLED
            _updateCallReceived = true;
#endif

            _coordinatorWS.Update();
            RtcSession.Update();
        }

        /// <summary>
        /// Zeros the pause-timer health clock on the coordinator and SFU sockets.
        /// Does not touch <see cref="ITimeService"/>.
        /// </summary>
        internal void ResetBackgroundHealthClocks()
        {
            _coordinatorWS.ResetBackgroundHealthClock();
            RtcSession.ResetBackgroundSfuHealthClocks();
        }

        /// <summary>
        /// Enqueues a health check on each connected socket when its own send interval has elapsed.
        /// Safe to call off the main thread. Does not declare signal loss.
        /// </summary>
        internal void EnqueueBackgroundHealthChecks(float monotonicSeconds)
        {
            _coordinatorWS.TryEnqueueHealthCheck(monotonicSeconds);
            RtcSession.EnqueueBackgroundSfuHealthChecks(monotonicSeconds);
        }

        public async Task<string> GetLocationHintAsync(CancellationToken cancellationToken = default)
        {
            if (_locationHint.IsNullOrEmpty())
            {
                _logs.Warning("No location hint - retrying to fetch it");
                await UpdateLocationHintAsync(cancellationToken);
            }

            // StreamTodo: attempt to get location hint if not fetched already + perhaps there's an ongoing request and we can just wait
            if (_locationHint.IsNullOrEmpty())
            {
                _logs.Error("No location hint");
                throw new InvalidOperationException("No location hint");
            }

            return _locationHint;
        }

        public void Dispose()
        {
            _coordinatorWS.ConnectionStateChanged -= OnCoordinatorConnectionStateChanged;
            _coordinatorWS.Dispose();

            RtcSession.SfuDisconnected -= OnSfuWebSocketDisconnected;

            _updateMonitorCts.Cancel();

            if (RtcSession != null)
            {
                RtcSession.Dispose();
            }
        }

        string IAuthProvider.ApiKey => _authCredentials.ApiKey;
        string IAuthProvider.UserToken => _authCredentials.UserToken;
        string IAuthProvider.UserId => _authCredentials.UserId;
        string IAuthProvider.StreamAuthType => DefaultStreamAuthType;
        string IConnectionProvider.ConnectionId => _connectionId;
        Uri IConnectionProvider.ServerUri => ServerBaseUrl;

        internal event Action<CallCreatedEventInternalDTO> InternalCallCreatedEvent;
        internal event Action<CallUpdatedEventInternalDTO> InternalCallUpdatedEvent;
        internal event Action<CallEndedEventInternalDTO> InternalCallEndedEvent;
        internal event Action<CallAcceptedEventInternalDTO> InternalCallAcceptedEvent;
        internal event Action<CallRejectedEventInternalDTO> InternalCallRejectedEvent;
        internal event Action<CallLiveStartedEventInternalDTO> InternalCallLiveStartedEvent;
        internal event Action<CallMemberAddedEventInternalDTO> InternalCallMemberAddedEvent;
        internal event Action<CallMemberRemovedEventInternalDTO> InternalCallMemberRemovedEvent;
        internal event Action<CallMemberUpdatedEventInternalDTO> InternalCallMemberUpdatedEvent;
        internal event Action<CallMemberUpdatedPermissionEventInternalDTO> InternalCallMemberUpdatedPermissionEvent;
        internal event Action<CallNotificationEventInternalDTO> InternalCallNotificationEvent;
        internal event Action<PermissionRequestEventInternalDTO> InternalPermissionRequestEvent;
        internal event Action<UpdatedCallPermissionsEventInternalDTO> InternalUpdatedCallPermissionsEvent;
        internal event Action<CallReactionEventInternalDTO> InternalCallReactionEvent;
        internal event Action<CallRecordingStartedEventInternalDTO> InternalCallRecordingStartedEvent;
        internal event Action<CallRecordingStoppedEventInternalDTO> InternalCallRecordingStoppedEvent;
        internal event Action<CallRecordingReadyEventInternalDTO> InternalCallRecordingReadyEvent;
        internal event Action<CallRecordingFailedEventInternalDTO> InternalCallRecordingFailedEvent;
        internal event Action<BlockedUserEventInternalDTO> InternalBlockedUserEvent;
        internal event Action<CallHLSBroadcastingStartedEventInternalDTO> InternalCallBroadcastingStartedEvent;
        internal event Action<CallHLSBroadcastingStoppedEventInternalDTO> InternalCallBroadcastingStoppedEvent;
        internal event Action<CallHLSBroadcastingFailedEventInternalDTO> InternalCallBroadcastingFailedEvent;
        internal event Action<CallRingEventInternalDTO> InternalCallRingEvent;
        internal event Action<CallSessionEndedEventInternalDTO> InternalCallSessionEndedEvent;
        internal event Action<CallSessionStartedEventInternalDTO> InternalCallSessionStartedEvent;
        internal event Action<CallSessionParticipantJoinedEventInternalDTO> InternalCallSessionParticipantJoinedEvent;
        internal event Action<CallSessionParticipantLeftEventInternalDTO> InternalCallSessionParticipantLeftEvent;

        internal event Action<CallSessionParticipantCountsUpdatedEventInternalDTO>
            InternalCallSessionParticipantCountsUpdatedEvent;

        internal event Action<UnblockedUserEventInternalDTO> InternalCallUnblockedUserEvent;
        internal event Action<ConnectionErrorEventInternalDTO> InternalConnectionErrorEvent;
        internal event Action<CustomVideoEventInternalDTO> InternalCustomVideoEvent;

        internal IInternalVideoClientApi InternalVideoClientApi { get; }
        internal RtcSession RtcSession { get; }

        internal Task StartCallSessionAsync(JoinCallData joinCallData, CancellationToken cancellationToken)
            => RtcSession.Join(joinCallData, cancellationToken);

        internal void DropCoordinatorConnectionForTests(string reason)
            => _coordinatorWS.DropConnection(reason);

        internal void SetCoordinatorReconnectPausedForTests(bool paused)
            => _coordinatorWS.PauseReconnectForTests = paused;

        //internal Task StopCallSessionAsync() => RtcSession.StopAsync(); //StreamTodo: remove

        private const string DefaultStreamAuthType = "jwt";
        private const string LocationHintHeaderKey = "x-amz-cf-pop";

        private static readonly Uri ServerBaseUrl = new Uri("wss://video.stream-io-api.com/video/connect");
        private static readonly Uri LocationHintWebUri = new Uri("https://hint.stream-io-video.com/");

        internal static Uri LocalSfuWebSocketUri = new Uri("ws://localhost:3031/ws");
        internal static Uri LocalSfuRpcUri = new Uri("http://localhost:3031/twirp");

        private readonly CoordinatorWebSocket _coordinatorWS;

        private readonly ISerializer _serializer;
        private readonly ILogs _logs;
        private readonly ITimeService _timeService;
        private readonly INetworkMonitor _networkMonitor;
        private readonly IRequestUriFactory _requestUriFactory;
        private readonly IHttpClient _httpClient;
        private readonly StreamClientConfig _config;
        private readonly IApplicationInfo _applicationInfo;
        private readonly RtcSession _rtcSession;

        private readonly List<(string Key, string Value)> _defaultHttpRequestHeaders
            = new List<(string Key, string Value)>();

        private readonly object _tokenRefreshLock = new object();

        private CancellationTokenSource _updateMonitorCts;

        private AuthCredentials _authCredentials;
        private string _connectionId;
        private bool _updateCallReceived;
        private ITokenProvider _tokenProvider;
        private Task _tokenRefreshTask;

        private string _locationHint;

        private void OnCoordinatorConnectionStateChanged(ConnectionState previous, ConnectionState current)
        {
#if STREAM_DEBUG_ENABLED
            _logs.Warning($"Coordinator WS - CONNECTION CHANGED - FROM: {previous} TO: {current}.");
#endif
            if (current == ConnectionState.Connected)
            {
                _connectionId = _coordinatorWS.ConnectionId;
                LocalUserDto = _coordinatorWS.LocalUserDto;
                RefreshActiveCallIfNeeded();
                Connected?.Invoke();
            }

            ConnectionStateChanged?.Invoke(previous, current);

            if (current == ConnectionState.Disconnected)
            {
                Disconnected?.Invoke();
            }
        }

        private void RefreshActiveCallIfNeeded()
        {
            var activeCall = RtcSession?.ActiveCall;
            if (activeCall == null || !IsCallActiveForRefresh(RtcSession.CallState))
            {
                return;
            }

            _ = RefreshActiveCallAsync(activeCall);
        }

        private async Task RefreshActiveCallAsync(StreamCall activeCall)
        {
            try
            {
                if (!TryGetCallIdentity(activeCall, out var callType, out var callId))
                {
                    return;
                }

                var response = await InternalVideoClientApi.GetCallAsync(
                    callType,
                    callId,
                    new GetOrCreateCallRequestInternalDTO(),
                    CancellationToken.None);

                if (response?.Call == null ||
                    RtcSession?.ActiveCall != activeCall ||
                    !IsCallActiveForRefresh(RtcSession.CallState))
                {
                    return;
                }

                var cache = activeCall.Cache;
                if (cache?.Calls != null &&
                    cache.Calls.TryGet(activeCall.Cid, out var cachedCall) &&
                    ReferenceEquals(cachedCall, activeCall))
                {
                    cache.TryCreateOrUpdate(response);
                }
                else
                {
                    ((IUpdateableFrom<GetCallResponseInternalDTO, StreamCall>)activeCall)
                        .UpdateFromDto(response, cache);
                }
            }
            catch (Exception e)
            {
                _logs.Exception(e);
            }
        }

        private static bool IsCallActiveForRefresh(CallingState callState)
            => callState == CallingState.Joined ||
               callState == CallingState.Reconnecting ||
               callState == CallingState.Migrating;

        private static bool TryGetCallIdentity(StreamCall call, out StreamCallType callType, out string callId)
        {
            if (call != null && call.Type.IsValid && !string.IsNullOrEmpty(call.Id))
            {
                callType = call.Type;
                callId = call.Id;
                return true;
            }

            if (call != null && !string.IsNullOrEmpty(call.Cid))
            {
                var separatorIndex = call.Cid.IndexOf(':');
                if (separatorIndex > 0 && separatorIndex < call.Cid.Length - 1)
                {
                    callType = new StreamCallType(call.Cid.Substring(0, separatorIndex));
                    callId = call.Cid.Substring(separatorIndex + 1);
                    return true;
                }
            }

            callType = default;
            callId = null;
            return false;
        }

        private void OnSfuWebSocketDisconnected()
        {
#if STREAM_DEBUG_ENABLED
            _logs.Warning($"SFU WS Disconnected");
#endif
            SfuDisconnected?.Invoke();
        }

        private async Task ConnectCoordinatorAsync(CancellationToken cancellationToken)
        {
            EnsureValidToConnect();

#if STREAM_DEBUG_ENABLED
            var connectUri = _requestUriFactory.CreateCoordinatorConnectionUri();
            _logs.Info($"Connect to coordinator: {connectUri}");
#endif

            await _coordinatorWS.ConnectAsync(default, cancellationToken);
            await UpdateLocationHintAsync(cancellationToken);
            Connected?.Invoke();
        }

        private void EnsureValidToConnect()
        {
            if (!ConnectionState.IsValidToConnect())
            {
                throw new InvalidOperationException(
                    "Attempted to connect, but client is in a state invalid to connect. Current state: " +
                    ConnectionState);
            }
        }

        private async Task UpdateLocationHintAsync(CancellationToken cancellationToken)
        {
            var headers = new List<KeyValuePair<string, IEnumerable<string>>>();
            await _httpClient.HeadAsync(LocationHintWebUri, headers, cancellationToken);

            var locationHeader = headers.FirstOrDefault(_ => _.Key.ToLower() == LocationHintHeaderKey);
            if (locationHeader.Key.IsNullOrEmpty() || !locationHeader.Value.Any())
            {
                _logs.Error($"Failed to get `{LocationHintHeaderKey}` header from `{LocationHintWebUri}` request");
                return;
            }

            _locationHint = locationHeader.Value.First();
#if STREAM_DEBUG_ENABLED
            _logs.Info("Location Hint: " + _locationHint);
#endif
        }

        bool IAuthTokenRefresher.CanRefreshToken => _tokenProvider != null;

        Task IAuthTokenRefresher.RefreshTokenAsync(string rejectedToken, CancellationToken cancellationToken)
            => RefreshRejectedAuthTokenAsync(rejectedToken, cancellationToken);

        /// <summary>
        /// Returns false when there is no token provider to refresh <paramref name="rejectedToken"/> with.
        /// </summary>
        internal async Task<bool> TryRefreshAuthTokenAsync(string rejectedToken,
            CancellationToken cancellationToken = default)
        {
            if (_tokenProvider == null)
            {
                return false;
            }

            await RefreshRejectedAuthTokenAsync(rejectedToken, cancellationToken);
            return true;
        }

        private async Task RefreshRejectedAuthTokenAsync(string rejectedToken, CancellationToken cancellationToken)
        {
            Task refreshTask;
            lock (_tokenRefreshLock)
            {
                if (_tokenProvider == null)
                {
                    throw new InvalidOperationException($"No {nameof(ITokenProvider)} to refresh the token with.");
                }

                // Another request or reconnect already replaced the rejected token
                if (_authCredentials.UserToken != rejectedToken)
                {
                    return;
                }

                if (_tokenRefreshTask == null || _tokenRefreshTask.IsCompleted)
                {
                    // Shared by every caller, so one caller's cancellation must not cancel the provider call
                    _tokenRefreshTask = RefreshAuthTokenFromProviderAsync(_tokenProvider, CancellationToken.None);
                }

                refreshTask = _tokenRefreshTask;
            }

            if (cancellationToken.CanBeCanceled && !refreshTask.IsCompleted)
            {
                var cancelled = new TaskCompletionSource<bool>();
                using (cancellationToken.Register(() => cancelled.TrySetCanceled()))
                {
                    await Task.WhenAny(refreshTask, cancelled.Task);
                }

                cancellationToken.ThrowIfCancellationRequested();
            }

            await refreshTask;
        }

        private async Task RefreshAuthTokenFromProviderAsync(ITokenProvider tokenProvider,
            CancellationToken cancellationToken)
        {
            var userId = _authCredentials.UserId;
#if STREAM_DEBUG_ENABLED
            _logs.Info($"Request new auth token for user `{userId}`");
#endif
            string token;
            try
            {
                token = await tokenProvider.GetTokenAsync(userId, cancellationToken);
                if (string.IsNullOrEmpty(token))
                {
                    throw new StreamMissingAuthCredentialsException(
                        $"{nameof(ITokenProvider)} returned an empty token");
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception e)
            {
                throw new TokenProviderException(
                    $"Failed to get token from the {nameof(ITokenProvider)}. Inspect {nameof(e.InnerException)} for more information. ",
                    e);
            }

            // The user reconnected with other credentials while the provider was running
            if (_tokenProvider != tokenProvider || _authCredentials.UserId != userId)
            {
                return;
            }

            SetConnectionCredentials(_authCredentials.CreateWithNewUserToken(token));

#if STREAM_DEBUG_ENABLED
            _logs.Info($"auth token received for user `{userId}`: " + token);
#endif
        }

        private void RegisterCoordinatorEventHandlers()
        {
            _coordinatorWS.RegisterEventType<CallCreatedEventInternalDTO>(CoordinatorEventType.CallCreated,
                e => InternalCallCreatedEvent?.Invoke(e));

            _coordinatorWS.RegisterEventType<CallUpdatedEventInternalDTO>(CoordinatorEventType.CallUpdated,
                e => InternalCallUpdatedEvent?.Invoke(e));

            _coordinatorWS.RegisterEventType<CallEndedEventInternalDTO>(CoordinatorEventType.CallEnded,
                e => InternalCallEndedEvent?.Invoke(e));

            _coordinatorWS.RegisterEventType<CallAcceptedEventInternalDTO>(CoordinatorEventType.CallAccepted,
                e => InternalCallAcceptedEvent?.Invoke(e));

            _coordinatorWS.RegisterEventType<CallRejectedEventInternalDTO>(CoordinatorEventType.CallRejected,
                e => InternalCallRejectedEvent?.Invoke(e));

            _coordinatorWS.RegisterEventType<CallLiveStartedEventInternalDTO>(CoordinatorEventType.CallLiveStarted,
                e => InternalCallLiveStartedEvent?.Invoke(e));

            _coordinatorWS.RegisterEventType<CallMemberAddedEventInternalDTO>(CoordinatorEventType.CallMemberAdded,
                e => InternalCallMemberAddedEvent?.Invoke(e));

            _coordinatorWS.RegisterEventType<CallMemberRemovedEventInternalDTO>(CoordinatorEventType.CallMemberRemoved,
                e => InternalCallMemberRemovedEvent?.Invoke(e));

            _coordinatorWS.RegisterEventType<CallMemberUpdatedEventInternalDTO>(CoordinatorEventType.CallMemberUpdated,
                e => InternalCallMemberUpdatedEvent?.Invoke(e));

            _coordinatorWS.RegisterEventType<CallMemberUpdatedPermissionEventInternalDTO>(
                CoordinatorEventType.CallMemberUpdatedPermission,
                e => InternalCallMemberUpdatedPermissionEvent?.Invoke(e));

            _coordinatorWS.RegisterEventType<CallNotificationEventInternalDTO>(CoordinatorEventType.CallNotification,
                e => InternalCallNotificationEvent?.Invoke(e));

            _coordinatorWS.RegisterEventType<PermissionRequestEventInternalDTO>(
                CoordinatorEventType.CallPermissionRequest,
                e => InternalPermissionRequestEvent?.Invoke(e));

            _coordinatorWS.RegisterEventType<UpdatedCallPermissionsEventInternalDTO>(
                CoordinatorEventType.CallPermissionsUpdated,
                e => InternalUpdatedCallPermissionsEvent?.Invoke(e));

            _coordinatorWS.RegisterEventType<CallReactionEventInternalDTO>(CoordinatorEventType.CallReactionNew,
                e => InternalCallReactionEvent?.Invoke(e));

            _coordinatorWS.RegisterEventType<CallRecordingStartedEventInternalDTO>(
                CoordinatorEventType.CallRecordingStarted,
                e => InternalCallRecordingStartedEvent?.Invoke(e));
            _coordinatorWS.RegisterEventType<CallRecordingStoppedEventInternalDTO>(
                CoordinatorEventType.CallRecordingStopped,
                e => InternalCallRecordingStoppedEvent?.Invoke(e));
            _coordinatorWS.RegisterEventType<CallRecordingReadyEventInternalDTO>(
                CoordinatorEventType.CallRecordingReady,
                e => InternalCallRecordingReadyEvent?.Invoke(e));
            _coordinatorWS.RegisterEventType<CallRecordingFailedEventInternalDTO>(
                CoordinatorEventType.CallRecordingFailed,
                e => InternalCallRecordingFailedEvent?.Invoke(e));

            _coordinatorWS.RegisterEventType<BlockedUserEventInternalDTO>(CoordinatorEventType.CallBlockedUser,
                e => InternalBlockedUserEvent?.Invoke(e));

            // T01 observed only the hls_ names. Keep the old broadcasting_* names registered in case a
            // deployment still emits them.
            _coordinatorWS.RegisterEventType<CallHLSBroadcastingStartedEventInternalDTO>(
                CoordinatorEventType.CallBroadcastingStarted,
                e => InternalCallBroadcastingStartedEvent?.Invoke(e));
            _coordinatorWS.RegisterEventType<CallHLSBroadcastingStartedEventInternalDTO>(
                CoordinatorEventType.CallHLSBroadcastingStarted,
                e => InternalCallBroadcastingStartedEvent?.Invoke(e));

            _coordinatorWS.RegisterEventType<CallHLSBroadcastingStoppedEventInternalDTO>(
                CoordinatorEventType.CallBroadcastingStopped,
                e => InternalCallBroadcastingStoppedEvent?.Invoke(e));
            _coordinatorWS.RegisterEventType<CallHLSBroadcastingStoppedEventInternalDTO>(
                CoordinatorEventType.CallHLSBroadcastingStopped,
                e => InternalCallBroadcastingStoppedEvent?.Invoke(e));

            _coordinatorWS.RegisterEventType<CallHLSBroadcastingFailedEventInternalDTO>(
                CoordinatorEventType.CallHLSBroadcastingFailed,
                e => InternalCallBroadcastingFailedEvent?.Invoke(e));

            _coordinatorWS.RegisterEventType<CallRingEventInternalDTO>(CoordinatorEventType.CallRing,
                e => InternalCallRingEvent?.Invoke(e));

            _coordinatorWS.RegisterEventType<CallSessionEndedEventInternalDTO>(CoordinatorEventType.CallSessionEnded,
                e => InternalCallSessionEndedEvent?.Invoke(e));

            _coordinatorWS.RegisterEventType<CallSessionStartedEventInternalDTO>(
                CoordinatorEventType.CallSessionStarted,
                e => InternalCallSessionStartedEvent?.Invoke(e));

            _coordinatorWS.RegisterEventType<CallSessionParticipantJoinedEventInternalDTO>(
                CoordinatorEventType.CallSessionParticipantJoined,
                e => InternalCallSessionParticipantJoinedEvent?.Invoke(e));

            _coordinatorWS.RegisterEventType<CallSessionParticipantLeftEventInternalDTO>(
                CoordinatorEventType.CallSessionParticipantLeft,
                e => InternalCallSessionParticipantLeftEvent?.Invoke(e));

            _coordinatorWS.RegisterEventType<CallSessionParticipantCountsUpdatedEventInternalDTO>(
                CoordinatorEventType.CallSessionParticipantCountsUpdated,
                e => InternalCallSessionParticipantCountsUpdatedEvent?.Invoke(e));

            _coordinatorWS.RegisterEventType<UnblockedUserEventInternalDTO>(CoordinatorEventType.CallUnblockedUser,
                e => InternalCallUnblockedUserEvent?.Invoke(e));

            _coordinatorWS.RegisterEventType<ConnectionErrorEventInternalDTO>(CoordinatorEventType.ConnectionError,
                e => InternalConnectionErrorEvent?.Invoke(e));

            //StreamTodo: this was previously CustomVideoEvent that was removed from OpenAPI spec. Try to test this event to check what is being received
            _coordinatorWS.RegisterEventType<CustomVideoEventInternalDTO>(CoordinatorEventType.Custom,
                e => InternalCustomVideoEvent?.Invoke(e));
        }

        //StreamTodo: we could make this public
        private static bool IsUserIdValid(string userId)
        {
            var r = new Regex("^[a-zA-Z0-9@_-]+$");
            return r.IsMatch(userId);
        }

        private static string Base64UrlEncode(byte[] input)
            => Convert.ToBase64String(input)
                .Replace('+', '-')
                .Replace('/', '_')
                .Trim('=');

        private void SetConnectionCredentials(AuthCredentials credentials)
        {
            if (credentials.IsAnyEmpty())
            {
                throw new StreamMissingAuthCredentialsException(
                    "Please provide valid credentials: `Api Key`, 'User id`, `User token`");
            }

            _authCredentials = credentials;
            _httpClient.SetDefaultAuthenticationHeader(credentials.UserToken);
        }

        //StreamTodo: make it more clear that we either receive full set of credentials or apiKey, userId and the token provider
        private void SetPartialConnectionCredentials(string apiKey, string userId)
        {
            if (string.IsNullOrEmpty(apiKey))
            {
                throw new StreamMissingAuthCredentialsException($"Please provide a valid {nameof(apiKey)}");
            }

            if (string.IsNullOrEmpty(userId))
            {
                throw new StreamMissingAuthCredentialsException($"Please provide a valid {nameof(userId)}");
            }

            _authCredentials = new AuthCredentials(apiKey, userId, string.Empty);
        }

        private void LogErrorIfUpdateIsNotBeingCalled()
        {
            _updateMonitorCts = new CancellationTokenSource();

            //StreamTodo: temporarily disable update monitor when tests are enabled -> investigate why some tests trigger this error
#if !STREAM_TESTS_ENABLED
            const int timeout = 2;
            Task.Delay(timeout * 1000, _updateMonitorCts.Token).ContinueWith(t =>
            {
                if (!_updateCallReceived && !_updateMonitorCts.IsCancellationRequested &&
                    ConnectionState != ConnectionState.Closing)
                {
                    _logs.Error(
                        $"Connection is not being updated. Please call the `{nameof(StreamVideoLowLevelClient)}.{nameof(Update)}` method per frame. Connection state: {ConnectionState}");
                }
            }, _updateMonitorCts.Token);
#endif
        }

        private static string BuildStreamClientHeader(IApplicationInfo applicationInfo)
        {
            var sb = new StringBuilder();
            sb.Append($"stream-video-unity-client-");
            sb.Append(SDKVersion);
            //StreamTodo: re-add
            // sb.Append("|");
            //
            // sb.Append("os=");
            // sb.Append(applicationInfo.OperatingSystem);
            // sb.Append("|");
            //
            // sb.Append("platform=");
            // sb.Append(applicationInfo.Platform);
            // sb.Append("|");
            //
            // sb.Append("engine=");
            // sb.Append(applicationInfo.Engine);
            // sb.Append("|");
            //
            // sb.Append("engine_version=");
            // sb.Append(applicationInfo.EngineVersion);
            // sb.Append("|");
            //
            // sb.Append("screen_size=");
            // sb.Append(applicationInfo.ScreenSize);
            // sb.Append("|");
            //
            // sb.Append("memory_size=");
            // sb.Append(applicationInfo.MemorySize);
            // sb.Append("|");
            //
            // sb.Append("graphics_memory_size=");
            // sb.Append(applicationInfo.GraphicsMemorySize);

            return sb.ToString();
        }

        private IEnumerable<(string Key, string Value)> GenerateDefaultHttpRequestHeaders()
        {
            var clientHeader = BuildStreamClientHeader(_applicationInfo);

            yield return ("stream-auth-type", DefaultStreamAuthType);
            yield return ("X-Stream-Client", clientHeader);
        }

        private HttpClient CreateSessionHttpClient(IStreamCall activeCall)
        {
            var credentials = ((StreamCall)activeCall).Credentials;
            var connectUrl = credentials.Server.Url.Replace("/twirp", "");

            var httpClient = new HttpClient();

            foreach (var header in _defaultHttpRequestHeaders)
            {
                httpClient.DefaultRequestHeaders.Add(header.Key, header.Value);
            }

            httpClient.DefaultRequestHeaders.Authorization
                = new AuthenticationHeaderValue(credentials.Token);
            httpClient.BaseAddress = new Uri(connectUrl);

            return httpClient;
        }
    }
}