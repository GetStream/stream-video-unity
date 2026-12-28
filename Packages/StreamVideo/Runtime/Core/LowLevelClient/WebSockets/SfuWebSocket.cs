using System;
using System.Linq;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;
using Google.Protobuf;
using StreamVideo.v1.Sfu.Events;
using StreamVideo.v1.Sfu.Models;
using StreamVideo.Core.Auth;
using StreamVideo.Core.Exceptions;
using StreamVideo.Core.Utils;
using StreamVideo.Core.Web;
using StreamVideo.Libs.AppInfo;
using StreamVideo.Libs.Logs;
using StreamVideo.Libs.Serialization;
using StreamVideo.Libs.Time;
using StreamVideo.Libs.Utils;
using StreamVideo.Core.Trace;
using StreamVideo.Libs.Websockets;
using Error = StreamVideo.v1.Sfu.Events.Error;
using ICETrickle = StreamVideo.v1.Sfu.Models.ICETrickle;

namespace StreamVideo.Core.LowLevelClient.WebSockets
{
    internal class SfuWebSocket : BasePersistentWebSocket<SfuConnectRequest, JoinResponse>, ISfuWebSocket
    {
        public event Action<SubscriberOffer> SubscriberOffer;
        public event Action<PublisherAnswer> PublisherAnswer;
        public event Action<ConnectionQualityChanged> ConnectionQualityChanged;
        public event Action<AudioLevelChanged> AudioLevelChanged;
        public event Action<ICETrickle> IceTrickle;
        public event Action<ChangePublishQuality> ChangePublishQuality;
        public event Action<ParticipantJoined> ParticipantJoined;
        public event Action<ParticipantLeft> ParticipantLeft;
        public event Action<DominantSpeakerChanged> DominantSpeakerChanged;
        public event Action<JoinResponse> JoinResponse;
        public event Action<HealthCheckResponse> HealthCheck;
        public event Action<TrackPublished> TrackPublished;
        public event Action<TrackUnpublished> TrackUnpublished;
        public event Action<Error> Error;
        public event Action<CallGrantsUpdated> CallGrantsUpdated;
        public event Action<GoAway> GoAway;
        public event Action<ICERestart> IceRestart;
        public event Action<PinsChanged> PinsUpdated;
        public event Action<CallEnded> CallEnded;
        public event Action<ParticipantUpdated> ParticipantUpdated;
        public event Action ParticipantMigrationComplete;
        public event Action<ChangePublishOptions> ChangePublishOptions;
        public event Action<InboundStateNotification> InboundStateNotification;
        
        public int SendQueueCount => WebsocketClient.SendQueueCount;

        public bool IsHealthy => JoinReceived && ConnectionState == ConnectionState.Connected;
        
        public bool JoinReceived { get; private set; }
        
        public SfuWebSocket(IWebsocketClient websocketClient, IReconnectScheduler reconnectScheduler,
            IAuthProvider authProvider,
            IRequestUriFactory requestUriFactory, ISerializer serializer, ITimeService timeService, ILogs logs,
            IApplicationInfo applicationInfo, Version sdkVersion)
            : base(websocketClient, reconnectScheduler, authProvider, requestUriFactory, serializer, timeService, logs)
        {
            _applicationInfo = applicationInfo;
            _sdkVersion = sdkVersion;
            
            logs.WarningIfDebug("SFU instance created");
        }

        public void SetTracer(Tracer tracer)
        {
            _tracer = tracer ?? throw new ArgumentNullException(nameof(tracer));
        }

        public void InitNewSession(string sessionId, string sfuUrl, string sfuToken, string subscriberOfferSdp, string publisherOfferSdp)
        {
            _sfuToken = sfuToken;
            _sfuUrl = sfuUrl;
            _subscriberOfferSdp = subscriberOfferSdp;
            _publisherOfferSdp = publisherOfferSdp;
            _sessionId = sessionId;
            
#if STREAM_DEBUG_ENABLED
            Logs.Info($"[SFU WS] SetSessionData: sessionId: {_sessionId}, sdpOffer: {_subscriberOfferSdp}, sfuUrl: {_sfuUrl}, sfuToken: {_sfuToken}");
#endif

            JoinReceived = false;
        }

        public void DebugMarkAsOld() => LogsPrefix = "[Old SFU WS]";

#if UNITY_EDITOR || DEVELOPMENT_BUILD
        public void DebugDropConnection() => DropConnection("Debug drop SFU socket");
#endif

