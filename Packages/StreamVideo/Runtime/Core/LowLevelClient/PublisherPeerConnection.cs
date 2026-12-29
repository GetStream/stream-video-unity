#if (UNITY_ANDROID || UNITY_IOS) && !UNITY_EDITOR
#define STREAM_NATIVE_AUDIO //Defined in multiple files
#endif
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using StreamVideo.Core.BackgroundFilters;
using StreamVideo.Core.Configs;
using StreamVideo.Core.Models;
using StreamVideo.Core.Models.Sfu;
using StreamVideo.Core.Sfu;
using StreamVideo.Core.Trace;
using StreamVideo.Core.Utils;
using StreamVideo.Libs.Logs;
using StreamVideo.Libs.Serialization;
using StreamVideo.Libs.Utils;
using StreamVideo.v1.Sfu.Models;
using StreamVideo.v1.Sfu.Signal;
using SfuEvents = StreamVideo.v1.Sfu.Events;
using Unity.WebRTC;
using UnityEngine;
using TrackType = StreamVideo.v1.Sfu.Models.TrackType;

namespace StreamVideo.Core.LowLevelClient
{
    internal class PublisherPeerConnection : PeerConnectionBase
    {
        public event Action<VideoStreamTrack> PublisherVideoTrackChanged;
        public event Action<AudioStreamTrack> PublisherAudioTrackChanged;
        internal event Action NegotiationCompleted;

        public const ulong MaxPublishAudioBitrate = 500_000;
        public const ulong MaxPublishVideoBitrate = 1_200_000;

        public const ulong FullPublishVideoBitrate = 1_200_000;
        public const ulong HalfPublishVideoBitrate = MaxPublishVideoBitrate / 2;
        public const ulong QuarterPublishVideoBitrate = MaxPublishVideoBitrate / 4;
        public const ulong FullPublishScreenShareBitrate = 3_000_000;

        public MediaStream PublisherVideoMediaStream { get; private set; }
        public MediaStream PublisherAudioMediaStream { get; private set; }

        public AudioStreamTrack PublisherAudioTrack
        {
            get => _publisherAudioTrack;
            private set
            {
                if (_publisherAudioTrack == value)
                {
                    return;
                }

                SavePublishedTrackOrder(TrackType.Audio);

                _publisherAudioTrack = value;
                PublisherAudioTrackChanged?.Invoke(_publisherAudioTrack);
            }
        }

        public VideoStreamTrack PublisherVideoTrack
        {
            get => _publisherVideoTrack;
            private set
            {
                if (_publisherVideoTrack == value)
                {
                    return;
                }

                SavePublishedTrackOrder(TrackType.Video);

                _publisherVideoTrack = value;
                PublisherVideoTrackChanged?.Invoke(_publisherVideoTrack);
            }
        }

        public RTCRtpSender VideoSender { get; private set; }

        public RTCRtpSender ScreenShareSender { get; private set; }

        public MediaStream PublisherScreenShareMediaStream { get; private set; }

        public VideoStreamTrack PublisherScreenShareTrack { get; private set; }

        /// <summary>
        /// Counts quality updates routed to the camera sender. Tests read this when no native sender exists.
        /// </summary>
        internal int CameraQualityRequestCount { get; private set; }

        /// <summary>
        /// Counts quality updates routed to the screenshare sender.
        /// </summary>
        internal int ScreenShareQualityRequestCount { get; private set; }

        /// <summary>
        /// Returns the SFU track type for a given WebRTC track identifier, or null if not recognized.
        /// </summary>
        public TrackType? GetTrackTypeForIdentifier(string trackIdentifier)
        {
            if (PublisherVideoTrack != null && PublisherVideoTrack.Id == trackIdentifier)
                return TrackType.Video;
            if (PublisherScreenShareTrack != null && PublisherScreenShareTrack.Id == trackIdentifier)
                return TrackType.ScreenShare;
            if (PublisherAudioTrack != null && PublisherAudioTrack.Id == trackIdentifier)
                return TrackType.Audio;
            return null;
        }

        public virtual IEnumerable<TrackType> PublishedTrackOrder => _publishedTrackOrder;

        // Full: 704×576  -> half: 352×288 -> quarter: 176×144 <- We want the smallest resolution to be above 96x96
        public static VideoResolution MinimumSafeTargetResolution => new VideoResolution(704, 576);

        /// <summary>
        /// Upright frame read by the encoder, or null before a fresh, orientation-settled frame
        /// has been blitted for the active camera. Replaced when its size changes, so read it again every frame.
        /// </summary>
        public RenderTexture PublishedVideoTexture => _hasValidPublishedVideoFrame ? _publisherVideoTrackTexture : null;

        internal WebCamOrientationGate OrientationGate => _orientationGate;

        internal bool HasValidPublishedVideoFrame => _hasValidPublishedVideoFrame;

        internal int AppliedPublisherVideoRotation => _publisherVideoRotation;

        internal bool AppliedPublisherVideoVerticallyMirrored => _publisherVideoVerticallyMirrored;

        internal bool IsAwaitingPublishedVideoFrame
            => !_hasValidPublishedVideoFrame
               && !_orientationGate.IsSettled
               && _publisherVideoTrackTexture != null
               && _publisherVideoTrack != null
               && _publisherVideoTrack.Enabled;

        /// <summary>
        /// Marks the published video texture as awaiting a fresh, orientation-settled camera frame.
        /// Keeps the track alive while clearing any previously published pixels so neither the encoder
        /// nor <see cref="PublishedVideoTexture"/> exposes stale or transitional-orientation frames.
        /// </summary>
        internal void InvalidateVideoOrientation()
        {
            var hadValidFrame = _hasValidPublishedVideoFrame;
            _hasValidPublishedVideoFrame = false;
            _orientationGate.Reset(ignoreNextUpdate: true);
            if (hadValidFrame)
            {
                ClearRenderTextureToBlack(_publisherVideoTrackTexture);
            }
        }

        internal void SeedPublishedVideoFrameForTests(RenderTexture texture, int rotation = 0,
            bool verticallyMirrored = false)
        {
            _publisherVideoTrackTexture = texture;
            _hasValidPublishedVideoFrame = texture != null;
            _publisherVideoRotation = rotation;
            _publisherVideoVerticallyMirrored = verticallyMirrored;
        }

        public PublisherPeerConnection(ILogs logs, IEnumerable<ICEServer> iceServers,
            IMediaInputProvider mediaInputProvider, StreamAudioConfig audioConfig,
            PublisherVideoSettings publisherVideoSettings, ISfuClient sfuClient, Tracer tracer, ISerializer serializer,
            BackgroundFilterController backgroundFilterController = null)
            : base(logs, StreamPeerType.Publisher, iceServers, tracer, serializer, sfuClient)
        {
            _mediaInputProvider = mediaInputProvider ?? throw new ArgumentNullException(nameof(mediaInputProvider));
            _audioConfig = (audioConfig ?? throw new ArgumentNullException(nameof(audioConfig))).Clone();
            _publisherVideoSettings = publisherVideoSettings ??
                                      throw new ArgumentNullException(nameof(publisherVideoSettings));
            _backgroundFilterController = backgroundFilterController;

            _mediaInputProvider.AudioInputChanged += OnAudioInputChanged;
            _mediaInputProvider.VideoSceneInputChanged += OnVideoSceneInputChanged;
            _mediaInputProvider.VideoInputChanged += OnVideoInputChanged;

            _mediaInputProvider.PublisherAudioTrackIsEnabledChanged += OnPublisherAudioTrackIsEnabledChanged;
            _mediaInputProvider.PublisherVideoTrackIsEnabledChanged += OnPublisherVideoTrackIsEnabledChanged;
        }

        protected PublisherPeerConnection(ILogs logs, IMediaInputProvider mediaInputProvider,
            StreamAudioConfig audioConfig, PublisherVideoSettings publisherVideoSettings,
            ISfuClient sfuClient, Tracer tracer, ISerializer serializer,
            BackgroundFilterController backgroundFilterController = null)
            : base(logs, StreamPeerType.Publisher, tracer, serializer, sfuClient)
        {
            _mediaInputProvider = mediaInputProvider ?? throw new ArgumentNullException(nameof(mediaInputProvider));
            _audioConfig = (audioConfig ?? throw new ArgumentNullException(nameof(audioConfig))).Clone();
            _publisherVideoSettings = publisherVideoSettings ??
                                      throw new ArgumentNullException(nameof(publisherVideoSettings));
            _backgroundFilterController = backgroundFilterController;

            _mediaInputProvider.AudioInputChanged += OnAudioInputChanged;
            _mediaInputProvider.VideoSceneInputChanged += OnVideoSceneInputChanged;
            _mediaInputProvider.VideoInputChanged += OnVideoInputChanged;

            _mediaInputProvider.PublisherAudioTrackIsEnabledChanged += OnPublisherAudioTrackIsEnabledChanged;
            _mediaInputProvider.PublisherVideoTrackIsEnabledChanged += OnPublisherVideoTrackIsEnabledChanged;
        }

