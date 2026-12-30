using System;
using System.Collections.Generic;
using StreamVideo.v1.Sfu.Events;
using StreamVideo.Core.InternalDTO.Responses;
using StreamVideo.Core.Models.Sfu;
using StreamVideo.Core.State;
using StreamVideo.Core.State.Caches;
using StreamVideo.Core.StatefulModels;
using StreamVideo.Core.Utils;
using SfuCallState = StreamVideo.v1.Sfu.Models.CallState;
using SfuParticipant = StreamVideo.v1.Sfu.Models.Participant;
using SfuParticipantCount = StreamVideo.v1.Sfu.Models.ParticipantCount;

namespace StreamVideo.Core.Models
{
    public sealed class CallSession : IStateLoadableFrom<CallSessionResponseInternalDTO, CallSession>,
        IStateLoadableFrom<SfuCallState, CallSession>
    {
        internal CallSession()
        {
        }

        public IReadOnlyDictionary<string, DateTimeOffset> AcceptedBy => _acceptedBy;

        public DateTimeOffset? EndedAt { get; private set; }

        public string Id { get; private set; }

        /// <summary>
        /// In large calls, the list could be truncated in which
        /// case, the list of participants contains fewer participants
        /// than the counts returned in participant_count. Anonymous
        /// participants are **NOT** included in the list.
        /// </summary>
        public IReadOnlyList<IStreamVideoCallParticipant> Participants => _participants;

        //StreamTodo: what does string key represent?
        public IReadOnlyDictionary<string, int> ParticipantsCountByRole => _participantsCountByRole;

        public IReadOnlyDictionary<string, DateTimeOffset> RejectedBy => _rejectedBy;

        public DateTimeOffset? StartedAt { get; private set; }

        public DateTimeOffset? LiveEndedAt { get; private set; }

        public DateTimeOffset? LiveStartedAt { get; private set; }

        #region Sfu State

        public ParticipantCount ParticipantCount { get; private set; } = new ParticipantCount();

        #endregion

        /// <summary>
        /// Fired when a new participant is added to the <see cref="Participants"/> list.
        /// </summary>
        internal event Action<IStreamVideoCallParticipant> ParticipantAdded;

        /// <summary>
        /// Fired when a participant is removed from the <see cref="Participants"/> list.
        /// </summary>
        internal event Action<string, string> ParticipantRemoved;

        void IStateLoadableFrom<CallSessionResponseInternalDTO, CallSession>.LoadFromDto(
            CallSessionResponseInternalDTO dto, ICache cache)
        {
            var isNewSession = !string.IsNullOrEmpty(Id) &&
                               !string.IsNullOrEmpty(dto.Id) &&
                               !string.Equals(Id, dto.Id, StringComparison.Ordinal);
            if (isNewSession)
            {
                _countedRoleBySessionId.Clear();
                _sfuLeftSessionIds.Clear();
            }

            _acceptedBy.TryReplaceValuesFromDto(dto.AcceptedBy);
            EndedAt = dto.EndedAt;
            Id = dto.Id;

            // CallSessionResponseInternalDTO usually (or always?) contains no participants. Participants are updated from the SFU join response
            // But SFU response can arrive before API response, so we can't override participants here because this clears the list

            //StreamTODO: temp remove this. This seems to be only messing up the participants list. We're testing updating the participants only based on SFU data.
            // But we need to check how this will work with GetCall where there's not SFU connection

            // foreach (var dtoParticipant in dto.Participants)
            // {
            //     var participant = cache.TryCreateOrUpdate(dtoParticipant);
            //     if (!_participants.Contains(participant))
            //     {
            //         _participants.Add(participant);
            //     }
            // }

            _participantsCountByRole.TryReplaceValuesFromDto(dto.ParticipantsCountByRole);
            SyncCountedRolesWithSnapshot();
            _rejectedBy.TryReplaceValuesFromDto(dto.RejectedBy);
            StartedAt = dto.StartedAt;
            LiveEndedAt = dto.LiveEndedAt;
            LiveStartedAt = dto.LiveStartedAt;

            UpdateParticipantCountFromSessionInternal(dto.AnonymousParticipantCount, dto.ParticipantsCountByRole);
        }

        void IStateLoadableFrom<SfuCallState, CallSession>.LoadFromDto(SfuCallState dto, ICache cache)
        {
#if STREAM_DEBUG_ENABLED
            if (dto == null || cache == null || dto.Participants == null || dto.ParticipantCount == null)
            {
                throw new ArgumentNullException(
                    nameof(dto),
                    $"{nameof(CallSession)}.LoadFromDto(SfuCallState) precondition failed. " +
                    $"dto: {dto != null}, " +
                    $"cache: {cache != null}, " +
                    $"dto.Participants: {dto?.Participants != null} (count: {dto?.Participants?.Count ?? 0}), " +
                    $"dto.ParticipantCount: {dto?.ParticipantCount != null}, " +
                    $"dto.StartedAt: {dto?.StartedAt != null}, " +
                    $"dto.Pins: {dto?.Pins != null}");
            }
#endif

            if (dto.StartedAt != null)
            {
                StartedAt = dto.StartedAt.ToDateTimeOffset();
            }

            using (new HashSetPoolScope<string>(out var tempPrevSessionIds))
            using (new ListPoolScope<(string sessionId, string userId)>(out var tempRemovedParticipants))
            using (new HashSetPoolScope<string>(out var tempNewSessionIds))
            using (new ListPoolScope<StreamVideoCallParticipant>(out var nextParticipants))
            using (new ListPoolScope<(StreamVideoCallParticipant participant, StreamVideoCallParticipant.SfuSnapshotDiff diff)>(
                       out var pendingDiffs))
            {
                foreach (var p in _participants)
                {
                    tempPrevSessionIds.Add(p.SessionId);
                }

                // Apply snapshot fields before replacing _participants or raising track/media callbacks so listeners
                // never observe a half-rebuilt Participants roster during reconnect JoinResponse.
                // dto.CallState.Participants may not contain all participants
                try
                {
                    foreach (var dtoParticipant in dto.Participants)
                    {
                        var sessionId = dtoParticipant?.SessionId;
                        if (!string.IsNullOrEmpty(sessionId) && tempNewSessionIds.Contains(sessionId))
                        {
                            continue;
                        }

                        StreamVideoCallParticipant participant;
                        if (!string.IsNullOrEmpty(sessionId) && cache.CallParticipants.TryGet(sessionId, out var existing))
                        {
                            existing.ApplySfuSnapshotDeferred(dtoParticipant, includeRealtimeMediaState: true, out var diff);
                            pendingDiffs.Add((existing, diff));
                            participant = existing;
                        }
                        else
                        {
                            participant = cache.TryCreateOrUpdate(dtoParticipant);
                        }

                        if (tempNewSessionIds.Add(participant.SessionId))
                        {
                            _sfuLeftSessionIds.Remove(participant.SessionId);
                            nextParticipants.Add(participant);
                        }
                    }

                    // Treat SFU as the most updated source of truth for participants
                    _participants.Clear();
                    _participants.AddRange(nextParticipants);

                    foreach (var prevId in tempPrevSessionIds)
                    {
                        if (!tempNewSessionIds.Contains(prevId))
                        {
                            // Look up userId from cache before the participant is cleaned up
                            var userId = cache.CallParticipants.TryGet(prevId, out var removedP)
                                ? removedP.UserId
                                : string.Empty;
                            tempRemovedParticipants.Add((prevId, userId));
                            cache.CallParticipants.TryRemove(prevId);
                        }
                    }

                    ((IStateLoadableFrom<SfuParticipantCount, ParticipantCount>)ParticipantCount).LoadFromDto(
                        dto.ParticipantCount, cache);

                    foreach (var (participant, diff) in pendingDiffs)
                    {
                        participant.CompleteSfuSnapshotSync(diff);
                    }
                }
                finally
                {
                    for (var i = 0; i < pendingDiffs.Count; i++)
                    {
                        pendingDiffs[i].participant.ClearPendingVideoUnpublishSync();
                    }
                }

                foreach (var (sessionId, userId) in tempRemovedParticipants)
                {
                    ParticipantRemoved?.Invoke(sessionId, userId);
                }

                foreach (var p in _participants)
                {
                    if (!tempPrevSessionIds.Contains(p.SessionId))
                    {
                        ParticipantAdded?.Invoke(p);
                    }
                }
            }
        }

        internal bool UpdateFromSfu(ParticipantJoined participantJoined, ICache cache)
        {
            var dto = participantJoined?.Participant;
            if (dto == null)
            {
                return false;
            }

            StreamVideoCallParticipant participant;
            var publishedMediaChanged = false;
            var joinedAtChanged = false;
            if (!string.IsNullOrEmpty(dto.SessionId) && cache.CallParticipants.TryGet(dto.SessionId, out participant))
            {
                var previousJoinedAt = participant.JoinedAt;
                publishedMediaChanged = participant.UpdateFromSfu(dto);
                joinedAtChanged = participant.JoinedAt != previousJoinedAt;
            }
            else
            {
                participant = cache.TryCreateOrUpdate(dto);
            }

            if (participant != null && !string.IsNullOrEmpty(participant.SessionId))
            {
                _sfuLeftSessionIds.Remove(participant.SessionId);
            }

            if (!_participants.Contains(participant))
            {
                _participants.Add(participant);
                ParticipantAdded?.Invoke(participant);
                return false;
            }

            return publishedMediaChanged || joinedAtChanged;
        }

        /// <summary>
        /// Creates or updates a participant from an SFU participant DTO and ensures it's part of the session.
        /// Used for the large-call optimization where the SFU skips <c>ParticipantJoined</c> and only embeds the
        /// participant on the first <c>TrackPublished</c>/<c>TrackUnpublished</c> event.
        /// </summary>
        internal StreamVideoCallParticipant AddOrUpdateParticipantFromSfu(SfuParticipant participantDto, ICache cache)
        {
            var participant = cache.TryCreateOrUpdate(participantDto);

            if (participant != null && !string.IsNullOrEmpty(participant.SessionId))
            {
                _sfuLeftSessionIds.Remove(participant.SessionId);
            }

            if (!_participants.Contains(participant))
            {
                _participants.Add(participant);
                ParticipantAdded?.Invoke(participant);
            }

            return participant;
        }

        internal void UpdateFromSfu(HealthCheckResponse healthCheckResponse, ICache cache)
        {
            ((IStateLoadableFrom<SfuParticipantCount, ParticipantCount>)ParticipantCount).LoadFromDto(
                healthCheckResponse.ParticipantCount, cache);
        }

        internal void UpdateFromSfu(ParticipantLeft participantLeft, ICache cache)
        {
            var sessionId = participantLeft?.Participant?.SessionId;
            if (string.IsNullOrEmpty(sessionId))
            {
                return;
            }

            if (!cache.CallParticipants.TryGet(sessionId, out var participant))
            {
                participant = _participants.Find(p => p.SessionId == sessionId);
            }

            if (participant != null && participant.IsLocalParticipant)
            {
                return;
            }

            MarkSessionLeftOnSfu(sessionId);

            if (participant != null && _participants.Remove(participant))
            {
                ParticipantRemoved?.Invoke(sessionId, participantLeft.Participant.UserId);
                cache.CallParticipants.TryRemove(sessionId);
            }
        }

        internal void UpdateFromCoordinator(
            InternalDTO.Events.CallSessionParticipantCountsUpdatedEventInternalDTO participantCountsUpdated,
            LowLevelClient.CallingState callingState)
        {
            _participantsCountByRole.TryReplaceValuesFromDto(participantCountsUpdated.ParticipantsCountByRole);
            SyncCountedRolesWithSnapshot();
            UpdateParticipantCountFromCoordinator(participantCountsUpdated.AnonymousParticipantCount,
                participantCountsUpdated.ParticipantsCountByRole, callingState);
        }

        internal bool UpdateFromCoordinator(
            InternalDTO.Events.CallSessionParticipantJoinedEventInternalDTO participantJoined, ICache cache,
            LowLevelClient.CallingState callingState)
        {
            var participantDto = participantJoined?.Participant;
            if (participantDto == null || string.IsNullOrEmpty(participantDto.UserSessionId))
            {
                return false;
            }

            var sessionId = participantDto.UserSessionId;
            DateTimeOffset? previousJoinedAt = null;
            var hadExistingParticipant = false;
            if (cache.CallParticipants.TryGet(sessionId, out var existingParticipant))
            {
                hadExistingParticipant = true;
                previousJoinedAt = existingParticipant.JoinedAt;
            }

            var participant = cache.TryCreateOrUpdate(participantDto);
            if (participant == null)
            {
                return false;
            }

            var isNew = !_participants.Contains(participant);
            if (isNew)
            {
                _participants.Add(participant);
            }

            var role = !string.IsNullOrEmpty(participantDto.Role) ? participantDto.Role : participant.Role;
            if (_countedRoleBySessionId.TryGetValue(sessionId, out var previousCountedRole))
            {
                if (!string.IsNullOrEmpty(role) && !string.Equals(previousCountedRole, role, StringComparison.Ordinal))
                {
                    if (!string.IsNullOrEmpty(previousCountedRole))
                    {
                        DecrementRoleCount(previousCountedRole);
                    }

                    IncrementRoleCount(role);
                    _countedRoleBySessionId[sessionId] = role;
                }
            }
            else
            {
                if (!string.IsNullOrEmpty(role))
                {
                    IncrementRoleCount(role);
                    _countedRoleBySessionId[sessionId] = role;
                }
                else
                {
                    _countedRoleBySessionId[sessionId] = null;
                }
            }

            var anonymousCount = ParticipantCount != null ? (int)ParticipantCount.Anonymous : 0;
            UpdateParticipantCountFromCoordinator(anonymousCount, _participantsCountByRole, callingState);

            if (isNew)
            {
                ParticipantAdded?.Invoke(participant);
                return false;
            }

            return hadExistingParticipant && participant.JoinedAt != previousJoinedAt;
        }

        //StreamTODO: double-check this logic
        internal void UpdateFromCoordinator(
            InternalDTO.Events.CallSessionParticipantLeftEventInternalDTO participantLeft, ICache cache,
            LowLevelClient.CallingState callingState)
        {
            var participantDto = participantLeft?.Participant;
            if (participantDto == null || string.IsNullOrEmpty(participantDto.UserSessionId))
            {
                return;
            }

            var sessionId = participantDto.UserSessionId;
            var participant = cache.TryCreateOrUpdate(participantDto);
            if (participant == null)
            {
                return;
            }

            var wasRemoved = _participants.Remove(participant);
            _sfuLeftSessionIds.Remove(sessionId);

            string roleToDecrement = null;
            if (_countedRoleBySessionId.TryGetValue(sessionId, out var countedRole))
            {
                if (!string.IsNullOrEmpty(countedRole) &&
                    _participantsCountByRole.TryGetValue(countedRole, out var currentCount) &&
                    currentCount >= CountTrackedSessionsWithRole(countedRole))
                {
                    roleToDecrement = countedRole;
                }
            }
            else
            {
                var fallbackRole = !string.IsNullOrEmpty(participantDto.Role) ? participantDto.Role : participant.Role;
                if (!string.IsNullOrEmpty(fallbackRole) &&
                    _participantsCountByRole.TryGetValue(fallbackRole, out var currentCount) &&
                    currentCount > CountTrackedSessionsWithRole(fallbackRole))
                {
                    roleToDecrement = fallbackRole;
                }
            }

            _countedRoleBySessionId[sessionId] = null;

            if (!string.IsNullOrEmpty(roleToDecrement))
            {
                DecrementRoleCount(roleToDecrement);
            }

            var anonymousCount = ParticipantCount != null ? (int)ParticipantCount.Anonymous : 0;
            UpdateParticipantCountFromCoordinator(anonymousCount, _participantsCountByRole, callingState);

            if (wasRemoved)
            {
                ParticipantRemoved?.Invoke(participant.SessionId, participant.UserId);
            }
        }

        private readonly Dictionary<string, DateTimeOffset> _acceptedBy = new Dictionary<string, DateTimeOffset>();
        private readonly Dictionary<string, string> _countedRoleBySessionId = new Dictionary<string, string>();
        private readonly List<StreamVideoCallParticipant> _participants = new List<StreamVideoCallParticipant>();
        private readonly Dictionary<string, int> _participantsCountByRole = new Dictionary<string, int>();
        private readonly Dictionary<string, DateTimeOffset> _rejectedBy = new Dictionary<string, DateTimeOffset>();
        private readonly HashSet<string> _sfuLeftSessionIds = new HashSet<string>(StringComparer.Ordinal);

        private void IncrementRoleCount(string role)
        {
            if (_participantsCountByRole.TryGetValue(role, out var currentCount))
            {
                _participantsCountByRole[role] = currentCount + 1;
            }
            else
            {
                _participantsCountByRole[role] = 1;
            }
        }

        private void DecrementRoleCount(string role)
        {
            if (!_participantsCountByRole.TryGetValue(role, out var currentCount))
            {
                return;
            }

            var nextCount = Math.Max(0, currentCount - 1);
            if (nextCount == 0)
            {
                _participantsCountByRole.Remove(role);
            }
            else
            {
                _participantsCountByRole[role] = nextCount;
            }
        }

        private void MarkSessionLeftOnSfu(string sessionId)
        {
            if (_countedRoleBySessionId.TryGetValue(sessionId, out var countedRole) &&
                !string.IsNullOrEmpty(countedRole) &&
                (!_participantsCountByRole.TryGetValue(countedRole, out var currentCount) ||
                 currentCount < CountTrackedSessionsWithRole(countedRole)))
            {
                // A counts snapshot already dropped this session's role count before SFU ParticipantLeft arrived.
                _countedRoleBySessionId[sessionId] = null;
                _sfuLeftSessionIds.Remove(sessionId);
                return;
            }

            _sfuLeftSessionIds.Add(sessionId);
        }

        private void SyncCountedRolesWithSnapshot()
        {
            if (_sfuLeftSessionIds.Count > 0)
            {
                foreach (var sessionId in _sfuLeftSessionIds)
                {
                    _countedRoleBySessionId[sessionId] = null;
                }

                _sfuLeftSessionIds.Clear();
            }

            if (_countedRoleBySessionId.Count == 0)
            {
                return;
            }

            using (new ListPoolScope<string>(out var keysToClear))
            {
                foreach (var entry in _countedRoleBySessionId)
                {
                    var countedRole = entry.Value;
                    if (!string.IsNullOrEmpty(countedRole) &&
                        (!_participantsCountByRole.TryGetValue(countedRole, out var roleCount) ||
                         roleCount <= 0))
                    {
                        keysToClear.Add(entry.Key);
                    }
                }

                for (var i = 0; i < keysToClear.Count; i++)
                {
                    _countedRoleBySessionId[keysToClear[i]] = null;
                }
            }
        }

        private int CountTrackedSessionsWithRole(string role)
        {
            var count = 0;
            foreach (var entry in _countedRoleBySessionId)
            {
                if (string.Equals(entry.Value, role, StringComparison.Ordinal))
                {
                    count++;
                }
            }

            return count;
        }

        /// <summary>
        /// Updates the ParticipantCount based on session data (used when NOT connected to SFU)
        /// </summary>
        private void UpdateParticipantCountFromCoordinator(int anonymousParticipantCount,
            IReadOnlyDictionary<string, int> participantsCountByRole, LowLevelClient.CallingState callingState)
        {
            // When in JOINED state, we should use the participant count coming through
            // the SFU healthcheck event, as it's more accurate.
            if (callingState == LowLevelClient.CallingState.Joined)
            {
                return;
            }

            UpdateParticipantCountFromSessionInternal(anonymousParticipantCount, participantsCountByRole);
        }

        /// <summary>
        /// Updates the ParticipantCount based on session data.
        /// Includes anonymous participants in <see cref="ParticipantCount.Total"/> without double-counting
        /// if the backend also reports an <c>"anonymous"</c> entry in <paramref name="participantsCountByRole"/>.
        /// </summary>
        private void UpdateParticipantCountFromSessionInternal(int anonymousParticipantCount,
            IReadOnlyDictionary<string, int> participantsCountByRole)
        {
            const string anonymousRoleKey = "anonymous";

            var byRoleCount = 0;
            var roleAnonymousCount = 0;
            if (participantsCountByRole != null)
            {
                foreach (var entry in participantsCountByRole)
                {
                    if (string.Equals(entry.Key, anonymousRoleKey, StringComparison.OrdinalIgnoreCase))
                    {
                        roleAnonymousCount += Math.Max(0, entry.Value);
                    }
                    else
                    {
                        byRoleCount += Math.Max(0, entry.Value);
                    }
                }
            }

            var anonymous = anonymousParticipantCount > 0 ? anonymousParticipantCount : roleAnonymousCount;
            var nonAnonymous = Math.Max(byRoleCount, _participants.Count);
            var total = nonAnonymous + anonymous;

            var dto = new SfuParticipantCount
            {
                Total = (uint)total,
                Anonymous = (uint)anonymous
            };

            ((IStateLoadableFrom<SfuParticipantCount, ParticipantCount>)ParticipantCount)
                .LoadFromDto(dto, null);
        }

        internal void UpdateFromSfu(AudioLevelChanged audioLevelChanged)
        {
            foreach (var entry in audioLevelChanged.AudioLevels)
            {
                for (int i = 0; i < _participants.Count; i++)
                {
                    if (_participants[i].SessionId == entry.SessionId)
                    {
                        _participants[i].UpdateFromSfu(entry);
                    }
                }
            }
        }

        internal void UpdateFromSfu(ConnectionQualityChanged connectionQualityChanged)
        {
            foreach (var update in connectionQualityChanged.ConnectionQualityUpdates)
            {
                for (int i = 0; i < _participants.Count; i++)
                {
                    if (_participants[i].SessionId == update.SessionId)
                    {
                        _participants[i].UpdateFromSfu(update);
                    }
                }
            }
        }
    }
}