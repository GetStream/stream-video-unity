//StreamTodo: duplicated declaration of STREAM_NATIVE_AUDIO (also in RtcSession.cs) easy to get out of sync.

#if (UNITY_ANDROID || UNITY_IOS) && !UNITY_EDITOR
#define STREAM_NATIVE_AUDIO //Defined in multiple files
#endif
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using StreamVideo.Core.BackgroundFilters;
using StreamVideo.Core.Configs;
using StreamVideo.Core.Models;
using StreamVideo.Core.Trace;
using StreamVideo.Core.Utils;
using StreamVideo.Libs.Logs;
using StreamVideo.Libs.Serialization;
using StreamVideo.Libs.Utils;
using StreamVideo.v1.Sfu.Models;
using Unity.WebRTC;

namespace StreamVideo.Core.LowLevelClient
{
    internal interface IPeerConnectionFactory
    {
        PublisherPeerConnection CreatePublisher(
            ILogs logs,
            IEnumerable<ICEServer> iceServers,
            IMediaInputProvider mediaInputProvider,
            IStreamAudioConfig audioConfig,
            PublisherVideoSettings publisherVideoSettings,
            ISfuClient sfuClient,
            Tracer tracer,
            ISerializer serializer,
            BackgroundFilterController backgroundFilterController);

        SubscriberPeerConnection CreateSubscriber(
            ILogs logs,
            IEnumerable<ICEServer> iceServers,
            Tracer tracer,
            ISerializer serializer,
            ISfuClient sfuClient);
    }

    internal sealed class DefaultPeerConnectionFactory : IPeerConnectionFactory
    {
        public static readonly DefaultPeerConnectionFactory Instance = new DefaultPeerConnectionFactory();

        public PublisherPeerConnection CreatePublisher(
            ILogs logs,
            IEnumerable<ICEServer> iceServers,
            IMediaInputProvider mediaInputProvider,
            IStreamAudioConfig audioConfig,
            PublisherVideoSettings publisherVideoSettings,
            ISfuClient sfuClient,
            Tracer tracer,
            ISerializer serializer,
            BackgroundFilterController backgroundFilterController)
            => new PublisherPeerConnection(
                logs,
                iceServers,
                mediaInputProvider,
                audioConfig,
                publisherVideoSettings,
                sfuClient,
                tracer,
                serializer,
                backgroundFilterController);

        public SubscriberPeerConnection CreateSubscriber(
            ILogs logs,
            IEnumerable<ICEServer> iceServers,
            Tracer tracer,
            ISerializer serializer,
            ISfuClient sfuClient)
            => new SubscriberPeerConnection(logs, iceServers, tracer, serializer, sfuClient);
    }

    /// <summary>
    /// Wrapper around WebRTC Peer Connection instance
    /// </summary>
    internal abstract class PeerConnectionBase : IDisposable
    {
        public event Action<MediaStream> StreamAdded;
        public event Action<RTCIceCandidate, StreamPeerType> IceTrickled; //StreamTODO: remove StreamPeerType?

        public event Action Disconnected;
        internal event Action IceFailed;

        //StreamTODO: change to custom delegate
        public event Action<WebsocketReconnectStrategy, string, StreamPeerType> ReconnectionNeeded;

        public virtual RTCSignalingState SignalingState => PeerConnection.SignalingState;

        public virtual RTCPeerConnectionState ConnectionState => PeerConnection.ConnectionState;

        public virtual RTCIceConnectionState IceConnectionState => PeerConnection.IceConnectionState;

        public virtual bool IsHealthy
        {
            get
            {
                var iceState = IceConnectionState;
                if (iceState == RTCIceConnectionState.Closed || iceState == RTCIceConnectionState.Failed)
                {
                    return false;
                }

                var connectionState = ConnectionState;
                if (connectionState == RTCPeerConnectionState.Closed ||
                    connectionState == RTCPeerConnectionState.Failed)
                {
                    return false;
                }

                return true;
            }
        }

        protected PeerConnectionBase(ILogs logs, StreamPeerType peerType, Tracer tracer,
            ISerializer serializer, ISfuClient sfuClient)
        {
            Logs = logs ?? throw new ArgumentNullException(nameof(logs));
            PeerType = peerType;
            Tracer = tracer ?? throw new ArgumentNullException(nameof(tracer));
            Serializer = serializer ?? throw new ArgumentNullException(nameof(serializer));
            SfuClient = sfuClient ?? throw new ArgumentNullException(nameof(sfuClient));
        }