        public PublisherVideoSettings GetLatestVideoSettings()
        {
            if (_publisherVideoSettings == null)
            {
                throw new ArgumentNullException(
                    $"{nameof(_publisherVideoSettings)} is null in {nameof(GetLatestVideoSettings)}");
            }

            _publisherVideoSettings.FrameRate = PublisherTargetFrameRate;
            return _publisherVideoSettings;
        }

        /// <summary>
        /// Init publisher track in a separate method so that RtcSession can subscribe to events before creating tracks
        /// </summary>
        public virtual async Task InitPublisherTracksAsync()
        {
            // Create both transceivers WITHOUT individual negotiations to avoid concurrent negotiate calls
            // which would cause "m-lines order mismatch" errors
            ReplacePublisherAudioTrack(negotiate: false);
            ReplacePublisherVideoTrack(negotiate: false);

            // Only negotiate if at least one transceiver was created
            // Otherwise, SFU rejects the empty SetPublisher request with RequestValidationFailed
            if (_audioTransceiver != null || _videoTransceiver != null)
            {
                await Negotiate();
            }
            
            // StreamTodo: VideoSceneInput is not handled
        }

        /// <summary>
        /// Creates the requested audio and video tracks that the publisher does not have, then negotiates once.
        /// An existing track is kept and does not cause a negotiation.
        /// </summary>
        /// <returns>True when at least one track was created.</returns>
        internal virtual bool TryCreateMissingTracks(bool audio, bool video)
        {
            if (PeerConnection == null)
            {
                return false;
            }

            var createAudio = audio && PublisherAudioTrack == null && _mediaInputProvider.AudioInput != null;
            var createVideo = video && PublisherVideoTrack == null && _mediaInputProvider.VideoInput != null;
            if (!createAudio && !createVideo)
            {
                return false;
            }

            Logs.WarningIfDebug(
                $"[{PeerType}] Creating missing publisher tracks, audio: {createAudio}, video: {createVideo}");

            try
            {
                if (createAudio)
                {
                    ReplacePublisherAudioTrack(negotiate: false);
                }

                if (createVideo)
                {
                    ReplacePublisherVideoTrack(negotiate: false);
                }
            }
            finally
            {
                // A later call skips a track that exists, so a track created before a failure is announced here
                Negotiate().LogIfFailed();
            }

            return true;
        }

        protected override void OnUpdate()
        {
            base.OnUpdate();

            //StreamTodo: investigate if this Blit is necessary
            // One reason was to easy control target resolution -> we don't accept every target resolution because small res can crash Android video encoder
            // We should check if WebCamTexture allows setting any resolution
            if (_publisherVideoTrackTexture != null && _mediaInputProvider.VideoInput != null)
            {
                BlitPublisherVideoFrame();

#if STREAM_DEBUG_ENABLED && STREAM_LOG_BG_FILTER
                LogPublisherOrientation();
#endif
            }

            if (_publisherScreenShareTexture != null && _screenShareSource != null)
            {
                if (_publisherScreenShareTexture.width != _screenShareSource.width
                    || _publisherScreenShareTexture.height != _screenShareSource.height)
                {
                    _screenShareWidth = _screenShareSource.width;
                    _screenShareHeight = _screenShareSource.height;
                    EnsureScreenShareTexture();
                }

                Graphics.Blit(_screenShareSource, _publisherScreenShareTexture);
            }
            
            if (_negotiateRequested && !_isNegotiating)
            {
                var iceRestart = _negotiateRequestedWithIceRestart;
                _negotiateRequested = false;
                _negotiateRequestedWithIceRestart = false;
                Negotiate(iceRestart).LogIfFailed();
            }
        }

        internal override void Detach()
        {
            base.Detach();
            UnsubscribeFromMediaInputs();
        }

        /// <summary>
        /// Keeps sending camera frames while detached. Nothing else runs, so the publisher cannot negotiate.
        /// The background filter keeps per-frame state for the active publisher, so with a filter on, the
        /// detached publisher keeps its last filtered frame instead.
        /// </summary>
        internal void UpdateDetached()
        {
            if (!IsDetached || _publisherVideoTrackTexture == null || _mediaInputProvider.VideoInput == null)
            {
                return;
            }

            if (_backgroundFilterController != null && _backgroundFilterController.ActiveFilter != null)
            {
                return;
            }

            BlitPublisherVideoFrame();
        }

        private void BlitPublisherVideoFrame()
        {
            var videoInput = _mediaInputProvider.VideoInput;
            if (!_mediaInputProvider.PublisherVideoTrackIsEnabled
                || (_publisherVideoTrack != null && !_publisherVideoTrack.Enabled)
                || videoInput == null
                || !videoInput.isPlaying)
            {
                InvalidateVideoOrientation();
                return;
            }

            // Wait until the camera delivers fresh, orientation-settled frames before resizing or blitting,
            // so neither remote receivers nor local preview see a transient mirrored or wrong-orientation frame.
            if (!UpdatePublisherVideoOrientation())
            {
                return;
            }

            var target = PublisherTargetResolution;
            if (_publisherVideoTrackTexture.width != (int)target.Width
                || _publisherVideoTrackTexture.height != (int)target.Height)
            {
                ResizePublisherVideoTrackTexture();
            }

            var isUprightPassActive = IsPublisherVideoUprightPassActive;
            var cameraSpaceTarget = isUprightPassActive
                ? _videoRotator.GetCameraSpaceTexture(_publisherVideoTrackTexture, _publisherVideoRotation)
                : _publisherVideoTrackTexture;
            if (cameraSpaceTarget == null)
            {
                return;
            }

            if (_backgroundFilterController != null && _backgroundFilterController.ActiveFilter != null)
            {
                _backgroundFilterController.Composite(videoInput, cameraSpaceTarget);
            }
            else
            {
                Graphics.Blit(videoInput, cameraSpaceTarget);
            }

            if (isUprightPassActive)
            {
                if (!_videoRotator.TryRotate(cameraSpaceTarget, _publisherVideoTrackTexture, _publisherVideoRotation,
                        _publisherVideoVerticallyMirrored))
                {
                    return;
                }
            }

            _hasValidPublishedVideoFrame = true;
        }

        /// <summary>
        /// Advances the camera orientation gate and applies the settled rotation and mirror state.
        /// Returns false while the camera is stopped, warming up, or its orientation has not yet settled.
        /// </summary>
        private bool UpdatePublisherVideoOrientation()
        {
            var videoInput = _mediaInputProvider.VideoInput;
            if (videoInput == null)
            {
                return false;
            }

            var snapshot = PublisherVideoRotator.CaptureSnapshot(videoInput);
            if (!_orientationGate.TryObserve(videoInput, snapshot, out var rotation, out var verticallyMirrored))
            {
                return false;
            }

            ApplyPublisherVideoOrientation(rotation, verticallyMirrored);
            return true;
        }

        private void ApplyPublisherVideoOrientation(int rotation, bool verticallyMirrored)
        {
            if ((rotation != 0 || verticallyMirrored) && !_videoRotator.IsSupported)
            {
                if (!_videoRotationUnsupportedLogged)
                {
                    _videoRotationUnsupportedLogged = true;
                    Logs.Error(
                        $"Shader `{PublisherVideoRotator.ShaderName}` is not available. Video is published in the camera sensor orientation and may appear rotated to other participants.");
                }

                rotation = 0;
                verticallyMirrored = false;
            }

            _publisherVideoRotation = rotation;
            _publisherVideoVerticallyMirrored = verticallyMirrored;
        }

        /// <summary>
        /// Recreates the texture with <see cref="PublisherTargetResolution"/>. The track and RTCRtpSender are kept and
        /// only the source texture is replaced.
        /// </summary>
        private void ResizePublisherVideoTrackTexture()
        {
            _hasValidPublishedVideoFrame = false;
            var previousTexture = _publisherVideoTrackTexture;
            _publisherVideoTrackTexture = CreatePublisherVideoTrackTexture();
            PublisherVideoTrack?.ReplaceSourceTexture(_publisherVideoTrackTexture);
            DestroyRenderTexture(previousTexture);

            Logs.InfoIfDebug(
                $"[{PeerType}] Resized publisher video to {_publisherVideoTrackTexture.width}x{_publisherVideoTrackTexture.height}, rotation: {_publisherVideoRotation}");

            // SetPublisher is the only request that carries the layer dimensions announced to the SFU
            // Joining covers a resize after the initial negotiation completed but before the state became Joined
            if (PublisherVideoTrack != null && (_isNegotiating || SfuClient.CallState == CallingState.Joined ||
                                                SfuClient.CallState == CallingState.Joining))
            {
                _negotiateRequested = true;
            }
        }

