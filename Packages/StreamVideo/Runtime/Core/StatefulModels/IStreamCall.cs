using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using StreamVideo.Core.Models;
using StreamVideo.Core.Models.Sfu;
using StreamVideo.Core.QueryBuilders.Filters;
using StreamVideo.Core.QueryBuilders.Sort;
using StreamVideo.Core.State;
using UnityEngine;

namespace StreamVideo.Core.StatefulModels
{
    /// <summary>
    /// Represents a call session where participants can share audio and video streams.
    /// This interface is SDK-implemented (consumer-only); 1.x releases may add members.
    /// </summary>
    public interface IStreamCall : IHasCustomData
    {
        /// <summary>
        /// A new participant joined the call
        /// </summary>
        event ParticipantJoinedHandler ParticipantJoined;
        
        /// <summary>
        /// A participant left the call
        /// </summary>
        event ParticipantLeftHandler ParticipantLeft;
        
        /// <summary>
        /// A track was added for a participant in the call
        /// </summary>
        event ParticipantTrackChangedHandler ParticipantTrackAdded;

        /// <summary>
        /// The most actively speaking participant in the call has changed
        /// </summary>
        event DominantSpeakerChangedHandler DominantSpeakerChanged;

        /// <summary>
        /// Notifies that a user added a reaction to this call.
        /// The sender is <see cref="Reaction.User"/>; reaction events are user-scoped and do not carry a <c>session_id</c>.
        /// </summary>
        event Action<Reaction> ReactionAdded;
        
        /// <summary>
        /// Notifies that the <see cref="PinnedParticipants"/> collection was updated
        /// </summary>
        event Action PinnedParticipantsUpdated;
        
        /// <summary>
        /// A recording of this call started. Raised after <see cref="Recording"/> is updated.
        /// </summary>
        event Action<CallRecordingEvent> RecordingStarted;
        
        /// <summary>
        /// A recording of this call stopped. Raised after <see cref="Recording"/> is updated.
        /// </summary>
        event Action<CallRecordingEvent> RecordingStopped;

        /// <summary>
        /// The call went live. Raised after <see cref="Backstage"/> is updated.
        /// </summary>
        event Action LiveStarted;

        /// <summary>
        /// HLS broadcasting started. Raised after <see cref="Egress"/> is updated.
        /// </summary>
        event Action HLSBroadcastingStarted;

        /// <summary>
        /// HLS broadcasting stopped. Raised after <see cref="Egress"/> is updated.
        /// </summary>
        event Action HLSBroadcastingStopped;

        /// <summary>
        /// HLS broadcasting failed. Raised after <see cref="Egress"/> is updated.
        /// </summary>
        event Action HLSBroadcastingFailed;

        /// <summary>
        /// A recording is ready to list or play. The recording URL can expire and may be signed.
        /// </summary>
        event Action<CallRecording> RecordingReady;

        /// <summary>
        /// A recording of this call failed. Raised after <see cref="Recording"/> is updated.
        /// </summary>
        event Action<CallRecordingEvent> RecordingFailed;
        
        /// <summary>
        /// Notifies that the <see cref="SortedParticipants"/> collection was updated
        /// </summary>
        event Action SortedParticipantsUpdated;
        
        /// <summary>
        /// Event fired when a custom call event is received.
        /// </summary>
        event Action<CustomCallEvent> CustomEventReceived;
        
        /// <summary>
        /// Event fired when call data was updated
        /// </summary>
        event Action Updated;

        /// <summary>
        /// Event fired when the server ended this call (via the coordinator <c>call.ended</c> event).
        /// Raised for both watched calls and the active call after call state (including <see cref="EndedAt"/>) is updated.
        /// </summary>
        event Action Ended;

        /// <summary>
        /// Event fired when <see cref="BlockedUserIds"/> changes due to a call refresh or a block/unblock event.
        /// </summary>
        event Action BlockedUserIdsChanged;
        
        /// <summary>
        /// Participants are users that are currently in the call. You can also get all users associated with the call via <see cref="Members"/>
        /// </summary>
        IReadOnlyList<IStreamVideoCallParticipant> Participants { get; }

        /// <summary>
        /// Participant that are pinned to this call sorted by the time they were pinned.
        /// Locally pinned participants are first, then the participant pinned remotely (by other participants with appropriate permissions).
        /// Any update to this collection will trigger the <see cref="PinnedParticipantsUpdated"/> event.
        /// </summary>
        IReadOnlyList<IStreamVideoCallParticipant> PinnedParticipants { get; }