        protected PeerConnectionBase(ILogs logs, StreamPeerType peerType, IEnumerable<ICEServer> iceServers,
            Tracer tracer, ISerializer serializer, ISfuClient sfuClient)
            : this(logs, peerType, tracer, serializer, sfuClient)
        {
            var rtcIceServers = new List<RTCIceServer>();

            foreach (var ice in iceServers)
            {
                rtcIceServers.Add(new RTCIceServer
                {
                    credential = ice.Password,
                    credentialType = RTCIceCredentialType.Password,
                    urls = ice.Urls.ToArray(),
                    username = ice.Username
                });
            }

            var conf = new RTCConfiguration
            {
                iceServers = rtcIceServers.ToArray(),
                iceTransportPolicy = RTCIceTransportPolicy.All,
                bundlePolicy = null,
                iceCandidatePoolSize = null
            };

            PeerConnection = new RTCPeerConnection(ref conf);
            PeerConnection.OnIceCandidate += OnIceCandidate;
            PeerConnection.OnIceConnectionChange += OnIceConnectionChange;
            PeerConnection.OnIceGatheringStateChange += OnIceGatheringStateChange;
            PeerConnection.OnNegotiationNeeded += OnNegotiationNeeded;
            PeerConnection.OnConnectionStateChange += OnConnectionStateChange;
            PeerConnection.OnTrack += OnTrack;

            var sfuHost = sfuClient.SfuHost;
            Tracer?.Trace(PeerConnectionTraceKey.Create, new Dictionary<string, object>
            {
                { "url", sfuHost },
                { "iceServers", iceServers.Select(ice => new Dictionary<string, object>
                    {
                        { "urls", ice.Urls.ToArray() },
                        { "username", ice.Username },
                        // The TURN credential is a secret and is deliberately left out of traces
                    }).ToArray()
                },
                { "iceTransportPolicy", conf.iceTransportPolicy?.ToString().ToLowerInvariant() ?? "all" },
            });
        }

        public virtual Task SetLocalDescriptionAsync(ref RTCSessionDescription offer,
            CancellationToken cancellationToken)
        {
#if STREAM_DEBUG_ENABLED
            Logs.Warning($"[{PeerType}] Set LocalDesc:\n" + offer.sdp);
#endif
            Tracer?.Trace(PeerConnectionTraceKey.SetLocalDescription, offer.sdp);
            return PeerConnection.SetLocalDescriptionAsync(ref offer, cancellationToken);
        }

        public virtual async Task SetRemoteDescriptionAsync(RTCSessionDescription offer, CancellationToken cancellationToken)
        {
            if (string.IsNullOrEmpty(offer.sdp))
            {
                throw new InvalidOperationException("SDP is null or empty");
            }

            Tracer?.Trace(PeerConnectionTraceKey.SetRemoteDescription, offer.sdp);

            await PeerConnection.SetRemoteDescriptionAsync(ref offer, cancellationToken);

#if STREAM_DEBUG_ENABLED
            Logs.Warning(
                $"[{PeerType}] Set RemoteDesc & send pending ICE Candidates: {_pendingIceCandidates.Count}, IsRemoteDescriptionAvailable: {IsRemoteDescriptionAvailable}, offer:\n{offer.sdp}");
#endif
        }

        public virtual void AddPendingIceCandidates()
        {
            foreach (var iceCandidate in _pendingIceCandidates)
            {
                if (!PeerConnection.AddIceCandidate(iceCandidate))
                {
                    Logs.Error($"[{PeerType}] AddIceCandidate failed: {iceCandidate.Print()}");
                }
            }
        }

        public virtual void AddIceCandidate(RTCIceCandidateInit iceCandidateInit)
        {
#if STREAM_DEBUG_ENABLED
            // Logs.Warning(
            //     $"[{PeerType}] Add ICE Candidate, remote available: {IsRemoteDescriptionAvailable}, candidate: {iceCandidateInit.candidate}");
#endif
            Tracer?.Trace(PeerConnectionTraceKey.AddIceCandidate, iceCandidateInit.candidate);

            var iceCandidate = new RTCIceCandidate(iceCandidateInit);
            if (!IsRemoteDescriptionAvailable)
            {
                _pendingIceCandidates.Add(iceCandidate);
                return;
            }

            PeerConnection.AddIceCandidate(iceCandidate);
        }

