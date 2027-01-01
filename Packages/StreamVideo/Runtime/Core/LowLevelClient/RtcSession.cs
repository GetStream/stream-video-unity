#if (UNITY_ANDROID || UNITY_IOS) && !UNITY_EDITOR
#define STREAM_NATIVE_AUDIO //Defined in multiple files
#endif
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;
using StreamVideo.v1.Sfu.Events;
using StreamVideo.v1.Sfu.Models;
using StreamVideo.v1.Sfu.Signal;
using StreamVideo.Core.BackgroundFilters;
using StreamVideo.Core.Configs;
using StreamVideo.Core.DeviceManagers;
using StreamVideo.Core.Exceptions;
using StreamVideo.Core.InternalDTO.Requests;
using StreamVideo.Core.LowLevelClient.WebSockets;
using StreamVideo.Core.Models;
using StreamVideo.Core.Models.Sfu;
using StreamVideo.Core.Platform;
using StreamVideo.Core.State.Caches;
using StreamVideo.Core.StatefulModels;
using StreamVideo.Core.StatefulModels.MediaBinding;
using StreamVideo.Core.StatefulModels.Tracks;
using StreamVideo.Core.Utils;
using StreamVideo.Libs.Logs;
using StreamVideo.Libs.Serialization;
using StreamVideo.Libs.Time;
using StreamVideo.Libs.Utils;
using Unity.WebRTC;
using UnityEngine;
using SfuError = StreamVideo.v1.Sfu.Events.Error;
using SfuICETrickle = StreamVideo.v1.Sfu.Models.ICETrickle;
using TrackType = StreamVideo.Core.Models.Sfu.TrackType;
using SfuTrackType = StreamVideo.v1.Sfu.Models.TrackType;
using StreamVideo.Core.ScreenShare;
using StreamVideo.Core.Sfu;
using StreamVideo.Core.Stats;
using StreamVideo.Core.Trace;
using StreamVideo.Libs.NetworkMonitors;

namespace StreamVideo.Core.LowLevelClient
{
    internal delegate void CallingStateChangedHandler(CallingState previousState, CallingState currentState);

    //StreamTodo: Implement GeneratedApi.UpdateMuteStates
    //StreamTodo: Implement GeneratedApi.RestartIce
    //StreamTodo: Rename GeneratedAPI to SfuRpcApi

    //StreamTodo: reconnect flow needs to send `UpdateSubscription` https://getstream.slack.com/archives/C022N8JNQGZ/p1691139853890859?thread_ts=1691139571.281779&cid=C022N8JNQGZ

    //StreamTodo: decide lifetime, if the obj persists across session maybe it should be named differently and only return struct handle to a session
    internal class RtcSession : IMediaInputProvider, ISfuClient, IDisposable
    {
        // Static session counter to track the number of sessions created
        private static int _sessionCounter = 0;

        // StreamTodo: control this via compiler flag
        public const bool LogWebRTCStats = false;

        // Some sources claim the 48kHz is the most optimal sample rate for WebRTC, other cause internal resampling
        public const int AudioInputSampleRate = 48_000;

        // Some sources claim the 48kHz is the most optimal sample rate for WebRTC, other cause internal resampling
        public const int AudioOutputSampleRate = 48_000;

#if STREAM_NATIVE_AUDIO
        public const bool UseNativeAudioBindings = true;
#else
        public const bool UseNativeAudioBindings = false;
#endif

        public const int MaxParticipantsForVideoAutoSubscription = 5;

        public event Action<bool> PublisherAudioTrackIsEnabledChanged;
        public event Action<bool> PublisherVideoTrackIsEnabledChanged;

        public event Action PublisherAudioTrackChanged;
        public event Action PublisherVideoTrackChanged;

        public event Action PeerConnectionDisconnectedDuringSession;

        /// <summary>
        /// Fired when the SFU WebSocket disconnects unexpectedly.
        /// This is NOT fired when the disconnect is intentional (e.g., leaving a call).
        /// </summary>
        public event Action SfuDisconnected;
        
        public event CallingStateChangedHandler CallStateChanged;

        internal event CallLeftHandler CallLeft;

        public bool PublisherAudioTrackIsEnabled
        {
            get => _publisherAudioTrackIsEnabled;
            private set
            {
                if (_publisherAudioTrackIsEnabled == value)
                {
                    return;
                }

                _publisherAudioTrackIsEnabled = value;
                ApplyPublisherAudioOutputState();

                PublisherAudioTrackIsEnabledChanged?.Invoke(value);
                ActiveCall?.RefreshSortedParticipants();
            }
        }

        public bool PublisherVideoTrackIsEnabled
        {
            get => _publisherVideoTrackIsEnabled;
            private set
            {
                if (_publisherVideoTrackIsEnabled == value)
                {
                    return;
                }

                _publisherVideoTrackIsEnabled = value;
                if (!IsPublisherVideoPublished)
                {
                    InvalidateLocalPreviewFrame();
                }

                ApplyPublisherVideoOutputState();
                PublisherVideoTrackIsEnabledChanged?.Invoke(value);
                LocalPreviewStateChanged?.Invoke();
                ActiveCall?.RefreshSortedParticipants();
            }
        }

        internal bool PublisherScreenShareTrackIsEnabled
        {
            get => _publisherScreenShareTrackIsEnabled;
            private set
            {
                if (_publisherScreenShareTrackIsEnabled == value)
                {
                    return;
                }

                _publisherScreenShareTrackIsEnabled = value;
                ApplyPublisherScreenShareOutputState();
                ActiveCall?.RefreshSortedParticipants();
            }
        }

        /// <summary>
        /// Raised when <see cref="IsPublisherVideoPublished"/> changes due to <see cref="SetPublisherVideoSuspended"/>.
        /// </summary>
        internal event Action PublisherVideoSuspendedChanged;

        /// <summary>
        /// Raised when local camera preview availability, enabled state, or dimensions change.
        /// </summary>
        internal event Action LocalPreviewStateChanged;

        internal bool HasPendingTrackSubscriptionSync
            => _trackSubscriptionRequested || _trackSubscriptionRequestInProgress;

        internal int TrackSubscriptionGeneration => _trackSubscriptionGeneration;

        internal int CompletedTrackSubscriptionGeneration => _completedTrackSubscriptionGeneration;

        internal bool IsPublisherAudioPublished
            => _publisherAudioTrackIsEnabled && !_publisherAudioSuspended;

        internal bool IsPublisherVideoPublished
            => _publisherVideoTrackIsEnabled && !_publisherVideoSuspended;

        /// <summary>
        /// Also true for the publisher an SFU migration moves away from, which keeps sending audio until the
        /// migration completes. The new publisher only creates its track after joining the new SFU.
        /// </summary>
        internal bool HasPublisherAudioTrack
            => Publisher?.PublisherAudioTrack != null || _migratingFromPublisher?.PublisherAudioTrack != null;

        /// <summary>
        /// Temporarily stops publishing audio without changing <see cref="PublisherAudioTrackIsEnabled"/>.
        /// </summary>
        internal void SetPublisherAudioSuspended(bool suspended)
        {
            if (_publisherAudioSuspended == suspended)
            {
                return;
            }

            var wasPublished = IsPublisherAudioPublished;
            _publisherAudioSuspended = suspended;
            if (wasPublished != IsPublisherAudioPublished)
            {
                ApplyPublisherAudioOutputState(forceAudioRecording: suspended);

                // A FAST reconnect during suspension skips the suspended track
                TryCreateMissingPublisherTracks(audio: true, video: false);
            }
            else if (suspended && (_nativeAudioCaptureStarted || _nativeAudioCaptureSyncPending))
            {
                // Muting inside the native-capture cooldown defers StopLocalAudioCapture() until Update();
                // force it synchronously on pause because Update() stops ticking while backgrounded.
                UpdateAudioRecording(force: true);
            }
        }

        /// <summary>
        /// Temporarily stops publishing video without changing <see cref="PublisherVideoTrackIsEnabled"/>.
        /// </summary>
        internal void SetPublisherVideoSuspended(bool suspended)
        {
            if (_publisherVideoSuspended == suspended)
            {
                return;
            }

            var wasPublished = IsPublisherVideoPublished;
            _publisherVideoSuspended = suspended;
            if (wasPublished == IsPublisherVideoPublished)
            {
                return;
            }

            if (!IsPublisherVideoPublished)
            {
                InvalidateLocalPreviewFrame();
            }

            ApplyPublisherVideoOutputState();
            UpdateBackgroundFilterState();
            PublisherVideoSuspendedChanged?.Invoke();
            LocalPreviewStateChanged?.Invoke();

            // A FAST reconnect during suspension skips the suspended track
            TryCreateMissingPublisherTracks(audio: false, video: true);
        }

        /// <summary>
        /// Temporarily silences mobile audio playback. Independent of <see cref="PauseMobileAudioPlayback"/>;
        /// playback stays muted while either is active.
        /// </summary>
        internal void SetAudioPlaybackSuspended(bool suspended)
        {
            if (_audioPlaybackSuspended == suspended)
            {
                return;
            }

            _audioPlaybackSuspended = suspended;
            ApplyAudioPlaybackState();
        }

        public CallingState CallState
        {
            get => _callState;
            internal set
            {
                if (_callState == value)
                {
                    return;
                }

                var prevState = _callState;
                _callState = value;
                // Joined precedes ICE restart. Only a validated recovery ends the outage.
                if (value == CallingState.Left || (value == CallingState.Joined && !IsReconnectInProgress))
                {
                    _connectionLostAt = null;
                }

                _logs.Info($"Call state changed from: `{prevState}` to: `{value}`");
                CallStateChanged?.Invoke(prevState, value);
                if (value == CallingState.Joined)
                {
                    ResumePendingMuteRetries();
                }
            }
        }

        public StreamCall ActiveCall { get; internal set; }

        internal BackgroundFilterController BackgroundFilterController { get; }

        internal LocalPreviewRenderer LocalPreview { get; } = new LocalPreviewRenderer();

        public SubscriberPeerConnection Subscriber { get; private set; }
        public PublisherPeerConnection Publisher { get; private set; }

        internal IPeerConnectionFactory PeerConnectionFactory { get; set; } = DefaultPeerConnectionFactory.Instance;

        internal Func<TimeSpan, CancellationToken, Task> DelayProvider { get; set; } = Task.Delay;

        internal const double DefaultSfuJoinTimeoutSeconds = 5.0;

        internal double SfuJoinTimeoutSeconds { get; set; } = DefaultSfuJoinTimeoutSeconds;

        internal const double DefaultSfuRpcTimeoutSeconds = 10.0;

        internal double SfuRpcTimeoutSeconds { get; set; } = DefaultSfuRpcTimeoutSeconds;

        internal bool EnableFastToRejoinEscalation { get; set; } = true;

        internal bool IsReconnectInProgress => _reconnectGuard.IsReconnecting;

        #region IInputProvider

        public event Action<AudioSource> AudioInputChanged;
        public event Action<WebCamTexture> VideoInputChanged;
        public event Action<Camera> VideoSceneInputChanged;

        //StreamTodo: move IInputProvider elsewhere. it's for easy testing only
        public AudioSource AudioInput
        {
            get => _audioInput;
            set
            {
                if (value == null)
                {
                    throw new ArgumentNullException();
                }

                if (value == _audioInput)
                {
                    return;
                }

                var prev = _audioInput;
                _audioInput = value;

                if (prev != _audioInput)
                {
                    AudioInputChanged?.Invoke(value);
                }
            }
        }

        public WebCamTexture VideoInput
        {
            get => _videoInput;
            set
            {
                if (value == null)
                {
                    throw new ArgumentNullException();
                }

                if (value == _videoInput)
                {
                    return;
                }

                var prev = _videoInput;
                _videoInput = value;

                if (prev != _videoInput)
                {
                    InvalidateLocalPreviewFrame();
                    VideoInputChanged?.Invoke(value);
                    LocalPreviewStateChanged?.Invoke();
                }
            }
        }

        public Camera VideoSceneInput
        {
            get => _videoSceneInput;
            set
            {
                var prev = _videoSceneInput;
                _videoSceneInput = value;

                if (prev != _videoSceneInput)
                {
                    VideoSceneInputChanged?.Invoke(value);
                }
            }
        }

        bool IMediaInputProvider.TryCopySettledVideoOrientation(WebCamOrientationGate target, WebCamTexture camera)
        {
            if (target == null || camera == null || !IsPublisherVideoPublished)
            {
                return false;
            }

            return target.TrySeedFromSettled(_migratingFromPublisher?.OrientationGate, camera)
                || target.TrySeedFromSettled(LocalPreview.OrientationGate, camera)
                || target.TrySeedFromSettled(_lastSettledCameraOrientation, camera);
        }

        #endregion

        public SessionID SessionId { get; } = new SessionID();
        
        /// <summary>
        /// Current session version. Increments when session ID is regenerated (e.g., during rejoin).
        /// Used to invalidate stale operations like pending ICE restarts.
        /// </summary>
        public int SessionVersion => SessionId.Version;

        /// <summary>
        /// SFU hostname extracted from the full URL (scheme and path stripped).
        /// </summary>
        public string SfuHost { get; private set; } = string.Empty;

        ITimeService ISfuClient.TimeService => _timeService;

        public RtcSession(ISfuWebSocketFactory sfuWebSocketFactory, Func<IStreamCall, HttpClient> httpClientFactory,
            ILogs logs, ISerializer serializer, ITimeService timeService, StreamVideoLowLevelClient lowLevelClient,
            StreamClientConfig config, INetworkMonitor networkMonitor)
        {
            _httpClientFactory = httpClientFactory;
            _logs = logs;
            _serializer = serializer;
            _timeService = timeService;
            _lowLevelClient = lowLevelClient;
            _config = config?.Clone() ?? StreamClientConfig.Default;
            _networkMonitor = networkMonitor;
            _sfuWebSocketFactory = sfuWebSocketFactory ?? throw new ArgumentNullException(nameof(sfuWebSocketFactory));

            var statsCollector = new UnityWebRtcStatsCollector(this, _serializer, _tracerManager);
            _statsSender = new WebRtcStatsSender(this, statsCollector, _timeService, _logs);
            BackgroundFilterController = new BackgroundFilterController(_logs);
            PublisherVideoTrackIsEnabledChanged += OnBackgroundFilterVideoEnabledChanged;
            LocalPreview.FrameStateChanged += OnLocalPreviewFrameStateChanged;

            //StreamTodo: enable this only if a special mode e.g. compiler flag 
#if STREAM_AUDIO_BENCHMARK_ENABLED
            _logs.Warning($"Audio benchmark enabled. Waiting for a special video stream to measure audio-video sync. Check {nameof(VideoAudioSyncBenchmark)} summary for more details.");
            _videoAudioSyncBenchmark = new VideoAudioSyncBenchmark(_timeService, _logs);
#endif

            _networkMonitor.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;

            _mainThreadId = Thread.CurrentThread.ManagedThreadId;
            _wasApplicationFocused = Application.isFocused;
        }

        public void Dispose()
        {
            StopScreenShareCapture(notifySfu: false);
            _screenShareController?.Dispose();
            _screenShareController = null;
            StopAsync("Video Client is being disposed", CallLeaveReason.ClientDisconnected).LogIfFailed();

            PublisherVideoTrackIsEnabledChanged -= OnBackgroundFilterVideoEnabledChanged;
            LocalPreview.FrameStateChanged -= OnLocalPreviewFrameStateChanged;
            BackgroundFilterController?.Dispose();
            LocalPreview.Dispose();

            EndMigration(completed: false);
            DisposeSfuWebSocket();

            DisposeSubscriber();
            DisposePublisher();
            _lastSettledCameraOrientation.Clear();

            _tracerManager?.Clear();

            _networkMonitor.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
        }

        //StreamTodo: to make updates more explicit we could make an UpdateService, that we could tell such dependency by constructor and component would self-register for updates
        public void Update()
        {
            UpdateBackgroundFilterApplicationFocus();
            _networkMonitor.Update();
            _sfuWebSocket?.Update();
            _migratingFromSfuWebSocket?.Update();
            _screenShareController?.Update();
            TryPublishScreenShareWhenCaptureIsReady();
            Publisher?.Update();
            ReconcileNativeAudioBookkeepingFromNativeHealth();
            TryExecutePendingNativeAudioCaptureUpdate();
            _migratingFromPublisher?.UpdateDetached();
            Subscriber?.Update();
            UpdateLocalPreview();
            _statsSender.Update();
            _videoAudioSyncBenchmark?.Update();

            //StreamTodo: we could remove this if we'd maintain a collection of tracks and update them directly
            if (ActiveCall != null && ActiveCall.Participants != null)
            {
                foreach (StreamVideoCallParticipant p in ActiveCall.Participants)
                {
                    p.Update();
                }
            }

            TryExecuteSubscribeToTracks();

            TryExecutePendingReconnectRequest();
            TryResumeOnline();
            TryGiveUpReconnectWhileOffline();
        }

        internal void ResetBackgroundSfuHealthClocks()
        {
            ResetBackgroundHealthClock(_sfuWebSocket);
            ResetBackgroundHealthClock(_migratingFromSfuWebSocket);
        }

        internal void EnqueueBackgroundSfuHealthChecks(float monotonicSeconds)
        {
            EnqueueBackgroundHealthCheck(_sfuWebSocket, monotonicSeconds);
            EnqueueBackgroundHealthCheck(_migratingFromSfuWebSocket, monotonicSeconds);
        }

        private static void ResetBackgroundHealthClock(ISfuWebSocket socket)
        {
            if (socket is SfuWebSocket sfuWebSocket)
            {
                sfuWebSocket.ResetBackgroundHealthClock();
            }
        }

        private static void EnqueueBackgroundHealthCheck(ISfuWebSocket socket, float monotonicSeconds)
        {
            if (socket is SfuWebSocket sfuWebSocket)
            {
                sfuWebSocket.TryEnqueueHealthCheck(monotonicSeconds);
            }
        }

        public async Task SendWebRtcStats(SendStatsRequest request, CancellationToken cancellationToken)
        {
            var response = await RpcCallAsync(request, GeneratedAPI.SendStats,
                nameof(GeneratedAPI.SendStats), cancellationToken, response => response.Error,
                postLog: LogWebRTCStats);

            if (ActiveCall == null)
            {
                //Ignore if call ended during this request
#if STREAM_DEBUG_ENABLED
                _logs.Warning("Sending webRTC stats aborted: call ended during the request");
#endif

                return;
            }

            if (response.Error != null)
            {
                // StreamTodo: perhaps failure on stats sending should be silent? This can return "call not found" if call ended before `call.ended` event was received
                // Maybe we can wait 1-2s before displaying the error to cover this case

                _logs.Warning("Sending webRTC stats failed: " + response.Error.Message);
                _logs.ErrorIfDebug("Sending webRTC stats failed: " + response.Error.Message);
            }
        }

        //StreamTodo: solve this dependency better
        public void SetCache(ICache cache) => _cache = cache;

        public async Task Join(JoinCallData joinCallData, CancellationToken cancellationToken)
        {
            if (CallState == CallingState.Leaving)
            {
                _logs.WarningIfDebug($"{nameof(Join)} called while call is leaving. Waiting for leave to complete...");
                await StopAsync();
            }

            if (CallState == CallingState.Joined)
            {
                throw new InvalidOperationException(
                    $"Call is already joined. Please leave the current call before joining a new one.");
            }

            if (CallState == CallingState.Joining)
            {
                throw new InvalidOperationException(
                    $"Joining a `{_joinCallData.Id}` call is in progress. Please cancel the current join operation before joining a new one.");
            }

            // Count join failures per SFU. Once an SFU fails twice, or returns a join error
            // that means it cannot take the call, the next coordinator join carries that SFU
            // in migrating_from so the coordinator assigns a different one.
            var joinFailsPerSfu = new Dictionary<string, int>();
            var seenSfuIds = new List<string>();
            _stopRequestedDuringJoin = false;
            IsJoinInProgress = true;

            try
            {
                for (var attempt = 0; attempt < CallJoinMaxRetries; attempt++)
                {
                    try
                    {
                        _lastJoinCallCredentials = null;
                        StoreJoinCallData(joinCallData);
                        await JoinAttemptAsync(joinCallData, cancellationToken);
                        _joinCallData = _joinCallData.WithoutMigration();
                        return;
                    }
                    catch (Exception exception)
                    {
                        _logs.Warning($"Failed to join call `{joinCallData.Id}`, attempt: {attempt}");

                        if (_stopRequestedDuringJoin ||
                            CallState == CallingState.Leaving ||
                            cancellationToken.IsCancellationRequested)
                        {
                            throw;
                        }

                        if (exception is StreamApiException apiException && apiException.Unrecoverable)
                        {
                            throw;
                        }

                        // Stored data has ring and notify removed once a coordinator join in the attempt succeeded
                        joinCallData = ApplySfuJoinFailure(
                            joinFailsPerSfu,
                            seenSfuIds,
                            CurrentJoinCallData,
                            LastJoinedSfuEdgeName,
                            IsImmediateSfuExclusion(exception));

                        if (attempt == CallJoinMaxRetries - 1)
                        {
                            throw;
                        }

                        //StreamTODO: randomize a bit
                        await JoinRetryDelay(cancellationToken);

                        if (_stopRequestedDuringJoin || CallState == CallingState.Leaving)
                        {
                            throw new OperationCanceledException("Call was left while waiting to retry the join.");
                        }
                    }
                }
            }
            finally
            {
                IsJoinInProgress = false;
            }
        }

        protected virtual Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
            => (DelayProvider ?? Task.Delay)(delay, cancellationToken);

        protected virtual Task JoinAttemptAsync(JoinCallData joinCallData, CancellationToken cancellationToken)
            => DoJoin(joinCallData, cancellationToken);

        protected virtual Task JoinRetryDelay(CancellationToken cancellationToken)
            => DelayAsync(TimeSpan.FromMilliseconds(500), cancellationToken);

        protected virtual string LastJoinedSfuEdgeName => _lastJoinCallCredentials?.Server?.EdgeName;

        protected void StoreJoinCallData(JoinCallData joinCallData)
        {
            _joinCallData = joinCallData;
        }

        internal JoinCallData CurrentJoinCallData => _joinCallData;

        /// <summary>
        /// True for the whole <see cref="Join"/> retry loop, including the delays between attempts
        /// when <see cref="CallState"/> is temporarily restored to its pre-join value.
        /// </summary>
        internal bool IsJoinInProgress { get; private set; }

        internal static JoinCallData ApplySfuJoinFailure(
            IDictionary<string, int> failuresBySfu,
            IList<string> seenSfuIds,
            JoinCallData joinCallData,
            string sfuId,
            bool switchImmediately)
        {
            if (string.IsNullOrEmpty(sfuId))
            {
                return joinCallData;
            }

            failuresBySfu.TryGetValue(sfuId, out var previousFailures);
            var failures = previousFailures + 1;
            failuresBySfu[sfuId] = failures;
            if (!seenSfuIds.Contains(sfuId))
            {
                seenSfuIds.Add(sfuId);
            }

            if (!switchImmediately && failures < SfuFailuresBeforeExclusion)
            {
                return joinCallData;
            }

            return joinCallData.CloneWithMigratingFrom(sfuId, seenSfuIds);
        }

        private static void SeedSeenSfuIds(IList<string> seenSfuIds, JoinCallData joinCallData)
        {
            if (joinCallData.MigratingFromSfuList != null)
            {
                for (var i = 0; i < joinCallData.MigratingFromSfuList.Count; i++)
                {
                    var sfuId = joinCallData.MigratingFromSfuList[i];
                    if (!string.IsNullOrEmpty(sfuId) && !seenSfuIds.Contains(sfuId))
                    {
                        seenSfuIds.Add(sfuId);
                    }
                }
            }

            if (!string.IsNullOrEmpty(joinCallData.MigratingFromSfu) &&
                !seenSfuIds.Contains(joinCallData.MigratingFromSfu))
            {
                seenSfuIds.Add(joinCallData.MigratingFromSfu);
            }
        }

        internal static bool IsImmediateSfuExclusion(Exception exception)
        {
            return exception is SfuJoinException joinError && SfuJoinException.IsJoinErrorCode(joinError.Code);
        }

        internal static bool IsSfuSwitchError(ErrorCode code) => SfuJoinException.IsJoinErrorCode(code);

        internal static JoinCallData WithMigrationSource(JoinCallData data, string currentSfuId)
        {
            if (!string.IsNullOrEmpty(data.MigratingFromSfu) || string.IsNullOrEmpty(currentSfuId))
            {
                return data;
            }

            return data.CloneWithMigratingFromSfu(currentSfuId);
        }

        internal static JoinCallRequestInternalDTO BuildJoinCallRequest(JoinCallData data, string locationHint)
        {
            return new JoinCallRequestInternalDTO
            {
                Create = data.Create,
                Data = data.Create
                    ? new CallRequestInternalDTO
                    {
                        Custom = null,
                        Members = null,
                        SettingsOverride = null,
                        StartsAt = null,
                        Team = null
                    }
                    : null,
                Location = locationHint,
                MembersLimit = 0,
                MigratingFrom = string.IsNullOrEmpty(data.MigratingFromSfu) ? null : data.MigratingFromSfu,
                MigratingFromList = data.MigratingFromSfuList == null || data.MigratingFromSfuList.Count == 0
                    ? null
                    : new List<string>(data.MigratingFromSfuList),
                Notify = data.Notify,
                Ring = data.Ring,
                HintHighScaleLivestreamPublisher = data.HintHighScaleLivestreamPublisher ? true : (bool?)null
            };
        }

        private string CurrentSfuEdgeName
        {
            get
            {
                if (!string.IsNullOrEmpty(LastJoinedSfuEdgeName))
                {
                    return LastJoinedSfuEdgeName;
                }

                return ActiveCall?.Credentials?.Server?.EdgeName;
            }
        }

