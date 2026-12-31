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
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NSubstitute;
using NUnit.Framework;
using StreamVideo.Core;
using StreamVideo.Core.Auth;
using StreamVideo.Core.BackgroundFilters;
using StreamVideo.Core.Configs;
using StreamVideo.Core.DeviceManagers;
using StreamVideo.Core.Exceptions;
using StreamVideo.Core.InternalDTO.Events;
using StreamVideo.Core.InternalDTO.Models;
using StreamVideo.Core.InternalDTO.Requests;
using StreamVideo.Core.InternalDTO.Responses;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Core.LowLevelClient.WebSockets;
using StreamVideo.Core.Models;
using StreamVideo.Core.Models.Sfu;
using StreamVideo.Core.QueryBuilders.Filters;
using StreamVideo.Core.QueryBuilders.Filters.CallMembers;
using StreamVideo.Core.QueryBuilders.Filters.Calls;
using StreamVideo.Core.State;
using StreamVideo.Core.State.Caches;
using StreamVideo.Core.StatefulModels;
using StreamVideo.Core.Web;
using StreamVideo.Libs.AppInfo;
using StreamVideo.Libs.Auth;
using StreamVideo.Libs.Http;
using StreamVideo.Libs.Logs;
using StreamVideo.Libs.NetworkMonitors;
using StreamVideo.Libs.Serialization;
using StreamVideo.Libs.Time;
using StreamVideo.Libs.Websockets;
using StreamVideo.Tests.Shared;
using StreamVideo.v1.Sfu.Models;
using Unity.WebRTC;
using UnityEngine;
using UnityEngine.TestTools;
using AudioSettings = StreamVideo.Core.Models.AudioSettings;
using ParticipantCount = StreamVideo.Core.Models.Sfu.ParticipantCount;
using SfuParticipant = StreamVideo.v1.Sfu.Models.Participant;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Comprehensive EditMode tests for the 1.0 public API contract across <see cref="StreamVideoClient"/>,
    /// <see cref="StreamCall"/>, <see cref="StreamCustomData"/>, <see cref="CallSession"/>, queries, events,
    /// handle scoping, and public API surface hygiene (UNI-411).
    /// </summary>
    internal sealed class PublicApiContractTests
    {
        [SetUp]
        public void SetUp()
        {
            _savedIgnoreFailingMessages = LogAssert.ignoreFailingMessages;
            LogAssert.ignoreFailingMessages = true;
            _serializer = new NewtonsoftJsonSerializer();
        }

        [TearDown]
        public void TearDown()
        {
            LogAssert.ignoreFailingMessages = _savedIgnoreFailingMessages;
        }

        #region T03 — Custom Data

        [Test]
        public void When_try_get_custom_data_has_incompatible_type_expect_false_and_default()
        {
            var data = new StreamCustomData(_serializer, () => Task.CompletedTask);
            data.ReplaceAllWith(new Dictionary<string, object>
            {
                ["text"] = "not-a-number",
                ["count"] = 42L,
                ["flag"] = true,
                ["obj"] = JObject.Parse("{\"Name\":\"Alice\",\"Score\":7}"),
                ["nullVal"] = null,
            });

            Assert.That(data.TryGet<int>("text", out var badInt), Is.False,
                "Converting a non-numeric string to int must return false.");
            Assert.That(badInt, Is.EqualTo(0), "Failed int conversion must output default(int).");

            Assert.That(data.TryGet<string>("count", out var badStr), Is.False,
                "Converting an integer to string must return false.");
            Assert.That(badStr, Is.Null, "Failed string conversion must output null.");

            Assert.That(data.TryGet<bool>("count", out var badBool), Is.False,
                "Converting an integer to bool must return false.");
            Assert.That(badBool, Is.False);

            Assert.That(data.TryGet<int>("flag", out var boolAsInt), Is.False,
                "Converting a bool to int must return false.");
            Assert.That(boolAsInt, Is.EqualTo(0));

            Assert.That(data.TryGet<int>("obj", out var objAsInt), Is.False,
                "Converting a JSON object to int must return false.");
            Assert.That(objAsInt, Is.EqualTo(0));

            Assert.That(data.TryGet<int>("nullVal", out var nullAsInt), Is.False,
                "Converting null to non-nullable int must return false.");
            Assert.That(data.TryGet<int?>("nullVal", out var nullAsNullableInt), Is.True,
                "Converting null to nullable int? must succeed with null.");
            Assert.That(nullAsNullableInt, Is.Null);

            Assert.That(data.TryGet<int>("count", out var okInt), Is.True,
                "Converting JSON long 42L to int must succeed.");
            Assert.That(okInt, Is.EqualTo(42));

            Assert.That(data.TryGet<SamplePayload>("obj", out var okPayload), Is.True,
                "Converting JObject to custom struct must succeed.");
            Assert.That(okPayload.Name, Is.EqualTo("Alice"));
            Assert.That(okPayload.Score, Is.EqualTo(7));
        }

        [UnityTest]
        public IEnumerator When_set_async_or_set_many_async_fails_expect_only_failed_keys_rolled_back()
            => When_set_async_or_set_many_async_fails_expect_only_failed_keys_rolled_back_Async().RunAsIEnumerator();

        private async Task When_set_async_or_set_many_async_fails_expect_only_failed_keys_rolled_back_Async()
        {
            var syncTcs = new TaskCompletionSource<bool>();
            var data = new StreamCustomData(_serializer, () => syncTcs.Task);
            data.ReplaceAllWith(new Dictionary<string, object>
            {
                ["existing"] = "original",
                ["untouched"] = "keep-me",
            });

            var failedSetTask = data.SetManyAsync(new (string key, object value)[]
            {
                ("existing", "attempted"),
                ("brand_new", 99),
            });

            // Simulate an unrelated key changing while the failing write is in flight.
            data.InternalDictionary["unrelated_concurrent"] = "preserved";

            syncTcs.SetException(new InvalidOperationException("Server rejected custom data"));

            try
            {
                await failedSetTask;
                Assert.Fail("SetManyAsync must rethrow the server sync exception.");
            }
            catch (InvalidOperationException)
            {
            }

            Assert.That(data.Get<string>("existing"), Is.EqualTo("original"),
                "Pre-existing key modified by failed SetManyAsync must roll back to its previous value.");
            Assert.That(data.ContainsKey("brand_new"), Is.False,
                "New key added by failed SetManyAsync must be removed on rollback.");
            Assert.That(data.Get<string>("untouched"), Is.EqualTo("keep-me"),
                "Unrelated existing keys must remain untouched.");
            Assert.That(data.Get<string>("unrelated_concurrent"), Is.EqualTo("preserved"),
                "Keys added concurrently while SetManyAsync failed must not be clobbered by rollback.");
        }

        [UnityTest]
        public IEnumerator When_failed_set_async_races_with_same_value_accepted_write_expect_accepted_write_preserved()
            => When_failed_set_async_races_with_same_value_accepted_write_expect_accepted_write_preserved_Async()
                .RunAsIEnumerator();

        private async Task When_failed_set_async_races_with_same_value_accepted_write_expect_accepted_write_preserved_Async()
        {
            var firstSyncTcs = new TaskCompletionSource<bool>();
            var callCount = 0;
            var data = new StreamCustomData(_serializer, () =>
            {
                callCount++;
                return callCount == 1 ? firstSyncTcs.Task : Task.CompletedTask;
            });

            var failedWrite = data.SetAsync("flag", "same-value");
            await data.SetAsync("flag", "same-value");

            firstSyncTcs.SetException(new InvalidOperationException("First write failed"));

            try
            {
                await failedWrite;
                Assert.Fail("Failed SetAsync must rethrow the server sync exception.");
            }
            catch (InvalidOperationException)
            {
            }

            Assert.That(data.ContainsKey("flag"), Is.True,
                "Failed rollback must not remove a key overwritten by a newer accepted write with the same value.");
            Assert.That(data.Get<string>("flag"), Is.EqualTo("same-value"));
        }

        [Test]
        public void When_set_many_async_has_null_key_after_valid_key_expect_no_partial_mutation()
        {
            var syncCalls = 0;
            var data = new StreamCustomData(_serializer, () =>
            {
                syncCalls++;
                return Task.CompletedTask;
            });
            data.ReplaceAllWith(new Dictionary<string, object>
            {
                ["existing"] = "original",
            });

            Assert.Throws<ArgumentException>(() => data.SetManyAsync(new (string key, object value)[]
            {
                ("existing", "mutated"),
                ("brand_new", 123),
                (null, "invalid"),
            }).GetAwaiter().GetResult(), "SetManyAsync must throw ArgumentException when any entry has a null key.");

            Assert.That(syncCalls, Is.EqualTo(0),
                "Server sync callback must not run when SetManyAsync input validation fails.");
            Assert.That(data.Get<string>("existing"), Is.EqualTo("original"),
                "Existing keys must not be partially mutated when a later entry has a null key.");
            Assert.That(data.ContainsKey("brand_new"), Is.False,
                "New keys must not be partially inserted when a later entry has a null key.");
        }

        [Test]
        public void When_call_member_has_null_custom_dto_expect_non_null_empty_read_only_dictionary()
        {
            var member = new CallMember();
            ((IStateLoadableFrom<MemberResponseInternalDTO, CallMember>)member).LoadFromDto(
                new MemberResponseInternalDTO
                {
                    UserId = "user-1",
                    Role = "user",
                    Custom = null,
                    DeletedAt = null,
                    User = new UserResponseInternalDTO { Id = "user-1", Custom = new Dictionary<string, object>() }
                },
                Substitute.For<ICache>());

            Assert.That(member.Custom, Is.Not.Null, "CallMember.Custom must never be null.");
            Assert.That(member.Custom.Count, Is.EqualTo(0), "CallMember.Custom must be empty when DTO Custom is null.");
            Assert.That(member.DeletedAt, Is.Null, "CallMember.DeletedAt must be null when omitted.");
        }

        #endregion

        #region T07 — Nullable Timestamps, Collections, Session, Anonymous Count, 404 vs 500

        [Test]
        public void When_optional_timestamps_omitted_in_json_expect_null_instead_of_min_value()
        {
            var callDto = _serializer.Deserialize<CallResponseInternalDTO>(
                "{\"cid\":\"default:c1\",\"id\":\"c1\",\"type\":\"default\",\"created_at\":\"2026-01-01T00:00:00Z\",\"updated_at\":\"2026-01-01T00:00:00Z\"}");
            Assert.That(callDto.StartsAt, Is.Null, "Omitted starts_at must deserialize to null.");
            Assert.That(callDto.EndedAt, Is.Null, "Omitted ended_at must deserialize to null.");

            var sessionDto = _serializer.Deserialize<CallSessionResponseInternalDTO>("{\"id\":\"s1\"}");
            Assert.That(sessionDto.StartedAt, Is.Null, "Omitted session started_at must deserialize to null.");
            Assert.That(sessionDto.EndedAt, Is.Null, "Omitted session ended_at must deserialize to null.");
            Assert.That(sessionDto.LiveStartedAt, Is.Null, "Omitted live_started_at must deserialize to null.");
            Assert.That(sessionDto.LiveEndedAt, Is.Null, "Omitted live_ended_at must deserialize to null.");

            var memberDto = _serializer.Deserialize<MemberResponseInternalDTO>("{\"user_id\":\"u1\"}");
            Assert.That(memberDto.DeletedAt, Is.Null, "Omitted member deleted_at must deserialize to null.");

            var recDto = _serializer.Deserialize<CallRecordingInternalDTO>(
                "{\"filename\":\"a.mp4\",\"url\":\"https://example.invalid/a.mp4\",\"start_time\":\"2026-01-01T00:00:00Z\"}");
            var recording = CallRecording.FromDto(recDto);
            Assert.That(recording.EndTime, Is.Null, "Omitted recording end_time must deserialize to null.");
        }

        [Test]
        public void When_call_has_null_session_expect_empty_participants_null_local_participant_and_owner_check_safe()
        {
            using var env = new ContractClientHarness("user-owner");
            var call = env.CreateCachedCall("default", "unjoined-call", createdById: "user-owner", withSession: false);

            Assert.That(call.Session, Is.Null, "Precondition: unjoined call has null session.");
            Assert.That(call.Participants, Is.Not.Null, "Participants must never be null when Session is null.");
            Assert.That(call.Participants.Count, Is.EqualTo(0), "Participants must be empty when Session is null.");
            Assert.That(call.GetLocalParticipant(), Is.Null,
                "GetLocalParticipant must return null when not joined.");
            Assert.That(call.IsLocalUserOwner, Is.True,
                "IsLocalUserOwner must match CreatedBy.Id against local user even on unjoined fetched calls.");

            var otherCall = env.CreateCachedCall("default", "other-call", createdById: "someone-else", withSession: false);
            Assert.That(otherCall.IsLocalUserOwner, Is.False,
                "IsLocalUserOwner must be false when CreatedBy.Id differs from local user.");

            var noCreatorCall = env.CreateCachedCall("default", "no-creator", createdById: null, withSession: false);
            Assert.That(noCreatorCall.IsLocalUserOwner, Is.False,
                "IsLocalUserOwner must not throw NRE when CreatedBy is null.");
        }

        [Test]
        public void When_update_from_dto_has_null_session_expect_live_active_session_kept_and_non_active_cleared()
        {
            using var env = new ContractClientHarness("user-1");
            var activeCall = env.CreateCachedCall("default", "active-call", createdById: "user-1", withSession: true);
            var watchedCall = env.CreateCachedCall("default", "watched-call", createdById: "user-1", withSession: true);

            env.RtcSession.ActiveCall = activeCall;
            env.RtcSession.CallState = CallingState.Joined;

            var liveSession = activeCall.Session;
            Assert.That(liveSession, Is.Not.Null);
            Assert.That(watchedCall.Session, Is.Not.Null);

            // Null session on active call without EndedAt must NOT wipe the live SFU session.
            env.Cache.TryCreateOrUpdate(new CallResponseInternalDTO
            {
                Cid = activeCall.Cid,
                Id = activeCall.Id,
                Type = "default",
                Session = null,
                EndedAt = null,
                Custom = new Dictionary<string, object>(),
            });
            Assert.That(activeCall.Session, Is.SameAs(liveSession),
                "UpdateFromDto with dto.Session == null must not wipe a live joined SFU session.");

            // Null session on non-active watched call MUST clear Session.
            env.Cache.TryCreateOrUpdate(new CallResponseInternalDTO
            {
                Cid = watchedCall.Cid,
                Id = watchedCall.Id,
                Type = "default",
                Session = null,
                EndedAt = null,
                Custom = new Dictionary<string, object>(),
            });
            Assert.That(watchedCall.Session, Is.Null,
                "UpdateFromDto with dto.Session == null must clear Session on non-active calls.");

            // Null session WITH EndedAt set MUST clear Session even on the active call.
            env.Cache.TryCreateOrUpdate(new CallResponseInternalDTO
            {
                Cid = activeCall.Cid,
                Id = activeCall.Id,
                Type = "default",
                Session = null,
                EndedAt = DateTimeOffset.UtcNow,
                Custom = new Dictionary<string, object>(),
            });
            Assert.That(activeCall.Session, Is.Null,
                "UpdateFromDto with dto.Session == null and EndedAt set must clear Session.");
        }

        [Test]
        public void When_call_ended_dto_clears_session_expect_participant_pin_and_speaker_state_released()
        {
            using var env = new ContractClientHarness("user-1");
            var activeCall = env.Cache.TryCreateOrUpdate(new CallResponseInternalDTO
            {
                Cid = "default:ended-cleanup",
                Id = "ended-cleanup",
                Type = "default",
                Custom = new Dictionary<string, object>(),
                Session = new CallSessionResponseInternalDTO
                {
                    Id = "sess-ended-cleanup",
                    Participants = new List<CallParticipantResponseInternalDTO>(),
                },
            });

            env.RtcSession.ActiveCall = activeCall;
            env.RtcSession.CallState = CallingState.Joined;

            activeCall.Session.UpdateFromSfu(new StreamVideo.v1.Sfu.Events.ParticipantJoined
            {
                Participant = new SfuParticipant
                {
                    SessionId = "p-sess-1",
                    UserId = "remote-1",
                },
            }, env.Cache);

            Assert.That(activeCall.Participants.Count, Is.EqualTo(1),
                "Precondition: SFU ParticipantJoined must populate activeCall.Participants.");
            var participant = (StreamVideoCallParticipant)activeCall.Participants[0];
            participant.SetIsPinned(true);
            participant.IsDominantSpeaker = true;

            env.Cache.TryCreateOrUpdate(new CallResponseInternalDTO
            {
                Cid = activeCall.Cid,
                Id = activeCall.Id,
                Type = "default",
                Session = null,
                EndedAt = DateTimeOffset.UtcNow,
                Custom = new Dictionary<string, object>(),
            });

            Assert.That(activeCall.Session, Is.Null,
                "Ended call DTO with null Session must clear Session.");
            Assert.That(participant.IsPinned, Is.False,
                "Clearing Session on call.ended must reset participant IsPinned state.");
            Assert.That(participant.IsDominantSpeaker, Is.False,
                "Clearing Session on call.ended must reset participant IsDominantSpeaker state.");
        }

        [Test]
        public void When_session_has_anonymous_participants_expect_total_includes_them_without_double_counting()
        {
            var session = new CallSession();
            ((IStateLoadableFrom<CallSessionResponseInternalDTO, CallSession>)session).LoadFromDto(
                new CallSessionResponseInternalDTO
                {
                    Id = "s-1",
                    AnonymousParticipantCount = 10,
                    ParticipantsCountByRole = new Dictionary<string, int>
                    {
                        ["host"] = 1,
                        ["user"] = 4,
                    },
                },
                Substitute.For<ICache>());

            Assert.That(session.ParticipantCount.Anonymous, Is.EqualTo(10u));
            Assert.That(session.ParticipantCount.Total, Is.EqualTo(15u),
                "ParticipantCount.Total must include anonymous viewers alongside non-anonymous role counts.");

            // If backend also sends an "anonymous" role key, must NOT double-count.
            ((IStateLoadableFrom<CallSessionResponseInternalDTO, CallSession>)session).LoadFromDto(
                new CallSessionResponseInternalDTO
                {
                    Id = "s-1",
                    AnonymousParticipantCount = 10,
                    ParticipantsCountByRole = new Dictionary<string, int>
                    {
                        ["host"] = 1,
                        ["anonymous"] = 10,
                    },
                },
                Substitute.For<ICache>());

            Assert.That(session.ParticipantCount.Anonymous, Is.EqualTo(10u));
            Assert.That(session.ParticipantCount.Total, Is.EqualTo(11u),
                "ParticipantCount.Total must not double-count anonymous viewers if participants_count_by_role includes an anonymous key.");
        }

        [UnityTest]
        public IEnumerator When_get_call_returns_404_or_code_16_expect_null_and_500_throws()
            => When_get_call_returns_404_or_code_16_expect_null_and_500_throws_Async().RunAsIEnumerator();

        private async Task When_get_call_returns_404_or_code_16_expect_null_and_500_throws_Async()
        {
            using var env = new ContractClientHarness("user-1");
            await env.ConnectAsync();

            env.SetNextHttpResponse(new HttpResponse(false, 404,
                "{\"code\":16,\"StatusCode\":404,\"message\":\"Can't find call\"}"));
            var notFound = await env.Client.GetCallAsync(StreamCallType.Default, "missing-call");
            Assert.That(notFound, Is.Null, "GetCallAsync must return null on HTTP 404 / Stream code 16.");

            env.SetNextHttpResponse(new HttpResponse(false, 500,
                "{\"code\":1000,\"StatusCode\":500,\"message\":\"Internal server error\"}"));
            StreamApiException caught = null;
            try
            {
                await env.Client.GetCallAsync(StreamCallType.Default, "error-call");
            }
            catch (StreamApiException ex)
            {
                caught = ex;
            }

            Assert.That(caught, Is.Not.Null, "GetCallAsync must throw StreamApiException on HTTP 500.");
            Assert.That(caught.StatusCode, Is.EqualTo(500));
        }

        #endregion

        #region T11 Leftover — recording_failed clears Recording

        [Test]
        public void When_recording_failed_event_arrives_expect_recording_cleared_before_event_fires()
        {
            using var env = new ContractClientHarness("user-1");
            var call = env.CreateCachedCall("default", "rec-call", createdById: "user-1", withSession: true);
            call.InternalHandleCallRecordingStartedEvent(new CallRecordingStartedEventInternalDTO
            {
                CallCid = call.Cid,
            });
            Assert.That(call.Recording, Is.True, "Precondition: Recording must be true after recording_started.");

            var eventsOrder = new List<string>();
            var recordingWhenFailedFired = true;
            CallRecordingEvent failedEvent = null;
            var failedAt = new DateTimeOffset(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);
            call.Updated += () => eventsOrder.Add("updated");
            call.RecordingFailed += evt =>
            {
                recordingWhenFailedFired = call.Recording;
                failedEvent = evt;
                eventsOrder.Add("failed");
            };

            env.EnqueueCoordinatorEvent(new CallRecordingFailedEventInternalDTO
            {
                Type = CoordinatorEventType.CallRecordingFailed,
                CallCid = call.Cid,
                EgressId = "egress-fail-1",
                CreatedAt = failedAt,
            });
            env.Client.Update();

            Assert.That(call.Recording, Is.False, "recording_failed must set Recording to false.");
            Assert.That(recordingWhenFailedFired, Is.False,
                "Recording must already be false before RecordingFailed is invoked.");
            Assert.That(failedEvent, Is.Not.Null, "RecordingFailed must deliver a CallRecordingEvent payload.");
            Assert.That(failedEvent.RecordingType, Is.EqualTo(RecordingType.Composite),
                "Missing recording_type on recording_failed must default to Composite.");
            Assert.That(failedEvent.EgressId, Is.EqualTo("egress-fail-1"),
                "RecordingFailed payload must preserve egress_id.");
            Assert.That(failedEvent.CreatedAt, Is.EqualTo(failedAt),
                "RecordingFailed payload must preserve created_at.");
            Assert.That(eventsOrder, Is.EqualTo(new[] { "updated", "failed" }),
                "Updated must fire before RecordingFailed, matching HLS failed.");
        }

        #endregion

        #region T01 — JoinCallOptions & BuildJoinCallRequest

        [Test]
        public void When_building_join_call_request_expect_default_create_false_and_no_fabricated_starts_at()
        {
            var defaultOptions = new JoinCallOptions();
            Assert.That(defaultOptions.Create, Is.False, "JoinCallOptions.Create must default to false.");

            var joinExisting = RtcSession.BuildJoinCallRequest(
                new JoinCallData(StreamCallType.Default, "c1", create: false, ring: false, notify: false),
                "ams");
            Assert.That(joinExisting.Create, Is.False);
            Assert.That(joinExisting.Data, Is.Null, "Data must be null when Create is false.");
            var existingJson = _serializer.Serialize(joinExisting);
            Assert.That(existingJson, Does.Not.Contain("starts_at"),
                "Join request JSON must never fabricate starts_at when Create is false.");

            var joinCreate = RtcSession.BuildJoinCallRequest(
                new JoinCallData(StreamCallType.Default, "c1", create: true, ring: false, notify: false),
                "ams");
            Assert.That(joinCreate.Create, Is.True);
            Assert.That(joinCreate.Data, Is.Not.Null);
            Assert.That(joinCreate.Data.StartsAt, Is.Null,
                "BuildJoinCallRequest must never fabricate StartsAt when Create is true.");
            var createJson = _serializer.Serialize(joinCreate);
            Assert.That(createJson, Does.Not.Contain("starts_at"),
                "Serialized create join request must omit starts_at.");
        }

        #endregion

        #region T04 — Lifecycle Events, CallLeft Order/Reasons, Re-entrant Join, Disconnected Isolation

        [UnityTest]
        public IEnumerator When_call_left_fires_expect_active_call_null_and_reentrant_join_succeeds()
            => When_call_left_fires_expect_active_call_null_and_reentrant_join_succeeds_Async().RunAsIEnumerator();

        private async Task When_call_left_fires_expect_active_call_null_and_reentrant_join_succeeds_Async()
        {
            using var harness = new RtcSessionRecoveryHarness();
            var firstCall = await harness.ConnectAndJoinAsync("call-first");

            IStreamCall activeCallDuringLeaving = null;
            IStreamCall activeCallDuringLeft = firstCall;
            CallLeaveReason? observedReason = null;
            Task<IStreamCall> reentrantJoinTask = null;

            harness.Client.CallLeaving += _ => activeCallDuringLeaving = harness.Client.ActiveCall;
            harness.Client.CallLeft += (call, reason) =>
            {
                if (call.Id == "call-first")
                {
                    activeCallDuringLeft = harness.Client.ActiveCall;
                    observedReason = reason;
                    reentrantJoinTask = harness.Client.JoinCallAsync(
                        StreamCallType.Default, "call-second", new JoinCallOptions { Create = true });
                }
            };

            await firstCall.LeaveAsync();

            Assert.That(activeCallDuringLeaving, Is.SameAs(firstCall),
                "CallLeaving must fire while ActiveCall is still accessible.");
            Assert.That(activeCallDuringLeft, Is.Null,
                "ActiveCall must already be null before CallLeft fires.");
            Assert.That(observedReason, Is.EqualTo(CallLeaveReason.UserLeft),
                "Leaving via LeaveAsync must report CallLeaveReason.UserLeft.");
            Assert.That(reentrantJoinTask, Is.Not.Null, "CallLeft handler must have started re-entrant join.");

            var secondCall = await reentrantJoinTask;
            Assert.That(secondCall, Is.Not.Null, "Re-entrant JoinCallAsync from CallLeft must succeed.");
            Assert.That(secondCall.Id, Is.EqualTo("call-second"));
            Assert.That(harness.Client.ActiveCall, Is.SameAs(secondCall),
                "ActiveCall must point to the newly joined call after re-entrant JoinCallAsync.");
        }

        [UnityTest]
        public IEnumerator When_active_call_ended_event_fires_expect_call_left_before_ended_and_reentrant_join_succeeds()
            => When_active_call_ended_event_fires_expect_call_left_before_ended_and_reentrant_join_succeeds_Async()
                .RunAsIEnumerator();

        private async Task When_active_call_ended_event_fires_expect_call_left_before_ended_and_reentrant_join_succeeds_Async()
        {
            using var harness = new RtcSessionRecoveryHarness();
            var firstCall = await harness.ConnectAndJoinAsync("call-ended-first");

            var events = new List<string>();
            CallLeaveReason? observedReason = null;
            IStreamCall activeCallDuringEnded = firstCall;
            Task leaveTask = null;
            Task<IStreamCall> reentrantJoinTask = null;

            harness.Client.CallLeft += (call, reason) =>
            {
                if (call.Id == "call-ended-first")
                {
                    observedReason = reason;
                    events.Add("left");
                }
            };
            firstCall.Ended += () =>
            {
                events.Add("ended");
                activeCallDuringEnded = harness.Client.ActiveCall;
                leaveTask = firstCall.LeaveAsync();
                reentrantJoinTask = harness.Client.JoinCallAsync(
                    StreamCallType.Default, "call-ended-second", new JoinCallOptions { Create = true });
            };

            harness.Coordinator.SendCallEndedEvent(firstCall.Cid);
            await harness.SettleAsync();

            Assert.That(events, Is.EqualTo(new[] { "left", "ended" }),
                "Active call teardown and CallLeft must complete before IStreamCall.Ended fires.");
            Assert.That(activeCallDuringEnded, Is.Null,
                "ActiveCall must already be null when IStreamCall.Ended fires for the active call.");
            Assert.That(observedReason, Is.EqualTo(CallLeaveReason.CallEndedByServer),
                "Calling LeaveAsync inside IStreamCall.Ended must not overwrite CallLeaveReason.CallEndedByServer.");
            Assert.That(leaveTask, Is.Not.Null);
            await leaveTask;
            Assert.That(reentrantJoinTask, Is.Not.Null, "IStreamCall.Ended handler must have started re-entrant join.");

            var secondCall = await reentrantJoinTask;
            Assert.That(secondCall, Is.Not.Null, "Re-entrant JoinCallAsync from IStreamCall.Ended must succeed.");
            Assert.That(secondCall.Id, Is.EqualTo("call-ended-second"));
            Assert.That(harness.Client.ActiveCall, Is.SameAs(secondCall),
                "ActiveCall must point to the newly joined call after re-entrant join from IStreamCall.Ended.");
        }

        [Test]
        public void When_inspecting_call_leave_reason_enum_expect_pinned_values_and_handler_signature()
        {
            Assert.That((int)CallLeaveReason.Unknown, Is.EqualTo(0),
                "CallLeaveReason.Unknown must stay pinned to 0.");
            Assert.That((int)CallLeaveReason.UserLeft, Is.EqualTo(1),
                "CallLeaveReason.UserLeft must stay pinned to 1.");
            Assert.That((int)CallLeaveReason.CallEndedByServer, Is.EqualTo(2),
                "CallLeaveReason.CallEndedByServer must stay pinned to 2.");
            Assert.That((int)CallLeaveReason.Kicked, Is.EqualTo(3),
                "CallLeaveReason.Kicked must stay pinned to 3.");
            Assert.That((int)CallLeaveReason.ConnectionFailed, Is.EqualTo(4),
                "CallLeaveReason.ConnectionFailed must stay pinned to 4.");
            Assert.That((int)CallLeaveReason.ClientDisconnected, Is.EqualTo(5),
                "CallLeaveReason.ClientDisconnected must stay pinned to 5.");
            Assert.That((int)CallLeaveReason.LiveEnded, Is.EqualTo(6),
                "CallLeaveReason.LiveEnded must be appended at 6.");
            Assert.That((int)CallLeaveReason.SessionEnded, Is.EqualTo(7),
                "CallLeaveReason.SessionEnded must be appended at 7.");
            Assert.That((int)CallLeaveReason.BackstageAccessLost, Is.EqualTo(8),
                "CallLeaveReason.BackstageAccessLost must be appended at 8.");
            Assert.That(Enum.GetValues(typeof(CallLeaveReason)).Length, Is.EqualTo(9),
                "CallLeaveReason enum snapshot must be updated if members are added.");

            var invokeMethod = typeof(CallLeftHandler).GetMethod("Invoke");
            Assert.That(invokeMethod, Is.Not.Null, "CallLeftHandler must expose Invoke.");
            Assert.That(invokeMethod.ReturnType, Is.EqualTo(typeof(void)),
                "CallLeftHandler must return void.");
            var parameters = invokeMethod.GetParameters();
            Assert.That(parameters.Length, Is.EqualTo(2),
                "CallLeftHandler must keep its two-parameter signature.");
            Assert.That(parameters[0].ParameterType, Is.EqualTo(typeof(IStreamCall)),
                "CallLeftHandler first parameter must remain IStreamCall.");
            Assert.That(parameters[1].ParameterType, Is.EqualTo(typeof(CallLeaveReason)),
                "CallLeftHandler second parameter must remain CallLeaveReason.");
        }

        [Test]
        public void When_mapping_stop_reason_text_expect_distinct_strings_and_non_user_leaves_not_labeled_as_user_leave()
        {
            var userLeftText = StreamVideoClient.GetStopReasonText(CallLeaveReason.UserLeft);
            var serverEndedText = StreamVideoClient.GetStopReasonText(CallLeaveReason.CallEndedByServer);

            Assert.That(userLeftText, Is.EqualTo("User is leaving the call"),
                "UserLeft stop reason must preserve the existing user-leave log string.");
            Assert.That(serverEndedText, Is.EqualTo("Call ended by server"),
                "CallEndedByServer stop reason must preserve the existing server-end log string.");

            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (CallLeaveReason reason in Enum.GetValues(typeof(CallLeaveReason)))
            {
                var text = StreamVideoClient.GetStopReasonText(reason);
                Assert.That(string.IsNullOrWhiteSpace(text), Is.False,
                    $"Stop reason text for {reason} must not be empty.");
                Assert.That(seen.Add(text), Is.True,
                    $"Stop reason text '{text}' for {reason} must be distinct.");

                if (reason != CallLeaveReason.UserLeft)
                {
                    Assert.That(text, Is.Not.EqualTo(userLeftText),
                        $"Non-user leave reason {reason} must not be labeled as a user leave.");
                }
            }
        }

        [UnityTest]
        public IEnumerator When_leaving_for_each_reason_expect_matching_call_leave_reason()
            => When_leaving_for_each_reason_expect_matching_call_leave_reason_Async().RunAsIEnumerator();

        private async Task When_leaving_for_each_reason_expect_matching_call_leave_reason_Async()
        {
            // 1. Kicked via SFU CallEndedReason.Kicked
            using (var harness = new RtcSessionRecoveryHarness())
            {
                await harness.ConnectAndJoinAsync("call-kicked");
                CallLeaveReason? reason = null;
                harness.Client.CallLeft += (_, r) => reason = r;

                harness.Sfu.SendCallEnded(CallEndedReason.Kicked);
                await harness.SettleAsync();

                Assert.That(reason, Is.EqualTo(CallLeaveReason.Kicked),
                    "SFU CallEnded with Kicked must propagate CallLeaveReason.Kicked.");
            }

            // 2. CallEndedByServer via SFU CallEndedReason.Ended
            using (var harness = new RtcSessionRecoveryHarness())
            {
                await harness.ConnectAndJoinAsync("call-sfu-ended");
                CallLeaveReason? reason = null;
                harness.Client.CallLeft += (_, r) => reason = r;

                harness.Sfu.SendCallEnded(CallEndedReason.Ended);
                await harness.SettleAsync();

                Assert.That(reason, Is.EqualTo(CallLeaveReason.CallEndedByServer),
                    "SFU CallEnded with Ended must propagate CallLeaveReason.CallEndedByServer.");
            }

            // 3. LiveEnded via SFU CallEndedReason.LiveEnded
            using (var harness = new RtcSessionRecoveryHarness())
            {
                var call = await harness.ConnectAndJoinAsync("call-sfu-live-ended");
                CallLeaveReason? reason = null;
                var endedRaised = false;
                call.Ended += () => endedRaised = true;
                harness.Client.CallLeft += (_, r) => reason = r;

                harness.Sfu.SendCallEnded(CallEndedReason.LiveEnded);
                await harness.SettleAsync();

                Assert.That(reason, Is.EqualTo(CallLeaveReason.LiveEnded),
                    "SFU CallEnded with LiveEnded must propagate CallLeaveReason.LiveEnded.");
                Assert.That(call.EndedAt, Is.Null,
                    "SFU LiveEnded must not set EndedAt on the durable call.");
                Assert.That(endedRaised, Is.False,
                    "SFU LiveEnded must not synthesize IStreamCall.Ended.");
            }

            // 4. SessionEnded via SFU CallEndedReason.SessionEnded
            using (var harness = new RtcSessionRecoveryHarness())
            {
                var call = await harness.ConnectAndJoinAsync("call-sfu-session-ended");
                CallLeaveReason? reason = null;
                var endedRaised = false;
                call.Ended += () => endedRaised = true;
                harness.Client.CallLeft += (_, r) => reason = r;

                harness.Sfu.SendCallEnded(CallEndedReason.SessionEnded);
                await harness.SettleAsync();

                Assert.That(reason, Is.EqualTo(CallLeaveReason.SessionEnded),
                    "SFU CallEnded with SessionEnded must propagate CallLeaveReason.SessionEnded.");
                Assert.That(call.EndedAt, Is.Null,
                    "SFU SessionEnded must not set EndedAt on the durable call.");
                Assert.That(endedRaised, Is.False,
                    "SFU SessionEnded must not synthesize IStreamCall.Ended.");
            }

            // 5. Unknown via SFU CallEndedReason.Unspecified
            using (var harness = new RtcSessionRecoveryHarness())
            {
                await harness.ConnectAndJoinAsync("call-sfu-unspecified");
                CallLeaveReason? reason = null;
                harness.Client.CallLeft += (_, r) => reason = r;

                harness.Sfu.SendCallEnded(CallEndedReason.Unspecified);
                await harness.SettleAsync();

                Assert.That(reason, Is.EqualTo(CallLeaveReason.Unknown),
                    "SFU CallEnded with Unspecified must map to CallLeaveReason.Unknown.");
            }

            // 6. Unknown via unrecognized future SFU CallEndedReason value
            using (var harness = new RtcSessionRecoveryHarness())
            {
                await harness.ConnectAndJoinAsync("call-sfu-future");
                CallLeaveReason? reason = null;
                harness.Client.CallLeft += (_, r) => reason = r;

                harness.Sfu.SendCallEnded((CallEndedReason)999);
                await harness.SettleAsync();

                Assert.That(reason, Is.EqualTo(CallLeaveReason.Unknown),
                    "Unrecognized future SFU CallEndedReason values must map to CallLeaveReason.Unknown.");
            }

            // 7. ConnectionFailed via SFU Error with Disconnect strategy
            using (var harness = new RtcSessionRecoveryHarness())
            {
                await harness.ConnectAndJoinAsync("call-conn-failed");
                CallLeaveReason? reason = null;
                harness.Client.CallLeft += (_, r) => reason = r;

                harness.Sfu.SendError(ErrorCode.ParticipantNotFound, WebsocketReconnectStrategy.Disconnect, false);
                await harness.SettleAsync();

                Assert.That(reason, Is.EqualTo(CallLeaveReason.ConnectionFailed),
                    "SFU disconnect error must propagate CallLeaveReason.ConnectionFailed.");
            }

            // 8. ClientDisconnected via DisconnectAsync
            using (var harness = new RtcSessionRecoveryHarness())
            {
                var joinedCall = await harness.ConnectAndJoinAsync("call-client-dc");
                CallLeaveReason? reason = null;
                var handleValidInCallLeaving = false;
                harness.Client.CallLeaving += leavingCall =>
                {
                    leavingCall.SetBackgroundFilter(null);
                    handleValidInCallLeaving = true;
                };
                harness.Client.CallLeft += (_, r) => reason = r;

                await harness.Client.DisconnectAsync();

                Assert.That(handleValidInCallLeaving, Is.True,
                    "Active call handle must remain valid inside CallLeaving handlers raised during DisconnectAsync.");
                Assert.That(reason, Is.EqualTo(CallLeaveReason.ClientDisconnected),
                    "DisconnectAsync while in a call must propagate CallLeaveReason.ClientDisconnected.");
                Assert.Throws<InvalidOperationException>(() => joinedCall.LeaveAsync(),
                    "Active call handle must be invalidated once DisconnectAsync finishes.");
            }
        }

        [UnityTest]
        public IEnumerator When_competing_teardown_causes_race_expect_first_reason_wins_and_call_left_fires_once()
            => When_competing_teardown_causes_race_expect_first_reason_wins_and_call_left_fires_once_Async()
                .RunAsIEnumerator();

        private async Task When_competing_teardown_causes_race_expect_first_reason_wins_and_call_left_fires_once_Async()
        {
            // (a) User LeaveAsync starts first, then SFU LiveEnded arrives while Leaving before SFU unsubscribe.
            using (var harness = new RtcSessionRecoveryHarness())
            {
                var call = await harness.ConnectAndJoinAsync("call-race-user-first");
                var statsGate = new TaskCompletionSource<bool>();
                harness.PeerConnections.CurrentPublisher.GetStatsReportGate = statsGate;
                harness.Session.OverrideFinalStatsTimeoutMs = 10_000;

                var leavingCount = 0;
                var leftReasons = new List<CallLeaveReason>();
                IStreamCall activeDuringLeaving = null;
                IStreamCall activeDuringLeft = call;

                harness.Client.CallLeaving += _ =>
                {
                    leavingCount++;
                    activeDuringLeaving = harness.Client.ActiveCall;
                };
                harness.Client.CallLeft += (_, r) =>
                {
                    activeDuringLeft = harness.Client.ActiveCall;
                    leftReasons.Add(r);
                };

                try
                {
                    var leaveTask = call.LeaveAsync();
                    Assert.That(leavingCount, Is.EqualTo(1),
                        "CallLeaving must fire when user LeaveAsync starts teardown.");
                    Assert.That(leftReasons.Count, Is.EqualTo(0),
                        "CallLeft must wait until teardown finishes.");
                    Assert.That(harness.Session.CallState, Is.EqualTo(CallingState.Leaving),
                        "Session must be in Leaving while final stats are in flight.");
                    Assert.That(harness.Sfu.CurrentSocket.WasCleanlyDisconnected, Is.False,
                        "SFU socket must still be connected and subscribed before ClearSessionAsync runs.");

                    harness.Sfu.SendCallEnded(CallEndedReason.LiveEnded);
                    await harness.SettleAsync();

                    Assert.That(harness.Sfu.CurrentSocket.WasCleanlyDisconnected, Is.False,
                        "SFU CallEnded must be processed before ClearSessionAsync unsubscribes and disconnects.");
                    Assert.That(harness.Sfu.CurrentSocket.ReceiveQueueCount, Is.EqualTo(0),
                        "Competing SFU CallEnded must have been dequeued and delivered to OnSfuWebSocketOnCallEnded.");
                    Assert.That(harness.Session.CallState, Is.EqualTo(CallingState.Leaving),
                        "Session must remain in Leaving until final stats finish.");
                    Assert.That(harness.Session.StopCalls,
                        Is.EqualTo(new[] { ("User is leaving the call", CallLeaveReason.UserLeft) }),
                        "OnSfuWebSocketOnCallEnded Leaving guard must ignore competing SFU LiveEnded without re-entering StopAsync.");

                    statsGate.TrySetResult(true);
                    await leaveTask;
                    await harness.SettleAsync();

                    Assert.That(leavingCount, Is.EqualTo(1),
                        "Competing SFU LiveEnded during user leave must not fire CallLeaving twice.");
                    Assert.That(activeDuringLeaving, Is.SameAs(call),
                        "ActiveCall must remain accessible during CallLeaving.");
                    Assert.That(activeDuringLeft, Is.Null,
                        "ActiveCall must be cleared before CallLeft fires.");
                    Assert.That(leftReasons, Is.EqualTo(new[] { CallLeaveReason.UserLeft }),
                        "User-initiated LeaveAsync reason must not be overwritten by a racing SFU LiveEnded.");
                }
                finally
                {
                    statsGate.TrySetResult(true);
                }
            }

            // (b) SFU LiveEnded starts first, then backstage call.updated and LeaveAsync arrive during teardown.
            using (var harness = new RtcSessionRecoveryHarness())
            {
                var call = await harness.ConnectAndJoinAsync("call-race-sfu-first");
                var statsGate = new TaskCompletionSource<bool>();
                harness.PeerConnections.CurrentPublisher.GetStatsReportGate = statsGate;
                harness.Session.OverrideFinalStatsTimeoutMs = 10_000;

                var leavingCount = 0;
                var leftReasons = new List<CallLeaveReason>();
                IStreamCall activeDuringLeaving = null;
                IStreamCall activeDuringLeft = call;

                harness.Client.CallLeaving += _ =>
                {
                    leavingCount++;
                    activeDuringLeaving = harness.Client.ActiveCall;
                };
                harness.Client.CallLeft += (_, r) =>
                {
                    activeDuringLeft = harness.Client.ActiveCall;
                    leftReasons.Add(r);
                };

                try
                {
                    harness.Sfu.SendCallEnded(CallEndedReason.LiveEnded);
                    await harness.SettleAsync();

                    Assert.That(leavingCount, Is.EqualTo(1),
                        "CallLeaving must fire when SFU LiveEnded starts teardown.");
                    Assert.That(leftReasons.Count, Is.EqualTo(0),
                        "CallLeft must wait until teardown finishes.");
                    Assert.That(harness.Session.CallState, Is.EqualTo(CallingState.Leaving),
                        "Session must be in Leaving while final stats are in flight.");

                    harness.Coordinator.SendCallUpdatedEvent(call.Cid, backstage: true);
                    var competingLeaveTask = call.LeaveAsync();
                    await harness.SettleAsync();

                    statsGate.TrySetResult(true);
                    await competingLeaveTask;
                    await harness.SettleAsync();

                    Assert.That(leavingCount, Is.EqualTo(1),
                        "Competing backstage update and LeaveAsync must not fire CallLeaving twice.");
                    Assert.That(activeDuringLeaving, Is.SameAs(call),
                        "ActiveCall must remain accessible during CallLeaving.");
                    Assert.That(activeDuringLeft, Is.Null,
                        "ActiveCall must be cleared before CallLeft fires.");
                    Assert.That(leftReasons, Is.EqualTo(new[] { CallLeaveReason.LiveEnded }),
                        "First accepted SFU LiveEnded reason must win and emit CallLeft exactly once.");
                }
                finally
                {
                    statsGate.TrySetResult(true);
                }
            }

            // (c) Backstage call.updated starts first, then SFU LiveEnded arrives while Leaving before SFU unsubscribe.
            using (var harness = new RtcSessionRecoveryHarness())
            {
                var call = await harness.ConnectAndJoinAsync("call-race-backstage-first");
                var statsGate = new TaskCompletionSource<bool>();
                harness.PeerConnections.CurrentPublisher.GetStatsReportGate = statsGate;
                harness.Session.OverrideFinalStatsTimeoutMs = 10_000;

                var leavingCount = 0;
                var endedRaised = false;
                var leftReasons = new List<CallLeaveReason>();
                IStreamCall activeDuringLeaving = null;
                IStreamCall activeDuringLeft = call;

                call.Ended += () => endedRaised = true;
                harness.Client.CallLeaving += _ =>
                {
                    leavingCount++;
                    activeDuringLeaving = harness.Client.ActiveCall;
                };
                harness.Client.CallLeft += (_, r) =>
                {
                    activeDuringLeft = harness.Client.ActiveCall;
                    leftReasons.Add(r);
                };

                try
                {
                    harness.Coordinator.SendCallUpdatedEvent(call.Cid, backstage: true);
                    await harness.SettleAsync();

                    Assert.That(leavingCount, Is.EqualTo(1),
                        "CallLeaving must fire when backstage ejection starts teardown.");
                    Assert.That(leftReasons.Count, Is.EqualTo(0),
                        "CallLeft must wait until teardown finishes.");
                    Assert.That(harness.Session.CallState, Is.EqualTo(CallingState.Leaving),
                        "Session must be in Leaving while final stats are in flight.");
                    Assert.That(harness.Sfu.CurrentSocket.WasCleanlyDisconnected, Is.False,
                        "SFU socket must still be connected and subscribed before ClearSessionAsync runs.");

                    harness.Sfu.SendCallEnded(CallEndedReason.LiveEnded);
                    await harness.SettleAsync();

                    Assert.That(harness.Sfu.CurrentSocket.WasCleanlyDisconnected, Is.False,
                        "SFU CallEnded must be processed before ClearSessionAsync unsubscribes and disconnects.");
                    Assert.That(harness.Sfu.CurrentSocket.ReceiveQueueCount, Is.EqualTo(0),
                        "Competing SFU CallEnded must have been dequeued and delivered to OnSfuWebSocketOnCallEnded.");
                    Assert.That(harness.Session.CallState, Is.EqualTo(CallingState.Leaving),
                        "Session must remain in Leaving until final stats finish.");
                    Assert.That(harness.Session.StopCalls,
                        Is.EqualTo(new[] { ("User lost backstage access", CallLeaveReason.BackstageAccessLost) }),
                        "Backstage leave must pass its dedicated stop-reason string to StopAsync, and the Leaving guard must ignore competing SFU LiveEnded.");

                    statsGate.TrySetResult(true);
                    await harness.SettleAsync();

                    Assert.That(leavingCount, Is.EqualTo(1),
                        "Competing SFU LiveEnded after backstage ejection must not fire CallLeaving twice.");
                    Assert.That(activeDuringLeaving, Is.SameAs(call),
                        "ActiveCall must remain accessible during CallLeaving.");
                    Assert.That(activeDuringLeft, Is.Null,
                        "ActiveCall must be cleared before CallLeft fires.");
                    Assert.That(leftReasons, Is.EqualTo(new[] { CallLeaveReason.BackstageAccessLost }),
                        "First accepted BackstageAccessLost reason must win and emit CallLeft exactly once.");
                    Assert.That(call.EndedAt, Is.Null,
                        "Backstage ejection must not set EndedAt on the durable call.");
                    Assert.That(endedRaised, Is.False,
                        "Backstage ejection must not synthesize IStreamCall.Ended.");
                }
                finally
                {
                    statsGate.TrySetResult(true);
                }
            }
        }

        [UnityTest]
        public IEnumerator When_call_left_during_disconnect_starts_reentrant_join_expect_new_call_preserved_and_old_handle_invalidated()
            => When_call_left_during_disconnect_starts_reentrant_join_expect_new_call_preserved_and_old_handle_invalidated_Async()
                .RunAsIEnumerator();

        private async Task When_call_left_during_disconnect_starts_reentrant_join_expect_new_call_preserved_and_old_handle_invalidated_Async()
        {
            using var harness = new RtcSessionRecoveryHarness();
            var firstCall = await harness.ConnectAndJoinAsync("call-dc-first");

            var handleValidInCallLeaving = false;
            CallLeaveReason? observedReason = null;
            IStreamVideoUser localUserInCallLeft = harness.Client.LocalUser;
            Task<IStreamCall> reentrantJoinTask = null;

            harness.Client.CallLeaving += leavingCall =>
            {
                if (leavingCall.Id == "call-dc-first")
                {
                    leavingCall.SetBackgroundFilter(null);
                    handleValidInCallLeaving = true;
                }
            };
            harness.Client.CallLeft += (call, reason) =>
            {
                if (call.Id == "call-dc-first")
                {
                    observedReason = reason;
                    localUserInCallLeft = harness.Client.LocalUser;
                    reentrantJoinTask = harness.Client.JoinCallAsync(
                        StreamCallType.Default, "call-dc-second", new JoinCallOptions { Create = true });
                }
            };

            await harness.Client.DisconnectAsync();

            Assert.That(handleValidInCallLeaving, Is.True,
                "Old call handle must remain valid inside CallLeaving during DisconnectAsync.");
            Assert.That(observedReason, Is.EqualTo(CallLeaveReason.ClientDisconnected),
                "DisconnectAsync must raise CallLeft with CallLeaveReason.ClientDisconnected.");
            Assert.That(localUserInCallLeft, Is.Null,
                "DisconnectAsync must clear LocalUser before CallLeft handlers run.");
            Assert.That(reentrantJoinTask, Is.Not.Null,
                "CallLeft handler must have started re-entrant JoinCallAsync.");

            var secondCall = await reentrantJoinTask;
            await harness.SettleAsync();

            Assert.Throws<InvalidOperationException>(() => firstCall.LeaveAsync(),
                "Old call handle from the disconnected session must be invalidated.");
            Assert.That(secondCall, Is.Not.Null,
                "Re-entrant JoinCallAsync from CallLeft during DisconnectAsync must succeed.");
            Assert.That(secondCall.Id, Is.EqualTo("call-dc-second"));
            Assert.That(harness.Client.ActiveCall, Is.SameAs(secondCall),
                "ActiveCall must point to the newly joined call after DisconnectAsync finishes.");

            var secondStreamCall = (StreamCall)secondCall;
            Assert.That(secondStreamCall.Cache.Calls.TryGet(secondCall.Cid, out var cachedSecond), Is.True,
                "DisconnectAsync must not remove the re-entrant call from the cache.");
            Assert.That(cachedSecond, Is.SameAs(secondCall));
            Assert.That(secondStreamCall.Cache.Calls.TryGet(firstCall.Cid, out _), Is.False,
                "Old call must have been evicted from the cache before CallLeft ran.");

            // Newly joined handle must remain valid (not invalidated by DisconnectAsync's finally).
            secondCall.SetBackgroundFilter(null);
            await secondCall.LeaveAsync();
            Assert.That(harness.Client.ActiveCall, Is.Null);
        }

        [UnityTest]
        public IEnumerator When_disconnected_handler_reconnects_during_disconnect_without_active_call_expect_new_session_preserved()
            => When_disconnected_handler_reconnects_during_disconnect_without_active_call_expect_new_session_preserved_Async()
                .RunAsIEnumerator();

        private async Task When_disconnected_handler_reconnects_during_disconnect_without_active_call_expect_new_session_preserved_Async()
        {
            using var harness = new RtcSessionRecoveryHarness();
            var credentials = new AuthCredentials(
                "test-api-key",
                "user-1",
                StreamVideoClient.CreateDeveloperAuthToken("user-1"));
            await harness.Client.ConnectUserAsync(credentials);

            var oldCall = await harness.Client.GetCallAsync(StreamCallType.Default, "call-before-dc");
            Assert.That(oldCall, Is.Not.Null);

            IStreamVideoUser localUserInDisconnected = harness.Client.LocalUser;
            Task<IStreamVideoUser> reconnectTask = null;
            harness.Client.Disconnected += _ =>
            {
                if (reconnectTask == null)
                {
                    localUserInDisconnected = harness.Client.LocalUser;
                    reconnectTask = harness.Client.ConnectUserAsync(credentials);
                }
            };

            await harness.Client.DisconnectAsync();

            Assert.That(localUserInDisconnected, Is.Null,
                "DisconnectAsync without an active call must clear LocalUser before Disconnected handlers run.");
            Assert.That(reconnectTask, Is.Not.Null,
                "Disconnected handler must have started re-entrant ConnectUserAsync.");

            var reconnectedUser = await reconnectTask;
            Assert.That(reconnectedUser, Is.Not.Null);
            Assert.That(harness.Client.LocalUser, Is.SameAs(reconnectedUser),
                "DisconnectAsync must not null LocalUser set by a re-entrant ConnectUserAsync.");
            Assert.That(harness.Client.IsConnected, Is.True);
            Assert.Throws<InvalidOperationException>(() => oldCall.LeaveAsync(),
                "Handles from before DisconnectAsync must still be invalidated.");
        }

        [UnityTest]
        public IEnumerator When_disconnected_handler_reconnects_during_disconnect_with_active_call_expect_new_session_preserved()
            => When_disconnected_handler_reconnects_during_disconnect_with_active_call_expect_new_session_preserved_Async()
                .RunAsIEnumerator();

        private async Task When_disconnected_handler_reconnects_during_disconnect_with_active_call_expect_new_session_preserved_Async()
        {
            using var harness = new RtcSessionRecoveryHarness();
            var firstCall = await harness.ConnectAndJoinAsync("call-dc-active");
            var otherOldCall = await harness.Client.GetCallAsync(StreamCallType.Default, "call-dc-other");
            Assert.That(otherOldCall, Is.Not.Null);

            var credentials = new AuthCredentials(
                "test-api-key",
                "user-1",
                StreamVideoClient.CreateDeveloperAuthToken("user-1"));

            IStreamVideoUser localUserInDisconnected = harness.Client.LocalUser;
            var otherCallInvalidInDisconnected = false;
            var handleValidInCallLeaving = false;
            var handleValidInCallLeft = false;
            CallLeaveReason? observedReason = null;
            IStreamVideoUser localUserInCallLeft = null;
            Task<IStreamVideoUser> reconnectTask = null;
            Task<IStreamCall> reconnectedCallTask = null;
            Task stopScreenShareInCallLeft = null;
            Task leaveInCallLeft = null;

            harness.Client.Disconnected += _ =>
            {
                if (reconnectTask == null)
                {
                    localUserInDisconnected = harness.Client.LocalUser;
                    try
                    {
                        otherOldCall.LeaveAsync();
                    }
                    catch (InvalidOperationException)
                    {
                        otherCallInvalidInDisconnected = true;
                    }

                    reconnectTask = harness.Client.ConnectUserAsync(credentials);
                    // Pump connection.ok synchronously so reconnect and post-reconnect cache population
                    // complete before RtcSession.StopAsync finishes and raises CallLeft.
                    harness.Tick();
                    reconnectedCallTask = harness.Client.GetCallAsync(StreamCallType.Default, "call-after-active-dc");
                }
            };
            harness.Client.CallLeaving += leavingCall =>
            {
                if (leavingCall.Id == "call-dc-active")
                {
                    leavingCall.SetBackgroundFilter(null);
                    handleValidInCallLeaving = true;
                }
            };
            harness.Client.CallLeft += (call, reason) =>
            {
                if (call.Id == "call-dc-active")
                {
                    observedReason = reason;
                    localUserInCallLeft = harness.Client.LocalUser;
                    call.SetBackgroundFilter(null);
                    stopScreenShareInCallLeft = call.StopScreenShareAsync();
                    leaveInCallLeft = call.LeaveAsync();
                    handleValidInCallLeft = true;
                }
            };

            await harness.Client.DisconnectAsync();

            Assert.That(localUserInDisconnected, Is.Null,
                "DisconnectAsync must clear LocalUser before Disconnected handlers run, even with an active call.");
            Assert.That(otherCallInvalidInDisconnected, Is.True,
                "Non-active handles from the previous session must already be invalidated when Disconnected runs.");
            Assert.That(handleValidInCallLeaving, Is.True,
                "Active call handle must remain valid inside CallLeaving during DisconnectAsync.");
            Assert.That(observedReason, Is.EqualTo(CallLeaveReason.ClientDisconnected),
                "DisconnectAsync must raise CallLeft with CallLeaveReason.ClientDisconnected.");
            Assert.That(handleValidInCallLeft, Is.True,
                "Leaving call handle must remain valid for cleanup no-ops inside CallLeft during DisconnectAsync.");
            Assert.That(stopScreenShareInCallLeft, Is.Not.Null);
            Assert.That(stopScreenShareInCallLeft.IsCompleted && !stopScreenShareInCallLeft.IsFaulted, Is.True);
            Assert.That(leaveInCallLeft, Is.Not.Null);
            await leaveInCallLeft;

            Assert.That(reconnectTask, Is.Not.Null);
            var reconnectedUser = await reconnectTask;
            Assert.That(reconnectedUser, Is.Not.Null);
            Assert.That(localUserInCallLeft, Is.SameAs(reconnectedUser),
                "OnRtcCallLeft must not wipe LocalUser created by a reconnect started in Disconnected.");
            Assert.That(harness.Client.LocalUser, Is.SameAs(reconnectedUser),
                "DisconnectAsync must preserve LocalUser created by a reconnect started in Disconnected.");
            Assert.That(harness.Client.IsConnected, Is.True);

            Assert.That(reconnectedCallTask, Is.Not.Null);
            var reconnectedCall = await reconnectedCallTask;
            Assert.That(reconnectedCall, Is.Not.Null);
            var reconnectedStreamCall = (StreamCall)reconnectedCall;
            Assert.That(reconnectedStreamCall.Cache.Calls.TryGet(reconnectedCall.Cid, out var cachedAfterReconnect),
                Is.True,
                "OnRtcCallLeft must not clear cache entries created after a reconnect in Disconnected.");
            Assert.That(cachedAfterReconnect, Is.SameAs(reconnectedCall));
            reconnectedCall.SetBackgroundFilter(null);

            Assert.Throws<InvalidOperationException>(() => firstCall.LeaveAsync(),
                "Leaving call handle from the disconnected session must be invalidated once CallLeft returns.");
            Assert.Throws<InvalidOperationException>(() => firstCall.SetBackgroundFilter(null),
                "Leaving call handle must be stale for SetBackgroundFilter once CallLeft returns.");
            Assert.Throws<InvalidOperationException>(() => firstCall.StopScreenShareAsync(),
                "Leaving call handle must be stale for StopScreenShareAsync once CallLeft returns.");
        }

        [UnityTest]
        public IEnumerator When_call_left_during_disconnect_uses_leaving_handle_expect_valid_during_callback_and_stale_after()
            => When_call_left_during_disconnect_uses_leaving_handle_expect_valid_during_callback_and_stale_after_Async()
                .RunAsIEnumerator();

        private async Task When_call_left_during_disconnect_uses_leaving_handle_expect_valid_during_callback_and_stale_after_Async()
        {
            using var harness = new RtcSessionRecoveryHarness();
            var joinedCall = await harness.ConnectAndJoinAsync("call-dc-callleft");

            Task<IStreamCall> reentrantJoinTask = null;
            Task stopShareTask = null;
            Task leaveTask = null;
            var cleanupSucceededInCallLeft = false;

            harness.Client.CallLeft += (call, reason) =>
            {
                if (ReferenceEquals(call, joinedCall) && reentrantJoinTask == null)
                {
                    reentrantJoinTask = harness.Client.JoinCallAsync(
                        StreamCallType.Default, "call-dc-callleft", new JoinCallOptions { Create = true });
                }
            };
            harness.Client.CallLeft += (call, reason) =>
            {
                if (ReferenceEquals(call, joinedCall))
                {
                    call.SetBackgroundFilter(null);
                    call.StopWatching();
                    stopShareTask = call.StopScreenShareAsync();
                    leaveTask = call.LeaveAsync();
                    cleanupSucceededInCallLeft = true;
                }
            };

            await harness.Client.DisconnectAsync();

            Assert.That(cleanupSucceededInCallLeft, Is.True,
                "Cleanup calls on the leaving handle must succeed as no-ops inside CallLeft during DisconnectAsync.");
            Assert.That(stopShareTask, Is.Not.Null);
            Assert.That(stopShareTask.IsCompleted && !stopShareTask.IsFaulted, Is.True);
            Assert.That(leaveTask, Is.Not.Null);
            await leaveTask;

            Assert.That(reentrantJoinTask, Is.Not.Null);
            var rejoinedCall = await reentrantJoinTask;
            await harness.SettleAsync();

            Assert.That(rejoinedCall, Is.Not.Null);
            Assert.That(rejoinedCall, Is.Not.SameAs(joinedCall));
            Assert.That(harness.Client.ActiveCall, Is.SameAs(rejoinedCall),
                "Calling LeaveAsync on the leaving handle inside CallLeft must not cancel a re-entrant join for the same Cid.");

            Assert.Throws<InvalidOperationException>(() => joinedCall.SetBackgroundFilter(null),
                "Disconnected call handle must be invalidated once CallLeft returns.");
            Assert.Throws<InvalidOperationException>(() => joinedCall.StopScreenShareAsync(),
                "Disconnected call handle must be invalidated once CallLeft returns.");
            Assert.Throws<InvalidOperationException>(() => joinedCall.LeaveAsync(),
                "Disconnected call handle must be invalidated once CallLeft returns.");
            Assert.Throws<InvalidOperationException>(() => joinedCall.StopWatching(),
                "Disconnected call handle must be invalidated for StopWatching once CallLeft returns.");

            await rejoinedCall.LeaveAsync();
            Assert.That(harness.Client.ActiveCall, Is.Null);
        }

        [UnityTest]
        public IEnumerator When_sfu_or_peer_connection_drops_expect_client_disconnected_not_raised()
            => When_sfu_or_peer_connection_drops_expect_client_disconnected_not_raised_Async().RunAsIEnumerator();

        private async Task When_sfu_or_peer_connection_drops_expect_client_disconnected_not_raised_Async()
        {
            using var harness = new RtcSessionRecoveryHarness();
            await harness.ConnectAndJoinAsync("call-dc-scope");

            var disconnectReasons = new List<DisconnectReason>();
            harness.Client.Disconnected += r => disconnectReasons.Add(r);

            // Drop SFU WebSocket -> must NOT fire Client.Disconnected.
            harness.Sfu.SimulateUnexpectedDisconnect();
            await harness.SettleAsync();
            Assert.That(disconnectReasons, Is.Empty,
                "SFU WebSocket drop must not raise IStreamVideoClient.Disconnected.");

            // Fail publisher PeerConnection -> must NOT fire Client.Disconnected.
            harness.PeerConnections.CurrentPublisher.SimulateConnectionState(RTCPeerConnectionState.Disconnected);
            await harness.SettleAsync();
            Assert.That(disconnectReasons, Is.Empty,
                "Media PeerConnection drop must not raise IStreamVideoClient.Disconnected.");

            // Drop Coordinator WebSocket -> MUST fire Client.Disconnected with CoordinatorWsDisconnected.
            harness.Coordinator.SimulateUnexpectedDrop();
            harness.Tick();
            Assert.That(disconnectReasons, Is.EqualTo(new[] { DisconnectReason.CoordinatorWsDisconnected }),
                "Coordinator WebSocket disconnect must raise IStreamVideoClient.Disconnected with CoordinatorWsDisconnected.");
        }

        #endregion

        #region T06 — Scoping (callA/callB isolation), Stale Handles, Cache Clear, Leave/Rejoin Reset

        [UnityTest]
        public IEnumerator When_operating_screen_share_or_background_filter_on_non_active_call_expect_active_call_isolated()
            => When_operating_screen_share_or_background_filter_on_non_active_call_expect_active_call_isolated_Async()
                .RunAsIEnumerator();

        private async Task When_operating_screen_share_or_background_filter_on_non_active_call_expect_active_call_isolated_Async()
        {
            using var env = new ContractClientHarness("user-1");
            var callA = env.CreateCachedCall("default", "call-a", createdById: "user-1", withSession: true);
            var callB = env.CreateCachedCall("default", "call-b", createdById: "user-1", withSession: true);
            env.RtcSession.ActiveCall = callA;
            env.RtcSession.CallState = CallingState.Joined;

            Assert.That(callB.IsLocalScreenSharing, Is.False,
                "Non-active callB must report IsLocalScreenSharing == false.");
            Assert.That(callB.ActiveBackgroundFilter, Is.Null,
                "Non-active callB must report ActiveBackgroundFilter == null.");

            // StopScreenShareAsync on non-active callB must be a no-op.
            await callB.StopScreenShareAsync();

            // StartScreenShareAsync on non-active callB must throw InvalidOperationException.
            Assert.Throws<InvalidOperationException>(
                () => callB.StartScreenShareAsync(),
                "StartScreenShareAsync on a non-active call must throw InvalidOperationException.");

            // SetBackgroundFilter on non-active callB must no-op without mutating active callA's filter controller.
            callB.SetBackgroundFilter(BackgroundFilter.Blur(BlurIntensity.Medium));
            Assert.That(callA.ActiveBackgroundFilter, Is.Null,
                "SetBackgroundFilter on non-active callB must not mutate active callA's BackgroundFilterController.");
        }

        [UnityTest]
        public IEnumerator When_client_disconnects_switches_user_or_disposes_expect_cache_cleared_and_handles_invalidated()
            => When_client_disconnects_switches_user_or_disposes_expect_cache_cleared_and_handles_invalidated_Async()
                .RunAsIEnumerator();

        private async Task When_client_disconnects_switches_user_or_disposes_expect_cache_cleared_and_handles_invalidated_Async()
        {
            using var env = new ContractClientHarness("user-1");
            await env.ConnectAsync();

            var call = env.CreateCachedCall("default", "session-call", createdById: "user-1", withSession: true);
            Assert.That(env.Cache.Calls.AllItems.Count, Is.EqualTo(1));

            // Explicit DisconnectAsync clears cache and invalidates handle -> InvalidOperationException.
            await env.Client.DisconnectAsync();
            Assert.That(env.Cache.Calls.AllItems.Count, Is.EqualTo(0),
                "DisconnectAsync must clear the call cache.");
            Assert.Throws<InvalidOperationException>(() => call.LeaveAsync(),
                "Using a handle from a previous session after DisconnectAsync must throw InvalidOperationException.");
            Assert.Throws<InvalidOperationException>(() => call.StopWatching(),
                "Calling StopWatching on a handle from a previous session after DisconnectAsync must throw InvalidOperationException.");

            // Reconnect and verify user switch also clears cache and invalidates handle.
            await env.ConnectAsync("user-1");
            var user1Call = env.CreateCachedCall("default", "user1-call", createdById: "user-1", withSession: true);
            env.SimulateDropIntoWaitToReconnect();

            // Same-user reconnect does NOT clear cache or invalidate handle!
            await env.ConnectAsync("user-1");
            Assert.That(env.Cache.Calls.AllItems.Count, Is.EqualTo(1),
                "Same-user reconnect must NOT clear cached calls.");

            // Switch to user-2 clears cache and invalidates user1Call.
            env.SimulateDropIntoWaitToReconnect();
            await env.ConnectAsync("user-2");
            Assert.That(env.Cache.Calls.AllItems.Count, Is.EqualTo(0),
                "Switching to a different user must clear the cache.");
            Assert.Throws<InvalidOperationException>(() => user1Call.EndAsync(),
                "Handle from user-1 must throw InvalidOperationException after switching to user-2.");
            Assert.Throws<InvalidOperationException>(() => user1Call.StopWatching(),
                "Calling StopWatching on a handle from user-1 must throw InvalidOperationException after switching to user-2.");

            // Dispose invalidates handles with ObjectDisposedException.
            var user2Call = env.CreateCachedCall("default", "user2-call", createdById: "user-2", withSession: true);
            env.Client.Dispose();
            Assert.That(env.Cache.Calls.AllItems.Count, Is.EqualTo(0),
                "Dispose must clear the cache.");
            Assert.Throws<ObjectDisposedException>(() => user2Call.LeaveAsync(),
                "Using a call handle after client Dispose must throw ObjectDisposedException.");
            Assert.Throws<ObjectDisposedException>(() => user2Call.StopWatching(),
                "Calling StopWatching after client Dispose must throw ObjectDisposedException.");
            Assert.Throws<ObjectDisposedException>(
                () => env.Client.GetCallAsync(StreamCallType.Default, "x").GetAwaiter().GetResult(),
                "Calling client methods after Dispose must throw ObjectDisposedException.");
        }

        [UnityTest]
        public IEnumerator When_call_is_left_expect_session_state_reset_and_new_unified_session_id()
            => When_call_is_left_expect_session_state_reset_and_new_unified_session_id_Async().RunAsIEnumerator();

        private async Task When_call_is_left_expect_session_state_reset_and_new_unified_session_id_Async()
        {
            using var harness = new RtcSessionRecoveryHarness();
            var call = (StreamCall)await harness.ConnectAndJoinAsync("call-rejoin");
            var originalUnifiedSessionId = call.UnifiedSessionId;

            var localParticipant = call.GetLocalParticipant();
            Assert.That(localParticipant, Is.Not.Null);

            call.PinLocally(localParticipant);
            Assert.That(call.PinnedParticipants.Count, Is.EqualTo(1), "Precondition: participant is pinned.");

            call.UpdateFromSfu(new StreamVideo.v1.Sfu.Events.DominantSpeakerChanged
            {
                SessionId = localParticipant.SessionId
            }, call.Cache);
            Assert.That(call.DominantSpeaker, Is.SameAs(localParticipant),
                "Precondition: DominantSpeaker is set.");

            var liveCount = 0;
            call.LiveStarted += () => liveCount++;
            call.NotifyLiveStarted();
            Assert.That(liveCount, Is.EqualTo(1));

            await call.LeaveAsync();

            Assert.That(call.PinnedParticipants, Is.Empty, "Leave must clear PinnedParticipants.");
            Assert.That(call.DominantSpeaker, Is.Null, "Leave must clear DominantSpeaker.");
            Assert.That(call.PreviousDominantSpeaker, Is.Null, "Leave must clear PreviousDominantSpeaker.");
            Assert.That(call.Credentials, Is.Null, "Leave must clear Credentials.");
            Assert.That(call.UnifiedSessionId, Is.Not.EqualTo(originalUnifiedSessionId),
                "Leave must generate a new UnifiedSessionId for a subsequent rejoin.");

            // _liveStartedNotified was reset, so LiveStarted can fire again on a future session.
            call.NotifyLiveStarted();
            Assert.That(liveCount, Is.EqualTo(2),
                "Leave must reset _liveStartedNotified so LiveStarted can fire after rejoin.");
        }

        [UnityTest]
        public IEnumerator When_joining_call_after_stop_watching_expect_active_call_receives_coordinator_events()
            => When_joining_call_after_stop_watching_expect_active_call_receives_coordinator_events_Async()
                .RunAsIEnumerator();

        private async Task When_joining_call_after_stop_watching_expect_active_call_receives_coordinator_events_Async()
        {
            using var harness = new RtcSessionRecoveryHarness();
            var credentials = new AuthCredentials(
                "test-api-key",
                "user-1",
                StreamVideoClient.CreateDeveloperAuthToken("user-1"));
            await harness.Client.ConnectUserAsync(credentials);

            var watched = await harness.Client.GetCallAsync(StreamCallType.Default, "call-join-after-stop");
            Assert.That(watched, Is.Not.Null, "Precondition: GetCallAsync must return a watched call handle.");

            watched.StopWatching();

            var joined = await harness.Client.JoinCallAsync(
                StreamCallType.Default, "call-join-after-stop", new JoinCallOptions { Create = true });
            Assert.That(harness.Client.ActiveCall, Is.SameAs(joined),
                "Joining a previously stopped watched call must succeed.");

            CallLeaveReason? leaveReason = null;
            var endedCount = 0;
            harness.Client.CallLeft += (_, reason) => leaveReason = reason;
            joined.Ended += () => endedCount++;

            harness.Coordinator.SendCallEndedEvent(joined.Cid);
            await harness.SettleAsync();

            Assert.That(leaveReason, Is.EqualTo(CallLeaveReason.CallEndedByServer),
                "Joining a call after StopWatching must clear event suppression so active call receives call.ended.");
            Assert.That(endedCount, Is.EqualTo(1),
                "Active call joined after StopWatching must still raise Ended.");
            Assert.That(harness.Client.ActiveCall, Is.Null,
                "ActiveCall must be cleared after call.ended tears down the joined call.");
        }

        [UnityTest]
        public IEnumerator When_stop_watching_called_inside_connected_call_left_expect_subsequent_events_suppressed()
            => When_stop_watching_called_inside_connected_call_left_expect_subsequent_events_suppressed_Async()
                .RunAsIEnumerator();

        private async Task When_stop_watching_called_inside_connected_call_left_expect_subsequent_events_suppressed_Async()
        {
            using var harness = new RtcSessionRecoveryHarness();
            var joined = await harness.ConnectAndJoinAsync("call-stop-in-callleft");

            var stopCalledInCallLeft = false;
            var endedCount = 0;
            harness.Client.CallLeft += (call, _) =>
            {
                if (ReferenceEquals(call, joined))
                {
                    call.StopWatching();
                    stopCalledInCallLeft = true;
                }
            };
            joined.Ended += () => endedCount++;

            await joined.LeaveAsync();
            Assert.That(stopCalledInCallLeft, Is.True,
                "Precondition: CallLeft must fire on connected LeaveAsync.");

            harness.Coordinator.SendCallEndedEvent(joined.Cid);
            await harness.SettleAsync();

            Assert.That(endedCount, Is.EqualTo(0),
                "Calling StopWatching inside a connected CallLeft callback must suppress subsequent coordinator events for the left call.");
        }

        [UnityTest]
        public IEnumerator When_stop_watching_called_inside_connected_call_left_after_reentrant_join_expect_new_join_receives_events()
            => When_stop_watching_called_inside_connected_call_left_after_reentrant_join_expect_new_join_receives_events_Async()
                .RunAsIEnumerator();

        private async Task When_stop_watching_called_inside_connected_call_left_after_reentrant_join_expect_new_join_receives_events_Async()
        {
            using var harness = new RtcSessionRecoveryHarness();
            var joined = await harness.ConnectAndJoinAsync("call-reentrant-stop");

            Task<IStreamCall> reentrantJoinTask = null;
            CallLeaveReason? secondLeaveReason = null;
            harness.Client.CallLeft += (call, reason) =>
            {
                if (ReferenceEquals(call, joined) && reentrantJoinTask == null)
                {
                    reentrantJoinTask = harness.Client.JoinCallAsync(
                        StreamCallType.Default, "call-reentrant-stop", new JoinCallOptions { Create = true });
                }
                else if (reentrantJoinTask != null)
                {
                    secondLeaveReason = reason;
                }
            };
            harness.Client.CallLeft += (call, reason) =>
            {
                if (ReferenceEquals(call, joined) && reason == CallLeaveReason.UserLeft)
                {
                    call.StopWatching();
                }
            };

            await joined.LeaveAsync();
            Assert.That(reentrantJoinTask, Is.Not.Null,
                "Precondition: first CallLeft handler must start a re-entrant join.");

            var rejoined = await reentrantJoinTask;
            await harness.SettleAsync();
            Assert.That(harness.Client.ActiveCall, Is.SameAs(rejoined),
                "Re-entrant join from CallLeft must complete.");

            var endedCount = 0;
            rejoined.Ended += () => endedCount++;

            harness.Coordinator.SendCallEndedEvent(rejoined.Cid);
            await harness.SettleAsync();

            Assert.That(secondLeaveReason, Is.EqualTo(CallLeaveReason.CallEndedByServer),
                "StopWatching in CallLeft must not suppress coordinator events for a re-entrant join of the same call.");
            Assert.That(endedCount, Is.EqualTo(1),
                "Re-joined active call must still raise Ended.");
            Assert.That(harness.Client.ActiveCall, Is.Null,
                "ActiveCall must be cleared after call.ended tears down the re-joined call.");
        }

        [UnityTest]
        public IEnumerator When_stop_watching_called_after_leave_async_expect_subsequent_events_suppressed()
            => When_stop_watching_called_after_leave_async_expect_subsequent_events_suppressed_Async()
                .RunAsIEnumerator();

        private async Task When_stop_watching_called_after_leave_async_expect_subsequent_events_suppressed_Async()
        {
            using var harness = new RtcSessionRecoveryHarness();
            var joined = await harness.ConnectAndJoinAsync("call-stop-after-leave");

            await joined.LeaveAsync();
            joined.StopWatching();

            var endedCount = 0;
            joined.Ended += () => endedCount++;

            harness.Coordinator.SendCallEndedEvent(joined.Cid);
            await harness.SettleAsync();

            Assert.That(endedCount, Is.EqualTo(0),
                "Calling StopWatching after LeaveAsync on a previously joined call must suppress subsequent coordinator events on the current connection.");
        }

        [UnityTest]
        public IEnumerator When_disconnected_handler_reconnects_and_rewatches_same_call_expect_stale_call_left_preserves_watch()
            => When_disconnected_handler_reconnects_and_rewatches_same_call_expect_stale_call_left_preserves_watch_Async()
                .RunAsIEnumerator();

        private async Task When_disconnected_handler_reconnects_and_rewatches_same_call_expect_stale_call_left_preserves_watch_Async()
        {
            using var harness = new RtcSessionRecoveryHarness();
            var firstCall = await harness.ConnectAndJoinAsync("call-dc-rewatch");

            var credentials = new AuthCredentials(
                "test-api-key",
                "user-1",
                StreamVideoClient.CreateDeveloperAuthToken("user-1"));

            Task<IStreamVideoUser> reconnectTask = null;
            Task<IStreamCall> rewatchedCallTask = null;
            var rewatchedBeforeCallLeaving = false;
            var staleCallLeftFired = false;

            harness.Client.Disconnected += _ =>
            {
                if (reconnectTask == null)
                {
                    reconnectTask = harness.Client.ConnectUserAsync(credentials);
                    harness.Tick();
                    rewatchedCallTask = harness.Client.GetCallAsync(StreamCallType.Default, "call-dc-rewatch");
                }
            };
            harness.Client.CallLeaving += leavingCall =>
            {
                if (ReferenceEquals(leavingCall, firstCall))
                {
                    rewatchedBeforeCallLeaving = rewatchedCallTask != null && rewatchedCallTask.IsCompleted;
                }
            };
            harness.Client.CallLeft += (call, reason) =>
            {
                if (ReferenceEquals(call, firstCall) && reason == CallLeaveReason.ClientDisconnected)
                {
                    staleCallLeftFired = true;
                }
            };

            await harness.Client.DisconnectAsync();

            Assert.That(reconnectTask, Is.Not.Null, "Precondition: Disconnected handler must start reconnect.");
            await reconnectTask;
            Assert.That(rewatchedCallTask, Is.Not.Null, "Precondition: Disconnected handler must re-watch the same call.");
            var rewatchedCall = await rewatchedCallTask;

            Assert.That(rewatchedBeforeCallLeaving, Is.True,
                "Precondition: re-watch in the new session must register before stale CallLeaving/CallLeft fire.");
            Assert.That(staleCallLeftFired, Is.True,
                "Precondition: stale CallLeft for the previous session must have run after the re-watch.");
            Assert.That(rewatchedCall, Is.Not.Null,
                "Re-watching the call on the new session must return a valid call handle.");
            Assert.That(rewatchedCall, Is.Not.SameAs(firstCall),
                "New session must produce a fresh handle for the re-watched call.");
            Assert.That(harness.Client.ActiveCall, Is.Null,
                "ActiveCall must be null so only watched-call restore can fetch the call on reconnect.");

            var getCallCountBeforeReconnect = harness.Coordinator.GetCallRequestCount;
            harness.Coordinator.SimulateUnexpectedDrop();
            harness.Tick();
            await harness.AdvanceSecondsAsync(1.5);

            Assert.That(harness.LowLevelClient.ConnectionState, Is.EqualTo(ConnectionState.Connected),
                "Coordinator must reconnect automatically on the new session.");
            Assert.That(harness.Coordinator.GetCallRequestCount, Is.EqualTo(getCallCountBeforeReconnect + 1),
                "Stale CallLeaving/CallLeft from DisconnectAsync must not untrack a call re-watched by the new session.");

            Assert.Throws<InvalidOperationException>(() => firstCall.StopWatching(),
                "Stale call handle from the previous session must remain invalidated.");

            rewatchedCall.StopWatching();
            var getCallCountAfterStop = harness.Coordinator.GetCallRequestCount;
            harness.Coordinator.SimulateUnexpectedDrop();
            harness.Tick();
            await harness.AdvanceSecondsAsync(1.5);

            Assert.That(harness.Coordinator.GetCallRequestCount, Is.EqualTo(getCallCountAfterStop),
                "StopWatching on the new session's handle must prevent subsequent reconnect restores.");
        }

        #endregion

        #region T08 — Custom Events, Reactions, Empty OwnCapabilities

        [Test]
        public void When_custom_event_and_reaction_arrive_for_watched_call_expect_dispatched_by_cid()
        {
            using var env = new ContractClientHarness("user-1");
            var activeCall = env.CreateCachedCall("default", "active-1", createdById: "user-1", withSession: true);
            var watchedCall = env.CreateCachedCall("default", "watched-2", createdById: "user-2", withSession: false);
            env.RtcSession.ActiveCall = activeCall;
            env.RtcSession.CallState = CallingState.Joined;

            CustomCallEvent receivedEvent = null;
            watchedCall.CustomEventReceived += e => receivedEvent = e;

            var eventTime = new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
            env.EnqueueCoordinatorEvent(new CustomVideoEventInternalDTO
            {
                Type = CoordinatorEventType.Custom,
                CallCid = watchedCall.Cid,
                CreatedAt = eventTime,
                Custom = new Dictionary<string, object> { ["action"] = "wave" },
                User = new UserResponseInternalDTO
                {
                    Id = "sender-1",
                    Name = "Sender One",
                    Role = "user",
                    Custom = new Dictionary<string, object>(),
                },
            });

            Reaction receivedReaction = null;
            var reactionFired = false;
            watchedCall.ReactionAdded += r =>
            {
                reactionFired = true;
                receivedReaction = r;
            };

            var reactionTime = new DateTimeOffset(2026, 6, 15, 12, 1, 0, TimeSpan.Zero);
            env.EnqueueCoordinatorEvent(new CallReactionEventInternalDTO
            {
                Type = CoordinatorEventType.CallReactionNew,
                CallCid = watchedCall.Cid,
                CreatedAt = reactionTime,
                Reaction = new ReactionResponseInternalDTO
                {
                    Type = "like",
                    EmojiCode = ":thumbsup:",
                    Custom = null,
                    User = new UserResponseInternalDTO
                    {
                        Id = "reactor-1",
                        Name = "Reactor",
                        Image = "https://example.invalid/avatar.png",
                        Role = "admin",
                        Custom = new Dictionary<string, object>(),
                    },
                },
            });

            env.Client.Update();

            Assert.That(receivedEvent, Is.Not.Null,
                "CustomEventReceived must dispatch to cached watched calls by CallCid.");
            Assert.That(receivedEvent.CallCid, Is.EqualTo(watchedCall.Cid));
            Assert.That(receivedEvent.Custom["action"], Is.EqualTo("wave"));
            Assert.That(receivedEvent.User.Name, Is.EqualTo("Sender One"));

            Assert.That(reactionFired, Is.True,
                "ReactionAdded must dispatch to cached watched calls even when sender is not in Participants.");
            Assert.That(receivedReaction, Is.Not.Null,
                "ReactionAdded must pass a non-null Reaction.");
            Assert.That(receivedReaction.Type, Is.EqualTo("like"),
                "Reaction.Type must match the reaction event payload.");
            Assert.That(receivedReaction.EmojiCode, Is.EqualTo(":thumbsup:"),
                "Reaction.EmojiCode must match the reaction event payload.");
            Assert.That(receivedReaction.User, Is.Not.Null,
                "Reaction.User must identify the sender.");
            Assert.That(receivedReaction.User.Id, Is.EqualTo("reactor-1"));
            Assert.That(receivedReaction.User.Name, Is.EqualTo("Reactor"));
            Assert.That(receivedReaction.User.Image, Is.EqualTo("https://example.invalid/avatar.png"));
            Assert.That(receivedReaction.User.Role, Is.EqualTo("admin"));
            Assert.That(receivedReaction.CreatedAt, Is.EqualTo(reactionTime),
                "Reaction.CreatedAt must use the server event timestamp rather than DateTimeOffset.UtcNow.");
            Assert.That(receivedReaction.Custom, Is.Not.Null.And.Empty,
                "Null dto.Custom on Reaction must result in an empty dictionary without throwing.");
        }

        [Test]
        public void When_reaction_arrives_for_user_with_multiple_sessions_expect_single_reaction_event_with_user()
        {
            using var env = new ContractClientHarness("user-1");
            var activeCall = env.Cache.TryCreateOrUpdate(new CallResponseInternalDTO
            {
                Cid = "default:multi-session-reaction",
                Id = "multi-session-reaction",
                Type = "default",
                Custom = new Dictionary<string, object>(),
                Session = new CallSessionResponseInternalDTO
                {
                    Id = "sess-multi-reaction",
                    Participants = new List<CallParticipantResponseInternalDTO>(),
                },
            });

            env.RtcSession.ActiveCall = activeCall;
            env.RtcSession.CallState = CallingState.Joined;

            activeCall.Session.UpdateFromSfu(new StreamVideo.v1.Sfu.Events.ParticipantJoined
            {
                Participant = new SfuParticipant
                {
                    SessionId = "p-sess-phone",
                    UserId = "multi-user",
                },
            }, env.Cache);
            activeCall.Session.UpdateFromSfu(new StreamVideo.v1.Sfu.Events.ParticipantJoined
            {
                Participant = new SfuParticipant
                {
                    SessionId = "p-sess-desktop",
                    UserId = "multi-user",
                },
            }, env.Cache);

            Assert.That(activeCall.Participants.Count, Is.EqualTo(2),
                "Precondition: activeCall.Participants must contain both sessions for the same user.");

            var firstSubscriberCalls = 0;
            var secondSubscriberCalls = 0;
            Reaction receivedReaction = null;

            activeCall.ReactionAdded += _ =>
            {
                firstSubscriberCalls++;
                throw new InvalidOperationException("Simulated subscriber failure.");
            };
            activeCall.ReactionAdded += r =>
            {
                secondSubscriberCalls++;
                receivedReaction = r;
            };

            // Null reaction payload must be ignored without invoking subscribers.
            env.EnqueueCoordinatorEvent(new CallReactionEventInternalDTO
            {
                Type = CoordinatorEventType.CallReactionNew,
                CallCid = activeCall.Cid,
                CreatedAt = new DateTimeOffset(2026, 6, 15, 12, 2, 0, TimeSpan.Zero),
                Reaction = null,
            });

            var reactionTime = new DateTimeOffset(2026, 6, 15, 12, 3, 0, TimeSpan.Zero);
            env.EnqueueCoordinatorEvent(new CallReactionEventInternalDTO
            {
                Type = CoordinatorEventType.CallReactionNew,
                CallCid = activeCall.Cid,
                CreatedAt = reactionTime,
                Reaction = new ReactionResponseInternalDTO
                {
                    Type = "applause",
                    EmojiCode = ":clap:",
                    Custom = new Dictionary<string, object> { ["source"] = "toolbar" },
                    User = new UserResponseInternalDTO
                    {
                        Id = "multi-user",
                        Name = "Multi Device User",
                        Role = "user",
                        Custom = new Dictionary<string, object>(),
                    },
                },
            });

            env.Client.Update();

            Assert.That(firstSubscriberCalls, Is.EqualTo(1),
                "ReactionAdded must fire once per reaction event even when the sender has multiple sessions.");
            Assert.That(secondSubscriberCalls, Is.EqualTo(1),
                "SafeInvoke must isolate a throwing ReactionAdded subscriber so subsequent subscribers still run.");
            Assert.That(receivedReaction, Is.Not.Null,
                "Second subscriber must receive the Reaction instance.");
            Assert.That(receivedReaction.Type, Is.EqualTo("applause"),
                "Reaction.Type must match the reaction event payload.");
            Assert.That(receivedReaction.EmojiCode, Is.EqualTo(":clap:"),
                "Reaction.EmojiCode must match the reaction event payload.");
            Assert.That(receivedReaction.User, Is.Not.Null,
                "Reaction.User must identify the sender without attributing a session.");
            Assert.That(receivedReaction.User.Id, Is.EqualTo("multi-user"),
                "Reaction.User.Id must match the reacting user.");
            Assert.That(receivedReaction.User.Name, Is.EqualTo("Multi Device User"),
                "Reaction.User.Name must match the reacting user.");
            Assert.That(receivedReaction.CreatedAt, Is.EqualTo(reactionTime),
                "Reaction.CreatedAt must match the server event timestamp.");
            Assert.That(receivedReaction.Custom["source"], Is.EqualTo("toolbar"),
                "Reaction.Custom must preserve custom payload entries.");
        }

        [Test]
        public void When_own_capabilities_updated_to_empty_list_expect_capabilities_cleared()
        {
            using var env = new ContractClientHarness("user-1");
            var call = env.CreateCachedCall("default", "perm-call", createdById: "user-1", withSession: true);
            call.UpdateOwnCapabilitiesFrom(new UpdatedCallPermissionsEventInternalDTO
            {
                CallCid = call.Cid,
                OwnCapabilities = new List<OwnCapabilityInternalEnumDTO>
                {
                    OwnCapabilityInternalEnumDTO.Send_Audio,
                    OwnCapabilityInternalEnumDTO.Send_Video,
                }
            });
            Assert.That(call.OwnCapabilities.Count, Is.EqualTo(2));

            env.EnqueueCoordinatorEvent(new UpdatedCallPermissionsEventInternalDTO
            {
                Type = CoordinatorEventType.CallPermissionsUpdated,
                CallCid = call.Cid,
                OwnCapabilities = new List<OwnCapabilityInternalEnumDTO>(),
            });
            env.Client.Update();

            Assert.That(call.OwnCapabilities, Is.Empty,
                "An empty own_capabilities update must clear OwnCapabilities.");
        }

        #endregion

        #region T09 — Queries (List Population, Un-swapped Cursors, Duplicate Filter Merging)

        [UnityTest]
        public IEnumerator When_querying_calls_and_members_expect_populated_lists_unswapped_cursors_and_merged_filters()
            => When_querying_calls_and_members_expect_populated_lists_unswapped_cursors_and_merged_filters_Async()
                .RunAsIEnumerator();

        private async Task When_querying_calls_and_members_expect_populated_lists_unswapped_cursors_and_merged_filters_Async()
        {
            using var env = new ContractClientHarness("user-1");
            await env.ConnectAsync();

            var t1 = new DateTimeOffset(2026, 1, 1, 10, 0, 0, TimeSpan.Zero);
            var t2 = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

            env.SetNextHttpResponse(new HttpResponse(true, 200, _serializer.Serialize(
                new QueryCallsResponseInternalDTO
                {
                    Next = "next-call-cursor",
                    Prev = "prev-call-cursor",
                    Calls = new List<CallStateResponseFieldsInternalDTO>
                    {
                        new CallStateResponseFieldsInternalDTO
                        {
                            Call = new CallResponseInternalDTO
                            {
                                Cid = "default:q-1",
                                Id = "q-1",
                                Type = "default",
                                Custom = new Dictionary<string, object>(),
                            },
                        },
                        new CallStateResponseFieldsInternalDTO
                        {
                            Call = new CallResponseInternalDTO
                            {
                                Cid = "default:q-2",
                                Id = "q-2",
                                Type = "default",
                                Custom = new Dictionary<string, object>(),
                            },
                        },
                    },
                })));

            var callFilters = new IFieldFilterRule[]
            {
                CallFilter.StartsAt.GreaterThan(t1),
                CallFilter.StartsAt.LessThan(t2),
            };
            var callsResult = await env.Client.QueryCallsAsync(callFilters);

            Assert.That(callsResult.Calls.Count, Is.EqualTo(2),
                "QueryCallsAsync must populate QueryCallsResult.Calls.");
            Assert.That(callsResult.Calls[0].Id, Is.EqualTo("q-1"));
            Assert.That(callsResult.Calls[1].Id, Is.EqualTo("q-2"));
            Assert.That(callsResult.Next, Is.EqualTo("next-call-cursor"),
                "QueryCallsResult.Next must match response.Next (not swapped).");
            Assert.That(callsResult.Prev, Is.EqualTo("prev-call-cursor"),
                "QueryCallsResult.Prev must match response.Prev (not swapped).");

            // Verify merged duplicate filter keys in serialized request body.
            Assert.That(env.LastRequestBody, Does.Contain("\"$gt\""),
                "Duplicate field filters must merge $gt into the same field key.");
            Assert.That(env.LastRequestBody, Does.Contain("\"$lt\""),
                "Duplicate field filters must merge $lt into the same field key.");

            // QueryMembersAsync on a call.
            env.SetNextHttpResponse(new HttpResponse(true, 200, _serializer.Serialize(
                new QueryCallMembersResponseInternalDTO
                {
                    Next = "next-member-cursor",
                    Prev = "prev-member-cursor",
                    Members = new List<MemberResponseInternalDTO>
                    {
                        new MemberResponseInternalDTO
                        {
                            UserId = "m-1",
                            Role = "host",
                            Custom = null,
                            User = new UserResponseInternalDTO
                            {
                                Id = "m-1",
                                Name = "Member One",
                                Custom = new Dictionary<string, object>(),
                            },
                        },
                    },
                })));

            var memberFilters = new IFieldFilterRule[]
            {
                CallMemberFilter.CreatedAt.GreaterThan(t1),
                CallMemberFilter.CreatedAt.LessThan(t2),
            };
            var membersResult = await callsResult.Calls[0].QueryMembersAsync(memberFilters);

            Assert.That(membersResult.Members.Count, Is.EqualTo(1));
            Assert.That(membersResult.Members[0].UserId, Is.EqualTo("m-1"));
            Assert.That(membersResult.Members[0].Custom, Is.Not.Null.And.Empty);
            Assert.That(membersResult.Next, Is.EqualTo("next-member-cursor"),
                "QueryMembersResult.Next must match response.Next (not swapped).");
            Assert.That(membersResult.Prev, Is.EqualTo("prev-member-cursor"),
                "QueryMembersResult.Prev must match response.Prev (not swapped).");
        }

        [UnityTest]
        public IEnumerator When_stale_query_calls_or_query_members_completes_after_disconnect_expect_canceled_and_cache_not_polluted()
            => When_stale_query_calls_or_query_members_completes_after_disconnect_expect_canceled_and_cache_not_polluted_Async()
                .RunAsIEnumerator();

        private async Task When_stale_query_calls_or_query_members_completes_after_disconnect_expect_canceled_and_cache_not_polluted_Async()
        {
            using var env = new ContractClientHarness("user-1");
            await env.ConnectAsync("user-1");

            var staleCallsTcs = new TaskCompletionSource<HttpResponse>();
            env.NextHttpResponseTask = staleCallsTcs.Task;
            var staleCallsTask = env.Client.QueryCallsAsync();

            await env.Client.DisconnectAsync();
            Assert.That(env.LastCancellationToken.IsCancellationRequested, Is.True,
                "DisconnectAsync must cancel the linked CancellationToken of an in-flight QueryCallsAsync.");

            staleCallsTcs.SetResult(new HttpResponse(true, 200, _serializer.Serialize(
                new QueryCallsResponseInternalDTO
                {
                    Next = "stale-next",
                    Calls = new List<CallStateResponseFieldsInternalDTO>
                    {
                        new CallStateResponseFieldsInternalDTO
                        {
                            Call = new CallResponseInternalDTO
                            {
                                Cid = "default:stale-q",
                                Id = "stale-q",
                                Type = "default",
                                Custom = new Dictionary<string, object>(),
                            },
                        },
                    },
                })));

            OperationCanceledException staleCallsException = null;
            try
            {
                await staleCallsTask;
            }
            catch (OperationCanceledException ex)
            {
                staleCallsException = ex;
            }

            Assert.That(staleCallsException, Is.Not.Null,
                "Stale QueryCallsAsync completing after DisconnectAsync must throw OperationCanceledException.");
            Assert.That(env.Cache.Calls.AllItems, Is.Empty,
                "Stale QueryCallsAsync completing after DisconnectAsync must not populate the cache.");

            await env.ConnectAsync("user-1");
            var call = env.CreateCachedCall("default", "members-call", createdById: "user-1", withSession: false);

            var staleMembersTcs = new TaskCompletionSource<HttpResponse>();
            env.NextHttpResponseTask = staleMembersTcs.Task;
            var staleMembersTask = call.QueryMembersAsync();

            await env.Client.DisconnectAsync();
            Assert.That(env.LastCancellationToken.IsCancellationRequested, Is.True,
                "DisconnectAsync must cancel the linked CancellationToken of an in-flight QueryMembersAsync.");

            staleMembersTcs.SetResult(new HttpResponse(true, 200, _serializer.Serialize(
                new QueryCallMembersResponseInternalDTO
                {
                    Members = new List<MemberResponseInternalDTO>
                    {
                        new MemberResponseInternalDTO
                        {
                            UserId = "stale-member-user",
                            Role = "user",
                            User = new UserResponseInternalDTO
                            {
                                Id = "stale-member-user",
                                Name = "Stale Member",
                                Custom = new Dictionary<string, object>(),
                            },
                        },
                    },
                })));

            OperationCanceledException staleMembersException = null;
            try
            {
                await staleMembersTask;
            }
            catch (OperationCanceledException ex)
            {
                staleMembersException = ex;
            }

            Assert.That(staleMembersException, Is.Not.Null,
                "Stale QueryMembersAsync completing after DisconnectAsync must throw OperationCanceledException.");
            Assert.That(env.Cache.Users.TryGet("stale-member-user", out _), Is.False,
                "Stale QueryMembersAsync completing after DisconnectAsync must not populate the user cache.");
        }

        [UnityTest]
        public IEnumerator When_get_call_or_get_or_create_superseded_by_disconnect_user_switch_or_dispose_expect_operation_canceled()
            => When_get_call_or_get_or_create_superseded_by_disconnect_user_switch_or_dispose_expect_operation_canceled_Async()
                .RunAsIEnumerator();

        private async Task When_get_call_or_get_or_create_superseded_by_disconnect_user_switch_or_dispose_expect_operation_canceled_Async()
        {
            var validGetResponse = new HttpResponse(true, 200, _serializer.Serialize(
                new GetCallResponseInternalDTO
                {
                    Call = new CallResponseInternalDTO
                    {
                        Cid = "default:stale-call",
                        Id = "stale-call",
                        Type = "default",
                        Custom = new Dictionary<string, object>(),
                    },
                }));
            var notFoundResponse = new HttpResponse(false, 404,
                "{\"code\":16,\"StatusCode\":404,\"message\":\"Can't find call\"}");
            var validGetOrCreateResponse = new HttpResponse(true, 200, _serializer.Serialize(
                new GetOrCreateCallResponseInternalDTO
                {
                    Call = new CallResponseInternalDTO
                    {
                        Cid = "default:stale-create",
                        Id = "stale-create",
                        Type = "default",
                        Custom = new Dictionary<string, object>(),
                    },
                }));

            // 1. GetCallAsync superseded by DisconnectAsync (both 200 and 404 must throw OperationCanceledException).
            using (var env = new ContractClientHarness("user-1"))
            {
                await env.ConnectAsync("user-1");

                var tcs200 = new TaskCompletionSource<HttpResponse>();
                env.NextHttpResponseTask = tcs200.Task;
                var getTask200 = env.Client.GetCallAsync(StreamCallType.Default, "stale-call");
                await env.Client.DisconnectAsync();
                Assert.That(env.LastCancellationToken.IsCancellationRequested, Is.True,
                    "DisconnectAsync must cancel the linked CancellationToken of an in-flight GetCallAsync.");
                tcs200.SetResult(validGetResponse);
                Assert.That(await CatchAsync<OperationCanceledException>(getTask200), Is.Not.Null,
                    "GetCallAsync superseded by DisconnectAsync must throw OperationCanceledException.");
                Assert.That(env.Cache.Calls.AllItems, Is.Empty,
                    "Canceled GetCallAsync must not populate the cache.");

                await env.ConnectAsync("user-1");
                var tcs404 = new TaskCompletionSource<HttpResponse>();
                env.NextHttpResponseTask = tcs404.Task;
                var getTask404 = env.Client.GetCallAsync(StreamCallType.Default, "missing-during-dc");
                await env.Client.DisconnectAsync();
                tcs404.SetResult(notFoundResponse);
                Assert.That(await CatchAsync<OperationCanceledException>(getTask404), Is.Not.Null,
                    "GetCallAsync returning 404 after DisconnectAsync must throw OperationCanceledException, not return null.");

                // 2. GetCallAsync and GetOrCreateCallAsync superseded by user switch (after drop).
                await env.ConnectAsync("user-1");
                var getSwitchTcs = new TaskCompletionSource<HttpResponse>();
                env.NextHttpResponseTask = getSwitchTcs.Task;
                var getSwitchTask = env.Client.GetCallAsync(StreamCallType.Default, "stale-call");
                var getSwitchToken = env.LastCancellationToken;

                var createSwitchTcs = new TaskCompletionSource<HttpResponse>();
                env.NextHttpResponseTask = createSwitchTcs.Task;
                var createSwitchTask = env.Client.GetOrCreateCallAsync(StreamCallType.Default, "stale-create");
                var createSwitchToken = env.LastCancellationToken;

                env.SimulateDropIntoWaitToReconnect();
                await env.ConnectAsync("user-2");
                Assert.That(getSwitchToken.IsCancellationRequested, Is.True,
                    "Switching users must cancel the linked CancellationToken of an in-flight GetCallAsync.");
                Assert.That(createSwitchToken.IsCancellationRequested, Is.True,
                    "Switching users must cancel the linked CancellationToken of an in-flight GetOrCreateCallAsync.");

                getSwitchTcs.SetResult(validGetResponse);
                createSwitchTcs.SetResult(validGetOrCreateResponse);

                Assert.That(await CatchAsync<OperationCanceledException>(getSwitchTask), Is.Not.Null,
                    "GetCallAsync superseded by switching users must throw OperationCanceledException.");
                Assert.That(await CatchAsync<OperationCanceledException>(createSwitchTask), Is.Not.Null,
                    "GetOrCreateCallAsync superseded by switching users must throw OperationCanceledException.");
                Assert.That(env.Cache.Calls.AllItems, Is.Empty,
                    "Canceled requests after user switch must not populate the new user's cache.");

                // 3. GetOrCreateCallAsync backend 500 remains StreamApiException.
                env.SetNextHttpResponse(new HttpResponse(false, 500,
                    "{\"code\":1000,\"StatusCode\":500,\"message\":\"Internal server error\"}"));
                var apiEx = await CatchAsync<StreamApiException>(
                    env.Client.GetOrCreateCallAsync(StreamCallType.Default, "error-create"));
                Assert.That(apiEx, Is.Not.Null,
                    "GetOrCreateCallAsync must throw StreamApiException on HTTP 500.");
                Assert.That(apiEx.StatusCode, Is.EqualTo(500));

                // 4. GetCallAsync and GetOrCreateCallAsync superseded by Dispose.
                var getDisposeTcs = new TaskCompletionSource<HttpResponse>();
                env.NextHttpResponseTask = getDisposeTcs.Task;
                var getDisposeTask = env.Client.GetCallAsync(StreamCallType.Default, "stale-call");
                var getDisposeToken = env.LastCancellationToken;

                var createDisposeTcs = new TaskCompletionSource<HttpResponse>();
                env.NextHttpResponseTask = createDisposeTcs.Task;
                var createDisposeTask = env.Client.GetOrCreateCallAsync(StreamCallType.Default, "stale-create");
                var createDisposeToken = env.LastCancellationToken;

                env.Client.Dispose();
                Assert.That(getDisposeToken.IsCancellationRequested, Is.True,
                    "Dispose must cancel the linked CancellationToken of an in-flight GetCallAsync.");
                Assert.That(createDisposeToken.IsCancellationRequested, Is.True,
                    "Dispose must cancel the linked CancellationToken of an in-flight GetOrCreateCallAsync.");

                getDisposeTcs.SetResult(validGetResponse);
                createDisposeTcs.SetResult(validGetOrCreateResponse);

                Assert.That(await CatchAsync<OperationCanceledException>(getDisposeTask), Is.Not.Null,
                    "GetCallAsync superseded by Dispose must throw OperationCanceledException.");
                Assert.That(await CatchAsync<OperationCanceledException>(createDisposeTask), Is.Not.Null,
                    "GetOrCreateCallAsync superseded by Dispose must throw OperationCanceledException.");
            }
        }

        [UnityTest]
        public IEnumerator When_query_calls_or_members_empty_canceled_or_failed_expect_distinct_outcomes()
            => When_query_calls_or_members_empty_canceled_or_failed_expect_distinct_outcomes_Async()
                .RunAsIEnumerator();

        private async Task When_query_calls_or_members_empty_canceled_or_failed_expect_distinct_outcomes_Async()
        {
            using var env = new ContractClientHarness("user-1");
            await env.ConnectAsync("user-1");

            // 1. Successful empty QueryCallsAsync returns empty result and preserves cursors.
            env.SetNextHttpResponse(new HttpResponse(true, 200, _serializer.Serialize(
                new QueryCallsResponseInternalDTO
                {
                    Next = "empty-next",
                    Prev = "empty-prev",
                    Calls = new List<CallStateResponseFieldsInternalDTO>(),
                })));
            var emptyCalls = await env.Client.QueryCallsAsync();
            Assert.That(emptyCalls, Is.Not.Null, "Successful empty QueryCallsAsync must return a QueryCallsResult.");
            Assert.That(emptyCalls.Calls, Is.Empty, "Successful empty QueryCallsAsync must have an empty Calls list.");
            Assert.That(emptyCalls.Next, Is.EqualTo("empty-next"));
            Assert.That(emptyCalls.Prev, Is.EqualTo("empty-prev"));

            // 2. Successful empty QueryMembersAsync returns empty result and preserves cursors.
            var call = env.CreateCachedCall("default", "empty-members-call", createdById: "user-1", withSession: false);
            env.SetNextHttpResponse(new HttpResponse(true, 200, _serializer.Serialize(
                new QueryCallMembersResponseInternalDTO
                {
                    Next = "m-next",
                    Prev = "m-prev",
                    Members = new List<MemberResponseInternalDTO>(),
                })));
            var emptyMembers = await call.QueryMembersAsync();
            Assert.That(emptyMembers, Is.Not.Null, "Successful empty QueryMembersAsync must return a QueryMembersResult.");
            Assert.That(emptyMembers.Members, Is.Empty, "Successful empty QueryMembersAsync must have an empty Members list.");
            Assert.That(emptyMembers.Next, Is.EqualTo("m-next"));
            Assert.That(emptyMembers.Prev, Is.EqualTo("m-prev"));

            // 3. Backend HTTP 500 on QueryCallsAsync and QueryMembersAsync throws StreamApiException.
            env.SetNextHttpResponse(new HttpResponse(false, 500,
                "{\"code\":1000,\"StatusCode\":500,\"message\":\"Internal server error\"}"));
            var queryApiEx = await CatchAsync<StreamApiException>(env.Client.QueryCallsAsync());
            Assert.That(queryApiEx, Is.Not.Null, "QueryCallsAsync must throw StreamApiException on HTTP 500.");
            Assert.That(queryApiEx.StatusCode, Is.EqualTo(500));

            env.SetNextHttpResponse(new HttpResponse(false, 500,
                "{\"code\":1000,\"StatusCode\":500,\"message\":\"Internal server error\"}"));
            var membersApiEx = await CatchAsync<StreamApiException>(call.QueryMembersAsync());
            Assert.That(membersApiEx, Is.Not.Null, "QueryMembersAsync must throw StreamApiException on HTTP 500.");
            Assert.That(membersApiEx.StatusCode, Is.EqualTo(500));

            // 4. Pre-canceled CancellationToken throws OperationCanceledException without sending an HTTP request.
            var requestCountBefore = env.HttpRequestCount;
            using (var preCanceled = new CancellationTokenSource())
            {
                preCanceled.Cancel();
                var preCancelEx = await CatchAsync<OperationCanceledException>(
                    env.Client.QueryCallsAsync(cancellationToken: preCanceled.Token));
                Assert.That(preCancelEx, Is.Not.Null,
                    "QueryCallsAsync with an already-canceled token must throw OperationCanceledException.");
                Assert.That(preCancelEx.CancellationToken, Is.EqualTo(preCanceled.Token),
                    "OperationCanceledException must carry the caller's canceled token.");
                Assert.That(env.HttpRequestCount, Is.EqualTo(requestCountBefore),
                    "QueryCallsAsync with an already-canceled token must not send an HTTP request.");
            }

            // 5. CancellationToken canceled while QueryCallsAsync is in flight throws OperationCanceledException.
            using (var inFlightCts = new CancellationTokenSource())
            {
                var inFlightTcs = new TaskCompletionSource<HttpResponse>();
                env.NextHttpResponseTask = inFlightTcs.Task;
                var inFlightTask = env.Client.QueryCallsAsync(cancellationToken: inFlightCts.Token);

                inFlightCts.Cancel();
                Assert.That(env.LastCancellationToken.IsCancellationRequested, Is.True,
                    "Canceling the caller's token must cancel the token passed to IHttpClient.");

                inFlightTcs.SetResult(new HttpResponse(true, 200, _serializer.Serialize(
                    new QueryCallsResponseInternalDTO
                    {
                        Calls = new List<CallStateResponseFieldsInternalDTO>
                        {
                            new CallStateResponseFieldsInternalDTO
                            {
                                Call = new CallResponseInternalDTO
                                {
                                    Cid = "default:canceled-q",
                                    Id = "canceled-q",
                                    Type = "default",
                                    Custom = new Dictionary<string, object>(),
                                },
                            },
                        },
                    })));

                var inFlightEx = await CatchAsync<OperationCanceledException>(inFlightTask);
                Assert.That(inFlightEx, Is.Not.Null,
                    "Canceling the token while QueryCallsAsync is in flight must throw OperationCanceledException.");
                Assert.That(inFlightEx.CancellationToken, Is.EqualTo(inFlightCts.Token),
                    "OperationCanceledException must carry the caller's canceled token.");
                Assert.That(env.Cache.Calls.TryGet("default:canceled-q", out _), Is.False,
                    "Canceled QueryCallsAsync must not populate the cache.");
            }

            // 6. QueryCallsAsync and QueryMembersAsync superseded by user switch.
            var switchCallsTcs = new TaskCompletionSource<HttpResponse>();
            env.NextHttpResponseTask = switchCallsTcs.Task;
            var switchCallsTask = env.Client.QueryCallsAsync();
            var switchCallsToken = env.LastCancellationToken;

            var switchMembersTcs = new TaskCompletionSource<HttpResponse>();
            env.NextHttpResponseTask = switchMembersTcs.Task;
            var switchMembersTask = call.QueryMembersAsync();
            var switchMembersToken = env.LastCancellationToken;

            env.SimulateDropIntoWaitToReconnect();
            await env.ConnectAsync("user-2");
            Assert.That(switchCallsToken.IsCancellationRequested, Is.True,
                "Switching users must cancel the linked CancellationToken of an in-flight QueryCallsAsync.");
            Assert.That(switchMembersToken.IsCancellationRequested, Is.True,
                "Switching users must cancel the linked CancellationToken of an in-flight QueryMembersAsync.");

            switchCallsTcs.SetResult(new HttpResponse(true, 200, _serializer.Serialize(
                new QueryCallsResponseInternalDTO
                {
                    Calls = new List<CallStateResponseFieldsInternalDTO>
                    {
                        new CallStateResponseFieldsInternalDTO
                        {
                            Call = new CallResponseInternalDTO
                            {
                                Cid = "default:switch-q",
                                Id = "switch-q",
                                Type = "default",
                                Custom = new Dictionary<string, object>(),
                            },
                        },
                    },
                })));
            switchMembersTcs.SetResult(new HttpResponse(true, 200, _serializer.Serialize(
                new QueryCallMembersResponseInternalDTO
                {
                    Members = new List<MemberResponseInternalDTO>
                    {
                        new MemberResponseInternalDTO
                        {
                            UserId = "switch-member",
                            Role = "user",
                            User = new UserResponseInternalDTO
                            {
                                Id = "switch-member",
                                Name = "Switch Member",
                                Custom = new Dictionary<string, object>(),
                            },
                        },
                    },
                })));

            Assert.That(await CatchAsync<OperationCanceledException>(switchCallsTask), Is.Not.Null,
                "QueryCallsAsync superseded by user switch must throw OperationCanceledException.");
            Assert.That(await CatchAsync<OperationCanceledException>(switchMembersTask), Is.Not.Null,
                "QueryMembersAsync superseded by user switch must throw OperationCanceledException.");
            Assert.That(env.Cache.Calls.TryGet("default:switch-q", out _), Is.False,
                "QueryCallsAsync superseded by user switch must not populate the cache.");
            Assert.That(env.Cache.Users.TryGet("switch-member", out _), Is.False,
                "QueryMembersAsync superseded by user switch must not populate the user cache.");

            // 7. QueryCallsAsync and QueryMembersAsync superseded by Dispose.
            var user2Call = env.CreateCachedCall("default", "dispose-members-call", createdById: "user-2", withSession: false);

            var disposeCallsTcs = new TaskCompletionSource<HttpResponse>();
            env.NextHttpResponseTask = disposeCallsTcs.Task;
            var disposeCallsTask = env.Client.QueryCallsAsync();
            var disposeCallsToken = env.LastCancellationToken;

            var disposeMembersTcs = new TaskCompletionSource<HttpResponse>();
            env.NextHttpResponseTask = disposeMembersTcs.Task;
            var disposeMembersTask = user2Call.QueryMembersAsync();
            var disposeMembersToken = env.LastCancellationToken;

            env.Client.Dispose();
            Assert.That(disposeCallsToken.IsCancellationRequested, Is.True,
                "Dispose must cancel the linked CancellationToken of an in-flight QueryCallsAsync.");
            Assert.That(disposeMembersToken.IsCancellationRequested, Is.True,
                "Dispose must cancel the linked CancellationToken of an in-flight QueryMembersAsync.");

            disposeCallsTcs.SetResult(new HttpResponse(true, 200, _serializer.Serialize(
                new QueryCallsResponseInternalDTO
                {
                    Calls = new List<CallStateResponseFieldsInternalDTO>(),
                })));
            disposeMembersTcs.SetResult(new HttpResponse(true, 200, _serializer.Serialize(
                new QueryCallMembersResponseInternalDTO
                {
                    Members = new List<MemberResponseInternalDTO>(),
                })));

            Assert.That(await CatchAsync<OperationCanceledException>(disposeCallsTask), Is.Not.Null,
                "QueryCallsAsync superseded by Dispose must throw OperationCanceledException.");
            Assert.That(await CatchAsync<OperationCanceledException>(disposeMembersTask), Is.Not.Null,
                "QueryMembersAsync superseded by Dispose must throw OperationCanceledException.");
        }

        [UnityTest]
        public IEnumerator When_query_members_canceled_by_caller_token_expect_operation_canceled()
            => When_query_members_canceled_by_caller_token_expect_operation_canceled_Async()
                .RunAsIEnumerator();

        private async Task When_query_members_canceled_by_caller_token_expect_operation_canceled_Async()
        {
            using var env = new ContractClientHarness("user-1");
            await env.ConnectAsync("user-1");
            var call = env.CreateCachedCall("default", "caller-cancel-members-call", createdById: "user-1",
                withSession: false);

            // 1. Pre-canceled CancellationToken throws OperationCanceledException without sending an HTTP request.
            var requestCountBefore = env.HttpRequestCount;
            using (var preCanceled = new CancellationTokenSource())
            {
                preCanceled.Cancel();
                var preCancelEx = await CatchAsync<OperationCanceledException>(
                    call.QueryMembersAsync(cancellationToken: preCanceled.Token));
                Assert.That(preCancelEx, Is.Not.Null,
                    "QueryMembersAsync with an already-canceled token must throw OperationCanceledException.");
                Assert.That(preCancelEx.CancellationToken, Is.EqualTo(preCanceled.Token),
                    "OperationCanceledException must carry the caller's canceled token.");
                Assert.That(env.HttpRequestCount, Is.EqualTo(requestCountBefore),
                    "QueryMembersAsync with an already-canceled token must not send an HTTP request.");
            }

            // 2. Caller token canceled while HTTP is in flight before the 200 response completes
            // cancels the linked token, throws OperationCanceledException carrying the caller's token,
            // and does not populate the user cache.
            using (var inFlightCts = new CancellationTokenSource())
            {
                var inFlightTcs = new TaskCompletionSource<HttpResponse>();
                env.NextHttpResponseTask = inFlightTcs.Task;
                var inFlightTask = call.QueryMembersAsync(cancellationToken: inFlightCts.Token);

                inFlightCts.Cancel();
                Assert.That(env.LastCancellationToken.IsCancellationRequested, Is.True,
                    "Canceling the caller's token must cancel the linked token passed to IHttpClient.");

                inFlightTcs.SetResult(new HttpResponse(true, 200, _serializer.Serialize(
                    new QueryCallMembersResponseInternalDTO
                    {
                        Members = new List<MemberResponseInternalDTO>
                        {
                            new MemberResponseInternalDTO
                            {
                                UserId = "canceled-member-user",
                                Role = "user",
                                User = new UserResponseInternalDTO
                                {
                                    Id = "canceled-member-user",
                                    Name = "Canceled Member",
                                    Custom = new Dictionary<string, object>(),
                                },
                            },
                        },
                    })));

                var inFlightEx = await CatchAsync<OperationCanceledException>(inFlightTask);
                Assert.That(inFlightEx, Is.Not.Null,
                    "Canceling the caller token while QueryMembersAsync is in flight must throw OperationCanceledException.");
                Assert.That(inFlightEx.CancellationToken, Is.EqualTo(inFlightCts.Token),
                    "OperationCanceledException must carry the caller's canceled token.");
                Assert.That(env.Cache.Users.TryGet("canceled-member-user", out _), Is.False,
                    "Canceled QueryMembersAsync must not populate the user cache.");
            }

            // 3. Caller token canceled while HTTP throws OperationCanceledException with the linked token
            // rethrows OperationCanceledException carrying the caller's token.
            using (var httpCancelCts = new CancellationTokenSource())
            {
                var httpCancelTcs = new TaskCompletionSource<HttpResponse>();
                env.NextHttpResponseTask = httpCancelTcs.Task;
                var httpCancelTask = call.QueryMembersAsync(cancellationToken: httpCancelCts.Token);
                var linkedToken = env.LastCancellationToken;

                httpCancelCts.Cancel();
                Assert.That(linkedToken.IsCancellationRequested, Is.True,
                    "Canceling the caller's token must cancel the linked token passed to IHttpClient.");

                httpCancelTcs.SetException(new OperationCanceledException(linkedToken));

                var httpCancelEx = await CatchAsync<OperationCanceledException>(httpCancelTask);
                Assert.That(httpCancelEx, Is.Not.Null,
                    "Canceled HTTP request during QueryMembersAsync must throw OperationCanceledException.");
                Assert.That(httpCancelEx.CancellationToken, Is.EqualTo(httpCancelCts.Token),
                    "OperationCanceledException must carry the caller's canceled token rather than the internal linked token.");
            }

            // 4. Caller token canceled after HTTP 200 and deserialization have already completed
            // (so InternalApiClientBase does not throw) hits StreamCall's post-response cancellation guard,
            // throws OperationCanceledException carrying the caller's token, and does not populate the user cache.
            using (var postResponseCts = new CancellationTokenSource())
            {
                var postResponseTcs = new TaskCompletionSource<HttpResponse>();
                var canceledAfterDeserialization = false;
                env.NextHttpResponseTask = postResponseTcs.Task;
                env.OnLogInfo = message =>
                {
                    if (!canceledAfterDeserialization && message != null &&
                        message.Contains("post-response-canceled-member"))
                    {
                        canceledAfterDeserialization = true;
                        postResponseCts.Cancel();
                    }
                };

                try
                {
                    var postResponseTask = call.QueryMembersAsync(cancellationToken: postResponseCts.Token);
                    Assert.That(env.LastCancellationToken.IsCancellationRequested, Is.False,
                        "Linked token must still be live when the 200 response arrives.");

                    postResponseTcs.SetResult(new HttpResponse(true, 200, _serializer.Serialize(
                        new QueryCallMembersResponseInternalDTO
                        {
                            Members = new List<MemberResponseInternalDTO>
                            {
                                new MemberResponseInternalDTO
                                {
                                    UserId = "post-response-canceled-member",
                                    Role = "user",
                                    User = new UserResponseInternalDTO
                                    {
                                        Id = "post-response-canceled-member",
                                        Name = "Post-Response Canceled Member",
                                        Custom = new Dictionary<string, object>(),
                                    },
                                },
                            },
                        })));

                    var postResponseEx = await CatchAsync<OperationCanceledException>(postResponseTask);
                    Assert.That(canceledAfterDeserialization, Is.True,
                        "Cancellation must trigger in LogRestCall after InternalApiClientBase's post-HTTP check and deserialization.");
                    Assert.That(postResponseEx, Is.Not.Null,
                        "Canceling after HTTP 200 and deserialization must still throw OperationCanceledException via the post-response guard.");
                    Assert.That(postResponseEx.CancellationToken, Is.EqualTo(postResponseCts.Token),
                        "Post-response OperationCanceledException must carry the caller's canceled token.");
                    Assert.That(env.Cache.Users.TryGet("post-response-canceled-member", out _), Is.False,
                        "Post-response canceled QueryMembersAsync must not populate the user cache.");
                }
                finally
                {
                    env.OnLogInfo = null;
                }
            }
        }

        private static async Task<TException> CatchAsync<TException>(Task task) where TException : Exception
        {
            try
            {
                await task;
                return null;
            }
            catch (TException ex)
            {
                return ex;
            }
        }

        #endregion

        #region T10 — Public API Surface & Leaks

        [Test]
        public void When_inspecting_public_api_surface_expect_zero_leaks_and_sealed_types()
        {
            var coreAssembly = typeof(StreamVideoClient).Assembly;

            var publicLowLevelTypes = coreAssembly.GetExportedTypes()
                .Where(t => t.Namespace != null && t.Namespace.StartsWith("StreamVideo.Core.LowLevelClient", StringComparison.Ordinal))
                .ToList();
            Assert.That(publicLowLevelTypes, Is.Empty,
                "StreamVideo.Core.LowLevelClient must expose zero public types.");

            Assert.That(typeof(StreamVideoClient).IsSealed, Is.True, "StreamVideoClient must be sealed.");
            Assert.That(typeof(StreamClientConfig).IsSealed, Is.True, "StreamClientConfig must be sealed.");
            Assert.That(typeof(StreamAudioConfig).IsSealed, Is.True, "StreamAudioConfig must be sealed.");
            Assert.That(typeof(StreamVideoConfig).IsSealed, Is.True, "StreamVideoConfig must be sealed.");
            Assert.That(typeof(QueryCallsResult).IsSealed, Is.True, "QueryCallsResult must be sealed.");
            Assert.That(typeof(QueryMembersResult).IsSealed, Is.True, "QueryMembersResult must be sealed.");
            Assert.That(typeof(ParticipantCount).IsSealed, Is.True, "ParticipantCount must be sealed.");

            var defaultProp = typeof(StreamClientConfig).GetProperty(nameof(StreamClientConfig.Default));
            Assert.That(defaultProp.SetMethod, Is.Null,
                "StreamClientConfig.Default must not have a public setter.");
            var defaultFirst = StreamClientConfig.Default;
            var defaultSecond = StreamClientConfig.Default;
            Assert.That(defaultFirst, Is.Not.Null,
                "StreamClientConfig.Default must return a non-null default configuration.");
            Assert.That(defaultFirst, Is.Not.SameAs(defaultSecond),
                "StreamClientConfig.Default must return a fresh instance on each access.");
            Assert.That(defaultFirst.Audio, Is.Not.SameAs(defaultSecond.Audio),
                "StreamClientConfig.Default must not share a mutable Audio config across accesses.");
            Assert.That(defaultFirst.Video, Is.Not.SameAs(defaultSecond.Video),
                "StreamClientConfig.Default must not share a mutable Video config across accesses.");
            Assert.That(Enum.GetValues(typeof(DisconnectReason)),
                Is.EqualTo(new[] { DisconnectReason.CoordinatorWsDisconnected }),
                "DisconnectReason must only expose CoordinatorWsDisconnected.");

            Assert.That(typeof(CallingState).IsPublic, Is.False, "CallingState must be internal.");
            Assert.That(typeof(CallingStateChangedHandler).IsPublic, Is.False, "CallingStateChangedHandler must be internal.");
            Assert.That(typeof(ConnectionState).IsPublic, Is.False, "ConnectionState must be internal.");
            Assert.That(typeof(IStreamStatefulModel).IsPublic, Is.False, "IStreamStatefulModel must be internal.");
            Assert.That(typeof(APIError).IsPublic, Is.False, "APIError must be internal.");
            Assert.That(typeof(ReconnectStrategy).IsPublic, Is.False, "ReconnectStrategy must be internal.");
            Assert.That(typeof(StreamCallInProgressException).IsPublic, Is.False,
                "StreamCallInProgressException must be internal.");
            Assert.That(typeof(StreamCallNotFoundException).IsPublic, Is.False,
                "StreamCallNotFoundException must be internal.");

            Assert.That(typeof(IHasCustomData).IsAssignableFrom(typeof(IStreamVideoCallParticipant)), Is.False,
                "IStreamVideoCallParticipant must not inherit IHasCustomData.");
            Assert.That(typeof(IStreamVideoCallParticipant).GetProperty("TrackLookupPrefix"), Is.Null,
                "IStreamVideoCallParticipant must not expose TrackLookupPrefix.");
            Assert.That(typeof(IStreamVideoCallParticipant).GetProperty(nameof(IStreamVideoCallParticipant.User)).SetMethod,
                Is.Null, "IStreamVideoCallParticipant.User must be read-only.");

            var reactionAddedEvent = typeof(IStreamCall).GetEvent(nameof(IStreamCall.ReactionAdded));
            Assert.That(reactionAddedEvent, Is.Not.Null,
                "IStreamCall must expose ReactionAdded.");
            Assert.That(reactionAddedEvent.EventHandlerType, Is.EqualTo(typeof(Action<Reaction>)),
                "IStreamCall.ReactionAdded must use Action<Reaction>.");
            Assert.That(coreAssembly.GetType("StreamVideo.Core.StatefulModels.CallReactionAddedHandler"), Is.Null,
                "CallReactionAddedHandler must be removed from StreamVideo.Core.");

            Assert.That(typeof(IStreamVideoUser).GetProperty(nameof(IStreamVideoUser.Name)), Is.Not.Null);
            Assert.That(typeof(IStreamVideoUser).GetProperty(nameof(IStreamVideoUser.Image)), Is.Not.Null);
            Assert.That(typeof(IStreamVideoUser).GetProperty(nameof(IStreamVideoUser.Role)), Is.Not.Null);

            Assert.That(typeof(CameraDeviceInfo).GetConstructors(BindingFlags.Public | BindingFlags.Instance), Is.Empty,
                "CameraDeviceInfo must not expose a public constructor.");
            var front = new CameraDeviceInfo("Cam 0", true, null);
            var back = new CameraDeviceInfo("Cam 0", false, null);
            Assert.That(front.Equals(back), Is.False,
                "CameraDeviceInfo equality must include IsFrontFacing.");

            Assert.That(typeof(MicrophoneDeviceInfo).GetField("UseUnityAudioSystem", BindingFlags.Public | BindingFlags.Instance),
                Is.Null, "MicrophoneDeviceInfo.UseUnityAudioSystem must not be public.");

            // Server-populated models must not have public constructors.
            var serverModels = new[]
            {
                typeof(AudioSettings), typeof(BackstageSettings), typeof(BroadcastSettings),
                typeof(CallEgress), typeof(CallEgressHLS), typeof(CallEgressRTMP),
                typeof(CustomCallEvent), typeof(CallIngress), typeof(CallIngressRTMP),
                typeof(CallMember), typeof(CallRecording), typeof(CallRecordingEvent), typeof(CallSession),
                typeof(CallSettings), typeof(GeofenceSettings), typeof(HLSSettings),
                typeof(Reaction), typeof(RecordSettings), typeof(RingSettings),
                typeof(ScreensharingSettings), typeof(TargetResolution),
                typeof(TranscriptionSettings), typeof(VideoSettings), typeof(ParticipantCount),
            };
            foreach (var modelType in serverModels)
            {
                var publicCtors = modelType.GetConstructors(BindingFlags.Public | BindingFlags.Instance);
                Assert.That(publicCtors, Is.Empty,
                    $"{modelType.Name} must not expose a public constructor.");
            }
        }

        #endregion

        private struct SamplePayload
        {
            public string Name { get; set; }
            public int Score { get; set; }
        }

        private bool _savedIgnoreFailingMessages;
        private ISerializer _serializer;

        private sealed class ContractClientHarness : IDisposable
        {
            public StreamVideoClient Client { get; }
            public RtcSession RtcSession { get; }
            public ICache Cache { get; }
            public string LastRequestBody { get; private set; }
            public CancellationToken LastCancellationToken { get; private set; }
            public int HttpRequestCount { get; private set; }
            public Task<HttpResponse> NextHttpResponseTask { get; set; }
            public Action<string> OnLogInfo { get; set; }

            public ContractClientHarness(string defaultUserId)
            {
                _defaultUserId = defaultUserId;
                _serializer = new NewtonsoftJsonSerializer();
                _logs = Substitute.For<ILogs>();
                _logs.When(x => x.Info(Arg.Any<string>())).Do(call => OnLogInfo?.Invoke(call.ArgAt<string>(0)));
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
                    .Returns(call =>
                    {
                        HttpRequestCount++;
                        LastRequestBody = call.ArgAt<object>(2)?.ToString();
                        LastCancellationToken = call.ArgAt<CancellationToken>(3);
                        if (NextHttpResponseTask != null)
                        {
                            var pending = NextHttpResponseTask;
                            NextHttpResponseTask = null;
                            return pending;
                        }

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
                RtcSession createdSession = null;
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
                        createdSession = new RtcSession(
                            sfuFactory,
                            _ => null,
                            _logs,
                            _serializer,
                            timeService,
                            lowLevel,
                            config,
                            networkMonitor);
                        return createdSession;
                    });

                RtcSession = createdSession;
                Cache = (ICache)typeof(StreamVideoClient)
                    .GetField("_cache", BindingFlags.Instance | BindingFlags.NonPublic)
                    .GetValue(Client);

                // Seed LocalUser so unjoined tests like IsLocalUserOwner have a local user even without ConnectAsync.
                Cache.TryCreateOrUpdate(new OwnUserResponseInternalDTO
                {
                    Id = _defaultUserId,
                    Name = _defaultUserId,
                    Role = "user",
                    Custom = new Dictionary<string, object>(),
                });
                typeof(StreamVideoClient)
                    .GetProperty(nameof(StreamVideoClient.LocalUser))
                    .SetValue(Client, Cache.Users.TryGet(_defaultUserId, out var u) ? u : null);
            }

            public void SetNextHttpResponse(HttpResponse response) => _nextHttpResponse = response;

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

            public void SimulateDropIntoWaitToReconnect()
            {
                _wsConnected = false;
                _coordinatorWs.Disconnected += Raise.Event<Action>();
                Client.Update();
            }

            public StreamCall CreateCachedCall(string callType, string callId, string createdById, bool withSession)
            {
                var dto = new CallResponseInternalDTO
                {
                    Cid = $"{callType}:{callId}",
                    Type = callType,
                    Id = callId,
                    CreatedBy = createdById == null
                        ? null
                        : new UserResponseInternalDTO
                        {
                            Id = createdById,
                            Name = createdById,
                            Role = "user",
                            Custom = new Dictionary<string, object>(),
                        },
                    Session = withSession ? new CallSessionResponseInternalDTO { Id = $"sess-{callId}" } : null,
                    Custom = new Dictionary<string, object>(),
                };

                return Cache.TryCreateOrUpdate(dto);
            }

            public void EnqueueCoordinatorEvent<T>(T evt)
            {
                _wsMessages.Enqueue(Encoding.UTF8.GetBytes(_serializer.Serialize(evt)));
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