        public virtual async Task<RTCSessionDescription> CreateOfferAsync(CancellationToken cancellationToken)
        {
            var offer = await PeerConnection.CreateOfferAsync(cancellationToken);
            Tracer?.Trace(PeerConnectionTraceKey.CreateOffer, offer.sdp);
            return offer;
        }

        public virtual async Task<RTCSessionDescription> CreateAnswerAsync(CancellationToken cancellationToken)
        {
            var answer = await PeerConnection.CreateAnswerAsync(cancellationToken);
            Tracer?.Trace(PeerConnectionTraceKey.CreateAnswer, answer.sdp);
            return answer;
        }

        //StreamTODO: perhaps no need to make a native call and just return _videoTransceiver, _audioTransceiver
        public virtual IEnumerable<RTCRtpTransceiver> GetTransceivers() => PeerConnection.GetTransceivers();

        public void Update()
        {
            TryRunScheduledIceRestart();
            OnUpdate();
        }

        public virtual Task<RTCStatsReport> GetStatsReportAsync(CancellationToken cancellationToken)
            => PeerConnection.GetStatsAsync(cancellationToken);

        public void Dispose()
        {
            OnDisposing();

#if STREAM_DEBUG_ENABLED
            Logs.Warning($"Disposing PeerConnection [{PeerType}]");
#endif

            if (PeerConnection != null)
            {
                PeerConnection.OnIceCandidate -= OnIceCandidate;
                PeerConnection.OnIceConnectionChange -= OnIceConnectionChange;
                PeerConnection.OnIceGatheringStateChange -= OnIceGatheringStateChange;
                PeerConnection.OnNegotiationNeeded -= OnNegotiationNeeded;
                PeerConnection.OnConnectionStateChange -= OnConnectionStateChange;
                PeerConnection.OnTrack -= OnTrack;

                Tracer?.Trace(PeerConnectionTraceKey.Close, null);
                PeerConnection.Close();
                PeerConnection.Dispose();
            }

#if STREAM_DEBUG_ENABLED
            Logs.Warning($"Disposed PeerConnection [{PeerType}]");
#endif
        }

        protected RTCPeerConnection PeerConnection { get; }
        protected ILogs Logs { get; }
        protected StreamPeerType PeerType { get; }
        protected ISerializer Serializer { get; }
        protected Tracer Tracer { get; }
        protected ISfuClient SfuClient { get; }

        protected bool IsIceRestarting { get; set; }

        /// <summary>
        /// Set on the peer connection an SFU migration moves away from. Its media keeps flowing until the
        /// migration completes, but it must not signal, because <see cref="SfuClient"/> now targets the new SFU.
        /// </summary>
        internal bool IsDetached { get; private set; }

        public void ResetIceRestart() => IsIceRestarting = false;

        internal virtual void Detach()
        {
            IsDetached = true;
            _scheduledIceRestartTime = null;
        }

        protected virtual void OnDisposing()
        {
        }

        protected virtual void OnUpdate()
        {
        }

        public abstract Task RestartIce();

        // On JS this is intentionally not an async method
        internal async Task TryRestartIce()
        {
            const string errorReason = "restartICE() failed, initiating reconnect";
            
            var sessionVersionAtStart = SfuClient.SessionVersion;
            
            try
            {
                await RestartIce();
            }
            catch (NegotiationException negotiationException)
            {
                Tracer?.Trace(PeerConnectionTraceKey.IceRestartError, negotiationException.Message ?? "unknown");
                
                if (SfuClient.SessionVersion != sessionVersionAtStart)
                {
                    Logs.InfoIfDebug($"[{PeerType}] Ignoring stale ICE restart error - session version changed from {sessionVersionAtStart} to {SfuClient.SessionVersion}");
                    return;
                }
                
                var isSignalLostError = (negotiationException.SfuErrorCode == ErrorCode.ParticipantSignalLost);
                var strategy = isSignalLostError ? WebsocketReconnectStrategy.Fast : WebsocketReconnectStrategy.Rejoin;
                ReconnectionNeeded?.Invoke(strategy, errorReason, PeerType);
            }
            catch (Exception e)
            {
                Tracer?.Trace(PeerConnectionTraceKey.IceRestartError, e.Message ?? "unknown");
                
                if (SfuClient.SessionVersion != sessionVersionAtStart)
                {
                    Logs.InfoIfDebug($"[{PeerType}] Ignoring stale ICE restart error - session version changed from {sessionVersionAtStart} to {SfuClient.SessionVersion}");
                    return;
                }
                
                ReconnectionNeeded?.Invoke(WebsocketReconnectStrategy.Rejoin, errorReason, PeerType);
            }
        }