        //StreamTODO: cancellation token
        public async Task DoJoin(JoinCallData joinCallData, CancellationToken cancellationToken)
        {
            if (CallState == CallingState.Joining)
            {
                _logs.Error($"{nameof(DoJoin)} called while already joining.");
                throw new NotSupportedException("Already joining");

            }

            // Only Join clears this flag. A leave requested before this attempt must stay final.
            if (_stopRequestedDuringJoin || CallState == CallingState.Leaving)
            {
                throw new OperationCanceledException("Call was left before the join attempt started.");
            }

            var prevCallState = CallState;

            StoreJoinCallData(joinCallData);

            CallState = CallingState.Joining;

            if (_joinCallCts != null)
            {
                _logs.ErrorIfDebug("Previous join call CTS was not cleaned up properly. Cancelling it now.");
                _joinCallCts.Cancel();
                _joinCallCts.Dispose();
                _joinCallCts = null;
            }

            if (_activeCallCts != null)
            {
                _logs.ErrorIfDebug("Previous active call CTS was not cleaned up properly. Cancelling it now.");
                _activeCallCts.Cancel();
                _activeCallCts.Dispose();
                _activeCallCts = null;
            }

            var joinCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _joinCallCts = joinCts;
            var joinCallToken = joinCts.Token;
            _pendingIceTrickleRequests.Clear();
            var previousSfuWebSocket = _sfuWebSocket;
            var isMigration = _reconnectStrategy == WebsocketReconnectStrategy.Migrate;
            var isRejoin = _reconnectStrategy == WebsocketReconnectStrategy.Rejoin;
            var isFast = _reconnectStrategy == WebsocketReconnectStrategy.Fast;

            try
            {
                // FAST can reuse healthy signaling and skip the mute resend. Keep any pending
                // retry until we know that this attempt will replace the socket.
                if (!isFast)
                {
                    CancelMuteStateRetry();
                }

                if (isRejoin || isMigration || isFast)
                {
                    CaptureAnnouncedTracksForReconnect();
                }

                if (isMigration)
                {
                    joinCallData = WithMigrationSource(joinCallData, CurrentSfuEdgeName);
                    StoreJoinCallData(joinCallData);
                }

                var callCid = joinCallData.Type + ":" + joinCallData.Id;

                // Call can exist without credentials because it can be added via call.created event.
                // A set migrating_from must still reach the coordinator. Cached credentials would
                // otherwise connect to the SFU that just failed, and the exclusion would never be sent.
                var callCredentialsExists = _cache.Calls.TryGet(callCid, out var call) && call.Credentials != null;
                var excludingSfu = !string.IsNullOrEmpty(joinCallData.MigratingFromSfu);

                if (!callCredentialsExists || isRejoin || isMigration || excludingSfu)
                {
                    try
                    {
                        _logs.WarningIfDebug($"{nameof(DoJoin)} - Execute join call API request.");
                        call = await ExecuteJoinRequest(joinCallData, joinCallToken);

                        // Ring and notify are one-time actions. Join retries and recoveries must not repeat them.
                        joinCallData = joinCallData.WithoutRingAndNotify();
                        StoreJoinCallData(joinCallData);

                        joinCallToken.ThrowIfCancellationRequested();
                        if (_stopRequestedDuringJoin ||
                            CallState == CallingState.Leaving ||
                            CallState == CallingState.Left)
                        {
                            throw new OperationCanceledException(joinCallToken);
                        }

                        _lastJoinCallCredentials = call.Credentials;
                    }
                    catch (Exception e)
                    {
                        _logs.ExceptionIfDebug(e);
                        var stoppedBeforeCredentials = _stopRequestedDuringJoin ||
                                                       CallState == CallingState.Leaving ||
                                                       CallState == CallingState.Left;
                        if (!stoppedBeforeCredentials && CallState != CallingState.Offline)
                        {
                            CallState = prevCallState;
                        }

                        throw;
                    }
                }
                else
                {
                    // The coordinator request is skipped, but this attempt still uses that SFU.
                    // The id has to be remembered or the next failure cannot be counted.
                    _lastJoinCallCredentials = call.Credentials;
                    _logs.WarningIfDebug(
                        $"{nameof(DoJoin)} - Skipped join call request: callExists: {callCredentialsExists}, isRejoin: {isRejoin}, isMigration: {isMigration}");
                }

                if (ActiveCall != null && !ReferenceEquals(ActiveCall, call))
                {
                    ActiveCall.DetachBackgroundFilterEvents();
                }

                ActiveCall = call;
                ActiveCall.AttachBackgroundFilterEvents();
                EnsureCallHasJoinCredentials(ActiveCall);
                _tracerManager.SetEnabled(ActiveCall.IsRtcTracingEnabled);

                _httpClient = _httpClientFactory(ActiveCall);

                var isWsHealthy = previousSfuWebSocket?.IsHealthy == true && _subscriberSignaling?.IsCancellationRequested != true;
                var startNewSfuWsSession = isRejoin || isMigration || !isWsHealthy;

                // FAST is a socket replacement, never a peer replacement.
                if (isFast)
                {
                    ValidateFastReconnect(checkDeadline: true);
                }
                var startNewPeerConnections = !isFast && (isRejoin || isMigration || !ArePeerConnectionsHealthy());

                var previousSessionId = !string.IsNullOrEmpty(_lastJoinedSessionId)
                    ? _lastJoinedSessionId
                    : SessionId.ToString();

                // a new session_id is necessary for the REJOIN strategy.
                // we use the previous session_id if available
                if (isRejoin || (!isFast && SessionId.IsEmpty))
                {
                    _logs.WarningIfDebug($"{nameof(DoJoin)} - Regenerate session ID. {nameof(isRejoin)}:{isRejoin}, SessionID is empty: {SessionId.IsEmpty}");
                    SessionId.Regenerate();
                }

                var needsPostJoinSubscriptionSync = false;

                if (startNewSfuWsSession)
                {
                    if (isFast)
                    {
                        CancelMuteStateRetry();
                    }

                    _logs.WarningIfDebug($"{nameof(DoJoin)} - Create new SFU Session");
                    CreateNewSfuWebSocket(out previousSfuWebSocket);

                    var sfuUrl = call.Credentials.Server.Url;
                    var sfuToken = call.Credentials.Token;
                    var iceServers = call.Credentials.IceServers;

                    SfuHost = sfuUrl.Replace("https://", "").Replace("/twirp", "");
                    var sessionNumber = _sessionCounter + 1;
                    _sfuTracer = _tracerManager.GetTracer($"{sessionNumber}-{SfuHost}");
                    _sfuWebSocket.SetTracer(_sfuTracer);
                    _publisherTracer = _tracerManager.GetTracer($"{sessionNumber}-pub");
                    _subscriberTracer = _tracerManager.GetTracer($"{sessionNumber}-sub");
                    _sessionCounter++;

                    if (startNewPeerConnections)
                    {
                        _logs.WarningIfDebug($"{nameof(DoJoin)} - Create new Publisher and Subscriber");
                        
                        // Announced tracks were captured before requesting replacement credentials.
                        CreatePublisher(call.Credentials.IceServers);
                        CreateSubscriber(call.Credentials.IceServers);
                    }
                    else
                    {
                        _logs.WarningIfDebug($"{nameof(DoJoin)} - Don't create new Publisher and Subscriber. Both exist: {(Subscriber != null)}, {(Publisher != null)}");
                    }
                    // else: FAST with unhealthy WS - keep existing Publisher/Subscriber.
                    // No need to update SfuClient reference because Publisher/Subscriber hold a reference to RtcSession
                    // (which implements ISfuClient), and RtcSession internally manages the _sfuWebSocket.

                    // We don't set initial offer as local. Later on we set generated answer as a local
                    var subscriberOffer = await Subscriber.CreateOfferAsync(joinCallToken);
                    joinCallToken.ThrowIfCancellationRequested();
                    var publisherOffer = await Publisher.CreateOfferAsync(joinCallToken);
                    joinCallToken.ThrowIfCancellationRequested();

                    _sfuWebSocket.InitNewSession(SessionId.ToString(), sfuUrl, sfuToken, subscriberOffer.sdp, publisherOffer.sdp);

                    var reconnectDetails = new ReconnectDetails
                    {
                        Strategy = _reconnectStrategy,
                        ReconnectAttempt = (uint)_reconnectAttempts,
                        FromSfuId = joinCallData.MigratingFromSfu,
                        PreviousSessionId = isRejoin ? previousSessionId : string.Empty,
                        Reason = _reconnectReason ?? string.Empty,
                    };

                    var announcedTracks = GetAnnouncedTracksForReconnect();
                    if (announcedTracks.Count > 0)
                    {
#if STREAM_DEBUG_ENABLED
                        _logs.WarningIfDebug("DoJoin - announcedTracks " + string.Join(", ", announcedTracks.Select(t => t.TrackType.ToString())));
#endif
                        reconnectDetails.AnnouncedTracks.AddRange(announcedTracks);
                    }

                    var desiredTracks = GetDesiredTracksDetails();
                    if (desiredTracks.Count > 0)
                    {
                        reconnectDetails.Subscriptions.AddRange(desiredTracks);
                    }

                    var joinRequest = new SfuConnectRequest
                    {
                        ReconnectDetails = reconnectDetails
                    };

                    _logs.WarningIfDebug($"{nameof(DoJoin)} - SFU Sending join request");
                    ActiveCall.PrepareForSfuJoin();
                    if (isFast)
                    {
                        ValidateFastReconnect(checkDeadline: true);
                        if (Subscriber.HasReceivedRemoteDescription)
                        {
                            // Arm offer tracking before connect because JoinResponse and
                            // SubscriberOffer can arrive in the same socket drain.
                            _fastSubscriber.ExpectOffer();
                        }
                    }
                    var joinResponse = await ConnectSfuWithTimeoutAsync(joinRequest, joinCallToken);
                    if (isFast)
                    {
                        ValidateFastReconnect();
                    }
                    
                    //StreamTODO: if we try to rejoin a call with no other participants we'll get error from SFU not call FOUND
                    // What should we do then?

                    if (ActiveCall == null)
                    {
                        throw new Exception("ActiveCall should never be null here.");
                    }

                    if (joinResponse == null)
                    {
                        throw new Exception("joinResponse was null");
                    }

                    if (isFast && !joinResponse.Reconnected)
                    {
                        throw new FastReconnectRejectedException(
                            "Fast reconnect was rejected by the SFU (reconnected=false).");
                    }

                    if (isFast)
                    {
                        _fastSubscriber.StartOfferTimer(this);
                    }
                    
                    // OnSfuJoinResponse applies this roster before the socket queue continues, so a
                    // DominantSpeakerChanged in the same drain is not overwritten by the join snapshot.
                    TryAssignAllPendingTracks();
                    _logs.WarningIfDebug($"{nameof(DoJoin)} - SFU Sending join response received. startNewPeerConnections: {startNewPeerConnections}");

                    _fastReconnectDeadlineSeconds = joinResponse.FastReconnectDeadlineSeconds;

                    using var postJoinCts = CancellationTokenSource.CreateLinkedTokenSource(joinCallToken);
                    _postJoinSfuDisconnectCts = postJoinCts;
                    try
                    {
                        if (startNewPeerConnections)
                        {
                            _logs.WarningIfDebug($"{nameof(DoJoin)} - startNewPeerConnections, _publisherAudioTrackIsEnabled: {_publisherAudioTrackIsEnabled}, _publisherVideoTrackIsEnabled: {_publisherVideoTrackIsEnabled}");
                            // Only init publisher tracks for new Publisher

                            await Publisher.InitPublisherTracksAsync();
                            RepublishScreenShareIfStillCapturing();
                            await NotifyCurrentMuteStatesAsync(postJoinCts.Token);

                            // Handle tracks subscriptions for already present participants
                            foreach (var participant in ActiveCall.Participants)
                            {
                                if (!participant.IsLocalParticipant)
                                {
                                    NotifyParticipantJoined(participant.SessionId);
                                }
                            }

                            QueueTracksSubscriptionRequest();
                        }
                        else
                        {
                            // FAST keeps the publisher. A mute that failed while the previous socket was
                            // closing is not on this socket, and the SFU keeps the last mute it applied.
                            await NotifyCurrentMuteStatesAsync(postJoinCts.Token);
                            needsPostJoinSubscriptionSync = true;
                        }
                    }
                    catch (OperationCanceledException) when (postJoinCts.IsCancellationRequested &&
                                                             !joinCallToken.IsCancellationRequested)
                    {
                        throw new Exception("SFU WebSocket disconnected before the join completed");
                    }
                    finally
                    {
                        if (ReferenceEquals(_postJoinSfuDisconnectCts, postJoinCts))
                        {
                            _postJoinSfuDisconnectCts = null;
                        }
                    }
                }
                else
                {
                    _logs.WarningIfDebug($"{nameof(DoJoin)} - Reuse SFU Session");
                }

                // OnSfuWebSocketDisconnected ignores a disconnect while Joining, and nothing monitors a
                // disconnected socket, so a join that lost signaling must fail here to be retried.
                if (!_sfuWebSocket.IsHealthy)
                {
                    throw new Exception("SFU WebSocket disconnected before the join completed");
                }

                joinCallToken.ThrowIfCancellationRequested();
                if (_stopRequestedDuringJoin || CallState == CallingState.Offline ||
                    CallState == CallingState.Leaving ||
                    CallState == CallingState.Left)
                {
                    throw new OperationCanceledException(joinCallToken);
                }

                if (isFast)
                {
                    ValidateFastReconnect();
                }
                if (!isMigration)
                {
                    // in MIGRATION, `JOINED` state is set in `this.reconnectMigrate()`
                    CallState = CallingState.Joined;
                }

                // Following JS: For FAST reconnect, always call RestartIce (after updating SfuClient if needed).
                // The SFU automatically issues an ICE restart on the subscriber, we don't have to do it ourselves.
                if (isFast)
                {
                    ValidateFastReconnect();
                    _logs.WarningIfDebug($"{nameof(DoJoin)} - Restart ICE");
                    await Publisher.RestartIce(); //StreamTODO: cancellation token
                    joinCallToken.ThrowIfCancellationRequested();
                    ValidateFastReconnect();
                    await WaitForFastSubscriberAsync();

                    // FAST keeps the publisher and skips InitPublisherTracksAsync, so nothing else creates a missing track.
                    // After RestartIce, because a negotiation in progress would defer the ICE restart out of DoJoin.
                    TryCreateMissingPublisherTracks(audio: true, video: true);
                    RepublishScreenShareIfStillCapturing();
                }

                if (needsPostJoinSubscriptionSync)
                {
                    ReconcileRemoteVideoSubscriptions();
                    TryReattachDetachedVideoTracks();
                    QueueTracksSubscriptionRequest();
                }

                if (!isRejoin && !isFast && !isMigration)
                {
                    // TODO: send sendConnectionTime   
                }

                if (previousSfuWebSocket != null && previousSfuWebSocket != _sfuWebSocket)
                {
                    var closeReason = isRejoin
                        ? "Closing WS after rejoin"
                        : "Closing unhealthy WS after reconnect";

                    _logs.WarningIfDebug($"{nameof(DoJoin)} - Close previous SFU WS - " + closeReason);
                    ClosePreviousSfuWebSocketAsync(previousSfuWebSocket, closeReason, sendLeaveCallRequest: !isFast)
                        .LogIfFailed();
                }

                // An excluded SFU applies to this join only, or every later recovery would keep avoiding it.
                // MIGRATE keeps it until the migration completes, so a fallback REJOIN still avoids the old SFU.
                if (!isMigration)
                {
                    StoreJoinCallData(_joinCallData.WithoutMigration());
                    _reconnectAnnouncedTracks.Clear();
                }

                _lastJoinedSessionId = SessionId.ToString();

                if (UseNativeAudioBindings)
                {
                    //StreamTODO: Either use UseNativeAudioBindings const or STREAM_NATIVE_AUDIO flag but not both. Once we replace the webRTC package we could remove STREAM_NATIVE_AUDIO
#if STREAM_NATIVE_AUDIO
                    // iOS VPIO requires PlayAndRecord before the audio unit opens (no automatic retry on '!rec').
                    EnsureIOSAudioSessionReadyForVPIO($"{nameof(DoJoin)} StartAudioPlayback");

                    WebRTC.StartAudioPlayback(AudioOutputSampleRate);
                    NoteNativeAudioPlaybackOpened();
#endif
                }

                _logs.Info($"{nameof(DoJoin)} - Joined call: {call.Cid}, Call State: {CallState}");
            }
            catch (Exception e)
            {
                _logs.Error($"{nameof(DoJoin)} failed with exception: {e.Message}");
                _logs.Exception(e);

                var stoppedDuringJoin = _joinCallCts != joinCts || _stopRequestedDuringJoin ||
                                        CallState == CallingState.Leaving ||
                                        CallState == CallingState.Left;

                if (!stoppedDuringJoin && CallState != CallingState.Offline)
                {
                    CallState = prevCallState;
                }
                
                try
                {
                    if (!stoppedDuringJoin)
                    {
                        if (isFast && _requiredRecovery == WebsocketReconnectStrategy.Migrate &&
                            _sfuWebSocket?.IsHealthy == true)
                        {
                            // GoAway needs the active socket for ParticipantMigrationComplete.
                            if (previousSfuWebSocket != _sfuWebSocket)
                            {
                                await ClosePreviousSfuWebSocketAsync(previousSfuWebSocket,
                                    "Migrating after FAST", sendLeaveCallRequest: false);
                            }
                        }
                        else if (_reconnectGuard.IsReconnecting)
                        {
                            await ClearFailedReconnectAttemptAsync(previousSfuWebSocket, sendLeaveCallRequest: !isFast);
                        }
                        else
                        {
                            await ClearSessionAsync();
                        }
                    }
                }
                catch (Exception cleanupEx)
                {
                    _logs.Warning($"{nameof(DoJoin)} session cleanup after failure encountered an error: {cleanupEx.Message}");
                }

                throw;
            }
            finally
            {
                if (_joinCallCts == joinCts)
                {
                    _joinCallCts = null;
                }
                joinCts.Dispose();
            }
        }

