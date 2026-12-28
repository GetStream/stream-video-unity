#if STREAM_TESTS_ENABLED
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Runtime.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Google.Protobuf;
using NSubstitute;
using NUnit.Framework;
using StreamVideo.Core;
using StreamVideo.Core.Configs;
using StreamVideo.Core.InternalDTO.Responses;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Core.LowLevelClient.WebSockets;
using StreamVideo.Core.Models;
using StreamVideo.Core.ScreenShare;
using StreamVideo.Core.State;
using StreamVideo.Core.State.Caches;
using StreamVideo.Core.StatefulModels;
using StreamVideo.Core.StatefulModels.Tracks;
using StreamVideo.Libs.Logs;
using StreamVideo.Libs.NetworkMonitors;
using StreamVideo.Libs.Serialization;
using StreamVideo.Libs.Time;
using StreamVideo.Tests.Shared;
using StreamVideo.v1.Sfu.Events;
using StreamVideo.v1.Sfu.Models;
using StreamVideo.v1.Sfu.Signal;
using Unity.WebRTC;
using UnityEngine;
using UnityEngine.TestTools;
using PublishTrackType = StreamVideo.Core.Models.Sfu.TrackType;
using SfuTrackType = StreamVideo.v1.Sfu.Models.TrackType;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for screen-share receive state, publish guards, and capture sizing in <see cref="RtcSession"/>.
    /// </summary>
    internal sealed class ScreenShareTests
    {
        [SetUp]
        public void SetUp()
        {
            _currentTime = 0f;
            _timeService = Substitute.For<ITimeService>();
            _timeService.Time.Returns(_ => _currentTime);
            var factory = Substitute.For<ISfuWebSocketFactory>();
            factory.Create().Returns(Substitute.For<ISfuWebSocket>());
            _session = new RtcSession(
                factory,
                _ => null,
                Substitute.For<ILogs>(),
                Substitute.For<ISerializer>(),
                _timeService,
                null,
                StreamClientConfig.Default,
                Substitute.For<INetworkMonitor>());
            _capturer = new FakeScreenShareCapturer();
            _session.UseScreenShareCapturerForTests(_capturer);
            _sfuHandler = new ScreenShareSfuHandler();
            _httpClient = new HttpClient(_sfuHandler)
            {
                BaseAddress = new Uri("https://sfu.example")
            };
            typeof(RtcSession)
                .GetField("_httpClient", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(_session, _httpClient);
        }

        [UnityTearDown]
        public IEnumerator TearDown()
            => TearDownAsync().RunAsIEnumerator();

        private async Task TearDownAsync()
        {
            try
            {
                _session?.Dispose();
                await DrainSfuRpcsAsync();
            }
            finally
            {
                _httpClient?.Dispose();
                _httpClient = null;
            }
        }

        [Test]
        public void When_target_resolution_is_smaller_expect_capture_clamped()
        {
            var target = new TargetResolution();
            typeof(TargetResolution).GetProperty(nameof(TargetResolution.Width))
                .SetValue(target, 1280);
            typeof(TargetResolution).GetProperty(nameof(TargetResolution.Height))
                .SetValue(target, 720);

            var request = ScreenShareCaptureSize.CreateRequest(target, false);
            Assert.That(request.MaxWidth, Is.EqualTo(1280), "Server target width caps the capture.");
            Assert.That(request.MaxHeight, Is.EqualTo(720), "Server target height caps the capture.");
            Assert.That(request.MaxFps, Is.EqualTo(15), "Default capture frame rate is 15.");
        }

        [Test]
        public void When_fitting_non_16_by_9_screen_expect_aspect_ratio_kept()
        {
            ScreenShareCaptureSize.Fit(2400, 1080, 1920, 1080, out var width, out var height);
            Assert.That(width, Is.EqualTo(1920), "A 2400x1080 screen fits to the 1920 width cap.");
            Assert.That(height, Is.EqualTo(864), "The fitted height keeps the source aspect ratio.");
        }

        [Test]
        public void When_fitting_portrait_phone_screen_expect_long_side_kept()
        {
            ScreenShareCaptureSize.Fit(888, 1920, 1920, 1080, out var width, out var height);
            Assert.That(width, Is.EqualTo(888), "A portrait ReplayKit frame keeps its native width.");
            Assert.That(height, Is.EqualTo(1920),
                "A portrait share uses the 1920 long-side cap instead of the 1080 landscape height.");
        }

        [Test]
        public void When_target_resolution_is_portrait_expect_long_side_cap()
        {
            var target = new TargetResolution();
            typeof(TargetResolution).GetProperty(nameof(TargetResolution.Width))
                .SetValue(target, 720);
            typeof(TargetResolution).GetProperty(nameof(TargetResolution.Height))
                .SetValue(target, 1280);

            var request = ScreenShareCaptureSize.CreateRequest(target, false);
            Assert.That(request.MaxWidth, Is.EqualTo(1280),
                "A portrait server target still stores the long-side cap as MaxWidth.");
            Assert.That(request.MaxHeight, Is.EqualTo(720),
                "A portrait server target still stores the short-side cap as MaxHeight.");
        }

        [Test]
        public void When_requesting_screenshare_expect_portrait_full_layer_dimension()
        {
            var method = typeof(RtcSession).GetMethod("GetRequestedScreenShareResolution",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(method, Is.Not.Null, "Screenshare subscribe resolution stays an internal helper.");

            var resolution = (VideoResolution)method.Invoke(_session, new object[] { null });
            Assert.That(resolution.Width, Is.EqualTo(1920),
                "Screenshare subscribe asks for a 1920 px width so landscape 1080p stays on the full layer.");
            Assert.That(resolution.Height, Is.EqualTo(1920),
                "Screenshare subscribe asks for a 1920 px height so a portrait share is not dropped to a lower layer.");
        }

        [Test]
        public void When_publishing_screenshare_expect_screenshare_bitrate()
        {
            var source = File.ReadAllText(Path.Combine(
                Directory.GetParent(Application.dataPath).FullName,
                "Packages", "StreamVideo", "Runtime", "Core", "LowLevelClient", "PublisherPeerConnection.cs"));
            Assert.That(source, Does.Contain("BuildTransceiverInit(TrackKind.Video, settings, screenShare: true)"),
                "The screenshare transceiver must not reuse the camera 1.2 Mbps encodings.");
            Assert.That(source, Does.Contain("FullPublishScreenShareBitrate = 3_000_000"),
                "Screenshare text needs a higher bitrate than camera video.");
        }

        [UnityTest]
        public IEnumerator When_not_joined_expect_start_fails()
            => When_not_joined_expect_start_fails_Async().RunAsIEnumerator();

        private async Task When_not_joined_expect_start_fails_Async()
        {
            var error = await CatchAsync<InvalidOperationException>(() => _session.StartScreenShareAsync(null, default));
            Assert.That(error.Message, Does.Contain("joining"),
                "Screen share start requires a joined call.");
        }

        [UnityTest]
        public IEnumerator When_capability_missing_expect_start_fails()
            => When_capability_missing_expect_start_fails_Async().RunAsIEnumerator();

        private async Task When_capability_missing_expect_start_fails_Async()
        {
            JoinCall(screenShareCapability: false, screensharingEnabled: true);
            var error = await CatchAsync<InvalidOperationException>(() => _session.StartScreenShareAsync(null, default));
            Assert.That(error.Message, Does.Contain("permission"),
                "Missing screenshare capability must fail the start.");
        }

        [UnityTest]
        public IEnumerator When_screensharing_disabled_expect_start_fails()
            => When_screensharing_disabled_expect_start_fails_Async().RunAsIEnumerator();

        private async Task When_screensharing_disabled_expect_start_fails_Async()
        {
            JoinCall(screenShareCapability: true, screensharingEnabled: false);
            var error = await CatchAsync<InvalidOperationException>(() => _session.StartScreenShareAsync(null, default));
            Assert.That(error.Message, Does.Contain("disabled"),
                "Call settings must be able to disable screen share.");
        }

        [UnityTest]
        public IEnumerator When_platform_unsupported_expect_start_fails()
            => When_platform_unsupported_expect_start_fails_Async().RunAsIEnumerator();

        private async Task When_platform_unsupported_expect_start_fails_Async()
        {
            _capturer.IsSupported = false;
            JoinCall(screenShareCapability: true, screensharingEnabled: true);
            Assert.That(_session.IsScreenShareSupported, Is.False, "Unsupported capturers report false.");
            var error = await CatchAsync<NotSupportedException>(() => _session.StartScreenShareAsync(null, default));
            Assert.That(error.Message, Does.Contain("not supported"),
                "Unsupported platforms fail with a not-supported error.");
        }

        [UnityTest]
        public IEnumerator When_starting_screenshare_with_options_expect_include_audio_false()
            => When_starting_screenshare_with_options_expect_include_audio_false_Async().RunAsIEnumerator();

        private async Task When_starting_screenshare_with_options_expect_include_audio_false_Async()
        {
            _capturer.IsSupported = true;
            JoinCall(screenShareCapability: true, screensharingEnabled: true);

            await _session.StartScreenShareAsync(new ScreenShareOptions(), default);

            Assert.That(_capturer.LastRequest, Is.Not.Null,
                "Starting screen share must pass a capture request to the platform capturer.");
            Assert.That(_capturer.LastRequest.IncludeAudio, Is.False,
                "Screen-share audio publishing is unsupported in 1.0, so capture requests must always pass IncludeAudio = false.");
            await DrainSfuRpcsAsync();
        }

        [UnityTest]
        public IEnumerator When_stop_while_idle_expect_success()
            => When_stop_while_idle_expect_success_Async().RunAsIEnumerator();

        private async Task When_stop_while_idle_expect_success_Async()
        {
            await _session.StopScreenShareAsync();
            Assert.That(_session.IsLocalScreenSharing, Is.False, "Stopping an idle share stays idle.");
        }

        [UnityTest]
        public IEnumerator When_local_screenshare_starts_and_stops_expect_local_flag_updated_for_both_stop_paths()
            => When_local_screenshare_starts_and_stops_expect_local_flag_updated_for_both_stop_paths_Async()
                .RunAsIEnumerator();

        private async Task When_local_screenshare_starts_and_stops_expect_local_flag_updated_for_both_stop_paths_Async()
        {
            _capturer.IsSupported = true;
            var call = JoinCall(screenShareCapability: true, screensharingEnabled: true);
            var local = call.Participants.Single(p => p.IsLocalParticipant);

            await _session.StartScreenShareAsync(null, default);
            Assert.That(local.IsScreenSharing, Is.True,
                "Local participant must report IsScreenSharing while sharing.");

            await _session.StopScreenShareAsync();
            Assert.That(local.IsScreenSharing, Is.False,
                "Local participant must not report IsScreenSharing after explicit stop.");

            await _session.StartScreenShareAsync(null, default);
            Assert.That(local.IsScreenSharing, Is.True,
                "Local participant must report IsScreenSharing after restarting share.");

            _capturer.Stop();
            Assert.That(local.IsScreenSharing, Is.False,
                "Local participant must not report IsScreenSharing after external capturer stop.");

            await _session.StopScreenShareAsync();
            await DrainSfuRpcsAsync();

            Assert.That(local.IsScreenSharing, Is.False,
                "Stopping an already idle share must keep IsScreenSharing false.");
        }

        [UnityTest]
        public IEnumerator When_server_mute_expect_local_share_stops_and_camera_stays()
            => When_server_mute_expect_local_share_stops_and_camera_stays_Async().RunAsIEnumerator();

        private async Task When_server_mute_expect_local_share_stops_and_camera_stays_Async()
        {
            _capturer.IsSupported = true;
            JoinCall(screenShareCapability: true, screensharingEnabled: true);
            await _session.StartScreenShareAsync(null, default);
            _session.TrySetPublisherVideoTrackEnabled(true);
            Assert.That(_session.IsLocalScreenSharing, Is.True, "Precondition: the local share is up.");

            InvokeUnpublished(SfuTrackType.ScreenShare);

            Assert.That(_session.IsLocalScreenSharing, Is.False, "A server screenshare mute stops the local share.");
            Assert.That(_capturer.StopCount, Is.GreaterThan(0), "Capture stops on the server mute.");
            Assert.That(_session.PublisherVideoTrackIsEnabled, Is.True, "Camera state is unchanged.");
            await DrainSfuRpcsAsync();
            Assert.That(_sfuHandler.MuteRequests, Is.Empty,
                "A server screenshare mute stops capture without sending another mute.");
        }

        [UnityTest]
        public IEnumerator When_capability_lost_expect_local_share_stops()
            => When_capability_lost_expect_local_share_stops_Async().RunAsIEnumerator();

        private async Task When_capability_lost_expect_local_share_stops_Async()
        {
            _capturer.IsSupported = true;
            var call = JoinCall(screenShareCapability: true, screensharingEnabled: true);
            await _session.StartScreenShareAsync(null, default);
            _session.TrySetPublisherVideoTrackEnabled(true);

            Capabilities(call).Clear();
            _session.StopScreenShareIfCapabilityLost();

            Assert.That(_session.IsLocalScreenSharing, Is.False, "Losing screenshare capability stops the share.");
            Assert.That(_session.PublisherVideoTrackIsEnabled, Is.True, "Camera state is unchanged.");
            await DrainSfuRpcsAsync();
            Assert.That(_sfuHandler.MuteRequests.Any(request =>
                    request.MuteStates.Any(state =>
                        state.TrackType == SfuTrackType.ScreenShare && state.Muted)),
                Is.True,
                "Losing screenshare capability tells the SFU the share is muted.");
        }

        [UnityTest]
        public IEnumerator When_stop_during_pending_start_expect_capture_stopped()
            => When_stop_during_pending_start_expect_capture_stopped_Async().RunAsIEnumerator();

        private async Task When_stop_during_pending_start_expect_capture_stopped_Async()
        {
            _capturer.IsSupported = true;
            _capturer.HoldStart = true;
            JoinCall(screenShareCapability: true, screensharingEnabled: true);

            var startTask = _session.StartScreenShareAsync(null, default);
            await WaitForConditionAsync(() => _capturer.StartCount == 1);
            Assert.That(_session.IsLocalScreenSharing, Is.False, "The share is not published while consent is pending.");

            await _session.StopScreenShareAsync();
            _capturer.ReleaseStart();
            await IgnoreStartFailureAsync(startTask);

            Assert.That(_session.IsLocalScreenSharing, Is.False, "Stopping during consent does not publish the share.");
            Assert.That(_capturer.IsCapturing, Is.False, "Stopping during consent stops capture.");
            await DrainSfuRpcsAsync();
        }

        [UnityTest]
        public IEnumerator When_second_start_while_pending_expect_already_starting()
            => When_second_start_while_pending_expect_already_starting_Async().RunAsIEnumerator();

        private async Task When_second_start_while_pending_expect_already_starting_Async()
        {
            _capturer.IsSupported = true;
            _capturer.HoldStart = true;
            JoinCall(screenShareCapability: true, screensharingEnabled: true);

            var startTask = _session.StartScreenShareAsync(null, default);
            await WaitForConditionAsync(() => _capturer.StartCount == 1);

            var error = await CatchAsync<InvalidOperationException>(() => _session.StartScreenShareAsync(null, default));
            Assert.That(error.Message, Does.Contain("already starting"),
                "A second start while consent is pending must not tear down the first attempt.");
            Assert.That(_capturer.StartCount, Is.EqualTo(1), "The pending start is not restarted.");

            _capturer.ReleaseStart();
            await startTask;
            Assert.That(_session.IsLocalScreenSharing, Is.True, "The first start still completes.");
            await DrainSfuRpcsAsync();
        }

        [UnityTest]
        public IEnumerator When_stale_start_fails_after_newer_start_expect_newer_share_kept()
            => When_stale_start_fails_after_newer_start_expect_newer_share_kept_Async().RunAsIEnumerator();

        private async Task When_stale_start_fails_after_newer_start_expect_newer_share_kept_Async()
        {
            _capturer.IsSupported = true;
            _capturer.HoldStart = true;
            JoinCall(screenShareCapability: true, screensharingEnabled: true);

            var firstStart = _session.StartScreenShareAsync(null, default);
            await WaitForConditionAsync(() => _capturer.StartCount == 1);

            await _session.StopScreenShareAsync();
            var secondStart = _session.StartScreenShareAsync(null, default);
            await WaitForConditionAsync(() => _capturer.StartCount == 2);

            _capturer.ReleaseStart();
            await IgnoreStartFailureAsync(firstStart);
            await secondStart;

            Assert.That(_session.IsLocalScreenSharing, Is.True,
                "A stale start failure must not stop a newer screen share.");
            Assert.That(_capturer.IsCapturing, Is.True,
                "The newer start keeps capture running after the stale start fails.");
            await DrainSfuRpcsAsync();
        }

        // Controller-only guard test: real Android/iOS capturers cancel stale starts themselves,
        // so this uses CompleteStoppedStart to verify ScreenShareController does not tear down a
        // newer share if any IScreenShareCapturer implementation resolves a stale start cleanly.
        [UnityTest]
        public IEnumerator When_stale_start_succeeds_after_newer_start_expect_newer_share_kept()
            => When_stale_start_succeeds_after_newer_start_expect_newer_share_kept_Async().RunAsIEnumerator();

        private async Task When_stale_start_succeeds_after_newer_start_expect_newer_share_kept_Async()
        {
            _capturer.IsSupported = true;
            _capturer.HoldStart = true;
            _capturer.CompleteStoppedStart = true;
            JoinCall(screenShareCapability: true, screensharingEnabled: true);

            var firstStart = _session.StartScreenShareAsync(null, default);
            await WaitForConditionAsync(() => _capturer.StartCount == 1);

            await _session.StopScreenShareAsync();
            var stopCountBeforeSecondStart = _capturer.StopCount;

            var secondStart = _session.StartScreenShareAsync(null, default);
            await WaitForConditionAsync(() => _capturer.StartCount == 2);

            _capturer.ReleaseStart();
            await IgnoreStartFailureAsync(firstStart);
            await secondStart;

            Assert.That(_session.IsLocalScreenSharing, Is.True,
                "A stale start resolving cleanly must not tear down a newer screen share.");
            Assert.That(_capturer.IsCapturing, Is.True,
                "The newer start must keep capture running when a stale start resolves.");
            Assert.That(_capturer.StopCount, Is.EqualTo(stopCountBeforeSecondStart),
                "A stale start resolving while a newer start is active must not call Stop() on the shared capturer.");
            await DrainSfuRpcsAsync();
        }

        [UnityTest]
        public IEnumerator When_capability_lost_during_pending_start_expect_capture_stopped()
            => When_capability_lost_during_pending_start_expect_capture_stopped_Async().RunAsIEnumerator();

        private async Task When_capability_lost_during_pending_start_expect_capture_stopped_Async()
        {
            _capturer.IsSupported = true;
            _capturer.HoldStart = true;
            var call = JoinCall(screenShareCapability: true, screensharingEnabled: true);

            var startTask = _session.StartScreenShareAsync(null, default);
            await WaitForConditionAsync(() => _capturer.StartCount == 1);

            Capabilities(call).Clear();
            _session.StopScreenShareIfCapabilityLost();
            _capturer.ReleaseStart();
            await IgnoreStartFailureAsync(startTask);

            Assert.That(_session.IsLocalScreenSharing, Is.False,
                "Losing screenshare capability during consent does not publish the share.");
            Assert.That(_capturer.IsCapturing, Is.False, "Losing capability during consent stops capture.");
            await DrainSfuRpcsAsync();
        }

        [UnityTest]
        public IEnumerator When_left_expect_local_share_flag_cleared()
            => When_left_expect_local_share_flag_cleared_Async().RunAsIEnumerator();

        private async Task When_left_expect_local_share_flag_cleared_Async()
        {
            _capturer.IsSupported = true;
            JoinCall(screenShareCapability: true, screensharingEnabled: true);
            await _session.StartScreenShareAsync(null, default);
            _session.TrySetPublisherVideoTrackEnabled(true);

            await _session.StopAsync();

            Assert.That(_session.IsLocalScreenSharing, Is.False, "Leaving clears the local share flag.");
            Assert.That(_session.PublisherVideoTrackIsEnabled, Is.True, "Camera state is unchanged.");
            await DrainSfuRpcsAsync();
        }

        [Test]
        public void When_remote_publishes_screenshare_expect_flag_before_track_bind()
        {
            var participant = CreateParticipant("remote");
            participant.AddPublishedTrack(PublishTrackType.ScreenShare);
            Assert.That(participant.IsScreenSharing, Is.True,
                "Remote IsScreenSharing follows the published screenshare before the first frame.");
            Assert.That(participant.GetTracks().Any(), Is.False,
                "No media track exists before the stream is bound.");
        }

        [Test]
        public void When_screenshare_audio_bound_expect_get_tracks_includes_it()
        {
            AudioStreamTrack media = null;
            try
            {
                media = new AudioStreamTrack();
            }
            catch (Exception exception)
            {
                Assert.Ignore("AudioStreamTrack is unavailable in this Editor session: " + exception.Message);
            }

            try
            {
                var participant = CreateParticipant("remote");
                participant.SetTrack(PublishTrackType.ScreenShareAudio, media, out var streamTrack);
                Assert.That(streamTrack, Is.TypeOf<StreamScreenShareAudioTrack>(),
                    "Screen-share audio must use its dedicated StreamScreenShareAudioTrack type.");
                Assert.That(streamTrack, Is.InstanceOf<IStreamAudioTrack>(),
                    "StreamScreenShareAudioTrack must implement IStreamAudioTrack.");
                Assert.That(streamTrack, Is.Not.InstanceOf<StreamAudioTrack>(),
                    "StreamScreenShareAudioTrack must not match StreamAudioTrack switch arms.");
                Assert.That(participant.GetTracks(), Does.Contain(streamTrack),
                    "GetTracks includes screenshare audio after it is bound.");
                Assert.That(participant.ScreenShareAudioTrack, Is.SameAs(streamTrack));
            }
            finally
            {
                media?.Dispose();
            }
        }

        private StreamCall JoinCall(bool screenShareCapability, bool screensharingEnabled)
        {
            _session.SessionId.Regenerate();
            var call = new StreamCall("test:call",
                Substitute.For<ICacheRepository<StreamCall>>(),
                CreateContext());
            if (screenShareCapability)
            {
                Capabilities(call).Add(OwnCapability.ScreenShare);
            }

            var screensharing = new ScreensharingSettings();
            ((IStateLoadableFrom<ScreensharingSettingsResponseInternalDTO, ScreensharingSettings>)screensharing)
                .LoadFromDto(new ScreensharingSettingsResponseInternalDTO { Enabled = screensharingEnabled },
                    Substitute.For<ICache>());
            var settings = new CallSettings();
            typeof(CallSettings).GetProperty(nameof(CallSettings.Screensharing))
                .SetValue(settings, screensharing);
            typeof(StreamCall).GetProperty(nameof(StreamCall.Settings)).SetValue(call, settings);

            var local = CreateParticipant(_session.SessionId.ToString());
            AddParticipant(call, local);
            _session.ActiveCall = call;
            _session.CallState = CallingState.Joined;
            return call;
        }

        private void InvokeUnpublished(SfuTrackType type)
        {
            var unpublished = new TrackUnpublished
            {
                SessionId = _session.SessionId.ToString(),
                UserId = "local",
                Type = type,
                Cause = TrackUnpublishReason.PermissionRevoked
            };
            var method = typeof(RtcSession).GetMethod("OnSfuTrackUnpublished",
                BindingFlags.Instance | BindingFlags.NonPublic);
            method.Invoke(_session, new object[] { unpublished });
        }

        private StreamVideoCallParticipant CreateParticipant(string sessionId)
        {
            var participant = new StreamVideoCallParticipant(
                sessionId,
                Substitute.For<ICacheRepository<StreamVideoCallParticipant>>(),
                CreateContext());
            ((IUpdateableFrom<Participant, StreamVideoCallParticipant>)participant).UpdateFromDto(
                new Participant { SessionId = sessionId, UserId = sessionId },
                Substitute.For<ICache>());
            return participant;
        }

        private IStatefulModelContext CreateContext()
        {
            var context = Substitute.For<IStatefulModelContext>();
            context.Cache.Returns(Substitute.For<ICache>());
            context.Logs.Returns(Substitute.For<ILogs>());
            context.Serializer.Returns(Substitute.For<ISerializer>());
            var client = Substitute.For<IInternalStreamVideoClient>();
            var lowLevel = (StreamVideoLowLevelClient)FormatterServices.GetUninitializedObject(
                typeof(StreamVideoLowLevelClient));
            typeof(StreamVideoLowLevelClient)
                .GetField("<RtcSession>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(lowLevel, _session);

            client.InternalLowLevelClient.Returns(lowLevel);
            context.Client.Returns(client);
            return context;
        }

        private static void AddParticipant(StreamCall call, StreamVideoCallParticipant participant)
        {
            var callSession = new CallSession();
            typeof(StreamCall).GetField("_session", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(call, callSession);
            var participants = (List<StreamVideoCallParticipant>)typeof(CallSession)
                .GetField("_participants", BindingFlags.Instance | BindingFlags.NonPublic)
                .GetValue(callSession);
            participants.Add(participant);
        }

        private static List<OwnCapability> Capabilities(StreamCall call)
            => (List<OwnCapability>)typeof(StreamCall)
                .GetField("_ownCapabilities", BindingFlags.Instance | BindingFlags.NonPublic)
                .GetValue(call);

        private static async Task<TException> CatchAsync<TException>(Func<Task> action)
            where TException : Exception
        {
            try
            {
                await action();
            }
            catch (Exception exception) when (exception.GetType() == typeof(TException))
            {
                return (TException)exception;
            }

            Assert.Fail("Expected " + typeof(TException).Name + " to be thrown.");
            return null;
        }

        private async Task DrainSfuRpcsAsync()
        {
            for (var i = 0; i < 5; i++)
            {
                await Task.Yield();
            }

            var deadline = DateTime.UtcNow.AddSeconds(2);
            while (_sfuHandler != null && _sfuHandler.InFlight > 0 && DateTime.UtcNow < deadline)
            {
                await Task.Yield();
            }

            Assert.That(_sfuHandler == null ? 0 : _sfuHandler.InFlight, Is.EqualTo(0),
                "Screen-share SFU RPCs must finish before the HTTP client is disposed.");
        }

        private static async Task IgnoreStartFailureAsync(Task startTask)
        {
            try
            {
                await startTask;
            }
            catch (Exception)
            {
            }
        }

        private static async Task WaitForConditionAsync(Func<bool> condition)
        {
            var deadline = DateTime.UtcNow.AddSeconds(2);
            while (!condition() && DateTime.UtcNow < deadline)
            {
                await Task.Yield();
            }

            Assert.That(condition(), Is.True, "The expected screen-share condition did not become true in time.");
        }

        private float _currentTime;
        private ITimeService _timeService;
        private RtcSession _session;
        private FakeScreenShareCapturer _capturer;
        private HttpClient _httpClient;
        private ScreenShareSfuHandler _sfuHandler;

        private sealed class FakeScreenShareCapturer : IScreenShareCapturer
        {
            public bool IsSupported { get; set; } = true;
            public bool IsCapturing { get; private set; }
            public Texture CaptureTexture => null;
            public bool IsShareAudioActive => false;
            public bool HoldStart { get; set; }
            // Simulates an IScreenShareCapturer whose stale StartAsync resolves without throwing after Stop().
            public bool CompleteStoppedStart { get; set; }
            public int StartCount { get; private set; }
            public int StopCount { get; private set; }
            public ScreenShareCaptureRequest LastRequest { get; private set; }
            public event Action Stopped;

            public async Task StartAsync(ScreenShareCaptureRequest request, CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                LastRequest = request;
                var pending = new PendingStart();
                _pendingStarts.Add(pending);
                StartCount++;
                if (HoldStart)
                {
                    using (cancellationToken.Register(() => pending.Hold.TrySetCanceled()))
                    {
                        await pending.Hold.Task;
                    }
                }

                cancellationToken.ThrowIfCancellationRequested();
                if (pending.Stopped && !CompleteStoppedStart)
                {
                    throw new OperationCanceledException();
                }

                IsCapturing = true;
            }

            public void ReleaseStart()
            {
                HoldStart = false;
                foreach (var pending in _pendingStarts)
                {
                    pending.Hold.TrySetResult(true);
                }
            }

            public void Stop()
            {
                foreach (var pending in _pendingStarts)
                {
                    pending.Stopped = true;
                }

                if (!IsCapturing && StopCount > 0)
                {
                    return;
                }

                IsCapturing = false;
                StopCount++;
                Stopped?.Invoke();
            }

            public void Update()
            {
            }

            public void Dispose() => Stop();

            private readonly List<PendingStart> _pendingStarts = new List<PendingStart>();

            private sealed class PendingStart
            {
                public TaskCompletionSource<bool> Hold { get; } = new TaskCompletionSource<bool>();
                public bool Stopped { get; set; }
            }
        }

        private sealed class ScreenShareSfuHandler : HttpMessageHandler
        {
            public List<UpdateMuteStatesRequest> MuteRequests { get; } = new List<UpdateMuteStatesRequest>();
            public int InFlight => _inFlight;

            protected override async Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request,
                CancellationToken cancellationToken)
            {
                Interlocked.Increment(ref _inFlight);
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var payload = request.Content != null
                        ? await request.Content.ReadAsByteArrayAsync()
                        : Array.Empty<byte>();
                    var path = request.RequestUri?.AbsolutePath ?? string.Empty;

                    IMessage responseMessage;
                    if (path.EndsWith("/UpdateMuteStates", StringComparison.Ordinal))
                    {
                        MuteRequests.Add(UpdateMuteStatesRequest.Parser.ParseFrom(payload));
                        responseMessage = new UpdateMuteStatesResponse();
                    }
                    else if (path.EndsWith("/SendStats", StringComparison.Ordinal))
                    {
                        responseMessage = new SendStatsResponse();
                    }
                    else
                    {
                        responseMessage = new UpdateMuteStatesResponse();
                    }

                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new ByteArrayContent(responseMessage.ToByteArray())
                    };
                }
                finally
                {
                    Interlocked.Decrement(ref _inFlight);
                }
            }

            private int _inFlight;
        }
    }
}
#endif
