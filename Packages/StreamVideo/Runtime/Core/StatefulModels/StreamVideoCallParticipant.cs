using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using StreamVideo.Core.InternalDTO.Responses;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Core.Models.Sfu;
using StreamVideo.Core.State;
using StreamVideo.Core.State.Caches;
using StreamVideo.Core.StatefulModels.MediaBinding;
using StreamVideo.Core.StatefulModels.Tracks;
using StreamVideo.Core.Utils;
using StreamVideo.Libs.Serialization;
using StreamVideo.v1.Sfu.Events;
using Unity.WebRTC;
using UnityEngine;
using UnityEngine.UI;
using Participant = StreamVideo.v1.Sfu.Models.Participant;

namespace StreamVideo.Core.StatefulModels
{
    internal sealed class StreamVideoCallParticipant : StreamStatefulModelBase<StreamVideoCallParticipant>,
        IUpdateableFrom<CallParticipantResponseInternalDTO, StreamVideoCallParticipant>,
        IUpdateableFrom<Participant, StreamVideoCallParticipant>,
        IStreamVideoCallParticipant,
        IDisposable
    {
        public event ParticipantTrackChangedHandler TrackAdded;
        public event ParticipantTrackChangedHandler TrackIsEnabledChanged;
        public event ParticipantPublishedMediaStateChangedHandler PublishedMediaStateChanged;
        
        public event Action<float> AudioLevelChanged;
        public event Action<bool> IsSpeakingChanged;

        public bool IsLocalParticipant => SessionId == Client.InternalLowLevelClient.RtcSession.SessionId.ToString();

        public bool IsPinned { get; private set; }

        public bool IsScreenSharing
        {
            get
            {
                if (IsLocalParticipant)
                {
                    return LowLevelClient.RtcSession.PublisherScreenShareTrackIsEnabled;
                }

                return IsRemotePublishedMediaEnabled(TrackType.ScreenShare);
            }
        }

        public bool IsVideoEnabled
        {
            get
            {
                if (IsLocalParticipant)
                {
                    return LowLevelClient.RtcSession.PublisherVideoTrackIsEnabled;
                }

                return IsRemotePublishedMediaEnabled(TrackType.Video);
            }
        }

        public bool IsAudioEnabled
        {
            get
            {
                if (IsLocalParticipant)
                {
                    return LowLevelClient.RtcSession.PublisherAudioTrackIsEnabled;
                }

                return IsRemotePublishedMediaEnabled(TrackType.Audio);
            }
        }

        #region Tracks

        public StreamAudioTrack AudioTrack => _audioTrack;
        public StreamVideoTrack VideoTrack => _videoTrack;
        public StreamScreenShareTrack ScreenShareTrack => _screenShareTrack;
        public StreamScreenShareAudioTrack ScreenShareAudioTrack => _screenShareAudioTrack;

        #endregion

        #region State

        public DateTimeOffset JoinedAt { get; private set; }

        public string Role { get; private set; }

        public IStreamVideoUser User { get; set; }

        #endregion

        #region Sfu State

        public string UserId { get; private set; }

        public string SessionId { get; private set; }
        public IEnumerable<TrackType> PublishedTracks => _publishedTracks;

        public string TrackLookupPrefix { get; private set; }
        public ConnectionQuality ConnectionQuality { get; private set; }

        internal bool IsPublishingTrack(TrackType trackType) => _publishedTracks.Contains(trackType);

        internal void AddPublishedTrack(TrackType trackType)
        {
            var wasEnabled = !IsLocalParticipant && IsRemotePublishedMediaEnabled(trackType);
            if (!_publishedTracks.Contains(trackType))
            {
                _publishedTracks.Add(trackType);
            }

            _publisherMutedTracks.Remove(trackType);

            if (!IsLocalParticipant)
            {
                RaisePublishedMediaStateIfChanged(trackType, wasEnabled);
            }
        }

        internal void RemovePublishedTrack(TrackType trackType)
        {
            var wasEnabled = !IsLocalParticipant && IsRemotePublishedMediaEnabled(trackType);
            _publishedTracks.Remove(trackType);
            _publisherMutedTracks.Remove(trackType);

            if (!IsLocalParticipant)
            {
                RaisePublishedMediaStateIfChanged(trackType, wasEnabled);
            }
        }

        public bool IsSpeaking
        {
            get => _isSpeaking;
            private set
            {
                if (_isSpeaking == value)
                {
                    return;
                }
                
                _isSpeaking = value;
                IsSpeakingChanged.SafeInvoke(value, Logs);
            }
        }

        public bool IsDominantSpeaker { get; internal set; }

        public float AudioLevel
        {
            get => _audioLevel;
            private set
            {
                if (Math.Abs(_audioLevel - value) < Mathf.Epsilon)
                {
                    return;
                }
                
                _audioLevel = value;
                AudioLevelChanged.SafeInvoke(value, Logs);
            }
        }

        public string Name { get; private set; }
        public string Image { get; private set; }
        public IEnumerable<string> Roles => _roles;

        #endregion

        public IStreamCustomData CustomData => InternalCustomData;

        public StreamVideoCallParticipant(string uniqueId, ICacheRepository<StreamVideoCallParticipant> repository,
            IStatefulModelContext context)
            : base(uniqueId, repository, context)
        {
        }

        public IEnumerable<IStreamTrack> GetTracks()
        {
            if (_audioTrack != null)
            {
                yield return _audioTrack;
            }

            if (_videoTrack != null)
            {
                yield return _videoTrack;
            }

            if (_screenShareTrack != null)
            {
                yield return _screenShareTrack;
            }

            if (_screenShareAudioTrack != null)
            {
                yield return _screenShareAudioTrack;
            }
        }
        
        public IncomingVideoPreference IncomingVideoPreference
            => LowLevelClient.RtcSession.GetIncomingVideoPreference(SessionId);

        public void SetIncomingVideoPreference(IncomingVideoPreference preference)
        {
            LowLevelClient.RtcSession.UpdateIncomingVideoPreference(SessionId, preference);
            if (!IsLocalParticipant && _videoTrack != null &&
                !LowLevelClient.RtcSession.ShouldSubscribeToRemoteVideo(this))
            {
                ClearVideoTrack();
            }
        }
        
        public void SetIncomingAudioEnabled(bool enabled)
            => LowLevelClient.RtcSession.UpdateIncomingAudioRequested(SessionId, enabled);

        public void UpdateRequestedVideoResolution(VideoResolution videoResolution)
            => LowLevelClient.RtcSession.UpdateRequestedVideoResolution(SessionId, videoResolution);

        public IDisposable SetVideoRenderTarget(RawImage targetImage)
        {
            if (targetImage == null)
            {
                throw new ArgumentNullException(nameof(targetImage));
            }

            ThrowIfDisposed();
            return GetOrCreateMediaBindingCoordinator().BindVideo(targetImage, GetCurrentVideoBindingSource());
        }

        public IDisposable SetVideoRenderTarget(UnityEngine.UIElements.Image targetImage)
        {
            if (targetImage == null)
            {
                throw new ArgumentNullException(nameof(targetImage));
            }

            ThrowIfDisposed();
            return GetOrCreateMediaBindingCoordinator().BindVideo(targetImage, GetCurrentVideoBindingSource());
        }

        public IDisposable SetScreenShareRenderTarget(RawImage targetImage)
        {
            if (targetImage == null)
            {
                throw new ArgumentNullException(nameof(targetImage));
            }

            ThrowIfDisposed();
            return GetOrCreateMediaBindingCoordinator().BindScreenShare(targetImage, GetCurrentScreenShareBindingSource());
        }

        public IDisposable SetScreenShareRenderTarget(UnityEngine.UIElements.Image targetImage)
        {
            if (targetImage == null)
            {
                throw new ArgumentNullException(nameof(targetImage));
            }

            ThrowIfDisposed();
            return GetOrCreateMediaBindingCoordinator().BindScreenShare(targetImage, GetCurrentScreenShareBindingSource());
        }

        public IDisposable SetAudioSourceTarget(AudioSource targetAudioSource)
        {
            if (targetAudioSource == null)
            {
                throw new ArgumentNullException(nameof(targetAudioSource));
            }

            ThrowIfDisposed();
            return GetOrCreateMediaBindingCoordinator().BindAudio(targetAudioSource, _audioTrack, IsLocalParticipant);
        }

        public override string ToString()
            => $"{nameof(StreamVideoCallParticipant)} with User ID: {UserId} & Session ID: {SessionId}";

        internal void ReleaseMediaBindings()
        {
            _mediaBindingCoordinator?.ReleaseAll();
        }

        void IDisposable.Dispose()
        {
            if (_isDisposed)
            {
                return;
            }

            _isDisposed = true;
#if STREAM_DEBUG_ENABLED
            Logs.Warning("[Participant] Disposing participant with Session ID: " + SessionId);
#endif

            _mediaBindingCoordinator?.ReleaseAll();
            _mediaBindingCoordinator = null;
            _localVideoSource = null;

            _audioTrack?.Dispose();
            _videoTrack?.Dispose();
            _screenShareTrack?.Dispose();
            _screenShareAudioTrack?.Dispose();
        }

        //StreamTodo: perhaps distinguish to UpdateFromSfu interface
        void IUpdateableFrom<Participant, StreamVideoCallParticipant>.UpdateFromDto(Participant dto, ICache cache)
            => ApplySfuParticipant(dto, includeRealtimeMediaState: true);

        void IUpdateableFrom<CallParticipantResponseInternalDTO, StreamVideoCallParticipant>.UpdateFromDto(
            CallParticipantResponseInternalDTO dto, ICache cache)
        {
            JoinedAt = dto.JoinedAt;
            Role = dto.Role;
            User = cache.TryCreateOrUpdate(dto.User);
            SessionId = dto.UserSessionId;

            if (string.IsNullOrEmpty(UserId) && User != null)
            {
                UserId = User.Id;
            }

            //StreamTodo: verify if we're using every piece of data received from API/SFU responses to update this object
        }

        internal void LoadCustomDataFromOwningCallCustomData(Dictionary<string, object> participantCustomData)
        {
            if (participantCustomData == null || participantCustomData.Count == 0)
            {
                InternalCustomData.InternalDictionary.Clear();
                return;
            }

            InternalCustomData.ReplaceAllWith(participantCustomData);
        }

        //StreamTodo: solve with a generic interface and best to be handled by cache layer
        internal void UpdateFromSfu(Participant dto)
            => ApplySfuParticipant(dto, includeRealtimeMediaState: true);

        // Identity and published tracks only. Speaking, audio level, and connection quality stay on
        // their own SFU events. Dominant speaker is written only by the call.
        internal void UpdateIdentityFromSfu(Participant dto)
            => ApplySfuParticipant(dto, includeRealtimeMediaState: false);

        internal void UpdateFromSfu(AudioLevel audioLevel)
        {
            IsSpeaking = audioLevel.IsSpeaking;
            AudioLevel = audioLevel.Level;
        }

        internal void UpdateFromSfu(ConnectionQualityInfo connectionQualityInfo)
        {
            ConnectionQuality = connectionQualityInfo.ConnectionQuality.ToPublicEnum();
        }

        private void ApplySfuParticipant(Participant dto, bool includeRealtimeMediaState)
        {
            var trackPublishedDiff = _hasAppliedSfuSnapshot && !IsLocalParticipant;
            var wasAudio = trackPublishedDiff && IsRemotePublishedMediaEnabled(TrackType.Audio);
            var wasVideo = trackPublishedDiff && IsRemotePublishedMediaEnabled(TrackType.Video);
            var wasScreenShare = trackPublishedDiff && IsRemotePublishedMediaEnabled(TrackType.ScreenShare);
            var wasScreenShareAudio = trackPublishedDiff && IsRemotePublishedMediaEnabled(TrackType.ScreenShareAudio);

            ApplySfuParticipantFields(dto, includeRealtimeMediaState);

            if (!trackPublishedDiff || IsLocalParticipant)
            {
                return;
            }

            SyncReceivedTracksAfterSnapshotDiff(wasAudio, wasVideo, wasScreenShare, wasScreenShareAudio);
            RaisePublishedMediaChanges(wasAudio, wasVideo, wasScreenShare, wasScreenShareAudio);
        }

        private void SyncReceivedTracksAfterSnapshotDiff(bool wasAudio, bool wasVideo, bool wasScreenShare,
            bool wasScreenShareAudio)
        {
            var audioNow = IsRemotePublishedMediaEnabled(TrackType.Audio);
            if (wasAudio != audioNow)
            {
                NotifyReceivedTrackPublisherEnabled(TrackType.Audio, audioNow);
            }

            var videoNow = IsRemotePublishedMediaEnabled(TrackType.Video);
            if (wasVideo != videoNow)
            {
                NotifyReceivedTrackPublisherEnabled(TrackType.Video, videoNow);
                if (!videoNow)
                {
                    ClearTrackPausedByServer(TrackType.Video);
                    ClearVideoTrack();
                }
            }

            var screenShareNow = IsRemotePublishedMediaEnabled(TrackType.ScreenShare);
            if (wasScreenShare != screenShareNow)
            {
                NotifyReceivedTrackPublisherEnabled(TrackType.ScreenShare, screenShareNow);
                if (!screenShareNow)
                {
                    ClearTrackPausedByServer(TrackType.ScreenShare);
                }
            }

            var screenShareAudioNow = IsRemotePublishedMediaEnabled(TrackType.ScreenShareAudio);
            if (wasScreenShareAudio != screenShareAudioNow)
            {
                NotifyReceivedTrackPublisherEnabled(TrackType.ScreenShareAudio, screenShareAudioNow);
            }
        }

        private void ApplySfuParticipantFields(Participant dto, bool includeRealtimeMediaState)
        {
            UserId = dto.UserId;
            SessionId = dto.SessionId;
            _publishedTracks.TryReplaceEnumsFromDtoCollection(dto.PublishedTracks, TrackTypeExt.ToPublicEnum);
            _publisherMutedTracks.Clear();
            TrackLookupPrefix = dto.TrackLookupPrefix;

            if (includeRealtimeMediaState)
            {
                ConnectionQuality = dto.ConnectionQuality.ToPublicEnum();
                IsSpeaking = dto.IsSpeaking;
                AudioLevel = dto.AudioLevel;
            }

            Name = dto.Name;
            Image = dto.Image;
            _roles.TryReplaceValuesFromDto(dto.Roles);
            _hasAppliedSfuSnapshot = true;
        }

        internal void ApplyRemoteTrackPublished(TrackType type, Participant participantSfuDto)
        {
            var wasAudio = IsRemotePublishedMediaEnabled(TrackType.Audio);
            var wasVideo = IsRemotePublishedMediaEnabled(TrackType.Video);
            var wasScreenShare = IsRemotePublishedMediaEnabled(TrackType.ScreenShare);
            var wasScreenShareAudio = IsRemotePublishedMediaEnabled(TrackType.ScreenShareAudio);

            if (participantSfuDto != null)
            {
                ApplySfuParticipantFields(participantSfuDto, includeRealtimeMediaState: false);
            }

            if (type != TrackType.Unspecified)
            {
                if (!_publishedTracks.Contains(type))
                {
                    _publishedTracks.Add(type);
                }

                _publisherMutedTracks.Remove(type);
                NotifyReceivedTrackPublisherEnabled(type, true);
            }

            RaisePublishedMediaChanges(wasAudio, wasVideo, wasScreenShare, wasScreenShareAudio);
        }

        internal void ApplyRemoteTrackUnpublished(TrackType type, Participant participantSfuDto)
        {
            var wasAudio = IsRemotePublishedMediaEnabled(TrackType.Audio);
            var wasVideo = IsRemotePublishedMediaEnabled(TrackType.Video);
            var wasScreenShare = IsRemotePublishedMediaEnabled(TrackType.ScreenShare);
            var wasScreenShareAudio = IsRemotePublishedMediaEnabled(TrackType.ScreenShareAudio);

            if (participantSfuDto != null)
            {
                ApplySfuParticipantFields(participantSfuDto, includeRealtimeMediaState: false);
            }

            if (type != TrackType.Unspecified)
            {
                _publishedTracks.Remove(type);
                _publisherMutedTracks.Remove(type);
                NotifyReceivedTrackPublisherEnabled(type, false);
                ClearTrackPausedByServer(type);

                if (type == TrackType.Video)
                {
                    ClearVideoTrack();
                }
            }

            SyncReceivedTracksAfterSnapshotDiff(wasAudio, wasVideo, wasScreenShare, wasScreenShareAudio);
            RaisePublishedMediaChanges(wasAudio, wasVideo, wasScreenShare, wasScreenShareAudio);
        }

        private void SyncReceivedTracksAfterSnapshotDiff(bool wasAudio, bool wasVideo, bool wasScreenShare,
            bool wasScreenShareAudio)
        {
            var audioNow = IsRemotePublishedMediaEnabled(TrackType.Audio);
            if (wasAudio != audioNow)
            {
                NotifyReceivedTrackPublisherEnabled(TrackType.Audio, audioNow);
            }

            var videoNow = IsRemotePublishedMediaEnabled(TrackType.Video);
            if (wasVideo != videoNow)
            {
                NotifyReceivedTrackPublisherEnabled(TrackType.Video, videoNow);
                if (!videoNow)
                {
                    ClearTrackPausedByServer(TrackType.Video);
                    ClearVideoTrack();
                }
            }

            var screenShareNow = IsRemotePublishedMediaEnabled(TrackType.ScreenShare);
            if (wasScreenShare != screenShareNow)
            {
                NotifyReceivedTrackPublisherEnabled(TrackType.ScreenShare, screenShareNow);
                if (!screenShareNow)
                {
                    ClearTrackPausedByServer(TrackType.ScreenShare);
                }
            }

            var screenShareAudioNow = IsRemotePublishedMediaEnabled(TrackType.ScreenShareAudio);
            if (wasScreenShareAudio != screenShareAudioNow)
            {
                NotifyReceivedTrackPublisherEnabled(TrackType.ScreenShareAudio, screenShareAudioNow);
            }
        }

        internal void ClearVideoTrack()
        {
            var track = _videoTrack;
            if (track == null)
            {
                return;
            }

            _videoTrack = null;
            _pausedTracks.Remove(TrackType.Video);
            track.Dispose();
        }

        internal void NotifyLocalPublishedMediaStateChanged(TrackType trackType, bool isEnabled)
        {
            if (_isDisposed || !TryToPublicMediaTrackKind(trackType, out var kind))
            {
                return;
            }

            PublishedMediaStateChanged.SafeInvoke(this, kind, isEnabled, Logs);
        }

        internal void Update()
        {
            _audioTrack?.Update();
            _videoTrack?.Update();
            _screenShareTrack?.Update();
            _screenShareAudioTrack?.Update();
            _mediaBindingCoordinator?.Update();
        }

        //StreamTodo: solve this better. IL2CPP fails to generate C++ code for TryConvertTo and fails with
        //"Attempting to call method 'StreamVideo.Libs.Serialization.NewtonsoftJsonSerializer::TryConvertTo<System.Single>' for which no ahead of time (AOT) code was generated."
        internal static void Dummy()
        {
            var serializer = new NewtonsoftJsonSerializer();
            serializer.TryConvertTo<float>("aa");
            serializer.TryConvertTo<int>("aa");
        }

        internal void SetTrack(TrackType type, MediaStreamTrack mediaStreamTrack, out IStreamTrack streamTrack,
            IRemoteVideoFrameReadinessProbe videoFrameReadinessProbe = null)
        {
#if STREAM_DEBUG_ENABLED
            Logs.Warning(
                $"[Participant] Local: {IsLocalParticipant} Session ID: {SessionId} set track of type {type}");
#endif

            BaseStreamTrack previousTrack = null;

            switch (type)
            {
                case TrackType.Unspecified:
                    throw new NotSupportedException();
                case TrackType.Audio:
                    if (_audioTrack != null)
                    {
                        Logs.WarningIfDebug("Audio track was already here");
                        previousTrack = _audioTrack;
                    }

                    streamTrack = _audioTrack = new StreamAudioTrack((AudioStreamTrack)mediaStreamTrack);
                    break;
                case TrackType.Video:
                    if (_videoTrack != null)
                    {
                        Logs.WarningIfDebug("Video track was already here");
                        previousTrack = _videoTrack;
                    }

                    var videoTrack = new StreamVideoTrack((VideoStreamTrack)mediaStreamTrack);
                    if (videoFrameReadinessProbe != null)
                    {
                        videoTrack.SetFrameReadinessProbe(videoFrameReadinessProbe);
                    }

                    streamTrack = _videoTrack = videoTrack;
                    break;
                case TrackType.ScreenShare:
                    if (_screenShareTrack != null)
                    {
                        previousTrack = _screenShareTrack;
                    }

                    var screenShareTrack = new StreamScreenShareTrack((VideoStreamTrack)mediaStreamTrack);
                    if (videoFrameReadinessProbe != null)
                    {
                        screenShareTrack.SetFrameReadinessProbe(videoFrameReadinessProbe);
                    }

                    streamTrack = _screenShareTrack = screenShareTrack;
                    break;
                case TrackType.ScreenShareAudio:
                    if (_screenShareAudioTrack != null)
                    {
                        previousTrack = _screenShareAudioTrack;
                    }

                    streamTrack = _screenShareAudioTrack = new StreamScreenShareAudioTrack((AudioStreamTrack)mediaStreamTrack);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(type), type, null);
            }

            var newBaseTrack = (BaseStreamTrack)streamTrack;
            newBaseTrack.Logs = Logs;

            if (_pausedTracks.Contains(type))
            {
                newBaseTrack.SetServerPaused(true);
            }

            // Rebind managed targets before disposing the replaced track and before raising TrackAdded so
            // stale cleanup cannot touch the new track and TrackAdded handlers can override managed bindings.
            NotifyCoordinatorTrackReplaced(type);
            previousTrack?.Dispose();

            TrackAdded.SafeInvoke(this, streamTrack, Logs);
        }