        protected virtual async Task<JoinResponse> ConnectSfuWithTimeoutAsync(
            SfuConnectRequest joinRequest,
            CancellationToken cancellationToken)
        {
            if (SfuJoinTimeoutSeconds <= 0)
            {
                return await _sfuWebSocket.ConnectAsync(joinRequest, cancellationToken);
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var connectTask = _sfuWebSocket.ConnectAsync(joinRequest, timeoutCts.Token);
            if (connectTask.IsCompleted)
            {
                delayCts.Cancel();
                return await connectTask;
            }

            var timeoutTask = DelayAsync(TimeSpan.FromSeconds(SfuJoinTimeoutSeconds), delayCts.Token);
            var completedTask = await Task.WhenAny(connectTask, timeoutTask);
            if (completedTask == connectTask)
            {
                delayCts.Cancel();
                return await connectTask;
            }

            timeoutCts.Cancel();
            try
            {
                // The join can complete after the timer fires but before this method resumes.
                var joinResponse = await connectTask;
                if (!cancellationToken.IsCancellationRequested)
                {
                    return joinResponse;
                }
            }
            catch (OperationCanceledException)
            {
            }

            cancellationToken.ThrowIfCancellationRequested();
            throw new TimeoutException($"SFU join timed out after {SfuJoinTimeoutSeconds:0.##}s.");
        }

        internal sealed class FastReconnectRejectedException : Exception
        {
            public FastReconnectRejectedException(string message)
                : base(message)
            {
            }
        }

        // One per FAST attempt. ExpectOffer arms the wait before connect so an offer drained
        // with JoinResponse is observed; StartOfferTimer starts the five-second budget after
        // JoinResponse if no offer arrived yet. A reused healthy socket has no required offer.
        private sealed class FastSubscriberRecovery : IDisposable
        {
            private CancellationTokenSource _timeout;
            private TaskCompletionSource<bool> _ready;
            private int _negotiations;
            private bool _awaitingOffer;
            private bool _disposed;

            public Task Ready => _ready?.Task ?? Task.CompletedTask;

            public void ExpectOffer()
            {
                if (_disposed)
                {
                    return;
                }

                _awaitingOffer = true;
                _ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            public void StartOfferTimer(RtcSession session)
            {
                if (_disposed || !_awaitingOffer || _timeout != null)
                {
                    return;
                }

                _timeout = new CancellationTokenSource();
                WaitForTimeoutAsync(session, _timeout.Token).LogIfFailed();
            }

            private async Task WaitForTimeoutAsync(RtcSession session, CancellationToken token)
            {
                try
                {
                    await session.DelayAsync(TimeSpan.FromSeconds(5), token);
                    if (!token.IsCancellationRequested && session._fastSubscriber == this)
                    {
                        session.RequireRecovery(WebsocketReconnectStrategy.Rejoin);
                        if (session.CallState == CallingState.Joined)
                        {
                            session.CallState = CallingState.Reconnecting;
                        }
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            }

            public void BeginNegotiation()
            {
                if (_disposed)
                {
                    return;
                }

                _awaitingOffer = false;
                _timeout?.Cancel();
                if (_ready == null || _ready.Task.IsCompleted)
                {
                    _ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                }
                _negotiations++;
            }

            public void EndNegotiation()
            {
                if (_disposed)
                {
                    return;
                }

                if (--_negotiations == 0)
                {
                    _ready.TrySetResult(true);
                }
            }

            public void Dispose()
            {
                _disposed = true;
                _awaitingOffer = false;
                _timeout?.Cancel();
                _timeout?.Dispose();
                _timeout = null;
                _ready?.TrySetCanceled();
            }
        }

        private async Task WaitForFastSubscriberAsync()
        {
            // A second offer can arrive before the first answer's continuation resumes.
            while (_fastSubscriber.Ready.Status != TaskStatus.RanToCompletion)
            {
                await _fastSubscriber.Ready;
            }
            ValidateFastReconnect();
            if (_sfuWebSocket?.IsHealthy != true)
            {
                throw new InvalidOperationException("SFU disconnected during FAST recovery.");
            }
        }

        //StreamTODO: move
        protected virtual async Task<StreamCall> ExecuteJoinRequest(JoinCallData data, CancellationToken cancellationToken)
        {
            // StreamTodo: check state if we don't have an active session already
            var locationHint = await _lowLevelClient.GetLocationHintAsync(cancellationToken);

            //StreamTodo: move this logic to call.Join, this way user can create call object and join later on 

            // StreamTodo: expose params
            var joinCallRequest = BuildJoinCallRequest(data, locationHint);

            var joinCallResponse
                = await _lowLevelClient.InternalVideoClientApi.JoinCallAsync(
                    data.Type,
                    data.Id,
                    joinCallRequest,
                    cancellationToken);
            if (joinCallResponse == null)
            {
                throw new InvalidOperationException(
                    $"Join call API returned an empty response for `{data.Type}:{data.Id}`.");
            }

            var streamCall = _cache.TryCreateOrUpdate(joinCallResponse);
            if (streamCall == null)
            {
                throw new InvalidOperationException(
                    $"Join call API response could not be applied for `{data.Type}:{data.Id}`.");
            }

            //StreamTODO: add ring accept logic. Check JS doJoinRequest

            return streamCall;
        }

        private static void EnsureCallHasJoinCredentials(StreamCall call)
        {
            if (call == null)
            {
                throw new InvalidOperationException("Join call response did not contain call data.");
            }

            var credentials = call.Credentials;
            if (credentials == null || string.IsNullOrEmpty(credentials.Token))
            {
                throw new InvalidOperationException(
                    $"Join call response for `{call.Cid}` is missing credentials or token.");
            }

            var server = credentials.Server;
            if (server == null || string.IsNullOrEmpty(server.Url))
            {
                throw new InvalidOperationException(
                    $"Join call response for `{call.Cid}` is missing SFU server URL.");
            }
        }

        public Task StopAsync(string reason = "", CallLeaveReason leaveReason = CallLeaveReason.Unknown)
            => StopAsync(reason, FinalStatsOnLeaveTimeoutMs, leaveReason);

        /// <param name="finalStatsTimeoutMs">How long sending final stats may delay the leave request.</param>
        internal Task StopAsync(string reason, int finalStatsTimeoutMs,
            CallLeaveReason leaveReason = CallLeaveReason.Unknown)
        {
            StopScreenShareCapture(notifySfu: false);
            ResetIosAudioSessionOwnership();
            if (UseNativeAudioBindings)
            {
#if STREAM_NATIVE_AUDIO
                // iOS order: stop playback + capture (closes the duplex VPIO unit),
                // THEN deactivate AVAudioSession. Reverse order returns IsBusy.
                WebRTC.StopAudioPlayback();
                NoteNativeAudioPlaybackClosed();

#if UNITY_IOS && !UNITY_EDITOR
                if (Publisher?.PublisherAudioTrack != null)
                {
                    Publisher.PublisherAudioTrack.StopLocalAudioCapture();
                }

                if (_migratingFromPublisher?.PublisherAudioTrack != null)
                {
                    _migratingFromPublisher.PublisherAudioTrack.StopLocalAudioCapture();
                }

                Libs.iOSAudioManagers.IOSAudioManager.DeconfigureAudioSession();
#endif
#endif
            }

            _stopRequestedDuringJoin = true;
            ResetNativeAudioCaptureState();
            _fastSubscriber?.Dispose();
            _subscriberSignaling?.Cancel();
            _requiredRecovery = WebsocketReconnectStrategy.Unspecified;
            _pendingReconnectRequest = null;
            _resumeOnlineRequested = false;

            if (CallState == CallingState.Leaving || CallState == CallingState.Left)
            {
                _logs.WarningIfDebug($"{nameof(StopAsync)} ignored because call is in state: " + CallState);
                return _ongoingStopTask ?? Task.CompletedTask;
            }

            _pendingLeaveReason = leaveReason;
            CallState = CallingState.Leaving;
            _logs.InfoIfDebug("Leaving the call - cleanup session");

            _ongoingStopTask = StopInternalAsync(reason, finalStatsTimeoutMs);
            return _ongoingStopTask;
        }

        private async Task StopInternalAsync(string reason, int finalStatsTimeoutMs)
        {
            try
            {
                if (_joinCallCts != null)
                {
                    _joinCallCts.Cancel();
                }

                if (_activeCallCts != null)
                {
                    _activeCallCts.Cancel();
                }

                CancelMuteStateRetry();
                _migrationCompleteTcs?.TrySetCanceled();

                if (ActiveCall != null)
                {
                    _logs.Info("Leaving active call with Cid: " + ActiveCall.Cid);
                    try
                    {
                        // Trace leave call before leaving the call. Otherwise, stats are not send because SFU WS disconnects
                        _sfuTracer?.Trace(PeerConnectionTraceKey.LeaveCall, new { SessionId = SessionId.ToString(), Reason = reason });

                        if (_statsSender != null) // This was null in tests
                        {
                            var sendStatsCancellationToken = new CancellationTokenSource();
                            sendStatsCancellationToken.CancelAfter(finalStatsTimeoutMs);
                            using (new TimeLogScope("Sending final stats on leave", _logs.Info))
                            {
                                await _statsSender.SendFinalStatsAsync(sendStatsCancellationToken.Token);
                            }
                        }
                    }
                    catch (HttpRequestException httpEx)
                    {
                        _logs.Info($"Network unavailable during final stats send: {httpEx.Message}");
                    }
                    catch (OperationCanceledException)
                    {
                        _logs.Info("Final stats send timed out.");
                    }
                    catch (Exception e)
                    {
                        _logs.Warning($"Failed to send final stats on leave: {e.Message}");
                    }
                }

                await ClearSessionAsync();

                if (_sfuWebSocket != null)
                {
                    using (new TimeLogScope("Sending leave call request & disconnect", _logs.Info))
                    {
                        await _sfuWebSocket.DisconnectAsync(WebSocketCloseStatus.NormalClosure, reason);
                    }
                }

#if STREAM_DEBUG_ENABLED
                _videoAudioSyncBenchmark?.Finish();
#endif
            }
            finally
            {
                var leavingCall = ActiveCall;
                var leaveReason = _pendingLeaveReason;
                _pendingLeaveReason = CallLeaveReason.Unknown;

                // Clear all session state and detach filters BEFORE transitioning to Left and raising CallLeft,
                // so a CallLeft subscriber can synchronously start a re-entrant JoinCallAsync.
                _rejoinAttemptTimes.Clear();
                _reconnectAnnouncedTracks.Clear();
                ResetReconnectState();

                if (leavingCall != null)
                {
                    if (leavingCall.Participants != null)
                    {
                        foreach (StreamVideoCallParticipant participant in leavingCall.Participants)
                        {
                            participant.ReleaseMediaBindings();
                        }
                    }

                    leavingCall.DetachBackgroundFilterEvents();
                    leavingCall.ResetSessionStateForLeave();
                    ActiveCall = null;
                }

                BackgroundFilterController?.SetFilter(null);

                CallState = CallingState.Left;
                if (leavingCall != null)
                {
                    CallLeft?.Invoke(leavingCall, leaveReason);
                }
            }
        }

        public void UpdateRequestedVideoResolution(string participantSessionId, VideoResolution videoResolution)
        {
            _videoResolutionByParticipantSessionId[participantSessionId] = videoResolution;
            QueueTracksSubscriptionRequest();
        }

        public IncomingVideoPreference GetIncomingVideoPreference(string participantSessionId)
            => _remoteVideoSubscriptionSelector.GetPreference(participantSessionId);

        public void UpdateIncomingVideoPreference(string participantSessionId, IncomingVideoPreference preference)
        {
            ThrowIfNotMainThread(nameof(IStreamVideoCallParticipant.SetIncomingVideoPreference));
            _remoteVideoSubscriptionSelector.SetPreference(participantSessionId, preference);
            ReconcileRemoteVideoSubscriptions();
            TryReattachDetachedVideoTracks();
            QueueTracksSubscriptionRequest();
        }

        internal bool ShouldSubscribeToRemoteVideo(IStreamVideoCallParticipant participant)
            => participant != null && !participant.IsLocalParticipant && ShouldSubscribeToVideoTrack(participant);

        public void UpdateIncomingAudioRequested(string participantSessionId, bool isRequested)
        {
            _incomingAudioRequestedByParticipantSessionId[participantSessionId] = isRequested;
            QueueTracksSubscriptionRequest();
        }

        public void NotifyParticipantJoined(string participantSessionId)
        {
            if (ActiveCall == null || string.IsNullOrEmpty(participantSessionId))
            {
                return;
            }

            const bool requestAudio = true; // No limit by default
            _incomingAudioRequestedByParticipantSessionId.TryAdd(participantSessionId, requestAudio);
        }

        public void NotifyParticipantLeft(string participantSessionId)
        {
            if (!string.IsNullOrEmpty(participantSessionId))
            {
                _videoResolutionByParticipantSessionId.Remove(participantSessionId);
                _remoteVideoSubscriptionSelector.RemoveParticipant(participantSessionId);
                _detachedLiveVideoBySessionId.Remove(participantSessionId);
                _incomingAudioRequestedByParticipantSessionId.Remove(participantSessionId);
            }

            ReconcileRemoteVideoSubscriptions();
            TryReattachDetachedVideoTracks();
            QueueTracksSubscriptionRequest();
        }

        public void SetAudioRecordingDevice(MicrophoneDeviceInfo device)
        {
            _logs.WarningIfDebug("RtcSession.SetAudioRecordingDevice device: " + device);
            _activeAudioRecordingDevice = device;
            UpdateAudioRecording();
        }

        /// <summary>
        /// Set Publisher Audio track enabled/disabled, if track is available, or store the preference for when track becomes available
        /// </summary>
        public void TrySetPublisherAudioTrackEnabled(bool isEnabled) => PublisherAudioTrackIsEnabled = isEnabled;

        /// <summary>
        /// Creates the publisher audio track when the microphone is enabled but the joined call has no track.
        /// </summary>
        internal void TryCreateMissingPublisherAudioTrack()
            => TryCreateMissingPublisherTracks(audio: true, video: false);

        public void TryRestartAudioRecording() => UpdateAudioRecording(force: true);

        public void TryRestartAudioPlayback()
        {
            if (UseNativeAudioBindings)
            {
#if STREAM_NATIVE_AUDIO
                WebRTC.StopAudioPlayback();
                NoteNativeAudioPlaybackClosed();
                EnsureIOSAudioSessionReadyForVPIO(nameof(TryRestartAudioPlayback));
                WebRTC.StartAudioPlayback(AudioOutputSampleRate);
                NoteNativeAudioPlaybackOpened();
#endif
            }
        }

        internal enum NativeAudioRecoveryState
        {
            Idle = 0,
            Interrupted = 1,
            PendingForeground = 2,
            Rebuilding = 3,
            Verifying = 4,
            RetryScheduled = 5,
            Recovered = 6,
            Failed = 7,
        }

        internal readonly struct NativeAudioRecoveryStatus
        {
            public const byte DirectionPlayback = 1 << 0;
            public const byte DirectionCapture = 1 << 1;

            // Matches unity::webrtc::AudioRecoveryFailureReason in the WebRTC fork.
            public const int FailureReasonActivationDenied = 7;
            public const int FailureReasonPermissionDenied = 8;
            public const int FailureReasonRetriesExhausted = 14;

            public NativeAudioRecoveryStatus(
                ulong ownerGeneration,
                ulong interruptionSequence,
                ulong desiredStateRevision,
                NativeAudioRecoveryState state,
                int failureReason,
                byte verifiedDirections,
                byte requestedDirections,
                byte attemptsUsed,
                bool completedInBackground,
                ulong playoutDelta,
                ulong captureDelta,
                ulong lastTransitionElapsedMs)
            {
                OwnerGeneration = ownerGeneration;
                InterruptionSequence = interruptionSequence;
                DesiredStateRevision = desiredStateRevision;
                State = state;
                FailureReason = failureReason;
                VerifiedDirections = verifiedDirections;
                RequestedDirections = requestedDirections;
                AttemptsUsed = attemptsUsed;
                CompletedInBackground = completedInBackground;
                PlayoutDelta = playoutDelta;
                CaptureDelta = captureDelta;
                LastTransitionElapsedMs = lastTransitionElapsedMs;
            }

            public ulong OwnerGeneration { get; }
            public ulong InterruptionSequence { get; }
            public ulong DesiredStateRevision { get; }
            public NativeAudioRecoveryState State { get; }
            public int FailureReason { get; }
            public byte VerifiedDirections { get; }
            public byte RequestedDirections { get; }
            public byte AttemptsUsed { get; }
            public bool CompletedInBackground { get; }
            public ulong PlayoutDelta { get; }
            public ulong CaptureDelta { get; }
            public ulong LastTransitionElapsedMs { get; }

            public bool IsInFlight =>
                State == NativeAudioRecoveryState.Rebuilding ||
                State == NativeAudioRecoveryState.Verifying ||
                State == NativeAudioRecoveryState.RetryScheduled;

            public bool IsInterrupted => State == NativeAudioRecoveryState.Interrupted;

            public bool IsRecovered => State == NativeAudioRecoveryState.Recovered;

            public bool NeedsForegroundFallback =>
                State == NativeAudioRecoveryState.PendingForeground ||
                (State == NativeAudioRecoveryState.Failed && FailureReason != FailureReasonPermissionDenied);

            public bool HasAllRequestedDirectionsVerified =>
                (VerifiedDirections & RequestedDirections) == RequestedDirections;
        }

        internal enum AudioDeviceResumeStep
        {
            StopCapture,
            ConfigureIosSession,
            StartCapture,
            StopPlayback,
            StartPlayback,
            ApplyPlaybackState
        }

        /// <summary>
        /// Steps from the latest <see cref="RestartAudioDevicesAfterResume()"/> call.
        /// Editor tests read this. The player also performs the steps on the native devices.
        /// </summary>
        internal IReadOnlyList<AudioDeviceResumeStep> LastAudioResumeActions => _audioResumeSteps;

        /// <summary>
        /// Restarts the open playback device and any published microphone without changing
        /// user mute or suspension flags, or sending a mute request.
        /// </summary>
        internal virtual void RestartAudioDevicesAfterResume()
            => RestartAudioDevicesAfterResume(UseNativeAudioBindings, Libs.iOSAudioManagers.IOSAudioManager.IsSupported);

        /// <summary>
        /// <paramref name="nativeAudioInUse"/> is <see cref="UseNativeAudioBindings"/> on the player.
        /// Editor tests pass true because that const is false in the Editor, where the native
        /// calls are not compiled. The native stop and start run only when the const is true.
        /// </summary>
        internal void RestartAudioDevicesAfterResume(bool nativeAudioInUse, bool isIos)
        {
            _audioResumeSteps.Clear();
            if (!nativeAudioInUse)
            {
                return;
            }

            var restartCapture = HasPublisherAudioTrackForResume()
                && IsPublisherAudioPublished
                && _activeAudioRecordingDevice.IsValid;
            // A rejoin can be in Joining with playback still open from the previous join.
            var restartPlayback = HasNativePlaybackForThisCall();

            // On iOS StopAudioPlayback closes the shared duplex unit and detaches its capture
            // target. Reattach the microphone only after playback has reopened that unit.
            var attachAfterPlayback = isIos && restartPlayback && restartCapture;
            if (restartCapture)
            {
                _audioResumeSteps.Add(AudioDeviceResumeStep.StopCapture);
                if (!attachAfterPlayback)
                {
                    _audioResumeSteps.Add(AudioDeviceResumeStep.ConfigureIosSession);
                    _audioResumeSteps.Add(AudioDeviceResumeStep.StartCapture);
                }
            }

            if (restartPlayback)
            {
                _audioResumeSteps.Add(AudioDeviceResumeStep.StopPlayback);
                _audioResumeSteps.Add(AudioDeviceResumeStep.ConfigureIosSession);
                _audioResumeSteps.Add(AudioDeviceResumeStep.StartPlayback);
                if (attachAfterPlayback)
                {
                    _audioResumeSteps.Add(AudioDeviceResumeStep.StartCapture);
                }
                _audioResumeSteps.Add(AudioDeviceResumeStep.ApplyPlaybackState);
            }

            if (UseNativeAudioBindings)
            {
                if (_audioResumeSteps.Count > 0)
                {
                    ApplyAudioResumeSteps();
                }

                NoteNativeAudioCaptureStateAfterResume(restartCapture);
            }
            else if (NativeAudioCaptureHandlerForTests != null)
            {
                NoteNativeAudioCaptureStateAfterResume(restartCapture);
            }
        }

        /// <summary>
        /// Tests override this. <see cref="AudioStreamTrack"/> needs the native audio device.
        /// </summary>
        protected virtual bool HasPublisherAudioTrackForResume() => HasPublisherAudioTrack;

        /// <summary>
        /// During an SFU migration the new publisher creates its track only after joining the new SFU,
        /// so until then the migrating publisher's track is the one capturing.
        /// </summary>
        private AudioStreamTrack ResumeAudioTrack
            => Publisher?.PublisherAudioTrack ?? _migratingFromPublisher?.PublisherAudioTrack;

        /// <summary>
        /// True while native playback or native microphone capture for the current call is active.
        /// </summary>
        internal bool HasActiveNativeAudio =>
            IsNativeAudioPlaybackExpected || IsNativeAudioCaptureExpected;

        internal bool IsNativeAudioPlaybackExpected =>
            HasNativePlaybackForThisCall() && !_audioPlaybackSuspended;

        internal bool IsNativeAudioCaptureExpected =>
            HasPublisherAudioTrackForResume()
            && IsPublisherAudioPublished
            && _activeAudioRecordingDevice.IsValid;

        /// <summary>
        /// Reads the atomic status snapshot from the native WebRTC recovery coordinator on iOS.
        /// Returns false on non-iOS platforms or before audio ownership is acquired.
        /// </summary>
        internal virtual bool TryGetNativeAudioRecoveryStatus(out NativeAudioRecoveryStatus status)
        {
#if UNITY_IOS && !UNITY_EDITOR
            if (_iosAudioOwnershipActive)
            {
                var native = WebRTC.GetAudioRecoveryStatus();
                if (native.ownerGeneration > 0)
                {
                    status = MapNativeRecoveryStatus(native);
                    return true;
                }
            }
#endif
            status = default;
            return false;
        }

        /// <summary>
        /// Joins or triggers a foreground reconciliation through the native WebRTC recovery owner.
        /// Returns false on non-iOS platforms or when no native recovery owner is active.
        /// </summary>
        internal virtual bool TryTriggerForegroundNativeAudioReconcile(
            bool forceIfSessionUnhealthy, out NativeAudioRecoveryStatus status)
        {
#if UNITY_IOS && !UNITY_EDITOR
            if (_iosAudioOwnershipActive)
            {
                var native = WebRTC.TriggerForegroundAudioReconcile(forceIfSessionUnhealthy);
                if (native.ownerGeneration > 0)
                {
                    status = MapNativeRecoveryStatus(native);
                    return true;
                }
            }
#endif
            status = default;
            return false;
        }

        /// <summary>
        /// Reads both playout frames and per-target capture callbacks from the native duplex device.
        /// Returns true on iOS when native audio is active (or when overridden by Editor tests).
        /// </summary>
        internal virtual bool TryGetNativeAudioHealthCounters(
            out ulong playoutFrames, out ulong captureCallbacks, out bool captureAttached)
        {
#if UNITY_IOS && !UNITY_EDITOR
            if (HasActiveNativeAudio)
            {
                WebRTC.GetAudioHealthStats(
                    out playoutFrames, out captureCallbacks, out _, out _, out captureAttached);
                return true;
            }
#endif
            playoutFrames = 0;
            captureCallbacks = 0;
            captureAttached = false;
            return false;
        }

        /// <summary>
        /// Aligns managed playback-open and capture-started bookkeeping with native duplex health
        /// after background native recovery so pending capture transitions stay accurate.
        /// </summary>
        internal void ReconcileNativeAudioBookkeepingFromNativeHealth()
        {
#if UNITY_IOS && !UNITY_EDITOR
            if (!_iosAudioOwnershipActive || !UseNativeAudioBindings)
            {
                return;
            }

            WebRTC.GetAudioHealthStats(out _, out _, out _, out var playbackOpen, out var captureAttached);
            if (_nativeAudioPlaybackOpen != playbackOpen && playbackOpen)
            {
                _nativeAudioPlaybackOpen = true;
            }

            if (_nativeAudioCaptureStarted != captureAttached)
            {
                _nativeAudioCaptureStarted = captureAttached;
                if (!captureAttached)
                {
                    _nativeAudioCaptureTrack = null;
                }
                else if (_nativeAudioCaptureTrack == null)
                {
                    _nativeAudioCaptureTrack = ResumeAudioTrack;
                }
            }
#endif
        }

        internal void SyncNativeAudioRecoveryPolicy(
            bool managedAudioSuspended,
            bool backgroundAudioEnabled,
            bool capturePermissionGranted,
            int outputRoute)
        {
            var backgroundAudioEligible = backgroundAudioEnabled && !_config.Audio.SuspendAudioOnBackground;
            NativeAudioRecoveryPolicyHandlerForTests?.Invoke(
                backgroundAudioEligible,
                _iosMixWithOthersSnapshot,
                outputRoute,
                capturePermissionGranted,
                _activeAudioRecordingDevice.IsValid,
                managedAudioSuspended);

#if UNITY_IOS && !UNITY_EDITOR
            if (!_iosAudioOwnershipActive)
            {
                return;
            }

            WebRTC.UpdateAudioRecoveryPolicy(
                backgroundAudioEligible,
                _iosMixWithOthersSnapshot,
                outputRoute,
                capturePermissionGranted,
                _activeAudioRecordingDevice.IsValid,
                managedAudioSuspended);
#endif
        }

#if UNITY_IOS && !UNITY_EDITOR
        private static NativeAudioRecoveryStatus MapNativeRecoveryStatus(AudioRecoveryStatusSnapshot native)
            => new NativeAudioRecoveryStatus(
                native.ownerGeneration,
                native.interruptionSequence,
                native.desiredStateRevision,
                (NativeAudioRecoveryState)native.state,
                native.failureReason,
                native.verifiedDirections,
                native.requestedDirections,
                native.attemptsUsed,
                native.completedInBackground != 0,
                native.playoutDelta,
                native.captureDelta,
                native.lastTransitionElapsedMs);
#endif

        private bool HasNativePlaybackForThisCall() => _nativeAudioPlaybackOpen;

        private void NoteNativeAudioPlaybackOpened() => _nativeAudioPlaybackOpen = true;

        private void NoteNativeAudioPlaybackClosed() => _nativeAudioPlaybackOpen = false;

        /// <summary>
        /// Editor tests set this. The player sets it beside the native playback start and stop.
        /// </summary>
        internal void SetNativeAudioPlaybackOpenForTests(bool open) => _nativeAudioPlaybackOpen = open;

        /// <summary>
        /// The iOS mixer counts frames even when it writes silence for a muted speaker.
        /// Progress confirms the shared audio callback runs, not that a microphone is attached.
        /// </summary>
        internal virtual bool TryGetNativeAudioFramesPlayed(out ulong framesPlayed)
        {
            framesPlayed = 0;
#if UNITY_IOS && !UNITY_EDITOR
            if (!HasNativePlaybackForThisCall() || _audioPlaybackSuspended)
            {
                return false;
            }

            WebRTC.GetAudioPlayoutStats(out framesPlayed, out _);
            return true;
#else
            return false;
#endif
        }

        private void ApplyAudioResumeSteps()
        {
#if STREAM_NATIVE_AUDIO
            var track = ResumeAudioTrack;
            for (var i = 0; i < _audioResumeSteps.Count; i++)
            {
                switch (_audioResumeSteps[i])
                {
                    case AudioDeviceResumeStep.StopCapture:
                        track?.StopLocalAudioCapture();
                        break;
                    case AudioDeviceResumeStep.ConfigureIosSession:
                        EnsureIOSAudioSessionReadyForVPIO(nameof(RestartAudioDevicesAfterResume));
                        break;
                    case AudioDeviceResumeStep.StartCapture:
                        track?.StartLocalAudioCapture(-1, AudioInputSampleRate);
                        break;
                    case AudioDeviceResumeStep.StopPlayback:
                        WebRTC.StopAudioPlayback();
                        NoteNativeAudioPlaybackClosed();
                        break;
                    case AudioDeviceResumeStep.StartPlayback:
                        WebRTC.StartAudioPlayback(AudioOutputSampleRate);
                        NoteNativeAudioPlaybackOpened();
                        break;
                    case AudioDeviceResumeStep.ApplyPlaybackState:
                        ApplyAudioPlaybackState();
                        break;
                }
            }
#endif
        }

        // Mutes the AudioMixer so the playback callback writes silence to the speakers.
        // The native audio device keeps running; on iOS this also keeps the VPIO audio
        // unit alive so unmuting is instant and does not need a session reconfigure.
        public void PauseMobileAudioPlayback()
        {
            _audioPlaybackPausedByUser = true;
            ApplyAudioPlaybackState();
        }

        public void ResumeMobileAudioPlayback()
        {
            _audioPlaybackPausedByUser = false;
            ApplyAudioPlaybackState();
        }

        private void ApplyAudioPlaybackState()
        {
#if STREAM_NATIVE_AUDIO
            if (_audioPlaybackPausedByUser || _audioPlaybackSuspended)
            {
                WebRTC.MuteAudioPlayback();
            }
            else
            {
                WebRTC.UnmuteAudioPlayback();
            }
#endif
        }

        /// <summary>
        /// Set Publisher Video track enabled/disabled, if track is available, or store the preference for when track becomes available
        /// </summary>
        public void TrySetPublisherVideoTrackEnabled(bool isEnabled) => PublisherVideoTrackIsEnabled = isEnabled;

        internal bool IsScreenShareSupported => ScreenShare.IsSupported;

        internal bool IsLocalScreenSharing => _publisherScreenShareTrackIsEnabled;

        internal void UseScreenShareCapturerForTests(IScreenShareCapturer capturer)
        {
            _screenShareController?.Dispose();
            _screenShareController = new ScreenShareController(_logs, capturer);
            _screenShareController.CapturerStopped += OnScreenShareCapturerStopped;
        }

        internal async Task StartScreenShareAsync(ScreenShareOptions options, CancellationToken cancellationToken)
        {
            ThrowIfNotMainThread(nameof(StartScreenShareAsync));
            cancellationToken.ThrowIfCancellationRequested();

            if (IsLocalScreenSharing)
            {
                return;
            }

            if (ScreenShare.IsStarting)
            {
                throw new InvalidOperationException("A screen share is already starting.");
            }

            if (CallState != CallingState.Joined || ActiveCall == null)
            {
                throw new InvalidOperationException("Start a screen share only after joining a call.");
            }

            if (!ActiveCall.HasPermissions(OwnCapability.ScreenShare))
            {
                throw new InvalidOperationException("This call does not grant permission to publish a screen share.");
            }

            var screensharing = ActiveCall.Settings?.Screensharing;
            if (screensharing == null || !screensharing.Enabled)
            {
                throw new InvalidOperationException("Screen sharing is disabled for this call.");
            }

            if (!ScreenShare.IsSupported)
            {
                throw new NotSupportedException("Screen share is not supported on this platform.");
            }

            var request = ScreenShareCaptureSize.CreateRequest(
                screensharing.TargetResolution,
                includeAudio: false);

            var previousGeneration = ScreenShare.StartGeneration;
            var startTask = ScreenShare.StartAsync(request, cancellationToken);
            var startGeneration = ScreenShare.StartGeneration;
            try
            {
                await startTask;
                if (startGeneration != ScreenShare.StartGeneration)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    throw new OperationCanceledException();
                }

                if (cancellationToken.IsCancellationRequested
                    || CallState != CallingState.Joined
                    || ActiveCall == null
                    || !ActiveCall.HasPermissions(OwnCapability.ScreenShare)
                    || ActiveCall.Settings?.Screensharing == null
                    || !ActiveCall.Settings.Screensharing.Enabled
                    || !ScreenShare.IsSharing)
                {
                    StopScreenShareCapture(notifySfu: false);
                    cancellationToken.ThrowIfCancellationRequested();
                    throw new InvalidOperationException("Screen share stopped before capture finished starting.");
                }

                PublisherScreenShareTrackIsEnabled = true;
            }
            catch
            {
                if (startGeneration != previousGeneration
                    && startGeneration == ScreenShare.StartGeneration)
                {
                    StopScreenShareCapture(notifySfu: false);
                }

                throw;
            }
        }

        internal Task StopScreenShareAsync()
        {
            ThrowIfNotMainThread(nameof(StopScreenShareAsync));
            StopScreenShareCapture(notifySfu: true);
            return Task.CompletedTask;
        }

        internal void StopScreenShareIfCapabilityLost()
        {
            if (ActiveCall == null)
            {
                return;
            }

            var shareActive = _publisherScreenShareTrackIsEnabled
                || (_screenShareController != null
                    && (_screenShareController.IsSharing || _screenShareController.IsStarting));
            if (!shareActive)
            {
                return;
            }

            if (!ActiveCall.HasPermissions(OwnCapability.ScreenShare))
            {
                StopScreenShareCapture(notifySfu: true);
            }
        }

        internal void RepublishScreenShareIfStillCapturing()
        {
            if (!_publisherScreenShareTrackIsEnabled || ScreenShare == null || !ScreenShare.IsSharing)
            {
                return;
            }

            ApplyPublisherScreenShareOutputState();
        }

        /// <summary>
        /// Creates the publisher video track when the camera is enabled but the joined call has no track.
        /// </summary>
        internal void TryCreateMissingPublisherVideoTrack()
            => TryCreateMissingPublisherTracks(audio: false, video: true);

        protected virtual bool ArePeerConnectionsHealthy()
            => (Publisher?.IsHealthy ?? false) && (Subscriber?.IsHealthy ?? false);

        private bool CanAttemptFast(DateTime? now = null)
            => _requiredRecovery == WebsocketReconnectStrategy.Unspecified &&
               _firstSubscriberAnswer != FirstSubscriberAnswer.Failed &&
               !SessionId.IsEmpty && ArePeerConnectionsHealthy() &&
               (!now.HasValue || !_connectionLostAt.HasValue ||
                (now.Value - _connectionLostAt.Value).TotalSeconds <= _fastReconnectDeadlineSeconds);

        private void ValidateFastReconnect(bool checkDeadline = false)
        {
            if (_stopRequestedDuringJoin || CallState == CallingState.Offline ||
                CallState == CallingState.Leaving || CallState == CallingState.Left)
            {
                throw new OperationCanceledException("FAST interrupted.");
            }

            // Once the SFU has accepted the session, its join deadline no longer applies.
            if (!CanAttemptFast(checkDeadline ? _timeService.UtcNow : (DateTime?)null))
            {
                throw new FastReconnectRejectedException("FAST requires the original session and both usable peers.");
            }
        }

        private void OnIceFailed()
        {
            if (_reconnectStrategy == WebsocketReconnectStrategy.Fast)
            {
                RequireRecovery(WebsocketReconnectStrategy.Rejoin);
            }
        }

        private void RequireRecovery(WebsocketReconnectStrategy strategy)
        {
            if (_stopRequestedDuringJoin ||
                (strategy != WebsocketReconnectStrategy.Rejoin && strategy != WebsocketReconnectStrategy.Migrate))
            {
                return;
            }

            // An outage or a mandatory REJOIN can supersede MIGRATE before it starts.
            // The coordinator must still exclude the draining edge.
            if (strategy == WebsocketReconnectStrategy.Migrate)
            {
                StoreJoinCallData(WithMigrationSource(_joinCallData, CurrentSfuEdgeName));
            }
            if (_requiredRecovery == WebsocketReconnectStrategy.Rejoin)
            {
                return;
            }

            _requiredRecovery = strategy;
            if (_reconnectStrategy == WebsocketReconnectStrategy.Fast)
            {
                // Wake a pending ConnectAsync even when the SFU sends an error instead of JoinResponse.
                _fastSubscriber?.Dispose();
                _subscriberSignaling?.Cancel();
                _joinCallCts?.Cancel();
            }
        }

        protected virtual async Task Reconnect(WebsocketReconnectStrategy strategy, string reason)
        {
            if (!AssertMainThread())
            {
                QueuePendingReconnectRequest(strategy, reason);
                return;
            }

            if (_stopRequestedDuringJoin)
            {
                return;
            }
            if (CallState == CallingState.Offline && !_networkMonitor.IsNetworkAvailable)
            {
                RequireRecovery(strategy);
                return;
            }
            if (!_reconnectGuard.TryBeginReconnection(CallState))
            {
                if (IsReconnectInProgress && _reconnectStrategy == WebsocketReconnectStrategy.Fast)
                {
                    RequireRecovery(strategy);
                }
                _logs.WarningIfDebug($"[Reconnect] Ignoring reconnect request. CallState: {CallState}, IsReconnecting: {_reconnectGuard.IsReconnecting}");
                return;
            }

            _logs.WarningIfDebug($"--------- Reconnection FLOW TRIGGERED ---------- strategy: {strategy}, reason: {reason}");

            try
            {
                _reconnectStrategy = strategy;
                _reconnectReason = reason;

                var finishedStates = new[]
                {
                    CallingState.Joined,
                    CallingState.ReconnectingFailed,
                    CallingState.Leaving,
                    CallingState.Left,
                    CallingState.Offline
                };

                var attempt = 0;
                var now = _timeService.UtcNow;
                _connectionLostAt ??= now;
                var joinFailsPerSfu = new Dictionary<string, int>();
                var seenSfuIds = new List<string>();

                do
                {
                    if (IsReconnectTimeoutExceeded(out var reconnectTimeoutSeconds))
                    {
                        await GiveUpReconnectAsync($"reconnect timed out after {reconnectTimeoutSeconds}s");
                        return;
                    }

                    if (_reconnectStrategy == WebsocketReconnectStrategy.Fast && !CanAttemptFast(now))
                    {
                        _reconnectStrategy = _requiredRecovery == WebsocketReconnectStrategy.Migrate
                            ? WebsocketReconnectStrategy.Migrate : WebsocketReconnectStrategy.Rejoin;
                    }

                    var isRejoinOrMigrate = _reconnectStrategy == WebsocketReconnectStrategy.Rejoin ||
                                            _reconnectStrategy == WebsocketReconnectStrategy.Migrate;
                    if (_reconnectStrategy == WebsocketReconnectStrategy.Rejoin)
                    {
                        // The replacement must still happen if this attempt is interrupted by another outage.
                        RequireRecovery(WebsocketReconnectStrategy.Rejoin);
                    }
                    if (isRejoinOrMigrate && !TryRegisterRejoinAttempt())
                    {
                        await GiveUpReconnectAsync(
                            $"more than {MaxRejoinAttemptsPerWindow} rejoin attempts within {RejoinAttemptWindow.TotalSeconds}s");
                        return;
                    }

                    // Only increment attempts if the strategy is not FAST
                    if (_reconnectStrategy != WebsocketReconnectStrategy.Fast)
                    {
                        _reconnectAttempts++;
                    }

                    try
                    {
                        _logs.Info("Reconnect with strategy: " + _reconnectStrategy);

                        if (_reconnectStrategy == WebsocketReconnectStrategy.Migrate)
                        {
                            StoreJoinCallData(WithMigrationSource(_joinCallData, CurrentSfuEdgeName));
                        }
                        if (isRejoinOrMigrate)
                        {
                            _lastJoinCallCredentials = null;
                        }

                        switch (_reconnectStrategy)
                        {
                            case WebsocketReconnectStrategy.Unspecified:
                            case WebsocketReconnectStrategy.Disconnect:

                                // Log warning

                                break;
                            case WebsocketReconnectStrategy.Fast:
                                await ReconnectFast();
                                ValidateFastReconnect();
                                break;
                            case WebsocketReconnectStrategy.Rejoin:
                                await ReconnectRejoin();
                                break;
                            case WebsocketReconnectStrategy.Migrate:
                                await ReconnectMigrate();
                                break;
                            default:
                                throw new ArgumentOutOfRangeException();
                        }

                        if (CallState == CallingState.Joined)
                        {
                            _connectionLostAt = null;
                            _requiredRecovery = WebsocketReconnectStrategy.Unspecified;
                        }
                    }
                    catch (Exception e)
                    {
                        _logs.ExceptionIfDebug(e);

                        if (CallState == CallingState.Leaving || CallState == CallingState.Left)
                        {
                            break;
                        }
                        
                        if (_reconnectStrategy == WebsocketReconnectStrategy.Fast)
                        {
                            // Join-specific SFU errors complete ConnectAsync instead of raising Error.
                            if (e is SfuJoinException rejection)
                            {
                                if (rejection.Strategy == WebsocketReconnectStrategy.Disconnect)
                                {
                                    await StopAsync("SFU instructed to disconnect", CallLeaveReason.ConnectionFailed);
                                    return;
                                }
                                RequireRecovery(rejection.Strategy);
                            }
                            if (e is FastReconnectRejectedException && _requiredRecovery == WebsocketReconnectStrategy.Unspecified)
                            {
                                RequireRecovery(WebsocketReconnectStrategy.Rejoin);
                            }
                            if (CallState == CallingState.Joined)
                            {
                                CallState = CallingState.Reconnecting;
                            }
                        }

                        if (!_networkMonitor.IsNetworkAvailable)
                        {
                            _logs.WarningIfDebug("[Reconnect] Can't reconnect while network is down, stopping reconnection attempts");
                            if (ActiveCall != null && CallState != CallingState.Leaving && CallState != CallingState.Left)
                            {
                                CallState = CallingState.Offline;
                            }

                            break;
                        }
                        
                        if (e is StreamApiException apiException && apiException.Unrecoverable)
                        {
                            _logs.Error("Can't reconnect due to coordinator unrecoverable error: " + apiException);
                            await GiveUpReconnectAsync("coordinator unrecoverable error");
                            return;
                        }

                        var wasMigrating = _reconnectStrategy == WebsocketReconnectStrategy.Migrate;
                        var wasRejoinOrMigrate = _reconnectStrategy == WebsocketReconnectStrategy.Rejoin || wasMigrating;
                        var immediateExclusion = IsImmediateSfuExclusion(e);
                        if (wasMigrating)
                        {
                            StoreJoinCallData(WithMigrationSource(_joinCallData, CurrentSfuEdgeName));
                        }
                        if (wasRejoinOrMigrate ||
                            (immediateExclusion && _requiredRecovery != WebsocketReconnectStrategy.Unspecified))
                        {
                            SeedSeenSfuIds(seenSfuIds, CurrentJoinCallData);
                            StoreJoinCallData(ApplySfuJoinFailure(
                                joinFailsPerSfu,
                                seenSfuIds,
                                CurrentJoinCallData,
                                LastJoinedSfuEdgeName,
                                immediateExclusion));
                        }

                        await ReconnectRetryDelay(attempt);

                        if (CallState == CallingState.Leaving || CallState == CallingState.Left)
                        {
                            break;
                        }

                        now = _timeService.UtcNow;
                        if (wasMigrating || (EnableFastToRejoinEscalation && attempt >= CallRejoinMaxFastAttempts &&
                                             _requiredRecovery == WebsocketReconnectStrategy.Unspecified))
                        {
                            RequireRecovery(WebsocketReconnectStrategy.Rejoin);
                        }

                        attempt++;
                        _reconnectStrategy = _requiredRecovery == WebsocketReconnectStrategy.Unspecified
                            ? WebsocketReconnectStrategy.Fast : _requiredRecovery;
                    }
                } while (finishedStates.All(s => s != CallState));
            }
            finally
            {
                ResetReconnectState();
                _reconnectGuard.EndReconnection();

                // Going online is ignored while this loop runs. Replay it if the network came back before the loop ended.
                _resumeOnlineRequested = CallState == CallingState.Offline && ActiveCall != null &&
                                         _networkMonitor.IsNetworkAvailable;
            }
        }

        private void TryResumeOnline()
        {
            if (!_resumeOnlineRequested)
            {
                return;
            }

            _resumeOnlineRequested = false;
            if (CallState == CallingState.Offline && ActiveCall != null && _networkMonitor.IsNetworkAvailable)
            {
                OnNetworkAvailabilityChanged(true);
            }
        }

        private bool IsReconnectTimeoutExceeded(out float timeoutSeconds)
        {
            timeoutSeconds = _config?.ReconnectTimeoutSeconds ?? 0;
            return timeoutSeconds > 0 && _connectionLostAt.HasValue &&
                   (_timeService.UtcNow - _connectionLostAt.Value).TotalSeconds > timeoutSeconds;
        }

        private void TryGiveUpReconnectWhileOffline()
        {
            if (CallState != CallingState.Offline || ActiveCall == null || _reconnectGuard.IsReconnecting ||
                IsJoinInProgress || !IsReconnectTimeoutExceeded(out var timeoutSeconds))
            {
                return;
            }

            GiveUpReconnectAsync($"reconnect timed out after {timeoutSeconds}s while offline").LogIfFailed();
        }

        private async Task GiveUpReconnectAsync(string reason)
        {
            if (CallState == CallingState.Leaving || CallState == CallingState.Left)
            {
                return;
            }

            _logs.Warning($"[Reconnect] Giving up: {reason}. Leaving the call.");
            CallState = CallingState.ReconnectingFailed;

            try
            {
                await StopAsync("Reconnect failed: " + reason, CallLeaveReason.ConnectionFailed);
            }
            catch (Exception e)
            {
                _logs.Warning($"[Reconnect] Leaving the call after giving up failed: {e}");
            }
        }

        private bool TryRegisterRejoinAttempt()
        {
            var now = _timeService.UtcNow;
            while (_rejoinAttemptTimes.Count > 0 && now - _rejoinAttemptTimes.Peek() >= RejoinAttemptWindow)
            {
                _rejoinAttemptTimes.Dequeue();
            }

            if (_rejoinAttemptTimes.Count >= MaxRejoinAttemptsPerWindow)
            {
                return false;
            }

            _rejoinAttemptTimes.Enqueue(now);
            return true;
        }

        private void ResetReconnectState()
        {
            _reconnectStrategy = WebsocketReconnectStrategy.Unspecified;
            _reconnectReason = string.Empty;
            _reconnectAttempts = 0;
        }

        internal static TimeSpan GetReconnectRetryInterval(int failedAttempts, double randomSample)
        {
            var maxMs = Math.Min(500 + failedAttempts * 2000, MaxReconnectRetryIntervalMs);
            var minMs = Math.Min(Math.Max(250, (failedAttempts - 1) * 2000), MaxReconnectRetryIntervalMs);
            var sample = Math.Min(1.0, Math.Max(0.0, randomSample));
            return TimeSpan.FromMilliseconds(minMs + sample * (maxMs - minMs));
        }

        private const float TrackSubscriptionDebounceTime = 0.1f;
        internal const int CallJoinMaxRetries = 3;
        internal const int SfuFailuresBeforeExclusion = 2;
        internal const int CallRejoinMaxFastAttempts = 3;
        internal const int MaxRejoinAttemptsPerWindow = 10;
        internal const int MaxReconnectRetryIntervalMs = 5000;
        internal static readonly TimeSpan RejoinAttemptWindow = TimeSpan.FromSeconds(120);
        internal static readonly TimeSpan MigrationCompleteTimeout = TimeSpan.FromSeconds(7);
        private const int FinalStatsOnLeaveTimeoutMs = 800;

        private readonly ISfuWebSocketFactory _sfuWebSocketFactory;
        private ISfuWebSocket _sfuWebSocket;
        private readonly ISerializer _serializer;
        private readonly ILogs _logs;
        private readonly ITimeService _timeService;
        private readonly StreamClientConfig _config;
        private readonly Func<IStreamCall, HttpClient> _httpClientFactory;
        private readonly WebRtcStatsSender _statsSender;
        private readonly VideoAudioSyncBenchmark _videoAudioSyncBenchmark;
        private readonly SdpMungeUtils _sdpMungeUtils = new SdpMungeUtils();
        private readonly TracerManager _tracerManager = new TracerManager(enabled: true);
        private readonly StreamVideoLowLevelClient _lowLevelClient;
        private readonly INetworkMonitor _networkMonitor;

        private Tracer _sfuTracer;
        private Tracer _publisherTracer;
        private Tracer _subscriberTracer;

        private readonly List<SfuICETrickle> _pendingIceTrickleRequests = new List<SfuICETrickle>();
        private readonly List<PendingTrack> _pendingTracks = new List<PendingTrack>();
        private readonly PublisherVideoSettings _publisherVideoSettings = PublisherVideoSettings.Default;

        private readonly Dictionary<string, VideoResolution> _videoResolutionByParticipantSessionId
            = new Dictionary<string, VideoResolution>();

        private readonly RemoteVideoAutoSubscriptionSelector _remoteVideoSubscriptionSelector
            = new RemoteVideoAutoSubscriptionSelector(MaxParticipantsForVideoAutoSubscription);

        private readonly List<string> _tempPublishingVideoSessionIds = new List<string>();
        private readonly Dictionary<string, DetachedVideoTrackEntry> _detachedLiveVideoBySessionId
            = new Dictionary<string, DetachedVideoTrackEntry>();
        private readonly List<string> _tempReattachSessionIds = new List<string>();
        private readonly HashSet<string> _tempSubscribedVideoSessionIds = new HashSet<string>();
        private readonly HashSet<string> _inFlightSubscribedVideoSessionIds = new HashSet<string>();
        private bool _hasInFlightSubscriptionTracks;

        private readonly Dictionary<string, bool> _incomingAudioRequestedByParticipantSessionId
            = new Dictionary<string, bool>();

        private HttpClient _httpClient;
        private CallingState _callState;
        private CallLeaveReason _pendingLeaveReason;

        private ICache _cache;

        private float _lastTrackSubscriptionRequestTime;
        private bool _trackSubscriptionRequested;
        private bool _trackSubscriptionRequestInProgress;
        private int _trackSubscriptionGeneration;
        private int _completedTrackSubscriptionGeneration;

        private bool _publisherAudioTrackIsEnabled;
        private bool _publisherAudioSuspended;
        private bool _publisherVideoTrackIsEnabled;
        private bool _publisherVideoSuspended;
        private bool _publisherScreenShareTrackIsEnabled;
        private bool _audioPlaybackPausedByUser;
        private bool _audioPlaybackSuspended;

        private int _audioMuteGeneration;
        private int _videoMuteGeneration;
        private int _screenShareMuteGeneration;
        private bool _audioMuteSyncInFlight;
        private bool _videoMuteSyncInFlight;
        private bool _screenShareMuteSyncInFlight;
        private int _audioMuteSyncRunId;
        private int _videoMuteSyncRunId;
        private int _screenShareMuteSyncRunId;
        private int _audioMuteLastAttemptedGeneration;
        private int _videoMuteLastAttemptedGeneration;
        private int _screenShareMuteLastAttemptedGeneration;
        private Task _audioMuteSyncTask;
        private Task _videoMuteSyncTask;
        private Task _screenShareMuteSyncTask;
        private bool _needsPostNegotiateAudioMuteSync;
        private bool _needsPostNegotiateVideoMuteSync;
        private bool _audioMuteRetryPending;
        private bool _videoMuteRetryPending;
        private bool _screenShareMuteRetryPending;
        private bool _audioMuteRetryRunning;
        private bool _videoMuteRetryRunning;
        private bool _screenShareMuteRetryRunning;
        private int _audioMuteRetryRunId;
        private int _videoMuteRetryRunId;
        private int _screenShareMuteRetryRunId;
        private CancellationTokenSource _muteRetryCts;
        private bool _wasApplicationFocused;

        private AudioStreamTrack _nativeAudioCaptureTrack;
        private bool _nativeAudioCaptureStarted;
        private bool _nativeAudioCaptureSyncPending;
        private float _nativeAudioCaptureSyncDueTime;
        private float _lastNativeAudioCaptureTransitionTime = float.NegativeInfinity;
        internal const float NativeAudioCaptureCooldownSeconds = 0.15f;

        /// <summary>
        /// Editor tests hook native capture transitions here because <see cref="UseNativeAudioBindings"/>
        /// is false in the Editor. Leave null in production.
        /// </summary>
        internal Action<bool> NativeAudioCaptureHandlerForTests { get; set; }

        /// <summary>
        /// Editor tests hook iOS audio mixing policy handoff here because
        /// <see cref="Libs.iOSAudioManagers.IOSAudioManager.IsSupported"/> is false in the Editor.
        /// Invoked with the snapshotted <see cref="StreamAudioConfig.IosMixWithOthers"/> value when a
        /// call takes iOS audio ownership, and with <c>null</c> when ownership is released on teardown.
        /// </summary>
        internal Action<bool?> IosAudioOwnershipHandlerForTests { get; set; }

        /// <summary>
        /// Editor tests hook native recovery policy updates here to verify desired-state handoff.
        /// Signature: (bgEligible, mixWithOthers, outputRoute, micPermission, deviceValid, managedSuspended).
        /// </summary>
        internal Action<bool, bool, int, bool, bool, bool> NativeAudioRecoveryPolicyHandlerForTests { get; set; }

        private bool _iosAudioOwnershipActive;
        private bool _iosMixWithOthersSnapshot;

        private bool IsNativeAudioCaptureActive => UseNativeAudioBindings || NativeAudioCaptureHandlerForTests != null;

        private AudioSource _audioInput;
        private WebCamTexture _videoInput;
        private Camera _videoSceneInput;

        private MicrophoneDeviceInfo _activeAudioRecordingDevice;
        private readonly List<AudioDeviceResumeStep> _audioResumeSteps = new List<AudioDeviceResumeStep>(7);
        private bool _nativeAudioPlaybackOpen;

        private CancellationTokenSource _joinCallCts;
        private CancellationTokenSource _postJoinSfuDisconnectCts;
        private CancellationTokenSource _activeCallCts;
        
        private readonly ReconnectGuard _reconnectGuard = new ReconnectGuard();
        private enum FirstSubscriberAnswer { Pending, Failed, Succeeded }
        private FirstSubscriberAnswer _firstSubscriberAnswer;
        private SemaphoreSlim _subscriberNegotiationLock = new SemaphoreSlim(1, 1);
        private CancellationTokenSource _subscriberSignaling;
        private FastSubscriberRecovery _fastSubscriber;

        private TaskCompletionSource<bool> _joinTaskCompletionSource;
        internal int _fastReconnectDeadlineSeconds;
        private Task _ongoingStopTask;

        private WebsocketReconnectStrategy _reconnectStrategy = WebsocketReconnectStrategy.Unspecified;
        private WebsocketReconnectStrategy _requiredRecovery = WebsocketReconnectStrategy.Unspecified;
        private string _reconnectReason;
        private int _reconnectAttempts;
        private readonly Queue<DateTime> _rejoinAttemptTimes = new Queue<DateTime>();
        private readonly System.Random _reconnectRetryRandom = new System.Random();
        // Kept until a join succeeds or the call ends, not per Reconnect call. A reconnect stopped by going offline
        // may have replaced the publisher with one that has no tracks yet, and the next one must still announce them.
        private readonly List<TrackInfo> _reconnectAnnouncedTracks = new List<TrackInfo>();
        private JoinCallData _joinCallData;

        private ISfuWebSocket _migratingFromSfuWebSocket;
        private PublisherPeerConnection _migratingFromPublisher;
        private SubscriberPeerConnection _migratingFromSubscriber;
        private TaskCompletionSource<bool> _migrationCompleteTcs;
        private readonly WebCamOrientationGate _lastSettledCameraOrientation = new WebCamOrientationGate();

        private Credentials _lastJoinCallCredentials;
        private string _lastJoinedSessionId;
        private bool _stopRequestedDuringJoin;
        private DateTime? _connectionLostAt;
        private bool _resumeOnlineRequested;
        private int _mainThreadId;

        private async Task ClearFailedReconnectAttemptAsync(ISfuWebSocket previousSfuWebSocket, bool sendLeaveCallRequest)
        {
            var currentSfuWebSocket = _sfuWebSocket;
            if (currentSfuWebSocket != null)
            {
                UnsubscribeFromSfuEvents(currentSfuWebSocket);
                const string reason = "Clearing failed reconnect attempt";
                if (sendLeaveCallRequest)
                {
                    await currentSfuWebSocket.DisconnectAsync(WebSocketCloseStatus.NormalClosure, reason);
                }
                else
                {
                    await currentSfuWebSocket.DisconnectWithoutLeaveAsync(WebSocketCloseStatus.NormalClosure, reason);
                }

                currentSfuWebSocket.Dispose();
                _sfuWebSocket = null;
            }

            if (previousSfuWebSocket != null && !ReferenceEquals(previousSfuWebSocket, currentSfuWebSocket))
            {
                await ClosePreviousSfuWebSocketAsync(previousSfuWebSocket,
                    "Closing previous WS after failed reconnect attempt", sendLeaveCallRequest);
            }
        }

        private async Task ClearSessionAsync()
        {
            EndMigration(completed: false);

            if (_sfuWebSocket != null)
            {
                UnsubscribeFromSfuEvents(_sfuWebSocket);
                await _sfuWebSocket.DisconnectAsync(WebSocketCloseStatus.NormalClosure, "Clearing current session");
                _sfuWebSocket.Dispose();
                _sfuWebSocket = null;
            }

            _pendingIceTrickleRequests.Clear();
            _pendingTracks.Clear();
            _reconnectAnnouncedTracks.Clear();
            _videoResolutionByParticipantSessionId.Clear();
            _remoteVideoSubscriptionSelector.Clear();
            _tempPublishingVideoSessionIds.Clear();
            _detachedLiveVideoBySessionId.Clear();
            _tempReattachSessionIds.Clear();
            _tempSubscribedVideoSessionIds.Clear();
            _inFlightSubscribedVideoSessionIds.Clear();
            _hasInFlightSubscriptionTracks = false;
            _incomingAudioRequestedByParticipantSessionId.Clear();
            _tracerManager?.Clear();

            DisposeSubscriber();
            DisposePublisher();

            _httpClient = null;

            if (_joinCallCts != null)
            {
                _joinCallCts.Dispose();
                _joinCallCts = null;
            }

            if (_activeCallCts != null)
            {
                _activeCallCts.Dispose();
                _activeCallCts = null;
            }

            CancelMuteStateRetry();
            ResetNativeAudioCaptureState();

            _trackSubscriptionRequested = false;
            _trackSubscriptionRequestInProgress = false;
            _trackSubscriptionGeneration = 0;
            _completedTrackSubscriptionGeneration = 0;

            SessionId.Clear();
            _lastJoinedSessionId = string.Empty;
            SfuHost = string.Empty;
        }

        private CancellationToken GetCurrentCancellationTokenOrDefault()
        {
            if (_activeCallCts != null)
            {
                return _activeCallCts.Token;
            }

            return _joinCallCts?.Token ?? default;
        }

        //StreamTodo: request track subscriptions when SFU got changed. Android comment for setVideoSubscriptions:
        /*
         * - it sends the resolutions we're displaying the video at so the SFU can decide which track to send
         * - when switching SFU we should repeat this info
         * - http calls failing here breaks the call. (since you won't receive the video)
         * - we should retry continously until it works and after it continues to fail, raise an error that shuts down the call
         * - we retry when:
         * -- error isn't permanent, SFU didn't change, the mute/publish state didn't change
         * -- we cap at 30 retries to prevent endless loops
         */
        private void QueueTracksSubscriptionRequest()
        {
            _trackSubscriptionRequested = true;
            _trackSubscriptionGeneration++;
        }

        private void TryExecuteSubscribeToTracks()
        {
            if (!_trackSubscriptionRequested || _trackSubscriptionRequestInProgress)
            {
                return;
            }

            if (CallState == CallingState.Leaving || CallState == CallingState.Left)
            {
                return;
            }

            var timeSinceLastRequest = _timeService.Time - _lastTrackSubscriptionRequestTime;
            if (timeSinceLastRequest < TrackSubscriptionDebounceTime)
            {
                return;
            }

            SubscribeToTracksAsync(GetCurrentCancellationTokenOrDefault()).LogIfFailed();
        }

        /// <summary>
        /// Request this via <see cref="QueueTracksSubscriptionRequest"/>. We don't want to call it too often
        /// </summary>
        /// <param name="cancellationToken"></param>
        private async Task SubscribeToTracksAsync(CancellationToken cancellationToken)
        {
            if (ActiveCall?.Participants == null || !ActiveCall.Participants.Any())
            {
#if STREAM_DEBUG_ENABLED
                _logs.Error(
                    $"{nameof(SubscribeToTracksAsync)} Ignored - No participants in the call to subscribe tracks for");
#endif

                // Participants may not be wired yet — keep the pending request for a later Update() tick.
                return;
            }

            if (_trackSubscriptionRequestInProgress)
            {
                QueueTracksSubscriptionRequest();
                return;
            }

            _trackSubscriptionRequestInProgress = true;
            var generationAtSend = _trackSubscriptionGeneration;
            var sessionVersionAtSend = SessionVersion;

            try
            {
                // StreamTodo: validate that the very first call to SubscribeToTracksAsync is correct because ActiveCall.Participants may not have been updated yet
                var tracks = GetDesiredTracksDetails();

                var request = new UpdateSubscriptionsRequest
                {
                    SessionId = SessionId.ToString(),
                };
                request.Tracks.AddRange(tracks);

                _inFlightSubscribedVideoSessionIds.Clear();
                for (var i = 0; i < tracks.Count; i++)
                {
                    var track = tracks[i];
                    if (track.TrackType == SfuTrackType.Video && !string.IsNullOrEmpty(track.SessionId))
                    {
                        _inFlightSubscribedVideoSessionIds.Add(track.SessionId);
                    }
                }

                _hasInFlightSubscriptionTracks = true;

#if STREAM_DEBUG_ENABLED
                _logs.Info($"Request SFU - UpdateSubscriptionsRequest\n{_serializer.Serialize(request)}");
#endif

                var response = await SendUpdateSubscriptionsAsync(request, cancellationToken);

                if (SessionVersion == sessionVersionAtSend)
                {
                    _hasInFlightSubscriptionTracks = false;
                    _inFlightSubscribedVideoSessionIds.Clear();
                }

                if (ActiveCall == null || CallState == CallingState.Leaving || CallState == CallingState.Left
                    || SessionVersion != sessionVersionAtSend)
                {
                    //Ignore if call ended during this request
                    return;
                }

                if (response?.Error != null)
                {
                    _logs.Error(response.Error.Message);
                    TryReattachDetachedVideoTracks();
                    return;
                }

                UpdateDetachedVideoTracksAfterSubscriptionSync(tracks);
                _completedTrackSubscriptionGeneration = generationAtSend;
                TryReattachDetachedVideoTracks();

                if (SessionVersion == sessionVersionAtSend && generationAtSend == _trackSubscriptionGeneration)
                {
                    _trackSubscriptionRequested = false;
                }
            }
            catch (Exception)
            {
                if (SessionVersion == sessionVersionAtSend)
                {
                    _hasInFlightSubscriptionTracks = false;
                    _inFlightSubscribedVideoSessionIds.Clear();
                    if (ActiveCall != null && CallState != CallingState.Leaving && CallState != CallingState.Left)
                    {
                        TryReattachDetachedVideoTracks();
                    }
                }

                _trackSubscriptionRequested = true;
                throw;
            }
            finally
            {
                if (SessionVersion == sessionVersionAtSend)
                {
                    _hasInFlightSubscriptionTracks = false;
                    _inFlightSubscribedVideoSessionIds.Clear();
                }

                _trackSubscriptionRequestInProgress = false;
                _lastTrackSubscriptionRequestTime = _timeService.Time;
            }
        }

        protected virtual Task<UpdateSubscriptionsResponse> SendUpdateSubscriptionsAsync(
            UpdateSubscriptionsRequest request, CancellationToken cancellationToken)
            => RpcCallAsync(request, GeneratedAPI.UpdateSubscriptions,
                nameof(GeneratedAPI.UpdateSubscriptions), cancellationToken, response => response.Error);

        private List<TrackSubscriptionDetails> GetDesiredTracksDetails()
        {
            var desiredTracks = new List<TrackSubscriptionDetails>();
            if (ActiveCall.Participants == null || ActiveCall.Participants.Count == 0)
            {
                var count = ActiveCall.Participants?.Count.ToString() ?? "null";
                _logs.WarningIfDebug($"{nameof(GetDesiredTracksDetails)} participants null or empty. Participants: " + count);
                return desiredTracks;
            }

            ReconcileRemoteVideoSubscriptions();

            foreach (var participant in ActiveCall.Participants)
            {
                if (participant == null)
                {
                    _logs.Error("Cannot subscribe to tracks - participant is null");
                    continue;
                }

                if (participant.IsLocalParticipant)
                {
                    continue;
                }

                var userId = GetUserId(participant);
                if (string.IsNullOrEmpty(userId))
                {
                    _logs.Error(
                        $"Cannot subscribe to any tracks - participant UserId is null or empty. SessionID: {participant.SessionId}");
                    continue;
                }

                var shouldConsumeAudio = ShouldSubscribeToAudioTrack(participant);
                if (shouldConsumeAudio)
                {
                    desiredTracks.Add(new TrackSubscriptionDetails
                    {
                        UserId = userId,
                        SessionId = participant.SessionId,
                        TrackType = SfuTrackType.Audio,
                    });
                }

                var shouldConsumeVideo = ShouldSubscribeToVideoTrack(participant);
                if (shouldConsumeVideo)
                {
                    var requestedVideoResolution = GetRequestedVideoResolution(participant);

                    desiredTracks.Add(new TrackSubscriptionDetails
                    {
                        UserId = userId,
                        SessionId = participant.SessionId,
                        TrackType = SfuTrackType.Video,
                        Dimension = requestedVideoResolution.ToVideoDimension()
                    });
                }

                // Screenshare is independent of camera video: the five-participant cap and
                // SetIncomingVideoPreference must not hide a presenter in a large call.
                if (IsParticipantPublishingTrack(participant, TrackType.ScreenShare))
                {
                    desiredTracks.Add(new TrackSubscriptionDetails
                    {
                        UserId = userId,
                        SessionId = participant.SessionId,
                        TrackType = SfuTrackType.ScreenShare,
                        Dimension = GetRequestedScreenShareResolution(participant).ToVideoDimension()
                    });
                }

                // Type 4 is subscribed only when that track is published. Incoming microphone
                // audio disable does not drop it.
                if (IsParticipantPublishingTrack(participant, TrackType.ScreenShareAudio))
                {
                    desiredTracks.Add(new TrackSubscriptionDetails
                    {
                        UserId = userId,
                        SessionId = participant.SessionId,
                        TrackType = SfuTrackType.ScreenShareAudio
                    });
                }
            }

            return desiredTracks;
        }

        private void ReconcileRemoteVideoSubscriptions()
        {
            var participants = ActiveCall?.Participants;
            if (participants == null || participants.Count == 0)
            {
                return;
            }

            _tempPublishingVideoSessionIds.Clear();
            for (var i = 0; i < participants.Count; i++)
            {
                var participant = participants[i];
                if (participant != null
                    && !participant.IsLocalParticipant
                    && !string.IsNullOrEmpty(participant.SessionId)
                    && IsParticipantPublishingTrack(participant, TrackType.Video))
                {
                    _tempPublishingVideoSessionIds.Add(participant.SessionId);
                }
            }

            _remoteVideoSubscriptionSelector.Reconcile(_tempPublishingVideoSessionIds);
            _tempPublishingVideoSessionIds.Clear();

            for (var i = 0; i < participants.Count; i++)
            {
                if (participants[i] is StreamVideoCallParticipant remoteParticipant
                    && !remoteParticipant.IsLocalParticipant
                    && !remoteParticipant.HasPendingVideoUnpublishSync
                    && remoteParticipant.VideoTrack != null
                    && !ShouldSubscribeToVideoTrack(remoteParticipant))
                {
                    var requireFreshFrame = !IsParticipantPublishingTrack(remoteParticipant, TrackType.Video);
                    remoteParticipant.ClearVideoTrack(requireFreshFrameOnReattach: requireFreshFrame);
                }
            }
        }

        private StreamVideoCallParticipant FindParticipantBySessionId(string sessionId)
        {
            var participants = ActiveCall?.Participants;
            if (participants == null || string.IsNullOrEmpty(sessionId))
            {
                return null;
            }

            for (var i = 0; i < participants.Count; i++)
            {
                if (participants[i] is StreamVideoCallParticipant participant && participant.SessionId == sessionId)
                {
                    return participant;
                }
            }

            return null;
        }

        internal void RememberDetachedVideoTrack(string sessionId, VideoStreamTrack track, bool requireFreshFrame)
        {
            if (string.IsNullOrEmpty(sessionId) || !IsLiveVideoTrack(track))
            {
                return;
            }

            var unsubscribedOnSfu = false;
            var effectiveRequireFreshFrame = requireFreshFrame;
            if (_detachedLiveVideoBySessionId.TryGetValue(sessionId, out var existing))
            {
                unsubscribedOnSfu = existing.UnsubscribedOnSfu;
                effectiveRequireFreshFrame = requireFreshFrame || existing.RequireFreshFrame;
            }

            _detachedLiveVideoBySessionId[sessionId] =
                new DetachedVideoTrackEntry(track, effectiveRequireFreshFrame, unsubscribedOnSfu);
        }

        internal void ForgetDetachedVideoTrack(string sessionId)
        {
            if (string.IsNullOrEmpty(sessionId))
            {
                return;
            }

            _detachedLiveVideoBySessionId.Remove(sessionId);
        }

        private void UpdateDetachedVideoTracksAfterSubscriptionSync(List<TrackSubscriptionDetails> subscribedTracks)
        {
            if (_detachedLiveVideoBySessionId.Count == 0)
            {
                return;
            }

            _tempSubscribedVideoSessionIds.Clear();
            for (var i = 0; i < subscribedTracks.Count; i++)
            {
                var track = subscribedTracks[i];
                if (track.TrackType == SfuTrackType.Video && !string.IsNullOrEmpty(track.SessionId))
                {
                    _tempSubscribedVideoSessionIds.Add(track.SessionId);
                }
            }

            _tempReattachSessionIds.Clear();
            foreach (var sessionId in _detachedLiveVideoBySessionId.Keys)
            {
                _tempReattachSessionIds.Add(sessionId);
            }

            for (var i = 0; i < _tempReattachSessionIds.Count; i++)
            {
                var sessionId = _tempReattachSessionIds[i];
                if (!_detachedLiveVideoBySessionId.TryGetValue(sessionId, out var detached))
                {
                    continue;
                }

                if (!IsLiveVideoTrack(detached.Track) || FindParticipantBySessionId(sessionId) == null)
                {
                    _detachedLiveVideoBySessionId.Remove(sessionId);
                    continue;
                }

                if (_tempSubscribedVideoSessionIds.Contains(sessionId))
                {
                    _detachedLiveVideoBySessionId[sessionId] =
                        new DetachedVideoTrackEntry(detached.Track, detached.RequireFreshFrame,
                            unsubscribedOnSfu: false);
                }
                else
                {
                    _detachedLiveVideoBySessionId[sessionId] =
                        new DetachedVideoTrackEntry(detached.Track, requireFreshFrame: true, unsubscribedOnSfu: true);
                }
            }

            _tempSubscribedVideoSessionIds.Clear();
            _tempReattachSessionIds.Clear();
        }

        private void TryReattachDetachedVideoTracks()
        {
            if (_detachedLiveVideoBySessionId.Count == 0
                || ActiveCall?.Participants == null
                || CallState == CallingState.Leaving
                || CallState == CallingState.Left)
            {
                return;
            }

            using (new ListPoolScope<string>(out var sessionIds))
            {
                foreach (var sessionId in _detachedLiveVideoBySessionId.Keys)
                {
                    sessionIds.Add(sessionId);
                }

                for (var i = 0; i < sessionIds.Count; i++)
                {
                    if (ActiveCall == null || CallState == CallingState.Leaving || CallState == CallingState.Left)
                    {
                        break;
                    }

                    var sessionId = sessionIds[i];
                    if (!_detachedLiveVideoBySessionId.TryGetValue(sessionId, out var detached))
                    {
                        continue;
                    }

                    if (!IsLiveVideoTrack(detached.Track))
                    {
                        _detachedLiveVideoBySessionId.Remove(sessionId);
                        continue;
                    }

                    if (detached.UnsubscribedOnSfu)
                    {
                        continue;
                    }

                    if (_hasInFlightSubscriptionTracks && !_inFlightSubscribedVideoSessionIds.Contains(sessionId))
                    {
                        continue;
                    }

                    if (!(FindParticipantBySessionId(sessionId) is StreamVideoCallParticipant participant)
                        || participant.IsLocalParticipant
                        || participant.VideoTrack != null
                        || !ShouldSubscribeToVideoTrack(participant))
                    {
                        continue;
                    }

                    _detachedLiveVideoBySessionId.Remove(sessionId);

                    IRemoteVideoFrameReadinessProbe probe = null;
                    var receiver = Subscriber?.TryGetVideoReceiver(detached.Track);
                    if (receiver != null)
                    {
                        probe = new WebRtcReceiverFrameReadinessProbe(receiver);
                    }

                    participant.SetTrack(TrackType.Video, detached.Track, out var streamTrack, probe,
                        requireFreshFrame: detached.RequireFreshFrame);
                    ActiveCall?.NotifyTrackAdded(participant, streamTrack);
                }
            }
        }

        /// <summary>
        /// Editor tests override <see cref="MediaStreamTrack.ReadyState"/> here because sending
        /// <see cref="VideoStreamTrack"/> instances do not transition to <see cref="TrackState.Ended"/> on
        /// <see cref="MediaStreamTrack.Stop"/> in <c>com.unity.webrtc</c>. Leave null in production.
        /// </summary>
        internal Func<VideoStreamTrack, TrackState> VideoTrackReadyStateProviderForTests { get; set; }

        private bool IsLiveVideoTrack(VideoStreamTrack track)
        {
            if (track == null)
            {
                return false;
            }

            try
            {
                var readyState = VideoTrackReadyStateProviderForTests != null
                    ? VideoTrackReadyStateProviderForTests(track)
                    : track.ReadyState;
                return readyState == TrackState.Live;
            }
            catch (ObjectDisposedException)
            {
                return false;
            }
        }

        private readonly struct DetachedVideoTrackEntry
        {
            public DetachedVideoTrackEntry(VideoStreamTrack track, bool requireFreshFrame, bool unsubscribedOnSfu)
            {
                Track = track;
                RequireFreshFrame = requireFreshFrame;
                UnsubscribedOnSfu = unsubscribedOnSfu;
            }

            public VideoStreamTrack Track { get; }
            public bool RequireFreshFrame { get; }
            public bool UnsubscribedOnSfu { get; }
        }

        private bool ShouldSubscribeToVideoTrack(IStreamVideoCallParticipant participant)
            => _remoteVideoSubscriptionSelector.ShouldSubscribe(
                participant.SessionId,
                IsParticipantPublishingTrack(participant, TrackType.Video));

        private bool ShouldSubscribeToAudioTrack(IStreamVideoCallParticipant participant)
            => _incomingAudioRequestedByParticipantSessionId.GetValueOrDefault(participant.SessionId, false);

        private static bool IsParticipantPublishingTrack(IStreamVideoCallParticipant participant, TrackType trackType)
            => participant is StreamVideoCallParticipant concreteParticipant
               && concreteParticipant.IsPublishingTrack(trackType);

        //StreamTodo: remove this, this is a workaround to Null UserId error
        private string GetUserId(IStreamVideoCallParticipant participant)
        {
            if (!string.IsNullOrEmpty(participant.UserId))
            {
                return participant.UserId;
            }

            if (participant.User == null || string.IsNullOrEmpty(participant.User.Id))
            {
                throw new Exception(
                    $"Both {nameof(IStreamVideoCallParticipant.UserId)} and {nameof(IStreamVideoCallParticipant.User)} ID are null or empty. No way to get the user ID");
            }

            return participant.User.Id;
        }

        private VideoResolution GetRequestedVideoResolution(IStreamVideoCallParticipant participant)
        {
            if (participant == null || participant.SessionId == null)
            {
#if STREAM_DEBUG_ENABLED
                _logs.Warning(
                    $"Participant or SessionId was null: {participant}, SeessionId: {participant?.SessionId}");
#endif
                return _config.Video.DefaultParticipantVideoResolution;
            }

            if (_videoResolutionByParticipantSessionId.TryGetValue(participant.SessionId, out var resolution))
            {
                return resolution;
            }

            return _config.Video.DefaultParticipantVideoResolution;
        }

        // 1920 on both sides so a portrait 1080x1920 share still matches the full layer.
        // Res_1080p is 1920x1080 and would make the SFU drop that share to a lower layer.
        private static readonly VideoResolution DefaultScreenShareReceiveResolution = new VideoResolution(1920, 1920);

        private VideoResolution GetRequestedScreenShareResolution(IStreamVideoCallParticipant participant)
        {
            _ = participant;
            return DefaultScreenShareReceiveResolution;
        }

        private async Task SendIceCandidateAsync(RTCIceCandidate candidate, StreamPeerType streamPeerType)
        {
            try
            {
                var iceTrickle = new SfuICETrickle
                {
                    PeerType = streamPeerType.ToPeerType(),
                    IceCandidate = _serializer.Serialize(candidate),
                    SessionId = SessionId.ToString(),
                };

                await SendIceTrickleAsync(iceTrickle);
            }
            catch (Exception e)
            {
                _logs.Exception(e);
            }
        }

        /// <summary>
        /// Sent while Joined, or once the current SFU socket has received its join response, because candidates
        /// also arrive while Joining or Migrating. Earlier ones are buffered for <see cref="OnSfuJoinResponse"/>.
        /// The RPC goes over HTTP, so a Joined call still sends while its socket is down.
        /// </summary>
        internal async Task SendIceTrickleAsync(SfuICETrickle iceTrickle)
        {
            if (_callState == CallingState.Joined || (_sfuWebSocket != null && _sfuWebSocket.IsHealthy))
            {
                var cancellationToken = GetCurrentCancellationTokenOrDefault();
                await RpcCallAsync(iceTrickle, GeneratedAPI.IceTrickle, nameof(GeneratedAPI.IceTrickle),
                    cancellationToken, response => response.Error);
            }
            else
            {
                _pendingIceTrickleRequests.Add(iceTrickle);
            }
        }

        private void UpdateAudioRecording(bool force = false)
        {
            var track = ResumeAudioTrack;
            if (NativeAudioCaptureHandlerForTests != null)
            {
                var shouldRecordForTests = _activeAudioRecordingDevice.IsValid && IsPublisherAudioPublished;
                TryApplyNativeAudioCaptureUpdate(
                    nativeAudioInUse: true,
                    track: track,
                    shouldRecord: shouldRecordForTests,
                    now: _timeService.Time,
                    force: force,
                    applyCapture: NativeAudioCaptureHandlerForTests);
                return;
            }

            if (track == null || !UseNativeAudioBindings)
            {
                _logs.WarningIfDebug($"RtcSession.UpdateAudioRecording -> IGNORE because active audio track is null ({track == null}) or native audio bindings are disabled ({!UseNativeAudioBindings})");
                return;
            }

#if STREAM_NATIVE_AUDIO
            var shouldRecord = _activeAudioRecordingDevice.IsValid && IsPublisherAudioPublished;
            TryApplyNativeAudioCaptureUpdate(
                nativeAudioInUse: true,
                track: track,
                shouldRecord: shouldRecord,
                now: _timeService.Time,
                force: force,
                applyCapture: start =>
                {
                    if (start)
                    {
                        //StreamTODO: implement proper passing deviceID -> for Android and IOS we're skipping the deviceID
                        //because they operate on audio routing instead of actual devices. The underlying native implementation for Android let's OS pick the preferred device

                        // Configure session BEFORE capture so VPIO opens with HW AEC/NS/AGC from sample 0.
                        EnsureIOSAudioSessionReadyForVPIO($"{nameof(UpdateAudioRecording)} StartLocalAudioCapture");

                        _logs.WarningIfDebug("RtcSession.UpdateAudioRecording -> START local audio capture");
                        track.StartLocalAudioCapture(-1, AudioInputSampleRate);

#if UNITY_IOS && !UNITY_EDITOR
                        if (!Libs.iOSAudioManagers.IOSAudioManager.IsHardwareNoiseCancellationActive)
                        {
                            _logs.Warning(
                                "RtcSession.UpdateAudioRecording -> iOS hardware noise cancellation (VoiceProcessingIO) NOT active. "
                                + "AEC/NS/AGC will not be applied. Check that no other plugin overrode AVAudioSession mode.");
                        }
#endif
                    }
                    else
                    {
                        _logs.WarningIfDebug("RtcSession.UpdateAudioRecording -> STOP local audio capture");
                        StopNativeAudioCapture(track);

                        // Do NOT deactivate the AVAudioSession on mute: the duplex VPIO unit is
                        // shared with playback and would also stop, killing remote audio. The
                        // session is deactivated in StopAsync after both directions are torn down.
                    }
                });
#endif
        }

        /// <summary>
        /// Coalesces rapid native audio capture start/stop transitions within
        /// <see cref="NativeAudioCaptureCooldownSeconds"/> while applying normal single transitions immediately.
        /// </summary>
        private bool TryApplyNativeAudioCaptureUpdate(
            bool nativeAudioInUse,
            AudioStreamTrack track,
            bool shouldRecord,
            float now,
            bool force,
            Action<bool> applyCapture)
        {
            if (!nativeAudioInUse)
            {
                return false;
            }

            var sameTrack = ReferenceEquals(_nativeAudioCaptureTrack, track);
            if (!force && sameTrack && _nativeAudioCaptureStarted == shouldRecord)
            {
                _nativeAudioCaptureSyncPending = false;
                return false;
            }

            if (!force && sameTrack && (now - _lastNativeAudioCaptureTransitionTime) < NativeAudioCaptureCooldownSeconds)
            {
                _nativeAudioCaptureSyncPending = true;
                _nativeAudioCaptureSyncDueTime = now + NativeAudioCaptureCooldownSeconds;
                return false;
            }

            _nativeAudioCaptureSyncPending = false;
            _nativeAudioCaptureTrack = track;
            _nativeAudioCaptureStarted = shouldRecord;
            _lastNativeAudioCaptureTransitionTime = now;
            applyCapture?.Invoke(shouldRecord);
            return true;
        }

        private void TryExecutePendingNativeAudioCaptureUpdate()
        {
            if (!_nativeAudioCaptureSyncPending || !IsNativeAudioCaptureActive ||
                _timeService.Time < _nativeAudioCaptureSyncDueTime)
            {
                return;
            }

            _nativeAudioCaptureSyncPending = false;
            UpdateAudioRecording();
        }

        /// <summary>
        /// Flushes a cooldown-deferred native audio capture transition immediately before Unity pauses
        /// <see cref="Update"/> in the background.
        /// </summary>
        internal void FlushPendingNativeAudioCaptureUpdate()
        {
            if (!_nativeAudioCaptureSyncPending || !IsNativeAudioCaptureActive)
            {
                return;
            }

            _nativeAudioCaptureSyncPending = false;
            UpdateAudioRecording(force: true);
        }

        private void NoteNativeAudioCaptureStateAfterResume(bool restartedCapture)
        {
            _nativeAudioCaptureSyncPending = false;
            if (restartedCapture)
            {
                _nativeAudioCaptureTrack = ResumeAudioTrack;
                _nativeAudioCaptureStarted = true;
                _lastNativeAudioCaptureTransitionTime = _timeService.Time;
                return;
            }

            if (_nativeAudioCaptureStarted)
            {
                _nativeAudioCaptureTrack = ResumeAudioTrack;
                _nativeAudioCaptureStarted = false;
                _lastNativeAudioCaptureTransitionTime = _timeService.Time;
                if (NativeAudioCaptureHandlerForTests != null)
                {
                    NativeAudioCaptureHandlerForTests(false);
                }
#if STREAM_NATIVE_AUDIO
                else if (UseNativeAudioBindings)
                {
                    StopNativeAudioCapture(ResumeAudioTrack);
                }
#endif
            }
        }

#if STREAM_NATIVE_AUDIO
        private void StopNativeAudioCapture(AudioStreamTrack primaryTrack)
        {
            primaryTrack?.StopLocalAudioCapture();
            if (_migratingFromPublisher?.PublisherAudioTrack != null &&
                !ReferenceEquals(_migratingFromPublisher.PublisherAudioTrack, primaryTrack))
            {
                _migratingFromPublisher.PublisherAudioTrack.StopLocalAudioCapture();
            }
        }
#endif

        private void ResetNativeAudioCaptureState()
        {
            _nativeAudioCaptureTrack = null;
            _nativeAudioCaptureStarted = false;
            _nativeAudioCaptureSyncPending = false;
            _nativeAudioCaptureSyncDueTime = 0f;
            _lastNativeAudioCaptureTransitionTime = float.NegativeInfinity;
        }

        /// <summary>
        /// Snapshots <see cref="StreamAudioConfig.IosMixWithOthers"/> once when a call takes iOS
        /// audio ownership and passes it to the native session owner before the first activation.
        /// </summary>
        internal void AcquireIosAudioSessionOwnershipIfNeeded()
        {
            if (_iosAudioOwnershipActive)
            {
                return;
            }

            _iosAudioOwnershipActive = true;
            _iosMixWithOthersSnapshot = _config.Audio.IosMixWithOthers;

            if (IosAudioOwnershipHandlerForTests != null)
            {
                IosAudioOwnershipHandlerForTests(_iosMixWithOthersSnapshot);
                return;
            }

#if UNITY_IOS && !UNITY_EDITOR
            var backgroundAudioEligible = MobileBackgroundAudio.IsCompiledIn && !_config.Audio.SuspendAudioOnBackground;
            Libs.iOSAudioManagers.IOSAudioManager.EnsureNativeRecoveryBridgeReady();
            Libs.iOSAudioManagers.IOSAudioManager.SetMixWithOthers(_iosMixWithOthersSnapshot);
            WebRTC.AcquireAudioRecoveryOwner(
                backgroundAudioEligible,
                _iosMixWithOthersSnapshot,
                Libs.iOSAudioManagers.IOSAudioManager.GetOutputRoute(),
                CapturePermissionRequests.HasPermission(CapturePermissionKind.Microphone),
                _activeAudioRecordingDevice.IsValid);
#endif
        }

        private void ResetIosAudioSessionOwnership()
        {
            if (!_iosAudioOwnershipActive)
            {
                return;
            }

            _iosAudioOwnershipActive = false;
            _iosMixWithOthersSnapshot = false;
#if UNITY_IOS && !UNITY_EDITOR
            WebRTC.ReleaseAudioRecoveryOwner();
#endif
            IosAudioOwnershipHandlerForTests?.Invoke(null);
        }

        /// <summary>
        /// Configure the iOS AVAudioSession for VPIO (PlayAndRecord + VideoChat) before
        /// opening the duplex audio unit. Verifies the result and retries once to catch
        /// races with other components reasserting the session. No-op on non-iOS targets.
        /// </summary>
        private void EnsureIOSAudioSessionReadyForVPIO(string callerContext)
        {
            AcquireIosAudioSessionOwnershipIfNeeded();
#if UNITY_IOS && !UNITY_EDITOR
            var configureOk = Libs.iOSAudioManagers.IOSAudioManager.ConfigureForWebRTC();
            if (configureOk && Libs.iOSAudioManagers.IOSAudioManager.IsHardwareNoiseCancellationActive)
            {
                return;
            }

            configureOk = Libs.iOSAudioManagers.IOSAudioManager.ConfigureForWebRTC();
            if (!configureOk || !Libs.iOSAudioManagers.IOSAudioManager.IsHardwareNoiseCancellationActive)
            {
                _logs.Error(
                    $"RtcSession.{nameof(EnsureIOSAudioSessionReadyForVPIO)} ({callerContext}): session not VPIO-ready after retry. "
                    + "Next StartAudio call may fail with '!rec'. See [StreamVideo iOS Audio] device log for NSError details.");
            }
#endif
        }

        private void OnSfuJoinResponse(JoinResponse joinResponse)
        {
            //StreamTODO: what if left the call and started a new one but the JoinResponse belongs to the previous session?

            _sfuTracer?.Trace(PeerConnectionTraceKey.JoinRequest, joinResponse);

            // Run before ProcessMessages dequeues the next event. DoJoin resumes after that drain.
            if (ActiveCall != null && joinResponse != null)
            {
                ActiveCall.UpdateFromSfu(joinResponse);
                TryAssignAllPendingTracks();
            }

            // Candidates gathered before the join response were buffered by SendIceTrickleAsync
            var cancellationToken = GetCurrentCancellationTokenOrDefault();
            foreach (var iceTrickle in _pendingIceTrickleRequests)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    break;
                }

                RpcCallAsync(iceTrickle, GeneratedAPI.IceTrickle, nameof(GeneratedAPI.IceTrickle),
                    cancellationToken, response => response.Error).LogIfFailed();
            }
            
            _pendingIceTrickleRequests.Clear();
        }

        private void OnSfuIceTrickle(SfuICETrickle iceTrickle)
        {
            _sfuTracer?.Trace(PeerConnectionTraceKey.AddIceCandidate, iceTrickle);

            //StreamTodo: better to wrap in separate structure and not depend on a specific WebRTC implementation
            var iceCandidateInit = _serializer.Deserialize<RTCIceCandidateInit>(iceTrickle.IceCandidate);

            switch (iceTrickle.PeerType.ToStreamPeerType())
            {
                case StreamPeerType.Publisher:
                    Publisher.AddIceCandidate(iceCandidateInit);
                    break;
                case StreamPeerType.Subscriber:
                    Subscriber.AddIceCandidate(iceCandidateInit);
                    break;
                default:
                    throw new ArgumentOutOfRangeException();
            }
        }

        /**
     * This is called when the SFU sends us an offer.
     * Offers are processed one at a time so rapid back-to-back renegotiations cannot race.
     */
        private async void OnSfuSubscriberOffer(SubscriberOffer subscriberOffer)
        {
#if STREAM_DEBUG_ENABLED
            _logs.Warning("OnSfuSubscriberOffer");
#endif

            var cancellationToken = _subscriberSignaling?.Token ?? GetCurrentCancellationTokenOrDefault();
            if (cancellationToken.IsCancellationRequested || _stopRequestedDuringJoin)
            {
                return;
            }

            var recovery = _fastSubscriber;
            var negotiationLock = _subscriberNegotiationLock;
            var subscriber = Subscriber;
            recovery?.BeginNegotiation();
            try
            {
                await negotiationLock.WaitAsync(cancellationToken);
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await NegotiateSubscriberOfferAsync(subscriberOffer, cancellationToken);
                    if (subscriber != null && subscriber == Subscriber && !cancellationToken.IsCancellationRequested)
                    {
                        _firstSubscriberAnswer = FirstSubscriberAnswer.Succeeded;
                    }
                }
                finally
                {
                    // A failed or cancelled answer must not block future ICE restarts.
                    // Only release the peer that owned this offer, never its replacement.
                    subscriber?.ResetIceRestart();
                    negotiationLock.Release();
                }
            }
            catch (Exception) when (cancellationToken.IsCancellationRequested || _stopRequestedDuringJoin)
            {
                // The socket or subscriber was superseded. It cannot fail the next FAST attempt.
            }
            catch (DisposedDuringOperationException)
            {
                // Expected during shutdown
            }
            catch (Exception e)
            {
                if (recovery != null && recovery == _fastSubscriber)
                {
                    RequireRecovery(WebsocketReconnectStrategy.Rejoin);
                }
                else if (recovery == null && subscriber != null && subscriber == Subscriber &&
                         _firstSubscriberAnswer == FirstSubscriberAnswer.Pending)
                {
                    // A local description does not mean the SFU accepted the answer.
                    // A later successful offer on this peer can still cancel the pending recovery.
                    _firstSubscriberAnswer = FirstSubscriberAnswer.Failed;
                }
                _subscriberTracer?.Trace(PeerConnectionTraceKey.NegotiateErrorSubmit, e.Message ?? "unknown");
                _logs.Exception(e);
            }
            finally
            {
                recovery?.EndNegotiation();
            }
        }