        public override Task RestartIce()
        {
            Logs.InfoIfDebug($"[{PeerType}] Restarting ICE connection");
            
            // The JS client ignores the RestartIce if SignalingState == RTCSignalingState.HaveLocalOffer
            // But rollback doesn't work in Unity's webrtc package, so we skip the rollback and allow ICE restart despite HaveLocalOffer state
            if (IsIceRestarting)
            {
                Logs.InfoIfDebug($"[{PeerType}] ICE restart is already in progress");
                return Task.CompletedTask;
            }
            
            if (SfuClient.CallState == CallingState.Reconnecting || SfuClient.CallState == CallingState.Joining)
            {
                Logs.InfoIfDebug($"[{PeerType}] Skipping ICE restart because CallState is {SfuClient.CallState}");
                return Task.CompletedTask;
            }

            return Negotiate(iceRestart: true);
        }

        /// <summary>
        /// Apply quality changes requested by the SFU. Enables/disables simulcast layers and updates
        /// encoding parameters (bitrate, framerate, resolution scale) to match current subscriber demands.
        /// </summary>
        public virtual void ChangePublishQuality(SfuEvents.VideoSender videoSenderSettings)
        {
            if (!TrySelectPublishQualityTarget(videoSenderSettings.TrackType, out var isScreenShare))
            {
                Logs.WarningIfDebug(
                    $"[{PeerType}] ChangePublishQuality: Ignoring track type: {videoSenderSettings.TrackType}");
                return;
            }

            if (isScreenShare)
            {
                ScreenShareQualityRequestCount++;
                if (ScreenShareSender != null && Logs != null && videoSenderSettings.Layers != null)
                {
                    PublishQualityDebugLogger.LogSfuRequest(Logs, PeerType.ToString(), videoSenderSettings);
                }
                // Align with Stream's native SDKs (e.g. Swift): screen share publishes a single
                // full-resolution layer and stays active/unscaled rather than letting SFU layer
                // selection drop it to a blurry half/quarter layer for small subscriber viewports.
                return;
            }

            CameraQualityRequestCount++;
            var sender = VideoSender;

            if (sender == null)
            {
                Logs.WarningIfDebug($"[{PeerType}] ChangePublishQuality: sender null, skip");
                return;
            }

            var parameters = sender.GetParameters();
            if (parameters.encodings == null || parameters.encodings.Length == 0)
            {
                Logs.WarningIfDebug($"[{PeerType}] ChangePublishQuality: No encodings on sender");
                return;
            }

            PublishQualityDebugLogger.LogSfuRequest(Logs, PeerType.ToString(), videoSenderSettings);
            PublishQualityDebugLogger.LogStateBefore(Logs, PeerType.ToString(), parameters);

            var changed = false;

            foreach (var encoding in parameters.encodings)
            {
                var rid = string.IsNullOrEmpty(encoding.rid) ? "f" : encoding.rid;

                SfuEvents.VideoLayerSetting matchingLayer = null;
                foreach (var layer in videoSenderSettings.Layers)
                {
                    if (layer.Name == rid)
                    {
                        matchingLayer = layer;
                        break;
                    }
                }

                var shouldBeActive = matchingLayer?.Active ?? false;
                if (encoding.active != shouldBeActive)
                {
                    encoding.active = shouldBeActive;
                    changed = true;
                }

                if (matchingLayer == null || !matchingLayer.Active)
                {
                    continue;
                }

                if (matchingLayer.MaxBitrate > 0 && encoding.maxBitrate != (ulong)matchingLayer.MaxBitrate)
                {
                    encoding.maxBitrate = (ulong)matchingLayer.MaxBitrate;
                    changed = true;
                }

                if (matchingLayer.ScaleResolutionDownBy >= 1f)
                {
                    var targetScale = (double)matchingLayer.ScaleResolutionDownBy;
                    if (encoding.scaleResolutionDownBy == null
                        || Math.Abs(encoding.scaleResolutionDownBy.Value - targetScale) > 0.001)
                    {
                        encoding.scaleResolutionDownBy = targetScale;
                        changed = true;
                    }
                }

                if (matchingLayer.MaxFramerate > 0 && encoding.maxFramerate != matchingLayer.MaxFramerate)
                {
                    encoding.maxFramerate = matchingLayer.MaxFramerate;
                    changed = true;
                }
            }

            if (!changed)
            {
                Logs.InfoIfDebug($"[{PeerType}] ChangePublishQuality: No changes needed");
                return;
            }

            var error = sender.SetParameters(parameters);
            if (error.errorType != RTCErrorType.None)
            {
                Logs.Error($"[{PeerType}] ChangePublishQuality: SetParameters FAILED: {error.errorType}");
            }
            else
            {
                PublishQualityDebugLogger.LogStateAfter(Logs, PeerType.ToString(), parameters);
            }
        }

        private async Task Negotiate(bool iceRestart = false)
        {
            if (IsDetached)
            {
                Logs.WarningIfDebug($"[{PeerType}][Negotiate] Skipped because the publisher is detached");
                return;
            }

            if (_isNegotiating)
            {
                _negotiateRequested = true;
                _negotiateRequestedWithIceRestart = _negotiateRequestedWithIceRestart || iceRestart;
                Logs.WarningIfDebug($"[{PeerType}][Negotiate] Already negotiating — flagged for re-negotiate after current one completes (iceRestart: {iceRestart})");
                return;
            }
            
            _isNegotiating = true;
            _negotiateRequested = false;
            _negotiateRequestedWithIceRestart = false;
            
            Logs.WarningIfDebug($"[{PeerType}][Negotiate] Started. Call state: {SfuClient.CallState}, Is PC Healthy: {IsHealthy}, PC Connection State: {PeerConnection.ConnectionState}, ICE conn state: {PeerConnection.IceConnectionState}");
            var sessionVersionAtStart = SfuClient.SessionVersion;
            
            try
            {
                var options = new RTCOfferAnswerOptions
                {
                    iceRestart = iceRestart
                };

                IsIceRestarting = iceRestart;

                // 1. Create offer
                var offer = await PeerConnection.CreateOfferAsync(ref options, GetCurrentCancellationTokenOrDefault());

                // 2. Set local description
                await PeerConnection.SetLocalDescriptionAsync(ref offer, GetCurrentCancellationTokenOrDefault());

                if (IsDetached || SfuClient.SessionVersion != sessionVersionAtStart)
                {
                    Logs.InfoIfDebug(
                        $"[{PeerType}][Negotiate] Aborted before SetPublisher - detached ({IsDetached}) or session version changed from {sessionVersionAtStart} to {SfuClient.SessionVersion}");
                    return;
                }

                var tracks = GetAnnouncedTracks(offer.sdp);
                var request = new SetPublisherRequest
                {
                    Sdp = offer.sdp,
                    SessionId = SfuClient.SessionId.ToString(),
                };
                request.Tracks.AddRange(tracks);

                var serializedRequest = "Only available in debug mode";
#if STREAM_DEBUG_ENABLED
                serializedRequest = Serializer.Serialize(request);
                Logs.Warning(
                    $"[{PeerType}][Negotiate] SetPublisherRequest (Tracks: {tracks.Count()}, SessionID: {SfuClient.SessionId}):\n{serializedRequest}");
#endif

                //StreamTODO: add cancellation token support
                // 3. Send SetPublisher request to get the SFU SDP answer
                var result = await SfuClient.RpcCallAsync(request, GeneratedAPI.SetPublisher,
                    nameof(GeneratedAPI.SetPublisher),
                    GetCurrentCancellationTokenOrDefault(), response => response.Error);

                // Check if session changed during the RPC call - if so, result is stale
                if (IsDetached || SfuClient.SessionVersion != sessionVersionAtStart)
                {
                    Logs.InfoIfDebug(
                        $"[{PeerType}][Negotiate] Negotiate result is stale - detached ({IsDetached}) or session version changed from {sessionVersionAtStart} to {SfuClient.SessionVersion}");
                    return;
                }

#if STREAM_DEBUG_ENABLED
                Logs.Warning($"[{PeerType}][Negotiate] RemoteDesc (SDP Answer):\n{result.Sdp}");
#endif

                if (result.Error != null)
                {
                    Tracer?.Trace(PeerConnectionTraceKey.NegotiateErrorSetPublisher,
                        $"{result.Error.Code}: {result.Error.Message}");
                    throw new NegotiationException(result.Error.Code,
                        $"{nameof(GeneratedAPI.SetPublisher)} request failed with: {result.Error.Code}, {result.Error.Message}.\nRequest:\n{serializedRequest}");
                }

                try
                {
                    // 4. Set remote description
                    await SetRemoteDescriptionAsync(new RTCSessionDescription()
                    {
                        type = RTCSdpType.Answer,
                        sdp = result.Sdp
                    }, GetCurrentCancellationTokenOrDefault());

                    AddPendingIceCandidates();
                }
                catch (Exception e)
                {
                    Tracer?.Trace(PeerConnectionTraceKey.NegotiateErrorSetRemoteDescription,
                        e.Message ?? "unknown");
                    throw;
                }
            }
            catch (Exception e)
            {
                if (SfuClient.SessionVersion != sessionVersionAtStart)
                {
                    Logs.InfoIfDebug(
                        $"[{PeerType}][Negotiate] Ignoring stale negotiate error - session version changed from {sessionVersionAtStart} to {SfuClient.SessionVersion}");
                    return;
                }

                Logs.ExceptionIfDebug(e);

                // Negotiation failed, rollback to the previous state
                if (SignalingState == RTCSignalingState.HaveLocalOffer)
                {
                    //StreamTODO: JS client does below but in Unity webrtc, SetLocalDescriptionAsync throws if sdp is null/empty 
                    // var rollbackDesc = new RTCSessionDescription
                    // {
                    //     type = RTCSdpType.Rollback
                    // };
                    // await PeerConnection.SetLocalDescriptionAsync(ref rollbackDesc,
                    //     GetCurrentCancellationTokenOrDefault());
                }

                throw;
            }
            finally
            {
                IsIceRestarting = false;
                _isNegotiating = false;
                Logs.WarningIfDebug($"[{PeerType}][Negotiate] Ended");
            }

            AddTrickledIceCandidates();

            if (!IsDetached && SfuClient.SessionVersion == sessionVersionAtStart)
            {
                NegotiationCompleted?.Invoke();
            }
        }