        /// <summary>
        /// Participants sorted by:
        /// - anyone who is pinned (locally pinned first, then remotely pinned)
        /// - anyone who is screen-sharing
        /// - dominant speaker
        /// - all other video participants
        /// - audio only participants
        /// Any update to this collection will trigger the <see cref="SortedParticipantsUpdated"/> event.
        /// </summary>
        IEnumerable<IStreamVideoCallParticipant> SortedParticipants { get; }
        
        ParticipantCount ParticipantCount { get; }

        /// <summary>
        /// The participant selected by the latest <see cref="DominantSpeakerChanged"/> event or by the SFU join response.
        /// Null while that participant is not in the call. When that same session joins, the selection is applied again.
        /// The selection is cleared when the latest event or join response names nobody in the call.
        /// The event passes this same value.
        /// </summary>
        IStreamVideoCallParticipant DominantSpeaker { get; }

        /// <summary>
        /// The participant who was the dominant speaker before the latest change.
        /// </summary>
        IStreamVideoCallParticipant PreviousDominantSpeaker { get; }

        IReadOnlyList<OwnCapability> OwnCapabilities { get; }

        /// <summary>
        /// Call ID
        /// </summary>
        string Id { get; }

        /// <summary>
        /// The unique identifier for a call - this is a combined <see cref="Type"/> and <see cref="Id"/> in format -> type:id
        /// </summary>
        string Cid { get; }

        /// <summary>
        /// The type of call. The type determines the permissions schema used. You can pick from predefined types or create your own in the dashboard (https://dashboard.getstream.io/) 
        /// </summary>
        StreamCallType Type { get; }

        /// <summary>
        /// Does the user of this client own the call
        /// </summary>
        bool IsLocalUserOwner { get; }
        
        /// <summary>
        /// Members are users permanently associated with the call. This includes users who haven't joined the call.
        /// So for example you create a call and invite "Jane", "Peter", and "Steven" but only "Jane" joins the call.
        /// All three will be members but only "Jane" will be a participant. You can get call participants with <see cref="Participants"/>
        /// </summary>
        IEnumerable<CallMember> Members { get; }
        
        /// <summary>
        /// True while at least one recording of any type is currently active on this call.
        /// </summary>
        bool Recording { get; }
        
        /// <summary>
        /// IDs of users currently blocked in this call.
        /// Changes raise <see cref="BlockedUserIdsChanged"/>.
        /// </summary>
        IReadOnlyList<string> BlockedUserIds { get; }
        CallSettings Settings { get; }
        bool Backstage { get; }

        /// <summary>
        /// Seconds before <see cref="StartsAt"/> when viewers may join while the call is in backstage.
        /// </summary>
        int JoinAheadTimeSeconds { get; }

        /// <summary>
        /// True when closed captions are running.
        /// </summary>
        bool Captioning { get; }

        /// <summary>
        /// True when transcription is running.
        /// </summary>
        bool Transcribing { get; }

        /// <summary>
        /// Current call session, including live start/end timestamps and participant counts.
        /// Null before a session exists.
        /// </summary>
        CallSession Session { get; }

        /// <summary>
        /// Date/time of creation
        /// </summary>
        DateTimeOffset CreatedAt { get; }

        /// <summary>
        /// Date/time of the last update
        /// </summary>
        DateTimeOffset UpdatedAt { get; }

        /// <summary>
        /// Date/time when the call is scheduled to start, or <c>null</c> if not set.
        /// </summary>
        DateTimeOffset? StartsAt { get; }

        /// <summary>
        /// Date/time when the call ended, or <c>null</c> if the call has not ended.
        /// </summary>
        DateTimeOffset? EndedAt { get; }

        string Team { get; }

        /// <summary>
        /// The user that created the call
        /// </summary>
        IStreamVideoUser CreatedBy { get; }

        CallIngress Ingress { get; }

        CallEgress Egress { get; }