        protected virtual async Task NegotiateSubscriberOfferAsync(SubscriberOffer subscriberOffer,
            CancellationToken cancellationToken)
        {
            _sfuTracer?.Trace(PeerConnectionTraceKey.SetRemoteDescription, subscriberOffer);

            var rtcSessionDescription = new RTCSessionDescription
            {
                type = RTCSdpType.Offer,
                sdp = subscriberOffer.Sdp
            };

            try
            {
                await Subscriber.SetRemoteDescriptionAsync(rtcSessionDescription, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                Subscriber.ThrowDisposedDuringOperationIfNull();
                Subscriber.HasReceivedRemoteDescription = true;
                Subscriber.AddPendingIceCandidates();
            }
            catch (Exception e)
            {
                _subscriberTracer?.Trace(PeerConnectionTraceKey.NegotiateErrorSetRemoteDescription,
                    e.Message ?? "unknown");
                throw;
            }

            var answer = await Subscriber.CreateAnswerAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            Subscriber.ThrowDisposedDuringOperationIfNull();

            //StreamTodo: mangle SDP

            try
            {
                await Subscriber.SetLocalDescriptionAsync(ref answer, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                Subscriber.ThrowDisposedDuringOperationIfNull();
            }
            catch (Exception e)
            {
                _subscriberTracer?.Trace(PeerConnectionTraceKey.NegotiateErrorSetLocalDescription,
                    e.Message ?? "unknown");
                throw;
            }

            var sendAnswerRequest = new SendAnswerRequest
            {
                PeerType = PeerType.Subscriber,
                Sdp = answer.sdp,
                SessionId = SessionId.ToString()
            };

            var result = await RpcCallAsync(sendAnswerRequest, GeneratedAPI.SendAnswer, nameof(GeneratedAPI.SendAnswer),
                cancellationToken, response => response.Error);
            cancellationToken.ThrowIfCancellationRequested();
            if (result.Error != null)
            {
                throw new NegotiationException(result.Error.Code);
            }
            Subscriber.ThrowDisposedDuringOperationIfNull();
        }

        private void OnSfuTrackUnpublished(TrackUnpublished trackUnpublished)
        {
            _sfuTracer?.Trace(PeerConnectionTraceKey.OnTrack, trackUnpublished);

            var sessionId = trackUnpublished.SessionId;
            var type = trackUnpublished.Type.ToPublicEnum();
            var cause = trackUnpublished.Cause;

            // StreamTODO: test if this works well with other user muting this user
            var updateLocalParticipantState
                = cause != TrackUnpublishReason.Unspecified && cause != TrackUnpublishReason.UserMuted;

            // Optionally available. Read TrackUnpublished.participant comment in events.proto
            var participantSfuDto = trackUnpublished.Participant;

            var participant = FindParticipantBySessionId(sessionId);
            var createdFromDto = false;
            if (participant == null && participantSfuDto != null)
            {
                participant = EnsureParticipantFromSfuDto(null, participantSfuDto);
                createdFromDto = participant != null;
            }

            if (participant != null)
            {
                if (participant.IsLocalParticipant)
                {
                    if (!createdFromDto && participantSfuDto != null)
                    {
                        participant.UpdateIdentityFromSfu(participantSfuDto);
                    }

                    if (type != TrackType.Unspecified)
                    {
                        participant.RemovePublishedTrack(type);
                    }

                    participant.ClearTrackPausedByServer(type);

                    if (updateLocalParticipantState)
                    {
                        UpdateLocalPublisherTrackState(type, isEnabled: false);
                    }
                }
                else
                {
                    participant.ApplyRemoteTrackUnpublished(type, createdFromDto ? null : participantSfuDto);
                }

                ActiveCall?.NotifyTrackStateChanged(participant, type, isEnabled: false);
                if (!participant.IsLocalParticipant)
                {
                    ReconcileRemoteVideoSubscriptions();
                    TryReattachDetachedVideoTracks();
                }
            }

            QueueTracksSubscriptionRequest();

            TryAssignPendingTracks(GetTrackLookupPrefix(participant, participantSfuDto));

            //StreamTodo: raise an event so user can react to track unpublished? Otherwise the video will just freeze
        }

        private void OnSfuTrackPublished(TrackPublished trackPublished)
        {
            _sfuTracer?.Trace(PeerConnectionTraceKey.OnTrack, trackPublished);

            var sessionId = trackPublished.SessionId;
            var type = trackPublished.Type.ToPublicEnum();

            // Optionally available. Read TrackUnpublished.participant comment in events.proto
            var participantSfuDto = trackPublished.Participant;

            var participant = FindParticipantBySessionId(sessionId);
            var createdFromDto = false;
            if (participant == null && participantSfuDto != null)
            {
                participant = EnsureParticipantFromSfuDto(null, participantSfuDto);
                createdFromDto = participant != null;
            }

            if (participant != null)
            {
                if (participant.IsLocalParticipant)
                {
                    // A local TrackPublished is an echo of our own publish or unmute. Applying it to local
                    // publisher state lets a late echo (for example from a resume unsuspend) undo a newer
                    // local disable.
                    if (!createdFromDto && participantSfuDto != null)
                    {
                        participant.UpdateIdentityFromSfu(participantSfuDto);
                    }

                    if (type != TrackType.Unspecified)
                    {
                        participant.AddPublishedTrack(type);
                    }
                }
                else
                {
                    participant.ApplyRemoteTrackPublished(type, createdFromDto ? null : participantSfuDto);
                }

                ActiveCall?.NotifyTrackStateChanged(participant, type, isEnabled: true);
                if (!participant.IsLocalParticipant)
                {
                    ReconcileRemoteVideoSubscriptions();
                    TryReattachDetachedVideoTracks();
                }
            }

            QueueTracksSubscriptionRequest();

            TryAssignPendingTracks(GetTrackLookupPrefix(participant, participantSfuDto));
        }

        private void UpdateLocalPublisherTrackState(TrackType trackType, bool isEnabled)
        {
            //StreamTODO: most probably expose RtcSession TrackStateChanged event so that AudioDeviceManager can subscribe
            switch (trackType)
            {
                case TrackType.Unspecified:
                    break;
                case TrackType.Audio:
                    TrySetPublisherAudioTrackEnabled(isEnabled);
                    break;
                case TrackType.Video:
                    TrySetPublisherVideoTrackEnabled(isEnabled);
                    break;
                case TrackType.ScreenShare:
                    if (!isEnabled)
                    {
                        StopScreenShareCapture(notifySfu: false);
                    }

                    break;
                case TrackType.ScreenShareAudio:
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(trackType), trackType, null);
            }
        }

        private async void OnReconnectionNeeded(WebsocketReconnectStrategy strategy, string reason,
            StreamPeerType peerType)
        {
            try
            {
                _logs.WarningIfDebug($"Reconnect triggered by {nameof(OnReconnectionNeeded)}");
                if (strategy == WebsocketReconnectStrategy.Fast && _sfuWebSocket != null)
                {
                    if (IsReconnectInProgress)
                    {
                        return;
                    }
                    var socket = _sfuWebSocket;
                    await socket.DisconnectWithoutLeaveAsync(
                        WebSocketCloseStatus.NormalClosure,
                        "Closing WS after signal lost");
                    if (socket != _sfuWebSocket)
                    {
                        return;
                    }
                }

                await Reconnect(strategy, reason);
            }
            catch (Exception e)
            {
                //Js logs reconnect errors as warning only
                _logs.Warning($"[Reconnect] Reconnection error from {peerType}, Reason: `{reason}`. Error: `{e}`");
            }
        }

        private (WebsocketReconnectStrategy strategy, string reason)? _pendingReconnectRequest;

        /// <summary>
        /// Stores a reconnect requested off the main thread. <see cref="Update"/> runs it. A FAST request
        /// does not replace a pending REJOIN or MIGRATE, because FAST cannot recover what those were requested for.
        /// </summary>
        internal void QueuePendingReconnectRequest(WebsocketReconnectStrategy strategy, string reason)
        {
            var pending = _pendingReconnectRequest;
            var pendingNeedsNewSession = pending.HasValue &&
                                         (pending.Value.strategy == WebsocketReconnectStrategy.Rejoin ||
                                          pending.Value.strategy == WebsocketReconnectStrategy.Migrate);
            if (pendingNeedsNewSession && strategy == WebsocketReconnectStrategy.Fast)
            {
                return;
            }

            _pendingReconnectRequest = (strategy, reason);
        }

        private void TryExecutePendingReconnectRequest()
        {
            var pendingRequest = _pendingReconnectRequest;
            _pendingReconnectRequest = default;

            // Offers can fail during join, including while a REJOIN still owns the guard.
            // An existing request already replaces this peer (CanAttemptFast rejects it).
            if (_firstSubscriberAnswer == FirstSubscriberAnswer.Failed && !pendingRequest.HasValue &&
                CallState == CallingState.Joined && !IsJoinInProgress && !IsReconnectInProgress && !_stopRequestedDuringJoin)
            {
                pendingRequest = (WebsocketReconnectStrategy.Rejoin, "Subscriber negotiation failed");
            }

            if (pendingRequest.HasValue)
            {
                Reconnect(pendingRequest.Value.strategy, pendingRequest.Value.reason).LogIfFailed();
            }
        }

        protected virtual async Task ReconnectFast()
        {
            _sfuTracer?.Trace(PeerConnectionTraceKey.FastReconnect, new { Reason = _reconnectReason });
            _reconnectStrategy = WebsocketReconnectStrategy.Fast;
            _fastSubscriber = new FastSubscriberRecovery();
            try
            {
                CallState = CallingState.Reconnecting;
                await DoJoin(_joinCallData, GetCurrentCancellationTokenOrDefault());
                ValidateFastReconnect();

                // Refresh state only after subscriber recovery.
                if (_lowLevelClient?.InternalVideoClientApi != null && ActiveCall != null)
                {
                    var token = _subscriberSignaling.Token;
                    var getCallResponse
                        = await _lowLevelClient.InternalVideoClientApi.GetCallAsync(ActiveCall.Type, ActiveCall.Id,
                            new GetOrCreateCallRequestInternalDTO(), token);
                    token.ThrowIfCancellationRequested();
                    ValidateFastReconnect();
                    if (getCallResponse != null)
                    {
                        _cache?.TryCreateOrUpdate(getCallResponse);
                    }
                }
                await WaitForFastSubscriberAsync();
            }
            finally
            {
                _fastSubscriber.Dispose();
                _fastSubscriber = null;
            }
        }

        protected virtual async Task ReconnectRejoin()
        {
            _reconnectStrategy = WebsocketReconnectStrategy.Rejoin;
            CallState = CallingState.Reconnecting;
            await DoJoin(_joinCallData, GetCurrentCancellationTokenOrDefault());

            // Don't re-enable published tracks here. That would undo a mute made while the rejoin was in flight.
            RestoreSubscribedTracks();
        }

        protected virtual Task ReconnectRetryDelay(int failedAttempts)
            => DelayAsync(GetReconnectRetryInterval(failedAttempts, _reconnectRetryRandom.NextDouble()),
                GetCurrentCancellationTokenOrDefault());

        /// <summary>
        /// Moves the session to a new SFU. The old SFU keeps media flowing until the new SFU sends
        /// <see cref="ParticipantMigrationComplete"/>. Throwing hands over to <see cref="Reconnect"/>, which falls back to REJOIN.
        /// </summary>
        protected virtual async Task ReconnectMigrate()
        {
            _reconnectStrategy = WebsocketReconnectStrategy.Migrate;
            CallState = CallingState.Migrating;

            var migrationComplete = BeginMigration();
            var completed = false;
            try
            {
                await DoJoin(_joinCallData, GetCurrentCancellationTokenOrDefault());

                if (_stopRequestedDuringJoin || CallState == CallingState.Leaving || CallState == CallingState.Left)
                {
                    return;
                }

                CallState = CallingState.Migrating;
                RestoreSubscribedTracks();

                await WaitForMigrationCompleteAsync(migrationComplete);

                if (_stopRequestedDuringJoin || CallState == CallingState.Leaving || CallState == CallingState.Left)
                {
                    return;
                }

                completed = true;
                StoreJoinCallData(_joinCallData.WithoutMigration());
                _reconnectAnnouncedTracks.Clear();
                CallState = CallingState.Joined;
            }
            finally
            {
                EndMigration(completed);

                // Disposing the old publisher stops its native capture, which the device may share with the new track.
                // A failed migration can leave this publisher in use, e.g. when going offline is followed by FAST.
                if (Publisher != null && !_stopRequestedDuringJoin &&
                    CallState != CallingState.Leaving && CallState != CallingState.Left)
                {
                    UpdateAudioRecording(force: true);
                }
            }
        }

        /// <summary>
        /// Takes the current SFU socket and peer connections aside. They stay up for the migration, but only the
        /// completion event is read from the old socket, and the old peer connections no longer signal.
        /// </summary>
        private Task BeginMigration()
        {
            CaptureAnnouncedTracksForReconnect();
            EndMigration(completed: false);

            _migrationCompleteTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            var previousSfuWebSocket = _sfuWebSocket;
            if (previousSfuWebSocket != null)
            {
                UnsubscribeFromSfuEvents(previousSfuWebSocket);
                previousSfuWebSocket.DebugMarkAsOld();
                previousSfuWebSocket.ParticipantMigrationComplete += OnSfuWebSocketOnParticipantMigrationComplete;
                _sfuWebSocket = null;
            }

            _migratingFromSfuWebSocket = previousSfuWebSocket;

            _migratingFromPublisher = UnbindPublisher();
            _migratingFromPublisher?.Detach();

            _migratingFromSubscriber = UnbindSubscriber();
            _migratingFromSubscriber?.Detach();

            return _migrationCompleteTcs.Task;
        }

        private void CaptureAnnouncedTracksForReconnect()
        {
            var tracks = (Publisher ?? _migratingFromPublisher)?.GetAnnouncedTracksForReconnect()?.ToList();
            if (tracks != null && tracks.Count > 0)
            {
                _reconnectAnnouncedTracks.Clear();
                _reconnectAnnouncedTracks.AddRange(tracks);
            }
        }

        private IReadOnlyList<TrackInfo> GetAnnouncedTracksForReconnect()
        {
            if (_reconnectStrategy == WebsocketReconnectStrategy.Unspecified)
            {
                return Array.Empty<TrackInfo>();
            }

            CaptureAnnouncedTracksForReconnect();
            return _reconnectAnnouncedTracks;
        }

        private async Task WaitForMigrationCompleteAsync(Task migrationComplete)
        {
            using var delayCts = new CancellationTokenSource();
            var timeoutTask = DelayAsync(MigrationCompleteTimeout, delayCts.Token);
            var completedTask = await Task.WhenAny(migrationComplete, timeoutTask);
            delayCts.Cancel();

            if (completedTask != migrationComplete)
            {
                throw new TimeoutException(
                    $"SFU migration did not complete within {MigrationCompleteTimeout.TotalSeconds:0.##}s.");
            }

            await migrationComplete;
        }

        /// <summary>
        /// Releases what <see cref="BeginMigration"/> set aside. After a completed migration the old socket closes
        /// without a leave request, because the session id now lives on the new SFU. Otherwise the old session leaves.
        /// </summary>
        private void EndMigration(bool completed)
        {
            _migrationCompleteTcs?.TrySetCanceled();
            _migrationCompleteTcs = null;

            if (_migratingFromPublisher != null)
            {
                CaptureSettledCameraOrientation(_migratingFromPublisher);
                _migratingFromPublisher.Dispose();
                _migratingFromPublisher = null;
            }

            if (_migratingFromSubscriber != null)
            {
                _migratingFromSubscriber.Dispose();
                _migratingFromSubscriber = null;
            }

            var previousSfuWebSocket = _migratingFromSfuWebSocket;
            _migratingFromSfuWebSocket = null;
            if (previousSfuWebSocket != null)
            {
                var reason = completed ? "Migrated to a new SFU" : "Migration did not complete";
                ClosePreviousSfuWebSocketAsync(previousSfuWebSocket, reason, sendLeaveCallRequest: !completed)
                    .LogIfFailed();
            }
        }

        private void RestoreSubscribedTracks()
        {
            TryExecuteSubscribeToTracks();
        }

        internal void SendLatestMuteState(TrackType trackType, bool isEnabled)
        {
            _ = isEnabled;
            IncrementMuteGeneration(trackType);
            // A newer local toggle supersedes any pending retry of an older failed send.
            SetMuteRetryPending(trackType, false);
            if (ActiveCall == null || IsMuteSyncInFlight(trackType))
            {
                return;
            }

            StartMuteSyncDrain(trackType, GetCurrentCancellationTokenOrDefault()).LogIfFailed();
        }

        private Task StartMuteSyncDrain(TrackType trackType, CancellationToken cancellationToken)
        {
            var runId = BeginMuteSyncRun(trackType);
            var task = DrainMuteStateAsync(trackType, runId, cancellationToken);
            SetMuteSyncTask(trackType, task);
            return task;
        }

        /// <summary>
        /// Serializes mute RPCs per track type (single-flight). Rapid toggles coalesce while one RPC
        /// is in flight and immediately send the latest requested state once it completes, preventing
        /// concurrent out-of-order SFU requests and resend storms.
        /// A transient failure on the latest generation is retried while the call is joining or joined,
        /// because the SFU keeps the last mute it applied and SetPublisher does not clear it.
        /// </summary>
        private async Task DrainMuteStateAsync(TrackType trackType, int runId, CancellationToken cancellationToken)
        {
            try
            {
                while (ActiveCall != null && IsCurrentMuteSyncRun(trackType, runId) &&
                       !cancellationToken.IsCancellationRequested)
                {
                    var generation = CurrentMuteGeneration(trackType);
                    var isEnabled = IsPublisherTrackPublished(trackType);
                    SetMuteLastAttemptedGeneration(trackType, generation);

                    // A pending timer must not duplicate a newer send while it is in flight.
                    SetMuteRetryPending(trackType, false);
                    _logs.InfoIfDebug("[Mute] Sending " + trackType + " muted=" + !isEnabled + " generation="
                                      + generation);
                    UpdateMuteStatesResponse response;
                    try
                    {
                        response = await UpdateMuteStateAsync(trackType, isEnabled, generation, cancellationToken);
                    }
                    catch (Exception e) when (!cancellationToken.IsCancellationRequested)
                    {
                        if (!IsCurrentMuteSyncRun(trackType, runId))
                        {
                            return;
                        }

                        if (!IsLatestMuteGeneration(trackType, generation))
                        {
                            _logs.InfoIfDebug("[Mute] Stale " + trackType + " mute failure for generation " + generation
                                              + ", sending latest state.");
                            continue;
                        }

                        SetMuteRetryPending(trackType, IsRetryableMuteFailure(e));
                        throw;
                    }

                    if (!IsCurrentMuteSyncRun(trackType, runId))
                    {
                        return;
                    }

                    if (!IsLatestMuteGeneration(trackType, generation))
                    {
                        _logs.InfoIfDebug("[Mute] Stale " + trackType + " mute response for generation " + generation
                                          + ", sending latest state.");
                        continue;
                    }

                    SetMuteRetryPending(trackType, IsRetryableSfuError(response.Error));
                    if (response.Error != null)
                    {
                        _logs.Warning("[Mute] " + trackType + " mute rejected: " + response.Error.Message);
                        return;
                    }

                    _logs.InfoIfDebug("[Mute] Sent " + trackType + " muted=" + !isEnabled + " generation="
                                      + generation);
                    return;
                }
            }
            finally
            {
                EndMuteSyncRun(trackType, runId);
            }
        }

        internal static bool IsLatestMuteGeneration(int requestGeneration, int latestGeneration)
            => requestGeneration == latestGeneration;

        private bool IsLatestMuteGeneration(TrackType trackType, int generation)
            => IsLatestMuteGeneration(generation, CurrentMuteGeneration(trackType));

        private static bool IsRetryableMuteFailure(Exception exception)
        {
            // Non-2xx Twirp responses throw instead of returning an SFU error with ShouldRetry.
            // GeneratedAPI.createException uses Enum.TryParse, which resets unrecognized codes to NoError.
            if (exception is GeneratedAPI.Exception rpcError)
            {
                return rpcError.Type == GeneratedAPI.ErrorCode.Unavailable ||
                       rpcError.Type == GeneratedAPI.ErrorCode.Deadline_Exceeded ||
                       rpcError.Type == GeneratedAPI.ErrorCode.Resource_Exhausted ||
                       rpcError.Type == GeneratedAPI.ErrorCode.Aborted ||
                       rpcError.Type == GeneratedAPI.ErrorCode.Internal ||
                       rpcError.Type == GeneratedAPI.ErrorCode.Unknown ||
                       rpcError.Type == GeneratedAPI.ErrorCode.NoError;
            }

            return exception is HttpRequestException || exception is TimeoutException ||
                   exception is OperationCanceledException || exception is System.IO.IOException;
        }

        private Task<UpdateMuteStatesResponse> UpdateMuteStateAsync(TrackType trackType, bool isEnabled,
            int generation, CancellationToken cancellationToken)
        {
            return RpcCallAsync(new UpdateMuteStatesRequest
                {
                    SessionId = SessionId.ToString(),
                    MuteStates =
                    {
                        new TrackMuteState
                        {
                            TrackType = trackType.ToInternalEnum(),
                            Muted = !isEnabled
                        }
                    }
                }, GeneratedAPI.UpdateMuteStates, nameof(GeneratedAPI.UpdateMuteStates), cancellationToken,
                response => response.Error,
                canContinueRetrying: () => IsLatestMuteGeneration(trackType, generation));
        }

        private async Task NotifyCurrentMuteStatesAsync(CancellationToken joinCallToken)
        {
            if (ActiveCall == null)
            {
                return;
            }

            //StreamTODO: combine into single API call
            await TryResendMuteStateAsync(TrackType.Audio, joinCallToken);
            await TryResendMuteStateAsync(TrackType.Video, joinCallToken);
            if (_publisherScreenShareTrackIsEnabled || Publisher?.PublisherScreenShareTrack != null)
            {
                await TryResendMuteStateAsync(TrackType.ScreenShare, joinCallToken);
            }
        }

        /// <summary>
        /// A failed resend must not fail the join or skip the other track. Only a cancelled join propagates.
        /// DrainMuteStateAsync owns the retry decision for the current generation.
        /// </summary>
        private async Task TryResendMuteStateAsync(TrackType trackType, CancellationToken joinCallToken)
        {
            if (ActiveCall == null)
            {
                return;
            }

            var targetGeneration = IncrementMuteGeneration(trackType);
            SetMuteRetryPending(trackType, false);
            try
            {
                if (IsMuteSyncInFlight(trackType))
                {
                    var activeTask = GetMuteSyncTask(trackType);
                    if (activeTask != null)
                    {
                        await AwaitWithCancellationAsync(activeTask, joinCallToken);
                    }

                    if (ActiveCall == null || joinCallToken.IsCancellationRequested)
                    {
                        joinCallToken.ThrowIfCancellationRequested();
                        return;
                    }

                    if (GetMuteLastAttemptedGeneration(trackType) >= targetGeneration)
                    {
                        return;
                    }
                }

                if (ActiveCall != null && !IsMuteSyncInFlight(trackType))
                {
                    await StartMuteSyncDrain(trackType, joinCallToken);
                }
            }
            catch (Exception e) when (!joinCallToken.IsCancellationRequested)
            {
                _logs.Warning("[Mute] Resending " + trackType + " mute state failed: " + e.Message);
            }
        }

        private static async Task AwaitWithCancellationAsync(Task task, CancellationToken cancellationToken)
        {
            if (task.IsCompleted)
            {
                await task;
                return;
            }

            if (!cancellationToken.CanBeCanceled)
            {
                await task;
                return;
            }

            var cancelTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (cancellationToken.Register(() => cancelTcs.TrySetCanceled(cancellationToken)))
            {
                var completed = await Task.WhenAny(task, cancelTcs.Task);
                await completed;
            }
        }

        private static readonly TimeSpan MuteStateRetryDelay = TimeSpan.FromMilliseconds(500);

        private bool CanSyncMuteState
            => ActiveCall != null && !_stopRequestedDuringJoin &&
               (CallState == CallingState.Joined || CallState == CallingState.Joining);

        private bool CanRetainMuteRetry
            => CanSyncMuteState ||
               (ActiveCall != null && !_stopRequestedDuringJoin &&
                (CallState == CallingState.Reconnecting || CallState == CallingState.Migrating));

        private bool IsMuteRetryPending(TrackType trackType)
        {
            switch (trackType)
            {
                case TrackType.Video: return _videoMuteRetryPending;
                case TrackType.ScreenShare: return _screenShareMuteRetryPending;
                default: return _audioMuteRetryPending;
            }
        }

        private void SetMuteRetryPending(TrackType trackType, bool pending)
        {
            pending = pending && CanRetainMuteRetry;
            switch (trackType)
            {
                case TrackType.Video:
                    _videoMuteRetryPending = pending;
                    break;
                case TrackType.ScreenShare:
                    _screenShareMuteRetryPending = pending;
                    break;
                default:
                    _audioMuteRetryPending = pending;
                    break;
            }

            if (!pending || !CanSyncMuteState)
            {
                return;
            }

            int runId;
            switch (trackType)
            {
                case TrackType.Video:
                    if (_videoMuteRetryRunning)
                    {
                        return;
                    }

                    _videoMuteRetryRunning = true;
                    runId = ++_videoMuteRetryRunId;
                    break;
                case TrackType.ScreenShare:
                    if (_screenShareMuteRetryRunning)
                    {
                        return;
                    }

                    _screenShareMuteRetryRunning = true;
                    runId = ++_screenShareMuteRetryRunId;
                    break;
                default:
                    if (_audioMuteRetryRunning)
                    {
                        return;
                    }

                    _audioMuteRetryRunning = true;
                    runId = ++_audioMuteRetryRunId;
                    break;
            }

            RetryMuteStateAsync(trackType, runId).LogIfFailed();
        }

        private async Task RetryMuteStateAsync(TrackType trackType, int runId)
        {
            var retryToken = EnsureMuteRetryToken();
            try
            {
                while (CanSyncMuteState && IsMuteRetryPending(trackType))
                {
                    try
                    {
                        await DelayAsync(MuteStateRetryDelay, retryToken);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }

                    if (!CanSyncMuteState || !IsMuteRetryPending(trackType) || retryToken.IsCancellationRequested)
                    {
                        return;
                    }

                    if (IsMuteSyncInFlight(trackType))
                    {
                        return;
                    }

                    var enabled = IsPublisherTrackPublished(trackType);
                    var generation = CurrentMuteGeneration(trackType);
                    _logs.Warning("[Mute] Retrying " + trackType + " muted=" + !enabled + " generation="
                                  + generation);
                    try
                    {
                        await StartMuteSyncDrain(trackType, retryToken);
                    }
                    catch (Exception e) when (!retryToken.IsCancellationRequested)
                    {
                        _logs.Warning("[Mute] Retrying " + trackType + " mute state failed: " + e.Message);
                    }
                }
            }
            finally
            {
                var isCurrentRun = IsCurrentMuteRetryRun(trackType, runId);
                if (isCurrentRun)
                {
                    switch (trackType)
                    {
                        case TrackType.Video:
                            _videoMuteRetryRunning = false;
                            break;
                        case TrackType.ScreenShare:
                            _screenShareMuteRetryRunning = false;
                            break;
                        default:
                            _audioMuteRetryRunning = false;
                            break;
                    }
                }
            }
        }

        private CancellationToken EnsureMuteRetryToken()
        {
            if (_muteRetryCts == null)
            {
                _muteRetryCts = new CancellationTokenSource();
            }

            return _muteRetryCts.Token;
        }

        private void ResumePendingMuteRetries()
        {
            if (_audioMuteRetryPending)
            {
                SetMuteRetryPending(TrackType.Audio, true);
            }

            if (_videoMuteRetryPending)
            {
                SetMuteRetryPending(TrackType.Video, true);
            }

            if (_screenShareMuteRetryPending)
            {
                SetMuteRetryPending(TrackType.ScreenShare, true);
            }
        }

        private void CancelMuteStateRetry()
        {
            _audioMuteSyncInFlight = false;
            _videoMuteSyncInFlight = false;
            _screenShareMuteSyncInFlight = false;
            _audioMuteSyncRunId++;
            _videoMuteSyncRunId++;
            _screenShareMuteSyncRunId++;
            _audioMuteSyncTask = null;
            _videoMuteSyncTask = null;
            _screenShareMuteSyncTask = null;
            _needsPostNegotiateAudioMuteSync = false;
            _needsPostNegotiateVideoMuteSync = false;
            _audioMuteRetryPending = false;
            _videoMuteRetryPending = false;
            _screenShareMuteRetryPending = false;
            _audioMuteRetryRunning = false;
            _videoMuteRetryRunning = false;
            _screenShareMuteRetryRunning = false;

            if (_muteRetryCts == null)
            {
                return;
            }

            // Keep the source alive until the retry loop observes cancellation.
            _muteRetryCts.Cancel();
            _muteRetryCts = null;
        }

        /// <summary>
        /// Only creates a track that is wanted and not suspended, in a joined call. A failure is logged and does not
        /// fail the caller.
        /// </summary>
        private void TryCreateMissingPublisherTracks(bool audio, bool video)
        {
            var publisher = Publisher;
            audio = audio && IsPublisherAudioPublished;
            video = video && IsPublisherVideoPublished;
            if (CallState != CallingState.Joined || publisher == null || (!audio && !video))
            {
                return;
            }

            try
            {
                publisher.TryCreateMissingTracks(audio, video);
            }
            catch (Exception e)
            {
                _logs.Warning("Creating missing publisher tracks failed: " + e.Message);
            }
        }

        private void ApplyPublisherAudioOutputState(bool forceAudioRecording = false)
        {
            var published = IsPublisherAudioPublished;

            // The old SFU still receives this track until the migration completes
            if (_migratingFromPublisher?.PublisherAudioTrack != null)
            {
                _migratingFromPublisher.PublisherAudioTrack.Enabled = published;
            }

            if (Publisher?.PublisherAudioTrack == null)
            {
                // During SFU migration the migrating publisher's track may still be capturing.
                UpdateAudioRecording(force: forceAudioRecording);
                _logs.WarningIfDebug("[Audio] ApplyPublisherAudioOutputState -> track not available yet");
                return;
            }

            _logs.WarningIfDebug("[Audio] ApplyPublisherAudioOutputState published: " + published);

            Publisher.PublisherAudioTrack.Enabled = published;
            SendLatestMuteState(TrackType.Audio, published);
            UpdateAudioRecording(force: forceAudioRecording);
        }

        private void ApplyPublisherVideoOutputState()
        {
            if (_migratingFromPublisher?.PublisherVideoTrack != null)
            {
                _migratingFromPublisher.PublisherVideoTrack.Enabled = IsPublisherVideoPublished;
            }

            if (Publisher?.PublisherVideoTrack == null)
            {
                return;
            }

            var published = IsPublisherVideoPublished;
            Publisher.PublisherVideoTrack.Enabled = published;
            SendLatestMuteState(TrackType.Video, published);
        }

        private void OnSfuParticipantJoined(ParticipantJoined participantJoined)
        {
            _sfuTracer?.Trace("participantJoined", participantJoined);

            if (!AssertCallIdMatch(ActiveCall, participantJoined.CallCid, _logs))
            {
                return;
            }

            if (participantJoined.Participant == null)
            {
                return;
            }

            ActiveCall.UpdateFromSfu(participantJoined, _cache);

            //StreamTodo: optimize with StringBuilder
            var id = $"{participantJoined.Participant.UserId}({participantJoined.Participant.SessionId})";
            _logs.Info($"Participant: {id} joined");

            ReconcileRemoteVideoSubscriptions();
            TryReattachDetachedVideoTracks();

            TryAssignPendingTracks(participantJoined.Participant.TrackLookupPrefix);

            QueueTracksSubscriptionRequest();
        }

        private void OnSfuParticipantLeft(ParticipantLeft participantLeft)
        {
            _sfuTracer?.Trace("participantLeft", participantLeft);

            if (!AssertCallIdMatch(ActiveCall, participantLeft.CallCid, _logs))
            {
                return;
            }

            RemovePendingTracks(participantLeft.Participant?.TrackLookupPrefix);

            //StreamTodo: optimize with StringBuilder
            var id = $"{participantLeft.Participant?.UserId}({participantLeft.Participant?.SessionId})";
            _logs.Info($"Participant: {id} left");

            // ActiveCall.UpdateFromSfu removes the participant and triggers StreamCall.OnSessionParticipantRemoved,
            // which calls NotifyParticipantLeft(sessionId) after updating roster state and firing ParticipantLeft.
            ActiveCall.UpdateFromSfu(participantLeft, _cache);
        }

        private void OnSfuDominantSpeakerChanged(DominantSpeakerChanged dominantSpeakerChanged)
        {
            _sfuTracer?.Trace("dominantSpeakerChanged", dominantSpeakerChanged);
            ActiveCall.UpdateFromSfu(dominantSpeakerChanged, _cache);
        }

        private void OnSfuWebSocketOnError(SfuError sfuError)
        {
            AssertMainThread();

            _sfuTracer?.Trace(PeerConnectionTraceKey.SfuError, sfuError);

            var reconnectionStrategy = sfuError.ReconnectStrategy;

            _logs.WarningIfDebug(
                $"Sfu Error - Code: {sfuError.Error_.Code}, Message: {sfuError.Error_.Message}, ShouldRetry: {sfuError.Error_.ShouldRetry}");

            switch (reconnectionStrategy)
            {
                case WebsocketReconnectStrategy.Unspecified:
                    break;
                case WebsocketReconnectStrategy.Disconnect:
                    _logs.WarningIfDebug("SFU instructed to disconnect");
                    StopAsync("SFU instructed to disconnect", CallLeaveReason.ConnectionFailed).LogIfFailed();
                    break;
                case WebsocketReconnectStrategy.Fast:
                case WebsocketReconnectStrategy.Rejoin:
                case WebsocketReconnectStrategy.Migrate:
                    
                    _logs.WarningIfDebug($"Reconnect triggered by {nameof(OnSfuWebSocketOnError)}");

                    //StreamTODO: should this be awaited an this method should be async void?
                    var reason
                        = $"SFU Error -> msg: {sfuError.Error_.Message}, code: {sfuError.Error_.Code}, should retry: {sfuError.Error_.ShouldRetry}";
                    Reconnect(reconnectionStrategy, reason).LogIfFailed();

                    break;
                default:
                    throw new ArgumentOutOfRangeException(
                        $"Unhandled {nameof(sfuError)} case: `{reconnectionStrategy}` in {nameof(OnSfuWebSocketOnError)}");
            }
        }

        private void OnSfuPinsUpdated(PinsChanged pinsChanged)
        {
            _sfuTracer?.Trace("pinsChanged", pinsChanged);
            ActiveCall.UpdateFromSfu(pinsChanged, _cache);
        }

        private void OnSfuHealthCheck(HealthCheckResponse healthCheckResponse)
        {
            _sfuTracer?.Trace("healthCheck", healthCheckResponse);
            ActiveCall.UpdateFromSfu(healthCheckResponse, _cache);
            TryAssignAllPendingTracks();
        }

        private void OnSfuIceRestart(ICERestart iceRestart)
        {
            _sfuTracer?.Trace("iceRestart", iceRestart);

            // JS ignores Subscriber here ("the SFU controls the Subscriber PR and can restart ICE if needed").
            // Android and Swift both handle subscriber ICERestart by calling the iceRestart RPC, so there is no
            // clear cross-SDK verdict. We handle both peer types; worst case the subscriber restart is redundant
            // (an extra renegotiation round) and Subscriber.RestartIce() skips when negotiation is already in flight.
            switch (iceRestart.PeerType)
            {
                case PeerType.PublisherUnspecified:
                    RequestPublisherIceRestart();
                    break;
                case PeerType.Subscriber:
                    RequestSubscriberIceRestart();
                    break;
            }
        }

        protected virtual void RequestPublisherIceRestart()
            => Publisher?.TryRestartIce().LogIfFailed();

        protected virtual void RequestSubscriberIceRestart()
            => Subscriber?.TryRestartIce().LogIfFailed();

        private void OnSfuGoAway(GoAway goAway)
        {
            _sfuTracer?.Trace(PeerConnectionTraceKey.GoAway, goAway);
            
            _logs.WarningIfDebug($"Reconnect triggered by {nameof(OnSfuGoAway)}, reason: {goAway.Reason}");
            Reconnect(WebsocketReconnectStrategy.Migrate, "goAway").LogIfFailed();
        }

#if UNITY_EDITOR || DEVELOPMENT_BUILD
        /// <summary>
        /// Invokes the production GoAway handler. Returns false when the call is not <see cref="CallingState.Joined"/>
        /// or there is no current SFU socket. Must run on the Unity main thread.
        /// </summary>
        internal bool DebugReceiveGoAway()
        {
            if (_sfuWebSocket == null || CallState != CallingState.Joined)
            {
                return false;
            }

            OnSfuGoAway(new GoAway { Reason = GoAwayReason.ShuttingDown });
            return true;
        }

        /// <summary>
        /// Drops the current SFU socket through the production unexpected-disconnect path.
        /// Returns false when the call is not <see cref="CallingState.Joined"/> or there is no current SFU socket.
        /// Must run on the Unity main thread. Does not set leave or clean-close flags.
        /// </summary>
        internal bool DebugDropSfuSocket()
        {
            if (_sfuWebSocket == null || CallState != CallingState.Joined)
            {
                return false;
            }

            _sfuWebSocket.DebugDropConnection();
            return true;
        }
#endif

        private void OnSfuCallGrantsUpdated(CallGrantsUpdated callGrantsUpdated)
        {
            _sfuTracer?.Trace("callGrantsUpdated", callGrantsUpdated);
            ActiveCall?.UpdateFromSfu(callGrantsUpdated);
        }

        private void OnSfuChangePublishQuality(ChangePublishQuality changePublishQuality)
        {
            _sfuTracer?.Trace(PeerConnectionTraceKey.ChangePublishQuality, changePublishQuality);

            if (Publisher == null)
            {
                _logs.WarningIfDebug("Received ChangePublishQuality but Publisher is null");
                return;
            }

            foreach (var videoSender in changePublishQuality.VideoSenders)
            {
                Publisher.ChangePublishQuality(videoSender);
            }
        }

        private void OnSfuConnectionQualityChanged(ConnectionQualityChanged connectionQualityChanged)
        {
            _sfuTracer?.Trace("connectionQualityChanged", connectionQualityChanged);
            ActiveCall?.UpdateFromSfu(connectionQualityChanged);
        }

        private void OnSfuAudioLevelChanged(AudioLevelChanged audioLevelChanged)
        {
            ActiveCall?.UpdateFromSfu(audioLevelChanged);
        }

        private void OnSfuPublisherAnswer(PublisherAnswer publisherAnswer)
        {
            _sfuTracer?.Trace(PeerConnectionTraceKey.CreateAnswer, publisherAnswer);
            // StreamTODO: Implement OnSfuPublisherAnswer
        }

        private void OnSfuWebSocketOnChangePublishOptions(ChangePublishOptions obj)
        {
            _sfuTracer?.Trace(PeerConnectionTraceKey.ChangePublishOptions, obj);
            // StreamTODO: Implement OnSfuWebSocketOnChangePublishOptions
        }

        private void OnSfuInboundStateNotification(InboundStateNotification inboundStateNotification)
        {
            _sfuTracer?.Trace("inboundStateNotification", inboundStateNotification);

            foreach (var state in inboundStateNotification.InboundVideoStates)
            {
                var trackType = state.TrackType.ToPublicEnum();
                var participant = (StreamVideoCallParticipant)ActiveCall?.Participants
                    .FirstOrDefault(p => p.SessionId == state.SessionId);

                if (participant == null)
                {
                    _logs.WarningIfDebug(
                        $"[InboundState] Received pause notification for unknown session: {state.SessionId}");
                    continue;
                }

                participant.SetTrackPausedByServer(trackType, state.Paused);
            }
        }

        /// <summary>
        /// Accepted from the old and the new SFU socket, and ignored when no migration is in progress.
        /// </summary>
        private void OnSfuWebSocketOnParticipantMigrationComplete()
        {
            _sfuTracer?.Trace("participantMigrationComplete", null);
            _migrationCompleteTcs?.TrySetResult(true);
        }

        private void OnSfuWebSocketOnParticipantUpdated(ParticipantUpdated participantUpdated)
        {
            _sfuTracer?.Trace("participantUpdated", participantUpdated);

            if (participantUpdated?.Participant == null ||
                string.IsNullOrEmpty(participantUpdated.Participant.SessionId) ||
                _cache?.CallParticipants == null)
            {
                return;
            }

            var dto = participantUpdated.Participant;
            if (!_cache.CallParticipants.TryGet(dto.SessionId, out var participant))
            {
                _logs.WarningIfDebug($"ParticipantUpdated received for unknown session: {dto.SessionId}");
                return;
            }

            var previousJoinedAt = participant.JoinedAt;
            var publishedMediaChanged = participant.UpdateIdentityFromSfu(dto);
            var joinedAtChanged = participant.JoinedAt != previousJoinedAt;

            if (publishedMediaChanged || joinedAtChanged)
            {
                ActiveCall?.RefreshSortedParticipants();
            }

            if (publishedMediaChanged)
            {
                ReconcileRemoteVideoSubscriptions();
                TryReattachDetachedVideoTracks();
                QueueTracksSubscriptionRequest();
            }

            TryAssignPendingTracks(participant.TrackLookupPrefix);
        }

        private void OnSfuWebSocketOnCallEnded(StreamVideo.v1.Sfu.Events.CallEnded callEndedEvent)
        {
            _sfuTracer?.Trace(PeerConnectionTraceKey.CallEnded, callEndedEvent);

            if (CallState == CallingState.Left)
            {
                return;
            }

            var leaveReason = MapSfuCallEndedReason(callEndedEvent?.Reason ?? CallEndedReason.Unspecified);
            _logs.WarningIfDebug($"Call ended by SFU (reason: {callEndedEvent?.Reason}), leaving call");
            StopAsync("Call ended by SFU", leaveReason).LogIfFailed();
        }

        private static CallLeaveReason MapSfuCallEndedReason(CallEndedReason reason)
        {
            switch (reason)
            {
                case CallEndedReason.Kicked:
                    return CallLeaveReason.Kicked;
                case CallEndedReason.Ended:
                case CallEndedReason.LiveEnded:
                case CallEndedReason.SessionEnded:
                case CallEndedReason.Unspecified:
                default:
                    return CallLeaveReason.CallEndedByServer;
            }
        }

        private Task<TResponse> RpcCallAsync<TRequest, TResponse>(TRequest request,
            Func<HttpClient, TRequest, CancellationToken, Task<TResponse>> rpcCallAsync, string debugRequestName,
            CancellationToken cancellationToken, Func<TResponse, StreamVideo.v1.Sfu.Models.Error> getError,
            bool preLog = false, bool postLog = true, Func<bool> canContinueRetrying = null)
            => RpcCallInternalAsync(request, rpcCallAsync, debugRequestName, cancellationToken, getError,
                preLog, postLog, canContinueRetrying);

        Task<TResponse> ISfuClient.RpcCallAsync<TRequest, TResponse>(TRequest request,
            Func<HttpClient, TRequest, CancellationToken, Task<TResponse>> rpcCallAsync, string debugRequestName,
            CancellationToken cancellationToken, Func<TResponse, StreamVideo.v1.Sfu.Models.Error> getError,
            bool preLog, bool postLog)
            => RpcCallInternalAsync(request, rpcCallAsync, debugRequestName, cancellationToken, getError,
                preLog, postLog, canContinueRetrying: null);

        private async Task<TResponse> RpcCallInternalAsync<TRequest, TResponse>(TRequest request,
            Func<HttpClient, TRequest, CancellationToken, Task<TResponse>> rpcCallAsync, string debugRequestName,
            CancellationToken cancellationToken, Func<TResponse, StreamVideo.v1.Sfu.Models.Error> getError,
            bool preLog, bool postLog, Func<bool> canContinueRetrying)
        {
            //StreamTodo: use rpcCallAsync.GetMethodInfo().Name; instead debugRequestName

            if (_httpClient == null)
            {
                var errorMsg
                    = $"[RPC Call: {debugRequestName}] Failed - Attempted to execute RPC call but HttpClient is not yet initialized. " +
                      $"CallState: {CallState}, ActiveCall: {ActiveCall != null}, SessionId: {SessionId}";
                _logs.Error(errorMsg);
                throw new InvalidOperationException(errorMsg);
            }

            var skipTracing = debugRequestName == nameof(GeneratedAPI.SendStats);

            // Trace the RPC request (except SendStats to avoid noise)
            if (!skipTracing)
            {
                _sfuTracer?.Trace(GetRpcTraceName(debugRequestName), request?.ToString());
            }

#if STREAM_DEBUG_ENABLED
            var serializedRequest = _serializer.Serialize(request);
            if (preLog)
            {
                _logs.Warning($"[RPC REQUEST START] {debugRequestName} {serializedRequest}");
            }
#endif

            var httpClient = _httpClient;
            var sessionVersion = SessionVersion;
            var response = await RunSfuRpcWithRetryAsync(
                ct => ExecuteSfuRpcAttemptWithTimeoutAsync(httpClient, request, rpcCallAsync, debugRequestName, ct),
                getError,
                allowRetry: debugRequestName != nameof(GeneratedAPI.SendStats),
                isSameSession: () => SessionVersion == sessionVersion && _httpClient == httpClient
                                     && (canContinueRetrying == null || canContinueRetrying()),
                delayAsync: DelayAsync, fastFailureLimit: SfuRpcFastFailureLimit, logs: _logs,
                debugRequestName: debugRequestName, cancellationToken: cancellationToken);

            if (!skipTracing)
            {
                var error = getError(response);
                if (error != null)
                {
                    _sfuTracer?.Trace($"{GetRpcTraceName(debugRequestName)}-error", error.Message);
                }

                if (debugRequestName == nameof(GeneratedAPI.SetPublisher))
                {
                    _sfuTracer?.Trace($"{GetRpcTraceName(debugRequestName)}Response", response);
                }
            }

#if STREAM_DEBUG_ENABLED
            if (postLog)
            {
                var serializedResponse = _serializer.Serialize(response);

                //StreamTodo: move to debug helper class
                var sb = new System.Text.StringBuilder();
                var error = getError(response);
                var errorLog = error != null ? $"<color=red>{error.Message}</color>" : "";
                var errorStatus = error != null ? "<color=red>FAILED</color>" : "<color=green>SUCCESS</color>";
                sb.AppendLine($"[RPC Request] {errorStatus} {debugRequestName} | {errorLog}");
                sb.AppendLine(serializedRequest);
                sb.AppendLine();
                sb.AppendLine("Response:");
                sb.AppendLine(serializedResponse);

                _logs.Warning(sb.ToString());
            }
#endif

            return response;
        }

        private async Task<TResponse> ExecuteSfuRpcAttemptWithTimeoutAsync<TRequest, TResponse>(
            HttpClient httpClient,
            TRequest request,
            Func<HttpClient, TRequest, CancellationToken, Task<TResponse>> rpcCallAsync,
            string debugRequestName,
            CancellationToken cancellationToken)
        {
            CancellationTokenSource postJoinLinkCts = null;
            var effectiveToken = cancellationToken;
            if (debugRequestName != nameof(GeneratedAPI.SendStats) && _postJoinSfuDisconnectCts != null)
            {
                postJoinLinkCts = CancellationTokenSource.CreateLinkedTokenSource(
                    cancellationToken, _postJoinSfuDisconnectCts.Token);
                effectiveToken = postJoinLinkCts.Token;
            }

            using (postJoinLinkCts)
            {
                var timeoutSeconds = SfuRpcTimeoutSeconds;
                if (timeoutSeconds <= 0)
                {
                    return await rpcCallAsync(httpClient, request, effectiveToken);
                }

                var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(effectiveToken);
                using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(effectiveToken);
                Task<TResponse> rpcTask;
                try
                {
                    rpcTask = rpcCallAsync(httpClient, request, timeoutCts.Token);
                }
                catch
                {
                    timeoutCts.Dispose();
                    throw;
                }

                if (rpcTask.IsCompleted)
                {
                    delayCts.Cancel();
                    timeoutCts.Dispose();
                    return await rpcTask;
                }

                var timeoutTask = DelayAsync(TimeSpan.FromSeconds(timeoutSeconds), delayCts.Token);
                var completedTask = await Task.WhenAny(rpcTask, timeoutTask);
                if (completedTask == rpcTask || rpcTask.IsCompleted)
                {
                    delayCts.Cancel();
                    timeoutCts.Dispose();
                    return await rpcTask;
                }

                timeoutCts.Cancel();
                _ = rpcTask.ContinueWith(
                    (t, state) =>
                    {
                        _ = t.Exception;
                        ((CancellationTokenSource)state).Dispose();
                    },
                    timeoutCts,
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);

                effectiveToken.ThrowIfCancellationRequested();
                throw new TimeoutException(
                    $"SFU RPC {debugRequestName} timed out after {timeoutSeconds:0.##}s.");
            }
        }

        internal const int SfuRpcMaxAttempts = 3;

        /// <summary>
        /// Index i is the wait before attempt i + 2.
        /// </summary>
        internal static readonly TimeSpan[] SfuRpcRetryDelays =
        {
            TimeSpan.FromMilliseconds(250),
            TimeSpan.FromMilliseconds(500)
        };

        /// <summary>
        /// The SFU HttpClient keeps the default 100 s timeout, and a TCP connect can fail only after the
        /// OS timeout. Retrying such slow failures would hold the join and publisher negotiation for minutes.
        /// </summary>
        internal static readonly TimeSpan SfuRpcFastFailureLimit = TimeSpan.FromSeconds(10);

        /// <summary>
        /// Retries an SFU RPC whose error has ShouldRetry, or that failed fast with <see cref="HttpRequestException"/>.
        /// Timeouts and cancellation are never retried. When retrying stops, the last response is returned
        /// or the last exception rethrown, as a single attempt would. A caller that cancels before a retry
        /// gets <see cref="OperationCanceledException"/>, because a returned error lets a cancelled join complete.
        /// </summary>
        internal static async Task<TResponse> RunSfuRpcWithRetryAsync<TResponse>(
            Func<CancellationToken, Task<TResponse>> attemptAsync,
            Func<TResponse, StreamVideo.v1.Sfu.Models.Error> getError, bool allowRetry, Func<bool> isSameSession,
            Func<TimeSpan, CancellationToken, Task> delayAsync, TimeSpan fastFailureLimit, ILogs logs,
            string debugRequestName, CancellationToken cancellationToken)
        {
            for (var attempt = 1;; attempt++)
            {
                var canRetry = allowRetry && attempt < SfuRpcMaxAttempts;
                var stopwatch = System.Diagnostics.Stopwatch.StartNew();
                TResponse response;
                try
                {
                    response = await attemptAsync(cancellationToken);
                }
                catch (HttpRequestException e) when (canRetry && stopwatch.Elapsed < fastFailureLimit)
                {
                    if (!await TryWaitBeforeSfuRpcRetryAsync(attempt, "transport failure: " + e.Message,
                            isSameSession, delayAsync, logs, debugRequestName, cancellationToken))
                    {
                        throw;
                    }

                    continue;
                }

                if (!canRetry)
                {
                    return response;
                }

                var error = getError(response);
                if (!IsRetryableSfuError(error))
                {
                    return response;
                }

                if (!await TryWaitBeforeSfuRpcRetryAsync(attempt,
                        "SFU error code: " + error.Code + ", message: " + error.Message, isSameSession, delayAsync,
                        logs, debugRequestName, cancellationToken))
                {
                    return response;
                }
            }
        }

        /// <summary>
        /// The SFU can set ShouldRetry on these, but a retry cannot succeed because the session or call is gone.
        /// </summary>
        internal static bool IsRetryableSfuError(StreamVideo.v1.Sfu.Models.Error error)
        {
            if (error == null || !error.ShouldRetry)
            {
                return false;
            }

            switch (error.Code)
            {
                case StreamVideo.v1.Sfu.Models.ErrorCode.ParticipantNotFound:
                case StreamVideo.v1.Sfu.Models.ErrorCode.ParticipantSignalLost:
                case StreamVideo.v1.Sfu.Models.ErrorCode.ParticipantMediaTransportFailure:
                case StreamVideo.v1.Sfu.Models.ErrorCode.ParticipantReconnectFailed:
                case StreamVideo.v1.Sfu.Models.ErrorCode.CallNotFound:
                    return false;
                default:
                    return true;
            }
        }

        private static async Task<bool> TryWaitBeforeSfuRpcRetryAsync(int failedAttempt, string reason,
            Func<bool> isSameSession, Func<TimeSpan, CancellationToken, Task> delayAsync, ILogs logs,
            string debugRequestName, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!isSameSession())
            {
                return false;
            }

            var delay = SfuRpcRetryDelays[failedAttempt - 1];
            logs.Warning($"[RPC Call: {debugRequestName}] Attempt {failedAttempt}/{SfuRpcMaxAttempts} failed, " +
                         $"retrying in {delay.TotalMilliseconds:0} ms. Reason: {reason}");

            await delayAsync(delay, cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();
            return isSameSession();
        }

        /// <summary>
        /// Returns the RPC method name as-is in PascalCase to match JS SDK trace naming.
        /// </summary>
        private string GetRpcTraceName(string debugRequestName)
        {
            return debugRequestName;
        }

        //StreamTodo: subscribe to changes in capabilities. This can potentially change during the call
        private bool CanPublish()
            => ActiveCall != null &&
               ActiveCall.OwnCapabilities.Any(c => c == OwnCapability.SendVideo || c == OwnCapability.SendAudio);

        private void OnIceTrickled(RTCIceCandidate iceCandidate, StreamPeerType peerType)
        {
            SendIceCandidateAsync(iceCandidate, peerType).LogIfFailed();
        }

        private void OnSubscriberStreamAdded(MediaStream mediaStream)
        {
            if (!TryParseSubscriberStreamId(mediaStream.Id, out var trackPrefix, out var trackTypeKey))
            {
                _logs.Error($"Malformed subscriber stream ID: {mediaStream.Id}");
                return;
            }

#if STREAM_DEBUG_ENABLED
            _logs.Warning($"Subscriber stream received, trackPrefix: {trackPrefix}, trackTypeKey: {trackTypeKey}");
#endif

            TryBindOrBufferSubscriberStream(trackPrefix, trackTypeKey, mediaStream);
        }

        private static bool TryParseSubscriberStreamId(string streamId, out string trackPrefix, out string trackTypeKey)
        {
            trackPrefix = null;
            trackTypeKey = null;

            var idParts = streamId.Split(':');
            // SFU stream IDs are `{trackLookupPrefix}:{trackTypeKey}` with an optional track suffix, e.g. `:tR`.
            if (idParts.Length < 2 || string.IsNullOrEmpty(idParts[0]) || string.IsNullOrEmpty(idParts[1]))
            {
                return false;
            }

            trackPrefix = idParts[0];
            trackTypeKey = idParts[1];
            return true;
        }

        private void TryBindOrBufferSubscriberStream(string trackPrefix, string trackTypeKey, MediaStream mediaStream)
        {
            var participant = FindParticipantByTrackPrefix(trackPrefix);
            if (participant != null)
            {
                BindSubscriberStream(participant, trackTypeKey, mediaStream);
                return;
            }

            BufferPendingTrack(trackPrefix, trackTypeKey, mediaStream);
        }

        private StreamVideoCallParticipant FindParticipantByTrackPrefix(string trackPrefix)
            => ActiveCall?.Participants
                .OfType<StreamVideoCallParticipant>()
                .SingleOrDefault(p => p.TrackLookupPrefix == trackPrefix);

        protected virtual bool BindSubscriberStream(StreamVideoCallParticipant participant, string trackTypeKey,
            MediaStream mediaStream)
        {
            if (!TrackTypeExt.TryGetTrackType(trackTypeKey, out var trackType))
            {
                _logs.Error(
                    $"Failed to get {typeof(TrackType)} for value: {trackTypeKey} on media stream with ID: {mediaStream.Id}");
                return false;
            }

            if (trackType == TrackType.Unspecified)
            {
                _logs.Error(
                    $"Unexpected {nameof(trackType)} of value: {trackType} on media stream with ID: {mediaStream.Id}");
                return false;
            }

            if (trackType == TrackType.Video && !participant.IsLocalParticipant)
            {
                ReconcileRemoteVideoSubscriptions();
                if (!ShouldSubscribeToVideoTrack(participant))
                {
                    var requireFreshFrame = !IsParticipantPublishingTrack(participant, TrackType.Video);
                    foreach (var ignoredTrack in mediaStream.GetVideoTracks())
                    {
                        RememberDetachedVideoTrack(participant.SessionId, ignoredTrack, requireFreshFrame);
                    }

                    _logs.WarningIfDebug(
                        $"Ignoring incoming video stream {mediaStream.Id} for session {participant.SessionId} because remote video is not subscribed (preference={_remoteVideoSubscriptionSelector.GetPreference(participant.SessionId)}, publishing={IsParticipantPublishingTrack(participant, TrackType.Video)}).");
                    return true;
                }
            }

            //StreamTodo: assert that we expect exactly one track per type.
            //In theory stream can contain multiple tracks but we're extracting track type from stream ID so I assume it always has to be exactly one track

            foreach (var track in mediaStream.GetAudioTracks())
            {
                //StreamTodo: verify why this is needed. Taken from Android SDK
                track.Enabled = true;
            }

            foreach (var track in mediaStream.GetTracks())
            {
                IRemoteVideoFrameReadinessProbe probe = null;
                if (track is VideoStreamTrack receivedVideoTrack)
                {
                    var receiver = Subscriber?.TryGetVideoReceiver(receivedVideoTrack);
                    if (receiver != null)
                    {
                        probe = new WebRtcReceiverFrameReadinessProbe(receiver);
                    }
                }

                participant.SetTrack(trackType, track, out var streamTrack, probe);
                ActiveCall.NotifyTrackAdded(participant, streamTrack);
            }

            return true;
        }

        private void BufferPendingTrack(string trackPrefix, string trackTypeKey, MediaStream mediaStream)
        {
            if (ActiveCall == null)
            {
                _logs.Error(
                    $"Received subscriber stream for unknown participant but {nameof(ActiveCall)} is null. Stream ID: {mediaStream.Id}");
                return;
            }

            if (_pendingTracks.Any(entry => entry.StreamId == mediaStream.Id))
            {
                _logs.WarningIfDebug(
                    $"Subscriber stream {mediaStream.Id} is already buffered for trackPrefix={trackPrefix}.");
                return;
            }

            _pendingTracks.Add(new PendingTrack(
                mediaStream.Id,
                trackPrefix,
                trackTypeKey,
                mediaStream));

            var awaitingPrefixSessionIds = ActiveCall.Participants
                .OfType<StreamVideoCallParticipant>()
                .Where(p => !p.IsLocalParticipant && string.IsNullOrEmpty(p.TrackLookupPrefix))
                .Select(p => p.SessionId)
                .ToList();

            var awaitingPrefixDetails = awaitingPrefixSessionIds.Count == 0
                ? "0 participant(s) awaiting TrackLookupPrefix"
                : $"{awaitingPrefixSessionIds.Count} participant(s) awaiting TrackLookupPrefix: [{string.Join(", ", awaitingPrefixSessionIds)}]";

            _logs.Warning(
                $"Received track for unknown participant. Buffered subscriber stream {mediaStream.Id}: no participant for trackPrefix={trackPrefix}. {awaitingPrefixDetails}");
        }

        private void TryAssignPendingTracks(string trackLookupPrefix)
        {
            if (ActiveCall == null || string.IsNullOrEmpty(trackLookupPrefix) || _pendingTracks.Count == 0)
            {
                return;
            }

            var participant = FindParticipantByTrackPrefix(trackLookupPrefix);
            if (participant == null)
            {
                return;
            }

            var pendingEntries = _pendingTracks
                .Where(entry => entry.TrackPrefix == trackLookupPrefix)
                .ToList();

            if (pendingEntries.Count == 0)
            {
                return;
            }

            var assignedCount = 0;
            foreach (var entry in pendingEntries)
            {
                try
                {
                    if (BindSubscriberStream(participant, entry.TrackTypeKey, entry.MediaStream))
                    {
                        _pendingTracks.Remove(entry);
                        assignedCount++;
                    }
                    else
                    {
                        _pendingTracks.Remove(entry);
                    }
                }
                catch (Exception e)
                {
                    _logs.Exception(e);
                    _pendingTracks.Remove(entry);
                }
            }

            if (assignedCount > 0)
            {
                _logs.Info(
                    $"Assigned {assignedCount} pending track(s) for trackPrefix={trackLookupPrefix}, sessionId={participant.SessionId}");
            }
        }

        private void TryAssignAllPendingTracks()
        {
            if (_pendingTracks.Count == 0)
            {
                return;
            }

            foreach (var trackPrefix in _pendingTracks.Select(entry => entry.TrackPrefix).Distinct().ToList())
            {
                TryAssignPendingTracks(trackPrefix);
            }
        }

        private void RemovePendingTracks(string trackLookupPrefix)
        {
            if (string.IsNullOrEmpty(trackLookupPrefix) || _pendingTracks.Count == 0)
            {
                return;
            }

            _pendingTracks.RemoveAll(entry => entry.TrackPrefix == trackLookupPrefix);
        }

        private static string GetTrackLookupPrefix(StreamVideoCallParticipant participant, Participant participantSfuDto)
            => participant?.TrackLookupPrefix ?? participantSfuDto?.TrackLookupPrefix;

        // Large-call optimization: the SFU may skip ParticipantJoined and only embed the participant on the first
        // TrackPublished/TrackUnpublished. Materialize the participant so buffered subscriber tracks can bind by prefix.
        private StreamVideoCallParticipant EnsureParticipantFromSfuDto(StreamVideoCallParticipant participant,
            Participant participantSfuDto)
        {
            if (participant != null || participantSfuDto == null || ActiveCall == null)
            {
                return participant;
            }

            return ActiveCall.AddOrUpdateParticipantFromSfu(participantSfuDto, _cache);
        }

        private sealed class PendingTrack
        {
            public PendingTrack(string streamId, string trackPrefix, string trackTypeKey, MediaStream mediaStream)
            {
                StreamId = streamId;
                TrackPrefix = trackPrefix;
                TrackTypeKey = trackTypeKey;
                MediaStream = mediaStream;
            }

            public string StreamId { get; }
            public string TrackPrefix { get; }
            public string TrackTypeKey { get; }
            public MediaStream MediaStream { get; }
        }

        protected virtual void CreateSubscriber(IEnumerable<ICEServer> iceServers)
        {
            if (Subscriber != null)
            {
                DisposeSubscriber();
            }

            var factory = PeerConnectionFactory ?? DefaultPeerConnectionFactory.Instance;
            _subscriberNegotiationLock = new SemaphoreSlim(1, 1);
            Subscriber = factory.CreateSubscriber(_logs, iceServers, _subscriberTracer, _serializer,
                sfuClient: this);
            Subscriber.IceTrickled += OnIceTrickled;
            Subscriber.StreamAdded += OnSubscriberStreamAdded;
            Subscriber.ReconnectionNeeded += OnReconnectionNeeded;
            Subscriber.IceFailed += OnIceFailed;
        }

        private void DisposeSubscriber() => UnbindSubscriber()?.Dispose();

        private SubscriberPeerConnection UnbindSubscriber()
        {
            _pendingTracks.Clear();

            var subscriber = Subscriber;
            if (subscriber == null)
            {
                return null;
            }

            subscriber.IceTrickled -= OnIceTrickled;
            subscriber.StreamAdded -= OnSubscriberStreamAdded;
            subscriber.ReconnectionNeeded -= OnReconnectionNeeded;
            subscriber.IceFailed -= OnIceFailed;
            Subscriber = null;
            _firstSubscriberAnswer = FirstSubscriberAnswer.Pending;
            _detachedLiveVideoBySessionId.Clear();
            _inFlightSubscribedVideoSessionIds.Clear();
            _hasInFlightSubscriptionTracks = false;
            return subscriber;
        }

        /// <summary>
        /// Creating publisher requires active <see cref="IStreamCall"/>
        /// </summary>
        protected virtual void CreatePublisher(IEnumerable<ICEServer> iceServers)
        {
            //StreamTodo: Handle default settings -> speaker off, mic off, cam off. From call.Settings

            if (Publisher != null)
            {
                DisposePublisher();
            }

            var factory = PeerConnectionFactory ?? DefaultPeerConnectionFactory.Instance;
            Publisher = factory.CreatePublisher(_logs, iceServers, this, _config.Audio, _publisherVideoSettings,
                sfuClient: this, _publisherTracer, _serializer, BackgroundFilterController);
            Publisher.IceTrickled += OnIceTrickled;
            Publisher.PublisherAudioTrackChanged += OnPublisherAudioTrackChanged;
            Publisher.PublisherVideoTrackChanged += OnPublisherVideoTrackChanged;
            Publisher.NegotiationCompleted += OnPublisherNegotiationCompleted;
            Publisher.ReconnectionNeeded += OnReconnectionNeeded;
            Publisher.IceFailed += OnIceFailed;
            Publisher.Disconnected += PublisherOnDisconnected;
        }

        private void OnBackgroundFilterVideoEnabledChanged(bool isEnabled) => UpdateBackgroundFilterState();

        internal void NotifyLocalCameraSourceChanged()
        {
            InvalidateLocalPreviewFrame();
            LocalPreviewStateChanged?.Invoke();
        }

        private void InvalidateLocalPreviewFrame()
        {
            _lastSettledCameraOrientation.Clear();
            LocalPreview.InvalidateFrame();
        }

        private void CaptureSettledCameraOrientation(PublisherPeerConnection publisher)
        {
            if (publisher != null && IsPublisherVideoPublished && _videoInput != null && _videoInput.isPlaying)
            {
                _lastSettledCameraOrientation.TrySeedFromSettled(publisher.OrientationGate, _videoInput);
            }
        }

        private void OnLocalPreviewFrameStateChanged() => LocalPreviewStateChanged?.Invoke();

        private void UpdateLocalPreview()
        {
            if (!IsPublisherVideoPublished)
            {
                return;
            }

            var published = Publisher?.PublishedVideoTexture;
            var hasPublishedFrame = published != null && published.IsCreated();
            var allowCameraFallback = Publisher == null || !Publisher.IsAwaitingPublishedVideoFrame;
            LocalPreview.Render(VideoInput, hasPublishedFrame ? published : null, allowCameraFallback);
        }

        private void UpdateBackgroundFilterState()
        {
            if (IsPublisherVideoPublished)
            {
                BackgroundFilterController?.Resume();
            }
            else
            {
                BackgroundFilterController?.Pause();
            }
        }

        private void UpdateBackgroundFilterApplicationFocus()
        {
            var isFocused = Application.isFocused;
            if (isFocused == _wasApplicationFocused)
            {
                return;
            }

            _wasApplicationFocused = isFocused;
            if (isFocused)
            {
                UpdateBackgroundFilterState();
            }

            // iOS can stay unfocused after resume, so losing focus must not pause the filter.
        }

        private void DisposePublisher()
        {
            var publisher = UnbindPublisher();
            if (publisher == null)
            {
                return;
            }

            CaptureSettledCameraOrientation(publisher);
            publisher.Dispose();
        }

        private PublisherPeerConnection UnbindPublisher()
        {
            var publisher = Publisher;
            if (publisher == null)
            {
                return null;
            }

            publisher.IceTrickled -= OnIceTrickled;
            publisher.PublisherAudioTrackChanged -= OnPublisherAudioTrackChanged;
            publisher.PublisherVideoTrackChanged -= OnPublisherVideoTrackChanged;
            publisher.NegotiationCompleted -= OnPublisherNegotiationCompleted;
            publisher.ReconnectionNeeded -= OnReconnectionNeeded;
            publisher.IceFailed -= OnIceFailed;
            publisher.Disconnected -= PublisherOnDisconnected;
            Publisher = null;
            return publisher;
        }

        /// <summary>
        /// Creates a new SfuWebSocket instance using the factory.
        /// Disposes the previous instance if one exists.
        /// </summary>
        /// <param name="previousSfuWebSocket">Returns the previous ISfuWebSocket instance (if any) for cleanup after transition.</param>
        /// <returns>The newly created ISfuWebSocket instance.</returns>
        internal ISfuWebSocket CreateNewSfuWebSocket(out ISfuWebSocket previousSfuWebSocket)
        {
            previousSfuWebSocket = _sfuWebSocket;
            previousSfuWebSocket?.DebugMarkAsOld();

            if (_sfuWebSocket != null)
            {
                UnsubscribeFromSfuEvents(_sfuWebSocket);
            }

            _sfuWebSocket = _sfuWebSocketFactory.Create();

            SubscribeToSfuEvents(_sfuWebSocket);

#if STREAM_DEBUG_ENABLED
            _logs.Info($"[RtcSession] Created new SfuWebSocket instance");
#endif

            return _sfuWebSocket;
        }

        /// <summary>
        /// Disposes the current SfuWebSocket instance if one exists.
        /// </summary>
        private void DisposeSfuWebSocket()
        {
            if (_sfuWebSocket != null)
            {
                UnsubscribeFromSfuEvents(_sfuWebSocket);
                _sfuWebSocket.Dispose();
                _sfuWebSocket = null;
            }
        }

        private async Task ClosePreviousSfuWebSocketAsync(ISfuWebSocket previousSfuWebSocket, string reason,
            bool sendLeaveCallRequest)
        {
            if (previousSfuWebSocket == null)
            {
                return;
            }

            try
            {
#if STREAM_DEBUG_ENABLED
                _logs.Info($"[RtcSession] Closing previous SfuWebSocket: reason={reason}");
#endif
                UnsubscribeFromSfuEvents(previousSfuWebSocket);
                if (sendLeaveCallRequest)
                {
                    await previousSfuWebSocket.DisconnectAsync(WebSocketCloseStatus.NormalClosure, reason);
                }
                else
                {
                    await previousSfuWebSocket.DisconnectWithoutLeaveAsync(WebSocketCloseStatus.NormalClosure, reason);
                }
#if STREAM_DEBUG_ENABLED
                _logs.Info($"[RtcSession] CLOSED previous SfuWebSocket: reason={reason}");
#endif
            }
            catch (Exception e)
            {
                _logs.Warning($"Failed to close previous SfuWebSocket: {e.Message}");
            }
            finally
            {
                previousSfuWebSocket.Dispose();
            }
        }

        private void OnPublisherAudioTrackChanged(AudioStreamTrack audioTrack)
        {
            // Both publishers capture the same AudioSource. A sending filter clears the samples after reading them,
            // and the old filter runs first, so it must pass them on or the new track only sends silence.
            if (_migratingFromPublisher?.PublisherAudioTrack != null)
            {
                _migratingFromPublisher.PublisherAudioTrack.Loopback = audioTrack != null;
            }

            if (audioTrack != null && _publisherAudioTrackIsEnabled)
            {
                var published = IsPublisherAudioPublished;
                audioTrack.Enabled = published;
                if (CallState == CallingState.Joined)
                {
                    _needsPostNegotiateAudioMuteSync = true;
                }

                SendLatestMuteState(TrackType.Audio, published);
            }

            UpdateAudioRecording();
            PublisherAudioTrackChanged?.Invoke();
        }

        internal void OnPublisherVideoTrackChanged(VideoStreamTrack videoTrack)
        {
            if (videoTrack != null && _publisherVideoTrackIsEnabled)
            {
                var published = IsPublisherVideoPublished;
                videoTrack.Enabled = published;
                if (CallState == CallingState.Joined)
                {
                    _needsPostNegotiateVideoMuteSync = true;
                }

                SendLatestMuteState(TrackType.Video, published);
            }

            PublisherVideoTrackChanged?.Invoke();
        }

        private void OnPublisherNegotiationCompleted()
        {
            if (CallState != CallingState.Joined || ActiveCall == null)
            {
                return;
            }

            if (_needsPostNegotiateAudioMuteSync)
            {
                _needsPostNegotiateAudioMuteSync = false;
                if (Publisher?.PublisherAudioTrack != null)
                {
                    SendLatestMuteState(TrackType.Audio, IsPublisherAudioPublished);
                }
            }

            if (_needsPostNegotiateVideoMuteSync)
            {
                _needsPostNegotiateVideoMuteSync = false;
                if (Publisher?.PublisherVideoTrack != null)
                {
                    SendLatestMuteState(TrackType.Video, IsPublisherVideoPublished);
                }
            }
        }

        void PublisherOnDisconnected()
        {
            if (CallState == CallingState.Joined || CallState == CallingState.Joining)
            {
                PeerConnectionDisconnectedDuringSession?.Invoke();
            }
        }

        private void OnSfuWebSocketDisconnected()
        {
            AssertMainThread();
            _fastSubscriber?.Dispose();
            // JS client doesn't trigger reconnect() in these cases
            switch (CallState)
            {
                // SFU WS closed before we finished joining
                case CallingState.Joining:
                    _postJoinSfuDisconnectCts?.Cancel();
#if STREAM_DEBUG_ENABLED
                    _logs.Info(
                        $"[RtcSession] OnSfuWebSocketDisconnected - ignored in state: " + CallState);
#endif
                    return;

                // SFU WS closed due to unsuccessful join
                case CallingState.Idle:
                case CallingState.Left:

                // We're already reconnecting
                case CallingState.Reconnecting:
                    
#if STREAM_DEBUG_ENABLED
                    _logs.Info(
                        $"[RtcSession] OnSfuWebSocketDisconnected - ignored in state: " + CallState);
#endif
                    return;

                // The new SFU socket dropped while waiting for the migration to complete. The reconnect
                // in progress ignores new requests, so fail its wait to fall back to REJOIN now.
                case CallingState.Migrating:
                    _migrationCompleteTcs?.TrySetException(
                        new Exception("SFU WebSocket disconnected before the migration completed"));
                    return;
            }

            if (_sfuWebSocket != null)
            {
                if (_sfuWebSocket.IsLeaving || _sfuWebSocket.IsClosingClean)
                {
#if STREAM_DEBUG_ENABLED
                    _logs.Info(
                        $"[RtcSession] OnSfuWebSocketDisconnected Ignored (IsLeaving={_sfuWebSocket.IsLeaving}, IsClosingClean={_sfuWebSocket.IsClosingClean})");
#endif
                    return;
                }

#if STREAM_DEBUG_ENABLED
                _logs.Info(
                    $"[RtcSession] OnSfuWebSocketDisconnected (IsLeaving={_sfuWebSocket.IsLeaving}, IsClosingClean={_sfuWebSocket.IsClosingClean})");
#endif
                SfuDisconnected?.Invoke();
            }

            var peerConnectionsHealthy = ArePeerConnectionsHealthy();
            var strategy = peerConnectionsHealthy
                ? WebsocketReconnectStrategy.Fast
                : WebsocketReconnectStrategy.Rejoin;

            _logs.WarningIfDebug($"[Reconnect] SFU WS disconnected - triggering reconnect with strategy: {strategy}");
            Reconnect(strategy, "SFU WS was disconnected").LogIfFailed();
        }

        private async void OnNetworkAvailabilityChanged(bool isNetworkAvailable)
        {
            //StreamTODO: test if we're properly handling this triggered again while previous callback is still processed
            if (isNetworkAvailable)
            {
                try
                {
                    _logs.WarningIfDebug("Going Online");

                    if (CallState == CallingState.Joining ||
                        CallState == CallingState.Migrating ||
                        _reconnectGuard.IsReconnecting)
                    {
                        _logs.WarningIfDebug(
                            $"{nameof(OnNetworkAvailabilityChanged)} skipped - reconnection already in progress. CallState: {CallState}");
                        return;
                    }

                    var strategy = CanAttemptFast(_timeService.UtcNow)
                        ? WebsocketReconnectStrategy.Fast
                        : WebsocketReconnectStrategy.Rejoin;

                    // Close the previous SFU WS client to force a clean WS join
                    // JS always re-creates the SFU WS when getting back online
                    var socket = _sfuWebSocket;
                    if (socket != null)
                    {
                        const string closeReason = "Closing WS to reconnect after going online";
                        if (ActiveCall != null && strategy == WebsocketReconnectStrategy.Fast)
                        {
                            await _sfuWebSocket.DisconnectWithoutLeaveAsync(WebSocketCloseStatus.NormalClosure,
                                closeReason);
                        }
                        else
                        {
                            await _sfuWebSocket.DisconnectAsync(WebSocketCloseStatus.NormalClosure, closeReason);
                        }
                    }

                    if (ActiveCall == null || socket != _sfuWebSocket || _stopRequestedDuringJoin)
                    {
                        return;
                    }

                    _logs.WarningIfDebug($"Reconnect triggered by {nameof(OnNetworkAvailabilityChanged)}. Strategy: {strategy}");
                    await Reconnect(strategy, "Going online");
                }
                catch (Exception e)
                {
                    _logs.Exception(e);
                }
            }
            else
            {
                _logs.WarningIfDebug("Going Offline");
                if (ActiveCall != null && !_stopRequestedDuringJoin)
                {
                    _connectionLostAt ??= _timeService.UtcNow;
                    CallState = CallingState.Offline;
                    _subscriberSignaling?.Cancel();
                    _fastSubscriber?.Dispose();
                    if (_reconnectStrategy == WebsocketReconnectStrategy.Fast)
                    {
                        _joinCallCts?.Cancel();
                    }
                }
            }
        }

        private static bool AssertCallIdMatch(IStreamCall activeCall, string callId, ILogs logs)
        {
            if (callId != null && activeCall?.Cid != callId)
            {
                var activeCallIdLog = activeCall == null
                    ? $"{nameof(activeCall)} is null"
                    : $"{nameof(activeCall)} is {activeCall.Id}";
                logs.Error($"Received {nameof(ParticipantJoined)} event for call ID: {callId} but {activeCallIdLog}");
                return false;
            }

            return true;
        }

        private Action _unsubscribeSignaling;

        private void SubscribeToSfuEvents(ISfuWebSocket sfuWebSocket)
        {
            // SessionVersion is unchanged across FAST attempts. Bind callbacks and async
            // continuations to this socket, including delegates already queued at unsubscribe.
            _subscriberSignaling = new CancellationTokenSource();
            var token = _subscriberSignaling.Token;
            void Offer(SubscriberOffer offer) { if (!token.IsCancellationRequested) OnSfuSubscriberOffer(offer); }
            void Ice(SfuICETrickle ice) { if (!token.IsCancellationRequested) OnSfuIceTrickle(ice); }
            void Joined(JoinResponse response) { if (!token.IsCancellationRequested) OnSfuJoinResponse(response); }
            void Error(SfuError error) { if (sfuWebSocket == _sfuWebSocket) OnSfuWebSocketOnError(error); }
            void Migrate(GoAway goAway) { if (sfuWebSocket == _sfuWebSocket) OnSfuGoAway(goAway); }
            void Disconnected() { if (sfuWebSocket == _sfuWebSocket) OnSfuWebSocketDisconnected(); }
            sfuWebSocket.SubscriberOffer += Offer;
            sfuWebSocket.IceTrickle += Ice;
            sfuWebSocket.JoinResponse += Joined;
            sfuWebSocket.Error += Error;
            sfuWebSocket.GoAway += Migrate;
            sfuWebSocket.Disconnected += Disconnected;
            _unsubscribeSignaling = () =>
            {
                sfuWebSocket.SubscriberOffer -= Offer;
                sfuWebSocket.IceTrickle -= Ice;
                sfuWebSocket.JoinResponse -= Joined;
                sfuWebSocket.Error -= Error;
                sfuWebSocket.GoAway -= Migrate;
                sfuWebSocket.Disconnected -= Disconnected;
            };
            sfuWebSocket.PublisherAnswer += OnSfuPublisherAnswer;
            sfuWebSocket.ConnectionQualityChanged += OnSfuConnectionQualityChanged;
            sfuWebSocket.AudioLevelChanged += OnSfuAudioLevelChanged;
            sfuWebSocket.ChangePublishQuality += OnSfuChangePublishQuality;
            sfuWebSocket.ParticipantJoined += OnSfuParticipantJoined;
            sfuWebSocket.ParticipantLeft += OnSfuParticipantLeft;
            sfuWebSocket.DominantSpeakerChanged += OnSfuDominantSpeakerChanged;
            sfuWebSocket.HealthCheck += OnSfuHealthCheck;
            sfuWebSocket.TrackPublished += OnSfuTrackPublished;
            sfuWebSocket.TrackUnpublished += OnSfuTrackUnpublished;
            sfuWebSocket.CallGrantsUpdated += OnSfuCallGrantsUpdated;
            sfuWebSocket.IceRestart += OnSfuIceRestart;
            sfuWebSocket.PinsUpdated += OnSfuPinsUpdated;
            sfuWebSocket.CallEnded += OnSfuWebSocketOnCallEnded;
            sfuWebSocket.ParticipantUpdated += OnSfuWebSocketOnParticipantUpdated;
            sfuWebSocket.ParticipantMigrationComplete += OnSfuWebSocketOnParticipantMigrationComplete;
            sfuWebSocket.ChangePublishOptions += OnSfuWebSocketOnChangePublishOptions;
            sfuWebSocket.InboundStateNotification += OnSfuInboundStateNotification;
        }

        private void UnsubscribeFromSfuEvents(ISfuWebSocket sfuWebSocket)
        {
            if (sfuWebSocket == _sfuWebSocket)
            {
                _unsubscribeSignaling?.Invoke();
                _unsubscribeSignaling = null;
                _subscriberSignaling?.Cancel();
                _subscriberSignaling?.Dispose();
                _subscriberSignaling = null;
            }
            sfuWebSocket.PublisherAnswer -= OnSfuPublisherAnswer;
            sfuWebSocket.ConnectionQualityChanged -= OnSfuConnectionQualityChanged;
            sfuWebSocket.AudioLevelChanged -= OnSfuAudioLevelChanged;
            sfuWebSocket.ChangePublishQuality -= OnSfuChangePublishQuality;
            sfuWebSocket.ParticipantJoined -= OnSfuParticipantJoined;
            sfuWebSocket.ParticipantLeft -= OnSfuParticipantLeft;
            sfuWebSocket.DominantSpeakerChanged -= OnSfuDominantSpeakerChanged;
            sfuWebSocket.HealthCheck -= OnSfuHealthCheck;
            sfuWebSocket.TrackPublished -= OnSfuTrackPublished;
            sfuWebSocket.TrackUnpublished -= OnSfuTrackUnpublished;
            sfuWebSocket.CallGrantsUpdated -= OnSfuCallGrantsUpdated;
            sfuWebSocket.IceRestart -= OnSfuIceRestart;
            sfuWebSocket.PinsUpdated -= OnSfuPinsUpdated;
            sfuWebSocket.CallEnded -= OnSfuWebSocketOnCallEnded;
            sfuWebSocket.ParticipantUpdated -= OnSfuWebSocketOnParticipantUpdated;
            sfuWebSocket.ParticipantMigrationComplete -= OnSfuWebSocketOnParticipantMigrationComplete;
            sfuWebSocket.ChangePublishOptions -= OnSfuWebSocketOnChangePublishOptions;
            sfuWebSocket.InboundStateNotification -= OnSfuInboundStateNotification;
        }

        private ScreenShareController ScreenShare
        {
            get
            {
                if (_screenShareController == null)
                {
                    _screenShareController = new ScreenShareController(_logs, ScreenShareCapturerFactory.Create());
                    _screenShareController.CapturerStopped += OnScreenShareCapturerStopped;
                }

                return _screenShareController;
            }
        }

        private void OnScreenShareCapturerStopped()
        {
            if (_suppressScreenShareCapturerStop || !_publisherScreenShareTrackIsEnabled)
            {
                return;
            }

            _publisherScreenShareTrackIsEnabled = false;
            _screenShareController?.BindNativeVideoSource(0);
            Publisher?.DisableScreenShareSender();
            SendLatestMuteState(TrackType.ScreenShare, false);
            ActiveCall?.RefreshSortedParticipants();
        }

        private void StopScreenShareCapture(bool notifySfu)
        {
            _suppressScreenShareCapturerStop = true;
            try
            {
                _screenShareController?.BindNativeVideoSource(0);
                _screenShareController?.Stop();
            }
            finally
            {
                _suppressScreenShareCapturerStop = false;
            }
            if (!_publisherScreenShareTrackIsEnabled && Publisher?.PublisherScreenShareTrack == null)
            {
                return;
            }

            var wasEnabled = _publisherScreenShareTrackIsEnabled;
            _publisherScreenShareTrackIsEnabled = false;
            Publisher?.DisableScreenShareSender();
            if (notifySfu && ActiveCall != null && CallState != CallingState.Leaving && CallState != CallingState.Left)
            {
                SendLatestMuteState(TrackType.ScreenShare, false);
            }

            if (wasEnabled)
            {
                ActiveCall?.RefreshSortedParticipants();
            }
        }

        private void TryPublishScreenShareWhenCaptureIsReady()
        {
            if (!_publisherScreenShareTrackIsEnabled || _screenShareController == null)
            {
                return;
            }

            if (Publisher == null || !Publisher.CanPublishScreenShare)
            {
                return;
            }

            if (_screenShareController.UsesNativeVideoSource)
            {
                if (_screenShareController.CaptureWidth <= 0 || _screenShareController.CaptureHeight <= 0)
                {
                    return;
                }

                if (Publisher.PublisherScreenShareTrack != null
                    && Publisher.PublisherScreenShareTrack.Enabled
                    && Publisher.PublisherScreenShareTrack.ExternalSourceHandle != 0)
                {
                    return;
                }

                ApplyPublisherScreenShareOutputState();
                return;
            }

            if (_screenShareController.CaptureTexture == null)
            {
                return;
            }

            if (Publisher.PublisherScreenShareTrack != null && Publisher.PublisherScreenShareTrack.Enabled)
            {
                var source = _screenShareController.CaptureTexture;
                var request = _screenShareController.ActiveRequest;
                if (request != null
                    && (!ReferenceEquals(Publisher.ScreenShareSource, source)
                        || Publisher.ScreenShareOutputWidth != source.width
                        || Publisher.ScreenShareOutputHeight != source.height))
                {
                    Publisher.PublishScreenShare(source, source.width, source.height, (uint)request.MaxFps);
                }

                return;
            }

            ApplyPublisherScreenShareOutputState();
        }

        private void ApplyPublisherScreenShareOutputState()
        {
            if (!_publisherScreenShareTrackIsEnabled)
            {
                _screenShareController?.BindNativeVideoSource(0);
                Publisher?.DisableScreenShareSender();
                if (ActiveCall != null)
                {
                    SendLatestMuteState(TrackType.ScreenShare, false);
                }

                return;
            }

            var request = ScreenShare.ActiveRequest;
            if (request == null || Publisher == null)
            {
                return;
            }

            if (ScreenShare.UsesNativeVideoSource)
            {
                if (ScreenShare.CaptureWidth <= 0 || ScreenShare.CaptureHeight <= 0)
                {
                    return;
                }

                var handle = Publisher.PublishNativeScreenShare(
                    ScreenShare.CaptureWidth, ScreenShare.CaptureHeight, (uint)request.MaxFps);
                ScreenShare.BindNativeVideoSource(handle);
                SendLatestMuteState(TrackType.ScreenShare, true);
                return;
            }

            var texture = ScreenShare.CaptureTexture;
            if (texture == null)
            {
                return;
            }

            Publisher.PublishScreenShare(texture, texture.width, texture.height, (uint)request.MaxFps);
            SendLatestMuteState(TrackType.ScreenShare, true);
        }

        private void ThrowIfNotMainThread(string methodName)
        {
            if (Thread.CurrentThread.ManagedThreadId != _mainThreadId)
            {
                throw new InvalidOperationException(methodName + " must be called from the Unity main thread.");
            }
        }

        private int CurrentMuteGeneration(TrackType trackType)
        {
            switch (trackType)
            {
                case TrackType.Video: return _videoMuteGeneration;
                case TrackType.ScreenShare: return _screenShareMuteGeneration;
                default: return _audioMuteGeneration;
            }
        }

        private int IncrementMuteGeneration(TrackType trackType)
        {
            switch (trackType)
            {
                case TrackType.Video: return ++_videoMuteGeneration;
                case TrackType.ScreenShare: return ++_screenShareMuteGeneration;
                default: return ++_audioMuteGeneration;
            }
        }

        private bool IsPublisherTrackPublished(TrackType trackType)
        {
            switch (trackType)
            {
                case TrackType.Video: return IsPublisherVideoPublished;
                case TrackType.ScreenShare: return _publisherScreenShareTrackIsEnabled;
                default: return IsPublisherAudioPublished;
            }
        }

        private bool IsCurrentMuteRetryRun(TrackType trackType, int runId)
        {
            switch (trackType)
            {
                case TrackType.Video: return runId == _videoMuteRetryRunId;
                case TrackType.ScreenShare: return runId == _screenShareMuteRetryRunId;
                default: return runId == _audioMuteRetryRunId;
            }
        }

        private bool IsMuteSyncInFlight(TrackType trackType)
        {
            switch (trackType)
            {
                case TrackType.Video: return _videoMuteSyncInFlight;
                case TrackType.ScreenShare: return _screenShareMuteSyncInFlight;
                default: return _audioMuteSyncInFlight;
            }
        }

        private int BeginMuteSyncRun(TrackType trackType)
        {
            switch (trackType)
            {
                case TrackType.Video:
                    _videoMuteSyncInFlight = true;
                    return ++_videoMuteSyncRunId;
                case TrackType.ScreenShare:
                    _screenShareMuteSyncInFlight = true;
                    return ++_screenShareMuteSyncRunId;
                default:
                    _audioMuteSyncInFlight = true;
                    return ++_audioMuteSyncRunId;
            }
        }

        private void EndMuteSyncRun(TrackType trackType, int runId)
        {
            if (!IsCurrentMuteSyncRun(trackType, runId))
            {
                return;
            }

            switch (trackType)
            {
                case TrackType.Video:
                    _videoMuteSyncInFlight = false;
                    _videoMuteSyncTask = null;
                    break;
                case TrackType.ScreenShare:
                    _screenShareMuteSyncInFlight = false;
                    _screenShareMuteSyncTask = null;
                    break;
                default:
                    _audioMuteSyncInFlight = false;
                    _audioMuteSyncTask = null;
                    break;
            }
        }

        private bool IsCurrentMuteSyncRun(TrackType trackType, int runId)
        {
            switch (trackType)
            {
                case TrackType.Video: return runId == _videoMuteSyncRunId;
                case TrackType.ScreenShare: return runId == _screenShareMuteSyncRunId;
                default: return runId == _audioMuteSyncRunId;
            }
        }

        private Task GetMuteSyncTask(TrackType trackType)
        {
            switch (trackType)
            {
                case TrackType.Video: return _videoMuteSyncTask;
                case TrackType.ScreenShare: return _screenShareMuteSyncTask;
                default: return _audioMuteSyncTask;
            }
        }

        private void SetMuteSyncTask(TrackType trackType, Task task)
        {
            switch (trackType)
            {
                case TrackType.Video:
                    _videoMuteSyncTask = task;
                    break;
                case TrackType.ScreenShare:
                    _screenShareMuteSyncTask = task;
                    break;
                default:
                    _audioMuteSyncTask = task;
                    break;
            }
        }

        private int GetMuteLastAttemptedGeneration(TrackType trackType)
        {
            switch (trackType)
            {
                case TrackType.Video: return _videoMuteLastAttemptedGeneration;
                case TrackType.ScreenShare: return _screenShareMuteLastAttemptedGeneration;
                default: return _audioMuteLastAttemptedGeneration;
            }
        }

        private void SetMuteLastAttemptedGeneration(TrackType trackType, int generation)
        {
            switch (trackType)
            {
                case TrackType.Video:
                    _videoMuteLastAttemptedGeneration = generation;
                    break;
                case TrackType.ScreenShare:
                    _screenShareMuteLastAttemptedGeneration = generation;
                    break;
                default:
                    _audioMuteLastAttemptedGeneration = generation;
                    break;
            }
        }

        private ScreenShareController _screenShareController;
        private bool _suppressScreenShareCapturerStop;

        private bool AssertMainThread()
        {
            if (Thread.CurrentThread.ManagedThreadId != _mainThreadId)
            {
                _logs.Error("Called Not from the main thread!!!");
                //throw new InvalidOperationException("Called Not from the main thread!!!");
                
                //StreamTODO: fix this later, if not main thread then set a flag and execute by Update()

                return false;
            }

            return true;
        }
    }
}