        // This is only called for remote participants
        internal void NotifyTrackEnabled(TrackType type, bool enabled)
        {
            var wasPublishedEnabled = IsRemotePublishedMediaEnabled(type);

            if (enabled)
            {
                _publisherMutedTracks.Remove(type);
            }
            else if (IsPublishingTrack(type))
            {
                _publisherMutedTracks.Add(type);
            }

            NotifyReceivedTrackPublisherEnabled(type, enabled);
            RaisePublishedMediaStateIfChanged(type, wasPublishedEnabled);
        }

        private void NotifyReceivedTrackPublisherEnabled(TrackType type, bool enabled)
        {
            var streamTrack = GetStreamTrack(type);
            if (streamTrack == null)
            {
                // Not an error, sometimes we receive tracks info from the API before webRTC triggers onTrack event
                return;
            }

#if STREAM_DEBUG_ENABLED
            Logs.Warning(
                $"[Participant] Local: {IsLocalParticipant}, Session ID: {SessionId} set track enabled of type {type} to {enabled}");
#endif

            //StreamTodo: this would break a track in the following scenario:
            // Host tracks are auto-enabled when joining the call -> VideoDeviceManager.SetEnabled(true) right after JoinCallAsync)
            // Join call by host and watcher
            // Disable track on host -> this causes watcher to disable the track as well
            // Leave the call as host and re-join -> the track is re-enabled on host side but watcher still has it disabled
            var effectiveChanged = streamTrack.SetPublisherEnabled(enabled);

            if (effectiveChanged)
            {
                TrackIsEnabledChanged.SafeInvoke(this, streamTrack, Logs);
            }
        }