        public async Task DisconnectWithoutLeaveAsync(WebSocketCloseStatus closeStatus, string closeMessage)
        {
            _skipLeaveCallRequest = true;
            try
            {
                await DisconnectAsync(closeStatus, closeMessage);
            }
            finally
            {
                _skipLeaveCallRequest = false;
            }
        }

        public void SendLeaveCallRequest(string reason = "")
        {
            if (string.IsNullOrEmpty(_sessionId))
            {
                return;
            }

            if (string.IsNullOrEmpty(reason))
            {
                reason = "reason not provided";
            }
            
#if STREAM_DEBUG_ENABLED
            Logs.Info($"[{LogsPrefix}] Send {nameof(LeaveCallRequest)}: sessionId: {_sessionId}, reason: {reason}, Send queue: {SendQueueCount}");
#endif
            
            var sfuRequest = new SfuRequest
            {
                LeaveCallRequest = new LeaveCallRequest
                {
                    SessionId = _sessionId,
                    Reason = reason
                }
            };

            var sfuRequestByteArray = sfuRequest.ToByteArray();
            WebsocketClient.Send(sfuRequestByteArray);
        }

        protected override string LogsPrefix { get; set; } = "[SFU WS]";

        protected override int HealthCheckMaxWaitingTime => SfuSignalHealthLimits.LossAfterSeconds;
        protected override int HealthCheckSendInterval => SfuSignalHealthLimits.SendIntervalSeconds;

        protected override void SendHealthCheck()
        {
            if (ConnectionState != ConnectionState.Connected)
            {
                return;
            }
            
            var sfuRequest = new SfuRequest
            {
                HealthCheckRequest = new HealthCheckRequest(),
            };

            var sfuRequestByteArray = sfuRequest.ToByteArray();
            WebsocketClient.Send(sfuRequestByteArray);
        }

        protected override async Task<JoinResponse> ExecuteConnectAsync(SfuConnectRequest request, CancellationToken cancellationToken = default)
        {
            if (ConnectionState == ConnectionState.Disconnecting || ConnectionState == ConnectionState.Closing)
            {
                throw new Exception($"Tried to connect to the {nameof(SfuWebSocket)} in `{ConnectionState}` state. Aborting.");
            }
            //StreamTodo: validate session data

            if (string.IsNullOrEmpty(_sfuToken))
            {
                throw new ArgumentException($"{nameof(_sfuToken)} is null or empty");
            }

            var joinEventReceivedCompletionSource = new TaskCompletionSource<JoinResponse>(cancellationToken);
            _joinEventReceivedCompletionSource = joinEventReceivedCompletionSource;
            using var cancellationRegistration = cancellationToken.Register(
                () => joinEventReceivedCompletionSource.TrySetCanceled(cancellationToken));

            try
            {
                JoinReceived = false;

                var joinRequest = new JoinRequest
                {
                    Token = _sfuToken,
                    SessionId = _sessionId,
                    SubscriberSdp = _subscriberOfferSdp,
                    PublisherSdp = _publisherOfferSdp,
                    ClientDetails = new ClientDetails
                    {
                        Sdk = new Sdk
                        {
                            Type = SdkType.Unity,
                            Major = _sdkVersion.Major.ToString(),
                            Minor = _sdkVersion.Minor.ToString(),
                            Patch = _sdkVersion.Build.ToString()
                        },
                        Os = new OS
                        {
                            Name = _applicationInfo.OperatingSystemFamily,
                            Version = _applicationInfo.OperatingSystem,
                            Architecture = _applicationInfo.CpuArchitecture
                        },
                        Device = new Device
                        {
                            // The user-assigned device name is personal data, so only the model is sent
                            Name = _applicationInfo.DeviceModel,
                            Version = _applicationInfo.DeviceModel
                        }
                    },
                    ReconnectDetails = request.ReconnectDetails,
                    Source = ParticipantSource.WebrtcUnspecified,
                };

                joinRequest.Capabilities.Add(ClientCapability.SubscriberVideoPause);

                var sfuJoinRequest = new SfuRequest
                {
                    JoinRequest = joinRequest,
                };

#if STREAM_DEBUG_ENABLED
                var debugJson = Serializer.Serialize(sfuJoinRequest);
                Logs.Warning(debugJson);
#endif

                var sfuJoinRequestEncoded = sfuJoinRequest.ToByteArray();

                var sfuUri = UriFactory.CreateSfuConnectionUri(_sfuUrl);

                await WebsocketClient.ConnectAsync(sfuUri, cancellationToken);
                _tracer?.Trace(PeerConnectionTraceKey.SignalWsOpen, null);
                WebsocketClient.Send(sfuJoinRequestEncoded);

                //StreamTODO: implement timeout
                return await joinEventReceivedCompletionSource.Task;
            }
            catch (OperationCanceledException)
            {
                Logs.WarningIfDebug("[SFU] Connect - Cancelled");
                throw;
            }
            catch (Exception e)
            {
                if (!joinEventReceivedCompletionSource.TrySetException(e) && !joinEventReceivedCompletionSource.Task.IsFaulted)
                {
                    Logs.Error($"[SFU] Connect - Failed set exception in {nameof(_joinEventReceivedCompletionSource)}. Exception:" + e.Message);
                }

                JoinReceived = false;

                throw;
            }
        }

