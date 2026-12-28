using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using StreamVideo.v1.Sfu.Events;
using StreamVideo.v1.Sfu.Models;
using StreamVideo.Core.InternalDTO.Events;
using StreamVideo.Core.InternalDTO.Models;
using StreamVideo.Core.InternalDTO.Requests;
using StreamVideo.Core.InternalDTO.Responses;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Core.Models;
using StreamVideo.Core.QueryBuilders.Filters;
using StreamVideo.Core.QueryBuilders.Sort;
using StreamVideo.Core.State;
using StreamVideo.Core.State.Caches;
using StreamVideo.Core.StatefulModels.Tracks;
using StreamVideo.Core.BackgroundFilters;
using StreamVideo.Core.Utils;
using UnityEngine;
using TrackType = StreamVideo.Core.Models.Sfu.TrackType;
using ParticipantCount = StreamVideo.Core.Models.Sfu.ParticipantCount;

namespace StreamVideo.Core.StatefulModels
{
    public delegate void DominantSpeakerChangedHandler(IStreamVideoCallParticipant currentDominantSpeaker,
        IStreamVideoCallParticipant previousDominantSpeaker);

    public delegate void CallReactionAddedHandler(Reaction reaction, IStreamVideoCallParticipant participant);

    /// <summary>
    /// Represents a call during which participants can share: audio, video, screen
    /// </summary>
    internal sealed class StreamCall : StreamStatefulModelBase<StreamCall>,
        IUpdateableFrom<CallResponseInternalDTO, StreamCall>,
        IUpdateableFrom<GetCallResponseInternalDTO, StreamCall>,
        IUpdateableFrom<GetOrCreateCallResponseInternalDTO, StreamCall>,
        IUpdateableFrom<JoinCallResponseInternalDTO, StreamCall>,
        IUpdateableFrom<CallStateResponseFieldsInternalDTO, StreamCall>,
        IStreamCall
    {
        public event ParticipantTrackChangedHandler ParticipantTrackAdded;

        public event ParticipantJoinedHandler ParticipantJoined;
        public event ParticipantLeftHandler ParticipantLeft;

        public event DominantSpeakerChangedHandler DominantSpeakerChanged;

        public event Action PinnedParticipantsUpdated;

        public event Action SortedParticipantsUpdated;

        public event CallReactionAddedHandler ReactionAdded;

        public event Action RecordingStarted;
        public event Action RecordingStopped;

        public event Action LiveStarted;
        public event Action HLSBroadcastingStarted;
        public event Action HLSBroadcastingStopped;
        public event Action HLSBroadcastingFailed;
        public event Action<CallRecording> RecordingReady;
        public event Action RecordingFailed;

        //StreamTodo: rename to CustomEventReceived? It's a special kind of user-made event
        public event Action<CallEvent> EventReceived;

        public event Action Updated;

        public event Action<BackgroundFilterPerformance> BackgroundFilterPerformanceChanged
        {
            add
            {
                _backgroundFilterPerformanceChanged.Add(value);
                TryAttachBackgroundFilterEvents();
            }
            remove => _backgroundFilterPerformanceChanged.Remove(value);
        }

        public BackgroundFilter ActiveBackgroundFilter => FilterController?.ActiveFilter;

        public bool IsBackgroundFilterSupported => FilterController != null && FilterController.IsSupported;

        public IStreamCustomData CustomData => InternalCustomData;

        //StreamTodo: Maybe add OtherParticipants -> All participants except for the local participant?
        public IReadOnlyList<IStreamVideoCallParticipant> Participants => Session?.Participants;

        public ParticipantCount ParticipantCount => Session?.ParticipantCount;

        public bool IsLocalUserOwner
        {
            get
            {
                var localParticipant = Participants.FirstOrDefault(p => p.IsLocalParticipant);
                return CreatedBy.Id == localParticipant?.UserId;
            }
        }

        public IStreamVideoCallParticipant DominantSpeaker
        {
            get => _dominantSpeaker;
            private set
            {
                var prev = _dominantSpeaker;
                _dominantSpeaker = value;

                if (prev != value)
                {
                    UpdateSortedParticipants();
                    PreviousDominantSpeaker = prev;
                    DominantSpeakerChanged.SafeInvoke(value, prev, Logs);
                }
            }
        }

        public IStreamVideoCallParticipant PreviousDominantSpeaker { get; private set; }

        public IReadOnlyList<IStreamVideoCallParticipant> PinnedParticipants => _pinnedParticipants;
        public IEnumerable<IStreamVideoCallParticipant> SortedParticipants => _sortedParticipants;

        #region State

        public bool Backstage { get; private set; }

        public int JoinAheadTimeSeconds { get; private set; }

        public bool Captioning { get; private set; }

        public IReadOnlyList<string> BlockedUserIds => _blockedUserIds;
        public IReadOnlyList<OwnCapability> OwnCapabilities => _ownCapabilities;
        public IEnumerable<CallMember> Members => _members.Values;
        public IEnumerable<IStreamVideoUser> BlockedUsers => _blockedUsers;

        public string Cid { get; private set; }

        public DateTimeOffset CreatedAt { get; private set; }

        public IStreamVideoUser CreatedBy { get; private set; }

        /// <summary>
        /// Current session ID for the RTC session. This ID is regenerated each time the connection
        /// is reestablished (e.g., after a rejoin or migration). Use this to track the current
        /// active RTC session.
        /// </summary>
        public string CurrentSessionId { get; private set; }

        /// <summary>
        /// Custom data for this object
        /// </summary>
        //public System.Collections.Generic.Dictionary<string, object> Custom { get; set; } = new System.Collections.Generic.Dictionary<string, object>();
        //StreamTodo: ensure custom data is implemented by base type

        public CallEgress Egress { get; private set; }

        //StreamTodo: nullable? no date in DTO should resolve to null not 0000-00-00
        //StreamTodo: test if this is set when call ends, also test how it behaves if the call ID is reused
        /// <summary>
        /// Date/time when the call ended
        /// </summary>
        public DateTimeOffset EndedAt { get; private set; }

        /// <summary>
        /// Call ID
        /// </summary>
        public string Id { get; private set; }

        public CallIngress Ingress { get; private set; }

        public bool Recording { get; private set; }

        //StreamTodo: perhaps this should be part of IStreamCall state
        public CallSession Session
        {
            get => _session;
            private set
            {
                if (_session == value)
                {
                    return;
                }

                if (_session != null)
                {
                    _session.ParticipantAdded -= OnSessionParticipantAdded;
                    _session.ParticipantRemoved -= OnSessionParticipantRemoved;
                }

                _session = value;

                if (_session != null)
                {
                    _session.ParticipantAdded += OnSessionParticipantAdded;
                    _session.ParticipantRemoved += OnSessionParticipantRemoved;
                }
            }
        }

        public CallSettings Settings { get; private set; }

        //StreamTodo: nullable? no date in DTO should resolve to null not 0000-00-00
        /// <summary>
        /// Date/time when the call will start
        /// </summary>
        public DateTimeOffset StartsAt { get; private set; }

        public string Team { get; private set; }

        public bool Transcribing { get; private set; }

        /// <summary>
        /// The type of call
        /// </summary>
        public StreamCallType Type { get; private set; }

        /// <summary>
        /// Date/time of the last update
        /// </summary>
        public DateTimeOffset UpdatedAt { get; private set; }

        // Below don't belong to CallResponse

        public bool Created { get; private set; }

        //StreamTodo: should credentials be internal? 
        public Credentials Credentials { get; private set; }
        public string Duration { get; private set; }
        public CallMember Membership { get; private set; }

        #endregion

        #region State from SFU

        #endregion

        public Task GoLiveAsync() => GoLiveAsync(null);

        public Task GoLiveAsync(GoLiveOptions options) => Client.GoLiveAsync(this, options);

        public Task StopLiveAsync() => StopLiveAsync(null);

        public Task StopLiveAsync(StopLiveOptions options) => Client.StopLiveAsync(this, options);

        public async Task StartRecordingAsync()
        {
            await Client.StartRecordingAsync(this);
            ApplyRecordingState(true);
        }

        public async Task StopRecordingAsync()
        {
            await Client.StopRecordingAsync(this);
            ApplyRecordingState(false);
        }

        public async Task<IReadOnlyList<CallRecording>> ListRecordingsAsync()
        {
            var response = await LowLevelClient.InternalVideoClientApi.ListRecordingsAsync(Type, Id);
            if (response?.Recordings == null || response.Recordings.Count == 0)
            {
                return Array.Empty<CallRecording>();
            }

            var recordings = new CallRecording[response.Recordings.Count];
            for (var i = 0; i < response.Recordings.Count; i++)
            {
                recordings[i] = CallRecording.FromDto(response.Recordings[i]);
            }

            return recordings;
        }

        public async Task StartHLSAsync()
        {
            var response = await LowLevelClient.InternalVideoClientApi.StartBroadcastingAsync(Type, Id);
            ApplyHlsPlaylistUrl(response?.PlaylistUrl);
            NotifyUpdated();
        }

        public async Task StopHLSAsync()
        {
            await LowLevelClient.InternalVideoClientApi.StopBroadcastingAsync(Type, Id);
            MarkHlsBroadcastStopped();
            NotifyUpdated();
        }

        public Task MuteAllUsersAsync(bool audio, bool video, bool screenShare)
            => Client.MuteAllUsersAsync(this, audio, video, screenShare);

        public Task MuteUsersAsync(IEnumerable<string> userIds, bool audio, bool video, bool screenShare)
        {
            if (userIds == null || !userIds.Any())
            {
                throw new ArgumentException($"{nameof(userIds)} argument is null or empty.");
            }

            var body = new MuteUsersRequestInternalDTO
            {
                Audio = audio,
                MuteAllUsers = false,
                Screenshare = screenShare,
                UserIds = userIds.ToList(),
                Video = video
            };
            return LowLevelClient.InternalVideoClientApi.MuteUsersAsync(Type, Id, body);
        }

        public Task MuteUsersAsync(IEnumerable<IStreamVideoUser> users, bool audio, bool video, bool screenShare)
            => MuteUsersAsync(users.Select(u => u.Id), audio, video, screenShare);

        public Task MuteUsersAsync(IEnumerable<IStreamVideoCallParticipant> participants, bool audio, bool video,
            bool screenShare)
            => MuteUsersAsync(participants.Select(u => u.UserId), audio, video, screenShare);

        public Task MuteSelfAsync(bool audio, bool video, bool screenShare)
        {
            var localParticipant = Participants.Single(p => p.IsLocalParticipant);
            return MuteUsersAsync(new[] { localParticipant.UserId }, audio, video, screenShare);
        }

        public Task MuteOthersAsync(bool audio, bool video, bool screenShare)
        {
            var localParticipant = Participants.Single(p => p.IsLocalParticipant);
            var otherParticipants
                = Participants.Select(p => p.UserId).Where(id => id != localParticipant.UserId).ToArray();

            if (!otherParticipants.Any())
            {
                Logs.Warning($"`{nameof(MuteOthersAsync)}` request ignored - no other users in a call.");
                return Task.CompletedTask;
            }

            return MuteUsersAsync(otherParticipants, audio, video, screenShare);
        }

        public Task BlockUserAsync(string userId) => Client.BlockUserAsync(this, userId);

        public Task BlockUserAsync(IStreamVideoUser user) => Client.BlockUserAsync(this, user.Id);

        public Task BlockUserAsync(IStreamVideoCallParticipant participant)
            => Client.BlockUserAsync(this, participant.UserId);

        public Task UnblockUserAsync(string userId) => Client.UnblockUserAsync(this, userId);

        public Task UnblockUserAsync(IStreamVideoUser user) => Client.UnblockUserAsync(this, user.Id);

        public Task UnblockUserAsync(IStreamVideoCallParticipant participant)
            => Client.UnblockUserAsync(this, participant.UserId);

        /// <summary>
        /// Check if you currently have this permission
        /// </summary>
        /// <param name="permission">Permission to check</param>
        public bool HasPermissions(OwnCapability permission) => OwnCapabilities.Contains(permission);

        /// <summary>
        /// Request call host to grant you this permission
        /// </summary>
        /// <param name="permission">Requested permission</param>
        public Task RequestPermissionAsync(OwnCapability permission)
            => Client.RequestPermissionAsync(this, new List<string> { permission.ToString() });

        /// <summary>
        /// Request call host to grant you this permission
        /// </summary>
        /// <param name="permissions">Requested permission</param>
        public Task RequestPermissionsAsync(IEnumerable<OwnCapability> permissions)
            => Client.RequestPermissionAsync(this, permissions.Select(p => p.ToString()).ToList());

        //StreamTodo: p.ToString() will not work, we need to convert OwnCapability to string value defined in OwnCapabilityInternalEnum
        /// <summary>
        /// Grant permissions to a user in this call
        /// </summary>
        /// <param name="permissions">Permissions to grant</param>
        /// <param name="userId">User that will receive permissions</param>
        public Task GrantPermissionsAsync(IEnumerable<OwnCapability> permissions, string userId)
            => Client.UpdateUserPermissions(this, userId,
                grantPermissions: permissions.Select(p => p.ToString()).ToList(), revokePermissions: null);

        public Task GrantPermissionsAsync(IEnumerable<OwnCapability> permissions, IStreamVideoUser user)
            => GrantPermissionsAsync(permissions, user.Id);

        public Task GrantPermissionsAsync(IEnumerable<OwnCapability> permissions,
            IStreamVideoCallParticipant participant)
            => GrantPermissionsAsync(permissions, participant.UserId);

        /// <summary>
        /// Revoke permissions from a user in this call
        /// </summary>
        /// <param name="permissions">Permissions to revoke</param>
        /// <param name="userId">User that will have permissions revoked</param>
        public Task RevokePermissionsAsync(IEnumerable<OwnCapability> permissions, string userId)
            => Client.UpdateUserPermissions(this, userId,
                grantPermissions: null, revokePermissions: permissions.Select(p => p.ToString()).ToList());

        public Task RevokePermissionsAsync(IEnumerable<OwnCapability> permissions, IStreamVideoUser user)
            => RevokePermissionsAsync(permissions, user.Id);

        public Task RevokePermissionsAsync(IEnumerable<OwnCapability> permissions,
            IStreamVideoCallParticipant participant)
            => RevokePermissionsAsync(permissions, participant.UserId);

        public Task RemoveMembersAsync(IEnumerable<string> userIds)
            => LowLevelClient.InternalVideoClientApi.UpdateCallMembersAsync(Type, Id,
                new UpdateCallMembersRequestInternalDTO
                {
                    RemoveMembers = userIds.ToList(),
                });

        public Task RemoveMembersAsync(IEnumerable<IStreamVideoUser> users)
            => RemoveMembersAsync(users.Select(u => u.Id));

        public Task RemoveMembersAsync(IEnumerable<IStreamVideoCallParticipant> participants)
            => RemoveMembersAsync(participants.Select(u => u.UserId));

        public async Task<QueryMembersResult> QueryMembersAsync(IEnumerable<IFieldFilterRule> filters = null,
            CallMemberSort sort = null, int limit = 25, string prev = null, string next = null)
        {
            var request = new QueryCallMembersRequestInternalDTO
            {
                FilterConditions = filters?.Select(_ => _.GenerateFilterEntry()).ToDictionary(x => x.Key, x => x.Value),
                Id = Id,
                Limit = limit,
                Next = next,
                Prev = prev,
                Sort = sort?.ToSortParamRequestList(),
                Type = Type
            };

            var response = await LowLevelClient.InternalVideoClientApi.QueryMembersAsync(request);
            if (response == null || response.Members == null || response.Members.Count == 0)
            {
                return new QueryMembersResult();
            }

            var members = new List<CallMember>();
            foreach (var memberDto in response.Members)
            {
                var domain = new CallMember();
                var updateable = (IStateLoadableFrom<MemberResponseInternalDTO, CallMember>)domain;
                updateable.LoadFromDto(memberDto, Cache);
                members.Add(domain);
            }

            return new QueryMembersResult(members, response.Prev, response.Next);
        }

        public Task SendReactionAsync(string type)
            => LowLevelClient.InternalVideoClientApi.SendVideoReactionAsync(Type, Id,
                new SendReactionRequestInternalDTO
                {
                    Type = type
                });

        public Task SendReactionAsync(string type, string emojiCode, Dictionary<string, object> customData = null)
            => LowLevelClient.InternalVideoClientApi.SendVideoReactionAsync(Type, Id,
                new SendReactionRequestInternalDTO
                {
                    Custom = customData,
                    EmojiCode = emojiCode,
                    Type = type
                });

        public Task SendCustomEventAsync(Dictionary<string, object> eventData)
            => LowLevelClient.InternalVideoClientApi.SendEventAsync(Type, Id, new SendCallEventRequestInternalDTO
            {
                Custom = eventData
            });

        public Task AcceptAsync() => LowLevelClient.InternalVideoClientApi.AcceptCallAsync(Type, Id);

        public Task RejectAsync() => LowLevelClient.InternalVideoClientApi.RejectCallAsync(Type, Id);

        public Task LeaveAsync()
        {
            //StreamTodo: review if we need any of this - on Android leave() makes -> remove "ActiveCall" in client.state, camera.disable(), microphone.disable()
            return Client.LeaveCallAsync(this);
        }

        public Task EndAsync() => Client.EndCallAsync(this);

        public void PinLocally(IStreamVideoCallParticipant participant)
        {
            _localPinsSessionIds.Remove(participant.SessionId);
            _localPinsSessionIds.AddFirst(participant.SessionId);

            UpdatePinnedParticipants(out _);
        }

        public void UnpinLocally(IStreamVideoCallParticipant participant)
        {
            _localPinsSessionIds.Remove(participant.SessionId);

            UpdatePinnedParticipants(out _);
        }

        public bool IsPinnedLocally(IStreamVideoCallParticipant participant)
            => _localPinsSessionIds.Contains(participant.SessionId);

        public bool IsPinnedRemotely(IStreamVideoCallParticipant participant)
            => _serverPinsSessionIds.Contains(participant.SessionId);

        public bool IsPinned(IStreamVideoCallParticipant participant)
            => IsPinnedLocally(participant) || IsPinnedRemotely(participant);

        //StreamTodo: add to docs
        public bool TryGetCapabilitiesByRole(string role, out IReadOnlyList<string> capabilities)
        {
            if (!_capabilitiesByRole.ContainsKey(role))
            {
                capabilities = null;
                return false;
            }

            capabilities = _capabilitiesByRole[role];
            return true;
        }

        public Task UploadParticipantCustomDataAsync(IStreamVideoCallParticipant participant,
            Dictionary<string, object> internalCustomData)
        {
            GetOrCreateParticipantsCustomDataSection(participant, out var participantCustomData);

            // Replace StreamCall.CustomData section dedicated for participant with custom data coming from participant object
            participantCustomData.Clear();
            foreach (var keyValuePair in internalCustomData)
            {
                participantCustomData[keyValuePair.Key] = keyValuePair.Value;
            }

            return UploadCustomDataAsync();
        }

        public void SetBackgroundFilter(BackgroundFilter filter)
            => FilterController?.SetFilter(filter);

        public bool IsScreenShareSupported => LowLevelClient.RtcSession.IsScreenShareSupported;

        public bool IsLocalScreenSharing => LowLevelClient.RtcSession.IsLocalScreenSharing;

        public Task StartScreenShareAsync(CancellationToken cancellationToken = default)
            => StartScreenShareAsync(null, cancellationToken);

        public Task StartScreenShareAsync(ScreenShareOptions options, CancellationToken cancellationToken = default)
            => LowLevelClient.RtcSession.StartScreenShareAsync(options, cancellationToken);

        public Task StopScreenShareAsync() => LowLevelClient.RtcSession.StopScreenShareAsync();

        private void TryStopScreenShareIfCapabilityLost()
        {
            var session = Client?.InternalLowLevelClient?.RtcSession;
            session?.StopScreenShareIfCapabilityLost();
        }

        public IStreamVideoCallParticipant GetLocalParticipant()
        {
            if (Participants.Count == 0)
            {
                using (new StringBuilderPoolScope(out var tempSb))
                {
                    tempSb.AppendLine($"{nameof(GetLocalParticipant)} - no participants in the call.");
                    tempSb.AppendLine("Last operations leading to this state:");
                    foreach (var log in _tempLogs.GetLogs())
                    {
                        tempSb.AppendLine(log);
                    }

                    Logs.Error(tempSb.ToString());
                }

                return null;
            }

            var localParticipant = Participants.FirstOrDefault(p => p.IsLocalParticipant);
            if (localParticipant == null)
            {
                try
                {
                    using (new StringBuilderPoolScope(out var sb))
                    {
                        var currentSessionId = LowLevelClient.RtcSession.SessionId;
                        sb.AppendLine(
                            $"Local participant not found. Local Session ID: {currentSessionId}. Participants in the call:");
                        foreach (var p in Participants)
                        {
                            sb.AppendLine(
                                $" - UserId: {p.UserId}, SessionId: {p.SessionId}, IsLocalParticipant: {p.IsLocalParticipant}");
                        }

                        sb.AppendLine("Last operations leading to this state:");
                        foreach (var log in _tempLogs.GetLogs())
                        {
                            sb.AppendLine(log);
                        }

                        Logs.Error(sb.ToString());
                    }
                }
                catch (Exception e)
                {
                    Logs.Warning($"Error while generating log for {nameof(GetLocalParticipant)}: " + e.Message);
                }
            }

            return localParticipant;
        }

        void IUpdateableFrom<CallResponseInternalDTO, StreamCall>.UpdateFromDto(CallResponseInternalDTO dto,
            ICache cache)
        {
            var wasBefore = IsLocalParticipantIncluded();

            Backstage = dto.Backstage;
            if (Backstage)
            {
                _liveStartedNotified = false;
            }

            JoinAheadTimeSeconds = dto.JoinAheadTimeSeconds;
            Captioning = dto.Captioning;
            _blockedUserIds.TryReplaceValuesFromDto(dto.BlockedUserIds);
            Cid = dto.Cid;
            CreatedAt = dto.CreatedAt;
            // Stop-live and some call.updated payloads send created_by with an empty id.
            // Keep the creator already on the call instead of tracking a user with no id.
            if (dto.CreatedBy != null && !string.IsNullOrEmpty(dto.CreatedBy.Id))
            {
                CreatedBy = cache.TryCreateOrUpdate(dto.CreatedBy);
            }
            CurrentSessionId = dto.CurrentSessionId;
            Egress = cache.TryUpdateOrCreateFromDto(Egress, dto.Egress);
            EndedAt = dto.EndedAt;
            Id = dto.Id;
            Ingress = cache.TryUpdateOrCreateFromDto(Ingress, dto.Ingress);
            Recording = dto.Recording;
            if (dto.Session != null || Session == null)
            {
                Session = cache.TryUpdateOrCreateFromDto(Session, dto.Session);
            }
            Settings = cache.TryUpdateOrCreateFromDto(Settings, dto.Settings);
            StartsAt = dto.StartsAt;
            Team = dto.Team;
            Transcribing = dto.Transcribing;
            Type = new StreamCallType(dto.Type);
            UpdatedAt = dto.UpdatedAt;

            var isAfter = IsLocalParticipantIncluded();

            try
            {
                var localParticipantId = LowLevelClient.RtcSession.SessionId;
                // Ignore the IDE warning, this can be null
                if (dto.Session != null)
                {
                    using (new StringBuilderPoolScope(out var tempSb))
                    {
                        tempSb.Append(
                            $"`UpdateFromDto(CallResponseInternalDTO dto` - dto participants: {dto.Session.Participants?.Count}, call participants: {Session.Participants.Count}. ");
                        tempSb.Append(
                            $"IsLocalParticipantIncluded ({localParticipantId}) before: {wasBefore}, after: {isAfter}. ");
                        tempSb.Append("Dto participants:");
                        foreach (var p in dto.Session.Participants)
                        {
                            tempSb.Append($"[UserSessionId: {p.UserSessionId}, SessionId: {p.User?.Id}, ");
                        }

                        _tempLogs.Add(tempSb.ToString());
                    }
                }
            }
            catch (Exception e)
            {
                Logs.Warning("Failed to log participants in UpdateFromDto: " + e.Message);
            }

            // Depends on Session.Participants so load as last
            LoadCustomData(dto.Custom);
        }

        void IUpdateableFrom<GetCallResponseInternalDTO, StreamCall>.UpdateFromDto(GetCallResponseInternalDTO dto,
            ICache cache)
        {
            ((IUpdateableFrom<CallResponseInternalDTO, StreamCall>)this).UpdateFromDto(dto.Call, cache);

            _members.TryUpdateOrCreateFromDto(dto.Members, keySelector: dtoItem => dtoItem.UserId, Cache);
            Membership = cache.TryUpdateOrCreateFromDto(Membership, dto.Membership);
            _ownCapabilities.TryReplaceEnumStructsFromDtoCollection(dto.OwnCapabilities);
        }

        void IUpdateableFrom<GetOrCreateCallResponseInternalDTO, StreamCall>.UpdateFromDto(
            GetOrCreateCallResponseInternalDTO dto, ICache cache)
        {
            ((IUpdateableFrom<CallResponseInternalDTO, StreamCall>)this).UpdateFromDto(dto.Call, cache);

            Created = dto.Created;
            _members.TryUpdateOrCreateFromDto(dto.Members, keySelector: dtoItem => dtoItem.UserId, Cache);
            Membership = cache.TryUpdateOrCreateFromDto(Membership, dto.Membership);
            _ownCapabilities.TryReplaceEnumStructsFromDtoCollection(dto.OwnCapabilities);
        }

        void IUpdateableFrom<JoinCallResponseInternalDTO, StreamCall>.UpdateFromDto(JoinCallResponseInternalDTO dto,
            ICache cache)
        {
            ((IUpdateableFrom<CallResponseInternalDTO, StreamCall>)this).UpdateFromDto(dto.Call, cache);

            Created = dto.Created;
            Credentials = cache.TryUpdateOrCreateFromDto(Credentials, dto.Credentials);
            IsRtcTracingEnabled = dto.StatsOptions?.EnableRtcStats ?? false;

            _members.TryUpdateOrCreateFromDto(dto.Members, keySelector: dtoItem => dtoItem.UserId, Cache);
            Membership = cache.TryUpdateOrCreateFromDto(Membership, dto.Membership);
            _ownCapabilities.TryReplaceEnumStructsFromDtoCollection(dto.OwnCapabilities);
        }

        void IUpdateableFrom<CallStateResponseFieldsInternalDTO, StreamCall>.UpdateFromDto(
            CallStateResponseFieldsInternalDTO dto, ICache cache)
        {
            ((IUpdateableFrom<CallResponseInternalDTO, StreamCall>)this).UpdateFromDto(dto.Call, cache);

            _members.TryUpdateOrCreateFromDto(dto.Members, keySelector: dtoItem => dtoItem.UserId, Cache);
            Membership = cache.TryUpdateOrCreateFromDto(Membership, dto.Membership);
            _ownCapabilities.TryReplaceEnumStructsFromDtoCollection(dto.OwnCapabilities);
        }

        internal const string ParticipantsCustomDataPrefix = "pXwf2Z1mFOOEXV_participants_data";

        /// <summary>
        /// Unified session ID that persists for the entire duration of the call. Unlike <see cref="CurrentSessionId"/>,
        /// this ID remains constant across reconnections, rejoins, and SFU migrations. Used internally
        /// for tracking statistics and analytics for the entire call lifecycle from join to leave.
        /// </summary>
        internal string UnifiedSessionId { get; private set; }

        /// <summary>
        /// Whether peer connection and SFU traces are sent with the WebRTC stats. Set by the coordinator's
        /// stats_options.enable_rtc_stats in the join call response, a server-side app setting.
        /// Traces carry SDP, ICE candidates and IP addresses, so they stay off when the response doesn't enable them.
        /// </summary>
        internal bool IsRtcTracingEnabled { get; private set; }

        internal StreamCall(string uniqueId, ICacheRepository<StreamCall> repository,
            IStatefulModelContext context)
            : base(uniqueId, repository, context)
        {
            UnifiedSessionId = Guid.NewGuid().ToString();
        }

        internal void AttachBackgroundFilterEvents() => TryAttachBackgroundFilterEvents();

        internal void DetachBackgroundFilterEvents()
        {
            _backgroundFilterPerformanceChanged.Detach();
        }

        //StreamTodo: solve with a generic interface and best to be handled by cache layer
        internal void UpdateFromSfu(JoinResponse joinResponse)
        {
#if STREAM_DEBUG_ENABLED
            var wasBefore = IsLocalParticipantIncluded();
            
            var callState = joinResponse?.CallState;
            var preconditionFailed = joinResponse == null
                                     || callState == null
                                     || Cache == null
                                     || Session == null
                                     || callState.Pins == null
                                     || callState.Participants == null
                                     || callState.ParticipantCount == null;

            if (preconditionFailed)
            {
                using (new StringBuilderPoolScope(out var tempSb))
                {
                    tempSb.Append($"{nameof(StreamCall)}.{nameof(UpdateFromSfu)}(JoinResponse) precondition failed. ");
                    tempSb.Append($"joinResponse: {joinResponse != null}, ");
                    tempSb.Append($"Session: {Session != null}, ");
                    tempSb.Append($"Cache: {Cache != null}");

                    if (joinResponse != null)
                    {
                        tempSb.Append($", joinResponse.CallState: {callState != null}");

                        if (callState != null)
                        {
                            tempSb.Append($", CallState.Pins: {callState.Pins != null}");
                            tempSb.Append(
                                $", CallState.Participants: {callState.Participants != null} (count: {callState.Participants?.Count ?? 0})");
                            tempSb.Append($", CallState.ParticipantCount: {callState.ParticipantCount != null}");
                            tempSb.Append($", CallState.StartedAt: {callState.StartedAt != null}");
                        }
                    }

                    Logs.Error(tempSb.ToString());
                }
            }
#endif

            // Participant adds during the load must not replay a session id from the previous connection.
            // The selection is applied once below, after the roster matches this join response.
            _applyingJoinParticipants = true;
            try
            {
                Session ??= new CallSession();
                ((IStateLoadableFrom<CallState, CallSession>)Session).LoadFromDto(joinResponse.CallState, Cache);
                UpdateServerPins(joinResponse.CallState?.Pins);
            }
            finally
            {
                _applyingJoinParticipants = false;
            }

            // The SFU sends the current dominant speaker on the participant snapshots in this join response,
            // including after a reconnect. It does not send DominantSpeakerChanged until the speaker changes.
            // An event already handled on this connection is newer than that snapshot.
            if (!_dominantSpeakerEventBeforeJoin)
            {
                _dominantSpeakerSessionId = FindJoinDominantSpeakerSessionId(joinResponse.CallState);
            }

            _dominantSpeakerEventBeforeJoin = false;
            SetDominantSpeaker(FindParticipant(_dominantSpeakerSessionId));

#if STREAM_DEBUG_ENABLED
            var isAfter = IsLocalParticipantIncluded();

            try
            {
                var localParticipantId = LowLevelClient.RtcSession.SessionId;
                using (new StringBuilderPoolScope(out var tempSb))
                {
                    tempSb.Append("`UpdateFromSfu(JoinResponse joinResponse)` - ");
                    tempSb.Append(
                        $"IsLocalParticipantIncluded ({localParticipantId}) before: {wasBefore}, after: {isAfter}. ");
                    tempSb.Append("`UpdateFromSfu(JoinResponse joinResponse)` - joinResponse participants: ");
                    if (joinResponse.CallState != null && joinResponse.CallState.Participants != null)
                    {
                        foreach (var p in joinResponse.CallState.Participants)
                        {
                            tempSb.Append($"[UserId: {p.UserId}, SessionId: {p.SessionId}, ");
                        }
                    }
                    else
                    {
                        tempSb.Append("joinResponse.CallState not null:");
                        tempSb.Append(joinResponse.CallState != null);
                        tempSb.Append("joinResponse.CallState.Participants not null: ");
                        tempSb.Append(joinResponse.CallState?.Participants != null);
                        tempSb.Append("count: ");
                        tempSb.Append(joinResponse.CallState?.Participants?.Count);
                    }

                    _tempLogs.Add(tempSb.ToString());
                }
            }
            catch (Exception e)
            {
                Logs.Exception(e);
            }
#endif
        }

        internal void UpdateFromSfu(ParticipantJoined participantJoined, ICache cache)
        {
            Session.UpdateFromSfu(participantJoined, cache);
        }

        internal StreamVideoCallParticipant AddOrUpdateParticipantFromSfu(Participant participantDto, ICache cache)
            => Session.AddOrUpdateParticipantFromSfu(participantDto, cache);

        internal void UpdateFromSfu(ParticipantLeft participantLeft, ICache cache)
        {
            try
            {
                var sessionId = participantLeft?.Participant?.SessionId;
                if (!string.IsNullOrEmpty(sessionId)
                    && cache.CallParticipants.TryGet(sessionId, out var p)
                    && p.IsLocalParticipant)
                {
                    _tempLogs.Add(
                        "`UpdateFromSfu(ParticipantLeft participantLeft)` -  ERROR - local participant is leaving the call.");
                }
            }
            catch (Exception e)
            {
                Logs.Warning("Error when generating debug log: " + e.Message);
            }

            Session.UpdateFromSfu(participantLeft, cache);
        }

        internal void PrepareForSfuJoin()
        {
            // The next join response is the selection until DominantSpeakerChanged arrives on this connection.
            _dominantSpeakerEventBeforeJoin = false;
        }

        internal void UpdateFromSfu(DominantSpeakerChanged dominantSpeakerChanged, ICache cache)
        {
            _dominantSpeakerSessionId = string.IsNullOrEmpty(dominantSpeakerChanged.SessionId)
                ? null
                : dominantSpeakerChanged.SessionId;
            _dominantSpeakerEventBeforeJoin = true;
            SetDominantSpeaker(FindParticipant(_dominantSpeakerSessionId));
        }

        internal void UpdateFromSfu(PinsChanged pinsChanged, ICache cache)
        {
            UpdateServerPins(pinsChanged.Pins);
            UpdatePinnedParticipants(out _);
        }

        internal void UpdateFromSfu(HealthCheckResponse healthCheckResponse, ICache cache)
        {
            Session?.UpdateFromSfu(healthCheckResponse, cache);
        }

        internal void UpdateFromSfu(AudioLevelChanged audioLevelChanged)
        {
            Session?.UpdateFromSfu(audioLevelChanged);
        }

        internal void UpdateFromSfu(ConnectionQualityChanged connectionQualityChanged)
        {
            Session?.UpdateFromSfu(connectionQualityChanged);
        }

        internal void UpdateFromCoordinator(CallSessionParticipantCountsUpdatedEventInternalDTO eventData)
        {
            Session?.UpdateFromCoordinator(eventData, GetCoordinatorCallingState());
        }

        internal void UpdateFromCoordinator(CallSessionParticipantJoinedEventInternalDTO eventData, ICache cache)
        {
            // ParticipantJoined event is fired by CallSession via ParticipantAdded
            Session?.UpdateFromCoordinator(eventData, cache, GetCoordinatorCallingState());
        }

        internal void UpdateFromCoordinator(CallSessionParticipantLeftEventInternalDTO eventData, ICache cache)
        {
            // ParticipantLeft event is fired by CallSession via ParticipantRemoved
            Session?.UpdateFromCoordinator(eventData, cache, GetCoordinatorCallingState());
        }

        private CallingState GetCoordinatorCallingState()
        {
            var rtcSession = Client.InternalLowLevelClient.RtcSession;
            return rtcSession.ActiveCall == this ? rtcSession.CallState : CallingState.Idle;
        }

        //StreamTodo: missing TrackRemoved or perhaps we should not care whether a track was added/removed but only published/unpublished -> enabled/disabled
        internal void NotifyTrackAdded(IStreamVideoCallParticipant participant, IStreamTrack track)
            => ParticipantTrackAdded.SafeInvoke(participant, track, Logs);

        internal void NotifyCallEventReceived(CallEvent callEvent)
        {
            EventReceived.SafeInvoke(callEvent, Logs);
        }

        internal void UpdateCallFromDto(CallUpdatedEventInternalDTO callUpdatedEvent)
        {
            UpdateCapabilitiesByRole(callUpdatedEvent.CapabilitiesByRole);
            Cache.TryCreateOrUpdate(callUpdatedEvent.Call);

            Updated.SafeInvoke(Logs);
        }

        internal void UpdateCapabilitiesByRoleFromDto(
            CallMemberUpdatedPermissionEventInternalDTO callMemberUpdatedPermissionEvent)
            => UpdateCapabilitiesByRole(callMemberUpdatedPermissionEvent.CapabilitiesByRole);

        internal void UpdateMembersFromDto(CallCreatedEventInternalDTO callCreatedEvent)
            => UpdateMembersFromDto(callCreatedEvent.Members);

        internal void UpdateMembersFromDto(CallMemberAddedEventInternalDTO callMemberAddedEvent)
            => UpdateMembersFromDto(callMemberAddedEvent.Members);

        internal void UpdateMembersFromDto(CallMemberUpdatedEventInternalDTO callMemberUpdatedEvent)
            => UpdateMembersFromDto(callMemberUpdatedEvent.Members);

        internal void UpdateMembersFromDto(
            CallMemberUpdatedPermissionEventInternalDTO callMemberUpdatedPermissionEvent)
            => UpdateMembersFromDto(callMemberUpdatedPermissionEvent.Members);

        internal void UpdateMembersFromDto(CallNotificationEventInternalDTO callNotificationEvent)
            => UpdateMembersFromDto(callNotificationEvent.Members);

        internal void UpdateMembersFromDto(CallRingEventInternalDTO callRingEvent)
            => UpdateMembersFromDto(callRingEvent.Members);

        internal void UpdateMembersFromDto(CallMemberRemovedEventInternalDTO callMemberRemovedEvent)
        {
            foreach (var removedMemberId in callMemberRemovedEvent.Members)
            {
                if (_members.ContainsKey(removedMemberId))
                {
                    _members.Remove(removedMemberId);
                }
            }
        }

        //StreamTOdo: check why this is not handled by UpdateFromDto
        internal void UpdateOwnCapabilitiesFrom(
            UpdatedCallPermissionsEventInternalDTO updatedCallPermissionsEvent)
        {
            var ownCapabilities = updatedCallPermissionsEvent.OwnCapabilities;
            if (ownCapabilities == null || ownCapabilities.Count == 0)
            {
                return;
            }

            _ownCapabilities.TryReplaceEnumStructsFromDtoCollection(updatedCallPermissionsEvent.OwnCapabilities);
            TryStopScreenShareIfCapabilityLost();
        }

        /// <summary>
        /// Update own capabilities based on SFU call grants.
        /// Grants take precedence over coordinator-provided capabilities.
        /// </summary>
        internal void UpdateFromSfu(CallGrantsUpdated callGrantsUpdated)
        {
            var grants = callGrantsUpdated.CurrentGrants;
            if (grants == null)
            {
                return;
            }

            void SetCapability(OwnCapability capability, bool allowed)
            {
                var index = _ownCapabilities.IndexOf(capability);
                if (allowed && index < 0)
                {
                    _ownCapabilities.Add(capability);
                }
                else if (!allowed && index >= 0)
                {
                    _ownCapabilities.RemoveAt(index);
                }
            }

            //StreamTodo: we should probably expose an event OwnCapabilitiesChanged
            SetCapability(OwnCapability.SendAudio, grants.CanPublishAudio);
            SetCapability(OwnCapability.SendVideo, grants.CanPublishVideo);
            SetCapability(OwnCapability.ScreenShare, grants.CanScreenshare);
            TryStopScreenShareIfCapabilityLost();
        }

        internal void InternalHandleCallRecordingStartedEvent(CallReactionEventInternalDTO callReactionEvent)
        {
            var reaction = new Reaction();
            Cache.TryUpdateOrCreateFromDto(reaction, callReactionEvent.Reaction);

            //StreamTodo: NullReferenceException here because _client is never set
            var participant
                = Client.InternalLowLevelClient.RtcSession.ActiveCall.Participants.FirstOrDefault(p
                    => p.UserId == reaction.User.Id);
            if (participant == null)
            {
                Logs.ErrorIfDebug(
                    $"Failed to find participant for reaction. UserId: {reaction.User.Id}, Participants: " +
                    string.Join(", ",
                        Client.InternalLowLevelClient.RtcSession.ActiveCall.Participants.Select(p => p.UserId)));
                return;
            }

            //StreamTodo: Android also keeps track of reactions per participant, each participant has reactions collections

            ReactionAdded.SafeInvoke(reaction, participant, Logs);
        }

        internal void InternalHandleCallRecordingStartedEvent(
            CallRecordingStartedEventInternalDTO callRecordingStartedEvent)
        {
            ApplyRecordingState(true);
            RecordingStarted.SafeInvoke(Logs);
        }

        internal void InternalHandleCallRecordingStoppedEvent(
            CallRecordingStoppedEventInternalDTO callRecordingStoppedEvent)
        {
            ApplyRecordingState(false);
            RecordingStopped.SafeInvoke(Logs);
        }

        internal void NotifyLiveStarted()
        {
            if (_liveStartedNotified)
            {
                return;
            }

            _liveStartedNotified = true;
            LiveStarted.SafeInvoke(Logs);
        }

        internal void ApplyHlsBroadcastingStarted(CallHLSBroadcastingStartedEventInternalDTO eventData)
        {
            if (eventData?.Call != null)
            {
                Cache.TryCreateOrUpdate(eventData.Call);
            }

            ApplyHlsPlaylistUrl(eventData?.HlsPlaylistUrl);
            NotifyUpdated();
            HLSBroadcastingStarted.SafeInvoke(Logs);
        }

        internal void ApplyHlsBroadcastingStopped()
        {
            MarkHlsBroadcastStopped();
            NotifyUpdated();
            HLSBroadcastingStopped.SafeInvoke(Logs);
        }

        internal void ApplyHlsBroadcastingFailed()
        {
            MarkHlsBroadcastStopped();
            NotifyUpdated();
            HLSBroadcastingFailed.SafeInvoke(Logs);
        }

        internal void NotifyRecordingReady(CallRecording recording)
            => RecordingReady.SafeInvoke(recording, Logs);

        internal void NotifyRecordingFailed()
            => RecordingFailed.SafeInvoke(Logs);

        internal void NotifyUpdated()
            => Updated.SafeInvoke(Logs);

        private void ApplyRecordingState(bool recording)
        {
            if (Recording == recording)
            {
                return;
            }

            Recording = recording;
            NotifyUpdated();
        }

        private void ApplyHlsPlaylistUrl(string playlistUrl)
        {
            if (Egress == null)
            {
                Egress = new CallEgress();
            }

            Egress.ApplyHlsPlaylistUrl(playlistUrl);
        }

        private void MarkHlsBroadcastStopped()
        {
            Egress?.MarkHlsBroadcastStopped();
        }

        internal void NotifyTrackStateChanged(StreamVideoCallParticipant participant, TrackType trackType,
            bool isEnabled)
            => UpdateSortedParticipants();

        internal void RefreshSortedParticipants()
            => UpdateSortedParticipants();

        protected override string InternalUniqueId
        {
            get => Cid;
            set => Cid = value;
        }

        protected override StreamCall Self => this;

        protected override Task UploadCustomDataAsync()
        {
            return InternalUpdateCallAsync(new UpdateCallRequestInternalDTO
            {
                Custom = InternalCustomData.InternalDictionary
            });
        }

        protected override void OnCustomDataLoaded()
        {
            base.OnCustomDataLoaded();
            LoadParticipantsCustomData();
        }

        private Task InternalUpdateCallAsync(UpdateCallRequestInternalDTO request)
            => LowLevelClient.InternalVideoClientApi.UpdateCallAsync(Type, Id, request);

        #region State

        //StreamTodo: is this always in sync with _blockedUsers? 
        private readonly List<string> _blockedUserIds = new List<string>();

        // Below is not part of call response

        private readonly Dictionary<string, CallMember> _members = new Dictionary<string, CallMember>();
        private readonly List<OwnCapability> _ownCapabilities = new List<OwnCapability>();

        //StreamTodo: update this from BlockedUserEvent & UnblockedUserEvent + what about the initial state when we join? We only receive _blockedUserIds
        private readonly List<StreamVideoUser> _blockedUsers = new List<StreamVideoUser>();

        private readonly LinkedList<string> _localPinsSessionIds = new LinkedList<string>();
        private readonly List<string> _serverPinsSessionIds = new List<string>();

        private readonly List<IStreamVideoCallParticipant>
            _pinnedParticipants = new List<IStreamVideoCallParticipant>();

        private readonly List<IStreamVideoCallParticipant>
            _sortedParticipants = new List<IStreamVideoCallParticipant>();

        private readonly CallParticipantComparer _participantComparer = new CallParticipantComparer();

        private readonly Dictionary<string, List<string>> _capabilitiesByRole = new Dictionary<string, List<string>>();

        private readonly DebugLogBuffer _tempLogs = new DebugLogBuffer();

        #endregion

        private readonly StreamCallType _type;

        private CallSession _session;
        private string _id;
        private IStreamVideoCallParticipant _dominantSpeaker;

        // Survives the participant being absent. The SFU does not send another event when the same session returns.
        private string _dominantSpeakerSessionId;

        private bool _dominantSpeakerEventBeforeJoin;
        private bool _applyingJoinParticipants;
        private bool _liveStartedNotified;

        private readonly CallScopedControllerEvent<BackgroundFilterPerformance> _backgroundFilterPerformanceChanged
            = new CallScopedControllerEvent<BackgroundFilterPerformance>();

        private void OnSessionParticipantAdded(IStreamVideoCallParticipant participant)
        {
            if (!_applyingJoinParticipants
                && participant != null
                && _dominantSpeakerSessionId != null
                && participant.SessionId == _dominantSpeakerSessionId)
            {
                SetDominantSpeaker((StreamVideoCallParticipant)participant);
            }

            if (IsActiveCall)
            {
                LowLevelClient?.RtcSession?.NotifyParticipantJoined(participant.SessionId);
            }
            UpdateSortedParticipants();
            ParticipantJoined.SafeInvoke(participant, Logs);
        }

        private void OnSessionParticipantRemoved(string sessionId, string userId)
        {
            if (_dominantSpeaker != null && _dominantSpeaker.SessionId == sessionId)
            {
                ((StreamVideoCallParticipant)_dominantSpeaker).IsDominantSpeaker = false;
                DominantSpeaker = null;
            }

            _localPinsSessionIds.RemoveAll(sessionId);
            _serverPinsSessionIds.RemoveAll(pin => pin == sessionId);

            UpdatePinnedParticipants(out var updatedSortedParticipants);
            if (!updatedSortedParticipants)
            {
                UpdateSortedParticipants();
            }

            Cache.CallParticipants.TryRemove(sessionId);

            ParticipantLeft.SafeInvoke(sessionId, userId, Logs);

            if (IsActiveCall)
            {
                LowLevelClient?.RtcSession?.NotifyParticipantLeft(sessionId);
            }
        }

        private StreamVideoCallParticipant FindParticipant(string sessionId)
        {
            var participants = Participants;
            if (participants == null)
            {
                return null;
            }

            for (var i = 0; i < participants.Count; i++)
            {
                if (participants[i].SessionId == sessionId)
                {
                    return (StreamVideoCallParticipant)participants[i];
                }
            }

            return null;
        }

        private static string FindJoinDominantSpeakerSessionId(CallState callState)
        {
            var snapshots = callState?.Participants;
            if (snapshots == null)
            {
                return null;
            }

            for (var i = 0; i < snapshots.Count; i++)
            {
                var snapshot = snapshots[i];
                if (snapshot != null && snapshot.IsDominantSpeaker && !string.IsNullOrEmpty(snapshot.SessionId))
                {
                    return snapshot.SessionId;
                }
            }

            return null;
        }

        private void SetDominantSpeaker(StreamVideoCallParticipant match)
        {
            var participants = Participants;
            var flagsChanged = false;
            if (participants != null)
            {
                for (var i = 0; i < participants.Count; i++)
                {
                    var callParticipant = (StreamVideoCallParticipant)participants[i];
                    var isDominantSpeaker = callParticipant == match;
                    if (callParticipant.IsDominantSpeaker == isDominantSpeaker)
                    {
                        continue;
                    }

                    callParticipant.IsDominantSpeaker = isDominantSpeaker;
                    flagsChanged = true;
                }
            }

            // Set the flags before assigning DominantSpeaker. The setter sorts when the selected participant changes.
            // When the same participant is selected again and a flag was wrong, sort once here as well.
            var speakerUnchanged = _dominantSpeaker == match;
            DominantSpeaker = match;
            if (speakerUnchanged && flagsChanged)
            {
                UpdateSortedParticipants();
            }
        }

        private void UpdateServerPins(IEnumerable<Pin> pins)
        {
            _serverPinsSessionIds.Clear();

            if (pins == null)
            {
                return;
            }

            foreach (var pin in pins)
            {
                _serverPinsSessionIds.Add(pin.SessionId);
            }
        }

        private void UpdatePinnedParticipants(out bool sortedParticipants)
        {
            _pinnedParticipants.Clear();

            //StreamTodo: use hashset pool to optimize
            foreach (var participant in Participants)
            {
                if (_serverPinsSessionIds.Contains(participant.SessionId))
                {
                    _pinnedParticipants.Add(participant);
                }
            }

            foreach (var participant in Participants)
            {
                if (_localPinsSessionIds.Contains(participant.SessionId))
                {
                    _pinnedParticipants.Add(participant);
                }
            }

            //StreamTodo: optimize
            var anyChanged = false;
            foreach (var participant in Participants)
            {
                var prevIsPinned = participant.IsPinned;
                var isPinned = IsPinned(participant);

                if (prevIsPinned != isPinned)
                {
                    ((StreamVideoCallParticipant)participant).SetIsPinned(isPinned);
                    anyChanged = true;
                }
            }

            if (!anyChanged)
            {
                sortedParticipants = false;
                return;
            }

            sortedParticipants = true;
            UpdateSortedParticipants();
            PinnedParticipantsUpdated.SafeInvoke(Logs);
        }

        private void UpdateSortedParticipants()
        {
            using (new ListPoolScope<IStreamVideoCallParticipant>(out var previousOrder))
            {
                for (var i = 0; i < _sortedParticipants.Count; i++)
                {
                    previousOrder.Add(_sortedParticipants[i]);
                }

                _sortedParticipants.Clear();

                var participants = Participants;
                if (participants != null)
                {
                    for (var i = 0; i < participants.Count; i++)
                    {
                        _sortedParticipants.Add(participants[i]);
                    }
                }

                _participantComparer.Reset();
                var sorted = _sortedParticipants
                    .OrderBy(participant => participant, _participantComparer)
                    .ToList();
                _sortedParticipants.Clear();
                _sortedParticipants.AddRange(sorted);

                if (previousOrder.Count == _sortedParticipants.Count)
                {
                    var orderChanged = false;
                    for (var i = 0; i < previousOrder.Count; i++)
                    {
                        if (!ReferenceEquals(previousOrder[i], _sortedParticipants[i]))
                        {
                            orderChanged = true;
                            break;
                        }
                    }

                    if (!orderChanged)
                    {
                        return;
                    }
                }
            }

            SortedParticipantsUpdated.SafeInvoke(Logs);
        }

        private void UpdateMembersFromDto(IEnumerable<MemberResponseInternalDTO> membersDtos)
        {
            _members.TryUpdateOrCreateFromDto(membersDtos, keySelector: dtoItem => dtoItem.UserId, Cache);
        }

        private void UpdateCapabilitiesByRole(Dictionary<string, List<string>> capabilitiesByRole)
        {
            using (new ListPoolScope<string>(out var tempRolesToRemove))
            {
                foreach (var role in _capabilitiesByRole.Keys)
                {
                    if (!capabilitiesByRole.ContainsKey(role))
                    {
                        tempRolesToRemove.Add(role);
                    }
                }

                foreach (var role in tempRolesToRemove)
                {
                    _capabilitiesByRole.Remove(role);
                }
            }

            foreach (var roleCapabilities in capabilitiesByRole)
            {
                if (!_capabilitiesByRole.ContainsKey(roleCapabilities.Key))
                {
                    _capabilitiesByRole[roleCapabilities.Key] = new List<string>();
                }

                _capabilitiesByRole[roleCapabilities.Key].Clear();
                _capabilitiesByRole[roleCapabilities.Key].AddRange(roleCapabilities.Value);
            }

            //StreamTodo: according to description in CallUpdatedEventInternalDTO we should use also update the _ownCapabilities here based on the user role
        }

        private void LoadParticipantsCustomData()
        {
            if (Session == null || Session.Participants == null)
            {
                return;
            }

            foreach (StreamVideoCallParticipant p in Participants)
            {
                GetOrCreateParticipantsCustomDataSection(p, out var participantCustomData);
                p.LoadCustomDataFromOwningCallCustomData(participantCustomData);
            }
        }

        /// <summary>
        /// <see cref="StreamVideoCallParticipant"/> model currently doesn't support custom data, but we're creating a custom section in <see cref="StreamCall"/> custom data to use for participants.
        /// </summary>
        private void GetOrCreateParticipantsCustomDataSection(IStreamVideoCallParticipant participant,
            out Dictionary<string, object> participantCustomData)
        {
            if (!InternalCustomData.TryGet<Dictionary<string, Dictionary<string, object>>>(ParticipantsCustomDataPrefix,
                    out var allParticipantsCustomData))
            {
                allParticipantsCustomData = new Dictionary<string, Dictionary<string, object>>();

                InternalCustomData.InternalDictionary[ParticipantsCustomDataPrefix] = allParticipantsCustomData;
            }

            // TryGet uses json conversion and hence always returns a new instance of Dictionary<string, object>
            InternalCustomData.InternalDictionary[ParticipantsCustomDataPrefix] = allParticipantsCustomData;

            if (!allParticipantsCustomData.ContainsKey(participant.SessionId))
            {
                allParticipantsCustomData[participant.SessionId] = new Dictionary<string, object>();
            }

            participantCustomData = allParticipantsCustomData[participant.SessionId];
        }

        private BackgroundFilterController FilterController
            => LowLevelClient?.RtcSession?.BackgroundFilterController;

        private bool IsActiveCall => LowLevelClient?.RtcSession?.ActiveCall == this;

        private void TryAttachBackgroundFilterEvents()
        {
            var controller = FilterController;
            if (controller == null || !IsActiveCall)
            {
                return;
            }

            _backgroundFilterPerformanceChanged.Attach(
                h => controller.PerformanceChanged += h,
                h => controller.PerformanceChanged -= h);
        }

        private bool IsLocalParticipantIncluded()
        {
            if (Session == null || Session.Participants == null || Session.Participants.Count == 0)
            {
                return false;
            }

            return Session.Participants.FirstOrDefault(p => p.IsLocalParticipant) != null;
        }
    }
}