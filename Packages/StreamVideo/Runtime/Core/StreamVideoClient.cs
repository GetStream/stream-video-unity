#if (UNITY_ANDROID || UNITY_IOS) && !UNITY_EDITOR
#define STREAM_NATIVE_AUDIO //Defined in multiple files
#endif
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using StreamVideo.Core.QueryBuilders.Sort.Calls;
using StreamVideo.Core.Auth;
using StreamVideo.Core.Configs;
using StreamVideo.Core.DeviceManagers;
using StreamVideo.Core.Exceptions;
using StreamVideo.Core.InternalDTO.Events;
using StreamVideo.Core.InternalDTO.Requests;
using StreamVideo.Core.InternalDTO.Responses;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Core.Platform;
using StreamVideo.Core.Models;
using StreamVideo.Core.QueryBuilders.Filters;
using StreamVideo.Core.State;
using StreamVideo.Core.State.Caches;
using StreamVideo.Core.StatefulModels;
using StreamVideo.Core.Utils;
using StreamVideo.Libs;
using StreamVideo.Libs.AppInfo;
using StreamVideo.Libs.iOSAudioManagers;
using StreamVideo.Libs.Auth;
using StreamVideo.Libs.Http;
using StreamVideo.Libs.Logs;
using StreamVideo.Libs.NetworkMonitors;
using StreamVideo.Libs.Serialization;
using StreamVideo.Libs.Time;
using StreamVideo.Libs.Utils;
using StreamVideo.Libs.VideoClientInstanceRunner;
using StreamVideo.Libs.Websockets;
using Unity.WebRTC;
using UnityEngine;
using Cache = StreamVideo.Core.State.Caches.Cache;

namespace StreamVideo.Core
{
    public enum DisconnectReason
    {
        /// <summary>
        /// Coordinator WebSocket disconnected.
        /// </summary>
        CoordinatorWsDisconnected,
    }

    /// <summary>
    /// Android audio usage modes for Oboe audio streams.
    /// </summary>
    public enum AndroidAudioUsageMode
    {
        /// <summary>
        /// Media usage mode - suitable for media playback (e.g., music, video).
        /// Use this for viewers/consumers in livestream scenarios.
        /// </summary>
        Media = 1,

        /// <summary>
        /// Voice communication usage mode - optimized for voice calls.
        /// Use this for broadcasters/hosts in livestream scenarios.
        /// </summary>
        VoiceCommunication = 2
    }

    /// <summary>
    /// Reason why the local user left the active call.
    /// </summary>
    public enum CallLeaveReason
    {
        Unknown,
        UserLeft,
        CallEndedByServer,
        Kicked,
        ConnectionFailed,
        ClientDisconnected,
    }

    public delegate void CallHandler(IStreamCall call);

    public delegate void CallLeftHandler(IStreamCall call, CallLeaveReason reason);

    public delegate void ConnectHandler(IStreamVideoUser localUser);

    public delegate void DisconnectedHandler(DisconnectReason reason);

    public sealed class StreamVideoClient : IStreamVideoClient, IInternalStreamVideoClient, IStreamClientCoroutineHost
    {
        public event ConnectHandler Connected;

        public event DisconnectedHandler Disconnected;

        public event CallHandler CallJoined;
        public event CallHandler CallLeaving;
        public event CallLeftHandler CallLeft;

        public IStreamVideoUser LocalUser { get; private set; }
        public IStreamCall ActiveCall => InternalLowLevelClient.RtcSession.ActiveCall;

        public bool IsConnected => InternalLowLevelClient.ConnectionState == ConnectionState.Connected;

        public IStreamVideoDeviceManager VideoDeviceManager => _videoDeviceManager;
        public IStreamAudioDeviceManager AudioDeviceManager => _audioDeviceManager;

        /// <summary>
        /// Use this method to create the Video Client. You should have only one instance of this class
        /// </summary>
        public static IStreamVideoClient CreateDefaultClient(StreamClientConfig config = default)
        {
            var factory = new StreamDependenciesFactory();

            var snapshot = config?.Clone() ?? StreamClientConfig.Default;
            var isDebugMode = snapshot.LogLevel.IsDebugEnabled();
            var logs = factory.CreateLogger(snapshot.LogLevel.ToLogLevel());
            var applicationInfo = factory.CreateApplicationInfo();
            var coordinatorWebSocket
                = factory.CreateWebsocketClient(logs, isDebugMode: isDebugMode, "Coordinator");

            var httpClient = factory.CreateHttpClient();
            var serializer = factory.CreateSerializer();
            var timeService = factory.CreateTimeService();
            var networkMonitor = factory.CreateNetworkMonitor();
            var gameObjectRunner = factory.CreateClientRunner();
            CapturePermissionRequests.NoteMainThread();

            var client = new StreamVideoClient(coordinatorWebSocket, SfuWebSocketFactory, httpClient,
                serializer, timeService, networkMonitor, applicationInfo, logs, snapshot);

            gameObjectRunner?.RunClientInstance(client);

            return client;

            IWebsocketClient SfuWebSocketFactory()
                => factory.CreateWebsocketClient(logs, isDebugMode: isDebugMode, "SFU");
        }

        /// <inheritdoc cref="StreamVideoLowLevelClient.CreateDeveloperAuthToken"/>
        public static string CreateDeveloperAuthToken(string userId)
            => StreamVideoLowLevelClient.CreateDeveloperAuthToken(userId);

        /// <inheritdoc cref="StreamVideoLowLevelClient.SanitizeUserId"/>
        public static string SanitizeUserId(string userId) => StreamVideoLowLevelClient.SanitizeUserId(userId);

        public Task<IStreamCall> GetCallAsync(StreamCallType callType, string callId)
            => GetCallAsync(callType, callId, CancellationToken.None);

        public async Task<IStreamCall> GetCallAsync(StreamCallType callType, string callId,
            CancellationToken cancellationToken)
        {
            ThrowIfDisposed();
            cancellationToken.ThrowIfCancellationRequested();

            var requestCid = $"{callType}:{callId}";

            //StreamTodo: validate input
            GetCallResponseInternalDTO callData;
            bool watchSuperseded;
            using (var sessionLinkedCts = CreateSessionLinkedTokenSource(cancellationToken, out var sessionGeneration))
            {
                var stopWatchingGenerationBefore = _stopWatchingGenerationSequence;
                IncrementInFlightWatchRequest(requestCid);
                try
                {
                    callData = await InternalLowLevelClient.InternalVideoClientApi.GetCallAsync(callType, callId,
                        new GetOrCreateCallRequestInternalDTO(), sessionLinkedCts.Token);
                    watchSuperseded = IsWatchSuperseded(callData?.Call?.Cid, requestCid, stopWatchingGenerationBefore);
                }
                catch (StreamApiException e) when (IsNotFoundError(e))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    ThrowIfSessionSuperseded(sessionGeneration);
                    return null;
                }
                catch (OperationCanceledException)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    ThrowIfSessionSuperseded(sessionGeneration);
                    throw;
                }
                finally
                {
                    DecrementInFlightWatchRequest(requestCid, sessionGeneration);
                }

                cancellationToken.ThrowIfCancellationRequested();
                ThrowIfSessionSuperseded(sessionGeneration);
            }

            if (callData?.Call != null &&
                TryGetCachedCallForResponse(callData.Call.Cid, requestCid, out var existingCall))
            {
                if (watchSuperseded)
                {
                    return existingCall;
                }

                if (existingCall.EndedAt.HasValue && !callData.Call.EndedAt.HasValue &&
                    !StreamCall.IsNewCallInstanceForEndedCall(existingCall.CreatedAt, existingCall.EndedAt,
                        callData.Call))
                {
                    if (IsWatchSessionActive())
                    {
                        TrackWatchedCall(existingCall);
                    }

                    return existingCall;
                }
            }