        /// <summary>
        /// Leave the active call without ending it. Other participants will remain connected.
        /// When this call is currently active, performs best-effort local cleanup and teardown without throwing on
        /// network or teardown errors, and removes this call from watched-call reconnect restoration.
        /// Call <see cref="StopWatching"/> after leaving (or inside <see cref="IStreamVideoClient.CallLeft"/>)
        /// if you also want to suppress remaining coordinator updates for this call on the current connection.
        /// When this call is not currently active (including a watched, non-active call), this method is a safe no-op
        /// and does not stop watching; call <see cref="StopWatching"/> to stop watching a non-active call.
        /// Throws <see cref="InvalidOperationException"/> if this handle belongs to a previous client session
        /// (for example after <see cref="IStreamVideoClient.DisconnectAsync"/> or switching users),
        /// or <see cref="ObjectDisposedException"/> if the client has been disposed.
        /// If you wish to end the call for all participants you can use <see cref="EndAsync"/>.
        /// </summary>
        Task LeaveAsync();

        /// <summary>
        /// Stops watching this call for coordinator updates on the current connection and removes it from watched-call
        /// reconnect restoration (for calls watched via <see cref="IStreamVideoClient.GetCallAsync(StreamCallType, string)"/>,
        /// <see cref="IStreamVideoClient.GetOrCreateCallAsync(StreamCallType, string)"/>, or a previously joined call
        /// after leaving).
        /// Safe to call (no-op) when this call is not currently watched; does not suppress events for unwatched calls.
        /// Does not leave an active media call or suppress events for the active or currently joining call;
        /// use <see cref="LeaveAsync"/> to leave an active call.
        /// Throws <see cref="InvalidOperationException"/> if this handle belongs to a previous client session
        /// (for example after <see cref="IStreamVideoClient.DisconnectAsync"/> or switching users),
        /// or <see cref="ObjectDisposedException"/> if the client has been disposed.
        /// </summary>
        void StopWatching();

        /// <summary>
        /// Requests the server to end the call for all participants.
        /// Local call teardown completes asynchronously when the server delivers the call-ended event
        /// (raising <see cref="Ended"/> and <see cref="IStreamVideoClient.CallLeft"/> with
        /// <see cref="CallLeaveReason.CallEndedByServer"/>).
        /// If you only want to leave the call without ending it for others, use <see cref="LeaveAsync"/>.
        /// </summary>
        Task EndAsync();

        Task GoLiveAsync();

        /// <summary>
        /// Go live with optional HLS and recording flags. Null options match <see cref="GoLiveAsync()"/>.
        /// </summary>
        Task GoLiveAsync(GoLiveOptions options);

        Task StopLiveAsync();

        /// <summary>
        /// Stop live with optional flags to keep HLS or recording running. Null options match <see cref="StopLiveAsync()"/>.
        /// </summary>
        Task StopLiveAsync(StopLiveOptions options);

        Task StartRecordingAsync();

        Task StopRecordingAsync();

        /// <summary>
        /// List completed recordings for this call. Recording URLs can expire and may be signed.
        /// </summary>
        Task<IReadOnlyList<CallRecording>> ListRecordingsAsync();

        /// <summary>
        /// Requests the server to mute the specified tracks for all users in this call.
        /// Server mute is user-scoped across all sessions. To mute only the local microphone or camera on this
        /// device, use <see cref="IStreamVideoClient.AudioDeviceManager"/> or
        /// <see cref="IStreamVideoClient.VideoDeviceManager"/>.
        /// </summary>
        /// <param name="options">Track flags specifying which tracks to mute. Must not be <c>null</c>.</param>
        Task MuteAllUsersAsync(MuteOptions options);

        Task BlockUserAsync(string userId);

        Task BlockUserAsync(IStreamVideoUser user);

        Task BlockUserAsync(IStreamVideoCallParticipant participant);

        Task UnblockUserAsync(string userId);

        Task UnblockUserAsync(IStreamVideoUser user);

        Task UnblockUserAsync(IStreamVideoCallParticipant participant);

        /// <summary>
        /// Check if you currently have this permission
        /// </summary>
        /// <param name="permission">Permission to check</param>
        bool HasPermissions(OwnCapability permission);

        /// <summary>
        /// Request call host to grant you this permission
        /// </summary>
        /// <param name="permission">Requested permission</param>
        Task RequestPermissionAsync(OwnCapability permission);

        /// <summary>
        /// Request call host to grant you this permission
        /// </summary>
        /// <param name="permissions">Requested permission</param>
        Task RequestPermissionsAsync(IEnumerable<OwnCapability> permissions);

        /// <summary>
        /// Grant permissions to a user in this call
        /// </summary>
        /// <param name="permissions">Permissions to grant</param>
        /// <param name="userId">User that will receive permissions</param>
        Task GrantPermissionsAsync(IEnumerable<OwnCapability> permissions, string userId);

