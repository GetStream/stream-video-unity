#if STREAM_TESTS_ENABLED
using System;
using System.Collections;
using System.Collections.Generic;
using System.Net.WebSockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using NSubstitute;
using NUnit.Framework;
using StreamVideo.Core;
using StreamVideo.Core.Auth;
using StreamVideo.Core.Configs;
using StreamVideo.Core.InternalDTO.Events;
using StreamVideo.Core.InternalDTO.Models;
using StreamVideo.Core.InternalDTO.Requests;
using StreamVideo.Core.InternalDTO.Responses;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Core.LowLevelClient.WebSockets;
using StreamVideo.Core.Models;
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
using UnityEngine.TestTools;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Editor coverage for livestream event names, DTO mapping, and optional request flags.
    /// </summary>
    internal sealed class LivestreamStateTests
    {
        [Test]
        public void When_reading_hls_event_keys_expect_live_and_legacy_names()
        {
            Assert.That(CoordinatorEventType.CallHLSBroadcastingStarted, Is.EqualTo("call.hls_broadcasting_started"),
                "T01 observed call.hls_broadcasting_started on the coordinator.");
            Assert.That(CoordinatorEventType.CallHLSBroadcastingStopped, Is.EqualTo("call.hls_broadcasting_stopped"),
                "T01 observed call.hls_broadcasting_stopped on the coordinator.");
            Assert.That(CoordinatorEventType.CallHLSBroadcastingFailed, Is.EqualTo("call.hls_broadcasting_failed"),
                "The generated failed event uses call.hls_broadcasting_failed.");
            Assert.That(CoordinatorEventType.CallBroadcastingStarted, Is.EqualTo("call.broadcasting_started"),
                "Legacy HLS start name stays registered.");
            Assert.That(CoordinatorEventType.CallBroadcastingStopped, Is.EqualTo("call.broadcasting_stopped"),
                "Legacy HLS stop name stays registered.");
        }

        [Test]
        public void When_reading_recording_event_keys_expect_ready_and_failed_names()
        {
            Assert.That(CoordinatorEventType.CallRecordingReady, Is.EqualTo("call.recording_ready"));
            Assert.That(CoordinatorEventType.CallRecordingFailed, Is.EqualTo("call.recording_failed"));
        }

        [Test]
        public void When_low_level_client_registers_events_expect_hls_and_recording_keys()
        {
            using (var client = CreateLowLevelClient())
            {
                var handlers = GetCoordinatorEventHandlers(client);
                Assert.That(handlers.ContainsKey(CoordinatorEventType.CallHLSBroadcastingStarted), Is.True,
                    "Live HLS start events must be registered.");
                Assert.That(handlers.ContainsKey(CoordinatorEventType.CallHLSBroadcastingStopped), Is.True,
                    "Live HLS stop events must be registered.");
                Assert.That(handlers.ContainsKey(CoordinatorEventType.CallHLSBroadcastingFailed), Is.True,
                    "Live HLS failed events must be registered.");
                Assert.That(handlers.ContainsKey(CoordinatorEventType.CallBroadcastingStarted), Is.True,
                    "Legacy HLS start events stay registered.");
                Assert.That(handlers.ContainsKey(CoordinatorEventType.CallBroadcastingStopped), Is.True,
                    "Legacy HLS stop events stay registered.");
                Assert.That(handlers.ContainsKey(CoordinatorEventType.CallRecordingReady), Is.True,
                    "Recording ready events must be registered.");
                Assert.That(handlers.ContainsKey(CoordinatorEventType.CallRecordingFailed), Is.True,
                    "Recording failed events must be registered.");
                Assert.That(handlers.ContainsKey(CoordinatorEventType.CallLiveStarted), Is.True,
                    "call.live_started must stay registered for waiting viewers.");
            }
        }

        [Test]
        public void When_hls_egress_loads_expect_status_and_playlist_url()
        {
            var hls = new CallEgressHLS();
            ((IStateLoadableFrom<EgressHLSResponseInternalDTO, CallEgressHLS>)hls).LoadFromDto(
                new EgressHLSResponseInternalDTO
                {
                    PlaylistUrl = "https://example.invalid/playlist.m3u8",
                    Status = "running"
                },
                cache: null);

            Assert.That(hls.PlaylistUrl, Is.EqualTo("https://example.invalid/playlist.m3u8"));
            Assert.That(hls.Status, Is.EqualTo("running"));
        }

        [Test]
        public void When_hls_broadcast_stops_locally_expect_broadcasting_cleared()
        {
            var egress = new CallEgress();
            egress.ApplyHlsPlaylistUrl("https://example.invalid/playlist.m3u8");
            egress.MarkHlsBroadcastStopped();

            Assert.That(egress.Broadcasting, Is.False, "Stopped HLS must clear broadcasting.");
            Assert.That(egress.Hls.Status, Is.EqualTo(string.Empty),
                "Stopped HLS matches the JS client and clears status.");
        }

        [Test]
        public void When_backstage_settings_load_expect_join_ahead_mapped()
        {
            var settings = new BackstageSettings();
            ((IStateLoadableFrom<BackstageSettingsResponseInternalDTO, BackstageSettings>)settings).LoadFromDto(
                new BackstageSettingsResponseInternalDTO
                {
                    Enabled = true,
                    JoinAheadTimeSeconds = 30
                },
                cache: null);

            Assert.That(settings.Enabled, Is.True);
            Assert.That(settings.JoinAheadTimeSeconds, Is.EqualTo(30));
        }

        [Test]
        public void When_recording_dto_maps_expect_public_fields()
        {
            var recording = CallRecording.FromDto(new CallRecordingInternalDTO
            {
                Filename = "rec.mp4",
                Url = "https://example.invalid/rec.mp4",
                StartTime = DateTimeOffset.Parse("2026-12-21T10:00:00Z"),
                EndTime = DateTimeOffset.Parse("2026-12-21T10:05:00Z"),
                RecordingType = "raw",
                SessionId = "session-rec-1"
            });

            Assert.That(recording.Filename, Is.EqualTo("rec.mp4"),
                "Filename must be mapped from DTO.");
            Assert.That(recording.Url, Is.EqualTo("https://example.invalid/rec.mp4"),
                "Url must be mapped from DTO.");
            Assert.That(recording.StartTime, Is.EqualTo(DateTimeOffset.Parse("2026-12-21T10:00:00Z")),
                "StartTime must be mapped from DTO.");
            Assert.That(recording.EndTime, Is.EqualTo(DateTimeOffset.Parse("2026-12-21T10:05:00Z")),
                "EndTime must be mapped from DTO.");
            Assert.That(recording.RecordingType, Is.EqualTo(RecordingType.Raw),
                "RecordingType must be mapped from DTO.");
            Assert.That(recording.SessionId, Is.EqualTo("session-rec-1"),
                "SessionId must be mapped from DTO.");

            var legacyRecording = CallRecording.FromDto(new CallRecordingInternalDTO
            {
                Filename = "legacy.mp4",
                Url = "https://example.invalid/legacy.mp4",
                StartTime = DateTimeOffset.Parse("2026-12-21T10:00:00Z")
            });
            Assert.That(legacyRecording.RecordingType, Is.EqualTo(RecordingType.Composite),
                "CallRecording.FromDto must default missing recording_type to Composite.");

            var normalizedRecording = CallRecording.FromDto(new CallRecordingInternalDTO
            {
                Filename = "norm.mp4",
                Url = "https://example.invalid/norm.mp4",
                StartTime = DateTimeOffset.Parse("2026-12-21T10:00:00Z"),
                RecordingType = " RAW "
            });
            Assert.That(normalizedRecording.RecordingType, Is.EqualTo(RecordingType.Raw),
                "CallRecording.FromDto must normalize casing and whitespace in recording_type.");
        }

        [Test]
        public void When_using_recording_type_expect_value_equality_and_extensibility()
        {
            Assert.That(RecordingType.Composite.Value, Is.EqualTo("composite"),
                "Composite must use wire value 'composite'.");
            Assert.That(RecordingType.Individual.Value, Is.EqualTo("individual"),
                "Individual must use wire value 'individual'.");
            Assert.That(RecordingType.Raw.Value, Is.EqualTo("raw"),
                "Raw must use wire value 'raw'.");

            var custom = new RecordingType("frame");
            var normalizedCustom = new RecordingType(" Frame ");
            string implicitToString = custom;

            Assert.That(custom.Value, Is.EqualTo("frame"),
                "Custom future recording type must preserve its normalized wire value.");
            Assert.That(normalizedCustom.Value, Is.EqualTo("frame"),
                "RecordingType constructor must trim and lowercase values.");
            Assert.That(custom.ToString(), Is.EqualTo("frame"),
                "ToString must return the underlying recording type string.");
            Assert.That(default(RecordingType).Value, Is.Null,
                "Default RecordingType.Value must be null.");
            Assert.That(default(RecordingType).ToString(), Is.EqualTo(string.Empty),
                "Default RecordingType.ToString must return empty string rather than null.");
            Assert.That(default(RecordingType).GetHashCode(), Is.EqualTo(0),
                "Default RecordingType.GetHashCode must return 0 without throwing.");
            Assert.That(default(RecordingType).Equals(default(RecordingType)), Is.True,
                "Default RecordingType must equal another default RecordingType.");
            Assert.That(default(RecordingType) != RecordingType.Composite, Is.True,
                "Default RecordingType must not equal Composite.");
            Assert.That(custom == normalizedCustom, Is.True,
                "Equality operator must match normalized values constructed with differing case/whitespace.");
            Assert.That(new RecordingType(" RAW ") == RecordingType.Raw, Is.True,
                "Constructor normalization must match predefined RecordingType constants.");
            Assert.That(custom != RecordingType.Raw, Is.True,
                "Inequality operator must distinguish different values.");
            Assert.That(custom == "frame", Is.True,
                "Comparing RecordingType with string via == must compile unambiguously and match wire value.");
            Assert.That(custom != "raw", Is.True,
                "Comparing RecordingType with string via != must compile unambiguously and distinguish values.");
            Assert.That(custom.Equals((object)normalizedCustom), Is.True,
                "Object Equals must match boxed identical RecordingType.");
            Assert.That(custom.GetHashCode(), Is.EqualTo(normalizedCustom.GetHashCode()),
                "Equal RecordingType values must produce identical hash codes.");
            Assert.That(implicitToString, Is.EqualTo("frame"),
                "Implicit string conversion must return the wire value.");

            var nullError = Assert.Throws<ArgumentException>(() => new RecordingType(null),
                "RecordingType constructor must reject null with ArgumentException.");
            Assert.That(nullError.ParamName, Is.EqualTo("value"),
                "ArgumentException.ParamName must be nameof(value) for null input.");
            var emptyError = Assert.Throws<ArgumentException>(() => new RecordingType(string.Empty),
                "RecordingType constructor must reject empty string with ArgumentException.");
            Assert.That(emptyError.ParamName, Is.EqualTo("value"),
                "ArgumentException.ParamName must be nameof(value) for empty input.");
            var whitespaceError = Assert.Throws<ArgumentException>(() => new RecordingType("   "),
                "RecordingType constructor must reject whitespace with ArgumentException.");
            Assert.That(whitespaceError.ParamName, Is.EqualTo("value"),
                "ArgumentException.ParamName must be nameof(value) for whitespace input.");

            Assert.That(RecordingType.FromDtoOrDefault(null), Is.EqualTo(RecordingType.Composite),
                "FromDtoOrDefault(null) must default to Composite.");
            Assert.That(RecordingType.FromDtoOrDefault("   "), Is.EqualTo(RecordingType.Composite),
                "FromDtoOrDefault(whitespace) must default to Composite.");
            Assert.That(RecordingType.FromDtoOrDefault(" RAW "), Is.EqualTo(RecordingType.Raw),
                "FromDtoOrDefault must trim and lowercase known recording types.");
            Assert.That(RecordingType.FromDtoOrDefault("Individual"), Is.EqualTo(RecordingType.Individual),
                "FromDtoOrDefault must match known types case-insensitively.");
            Assert.That(RecordingType.FromDtoOrDefault(" Frame "), Is.EqualTo(new RecordingType("frame")),
                "FromDtoOrDefault must trim and lowercase future custom recording types.");

            var set = new HashSet<RecordingType> { RecordingType.Composite, new RecordingType(" COMPOSITE "), custom };
            Assert.That(set.Count, Is.EqualTo(2),
                "HashSet<RecordingType> must deduplicate equal RecordingType values.");
        }

        [Test]
        public void When_deserializing_recording_and_egress_dtos_expect_recording_type_session_id_and_egress_statuses()
        {
            var serializer = new NewtonsoftJsonSerializer();

            var started = serializer.Deserialize<CallRecordingStartedEventInternalDTO>(
                "{\"type\":\"call.recording_started\",\"call_cid\":\"livestream:c1\",\"egress_id\":\"eg-1\",\"recording_type\":\"raw\",\"created_at\":\"2026-12-29T10:00:00Z\"}");
            Assert.That(started.RecordingType, Is.EqualTo("raw"),
                "CallRecordingStartedEventInternalDTO must deserialize recording_type.");

            var stopped = serializer.Deserialize<CallRecordingStoppedEventInternalDTO>(
                "{\"type\":\"call.recording_stopped\",\"call_cid\":\"livestream:c1\",\"egress_id\":\"eg-1\",\"recording_type\":\"individual\",\"created_at\":\"2026-12-29T10:01:00Z\"}");
            Assert.That(stopped.RecordingType, Is.EqualTo("individual"),
                "CallRecordingStoppedEventInternalDTO must deserialize recording_type.");

            var failed = serializer.Deserialize<CallRecordingFailedEventInternalDTO>(
                "{\"type\":\"call.recording_failed\",\"call_cid\":\"livestream:c1\",\"egress_id\":\"eg-2\",\"recording_type\":\"composite\",\"created_at\":\"2026-12-29T10:02:00Z\"}");
            Assert.That(failed.RecordingType, Is.EqualTo("composite"),
                "CallRecordingFailedEventInternalDTO must deserialize recording_type.");

            var ready = serializer.Deserialize<CallRecordingReadyEventInternalDTO>(
                "{\"type\":\"call.recording_ready\",\"call_cid\":\"livestream:c1\",\"egress_id\":\"eg-3\",\"recording_type\":\"raw\",\"call_recording\":{\"filename\":\"raw.mp4\",\"url\":\"https://example.invalid/raw.mp4\",\"start_time\":\"2026-12-29T10:00:00Z\",\"recording_type\":\"raw\",\"session_id\":\"sess-42\"}}");
            Assert.That(ready.RecordingType, Is.EqualTo("raw"),
                "CallRecordingReadyEventInternalDTO must deserialize recording_type.");
            Assert.That(ready.CallRecording.RecordingType, Is.EqualTo("raw"),
                "CallRecordingInternalDTO must deserialize recording_type.");
            Assert.That(ready.CallRecording.SessionId, Is.EqualTo("sess-42"),
                "CallRecordingInternalDTO must deserialize session_id.");

            var egress = serializer.Deserialize<EgressResponseInternalDTO>(
                "{\"broadcasting\":false,\"composite_recording\":{\"status\":\"running\"},\"individual_recording\":{\"status\":\"stopped\"},\"raw_recording\":{\"status\":\"running\"}}");
            Assert.That(egress.CompositeRecording?.Status, Is.EqualTo("running"),
                "EgressResponseInternalDTO must deserialize composite_recording.status.");
            Assert.That(egress.IndividualRecording?.Status, Is.EqualTo("stopped"),
                "EgressResponseInternalDTO must deserialize individual_recording.status.");
            Assert.That(egress.RawRecording?.Status, Is.EqualTo("running"),
                "EgressResponseInternalDTO must deserialize raw_recording.status.");
        }

        [UnityTest]
        public IEnumerator When_concurrent_recordings_run_expect_recording_stays_true_until_last_type_stops_or_fails()
            => When_concurrent_recordings_run_expect_recording_stays_true_until_last_type_stops_or_fails_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_overlapping_same_type_egresses_or_mixed_case_events_arrive_expect_recording_tracks_each_egress()
            => When_overlapping_same_type_egresses_or_mixed_case_events_arrive_expect_recording_tracks_each_egress_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_joining_mid_recording_with_egress_status_expect_active_types_hydrated()
            => When_joining_mid_recording_with_egress_status_expect_active_types_hydrated_Async().RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_hydrating_recording_true_with_non_running_egress_expect_recording_preserved_until_cleared()
            => When_hydrating_recording_true_with_non_running_egress_expect_recording_preserved_until_cleared_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_partial_or_transitional_egress_refresh_arrives_expect_tracked_recordings_preserved()
            => When_partial_or_transitional_egress_refresh_arrives_expect_tracked_recordings_preserved_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_calling_start_and_stop_recording_async_expect_only_composite_updated_optimistically()
            => When_calling_start_and_stop_recording_async_expect_only_composite_updated_optimistically_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_recording_ready_and_list_recordings_arrive_expect_recording_type_and_session_id()
            => When_recording_ready_and_list_recordings_arrive_expect_recording_type_and_session_id_Async()
                .RunAsIEnumerator();

        [Test]
        public void When_go_live_options_have_flags_expect_request_serializes_them()
        {
            var json = JsonConvert.SerializeObject(new GoLiveRequestInternalDTO
            {
                StartHls = true,
                StartRecording = true
            });

            Assert.That(json, Does.Contain("\"start_hls\":true"));
            Assert.That(json, Does.Contain("\"start_recording\":true"));
        }

        [Test]
        public void When_default_go_live_options_expect_no_flags()
        {
            var options = new GoLiveOptions();
            Assert.That(options.HasFlags, Is.False,
                "Default GoLiveOptions must match the no-arg GoLiveAsync empty body.");
        }

        [Test]
        public void When_default_join_request_serializes_expect_high_scale_hint_omitted()
        {
            var data = new JoinCallData(StreamCallType.Livestream, "call-1", true, false, false);
            var request = RtcSession.BuildJoinCallRequest(data, "amsterdam");
            var json = JsonConvert.SerializeObject(request);

            Assert.That(json, Does.Not.Contain("hint_high_scale_livestream_publisher"),
                "Default join must not send the high-scale publisher hint.");
        }

        [Test]
        public void When_join_opts_into_high_scale_hint_expect_request_includes_it()
        {
            var data = new JoinCallData(StreamCallType.Livestream, "call-1", true, false, false,
                string.Empty, null, hintHighScaleLivestreamPublisher: true);
            var request = RtcSession.BuildJoinCallRequest(data, "amsterdam");
            var json = JsonConvert.SerializeObject(request);

            Assert.That(request.HintHighScaleLivestreamPublisher, Is.True);
            Assert.That(json, Does.Contain("\"hint_high_scale_livestream_publisher\":true"));
        }

        [Test]
        public void When_stop_live_options_have_flags_expect_request_serializes_them()
        {
            var json = JsonConvert.SerializeObject(new StopLiveRequestInternalDTO
            {
                ContinueHls = true,
                ContinueRecording = true
            });

            Assert.That(json, Does.Contain("\"continue_hls\":true"));
            Assert.That(json, Does.Contain("\"continue_recording\":true"));
        }

        [Test]
        public void When_default_stop_live_options_expect_no_flags()
        {
            var options = new StopLiveOptions();
            Assert.That(options.HasFlags, Is.False,
                "Default StopLiveOptions must match the no-arg StopLiveAsync empty body.");
        }

        [Test]
        public void When_hls_started_event_applied_expect_broadcasting_and_playlist()
        {
            var call = CreateCall();
            var started = false;
            var updated = false;
            call.HLSBroadcastingStarted += () => started = true;
            call.Updated += () => updated = true;

            call.ApplyHlsBroadcastingStarted(new CallHLSBroadcastingStartedEventInternalDTO
            {
                Call = null,
                CallCid = "livestream:call-1",
                HlsPlaylistUrl = "https://example.invalid/playlist.m3u8"
            });

            Assert.That(call.Egress.Broadcasting, Is.True, "Started HLS must set broadcasting.");
            Assert.That(call.Egress.Hls.PlaylistUrl, Is.EqualTo("https://example.invalid/playlist.m3u8"),
                "Started HLS must copy the playlist URL onto egress.");
            Assert.That(updated, Is.True, "HLS start must raise Updated after state is applied.");
            Assert.That(started, Is.True, "HLS start must raise HLSBroadcastingStarted after state is applied.");
        }

        [Test]
        public void When_hls_stopped_and_failed_events_applied_expect_broadcasting_cleared()
        {
            var call = CreateCall();
            call.ApplyHlsBroadcastingStarted(new CallHLSBroadcastingStartedEventInternalDTO
            {
                Call = null,
                HlsPlaylistUrl = "https://example.invalid/playlist.m3u8"
            });

            var stopped = false;
            call.HLSBroadcastingStopped += () => stopped = true;
            call.ApplyHlsBroadcastingStopped();

            Assert.That(call.Egress.Broadcasting, Is.False, "Stopped HLS must clear broadcasting.");
            Assert.That(call.Egress.Hls.Status, Is.EqualTo(string.Empty));
            Assert.That(stopped, Is.True);

            call.ApplyHlsBroadcastingStarted(new CallHLSBroadcastingStartedEventInternalDTO
            {
                Call = null,
                HlsPlaylistUrl = "https://example.invalid/playlist.m3u8"
            });
            var failed = false;
            call.HLSBroadcastingFailed += () => failed = true;
            call.ApplyHlsBroadcastingFailed();

            Assert.That(call.Egress.Broadcasting, Is.False, "Failed HLS must clear broadcasting.");
            Assert.That(failed, Is.True);
        }

        [Test]
        public void When_call_response_updates_expect_captioning_join_ahead_and_session()
        {
            var call = CreateCall();
            ((IUpdateableFrom<CallResponseInternalDTO, StreamCall>)call).UpdateFromDto(new CallResponseInternalDTO
            {
                Cid = "livestream:call-1",
                Id = "call-1",
                Type = "livestream",
                Backstage = true,
                Captioning = true,
                Transcribing = true,
                JoinAheadTimeSeconds = 15,
                Custom = new Dictionary<string, object>(),
                Session = new CallSessionResponseInternalDTO
                {
                    Id = "session-1"
                }
            }, Substitute.For<ICache>());

            Assert.That(call.Captioning, Is.True, "Captioning must map from the call payload.");
            Assert.That(call.Transcribing, Is.True, "Transcribing must map from the call payload.");
            Assert.That(call.JoinAheadTimeSeconds, Is.EqualTo(15), "Join-ahead must map from the call payload.");
            Assert.That(call.Session, Is.Not.Null, "Session must be created from the call payload.");
            Assert.That(call.Backstage, Is.True);
        }

        [Test]
        public void When_call_update_has_empty_created_by_expect_update_completes()
        {
            var call = CreateCall();
            ((IUpdateableFrom<CallResponseInternalDTO, StreamCall>)call).UpdateFromDto(new CallResponseInternalDTO
            {
                Cid = "livestream:call-1",
                Id = "call-1",
                Type = "livestream",
                Backstage = true,
                Custom = new Dictionary<string, object>(),
                CreatedBy = new UserResponseInternalDTO
                {
                    Id = string.Empty,
                    Custom = new Dictionary<string, object>()
                }
            }, Substitute.For<ICache>());

            Assert.That(call.Backstage, Is.True,
                "A stop-live payload with an empty created_by must still update backstage.");
            Assert.That(call.CreatedBy, Is.Null,
                "An empty created_by must not replace the call creator.");
        }

        [Test]
        public void When_live_started_notified_twice_expect_one_event()
        {
            var call = CreateCall();
            var count = 0;
            call.LiveStarted += () => count++;

            call.NotifyLiveStarted();
            call.NotifyLiveStarted();

            Assert.That(count, Is.EqualTo(1), "Go-live response and call.live_started must not double-fire LiveStarted.");
        }

        [UnityTest]
        public IEnumerator When_reconnect_restores_watched_call_that_went_live_expect_updated_and_live_started_raised()
            => When_reconnect_restores_watched_call_that_went_live_expect_updated_and_live_started_raised_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_reconnect_restores_already_live_watched_call_expect_updated_without_live_started()
            => When_reconnect_restores_already_live_watched_call_expect_updated_without_live_started_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_watched_call_is_left_or_ended_expect_reconnect_does_not_refetch_it()
            => When_watched_call_is_left_or_ended_expect_reconnect_does_not_refetch_it_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_client_disconnects_and_switches_user_expect_old_watched_calls_not_refetched()
            => When_client_disconnects_and_switches_user_expect_old_watched_calls_not_refetched_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_stale_watch_restore_completes_after_new_connection_expect_response_ignored()
            => When_stale_watch_restore_completes_after_new_connection_expect_response_ignored_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_same_user_reconnects_via_connect_user_after_drop_expect_watched_calls_restored()
            => When_same_user_reconnects_via_connect_user_after_drop_expect_watched_calls_restored_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_different_user_connects_after_drop_expect_watched_calls_cleared()
            => When_different_user_connects_after_drop_expect_watched_calls_cleared_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_same_user_reconnects_after_explicit_disconnect_expect_watched_calls_not_restored()
            => When_same_user_reconnects_after_explicit_disconnect_expect_watched_calls_not_restored_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_stale_get_call_completes_after_session_switch_expect_cache_not_overwritten()
            => When_stale_get_call_completes_after_session_switch_expect_cache_not_overwritten_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_stale_get_or_create_call_completes_after_session_switch_expect_cache_not_overwritten()
            => When_stale_get_or_create_call_completes_after_session_switch_expect_cache_not_overwritten_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_stop_watching_called_on_watched_call_expect_updates_suppressed_and_reconnect_skips_it()
            => When_stop_watching_called_on_watched_call_expect_updates_suppressed_and_reconnect_skips_it_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_get_or_create_call_watched_and_stopped_expect_reconnect_behavior_follows_watch_state()
            => When_get_or_create_call_watched_and_stopped_expect_reconnect_behavior_follows_watch_state_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_stop_watching_called_while_restore_in_flight_expect_stale_restore_ignored()
            => When_stop_watching_called_while_restore_in_flight_expect_stale_restore_ignored_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_rewatched_while_old_restore_in_flight_expect_stale_restore_ignored_and_new_watch_preserved()
            => When_rewatched_while_old_restore_in_flight_expect_stale_restore_ignored_and_new_watch_preserved_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_leave_called_on_watched_non_active_call_expect_noop_and_watch_continues()
            => When_leave_called_on_watched_non_active_call_expect_noop_and_watch_continues_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_stop_watching_called_on_active_call_expect_active_call_stays_joined_and_receives_events()
            => When_stop_watching_called_on_active_call_expect_active_call_stays_joined_and_receives_events_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_query_calls_returns_calls_expect_unwatched_and_not_restored_on_reconnect()
            => When_query_calls_returns_calls_expect_unwatched_and_not_restored_on_reconnect_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_stop_watching_called_while_get_call_in_flight_expect_call_stays_stopped()
            => When_stop_watching_called_while_get_call_in_flight_expect_call_stays_stopped_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_stop_watching_called_while_get_or_create_call_in_flight_expect_call_stays_stopped()
            => When_stop_watching_called_while_get_or_create_call_in_flight_expect_call_stays_stopped_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_stop_watching_called_on_active_call_while_get_call_in_flight_expect_leave_and_reconnect_not_restored()
            => When_stop_watching_called_on_active_call_while_get_call_in_flight_expect_leave_and_reconnect_not_restored_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_stop_watching_called_on_unwatched_call_while_get_call_in_flight_expect_call_stays_stopped()
            => When_stop_watching_called_on_unwatched_call_while_get_call_in_flight_expect_call_stays_stopped_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_active_call_left_while_get_call_in_flight_expect_reconnect_not_restored()
            => When_active_call_left_while_get_call_in_flight_expect_reconnect_not_restored_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_call_ended_while_get_call_in_flight_expect_stale_response_not_restored()
            => When_call_ended_while_get_call_in_flight_expect_stale_response_not_restored_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_ended_call_refetched_after_stop_watching_expect_suppression_cleared_and_not_restored()
            => When_ended_call_refetched_after_stop_watching_expect_suppression_cleared_and_not_restored_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_get_call_started_in_call_leaving_expect_response_applied_and_watched_on_reconnect()
            => When_get_call_started_in_call_leaving_expect_response_applied_and_watched_on_reconnect_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_suppressed_call_ended_races_refetch_after_stop_watching_expect_ended_applied_and_suppression_cleared()
            => When_suppressed_call_ended_races_refetch_after_stop_watching_expect_ended_applied_and_suppression_cleared_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_stop_watching_called_on_ended_call_expect_noop_and_post_end_events_not_suppressed()
            => When_stop_watching_called_on_ended_call_expect_noop_and_post_end_events_not_suppressed_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_calls_end_or_in_flight_watch_finishes_expect_stop_watching_generation_map_pruned()
            => When_calls_end_or_in_flight_watch_finishes_expect_stop_watching_generation_map_pruned_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_call_end_learned_via_query_or_call_updated_expect_stop_watching_noop_and_not_restored()
            => When_call_end_learned_via_query_or_call_updated_expect_stop_watching_noop_and_not_restored_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_stop_watching_races_in_flight_fetch_with_normalized_response_cid_expect_watch_superseded()
            => When_stop_watching_races_in_flight_fetch_with_normalized_response_cid_expect_watch_superseded_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_call_id_reused_after_ended_call_expect_ended_at_cleared_and_watched()
            => When_call_id_reused_after_ended_call_expect_ended_at_cleared_and_watched_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_joining_with_mixed_case_call_type_expect_stop_watching_and_events_treat_call_as_joining()
            => When_joining_with_mixed_case_call_type_expect_stop_watching_and_events_treat_call_as_joining_Async()
                .RunAsIEnumerator();

        [Test]
        public void When_join_ahead_viewer_receives_backstage_call_updated_expect_viewer_stays_joined()
        {
            using var harness = new LivestreamClientHarness();
            var call = harness.CreateCachedCall("livestream", "call-ja", backstage: true);
            harness.RtcSession.ActiveCall = call;
            harness.RtcSession.CallState = CallingState.Joined;

            harness.EnqueueCallUpdatedEvent("livestream", "call-ja", backstage: true,
                new Dictionary<string, object> { ["title"] = "Updated before live" });
            harness.Client.Update();

            Assert.That(harness.RtcSession.CallState, Is.EqualTo(CallingState.Joined),
                "A backstage call.updated while the call was already backstage must not eject a join-ahead viewer.");
            Assert.That(harness.Client.ActiveCall, Is.SameAs(call),
                "Join-ahead viewer must keep ActiveCall after a backstage metadata update.");
        }

        [Test]
        public void When_live_viewer_without_backstage_permission_receives_backstage_call_updated_expect_viewer_leaves()
        {
            using var harness = new LivestreamClientHarness();
            var call = harness.CreateCachedCall("livestream", "call-live", backstage: false);
            harness.RtcSession.ActiveCall = call;
            harness.RtcSession.CallState = CallingState.Joined;

            var events = new List<string>();
            IStreamCall activeDuringLeaving = null;
            IStreamCall activeDuringLeft = call;
            CallLeaveReason? observedReason = null;
            var endedRaised = false;

            call.Ended += () => endedRaised = true;
            harness.Client.CallLeaving += _ =>
            {
                events.Add("leaving");
                activeDuringLeaving = harness.Client.ActiveCall;
            };
            harness.Client.CallLeft += (_, reason) =>
            {
                events.Add("left");
                activeDuringLeft = harness.Client.ActiveCall;
                observedReason = reason;
            };

            harness.EnqueueCallUpdatedEvent("livestream", "call-live", backstage: true);
            harness.Client.Update();

            Assert.That(harness.RtcSession.CallState, Is.EqualTo(CallingState.Left),
                "A live-to-backstage call.updated must leave a viewer without JoinBackstage.");
            Assert.That(harness.Client.ActiveCall, Is.Null,
                "ActiveCall must be cleared after a viewer leaves on live-to-backstage.");
            Assert.That(events, Is.EqualTo(new[] { "leaving", "left" }),
                "CallLeaving must fire before CallLeft on backstage ejection.");
            Assert.That(activeDuringLeaving, Is.SameAs(call),
                "ActiveCall must still be set during CallLeaving.");
            Assert.That(activeDuringLeft, Is.Null,
                "ActiveCall must already be null before CallLeft fires.");
            Assert.That(observedReason, Is.EqualTo(CallLeaveReason.BackstageAccessLost),
                "Backstage viewer ejection must report CallLeaveReason.BackstageAccessLost.");
            Assert.That(call.EndedAt, Is.Null,
                "Backstage viewer ejection must not set EndedAt on the durable call.");
            Assert.That(endedRaised, Is.False,
                "Backstage viewer ejection must not synthesize IStreamCall.Ended.");
        }

        [Test]
        public void When_host_with_backstage_permission_receives_backstage_call_updated_expect_host_stays_joined()
        {
            using var harness = new LivestreamClientHarness();
            var call = harness.ApplyJoinCallResponse(
                "livestream",
                "call-live-host",
                backstage: false,
                ownCapabilities: new List<OwnCapabilityInternalEnumDTO>
                {
                    OwnCapabilityInternalEnumDTO.Join_Backstage
                });
            harness.RtcSession.ActiveCall = call;
            harness.RtcSession.CallState = CallingState.Joined;

            var leftCount = 0;
            var endedRaised = false;
            call.Ended += () => endedRaised = true;
            harness.Client.CallLeft += (_, _) => leftCount++;

            harness.EnqueueCallUpdatedEvent("livestream", "call-live-host", backstage: true);
            harness.Client.Update();

            Assert.That(harness.RtcSession.CallState, Is.EqualTo(CallingState.Joined),
                "A host with JoinBackstage must remain joined when the call transitions to backstage.");
            Assert.That(harness.Client.ActiveCall, Is.SameAs(call),
                "Host ActiveCall must remain intact after live-to-backstage transition.");
            Assert.That(call.Backstage, Is.True,
                "Call Backstage state must still update to true for the host.");
            Assert.That(leftCount, Is.EqualTo(0),
                "Host with JoinBackstage must not receive CallLeft on live-to-backstage transition.");
            Assert.That(call.EndedAt, Is.Null,
                "Live-to-backstage transition must not mark the durable call ended.");
            Assert.That(endedRaised, Is.False,
                "Live-to-backstage transition must not synthesize IStreamCall.Ended.");
        }

        [UnityTest]
        public IEnumerator When_stop_live_async_transitions_to_backstage_expect_viewer_leaves_with_backstage_access_lost_and_host_stays()
            => When_stop_live_async_transitions_to_backstage_expect_viewer_leaves_with_backstage_access_lost_and_host_stays_Async()
                .RunAsIEnumerator();

        private async Task When_stop_live_async_transitions_to_backstage_expect_viewer_leaves_with_backstage_access_lost_and_host_stays_Async()
        {
            // Viewer without JoinBackstage leaves with BackstageAccessLost; durable call stays open.
            using (var harness = new LivestreamClientHarness())
            {
                await harness.ConnectUserAsync("viewer-1", "conn-1");
                var call = harness.ApplyJoinCallResponse("livestream", "call-stop-live-viewer", backstage: false);
                harness.RtcSession.ActiveCall = call;
                harness.RtcSession.CallState = CallingState.Joined;

                CallLeaveReason? observedReason = null;
                var endedRaised = false;
                call.Ended += () => endedRaised = true;
                harness.Client.CallLeft += (_, reason) => observedReason = reason;

                await call.StopLiveAsync();

                Assert.That(harness.RtcSession.CallState, Is.EqualTo(CallingState.Left),
                    "StopLiveAsync returning backstage=true must leave a local user without JoinBackstage.");
                Assert.That(harness.Client.ActiveCall, Is.Null,
                    "ActiveCall must be cleared after StopLiveAsync backstage ejection.");
                Assert.That(observedReason, Is.EqualTo(CallLeaveReason.BackstageAccessLost),
                    "StopLiveAsync backstage ejection must report CallLeaveReason.BackstageAccessLost.");
                Assert.That(call.EndedAt, Is.Null,
                    "StopLiveAsync must not set EndedAt on the durable call.");
                Assert.That(endedRaised, Is.False,
                    "StopLiveAsync must not synthesize IStreamCall.Ended.");
            }

            // Host with JoinBackstage stays joined; durable call stays open.
            using (var harness = new LivestreamClientHarness())
            {
                await harness.ConnectUserAsync("host-1", "conn-2");
                var call = harness.ApplyJoinCallResponse(
                    "livestream",
                    "call-stop-live-host",
                    backstage: false,
                    ownCapabilities: new List<OwnCapabilityInternalEnumDTO>
                    {
                        OwnCapabilityInternalEnumDTO.Join_Backstage
                    });
                harness.RtcSession.ActiveCall = call;
                harness.RtcSession.CallState = CallingState.Joined;

                var leftCount = 0;
                var endedRaised = false;
                call.Ended += () => endedRaised = true;
                harness.Client.CallLeft += (_, _) => leftCount++;

                await call.StopLiveAsync();

                Assert.That(harness.RtcSession.CallState, Is.EqualTo(CallingState.Joined),
                    "StopLiveAsync must keep a host with JoinBackstage joined.");
                Assert.That(harness.Client.ActiveCall, Is.SameAs(call),
                    "Host ActiveCall must remain set after StopLiveAsync.");
                Assert.That(leftCount, Is.EqualTo(0),
                    "Host with JoinBackstage must not receive CallLeft after StopLiveAsync.");
                Assert.That(call.Backstage, Is.True,
                    "StopLiveAsync must update Backstage to true.");
                Assert.That(call.EndedAt, Is.Null,
                    "StopLiveAsync must not set EndedAt on the durable call.");
                Assert.That(endedRaised, Is.False,
                    "StopLiveAsync must not synthesize IStreamCall.Ended.");
            }
        }

        [Test]
        public void When_call_session_ended_event_arrives_expect_ended_at_unset_and_backstage_viewer_leaves_with_backstage_access_lost()
        {
            var sessionEndedAt = new DateTimeOffset(2026, 12, 31, 14, 0, 0, TimeSpan.Zero);

            // 1. Viewer without JoinBackstage on a call that is now backstage leaves with BackstageAccessLost; call stays open.
            using (var harness = new LivestreamClientHarness())
            {
                var call = harness.CreateCachedCall("livestream", "call-session-ended-viewer", backstage: false);
                harness.RtcSession.ActiveCall = call;
                harness.RtcSession.CallState = CallingState.Joined;

                var leftReasons = new List<CallLeaveReason>();
                var endedRaised = false;
                IStreamCall activeDuringLeft = call;
                call.Ended += () => endedRaised = true;
                harness.Client.CallLeft += (_, reason) =>
                {
                    activeDuringLeft = harness.Client.ActiveCall;
                    leftReasons.Add(reason);
                };

                harness.EnqueueCallSessionEndedEvent("livestream", "call-session-ended-viewer",
                    backstage: true, callEndedAt: null, sessionEndedAt: sessionEndedAt);
                harness.Client.Update();

                Assert.That(leftReasons, Is.EqualTo(new[] { CallLeaveReason.BackstageAccessLost }),
                    "call.session_ended with backstage=true must leave a viewer without JoinBackstage using BackstageAccessLost.");
                Assert.That(activeDuringLeft, Is.Null,
                    "ActiveCall must be cleared before CallLeft fires on session-ended backstage ejection.");
                Assert.That(call.EndedAt, Is.Null,
                    "call.session_ended must not set call.EndedAt on an open durable call.");
                Assert.That(endedRaised, Is.False,
                    "call.session_ended must not synthesize IStreamCall.Ended.");
                Assert.That(call.Session?.EndedAt, Is.EqualTo(sessionEndedAt),
                    "call.session_ended must still update call.Session.EndedAt.");
            }

            // 2. Host with JoinBackstage on a backstage call stays joined and call remains open.
            using (var harness = new LivestreamClientHarness())
            {
                var call = harness.ApplyJoinCallResponse(
                    "livestream",
                    "call-session-ended-host",
                    backstage: false,
                    ownCapabilities: new List<OwnCapabilityInternalEnumDTO>
                    {
                        OwnCapabilityInternalEnumDTO.Join_Backstage
                    });
                harness.RtcSession.ActiveCall = call;
                harness.RtcSession.CallState = CallingState.Joined;

                var leftCount = 0;
                var endedRaised = false;
                call.Ended += () => endedRaised = true;
                harness.Client.CallLeft += (_, _) => leftCount++;

                harness.EnqueueCallSessionEndedEvent("livestream", "call-session-ended-host",
                    backstage: true, callEndedAt: null, sessionEndedAt: sessionEndedAt);
                harness.Client.Update();

                Assert.That(harness.RtcSession.CallState, Is.EqualTo(CallingState.Joined),
                    "Host with JoinBackstage must stay joined on coordinator call.session_ended.");
                Assert.That(harness.Client.ActiveCall, Is.SameAs(call),
                    "Host ActiveCall must remain set on coordinator call.session_ended.");
                Assert.That(leftCount, Is.EqualTo(0),
                    "Host with JoinBackstage must not receive CallLeft on coordinator call.session_ended.");
                Assert.That(call.EndedAt, Is.Null,
                    "call.session_ended must not set call.EndedAt for the host.");
                Assert.That(endedRaised, Is.False,
                    "call.session_ended must not synthesize IStreamCall.Ended for the host.");
            }

            // 3. Open non-backstage call receiving call.session_ended does not set EndedAt or fire Ended.
            using (var harness = new LivestreamClientHarness())
            {
                var call = harness.CreateCachedCall("default", "call-session-ended-open", backstage: false);
                harness.RtcSession.ActiveCall = call;
                harness.RtcSession.CallState = CallingState.Joined;

                var endedRaised = false;
                call.Ended += () => endedRaised = true;

                harness.EnqueueCallSessionEndedEvent("default", "call-session-ended-open",
                    backstage: false, callEndedAt: null, sessionEndedAt: sessionEndedAt);
                harness.Client.Update();

                Assert.That(call.EndedAt, Is.Null,
                    "call.session_ended on a non-backstage open call must leave call.EndedAt null.");
                Assert.That(endedRaised, Is.False,
                    "call.session_ended on a non-backstage open call must not synthesize IStreamCall.Ended.");
                Assert.That(call.Session?.EndedAt, Is.EqualTo(sessionEndedAt),
                    "call.session_ended must still apply call.Session.EndedAt.");
            }
        }

        [Test]
        public void When_watched_call_participant_events_arrive_during_active_call_expect_active_sfu_subscriptions_unchanged()
        {
            using var harness = new LivestreamClientHarness();
            var activeCall = harness.CreateCachedCall("livestream", "call-active", backstage: false);
            var watchedCall = harness.CreateCachedCall("livestream", "call-watched", backstage: true);
            harness.RtcSession.ActiveCall = activeCall;
            harness.RtcSession.CallState = CallingState.Joined;

            harness.EnqueueParticipantJoinedEvent("livestream", "call-watched", "watched-session-1", "viewer-b");
            harness.Client.Update();

            Assert.That(watchedCall.ParticipantCount.Total, Is.EqualTo(1),
                "Watched call must still update its own participant count.");
            Assert.That(harness.HasIncomingVideoSubscriptionState("watched-session-1"), Is.False,
                "Watched call participant join must not pollute the active call's video subscription state.");
            Assert.That(harness.GetIncomingAudioRequestedKeys(), Does.Not.Contain("watched-session-1"),
                "Watched call participant join must not pollute the active call's audio subscription map.");
            Assert.That(harness.GetTrackSubscriptionGeneration(), Is.EqualTo(0),
                "Watched call participant join must not queue a subscription request on the active call.");

            harness.EnqueueParticipantLeftEvent("livestream", "call-watched", "watched-session-1", "viewer-b");
            harness.Client.Update();

            Assert.That(watchedCall.ParticipantCount.Total, Is.EqualTo(0),
                "Watched call must still decrement its own participant count.");
            Assert.That(harness.GetTrackSubscriptionGeneration(), Is.EqualTo(0),
                "Watched call participant leave must not queue a SubscribeToTracks request on the active call.");
        }

        private async Task When_reconnect_restores_watched_call_that_went_live_expect_updated_and_live_started_raised_Async()
        {
            using var harness = new LivestreamClientHarness();
            await harness.ConnectUserAsync("viewer-1", "conn-1");

            harness.SetGetCallResponse("livestream", "call-1", backstage: true);
            var watched = await harness.Client.GetCallAsync(StreamCallType.Livestream, "call-1");
            Assert.That(watched.Backstage, Is.True);

            var updatedCount = 0;
            var liveStartedCount = 0;
            var liveStartedSawNotBackstage = false;
            watched.Updated += () => updatedCount++;
            watched.LiveStarted += () =>
            {
                liveStartedSawNotBackstage = !watched.Backstage;
                liveStartedCount++;
            };

            harness.SetGetCallResponse("livestream", "call-1", backstage: false);
            harness.ReconnectCoordinator("conn-2");
            await Task.Yield();

            Assert.That(watched.Backstage, Is.False,
                "Reconnect watch restore must update Backstage from the server response.");
            Assert.That(updatedCount, Is.EqualTo(1),
                "Reconnect watch restore must raise Updated once.");
            Assert.That(liveStartedCount, Is.EqualTo(1),
                "Reconnect watch restore must raise LiveStarted when Backstage transitions to false.");
            Assert.That(liveStartedSawNotBackstage, Is.True,
                "LiveStarted must fire after Backstage is already false.");

            // A subsequent call.live_started must not double-fire LiveStarted.
            harness.EnqueueLiveStartedEvent("livestream", "call-1");
            harness.Client.Update();
            Assert.That(liveStartedCount, Is.EqualTo(1),
                "A late call.live_started after reconnect restore must not double-fire LiveStarted.");
        }

        private async Task When_reconnect_restores_already_live_watched_call_expect_updated_without_live_started_Async()
        {
            using var harness = new LivestreamClientHarness();
            await harness.ConnectUserAsync("viewer-1", "conn-1");

            harness.SetGetCallResponse("default", "call-already-live", backstage: false);
            var watched = await harness.Client.GetCallAsync(StreamCallType.Default, "call-already-live");
            Assert.That(watched.Backstage, Is.False);

            var updatedCount = 0;
            var liveStartedCount = 0;
            watched.Updated += () => updatedCount++;
            watched.LiveStarted += () => liveStartedCount++;

            harness.ReconnectCoordinator("conn-2");
            await Task.Yield();

            Assert.That(updatedCount, Is.EqualTo(1),
                "Reconnect watch restore must raise Updated for refreshed state.");
            Assert.That(liveStartedCount, Is.EqualTo(0),
                "Reconnect watch restore must not raise LiveStarted for a call that was not in backstage.");
        }

        private async Task When_watched_call_is_left_or_ended_expect_reconnect_does_not_refetch_it_Async()
        {
            using var harness = new LivestreamClientHarness();
            await harness.ConnectUserAsync("viewer-1", "conn-1");

            harness.SetGetCallResponse("livestream", "call-left", backstage: true);
            harness.SetGetCallResponse("livestream", "call-ended", backstage: true);
            harness.SetGetCallResponse("livestream", "call-still-watched", backstage: true);

            var callToLeave = (StreamCall)await harness.Client.GetCallAsync(StreamCallType.Livestream, "call-left");
            await harness.Client.GetCallAsync(StreamCallType.Livestream, "call-ended");
            await harness.Client.GetCallAsync(StreamCallType.Livestream, "call-still-watched");

            // Leave call-left.
            harness.RtcSession.ActiveCall = callToLeave;
            harness.RtcSession.CallState = CallingState.Joined;
            await callToLeave.LeaveAsync();

            // End call-ended via coordinator event.
            harness.EnqueueCallEndedEvent("livestream", "call-ended", DateTimeOffset.UtcNow);
            harness.Client.Update();

            harness.RequestedGetCallIds.Clear();
            harness.ReconnectCoordinator("conn-2");
            await Task.Yield();

            Assert.That(harness.RequestedGetCallIds, Is.EqualTo(new[] { "call-still-watched" }),
                "Reconnect must only re-fetch watched calls that have neither been left nor ended.");
        }

        private async Task When_client_disconnects_and_switches_user_expect_old_watched_calls_not_refetched_Async()
        {
            using var harness = new LivestreamClientHarness();
            await harness.ConnectUserAsync("viewer-1", "conn-1");

            harness.SetGetCallResponse("livestream", "call-user-1", backstage: true);
            await harness.Client.GetCallAsync(StreamCallType.Livestream, "call-user-1");

            await harness.Client.DisconnectAsync();
            harness.RequestedGetCallIds.Clear();

            await harness.ConnectUserAsync("viewer-2", "conn-2");
            harness.ReconnectCoordinator("conn-3");
            await Task.Yield();

            Assert.That(harness.RequestedGetCallIds, Is.Empty,
                "Explicit disconnect and user switch must clear watched calls so old calls are never re-fetched.");
        }

        private async Task When_stale_watch_restore_completes_after_new_connection_expect_response_ignored_Async()
        {
            using var harness = new LivestreamClientHarness();
            await harness.ConnectUserAsync("viewer-1", "conn-1");

            harness.SetGetCallResponse("livestream", "call-stale", backstage: true);
            var watched = await harness.Client.GetCallAsync(StreamCallType.Livestream, "call-stale");
            Assert.That(watched.Backstage, Is.True);

            var updatedCount = 0;
            var liveStartedCount = 0;
            watched.Updated += () => updatedCount++;
            watched.LiveStarted += () => liveStartedCount++;

            var staleResponseTcs = new TaskCompletionSource<HttpResponse>();
            harness.NextGetCallTask = staleResponseTcs.Task;
            harness.ReconnectCoordinator("conn-2");

            // Disconnect before the first restore response completes.
            await harness.Client.DisconnectAsync();

            // Now complete the stale restore with backstage: false.
            staleResponseTcs.SetResult(harness.CreateGetCallHttpResponse("livestream", "call-stale", backstage: false));
            await Task.Yield();

            Assert.That(watched.Backstage, Is.True,
                "A stale watch restore completing after disconnect must not overwrite call state.");
            Assert.That(updatedCount, Is.EqualTo(0),
                "A stale watch restore must not raise Updated.");
            Assert.That(liveStartedCount, Is.EqualTo(0),
                "A stale watch restore must not raise LiveStarted.");
        }

        private async Task When_same_user_reconnects_via_connect_user_after_drop_expect_watched_calls_restored_Async()
        {
            using var harness = new LivestreamClientHarness();
            await harness.ConnectUserAsync("viewer-1", "conn-1");

            harness.SetGetCallResponse("livestream", "call-same-user", backstage: true);
            var watched = await harness.Client.GetCallAsync(StreamCallType.Livestream, "call-same-user");
            Assert.That(watched.Backstage, Is.True);

            var updatedCount = 0;
            var liveStartedCount = 0;
            watched.Updated += () => updatedCount++;
            watched.LiveStarted += () => liveStartedCount++;

            harness.SimulateCoordinatorDropIntoWaitToReconnect();
            Assert.That(((IInternalStreamVideoClient)harness.Client).InternalLowLevelClient.ConnectionState,
                Is.EqualTo(ConnectionState.WaitToReconnect),
                "An unexpected drop must enter WaitToReconnect before caller-initiated reconnect.");

            harness.RequestedGetCallIds.Clear();
            harness.SetGetCallResponse("livestream", "call-same-user", backstage: false);
            await harness.ConnectUserAsync("viewer-1", "conn-2");
            await Task.Yield();

            Assert.That(harness.RequestedGetCallIds, Is.EqualTo(new[] { "call-same-user" }),
                "Same-user ConnectUserAsync during WaitToReconnect must preserve and restore watched calls.");
            Assert.That(watched.Backstage, Is.False,
                "Restored watch after same-user ConnectUserAsync must apply the live state.");
            Assert.That(updatedCount, Is.EqualTo(1),
                "Restored watch after same-user ConnectUserAsync must raise Updated.");
            Assert.That(liveStartedCount, Is.EqualTo(1),
                "Restored watch after same-user ConnectUserAsync must raise LiveStarted.");
        }

        private async Task When_different_user_connects_after_drop_expect_watched_calls_cleared_Async()
        {
            using var harness = new LivestreamClientHarness();
            await harness.ConnectUserAsync("viewer-1", "conn-1");

            harness.SetGetCallResponse("livestream", "call-old-user", backstage: true);
            await harness.Client.GetCallAsync(StreamCallType.Livestream, "call-old-user");

            harness.SimulateCoordinatorDropIntoWaitToReconnect();
            harness.RequestedGetCallIds.Clear();

            await harness.ConnectUserAsync("viewer-2", "conn-2");
            await Task.Yield();

            Assert.That(harness.RequestedGetCallIds, Is.Empty,
                "Connecting a different user after a drop must clear the previous user's watched calls.");
        }

        private async Task When_same_user_reconnects_after_explicit_disconnect_expect_watched_calls_not_restored_Async()
        {
            using var harness = new LivestreamClientHarness();
            await harness.ConnectUserAsync("viewer-1", "conn-1");

            harness.SetGetCallResponse("livestream", "call-after-disconnect", backstage: true);
            await harness.Client.GetCallAsync(StreamCallType.Livestream, "call-after-disconnect");

            await harness.Client.DisconnectAsync();
            harness.RequestedGetCallIds.Clear();

            await harness.ConnectUserAsync("viewer-1", "conn-2");
            await Task.Yield();

            Assert.That(harness.RequestedGetCallIds, Is.Empty,
                "Explicit DisconnectAsync must clear watched calls even when the same user reconnects later.");
        }

        private async Task When_stale_get_call_completes_after_session_switch_expect_cache_not_overwritten_Async()
        {
            using var harness = new LivestreamClientHarness();
            await harness.ConnectUserAsync("host-1", "conn-1");

            var staleResponseTcs = new TaskCompletionSource<HttpResponse>();
            harness.NextGetCallTask = staleResponseTcs.Task;
            var staleGetTask = harness.Client.GetCallAsync(StreamCallType.Livestream, "call-shared");

            await harness.Client.DisconnectAsync();
            await harness.ConnectUserAsync("viewer-2", "conn-2");

            harness.SetGetCallResponse("livestream", "call-shared", backstage: true);
            var currentCall = await harness.Client.GetCallAsync(StreamCallType.Livestream, "call-shared");
            Assert.That(currentCall.Backstage, Is.True);
            Assert.That(currentCall.HasPermissions(OwnCapability.JoinBackstage), Is.False);

            staleResponseTcs.SetResult(harness.CreateGetCallHttpResponse(
                "livestream", "call-shared", backstage: false,
                new List<OwnCapabilityInternalEnumDTO> { OwnCapabilityInternalEnumDTO.Join_Backstage }));
            OperationCanceledException staleException = null;
            try
            {
                await staleGetTask;
            }
            catch (OperationCanceledException ex)
            {
                staleException = ex;
            }

            Assert.That(staleException, Is.Not.Null,
                "A stale GetCallAsync completing after disconnect/user switch must throw OperationCanceledException.");
            Assert.That(currentCall.Backstage, Is.True,
                "A stale GetCallAsync response must not overwrite the next session's cached Backstage state.");
            Assert.That(currentCall.HasPermissions(OwnCapability.JoinBackstage), Is.False,
                "A stale GetCallAsync response must not overwrite the next session's cached capabilities.");
        }

        private async Task When_stale_get_or_create_call_completes_after_session_switch_expect_cache_not_overwritten_Async()
        {
            using var harness = new LivestreamClientHarness();
            await harness.ConnectUserAsync("host-1", "conn-1");

            var staleResponseTcs = new TaskCompletionSource<HttpResponse>();
            harness.NextGetCallTask = staleResponseTcs.Task;
            var staleGetOrCreateTask = harness.Client.GetOrCreateCallAsync(StreamCallType.Livestream, "call-shared-create");

            await harness.Client.DisconnectAsync();
            await harness.ConnectUserAsync("viewer-2", "conn-2");

            harness.SetGetCallResponse("livestream", "call-shared-create", backstage: true);
            var currentCall = await harness.Client.GetCallAsync(StreamCallType.Livestream, "call-shared-create");
            Assert.That(currentCall.Backstage, Is.True);
            Assert.That(currentCall.HasPermissions(OwnCapability.JoinBackstage), Is.False);

            staleResponseTcs.SetResult(harness.CreateGetOrCreateCallHttpResponse(
                "livestream", "call-shared-create", backstage: false,
                new List<OwnCapabilityInternalEnumDTO> { OwnCapabilityInternalEnumDTO.Join_Backstage }));
            OperationCanceledException staleException = null;
            try
            {
                await staleGetOrCreateTask;
            }
            catch (OperationCanceledException ex)
            {
                staleException = ex;
            }

            Assert.That(staleException, Is.Not.Null,
                "A stale GetOrCreateCallAsync completing after disconnect/user switch must throw OperationCanceledException.");
            Assert.That(currentCall.Backstage, Is.True,
                "A stale GetOrCreateCallAsync response must not overwrite the next session's cached Backstage state.");
            Assert.That(currentCall.HasPermissions(OwnCapability.JoinBackstage), Is.False,
                "A stale GetOrCreateCallAsync response must not overwrite the next session's cached capabilities.");
        }

        private async Task When_stop_watching_called_on_watched_call_expect_updates_suppressed_and_reconnect_skips_it_Async()
        {
            using var harness = new LivestreamClientHarness();
            await harness.ConnectUserAsync("viewer-1", "conn-1");

            harness.SetGetCallResponse("livestream", "call-stop", backstage: true);
            harness.SetGetCallResponse("livestream", "call-keep", backstage: true);

            var callStop = await harness.Client.GetCallAsync(StreamCallType.Livestream, "call-stop");
            await harness.Client.GetCallAsync(StreamCallType.Livestream, "call-keep");

            harness.EnqueueParticipantJoinedEvent("livestream", "call-stop", "sess-1", "host-1");
            harness.Client.Update();
            Assert.That(callStop.ParticipantCount.Total, Is.EqualTo(1),
                "Watched call must receive coordinator updates before StopWatching.");

            var updatedCount = 0;
            var liveStartedCount = 0;
            var reactionCount = 0;
            var customEventCount = 0;
            var endedCount = 0;
            var recordingReadyCount = 0;
            callStop.Updated += () => updatedCount++;
            callStop.LiveStarted += () => liveStartedCount++;
            callStop.ReactionAdded += _ => reactionCount++;
            callStop.CustomEventReceived += _ => customEventCount++;
            callStop.Ended += () => endedCount++;
            callStop.RecordingReady += _ => recordingReadyCount++;

            callStop.StopWatching();
            callStop.StopWatching(); // Idempotent no-op.

            harness.EnqueueCallUpdatedEvent("livestream", "call-stop", backstage: false);
            harness.EnqueueLiveStartedEvent("livestream", "call-stop");
            harness.EnqueueParticipantJoinedEvent("livestream", "call-stop", "sess-2", "host-2");
            harness.EnqueueReactionEvent("livestream", "call-stop", "like");
            harness.EnqueueCustomEvent("livestream", "call-stop", new Dictionary<string, object> { ["k"] = "v" });
            harness.EnqueueCallEndedEvent("livestream", "call-stop", DateTimeOffset.UtcNow);
            harness.EnqueueRecordingReadyEvent("livestream", "call-stop");
            harness.Client.Update();

            Assert.That(callStop.Backstage, Is.True,
                "StopWatching must suppress call.updated state mutations on the current connection.");
            Assert.That(callStop.ParticipantCount.Total, Is.EqualTo(1),
                "StopWatching must suppress coordinator participant updates on the current connection.");
            Assert.That(callStop.EndedAt, Is.Null,
                "StopWatching must suppress call.ended state mutations on the current connection.");
            Assert.That(updatedCount, Is.EqualTo(0), "StopWatching must suppress Updated events.");
            Assert.That(liveStartedCount, Is.EqualTo(0), "StopWatching must suppress LiveStarted events.");
            Assert.That(reactionCount, Is.EqualTo(0), "StopWatching must suppress ReactionAdded events.");
            Assert.That(customEventCount, Is.EqualTo(0), "StopWatching must suppress CustomEventReceived events.");
            Assert.That(endedCount, Is.EqualTo(0), "StopWatching must suppress Ended events.");
            Assert.That(recordingReadyCount, Is.EqualTo(0),
                "StopWatching must keep suppressing post-end coordinator events such as call.recording_ready on the current connection.");

            harness.RequestedGetCallIds.Clear();
            harness.ReconnectCoordinator("conn-2");
            await Task.Yield();

            Assert.That(harness.RequestedGetCallIds, Is.EqualTo(new[] { "call-keep" }),
                "Reconnect must skip calls after StopWatching while restoring remaining watched calls.");
        }

        private async Task When_get_or_create_call_watched_and_stopped_expect_reconnect_behavior_follows_watch_state_Async()
        {
            using var harness = new LivestreamClientHarness();
            await harness.ConnectUserAsync("viewer-1", "conn-1");

            harness.SetGetCallResponse("livestream", "call-created", backstage: true);
            var call = await harness.Client.GetOrCreateCallAsync(StreamCallType.Livestream, "call-created");

            harness.RequestedGetCallIds.Clear();
            harness.ReconnectCoordinator("conn-2");
            await Task.Yield();

            Assert.That(harness.RequestedGetCallIds, Is.EqualTo(new[] { "call-created" }),
                "GetOrCreateCallAsync must register the call for watched-call reconnect restoration.");

            call.StopWatching();
            harness.RequestedGetCallIds.Clear();
            harness.ReconnectCoordinator("conn-3");
            await Task.Yield();

            Assert.That(harness.RequestedGetCallIds, Is.Empty,
                "StopWatching must prevent a GetOrCreateCallAsync call from being restored after reconnect.");
        }

        private async Task When_stop_watching_called_while_restore_in_flight_expect_stale_restore_ignored_Async()
        {
            using var harness = new LivestreamClientHarness();
            await harness.ConnectUserAsync("viewer-1", "conn-1");

            harness.SetGetCallResponse("livestream", "call-inflight", backstage: true);
            var watched = await harness.Client.GetCallAsync(StreamCallType.Livestream, "call-inflight");
            Assert.That(watched.Backstage, Is.True);

            var updatedCount = 0;
            var liveStartedCount = 0;
            watched.Updated += () => updatedCount++;
            watched.LiveStarted += () => liveStartedCount++;

            var pendingRestore = new TaskCompletionSource<HttpResponse>();
            harness.NextGetCallTask = pendingRestore.Task;
            harness.ReconnectCoordinator("conn-2");

            watched.StopWatching();

            pendingRestore.SetResult(harness.CreateGetCallHttpResponse("livestream", "call-inflight", backstage: false));
            await Task.Yield();

            Assert.That(watched.Backstage, Is.True,
                "A restore response completing after StopWatching must not overwrite call state.");
            Assert.That(updatedCount, Is.EqualTo(0),
                "A restore response completing after StopWatching must not raise Updated.");
            Assert.That(liveStartedCount, Is.EqualTo(0),
                "A restore response completing after StopWatching must not raise LiveStarted.");
        }

        private async Task When_rewatched_while_old_restore_in_flight_expect_stale_restore_ignored_and_new_watch_preserved_Async()
        {
            using var harness = new LivestreamClientHarness();
            await harness.ConnectUserAsync("viewer-1", "conn-1");

            harness.SetGetCallResponse("livestream", "call-rewatch", backstage: true);
            var watched = await harness.Client.GetCallAsync(StreamCallType.Livestream, "call-rewatch");
            Assert.That(watched.Backstage, Is.True);

            var updatedCount = 0;
            var liveStartedCount = 0;
            watched.Updated += () => updatedCount++;
            watched.LiveStarted += () => liveStartedCount++;

            var staleRestore = new TaskCompletionSource<HttpResponse>();
            harness.NextGetCallTask = staleRestore.Task;
            harness.ReconnectCoordinator("conn-2");

            watched.StopWatching();
            harness.SetGetCallResponse("livestream", "call-rewatch", backstage: true);
            var rewatched = await harness.Client.GetCallAsync(StreamCallType.Livestream, "call-rewatch");
            Assert.That(rewatched, Is.SameAs(watched),
                "Re-watching the same call in the same session should return the cached call handle.");

            staleRestore.SetResult(harness.CreateGetCallHttpResponse("livestream", "call-rewatch", backstage: false));
            await Task.Yield();

            Assert.That(watched.Backstage, Is.True,
                "An older in-flight restore must not overwrite state after StopWatching and re-watching.");
            Assert.That(updatedCount, Is.EqualTo(0),
                "An older in-flight restore must not raise Updated after re-watching.");
            Assert.That(liveStartedCount, Is.EqualTo(0),
                "An older in-flight restore must not raise LiveStarted after re-watching.");

            harness.EnqueueCallUpdatedEvent("livestream", "call-rewatch", backstage: false);
            harness.Client.Update();
            Assert.That(watched.Backstage, Is.False,
                "Re-watching via GetCallAsync must resume coordinator event delivery.");
            Assert.That(updatedCount, Is.EqualTo(1),
                "Re-watched call must raise Updated for new coordinator events.");

            harness.RequestedGetCallIds.Clear();
            harness.ReconnectCoordinator("conn-3");
            await Task.Yield();

            Assert.That(harness.RequestedGetCallIds, Is.EqualTo(new[] { "call-rewatch" }),
                "Re-watched call must be restored again on subsequent coordinator reconnects.");
        }

        private async Task When_leave_called_on_watched_non_active_call_expect_noop_and_watch_continues_Async()
        {
            using var harness = new LivestreamClientHarness();
            await harness.ConnectUserAsync("viewer-1", "conn-1");

            harness.SetGetCallResponse("livestream", "call-watched-only", backstage: true);
            var watched = await harness.Client.GetCallAsync(StreamCallType.Livestream, "call-watched-only");

            var callLeavingCount = 0;
            var callLeftCount = 0;
            var updatedCount = 0;
            harness.Client.CallLeaving += _ => callLeavingCount++;
            harness.Client.CallLeft += (_, _) => callLeftCount++;
            watched.Updated += () => updatedCount++;

            await watched.LeaveAsync();

            Assert.That(callLeavingCount, Is.EqualTo(0),
                "LeaveAsync on a watched, non-active call must not raise CallLeaving.");
            Assert.That(callLeftCount, Is.EqualTo(0),
                "LeaveAsync on a watched, non-active call must not raise CallLeft.");

            harness.EnqueueCallUpdatedEvent("livestream", "call-watched-only", backstage: false);
            harness.Client.Update();
            Assert.That(watched.Backstage, Is.False,
                "LeaveAsync on a watched, non-active call must remain a no-op and keep watching.");
            Assert.That(updatedCount, Is.EqualTo(1),
                "Watched, non-active call must still raise Updated after a no-op LeaveAsync.");

            harness.RequestedGetCallIds.Clear();
            harness.ReconnectCoordinator("conn-2");
            await Task.Yield();

            Assert.That(harness.RequestedGetCallIds, Is.EqualTo(new[] { "call-watched-only" }),
                "LeaveAsync on a watched, non-active call must not remove it from reconnect restore.");
        }

        private async Task When_stop_watching_called_on_active_call_expect_active_call_stays_joined_and_receives_events_Async()
        {
            using var harness = new LivestreamClientHarness();
            await harness.ConnectUserAsync("host-1", "conn-1");

            harness.SetGetCallResponse("livestream", "call-active", backstage: true);
            var call = (StreamCall)await harness.Client.GetCallAsync(StreamCallType.Livestream, "call-active");
            harness.RtcSession.ActiveCall = call;
            harness.RtcSession.CallState = CallingState.Joined;

            var callLeavingCount = 0;
            var callLeftCount = 0;
            var updatedCount = 0;
            harness.Client.CallLeaving += _ => callLeavingCount++;
            harness.Client.CallLeft += (_, _) => callLeftCount++;
            call.Updated += () => updatedCount++;

            call.StopWatching();

            Assert.That(harness.Client.ActiveCall, Is.SameAs(call),
                "StopWatching must not leave an active media call.");
            Assert.That(harness.RtcSession.CallState, Is.EqualTo(CallingState.Joined),
                "StopWatching must keep the active call joined.");
            Assert.That(callLeavingCount, Is.EqualTo(0),
                "StopWatching on the active call must not raise CallLeaving.");
            Assert.That(callLeftCount, Is.EqualTo(0),
                "StopWatching on the active call must not raise CallLeft.");

            harness.EnqueueCallUpdatedEvent("livestream", "call-active", backstage: false);
            harness.Client.Update();
            Assert.That(call.Backstage, Is.False,
                "StopWatching on the active call must not suppress active-call coordinator events.");
            Assert.That(updatedCount, Is.EqualTo(1),
                "Active call must still raise Updated after StopWatching.");

            await call.LeaveAsync();
            harness.RequestedGetCallIds.Clear();
            harness.ReconnectCoordinator("conn-2");
            await Task.Yield();

            Assert.That(harness.RequestedGetCallIds, Is.Empty,
                "Leaving the active call must ensure it is not restored as a watched call on reconnect.");
        }

        private async Task When_query_calls_returns_calls_expect_unwatched_and_not_restored_on_reconnect_Async()
        {
            using var harness = new LivestreamClientHarness();
            await harness.ConnectUserAsync("viewer-1", "conn-1");

            harness.SetQueryCallsResponse(("livestream", "call-queried", true));
            var result = await harness.Client.QueryCallsAsync();

            Assert.That(harness.LastQueryCallsRequest, Is.Not.Null,
                "QueryCallsAsync must send a QueryCallsRequestInternalDTO payload.");
            Assert.That(harness.LastQueryCallsRequest.Watch, Is.False,
                "QueryCallsAsync must keep Watch set to false.");
            Assert.That(result.Calls.Count, Is.EqualTo(1),
                "QueryCallsAsync must return the queried call.");

            var queriedCall = result.Calls[0];
            var updatedCount = 0;
            queriedCall.Updated += () => updatedCount++;

            queriedCall.StopWatching(); // Safe no-op on an unwatched call handle.

            harness.EnqueueCallUpdatedEvent("livestream", "call-queried", backstage: false);
            harness.Client.Update();

            Assert.That(queriedCall.Backstage, Is.False,
                "StopWatching on an unwatched call returned by QueryCallsAsync must be a no-op and not suppress coordinator events.");
            Assert.That(updatedCount, Is.EqualTo(1),
                "Unwatched call from QueryCallsAsync must still receive coordinator events after a no-op StopWatching.");

            harness.RequestedGetCallIds.Clear();
            harness.ReconnectCoordinator("conn-2");
            await Task.Yield();

            Assert.That(harness.RequestedGetCallIds, Is.Empty,
                "Calls returned by QueryCallsAsync must not be restored as watched calls on reconnect.");
        }

        private async Task When_stop_watching_called_while_get_call_in_flight_expect_call_stays_stopped_Async()
        {
            using var harness = new LivestreamClientHarness();
            await harness.ConnectUserAsync("viewer-1", "conn-1");

            harness.SetGetCallResponse("livestream", "call-inflight-get", backstage: true);
            var watched = await harness.Client.GetCallAsync(StreamCallType.Livestream, "call-inflight-get");
            Assert.That(watched.Backstage, Is.True);

            var pendingGet = new TaskCompletionSource<HttpResponse>();
            harness.NextGetCallTask = pendingGet.Task;
            var inFlightGetTask = harness.Client.GetCallAsync(StreamCallType.Livestream, "call-inflight-get");

            watched.StopWatching();

            pendingGet.SetResult(harness.CreateGetCallHttpResponse("livestream", "call-inflight-get", backstage: false));
            var returnedCall = await inFlightGetTask;
            Assert.That(returnedCall, Is.SameAs(watched),
                "In-flight GetCallAsync must still return the call handle cleanly after StopWatching.");
            Assert.That(watched.Backstage, Is.True,
                "A superseded in-flight GetCallAsync completing after StopWatching must not overwrite cached call state.");

            var updatedCount = 0;
            watched.Updated += () => updatedCount++;

            harness.EnqueueCallUpdatedEvent("livestream", "call-inflight-get", backstage: false);
            harness.Client.Update();
            Assert.That(watched.Backstage, Is.True,
                "An in-flight GetCallAsync completing after StopWatching must not clear coordinator event suppression.");
            Assert.That(updatedCount, Is.EqualTo(0),
                "An in-flight GetCallAsync completing after StopWatching must not resume Updated events.");

            harness.RequestedGetCallIds.Clear();
            harness.ReconnectCoordinator("conn-2");
            await Task.Yield();
            Assert.That(harness.RequestedGetCallIds, Is.Empty,
                "An in-flight GetCallAsync completing after StopWatching must not re-add the call to reconnect restore.");

            harness.SetGetCallResponse("livestream", "call-inflight-get", backstage: true);
            await harness.Client.GetCallAsync(StreamCallType.Livestream, "call-inflight-get");
            harness.EnqueueCallUpdatedEvent("livestream", "call-inflight-get", backstage: false);
            harness.Client.Update();
            Assert.That(watched.Backstage, Is.False,
                "A new GetCallAsync started after StopWatching must re-watch the call and resume updates.");
            Assert.That(updatedCount, Is.EqualTo(1),
                "Re-watching after a superseded in-flight GetCallAsync must raise Updated for new coordinator events.");
        }

        private async Task When_stop_watching_called_while_get_or_create_call_in_flight_expect_call_stays_stopped_Async()
        {
            using var harness = new LivestreamClientHarness();
            await harness.ConnectUserAsync("viewer-1", "conn-1");

            harness.SetGetCallResponse("livestream", "call-inflight-create", backstage: true);
            var watched = await harness.Client.GetOrCreateCallAsync(StreamCallType.Livestream, "call-inflight-create");
            Assert.That(watched.Backstage, Is.True);

            var pendingGetOrCreate = new TaskCompletionSource<HttpResponse>();
            harness.NextGetCallTask = pendingGetOrCreate.Task;
            var inFlightTask = harness.Client.GetOrCreateCallAsync(StreamCallType.Livestream, "call-inflight-create");

            watched.StopWatching();

            pendingGetOrCreate.SetResult(
                harness.CreateGetOrCreateCallHttpResponse("livestream", "call-inflight-create", backstage: false));
            var returnedCall = await inFlightTask;
            Assert.That(returnedCall, Is.SameAs(watched),
                "In-flight GetOrCreateCallAsync must still return the call handle cleanly after StopWatching.");
            Assert.That(watched.Backstage, Is.True,
                "A superseded in-flight GetOrCreateCallAsync completing after StopWatching must not overwrite cached call state.");

            var updatedCount = 0;
            watched.Updated += () => updatedCount++;

            harness.EnqueueCallUpdatedEvent("livestream", "call-inflight-create", backstage: false);
            harness.Client.Update();
            Assert.That(watched.Backstage, Is.True,
                "An in-flight GetOrCreateCallAsync completing after StopWatching must not clear coordinator event suppression.");
            Assert.That(updatedCount, Is.EqualTo(0),
                "An in-flight GetOrCreateCallAsync completing after StopWatching must not resume Updated events.");

            harness.RequestedGetCallIds.Clear();
            harness.ReconnectCoordinator("conn-2");
            await Task.Yield();
            Assert.That(harness.RequestedGetCallIds, Is.Empty,
                "An in-flight GetOrCreateCallAsync completing after StopWatching must not re-add the call to reconnect restore.");
        }

        private async Task When_stop_watching_called_on_active_call_while_get_call_in_flight_expect_leave_and_reconnect_not_restored_Async()
        {
            using var harness = new LivestreamClientHarness();
            await harness.ConnectUserAsync("host-1", "conn-1");

            harness.SetGetCallResponse("livestream", "call-active-inflight", backstage: true);
            var call = (StreamCall)await harness.Client.GetCallAsync(StreamCallType.Livestream, "call-active-inflight");
            harness.RtcSession.ActiveCall = call;
            harness.RtcSession.CallState = CallingState.Joined;

            var pendingGet = new TaskCompletionSource<HttpResponse>();
            harness.NextGetCallTask = pendingGet.Task;
            var inFlightGetTask = harness.Client.GetCallAsync(StreamCallType.Livestream, "call-active-inflight");

            var updatedCount = 0;
            call.Updated += () => updatedCount++;

            call.StopWatching();

            harness.EnqueueCallUpdatedEvent("livestream", "call-active-inflight", backstage: false);
            harness.Client.Update();
            Assert.That(call.Backstage, Is.False,
                "StopWatching on the active call must still leave active-call coordinator events unsuppressed.");
            Assert.That(updatedCount, Is.EqualTo(1),
                "Active call must still raise Updated after StopWatching.");

            await call.LeaveAsync();

            pendingGet.SetResult(
                harness.CreateGetCallHttpResponse("livestream", "call-active-inflight", backstage: false));
            var returnedCall = await inFlightGetTask;
            Assert.That(returnedCall, Is.SameAs(call),
                "In-flight GetCallAsync must still return the call handle cleanly.");

            harness.RequestedGetCallIds.Clear();
            harness.ReconnectCoordinator("conn-2");
            await Task.Yield();
            Assert.That(harness.RequestedGetCallIds, Is.Empty,
                "An in-flight GetCallAsync started while active must not re-add the call to reconnect restore after StopWatching and LeaveAsync.");

            // Verify the same for GetOrCreateCallAsync while active.
            harness.RtcSession.ActiveCall = call;
            harness.RtcSession.CallState = CallingState.Joined;
            var pendingGetOrCreate = new TaskCompletionSource<HttpResponse>();
            harness.NextGetCallTask = pendingGetOrCreate.Task;
            var inFlightCreateTask = harness.Client.GetOrCreateCallAsync(
                StreamCallType.Livestream, "call-active-inflight");

            call.StopWatching();
            await call.LeaveAsync();

            pendingGetOrCreate.SetResult(
                harness.CreateGetOrCreateCallHttpResponse("livestream", "call-active-inflight", backstage: false));
            await inFlightCreateTask;

            harness.RequestedGetCallIds.Clear();
            harness.ReconnectCoordinator("conn-3");
            await Task.Yield();
            Assert.That(harness.RequestedGetCallIds, Is.Empty,
                "An in-flight GetOrCreateCallAsync started while active must not re-add the call to reconnect restore after StopWatching and LeaveAsync.");

            // A new GetCallAsync started afterward must still watch and restore normally.
            harness.SetGetCallResponse("livestream", "call-active-inflight", backstage: false);
            await harness.Client.GetCallAsync(StreamCallType.Livestream, "call-active-inflight");

            harness.RequestedGetCallIds.Clear();
            harness.ReconnectCoordinator("conn-4");
            await Task.Yield();
            Assert.That(harness.RequestedGetCallIds, Is.EqualTo(new[] { "call-active-inflight" }),
                "A fresh GetCallAsync started after StopWatching and LeaveAsync must re-register the call for reconnect restore.");
        }

        private async Task When_stop_watching_called_on_unwatched_call_while_get_call_in_flight_expect_call_stays_stopped_Async()
        {
            using var harness = new LivestreamClientHarness();
            await harness.ConnectUserAsync("viewer-1", "conn-1");

            harness.SetQueryCallsResponse(("livestream", "call-queried-inflight", true));
            var result = await harness.Client.QueryCallsAsync();
            var queriedCall = result.Calls[0];

            var pendingGet = new TaskCompletionSource<HttpResponse>();
            harness.NextGetCallTask = pendingGet.Task;
            var inFlightGetTask = harness.Client.GetCallAsync(StreamCallType.Livestream, "call-queried-inflight");

            queriedCall.StopWatching();

            pendingGet.SetResult(
                harness.CreateGetCallHttpResponse("livestream", "call-queried-inflight", backstage: true));
            var returnedCall = await inFlightGetTask;
            Assert.That(returnedCall, Is.SameAs(queriedCall),
                "In-flight GetCallAsync on a queried call must still return the cached handle cleanly after StopWatching.");

            var updatedCount = 0;
            queriedCall.Updated += () => updatedCount++;

            harness.EnqueueCallUpdatedEvent("livestream", "call-queried-inflight", backstage: false);
            harness.Client.Update();
            Assert.That(queriedCall.Backstage, Is.True,
                "StopWatching during an in-flight GetCallAsync on an unwatched call must suppress coordinator updates on the current connection.");
            Assert.That(updatedCount, Is.EqualTo(0),
                "StopWatching during an in-flight GetCallAsync on an unwatched call must suppress Updated events.");

            harness.RequestedGetCallIds.Clear();
            harness.ReconnectCoordinator("conn-2");
            await Task.Yield();
            Assert.That(harness.RequestedGetCallIds, Is.Empty,
                "An in-flight GetCallAsync on an unwatched call must not register it for reconnect restore after StopWatching.");

            harness.SetGetCallResponse("livestream", "call-queried-inflight", backstage: true);
            await harness.Client.GetCallAsync(StreamCallType.Livestream, "call-queried-inflight");
            harness.RequestedGetCallIds.Clear();
            harness.ReconnectCoordinator("conn-3");
            await Task.Yield();
            Assert.That(harness.RequestedGetCallIds, Is.EqualTo(new[] { "call-queried-inflight" }),
                "A new GetCallAsync started after StopWatching must re-watch the call.");
        }

        private async Task When_active_call_left_while_get_call_in_flight_expect_reconnect_not_restored_Async()
        {
            using var harness = new LivestreamClientHarness();
            await harness.ConnectUserAsync("host-1", "conn-1");

            harness.SetGetCallResponse("livestream", "call-leave-inflight", backstage: false);
            var call = (StreamCall)await harness.Client.GetCallAsync(
                StreamCallType.Livestream, "call-leave-inflight");
            harness.RtcSession.ActiveCall = call;
            harness.RtcSession.CallState = CallingState.Joined;

            // LeaveAsync while GetCallAsync is in flight (without calling StopWatching).
            var pendingGet = new TaskCompletionSource<HttpResponse>();
            harness.NextGetCallTask = pendingGet.Task;
            var inFlightGetTask = harness.Client.GetCallAsync(StreamCallType.Livestream, "call-leave-inflight");

            await call.LeaveAsync();

            pendingGet.SetResult(
                harness.CreateGetCallHttpResponse("livestream", "call-leave-inflight", backstage: false));
            var returnedCall = await inFlightGetTask;
            Assert.That(returnedCall, Is.SameAs(call),
                "In-flight GetCallAsync must still return the call handle cleanly after LeaveAsync.");

            harness.RequestedGetCallIds.Clear();
            harness.ReconnectCoordinator("conn-2");
            await Task.Yield();
            Assert.That(harness.RequestedGetCallIds, Is.Empty,
                "An in-flight GetCallAsync started before LeaveAsync must not re-add the left call to reconnect restore.");

            // LeaveAsync while GetOrCreateCallAsync is in flight.
            harness.RtcSession.ActiveCall = call;
            harness.RtcSession.CallState = CallingState.Joined;
            var pendingCreate = new TaskCompletionSource<HttpResponse>();
            harness.NextGetCallTask = pendingCreate.Task;
            var inFlightCreateTask = harness.Client.GetOrCreateCallAsync(
                StreamCallType.Livestream, "call-leave-inflight");

            await call.LeaveAsync();

            pendingCreate.SetResult(
                harness.CreateGetOrCreateCallHttpResponse("livestream", "call-leave-inflight", backstage: false));
            await inFlightCreateTask;

            harness.RequestedGetCallIds.Clear();
            harness.ReconnectCoordinator("conn-3");
            await Task.Yield();
            Assert.That(harness.RequestedGetCallIds, Is.Empty,
                "An in-flight GetOrCreateCallAsync started before LeaveAsync must not re-add the left call to reconnect restore.");

            // RTC-initiated leave (bypassing LeaveCallAsync) while GetCallAsync is in flight,
            // plus verifying a fresh GetCallAsync started inside CallLeft IS still watched.
            harness.RtcSession.ActiveCall = call;
            harness.RtcSession.CallState = CallingState.Joined;
            var pendingKickedGet = new TaskCompletionSource<HttpResponse>();
            harness.NextGetCallTask = pendingKickedGet.Task;
            var inFlightKickedGetTask = harness.Client.GetCallAsync(
                StreamCallType.Livestream, "call-leave-inflight");

            await harness.RtcSession.StopAsync("Kicked", CallLeaveReason.Kicked);

            pendingKickedGet.SetResult(
                harness.CreateGetCallHttpResponse("livestream", "call-leave-inflight", backstage: false));
            await inFlightKickedGetTask;

            harness.RequestedGetCallIds.Clear();
            harness.ReconnectCoordinator("conn-4");
            await Task.Yield();
            Assert.That(harness.RequestedGetCallIds, Is.Empty,
                "An in-flight GetCallAsync started before an RTC-initiated leave must not re-add the call to reconnect restore.");

            // Re-watching inside CallLeft must still capture the post-leave generation and restore on reconnect.
            harness.RtcSession.ActiveCall = call;
            harness.RtcSession.CallState = CallingState.Joined;
            Task<IStreamCall> reentrantWatchTask = null;
            CallLeftHandler onCallLeft = (leftCall, _) =>
            {
                if (ReferenceEquals(leftCall, call) && reentrantWatchTask == null)
                {
                    reentrantWatchTask = harness.Client.GetCallAsync(
                        StreamCallType.Livestream, "call-leave-inflight");
                }
            };
            harness.Client.CallLeft += onCallLeft;
            try
            {
                await call.LeaveAsync();
            }
            finally
            {
                harness.Client.CallLeft -= onCallLeft;
            }

            Assert.That(reentrantWatchTask, Is.Not.Null,
                "Precondition: CallLeft handler must start a fresh GetCallAsync.");
            await reentrantWatchTask;

            harness.RequestedGetCallIds.Clear();
            harness.ReconnectCoordinator("conn-5");
            await Task.Yield();
            Assert.That(harness.RequestedGetCallIds, Is.EqualTo(new[] { "call-leave-inflight" }),
                "A fresh GetCallAsync started inside CallLeft must still be watched and restored on reconnect.");
        }

        private async Task When_call_ended_while_get_call_in_flight_expect_stale_response_not_restored_Async()
        {
            using var harness = new LivestreamClientHarness();
            await harness.ConnectUserAsync("viewer-1", "conn-1");

            harness.SetGetCallResponse("livestream", "call-end-event-inflight", backstage: false);
            var watchedForEvent = await harness.Client.GetCallAsync(
                StreamCallType.Livestream, "call-end-event-inflight");

            var pendingGetForEvent = new TaskCompletionSource<HttpResponse>();
            harness.NextGetCallTask = pendingGetForEvent.Task;
            var inFlightGetForEvent = harness.Client.GetCallAsync(
                StreamCallType.Livestream, "call-end-event-inflight");

            var eventEndedAt = new DateTimeOffset(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);
            harness.EnqueueCallEndedEvent("livestream", "call-end-event-inflight", eventEndedAt);
            harness.Client.Update();
            Assert.That(watchedForEvent.EndedAt, Is.EqualTo(eventEndedAt),
                "Precondition: call.ended must populate EndedAt on the cached call.");

            // Stale pre-end HTTP response (EndedAt == null) arrives after call.ended was processed.
            pendingGetForEvent.SetResult(
                harness.CreateGetCallHttpResponse("livestream", "call-end-event-inflight", backstage: false));
            var returnedForEvent = await inFlightGetForEvent;
            Assert.That(returnedForEvent, Is.SameAs(watchedForEvent),
                "A stale in-flight GetCallAsync must still return the cached handle.");
            Assert.That(watchedForEvent.EndedAt, Is.EqualTo(eventEndedAt),
                "A stale pre-end GetCallAsync completing after call.ended must not clear EndedAt.");

            harness.RequestedGetCallIds.Clear();
            harness.ReconnectCoordinator("conn-2");
            await Task.Yield();
            Assert.That(harness.RequestedGetCallIds, Is.Empty,
                "A stale in-flight GetCallAsync completing after call.ended must not re-add the ended call to reconnect restore.");

            // Same race for GetOrCreateCallAsync completing after call.ended.
            harness.SetGetCallResponse("livestream", "call-end-create-inflight", backstage: false);
            var watchedForCreate = await harness.Client.GetOrCreateCallAsync(
                StreamCallType.Livestream, "call-end-create-inflight");

            var pendingCreateForEvent = new TaskCompletionSource<HttpResponse>();
            harness.NextGetCallTask = pendingCreateForEvent.Task;
            var inFlightCreateForEvent = harness.Client.GetOrCreateCallAsync(
                StreamCallType.Livestream, "call-end-create-inflight");

            var createEndedAt = new DateTimeOffset(2026, 12, 29, 12, 1, 0, TimeSpan.Zero);
            harness.EnqueueCallEndedEvent("livestream", "call-end-create-inflight", createEndedAt);
            harness.Client.Update();

            pendingCreateForEvent.SetResult(
                harness.CreateGetOrCreateCallHttpResponse("livestream", "call-end-create-inflight", backstage: false));
            var returnedForCreate = await inFlightCreateForEvent;
            Assert.That(returnedForCreate, Is.SameAs(watchedForCreate),
                "A stale in-flight GetOrCreateCallAsync must still return the cached handle.");
            Assert.That(watchedForCreate.EndedAt, Is.EqualTo(createEndedAt),
                "A stale pre-end GetOrCreateCallAsync completing after call.ended must not clear EndedAt.");

            harness.RequestedGetCallIds.Clear();
            harness.ReconnectCoordinator("conn-3");
            await Task.Yield();
            Assert.That(harness.RequestedGetCallIds, Is.Empty,
                "A stale in-flight GetOrCreateCallAsync completing after call.ended must not re-add the ended call to reconnect restore.");

            // Same race for local EndAsync() completing while GetCallAsync is in flight.
            harness.SetGetCallResponse("livestream", "call-end-api-inflight", backstage: false);
            var callToEnd = await harness.Client.GetCallAsync(StreamCallType.Livestream, "call-end-api-inflight");

            var pendingGetForApi = new TaskCompletionSource<HttpResponse>();
            harness.NextGetCallTask = pendingGetForApi.Task;
            var inFlightGetForApi = harness.Client.GetCallAsync(
                StreamCallType.Livestream, "call-end-api-inflight");

            await callToEnd.EndAsync();

            pendingGetForApi.SetResult(
                harness.CreateGetCallHttpResponse("livestream", "call-end-api-inflight", backstage: false));
            await inFlightGetForApi;

            harness.RequestedGetCallIds.Clear();
            harness.ReconnectCoordinator("conn-4");
            await Task.Yield();
            Assert.That(harness.RequestedGetCallIds, Is.Empty,
                "A stale in-flight GetCallAsync completing after EndAsync must not re-add the ended call to reconnect restore.");

            // Reconnect restore discovers EndedAt != null while an earlier pre-end GetCallAsync is in flight.
            harness.SetGetCallResponse("livestream", "call-end-restore-inflight", backstage: false);
            var watchedForRestore = await harness.Client.GetCallAsync(
                StreamCallType.Livestream, "call-end-restore-inflight");

            var pendingStaleBeforeRestore = new TaskCompletionSource<HttpResponse>();
            harness.NextGetCallTask = pendingStaleBeforeRestore.Task;
            var inFlightBeforeRestore = harness.Client.GetCallAsync(
                StreamCallType.Livestream, "call-end-restore-inflight");

            var restoreEndedAt = new DateTimeOffset(2026, 12, 29, 12, 2, 0, TimeSpan.Zero);
            harness.NextGetCallTask = Task.FromResult(harness.CreateGetCallHttpResponse(
                "livestream", "call-end-restore-inflight", backstage: true, endedAt: restoreEndedAt));
            harness.ReconnectCoordinator("conn-5");
            await Task.Yield();
            Assert.That(watchedForRestore.EndedAt, Is.EqualTo(restoreEndedAt),
                "Precondition: reconnect restore must apply EndedAt from the ended call response.");

            pendingStaleBeforeRestore.SetResult(
                harness.CreateGetCallHttpResponse("livestream", "call-end-restore-inflight", backstage: false));
            var returnedAfterRestore = await inFlightBeforeRestore;
            Assert.That(returnedAfterRestore, Is.SameAs(watchedForRestore),
                "A stale pre-end GetCallAsync completing after an ended restore must still return the cached handle.");
            Assert.That(watchedForRestore.EndedAt, Is.EqualTo(restoreEndedAt),
                "A stale pre-end GetCallAsync completing after an ended restore must not clear EndedAt.");

            harness.RequestedGetCallIds.Clear();
            harness.ReconnectCoordinator("conn-6");
            await Task.Yield();
            Assert.That(harness.RequestedGetCallIds, Is.Empty,
                "A stale pre-end GetCallAsync completing after an ended restore must not re-add the call to reconnect restore.");

            // Concurrent newer GetCallAsync discovers EndedAt != null (TrackWatchedCall ended branch) while an earlier pre-end GetCallAsync is in flight.
            harness.SetGetCallResponse("livestream", "call-end-track-inflight", backstage: false);
            var watchedForTrack = await harness.Client.GetCallAsync(
                StreamCallType.Livestream, "call-end-track-inflight");

            var pendingStaleBeforeTrack = new TaskCompletionSource<HttpResponse>();
            harness.NextGetCallTask = pendingStaleBeforeTrack.Task;
            var inFlightBeforeTrack = harness.Client.GetCallAsync(
                StreamCallType.Livestream, "call-end-track-inflight");

            var trackEndedAt = new DateTimeOffset(2026, 12, 29, 12, 3, 0, TimeSpan.Zero);
            harness.NextGetCallTask = Task.FromResult(harness.CreateGetCallHttpResponse(
                "livestream", "call-end-track-inflight", backstage: true, endedAt: trackEndedAt));
            await harness.Client.GetCallAsync(StreamCallType.Livestream, "call-end-track-inflight");
            Assert.That(watchedForTrack.EndedAt, Is.EqualTo(trackEndedAt),
                "Precondition: newer GetCallAsync must apply EndedAt from the ended call response.");

            pendingStaleBeforeTrack.SetResult(
                harness.CreateGetCallHttpResponse("livestream", "call-end-track-inflight", backstage: false));
            var returnedAfterTrack = await inFlightBeforeTrack;
            Assert.That(returnedAfterTrack, Is.SameAs(watchedForTrack),
                "A stale pre-end GetCallAsync completing after a newer ended GetCallAsync must still return the cached handle.");
            Assert.That(watchedForTrack.EndedAt, Is.EqualTo(trackEndedAt),
                "A stale pre-end GetCallAsync completing after a newer ended GetCallAsync must not clear EndedAt.");

            harness.RequestedGetCallIds.Clear();
            harness.ReconnectCoordinator("conn-7");
            await Task.Yield();
            Assert.That(harness.RequestedGetCallIds, Is.Empty,
                "A stale pre-end GetCallAsync completing after a newer ended GetCallAsync must not re-add the call to reconnect restore.");
        }

        private async Task When_ended_call_refetched_after_stop_watching_expect_suppression_cleared_and_not_restored_Async()
        {
            using var harness = new LivestreamClientHarness();
            await harness.ConnectUserAsync("viewer-1", "conn-1");

            harness.SetGetCallResponse("livestream", "call-stop-refetch-ended", backstage: false);
            var call = await harness.Client.GetCallAsync(StreamCallType.Livestream, "call-stop-refetch-ended");

            var recordingReadyCount = 0;
            call.RecordingReady += _ => recordingReadyCount++;

            call.StopWatching();

            // While stopped, both call.ended and post-end events stay suppressed.
            var endedAt = new DateTimeOffset(2026, 12, 29, 12, 4, 0, TimeSpan.Zero);
            harness.EnqueueCallEndedEvent("livestream", "call-stop-refetch-ended", endedAt);
            harness.EnqueueRecordingReadyEvent("livestream", "call-stop-refetch-ended");
            harness.Client.Update();
            Assert.That(call.EndedAt, Is.Null,
                "Precondition: call.ended must remain suppressed after StopWatching.");
            Assert.That(recordingReadyCount, Is.EqualTo(0),
                "Precondition: post-end call.recording_ready must remain suppressed after StopWatching.");

            // Explicitly re-fetching the ended call clears the stale suppression entry without scheduling reconnect restore.
            harness.NextGetCallTask = Task.FromResult(harness.CreateGetCallHttpResponse(
                "livestream", "call-stop-refetch-ended", backstage: true, endedAt: endedAt));
            var refetched = await harness.Client.GetCallAsync(StreamCallType.Livestream, "call-stop-refetch-ended");
            Assert.That(refetched, Is.SameAs(call),
                "Re-fetching the ended call must return the same cached handle.");
            Assert.That(call.EndedAt, Is.EqualTo(endedAt),
                "Explicitly re-fetching the ended call must update EndedAt.");

            harness.EnqueueRecordingReadyEvent("livestream", "call-stop-refetch-ended");
            harness.Client.Update();
            Assert.That(recordingReadyCount, Is.EqualTo(1),
                "Explicitly re-fetching an ended call after StopWatching must clear stale event suppression for subsequent post-end events.");

            harness.RequestedGetCallIds.Clear();
            harness.ReconnectCoordinator("conn-2");
            await Task.Yield();
            Assert.That(harness.RequestedGetCallIds, Is.Empty,
                "An ended call re-fetched via GetCallAsync must not be registered for reconnect restore.");
        }

        private async Task When_get_call_started_in_call_leaving_expect_response_applied_and_watched_on_reconnect_Async()
        {
            using var harness = new LivestreamClientHarness();
            await harness.ConnectUserAsync("host-1", "conn-1");

            // 1. GetCallAsync started in CallLeaving that completes AFTER CallLeft.
            harness.SetGetCallResponse("livestream", "call-leaving-after", backstage: false);
            var callAfter = (StreamCall)await harness.Client.GetCallAsync(
                StreamCallType.Livestream, "call-leaving-after");
            Assert.That(callAfter.Backstage, Is.False);

            harness.RtcSession.ActiveCall = callAfter;
            harness.RtcSession.CallState = CallingState.Joined;

            var pendingAfter = new TaskCompletionSource<HttpResponse>();
            Task<IStreamCall> inFlightFromLeaving = null;
            CallHandler onLeavingAfter = leavingCall =>
            {
                if (ReferenceEquals(leavingCall, callAfter) && inFlightFromLeaving == null)
                {
                    harness.NextGetCallTask = pendingAfter.Task;
                    inFlightFromLeaving = harness.Client.GetCallAsync(
                        StreamCallType.Livestream, "call-leaving-after");
                }
            };
            harness.Client.CallLeaving += onLeavingAfter;
            try
            {
                await callAfter.LeaveAsync();
            }
            finally
            {
                harness.Client.CallLeaving -= onLeavingAfter;
            }

            Assert.That(inFlightFromLeaving, Is.Not.Null,
                "Precondition: CallLeaving handler must start GetCallAsync.");

            pendingAfter.SetResult(
                harness.CreateGetCallHttpResponse("livestream", "call-leaving-after", backstage: true));
            var refetchedAfter = await inFlightFromLeaving;
            Assert.That(refetchedAfter, Is.SameAs(callAfter),
                "GetCallAsync started in CallLeaving must return the cached call handle.");
            Assert.That(callAfter.Backstage, Is.True,
                "GetCallAsync started in CallLeaving must apply its fresh HTTP response even when completing after CallLeft.");

            harness.RequestedGetCallIds.Clear();
            harness.ReconnectCoordinator("conn-2");
            await Task.Yield();
            Assert.That(harness.RequestedGetCallIds, Is.EqualTo(new[] { "call-leaving-after" }),
                "GetCallAsync started in CallLeaving must stay watched and restore on reconnect.");

            // 2. GetOrCreateCallAsync started in CallLeaving that completes AFTER CallLeft.
            harness.SetGetCallResponse("livestream", "call-leaving-create", backstage: false);
            var callCreate = (StreamCall)await harness.Client.GetOrCreateCallAsync(
                StreamCallType.Livestream, "call-leaving-create");
            harness.RtcSession.ActiveCall = callCreate;
            harness.RtcSession.CallState = CallingState.Joined;

            var pendingCreate = new TaskCompletionSource<HttpResponse>();
            Task<IStreamCall> inFlightCreateFromLeaving = null;
            CallHandler onLeavingCreate = leavingCall =>
            {
                if (ReferenceEquals(leavingCall, callCreate) && inFlightCreateFromLeaving == null)
                {
                    harness.NextGetCallTask = pendingCreate.Task;
                    inFlightCreateFromLeaving = harness.Client.GetOrCreateCallAsync(
                        StreamCallType.Livestream, "call-leaving-create");
                }
            };
            harness.Client.CallLeaving += onLeavingCreate;
            try
            {
                await callCreate.LeaveAsync();
            }
            finally
            {
                harness.Client.CallLeaving -= onLeavingCreate;
            }

            pendingCreate.SetResult(
                harness.CreateGetOrCreateCallHttpResponse("livestream", "call-leaving-create", backstage: true));
            var refetchedCreate = await inFlightCreateFromLeaving;
            Assert.That(refetchedCreate, Is.SameAs(callCreate));
            Assert.That(callCreate.Backstage, Is.True,
                "GetOrCreateCallAsync started in CallLeaving must apply its fresh HTTP response.");

            harness.RequestedGetCallIds.Clear();
            harness.ReconnectCoordinator("conn-3");
            await Task.Yield();
            Assert.That(harness.RequestedGetCallIds, Is.EquivalentTo(new[] { "call-leaving-after", "call-leaving-create" }),
                "GetOrCreateCallAsync started in CallLeaving must stay watched and restore on reconnect.");

            // 3. GetCallAsync started in CallLeaving that completes BEFORE CallLeft must not be untracked by CallLeft.
            harness.SetGetCallResponse("livestream", "call-leaving-before", backstage: false);
            var callBefore = (StreamCall)await harness.Client.GetCallAsync(
                StreamCallType.Livestream, "call-leaving-before");
            harness.RtcSession.ActiveCall = callBefore;
            harness.RtcSession.CallState = CallingState.Joined;

            Task<IStreamCall> syncFromLeaving = null;
            CallHandler onLeavingBefore = leavingCall =>
            {
                if (ReferenceEquals(leavingCall, callBefore) && syncFromLeaving == null)
                {
                    harness.SetGetCallResponse("livestream", "call-leaving-before", backstage: true);
                    syncFromLeaving = harness.Client.GetCallAsync(
                        StreamCallType.Livestream, "call-leaving-before");
                }
            };
            harness.Client.CallLeaving += onLeavingBefore;
            try
            {
                await callBefore.LeaveAsync();
            }
            finally
            {
                harness.Client.CallLeaving -= onLeavingBefore;
            }

            Assert.That(syncFromLeaving, Is.Not.Null);
            await syncFromLeaving;
            Assert.That(callBefore.Backstage, Is.True,
                "GetCallAsync completing inside CallLeaving must apply its fresh HTTP response.");

            harness.RequestedGetCallIds.Clear();
            harness.ReconnectCoordinator("conn-4");
            await Task.Yield();
            Assert.That(harness.RequestedGetCallIds,
                Is.EquivalentTo(new[] { "call-leaving-after", "call-leaving-create", "call-leaving-before" }),
                "CallLeft must not untrack a watch established inside CallLeaving.");

            // 4. Re-joining the same cached call and leaving it again must still invalidate a pre-leave in-flight fetch.
            callAfter.StopWatching();
            callCreate.StopWatching();
            callBefore.StopWatching();

            harness.RtcSession.ActiveCall = callAfter;
            harness.RtcSession.CallState = CallingState.Joined;
            var pendingPreSecondLeave = new TaskCompletionSource<HttpResponse>();
            harness.NextGetCallTask = pendingPreSecondLeave.Task;
            var inFlightPreSecondLeave = harness.Client.GetCallAsync(
                StreamCallType.Livestream, "call-leaving-after");

            await callAfter.LeaveAsync();

            pendingPreSecondLeave.SetResult(
                harness.CreateGetCallHttpResponse("livestream", "call-leaving-after", backstage: false));
            await inFlightPreSecondLeave;

            harness.RequestedGetCallIds.Clear();
            harness.ReconnectCoordinator("conn-5");
            await Task.Yield();
            Assert.That(harness.RequestedGetCallIds, Is.Empty,
                "Leaving a re-joined cached call a second time must still invalidate pre-leave in-flight GetCallAsync.");
        }

        private async Task When_suppressed_call_ended_races_refetch_after_stop_watching_expect_ended_applied_and_suppression_cleared_Async()
        {
            using var harness = new LivestreamClientHarness();
            await harness.ConnectUserAsync("viewer-1", "conn-1");

            // 1. GetCallAsync racing suppressed call.ended after StopWatching.
            harness.SetGetCallResponse("livestream", "call-suppressed-end-get", backstage: false);
            var callGet = await harness.Client.GetCallAsync(StreamCallType.Livestream, "call-suppressed-end-get");

            var getRecordingReadyCount = 0;
            callGet.RecordingReady += _ => getRecordingReadyCount++;
            callGet.StopWatching();

            var pendingGet = new TaskCompletionSource<HttpResponse>();
            harness.NextGetCallTask = pendingGet.Task;
            var refetchGetTask = harness.Client.GetCallAsync(StreamCallType.Livestream, "call-suppressed-end-get");

            var getEndedAt = new DateTimeOffset(2026, 12, 29, 13, 0, 0, TimeSpan.Zero);
            harness.EnqueueCallEndedEvent("livestream", "call-suppressed-end-get", getEndedAt);
            harness.Client.Update();
            Assert.That(callGet.EndedAt, Is.Null,
                "Precondition: call.ended must remain suppressed while StopWatching is active.");

            pendingGet.SetResult(harness.CreateGetCallHttpResponse(
                "livestream", "call-suppressed-end-get", backstage: true, endedAt: getEndedAt));
            var returnedGet = await refetchGetTask;
            Assert.That(returnedGet, Is.SameAs(callGet));
            Assert.That(callGet.EndedAt, Is.EqualTo(getEndedAt),
                "A suppressed call.ended arriving during an explicit GetCallAsync re-fetch must not discard the ended HTTP response.");

            harness.EnqueueRecordingReadyEvent("livestream", "call-suppressed-end-get");
            harness.Client.Update();
            Assert.That(getRecordingReadyCount, Is.EqualTo(1),
                "Explicitly re-fetching an ended call must clear event suppression even if a suppressed call.ended arrived while in flight.");

            // 2. GetOrCreateCallAsync racing suppressed call.ended after StopWatching.
            harness.SetGetCallResponse("livestream", "call-suppressed-end-create", backstage: false);
            var callCreate = await harness.Client.GetOrCreateCallAsync(
                StreamCallType.Livestream, "call-suppressed-end-create");

            var createRecordingReadyCount = 0;
            callCreate.RecordingReady += _ => createRecordingReadyCount++;
            callCreate.StopWatching();

            var pendingCreate = new TaskCompletionSource<HttpResponse>();
            harness.NextGetCallTask = pendingCreate.Task;
            var refetchCreateTask = harness.Client.GetOrCreateCallAsync(
                StreamCallType.Livestream, "call-suppressed-end-create");

            var createEndedAt = new DateTimeOffset(2026, 12, 29, 13, 1, 0, TimeSpan.Zero);
            harness.EnqueueCallEndedEvent("livestream", "call-suppressed-end-create", createEndedAt);
            harness.Client.Update();

            pendingCreate.SetResult(harness.CreateGetOrCreateCallHttpResponse(
                "livestream", "call-suppressed-end-create", backstage: true, endedAt: createEndedAt));
            var returnedCreate = await refetchCreateTask;
            Assert.That(returnedCreate, Is.SameAs(callCreate));
            Assert.That(callCreate.EndedAt, Is.EqualTo(createEndedAt),
                "A suppressed call.ended arriving during an explicit GetOrCreateCallAsync re-fetch must not discard the ended HTTP response.");

            harness.EnqueueRecordingReadyEvent("livestream", "call-suppressed-end-create");
            harness.Client.Update();
            Assert.That(createRecordingReadyCount, Is.EqualTo(1),
                "Explicitly re-fetching via GetOrCreateCallAsync must clear event suppression even if a suppressed call.ended arrived while in flight.");

            harness.RequestedGetCallIds.Clear();
            harness.ReconnectCoordinator("conn-2");
            await Task.Yield();
            Assert.That(harness.RequestedGetCallIds, Is.Empty,
                "Ended calls re-fetched after StopWatching must not be restored on reconnect.");
        }

        private async Task When_stop_watching_called_on_ended_call_expect_noop_and_post_end_events_not_suppressed_Async()
        {
            using var harness = new LivestreamClientHarness();
            await harness.ConnectUserAsync("viewer-1", "conn-1");

            // 1. Watched call discovered ended via GetCallAsync (TrackWatchedCall ended branch).
            harness.SetGetCallResponse("livestream", "call-ended-fetch", backstage: false);
            var fetchCall = await harness.Client.GetCallAsync(StreamCallType.Livestream, "call-ended-fetch");
            var fetchRecordingCount = 0;
            fetchCall.RecordingReady += _ => fetchRecordingCount++;

            var fetchEndedAt = new DateTimeOffset(2026, 12, 29, 13, 10, 0, TimeSpan.Zero);
            harness.NextGetCallTask = Task.FromResult(harness.CreateGetCallHttpResponse(
                "livestream", "call-ended-fetch", backstage: true, endedAt: fetchEndedAt));
            await harness.Client.GetCallAsync(StreamCallType.Livestream, "call-ended-fetch");
            Assert.That(fetchCall.EndedAt, Is.EqualTo(fetchEndedAt));

            fetchCall.StopWatching();
            harness.EnqueueRecordingReadyEvent("livestream", "call-ended-fetch");
            harness.Client.Update();
            Assert.That(fetchRecordingCount, Is.EqualTo(1),
                "StopWatching on a call discovered ended via GetCallAsync must be a no-op and not suppress call.recording_ready.");

            // 2. Watched call discovered ended via reconnect restore (RestoreWatchedCallAsync ended branch).
            harness.SetGetCallResponse("livestream", "call-ended-restore", backstage: false);
            var restoreCall = await harness.Client.GetCallAsync(StreamCallType.Livestream, "call-ended-restore");
            var restoreRecordingCount = 0;
            restoreCall.RecordingReady += _ => restoreRecordingCount++;

            var restoreEndedAt = new DateTimeOffset(2026, 12, 29, 13, 11, 0, TimeSpan.Zero);
            harness.NextGetCallTask = Task.FromResult(harness.CreateGetCallHttpResponse(
                "livestream", "call-ended-restore", backstage: true, endedAt: restoreEndedAt));
            harness.ReconnectCoordinator("conn-2");
            await Task.Yield();
            Assert.That(restoreCall.EndedAt, Is.EqualTo(restoreEndedAt));

            restoreCall.StopWatching();
            harness.EnqueueRecordingReadyEvent("livestream", "call-ended-restore");
            harness.Client.Update();
            Assert.That(restoreRecordingCount, Is.EqualTo(1),
                "StopWatching on a call discovered ended via reconnect restore must be a no-op and not suppress call.recording_ready.");

            // 3. Watched call ended via unsuppressed call.ended event.
            harness.SetGetCallResponse("livestream", "call-ended-event", backstage: false);
            var eventCall = await harness.Client.GetCallAsync(StreamCallType.Livestream, "call-ended-event");
            var eventRecordingCount = 0;
            eventCall.RecordingReady += _ => eventRecordingCount++;

            var eventEndedAt = new DateTimeOffset(2026, 12, 29, 13, 12, 0, TimeSpan.Zero);
            harness.EnqueueCallEndedEvent("livestream", "call-ended-event", eventEndedAt);
            harness.Client.Update();
            Assert.That(eventCall.EndedAt, Is.EqualTo(eventEndedAt));

            eventCall.StopWatching();
            harness.EnqueueRecordingReadyEvent("livestream", "call-ended-event");
            harness.Client.Update();
            Assert.That(eventRecordingCount, Is.EqualTo(1),
                "StopWatching on a call ended by call.ended must be a no-op and not suppress call.recording_ready.");

            // 4. Active call ended by server (CallLeaveReason.CallEndedByServer).
            harness.SetGetCallResponse("livestream", "call-ended-active", backstage: false);
            var activeCall = (StreamCall)await harness.Client.GetCallAsync(
                StreamCallType.Livestream, "call-ended-active");
            harness.RtcSession.ActiveCall = activeCall;
            harness.RtcSession.CallState = CallingState.Joined;
            var activeRecordingCount = 0;
            activeCall.RecordingReady += _ => activeRecordingCount++;

            var activeEndedAt = new DateTimeOffset(2026, 12, 29, 13, 13, 0, TimeSpan.Zero);
            harness.EnqueueCallEndedEvent("livestream", "call-ended-active", activeEndedAt);
            harness.Client.Update();
            await Task.Yield();
            Assert.That(harness.RtcSession.CallState, Is.EqualTo(CallingState.Left));

            activeCall.StopWatching();
            harness.EnqueueRecordingReadyEvent("livestream", "call-ended-active");
            harness.Client.Update();
            Assert.That(activeRecordingCount, Is.EqualTo(1),
                "StopWatching after an active call ends via call.ended must be a no-op and not suppress call.recording_ready.");
        }

        private async Task When_calls_end_or_in_flight_watch_finishes_expect_stop_watching_generation_map_pruned_Async()
        {
            using var harness = new LivestreamClientHarness();
            await harness.ConnectUserAsync("viewer-1", "conn-1");

            var generationMapField = typeof(StreamVideoClient).GetField("_stopWatchingGenerationByCid",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(generationMapField, Is.Not.Null,
                "StreamVideoClient must expose _stopWatchingGenerationByCid for leak verification.");
            var generationMap = generationMapField.GetValue(harness.Client) as Dictionary<string, int>;
            Assert.That(generationMap, Is.Not.Null);

            // Ended events, ended fetches, and StopWatching without in-flight fetches must not accumulate map entries.
            var endedAt = new DateTimeOffset(2026, 12, 29, 13, 20, 0, TimeSpan.Zero);
            for (var i = 0; i < 5; i++)
            {
                var id = $"call-prune-event-{i}";
                harness.EnqueueCallEndedEvent("livestream", id, endedAt);
            }
            harness.Client.Update();
            Assert.That(generationMap.Count, Is.EqualTo(0),
                "call.ended events with no in-flight watch requests must not populate _stopWatchingGenerationByCid.");

            harness.NextGetCallTask = Task.FromResult(harness.CreateGetCallHttpResponse(
                "livestream", "call-prune-fetch", backstage: true, endedAt: endedAt));
            await harness.Client.GetCallAsync(StreamCallType.Livestream, "call-prune-fetch");
            Assert.That(generationMap.Count, Is.EqualTo(0),
                "Fetching an ended call with no concurrent in-flight watch requests must not retain _stopWatchingGenerationByCid entries.");

            // An entry created for an in-flight watch invalidation must be pruned once the in-flight request finishes.
            harness.SetGetCallResponse("livestream", "call-prune-inflight", backstage: true);
            var watched = await harness.Client.GetCallAsync(StreamCallType.Livestream, "call-prune-inflight");
            var pendingGet = new TaskCompletionSource<HttpResponse>();
            harness.NextGetCallTask = pendingGet.Task;
            var inFlight = harness.Client.GetCallAsync(StreamCallType.Livestream, "call-prune-inflight");

            watched.StopWatching();
            Assert.That(generationMap.Count, Is.EqualTo(1),
                "StopWatching during an in-flight GetCallAsync must track the generation while the request is in flight.");

            pendingGet.SetResult(
                harness.CreateGetCallHttpResponse("livestream", "call-prune-inflight", backstage: false));
            await inFlight;
            Assert.That(generationMap.Count, Is.EqualTo(0),
                "Once all in-flight watch requests for a cid finish, its _stopWatchingGenerationByCid entry must be pruned.");
        }

        private async Task When_call_end_learned_via_query_or_call_updated_expect_stop_watching_noop_and_not_restored_Async()
        {
            using var harness = new LivestreamClientHarness();
            await harness.ConnectUserAsync("viewer-1", "conn-1");

            // 1. Watched call whose end is learned via QueryCallsAsync while a stale pre-end GetCallAsync is in flight.
            harness.SetGetCallResponse("livestream", "call-ended-query", backstage: false);
            var queryCall = await harness.Client.GetCallAsync(StreamCallType.Livestream, "call-ended-query");
            var queryRecordingCount = 0;
            queryCall.RecordingReady += _ => queryRecordingCount++;

            var pendingStaleBeforeQuery = new TaskCompletionSource<HttpResponse>();
            harness.NextGetCallTask = pendingStaleBeforeQuery.Task;
            var staleGetBeforeQuery = harness.Client.GetCallAsync(StreamCallType.Livestream, "call-ended-query");

            var queryEndedAt = new DateTimeOffset(2026, 12, 29, 14, 0, 0, TimeSpan.Zero);
            harness.SetQueryCallsResponse(("livestream", "call-ended-query", true, queryEndedAt));
            await harness.Client.QueryCallsAsync();
            Assert.That(queryCall.EndedAt, Is.EqualTo(queryEndedAt),
                "Precondition: QueryCallsAsync must apply EndedAt to the cached call.");

            pendingStaleBeforeQuery.SetResult(
                harness.CreateGetCallHttpResponse("livestream", "call-ended-query", backstage: false));
            await staleGetBeforeQuery;
            Assert.That(queryCall.EndedAt, Is.EqualTo(queryEndedAt),
                "A stale pre-end GetCallAsync completing after QueryCallsAsync learned EndedAt must not clear EndedAt.");

            queryCall.StopWatching();
            harness.EnqueueRecordingReadyEvent("livestream", "call-ended-query");
            harness.Client.Update();
            Assert.That(queryRecordingCount, Is.EqualTo(1),
                "StopWatching on a call discovered ended via QueryCallsAsync must be a no-op and not suppress call.recording_ready.");

            // 2. Watched call whose end is learned via call.updated.
            harness.SetGetCallResponse("livestream", "call-ended-updated", backstage: false);
            var updatedCall = await harness.Client.GetCallAsync(StreamCallType.Livestream, "call-ended-updated");
            var updatedRecordingCount = 0;
            updatedCall.RecordingReady += _ => updatedRecordingCount++;

            var updatedEndedAt = new DateTimeOffset(2026, 12, 29, 14, 1, 0, TimeSpan.Zero);
            harness.EnqueueCallUpdatedEvent("livestream", "call-ended-updated", backstage: true, endedAt: updatedEndedAt);
            harness.Client.Update();
            Assert.That(updatedCall.EndedAt, Is.EqualTo(updatedEndedAt),
                "Precondition: call.updated must apply EndedAt to the cached call.");

            updatedCall.StopWatching();
            harness.EnqueueRecordingReadyEvent("livestream", "call-ended-updated");
            harness.Client.Update();
            Assert.That(updatedRecordingCount, Is.EqualTo(1),
                "StopWatching on a call discovered ended via call.updated must be a no-op and not suppress call.recording_ready.");

            // 3. Connection-watched active call whose end is learned via direct cache update (e.g. RefreshActiveCallAsync) before LeaveAsync.
            var activeCall = harness.CreateCachedCall("livestream", "call-ended-active-cache", backstage: false);
            harness.RtcSession.ActiveCall = activeCall;
            harness.RtcSession.CallState = CallingState.Joined;
            harness.ReconnectCoordinator("conn-2");
            await Task.Yield();

            var activeRecordingCount = 0;
            activeCall.RecordingReady += _ => activeRecordingCount++;

            var activeEndedAt = new DateTimeOffset(2026, 12, 29, 14, 2, 0, TimeSpan.Zero);
            harness.CreateCachedCall("livestream", "call-ended-active-cache", backstage: true, endedAt: activeEndedAt);
            Assert.That(activeCall.EndedAt, Is.EqualTo(activeEndedAt),
                "Precondition: direct cache update must set EndedAt on the active call.");

            await activeCall.LeaveAsync();
            activeCall.StopWatching();
            harness.EnqueueRecordingReadyEvent("livestream", "call-ended-active-cache");
            harness.Client.Update();
            Assert.That(activeRecordingCount, Is.EqualTo(1),
                "StopWatching after leaving an active call whose EndedAt was learned without call.ended must be a no-op and not suppress call.recording_ready.");

            // 4. Stopped call whose end is observed by QueryCallsAsync must keep suppression active and not supersede an explicit re-fetch.
            harness.SetGetCallResponse("livestream", "call-stopped-query-end", backstage: false);
            var stoppedCall = await harness.Client.GetCallAsync(StreamCallType.Livestream, "call-stopped-query-end");
            var stoppedRecordingCount = 0;
            stoppedCall.RecordingReady += _ => stoppedRecordingCount++;
            stoppedCall.StopWatching();

            var stoppedEndedAt = new DateTimeOffset(2026, 12, 29, 14, 3, 0, TimeSpan.Zero);
            var pendingRefetch = new TaskCompletionSource<HttpResponse>();
            harness.NextGetCallTask = pendingRefetch.Task;
            var refetchTask = harness.Client.GetCallAsync(StreamCallType.Livestream, "call-stopped-query-end");

            harness.SetQueryCallsResponse(("livestream", "call-stopped-query-end", true, stoppedEndedAt));
            await harness.Client.QueryCallsAsync();

            harness.EnqueueRecordingReadyEvent("livestream", "call-stopped-query-end");
            harness.Client.Update();
            Assert.That(stoppedRecordingCount, Is.EqualTo(0),
                "QueryCallsAsync observing an ended call must not clear existing StopWatching suppression.");

            pendingRefetch.SetResult(harness.CreateGetCallHttpResponse(
                "livestream", "call-stopped-query-end", backstage: true, endedAt: stoppedEndedAt));
            await refetchTask;

            harness.EnqueueRecordingReadyEvent("livestream", "call-stopped-query-end");
            harness.Client.Update();
            Assert.That(stoppedRecordingCount, Is.EqualTo(1),
                "QueryCallsAsync observing a suppressed ended call must not supersede an explicit in-flight GetCallAsync re-fetch.");

            // 5. Stopped call whose end is observed by QueryCallsAsync while a stale pre-end re-fetch is in flight
            //    must keep EndedAt/ended state and not be resurrected into reconnect restore (both GetCallAsync and GetOrCreateCallAsync).
            harness.SetGetCallResponse("livestream", "call-stopped-query-stale-get", backstage: false);
            var staleGetCall = await harness.Client.GetCallAsync(
                StreamCallType.Livestream, "call-stopped-query-stale-get");
            var staleGetRecordingCount = 0;
            staleGetCall.RecordingReady += _ => staleGetRecordingCount++;
            staleGetCall.StopWatching();

            var staleGetEndedAt = new DateTimeOffset(2026, 12, 29, 14, 4, 0, TimeSpan.Zero);
            var pendingStaleRefetchGet = new TaskCompletionSource<HttpResponse>();
            harness.NextGetCallTask = pendingStaleRefetchGet.Task;
            var staleRefetchGetTask = harness.Client.GetCallAsync(
                StreamCallType.Livestream, "call-stopped-query-stale-get");

            harness.SetQueryCallsResponse(("livestream", "call-stopped-query-stale-get", true, staleGetEndedAt));
            await harness.Client.QueryCallsAsync();
            Assert.That(staleGetCall.EndedAt, Is.EqualTo(staleGetEndedAt));
            Assert.That(staleGetCall.Backstage, Is.True);

            pendingStaleRefetchGet.SetResult(
                harness.CreateGetCallHttpResponse("livestream", "call-stopped-query-stale-get", backstage: false));
            var staleGetReturned = await staleRefetchGetTask;
            Assert.That(staleGetReturned, Is.SameAs(staleGetCall));
            Assert.That(staleGetCall.EndedAt, Is.EqualTo(staleGetEndedAt),
                "A stale pre-end GetCallAsync response after QueryCallsAsync learned EndedAt on a stopped call must not clear EndedAt.");
            Assert.That(staleGetCall.Backstage, Is.True,
                "A stale pre-end GetCallAsync response after QueryCallsAsync learned EndedAt on a stopped call must not overwrite ended call state.");

            harness.EnqueueRecordingReadyEvent("livestream", "call-stopped-query-stale-get");
            harness.Client.Update();
            Assert.That(staleGetRecordingCount, Is.EqualTo(1),
                "An explicit post-StopWatching GetCallAsync re-fetch must still clear suppression for post-end events even if its response was pre-end.");

            harness.SetGetCallResponse("livestream", "call-stopped-query-stale-create", backstage: false);
            var staleCreateCall = await harness.Client.GetOrCreateCallAsync(
                StreamCallType.Livestream, "call-stopped-query-stale-create");
            staleCreateCall.StopWatching();

            var staleCreateEndedAt = new DateTimeOffset(2026, 12, 29, 14, 5, 0, TimeSpan.Zero);
            var pendingStaleRefetchCreate = new TaskCompletionSource<HttpResponse>();
            harness.NextGetCallTask = pendingStaleRefetchCreate.Task;
            var staleRefetchCreateTask = harness.Client.GetOrCreateCallAsync(
                StreamCallType.Livestream, "call-stopped-query-stale-create");

            harness.SetQueryCallsResponse(("livestream", "call-stopped-query-stale-create", true, staleCreateEndedAt));
            await harness.Client.QueryCallsAsync();

            pendingStaleRefetchCreate.SetResult(harness.CreateGetOrCreateCallHttpResponse(
                "livestream", "call-stopped-query-stale-create", backstage: false));
            var staleCreateReturned = await staleRefetchCreateTask;
            Assert.That(staleCreateReturned, Is.SameAs(staleCreateCall));
            Assert.That(staleCreateCall.EndedAt, Is.EqualTo(staleCreateEndedAt),
                "A stale pre-end GetOrCreateCallAsync response after QueryCallsAsync learned EndedAt on a stopped call must not clear EndedAt.");
            Assert.That(staleCreateCall.Backstage, Is.True,
                "A stale pre-end GetOrCreateCallAsync response after QueryCallsAsync learned EndedAt on a stopped call must not overwrite ended call state.");

            harness.RequestedGetCallIds.Clear();
            harness.ReconnectCoordinator("conn-3");
            await Task.Yield();
            Assert.That(harness.RequestedGetCallIds, Is.Empty,
                "Calls discovered ended via QueryCallsAsync, call.updated, or direct cache update must not be restored on reconnect.");
        }

        private async Task When_stop_watching_races_in_flight_fetch_with_normalized_response_cid_expect_watch_superseded_Async()
        {
            using var harness = new LivestreamClientHarness();
            await harness.ConnectUserAsync("viewer-1", "conn-1");

            var generationMapField = typeof(StreamVideoClient).GetField("_stopWatchingGenerationByCid",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(generationMapField, Is.Not.Null);
            var generationMap = generationMapField.GetValue(harness.Client) as Dictionary<string, int>;
            Assert.That(generationMap, Is.Not.Null);

            harness.SetGetCallResponse("livestream", "call-norm", backstage: true);
            var watched = await harness.Client.GetCallAsync(StreamCallType.Livestream, "call-norm");
            Assert.That(watched.Cid, Is.EqualTo("livestream:call-norm"));

            var updatedCount = 0;
            watched.Updated += () => updatedCount++;

            // Start an in-flight fetch whose requestCid differs from the normalized response Call.Cid.
            var pendingNormalized = new TaskCompletionSource<HttpResponse>();
            harness.NextGetCallTask = pendingNormalized.Task;
            var inFlightNormalized = harness.Client.GetCallAsync(StreamCallType.Custom("Livestream"), "call-norm");

            watched.StopWatching();

            pendingNormalized.SetResult(
                harness.CreateGetCallHttpResponse("livestream", "call-norm", backstage: false));
            var returnedCall = await inFlightNormalized;
            Assert.That(returnedCall, Is.SameAs(watched),
                "Superseded cross-cid fetch must return the cached call handle.");
            Assert.That(watched.Backstage, Is.True,
                "StopWatching during an in-flight fetch whose response Cid differs from requestCid must supersede the response.");
            Assert.That(generationMap.Count, Is.EqualTo(0),
                "Stop-watching generation map must be pruned once all in-flight watch requests complete.");

            harness.EnqueueCallUpdatedEvent("livestream", "call-norm", backstage: false);
            harness.Client.Update();
            Assert.That(watched.Backstage, Is.True,
                "Superseded cross-cid fetch must not clear coordinator event suppression.");
            Assert.That(updatedCount, Is.EqualTo(0),
                "Superseded cross-cid fetch must not resume Updated events.");

            harness.RequestedGetCallIds.Clear();
            harness.ReconnectCoordinator("conn-2");
            await Task.Yield();
            Assert.That(harness.RequestedGetCallIds, Is.Empty,
                "Superseded cross-cid fetch must not re-add the call to reconnect restore.");

            // An overlapping cross-cid re-fetch started AFTER StopWatching (while an earlier fetch is still in flight
            // and the generation map still holds the call's bump) must not be falsely superseded, while the earlier
            // fetch must still be superseded when it completes later.
            harness.SetGetCallResponse("livestream", "call-other", backstage: true);
            var otherWatched = await harness.Client.GetCallAsync(StreamCallType.Livestream, "call-other");
            harness.SetGetCallResponse("livestream", "call-norm", backstage: true);
            await harness.Client.GetCallAsync(StreamCallType.Livestream, "call-norm");
            Assert.That(watched.Backstage, Is.True);

            var pendingStaleOverlap = new TaskCompletionSource<HttpResponse>();
            harness.NextGetCallTask = pendingStaleOverlap.Task;
            var staleOverlap = harness.Client.GetCallAsync(StreamCallType.Custom("Livestream"), "call-norm");

            watched.StopWatching();

            var pendingFreshOverlap = new TaskCompletionSource<HttpResponse>();
            harness.NextGetCallTask = pendingFreshOverlap.Task;
            var freshOverlap = harness.Client.GetCallAsync(StreamCallType.Custom("Livestream"), "call-norm");

            otherWatched.StopWatching();

            pendingFreshOverlap.SetResult(
                harness.CreateGetCallHttpResponse("livestream", "call-norm", backstage: false));
            await freshOverlap;
            Assert.That(watched.Backstage, Is.False,
                "A fresh cross-cid fetch started after StopWatching must apply its response even while an earlier fetch keeps the call's generation entry alive and an unrelated call stops watching.");

            pendingStaleOverlap.SetResult(
                harness.CreateGetCallHttpResponse("livestream", "call-norm", backstage: true));
            await staleOverlap;
            Assert.That(watched.Backstage, Is.False,
                "The earlier superseded cross-cid fetch completing after the fresh re-watch must not overwrite the newer state.");
            Assert.That(generationMap.Count, Is.EqualTo(0),
                "Stop-watching generation map must be pruned once all overlapping in-flight watch requests complete.");

            harness.RequestedGetCallIds.Clear();
            harness.ReconnectCoordinator("conn-3");
            await Task.Yield();
            Assert.That(harness.RequestedGetCallIds, Is.EqualTo(new[] { "call-norm" }),
                "A fresh cross-cid fetch started after StopWatching must restore the call on reconnect.");

            // Unwatched call cached via QueryCallsAsync with an in-flight cross-cid GetCallAsync / GetOrCreateCallAsync
            // must also be superseded and suppressed by StopWatching.
            watched.StopWatching();

            harness.SetQueryCallsResponse(("livestream", "call-queried-norm", true));
            var queriedResult = await harness.Client.QueryCallsAsync();
            var queriedCall = queriedResult.Calls[0];
            Assert.That(queriedCall.Cid, Is.EqualTo("livestream:call-queried-norm"));

            var queriedUpdatedCount = 0;
            queriedCall.Updated += () => queriedUpdatedCount++;

            var pendingQueriedNorm = new TaskCompletionSource<HttpResponse>();
            harness.NextGetCallTask = pendingQueriedNorm.Task;
            var inFlightQueriedNorm = harness.Client.GetCallAsync(
                StreamCallType.Custom("Livestream"), "call-queried-norm");

            queriedCall.StopWatching();

            pendingQueriedNorm.SetResult(
                harness.CreateGetCallHttpResponse("livestream", "call-queried-norm", backstage: false));
            var returnedQueried = await inFlightQueriedNorm;
            Assert.That(returnedQueried, Is.SameAs(queriedCall),
                "Superseded cross-cid GetCallAsync on an unwatched call must return the cached handle.");
            Assert.That(queriedCall.Backstage, Is.True,
                "StopWatching on an unwatched call during an in-flight cross-cid GetCallAsync must supersede the response.");

            harness.EnqueueCallUpdatedEvent("livestream", "call-queried-norm", backstage: false);
            harness.Client.Update();
            Assert.That(queriedCall.Backstage, Is.True,
                "StopWatching on an unwatched call during an in-flight cross-cid GetCallAsync must suppress coordinator updates.");
            Assert.That(queriedUpdatedCount, Is.EqualTo(0),
                "StopWatching during an in-flight cross-cid GetCallAsync must suppress Updated events.");

            harness.SetQueryCallsResponse(("livestream", "call-queried-norm-create", true));
            var queriedCreateResult = await harness.Client.QueryCallsAsync();
            var queriedCreateCall = queriedCreateResult.Calls[0];

            var pendingQueriedCreateNorm = new TaskCompletionSource<HttpResponse>();
            harness.NextGetCallTask = pendingQueriedCreateNorm.Task;
            var inFlightQueriedCreateNorm = harness.Client.GetOrCreateCallAsync(
                StreamCallType.Custom("Livestream"), "call-queried-norm-create");

            queriedCreateCall.StopWatching();

            pendingQueriedCreateNorm.SetResult(
                harness.CreateGetOrCreateCallHttpResponse("livestream", "call-queried-norm-create", backstage: false));
            await inFlightQueriedCreateNorm;
            Assert.That(queriedCreateCall.Backstage, Is.True,
                "StopWatching on an unwatched call during an in-flight cross-cid GetOrCreateCallAsync must supersede the response.");

            harness.RequestedGetCallIds.Clear();
            harness.ReconnectCoordinator("conn-4");
            await Task.Yield();
            Assert.That(harness.RequestedGetCallIds, Is.Empty,
                "Superseded cross-cid fetches on unwatched calls must not add them to reconnect restore.");

            // Normalization must preserve case sensitivity of CallId so an in-flight fetch for a differently-cased
            // CallId does not cause StopWatching on another unwatched call to suppress its events.
            harness.SetQueryCallsResponse(("livestream", "CallCaseA", true));
            var caseQueryResult = await harness.Client.QueryCallsAsync();
            var caseCallA = caseQueryResult.Calls[0];
            var caseCallAUpdatedCount = 0;
            caseCallA.Updated += () => caseCallAUpdatedCount++;

            var pendingOtherCaseId = new TaskCompletionSource<HttpResponse>();
            harness.NextGetCallTask = pendingOtherCaseId.Task;
            var inFlightOtherCaseId = harness.Client.GetCallAsync(StreamCallType.Livestream, "callcasea");

            caseCallA.StopWatching();

            pendingOtherCaseId.SetResult(
                harness.CreateGetCallHttpResponse("livestream", "callcasea", backstage: false));
            await inFlightOtherCaseId;

            harness.EnqueueCallUpdatedEvent("livestream", "CallCaseA", backstage: false);
            harness.Client.Update();
            Assert.That(caseCallA.Backstage, Is.False,
                "In-flight fetch for a differently-cased CallId must not treat StopWatching on another unwatched call as watched.");
            Assert.That(caseCallAUpdatedCount, Is.EqualTo(1),
                "Unwatched call with differently-cased CallId must still raise Updated after a no-op StopWatching.");
            Assert.That(generationMap.Count, Is.EqualTo(0),
                "Stop-watching generation map must be pruned once all in-flight watch requests complete.");
        }

        private async Task When_call_id_reused_after_ended_call_expect_ended_at_cleared_and_watched_Async()
        {
            using var harness = new LivestreamClientHarness();
            await harness.ConnectUserAsync("viewer-1", "conn-1");

            var createdAt1 = new DateTimeOffset(2026, 12, 29, 15, 0, 0, TimeSpan.Zero);
            var endedAt1 = new DateTimeOffset(2026, 12, 29, 15, 10, 0, TimeSpan.Zero);
            var createdAt2 = new DateTimeOffset(2026, 12, 29, 15, 20, 0, TimeSpan.Zero);

            // 1. Reused cid fetched via GetCallAsync with a newer CreatedAt clears EndedAt and resumes watching.
            harness.NextGetCallTask = Task.FromResult(harness.CreateGetCallHttpResponse(
                "livestream", "call-reuse-get", backstage: false, createdAt: createdAt1));
            var reusedGetCall = await harness.Client.GetCallAsync(StreamCallType.Livestream, "call-reuse-get");
            var liveStartedCount = 0;
            reusedGetCall.LiveStarted += () => liveStartedCount++;
            ((StreamCall)reusedGetCall).NotifyLiveStarted();
            Assert.That(liveStartedCount, Is.EqualTo(1),
                "Precondition: initial call instance must raise LiveStarted once.");

            harness.EnqueueCallEndedEvent("livestream", "call-reuse-get", endedAt1, createdAt: createdAt1);
            harness.Client.Update();
            Assert.That(reusedGetCall.EndedAt, Is.EqualTo(endedAt1),
                "Precondition: call.ended must populate EndedAt on the first call instance.");

            harness.NextGetCallTask = Task.FromResult(harness.CreateGetCallHttpResponse(
                "livestream", "call-reuse-get", backstage: false, createdAt: createdAt2));
            var refetchedGetCall = await harness.Client.GetCallAsync(StreamCallType.Livestream, "call-reuse-get");
            Assert.That(refetchedGetCall, Is.SameAs(reusedGetCall),
                "Reused cid fetch must update and return the cached handle for that cid.");
            Assert.That(reusedGetCall.EndedAt, Is.Null,
                "GetCallAsync returning a new call instance (newer CreatedAt) for a reused cid must clear EndedAt.");
            Assert.That(reusedGetCall.CreatedAt, Is.EqualTo(createdAt2),
                "GetCallAsync for a reused cid must update CreatedAt to the new call's timestamp.");
            Assert.That(reusedGetCall.Backstage, Is.False,
                "GetCallAsync for a reused cid must apply the new call's Backstage state.");

            ((StreamCall)reusedGetCall).NotifyLiveStarted();
            Assert.That(liveStartedCount, Is.EqualTo(2),
                "A new call instance reusing a cid must reset LiveStarted deduplication.");

            // 2. Reused cid created via GetOrCreateCallAsync (Created == true) clears EndedAt and watches on reconnect,
            //    both when CreatedAt advances and when timestamps are omitted.
            harness.NextGetCallTask = Task.FromResult(harness.CreateGetOrCreateCallHttpResponse(
                "livestream", "call-reuse-create", backstage: false, createdAt: createdAt1));
            var reusedCreateCall = await harness.Client.GetOrCreateCallAsync(
                StreamCallType.Livestream, "call-reuse-create");
            harness.EnqueueCallEndedEvent("livestream", "call-reuse-create", endedAt1, createdAt: createdAt1);
            harness.Client.Update();
            Assert.That(reusedCreateCall.EndedAt, Is.EqualTo(endedAt1),
                "Precondition: call.ended must populate EndedAt before GetOrCreateCallAsync recreates the cid.");

            harness.NextGetCallTask = Task.FromResult(harness.CreateGetOrCreateCallHttpResponse(
                "livestream", "call-reuse-create", backstage: false, createdAt: createdAt2, created: true));
            var recreatedCall = await harness.Client.GetOrCreateCallAsync(
                StreamCallType.Livestream, "call-reuse-create");
            Assert.That(recreatedCall, Is.SameAs(reusedCreateCall),
                "GetOrCreateCallAsync recreating a cid must return the cached handle.");
            Assert.That(reusedCreateCall.EndedAt, Is.Null,
                "GetOrCreateCallAsync returning a newly created call for a reused cid must clear EndedAt.");
            Assert.That(((StreamCall)reusedCreateCall).Created, Is.True,
                "GetOrCreateCallAsync recreating a cid must record Created == true.");
            Assert.That(reusedCreateCall.Backstage, Is.False,
                "GetOrCreateCallAsync recreating a cid must apply the new call's Backstage state.");

            harness.NextGetCallTask = Task.FromResult(harness.CreateGetOrCreateCallHttpResponse(
                "livestream", "call-reuse-create-no-ts", backstage: false));
            var reusedNoTsCall = await harness.Client.GetOrCreateCallAsync(
                StreamCallType.Livestream, "call-reuse-create-no-ts");
            harness.EnqueueCallEndedEvent("livestream", "call-reuse-create-no-ts", endedAt1);
            harness.Client.Update();
            Assert.That(reusedNoTsCall.EndedAt, Is.EqualTo(endedAt1),
                "Precondition: call.ended must populate EndedAt when timestamps are omitted.");

            harness.NextGetCallTask = Task.FromResult(harness.CreateGetOrCreateCallHttpResponse(
                "livestream", "call-reuse-create-no-ts", backstage: false, created: true));
            await harness.Client.GetOrCreateCallAsync(StreamCallType.Livestream, "call-reuse-create-no-ts");
            Assert.That(reusedNoTsCall.EndedAt, Is.Null,
                "GetOrCreateCallAsync with Created == true must clear EndedAt even when timestamps are default.");

            // 3. Delayed pre-end GetOrCreateCallAsync with Created == true and the SAME CreatedAt must still be
            //    treated as stale once QueryCallsAsync observed EndedAt for that same call instance.
            harness.NextGetCallTask = Task.FromResult(harness.CreateGetCallHttpResponse(
                "livestream", "call-stale-created-flag", backstage: false, createdAt: createdAt1));
            var staleCreatedCall = await harness.Client.GetCallAsync(
                StreamCallType.Livestream, "call-stale-created-flag");
            staleCreatedCall.StopWatching();

            var pendingStaleCreated = new TaskCompletionSource<HttpResponse>();
            harness.NextGetCallTask = pendingStaleCreated.Task;
            var staleCreatedTask = harness.Client.GetOrCreateCallAsync(
                StreamCallType.Livestream, "call-stale-created-flag");

            harness.SetQueryCallsResponse(("livestream", "call-stale-created-flag", true, endedAt1));
            await harness.Client.QueryCallsAsync();
            Assert.That(staleCreatedCall.EndedAt, Is.EqualTo(endedAt1),
                "Precondition: QueryCallsAsync must populate EndedAt on the stopped call.");

            pendingStaleCreated.SetResult(harness.CreateGetOrCreateCallHttpResponse(
                "livestream", "call-stale-created-flag", backstage: false, createdAt: createdAt1, created: true));
            await staleCreatedTask;
            Assert.That(staleCreatedCall.EndedAt, Is.EqualTo(endedAt1),
                "A delayed GetOrCreateCallAsync with Created == true for the same CreatedAt must not clear EndedAt.");
            Assert.That(staleCreatedCall.Backstage, Is.True,
                "A delayed GetOrCreateCallAsync for the same ended call instance must not overwrite ended state.");

            harness.RequestedGetCallIds.Clear();
            harness.ReconnectCoordinator("conn-2");
            await Task.Yield();
            Assert.That(harness.RequestedGetCallIds,
                Is.EquivalentTo(new[] { "call-reuse-get", "call-reuse-create", "call-reuse-create-no-ts" }),
                "New calls reusing ended cids must be restored on reconnect, while stale pre-end responses must not.");

            // 4. JoinCallResponseInternalDTO for a reused cid clears EndedAt so subsequent active DTOs without Session
            //    do not drop the active call's Session.
            var endedJoinCall = harness.CreateCachedCall("livestream", "call-reuse-join", backstage: true,
                endedAt: endedAt1, createdAt: createdAt1);
            Assert.That(endedJoinCall.EndedAt, Is.EqualTo(endedAt1),
                "Precondition: cached call must start ended before JoinCallResponseInternalDTO reuses its cid.");

            var joinedNewCall = harness.ApplyJoinCallResponse("livestream", "call-reuse-join", backstage: false,
                createdAt: createdAt2, created: true);
            Assert.That(joinedNewCall, Is.SameAs(endedJoinCall),
                "JoinCallResponseInternalDTO reusing a cid must update the existing cached handle.");
            Assert.That(joinedNewCall.EndedAt, Is.Null,
                "JoinCallResponseInternalDTO for a new call reusing an ended cid must clear EndedAt.");
            Assert.That(joinedNewCall.Session, Is.Not.Null,
                "JoinCallResponseInternalDTO for a reused cid must populate Session.");

            harness.RtcSession.ActiveCall = joinedNewCall;
            harness.RtcSession.CallState = CallingState.Joined;

            harness.EnqueueCallUpdatedEvent("livestream", "call-reuse-join", backstage: false,
                createdAt: createdAt2, includeSession: false);
            harness.Client.Update();
            Assert.That(joinedNewCall.EndedAt, Is.Null,
                "Active reused call must keep EndedAt null after a session-less call.updated event.");
            Assert.That(joinedNewCall.Session, Is.Not.Null,
                "An active reused call must keep its Session when a call.updated payload omits Session.");

            // 5. Coordinator call.updated preserves EndedAt for a stale pre-end payload of the same call instance
            //    and clears EndedAt when a new call instance arrives with a newer CreatedAt.
            var eventCall = harness.CreateCachedCall("livestream", "call-reuse-event", backstage: true,
                endedAt: endedAt1, createdAt: createdAt1);

            harness.EnqueueCallUpdatedEvent("livestream", "call-reuse-event", backstage: false,
                createdAt: createdAt1);
            harness.Client.Update();
            Assert.That(eventCall.EndedAt, Is.EqualTo(endedAt1),
                "A stale pre-end call.updated with the same CreatedAt must preserve EndedAt.");

            harness.EnqueueCallUpdatedEvent("livestream", "call-reuse-event", backstage: false,
                createdAt: createdAt2);
            harness.Client.Update();
            Assert.That(eventCall.EndedAt, Is.Null,
                "A call.updated with a newer CreatedAt for a reused cid must clear EndedAt.");
            Assert.That(eventCall.CreatedAt, Is.EqualTo(createdAt2),
                "A call.updated for a reused cid must update CreatedAt to the new call's timestamp.");
        }

        private async Task When_joining_with_mixed_case_call_type_expect_stop_watching_and_events_treat_call_as_joining_Async()
        {
            using var harness = new LivestreamClientHarness();
            await harness.ConnectUserAsync("viewer-1", "conn-1");

            // 1. Stopped call whose cid is in _unwatchedCallCids must still receive coordinator events while joining
            //    with a mixed-case StreamCallType.Custom key.
            harness.SetGetCallResponse("livestream", "call-join-mixed-suppressed", backstage: true);
            var stoppedCall = await harness.Client.GetCallAsync(
                StreamCallType.Livestream, "call-join-mixed-suppressed");
            var stoppedUpdatedCount = 0;
            stoppedCall.Updated += () => stoppedUpdatedCount++;
            stoppedCall.StopWatching();

            harness.RtcSession.BeginPendingJoin(new JoinCallData(
                StreamCallType.Custom("Livestream"), "call-join-mixed-suppressed",
                create: false, ring: false, notify: false));

            harness.EnqueueCallUpdatedEvent("livestream", "call-join-mixed-suppressed", backstage: false);
            harness.Client.Update();
            Assert.That(stoppedCall.Backstage, Is.False,
                "Coordinator events for a joining call with a mixed-case custom call type must not be suppressed.");
            Assert.That(stoppedUpdatedCount, Is.EqualTo(1),
                "Updated must fire for a joining call with a mixed-case custom call type even if previously stopped.");

            // 2. StopWatching while joining with a mixed-case custom call type must untrack reconnect restore without
            //    suppressing coordinator events for the joining call.
            harness.SetGetCallResponse("livestream", "call-join-mixed-watched", backstage: true);
            var watchedCall = await harness.Client.GetCallAsync(
                StreamCallType.Livestream, "call-join-mixed-watched");
            var watchedUpdatedCount = 0;
            watchedCall.Updated += () => watchedUpdatedCount++;

            harness.RtcSession.BeginPendingJoin(new JoinCallData(
                StreamCallType.Custom("Livestream"), "call-join-mixed-watched",
                create: false, ring: false, notify: false));

            watchedCall.StopWatching();

            harness.EnqueueCallUpdatedEvent("livestream", "call-join-mixed-watched", backstage: false);
            harness.Client.Update();
            Assert.That(watchedCall.Backstage, Is.False,
                "StopWatching during a mixed-case custom call-type join must not suppress joining-call events.");
            Assert.That(watchedUpdatedCount, Is.EqualTo(1),
                "Updated must still fire after StopWatching during a mixed-case custom call-type join.");

            harness.RtcSession.CallState = CallingState.Left;
            harness.RequestedGetCallIds.Clear();
            harness.ReconnectCoordinator("conn-2");
            await Task.Yield();
            Assert.That(harness.RequestedGetCallIds, Is.Empty,
                "StopWatching during a mixed-case custom call-type join must still remove the call from reconnect restore.");
        }

        private async Task When_concurrent_recordings_run_expect_recording_stays_true_until_last_type_stops_or_fails_Async()
        {
            using var harness = new LivestreamClientHarness();
            await harness.ConnectUserAsync("host-1", "conn-1");

            var call = harness.CreateCachedCall("livestream", "rec-concurrent", backstage: false);
            Assert.That(call.Recording, Is.False, "Precondition: Recording starts false.");

            var eventOrder = new List<string>();
            var startedEvents = new List<CallRecordingEvent>();
            var stoppedEvents = new List<CallRecordingEvent>();
            var failedEvents = new List<CallRecordingEvent>();

            call.Updated += () => eventOrder.Add("updated:" + call.Recording);
            call.RecordingStarted += evt =>
            {
                startedEvents.Add(evt);
                eventOrder.Add("started:" + evt.RecordingType.Value + ":" + call.Recording);
            };
            call.RecordingStopped += evt =>
            {
                stoppedEvents.Add(evt);
                eventOrder.Add("stopped:" + evt.RecordingType.Value + ":" + call.Recording);
            };
            call.RecordingFailed += evt =>
            {
                failedEvents.Add(evt);
                eventOrder.Add("failed:" + evt.RecordingType.Value + ":" + call.Recording);
            };

            var t1 = new DateTimeOffset(2026, 12, 29, 10, 0, 0, TimeSpan.Zero);
            var t2 = new DateTimeOffset(2026, 12, 29, 10, 1, 0, TimeSpan.Zero);
            var t3 = new DateTimeOffset(2026, 12, 29, 10, 2, 0, TimeSpan.Zero);
            var t4 = new DateTimeOffset(2026, 12, 29, 10, 3, 0, TimeSpan.Zero);
            var t5 = new DateTimeOffset(2026, 12, 29, 10, 4, 0, TimeSpan.Zero);
            var t6 = new DateTimeOffset(2026, 12, 29, 10, 5, 0, TimeSpan.Zero);

            // Start composite (using null recording_type to verify fallback to Composite) + start raw.
            harness.EnqueueRecordingStartedEvent("livestream", "rec-concurrent", null, "eg-comp-1", t1);
            harness.EnqueueRecordingStartedEvent("livestream", "rec-concurrent", "raw", "eg-raw-1", t2);
            harness.Client.Update();

            Assert.That(call.Recording, Is.True, "Recording must be true while composite and raw run.");
            Assert.That(startedEvents.Count, Is.EqualTo(2), "Both RecordingStarted events must fire.");
            Assert.That(startedEvents[0].RecordingType, Is.EqualTo(RecordingType.Composite),
                "Null recording_type on recording_started must default to Composite.");
            Assert.That(startedEvents[0].EgressId, Is.EqualTo("eg-comp-1"),
                "RecordingStarted must carry egress_id.");
            Assert.That(startedEvents[0].CreatedAt, Is.EqualTo(t1),
                "RecordingStarted must carry created_at.");
            Assert.That(startedEvents[1].RecordingType, Is.EqualTo(RecordingType.Raw),
                "Second RecordingStarted must carry Raw.");
            Assert.That(startedEvents[1].EgressId, Is.EqualTo("eg-raw-1"),
                "Second RecordingStarted must carry its egress_id.");

            // Stop raw while composite is still running -> Recording stays true, no Updated.
            harness.EnqueueRecordingStoppedEvent("livestream", "rec-concurrent", "raw", "eg-raw-1", t3);
            harness.Client.Update();

            Assert.That(call.Recording, Is.True,
                "Stopping raw recording while composite is active must keep Recording true.");
            Assert.That(stoppedEvents.Count, Is.EqualTo(1), "RecordingStopped must fire for raw.");
            Assert.That(stoppedEvents[0].RecordingType, Is.EqualTo(RecordingType.Raw),
                "RecordingStopped must report Raw.");
            Assert.That(stoppedEvents[0].EgressId, Is.EqualTo("eg-raw-1"),
                "RecordingStopped must carry egress_id.");
            Assert.That(stoppedEvents[0].CreatedAt, Is.EqualTo(t3),
                "RecordingStopped must carry created_at.");

            // Restart raw then fail raw while composite is still running -> Recording stays true.
            harness.EnqueueRecordingStartedEvent("livestream", "rec-concurrent", "raw", "eg-raw-2", t4);
            harness.EnqueueRecordingFailedEvent("livestream", "rec-concurrent", "raw", "eg-raw-2", t5);
            harness.Client.Update();

            Assert.That(call.Recording, Is.True,
                "Failing raw recording while composite is active must keep Recording true.");
            Assert.That(failedEvents.Count, Is.EqualTo(1), "RecordingFailed must fire for raw.");
            Assert.That(failedEvents[0].RecordingType, Is.EqualTo(RecordingType.Raw),
                "RecordingFailed must report Raw.");
            Assert.That(failedEvents[0].EgressId, Is.EqualTo("eg-raw-2"),
                "RecordingFailed must carry egress_id.");
            Assert.That(failedEvents[0].CreatedAt, Is.EqualTo(t5),
                "RecordingFailed must carry created_at.");

            // Stop composite (last active type) -> Recording becomes false, Updated fires before RecordingStopped.
            harness.EnqueueRecordingStoppedEvent("livestream", "rec-concurrent", "composite", "eg-comp-1", t6);
            harness.Client.Update();

            Assert.That(call.Recording, Is.False,
                "Stopping the last active recording type must set Recording to false.");
            Assert.That(eventOrder, Is.EqualTo(new[]
            {
                "updated:True",
                "started:composite:True",
                "started:raw:True",
                "stopped:raw:True",
                "started:raw:True",
                "failed:raw:True",
                "updated:False",
                "stopped:composite:False"
            }), "Updated must fire only when aggregate Recording flips, always before the lifecycle event.");

            // Unknown future recording type must be tracked independently without breaking.
            harness.EnqueueRecordingStartedEvent("livestream", "rec-concurrent", "frame", "eg-frame-1", t6);
            harness.Client.Update();
            Assert.That(call.Recording, Is.True, "Unknown future recording type must set Recording true.");

            harness.EnqueueRecordingStoppedEvent("livestream", "rec-concurrent", "composite", "eg-comp-2", t6);
            harness.Client.Update();
            Assert.That(call.Recording, Is.True,
                "Stopping composite must not clear an active unknown future recording type.");

            harness.EnqueueRecordingStoppedEvent("livestream", "rec-concurrent", "frame", "eg-frame-1", t6);
            harness.Client.Update();
            Assert.That(call.Recording, Is.False,
                "Stopping the unknown future recording type must clear Recording.");
        }

        private async Task
            When_overlapping_same_type_egresses_or_mixed_case_events_arrive_expect_recording_tracks_each_egress_Async()
        {
            using var harness = new LivestreamClientHarness();
            await harness.ConnectUserAsync("host-1", "conn-1");

            var call = harness.CreateCachedCall("livestream", "rec-egress", backstage: false);
            var now = new DateTimeOffset(2026, 12, 29, 11, 0, 0, TimeSpan.Zero);

            // 1. Overlapping same-type recordings tracked independently by EgressId.
            harness.EnqueueRecordingStartedEvent("livestream", "rec-egress", "raw", "eg-raw-1", now);
            harness.EnqueueRecordingStartedEvent("livestream", "rec-egress", "raw", "eg-raw-2", now.AddSeconds(1));
            harness.Client.Update();
            Assert.That(call.Recording, Is.True, "Recording must be true when two raw egresses are running.");

            harness.EnqueueRecordingStoppedEvent("livestream", "rec-egress", "raw", "eg-raw-1", now.AddSeconds(2));
            harness.Client.Update();
            Assert.That(call.Recording, Is.True,
                "Stopping the first raw egress must keep Recording true while the second raw egress is active.");

            // Duplicate stop for eg-raw-1 and unrelated failed egress must not clear eg-raw-2.
            harness.EnqueueRecordingStoppedEvent("livestream", "rec-egress", "raw", "eg-raw-1", now.AddSeconds(3));
            harness.EnqueueRecordingFailedEvent("livestream", "rec-egress", "raw", "eg-raw-99", now.AddSeconds(4));
            harness.Client.Update();
            Assert.That(call.Recording, Is.True,
                "Duplicate or unrelated egress stop/fail events must not clear an active same-type egress.");

            // Refresh with egress raw_recording running must preserve tracked egress IDs.
            harness.EnqueueCallUpdatedEvent("livestream", "rec-egress", backstage: false,
                recording: true,
                egress: new EgressResponseInternalDTO
                {
                    RawRecording = new EgressRecordingResponseInternalDTO { Status = "running" }
                });
            harness.Client.Update();
            Assert.That(call.Recording, Is.True, "Call refresh with raw_recording running must keep Recording true.");

            harness.EnqueueRecordingStoppedEvent("livestream", "rec-egress", "raw", "eg-raw-98", now.AddSeconds(5));
            harness.Client.Update();
            Assert.That(call.Recording, Is.True,
                "Unrelated egress stop after a call refresh must not clear the still-tracked active egress.");

            harness.EnqueueRecordingStoppedEvent("livestream", "rec-egress", "raw", "eg-raw-2", now.AddSeconds(6));
            harness.Client.Update();
            Assert.That(call.Recording, Is.False,
                "Stopping the last active raw egress must flip Recording to false.");

            // 2. Optimistic StartRecordingAsync upgraded by WS started, then restart race (new start before old stop).
            await call.StartRecordingAsync();
            Assert.That(call.Recording, Is.True, "Optimistic StartRecordingAsync must set Recording true.");

            harness.EnqueueRecordingStartedEvent("livestream", "rec-egress", "composite", "eg-comp-1",
                now.AddSeconds(6));
            harness.EnqueueRecordingStartedEvent("livestream", "rec-egress", "composite", "eg-comp-2",
                now.AddSeconds(7));
            harness.EnqueueRecordingStoppedEvent("livestream", "rec-egress", "composite", "eg-comp-1",
                now.AddSeconds(8));
            harness.Client.Update();
            Assert.That(call.Recording, Is.True,
                "Delayed stop for previous composite egress must keep Recording true while restarted egress runs.");

            harness.EnqueueRecordingStoppedEvent("livestream", "rec-egress", "composite", "eg-comp-2",
                now.AddSeconds(9));
            harness.Client.Update();
            Assert.That(call.Recording, Is.False,
                "Stopping the restarted composite egress must clear Recording without leaving optimistic state behind.");

            // 3. Mixed-case and whitespace recording_type values normalize consistently across start and stop.
            CallRecordingEvent startedEvt = null;
            CallRecordingEvent stoppedEvt = null;
            call.RecordingStarted += evt => startedEvt = evt;
            call.RecordingStopped += evt => stoppedEvt = evt;

            harness.EnqueueRecordingStartedEvent("livestream", "rec-egress", " RAW ", "eg-case-1",
                now.AddSeconds(10));
            harness.Client.Update();
            Assert.That(call.Recording, Is.True, "Mixed-case/padded raw start must set Recording true.");
            Assert.That(startedEvt?.RecordingType, Is.EqualTo(RecordingType.Raw),
                "Started event must normalize ' RAW ' to RecordingType.Raw.");

            harness.EnqueueRecordingStoppedEvent("livestream", "rec-egress", "raw", "eg-case-1",
                now.AddSeconds(11));
            harness.Client.Update();
            Assert.That(call.Recording, Is.False,
                "Lowercase raw stop must match normalized start and clear Recording.");
            Assert.That(stoppedEvt?.RecordingType, Is.EqualTo(RecordingType.Raw),
                "Stopped event must report RecordingType.Raw.");
        }

        private async Task When_joining_mid_recording_with_egress_status_expect_active_types_hydrated_Async()
        {
            using var harness = new LivestreamClientHarness();
            await harness.ConnectUserAsync("viewer-1", "conn-1");

            // 1. Join mid-recording with egress composite + individual running, raw stopped.
            var callWithEgress = harness.CreateCachedCall("livestream", "mid-rec-egress", backstage: false,
                recording: true,
                egress: new EgressResponseInternalDTO
                {
                    CompositeRecording = new EgressRecordingResponseInternalDTO { Status = "running" },
                    IndividualRecording = new EgressRecordingResponseInternalDTO { Status = "running" },
                    RawRecording = new EgressRecordingResponseInternalDTO { Status = "stopped" }
                });

            Assert.That(callWithEgress.Recording, Is.True,
                "Hydrating running egress recording statuses must set Recording to true.");

            harness.EnqueueRecordingStoppedEvent("livestream", "mid-rec-egress", "composite", "eg-1",
                DateTimeOffset.UtcNow);
            harness.Client.Update();
            Assert.That(callWithEgress.Recording, Is.True,
                "Stopping composite must keep Recording true while hydrated individual recording is running.");

            harness.EnqueueRecordingStoppedEvent("livestream", "mid-rec-egress", "individual", "eg-2",
                DateTimeOffset.UtcNow);
            harness.Client.Update();
            Assert.That(callWithEgress.Recording, Is.False,
                "Stopping the last hydrated running type must clear Recording.");

            // 2. Single explicit hydrated type: stopping an unrelated type must keep Recording true.
            var callSingleHydrated = harness.CreateCachedCall("livestream", "mid-rec-single-composite",
                backstage: false,
                recording: true,
                egress: new EgressResponseInternalDTO
                {
                    CompositeRecording = new EgressRecordingResponseInternalDTO { Status = "running" }
                });
            Assert.That(callSingleHydrated.Recording, Is.True,
                "Hydrating running composite_recording must set Recording to true.");

            harness.EnqueueRecordingStoppedEvent("livestream", "mid-rec-single-composite", "raw", "eg-3",
                DateTimeOffset.UtcNow);
            harness.Client.Update();
            Assert.That(callSingleHydrated.Recording, Is.True,
                "Stopping raw must not clear explicitly hydrated Composite recording.");

            harness.EnqueueRecordingStoppedEvent("livestream", "mid-rec-single-composite", "composite", "eg-4",
                DateTimeOffset.UtcNow);
            harness.Client.Update();
            Assert.That(callSingleHydrated.Recording, Is.False,
                "Stopping composite must clear explicitly hydrated Composite recording.");

            // 3. Untyped fallback (dto.Recording == true with egress absent): any typed stop or StopRecordingAsync
            //    must clear Recording rather than leaving a phantom Composite placeholder stuck true.
            var callFallbackComposite = harness.CreateCachedCall("livestream", "mid-rec-fallback-comp",
                backstage: false, recording: true, egress: null);
            Assert.That(callFallbackComposite.Recording, Is.True,
                "Fallback hydration must set Recording true when dto.Recording is true and egress is absent.");

            harness.EnqueueRecordingStoppedEvent("livestream", "mid-rec-fallback-comp", "composite", "eg-5",
                DateTimeOffset.UtcNow);
            harness.Client.Update();
            Assert.That(callFallbackComposite.Recording, Is.False,
                "Stopping composite must clear untyped fallback recording.");

            var callFallbackIndividual = harness.CreateCachedCall("livestream", "mid-rec-fallback-ind",
                backstage: false, recording: true, egress: null);
            Assert.That(callFallbackIndividual.Recording, Is.True,
                "Fallback hydration must set Recording true when dto.Recording is true and egress is absent.");

            harness.EnqueueRecordingStoppedEvent("livestream", "mid-rec-fallback-ind", "individual", "eg-6",
                DateTimeOffset.UtcNow);
            harness.Client.Update();
            Assert.That(callFallbackIndividual.Recording, Is.False,
                "Stopping individual must clear untyped fallback recording without leaving Recording stuck true.");

            var callFallbackStopAsync = harness.CreateCachedCall("livestream", "mid-rec-fallback-stop-async",
                backstage: false, recording: true, egress: null);
            await callFallbackStopAsync.StopRecordingAsync();
            Assert.That(callFallbackStopAsync.Recording, Is.False,
                "StopRecordingAsync must clear untyped fallback recording optimistically.");
        }

        private async Task
            When_hydrating_recording_true_with_non_running_egress_expect_recording_preserved_until_cleared_Async()
        {
            using var harness = new LivestreamClientHarness();
            await harness.ConnectUserAsync("viewer-1", "conn-1");
            var now = new DateTimeOffset(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);

            // 1. Transitional status (e.g. "starting") alongside dto.Recording == true must preserve Recording == true,
            //    and a subsequent WS recording_started + recording_stopped with an egress ID must clear cleanly.
            var callStarting = harness.CreateCachedCall("livestream", "mid-rec-starting", backstage: false,
                recording: true,
                egress: new EgressResponseInternalDTO
                {
                    CompositeRecording = new EgressRecordingResponseInternalDTO { Status = "starting" }
                });
            Assert.That(callStarting.Recording, Is.True,
                "Hydrating dto.Recording == true with transitional non-running egress status must keep Recording true.");

            harness.EnqueueRecordingStartedEvent("livestream", "mid-rec-starting", "composite", "eg-start-1", now);
            harness.Client.Update();
            Assert.That(callStarting.Recording, Is.True,
                "Promoting hydrated Composite recording to a concrete egress ID must keep Recording true.");

            harness.EnqueueRecordingStoppedEvent("livestream", "mid-rec-starting", "composite", "eg-start-1",
                now.AddSeconds(1));
            harness.Client.Update();
            Assert.That(callStarting.Recording, Is.False,
                "Stopping the promoted egress ID must clear Recording without leaving hydrated state stuck true.");

            // 2. Non-running egress sub-object alongside dto.Recording == true (e.g. another backend type such as
            //    frame recording is active) must preserve Recording == true until dto.Recording flips false.
            var callOtherType = harness.CreateCachedCall("livestream", "mid-rec-other-type", backstage: false,
                recording: true,
                egress: new EgressResponseInternalDTO
                {
                    CompositeRecording = new EgressRecordingResponseInternalDTO { Status = "stopped" }
                });
            Assert.That(callOtherType.Recording, Is.True,
                "Hydrating dto.Recording == true with stopped known egress sub-objects must keep Recording true.");

            harness.EnqueueCallUpdatedEvent("livestream", "mid-rec-other-type", backstage: false,
                recording: false,
                egress: new EgressResponseInternalDTO
                {
                    CompositeRecording = new EgressRecordingResponseInternalDTO { Status = "stopped" }
                });
            harness.Client.Update();
            Assert.That(callOtherType.Recording, Is.False,
                "Refreshing with dto.Recording == false and no running egress must clear fallback Recording state.");

            // 3. Refresh with stopped known egress sub-objects while a custom recording type is already tracked
            //    must keep that custom type intact without adding a phantom fallback.
            var callCustom = harness.CreateCachedCall("livestream", "mid-rec-custom-refresh", backstage: false);
            harness.EnqueueRecordingStartedEvent("livestream", "mid-rec-custom-refresh", "frame", "eg-frame-1", now);
            harness.Client.Update();
            Assert.That(callCustom.Recording, Is.True,
                "Precondition: custom frame recording must set Recording true.");

            harness.EnqueueCallUpdatedEvent("livestream", "mid-rec-custom-refresh", backstage: false,
                recording: true,
                egress: new EgressResponseInternalDTO
                {
                    CompositeRecording = new EgressRecordingResponseInternalDTO { Status = "stopped" }
                });
            harness.Client.Update();
            Assert.That(callCustom.Recording, Is.True,
                "Call refresh with stopped composite egress and dto.Recording == true must keep active custom type.");

            harness.EnqueueRecordingStoppedEvent("livestream", "mid-rec-custom-refresh", "frame", "eg-frame-1",
                now.AddSeconds(2));
            harness.Client.Update();
            Assert.That(callCustom.Recording, Is.False,
                "Stopping the custom frame recording must clear Recording cleanly without phantom fallback.");

            // 4. Transitional non-composite recording (composite stopped, individual starting) promoted by typed
            //    recording_started and cleared by typed recording_stopped must flip Recording to false.
            var callIndStarting = harness.CreateCachedCall("livestream", "mid-rec-ind-starting", backstage: false,
                recording: true,
                egress: new EgressResponseInternalDTO
                {
                    CompositeRecording = new EgressRecordingResponseInternalDTO { Status = "stopped" },
                    IndividualRecording = new EgressRecordingResponseInternalDTO { Status = "starting" }
                });
            Assert.That(callIndStarting.Recording, Is.True,
                "Hydrating dto.Recording == true with individual starting must keep Recording true.");

            var indOrder = new List<string>();
            callIndStarting.Updated += () => indOrder.Add("updated:" + callIndStarting.Recording);
            callIndStarting.RecordingStarted += evt => indOrder.Add("started:" + evt.RecordingType.Value);
            callIndStarting.RecordingStopped += evt => indOrder.Add("stopped:" + evt.RecordingType.Value);

            harness.EnqueueRecordingStartedEvent("livestream", "mid-rec-ind-starting", "individual", "eg-ind-1",
                now.AddSeconds(3));
            harness.EnqueueRecordingStoppedEvent("livestream", "mid-rec-ind-starting", "individual", "eg-ind-1",
                now.AddSeconds(4));
            harness.Client.Update();
            Assert.That(callIndStarting.Recording, Is.False,
                "Stopping individual after transitional hydration + typed start must clear Recording.");
            Assert.That(indOrder, Is.EqualTo(new[] { "started:individual", "updated:False", "stopped:individual" }),
                "Updated must fire before RecordingStopped when the transitional individual recording stops.");

            // 5. Transitional non-composite recording failing before recording_started arrives must clear Recording.
            var callIndFailed = harness.CreateCachedCall("livestream", "mid-rec-ind-failed", backstage: false,
                recording: true,
                egress: new EgressResponseInternalDTO
                {
                    CompositeRecording = new EgressRecordingResponseInternalDTO { Status = "stopped" },
                    IndividualRecording = new EgressRecordingResponseInternalDTO { Status = "starting" }
                });
            harness.EnqueueRecordingFailedEvent("livestream", "mid-rec-ind-failed", "individual", "eg-ind-fail",
                now.AddSeconds(5));
            harness.Client.Update();
            Assert.That(callIndFailed.Recording, Is.False,
                "Failing a transitional individual recording must clear untyped fallback Recording state.");

            // 6. Custom/unknown type hydrated via dto.Recording == true (with composite stopped) must clear directly
            //    on its typed recording_stopped event without waiting for a call.updated(recording: false).
            var callCustomHydrated = harness.CreateCachedCall("livestream", "mid-rec-custom-hydrated",
                backstage: false,
                recording: true,
                egress: new EgressResponseInternalDTO
                {
                    CompositeRecording = new EgressRecordingResponseInternalDTO { Status = "stopped" }
                });
            Assert.That(callCustomHydrated.Recording, Is.True,
                "Precondition: hydrated unknown recording type must set Recording true.");

            harness.EnqueueRecordingStoppedEvent("livestream", "mid-rec-custom-hydrated", "frame", "eg-frame-2",
                now.AddSeconds(6));
            harness.Client.Update();
            Assert.That(callCustomHydrated.Recording, Is.False,
                "Typed recording_stopped for a hydrated custom recording must clear Recording directly.");
        }

        private async Task
            When_partial_or_transitional_egress_refresh_arrives_expect_tracked_recordings_preserved_Async()
        {
            using var harness = new LivestreamClientHarness();
            await harness.ConnectUserAsync("host-1", "conn-1");
            var now = new DateTimeOffset(2026, 12, 29, 13, 0, 0, TimeSpan.Zero);

            // 1. Partial egress snapshot with only composite_recording stopped must not drop WS-tracked raw recording
            //    or replace it with an untyped fallback.
            var callPartialStopped = harness.CreateCachedCall("livestream", "rec-partial-stopped", backstage: false);
            harness.EnqueueRecordingStartedEvent("livestream", "rec-partial-stopped", "raw", "eg-raw-1", now);
            harness.Client.Update();
            Assert.That(callPartialStopped.Recording, Is.True,
                "Precondition: WS raw recording must set Recording true.");

            harness.EnqueueCallUpdatedEvent("livestream", "rec-partial-stopped", backstage: false,
                recording: true,
                egress: new EgressResponseInternalDTO
                {
                    CompositeRecording = new EgressRecordingResponseInternalDTO { Status = "stopped" }
                });
            harness.Client.Update();
            Assert.That(callPartialStopped.Recording, Is.True,
                "Partial egress refresh omitting raw_recording must keep Recording true.");

            harness.EnqueueRecordingStoppedEvent("livestream", "rec-partial-stopped", "raw", "eg-raw-unrelated",
                now.AddSeconds(1));
            harness.Client.Update();
            Assert.That(callPartialStopped.Recording, Is.True,
                "Unrelated raw egress stop must not clear preserved eg-raw-1.");

            harness.EnqueueRecordingStoppedEvent("livestream", "rec-partial-stopped", "raw", "eg-raw-1",
                now.AddSeconds(2));
            harness.Client.Update();
            Assert.That(callPartialStopped.Recording, Is.False,
                "Stopping preserved eg-raw-1 after partial egress refresh must clear Recording cleanly.");

            // 2. Partial egress snapshot with only composite_recording running must preserve WS-tracked raw recording.
            var callPartialRunning = harness.CreateCachedCall("livestream", "rec-partial-running", backstage: false);
            harness.EnqueueRecordingStartedEvent("livestream", "rec-partial-running", "raw", "eg-raw-2", now);
            harness.Client.Update();

            harness.EnqueueCallUpdatedEvent("livestream", "rec-partial-running", backstage: false,
                recording: true,
                egress: new EgressResponseInternalDTO
                {
                    CompositeRecording = new EgressRecordingResponseInternalDTO { Status = "running" }
                });
            harness.Client.Update();

            harness.EnqueueRecordingStoppedEvent("livestream", "rec-partial-running", "composite", "eg-comp-1",
                now.AddSeconds(3));
            harness.Client.Update();
            Assert.That(callPartialRunning.Recording, Is.True,
                "Stopping composite must keep Recording true because omitted raw_recording remained tracked.");

            harness.EnqueueRecordingStoppedEvent("livestream", "rec-partial-running", "raw", "eg-raw-2",
                now.AddSeconds(4));
            harness.Client.Update();
            Assert.That(callPartialRunning.Recording, Is.False,
                "Stopping preserved raw recording must clear Recording.");

            // 3. Blank or transitional ("starting" / "stopping") egress status must not drop tracked egress IDs.
            var callTransitional = harness.CreateCachedCall("livestream", "rec-transitional-refresh",
                backstage: false);
            harness.EnqueueRecordingStartedEvent("livestream", "rec-transitional-refresh", "raw", "eg-raw-3", now);
            harness.Client.Update();

            harness.EnqueueCallUpdatedEvent("livestream", "rec-transitional-refresh", backstage: false,
                recording: true,
                egress: new EgressResponseInternalDTO
                {
                    RawRecording = new EgressRecordingResponseInternalDTO { Status = "" }
                });
            harness.EnqueueCallUpdatedEvent("livestream", "rec-transitional-refresh", backstage: false,
                recording: true,
                egress: new EgressResponseInternalDTO
                {
                    RawRecording = new EgressRecordingResponseInternalDTO { Status = "starting" }
                });
            harness.EnqueueCallUpdatedEvent("livestream", "rec-transitional-refresh", backstage: false,
                recording: true,
                egress: new EgressResponseInternalDTO
                {
                    RawRecording = new EgressRecordingResponseInternalDTO { Status = "stopping" }
                });
            harness.Client.Update();
            Assert.That(callTransitional.Recording, Is.True,
                "Blank or transitional raw_recording statuses must preserve active raw recording.");

            harness.EnqueueRecordingStoppedEvent("livestream", "rec-transitional-refresh", "raw", "eg-raw-wrong",
                now.AddSeconds(5));
            harness.Client.Update();
            Assert.That(callTransitional.Recording, Is.True,
                "Unrelated egress stop must not clear raw egress ID preserved across transitional refreshes.");

            harness.EnqueueRecordingStoppedEvent("livestream", "rec-transitional-refresh", "raw", "eg-raw-3",
                now.AddSeconds(6));
            harness.Client.Update();
            Assert.That(callTransitional.Recording, Is.False,
                "Stopping the preserved raw egress ID must clear Recording.");

            // 4. Explicit non-running status ("stopped") on a present sub-object must remove only that type.
            var callExplicitStop = harness.CreateCachedCall("livestream", "rec-explicit-stop", backstage: false);
            harness.EnqueueRecordingStartedEvent("livestream", "rec-explicit-stop", "composite", "eg-comp-4", now);
            harness.EnqueueRecordingStartedEvent("livestream", "rec-explicit-stop", "raw", "eg-raw-4", now);
            harness.Client.Update();

            harness.EnqueueCallUpdatedEvent("livestream", "rec-explicit-stop", backstage: false,
                recording: true,
                egress: new EgressResponseInternalDTO
                {
                    CompositeRecording = new EgressRecordingResponseInternalDTO { Status = "stopped" }
                });
            harness.Client.Update();
            Assert.That(callExplicitStop.Recording, Is.True,
                "Explicitly stopped composite_recording must keep omitted raw recording active.");

            harness.EnqueueRecordingStoppedEvent("livestream", "rec-explicit-stop", "raw", "eg-raw-4",
                now.AddSeconds(7));
            harness.Client.Update();
            Assert.That(callExplicitStop.Recording, Is.False,
                "Stopping raw after composite_recording was explicitly marked stopped must clear Recording.");
        }

        private async Task When_calling_start_and_stop_recording_async_expect_only_composite_updated_optimistically_Async()
        {
            using var harness = new LivestreamClientHarness();
            await harness.ConnectUserAsync("host-1", "conn-1");

            var call = harness.CreateCachedCall("livestream", "rec-optimistic", backstage: false);
            harness.EnqueueRecordingStartedEvent("livestream", "rec-optimistic", "raw", "eg-raw-1",
                DateTimeOffset.UtcNow);
            harness.Client.Update();
            Assert.That(call.Recording, Is.True, "Precondition: raw recording is active.");

            await call.StartRecordingAsync();
            Assert.That(call.Recording, Is.True, "StartRecordingAsync must keep Recording true.");

            await call.StopRecordingAsync();
            Assert.That(call.Recording, Is.True,
                "StopRecordingAsync must only optimistically remove Composite, leaving active raw recording intact.");

            harness.EnqueueRecordingStoppedEvent("livestream", "rec-optimistic", "raw", "eg-raw-1",
                DateTimeOffset.UtcNow);
            harness.Client.Update();
            Assert.That(call.Recording, Is.False,
                "Stopping the remaining raw recording must clear Recording.");
        }

        private async Task When_recording_ready_and_list_recordings_arrive_expect_recording_type_and_session_id_Async()
        {
            using var harness = new LivestreamClientHarness();
            await harness.ConnectUserAsync("host-1", "conn-1");

            var call = harness.CreateCachedCall("livestream", "rec-ready-list", backstage: false);
            var received = new List<CallRecording>();
            call.RecordingReady += rec => received.Add(rec);

            // RecordingReady with recording_type on call_recording and session_id.
            harness.EnqueueRecordingReadyEvent("livestream", "rec-ready-list",
                recordingType: "individual", sessionId: "sess-ind-1", eventRecordingType: "individual");
            // RecordingReady with recording_type only on event wrapper (fallback).
            harness.EnqueueRecordingReadyEvent("livestream", "rec-ready-list",
                recordingType: null, sessionId: "sess-raw-2", eventRecordingType: "raw");
            // Legacy RecordingReady with recording_type omitted on both payload and wrapper -> defaults to Composite.
            harness.EnqueueRecordingReadyEvent("livestream", "rec-ready-list",
                recordingType: null, sessionId: "sess-legacy-3", eventRecordingType: null);
            harness.Client.Update();

            Assert.That(received.Count, Is.EqualTo(3), "All three RecordingReady events must fire.");
            Assert.That(received[0].RecordingType, Is.EqualTo(RecordingType.Individual),
                "RecordingReady must carry RecordingType from call_recording.");
            Assert.That(received[0].SessionId, Is.EqualTo("sess-ind-1"),
                "RecordingReady must carry SessionId from call_recording.");
            Assert.That(received[1].RecordingType, Is.EqualTo(RecordingType.Raw),
                "RecordingReady must fall back to event-level recording_type when call_recording omits it.");
            Assert.That(received[1].SessionId, Is.EqualTo("sess-raw-2"),
                "Second RecordingReady must carry SessionId.");
            Assert.That(received[2].RecordingType, Is.EqualTo(RecordingType.Composite),
                "Legacy RecordingReady without recording_type must default to Composite.");
            Assert.That(received[2].SessionId, Is.EqualTo("sess-legacy-3"),
                "Third RecordingReady must carry SessionId.");

            // ListRecordingsAsync carries RecordingType and SessionId (defaulting missing type to Composite).
            harness.SetListRecordingsResponse(new List<CallRecordingInternalDTO>
            {
                new CallRecordingInternalDTO
                {
                    Filename = "comp.mp4",
                    Url = "https://example.invalid/comp.mp4",
                    StartTime = new DateTimeOffset(2026, 12, 29, 10, 0, 0, TimeSpan.Zero),
                    EndTime = new DateTimeOffset(2026, 12, 29, 10, 5, 0, TimeSpan.Zero),
                    RecordingType = "composite",
                    SessionId = "sess-list-1"
                },
                new CallRecordingInternalDTO
                {
                    Filename = "raw.mp4",
                    Url = "https://example.invalid/raw.mp4",
                    StartTime = new DateTimeOffset(2026, 12, 29, 10, 1, 0, TimeSpan.Zero),
                    RecordingType = "raw",
                    SessionId = "sess-list-2"
                },
                new CallRecordingInternalDTO
                {
                    Filename = "legacy.mp4",
                    Url = "https://example.invalid/legacy.mp4",
                    StartTime = new DateTimeOffset(2026, 12, 29, 10, 2, 0, TimeSpan.Zero),
                    SessionId = "sess-list-3"
                }
            });

            var recordings = await call.ListRecordingsAsync();
            Assert.That(recordings.Count, Is.EqualTo(3), "ListRecordingsAsync must return all recordings.");
            Assert.That(recordings[0].RecordingType, Is.EqualTo(RecordingType.Composite),
                "First listed recording must expose Composite RecordingType.");
            Assert.That(recordings[0].SessionId, Is.EqualTo("sess-list-1"),
                "First listed recording must expose SessionId.");
            Assert.That(recordings[1].RecordingType, Is.EqualTo(RecordingType.Raw),
                "Second listed recording must expose Raw RecordingType.");
            Assert.That(recordings[1].SessionId, Is.EqualTo("sess-list-2"),
                "Second listed recording must expose SessionId.");
            Assert.That(recordings[2].RecordingType, Is.EqualTo(RecordingType.Composite),
                "Legacy listed recording without recording_type must default to Composite.");
            Assert.That(recordings[2].SessionId, Is.EqualTo("sess-list-3"),
                "Third listed recording must expose SessionId.");
        }

        private static StreamCall CreateCall()
        {
            var cache = Substitute.For<ICache>();
            var client = Substitute.For<IInternalStreamVideoClient>();
            var context = Substitute.For<IStatefulModelContext>();
            context.Cache.Returns(cache);
            context.Client.Returns(client);
            context.Logs.Returns(Substitute.For<ILogs>());
            context.Serializer.Returns(Substitute.For<ISerializer>());

            return new StreamCall("livestream:call-1", Substitute.For<ICacheRepository<StreamCall>>(), context);
        }

        private static StreamVideoLowLevelClient CreateLowLevelClient()
        {
            var timeService = Substitute.For<ITimeService>();
            var networkMonitor = Substitute.For<INetworkMonitor>();
            networkMonitor.IsNetworkAvailable.Returns(true);
            return new StreamVideoLowLevelClient(
                Substitute.For<IWebsocketClient>(),
                () => Substitute.For<IWebsocketClient>(),
                Substitute.For<IHttpClient>(),
                Substitute.For<ISerializer>(),
                timeService,
                networkMonitor,
                Substitute.For<IApplicationInfo>(),
                Substitute.For<ILogs>(),
                StreamClientConfig.Default);
        }

        private static IReadOnlyDictionary<string, Action<string>> GetCoordinatorEventHandlers(
            StreamVideoLowLevelClient client)
        {
            var coordinatorField = typeof(StreamVideoLowLevelClient).GetField("_coordinatorWS",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(coordinatorField, Is.Not.Null, "Low-level client must keep the coordinator websocket.");
            var coordinator = coordinatorField.GetValue(client) as CoordinatorWebSocket;
            Assert.That(coordinator, Is.Not.Null);

            var handlersProperty = typeof(BasePersistentWebSocket<CoordinatorWebSocket.ConnectRequest,
                CoordinatorWebSocket.ConnectResponse>).GetProperty("EventHandlers",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(handlersProperty, Is.Not.Null, "Coordinator websocket must expose registered event keys.");
            return (IReadOnlyDictionary<string, Action<string>>)handlersProperty.GetValue(coordinator);
        }

        private sealed class LivestreamClientHarness : IDisposable
        {
            public StreamVideoClient Client { get; }
            public TestRtcSession RtcSession { get; }
            public List<string> RequestedGetCallIds { get; } = new List<string>();
            public QueryCallsRequestInternalDTO LastQueryCallsRequest { get; private set; }
            public Task<HttpResponse> NextGetCallTask { get; set; }

            public LivestreamClientHarness()
            {
                _serializer = new NewtonsoftJsonSerializer();
                _logs = Substitute.For<ILogs>();
                _wsMessages = new Queue<byte[]>();

                _timeService = Substitute.For<ITimeService>();
                _timeService.Time.Returns(_ => _currentTime);
                _networkMonitor = Substitute.For<INetworkMonitor>();
                _networkMonitor.IsNetworkAvailable.Returns(true);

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
                _coordinatorWs.IsConnecting.Returns(false);
                _coordinatorWs.When(x => x.Send(Arg.Any<string>()))
                    .Do(_ => EnqueueConnectionOk(_nextUserId, _nextConnectionId));
                _coordinatorWs.TryDequeueMessage(out Arg.Any<byte[]>())
                    .Returns(call =>
                    {
                        if (_wsMessages.Count == 0)
                        {
                            call[0] = null;
                            return false;
                        }

                        call[0] = _wsMessages.Dequeue();
                        return true;
                    });

                var sfuWs = Substitute.For<IWebsocketClient>();
                sfuWs.ConnectAsync(Arg.Any<Uri>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
                sfuWs.DisconnectAsync(Arg.Any<WebSocketCloseStatus>(), Arg.Any<string>()).Returns(Task.CompletedTask);

                _httpClient = Substitute.For<IHttpClient>();
                _httpClient.HeadAsync(
                        Arg.Any<Uri>(),
                        Arg.Any<ICollection<KeyValuePair<string, IEnumerable<string>>>>(),
                        Arg.Any<CancellationToken>())
                    .Returns(call =>
                    {
                        var headers = call.Arg<ICollection<KeyValuePair<string, IEnumerable<string>>>>();
                        headers.Add(new KeyValuePair<string, IEnumerable<string>>("x-amz-cf-pop", new[] { "FRA50" }));
                        return Task.FromResult(new HttpResponse(true, 200, string.Empty));
                    });
                _httpClient.SendHttpRequestAsync(
                        Arg.Any<HttpMethodType>(),
                        Arg.Any<Uri>(),
                        Arg.Any<object>(),
                        Arg.Any<CancellationToken>())
                    .Returns(call => HandleHttpRequest(
                        call.Arg<HttpMethodType>(),
                        call.Arg<Uri>(),
                        call.Arg<object>()));
                _httpClient.GetAsync(Arg.Any<Uri>(), Arg.Any<CancellationToken>())
                    .Returns(call => HandleHttpRequest(HttpMethodType.Get, call.Arg<Uri>(), body: null));

                var appInfo = Substitute.For<IApplicationInfo>();
                appInfo.OperatingSystemFamily.Returns("macOS");
                appInfo.OperatingSystem.Returns("15");
                appInfo.CpuArchitecture.Returns("arm64");
                appInfo.DeviceName.Returns("test");
                appInfo.DeviceModel.Returns("test");
                var config = new StreamClientConfig { LogLevel = StreamLogLevel.FailureOnly };

                TestRtcSession createdSession = null;
                Client = new StreamVideoClient(
                    _coordinatorWs,
                    () => sfuWs,
                    _httpClient,
                    _serializer,
                    _timeService,
                    _networkMonitor,
                    appInfo,
                    _logs,
                    config,
                    lowLevelClient =>
                    {
                        var uriFactory = Substitute.For<IRequestUriFactory>();
                        uriFactory.CreateSfuConnectionUri(Arg.Any<string>()).Returns(new Uri("wss://sfu.example/ws"));

                        var sfuFactory = Substitute.For<ISfuWebSocketFactory>();
                        sfuFactory.Create().Returns(_ => new SfuWebSocket(
                            sfuWs,
                            Substitute.For<IReconnectScheduler>(),
                            Substitute.For<IAuthProvider>(),
                            uriFactory,
                            _serializer,
                            _timeService,
                            _logs,
                            appInfo,
                            new Version(1, 0, 0)));

                        createdSession = new TestRtcSession(
                            sfuFactory,
                            _ => null,
                            _logs,
                            _serializer,
                            _timeService,
                            lowLevelClient,
                            config,
                            _networkMonitor);
                        return createdSession;
                    });

                RtcSession = createdSession;
                var cacheField = typeof(StreamVideoClient).GetField("_cache",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.That(cacheField, Is.Not.Null);
                _cache = (ICache)cacheField.GetValue(Client);
            }

            public async Task ConnectUserAsync(string userId, string connectionId)
            {
                _nextUserId = userId;
                _nextConnectionId = connectionId;
                var connectTask = Client.ConnectUserAsync(new AuthCredentials("api-key", userId, "token"));
                Client.Update();
                await connectTask;
            }

            public void SimulateCoordinatorDropIntoWaitToReconnect()
            {
                _wsConnected = false;
                _coordinatorWs.Disconnected += Raise.Event<Action>();
                Client.Update();
            }

            public void ReconnectCoordinator(string newConnectionId)
            {
                _nextConnectionId = newConnectionId;
                _wsConnected = false;
                _coordinatorWs.Disconnected += Raise.Event<Action>();
                Client.Update();
                _currentTime += 1.0f;
                Client.Update();
                Client.Update();
            }

            public void SetGetCallResponse(string callType, string callId, bool backstage)
            {
                _getCallBackstageById[callId] = (callType, backstage);
            }

            public void SetQueryCallsResponse(params (string CallType, string CallId, bool Backstage)[] calls)
            {
                _queryCallsResponse.Clear();
                foreach (var entry in calls)
                {
                    _queryCallsResponse.Add((entry.CallType, entry.CallId, entry.Backstage, null));
                }
            }

            public void SetQueryCallsResponse(
                params (string CallType, string CallId, bool Backstage, DateTimeOffset? EndedAt)[] calls)
            {
                _queryCallsResponse.Clear();
                foreach (var entry in calls)
                {
                    _queryCallsResponse.Add(entry);
                }
            }

            public HttpResponse CreateGetCallHttpResponse(string callType, string callId, bool backstage,
                List<OwnCapabilityInternalEnumDTO> ownCapabilities = null, DateTimeOffset? endedAt = null,
                DateTimeOffset createdAt = default)
            {
                var dto = new GetCallResponseInternalDTO
                {
                    Call = CreateCallDto(callType, callId, backstage, endedAt: endedAt, createdAt: createdAt),
                    Members = new List<MemberResponseInternalDTO>(),
                    OwnCapabilities = ownCapabilities ?? new List<OwnCapabilityInternalEnumDTO>()
                };
                return new HttpResponse(true, 200, _serializer.Serialize(dto));
            }

            public HttpResponse CreateGetOrCreateCallHttpResponse(string callType, string callId, bool backstage,
                List<OwnCapabilityInternalEnumDTO> ownCapabilities = null, DateTimeOffset? endedAt = null,
                DateTimeOffset createdAt = default, bool created = false)
            {
                var dto = new GetOrCreateCallResponseInternalDTO
                {
                    Call = CreateCallDto(callType, callId, backstage, endedAt: endedAt, createdAt: createdAt),
                    Created = created,
                    Members = new List<MemberResponseInternalDTO>(),
                    OwnCapabilities = ownCapabilities ?? new List<OwnCapabilityInternalEnumDTO>()
                };
                return new HttpResponse(true, 200, _serializer.Serialize(dto));
            }

            public StreamCall ApplyJoinCallResponse(string callType, string callId, bool backstage,
                DateTimeOffset? endedAt = null, DateTimeOffset createdAt = default, bool created = false,
                List<OwnCapabilityInternalEnumDTO> ownCapabilities = null)
            {
                var dto = new JoinCallResponseInternalDTO
                {
                    Call = CreateCallDto(callType, callId, backstage, endedAt: endedAt, createdAt: createdAt),
                    Created = created,
                    Members = new List<MemberResponseInternalDTO>(),
                    OwnCapabilities = ownCapabilities ?? new List<OwnCapabilityInternalEnumDTO>()
                };
                return _cache.TryCreateOrUpdate(dto);
            }

            public StreamCall CreateCachedCall(string callType, string callId, bool backstage,
                DateTimeOffset? endedAt = null, DateTimeOffset createdAt = default,
                bool recording = false, EgressResponseInternalDTO egress = null)
            {
                var dto = CreateCallDto(callType, callId, backstage, endedAt: endedAt, createdAt: createdAt,
                    recording: recording, egress: egress);
                return _cache.TryCreateOrUpdate(dto);
            }

            public void SetListRecordingsResponse(List<CallRecordingInternalDTO> recordings)
            {
                _listRecordingsResponse = recordings ?? new List<CallRecordingInternalDTO>();
            }

            public void EnqueueCallUpdatedEvent(string callType, string callId, bool backstage,
                Dictionary<string, object> custom = null, DateTimeOffset? endedAt = null,
                DateTimeOffset createdAt = default, bool includeSession = true,
                bool recording = false, EgressResponseInternalDTO egress = null)
            {
                var dto = new CallUpdatedEventInternalDTO
                {
                    Type = CoordinatorEventType.CallUpdated,
                    CallCid = $"{callType}:{callId}",
                    Call = CreateCallDto(callType, callId, backstage, endedAt: endedAt, custom: custom,
                        createdAt: createdAt, includeSession: includeSession,
                        recording: recording, egress: egress),
                    CapabilitiesByRole = new Dictionary<string, List<string>>()
                };
                _wsMessages.Enqueue(Encoding.UTF8.GetBytes(_serializer.Serialize(dto)));
            }

            public void EnqueueCallEndedEvent(string callType, string callId, DateTimeOffset endedAt,
                DateTimeOffset createdAt = default)
            {
                var dto = new CallEndedEventInternalDTO
                {
                    Type = CoordinatorEventType.CallEnded,
                    CallCid = $"{callType}:{callId}",
                    Call = CreateCallDto(callType, callId, backstage: true, endedAt: endedAt, createdAt: createdAt)
                };
                _wsMessages.Enqueue(Encoding.UTF8.GetBytes(_serializer.Serialize(dto)));
            }

            private static readonly DateTimeOffset DefaultSessionEndedTimestamp =
                new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

            public void EnqueueCallSessionEndedEvent(string callType, string callId, bool backstage,
                DateTimeOffset? callEndedAt = null, DateTimeOffset? sessionEndedAt = null)
            {
                var callDto = CreateCallDto(callType, callId, backstage, endedAt: callEndedAt);
                if (callDto.Session != null)
                {
                    callDto.Session.EndedAt = sessionEndedAt;
                }

                var dto = new CallSessionEndedEventInternalDTO
                {
                    Type = CoordinatorEventType.CallSessionEnded,
                    CallCid = $"{callType}:{callId}",
                    SessionId = callDto.Session?.Id ?? $"session-{callId}",
                    CreatedAt = sessionEndedAt ?? DefaultSessionEndedTimestamp,
                    Call = callDto
                };
                _wsMessages.Enqueue(Encoding.UTF8.GetBytes(_serializer.Serialize(dto)));
            }

            public void EnqueueLiveStartedEvent(string callType, string callId)
            {
                var dto = new CallLiveStartedEventInternalDTO
                {
                    Type = CoordinatorEventType.CallLiveStarted,
                    CallCid = $"{callType}:{callId}",
                    Call = CreateCallDto(callType, callId, backstage: false)
                };
                _wsMessages.Enqueue(Encoding.UTF8.GetBytes(_serializer.Serialize(dto)));
            }

            public void EnqueueParticipantJoinedEvent(string callType, string callId, string sessionId, string userId)
            {
                var dto = new CallSessionParticipantJoinedEventInternalDTO
                {
                    Type = CoordinatorEventType.CallSessionParticipantJoined,
                    CallCid = $"{callType}:{callId}",
                    Participant = new CallParticipantResponseInternalDTO
                    {
                        UserSessionId = sessionId,
                        Role = "user",
                        User = new UserResponseInternalDTO
                        {
                            Id = userId,
                            Custom = new Dictionary<string, object>()
                        }
                    }
                };
                _wsMessages.Enqueue(Encoding.UTF8.GetBytes(_serializer.Serialize(dto)));
            }

            public void EnqueueParticipantLeftEvent(string callType, string callId, string sessionId, string userId)
            {
                var dto = new CallSessionParticipantLeftEventInternalDTO
                {
                    Type = CoordinatorEventType.CallSessionParticipantLeft,
                    CallCid = $"{callType}:{callId}",
                    Participant = new CallParticipantResponseInternalDTO
                    {
                        UserSessionId = sessionId,
                        Role = "user",
                        User = new UserResponseInternalDTO
                        {
                            Id = userId,
                            Custom = new Dictionary<string, object>()
                        }
                    }
                };
                _wsMessages.Enqueue(Encoding.UTF8.GetBytes(_serializer.Serialize(dto)));
            }

            public void EnqueueReactionEvent(string callType, string callId, string reactionType)
            {
                var dto = new CallReactionEventInternalDTO
                {
                    Type = CoordinatorEventType.CallReactionNew,
                    CallCid = $"{callType}:{callId}",
                    CreatedAt = DateTimeOffset.UtcNow,
                    Reaction = new ReactionResponseInternalDTO
                    {
                        Type = reactionType,
                        User = new UserResponseInternalDTO
                        {
                            Id = "reactor-1",
                            Custom = new Dictionary<string, object>()
                        }
                    }
                };
                _wsMessages.Enqueue(Encoding.UTF8.GetBytes(_serializer.Serialize(dto)));
            }

            public void EnqueueCustomEvent(string callType, string callId, Dictionary<string, object> custom)
            {
                var dto = new CustomVideoEventInternalDTO
                {
                    Type = CoordinatorEventType.Custom,
                    CallCid = $"{callType}:{callId}",
                    CreatedAt = DateTimeOffset.UtcNow,
                    Custom = custom,
                    User = new UserResponseInternalDTO
                    {
                        Id = "sender-1",
                        Custom = new Dictionary<string, object>()
                    }
                };
                _wsMessages.Enqueue(Encoding.UTF8.GetBytes(_serializer.Serialize(dto)));
            }

            public void EnqueueRecordingStartedEvent(string callType, string callId, string recordingType,
                string egressId, DateTimeOffset createdAt)
            {
                var dto = new CallRecordingStartedEventInternalDTO
                {
                    Type = CoordinatorEventType.CallRecordingStarted,
                    CallCid = $"{callType}:{callId}",
                    RecordingType = recordingType,
                    EgressId = egressId,
                    CreatedAt = createdAt
                };
                _wsMessages.Enqueue(Encoding.UTF8.GetBytes(_serializer.Serialize(dto)));
            }

            public void EnqueueRecordingStoppedEvent(string callType, string callId, string recordingType,
                string egressId, DateTimeOffset createdAt)
            {
                var dto = new CallRecordingStoppedEventInternalDTO
                {
                    Type = CoordinatorEventType.CallRecordingStopped,
                    CallCid = $"{callType}:{callId}",
                    RecordingType = recordingType,
                    EgressId = egressId,
                    CreatedAt = createdAt
                };
                _wsMessages.Enqueue(Encoding.UTF8.GetBytes(_serializer.Serialize(dto)));
            }

            public void EnqueueRecordingFailedEvent(string callType, string callId, string recordingType,
                string egressId, DateTimeOffset createdAt)
            {
                var dto = new CallRecordingFailedEventInternalDTO
                {
                    Type = CoordinatorEventType.CallRecordingFailed,
                    CallCid = $"{callType}:{callId}",
                    RecordingType = recordingType,
                    EgressId = egressId,
                    CreatedAt = createdAt
                };
                _wsMessages.Enqueue(Encoding.UTF8.GetBytes(_serializer.Serialize(dto)));
            }

            public void EnqueueRecordingReadyEvent(string callType, string callId,
                string recordingType = "composite", string sessionId = "session-1",
                string eventRecordingType = null)
            {
                var dto = new CallRecordingReadyEventInternalDTO
                {
                    Type = CoordinatorEventType.CallRecordingReady,
                    CallCid = $"{callType}:{callId}",
                    CreatedAt = DateTimeOffset.UtcNow,
                    RecordingType = eventRecordingType,
                    CallRecording = new CallRecordingInternalDTO
                    {
                        Filename = "recording.mp4",
                        Url = "https://example.com/recording.mp4",
                        StartTime = DateTimeOffset.UtcNow.AddMinutes(-5),
                        EndTime = DateTimeOffset.UtcNow,
                        RecordingType = recordingType,
                        SessionId = sessionId
                    }
                };
                _wsMessages.Enqueue(Encoding.UTF8.GetBytes(_serializer.Serialize(dto)));
            }

            public bool HasIncomingVideoSubscriptionState(string sessionId)
            {
                var field = typeof(RtcSession).GetField("_remoteVideoSubscriptionSelector",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.That(field, Is.Not.Null);
                var selector = (RemoteVideoAutoSubscriptionSelector)field.GetValue(RtcSession);
                return selector.HasEntry(sessionId);
            }

            public ICollection<string> GetIncomingAudioRequestedKeys()
            {
                var field = typeof(RtcSession).GetField("_incomingAudioRequestedByParticipantSessionId",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.That(field, Is.Not.Null);
                return ((Dictionary<string, bool>)field.GetValue(RtcSession)).Keys;
            }

            public int GetTrackSubscriptionGeneration()
            {
                var field = typeof(RtcSession).GetField("_trackSubscriptionGeneration",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.That(field, Is.Not.Null);
                return (int)field.GetValue(RtcSession);
            }

            public void Dispose()
            {
                Client?.Dispose();
            }

            private Task<HttpResponse> HandleHttpRequest(HttpMethodType method, Uri uri, object body)
            {
                var segments = uri.AbsolutePath.Trim('/').Split('/');
                if (method == HttpMethodType.Post &&
                    segments.Length == 2 &&
                    segments[0] == "video" &&
                    segments[1] == "calls")
                {
                    LastQueryCallsRequest = body as QueryCallsRequestInternalDTO
                                            ?? (body is string json
                                                ? _serializer.Deserialize<QueryCallsRequestInternalDTO>(json)
                                                : null);
                    var calls = new List<CallStateResponseFieldsInternalDTO>(_queryCallsResponse.Count);
                    for (var i = 0; i < _queryCallsResponse.Count; i++)
                    {
                        var entry = _queryCallsResponse[i];
                        calls.Add(new CallStateResponseFieldsInternalDTO
                        {
                            Call = CreateCallDto(entry.CallType, entry.CallId, entry.Backstage, endedAt: entry.EndedAt),
                            Members = new List<MemberResponseInternalDTO>(),
                            OwnCapabilities = new List<OwnCapabilityInternalEnumDTO>()
                        });
                    }

                    var queryResponse = new QueryCallsResponseInternalDTO
                    {
                        Calls = calls
                    };
                    return Task.FromResult(new HttpResponse(true, 200, _serializer.Serialize(queryResponse)));
                }

                if ((method == HttpMethodType.Get || method == HttpMethodType.Post) &&
                    segments.Length == 4 &&
                    segments[0] == "video" &&
                    segments[1] == "call" &&
                    !string.IsNullOrEmpty(segments[2]) &&
                    !string.IsNullOrEmpty(segments[3]))
                {
                    var callType = segments[2];
                    var callId = segments[3];
                    if (method == HttpMethodType.Get)
                    {
                        RequestedGetCallIds.Add(callId);
                    }

                    if (NextGetCallTask != null)
                    {
                        var pending = NextGetCallTask;
                        NextGetCallTask = null;
                        return pending;
                    }

                    var backstage = _getCallBackstageById.TryGetValue(callId, out var entry) && entry.Backstage;
                    return Task.FromResult(method == HttpMethodType.Post
                        ? CreateGetOrCreateCallHttpResponse(callType, callId, backstage)
                        : CreateGetCallHttpResponse(callType, callId, backstage));
                }

                if (method == HttpMethodType.Get &&
                    segments.Length == 5 &&
                    segments[0] == "video" &&
                    segments[1] == "call" &&
                    segments[4] == "recordings")
                {
                    var recordingsResponse = new ListRecordingsResponseInternalDTO
                    {
                        Recordings = _listRecordingsResponse
                    };
                    return Task.FromResult(new HttpResponse(true, 200, _serializer.Serialize(recordingsResponse)));
                }

                if (method == HttpMethodType.Post &&
                    segments.Length == 5 &&
                    segments[0] == "video" &&
                    segments[1] == "call" &&
                    segments[4] == "stop_live")
                {
                    var callType = segments[2];
                    var callId = segments[3];
                    var stopLiveResponse = new StopLiveResponseInternalDTO
                    {
                        Call = CreateCallDto(callType, callId, backstage: true)
                    };
                    return Task.FromResult(new HttpResponse(true, 200, _serializer.Serialize(stopLiveResponse)));
                }

                return Task.FromResult(new HttpResponse(true, 200, "{}"));
            }

            private void EnqueueConnectionOk(string userId, string connectionId)
            {
                var dto = new ConnectedEventInternalDTO
                {
                    Type = CoordinatorEventType.ConnectionOk,
                    ConnectionId = connectionId,
                    Me = new OwnUserResponseInternalDTO
                    {
                        Id = userId,
                        Custom = new Dictionary<string, object>()
                    }
                };
                _wsMessages.Enqueue(Encoding.UTF8.GetBytes(_serializer.Serialize(dto)));
            }

            private static CallResponseInternalDTO CreateCallDto(string callType, string callId, bool backstage,
                DateTimeOffset? endedAt = null, Dictionary<string, object> custom = null,
                DateTimeOffset createdAt = default, bool includeSession = true,
                bool recording = false, EgressResponseInternalDTO egress = null)
            {
                return new CallResponseInternalDTO
                {
                    Cid = $"{callType}:{callId}",
                    Type = callType,
                    Id = callId,
                    Backstage = backstage,
                    Recording = recording,
                    Egress = egress,
                    CreatedAt = createdAt,
                    EndedAt = endedAt,
                    CreatedBy = new UserResponseInternalDTO
                    {
                        Id = "host-1",
                        Custom = new Dictionary<string, object>()
                    },
                    Session = includeSession
                        ? new CallSessionResponseInternalDTO
                        {
                            Id = $"session-{callId}",
                            Participants = new List<CallParticipantResponseInternalDTO>(),
                            ParticipantsCountByRole = new Dictionary<string, int>()
                        }
                        : null,
                    Custom = custom ?? new Dictionary<string, object>()
                };
            }

            private readonly NewtonsoftJsonSerializer _serializer;
            private readonly ILogs _logs;
            private readonly Queue<byte[]> _wsMessages;
            private readonly ITimeService _timeService;
            private readonly INetworkMonitor _networkMonitor;
            private readonly IWebsocketClient _coordinatorWs;
            private readonly IHttpClient _httpClient;
            private readonly ICache _cache;
            private readonly Dictionary<string, (string CallType, bool Backstage)> _getCallBackstageById
                = new Dictionary<string, (string, bool)>();
            private readonly List<(string CallType, string CallId, bool Backstage, DateTimeOffset? EndedAt)>
                _queryCallsResponse
                    = new List<(string, string, bool, DateTimeOffset?)>();
            private List<CallRecordingInternalDTO> _listRecordingsResponse = new List<CallRecordingInternalDTO>();
            private bool _wsConnected;
            private float _currentTime;
            private string _nextUserId = "viewer-1";
            private string _nextConnectionId = "conn-1";
        }

        private sealed class TestRtcSession : RtcSession
        {
            public TestRtcSession(
                ISfuWebSocketFactory sfuWebSocketFactory,
                Func<IStreamCall, System.Net.Http.HttpClient> httpClientFactory,
                ILogs logs,
                ISerializer serializer,
                ITimeService timeService,
                StreamVideoLowLevelClient lowLevelClient,
                StreamClientConfig config,
                INetworkMonitor networkMonitor)
                : base(sfuWebSocketFactory, httpClientFactory, logs, serializer, timeService, lowLevelClient, config,
                    networkMonitor)
            {
            }

            public void BeginPendingJoin(JoinCallData joinCallData)
            {
                StoreJoinCallData(joinCallData);
                CallState = CallingState.Joining;
            }
        }
    }
}
#endif