        protected override void ProcessMessages()
        {
            while (WebsocketClient.TryDequeueMessage(out var msg))
            {
                try
                {
                    var sfuEvent = SfuEvent.Parser.ParseFrom(msg);
                    DispatchEvent(sfuEvent, msg != null && msg.Length > 0);
                }
                catch (Exception e)
                {
                    Logs.Error($"{LogsPrefix} Unhandled exception while processing SFU message: {e}");
                }
            }
        }

        internal void DispatchEvent(SfuEvent sfuEvent, bool hasRawBytes = false)
        {
            if (sfuEvent == null)
            {
                return;
            }

#if STREAM_DEBUG_ENABLED
            DebugLogEvent(sfuEvent);
#endif

            switch (sfuEvent.EventPayloadCase)
            {
                case SfuEvent.EventPayloadOneofCase.None:
                    if (hasRawBytes && sfuEvent.CalculateSize() > 0)
                    {
                        Logs.Warning($"{LogsPrefix} Received unknown SFU event.");
                    }

                    break;
                case SfuEvent.EventPayloadOneofCase.SubscriberOffer:
                    SubscriberOffer?.Invoke(sfuEvent.SubscriberOffer);
                    break;
                case SfuEvent.EventPayloadOneofCase.PublisherAnswer:
                    PublisherAnswer?.Invoke(sfuEvent.PublisherAnswer);
                    break;
                case SfuEvent.EventPayloadOneofCase.ConnectionQualityChanged:
                    ConnectionQualityChanged?.Invoke(sfuEvent.ConnectionQualityChanged);
                    break;
                case SfuEvent.EventPayloadOneofCase.AudioLevelChanged:
                    AudioLevelChanged?.Invoke(sfuEvent.AudioLevelChanged);
                    break;
                case SfuEvent.EventPayloadOneofCase.IceTrickle:
                    IceTrickle?.Invoke(sfuEvent.IceTrickle);
                    break;
                case SfuEvent.EventPayloadOneofCase.ChangePublishQuality:
                    ChangePublishQuality?.Invoke(sfuEvent.ChangePublishQuality);
                    break;
                case SfuEvent.EventPayloadOneofCase.ParticipantJoined:
                    ParticipantJoined?.Invoke(sfuEvent.ParticipantJoined);
                    break;
                case SfuEvent.EventPayloadOneofCase.ParticipantLeft:
                    ParticipantLeft?.Invoke(sfuEvent.ParticipantLeft);
                    break;
                case SfuEvent.EventPayloadOneofCase.DominantSpeakerChanged:
                    DominantSpeakerChanged?.Invoke(sfuEvent.DominantSpeakerChanged);
                    break;
                case SfuEvent.EventPayloadOneofCase.JoinResponse:
                    OnHandleJoinResponse(sfuEvent.JoinResponse);
                    break;
                case SfuEvent.EventPayloadOneofCase.HealthCheckResponse:
                    OnHealthCheckReceived("SFU undefined");
                    HealthCheck?.Invoke(sfuEvent.HealthCheckResponse);
                    break;
                case SfuEvent.EventPayloadOneofCase.TrackPublished:
                    TrackPublished?.Invoke(sfuEvent.TrackPublished);
                    break;
                case SfuEvent.EventPayloadOneofCase.TrackUnpublished:
                    TrackUnpublished?.Invoke(sfuEvent.TrackUnpublished);
                    break;
                case SfuEvent.EventPayloadOneofCase.Error:
                    if (!TryRejectPendingJoin(sfuEvent.Error))
                    {
                        if (sfuEvent.Error.ReconnectStrategy != WebsocketReconnectStrategy.Unspecified)
                        {
                            JoinReceived = false;
                        }

                        Error?.Invoke(sfuEvent.Error);
                    }

                    break;
                case SfuEvent.EventPayloadOneofCase.CallGrantsUpdated:
                    CallGrantsUpdated?.Invoke(sfuEvent.CallGrantsUpdated);
                    break;
                case SfuEvent.EventPayloadOneofCase.GoAway:
                    GoAway?.Invoke(sfuEvent.GoAway);
                    break;
                case SfuEvent.EventPayloadOneofCase.IceRestart:
                    IceRestart?.Invoke(sfuEvent.IceRestart);
                    break;
                case SfuEvent.EventPayloadOneofCase.PinsUpdated:
                    PinsUpdated?.Invoke(sfuEvent.PinsUpdated);
                    break;
                case SfuEvent.EventPayloadOneofCase.CallEnded:
                    CallEnded?.Invoke(sfuEvent.CallEnded);
                    break;
                case SfuEvent.EventPayloadOneofCase.ParticipantUpdated:
                    ParticipantUpdated?.Invoke(sfuEvent.ParticipantUpdated);
                    break;
                case SfuEvent.EventPayloadOneofCase.ParticipantMigrationComplete:
                    ParticipantMigrationComplete?.Invoke();
                    break;
                case SfuEvent.EventPayloadOneofCase.ChangePublishOptions:
                    ChangePublishOptions?.Invoke(sfuEvent.ChangePublishOptions);
                    break;
                case SfuEvent.EventPayloadOneofCase.InboundStateNotification:
                    InboundStateNotification?.Invoke(sfuEvent.InboundStateNotification);
                    break;
                default:
                    Logs.Warning($"{LogsPrefix} Received unknown SFU event: {sfuEvent.EventPayloadCase}");
                    break;
            }
        }