        protected CancellationToken GetCurrentCancellationTokenOrDefault()
        {
            return default; //StreamTODO: implement, take the token from RtcSession
        }

        private bool IsRemoteDescriptionAvailable
        {
            get
            {
                try
                {
                    // Throws exception if not set
                    return !string.IsNullOrEmpty(PeerConnection.RemoteDescription.sdp);
                }
                catch
                {
                    return false;
                }
            }
        }

        /// <summary>
        /// How long ICE may stay disconnected before it is restarted. Same as the JS client.
        /// </summary>
        internal const float IceRestartDelaySeconds = 2.5f;

        private readonly List<RTCIceCandidate> _pendingIceCandidates = new List<RTCIceCandidate>();
        private float? _scheduledIceRestartTime;

        //StreamTODO: properly handle async
        //Perhaps LogIfFailed() should be in the very start of the call chain
        private void HandleConnectionStateUpdate(RTCIceConnectionState connectionState)
        {
            if (connectionState == RTCIceConnectionState.Connected ||
                connectionState == RTCIceConnectionState.Completed)
            {
                _scheduledIceRestartTime = null;
            }

            if (!CanRestartIceOnStateChange())
            {
                return;
            }

            switch (connectionState)
            {
                case RTCIceConnectionState.Failed:
                    _scheduledIceRestartTime = null;
                    TryRestartIce().LogIfFailed();
                    break;
                case RTCIceConnectionState.Disconnected:
                    // Disconnected often recovers on its own, e.g. during a short network blip.
                    // Keep an already pending deadline so repeated Disconnected events can't postpone the restart.
                    _scheduledIceRestartTime ??= SfuClient.TimeService.Time + IceRestartDelaySeconds;
                    break;
            }
        }

        private bool CanRestartIceOnStateChange()
        {
            if (IsDetached)
            {
                return false;
            }

            if (SfuClient.CallState == CallingState.Reconnecting || SfuClient.CallState == CallingState.Offline)
            {
                return false;
            }

            return !IsIceRestarting;
        }

        private void TryRunScheduledIceRestart()
        {
            if (!_scheduledIceRestartTime.HasValue || SfuClient.TimeService.Time < _scheduledIceRestartTime.Value)
            {
                return;
            }

            _scheduledIceRestartTime = null;

            var iceState = IceConnectionState;
            if (iceState != RTCIceConnectionState.Disconnected && iceState != RTCIceConnectionState.Failed)
            {
                return;
            }

            if (!CanRestartIceOnStateChange())
            {
                return;
            }

            TryRestartIce().LogIfFailed();
        }

        private void OnIceCandidate(RTCIceCandidate candidate)
        {
#if STREAM_DEBUG_ENABLED
            //Logs.Warning(
                //$"[{PeerType}] OnIceCandidate: {(candidate == null ? "null (gathering complete)" : candidate.ToString())}");
#endif

            if (candidate == null)
            {
                Tracer?.Trace(PeerConnectionTraceKey.OnIceCandidate);
                return;
            }

            Tracer?.Trace(PeerConnectionTraceKey.OnIceCandidate, new Dictionary<string, object>
            {
                { "candidate", candidate.Candidate },
                { "sdpMid", candidate.SdpMid },
                { "sdpMLineIndex", candidate.SdpMLineIndex },
                { "usernameFragment", candidate.UserNameFragment }
            });
            IceTrickled?.Invoke(candidate, PeerType);
        }