        Task GrantPermissionsAsync(IEnumerable<OwnCapability> permissions, IStreamVideoUser user);

        Task GrantPermissionsAsync(IEnumerable<OwnCapability> permissions, IStreamVideoCallParticipant participant);

        /// <summary>
        /// Revoke permissions from a user in this call
        /// </summary>
        /// <param name="permissions">Permissions to revoke</param>
        /// <param name="userId">User that will have permissions revoked</param>
        Task RevokePermissionsAsync(IEnumerable<OwnCapability> permissions, string userId);

        Task RevokePermissionsAsync(IEnumerable<OwnCapability> permissions, IStreamVideoUser user);

        Task RevokePermissionsAsync(IEnumerable<OwnCapability> permissions, IStreamVideoCallParticipant participant);

        Task StartHLSAsync();

        Task StopHLSAsync();

        Task RemoveMembersAsync(IEnumerable<string> userIds);

        Task RemoveMembersAsync(IEnumerable<IStreamVideoUser> users);

        Task RemoveMembersAsync(IEnumerable<IStreamVideoCallParticipant> participants);

        /// <summary>
        /// Requests the server to mute the specified tracks for the given user IDs across all of their sessions in
        /// this call. Duplicate, null, and whitespace-only IDs are ignored; throws <see cref="ArgumentException"/>
        /// if no non-empty user IDs remain, or <see cref="ArgumentNullException"/> if <paramref name="options"/> is
        /// <c>null</c>. To mute only the local microphone or camera on this device, use
        /// <see cref="IStreamVideoClient.AudioDeviceManager"/> or <see cref="IStreamVideoClient.VideoDeviceManager"/>.
        /// </summary>
        /// <param name="userIds">User IDs to mute.</param>
        /// <param name="options">Track flags specifying which tracks to mute. Must not be <c>null</c>.</param>
        Task MuteUsersAsync(IEnumerable<string> userIds, MuteOptions options);

        /// <summary>
        /// Requests the server to mute the specified tracks for the given users across all of their sessions in this
        /// call. Null entries and duplicate or empty user IDs are ignored; throws <see cref="ArgumentException"/> if
        /// no non-empty user IDs remain, or <see cref="ArgumentNullException"/> if <paramref name="options"/> is
        /// <c>null</c>.
        /// </summary>
        /// <param name="users">Users to mute.</param>
        /// <param name="options">Track flags specifying which tracks to mute. Must not be <c>null</c>.</param>
        Task MuteUsersAsync(IEnumerable<IStreamVideoUser> users, MuteOptions options);

        /// <summary>
        /// Requests the server to mute the specified tracks for each participant's <see cref="IStreamVideoCallParticipant.UserId"/>.
        /// Server mute is user-scoped, so muting a participant mutes all sessions of that user in this call.
        /// Null entries and duplicate or empty user IDs are ignored; throws <see cref="ArgumentException"/> if no
        /// non-empty user IDs remain, or <see cref="ArgumentNullException"/> if <paramref name="options"/> is
        /// <c>null</c>. To mute only the local microphone or camera on this device, use
        /// <see cref="IStreamVideoClient.AudioDeviceManager"/> or <see cref="IStreamVideoClient.VideoDeviceManager"/>.
        /// </summary>
        /// <param name="participants">Participants whose users will be muted.</param>
        /// <param name="options">Track flags specifying which tracks to mute. Must not be <c>null</c>.</param>
        Task MuteUsersAsync(IEnumerable<IStreamVideoCallParticipant> participants, MuteOptions options);

        /// <summary>
        /// Query members in this call. The result won't be stored in the call state. Returns an empty
        /// <see cref="QueryMembersResult"/> only for a successful query with no matches. Throws
        /// <see cref="OperationCanceledException"/> if <paramref name="cancellationToken"/> is canceled or if the
        /// client session ends, switches users, or is disposed while the request is in flight, and
        /// <see cref="StreamVideo.Core.Exceptions.StreamApiException"/> on backend failures.
        /// </summary>
        /// <param name="filters">[Optional] filters</param>
        /// <param name="sort">[Optional] sort</param>
        /// <param name="limit">how many records </param>
        /// <param name="prev">[Optional]</param>
        /// <param name="next">[Optional]</param>
        /// <param name="cancellationToken">Optional token to cancel the request.</param>
        /// <returns></returns>
        Task<QueryMembersResult> QueryMembersAsync(IEnumerable<IFieldFilterRule> filters = null,
            CallMemberSort sort = null, int limit = 25, string prev = null, string next = null,
            CancellationToken cancellationToken = default);

