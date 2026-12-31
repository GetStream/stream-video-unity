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

                return IsPublishingTrack(TrackType.ScreenShare);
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

                return IsPublishingTrack(TrackType.Video);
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

                return IsPublishingTrack(TrackType.Audio);
            }
        }

        #region Tracks

        public StreamAudioTrack AudioTrack => _audioTrack;
        public StreamVideoTrack VideoTrack => _videoTrack;
        public StreamScreenShareTrack ScreenShareTrack => _screenShareTrack;
        public StreamScreenShareAudioTrack ScreenShareAudioTrack => _screenShareAudioTrack;

        #endregion

        #region State

        public DateTimeOffset? JoinedAt { get; private set; }

        public string Role { get; private set; }

        public IStreamVideoUser User { get; private set; }

        #endregion

        #region Sfu State

        public string UserId { get; private set; }

        public string SessionId { get; private set; }
        public IEnumerable<TrackType> PublishedTracks => _publishedTracks;

        internal string TrackLookupPrefix { get; private set; }
        public ConnectionQuality ConnectionQuality { get; private set; }

        internal bool IsPublishingTrack(TrackType trackType) => _publishedTracks.Contains(trackType);

        internal void AddPublishedTrack(TrackType trackType)
        {
            if (!_publishedTracks.Contains(trackType))
            {
                _publishedTracks.Add(trackType);
            }
        }

        internal void RemovePublishedTrack(TrackType trackType) => _publishedTracks.Remove(trackType);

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
            if (!IsLocalParticipant && !HasPendingVideoUnpublishSync && _videoTrack != null &&
                !LowLevelClient.RtcSession.ShouldSubscribeToRemoteVideo(this))
            {
                ClearVideoTrack(requireFreshFrameOnReattach: !IsPublishingTrack(TrackType.Video));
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
            if (!JoinedAt.HasValue && dto.JoinedAt != default)
            {
                JoinedAt = dto.JoinedAt;
            }

            if (!string.IsNullOrEmpty(dto.Role))
            {
                Role = dto.Role;
            }

            var hasValidIncomingUser = dto.User != null && !string.IsNullOrEmpty(dto.User.Id);
            if (hasValidIncomingUser)
            {
                var user = cache?.TryCreateOrUpdate(dto.User);
                if (user != null)
                {
                    User = user;
                }
            }

            if (!string.IsNullOrEmpty(dto.UserSessionId))
            {
                SessionId = dto.UserSessionId;
            }

            if (string.IsNullOrEmpty(UserId) && !string.IsNullOrEmpty(User?.Id))
            {
                UserId = User.Id;
            }

            if (hasValidIncomingUser && !string.IsNullOrEmpty(dto.User.Name))
            {
                Name = dto.User.Name;
            }
            else if (string.IsNullOrEmpty(Name) && !string.IsNullOrEmpty(User?.Name))
            {
                Name = User.Name;
            }

            if (hasValidIncomingUser && !string.IsNullOrEmpty(dto.User.Image))
            {
                Image = dto.User.Image;
            }
            else if (string.IsNullOrEmpty(Image) && !string.IsNullOrEmpty(User?.Image))
            {
                Image = User.Image;
            }

            //StreamTodo: verify if we're using every piece of data received from API/SFU responses to update this object
        }

        //StreamTodo: solve with a generic interface and best to be handled by cache layer
        internal bool UpdateFromSfu(Participant dto)
            => ApplySfuParticipant(dto, includeRealtimeMediaState: true);

        // Identity and published tracks only. Speaking, audio level, and connection quality stay on
        // their own SFU events. Dominant speaker is written only by the call.
        internal bool UpdateIdentityFromSfu(Participant dto)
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

        internal readonly struct SfuSnapshotDiff
        {
            internal SfuSnapshotDiff(bool shouldSyncTracks, bool includeRealtimeMediaState, bool nextIsSpeaking,
                float nextAudioLevel)
            {
                ShouldSyncTracks = shouldSyncTracks;
                IncludeRealtimeMediaState = includeRealtimeMediaState;
                NextIsSpeaking = nextIsSpeaking;
                NextAudioLevel = nextAudioLevel;
            }

            internal bool ShouldSyncTracks { get; }
            internal bool IncludeRealtimeMediaState { get; }
            internal bool NextIsSpeaking { get; }
            internal float NextAudioLevel { get; }
        }

        internal bool HasPendingVideoUnpublishSync => _hasPendingVideoUnpublishSync;

        internal void ClearPendingVideoUnpublishSync() => _hasPendingVideoUnpublishSync = false;

        internal bool ApplySfuSnapshotDeferred(Participant dto, bool includeRealtimeMediaState,
            out SfuSnapshotDiff diff)
        {
            var wasAudio = !IsLocalParticipant && IsPublishingTrack(TrackType.Audio);
            var wasVideo = !IsLocalParticipant && IsPublishingTrack(TrackType.Video);
            var wasScreenShare = !IsLocalParticipant && IsPublishingTrack(TrackType.ScreenShare);
            var wasScreenShareAudio = !IsLocalParticipant && IsPublishingTrack(TrackType.ScreenShareAudio);

            ApplySfuParticipantFields(dto, includeRealtimeMediaState);

            var isRemote = !IsLocalParticipant;
            var hasReceivedTracks = _audioTrack != null || _videoTrack != null || _screenShareTrack != null ||
                                    _screenShareAudioTrack != null;
            var shouldSyncTracks = isRemote && (hasReceivedTracks || _pausedTracks.Count > 0);
            _hasPendingVideoUnpublishSync = shouldSyncTracks && !IsPublishingTrack(TrackType.Video) &&
                                            (wasVideo || _videoTrack != null);

            diff = new SfuSnapshotDiff(
                shouldSyncTracks: shouldSyncTracks,
                includeRealtimeMediaState: includeRealtimeMediaState,
                nextIsSpeaking: dto.IsSpeaking,
                nextAudioLevel: dto.AudioLevel);

            if (!isRemote)
            {
                return false;
            }

            return wasAudio != IsPublishingTrack(TrackType.Audio)
                   || wasVideo != IsPublishingTrack(TrackType.Video)
                   || wasScreenShare != IsPublishingTrack(TrackType.ScreenShare)
                   || wasScreenShareAudio != IsPublishingTrack(TrackType.ScreenShareAudio);
        }

        internal void CompleteSfuSnapshotSync(SfuSnapshotDiff diff)
        {
            try
            {
                if (diff.IncludeRealtimeMediaState)
                {
                    IsSpeaking = diff.NextIsSpeaking;
                    AudioLevel = diff.NextAudioLevel;
                }

                if (diff.ShouldSyncTracks && !IsLocalParticipant)
                {
                    ReconcileReceivedTracksWithPublishedState();
                }
            }
            finally
            {
                _hasPendingVideoUnpublishSync = false;
            }
        }

        private bool ApplySfuParticipant(Participant dto, bool includeRealtimeMediaState)
        {
            var anyPublishedChanged = ApplySfuSnapshotDeferred(dto, includeRealtimeMediaState, out var diff);
            CompleteSfuSnapshotSync(diff);
            return anyPublishedChanged;
        }

        private void ReconcileReceivedTracksWithPublishedState()
        {
            var audioNow = IsPublishingTrack(TrackType.Audio);
            NotifyTrackEnabled(TrackType.Audio, audioNow);
            if (!audioNow)
            {
                ClearTrackPausedByServer(TrackType.Audio);
            }

            var videoNow = IsPublishingTrack(TrackType.Video);
            _hasPendingVideoUnpublishSync = false;
            NotifyTrackEnabled(TrackType.Video, videoNow);
            if (!videoNow)
            {
                ClearTrackPausedByServer(TrackType.Video);
                ClearVideoTrack(requireFreshFrameOnReattach: true);
            }

            var screenShareNow = IsPublishingTrack(TrackType.ScreenShare);
            NotifyTrackEnabled(TrackType.ScreenShare, screenShareNow);
            if (!screenShareNow)
            {
                ClearTrackPausedByServer(TrackType.ScreenShare);
            }

            var screenShareAudioNow = IsPublishingTrack(TrackType.ScreenShareAudio);
            NotifyTrackEnabled(TrackType.ScreenShareAudio, screenShareAudioNow);
            if (!screenShareAudioNow)
            {
                ClearTrackPausedByServer(TrackType.ScreenShareAudio);
            }
        }

        private void ApplySfuParticipantFields(Participant dto, bool includeRealtimeMediaState)
        {
            if (!string.IsNullOrEmpty(dto.UserId))
            {
                UserId = dto.UserId;
            }

            if (!string.IsNullOrEmpty(dto.SessionId))
            {
                SessionId = dto.SessionId;
            }

            if (!JoinedAt.HasValue && dto.JoinedAt != null)
            {
                JoinedAt = dto.JoinedAt.ToDateTimeOffset();
            }

            _publishedTracks.TryReplaceEnumsFromDtoCollection(dto.PublishedTracks, TrackTypeExt.ToPublicEnum);
            if (!string.IsNullOrEmpty(dto.TrackLookupPrefix))
            {
                TrackLookupPrefix = dto.TrackLookupPrefix;
            }

            if (includeRealtimeMediaState)
            {
                ConnectionQuality = dto.ConnectionQuality.ToPublicEnum();
            }

            if (!string.IsNullOrEmpty(dto.Name))
            {
                Name = dto.Name;
            }

            if (!string.IsNullOrEmpty(dto.Image))
            {
                Image = dto.Image;
            }

            if (User == null && !string.IsNullOrEmpty(UserId) &&
                Cache?.Users != null && Cache.Users.TryGet(UserId, out var cachedUser))
            {
                User = cachedUser;
            }

            if (string.IsNullOrEmpty(Name) && !string.IsNullOrEmpty(User?.Name))
            {
                Name = User.Name;
            }

            if (string.IsNullOrEmpty(Image) && !string.IsNullOrEmpty(User?.Image))
            {
                Image = User.Image;
            }

            _roles.TryReplaceValuesFromDto(dto.Roles);
        }

        internal void ApplyRemoteTrackPublished(TrackType type, Participant participantSfuDto)
        {
            if (IsLocalParticipant)
            {
                return;
            }

            var wasVideo = IsPublishingTrack(TrackType.Video);

            if (participantSfuDto != null)
            {
                ApplySfuParticipantFields(participantSfuDto, includeRealtimeMediaState: false);
            }

            if (type != TrackType.Unspecified && !_publishedTracks.Contains(type))
            {
                _publishedTracks.Add(type);
            }

            _hasPendingVideoUnpublishSync = !IsPublishingTrack(TrackType.Video) && (wasVideo || _videoTrack != null);
            try
            {
                if (type != TrackType.Unspecified)
                {
                    NotifyTrackEnabled(type, true);
                }

                ReconcileReceivedTracksWithPublishedState();
            }
            finally
            {
                _hasPendingVideoUnpublishSync = false;
            }
        }

        internal void ApplyRemoteTrackUnpublished(TrackType type, Participant participantSfuDto)
        {
            if (IsLocalParticipant)
            {
                return;
            }

            var wasVideo = IsPublishingTrack(TrackType.Video);

            if (participantSfuDto != null)
            {
                ApplySfuParticipantFields(participantSfuDto, includeRealtimeMediaState: false);
            }

            if (type != TrackType.Unspecified)
            {
                _publishedTracks.Remove(type);
            }

            _hasPendingVideoUnpublishSync = type != TrackType.Video && !IsPublishingTrack(TrackType.Video) &&
                                            (wasVideo || _videoTrack != null);
            try
            {
                if (type != TrackType.Unspecified)
                {
                    NotifyTrackEnabled(type, false);
                    ClearTrackPausedByServer(type);

                    if (type == TrackType.Video)
                    {
                        ClearVideoTrack(requireFreshFrameOnReattach: true);
                    }
                }

                ReconcileReceivedTracksWithPublishedState();
            }
            finally
            {
                _hasPendingVideoUnpublishSync = false;
            }
        }

        internal void ClearVideoTrack(bool requireFreshFrameOnReattach = false)
        {
            var track = _videoTrack;
            if (track == null)
            {
                return;
            }

            var nativeTrack = track.NativeTrack;
            _videoTrack = null;
            _pausedTracks.Remove(TrackType.Video);
            track.Dispose();

            if (!IsLocalParticipant && !string.IsNullOrEmpty(SessionId))
            {
                LowLevelClient?.RtcSession?.RememberDetachedVideoTrack(SessionId, nativeTrack,
                    requireFreshFrameOnReattach);
            }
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
            IRemoteVideoFrameReadinessProbe videoFrameReadinessProbe = null, bool requireFreshFrame = false)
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
                    if (!IsLocalParticipant && !string.IsNullOrEmpty(SessionId))
                    {
                        LowLevelClient?.RtcSession?.ForgetDetachedVideoTrack(SessionId);
                    }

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

            if (!IsLocalParticipant)
            {
                newBaseTrack.SetPublisherEnabled(IsPublishingTrack(type));
            }

            if (_pausedTracks.Contains(type))
            {
                newBaseTrack.SetServerPaused(true);
            }

            if (requireFreshFrame && streamTrack is BaseStreamVideoTrack baseVideoTrack)
            {
                baseVideoTrack.RequireFreshFrameBeforeDisplay();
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
            if (IsLocalParticipant)
            {
                return;
            }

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
            if (trackType == TrackType.Unspecified || IsLocalParticipant)
            {
                return;
            }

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
            if (trackType == TrackType.Unspecified)
            {
                return;
            }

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
        private readonly HashSet<TrackType> _pausedTracks = new HashSet<TrackType>();
        private readonly List<string> _roles = new List<string>();
        private bool _hasPendingVideoUnpublishSync;
        private float _audioLevel;
        private bool _isSpeaking;

        #endregion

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