        private void AddTrickledIceCandidates()
        {
            //StreamTODO: in JS this subscribes to ICE trickle. Figure out if our way is correct
        }

        private IEnumerable<TrackInfo> GetAnnouncedTracks(string sdp)
        {
            foreach (var transceiver in GetKnownTransceivers())
            {
                if (transceiver.Sender?.Track == null)
                {
                    var isSenderNull = transceiver.Sender == null;
                    Logs.ErrorIfDebug(
                        $"GetAnnouncedTracks skipped transceiver because track is empty. isSenderNull {isSenderNull}");
                    continue;
                }

                var trackInfo = GenerateTrackInfo(transceiver, sdp);
                if (trackInfo != null)
                {
                    yield return trackInfo;
                }
            }
        }
        
        private IEnumerable<RTCRtpTransceiver> GetKnownTransceivers()
        {
            // Return in published order to maintain m-line ordering
            foreach (var trackType in _publishedTrackOrder)
            {
                switch (trackType)
                {
                    case TrackType.Audio when _audioTransceiver != null:
                        yield return _audioTransceiver;
                        break;
                    case TrackType.Video when _videoTransceiver != null:
                        yield return _videoTransceiver;
                        break;
                    case TrackType.ScreenShare when _screenShareTransceiver != null
                        && PublisherScreenShareTrack != null
                        && PublisherScreenShareTrack.Enabled:
                        yield return _screenShareTransceiver;
                        break;
                }
            }
            
            //StreamTODO: this should not happen, add log
            if (_publishedTrackOrder.Count == 0)
            {
                if (_audioTransceiver != null) yield return _audioTransceiver;
                if (_videoTransceiver != null) yield return _videoTransceiver;
                if (_screenShareTransceiver != null && PublisherScreenShareTrack != null &&
                    PublisherScreenShareTrack.Enabled)
                {
                    yield return _screenShareTransceiver;
                }
            }
        }

        /// <summary>
        /// Returns the list of published tracks for the reconnect flow
        /// </summary>
        public virtual IEnumerable<TrackInfo> GetAnnouncedTracksForReconnect()
        {
            string sdp;
            try
            {
                // Throws exception if SDP was not set
                sdp = PeerConnection?.LocalDescription.sdp;
            }
            catch
            {
#if STREAM_DEBUG_ENABLED
                Logs.WarningIfDebug("GetAnnouncedTracksForReconnect - SDP was NULL");
#endif
                yield break;
            }

            //StreamTODO: skip tracks stopped due to a codec switch
            foreach (var t in GetAnnouncedTracks(sdp))
            {
                yield return t;
            }
        }

        private TrackInfo GenerateTrackInfo(RTCRtpTransceiver transceiver, string sdp)
        {
            var track = transceiver.Sender.Track;
            if (track == null)
            {
#if STREAM_DEBUG_ENABLED
                var sb = new System.Text.StringBuilder();
                sb.AppendLine("Error: Track was NULL. Transceiver dump:");
                sb.AppendLine(DebugObjectPrinter.PrintObject(transceiver));
                sb.AppendLine("SDP:");
                sb.AppendLine(sdp);
                Logs.Error(sb.ToString());
#endif
                return null;
            }

            var isTrackLive = (track.ReadyState == TrackState.Live);
            var announcedType = TrackTypeForTransceiver(transceiver);

            //StreamTODO: verify why this was needed in the past. The JS client just takes the track.id
            var trackId = track.Kind == TrackKind.Video
                ? ExtractTrackId(sdp, MediaStreamIdForTransceiver(transceiver))
                : track.Id;

            var mid = ExtractMid(transceiver, sdp);

            var trackInfo = new TrackInfo
            {
                TrackId = trackId,
                TrackType = announcedType,
                Mid = mid,
                Dtx = false, //StreamTODO: enable this option but test on multiple devices
                Stereo = false, //StreamTODO: implement stereo
                Red = false, //StreamTODO: enable this option but test on multiple devices
                Muted = ShouldAnnounceTrackMuted(isTrackLive, track.Enabled),
                //Codec = null, //StreamTODO: implement option to force a code. Beware that in in the current Unity webrtc package not every codec works with simulcast
                //PublishOptionId = 0 //StreamTODO implement publish options
            };

            if (track.Kind == TrackKind.Video)
            {
                var resolution = announcedType == TrackType.ScreenShare
                    ? GetPublishedScreenShareResolution()
                    : GetPublishedVideoResolution();
                var videoLayers = GetPublisherVideoLayers(transceiver.Sender.GetParameters().encodings, resolution);
                trackInfo.Layers.AddRange(videoLayers);
            }

            return trackInfo;
        }

        private IEnumerable<VideoLayer> GetPublisherVideoLayers(IEnumerable<RTCRtpEncodingParameters> encodings,
            VideoResolution resolution)
        {
#if STREAM_DEBUG_ENABLED
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("GetPublisherVideoLayers:");
#endif
            foreach (var encoding in encodings)
            {
                var scaleBy = encoding.scaleResolutionDownBy ?? 1.0;
                var width = (uint)(resolution.Width / scaleBy);
                var height = (uint)(resolution.Height / scaleBy);

                var quality = EncodingsToVideoQuality(encoding);

#if STREAM_DEBUG_ENABLED
                sb.AppendLine(
                    $"- rid: {encoding.rid} quality: {quality}, scaleBy: {scaleBy}, width: {width}, height: {height}, bitrate: {encoding.maxBitrate}");
#endif

                yield return new VideoLayer
                {
                    Rid = string.IsNullOrEmpty(encoding.rid) ? "f" : encoding.rid,
                    VideoDimension = new VideoDimension
                    {
                        Width = width,
                        Height = height
                    },
                    Bitrate = (uint)(encoding.maxBitrate ?? 0),
                    Fps = encoding.maxFramerate.GetValueOrDefault(30),
                    Quality = quality,
                };
            }

#if STREAM_DEBUG_ENABLED
            Logs.Warning(sb.ToString());
#endif
        }

        /// <summary>
        /// Size of the texture the encoder reads, so the announced layers match the encoded stream.
        /// </summary>
        private VideoResolution GetPublishedVideoResolution()
        {
            GetLatestVideoSettings();
            return _publisherVideoTrackTexture != null
                ? new VideoResolution(_publisherVideoTrackTexture.width, _publisherVideoTrackTexture.height)
                : PublisherTargetResolution;
        }

        private static VideoQuality EncodingsToVideoQuality(RTCRtpEncodingParameters encodings)
        {
            //StreamTodo: probably remove this or put as DEBUG_ONLY, this is only needed when testing with single video layer because `rid` is set only when simulcasting
            if (string.IsNullOrEmpty(encodings.rid))
            {
                switch (encodings.maxBitrate)
                {
                    case FullPublishVideoBitrate:
                    case FullPublishScreenShareBitrate:
                        return VideoQuality.High;
                    case HalfPublishVideoBitrate: return VideoQuality.Mid;
                    default: return VideoQuality.LowUnspecified;
                }
            }

            switch (encodings.rid)
            {
                case "f": return VideoQuality.High;
                case "h": return VideoQuality.Mid;
                default: return VideoQuality.LowUnspecified;
            }
        }