            var call = _cache.TryCreateOrUpdate(callData);
            if (!watchSuperseded && IsWatchSessionActive())
            {
                TrackWatchedCall(call);
            }
            return call;
        }

        public Task<IStreamCall> GetOrCreateCallAsync(StreamCallType callType, string callId)
            => GetOrCreateCallAsync(callType, callId, CancellationToken.None);

        //StreamTodo: add more params (same as in JoinCallAsync) + add to interface
        public async Task<IStreamCall> GetOrCreateCallAsync(StreamCallType callType, string callId,
            CancellationToken cancellationToken)
        {
            ThrowIfDisposed();
            cancellationToken.ThrowIfCancellationRequested();

            var requestCid = $"{callType}:{callId}";

            //StreamTodo: validate input
            GetOrCreateCallResponseInternalDTO callData;
            bool watchSuperseded;
            using (var sessionLinkedCts = CreateSessionLinkedTokenSource(cancellationToken, out var sessionGeneration))
            {
                var stopWatchingGenerationBefore = _stopWatchingGenerationSequence;
                IncrementInFlightWatchRequest(requestCid);
                try
                {
                    callData = await InternalLowLevelClient.InternalVideoClientApi.GetOrCreateCallAsync(callType,
                        callId, new GetOrCreateCallRequestInternalDTO(), sessionLinkedCts.Token);
                    watchSuperseded = IsWatchSuperseded(callData?.Call?.Cid, requestCid, stopWatchingGenerationBefore);
                }
                catch (OperationCanceledException)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    ThrowIfSessionSuperseded(sessionGeneration);
                    throw;
                }
                finally
                {
                    DecrementInFlightWatchRequest(requestCid, sessionGeneration);
                }

                cancellationToken.ThrowIfCancellationRequested();
                ThrowIfSessionSuperseded(sessionGeneration);
            }

            //StreamTodo: what if null?
            if (callData?.Call != null &&
                TryGetCachedCallForResponse(callData.Call.Cid, requestCid, out var existingCall))
            {
                if (watchSuperseded)
                {
                    return existingCall;
                }

                if (existingCall.EndedAt.HasValue && !callData.Call.EndedAt.HasValue &&
                    !StreamCall.IsNewCallInstanceForEndedCall(existingCall.CreatedAt, existingCall.EndedAt,
                        callData.Call, callData.Created))
                {
                    if (IsWatchSessionActive())
                    {
                        TrackWatchedCall(existingCall);
                    }

                    return existingCall;
                }
            }

            var call = _cache.TryCreateOrUpdate(callData);
            if (!watchSuperseded && IsWatchSessionActive())
            {
                TrackWatchedCall(call);
            }
            return call;
        }

        public Task<IStreamCall> JoinCallAsync(StreamCallType callType, string callId)
            => JoinCallAsync(callType, callId, options: null, CancellationToken.None);

        public Task<IStreamCall> JoinCallAsync(StreamCallType callType, string callId,
            CancellationToken cancellationToken)
            => JoinCallAsync(callType, callId, options: null, cancellationToken);

        public Task<IStreamCall> JoinCallAsync(StreamCallType callType, string callId, JoinCallOptions options)
            => JoinCallAsync(callType, callId, options, CancellationToken.None);

        public async Task<IStreamCall> JoinCallAsync(StreamCallType callType, string callId,
            JoinCallOptions options, CancellationToken cancellationToken)
        {
            ThrowIfDisposed();
            _videoDeviceManager?.SyncCapturePermissionState();
            _audioDeviceManager?.SyncCapturePermissionState();
            var create = options != null && options.Create;
            var hint = options != null && options.HintHighScaleLivestreamPublisher;
            var joinCallData = new JoinCallData(callType, callId, create, ring: false, notify: false,
                string.Empty, null, hint);
            await InternalLowLevelClient.StartCallSessionAsync(joinCallData, cancellationToken);
            var activeCall = ActiveCall;
            if (activeCall != null && !string.IsNullOrEmpty(activeCall.Cid))
            {
                _unwatchedCallCids.Remove(activeCall.Cid);
                if (IsWatchSessionActive() && !activeCall.EndedAt.HasValue)
                {
                    _connectionWatchedCallCids.Add(activeCall.Cid);
                }
            }

            CallJoined.SafeInvoke(activeCall, _logs);
            return activeCall;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            ClearWatchedCalls();
            Volatile.Write(ref _pendingDisconnectResetToken, 0);
            ResetSessionState();
            _backgroundAudio.Dispose();
            CapturePermissionRequests.CancelPending();
            _captureCoroutineRunner = null;
#if STREAM_DEBUG_ENABLED
            _logsCollector?.Dispose();
#endif
            _audioDeviceManager?.Dispose();
            _videoDeviceManager?.Dispose();

            UnsubscribeFrom(InternalLowLevelClient);
            InternalLowLevelClient?.Dispose();
            Destroyed?.Invoke();
        }

        //StreamTodo: Consider removing this overload and exposing ConnectAsync() DisconnectAsync() only. The config would contain credentials (token or token provider), etc.
        //Similar to Android SDK: https://getstream.io/video/docs/android/guides/client-auth/

        public Task<IStreamVideoUser> ConnectUserAsync(AuthCredentials credentials)
            => ConnectUserAsync(credentials, CancellationToken.None);

        public async Task<IStreamVideoUser> ConnectUserAsync(AuthCredentials credentials,
            CancellationToken cancellationToken)
        {
            ThrowIfDisposed();

            if (!credentials.IsAnyEmpty())
            {
                ClearWatchedCallsIfSwitchingUser(credentials.ApiKey, credentials.UserId);
            }

            await InternalLowLevelClient.ConnectUserAsync(credentials, cancellationToken);
            return OnUserConnected();
        }

        public Task<IStreamVideoUser> ConnectUserAsync(string apiKey, string userId, ITokenProvider tokenProvider)
            => ConnectUserAsync(apiKey, userId, tokenProvider, CancellationToken.None);

        public async Task<IStreamVideoUser> ConnectUserAsync(string apiKey, string userId,
            ITokenProvider tokenProvider, CancellationToken cancellationToken)
        {
            ThrowIfDisposed();

            if (tokenProvider != null && !string.IsNullOrEmpty(apiKey) && !string.IsNullOrEmpty(userId))
            {
                ClearWatchedCallsIfSwitchingUser(apiKey, userId);
            }

            await InternalLowLevelClient.ConnectUserAsync(apiKey, userId, tokenProvider, cancellationToken);
            return OnUserConnected();
        }

        public void Update()
        {
            UpdateAudioDeviceRecovery(Time.unscaledTime);

            InternalLowLevelClient.Update();
            _videoDeviceManager?.Update();
            _audioDeviceManager?.Update();
            _backgroundAudio.Tick(Time.unscaledTime);
            var timerError = _backgroundAudio.ConsumeTimerError();
            if (timerError != null)
            {
                _logs.Error("Background health check failed: " + timerError);
            }
        }

        public void OnApplicationPause(bool pauseStatus)
        {
            if (!RunsMobileApplicationPause)
            {
                return;
            }

            ApplyMobileApplicationPause(pauseStatus);
        }

        internal bool AudioDeviceCheckPending => _audioDeviceCheckDueAt.HasValue;

        /// <summary>
        /// Editor tests set this so <see cref="OnApplicationPause"/> runs the mobile body.
        /// The player guard stays in place when it is false.
        /// </summary>
        internal void EnableMobilePauseForTests() => _runMobilePauseForTests = true;

        /// <summary>
        /// Editor tests set this because <see cref="IOSAudioManager.IsSupported"/> is false
        /// off the iOS player. Read and cleared like the native request.
        /// </summary>
        internal bool IosAudioDeviceRestartRequestedForTests { get; set; }

        /// <summary>
        /// Editor tests set this to simulate an iOS audio interruption that began without
        /// a matching interruption-ended notification. Consumed only on resume.
        /// </summary>
        internal bool IosAudioInterruptionPendingForTests { get; set; }

        /// <summary>
        /// Editor tests set this to simulate <see cref="IOSAudioManager.IsAudioSessionReadyForWebRTC"/>
        /// off the iOS player (e.g. <c>false</c> when Unity FMOD clobbered <c>AVAudioSession</c>).
        /// When <c>null</c>, non-iOS targets treat the session as ready.
        /// </summary>
        internal bool? IosAudioSessionReadyForTests { get; set; }

        /// <summary>
        /// Restarts capture and playback after an iOS interruption or media services reset,
        /// then checks that the audio device is running after each restart and restarts again
        /// a bounded number of times when it is not. Coordinates with the native iOS recovery
        /// coordinator so foreground checks join in-flight native recovery and share retry budgets.
        /// </summary>
        internal void UpdateAudioDeviceRecovery(float unscaledNow)
        {
            var rtcSession = InternalLowLevelClient.RtcSession;
            var hasNativeStatus = rtcSession.TryGetNativeAudioRecoveryStatus(out var nativeStatus);
            if (hasNativeStatus)
            {
                if (nativeStatus.IsInFlight)
                {
                    SyncNativeRecoveryAttemptCount(nativeStatus);

                    if (_audioDeviceCheckDueAt.HasValue && unscaledNow >= _audioDeviceCheckDueAt.Value)
                    {
                        _audioDeviceCheckBaseline = null;
                        _audioDeviceCheckCaptureBaseline = null;
                        _audioDeviceCheckDueAt = unscaledNow + AudioDeviceCheckSampleSeconds;
                    }
                    return;
                }

                if (nativeStatus.IsInterrupted)
                {
                    return;
                }

                if (rtcSession.HasActiveNativeAudio
                    && !_audioDeviceCheckDueAt.HasValue
                    && nativeStatus.NeedsForegroundFallback
                    && !IsManagedFallbackArmed(nativeStatus))
                {
                    SyncNativeRecoveryAttemptCount(nativeStatus);
                    MarkManagedFallbackArmed(nativeStatus);
                    _logs.Warning(
                        $"Native iOS audio recovery deferred in foreground "
                        + $"(gen={nativeStatus.OwnerGeneration}, seq={nativeStatus.InterruptionSequence}, "
                        + $"state={nativeStatus.State}, reason={nativeStatus.FailureReason}, "
                        + $"attempts={nativeStatus.AttemptsUsed}); arming managed audio device check.");
                    BeginAudioDeviceCheck(unscaledNow, resetAttempts: false);
                    return;
                }
            }

            if (ConsumeIosAudioDeviceRestartRequest())
            {
                _logs.Info("iOS audio session requested a capture and playback restart.");
                rtcSession.RestartAudioDevicesAfterResume();
                _audioDeviceManager.ReapplySelectedOutputRoute();
                BeginAudioDeviceCheck(unscaledNow);
                return;
            }

            if (!_audioDeviceCheckDueAt.HasValue || unscaledNow < _audioDeviceCheckDueAt.Value)
            {
                return;
            }

            var hasFullHealthCounters = rtcSession.TryGetNativeAudioHealthCounters(
                out var framesPlayed, out var captureCallbacks, out var captureAttached);
            if (!hasFullHealthCounters && !rtcSession.TryGetNativeAudioFramesPlayed(out framesPlayed))
            {
                _audioDeviceCheckDueAt = null;
                return;
            }

            var sessionClobbered = rtcSession.HasActiveNativeAudio && !IsIosAudioSessionReadyForWebRTC();
            var expectPlayback = !hasFullHealthCounters || rtcSession.IsNativeAudioPlaybackExpected;
            var expectCapture = hasFullHealthCounters && rtcSession.IsNativeAudioCaptureExpected;

            if (!_audioDeviceCheckBaseline.HasValue)
            {
                // Sampled after the settle delay so frames played before a later stop do not count.
                _audioDeviceCheckBaseline = framesPlayed;
                _audioDeviceCheckCaptureBaseline = captureCallbacks;
                _audioDeviceCheckDueAt = unscaledNow + AudioDeviceCheckSampleSeconds;
                return;
            }

            var playoutHealthy = !expectPlayback || framesPlayed > _audioDeviceCheckBaseline.Value;
            var captureHealthy = !expectCapture ||
                (captureAttached &&
                 _audioDeviceCheckCaptureBaseline.HasValue &&
                 captureCallbacks > _audioDeviceCheckCaptureBaseline.Value);

            if (!sessionClobbered && playoutHealthy && captureHealthy)
            {
                _audioDeviceCheckDueAt = null;
                return;
            }

            if (_audioDeviceRestartAttempts >= MaxAudioDeviceRestartAttempts)
            {
                _logs.Error("Audio device is still not running after " + _audioDeviceRestartAttempts
                    + " restarts. Microphone and speaker stay silent until the next resume or interruption end.");
                _audioDeviceCheckDueAt = null;
                return;
            }

            _audioDeviceRestartAttempts++;
            _logs.Warning("Audio device is not running after resume. Restart attempt " + _audioDeviceRestartAttempts
                + " of " + MaxAudioDeviceRestartAttempts + " (sessionClobbered=" + sessionClobbered
                + ", playoutHealthy=" + playoutHealthy + ", captureHealthy=" + captureHealthy + ").");
            rtcSession.RestartAudioDevicesAfterResume();
            _audioDeviceManager.ReapplySelectedOutputRoute();
            ScheduleAudioDeviceCheck(unscaledNow);
        }

        private bool ConsumeIosAudioDeviceRestartRequest()
        {
            if (IosAudioDeviceRestartRequestedForTests)
            {
                IosAudioDeviceRestartRequestedForTests = false;
                return true;
            }

            return IOSAudioManager.IsSupported && IOSAudioManager.ConsumeAudioDeviceRestartRequest();
        }

        private bool ConsumeIosAudioInterruptionPending()
        {
            if (IosAudioInterruptionPendingForTests)
            {
                IosAudioInterruptionPendingForTests = false;
                return true;
            }

            return IOSAudioManager.IsSupported && IOSAudioManager.ConsumeAudioInterruptionPending();
        }

        private bool IsIosAudioSessionReadyForWebRTC()
        {
            if (IosAudioSessionReadyForTests.HasValue)
            {
                return IosAudioSessionReadyForTests.Value;
            }

            return !IOSAudioManager.IsSupported || IOSAudioManager.IsAudioSessionReadyForWebRTC;
        }

        private void BeginAudioDeviceCheck(float unscaledNow, bool resetAttempts = true)
        {
            if (resetAttempts)
            {
                _audioDeviceRestartAttempts = 0;
            }
            ScheduleAudioDeviceCheck(unscaledNow);
        }

        private void ScheduleAudioDeviceCheck(float unscaledNow)
        {
            _audioDeviceCheckBaseline = null;
            _audioDeviceCheckCaptureBaseline = null;
            _audioDeviceCheckDueAt = unscaledNow + AudioDeviceCheckSettleSeconds;
        }

        private void CancelAudioDeviceCheck()
        {
            _audioDeviceCheckDueAt = null;
            _audioDeviceCheckBaseline = null;
            _audioDeviceCheckCaptureBaseline = null;
        }

        private void SyncNativeRecoveryAttemptCount(RtcSession.NativeAudioRecoveryStatus status)
        {
            var isNewSequence = _lastNativeRecoveryGeneration != status.OwnerGeneration
                || _lastNativeRecoverySequence != status.InterruptionSequence;
            if (isNewSequence)
            {
                _lastNativeRecoveryGeneration = status.OwnerGeneration;
                _lastNativeRecoverySequence = status.InterruptionSequence;
                _audioDeviceRestartAttempts = status.AttemptsUsed;
            }
            else if (status.AttemptsUsed > _audioDeviceRestartAttempts)
            {
                _audioDeviceRestartAttempts = status.AttemptsUsed;
            }
        }

        private bool IsManagedFallbackArmed(RtcSession.NativeAudioRecoveryStatus status)
            => _managedFallbackArmedGeneration == status.OwnerGeneration
               && _managedFallbackArmedSequence == status.InterruptionSequence;

        private void MarkManagedFallbackArmed(RtcSession.NativeAudioRecoveryStatus status)
        {
            _managedFallbackArmedGeneration = status.OwnerGeneration;
            _managedFallbackArmedSequence = status.InterruptionSequence;
        }

        internal void ApplyMobileApplicationPause(bool pauseStatus)
        {
            if (!pauseStatus)
            {
                _videoDeviceManager?.SyncCapturePermissionState();
                _audioDeviceManager?.SyncCapturePermissionState();
            }

            var rtcSession = InternalLowLevelClient.RtcSession;
            var suspendAudio = pauseStatus && (!_backgroundAudio.Enabled || _config.Audio.SuspendAudioOnBackground);
            // Release the service before capture stops. On resume, restore capture before the
            // service is allowed to start again.
            _backgroundAudio.OnApplicationPauseBeforeCapture(
                pauseStatus, suspendAudio, rtcSession.CallState, Time.unscaledTime);
            rtcSession.SetPublisherVideoSuspended(pauseStatus);
            rtcSession.SetPublisherAudioSuspended(suspendAudio);
            rtcSession.SetAudioPlaybackSuspended(suspendAudio);

            if (pauseStatus)
            {
                rtcSession.FlushPendingNativeAudioCaptureUpdate();
                rtcSession.SyncNativeAudioRecoveryPolicy(
                    suspendAudio,
                    _backgroundAudio.Enabled,
                    _audioDeviceManager != null && _audioDeviceManager.HasCapturePermission,
                    _audioDeviceManager != null ? (int)_audioDeviceManager.SelectedOutputRoute : 0);
                CancelAudioDeviceCheck();
                if (suspendAudio)
                {
                    _audioDeviceManager.CancelPendingOutputRouteRestart();
                }
                // Only iOS exposes the duplex callback counter. Never tear down a working
                // background call just because Unity resumes its player loop.
                _iosFramesAtPause = _backgroundAudio.KeepsAudioAlive
                    && rtcSession.TryGetNativeAudioFramesPlayed(out var framesAtPause)
                    ? framesAtPause : (ulong?)null;
            }
            else
            {
                rtcSession.SyncNativeAudioRecoveryPolicy(
                    managedAudioSuspended: false,
                    _backgroundAudio.Enabled,
                    _audioDeviceManager != null && _audioDeviceManager.HasCapturePermission,
                    _audioDeviceManager != null ? (int)_audioDeviceManager.SelectedOutputRoute : 0);
                rtcSession.ReconcileNativeAudioBookkeepingFromNativeHealth();

                var audioContinued = _iosFramesAtPause.HasValue
                    && rtcSession.TryGetNativeAudioFramesPlayed(out var framesNow)
                    && framesNow > _iosFramesAtPause.Value;
                _iosFramesAtPause = null;
                var hasActiveNativeAudio = rtcSession.HasActiveNativeAudio;
                var sessionClobbered = hasActiveNativeAudio && !IsIosAudioSessionReadyForWebRTC();

                // Read native recovery coordinator status BEFORE consuming legacy flags so
                // foreground reconciliation joins any in-flight native recovery and avoids
                // tearing down audio that already recovered cleanly in the background.
                RtcSession.NativeAudioRecoveryStatus nativeStatus = default;
                var hasNativeStatus = hasActiveNativeAudio &&
                    rtcSession.TryGetNativeAudioRecoveryStatus(out nativeStatus);
                var restartRequested = ConsumeIosAudioDeviceRestartRequest();
                var interruptedWhileBackgrounded = ConsumeIosAudioInterruptionPending();

                if (hasNativeStatus)
                {
                    if (nativeStatus.IsInFlight)
                    {
                        _logs.Info(
                            $"Joining in-flight native iOS audio recovery on resume "
                            + $"(gen={nativeStatus.OwnerGeneration}, seq={nativeStatus.InterruptionSequence}, "
                            + $"state={nativeStatus.State}, attempts={nativeStatus.AttemptsUsed}).");
                        _lastNativeRecoveryGeneration = nativeStatus.OwnerGeneration;
                        _lastNativeRecoverySequence = nativeStatus.InterruptionSequence;
                        _audioDeviceRestartAttempts = nativeStatus.AttemptsUsed;
                        MarkManagedFallbackArmed(nativeStatus);
                        _audioDeviceManager.ReapplySelectedOutputRoute();
                        BeginAudioDeviceCheck(Time.unscaledTime, resetAttempts: false);
                    }
                    else if (nativeStatus.IsRecovered && !sessionClobbered && nativeStatus.HasAllRequestedDirectionsVerified)
                    {
                        _logs.Info(
                            $"Native iOS audio recovery already verified before foreground "
                            + $"(gen={nativeStatus.OwnerGeneration}, seq={nativeStatus.InterruptionSequence}, "
                            + $"bgDone={nativeStatus.CompletedInBackground}); skipping restart.");
                        MarkManagedFallbackArmed(nativeStatus);
                        _audioDeviceManager.ReapplySelectedOutputRoute();
                        BeginAudioDeviceCheck(Time.unscaledTime);
                    }
                    else if (nativeStatus.State == RtcSession.NativeAudioRecoveryState.Idle
                             && !sessionClobbered
                             && !restartRequested
                             && !interruptedWhileBackgrounded
                             && audioContinued)
                    {
                        _audioDeviceManager.ReapplySelectedOutputRoute();
                        BeginAudioDeviceCheck(Time.unscaledTime);
                    }
                    else
                    {
                        var needForce = sessionClobbered || !audioContinued || restartRequested || interruptedWhileBackgrounded;
                        if (rtcSession.TryTriggerForegroundNativeAudioReconcile(needForce, out var reconciled))
                        {
                            if (reconciled.IsInFlight)
                            {
                                _logs.Info(
                                    $"Foreground audio reconciliation queued on native iOS coordinator "
                                    + $"(gen={reconciled.OwnerGeneration}, seq={reconciled.InterruptionSequence}, "
                                    + $"sessionClobbered={sessionClobbered}).");
                                _lastNativeRecoveryGeneration = reconciled.OwnerGeneration;
                                _lastNativeRecoverySequence = reconciled.InterruptionSequence;
                                _audioDeviceRestartAttempts = reconciled.AttemptsUsed;
                                MarkManagedFallbackArmed(reconciled);
                                _audioDeviceManager.ReapplySelectedOutputRoute();
                                BeginAudioDeviceCheck(Time.unscaledTime, resetAttempts: false);
                            }
                            else if (reconciled.IsInterrupted)
                            {
                                _logs.Info("Preserving active foreground iOS audio interruption on resume.");
                                _audioDeviceManager.ReapplySelectedOutputRoute();
                            }
                            else if (needForce || !reconciled.HasAllRequestedDirectionsVerified)
                            {
                                _logs.Info(
                                    $"Running managed audio restart fallback on resume "
                                    + $"(state={reconciled.State}, sessionClobbered={sessionClobbered}, "
                                    + $"interrupted={interruptedWhileBackgrounded}, audioContinued={audioContinued}).");
                                MarkManagedFallbackArmed(reconciled);
                                rtcSession.RestartAudioDevicesAfterResume();
                                _audioDeviceManager.ReapplySelectedOutputRoute();
                                BeginAudioDeviceCheck(Time.unscaledTime);
                            }
                            else
                            {
                                MarkManagedFallbackArmed(reconciled);
                                _audioDeviceManager.ReapplySelectedOutputRoute();
                                BeginAudioDeviceCheck(Time.unscaledTime);
                            }
                        }
                        else
                        {
                            MarkManagedFallbackArmed(nativeStatus);
                            rtcSession.RestartAudioDevicesAfterResume();
                            _audioDeviceManager.ReapplySelectedOutputRoute();
                            BeginAudioDeviceCheck(Time.unscaledTime);
                        }
                    }
                }
                else
                {
                    if (hasActiveNativeAudio
                        && (restartRequested || interruptedWhileBackgrounded || !audioContinued || sessionClobbered))
                    {
                        _logs.Info(
                            $"Restarting audio devices on resume (restartRequested={restartRequested}, "
                            + $"interrupted={interruptedWhileBackgrounded}, audioContinued={audioContinued}, "
                            + $"sessionClobbered={sessionClobbered}).");
                        rtcSession.RestartAudioDevicesAfterResume();
                    }

                    _audioDeviceManager.ReapplySelectedOutputRoute();

                    // Progress during the lock doesn't rule out a stall near unlock.
                    BeginAudioDeviceCheck(Time.unscaledTime);
                }
            }

            _backgroundAudio.OnApplicationPauseAfterCapture(suspendAudio, Time.unscaledTime);
        }

        private IStreamVideoUser OnUserConnected()
        {
#if STREAM_DEBUG_ENABLED
            _logs.Warning("StreamVideoClient - CONNECTION - Trigger Connected event.");
#endif

            Connected.SafeInvoke(LocalUser, _logs);
            return LocalUser;
        }

        private static bool IsMobilePlayer
        {
            get
            {
#if (UNITY_ANDROID || UNITY_IOS) && !UNITY_EDITOR
                return true;
#else
                return false;
#endif
            }
        }

        private bool RunsMobileApplicationPause => IsMobilePlayer || _runMobilePauseForTests;

        public async Task DisconnectAsync()
        {
            ThrowIfDisposed();
            ClearWatchedCalls();
            var disconnectResetToken = BeginPendingDisconnectReset();
            try
            {
                await InternalLowLevelClient.DisconnectAsync();
            }
            finally
            {
                TryConsumePendingDisconnectReset(disconnectResetToken);
            }
        }

        void IInternalStreamVideoClient.
            SetAudioInputSource(AudioSource audioSource) //StreamTodo order mismatch - put this lower
        {
            if (audioSource == null)
            {
                throw new ArgumentNullException(nameof(audioSource));
            }

            InternalLowLevelClient.RtcSession.AudioInput = audioSource;
        }

        //StreamTodo: add IsActive flag to SetCameraInputSource  SetAudioInputSource SetCameraInputSource

        //StreamTodo: later we should accept just Texture or RenderTexture or TextureProvider
        void IInternalStreamVideoClient.SetCameraInputSource(WebCamTexture webCamTexture)
        {
            if (webCamTexture == null)
            {
                throw new ArgumentNullException(nameof(webCamTexture));
            }

            InternalLowLevelClient.RtcSession.VideoInput = webCamTexture;
        }

        IEnumerator IStreamClientCoroutineHost.WebRTCUpdateCoroutine() => WebRTC.Update();

        void IStreamClientCoroutineHost.AttachCoroutineRunner(MonoBehaviour runner)
        {
            _captureCoroutineRunner = runner;
            if (runner != null)
            {
                CapturePermissionRequests.NoteMainThread();
                return;
            }

            CapturePermissionRequests.CancelPending();
        }

        MonoBehaviour IInternalStreamVideoClient.CaptureCoroutineRunner => _captureCoroutineRunner;

        // public void SetCameraInputSource(Camera sceneCamera)
        // {
        //     InternalLowLevelClient.RtcSession.VideoSceneInput = sceneCamera;
        // }

        public async Task<QueryCallsResult> QueryCallsAsync(IEnumerable<IFieldFilterRule> filters = null,
            CallSort sort = null, int limit = 25, string prev = null, string next = null,
            CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            cancellationToken.ThrowIfCancellationRequested();

            var request = new QueryCallsRequestInternalDTO
            {
                FilterConditions = FieldFilterRule.BuildFilterConditions(filters),
                Limit = limit,
                Next = next,
                Prev = prev,
                Sort = sort?.ToSortParamRequestList(),
                Watch = false
            };

            QueryCallsResponseInternalDTO response;
            using (var sessionLinkedCts = CreateSessionLinkedTokenSource(cancellationToken, out var sessionGeneration))
            {
                try
                {
                    response = await InternalLowLevelClient.InternalVideoClientApi.QueryCallsAsync(request,
                        sessionLinkedCts.Token);
                }
                catch (OperationCanceledException)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    ThrowIfSessionSuperseded(sessionGeneration);
                    throw;
                }

                cancellationToken.ThrowIfCancellationRequested();
                ThrowIfSessionSuperseded(sessionGeneration);
            }

            if (response == null || response.Calls == null || response.Calls.Count == 0)
            {
                return new QueryCallsResult(null, next: response?.Next, prev: response?.Prev);
            }

            var calls = new List<IStreamCall>(response.Calls.Count);
            foreach (var callDto in response.Calls)
            {
                var cid = callDto?.Call?.Cid;
                var wasEnded = !string.IsNullOrEmpty(cid) && TryGetCachedCall(cid)?.EndedAt.HasValue == true;
                var call = _cache.TryCreateOrUpdate(callDto);
                if (call != null)
                {
                    UntrackEndedCallIfNeeded(call, newlyEnded: !wasEnded);
                    calls.Add(call);
                }
            }

            return new QueryCallsResult(calls, next: response.Next, prev: response.Prev);
        }

        public void PauseMobileAudioPlayback() => InternalLowLevelClient.RtcSession.PauseMobileAudioPlayback();

        public void ResumeMobileAudioPlayback() => InternalLowLevelClient.RtcSession.ResumeMobileAudioPlayback();

        public void SetAndroidAudioUsageMode(AndroidAudioUsageMode usageMode)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            WebRTC.SetAndroidAudioUsageMode((Unity.WebRTC.AndroidAudioUsageMode)usageMode);
            _audioDeviceManager?.SetAndroidAudioUsageMode(usageMode);
            _logs.Warning("Set audio usage mode to " + Enum.GetName(typeof(AndroidAudioUsageMode), usageMode));
