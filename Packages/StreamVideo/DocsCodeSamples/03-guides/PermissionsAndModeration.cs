using System.Threading.Tasks;
using StreamVideo.Core;
using StreamVideo.Core.Models;
using StreamVideo.Core.StatefulModels;

namespace StreamVideoDocsCodeSamples._03_guides
{
    /// <summary>
    /// Code examples for guides/permissions-and-moderation/ page
    /// </summary>
    internal class PermissionsAndModeration
    {
        public async Task CheckPermission()
        {
            var callType = StreamCallType.Default; // Call type affects default permissions
            var callId = "my-call-id";

            var streamCall = await _client.JoinCallAsync(callType, callId, new JoinCallOptions { Create = true });

            var canSendAudio = streamCall.HasPermissions(OwnCapability.SendAudio);
        }

        public async Task RequestPermission()
        {
            var callType = StreamCallType.Default; // Call type affects default permissions
            var callId = "my-call-id";

            var streamCall = await _client.JoinCallAsync(callType, callId, new JoinCallOptions { Create = true });

            // Send permission request
            await streamCall.RequestPermissionAsync(OwnCapability.SendAudio);
        }

        public async Task GrantPermission()
        {
            var callType = StreamCallType.Default; // Call type affects default permissions
            var callId = "my-call-id";

            var streamCall = await _client.JoinCallAsync(callType, callId, new JoinCallOptions { Create = true });

            IStreamVideoUser user = null;
            IStreamVideoCallParticipant participant = null;

            // Grant permission to user with specific user ID
            await streamCall.GrantPermissionsAsync(new[] { OwnCapability.SendAudio }, "user-id");

            // Grant permission to user using instance of IStreamVideoUser
            await streamCall.GrantPermissionsAsync(new[] { OwnCapability.SendAudio }, user);

            // Grant permission to user using instance of IStreamVideoCallParticipant
            await streamCall.GrantPermissionsAsync(new[] { OwnCapability.SendAudio }, participant);
        }

        public Task GrantRequestedPermissions()
        {
            //StreamTodo: implement streamCall.PermissionRequests
            /*
             *val requests = call.state.permissionRequests.value
                requests.forEach {
                    it.grant() // or it.reject()
                }
             * 
             */
            return Task.CompletedTask;
        }

        public async Task BlockUser()
        {
            var callType = StreamCallType.Default; // Call type affects default permissions
            var callId = "my-call-id";

            var streamCall = await _client.JoinCallAsync(callType, callId, new JoinCallOptions { Create = true });

            IStreamVideoUser user = null;
            IStreamVideoCallParticipant participant = null;

            // Block user in a call using their user ID
            await streamCall.BlockUserAsync("user-id");

            // Block user in a call using their instance of IStreamVideoUser
            await streamCall.BlockUserAsync(user);

            // Block user in a call using their instance of IStreamVideoCallParticipant
            await streamCall.BlockUserAsync(participant);
        }

        public async Task RemoveUser()
        {
            var callType = StreamCallType.Default; // Call type affects default permissions
            var callId = "my-call-id";

            var streamCall = await _client.JoinCallAsync(callType, callId, new JoinCallOptions { Create = true });

            IStreamVideoUser user = null;
            IStreamVideoCallParticipant participant = null;

            // Remove user from a call using their user ID
            await streamCall.RemoveMembersAsync(new[] { "user-id" });

            // Remove user from a call using their instance of IStreamVideoUser
            await streamCall.RemoveMembersAsync(new[] { user });

            // Remove user from a call using their instance of IStreamVideoCallParticipant
            await streamCall.RemoveMembersAsync(new[] { participant });
        }

        public async Task MuteUsers()
        {
            var callType = StreamCallType.Default; // Call type affects default permissions
            var callId = "my-call-id";

            var streamCall = await _client.JoinCallAsync(callType, callId, new JoinCallOptions { Create = true });

            IStreamVideoUser user = null;
            IStreamVideoCallParticipant participant = null;
            var options = new MuteOptions
            {
                Audio = true,
                Video = true,
                ScreenShare = true,
                ScreenShareAudio = true
            };

            // Mute user in a call using their user ID (user-scoped across all sessions)
            await streamCall.MuteUsersAsync(new[] { "user-id" }, options);

            // Mute user in a call using their instance of IStreamVideoUser
            await streamCall.MuteUsersAsync(new[] { user }, options);

            // Mute user in a call using their instance of IStreamVideoCallParticipant (mutes their UserId across all sessions)
            await streamCall.MuteUsersAsync(new[] { participant }, options);
        }

        public async Task MuteAllUsers()
        {
            var callType = StreamCallType.Default; // Call type affects default permissions
            var callId = "my-call-id";

            var streamCall = await _client.JoinCallAsync(callType, callId, new JoinCallOptions { Create = true });

            // Mute all users in a call across the selected tracks
            await streamCall.MuteAllUsersAsync(new MuteOptions
            {
                Audio = true,
                Video = true,
                ScreenShare = true,
                ScreenShareAudio = true
            });
        }

        private IStreamVideoClient _client;
    }
}