        private string ExtractMid(RTCRtpTransceiver transceiver, string sdp)
        {
            if (!string.IsNullOrEmpty(transceiver.Mid))
            {
                return transceiver.Mid;
            }

            //StreamTODO: 

#if STREAM_DEBUG_ENABLED
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("Error: Track MID was NULL. Transceiver dump:");
            sb.AppendLine(DebugObjectPrinter.PrintObject(transceiver));
            sb.AppendLine("SDP:");
            sb.AppendLine(sdp);
            Logs.Error(sb.ToString());
#endif

            return null;
        }

        /// <summary>
        /// Looks up one media stream's track id. A second video m-line does not make this throw.
        /// </summary>
        internal static string ExtractTrackId(string sdp, string mediaStreamId)
        {
            if (string.IsNullOrEmpty(sdp) || string.IsNullOrEmpty(mediaStreamId))
            {
                throw new InvalidOperationException("SDP or media stream id was empty while reading a track id.");
            }

            var prefix = "a=msid:" + mediaStreamId;
            var lines = sdp.Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                if (line == null || !line.StartsWith(prefix))
                {
                    continue;
                }

                var parts = line.Split(' ');
                if (parts.Length < 2)
                {
                    continue;
                }

                return parts[1].Replace("\r", string.Empty).Replace("\n", string.Empty);
            }

            throw new InvalidOperationException("Failed searching for " + prefix);
        }

        internal static bool ShouldAnnounceTrackMuted(bool isTrackLive, bool isTrackEnabled)
            => !isTrackLive || !isTrackEnabled;

        internal static bool TrySelectPublishQualityTarget(TrackType trackType, out bool isScreenShare)
        {
            if (trackType == TrackType.ScreenShare)
            {
                isScreenShare = true;
                return true;
            }

            if (trackType == TrackType.Video)
            {
                isScreenShare = false;
                return true;
            }

            isScreenShare = false;
            return false;
        }

        protected override void OnDisposing()
        {
            UnsubscribeFromMediaInputs();

            TryClearPublisherAudioTrack();
            TryClearVideoTrack();
            ReleaseScreenShare();

            ReleasePublisherVideoTrackTexture();
            _videoRotator?.Dispose();
            
            base.OnDisposing();
        }

        private void UnsubscribeFromMediaInputs()
        {
            _mediaInputProvider.AudioInputChanged -= OnAudioInputChanged;
            _mediaInputProvider.VideoSceneInputChanged -= OnVideoSceneInputChanged;
            _mediaInputProvider.VideoInputChanged -= OnVideoInputChanged;

            _mediaInputProvider.PublisherAudioTrackIsEnabledChanged -= OnPublisherAudioTrackIsEnabledChanged;
            _mediaInputProvider.PublisherVideoTrackIsEnabledChanged -= OnPublisherVideoTrackIsEnabledChanged;
        }

        private bool IsPublisherVideoUprightPassActive
            => _publisherVideoRotation != 0 || _publisherVideoVerticallyMirrored;

        internal VideoResolution PublisherTargetResolution
            => PublisherVideoRotator.Rotate(CameraSpaceTargetResolution, _publisherVideoRotation);

        private VideoResolution CameraSpaceTargetResolution
        {
            get
            {
                var camera = _mediaInputProvider.VideoInput;
                if (camera == null)
                {
                    return _publisherVideoSettings.MaxResolution;
                }

                // WebCamTexture reports 16x16 until the device delivers its first frame. The requested size is only
                // a hint (the device picks its closest mode), so it's used as a guess until then
                var isSizeKnown = camera.width > 16 && camera.height > 16;
                var width = isSizeKnown ? camera.width : camera.requestedWidth;
                var height = isSizeKnown ? camera.height : camera.requestedHeight;
                if (width <= 0 || height <= 0)
                {
                    return _publisherVideoSettings.MaxResolution;
                }

                // Requesting too small resolution can cause crashes in the Android video encoder
                // The target resolution is used to calculate 3 layers of video encoding (full, half, quarter)
                // For very small values of quarter resolution (not sure exact but ~100x100) the encoder crashes 
                return FitCameraResolution(new VideoResolution(width, height), _publisherVideoSettings.MaxResolution,
                    MinimumSafeTargetResolution);
            }
        }

        /// <summary>
        /// Scales <paramref name="camera"/> down to fit <paramref name="max"/> and up to cover <paramref name="min"/>,
        /// keeping its aspect ratio. <paramref name="max"/> and <paramref name="min"/> are landscape and are swapped
        /// for portrait cameras. When the aspect ratio can't satisfy both, the edges are clamped and
        /// <paramref name="min"/> wins.
        /// </summary>
        internal static VideoResolution FitCameraResolution(VideoResolution camera, VideoResolution max,
            VideoResolution min)
        {
            var isPortrait = camera.Height > camera.Width;
            double longEdge = isPortrait ? camera.Height : camera.Width;
            double shortEdge = isPortrait ? camera.Width : camera.Height;

            var scale = Math.Min(1.0, Math.Min(max.Width / longEdge, max.Height / shortEdge));
            scale = Math.Max(scale, Math.Max(min.Width / longEdge, min.Height / shortEdge));

            var width = AlignAndClamp(longEdge * scale, min.Width, max.Width);
            var height = AlignAndClamp(shortEdge * scale, min.Height, max.Height);
            return isPortrait ? new VideoResolution(height, width) : new VideoResolution(width, height);
        }

        private static uint AlignAndClamp(double value, uint min, uint max)
        {
            var aligned = (uint)Math.Round(value / ResolutionAlignment) * ResolutionAlignment;
            return Math.Max(Math.Min(aligned, max), min);
        }

        private uint PublisherTargetFrameRate
        {
            get
            {
                if (_mediaInputProvider.VideoInput != null)
                {
                    return (uint)_mediaInputProvider.VideoInput.requestedFPS;
                }

                return 30;
            }
        }

        private const string VideoCodecKeyH264 = "h264";
        private const string VideoCodecKeyVP8 = "vp8";
        private const string AudioCodecKeyRed = "red";

        // Some hardware encoders (e.g. older Android MediaCodec ones) expect dimensions that are multiples of 16
        private const uint ResolutionAlignment = 16;

        //StreamTOdo: Finish implementation. This currently is not exposed to the user. MaxResolution caps the camera resolution
        private readonly PublisherVideoSettings _publisherVideoSettings;

        private readonly IMediaInputProvider _mediaInputProvider;
        private readonly StreamAudioConfig _audioConfig;
        private readonly BackgroundFilterController _backgroundFilterController;
        private readonly PublisherVideoRotator _videoRotator = new PublisherVideoRotator();
        private readonly WebCamOrientationGate _orientationGate = new WebCamOrientationGate();

        private readonly List<TrackType> _publishedTrackOrder = new List<TrackType>();
        
        private bool _isNegotiating;
        private bool _negotiateRequested;
        private bool _negotiateRequestedWithIceRestart;

        private RenderTexture _publisherVideoTrackTexture;
        private bool _hasValidPublishedVideoFrame;
        // Clockwise rotation baked into _publisherVideoTrackTexture; its size is swapped when sideways
        private int _publisherVideoRotation;
        private bool _publisherVideoVerticallyMirrored;
        private bool _videoRotationUnsupportedLogged;
        private VideoStreamTrack _publisherVideoTrack;
        private AudioStreamTrack _publisherAudioTrack;
        private RenderTexture _publisherScreenShareTexture;
        private Texture _screenShareSource;
        private int _screenShareWidth = 1280;
        private int _screenShareHeight = 720;
        private uint _screenShareFps = 15;

        private RTCRtpTransceiver _videoTransceiver;
        private RTCRtpTransceiver _audioTransceiver;
        private RTCRtpTransceiver _screenShareTransceiver;

        protected void SavePublishedTrackOrder(TrackType type)
        {
            if (_publishedTrackOrder.Contains(type))
            {
                return;
            }

            _publishedTrackOrder.Add(type);
        }

        private static RTCRtpTransceiverInit BuildTransceiverInit(TrackKind kind,
            PublisherVideoSettings publisherVideoSettings, bool screenShare = false)
        {
            var encodings = GetVideoEncodingParameters(kind, publisherVideoSettings, screenShare).ToArray();

            return new RTCRtpTransceiverInit
            {
                direction = RTCRtpTransceiverDirection.SendOnly,
                sendEncodings = encodings,
            };
        }