        internal void SetTrackPausedByServer(TrackType trackType, bool paused)
        {
            bool changed;
            if (paused)
            {
                changed = _pausedTracks.Add(trackType);
            }
            else
            {
                changed = _pausedTracks.Remove(trackType);
            }

            if (changed)
            {
                var streamTrack = GetStreamTrack(trackType);
                if (streamTrack != null && streamTrack.SetServerPaused(paused))
                {
                    TrackIsEnabledChanged.SafeInvoke(this, streamTrack, Logs);
                }
            }
        }

        internal void ClearTrackPausedByServer(TrackType trackType)
        {
            if (_pausedTracks.Remove(trackType))
            {
                var streamTrack = GetStreamTrack(trackType);
                if (streamTrack != null && streamTrack.SetServerPaused(false))
                {
                    TrackIsEnabledChanged.SafeInvoke(this, streamTrack, Logs);
                }
            }
        }

        internal void SetIsPinned(bool isPinned) => IsPinned = isPinned;

        protected override string InternalUniqueId
        {
            get => SessionId;
            set => SessionId = value;
        }

        protected override StreamVideoCallParticipant Self => this;

        protected override Task UploadCustomDataAsync()
            => Client.SetParticipantCustomDataAsync(this, InternalCustomData.InternalDictionary);