        protected override async Task OnDisconnectingAsync(string closeMessage)
        {
            _joinEventReceivedCompletionSource?.TrySetCanceled();
            JoinReceived = false;
            
            WebsocketClient.ClearSendQueue();

            if (_skipLeaveCallRequest)
            {
                await base.OnDisconnectingAsync(closeMessage);
                return;
            }
            
            using (new TimeLogScope("Sending leave call request", Logs.Info))
            {
                try
                {
                    SendLeaveCallRequest(closeMessage);
                    
                    for (int i = 0; i < 60; i++)
                    {
                        if (SendQueueCount > 0)
                        {
                            await Task.Delay(5);
                        }
                    }
                }
                catch (Exception e)
                {
                    Logs.Warning($"[{LogsPrefix}] Failed to send LeaveCallRequest during disconnect: " + e.Message);
                }
            }

            await base.OnDisconnectingAsync(closeMessage);
        }

        protected override void OnDisposing()
        {
            Logs.WarningIfDebug($"[{LogsPrefix}] Disposing SFU instance");
            _joinEventReceivedCompletionSource?.TrySetCanceled();

            base.OnDisposing();
        }

        private readonly Version _sdkVersion;
        private readonly IApplicationInfo _applicationInfo;

        private string _sessionId;
        private string _subscriberOfferSdp;
        private string _publisherOfferSdp;
        private string _sfuUrl;
        private string _sfuToken;
        private Tracer _tracer;
        private bool _skipLeaveCallRequest;

        private TaskCompletionSource<JoinResponse> _joinEventReceivedCompletionSource;

        private bool TryRejectPendingJoin(Error sfuError)
        {
            if (JoinReceived || _joinEventReceivedCompletionSource == null || sfuError?.Error_ == null)
            {
                return false;
            }

            if (!SfuJoinException.IsJoinErrorCode(sfuError.Error_.Code))
            {
                return false;
            }

            _joinEventReceivedCompletionSource.TrySetException(
                new SfuJoinException(sfuError.Error_.Code, sfuError.Error_.Message, sfuError.ReconnectStrategy));
            return true;
        }