        internal static IEnumerable<RTCRtpEncodingParameters> GetVideoEncodingParameters(TrackKind trackKind,
            PublisherVideoSettings publisherVideoSettings, bool screenShare = false)
        {
            switch (trackKind)
            {
                case TrackKind.Audio:

                    var audioEncoding = new RTCRtpEncodingParameters
                    {
                        active = true,
                        maxBitrate = MaxPublishAudioBitrate,
                        scaleResolutionDownBy = 1.0,
                        rid = "a"
                    };

                    yield return audioEncoding;

                    break;
                case TrackKind.Video:

                    if (screenShare)
                    {
                        // Align with Stream's native SDKs (e.g. Swift): publish screen share as a single
                        // full-resolution layer so small subscriber viewports (such as a portrait phone
                        // share in a landscape browser) cannot drop it to a blurry half/quarter layer.
                        yield return new RTCRtpEncodingParameters
                        {
                            active = true,
                            maxBitrate = FullPublishScreenShareBitrate,
                            maxFramerate = publisherVideoSettings.FrameRate,
                            scaleResolutionDownBy = 1.0,
                            rid = "f"
                        };
                        yield break;
                    }

                    //StreamTodo: construct fewer layer when the target resolution is small. Android video encoder crashes when requesting very small resolution
                    // We're currently forcing the smallest safe resolution that the user can request so that the quarter layer doesn't reach too small resolution
                    // But we should allow setting small resolution and just produce fewer layers in that case

                    var fullQuality = new RTCRtpEncodingParameters
                    {
                        active = true,
                        maxBitrate = FullPublishVideoBitrate,
                        maxFramerate = publisherVideoSettings.FrameRate,
                        scaleResolutionDownBy = 1.0,
                        rid = "f"
                    };
                    var halfQuality = new RTCRtpEncodingParameters
                    {
                        active = true,
                        maxBitrate = HalfPublishVideoBitrate,
                        maxFramerate = publisherVideoSettings.FrameRate,
                        scaleResolutionDownBy = 2.0,
                        rid = "h"
                    };

                    var quarterQuality = new RTCRtpEncodingParameters
                    {
                        active = true,
                        maxBitrate = QuarterPublishVideoBitrate,
                        maxFramerate = publisherVideoSettings.FrameRate,
                        scaleResolutionDownBy = 4.0,
                        rid = "q"
                    };

                    yield return quarterQuality;
                    yield return halfQuality;
                    yield return fullQuality;

                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(trackKind), trackKind, null);
            }
        }

        //StreamTODO: this should not be called when updating the track
        //Considering splitting into AddTransceiver, UpdateTransceiver
        private void CreatePublisherAudioTransceiverAndTrack(bool negotiate = true)
        {
            if (_audioTransceiver != null)
            {
                throw new InvalidOperationException("Audio transceiver already exists");
            }

            var audioTransceiverInit = BuildTransceiverInit(TrackKind.Audio, _publisherVideoSettings);
            _audioTransceiver = PeerConnection.AddTransceiver(TrackKind.Audio, audioTransceiverInit);

            PublisherAudioMediaStream = new MediaStream();

            var audioTrack = CreatePublisherAudioTrack();
            SetPublisherActiveAudioTrack(audioTrack);

            if (_audioConfig.EnableRed)
            {
                ForceCodec(_audioTransceiver, AudioCodecKeyRed, TrackKind.Audio);
            }

            if (negotiate)
            {
                // StreamTODO: better handle async??
                Negotiate().LogIfFailed();
            }
        }

        private void SetPublisherActiveAudioTrack(AudioStreamTrack audioTrack)
        {
            PublisherAudioMediaStream.AddTrack(audioTrack);

            //StreamTodo: check if this line is needed
            PeerConnection.AddTrack(audioTrack, PublisherAudioMediaStream);

            PublisherAudioTrack = audioTrack;

            Logs.WarningIfDebug(
                $"Executed {nameof(SetPublisherActiveAudioTrack)} for audio track not null: {audioTrack != null}");
        }

        private void TryClearPublisherAudioTrack()
        {
            if (PublisherAudioTrack == null)
            {
                return;
            }

            PublisherAudioTrack.Stop();

            PublisherAudioMediaStream.RemoveTrack(PublisherAudioTrack);
            PeerConnection.RemoveTrack(_audioTransceiver.Sender);

#if STREAM_NATIVE_AUDIO
            Logs.WarningIfDebug("Local Audio Capture - STOP");
            PublisherAudioTrack.StopLocalAudioCapture();
#endif
            
            PublisherAudioTrack.Dispose();
            PublisherAudioTrack = null;
            
            Logs.WarningIfDebug("Removed Publisher Audio Track");
        }

        private void CreatePublisherVideoTransceiver(bool negotiate = true)
        {
            if (_videoTransceiver != null)
            {
                throw new InvalidOperationException("Video transceiver already exists");
            }

            var videoTransceiverInit = BuildTransceiverInit(TrackKind.Video, _publisherVideoSettings);

            PublisherVideoMediaStream = new MediaStream();
            ReleasePublisherVideoTrackTexture();

            // A track without a transceiver is never announced, and TryCreateMissingTracks would not replace it
            try
            {
                PublisherVideoTrack = CreatePublisherVideoTrack();

                PublisherVideoMediaStream.AddTrack(PublisherVideoTrack);

                // Order seems fragile here in order to get correct msid record in local offer with the PublisherVideoMediaStream
                videoTransceiverInit.streams = new[] { PublisherVideoMediaStream };

                _videoTransceiver = PeerConnection.AddTransceiver(PublisherVideoTrack, videoTransceiverInit);
            }
            catch
            {
                TryClearVideoTrack();
                ReleasePublisherVideoTrackTexture();
                throw;
            }

            ForceCodec(_videoTransceiver, VideoCodecKeyH264, TrackKind.Video);

            VideoSender = _videoTransceiver.Sender;

            if (negotiate)
            {
                // StreamTODO: better handle async??
                Negotiate().LogIfFailed();
            }
        }

        /// <summary>
        /// The new track is attached to the sender before the previous one is stopped, so a failed replace never
        /// leaves the sender with a disposed track.
        /// </summary>
        private void ReplaceActiveVideoTrack(VideoStreamTrack videoTrack, RenderTexture previousTexture)
        {
            var replaced = _videoTransceiver.Sender.ReplaceTrack(videoTrack);
            if (!replaced && PublisherVideoTrack != null)
            {
                Logs.Error($"[{PeerType}] Failed to replace the publisher video track. Keeping the previous track.");
                videoTrack.Dispose();
                PublisherVideoTrack.ReplaceSourceTexture(_publisherVideoTrackTexture);
                DestroyRenderTexture(previousTexture);
                return;
            }

            if (!replaced)
            {
                Logs.Error($"[{PeerType}] Failed to replace the publisher video track.");
            }

            TryClearVideoTrack();
            DestroyRenderTexture(previousTexture);

            PublisherVideoMediaStream.AddTrack(videoTrack);
            PublisherVideoTrack = videoTrack;
            Logs.WarningIfDebug(
                $"Executed {nameof(ReplaceActiveVideoTrack)} for video track not null: {videoTrack != null}");
        }

        /// <summary>
        /// Creates a new track and <see cref="_publisherVideoTrackTexture"/>. The caller owns the previous texture.
        /// </summary>
        private VideoStreamTrack CreatePublisherVideoTrack()
        {
            if (_mediaInputProvider.VideoInput == null)
            {
                throw new ArgumentException(
                    $"Can't create publisher video track because `{nameof(_mediaInputProvider.VideoInput)}` is null");
            }

            PrepareVideoOrientationForNewTrack(_mediaInputProvider.VideoInput);
            _publisherVideoTrackTexture = CreatePublisherVideoTrackTexture();

#if STREAM_DEBUG_ENABLED
            Debug.LogWarning(
                $"CreatePublisherVideoTrack, isPlaying: {_mediaInputProvider.VideoInput.isPlaying}, readable: {_mediaInputProvider.VideoInput.isReadable}");
#endif

            var track = new VideoStreamTrack(_publisherVideoTrackTexture);
            track.Enabled = _mediaInputProvider.PublisherVideoTrackIsEnabled;
#if STREAM_DEBUG_ENABLED && STREAM_LOG_BG_FILTER
            CameraOrientationDebug.Log(Logs, "publisher.createTrack",
                CameraOrientationDebug.DescribeScreen()
                + " | " + CameraOrientationDebug.DescribeWebCam(_mediaInputProvider.VideoInput)
                + " | " + CameraOrientationDebug.DescribeTexture("publisherRT", _publisherVideoTrackTexture)
                + " | encodeCopy=VerticalFlipCopy after this RT");
#endif
            return track;
        }

        internal void PrepareVideoOrientationForNewTrack(WebCamTexture videoInput,
            WebCamFrameSnapshot? snapshotOverride = null)
        {
            _hasValidPublishedVideoFrame = false;

            var canReadOrientation = false;
            var rotation = 0;
            var verticallyMirrored = false;

            if (snapshotOverride.HasValue)
            {
                var snapshot = snapshotOverride.Value;
                if (snapshot.IsPlaying && snapshot.HasValidDimensions)
                {
                    canReadOrientation = true;
                    rotation = snapshot.Rotation;
                    verticallyMirrored = snapshot.VerticallyMirrored;
                }
            }
            else if (PublisherVideoRotator.TryGetUprightOrientation(videoInput, out rotation, out verticallyMirrored))
            {
                canReadOrientation = true;
            }

            if (canReadOrientation && _mediaInputProvider.TryCopySettledVideoOrientation(_orientationGate, videoInput))
            {
                ApplyPublisherVideoOrientation(rotation, verticallyMirrored);
                return;
            }

            _orientationGate.Clear(ignoreNextUpdate: true);

            // Preserve the last known orientation as the initial RT size hint when a newly started or
            // switched camera still reports 16x16, avoiding a landscape RT resize and extra renegotiation
            // on portrait camera switches. ApplyPublisherVideoOrientation overwrites it once settled.
            if (canReadOrientation)
            {
                ApplyPublisherVideoOrientation(rotation, verticallyMirrored);
            }
        }


        //StreamTodo: CreatePublisherVideoTrackFromSceneCamera() is not used in any path
        private VideoStreamTrack CreatePublisherVideoTrackFromSceneCamera()
        {
            ReleasePublisherVideoTrackTexture();

            var gfxType = SystemInfo.graphicsDeviceType;
            var format = WebRTC.GetSupportedRenderTextureFormat(gfxType);

            //StreamTodo: hardcoded resolution
            _publisherVideoTrackTexture = new RenderTexture(1920, 1080, 0, format);

            var track = _mediaInputProvider.VideoSceneInput.CaptureStreamTrack(1920, 1080);
            track.Enabled = _mediaInputProvider.PublisherVideoTrackIsEnabled;
            return track;
        }

        private AudioStreamTrack CreatePublisherAudioTrack()
        {
#if STREAM_NATIVE_AUDIO
            // Removed passing AudioSource so that AudioFilter is not created and ProcessLocalAudio is not called inside webrtc plugin
            var track = new AudioStreamTrack();
#else
            var track = new AudioStreamTrack(_mediaInputProvider.AudioInput);
#endif

            track.Enabled = _mediaInputProvider.PublisherAudioTrackIsEnabled;
            Logs.WarningIfDebug($"[Audio] Created new AudioStreamTrack, enabled: {track.Enabled}, " + PrintConnectionState());
            return track;
        }

        private string PrintConnectionState()
            => $"PC Connection State: {PeerConnection.ConnectionState}, ICE Connection State: {PeerConnection.IceConnectionState}";

        private RenderTexture CreatePublisherVideoTrackTexture()
        {
            var format = WebRTC.GetSupportedRenderTextureFormat(SystemInfo.graphicsDeviceType);
            var res = PublisherTargetResolution;
            var texture = new RenderTexture((int)res.Width, (int)res.Height, 0, format);
            if (texture.Create())
            {
                ClearRenderTextureToBlack(texture);
            }

            return texture;
        }

        private static void ClearRenderTextureToBlack(RenderTexture texture)
        {
            if (texture == null || !texture.IsCreated())
            {
                return;
            }

            var previous = RenderTexture.active;
            RenderTexture.active = texture;
            GL.Clear(false, true, Color.black);
            RenderTexture.active = previous;
        }

        private void ReleasePublisherVideoTrackTexture()
        {
            _hasValidPublishedVideoFrame = false;
            _orientationGate.Clear();
            DestroyRenderTexture(_publisherVideoTrackTexture);
            _publisherVideoTrackTexture = null;
        }

        /// <summary>
        /// Only call once no track uses <paramref name="texture"/> as its source.
        /// </summary>
        private void DestroyRenderTexture(RenderTexture texture)
        {
            if (texture == null)
            {
                return;
            }

            try
            {
                // Unity gives warning when releasing an active texture
                if (RenderTexture.active == texture)
                {
                    RenderTexture.active = null;
                }
            }
            catch (Exception e)
            {
                Logs.WarningIfDebug(e.Message);
            }

            texture.Release();
            texture.SmartDestroy();
        }

        private void TryClearVideoTrack()
        {
            if (PublisherVideoTrack == null)
            {
                return;
            }

            PublisherVideoTrack.Stop();

            PublisherVideoMediaStream.RemoveTrack(PublisherVideoTrack);
            
            PublisherVideoTrack?.Dispose();
            PublisherVideoTrack = null;
        }

        private void OnAudioInputChanged(AudioSource audio) => ReplacePublisherAudioTrack();

        private void OnPublisherAudioTrackIsEnabledChanged(bool isEnabled)
        {
            if (isEnabled && PublisherAudioTrack == null)
            {
                ReplacePublisherAudioTrack();
            }
        }

        /// <summary>
        /// Needed to init or when device changes
        /// </summary>
        /// <param name="negotiate">If true, triggers SDP negotiation after creating transceiver. 
        /// Set to false during InitPublisherTracks to avoid concurrent negotiations.</param>
        private void ReplacePublisherAudioTrack(bool negotiate = true)
        {
            if (PeerConnection == null)
            {
                if (_mediaInputProvider.PublisherAudioTrackIsEnabled)
                {
                    SavePublishedTrackOrder(TrackType.Audio);
                }

                return;
            }

            var isActive = _mediaInputProvider.AudioInput != null && _mediaInputProvider.PublisherAudioTrackIsEnabled;
            if (!isActive)
            {
                TryClearPublisherAudioTrack();
                return;
            }

            Logs.WarningIfDebug("[Audio] Replacing publisher audio track");

            if (_audioTransceiver == null)
            {
                CreatePublisherAudioTransceiverAndTrack(negotiate);
                return;
            }

            var newAudioTrack = CreatePublisherAudioTrack();

            TryClearPublisherAudioTrack();
            SetPublisherActiveAudioTrack(newAudioTrack);
        }

        private void OnVideoInputChanged(WebCamTexture webCamTexture)
        {
            InvalidateVideoOrientation();
            ReplacePublisherVideoTrack();
        }

