#if STREAM_TESTS_ENABLED
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Threading;
using System.Threading.Tasks;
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
using StreamVideo.Libs.Logs;
using StreamVideo.Libs.NetworkMonitors;
using StreamVideo.Libs.Serialization;
using StreamVideo.Libs.Time;
using StreamVideo.Tests.Shared;
using StreamVideo.v1.Sfu.Events;
using StreamVideo.v1.Sfu.Models;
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
        }

        [TearDown]
        public void TearDown()
        {
            _session?.Dispose();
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

        [UnityTest]
        public IEnumerator When_not_joined_expect_start_fails()
            => When_not_joined_expect_start_fails_Async().RunAsIEnumerator();

        private async Task When_not_joined_expect_start_fails_Async()
        {
            var error = Assert.ThrowsAsync<InvalidOperationException>(() => _session.StartScreenShareAsync(null, default));
            Assert.That(error.Message, Does.Contain("joining"),
                "Screen share start requires a joined call.");
            await Task.CompletedTask;
        }

        [UnityTest]
        public IEnumerator When_capability_missing_expect_start_fails()
            => When_capability_missing_expect_start_fails_Async().RunAsIEnumerator();

        private async Task When_capability_missing_expect_start_fails_Async()
        {
            JoinCall(screenShareCapability: false, screensharingEnabled: true);
            var error = Assert.ThrowsAsync<InvalidOperationException>(() => _session.StartScreenShareAsync(null, default));
            Assert.That(error.Message, Does.Contain("permission"),
                "Missing screenshare capability must fail the start.");
            await Task.CompletedTask;
        }

        [UnityTest]
        public IEnumerator When_screensharing_disabled_expect_start_fails()
            => When_screensharing_disabled_expect_start_fails_Async().RunAsIEnumerator();

        private async Task When_screensharing_disabled_expect_start_fails_Async()
        {
            JoinCall(screenShareCapability: true, screensharingEnabled: false);
            var error = Assert.ThrowsAsync<InvalidOperationException>(() => _session.StartScreenShareAsync(null, default));
            Assert.That(error.Message, Does.Contain("disabled"),
                "Call settings must be able to disable screen share.");
            await Task.CompletedTask;
        }

        [UnityTest]
        public IEnumerator When_platform_unsupported_expect_start_fails()
            => When_platform_unsupported_expect_start_fails_Async().RunAsIEnumerator();

        private async Task When_platform_unsupported_expect_start_fails_Async()
        {
            _capturer.IsSupported = false;
            JoinCall(screenShareCapability: true, screensharingEnabled: true);
            Assert.That(_session.IsScreenShareSupported, Is.False, "Unsupported capturers report false.");
            Assert.ThrowsAsync<NotSupportedException>(() => _session.StartScreenShareAsync(null, default));
            await Task.CompletedTask;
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

            var participant = CreateParticipant("remote");
            participant.SetTrack(PublishTrackType.ScreenShareAudio, media, out var streamTrack);
            Assert.That(participant.GetTracks(), Does.Contain(streamTrack),
                "GetTracks includes screenshare audio after it is bound.");
            Assert.That(participant.ScreenShareAudioTrack, Is.SameAs(streamTrack));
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

        private float _currentTime;
        private ITimeService _timeService;
        private RtcSession _session;
        private FakeScreenShareCapturer _capturer;

        private sealed class FakeScreenShareCapturer : IScreenShareCapturer
        {
            public bool IsSupported { get; set; } = true;
            public bool IsCapturing { get; private set; }
            public Texture CaptureTexture => null;
            public bool IsShareAudioActive => false;
            public int StopCount { get; private set; }
            public event Action Stopped;

            public Task StartAsync(ScreenShareCaptureRequest request, CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                IsCapturing = true;
                return Task.CompletedTask;
            }

            public void Stop()
            {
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
        }
    }
}
#endif
