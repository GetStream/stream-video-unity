using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using StreamVideo.Core.InternalDTO.Responses;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Core.Models.Sfu;
using StreamVideo.Core.State;
using StreamVideo.Core.State.Caches;
using StreamVideo.Core.StatefulModels.Tracks;
using StreamVideo.Core.Utils;
using StreamVideo.Libs.Serialization;
using StreamVideo.v1.Sfu.Events;
using Unity.WebRTC;
using UnityEngine;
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

                if (_screenShareTrack != null)
                {
                    return _screenShareTrack.IsEnabled;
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

                return VideoTrack?.IsEnabled ?? false;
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

                return AudioTrack?.IsEnabled ?? false;
            }
        }

        #region Tracks

        //StreamTodo: VideoTrack, AudioTrack, ScreenShareTrack should be more specific types. Otherwise developer would have to usually cast it so there's no point in not doing this already
        public IStreamTrack AudioTrack => _audioTrack;
        public IStreamTrack VideoTrack => _videoTrack;
        public IStreamTrack ScreenShareTrack => _screenShareTrack;
        public IStreamTrack ScreenShareAudioTrack => _screenShareAudioTrack;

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
        
        public void SetIncomingVideoEnabled(bool enabled)
            => LowLevelClient.RtcSession.UpdateIncomingVideoRequested(SessionId, enabled);
        
        public void SetIncomingAudioEnabled(bool enabled)
            => LowLevelClient.RtcSession.UpdateIncomingAudioRequested(SessionId, enabled);

        public void UpdateRequestedVideoResolution(VideoResolution videoResolution)
            => LowLevelClient.RtcSession.UpdateRequestedVideoResolution(SessionId, videoResolution);

        public override string ToString()
            => $"{nameof(StreamVideoCallParticipant)} with User ID: {UserId} & Session ID: {SessionId}";

        void IDisposable.Dispose()
        {
#if STREAM_DEBUG_ENABLED
            Logs.Warning("[Participant] Disposing participant with Session ID: " + SessionId);
#endif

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
            UserId = dto.UserId;
            SessionId = dto.SessionId;
            _publishedTracks.TryReplaceEnumsFromDtoCollection(dto.PublishedTracks, TrackTypeExt.ToPublicEnum);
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
        }

        internal void Update()
        {
            _audioTrack?.Update();
            _videoTrack?.Update();
            _screenShareTrack?.Update();
            _screenShareAudioTrack?.Update();
        }

        //StreamTodo: solve this better. IL2CPP fails to generate C++ code for TryConvertTo and fails with
        //"Attempting to call method 'StreamVideo.Libs.Serialization.NewtonsoftJsonSerializer::TryConvertTo<System.Single>' for which no ahead of time (AOT) code was generated."
        internal static void Dummy()
        {
            var serializer = new NewtonsoftJsonSerializer();
            serializer.TryConvertTo<float>("aa");
            serializer.TryConvertTo<int>("aa");
        }

        internal void SetTrack(TrackType type, MediaStreamTrack mediaStreamTrack, out IStreamTrack streamTrack)
        {
#if STREAM_DEBUG_ENABLED
            Logs.Warning(
                $"[Participant] Local: {IsLocalParticipant} Session ID: {SessionId} set track of type {type}");
#endif

            switch (type)
            {
                case TrackType.Unspecified:
                    throw new NotSupportedException();
                case TrackType.Audio:

                    if (_audioTrack != null)
                    {
                        Logs.WarningIfDebug("Audio track was already here");
                        //StreamTODO: trigger TrackRemoved event? Or should we handle this internally? 
                        _audioTrack.Dispose();
                        _audioTrack = null;
                    }
                    
                    streamTrack = _audioTrack = new StreamAudioTrack((AudioStreamTrack)mediaStreamTrack);
                    break;
                case TrackType.Video:

                    if (_videoTrack != null)
                    {
                        Logs.WarningIfDebug("Video track was already here");
                        //StreamTODO: trigger TrackRemoved event? Or should we handle this internally? 
                        _videoTrack.Dispose();
                        _videoTrack = null;
                    }
                    
                    streamTrack = _videoTrack = new StreamVideoTrack((VideoStreamTrack)mediaStreamTrack);
                    break;
                case TrackType.ScreenShare:

                    if (_screenShareTrack != null)
                    {
                        _screenShareTrack.Dispose();
                        _screenShareTrack = null;
                    }
                    
                    streamTrack = _screenShareTrack = new StreamVideoTrack((VideoStreamTrack)mediaStreamTrack);
                    break;
                case TrackType.ScreenShareAudio:
                    
                    if (_screenShareAudioTrack != null)
                    {
                        _screenShareAudioTrack.Dispose();
                        _screenShareAudioTrack = null;
                    }
                    
                    streamTrack = _screenShareAudioTrack = new StreamAudioTrack((AudioStreamTrack)mediaStreamTrack);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(type), type, null);
            }

            ((BaseStreamTrack)streamTrack).Logs = Logs;

            if (_pausedTracks.Contains(type))
            {
                ((BaseStreamTrack)streamTrack).SetServerPaused(true);
            }

            TrackAdded.SafeInvoke(this, streamTrack, Logs);
        }

        // This is only called for remote participants
        internal void NotifyTrackEnabled(TrackType type, bool enabled)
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
            streamTrack.SetPublisherEnabled(enabled);

            //StreamTodo: we should trigger some event that track status changed
            TrackIsEnabledChanged.SafeInvoke(this, streamTrack, Logs);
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
                GetStreamTrack(trackType)?.SetServerPaused(paused);
            }
        }

        internal void ClearTrackPausedByServer(TrackType trackType)
        {
            if (_pausedTracks.Remove(trackType))
            {
                GetStreamTrack(trackType)?.SetServerPaused(false);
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
        private StreamVideoTrack _screenShareTrack;
        private StreamAudioTrack _screenShareAudioTrack;

        #endregion

        #region Sfu State

        private readonly List<TrackType> _publishedTracks = new List<TrackType>();
        private readonly HashSet<TrackType> _pausedTracks = new HashSet<TrackType>();
        private readonly List<string> _roles = new List<string>();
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

    }
}