        #region Tracks

        private StreamAudioTrack _audioTrack;
        private StreamVideoTrack _videoTrack;
        private StreamScreenShareTrack _screenShareTrack;
        private StreamScreenShareAudioTrack _screenShareAudioTrack;
        private ParticipantMediaBindingCoordinator _mediaBindingCoordinator;
        private LocalPreviewVideoBindingSource _localVideoSource;
        private bool _isDisposed;

        #endregion

        #region Sfu State

        private readonly List<TrackType> _publishedTracks = new List<TrackType>();
        private readonly HashSet<TrackType> _publisherMutedTracks = new HashSet<TrackType>();
        private readonly HashSet<TrackType> _pausedTracks = new HashSet<TrackType>();
        private readonly List<string> _roles = new List<string>();
        private bool _hasAppliedSfuSnapshot;
        private float _audioLevel;
        private bool _isSpeaking;

        #endregion

        private bool IsRemotePublishedMediaEnabled(TrackType trackType)
            => IsPublishingTrack(trackType) && !_publisherMutedTracks.Contains(trackType);

        private void RaisePublishedMediaChanges(bool wasAudio, bool wasVideo, bool wasScreenShare,
            bool wasScreenShareAudio)
        {
            RaisePublishedMediaStateIfChanged(TrackType.Audio, wasAudio);
            RaisePublishedMediaStateIfChanged(TrackType.Video, wasVideo);
            RaisePublishedMediaStateIfChanged(TrackType.ScreenShare, wasScreenShare);
            RaisePublishedMediaStateIfChanged(TrackType.ScreenShareAudio, wasScreenShareAudio);
        }