        protected void OnConnectionStateChange(RTCPeerConnectionState state)
        {
#if STREAM_DEBUG_ENABLED
            Logs.Warning($"[{PeerType}] OnConnectionStateChange to: {state}");
#endif
            Tracer?.Trace(PeerConnectionTraceKey.OnConnectionStateChange, state.ToString());


            //StreamTODO: probably remove this after reconnection flow is completed.
            // We don't want SDK integrator trying to reconnect on his own
            // Then again, if he wants to know the state change it should be possible
            // So perhaps a global stateChanged event
            if (state == RTCPeerConnectionState.Disconnected || state == RTCPeerConnectionState.Failed)
            {
                Disconnected?.Invoke();
            }

            // Failed state means we need a new PC. It's not possible to recover
            if (state == RTCPeerConnectionState.Failed)
            {
                ReconnectionNeeded?.Invoke(WebsocketReconnectStrategy.Rejoin, "Connection failed", PeerType);
                return;
            }

            HandleConnectionStateUpdate(ToIceState(state));

            return;

            RTCIceConnectionState ToIceState(RTCPeerConnectionState connectionState)
            {
                switch (connectionState)
                {
                    case RTCPeerConnectionState.New: return RTCIceConnectionState.New;
                    case RTCPeerConnectionState.Connecting: return RTCIceConnectionState.Checking;
                    case RTCPeerConnectionState.Connected: return RTCIceConnectionState.Connected;
                    case RTCPeerConnectionState.Disconnected: return RTCIceConnectionState.Disconnected;
                    case RTCPeerConnectionState.Failed: return RTCIceConnectionState.Failed;
                    case RTCPeerConnectionState.Closed: return RTCIceConnectionState.Closed;
                    default:
                        throw new ArgumentOutOfRangeException(nameof(connectionState), connectionState, null);
                }
            }
        }

        protected void OnIceConnectionChange(RTCIceConnectionState state)
        {
#if STREAM_DEBUG_ENABLED
            Logs.Warning($"[{PeerType}] OnIceConnectionChange to: " + state);
#endif
            Tracer?.Trace(PeerConnectionTraceKey.OnIceConnectionStateChange, state.ToString());

            if (!IsDetached && (state == RTCIceConnectionState.Failed || state == RTCIceConnectionState.Closed))
            {
                IceFailed?.Invoke();
            }
            HandleConnectionStateUpdate(state);
        }

        private void OnIceGatheringStateChange(RTCIceGatheringState state)
        {
#if STREAM_DEBUG_ENABLED
            //Logs.Warning($"[{PeerType}] OnIceGatheringStateChange to: " + state);
#endif
            Tracer?.Trace(PeerConnectionTraceKey.OnIceGatheringStateChange, state.ToString());
        }

        private void OnNegotiationNeeded()
        {
            Tracer?.Trace(PeerConnectionTraceKey.OnNegotiationNeeded, null);
        }

        internal RTCRtpReceiver TryGetVideoReceiver(VideoStreamTrack track)
        {
            if (track == null)
            {
                return null;
            }

            return _videoReceivers.TryGetValue(track, out var receiver) ? receiver : null;
        }

        private readonly ConditionalWeakTable<VideoStreamTrack, RTCRtpReceiver> _videoReceivers =
            new ConditionalWeakTable<VideoStreamTrack, RTCRtpReceiver>();

        private void OnTrack(RTCTrackEvent trackEvent)
        {
            try
            {
#if STREAM_DEBUG_ENABLED
                Logs.Warning($"[{PeerType}] OnTrack {trackEvent.Track.GetType().Name}, Id: {trackEvent.Track.Id}");
#endif

                if (trackEvent.Track is VideoStreamTrack receivedVideoTrack && trackEvent.Receiver != null)
                {
                    _videoReceivers.Remove(receivedVideoTrack);
                    _videoReceivers.Add(receivedVideoTrack, trackEvent.Receiver);
                }

                var trackType = trackEvent.Track is AudioStreamTrack ? "audio" : "video";
                var trackId = trackEvent.Track.Id;
                var streamIds = trackEvent.Streams != null && trackEvent.Streams.Any()
                    ? string.Join(",", trackEvent.Streams.Select(s => s.Id))
                    : "";
                var isEnabled = trackEvent.Track.Enabled;

                if (!string.IsNullOrEmpty(streamIds))
                {
                    Tracer?.Trace(PeerConnectionTraceKey.OnTrack, $"{trackType}:{trackId} {streamIds}");
                }
                else
                {
                    Tracer?.Trace(PeerConnectionTraceKey.OnTrack, $"{trackType}:{trackId}");
                }

                foreach (var stream in trackEvent.Streams)
                {
                    StreamAdded?.Invoke(stream);

                    //StreamTodo: taken from android sdk, check why this is needed
                    foreach (var audioTrack in stream.GetAudioTracks())
                    {
                        audioTrack.Enabled = true;
                    }
                }
            }
            catch (InvalidOperationException e)
            {
                Logs.Warning($"[{PeerType}] OnTrack failed, likely a stale track from a previous session: {e.Message}");
            }
        }
    }
}