#if STREAM_DEBUG_ENABLED && STREAM_LOG_BG_FILTER
        private void LogPublisherOrientation()
        {
            var webcam = _mediaInputProvider.VideoInput;
            var filter = _backgroundFilterController != null ? _backgroundFilterController.ActiveFilter : null;
            var compositing = _backgroundFilterController != null && _backgroundFilterController.IsCompositing;
            CameraOrientationDebug.Log(Logs, "publisher.blit",
                CameraOrientationDebug.DescribeScreen()
                + " | " + CameraOrientationDebug.DescribeWebCam(webcam)
                + " | " + CameraOrientationDebug.DescribeTexture("publisherRT", _publisherVideoTrackTexture)
                + " | filter=" + (filter == null ? "off" : filter.Kind + "/" + filter.Intensity)
                + " path=" + (compositing ? "compositor" : "Graphics.Blit")
                + " | encodeCopy=VerticalFlipCopy");
        }
#endif

        private void OnPublisherVideoTrackIsEnabledChanged(bool isEnabled)
        {
            InvalidateVideoOrientation();
            if (isEnabled && _publisherVideoTrack == null)
            {
                ReplacePublisherVideoTrack();
            }
        }

        /// <summary>
        /// Needed to init or when device changes
        /// </summary>
        /// <param name="negotiate">If true, triggers SDP negotiation after creating transceiver. 
        /// Set to false during InitPublisherTracks to avoid concurrent negotiations.</param>
        private void ReplacePublisherVideoTrack(bool negotiate = true)
        {
            if (PeerConnection == null)
            {
                if (_mediaInputProvider.PublisherVideoTrackIsEnabled)
                {
                    SavePublishedTrackOrder(TrackType.Video);
                }

                return;
            }

            var isActive = _mediaInputProvider.VideoInput != null && _mediaInputProvider.PublisherVideoTrackIsEnabled;
            if (!isActive)
            {
                TryClearVideoTrack();
                return;
            }

            if (_videoTransceiver == null)
            {
                CreatePublisherVideoTransceiver(negotiate);
                return;
            }

            var previousTexture = _publisherVideoTrackTexture;
            var newVideoTrack = CreatePublisherVideoTrack();
            ReplaceActiveVideoTrack(newVideoTrack, previousTexture);
        }

        private void OnVideoSceneInputChanged(Camera camera)
        {
            //StreamTodo: Implement OnVideoSceneInputChanged
        }

        /// <summary>
        /// Publishes <paramref name="source"/> as <see cref="TrackType.ScreenShare"/>. The transceiver
        /// stays after a later disable so the m-line order does not change.
        /// </summary>
        internal bool CanPublishScreenShare => PeerConnection != null;

        internal Texture ScreenShareSource => _screenShareSource;

        internal int ScreenShareOutputWidth
            => _publisherScreenShareTexture != null ? _publisherScreenShareTexture.width : _screenShareWidth;

        internal int ScreenShareOutputHeight
            => _publisherScreenShareTexture != null ? _publisherScreenShareTexture.height : _screenShareHeight;

        internal void ReplaceScreenShareSource(Texture source)
        {
            _screenShareSource = source;
        }

        internal void PublishScreenShare(Texture source, int width, int height, uint fps)
        {
            if (source == null)
            {
                throw new ArgumentNullException(nameof(source));
            }

            if (PeerConnection == null)
            {
                throw new InvalidOperationException("Cannot publish a screen share before the publisher peer connection exists.");
            }

            _screenShareSource = source;
            _screenShareWidth = source.width > 0 ? source.width : (width > 0 ? width : 1280);
            _screenShareHeight = source.height > 0 ? source.height : (height > 0 ? height : 720);
            _screenShareFps = fps > 0 ? fps : 15;

            if (_screenShareTransceiver == null)
            {
                CreatePublisherScreenShareTransceiver(negotiate: true);
                return;
            }

            EnsureScreenShareTexture();
            if (PublisherScreenShareTrack != null)
            {
                PublisherScreenShareTrack.ReplaceSourceTexture(_publisherScreenShareTexture);
                PublisherScreenShareTrack.Enabled = true;
            }

            _negotiateRequested = true;
        }

        internal ulong PublishNativeScreenShare(int width, int height, uint fps)
        {
            if (PeerConnection == null)
            {
                throw new InvalidOperationException("Cannot publish a screen share before the publisher peer connection exists.");
            }

            _screenShareSource = null;
            _screenShareWidth = width > 0 ? width : 1280;
            _screenShareHeight = height > 0 ? height : 720;
            _screenShareFps = fps > 0 ? fps : 15;

            if (_screenShareTransceiver == null)
            {
                CreatePublisherScreenShareTransceiver(negotiate: true, useNativeSource: true);
                return PublisherScreenShareTrack != null ? PublisherScreenShareTrack.ExternalSourceHandle : 0;
            }

            if (PublisherScreenShareTrack != null && PublisherScreenShareTrack.ExternalSourceHandle != 0)
            {
                PublisherScreenShareTrack.Enabled = true;
                _negotiateRequested = true;
                return PublisherScreenShareTrack.ExternalSourceHandle;
            }

            // Switching from a texture-backed track to an external native track on the same transceiver.
            var replacement = VideoStreamTrack.CreateExternal(isScreencast: true);
            replacement.Enabled = true;
            var previousTrack = PublisherScreenShareTrack;
            PublisherScreenShareMediaStream?.AddTrack(replacement);
            ScreenShareSender?.ReplaceTrack(replacement);
            if (previousTrack != null)
            {
                previousTrack.Stop();
                PublisherScreenShareMediaStream?.RemoveTrack(previousTrack);
                previousTrack.Dispose();
            }

            DestroyRenderTexture(_publisherScreenShareTexture);
            _publisherScreenShareTexture = null;
            PublisherScreenShareTrack = replacement;
            _negotiateRequested = true;
            return replacement.ExternalSourceHandle;
        }

        internal void DisableScreenShareSender()
        {
            _screenShareSource = null;
            if (PublisherScreenShareTrack != null)
            {
                PublisherScreenShareTrack.Enabled = false;
            }
        }

        private TrackType TrackTypeForTransceiver(RTCRtpTransceiver transceiver)
        {
            if (transceiver == _screenShareTransceiver)
            {
                return TrackType.ScreenShare;
            }

            if (transceiver == _videoTransceiver)
            {
                return TrackType.Video;
            }

            if (transceiver == _audioTransceiver)
            {
                return TrackType.Audio;
            }

            return transceiver.Sender.Track.Kind.ToInternalEnum();
        }

        private string MediaStreamIdForTransceiver(RTCRtpTransceiver transceiver)
        {
            if (transceiver == _screenShareTransceiver)
            {
                return PublisherScreenShareMediaStream != null ? PublisherScreenShareMediaStream.Id : string.Empty;
            }

            return PublisherVideoMediaStream != null ? PublisherVideoMediaStream.Id : string.Empty;
        }

        private VideoResolution GetPublishedScreenShareResolution()
            => _publisherScreenShareTexture != null
                ? new VideoResolution(_publisherScreenShareTexture.width, _publisherScreenShareTexture.height)
                : new VideoResolution(_screenShareWidth, _screenShareHeight);

        private void CreatePublisherScreenShareTransceiver(bool negotiate, bool useNativeSource = false)
        {
            if (_screenShareTransceiver != null)
            {
                throw new InvalidOperationException("Screen share transceiver already exists");
            }

            var settings = new PublisherVideoSettings
            {
                FrameRate = _screenShareFps,
                MaxResolution = new VideoResolution(_screenShareWidth, _screenShareHeight)
            };
            var init = BuildTransceiverInit(TrackKind.Video, settings, screenShare: true);
            PublisherScreenShareMediaStream = new MediaStream();
            if (!useNativeSource)
            {
                EnsureScreenShareTexture();
            }

            VideoStreamTrack track;
            try
            {
                track = useNativeSource
                    ? VideoStreamTrack.CreateExternal(isScreencast: true)
                    : new VideoStreamTrack(_publisherScreenShareTexture);
                track.Enabled = true;
                PublisherScreenShareMediaStream.AddTrack(track);
                init.streams = new[] { PublisherScreenShareMediaStream };
                _screenShareTransceiver = PeerConnection.AddTransceiver(track, init);
            }
            catch
            {
                ReleaseScreenShare();
                throw;
            }

            ForceCodec(_screenShareTransceiver, VideoCodecKeyH264, TrackKind.Video);
            ScreenShareSender = _screenShareTransceiver.Sender;
            PublisherScreenShareTrack = track;
            SavePublishedTrackOrder(TrackType.ScreenShare);

            if (negotiate)
            {
                Negotiate().LogIfFailed();
            }
        }

        private void EnsureScreenShareTexture()
        {
            if (_publisherScreenShareTexture != null
                && _publisherScreenShareTexture.width == _screenShareWidth
                && _publisherScreenShareTexture.height == _screenShareHeight)
            {
                return;
            }

            var previous = _publisherScreenShareTexture;
            var format = WebRTC.GetSupportedRenderTextureFormat(SystemInfo.graphicsDeviceType);
            _publisherScreenShareTexture = new RenderTexture(_screenShareWidth, _screenShareHeight, 0, format);
            if (previous != null)
            {
                PublisherScreenShareTrack?.ReplaceSourceTexture(_publisherScreenShareTexture);
                DestroyRenderTexture(previous);
            }
        }

        private void ReleaseScreenShare()
        {
            _screenShareSource = null;
            if (PublisherScreenShareTrack != null)
            {
                PublisherScreenShareTrack.Stop();
                if (PublisherScreenShareMediaStream != null)
                {
                    PublisherScreenShareMediaStream.RemoveTrack(PublisherScreenShareTrack);
                }

                PublisherScreenShareTrack.Dispose();
                PublisherScreenShareTrack = null;
            }

            ScreenShareSender = null;
            DestroyRenderTexture(_publisherScreenShareTexture);
            _publisherScreenShareTexture = null;
        }

        private void ForceCodec(RTCRtpTransceiver transceiver, string codecKey, TrackKind kind)
        {
            var capabilities = RTCRtpSender.GetCapabilities(kind);
            var forcedCodecs = capabilities.codecs.Where(c
                => c.mimeType.IndexOf(codecKey, StringComparison.OrdinalIgnoreCase) != -1);

#if STREAM_DEBUG_ENABLED
            Logs.Info($"Available codec of kind `{kind}`: " +
                      string.Join(", ", capabilities.codecs.Select(c => c.mimeType)));
#endif

            if (!forcedCodecs.Any())
            {
                var availableCodecs = string.Join(", ", capabilities.codecs.Select(c => c.mimeType));
                Logs.Error(
                    $"Tried to filter codecs by `{codecKey}` key and kind `{kind}` but no results were found. Available codecs: {availableCodecs}");
                return;
            }

#if STREAM_DEBUG_ENABLED
            Logs.Info($"Forced Codec of kind `{kind}`: " + string.Join(", ", forcedCodecs.Select(c => c.mimeType)));
#endif

            var error = transceiver.SetCodecPreferences(forcedCodecs.ToArray());
            if (error != RTCErrorType.None)
            {
                Logs.Error($"Failed to set codecs for kind `{kind}` due to error: {error}");
            }
        }
    }
}