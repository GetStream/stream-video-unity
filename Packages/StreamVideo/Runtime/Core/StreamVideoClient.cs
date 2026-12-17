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
using StreamVideo.Core.Configs;
using StreamVideo.Core.DeviceManagers;
using StreamVideo.Core.Exceptions;
using StreamVideo.Core.InternalDTO.Events;
using StreamVideo.Core.InternalDTO.Requests;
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
        /// SFU server disconnected
        /// </summary>
        SfuWsDisconnected,

        /// <summary>
        /// 
        /// </summary>
        CoordinatorWsDisconnected,

        VideoServerDisconnected,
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

    public delegate void CallHandler(IStreamCall call);

    public delegate void ConnectHandler(IStreamVideoUser localUser);

    public delegate void DisconnectedHandler(DisconnectReason reason);

    public class StreamVideoClient : IStreamVideoClient, IInternalStreamVideoClient, IStreamClientCoroutineHost
    {
        public event ConnectHandler Connected;

        public event DisconnectedHandler Disconnected;

        public event CallHandler CallStarted;
        public event CallHandler CallLeaving;

        //StreamTodo: not sure if this should pass instance because we want to destroy call instance when the call is over??
        public event CallHandler CallEnded;

        public IStreamVideoUser LocalUser { get; private set; }
        public IStreamCall ActiveCall => InternalLowLevelClient.RtcSession.ActiveCall;

        public bool IsConnected => InternalLowLevelClient.ConnectionState == ConnectionState.Connected;

        public IStreamVideoDeviceManager VideoDeviceManager => _videoDeviceManager;
        public IStreamAudioDeviceManager AudioDeviceManager => _audioDeviceManager;

        /// <summary>
        /// Use this method to create the Video Client. You should have only one instance of this class
        /// </summary>
        public static IStreamVideoClient CreateDefaultClient(IStreamClientConfig config = default)
        {
            var factory = new StreamDependenciesFactory();

            config ??= StreamClientConfig.Default;
            var logs = factory.CreateLogger(config.LogLevel.ToLogLevel());
            var applicationInfo = factory.CreateApplicationInfo();
            var coordinatorWebSocket
                = factory.CreateWebsocketClient(logs, isDebugMode: config.LogLevel.IsDebugEnabled(), "Coordinator");

            var httpClient = factory.CreateHttpClient();
            var serializer = factory.CreateSerializer();
            var timeService = factory.CreateTimeService();
            var networkMonitor = factory.CreateNetworkMonitor();
            var gameObjectRunner = factory.CreateClientRunner();
            CapturePermissionRequests.NoteMainThread();

            var client = new StreamVideoClient(coordinatorWebSocket, SfuWebSocketFactory, httpClient,
                serializer, timeService, networkMonitor, applicationInfo, logs, config);

            gameObjectRunner?.RunClientInstance(client);

            return client;

            IWebsocketClient SfuWebSocketFactory()
                => factory.CreateWebsocketClient(logs, isDebugMode: config.LogLevel.IsDebugEnabled(), "SFU");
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
            //StreamTodo: validate input

            var callData
                = await InternalLowLevelClient.InternalVideoClientApi.GetCallAsync(callType, callId,
                    new GetOrCreateCallRequestInternalDTO(), cancellationToken);
            return _cache.TryCreateOrUpdate(callData);
        }

        public Task<IStreamCall> GetOrCreateCallAsync(StreamCallType callType, string callId)
            => GetOrCreateCallAsync(callType, callId, CancellationToken.None);

        //StreamTodo: add more params (same as in JoinCallAsync) + add to interface
        public async Task<IStreamCall> GetOrCreateCallAsync(StreamCallType callType, string callId,
            CancellationToken cancellationToken)
        {
            //StreamTodo: validate input

            var callData
                = await InternalLowLevelClient.InternalVideoClientApi.GetOrCreateCallAsync(callType, callId,
                    new GetOrCreateCallRequestInternalDTO(), cancellationToken);
            //StreamTodo: what if null?
            return _cache.TryCreateOrUpdate(callData);
        }

        public Task<IStreamCall> JoinCallAsync(StreamCallType callType, string callId, bool create, bool ring,
            bool notify)
            => JoinCallAsync(callType, callId, create, ring, notify, CancellationToken.None);

        //StreamTodo: if ring and notify can't be both true then perhaps enum NotifyMode.Ring, NotifyMode.Notify?
        //StreamTodo: add CreateCallOptions
        public async Task<IStreamCall> JoinCallAsync(StreamCallType callType, string callId, bool create, bool ring,
            bool notify, CancellationToken cancellationToken)
        {
            var joinCallData = new JoinCallData(callType, callId, create, ring, notify);
            await InternalLowLevelClient.StartCallSessionAsync(joinCallData, cancellationToken);
            CallStarted.SafeInvoke(ActiveCall, _logs);
            return ActiveCall;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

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
            await InternalLowLevelClient.ConnectUserAsync(credentials, cancellationToken);
            return OnUserConnected();
        }

        public Task<IStreamVideoUser> ConnectUserAsync(string apiKey, string userId, ITokenProvider tokenProvider)
            => ConnectUserAsync(apiKey, userId, tokenProvider, CancellationToken.None);

        public async Task<IStreamVideoUser> ConnectUserAsync(string apiKey, string userId,
            ITokenProvider tokenProvider, CancellationToken cancellationToken)
        {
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
        /// Restarts capture and playback when the iOS session reports an interruption is over,
        /// then checks after each restart that playback and the published microphone are running.
        /// A stopped playback restarts both, a stopped microphone restarts only capture, as
        /// toggling the microphone does. Restarts are bounded.
        /// </summary>
        internal void UpdateAudioDeviceRecovery(float unscaledNow)
        {
            var rtcSession = InternalLowLevelClient.RtcSession;

            if (ConsumeIosAudioDeviceRestartRequest())
            {
                LogAudioRecovery("Audio session interruption is over. Restarting audio capture and playback.");
                rtcSession.RestartAudioDevicesAfterResume();
                BeginAudioDeviceCheck(unscaledNow);
                return;
            }

            if (!_audioDeviceCheckDueAt.HasValue || unscaledNow < _audioDeviceCheckDueAt.Value)
            {
                return;
            }

            if (_audioInputProgressTask == null)
            {
                _audioInputProgressTask = rtcSession.GetPublisherAudioInputProgressAsync();
            }

            if (!_audioInputProgressTask.IsCompleted)
            {
                return;
            }

            var inputProgress = _audioInputProgressTask.Status == TaskStatus.RanToCompletion
                ? _audioInputProgressTask.Result
                : null;
            if (_audioInputProgressTask.IsFaulted)
            {
                _logs.Warning("Could not read microphone progress: " + _audioInputProgressTask.Exception?.GetBaseException().Message);
            }

            _audioInputProgressTask = null;
            ulong? framesPlayed = null;
            if (rtcSession.TryGetNativeAudioFramesPlayed(out var frames))
            {
                framesPlayed = frames;
            }

            if (!_audioDeviceCheckSampled)
            {
                if (!framesPlayed.HasValue && !inputProgress.HasValue)
                {
                    LogAudioRecovery("Audio device check skipped: no playback or microphone to measure.");
                    CancelAudioDeviceCheck();
                    return;
                }

                // Sampled after the settle delay so progress made before a later stop does not count.
                _audioDeviceCheckSampled = true;
                _framesPlayedBaseline = framesPlayed;
                _audioInputProgressBaseline = inputProgress;
                _audioDeviceCheckDueAt = unscaledNow + AudioDeviceCheckSampleSeconds;
                return;
            }

            var playbackStopped = framesPlayed.HasValue && _framesPlayedBaseline.HasValue
                && framesPlayed.Value <= _framesPlayedBaseline.Value;
            var captureStopped = inputProgress.HasValue && _audioInputProgressBaseline.HasValue
                && inputProgress.Value <= _audioInputProgressBaseline.Value;
            var state = "playback " + DescribeProgress(_framesPlayedBaseline, framesPlayed)
                + ", microphone " + DescribeProgress(_audioInputProgressBaseline, inputProgress);

            if (!playbackStopped && !captureStopped)
            {
                LogAudioRecovery("Audio device check passed: " + state + ".");
                CancelAudioDeviceCheck();
                return;
            }

            if (_audioDeviceRestartAttempts >= MaxAudioDeviceRestartAttempts)
            {
                LogAudioRecovery("Audio is still not running after " + _audioDeviceRestartAttempts + " restarts: "
                    + state + ". It stays silent until the next resume, interruption end or microphone toggle.",
                    LogLevel.Error);
                CancelAudioDeviceCheck();
                return;
            }

            _audioDeviceRestartAttempts++;
            LogAudioRecovery("Audio is not running after resume: " + state + ". Restarting "
                + (playbackStopped ? "capture and playback" : "capture") + ", attempt " + _audioDeviceRestartAttempts
                + " of " + MaxAudioDeviceRestartAttempts + ".", LogLevel.Warning);
            if (playbackStopped)
            {
                rtcSession.RestartAudioDevicesAfterResume();
            }
            else
            {
                rtcSession.RestartAudioCaptureAfterResume();
            }

            ScheduleAudioDeviceCheck(unscaledNow);
        }

        private static string DescribeProgress<T>(T? baseline, T? current) where T : struct
            => baseline.HasValue && current.HasValue ? baseline.Value + " -> " + current.Value : "not measured";

        private void LogAudioRecovery(string message, LogLevel level = LogLevel.Info)
        {
            switch (level)
            {
                case LogLevel.Error:
                    _logs.Error(message);
                    break;
                case LogLevel.Warning:
                    _logs.Warning(message);
                    break;
                default:
                    _logs.Info(message);
                    break;
            }

            IOSAudioManager.LogToDeviceConsole(message);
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

        private void BeginAudioDeviceCheck(float unscaledNow)
        {
            _audioDeviceRestartAttempts = 0;
            ScheduleAudioDeviceCheck(unscaledNow);
        }

        private void ScheduleAudioDeviceCheck(float unscaledNow)
        {
            ResetAudioDeviceCheckSample();
            _audioDeviceCheckDueAt = unscaledNow + AudioDeviceCheckSettleSeconds;
        }

        private void CancelAudioDeviceCheck()
        {
            ResetAudioDeviceCheckSample();
            _audioDeviceCheckDueAt = null;
        }

        private void ResetAudioDeviceCheckSample()
        {
            _audioDeviceCheckSampled = false;
            _framesPlayedBaseline = null;
            _audioInputProgressBaseline = null;
            _audioInputProgressTask = null;
        }

        internal void ApplyMobileApplicationPause(bool pauseStatus)
        {
            var rtcSession = InternalLowLevelClient.RtcSession;
            var suspendAudio = pauseStatus && _config.Audio.SuspendAudioOnBackground;
            // The keeper and the pause timer run only when STREAM_VIDEO_BACKGROUND_AUDIO is set.
            // Video still suspends. SuspendAudioOnBackground still mutes capture and playback.
            // Release the service before capture stops. On resume, restore capture before the
            // service is allowed to start again.
            _backgroundAudio.OnApplicationPauseBeforeCapture(
                pauseStatus, suspendAudio, rtcSession.CallState, Time.unscaledTime);
            rtcSession.SetPublisherVideoSuspended(pauseStatus);
            rtcSession.SetPublisherAudioSuspended(suspendAudio);
            rtcSession.SetAudioPlaybackSuspended(suspendAudio);

            if (pauseStatus)
            {
                CancelAudioDeviceCheck();
            }
            else
            {
                // An iOS interruption may still be active here, so this start can fail.
                // The device check and the interruption-end request restart it later.
                LogAudioRecovery("Application resumed. Restarting audio capture and playback.");
                rtcSession.RestartAudioDevicesAfterResume();
                BeginAudioDeviceCheck(Time.unscaledTime);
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

        public Task DisconnectAsync() => InternalLowLevelClient.DisconnectAsync();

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
            CallSort sort = null, int limit = 25, string prev = null, string next = null, bool watch = false)
        {
            var request = new QueryCallsRequestInternalDTO
            {
                FilterConditions = filters?.Select(_ => _.GenerateFilterEntry()).ToDictionary(x => x.Key, x => x.Value),
                Limit = limit,
                Next = next,
                Prev = prev,
                Sort = sort?.ToSortParamRequestList(),
                Watch = watch
            };

            var response = await InternalLowLevelClient.InternalVideoClientApi.QueryCallsAsync(request);
            if (response == null || response.Calls == null || response.Calls.Count == 0)
            {
                return new QueryCallsResult();
            }

            var calls = new List<IStreamCall>();
            foreach (var callDto in response.Calls)
            {
                _cache.TryCreateOrUpdate(callDto);
            }

            return new QueryCallsResult(calls, response.Prev, response.Next);
        }

        public void GetAudioProcessingModuleConfig(out bool enabled, out bool echoCancellationEnabled,
            out bool autoGainEnabled, out bool noiseSuppressionEnabled, out int noiseSuppressionLevel)
        {
#if STREAM_NATIVE_AUDIO
            WebRTC.GetAudioProcessingModuleConfig(out enabled, out echoCancellationEnabled, out autoGainEnabled, out noiseSuppressionEnabled, out noiseSuppressionLevel);
#else
            throw new NotSupportedException(
                $"{nameof(GetAudioProcessingModuleConfig)} is not supported on this platform.");
#endif
        }

        public void SetAudioProcessingModule(bool enabled, bool echoCancellationEnabled, bool autoGainEnabled,
            bool noiseSuppressionEnabled, int noiseSuppressionLevel)
        {
#if STREAM_NATIVE_AUDIO
            WebRTC.SetAudioProcessingModule(enabled, echoCancellationEnabled, autoGainEnabled, noiseSuppressionEnabled,
                noiseSuppressionLevel);
#else
            throw new NotSupportedException(
                $"{nameof(SetAudioProcessingModule)} is not supported on this platform.");
#endif
        }

        public void PauseMobileAudioPlayback() => InternalLowLevelClient.RtcSession.PauseMobileAudioPlayback();

        public void ResumeMobileAudioPlayback() => InternalLowLevelClient.RtcSession.ResumeMobileAudioPlayback();

        public void SetAndroidAudioUsageMode(AndroidAudioUsageMode usageMode)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            WebRTC.SetAndroidAudioUsageMode((Unity.WebRTC.AndroidAudioUsageMode)usageMode);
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
                    "Video Client is being disposed", DestroyFinalStatsTimeoutMs));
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

        StreamVideoLowLevelClient IInternalStreamVideoClient.InternalLowLevelClient => InternalLowLevelClient;

        Task IInternalStreamVideoClient.LeaveCallAsync(IStreamCall call) => LeaveCallAsync(call);

        // Leaving the call will be triggered by the received `call.ended` event
        Task IInternalStreamVideoClient.EndCallAsync(IStreamCall call)
            => InternalLowLevelClient.InternalVideoClientApi.EndCallAsync(call.Type, call.Id);

        Task IInternalStreamVideoClient.StartHLSAsync(IStreamCall call)
            => InternalLowLevelClient.InternalVideoClientApi.StartBroadcastingAsync(call.Type, call.Id);

        Task IInternalStreamVideoClient.StopHLSAsync(IStreamCall call)
            => InternalLowLevelClient.InternalVideoClientApi.StopBroadcastingAsync(call.Type, call.Id);

        Task IInternalStreamVideoClient.GoLiveAsync(IStreamCall call)
            => InternalLowLevelClient.InternalVideoClientApi.GoLiveAsync(call.Type, call.Id);

        Task IInternalStreamVideoClient.StopLiveAsync(IStreamCall call)
            => InternalLowLevelClient.InternalVideoClientApi.StopLiveAsync(call.Type, call.Id);

        Task IInternalStreamVideoClient.StartRecordingAsync(IStreamCall call)
            => InternalLowLevelClient.InternalVideoClientApi.StartRecordingAsync(call.Type, call.Id);

        Task IInternalStreamVideoClient.StopRecordingAsync(IStreamCall call)
            => InternalLowLevelClient.InternalVideoClientApi.StopRecordingAsync(call.Type, call.Id);

        Task IInternalStreamVideoClient.MuteAllUsersAsync(IStreamCall call, bool audio, bool video, bool screenShare)
        {
            var body = new MuteUsersRequestInternalDTO
            {
                Audio = audio,
                MuteAllUsers = true,
                Screenshare = screenShare,
                //UserIds = null,
                Video = video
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

        Task IInternalStreamVideoClient.SetParticipantCustomDataAsync(IStreamVideoCallParticipant participant,
            Dictionary<string, object> internalCustomData)
        {
            var activeCall = InternalLowLevelClient.RtcSession.ActiveCall;
            if (activeCall == null)
            {
                throw new InvalidOperationException(
                    "Tried to set custom data for a participant but there is no active call session.");
            }

            return activeCall.UploadParticipantCustomDataAsync(participant, internalCustomData);
        }

#if STREAM_DEBUG_ENABLED
        public Task SendDebugLogs(string callId, string participantId)
            => _feedbackReporter?.SendCallReport(callId, participantId) ?? Task.CompletedTask;
#endif

        private StreamVideoLowLevelClient InternalLowLevelClient { get; }

        private readonly StreamVideoDeviceManager _videoDeviceManager;
        private readonly StreamAudioDeviceManager _audioDeviceManager;
        private readonly CallBackgroundAudioSession _backgroundAudio;
        private float? _audioDeviceCheckDueAt;
        private bool _audioDeviceCheckSampled;
        private ulong? _framesPlayedBaseline;
        private double? _audioInputProgressBaseline;
        private Task<double?> _audioInputProgressTask;
        private int _audioDeviceRestartAttempts;
        private bool _runMobilePauseForTests;
        private readonly IStreamClientConfig _config;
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

#if STREAM_DEBUG_ENABLED
        private readonly StreamVideo.Core.IssueReporters.ILogsCollector _logsCollector;
        private readonly StreamVideo.Core.IssueReporters.IFeedbackReporter _feedbackReporter;
#endif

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
                    return $"{rtcSession.CurrentJoinCallData.Type}:{rtcSession.CurrentJoinCallData.Id}";
                }

                return null;
            }
        }

        private async Task LeaveCallAsync(IStreamCall call)
        {
            try
            {
                var activeOrJoiningCid = CurrentOrJoiningCallCid;
                if (call == null || activeOrJoiningCid == null || call.Cid != activeOrJoiningCid)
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

                await InternalLowLevelClient.RtcSession.StopAsync("User is leaving the call");
            }
            catch (Exception e)
            {
                _logs.Exception(e);
            }
        }

        internal StreamVideoClient(IWebsocketClient coordinatorWebSocket, Func<IWebsocketClient> webSocketFactory,
            IHttpClient httpClient, ISerializer serializer, ITimeService timeService, INetworkMonitor networkMonitor,
            IApplicationInfo applicationInfo, ILogs logs, IStreamClientConfig config,
            Func<StreamVideoLowLevelClient, RtcSession> rtcSessionFactory = null)
        {
            _logs = logs ?? throw new ArgumentNullException(nameof(logs));
            _config = config ?? throw new ArgumentNullException(nameof(config));

            InternalLowLevelClient = new StreamVideoLowLevelClient(coordinatorWebSocket, webSocketFactory, httpClient,
                serializer, timeService, networkMonitor, applicationInfo, logs, config, rtcSessionFactory);

            _cache = new Cache(this, serializer, _logs);
            InternalLowLevelClient.RtcSession.SetCache(_cache);

            _videoDeviceManager = new StreamVideoDeviceManager(InternalLowLevelClient.RtcSession, this, _logs);
            _audioDeviceManager = new StreamAudioDeviceManager(InternalLowLevelClient.RtcSession, this, _logs);
            var healthTimer = BackgroundAudioOptIn.IsCompiledIn
                ? new CallBackgroundHealthTimer(new LowLevelBackgroundHealthChecks(InternalLowLevelClient))
                : null;
            _backgroundAudio = new CallBackgroundAudioSession(
                BackgroundAudioOptIn.IsCompiledIn,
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
            lowLevelClient.InternalBlockedUserEvent += OnInternalBlockedUserEvent;
            lowLevelClient.InternalCallUnblockedUserEvent += OnInternalCallUnblockedUserEvent;
            lowLevelClient.InternalCallBroadcastingStartedEvent += OnInternalCallBroadcastingStartedEvent;
            lowLevelClient.InternalCallBroadcastingStoppedEvent += OnInternalCallBroadcastingStoppedEvent;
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
            lowLevelClient.SfuDisconnected += OnLowLevelClientSfuDisconnected;
            lowLevelClient.RtcSession.PeerConnectionDisconnectedDuringSession
                += OnRtcPeerConnectionDisconnectedDuringSession;
            lowLevelClient.RtcSession.CallStateChanged += OnRtcCallStateChanged;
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
            lowLevelClient.InternalBlockedUserEvent -= OnInternalBlockedUserEvent;
            lowLevelClient.InternalCallUnblockedUserEvent -= OnInternalCallUnblockedUserEvent;
            lowLevelClient.InternalCallBroadcastingStartedEvent -= OnInternalCallBroadcastingStartedEvent;
            lowLevelClient.InternalCallBroadcastingStoppedEvent -= OnInternalCallBroadcastingStoppedEvent;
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
            lowLevelClient.SfuDisconnected -= OnLowLevelClientSfuDisconnected;

            lowLevelClient.RtcSession.PeerConnectionDisconnectedDuringSession
                -= OnRtcPeerConnectionDisconnectedDuringSession;
            lowLevelClient.RtcSession.CallStateChanged -= OnRtcCallStateChanged;
        }

        private void InternalLowLevelClientOnConnected()
        {
            LocalUser = _cache.TryCreateOrUpdate(InternalLowLevelClient.LocalUserDto);
        }

        private void OnInternalCallCreatedEvent(CallCreatedEventInternalDTO eventData)
        {
            // CallCreatedEventInternalDTO desc says we should check the ringing state but this seems obsolete - there's no such property. Also, there is a CallRingEventInternalDTO
            var call = _cache.TryCreateOrUpdate(eventData.Call);
            call.UpdateMembersFromDto(eventData);
        }

        private void OnInternalCallUpdatedEvent(CallUpdatedEventInternalDTO eventData)
        {
            var call = _cache.TryCreateOrUpdate(eventData.Call);
            call.UpdateCallFromDto(eventData);
        }

        private void OnInternalCallEndedEvent(CallEndedEventInternalDTO eventData)
        {
            var call = _cache.TryCreateOrUpdate(eventData?.Call);
            if (call == null)
            {
                _logs.Error($"Received call ended event for a call that doesn't exist. {nameof(eventData.Call.Cid)}:" +
                            eventData?.Call?.Cid);
                return;
            }

            var activeOrJoiningCid = CurrentOrJoiningCallCid;
            if (activeOrJoiningCid == null || call.Cid != activeOrJoiningCid)
            {
                _logs.Warning(
                    $"Ignoring call.ended event for `{call.Cid}` because active call is `{activeOrJoiningCid}`.");
                return;
            }

            call.LeaveAsync().LogIfFailed();
        }

        private void OnInternalCallAcceptedEvent(CallAcceptedEventInternalDTO eventData)
        {
            var call = _cache.TryCreateOrUpdate(eventData.Call);
            //StreamTodo: handle eventData.User - The user who accepted the call

            //StreamTodo: handle call accepted - check Android -> it does auto-join + updates ringing state + keeps accepted in state. We also might want to expose an event
        }

        private void OnInternalCallRejectedEvent(CallRejectedEventInternalDTO eventData)
        {
            var call = _cache.TryCreateOrUpdate(eventData.Call);
            //StreamTodo: handle eventData.User - The user who rejected the call

            //StreamTodo: handle call rejected - check Android -> it updates ringing state + keeps rejectedBy in state. We also might want to expose an event
        }

        private void OnInternalCallLiveStartedEvent(CallLiveStartedEventInternalDTO eventData)
        {
            _cache.TryCreateOrUpdate(eventData.Call);

            //StreamTodo: expose an event that the call got started?
        }

        private void OnInternalCallMemberAddedEvent(CallMemberAddedEventInternalDTO eventData)
        {
            var call = _cache.TryCreateOrUpdate(eventData.Call);
            call.UpdateMembersFromDto(eventData);
        }

        private void OnInternalCallMemberRemovedEvent(CallMemberRemovedEventInternalDTO eventData)
        {
            var call = _cache.TryCreateOrUpdate(eventData.Call);
            call.UpdateMembersFromDto(eventData);
        }

        private void OnInternalCallMemberUpdatedEvent(CallMemberUpdatedEventInternalDTO eventData)
        {
            var call = _cache.TryCreateOrUpdate(eventData.Call);
            call.UpdateMembersFromDto(eventData);
        }

        private void OnInternalCallMemberUpdatedPermissionEvent(CallMemberUpdatedPermissionEventInternalDTO eventData)
        {
            var call = _cache.TryCreateOrUpdate(eventData.Call);
            call.UpdateMembersFromDto(eventData);
            call.UpdateCapabilitiesByRoleFromDto(eventData);
        }

        private void OnInternalCallNotificationEvent(CallNotificationEventInternalDTO eventData)
        {
            var call = _cache.TryCreateOrUpdate(eventData.Call);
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
            if (!AssertCidMatch(eventData.CallCid, ActiveCall?.Cid))
            {
                return;
            }

            //StreamTOdo: event has `User` field that is not being used. Check other events. We should parse all data from the events to update the state.
            InternalLowLevelClient.RtcSession.ActiveCall.UpdateOwnCapabilitiesFrom(eventData);
        }

        private void OnInternalCallReactionEvent(CallReactionEventInternalDTO eventData)
        {
            if (!AssertCidMatch(eventData.CallCid, ActiveCall?.Cid))
            {
                return;
            }

            InternalLowLevelClient.RtcSession.ActiveCall.InternalHandleCallRecordingStartedEvent(eventData);
        }

        private void OnInternalCallRecordingStartedEvent(CallRecordingStartedEventInternalDTO eventData)
        {
            if (!AssertCidMatch(eventData.CallCid, ActiveCall?.Cid))
            {
                return;
            }

            InternalLowLevelClient.RtcSession.ActiveCall.InternalHandleCallRecordingStartedEvent(eventData);
        }

        private void OnInternalCallRecordingStoppedEvent(CallRecordingStoppedEventInternalDTO eventData)
        {
            if (!AssertCidMatch(eventData.CallCid, ActiveCall?.Cid))
            {
                return;
            }

            InternalLowLevelClient.RtcSession.ActiveCall.InternalHandleCallRecordingStoppedEvent(eventData);
        }

        private void OnInternalBlockedUserEvent(BlockedUserEventInternalDTO eventData)
        {
            // Implement handling logic for BlockedUserEventInternalDTO here
            var blockedUser = _cache.TryCreateOrUpdate(eventData.User);
            var blockedByUser = _cache.TryCreateOrUpdate(eventData.BlockedByUser);

            //StreamTodo: expose UserBlocked event?
        }

        private void OnInternalCallUnblockedUserEvent(BlockedUserEventInternalDTO eventData)
        {
            // Implement handling logic for CallUnblockedUserEventInternalDTO here
        }

        private void OnInternalCallBroadcastingStartedEvent(CallHLSBroadcastingStartedEventInternalDTO eventData)
        {
            //StreamTodo: Implement handling logic for CallBroadcastingStartedEventInternalDTO here
        }

        private void OnInternalCallBroadcastingStoppedEvent(CallHLSBroadcastingStoppedEventInternalDTO eventData)
        {
            //StreamTodo: Implement handling logic for CallBroadcastingStoppedEventInternalDTO here
        }

        private void OnInternalCallRingEvent(CallRingEventInternalDTO eventData)
        {
            var call = _cache.TryCreateOrUpdate(eventData.Call);
            var caller = _cache.TryCreateOrUpdate(eventData.User);

            call.UpdateMembersFromDto(eventData);

            //StreamTodo: expose CallRinging event?
        }

        private void OnInternalCallSessionEndedEvent(CallSessionEndedEventInternalDTO eventData)
        {
            var call = _cache.TryCreateOrUpdate(eventData.Call);
            //StreamTodo: should we do anything else? 
        }

        private void OnInternalCallSessionStartedEvent(CallSessionStartedEventInternalDTO eventData)
        {
            var call = _cache.TryCreateOrUpdate(eventData.Call);
        }

        private void OnInternalCallSessionParticipantJoinedEvent(CallSessionParticipantJoinedEventInternalDTO eventData)
        {
            if (ActiveCall == null || ActiveCall.Cid != eventData.CallCid)
            {
                return;
            }

            InternalLowLevelClient.RtcSession.ActiveCall.UpdateFromCoordinator(eventData, _cache);
        }

        private void OnInternalCallSessionParticipantLeftEvent(CallSessionParticipantLeftEventInternalDTO eventData)
        {
            if (ActiveCall == null || ActiveCall.Cid != eventData.CallCid)
            {
                return;
            }

            InternalLowLevelClient.RtcSession.ActiveCall.UpdateFromCoordinator(eventData, _cache);
        }

        private void OnInternalCallSessionParticipantCountsUpdatedEvent(
            CallSessionParticipantCountsUpdatedEventInternalDTO eventData)
        {
            if (ActiveCall == null || ActiveCall.Cid != eventData.CallCid)
            {
                return;
            }

            InternalLowLevelClient.RtcSession.ActiveCall.UpdateFromCoordinator(eventData);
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
            var activeCall = InternalLowLevelClient.RtcSession.ActiveCall;
            if (activeCall == null || activeCall.Cid != eventData.CallCid)
            {
                return;
            }

            var callEvent = new CallEvent();
            var loadable = (IStateLoadableFrom<CustomVideoEventInternalDTO, CallEvent>)callEvent;
            loadable.LoadFromDto(eventData, _cache);

            activeCall.NotifyCallEventReceived(callEvent);
        }

        private void OnRtcPeerConnectionDisconnectedDuringSession()
        {
            Disconnected.SafeInvoke(DisconnectReason.VideoServerDisconnected, _logs);
        }

        private void OnRtcCallStateChanged(CallingState previousState, CallingState newState)
        {
            _backgroundAudio.OnCallingStateChanged(newState, Time.unscaledTime);

            if (newState == CallingState.Leaving)
            {
                CallLeaving.SafeInvoke(ActiveCall, _logs);
            }
            if (newState == CallingState.Left)
            {
                CallEnded.SafeInvoke(ActiveCall, _logs);
            }
        }

        private void OnLowLevelClientSfuDisconnected()
            => Disconnected.SafeInvoke(DisconnectReason.SfuWsDisconnected, _logs);

        private void OnLowLevelClientDisconnected()
            => Disconnected.SafeInvoke(DisconnectReason.CoordinatorWsDisconnected, _logs);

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