#else
            throw new NotSupportedException(
                $"{nameof(SetAndroidAudioUsageMode)} is only supported on Android platform.");
#endif
        }

        #region IStreamVideoClientEventsListener

        event Action IStreamVideoClientEventsListener.Destroyed
        {
            add => this.Destroyed += value;
            remove => this.Destroyed -= value;
        }

        void IStreamVideoClientEventsListener.Destroy()
        {
            if (Volatile.Read(ref _disposed) != 0 || Interlocked.Exchange(ref _destroyStarted, 1) != 0)
            {
                return;
            }

            // OnDestroy has already stopped the runner, so this thread has to pump the
            // disconnect continuations itself. The wait is bounded so quit cannot hang.
            var previousContext = SynchronizationContext.Current;
            var pump = new DestroyPumpContext(previousContext, _logs);
            SynchronizationContext.SetSynchronizationContext(pump);
            try
            {
                var stopTask = StartDestroyTask(() => InternalLowLevelClient.RtcSession.StopAsync(
                    "Video Client is being disposed", DestroyFinalStatsTimeoutMs, CallLeaveReason.ClientDisconnected));
                var disconnectTask = StartDestroyTask(DisconnectAsync);
                PumpUntil(pump, () => stopTask.IsCompleted && disconnectTask.IsCompleted, DestroyDisconnectTimeoutMs);
                LogDestroyTaskFailure(stopTask);
                LogDestroyTaskFailure(disconnectTask);
                if (!stopTask.IsCompleted || !disconnectTask.IsCompleted)
                {
                    _logs.Warning(
                        $"Destroy timed out after {DestroyDisconnectTimeoutMs} ms waiting for disconnect. " +
                        $"Stop completed: {stopTask.IsCompleted}. Disconnect completed: {disconnectTask.IsCompleted}.");
                }
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(previousContext);
                try
                {
                    Dispose();
                }
                catch (Exception e)
                {
                    _logs.Exception(e);
                }
                finally
                {
                    // Work still queued after the timeout goes back to the original context, like it would have without the pump.
                    pump.Close();
                }
            }
        }

        #endregion

        AudioProcessingConfig IInternalStreamVideoClient.GetAudioProcessingConfig()
        {
#if STREAM_NATIVE_AUDIO
            WebRTC.GetAudioProcessingModuleConfig(out var enabled, out var echoCancellationEnabled,
                out var autoGainEnabled, out var noiseSuppressionEnabled, out var noiseSuppressionLevel);
            return new AudioProcessingConfig
            {
                Enabled = enabled,
                EchoCancellationEnabled = echoCancellationEnabled,
                AutoGainEnabled = autoGainEnabled,
                NoiseSuppressionEnabled = noiseSuppressionEnabled,
                NoiseSuppressionLevel = NormalizeNativeNoiseSuppressionLevel(noiseSuppressionLevel, _logs),
            };
#else
            throw new NotSupportedException(
                $"{nameof(IInternalStreamVideoClient.GetAudioProcessingConfig)} is not supported on this platform.");
#endif
        }

        void IInternalStreamVideoClient.SetAudioProcessingConfig(AudioProcessingConfig config)
        {
            if (config == null)
            {
                throw new ArgumentNullException(nameof(config));
            }

            if (!Enum.IsDefined(typeof(NoiseSuppressionLevel), config.NoiseSuppressionLevel))
            {
                throw new ArgumentOutOfRangeException(
                    nameof(config),
                    config.NoiseSuppressionLevel,
                    $"Undefined {nameof(NoiseSuppressionLevel)} value: {config.NoiseSuppressionLevel}.");
            }

#if STREAM_NATIVE_AUDIO
            WebRTC.SetAudioProcessingModule(
                config.Enabled,
                config.EchoCancellationEnabled,
                config.AutoGainEnabled,
                config.NoiseSuppressionEnabled,
                (int)config.NoiseSuppressionLevel);
#else
            throw new NotSupportedException(
                $"{nameof(IInternalStreamVideoClient.SetAudioProcessingConfig)} is not supported on this platform.");
#endif
        }

        internal static NoiseSuppressionLevel NormalizeNativeNoiseSuppressionLevel(int rawLevel, ILogs logs = null)
        {
            var level = (NoiseSuppressionLevel)rawLevel;
            if (Enum.IsDefined(typeof(NoiseSuppressionLevel), level))
            {
                return level;
            }

            var clamped = rawLevel < (int)NoiseSuppressionLevel.Low
                ? NoiseSuppressionLevel.Low
                : NoiseSuppressionLevel.VeryHigh;
            logs?.Warning(
                $"Native WebRTC audio processing returned unexpected noise suppression level {rawLevel}; clamping to {clamped}.");
            return clamped;
        }

        StreamVideoLowLevelClient IInternalStreamVideoClient.InternalLowLevelClient => InternalLowLevelClient;

        string IInternalStreamVideoClient.LocalUserId
            => LocalUser?.Id ?? ((IAuthProvider)InternalLowLevelClient)?.UserId;

        int IInternalStreamVideoClient.SessionGeneration => Volatile.Read(ref _handleSessionGeneration);

        bool IInternalStreamVideoClient.IsDisposed => Volatile.Read(ref _disposed) != 0;

        bool IInternalStreamVideoClient.IsActiveOrLeavingHandle(object handle) => IsActiveOrLeavingHandle(handle);

        void IInternalStreamVideoClient.ThrowIfHandleInvalid(object handle, int handleSessionGeneration)
        {
            ThrowIfDisposed();
            if (handleSessionGeneration != Volatile.Read(ref _handleSessionGeneration)
                && !IsActiveOrLeavingHandle(handle))
            {
                throw new InvalidOperationException(
                    "This handle belongs to a previous client session and is no longer valid.");
            }
        }

        CancellationTokenSource IInternalStreamVideoClient.CreateSessionLinkedTokenSource(
            CancellationToken cancellationToken, out int sessionGeneration)
            => CreateSessionLinkedTokenSource(cancellationToken, out sessionGeneration);

        void IInternalStreamVideoClient.ThrowIfSessionSuperseded(int sessionGeneration)
            => ThrowIfSessionSuperseded(sessionGeneration);

        Task IInternalStreamVideoClient.LeaveCallAsync(IStreamCall call)
            => LeaveCallAsync(call, CallLeaveReason.UserLeft);

        void IInternalStreamVideoClient.StopWatchingCall(IStreamCall call, int handleSessionGeneration)
        {
            if (call == null || string.IsNullOrEmpty(call.Cid))
            {
                return;
            }

            // Ignore stale handles from a previous session that are still temporarily valid inside CallLeft
            // during DisconnectAsync so they cannot disturb a new session's watched calls.
            if (handleSessionGeneration != Volatile.Read(ref _handleSessionGeneration))
            {
                return;
            }

            if (ReferenceEquals(ActiveCall, call) || AreWatchCidsEqual(CurrentOrJoiningCallCid, call.Cid))
            {
                UntrackWatchedCall(call.Cid);
                if (call.EndedAt.HasValue)
                {
                    _connectionWatchedCallCids.Remove(call.Cid);
                }
                BumpStopWatchingGeneration(call.Cid);
                return;
            }

            if (call.EndedAt.HasValue)
            {
                UntrackWatchedCall(call.Cid);
                _connectionWatchedCallCids.Remove(call.Cid);
                BumpStopWatchingGeneration(call.Cid);
                return;
            }

            var wasWatched = _watchedCalls.Remove(call.Cid);
            var wasConnectionWatched = _connectionWatchedCallCids.Remove(call.Cid);
            var hasInFlightWatchRequest = HasInFlightWatchRequest(call.Cid);
            if (!wasWatched && !wasConnectionWatched && !hasInFlightWatchRequest)
            {
                return;
            }

            BumpStopWatchingGeneration(call.Cid);
            _unwatchedCallCids.Add(call.Cid);
        }

        // Leaving the call will be triggered by the received `call.ended` event
        async Task IInternalStreamVideoClient.EndCallAsync(IStreamCall call)
        {
            await InternalLowLevelClient.InternalVideoClientApi.EndCallAsync(call.Type, call.Id);
            if (IsCurrentSessionCall(call))
            {
                UntrackWatchedCall(call.Cid);
                if (!string.IsNullOrEmpty(call.Cid))
                {
                    _connectionWatchedCallCids.Remove(call.Cid);
                }
                BumpStopWatchingGeneration(call.Cid);
            }
        }

        Task IInternalStreamVideoClient.StartHLSAsync(IStreamCall call)
            => InternalLowLevelClient.InternalVideoClientApi.StartBroadcastingAsync(call.Type, call.Id);

        Task IInternalStreamVideoClient.StopHLSAsync(IStreamCall call)
            => InternalLowLevelClient.InternalVideoClientApi.StopBroadcastingAsync(call.Type, call.Id);

        async Task IInternalStreamVideoClient.GoLiveAsync(IStreamCall call, GoLiveOptions options)
        {
            var request = ToGoLiveRequest(options);
            var response = await InternalLowLevelClient.InternalVideoClientApi.GoLiveAsync(call.Type, call.Id, request);
            var updated = ApplyCallResponse(response?.Call);
            if (updated == null)
            {
                return;
            }

            updated.NotifyUpdated();
            if (!updated.Backstage)
            {
                updated.NotifyLiveStarted();
            }
        }

        async Task IInternalStreamVideoClient.StopLiveAsync(IStreamCall call, StopLiveOptions options)
        {
            var request = ToStopLiveRequest(options);
            var response = await InternalLowLevelClient.InternalVideoClientApi.StopLiveAsync(call.Type, call.Id, request);
            var updated = ApplyCallResponse(response?.Call);
            updated?.NotifyUpdated();
            TryLeaveIfBackstageWithoutPermission(updated);
        }

        Task IInternalStreamVideoClient.StartRecordingAsync(IStreamCall call)
            => InternalLowLevelClient.InternalVideoClientApi.StartRecordingAsync(call.Type, call.Id);

        Task IInternalStreamVideoClient.StopRecordingAsync(IStreamCall call)
            => InternalLowLevelClient.InternalVideoClientApi.StopRecordingAsync(call.Type, call.Id);

        Task IInternalStreamVideoClient.MuteAllUsersAsync(IStreamCall call, MuteOptions options)
        {
            if (options == null)
            {
                throw new ArgumentNullException(nameof(options));
            }

            var body = new MuteUsersRequestInternalDTO
            {
                Audio = options.Audio,
                MuteAllUsers = true,
                Screenshare = options.ScreenShare,
                ScreenshareAudio = options.ScreenShareAudio,
                Video = options.Video
            };
            return InternalLowLevelClient.InternalVideoClientApi.MuteUsersAsync(call.Type, call.Id, body);
        }

        Task IInternalStreamVideoClient.BlockUserAsync(IStreamCall call, string userId)
            => InternalLowLevelClient.InternalVideoClientApi.BlockUserAsync(call.Type, call.Id,
                new BlockUserRequestInternalDTO
                {
                    UserId = userId
                });

        Task IInternalStreamVideoClient.UnblockUserAsync(IStreamCall call, string userId)
            => InternalLowLevelClient.InternalVideoClientApi.UnblockUserAsync(call.Type, call.Id,
                new UnblockUserRequestInternalDTO
                {
                    UserId = userId
                });

        Task IInternalStreamVideoClient.RequestPermissionAsync(IStreamCall call, List<string> capabilities)
            => InternalLowLevelClient.InternalVideoClientApi.RequestPermissionAsync(call.Type, call.Id,
                new RequestPermissionRequestInternalDTO
                {
                    Permissions = capabilities
                });

        Task IInternalStreamVideoClient.UpdateUserPermissions(IStreamCall call, string userId,
            List<string> grantPermissions,
            List<string> revokePermissions)
            => InternalLowLevelClient.InternalVideoClientApi.UpdateUserPermissionsAsync(call.Type, call.Id,
                new UpdateUserPermissionsRequestInternalDTO
                {
                    GrantPermissions = grantPermissions,
                    RevokePermissions = revokePermissions,
                    UserId = userId
                });

        Task IInternalStreamVideoClient.RemoveMembersAsync(IStreamCall call, List<string> removeUsers)
            => InternalLowLevelClient.InternalVideoClientApi.UpdateCallMembersAsync(call.Type, call.Id,
                new UpdateCallMembersRequestInternalDTO
                {
                    RemoveMembers = removeUsers,
                });