        private void OnHandleJoinResponse(JoinResponse joinResponse)
        {
            ConnectionState = ConnectionState.Connected;

            // Apply the roster before the join task completes. DoJoin can resume inside TrySetResult,
            // and ProcessMessages has not read the next event yet.
            var completion = _joinEventReceivedCompletionSource;
            _joinEventReceivedCompletionSource = null;

            try
            {
                JoinResponse?.Invoke(joinResponse);
            }
            catch (Exception ex)
            {
                JoinReceived = false;
                Logs.Exception(ex);
                completion?.TrySetException(ex);
                return;
            }

            JoinReceived = true;
            completion?.TrySetResult(joinResponse);
        }

#if STREAM_DEBUG_ENABLED
        private bool IsEventSubscribedTo(SfuEvent.EventPayloadOneofCase tag)
        {
            switch (tag)
            {
                case SfuEvent.EventPayloadOneofCase.None:
                    return false;
                case SfuEvent.EventPayloadOneofCase.SubscriberOffer:
                    return SubscriberOffer != null;

                case SfuEvent.EventPayloadOneofCase.PublisherAnswer:
                    return PublisherAnswer != null;

                case SfuEvent.EventPayloadOneofCase.ConnectionQualityChanged:
                    return ConnectionQualityChanged != null;

                case SfuEvent.EventPayloadOneofCase.AudioLevelChanged:
                    return AudioLevelChanged != null;

                case SfuEvent.EventPayloadOneofCase.IceTrickle:
                    return IceTrickle != null;

                case SfuEvent.EventPayloadOneofCase.ChangePublishQuality:
                    return ChangePublishQuality != null;

                case SfuEvent.EventPayloadOneofCase.ParticipantJoined:
                    return ParticipantJoined != null;

                case SfuEvent.EventPayloadOneofCase.ParticipantLeft:
                    return ParticipantLeft != null;

                case SfuEvent.EventPayloadOneofCase.DominantSpeakerChanged:
                    return DominantSpeakerChanged != null;

                case SfuEvent.EventPayloadOneofCase.JoinResponse:
                    return JoinResponse != null;

                case SfuEvent.EventPayloadOneofCase.HealthCheckResponse:
                    return true; // Handled internally

                case SfuEvent.EventPayloadOneofCase.TrackPublished:
                    return TrackPublished != null;

                case SfuEvent.EventPayloadOneofCase.TrackUnpublished:
                    return TrackUnpublished != null;

                case SfuEvent.EventPayloadOneofCase.Error:
                    return Error != null;

                case SfuEvent.EventPayloadOneofCase.CallGrantsUpdated:
                    return CallGrantsUpdated != null;

                case SfuEvent.EventPayloadOneofCase.GoAway:
                    return GoAway != null;

                case SfuEvent.EventPayloadOneofCase.IceRestart:
                    return IceRestart != null;

                case SfuEvent.EventPayloadOneofCase.PinsUpdated:
                    return PinsUpdated != null;
                
                case SfuEvent.EventPayloadOneofCase.CallEnded:
                   return CallEnded != null;
                
                case SfuEvent.EventPayloadOneofCase.ParticipantUpdated:
                    return ParticipantUpdated != null;
                
                case SfuEvent.EventPayloadOneofCase.ParticipantMigrationComplete:
                    return ParticipantMigrationComplete != null;
                
                case SfuEvent.EventPayloadOneofCase.ChangePublishOptions:
                    return ChangePublishOptions != null;

                case SfuEvent.EventPayloadOneofCase.InboundStateNotification:
                    return InboundStateNotification != null;

                default:
                    return false;
            }
        }

        private void DebugLogEvent(SfuEvent sfuEvent)
        {
            if (sfuEvent.EventPayloadCase == SfuEvent.EventPayloadOneofCase.None ||
                sfuEvent.EventPayloadCase == SfuEvent.EventPayloadOneofCase.HealthCheckResponse ||
                !Enum.IsDefined(typeof(SfuEvent.EventPayloadOneofCase), sfuEvent.EventPayloadCase))
            {
                return;
            }

            if (!IsEventSubscribedTo(sfuEvent.EventPayloadCase))
            {
                Logs.Warning($"-----------------------{LogsPrefix} UNHANDLED WS message: " + sfuEvent);
                return;
            }
            
            var decodedMessage = sfuEvent.ToString();
            
            // Ignoring some messages for causing too much noise in logs
            var ignoredMessages = new[] { "health.check", "audioLevelChanged", "connectionQualityChanged", "IceTrickle", "changePublishQuality" };
            if(ignoredMessages.Any(m => decodedMessage.IndexOf(m, StringComparison.OrdinalIgnoreCase) != -1))
            {
                return;
            }

            Logs.Info($"{LogsPrefix} WS message: " + decodedMessage);
        }
#endif
    }
}