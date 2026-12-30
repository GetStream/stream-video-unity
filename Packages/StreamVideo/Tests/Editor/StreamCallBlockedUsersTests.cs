#if STREAM_TESTS_ENABLED
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Net.WebSockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using StreamVideo.Core;
using StreamVideo.Core.Auth;
using StreamVideo.Core.Configs;
using StreamVideo.Core.InternalDTO.Events;
using StreamVideo.Core.InternalDTO.Models;
using StreamVideo.Core.InternalDTO.Responses;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Core.LowLevelClient.WebSockets;
using StreamVideo.Core.Models;
using StreamVideo.Core.State.Caches;
using StreamVideo.Core.StatefulModels;
using StreamVideo.Libs.AppInfo;
using StreamVideo.Libs.Auth;
using StreamVideo.Libs.Http;
using StreamVideo.Libs.Logs;
using StreamVideo.Libs.NetworkMonitors;
using StreamVideo.Libs.Serialization;
using StreamVideo.Libs.Time;
using StreamVideo.Libs.Websockets;
using StreamVideo.Tests.Shared;
using UnityEngine.TestTools;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// EditMode tests for <see cref="IStreamCall.BlockedUserIds"/>, <see cref="IStreamCall.BlockedUserIdsChanged"/>,
    /// and coordinator block/unblock event synchronization on <see cref="StreamCall"/> and <see cref="StreamVideoClient"/>.
    /// </summary>
    internal sealed class StreamCallBlockedUsersTests
    {
        [SetUp]
        public void SetUp()
        {
            _savedIgnoreFailingMessages = LogAssert.ignoreFailingMessages;
            LogAssert.ignoreFailingMessages = true;
        }

        [TearDown]
        public void TearDown()
        {
            LogAssert.ignoreFailingMessages = _savedIgnoreFailingMessages;
        }

        [Test]
        public void When_inspecting_istreamcall_blocked_user_api_expect_blocked_user_ids_and_changed_event_only()
        {
            const BindingFlags anyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

            Assert.That(typeof(IStreamCall).GetProperty("BlockedUsers", anyInstance), Is.Null,
                "IStreamCall must no longer expose BlockedUsers.");
            Assert.That(typeof(StreamCall).GetProperty("BlockedUsers", anyInstance), Is.Null,
                "StreamCall must no longer declare BlockedUsers.");
            Assert.That(typeof(StreamCall).GetField("_blockedUsers", anyInstance), Is.Null,
                "StreamCall must no longer retain dead _blockedUsers field.");

            var blockedUserIdsProp = typeof(IStreamCall).GetProperty(nameof(IStreamCall.BlockedUserIds));
            Assert.That(blockedUserIdsProp, Is.Not.Null,
                "IStreamCall must expose BlockedUserIds.");
            Assert.That(blockedUserIdsProp.PropertyType, Is.EqualTo(typeof(IReadOnlyList<string>)),
                "IStreamCall.BlockedUserIds must be typed as IReadOnlyList<string>.");

            var changedEvent = typeof(IStreamCall).GetEvent(nameof(IStreamCall.BlockedUserIdsChanged));
            Assert.That(changedEvent, Is.Not.Null,
                "IStreamCall must expose BlockedUserIdsChanged.");
            Assert.That(changedEvent.EventHandlerType, Is.EqualTo(typeof(Action)),
                "IStreamCall.BlockedUserIdsChanged must use Action.");

            var unblockedEvent = typeof(StreamVideoLowLevelClient).GetEvent(
                nameof(StreamVideoLowLevelClient.InternalCallUnblockedUserEvent), anyInstance);
            Assert.That(unblockedEvent, Is.Not.Null,
                "StreamVideoLowLevelClient must declare InternalCallUnblockedUserEvent.");
            Assert.That(unblockedEvent.EventHandlerType, Is.EqualTo(typeof(Action<UnblockedUserEventInternalDTO>)),
                "InternalCallUnblockedUserEvent must use UnblockedUserEventInternalDTO.");
        }

        [UnityTest]
        public IEnumerator When_fetching_call_with_blocked_user_ids_without_cached_profiles_expect_deduped_ids_populated()
            => When_fetching_call_with_blocked_user_ids_without_cached_profiles_expect_deduped_ids_populated_Async()
                .RunAsIEnumerator();

        private async Task When_fetching_call_with_blocked_user_ids_without_cached_profiles_expect_deduped_ids_populated_Async()
        {
            using var env = new BlockedUsersHarness("local-user");
            await env.ConnectAsync();

            env.SetNextGetCallResponse("default", "call-initial",
                new List<string> { "blocked-1", "blocked-2", "blocked-1", string.Empty, null });

            var call = await env.Client.GetCallAsync(StreamCallType.Default, "call-initial");

            Assert.That(call, Is.Not.Null, "GetCallAsync must return the fetched call.");
            Assert.That(env.Cache.Users.TryGet("blocked-1", out _), Is.False,
                "Blocked user profiles do not need to exist in the user cache for BlockedUserIds to populate.");
            Assert.That(env.Cache.Users.TryGet("blocked-2", out _), Is.False,
                "Blocked user profiles do not need to exist in the user cache for BlockedUserIds to populate.");
            Assert.That(call.BlockedUserIds, Is.EqualTo(new[] { "blocked-1", "blocked-2" }),
                "Initial fetch must expose deduplicated, non-empty BlockedUserIds without cached profiles.");
        }

        [UnityTest]
        public IEnumerator When_refreshing_call_expect_blocked_user_ids_changed_fired_only_when_set_changes()
            => When_refreshing_call_expect_blocked_user_ids_changed_fired_only_when_set_changes_Async()
                .RunAsIEnumerator();

        private async Task When_refreshing_call_expect_blocked_user_ids_changed_fired_only_when_set_changes_Async()
        {
            using var env = new BlockedUsersHarness("local-user");
            await env.ConnectAsync();

            env.SetNextGetCallResponse("default", "call-refresh", new List<string> { "u1", "u2" });
            var call = await env.Client.GetCallAsync(StreamCallType.Default, "call-refresh");
            Assert.That(call.BlockedUserIds, Is.EqualTo(new[] { "u1", "u2" }),
                "Precondition: initial BlockedUserIds must match initial fetch.");

            var changedSnapshots = new List<string[]>();
            call.BlockedUserIdsChanged += () => changedSnapshots.Add(call.BlockedUserIds.ToArray());

            // Refresh with identical set in different order plus a duplicate -> must not fire.
            env.SetNextGetCallResponse("default", "call-refresh", new List<string> { "u2", "u1", "u2" });
            await env.Client.GetCallAsync(StreamCallType.Default, "call-refresh");

            Assert.That(changedSnapshots.Count, Is.EqualTo(0),
                "Refresh with the same set of blocked user IDs must not fire BlockedUserIdsChanged.");
            Assert.That(call.BlockedUserIds, Is.EqualTo(new[] { "u1", "u2" }),
                "BlockedUserIds must remain unchanged and deduplicated when refresh set is identical.");

            // Refresh with explicit null blocked_user_ids -> must preserve existing IDs and not fire.
            env.SetNextRawHttpResponse(
                "{\"call\":{\"cid\":\"default:call-refresh\",\"id\":\"call-refresh\",\"type\":\"default\",\"blocked_user_ids\":null,\"custom\":{}}}");
            await env.Client.GetCallAsync(StreamCallType.Default, "call-refresh");

            Assert.That(changedSnapshots.Count, Is.EqualTo(0),
                "Refresh with null BlockedUserIds must not fire BlockedUserIdsChanged.");
            Assert.That(call.BlockedUserIds, Is.EqualTo(new[] { "u1", "u2" }),
                "Refresh with null BlockedUserIds must preserve existing blocked IDs.");

            // Refresh changing set (u1 removed, u3 added with duplicate) -> must fire once with deduped list.
            env.SetNextGetCallResponse("default", "call-refresh", new List<string> { "u2", "u3", "u3" });
            await env.Client.GetCallAsync(StreamCallType.Default, "call-refresh");

            Assert.That(changedSnapshots.Count, Is.EqualTo(1),
                "Refresh changing the blocked user ID set must fire BlockedUserIdsChanged once.");
            Assert.That(changedSnapshots[0], Is.EqualTo(new[] { "u2", "u3" }),
                "BlockedUserIdsChanged handler must observe the updated deduplicated BlockedUserIds.");
            Assert.That(call.BlockedUserIds, Is.EqualTo(new[] { "u2", "u3" }),
                "Call BlockedUserIds must reflect the refreshed deduplicated set.");

            // Refresh clearing all blocked IDs -> must fire once with empty list.
            env.SetNextGetCallResponse("default", "call-refresh", new List<string>());
            await env.Client.GetCallAsync(StreamCallType.Default, "call-refresh");

            Assert.That(changedSnapshots.Count, Is.EqualTo(2),
                "Refresh clearing blocked user IDs must fire BlockedUserIdsChanged.");
            Assert.That(changedSnapshots[1], Is.Empty,
                "BlockedUserIdsChanged handler must observe empty BlockedUserIds after clearing.");
            Assert.That(call.BlockedUserIds, Is.Empty,
                "Call BlockedUserIds must be empty after clearing refresh.");
        }

        [UnityTest]
        public IEnumerator When_refreshing_call_expect_blocked_user_ids_changed_sees_updated_members_membership_and_capabilities()
            => When_refreshing_call_expect_blocked_user_ids_changed_sees_updated_members_membership_and_capabilities_Async()
                .RunAsIEnumerator();

        private async Task When_refreshing_call_expect_blocked_user_ids_changed_sees_updated_members_membership_and_capabilities_Async()
        {
            using var env = new BlockedUsersHarness("local-user");
            await env.ConnectAsync();

            env.SetNextGetCallResponse(new GetCallResponseInternalDTO
            {
                Call = new CallResponseInternalDTO
                {
                    Cid = "default:call-consistency",
                    Type = "default",
                    Id = "call-consistency",
                    BlockedUserIds = new List<string>(),
                    Custom = new Dictionary<string, object>(),
                },
                Members = new List<MemberResponseInternalDTO>
                {
                    new MemberResponseInternalDTO
                    {
                        UserId = "local-user",
                        Role = "user",
                        User = new UserResponseInternalDTO
                        {
                            Id = "local-user",
                            Name = "Local User",
                            Custom = new Dictionary<string, object>(),
                        },
                        Custom = new Dictionary<string, object>(),
                    },
                },
                Membership = new MemberResponseInternalDTO
                {
                    UserId = "local-user",
                    Role = "user",
                    User = new UserResponseInternalDTO
                    {
                        Id = "local-user",
                        Name = "Local User",
                        Custom = new Dictionary<string, object>(),
                    },
                    Custom = new Dictionary<string, object>(),
                },
                OwnCapabilities = new List<OwnCapabilityInternalEnumDTO>
                {
                    OwnCapabilityInternalEnumDTO.Read_Call,
                },
            });

            var call = (StreamCall)await env.Client.GetCallAsync(StreamCallType.Default, "call-consistency");
            Assert.That(call.Membership?.Role, Is.EqualTo("user"),
                "Precondition: initial membership role must be user.");
            Assert.That(call.OwnCapabilities, Is.EqualTo(new[] { OwnCapability.ReadCall }),
                "Precondition: initial capabilities must only include ReadCall.");

            string[] observedBlockedUserIds = null;
            string[] observedMemberIds = null;
            string observedMembershipRole = null;
            OwnCapability[] observedCapabilities = null;

            call.BlockedUserIdsChanged += () =>
            {
                observedBlockedUserIds = call.BlockedUserIds.ToArray();
                observedMemberIds = call.Members.Select(m => m.UserId).OrderBy(id => id, StringComparer.Ordinal).ToArray();
                observedMembershipRole = call.Membership?.Role;
                observedCapabilities = call.OwnCapabilities.ToArray();
            };

            env.SetNextGetCallResponse(new GetCallResponseInternalDTO
            {
                Call = new CallResponseInternalDTO
                {
                    Cid = "default:call-consistency",
                    Type = "default",
                    Id = "call-consistency",
                    BlockedUserIds = new List<string> { "u-blocked" },
                    Custom = new Dictionary<string, object>(),
                },
                Members = new List<MemberResponseInternalDTO>
                {
                    new MemberResponseInternalDTO
                    {
                        UserId = "local-user",
                        Role = "admin",
                        User = new UserResponseInternalDTO
                        {
                            Id = "local-user",
                            Name = "Local User",
                            Custom = new Dictionary<string, object>(),
                        },
                        Custom = new Dictionary<string, object>(),
                    },
                    new MemberResponseInternalDTO
                    {
                        UserId = "u-new-member",
                        Role = "user",
                        User = new UserResponseInternalDTO
                        {
                            Id = "u-new-member",
                            Name = "New Member",
                            Custom = new Dictionary<string, object>(),
                        },
                        Custom = new Dictionary<string, object>(),
                    },
                },
                Membership = new MemberResponseInternalDTO
                {
                    UserId = "local-user",
                    Role = "admin",
                    User = new UserResponseInternalDTO
                    {
                        Id = "local-user",
                        Name = "Local User",
                        Custom = new Dictionary<string, object>(),
                    },
                    Custom = new Dictionary<string, object>(),
                },
                OwnCapabilities = new List<OwnCapabilityInternalEnumDTO>
                {
                    OwnCapabilityInternalEnumDTO.Read_Call,
                    OwnCapabilityInternalEnumDTO.Block_Users,
                },
            });

            await env.Client.GetCallAsync(StreamCallType.Default, "call-consistency");

            Assert.That(observedBlockedUserIds, Is.EqualTo(new[] { "u-blocked" }),
                "BlockedUserIdsChanged must observe the updated BlockedUserIds.");
            Assert.That(observedMemberIds, Is.EqualTo(new[] { "local-user", "u-new-member" }),
                "BlockedUserIdsChanged must fire after Members from GetCallResponseInternalDTO are applied.");
            Assert.That(observedMembershipRole, Is.EqualTo("admin"),
                "BlockedUserIdsChanged must fire after Membership from GetCallResponseInternalDTO is applied.");
            Assert.That(observedCapabilities, Is.EqualTo(new[] { OwnCapability.ReadCall, OwnCapability.BlockUsers }),
                "BlockedUserIdsChanged must fire after OwnCapabilities from GetCallResponseInternalDTO are applied.");
        }

        [UnityTest]
        public IEnumerator When_block_and_unblock_events_arrive_expect_target_call_updated_users_cached_and_other_call_untouched()
            => When_block_and_unblock_events_arrive_expect_target_call_updated_users_cached_and_other_call_untouched_Async()
                .RunAsIEnumerator();

        private async Task When_block_and_unblock_events_arrive_expect_target_call_updated_users_cached_and_other_call_untouched_Async()
        {
            using var env = new BlockedUsersHarness("local-user");
            await env.ConnectAsync();

            env.SetNextGetCallResponse("default", "call-a", new List<string>());
            var callA = await env.Client.GetCallAsync(StreamCallType.Default, "call-a");

            env.SetNextGetCallResponse("default", "call-b", new List<string>());
            var callB = await env.Client.GetCallAsync(StreamCallType.Default, "call-b");

            var callAEvents = new List<string>();
            var callBChangedCount = 0;
            var callBUpdatedCount = 0;
            string[] snapshotOnChange = null;
            callA.BlockedUserIdsChanged += () =>
            {
                snapshotOnChange = callA.BlockedUserIds.ToArray();
                callAEvents.Add("changed");
            };
            callA.Updated += () => callAEvents.Add("updated");
            callB.BlockedUserIdsChanged += () => callBChangedCount++;
            callB.Updated += () => callBUpdatedCount++;

            UnblockedUserEventInternalDTO receivedUnblockedDto = null;
            env.LowLevelClient.InternalCallUnblockedUserEvent += dto => receivedUnblockedDto = dto;

            // 1. Block event with both user and blocked_by_user on call-a.
            env.EnqueueRawCoordinatorMessage(
                "{\"type\":\"call.blocked_user\",\"call_cid\":\"default:call-a\",\"created_at\":\"2026-01-01T00:00:00Z\","
                + "\"user\":{\"id\":\"u-blocked\",\"name\":\"Blocked User\",\"role\":\"user\",\"custom\":{}},"
                + "\"blocked_by_user\":{\"id\":\"u-mod\",\"name\":\"Moderator\",\"role\":\"admin\",\"custom\":{}}}");
            env.Client.Update();

            Assert.That(callA.BlockedUserIds, Is.EqualTo(new[] { "u-blocked" }),
                "call.blocked_user must add the blocked user ID to the matching call.");
            Assert.That(snapshotOnChange, Is.EqualTo(new[] { "u-blocked" }),
                "BlockedUserIds must already include the new ID when BlockedUserIdsChanged fires.");
            Assert.That(callAEvents, Is.EqualTo(new[] { "changed", "updated" }),
                "call.blocked_user must fire BlockedUserIdsChanged and Updated on the target call.");
            Assert.That(callB.BlockedUserIds, Is.Empty,
                "call.blocked_user for call-a must not mutate call-b.");
            Assert.That(callBChangedCount, Is.EqualTo(0),
                "call.blocked_user for call-a must not fire BlockedUserIdsChanged on call-b.");
            Assert.That(callBUpdatedCount, Is.EqualTo(0),
                "call.blocked_user for call-a must not fire Updated on call-b.");
            Assert.That(env.Cache.Users.TryGet("u-blocked", out var blockedUser), Is.True,
                "call.blocked_user must cache eventData.User.");
            Assert.That(blockedUser.Name, Is.EqualTo("Blocked User"),
                "Cached blocked user must retain fields from eventData.User.");
            Assert.That(env.Cache.Users.TryGet("u-mod", out var modUser), Is.True,
                "call.blocked_user must cache eventData.BlockedByUser.");
            Assert.That(modUser.Name, Is.EqualTo("Moderator"),
                "Cached blocker user must retain fields from eventData.BlockedByUser.");

            // 2. Server-side block event where blocked_by_user is omitted/null.
            callAEvents.Clear();
            env.EnqueueRawCoordinatorMessage(
                "{\"type\":\"call.blocked_user\",\"call_cid\":\"default:call-a\",\"created_at\":\"2026-01-01T00:01:00Z\","
                + "\"user\":{\"id\":\"u-server\",\"name\":\"Server Blocked\",\"role\":\"user\",\"custom\":{}}}");
            env.Client.Update();

            Assert.That(callA.BlockedUserIds, Is.EqualTo(new[] { "u-blocked", "u-server" }),
                "Server-side call.blocked_user without blocked_by_user must still update BlockedUserIds.");
            Assert.That(callAEvents, Is.EqualTo(new[] { "changed", "updated" }),
                "Server-side block must fire BlockedUserIdsChanged and Updated.");

            // 3. Unblock event (UnblockedUserEventInternalDTO wire shape) for u-blocked.
            callAEvents.Clear();
            env.EnqueueRawCoordinatorMessage(
                "{\"type\":\"call.unblocked_user\",\"call_cid\":\"default:call-a\",\"created_at\":\"2026-01-01T00:02:00Z\","
                + "\"user\":{\"id\":\"u-blocked\",\"name\":\"Unblocked User\",\"role\":\"user\",\"custom\":{}}}");
            env.Client.Update();

            Assert.That(receivedUnblockedDto, Is.Not.Null,
                "Coordinator call.unblocked_user must deserialize into UnblockedUserEventInternalDTO.");
            Assert.That(receivedUnblockedDto.CallCid, Is.EqualTo("default:call-a"),
                "Deserialized UnblockedUserEventInternalDTO must carry CallCid.");
            Assert.That(receivedUnblockedDto.User?.Id, Is.EqualTo("u-blocked"),
                "Deserialized UnblockedUserEventInternalDTO must carry User.Id.");
            Assert.That(callA.BlockedUserIds, Is.EqualTo(new[] { "u-server" }),
                "call.unblocked_user must remove only the unblocked user ID from the target call.");
            Assert.That(snapshotOnChange, Is.EqualTo(new[] { "u-server" }),
                "BlockedUserIds must already reflect removal when BlockedUserIdsChanged fires.");
            Assert.That(callAEvents, Is.EqualTo(new[] { "changed", "updated" }),
                "call.unblocked_user must fire BlockedUserIdsChanged and Updated when an ID is removed.");
            Assert.That(env.Cache.Users.TryGet("u-blocked", out var updatedUser), Is.True,
                "call.unblocked_user must cache/update eventData.User.");
            Assert.That(updatedUser.Name, Is.EqualTo("Unblocked User"),
                "Cached user profile must be updated from call.unblocked_user.");
            Assert.That(callB.BlockedUserIds, Is.Empty,
                "call.unblocked_user for call-a must not affect call-b.");
        }

        [UnityTest]
        public IEnumerator When_duplicate_block_or_unblock_events_arrive_expect_no_duplicates_and_no_extra_events()
            => When_duplicate_block_or_unblock_events_arrive_expect_no_duplicates_and_no_extra_events_Async()
                .RunAsIEnumerator();

        private async Task When_duplicate_block_or_unblock_events_arrive_expect_no_duplicates_and_no_extra_events_Async()
        {
            using var env = new BlockedUsersHarness("local-user");
            await env.ConnectAsync();

            env.SetNextGetCallResponse("default", "call-dedupe", new List<string> { "u1" });
            var call = await env.Client.GetCallAsync(StreamCallType.Default, "call-dedupe");

            var changedCount = 0;
            var updatedCount = 0;
            call.BlockedUserIdsChanged += () => changedCount++;
            call.Updated += () => updatedCount++;

            // Duplicate block for already-blocked user.
            env.EnqueueCoordinatorEvent(new BlockedUserEventInternalDTO
            {
                Type = CoordinatorEventType.CallBlockedUser,
                CallCid = call.Cid,
                User = new UserResponseInternalDTO { Id = "u1", Name = "User 1", Custom = new Dictionary<string, object>() },
            });
            env.Client.Update();

            Assert.That(call.BlockedUserIds, Is.EqualTo(new[] { "u1" }),
                "Duplicate call.blocked_user must not add a duplicate user ID.");
            Assert.That(changedCount, Is.EqualTo(0),
                "Duplicate call.blocked_user must not fire BlockedUserIdsChanged.");
            Assert.That(updatedCount, Is.EqualTo(0),
                "Duplicate call.blocked_user must not fire Updated.");

            // Unblock for user that is not currently blocked.
            env.EnqueueCoordinatorEvent(new UnblockedUserEventInternalDTO
            {
                Type = CoordinatorEventType.CallUnblockedUser,
                CallCid = call.Cid,
                User = new UserResponseInternalDTO { Id = "u-not-blocked", Name = "Other", Custom = new Dictionary<string, object>() },
            });
            env.Client.Update();

            Assert.That(call.BlockedUserIds, Is.EqualTo(new[] { "u1" }),
                "Unblocking an ID that is not blocked must leave BlockedUserIds intact.");
            Assert.That(changedCount, Is.EqualTo(0),
                "Unblocking a non-blocked ID must not fire BlockedUserIdsChanged.");
            Assert.That(updatedCount, Is.EqualTo(0),
                "Unblocking a non-blocked ID must not fire Updated.");

            // Malformed event with empty user ID must be ignored safely.
            env.EnqueueRawCoordinatorMessage(
                "{\"type\":\"call.blocked_user\",\"call_cid\":\"default:call-dedupe\",\"user\":{}}");
            env.Client.Update();

            Assert.That(call.BlockedUserIds, Is.EqualTo(new[] { "u1" }),
                "Malformed call.blocked_user with empty user ID must be ignored.");
            Assert.That(changedCount, Is.EqualTo(0),
                "Malformed call.blocked_user must not fire BlockedUserIdsChanged.");

            // Two consecutive unblocks for u1 -> only the first changes state and fires events.
            env.EnqueueCoordinatorEvent(new UnblockedUserEventInternalDTO
            {
                Type = CoordinatorEventType.CallUnblockedUser,
                CallCid = call.Cid,
                User = new UserResponseInternalDTO { Id = "u1", Name = "User 1", Custom = new Dictionary<string, object>() },
            });
            env.EnqueueCoordinatorEvent(new UnblockedUserEventInternalDTO
            {
                Type = CoordinatorEventType.CallUnblockedUser,
                CallCid = call.Cid,
                User = new UserResponseInternalDTO { Id = "u1", Name = "User 1", Custom = new Dictionary<string, object>() },
            });
            env.Client.Update();

            Assert.That(call.BlockedUserIds, Is.Empty,
                "First unblock must remove u1 from BlockedUserIds.");
            Assert.That(changedCount, Is.EqualTo(1),
                "Duplicate unblock events must fire BlockedUserIdsChanged only once.");
            Assert.That(updatedCount, Is.EqualTo(1),
                "Duplicate unblock events must fire Updated only once.");
        }

        [UnityTest]
        public IEnumerator When_call_stopped_watching_expect_block_and_unblock_events_suppressed()
            => When_call_stopped_watching_expect_block_and_unblock_events_suppressed_Async().RunAsIEnumerator();

        private async Task When_call_stopped_watching_expect_block_and_unblock_events_suppressed_Async()
        {
            using var env = new BlockedUsersHarness("local-user");
            await env.ConnectAsync();

            env.SetNextGetCallResponse("default", "call-watched", new List<string> { "u1" });
            var call = await env.Client.GetCallAsync(StreamCallType.Default, "call-watched");
            Assert.That(call.BlockedUserIds, Is.EqualTo(new[] { "u1" }),
                "Precondition: watched call has initial blocked user u1.");

            var changedCount = 0;
            var updatedCount = 0;
            call.BlockedUserIdsChanged += () => changedCount++;
            call.Updated += () => updatedCount++;

            call.StopWatching();

            env.EnqueueCoordinatorEvent(new BlockedUserEventInternalDTO
            {
                Type = CoordinatorEventType.CallBlockedUser,
                CallCid = call.Cid,
                User = new UserResponseInternalDTO { Id = "u2", Name = "User 2", Custom = new Dictionary<string, object>() },
                BlockedByUser = new UserResponseInternalDTO { Id = "u-mod", Name = "Mod", Custom = new Dictionary<string, object>() },
            });
            env.EnqueueCoordinatorEvent(new UnblockedUserEventInternalDTO
            {
                Type = CoordinatorEventType.CallUnblockedUser,
                CallCid = call.Cid,
                User = new UserResponseInternalDTO { Id = "u1", Name = "User 1", Custom = new Dictionary<string, object>() },
            });
            env.EnqueueCoordinatorEvent(new CallUpdatedEventInternalDTO
            {
                Type = CoordinatorEventType.CallUpdated,
                CallCid = call.Cid,
                Call = new CallResponseInternalDTO
                {
                    Cid = call.Cid,
                    Id = call.Id,
                    Type = "default",
                    BlockedUserIds = new List<string> { "u2", "u3" },
                    Custom = new Dictionary<string, object>(),
                },
            });
            env.Client.Update();

            Assert.That(call.BlockedUserIds, Is.EqualTo(new[] { "u1" }),
                "StopWatching() must prevent block, unblock, and call.updated events from mutating BlockedUserIds.");
            Assert.That(changedCount, Is.EqualTo(0),
                "StopWatching() must suppress BlockedUserIdsChanged events.");
            Assert.That(updatedCount, Is.EqualTo(0),
                "StopWatching() must suppress Updated events.");
            Assert.That(env.Cache.Users.TryGet("u2", out _), Is.False,
                "Suppressed block event must not populate user cache.");
        }

        [UnityTest]
        public IEnumerator When_blocked_user_ids_changed_subscriber_throws_expect_remaining_subscribers_and_updated_still_invoked()
            => When_blocked_user_ids_changed_subscriber_throws_expect_remaining_subscribers_and_updated_still_invoked_Async()
                .RunAsIEnumerator();

        private async Task When_blocked_user_ids_changed_subscriber_throws_expect_remaining_subscribers_and_updated_still_invoked_Async()
        {
            using var env = new BlockedUsersHarness("local-user");
            await env.ConnectAsync();

            env.SetNextGetCallResponse("default", "call-safe-invoke", new List<string>());
            var call = await env.Client.GetCallAsync(StreamCallType.Default, "call-safe-invoke");

            var secondSubscriberCalled = false;
            var updatedCalled = false;
            call.BlockedUserIdsChanged += () => throw new InvalidOperationException("Subscriber failure");
            call.BlockedUserIdsChanged += () => secondSubscriberCalled = true;
            call.Updated += () => updatedCalled = true;

            env.EnqueueCoordinatorEvent(new BlockedUserEventInternalDTO
            {
                Type = CoordinatorEventType.CallBlockedUser,
                CallCid = call.Cid,
                User = new UserResponseInternalDTO { Id = "u-safe", Name = "Safe", Custom = new Dictionary<string, object>() },
            });

            Assert.DoesNotThrow(() => env.Client.Update(),
                "SafeEventInvoker must catch subscriber exceptions from BlockedUserIdsChanged.");
            Assert.That(call.BlockedUserIds, Is.EqualTo(new[] { "u-safe" }),
                "Call BlockedUserIds must remain updated when a subscriber throws.");
            Assert.That(secondSubscriberCalled, Is.True,
                "Remaining BlockedUserIdsChanged subscribers must still be invoked after an earlier subscriber throws.");
            Assert.That(updatedCalled, Is.True,
                "Updated event must still fire after a BlockedUserIdsChanged subscriber throws.");
        }

        [UnityTest]
        public IEnumerator When_reusing_ended_call_cid_with_null_blocked_user_ids_expect_stale_blocked_ids_cleared()
            => When_reusing_ended_call_cid_with_null_blocked_user_ids_expect_stale_blocked_ids_cleared_Async()
                .RunAsIEnumerator();

        private async Task When_reusing_ended_call_cid_with_null_blocked_user_ids_expect_stale_blocked_ids_cleared_Async()
        {
            using var env = new BlockedUsersHarness("local-user");
            await env.ConnectAsync();

            // 1. Reused via GetCallAsync with newer CreatedAt and explicit null blocked_user_ids.
            env.SetNextRawHttpResponse(
                "{\"call\":{\"cid\":\"default:call-reuse-get\",\"id\":\"call-reuse-get\",\"type\":\"default\","
                + "\"created_at\":\"2026-01-01T10:00:00Z\",\"blocked_user_ids\":[\"u-stale-1\",\"u-stale-2\"],\"custom\":{}}}");
            var callGet = await env.Client.GetCallAsync(StreamCallType.Default, "call-reuse-get");
            Assert.That(callGet.BlockedUserIds, Is.EqualTo(new[] { "u-stale-1", "u-stale-2" }),
                "Precondition: initial call instance must have stale blocked user IDs.");

            env.EnqueueRawCoordinatorMessage(
                "{\"type\":\"call.ended\",\"call_cid\":\"default:call-reuse-get\","
                + "\"call\":{\"cid\":\"default:call-reuse-get\",\"id\":\"call-reuse-get\",\"type\":\"default\","
                + "\"created_at\":\"2026-01-01T10:00:00Z\",\"ended_at\":\"2026-01-01T10:10:00Z\","
                + "\"blocked_user_ids\":null,\"custom\":{}}}");
            env.Client.Update();
            Assert.That(callGet.EndedAt, Is.Not.Null,
                "Precondition: call.ended must mark the first call instance as ended.");
            Assert.That(callGet.BlockedUserIds, Is.EqualTo(new[] { "u-stale-1", "u-stale-2" }),
                "Precondition: call.ended with null blocked_user_ids must retain blocked IDs until a new call instance starts.");

            var getSnapshots = new List<string[]>();
            callGet.BlockedUserIdsChanged += () => getSnapshots.Add(callGet.BlockedUserIds.ToArray());

            env.SetNextRawHttpResponse(
                "{\"call\":{\"cid\":\"default:call-reuse-get\",\"id\":\"call-reuse-get\",\"type\":\"default\","
                + "\"created_at\":\"2026-01-01T10:20:00Z\",\"blocked_user_ids\":null,\"custom\":{}}}");
            var refetchedGet = await env.Client.GetCallAsync(StreamCallType.Default, "call-reuse-get");

            Assert.That(refetchedGet, Is.SameAs(callGet),
                "Reused CID fetch must update and return the cached call handle.");
            Assert.That(callGet.EndedAt, Is.Null,
                "Reused CID with newer CreatedAt must clear EndedAt.");
            Assert.That(callGet.BlockedUserIds, Is.Empty,
                "New call instance with null blocked_user_ids must clear stale blocked IDs from the ended call.");
            Assert.That(getSnapshots.Count, Is.EqualTo(1),
                "Clearing stale blocked IDs on a new call instance must fire BlockedUserIdsChanged once.");
            Assert.That(getSnapshots[0], Is.Empty,
                "BlockedUserIdsChanged handler must observe empty BlockedUserIds after clearing stale IDs.");

            // Ending and reusing again while BlockedUserIds is already empty must not fire spuriously.
            env.EnqueueRawCoordinatorMessage(
                "{\"type\":\"call.ended\",\"call_cid\":\"default:call-reuse-get\","
                + "\"call\":{\"cid\":\"default:call-reuse-get\",\"id\":\"call-reuse-get\",\"type\":\"default\","
                + "\"created_at\":\"2026-01-01T10:20:00Z\",\"ended_at\":\"2026-01-01T10:30:00Z\","
                + "\"blocked_user_ids\":null,\"custom\":{}}}");
            env.Client.Update();
            env.SetNextRawHttpResponse(
                "{\"call\":{\"cid\":\"default:call-reuse-get\",\"id\":\"call-reuse-get\",\"type\":\"default\","
                + "\"created_at\":\"2026-01-01T10:40:00Z\",\"blocked_user_ids\":null,\"custom\":{}}}");
            await env.Client.GetCallAsync(StreamCallType.Default, "call-reuse-get");

            Assert.That(getSnapshots.Count, Is.EqualTo(1),
                "New call instance with null blocked_user_ids must not fire BlockedUserIdsChanged when already empty.");

            // 2. Reused via GetOrCreateCallAsync with Created == true and explicit null blocked_user_ids.
            env.SetNextRawHttpResponse(
                "{\"created\":true,\"call\":{\"cid\":\"default:call-reuse-create\",\"id\":\"call-reuse-create\","
                + "\"type\":\"default\",\"blocked_user_ids\":[\"u-old\"],\"custom\":{}}}");
            var callCreate = await env.Client.GetOrCreateCallAsync(StreamCallType.Default, "call-reuse-create");
            Assert.That(callCreate.BlockedUserIds, Is.EqualTo(new[] { "u-old" }),
                "Precondition: initial created call must have blocked user ID u-old.");

            env.EnqueueRawCoordinatorMessage(
                "{\"type\":\"call.ended\",\"call_cid\":\"default:call-reuse-create\","
                + "\"call\":{\"cid\":\"default:call-reuse-create\",\"id\":\"call-reuse-create\",\"type\":\"default\","
                + "\"ended_at\":\"2026-01-01T11:10:00Z\",\"blocked_user_ids\":null,\"custom\":{}}}");
            env.Client.Update();
            Assert.That(callCreate.EndedAt, Is.Not.Null,
                "Precondition: call.ended must populate EndedAt before GetOrCreateCallAsync recreates the CID.");
            Assert.That(callCreate.BlockedUserIds, Is.EqualTo(new[] { "u-old" }),
                "Precondition: ended call must still hold u-old before recreation.");

            var createSnapshots = new List<string[]>();
            callCreate.BlockedUserIdsChanged += () => createSnapshots.Add(callCreate.BlockedUserIds.ToArray());

            env.SetNextRawHttpResponse(
                "{\"created\":true,\"call\":{\"cid\":\"default:call-reuse-create\",\"id\":\"call-reuse-create\","
                + "\"type\":\"default\",\"blocked_user_ids\":null,\"custom\":{}}}");
            var recreated = await env.Client.GetOrCreateCallAsync(StreamCallType.Default, "call-reuse-create");

            Assert.That(recreated, Is.SameAs(callCreate),
                "GetOrCreateCallAsync recreating a CID must return the cached handle.");
            Assert.That(callCreate.EndedAt, Is.Null,
                "GetOrCreateCallAsync with Created == true must clear EndedAt.");
            Assert.That(callCreate.BlockedUserIds, Is.Empty,
                "GetOrCreateCallAsync creating a new call instance with null blocked_user_ids must clear stale IDs.");
            Assert.That(createSnapshots.Count, Is.EqualTo(1),
                "Clearing stale blocked IDs via GetOrCreateCallAsync must fire BlockedUserIdsChanged once.");
            Assert.That(createSnapshots[0], Is.Empty,
                "BlockedUserIdsChanged handler must observe empty BlockedUserIds after recreation.");
        }

        [UnityTest]
        public IEnumerator When_active_call_not_in_call_cache_expect_block_and_unblock_events_still_update_active_call()
            => When_active_call_not_in_call_cache_expect_block_and_unblock_events_still_update_active_call_Async()
                .RunAsIEnumerator();

        private async Task When_active_call_not_in_call_cache_expect_block_and_unblock_events_still_update_active_call_Async()
        {
            using var env = new BlockedUsersHarness("local-user");
            await env.ConnectAsync();

            env.SetNextGetCallResponse("default", "call-active-uncached", new List<string>());
            var call = (StreamCall)await env.Client.GetCallAsync(StreamCallType.Default, "call-active-uncached");

            env.LowLevelClient.RtcSession.ActiveCall = call;
            try
            {
                env.Cache.Calls.Clear();
                Assert.That(env.Cache.Calls.TryGet(call.Cid, out _), Is.False,
                    "Precondition: active call must be absent from _cache.Calls.");

                var changedCount = 0;
                var updatedCount = 0;
                call.BlockedUserIdsChanged += () => changedCount++;
                call.Updated += () => updatedCount++;

                env.EnqueueCoordinatorEvent(new BlockedUserEventInternalDTO
                {
                    Type = CoordinatorEventType.CallBlockedUser,
                    CallCid = call.Cid,
                    User = new UserResponseInternalDTO
                    {
                        Id = "u-active-blocked",
                        Name = "Active Blocked",
                        Custom = new Dictionary<string, object>(),
                    },
                });
                env.Client.Update();

                Assert.That(call.BlockedUserIds, Is.EqualTo(new[] { "u-active-blocked" }),
                    "Active call must still receive call.blocked_user when absent from _cache.Calls.");
                Assert.That(changedCount, Is.EqualTo(1),
                    "Active call must raise BlockedUserIdsChanged on block event when absent from _cache.Calls.");
                Assert.That(updatedCount, Is.EqualTo(1),
                    "Active call must raise Updated on block event when absent from _cache.Calls.");

                env.EnqueueCoordinatorEvent(new UnblockedUserEventInternalDTO
                {
                    Type = CoordinatorEventType.CallUnblockedUser,
                    CallCid = call.Cid,
                    User = new UserResponseInternalDTO
                    {
                        Id = "u-active-blocked",
                        Name = "Active Unblocked",
                        Custom = new Dictionary<string, object>(),
                    },
                });
                env.Client.Update();

                Assert.That(call.BlockedUserIds, Is.Empty,
                    "Active call must still receive call.unblocked_user when absent from _cache.Calls.");
                Assert.That(changedCount, Is.EqualTo(2),
                    "Active call must raise BlockedUserIdsChanged on unblock event when absent from _cache.Calls.");
                Assert.That(updatedCount, Is.EqualTo(2),
                    "Active call must raise Updated on unblock event when absent from _cache.Calls.");
            }
            finally
            {
                env.LowLevelClient.RtcSession.ActiveCall = null;
            }
        }

        private bool _savedIgnoreFailingMessages;

        private sealed class BlockedUsersHarness : IDisposable
        {
            public StreamVideoClient Client { get; }
            public StreamVideoLowLevelClient LowLevelClient { get; }
            public ICache Cache { get; }

            public BlockedUsersHarness(string defaultUserId)
            {
                _defaultUserId = defaultUserId;
                _serializer = new NewtonsoftJsonSerializer();
                _logs = Substitute.For<ILogs>();
                _wsMessages = new Queue<byte[]>();

                var timeService = Substitute.For<ITimeService>();
                var networkMonitor = Substitute.For<INetworkMonitor>();
                networkMonitor.IsNetworkAvailable.Returns(true);

                _coordinatorWs = Substitute.For<IWebsocketClient>();
                _coordinatorWs.ConnectAsync(Arg.Any<Uri>(), Arg.Any<CancellationToken>())
                    .Returns(_ =>
                    {
                        _wsConnected = true;
                        return Task.CompletedTask;
                    });
                _coordinatorWs.DisconnectAsync(Arg.Any<WebSocketCloseStatus>(), Arg.Any<string>())
                    .Returns(_ =>
                    {
                        _wsConnected = false;
                        return Task.CompletedTask;
                    });
                _coordinatorWs.IsConnected.Returns(_ => _wsConnected);
                _coordinatorWs.When(x => x.Send(Arg.Any<string>())).Do(_ =>
                {
                    var json =
                        $"{{\"type\":\"connection.ok\",\"connection_id\":\"conn-{++_connSeq}\",\"me\":{{\"id\":\"{_connectingUserId}\",\"name\":\"{_connectingUserId}\",\"role\":\"user\",\"custom\":{{}}}}}}";
                    _wsMessages.Enqueue(Encoding.UTF8.GetBytes(json));
                });
                _coordinatorWs.TryDequeueMessage(out Arg.Any<byte[]>()).Returns(call =>
                {
                    if (_wsMessages.Count == 0)
                    {
                        call[0] = null;
                        return false;
                    }

                    call[0] = _wsMessages.Dequeue();
                    return true;
                });

                var http = Substitute.For<IHttpClient>();
                http.HeadAsync(
                        Arg.Any<Uri>(),
                        Arg.Any<ICollection<KeyValuePair<string, IEnumerable<string>>>>(),
                        Arg.Any<CancellationToken>())
                    .Returns(call =>
                    {
                        var headers = call.ArgAt<ICollection<KeyValuePair<string, IEnumerable<string>>>>(1);
                        headers?.Add(new KeyValuePair<string, IEnumerable<string>>("x-amz-cf-pop", new[] { "AMS50" }));
                        return Task.FromResult(new HttpResponse(true, 200, string.Empty));
                    });
                http.SendHttpRequestAsync(
                        Arg.Any<HttpMethodType>(),
                        Arg.Any<Uri>(),
                        Arg.Any<object>(),
                        Arg.Any<CancellationToken>())
                    .Returns(_ =>
                    {
                        var response = _nextHttpResponse ?? new HttpResponse(true, 200, "{}");
                        _nextHttpResponse = null;
                        return Task.FromResult(response);
                    });

                var appInfo = Substitute.For<IApplicationInfo>();
                appInfo.OperatingSystemFamily.Returns("macOS");
                appInfo.OperatingSystem.Returns("15");
                appInfo.CpuArchitecture.Returns("arm64");
                appInfo.DeviceName.Returns("test");
                appInfo.DeviceModel.Returns("test");

                var config = new StreamClientConfig { LogLevel = StreamLogLevel.FailureOnly };
                Client = new StreamVideoClient(
                    _coordinatorWs,
                    () => Substitute.For<IWebsocketClient>(),
                    http,
                    _serializer,
                    timeService,
                    networkMonitor,
                    appInfo,
                    _logs,
                    config,
                    lowLevel =>
                    {
                        var sfuFactory = Substitute.For<ISfuWebSocketFactory>();
                        sfuFactory.Create().Returns(Substitute.For<ISfuWebSocket>());
                        return new RtcSession(
                            sfuFactory,
                            _ => null,
                            _logs,
                            _serializer,
                            timeService,
                            lowLevel,
                            config,
                            networkMonitor);
                    });

                LowLevelClient = ((IInternalStreamVideoClient)Client).InternalLowLevelClient;
                Cache = (ICache)typeof(StreamVideoClient)
                    .GetField("_cache", BindingFlags.Instance | BindingFlags.NonPublic)
                    .GetValue(Client);
            }

            public async Task ConnectAsync(string userId = null)
            {
                _connectingUserId = userId ?? _defaultUserId;
                var creds = new AuthCredentials("api-key", _connectingUserId,
                    StreamVideoClient.CreateDeveloperAuthToken(_connectingUserId));
                var task = Client.ConnectUserAsync(creds);
                var guard = 0;
                while (!task.IsCompleted && guard++ < 200)
                {
                    Client.Update();
                    await Task.Yield();
                }

                await task;
            }

            public void SetNextGetCallResponse(string callType, string callId, List<string> blockedUserIds)
            {
                SetNextGetCallResponse(new GetCallResponseInternalDTO
                {
                    Call = new CallResponseInternalDTO
                    {
                        Cid = $"{callType}:{callId}",
                        Type = callType,
                        Id = callId,
                        BlockedUserIds = blockedUserIds,
                        Custom = new Dictionary<string, object>(),
                    },
                });
            }

            public void SetNextGetCallResponse(GetCallResponseInternalDTO dto)
            {
                _nextHttpResponse = new HttpResponse(true, 200, _serializer.Serialize(dto));
            }

            public void SetNextRawHttpResponse(string json)
            {
                _nextHttpResponse = new HttpResponse(true, 200, json);
            }

            public void EnqueueCoordinatorEvent<T>(T evt)
            {
                _wsMessages.Enqueue(Encoding.UTF8.GetBytes(_serializer.Serialize(evt)));
            }

            public void EnqueueRawCoordinatorMessage(string json)
            {
                _wsMessages.Enqueue(Encoding.UTF8.GetBytes(json));
            }

            public void Dispose()
            {
                Client?.Dispose();
            }

            private readonly string _defaultUserId;
            private readonly ISerializer _serializer;
            private readonly ILogs _logs;
            private readonly IWebsocketClient _coordinatorWs;
            private readonly Queue<byte[]> _wsMessages;
            private HttpResponse? _nextHttpResponse;
            private bool _wsConnected;
            private string _connectingUserId;
            private int _connSeq;
        }
    }
}
#endif