#if STREAM_DEBUG_ENABLED
        internal Task SendDebugLogs(string callId, string participantId)
            => _feedbackReporter?.SendCallReport(callId, participantId) ?? Task.CompletedTask;
#endif

        private StreamVideoLowLevelClient InternalLowLevelClient { get; }

        private readonly StreamVideoDeviceManager _videoDeviceManager;
        private readonly StreamAudioDeviceManager _audioDeviceManager;
        private readonly CallBackgroundAudioSession _backgroundAudio;
        private ulong? _iosFramesAtPause;
        private float? _audioDeviceCheckDueAt;
        private ulong? _audioDeviceCheckBaseline;
        private ulong? _audioDeviceCheckCaptureBaseline;
        private int _audioDeviceRestartAttempts;
        private ulong _lastNativeRecoveryGeneration;
        private ulong _lastNativeRecoverySequence;
        private ulong _managedFallbackArmedGeneration;
        private ulong _managedFallbackArmedSequence;
        private bool _runMobilePauseForTests;
        private readonly StreamClientConfig _config;
        private MonoBehaviour _captureCoroutineRunner;

        private const int DestroyDisconnectTimeoutMs = 1000;

        private const float AudioDeviceCheckSettleSeconds = 1f;
        private const float AudioDeviceCheckSampleSeconds = 0.5f;
        private const int MaxAudioDeviceRestartAttempts = 5;

        // Final stats are sent before the leave request, so they must leave room for the leave flush inside the Destroy budget.
        private const int DestroyFinalStatsTimeoutMs = 400;

        private event Action Destroyed;

        private int _destroyStarted;
        private int _disposed;

        private readonly ILogs _logs;
        private readonly ICache _cache;
        private readonly Dictionary<string, int> _watchedCalls = new Dictionary<string, int>();
        private readonly HashSet<string> _connectionWatchedCallCids = new HashSet<string>();
        private readonly HashSet<string> _unwatchedCallCids = new HashSet<string>();
        private readonly Dictionary<string, int> _stopWatchingGenerationByCid = new Dictionary<string, int>();
        private readonly Dictionary<string, int> _inFlightWatchRequestsByCid = new Dictionary<string, int>();
        private int _inFlightWatchRequestCount;
        private int _watchCallGenerationSequence;
        private int _stopWatchingGenerationSequence;
        private readonly object _sessionCancellationLock = new object();
        private CancellationTokenSource _sessionCts = new CancellationTokenSource();
        private int _watchSessionGeneration;
        private int _handleSessionGeneration;
        private int _disconnectResetTokenSequence;
        private int _pendingDisconnectResetToken;
        private IStreamCall _callInCallLeftCallback;
        private IStreamCall _leaveWatchInvalidatedCall;
        private int _leaveWatchInvalidationSequence;
        private int _leaveWatchInvalidatedToken;
        private int _watchConnectionGeneration;
        private string _lastConnectedConnectionId;

