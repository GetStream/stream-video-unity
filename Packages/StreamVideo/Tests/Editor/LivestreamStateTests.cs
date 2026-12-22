#if STREAM_TESTS_ENABLED
using System;
using System.Collections.Generic;
using System.Reflection;
using Newtonsoft.Json;
using NSubstitute;
using NUnit.Framework;
using StreamVideo.Core;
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
using StreamVideo.Libs.AppInfo;
using StreamVideo.Libs.Http;
using StreamVideo.Libs.Logs;
using StreamVideo.Libs.NetworkMonitors;
using StreamVideo.Libs.Serialization;
using StreamVideo.Libs.Time;
using StreamVideo.Libs.Websockets;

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
                EndTime = DateTimeOffset.Parse("2026-12-21T10:05:00Z")
            });

            Assert.That(recording.Filename, Is.EqualTo("rec.mp4"));
            Assert.That(recording.Url, Is.EqualTo("https://example.invalid/rec.mp4"));
            Assert.That(recording.StartTime, Is.EqualTo(DateTimeOffset.Parse("2026-12-21T10:00:00Z")));
            Assert.That(recording.EndTime, Is.EqualTo(DateTimeOffset.Parse("2026-12-21T10:05:00Z")));
        }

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
    }
}
#endif