        Task SendReactionAsync(string type);

        Task SendReactionAsync(string type, string emojiCode, Dictionary<string, object> customData = null);

        Task SendCustomEventAsync(Dictionary<string, object> eventData);

        /// <summary>
        /// Pin this participant locally. This will take effect on this device only.
        /// You can get all pinned participants with <see cref="StreamCall.PinnedParticipants"/>
        /// </summary>
        /// <param name="participant">Participant to pin</param>
        void PinLocally(IStreamVideoCallParticipant participant);

        /// <summary>
        /// Unpin this participant locally. This will take effect on this device only.
        /// You can get all pinned participants with <see cref="PinnedParticipants"/>
        /// </summary>
        /// <param name="participant">Participant to unpin</param>
        void UnpinLocally(IStreamVideoCallParticipant participant);

        /// <summary>
        /// Check if this participant is pinned locally. Also check <see cref="IsPinnedRemotely"/> & <see cref="IsPinned"/>.
        /// </summary>
        /// <returns>True if participant is pinned locally</returns>
        bool IsPinnedLocally(IStreamVideoCallParticipant participant);

        /// <summary>
        /// Check if this participant is pinned remotely. Also check <see cref="IsPinnedLocally"/> & <see cref="IsPinned"/>.
        /// </summary>
        /// <returns>True if participant is pinned remotely</returns>
        bool IsPinnedRemotely(IStreamVideoCallParticipant participant);

        /// <summary>
        /// Check if this participant is pinned. Also check <see cref="IsPinnedLocally"/> & <see cref="IsPinnedRemotely"/>.
        /// </summary>
        /// <returns>True if participant is pinned remotely</returns>
        bool IsPinned(IStreamVideoCallParticipant participant);

        /// <summary>
        /// Helper function to get the local participant object for the current user in this call
        /// </summary>
        IStreamVideoCallParticipant GetLocalParticipant();

        /// <summary>
        /// Fired when background-filter performance drops or recovers.
        /// Call-scoped: does not fire after <see cref="LeaveAsync"/> or for a later call on the same client.
        /// </summary>
        event Action<BackgroundFilterPerformance> BackgroundFilterPerformanceChanged;

        /// <summary>
        /// Active local background filter, or <see langword="null"/> when disabled.
        /// </summary>
        BackgroundFilter ActiveBackgroundFilter { get; }

        /// <summary>
        /// True when a person-segmenter backend is available on this platform/device.
        /// Android uses ML Kit; iOS 15+ uses Vision. Older iOS versions and other
        /// platforms report false. Unsupported devices no-op <see cref="SetBackgroundFilter"/>
        /// and do not throw.
        /// </summary>
        bool IsBackgroundFilterSupported { get; }

        /// <summary>
        /// Enable a local pre-encode background filter, or pass <see langword="null"/> to disable.
        /// Remote peers receive the composited camera frames. Unsupported devices log and no-op.
        /// </summary>
        void SetBackgroundFilter(BackgroundFilter filter);

        /// <summary>
        /// True when this player can capture the screen. False on Linux and on platforms whose
        /// capture backend is not shipped. Android and iOS device players are supported.
        /// Windows and macOS report false until primary-display capture is shipped.
        /// </summary>
        bool IsScreenShareSupported { get; }

        /// <summary>
        /// True while this device is publishing a screen share.
        /// </summary>
        bool IsLocalScreenSharing { get; }

        /// <summary>
        /// Captures the platform screen and publishes it as a screen-share track beside the camera.
        /// Call from the Unity main thread after joining. Fails when screen share is unsupported,
        /// the call is not joined, the screenshare capability is missing, or call settings disable it.
        /// </summary>
        Task StartScreenShareAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// Same as <see cref="StartScreenShareAsync(CancellationToken)"/> with <paramref name="options"/>
        /// reserved for future 1.x options; screen-share audio publishing is not supported in 1.0.
        /// </summary>
        Task StartScreenShareAsync(ScreenShareOptions options, CancellationToken cancellationToken = default);

        /// <summary>
        /// Stops capture and tells the server the screen share is muted. Safe when not sharing.
        /// The camera track is left unchanged.
        /// </summary>
        Task StopScreenShareAsync();
    }
}