        private void RaisePublishedMediaStateIfChanged(TrackType trackType, bool wasEnabled)
        {
            if (_isDisposed || !TryToPublicMediaTrackKind(trackType, out var kind))
            {
                return;
            }

            var isEnabled = IsRemotePublishedMediaEnabled(trackType);
            if (isEnabled != wasEnabled)
            {
                PublishedMediaStateChanged.SafeInvoke(this, kind, isEnabled, Logs);
            }
        }

        private static bool TryToPublicMediaTrackKind(TrackType trackType, out ParticipantMediaTrackKind kind)
        {
            switch (trackType)
            {
                case TrackType.Audio:
                    kind = ParticipantMediaTrackKind.Audio;
                    return true;
                case TrackType.Video:
                    kind = ParticipantMediaTrackKind.Video;
                    return true;
                case TrackType.ScreenShare:
                    kind = ParticipantMediaTrackKind.ScreenShare;
                    return true;
                case TrackType.ScreenShareAudio:
                    kind = ParticipantMediaTrackKind.ScreenShareAudio;
                    return true;
                default:
                    kind = default;
                    return false;
            }
        }

        private BaseStreamTrack GetStreamTrack(TrackType type)
        {
            switch (type)
            {
                case TrackType.Unspecified:
                    throw new NotSupportedException();
                case TrackType.Audio: return _audioTrack;
                case TrackType.Video: return _videoTrack;
                case TrackType.ScreenShare: return _screenShareTrack;
                case TrackType.ScreenShareAudio: return _screenShareAudioTrack;
                default:
                    throw new ArgumentOutOfRangeException(nameof(type), type, null);
            }
        }