#if STREAM_DEBUG_ENABLED
        private readonly StreamVideo.Core.IssueReporters.ILogsCollector _logsCollector;
        private readonly StreamVideo.Core.IssueReporters.IFeedbackReporter _feedbackReporter;
#endif

        private void ReleaseAllParticipantMediaBindings(bool excludeActiveCallParticipants = false)
        {
            var participants = _cache?.CallParticipants?.AllItems;
            if (participants == null || participants.Count == 0)
            {
                return;
            }

            HashSet<StreamVideoCallParticipant> activeCallParticipants = null;
            if (excludeActiveCallParticipants && ActiveCall?.Participants != null && ActiveCall.Participants.Count > 0)
            {
                activeCallParticipants = new HashSet<StreamVideoCallParticipant>();
                foreach (var participant in ActiveCall.Participants)
                {
                    if (participant is StreamVideoCallParticipant streamParticipant)
                    {
                        activeCallParticipants.Add(streamParticipant);
                    }
                }
            }

            // Snapshot in case disposal mutates the repository.
            var snapshot = new StreamVideoCallParticipant[participants.Count];
            for (var i = 0; i < participants.Count; i++)
            {
                snapshot[i] = participants[i];
            }

            for (var i = 0; i < snapshot.Length; i++)
            {
                var participant = snapshot[i];
                if (participant == null ||
                    (activeCallParticipants != null && activeCallParticipants.Contains(participant)))
                {
                    continue;
                }

                participant.ReleaseMediaBindings();
            }
        }

        private string CurrentOrJoiningCallCid
        {
            get
            {
                if (ActiveCall != null)
                {
                    return ActiveCall.Cid;
                }

                var rtcSession = InternalLowLevelClient.RtcSession;
                if ((rtcSession.CallState == CallingState.Joining || rtcSession.IsJoinInProgress) &&
                    !string.IsNullOrEmpty(rtcSession.CurrentJoinCallData.Id))
                {
                    return NormalizeWatchCidKey(
                        $"{rtcSession.CurrentJoinCallData.Type}:{rtcSession.CurrentJoinCallData.Id}");
                }

                return null;
            }
        }

        private async Task LeaveCallAsync(IStreamCall call, CallLeaveReason leaveReason)
        {
            try
            {
                var activeCall = ActiveCall;
                if (call == null
                    || (activeCall != null && !ReferenceEquals(activeCall, call))
                    || (ReferenceEquals(call, _callInCallLeftCallback) && !ReferenceEquals(activeCall, call)))
                {
                    _logs.Warning(
                        $"{nameof(LeaveCallAsync)}: Ignoring leave request for call `{call?.Cid}` because active call is `{activeCall?.Cid}`.");
                    return;
                }

                var activeOrJoiningCid = CurrentOrJoiningCallCid;
                if (activeOrJoiningCid == null || !AreWatchCidsEqual(call.Cid, activeOrJoiningCid))
                {
                    _logs.Warning(
                        $"{nameof(LeaveCallAsync)}: Ignoring leave request for call `{call?.Cid}` because active call is `{activeOrJoiningCid}`.");
                    return;
                }

                var callState = InternalLowLevelClient.RtcSession.CallState;
                if (callState == CallingState.Leaving || callState == CallingState.Left)
                {
                    _logs.Warning(
                        $"{nameof(LeaveCallAsync)}: Call is already leaving or left, awaiting completion.");
                    await InternalLowLevelClient.RtcSession.StopAsync();
                    return;
                }

                var leaveInvalidationToken = InvalidateWatchOnLeave(call);

                var stopReason = leaveReason == CallLeaveReason.CallEndedByServer
                    ? "Call ended by server"
                    : "User is leaving the call";
                try
                {
                    await InternalLowLevelClient.RtcSession.StopAsync(stopReason, leaveReason);
                }
                finally
                {
                    if (leaveInvalidationToken != 0 && _leaveWatchInvalidatedToken == leaveInvalidationToken)
                    {
                        _leaveWatchInvalidatedCall = null;
                        _leaveWatchInvalidatedToken = 0;
                    }
                }
            }
            catch (Exception e)
            {
                _logs.Exception(e);
            }
        }

        internal StreamVideoClient(IWebsocketClient coordinatorWebSocket, Func<IWebsocketClient> webSocketFactory,
            IHttpClient httpClient, ISerializer serializer, ITimeService timeService, INetworkMonitor networkMonitor,
            IApplicationInfo applicationInfo, ILogs logs, StreamClientConfig config,
            Func<StreamVideoLowLevelClient, RtcSession> rtcSessionFactory = null)
        {
            _logs = logs ?? throw new ArgumentNullException(nameof(logs));
            _config = (config ?? throw new ArgumentNullException(nameof(config))).Clone();

            InternalLowLevelClient = new StreamVideoLowLevelClient(coordinatorWebSocket, webSocketFactory, httpClient,
                serializer, timeService, networkMonitor, applicationInfo, logs, _config, rtcSessionFactory);

            _cache = new Cache(this, serializer, _logs);
            InternalLowLevelClient.RtcSession.SetCache(_cache);

            _videoDeviceManager = new StreamVideoDeviceManager(InternalLowLevelClient.RtcSession, this, _logs);
            _audioDeviceManager = new StreamAudioDeviceManager(InternalLowLevelClient.RtcSession, this, _logs);
            var healthTimer = MobileBackgroundAudio.IsCompiledIn
                ? new CallBackgroundHealthTimer(new LowLevelBackgroundHealthChecks(InternalLowLevelClient))
                : null;
            _backgroundAudio = new CallBackgroundAudioSession(
                MobileBackgroundAudio.IsCompiledIn,
                CallMicrophoneBackgroundKeeper.Create(_logs),
                healthTimer);

            SubscribeTo(InternalLowLevelClient);

            // StreamTODO: Change condition
#if STREAM_DEBUG_ENABLED
            _logsCollector = new StreamVideo.Core.IssueReporters.LogsCollector();

#if UNITY_IOS || UNITY_ANDROID
            _logsCollector.Enable();
#endif
            _feedbackReporter = new StreamVideo.Core.IssueReporters.FeedbackReporterFactory(_logsCollector, serializer, _logs)
                .CreateTrelloReporter();
#endif
        }

        private void SubscribeTo(StreamVideoLowLevelClient lowLevelClient)
        {
            lowLevelClient.InternalCallCreatedEvent += OnInternalCallCreatedEvent;
            lowLevelClient.InternalCallUpdatedEvent += OnInternalCallUpdatedEvent;
            lowLevelClient.InternalCallEndedEvent += OnInternalCallEndedEvent;
            lowLevelClient.InternalCallAcceptedEvent += OnInternalCallAcceptedEvent;
            lowLevelClient.InternalCallRejectedEvent += OnInternalCallRejectedEvent;
            lowLevelClient.InternalCallLiveStartedEvent += OnInternalCallLiveStartedEvent;
            lowLevelClient.InternalCallMemberAddedEvent += OnInternalCallMemberAddedEvent;
            lowLevelClient.InternalCallMemberRemovedEvent += OnInternalCallMemberRemovedEvent;
            lowLevelClient.InternalCallMemberUpdatedEvent += OnInternalCallMemberUpdatedEvent;
            lowLevelClient.InternalCallMemberUpdatedPermissionEvent += OnInternalCallMemberUpdatedPermissionEvent;
            lowLevelClient.InternalCallNotificationEvent += OnInternalCallNotificationEvent;
            lowLevelClient.InternalPermissionRequestEvent += OnInternalPermissionRequestEvent;
            lowLevelClient.InternalUpdatedCallPermissionsEvent += OnInternalUpdatedCallPermissionsEvent;
            lowLevelClient.InternalCallReactionEvent += OnInternalCallReactionEvent;
            lowLevelClient.InternalCallRecordingStartedEvent += OnInternalCallRecordingStartedEvent;
            lowLevelClient.InternalCallRecordingStoppedEvent += OnInternalCallRecordingStoppedEvent;
            lowLevelClient.InternalCallRecordingReadyEvent += OnInternalCallRecordingReadyEvent;
            lowLevelClient.InternalCallRecordingFailedEvent += OnInternalCallRecordingFailedEvent;
            lowLevelClient.InternalBlockedUserEvent += OnInternalBlockedUserEvent;
            lowLevelClient.InternalCallUnblockedUserEvent += OnInternalCallUnblockedUserEvent;
            lowLevelClient.InternalCallBroadcastingStartedEvent += OnInternalCallBroadcastingStartedEvent;
            lowLevelClient.InternalCallBroadcastingStoppedEvent += OnInternalCallBroadcastingStoppedEvent;
            lowLevelClient.InternalCallBroadcastingFailedEvent += OnInternalCallBroadcastingFailedEvent;
            lowLevelClient.InternalCallRingEvent += OnInternalCallRingEvent;
            lowLevelClient.InternalCallSessionEndedEvent += OnInternalCallSessionEndedEvent;
            lowLevelClient.InternalCallSessionStartedEvent += OnInternalCallSessionStartedEvent;
            lowLevelClient.InternalCallSessionParticipantJoinedEvent += OnInternalCallSessionParticipantJoinedEvent;
            lowLevelClient.InternalCallSessionParticipantLeftEvent += OnInternalCallSessionParticipantLeftEvent;
            lowLevelClient.InternalCallSessionParticipantCountsUpdatedEvent
                += OnInternalCallSessionParticipantCountsUpdatedEvent;
            lowLevelClient.InternalConnectionErrorEvent += OnInternalConnectionErrorEvent;
            lowLevelClient.InternalCustomVideoEvent += OnInternalCustomVideoEvent;

            lowLevelClient.Connected += InternalLowLevelClientOnConnected;

            lowLevelClient.Disconnected += OnLowLevelClientDisconnected;
            lowLevelClient.RtcSession.CallStateChanged += OnRtcCallStateChanged;
            lowLevelClient.RtcSession.CallLeft += OnRtcCallLeft;
        }

        private void UnsubscribeFrom(StreamVideoLowLevelClient lowLevelClient)
        {
            lowLevelClient.InternalCallCreatedEvent -= OnInternalCallCreatedEvent;
            lowLevelClient.InternalCallUpdatedEvent -= OnInternalCallUpdatedEvent;
            lowLevelClient.InternalCallEndedEvent -= OnInternalCallEndedEvent;
            lowLevelClient.InternalCallAcceptedEvent -= OnInternalCallAcceptedEvent;
            lowLevelClient.InternalCallRejectedEvent -= OnInternalCallRejectedEvent;
            lowLevelClient.InternalCallLiveStartedEvent -= OnInternalCallLiveStartedEvent;
            lowLevelClient.InternalCallMemberAddedEvent -= OnInternalCallMemberAddedEvent;
            lowLevelClient.InternalCallMemberRemovedEvent -= OnInternalCallMemberRemovedEvent;
            lowLevelClient.InternalCallMemberUpdatedEvent -= OnInternalCallMemberUpdatedEvent;
            lowLevelClient.InternalCallMemberUpdatedPermissionEvent -= OnInternalCallMemberUpdatedPermissionEvent;
            lowLevelClient.InternalCallNotificationEvent -= OnInternalCallNotificationEvent;
            lowLevelClient.InternalPermissionRequestEvent -= OnInternalPermissionRequestEvent;
            lowLevelClient.InternalUpdatedCallPermissionsEvent -= OnInternalUpdatedCallPermissionsEvent;
            lowLevelClient.InternalCallReactionEvent -= OnInternalCallReactionEvent;
            lowLevelClient.InternalCallRecordingStartedEvent -= OnInternalCallRecordingStartedEvent;
            lowLevelClient.InternalCallRecordingStoppedEvent -= OnInternalCallRecordingStoppedEvent;
            lowLevelClient.InternalCallRecordingReadyEvent -= OnInternalCallRecordingReadyEvent;
            lowLevelClient.InternalCallRecordingFailedEvent -= OnInternalCallRecordingFailedEvent;
            lowLevelClient.InternalBlockedUserEvent -= OnInternalBlockedUserEvent;
            lowLevelClient.InternalCallUnblockedUserEvent -= OnInternalCallUnblockedUserEvent;
            lowLevelClient.InternalCallBroadcastingStartedEvent -= OnInternalCallBroadcastingStartedEvent;
            lowLevelClient.InternalCallBroadcastingStoppedEvent -= OnInternalCallBroadcastingStoppedEvent;
            lowLevelClient.InternalCallBroadcastingFailedEvent -= OnInternalCallBroadcastingFailedEvent;
            lowLevelClient.InternalCallRingEvent -= OnInternalCallRingEvent;
            lowLevelClient.InternalCallSessionEndedEvent -= OnInternalCallSessionEndedEvent;
            lowLevelClient.InternalCallSessionStartedEvent -= OnInternalCallSessionStartedEvent;
            lowLevelClient.InternalCallSessionParticipantJoinedEvent -= OnInternalCallSessionParticipantJoinedEvent;
            lowLevelClient.InternalCallSessionParticipantLeftEvent -= OnInternalCallSessionParticipantLeftEvent;
            lowLevelClient.InternalCallSessionParticipantCountsUpdatedEvent
                -= OnInternalCallSessionParticipantCountsUpdatedEvent;
            lowLevelClient.InternalConnectionErrorEvent -= OnInternalConnectionErrorEvent;
            lowLevelClient.InternalCustomVideoEvent -= OnInternalCustomVideoEvent;

            lowLevelClient.Connected -= InternalLowLevelClientOnConnected;

            lowLevelClient.Disconnected -= OnLowLevelClientDisconnected;
            lowLevelClient.RtcSession.CallStateChanged -= OnRtcCallStateChanged;
            lowLevelClient.RtcSession.CallLeft -= OnRtcCallLeft;
        }

        private void InternalLowLevelClientOnConnected()
        {
            LocalUser = _cache.TryCreateOrUpdate(InternalLowLevelClient.LocalUserDto);

            var connectionId = ((IConnectionProvider)InternalLowLevelClient).ConnectionId;
            if (!string.IsNullOrEmpty(connectionId) && connectionId == _lastConnectedConnectionId)
            {
                return;
            }

            _lastConnectedConnectionId = connectionId;
            _unwatchedCallCids.Clear();
            _connectionWatchedCallCids.Clear();
            var activeOrJoiningCid = CurrentOrJoiningCallCid;
            if (!string.IsNullOrEmpty(activeOrJoiningCid) &&
                (ActiveCall == null || (IsCurrentSessionCall(ActiveCall) && !ActiveCall.EndedAt.HasValue)))
            {
                _connectionWatchedCallCids.Add(activeOrJoiningCid);
            }

            var connectionGeneration = Interlocked.Increment(ref _watchConnectionGeneration);
            RestoreWatchedCalls(connectionGeneration);
        }

        private void OnInternalCallCreatedEvent(CallCreatedEventInternalDTO eventData)
        {
            if (IsCallEventSuppressed(eventData?.Call?.Cid))
            {
                return;
            }

            // CallCreatedEventInternalDTO desc says we should check the ringing state but this seems obsolete - there's no such property. Also, there is a CallRingEventInternalDTO
            var call = ApplyCallResponse(eventData.Call);
            call.UpdateMembersFromDto(eventData);
        }

        private void OnInternalCallUpdatedEvent(CallUpdatedEventInternalDTO eventData)
        {
            if (IsCallEventSuppressed(eventData?.Call?.Cid))
            {
                return;
            }

            var previousCall = TryGetCallForSessionUpdate(eventData?.Call?.Cid);
            var wasBackstage = previousCall != null && previousCall.Backstage;
            var call = ApplyCallResponse(eventData?.Call);
            if (call == null)
            {
                return;
            }

            call.UpdateCallFromDto(eventData);
            if (!wasBackstage && call.Backstage)
            {
                TryLeaveIfBackstageWithoutPermission(call);
            }
        }

        private void OnInternalCallEndedEvent(CallEndedEventInternalDTO eventData)
        {
            var cid = eventData?.Call?.Cid;
            if (IsCallEventSuppressed(cid))
            {
                return;
            }

            UntrackWatchedCall(cid);
            if (!string.IsNullOrEmpty(cid))
            {
                _connectionWatchedCallCids.Remove(cid);
                _unwatchedCallCids.Remove(cid);
            }
            BumpStopWatchingGeneration(cid);

            var call = _cache.TryCreateOrUpdate(eventData?.Call);
            if (call == null)
            {
                _logs.Error($"Received call ended event for a call that doesn't exist. {nameof(eventData.Call.Cid)}:" +
                            eventData?.Call?.Cid);
                return;
            }

            var activeOrJoiningCid = CurrentOrJoiningCallCid;
            if (activeOrJoiningCid == null || !AreWatchCidsEqual(call.Cid, activeOrJoiningCid))
            {
                _logs.Warning(
                    $"Ignoring call.ended event for `{call.Cid}` because active call is `{activeOrJoiningCid}`.");
                call.NotifyEnded();
                return;
            }

            LeaveAndNotifyEndedAsync(call).LogIfFailed();
        }

        private async Task LeaveAndNotifyEndedAsync(StreamCall call)
        {
            try
            {
                await LeaveCallAsync(call, CallLeaveReason.CallEndedByServer);
            }
            finally
            {
                call.NotifyEnded();
            }
        }

        private void OnInternalCallAcceptedEvent(CallAcceptedEventInternalDTO eventData)
        {
            if (IsCallEventSuppressed(eventData?.Call?.Cid))
            {
                return;
            }

            var call = ApplyCallResponse(eventData.Call);
            //StreamTodo: handle eventData.User - The user who accepted the call

            //StreamTodo: handle call accepted - check Android -> it does auto-join + updates ringing state + keeps accepted in state. We also might want to expose an event
        }

        private void OnInternalCallRejectedEvent(CallRejectedEventInternalDTO eventData)
        {
            if (IsCallEventSuppressed(eventData?.Call?.Cid))
            {
                return;
            }

            var call = ApplyCallResponse(eventData.Call);
            //StreamTodo: handle eventData.User - The user who rejected the call

            //StreamTodo: handle call rejected - check Android -> it updates ringing state + keeps rejectedBy in state. We also might want to expose an event
        }

        private void OnInternalCallLiveStartedEvent(CallLiveStartedEventInternalDTO eventData)
        {
            if (IsCallEventSuppressed(eventData?.Call?.Cid))
            {
                return;
            }

            var call = ApplyCallResponse(eventData.Call);
            call?.NotifyUpdated();
            call?.NotifyLiveStarted();
        }

        private void OnInternalCallMemberAddedEvent(CallMemberAddedEventInternalDTO eventData)
        {
            if (IsCallEventSuppressed(eventData?.Call?.Cid))
            {
                return;
            }

            var call = ApplyCallResponse(eventData.Call);
            call.UpdateMembersFromDto(eventData);
        }

        private void OnInternalCallMemberRemovedEvent(CallMemberRemovedEventInternalDTO eventData)
        {
            if (IsCallEventSuppressed(eventData?.Call?.Cid))
            {
                return;
            }

            var call = ApplyCallResponse(eventData.Call);
            call.UpdateMembersFromDto(eventData);
        }

        private void OnInternalCallMemberUpdatedEvent(CallMemberUpdatedEventInternalDTO eventData)
        {
            if (IsCallEventSuppressed(eventData?.Call?.Cid))
            {
                return;
            }

            var call = ApplyCallResponse(eventData.Call);
            call.UpdateMembersFromDto(eventData);
        }

        private void OnInternalCallMemberUpdatedPermissionEvent(CallMemberUpdatedPermissionEventInternalDTO eventData)
        {
            if (IsCallEventSuppressed(eventData?.Call?.Cid))
            {
                return;
            }

            var call = ApplyCallResponse(eventData.Call);
            call.UpdateMembersFromDto(eventData);
            call.UpdateCapabilitiesByRoleFromDto(eventData);
        }

        private void OnInternalCallNotificationEvent(CallNotificationEventInternalDTO eventData)
        {
            if (IsCallEventSuppressed(eventData?.Call?.Cid))
            {
                return;
            }

            var call = ApplyCallResponse(eventData.Call);
            call.UpdateMembersFromDto(eventData);

            //StreamTodo: handle eventData.User
        }

        private void OnInternalPermissionRequestEvent(PermissionRequestEventInternalDTO eventData)
        {
            var requestingUser = _cache.TryCreateOrUpdate(eventData.User);

            //StreamTodo: implement event PermissionsRequested + should we cast string to some enum?

            /* Android keeps permission requests in this format
             * data class PermissionRequest(
    val call: Call,
    val user: User,
    val createdAt: OffsetDateTime,
    val permissions: List<String>,
    var grantedAt: OffsetDateTime? = null,
    var rejectedAt: OffsetDateTime? = null,
)
             */
        }

        private void OnInternalUpdatedCallPermissionsEvent(UpdatedCallPermissionsEventInternalDTO eventData)
        {
            if (IsCallEventSuppressed(eventData?.CallCid))
            {
                return;
            }

            TryGetCallForSessionUpdate(eventData?.CallCid)?.UpdateOwnCapabilitiesFrom(eventData);
        }

        private void OnInternalCallReactionEvent(CallReactionEventInternalDTO eventData)
        {
            if (IsCallEventSuppressed(eventData?.CallCid))
            {
                return;
            }

            TryGetCallForSessionUpdate(eventData?.CallCid)?.InternalHandleCallReactionEvent(eventData);
        }

        private void OnInternalCallRecordingStartedEvent(CallRecordingStartedEventInternalDTO eventData)
        {
            if (IsCallEventSuppressed(eventData?.CallCid))
            {
                return;
            }

            TryGetCallForSessionUpdate(eventData?.CallCid)?.InternalHandleCallRecordingStartedEvent(eventData);
        }

        private void OnInternalCallRecordingStoppedEvent(CallRecordingStoppedEventInternalDTO eventData)
        {
            if (IsCallEventSuppressed(eventData?.CallCid))
            {
                return;
            }

            TryGetCallForSessionUpdate(eventData?.CallCid)?.InternalHandleCallRecordingStoppedEvent(eventData);
        }

        private void OnInternalCallRecordingReadyEvent(CallRecordingReadyEventInternalDTO eventData)
        {
            if (IsCallEventSuppressed(eventData?.CallCid))
            {
                return;
            }

            var call = TryGetCallForSessionUpdate(eventData?.CallCid);
            if (call == null || eventData?.CallRecording == null)
            {
                return;
            }

            call.NotifyRecordingReady(CallRecording.FromDto(eventData.CallRecording, eventData.RecordingType));
        }

        private void OnInternalCallRecordingFailedEvent(CallRecordingFailedEventInternalDTO eventData)
        {
            if (IsCallEventSuppressed(eventData?.CallCid))
            {
                return;
            }

            TryGetCallForSessionUpdate(eventData?.CallCid)?.InternalHandleCallRecordingFailedEvent(eventData);
        }

        private void OnInternalBlockedUserEvent(BlockedUserEventInternalDTO eventData)
        {
            if (eventData == null || IsCallEventSuppressed(eventData.CallCid))
            {
                return;
            }

            if (eventData.User != null && !string.IsNullOrEmpty(eventData.User.Id))
            {
                _cache.TryCreateOrUpdate(eventData.User);
            }

            if (eventData.BlockedByUser != null && !string.IsNullOrEmpty(eventData.BlockedByUser.Id))
            {
                _cache.TryCreateOrUpdate(eventData.BlockedByUser);
            }

            var call = TryGetCallForSessionUpdate(eventData.CallCid);
            call?.ApplyBlockedUser(eventData.User?.Id);
        }

        private void OnInternalCallUnblockedUserEvent(UnblockedUserEventInternalDTO eventData)
        {
            if (eventData == null || IsCallEventSuppressed(eventData.CallCid))
            {
                return;
            }

            if (eventData.User != null && !string.IsNullOrEmpty(eventData.User.Id))
            {
                _cache.TryCreateOrUpdate(eventData.User);
            }

            var call = TryGetCallForSessionUpdate(eventData.CallCid);
            call?.ApplyUnblockedUser(eventData.User?.Id);
        }

        private void OnInternalCallBroadcastingStartedEvent(CallHLSBroadcastingStartedEventInternalDTO eventData)
        {
            if (IsCallEventSuppressed(eventData?.CallCid ?? eventData?.Call?.Cid))
            {
                return;
            }

            var call = TryGetCachedCall(eventData?.CallCid) ?? ApplyCallResponse(eventData?.Call);
            if (call == null)
            {
                return;
            }

            var wasEnded = call.EndedAt.HasValue;
            call.ApplyHlsBroadcastingStarted(eventData);
            UntrackEndedCallIfNeeded(call, newlyEnded: !wasEnded);
        }

        private void OnInternalCallBroadcastingStoppedEvent(CallHLSBroadcastingStoppedEventInternalDTO eventData)
        {
            if (IsCallEventSuppressed(eventData?.CallCid))
            {
                return;
            }

            TryGetCachedCall(eventData?.CallCid)?.ApplyHlsBroadcastingStopped();
        }

        private void OnInternalCallBroadcastingFailedEvent(CallHLSBroadcastingFailedEventInternalDTO eventData)
        {
            if (IsCallEventSuppressed(eventData?.CallCid))
            {
                return;
            }

            TryGetCachedCall(eventData?.CallCid)?.ApplyHlsBroadcastingFailed();
        }

        private void OnInternalCallRingEvent(CallRingEventInternalDTO eventData)
        {
            if (IsCallEventSuppressed(eventData?.Call?.Cid))
            {
                return;
            }

            var call = ApplyCallResponse(eventData.Call);
            var caller = _cache.TryCreateOrUpdate(eventData.User);

            call.UpdateMembersFromDto(eventData);

            //StreamTodo: expose CallRinging event?
        }

        private void OnInternalCallSessionEndedEvent(CallSessionEndedEventInternalDTO eventData)
        {
            if (IsCallEventSuppressed(eventData?.Call?.Cid))
            {
                return;
            }

            var call = ApplyCallResponse(eventData.Call);
            TryLeaveIfBackstageWithoutPermission(call);
        }

        private void OnInternalCallSessionStartedEvent(CallSessionStartedEventInternalDTO eventData)
        {
            if (IsCallEventSuppressed(eventData?.Call?.Cid))
            {
                return;
            }

            var call = ApplyCallResponse(eventData.Call);
        }

        private void OnInternalCallSessionParticipantJoinedEvent(CallSessionParticipantJoinedEventInternalDTO eventData)
        {
            if (IsCallEventSuppressed(eventData?.CallCid))
            {
                return;
            }

            TryGetCallForSessionUpdate(eventData?.CallCid)?.UpdateFromCoordinator(eventData, _cache);
        }

        private void OnInternalCallSessionParticipantLeftEvent(CallSessionParticipantLeftEventInternalDTO eventData)
        {
            if (IsCallEventSuppressed(eventData?.CallCid))
            {
                return;
            }

            TryGetCallForSessionUpdate(eventData?.CallCid)?.UpdateFromCoordinator(eventData, _cache);
        }

        private void OnInternalCallSessionParticipantCountsUpdatedEvent(
            CallSessionParticipantCountsUpdatedEventInternalDTO eventData)
        {
            if (IsCallEventSuppressed(eventData?.CallCid))
            {
                return;
            }

            TryGetCallForSessionUpdate(eventData?.CallCid)?.UpdateFromCoordinator(eventData);
        }

        private void OnInternalConnectionErrorEvent(ConnectionErrorEventInternalDTO eventData)
        {
            // Implement handling logic for ConnectionErrorEventInternalDTO here
#if STREAM_DEBUG_ENABLED
            _logs.Error("Connection error received: " + eventData.Error.Message);
#endif
        }

        private void OnInternalCustomVideoEvent(CustomVideoEventInternalDTO eventData)
        {
            if (IsCallEventSuppressed(eventData?.CallCid))
            {
                return;
            }

            var call = TryGetCallForSessionUpdate(eventData?.CallCid);
            if (call == null)
            {
                return;
            }

            var callEvent = new CustomCallEvent();
            var loadable = (IStateLoadableFrom<CustomVideoEventInternalDTO, CustomCallEvent>)callEvent;
            loadable.LoadFromDto(eventData, _cache);

            call.NotifyCallEventReceived(callEvent);
        }

        private void OnRtcCallStateChanged(CallingState previousState, CallingState newState)
        {
            _backgroundAudio.OnCallingStateChanged(newState, Time.unscaledTime);

            if (newState == CallingState.Joining || newState == CallingState.Joined)
            {
                _leaveWatchInvalidatedCall = null;
                _leaveWatchInvalidatedToken = 0;
            }
            else if (newState == CallingState.Leaving)
            {
                var leavingCall = ActiveCall;
                InvalidateWatchOnLeave(leavingCall);

                _iosFramesAtPause = null;
                CancelAudioDeviceCheck();
                if (leavingCall != null)
                {
                    CallLeaving.SafeInvoke(leavingCall, _logs);
                }
            }
        }

        private void OnRtcCallLeft(IStreamCall call, CallLeaveReason reason)
        {
            // Fallback for DisconnectAsync when the coordinator WebSocket was already disconnected
            // (so OnLowLevelClientDisconnected did not run): reset before CallLeft handlers run so
            // re-entrant JoinCallAsync/ConnectUserAsync work started in CallLeft is preserved.
            TryConsumePendingDisconnectReset();
            if (call != null)
            {
                var alreadyInvalidatedOnLeave = ReferenceEquals(_leaveWatchInvalidatedCall, call);
                if (alreadyInvalidatedOnLeave)
                {
                    _leaveWatchInvalidatedCall = null;
                    _leaveWatchInvalidatedToken = 0;
                }

                if (!string.IsNullOrEmpty(call.Cid) && IsCurrentSessionCall(call))
                {
                    if (!alreadyInvalidatedOnLeave)
                    {
                        UntrackWatchedCall(call.Cid);
                        BumpStopWatchingGeneration(call.Cid);
                    }

                    if (call.EndedAt.HasValue)
                    {
                        _connectionWatchedCallCids.Remove(call.Cid);
                    }
                    else if (IsWatchSessionActive())
                    {
                        _connectionWatchedCallCids.Add(call.Cid);
                    }
                }

                var previousCallInCallLeft = _callInCallLeftCallback;
                _callInCallLeftCallback = call;
                try
                {
                    CallLeft.SafeInvoke(call, reason, _logs);
                }
                finally
                {
                    _callInCallLeftCallback = previousCallInCallLeft;
                }
            }
        }

        private void OnLowLevelClientDisconnected()
        {
            _lastConnectedConnectionId = null;
            Interlocked.Increment(ref _watchConnectionGeneration);
            // Consume any pending DisconnectAsync reset before Disconnected handlers run so
            // re-entrant ConnectUserAsync work started in Disconnected is not wiped later by
            // OnRtcCallLeft or DisconnectAsync's finally, even when an active call is still stopping.
            TryConsumePendingDisconnectReset();
            Disconnected.SafeInvoke(DisconnectReason.CoordinatorWsDisconnected, _logs);
        }

        private void ThrowIfDisposed()
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                throw new ObjectDisposedException(nameof(StreamVideoClient));
            }
        }

        private bool IsWatchSessionActive()
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return false;
            }

            var state = InternalLowLevelClient.ConnectionState;
            return state != ConnectionState.Disconnected
                   && state != ConnectionState.Disconnecting
                   && state != ConnectionState.Closing;
        }

        private void TrackWatchedCall(StreamCall call)
        {
            if (call == null || string.IsNullOrEmpty(call.Cid))
            {
                return;
            }

            if (call.EndedAt.HasValue)
            {
                _unwatchedCallCids.Remove(call.Cid);
                _watchedCalls.Remove(call.Cid);
                _connectionWatchedCallCids.Remove(call.Cid);
                BumpStopWatchingGeneration(call.Cid);
                return;
            }

            _unwatchedCallCids.Remove(call.Cid);
            _connectionWatchedCallCids.Add(call.Cid);
            _watchedCalls[call.Cid] = ++_watchCallGenerationSequence;
        }

        private void UntrackEndedCallIfNeeded(StreamCall call, bool newlyEnded)
        {
            if (call == null || string.IsNullOrEmpty(call.Cid) || !call.EndedAt.HasValue)
            {
                return;
            }

            var wasWatched = _watchedCalls.Remove(call.Cid);
            var wasConnectionWatched = _connectionWatchedCallCids.Remove(call.Cid);
            if ((newlyEnded || wasWatched || wasConnectionWatched) && !IsCallEventSuppressed(call.Cid))
            {
                BumpStopWatchingGeneration(call.Cid);
            }
        }

        private int InvalidateWatchOnLeave(IStreamCall call)
        {
            if (call == null || string.IsNullOrEmpty(call.Cid) || !IsCurrentSessionCall(call))
            {
                return 0;
            }

            if (ReferenceEquals(_leaveWatchInvalidatedCall, call))
            {
                return 0;
            }

            var token = ++_leaveWatchInvalidationSequence;
            _leaveWatchInvalidatedCall = call;
            _leaveWatchInvalidatedToken = token;
            UntrackWatchedCall(call.Cid);
            if (call.EndedAt.HasValue)
            {
                _connectionWatchedCallCids.Remove(call.Cid);
            }
            BumpStopWatchingGeneration(call.Cid);
            return token;
        }

        private bool IsCurrentSessionCall(IStreamCall call)
            => call != null &&
               !(call is StreamCall streamCall &&
                 streamCall.SessionGeneration != Volatile.Read(ref _handleSessionGeneration));

        private void IncrementInFlightWatchRequest(string cid)
        {
            _inFlightWatchRequestCount++;
            var key = NormalizeWatchCidKey(cid);
            if (string.IsNullOrEmpty(key))
            {
                return;
            }

            _inFlightWatchRequestsByCid.TryGetValue(key, out var count);
            _inFlightWatchRequestsByCid[key] = count + 1;
        }

        private void DecrementInFlightWatchRequest(string cid, int sessionGeneration)
        {
            if (sessionGeneration != Volatile.Read(ref _watchSessionGeneration))
            {
                return;
            }

            if (_inFlightWatchRequestCount > 0)
            {
                _inFlightWatchRequestCount--;
                if (_inFlightWatchRequestCount == 0)
                {
                    _stopWatchingGenerationByCid.Clear();
                }
            }

            var key = NormalizeWatchCidKey(cid);
            if (string.IsNullOrEmpty(key) || !_inFlightWatchRequestsByCid.TryGetValue(key, out var count))
            {
                return;
            }

            if (count <= 1)
            {
                _inFlightWatchRequestsByCid.Remove(key);
            }
            else
            {
                _inFlightWatchRequestsByCid[key] = count - 1;
            }
        }

        private bool HasInFlightWatchRequest(string cid)
        {
            var key = NormalizeWatchCidKey(cid);
            return !string.IsNullOrEmpty(key) &&
                   _inFlightWatchRequestsByCid.TryGetValue(key, out var count) &&
                   count > 0;
        }

        private int GetStopWatchingGeneration(string cid)
        {
            var key = NormalizeWatchCidKey(cid);
            return !string.IsNullOrEmpty(key) && _stopWatchingGenerationByCid.TryGetValue(key, out var generation)
                ? generation
                : 0;
        }

        private void BumpStopWatchingGeneration(string cid)
        {
            var key = NormalizeWatchCidKey(cid);
            if (!string.IsNullOrEmpty(key) && _inFlightWatchRequestCount > 0)
            {
                _stopWatchingGenerationByCid[key] = ++_stopWatchingGenerationSequence;
            }
        }

        private static string NormalizeWatchCidKey(string cid)
        {
            if (string.IsNullOrEmpty(cid))
            {
                return cid;
            }

            var separator = cid.IndexOf(':');
            if (separator <= 0)
            {
                return cid;
            }

            var hasUpper = false;
            for (var i = 0; i < separator; i++)
            {
                if (char.IsUpper(cid[i]))
                {
                    hasUpper = true;
                    break;
                }
            }

            if (!hasUpper)
            {
                return cid;
            }

            return cid.Substring(0, separator).ToLowerInvariant() + cid.Substring(separator);
        }

        private bool IsWatchSuperseded(string responseCid, string requestCid, int stopWatchingGenerationBefore)
        {
            var callCid = !string.IsNullOrEmpty(responseCid) ? responseCid : requestCid;
            return GetStopWatchingGeneration(callCid) > stopWatchingGenerationBefore ||
                   (!string.Equals(callCid, requestCid, StringComparison.Ordinal) &&
                    GetStopWatchingGeneration(requestCid) > stopWatchingGenerationBefore);
        }

        private bool TryGetCachedCallForResponse(string responseCid, string requestCid, out StreamCall cachedCall)
        {
            var callCid = !string.IsNullOrEmpty(responseCid) ? responseCid : requestCid;
            cachedCall = TryGetCachedCall(callCid);
            return cachedCall != null;
        }

        private void UntrackWatchedCall(string cid)
        {
            if (!string.IsNullOrEmpty(cid))
            {
                _watchedCalls.Remove(cid);
            }
        }

        private static bool AreWatchCidsEqual(string left, string right)
            => !string.IsNullOrEmpty(left) &&
               !string.IsNullOrEmpty(right) &&
               string.Equals(NormalizeWatchCidKey(left), NormalizeWatchCidKey(right), StringComparison.Ordinal);

        private bool IsCallEventSuppressed(string cid)
        {
            if (string.IsNullOrEmpty(cid) || !_unwatchedCallCids.Contains(cid))
            {
                return false;
            }

            return !AreWatchCidsEqual(CurrentOrJoiningCallCid, cid);
        }

        private void ClearWatchedCallsIfSwitchingUser(string apiKey, string userId)
        {
            if (!InternalLowLevelClient.ConnectionState.IsValidToConnect())
            {
                return;
            }

            var authProvider = (IAuthProvider)InternalLowLevelClient;
            var hasPreviousUser = !string.IsNullOrEmpty(authProvider.UserId) ||
                                  !string.IsNullOrEmpty(authProvider.ApiKey);
            if (hasPreviousUser && (authProvider.UserId != userId || authProvider.ApiKey != apiKey))
            {
                ClearWatchedCalls();
                ResetSessionState();
            }
        }

        private int BeginPendingDisconnectReset()
        {
            var token = Interlocked.Increment(ref _disconnectResetTokenSequence);
            if (token == 0)
            {
                token = Interlocked.Increment(ref _disconnectResetTokenSequence);
            }

            return Interlocked.CompareExchange(ref _pendingDisconnectResetToken, token, 0) == 0 ? token : 0;
        }

        private void TryConsumePendingDisconnectReset()
        {
            if (Interlocked.Exchange(ref _pendingDisconnectResetToken, 0) != 0)
            {
                ResetSessionState(excludeActiveCallParticipants: ActiveCall != null);
            }
        }

        private void TryConsumePendingDisconnectReset(int expectedToken)
        {
            if (expectedToken != 0 &&
                Interlocked.CompareExchange(ref _pendingDisconnectResetToken, 0, expectedToken) == expectedToken)
            {
                ResetSessionState(excludeActiveCallParticipants: ActiveCall != null);
            }
        }

        private void ResetSessionState(bool excludeActiveCallParticipants = false)
        {
            Interlocked.Increment(ref _handleSessionGeneration);
            ReleaseAllParticipantMediaBindings(excludeActiveCallParticipants);
            _cache.Clear();
            LocalUser = null;
        }

        private bool IsActiveOrLeavingHandle(object handle)
            => handle != null
               && (ReferenceEquals(handle, ActiveCall) || ReferenceEquals(handle, _callInCallLeftCallback));

        private void ClearWatchedCalls()
        {
            CancellationTokenSource previousSessionCts;
            lock (_sessionCancellationLock)
            {
                Interlocked.Increment(ref _watchSessionGeneration);
                previousSessionCts = _sessionCts;
                _sessionCts = Volatile.Read(ref _disposed) != 0 ? null : new CancellationTokenSource();
            }

            Interlocked.Increment(ref _watchConnectionGeneration);
            _lastConnectedConnectionId = null;
            _watchedCalls.Clear();
            _connectionWatchedCallCids.Clear();
            _unwatchedCallCids.Clear();
            _stopWatchingGenerationByCid.Clear();
            _inFlightWatchRequestsByCid.Clear();
            _inFlightWatchRequestCount = 0;
            _leaveWatchInvalidatedCall = null;
            _leaveWatchInvalidatedToken = 0;

            if (previousSessionCts != null)
            {
                try
                {
                    previousSessionCts.Cancel();
                }
                finally
                {
                    previousSessionCts.Dispose();
                }
            }
        }

        private CancellationTokenSource CreateSessionLinkedTokenSource(CancellationToken cancellationToken,
            out int sessionGeneration)
        {
            lock (_sessionCancellationLock)
            {
                ThrowIfDisposed();
                sessionGeneration = Volatile.Read(ref _watchSessionGeneration);
                return CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _sessionCts.Token);
            }
        }

        private void ThrowIfSessionSuperseded(int sessionGeneration)
        {
            if (sessionGeneration != Volatile.Read(ref _watchSessionGeneration) || Volatile.Read(ref _disposed) != 0)
            {
                throw new OperationCanceledException(
                    "The operation was canceled because the client session ended, switched users, or was disposed.");
            }
        }

        private void RestoreWatchedCalls(int connectionGeneration)
        {
            if (_watchedCalls.Count == 0)
            {
                return;
            }

            var activeCid = CurrentOrJoiningCallCid;
            var callsToRestore = _watchedCalls.ToArray();
            for (var i = 0; i < callsToRestore.Length; i++)
            {
                var entry = callsToRestore[i];
                if (!string.IsNullOrEmpty(activeCid) && AreWatchCidsEqual(entry.Key, activeCid))
                {
                    continue;
                }

                RestoreWatchedCallAsync(entry.Key, connectionGeneration, entry.Value).LogIfFailed();
            }
        }

        private async Task RestoreWatchedCallAsync(string cid, int connectionGeneration, int watchGeneration)
        {
            if (!TryParseCid(cid, out var callType, out var callId))
            {
                return;
            }

            var userId = ((IAuthProvider)InternalLowLevelClient).UserId;
            GetCallResponseInternalDTO response;
            try
            {
                response = await InternalLowLevelClient.InternalVideoClientApi.GetCallAsync(
                    callType, callId, new GetOrCreateCallRequestInternalDTO(), CancellationToken.None);
            }
            catch (StreamApiException e) when (IsNotFoundError(e))
            {
                if (_watchedCalls.TryGetValue(cid, out var notFoundWatchGeneration) &&
                    notFoundWatchGeneration == watchGeneration)
                {
                    UntrackWatchedCall(cid);
                }

                return;
            }

            if (connectionGeneration != Volatile.Read(ref _watchConnectionGeneration) ||
                Volatile.Read(ref _disposed) != 0 ||
                !IsConnected ||
                userId != ((IAuthProvider)InternalLowLevelClient).UserId ||
                !_watchedCalls.TryGetValue(cid, out var currentWatchGeneration) ||
                currentWatchGeneration != watchGeneration ||
                response?.Call == null)
            {
                return;
            }

            var existingCall = TryGetCachedCall(cid);
            var wasBackstage = existingCall != null && existingCall.Backstage;
            var call = _cache.TryCreateOrUpdate(response);
            if (call == null)
            {
                return;
            }

            if (call.EndedAt.HasValue)
            {
                UntrackWatchedCall(cid);
                _connectionWatchedCallCids.Remove(cid);
                BumpStopWatchingGeneration(cid);
            }
            else
            {
                _connectionWatchedCallCids.Add(cid);
            }

            call.NotifyUpdated();
            if (wasBackstage && !call.Backstage)
            {
                call.NotifyLiveStarted();
            }
        }

        private static bool IsNotFoundError(StreamApiException exception)
            => exception != null && (exception.StatusCode == StreamApiException.NotFoundHttpStatusCode ||
                                     exception.Code == StreamApiException.NotFoundStreamCode);

        private static bool TryParseCid(string cid, out StreamCallType callType, out string callId)
        {
            callType = default;
            callId = null;
            if (string.IsNullOrEmpty(cid))
            {
                return false;
            }

            var separator = cid.IndexOf(':');
            if (separator <= 0 || separator >= cid.Length - 1)
            {
                return false;
            }

            callType = new StreamCallType(cid.Substring(0, separator));
            callId = cid.Substring(separator + 1);
            return callType.IsValid && !string.IsNullOrEmpty(callId);
        }

        private StreamCall TryGetCachedCall(string cid)
        {
            if (string.IsNullOrEmpty(cid) || _cache?.Calls == null)
            {
                return null;
            }

            return _cache.Calls.TryGet(cid, out var call) ? call : null;
        }

        private StreamCall TryGetCallForSessionUpdate(string cid)
        {
            var cached = TryGetCachedCall(cid);
            if (cached != null)
            {
                return cached;
            }

            if (ActiveCall != null && ActiveCall.Cid == cid)
            {
                return InternalLowLevelClient.RtcSession.ActiveCall;
            }

            return null;
        }

        private StreamCall ApplyCallResponse(CallResponseInternalDTO callDto)
        {
            if (callDto == null)
            {
                return null;
            }

            var wasEnded = !string.IsNullOrEmpty(callDto.Cid) &&
                           TryGetCachedCall(callDto.Cid)?.EndedAt.HasValue == true;
            var call = _cache.TryCreateOrUpdate(callDto);
            UntrackEndedCallIfNeeded(call, newlyEnded: !wasEnded);
            return call;
        }

        private void TryLeaveIfBackstageWithoutPermission(StreamCall call)
        {
            if (call == null || ActiveCall == null || ActiveCall.Cid != call.Cid)
            {
                return;
            }

            if (!call.Backstage || call.HasPermissions(OwnCapability.JoinBackstage))
            {
                return;
            }

            LeaveCallAsync(call, CallLeaveReason.CallEndedByServer).LogIfFailed();
        }

        private static GoLiveRequestInternalDTO ToGoLiveRequest(GoLiveOptions options)
        {
            if (options == null || !options.HasFlags)
            {
                return null;
            }

            return new GoLiveRequestInternalDTO
            {
                StartHls = options.StartHls,
                StartRecording = options.StartRecording
            };
        }

        private static StopLiveRequestInternalDTO ToStopLiveRequest(StopLiveOptions options)
        {
            if (options == null || !options.HasFlags)
            {
                return null;
            }

            return new StopLiveRequestInternalDTO
            {
                ContinueHls = options.ContinueHls,
                ContinueRecording = options.ContinueRecording
            };
        }

        private bool AssertCidMatch(string cidA, string cidB)
        {
            var areEqual = cidA == cidB;
#if STREAM_DEBUG_ENABLED
            if (!areEqual)
            {
                _logs.Error($"CID mismatch: {cidA} vs {cidB}");
            }
#endif
            return areEqual;
        }

        private void LogDestroyTaskFailure(Task task)
        {
            if (task.IsFaulted)
            {
                _logs.Exception(task.Exception);
            }
        }

        private static Task StartDestroyTask(Func<Task> start)
        {
            try
            {
                return start() ?? Task.CompletedTask;
            }
            catch (Exception e)
            {
                return Task.FromException(e);
            }
        }

        private void PumpUntil(DestroyPumpContext pump, Func<bool> isComplete, int timeoutMs)
        {
            var stopwatch = Stopwatch.StartNew();
            while (stopwatch.ElapsedMilliseconds < timeoutMs)
            {
                DrainDestroyWork(pump);
                if (isComplete())
                {
                    return;
                }

                Thread.Sleep(5);
            }

            DrainDestroyWork(pump);
        }

        private void DrainDestroyWork(DestroyPumpContext pump)
        {
            pump.Drain();
            try
            {
                WebRTC.ExecutePendingTasks(0);
            }
            catch (Exception e)
            {
                _logs.Exception(e);
            }

            pump.Drain();
        }

        /// <summary>
        /// Queues continuations started while <see cref="IStreamVideoClientEventsListener.Destroy"/> is blocking
        /// the calling thread and runs them when that thread drains the queue. After <see cref="Close"/>,
        /// work is forwarded to the context that was current before Destroy, or to the thread pool if there was none.
        /// </summary>
        private sealed class DestroyPumpContext : SynchronizationContext
        {
            public DestroyPumpContext(SynchronizationContext fallback, ILogs logs)
            {
                _fallback = fallback;
                _logs = logs;
            }

            public override void Post(SendOrPostCallback callback, object state)
            {
                lock (_queue)
                {
                    if (!_closed)
                    {
                        _queue.Enqueue(new WorkItem(callback, state));
                        return;
                    }
                }

                PostToFallback(callback, state);
            }

            public override SynchronizationContext CreateCopy() => this;

            public override void Send(SendOrPostCallback callback, object state)
            {
                if (Thread.CurrentThread.ManagedThreadId == _threadId)
                {
                    callback(state);
                    return;
                }

                using (var done = new ManualResetEventSlim(false))
                {
                    Exception failure = null;
                    Post(_ =>
                    {
                        try
                        {
                            callback(state);
                        }
                        catch (Exception exception)
                        {
                            failure = exception;
                        }
                        finally
                        {
                            done.Set();
                        }
                    }, null);

                    done.Wait();
                    if (failure != null)
                    {
                        throw new AggregateException(failure);
                    }
                }
            }

            // Runs only the work queued before this call, so work that re-posts itself
            // (e.g. a Task.Yield polling loop) cannot keep Destroy past its timeout.
            public void Drain()
            {
                int count;
                lock (_queue)
                {
                    count = _queue.Count;
                }

                for (var i = 0; i < count && TryDequeue(out var work); i++)
                {
                    try
                    {
                        work.Callback(work.State);
                    }
                    catch (Exception e)
                    {
                        _logs.Exception(e);
                    }
                }
            }

            public void Close()
            {
                WorkItem[] remaining;
                lock (_queue)
                {
                    _closed = true;
                    remaining = _queue.ToArray();
                    _queue.Clear();
                }

                foreach (var work in remaining)
                {
                    PostToFallback(work.Callback, work.State);
                }
            }

            private readonly int _threadId = Thread.CurrentThread.ManagedThreadId;
            private readonly Queue<WorkItem> _queue = new Queue<WorkItem>();
            private readonly SynchronizationContext _fallback;
            private readonly ILogs _logs;
            private bool _closed;

            private bool TryDequeue(out WorkItem work)
            {
                lock (_queue)
                {
                    if (_queue.Count == 0)
                    {
                        work = default;
                        return false;
                    }

                    work = _queue.Dequeue();
                    return true;
                }
            }

            private void PostToFallback(SendOrPostCallback callback, object state)
            {
                if (_fallback != null)
                {
                    _fallback.Post(callback, state);
                    return;
                }

                base.Post(callback, state);
            }

            private readonly struct WorkItem
            {
                public WorkItem(SendOrPostCallback callback, object state)
                {
                    Callback = callback;
                    State = state;
                }

                public SendOrPostCallback Callback { get; }
                public object State { get; }
            }
        }
    }
}