        private void ThrowIfDisposed()
        {
            if (_isDisposed)
            {
                throw new ObjectDisposedException(nameof(IStreamVideoCallParticipant));
            }
        }

        private ParticipantMediaBindingCoordinator GetOrCreateMediaBindingCoordinator()
            => _mediaBindingCoordinator ?? (_mediaBindingCoordinator = new ParticipantMediaBindingCoordinator());

        private IVideoMediaBindingSource GetCurrentVideoBindingSource()
        {
            if (IsLocalParticipant)
            {
                return _localVideoSource ?? (_localVideoSource = new LocalPreviewVideoBindingSource(LowLevelClient.RtcSession));
            }

            return _videoTrack;
        }

        private IVideoMediaBindingSource GetCurrentScreenShareBindingSource()
            => IsLocalParticipant ? null : _screenShareTrack;

        private void NotifyCoordinatorTrackReplaced(TrackType type)
        {
            if (_mediaBindingCoordinator == null || IsLocalParticipant)
            {
                return;
            }

            switch (type)
            {
                case TrackType.Video:
                    _mediaBindingCoordinator.OnVideoSourceReplaced(_videoTrack);
                    break;
                case TrackType.ScreenShare:
                    _mediaBindingCoordinator.OnScreenShareSourceReplaced(_screenShareTrack);
                    break;
                case TrackType.Audio:
                    _mediaBindingCoordinator.OnAudioTrackReplaced(_audioTrack);
                    break;
            }
        }

    }
}