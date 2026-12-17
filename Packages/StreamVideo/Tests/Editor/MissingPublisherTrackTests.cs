#if STREAM_TESTS_ENABLED
using System.Collections;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Tests.Shared;
using StreamVideo.v1.Sfu.Models;
using Unity.WebRTC;
using UnityEngine.TestTools;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// A track the user still wants must be created when <see cref="PublisherPeerConnection"/> has none, after a
    /// fast reconnect, when suspension ends and when the device is enabled again (UNI-333).
    /// <see cref="FakePublisherPeerConnection"/> has no native peer connection, so these tests assert the request,
    /// not a created track.
    /// </summary>
    internal sealed class MissingPublisherTrackTests
    {
        [SetUp]
        public void SetUp()
        {
            _savedIgnoreFailingMessages = LogAssert.ignoreFailingMessages;
            LogAssert.ignoreFailingMessages = true;
            _harness = new RtcSessionRecoveryHarness();
        }

        [TearDown]
        public void TearDown()
        {
            LogAssert.ignoreFailingMessages = _savedIgnoreFailingMessages;
            _harness?.Dispose();
            _harness = null;
        }

        [UnityTest]
        public IEnumerator When_fast_reconnect_with_audio_and_video_enabled_expect_missing_tracks_requested_once()
            => When_fast_reconnect_with_audio_and_video_enabled_expect_missing_tracks_requested_once_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_fast_reconnect_with_audio_and_video_disabled_expect_no_missing_tracks_request()
            => When_fast_reconnect_with_audio_and_video_disabled_expect_no_missing_tracks_request_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_fast_reconnect_with_video_suspended_expect_only_audio_requested()
            => When_fast_reconnect_with_video_suspended_expect_only_audio_requested_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_fast_reconnect_is_rejected_expect_no_missing_tracks_request_on_kept_publisher()
            => When_fast_reconnect_is_rejected_expect_no_missing_tracks_request_on_kept_publisher_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_rejoin_expect_tracks_created_by_init_and_no_missing_tracks_request()
            => When_rejoin_expect_tracks_created_by_init_and_no_missing_tracks_request_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_camera_enabled_again_while_joined_expect_missing_video_track_requested()
            => When_camera_enabled_again_while_joined_expect_missing_video_track_requested_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_microphone_enabled_again_while_joined_expect_missing_audio_track_requested()
            => When_microphone_enabled_again_while_joined_expect_missing_audio_track_requested_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_camera_enabled_first_time_expect_no_missing_track_request()
            => When_camera_enabled_first_time_expect_no_missing_track_request_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_camera_disabled_again_expect_no_missing_track_request()
            => When_camera_disabled_again_expect_no_missing_track_request_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_camera_enabled_again_while_video_suspended_expect_no_missing_track_request()
            => When_camera_enabled_again_while_video_suspended_expect_no_missing_track_request_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_camera_enabled_again_after_leaving_expect_no_missing_track_request()
            => When_camera_enabled_again_after_leaving_expect_no_missing_track_request_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_camera_enabled_again_while_reconnecting_expect_no_missing_track_request()
            => When_camera_enabled_again_while_reconnecting_expect_no_missing_track_request_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_video_suspension_ends_while_joined_expect_missing_video_track_requested()
            => When_video_suspension_ends_while_joined_expect_missing_video_track_requested_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_audio_suspension_ends_while_joined_expect_missing_audio_track_requested()
            => When_audio_suspension_ends_while_joined_expect_missing_audio_track_requested_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_video_suspension_ends_with_camera_disabled_expect_no_missing_track_request()
            => When_video_suspension_ends_with_camera_disabled_expect_no_missing_track_request_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        private RtcSessionRecoveryHarness _harness;
        private bool _savedIgnoreFailingMessages;

        private async Task When_fast_reconnect_with_audio_and_video_enabled_expect_missing_tracks_requested_once_Async()
        {
            await _harness.ConnectAndJoinAsync();
            await EnableAudioAndVideoAsync();
            var publisher = _harness.PeerConnections.CurrentPublisher;
            publisher.CreateMissingTracksRequests.Clear();

            _harness.Sfu.SimulateUnexpectedDisconnect();
            await _harness.SettleAsync();

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "FAST reconnect must return to Joined.");
            Assert.That(_harness.PeerConnections.CurrentPublisher, Is.SameAs(publisher),
                "FAST reconnect must reuse the publisher.");
            Assert.That(publisher.CreateMissingTracksRequests, Is.EqualTo(new[] { (true, true) }),
                "FAST reconnect must ask the kept publisher once to create the wanted audio and video tracks.");
            Assert.That(publisher.RestartIceCount, Is.EqualTo(1),
                "FAST reconnect must still restart ICE once.");
            Assert.That(publisher.RestartIceCountAtLastCreateMissingTracksRequest, Is.EqualTo(1),
                "FAST reconnect must create missing tracks after the awaited ICE restart, or their negotiation defers the restart out of the join.");
        }

        private async Task When_fast_reconnect_with_audio_and_video_disabled_expect_no_missing_tracks_request_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var publisher = _harness.PeerConnections.CurrentPublisher;

            _harness.Sfu.SimulateUnexpectedDisconnect();
            await _harness.SettleAsync();

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "FAST reconnect must return to Joined.");
            Assert.That(publisher.CreateMissingTracksRequests, Is.Empty,
                "FAST reconnect must not create tracks the user turned off.");
        }

        private async Task When_fast_reconnect_with_video_suspended_expect_only_audio_requested_Async()
        {
            await _harness.ConnectAndJoinAsync();
            await EnableAudioAndVideoAsync();
            _harness.Session.SetPublisherVideoSuspended(true);
            var publisher = _harness.PeerConnections.CurrentPublisher;
            publisher.CreateMissingTracksRequests.Clear();

            _harness.Sfu.SimulateUnexpectedDisconnect();
            await _harness.SettleAsync();

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "FAST reconnect must return to Joined.");
            Assert.That(publisher.CreateMissingTracksRequests, Is.EqualTo(new[] { (true, false) }),
                "FAST reconnect must not create a video track while video is suspended.");
            Assert.That(_harness.Session.PublisherVideoTrackIsEnabled, Is.True,
                "Suspension must keep the user's video flag.");
        }

        private async Task When_fast_reconnect_is_rejected_expect_no_missing_tracks_request_on_kept_publisher_Async()
        {
            await _harness.ConnectAndJoinAsync();
            await EnableAudioAndVideoAsync();
            var publisher = _harness.PeerConnections.CurrentPublisher;
            publisher.CreateMissingTracksRequests.Clear();

            _harness.Sfu.RespondNextJoinWithReconnectedFalse();
            _harness.Sfu.SimulateUnexpectedDisconnect();
            await _harness.SettleAsync();

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "A rejected FAST reconnect must recover to Joined.");
            Assert.That(_harness.Sfu.JoinRequests.Last().ReconnectDetails.Strategy,
                Is.EqualTo(WebsocketReconnectStrategy.Rejoin),
                "A rejected FAST reconnect must escalate to REJOIN.");
            Assert.That(publisher.CreateMissingTracksRequests, Is.Empty,
                "A rejected FAST reconnect must not create tracks on the publisher it is about to replace.");
        }

        private async Task When_rejoin_expect_tracks_created_by_init_and_no_missing_tracks_request_Async()
        {
            await _harness.ConnectAndJoinAsync();
            await EnableAudioAndVideoAsync();
            var initialPublisher = _harness.PeerConnections.CurrentPublisher;

            initialPublisher.SimulateConnectionState(RTCPeerConnectionState.Failed);
            await _harness.SettleAsync();

            var publisher = _harness.PeerConnections.CurrentPublisher;
            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "REJOIN must return to Joined.");
            Assert.That(publisher, Is.Not.SameAs(initialPublisher), "REJOIN must create a new publisher.");
            Assert.That(publisher.InitTracksCount, Is.EqualTo(1),
                "The new publisher must create its tracks in InitPublisherTracksAsync.");
            Assert.That(publisher.CreateMissingTracksRequests, Is.Empty,
                "REJOIN must not ask for missing tracks on top of InitPublisherTracksAsync.");
        }

        private async Task When_camera_enabled_again_while_joined_expect_missing_video_track_requested_Async()
        {
            await _harness.ConnectAndJoinAsync();
            await EnableAudioAndVideoAsync();
            var publisher = _harness.PeerConnections.CurrentPublisher;
            publisher.CreateMissingTracksRequests.Clear();

            _harness.Client.VideoDeviceManager.SetEnabled(true);

            Assert.That(publisher.CreateMissingTracksRequests, Is.EqualTo(new[] { (false, true) }),
                "Enabling an enabled camera must ask the publisher to create a missing video track.");
            Assert.That(_harness.Session.PublisherVideoTrackIsEnabled, Is.True,
                "Enabling an enabled camera must keep the video flag.");
        }

        private async Task When_microphone_enabled_again_while_joined_expect_missing_audio_track_requested_Async()
        {
            await _harness.ConnectAndJoinAsync();
            await EnableAudioAndVideoAsync();
            var publisher = _harness.PeerConnections.CurrentPublisher;
            publisher.CreateMissingTracksRequests.Clear();

            _harness.Client.AudioDeviceManager.SetEnabled(true);

            Assert.That(publisher.CreateMissingTracksRequests, Is.EqualTo(new[] { (true, false) }),
                "Enabling an enabled microphone must ask the publisher to create a missing audio track.");
            Assert.That(_harness.Session.PublisherAudioTrackIsEnabled, Is.True,
                "Enabling an enabled microphone must keep the audio flag.");
        }

        private async Task When_camera_enabled_first_time_expect_no_missing_track_request_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var publisher = _harness.PeerConnections.CurrentPublisher;

            _harness.Client.VideoDeviceManager.SetEnabled(true);

            Assert.That(_harness.Session.PublisherVideoTrackIsEnabled, Is.True,
                "Enabling a disabled camera must set the video flag.");
            Assert.That(publisher.CreateMissingTracksRequests, Is.Empty,
                "Enabling a disabled camera must create the track through the flag change, not the missing track request.");
        }

        private async Task When_camera_disabled_again_expect_no_missing_track_request_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var publisher = _harness.PeerConnections.CurrentPublisher;

            _harness.Client.VideoDeviceManager.SetEnabled(false);

            Assert.That(publisher.CreateMissingTracksRequests, Is.Empty,
                "Disabling a disabled camera must not create a track.");
        }

        private async Task When_camera_enabled_again_while_video_suspended_expect_no_missing_track_request_Async()
        {
            await _harness.ConnectAndJoinAsync();
            await EnableAudioAndVideoAsync();
            _harness.Session.SetPublisherVideoSuspended(true);
            var publisher = _harness.PeerConnections.CurrentPublisher;
            publisher.CreateMissingTracksRequests.Clear();

            _harness.Client.VideoDeviceManager.SetEnabled(true);

            Assert.That(publisher.CreateMissingTracksRequests, Is.Empty,
                "Enabling an enabled camera must not create a video track while video is suspended.");
        }

        private async Task When_camera_enabled_again_after_leaving_expect_no_missing_track_request_Async()
        {
            var call = await _harness.ConnectAndJoinAsync();
            await EnableAudioAndVideoAsync();
            var publisher = _harness.PeerConnections.CurrentPublisher;
            await call.LeaveAsync();
            await _harness.SettleAsync();
            publisher.CreateMissingTracksRequests.Clear();

            _harness.Client.VideoDeviceManager.SetEnabled(true);

            Assert.That(_harness.Session.CallState, Is.Not.EqualTo(CallingState.Joined),
                "Precondition: the call was left.");
            Assert.That(publisher.CreateMissingTracksRequests, Is.Empty,
                "Enabling an enabled camera outside a joined call must not create a track.");
        }

        private async Task When_camera_enabled_again_while_reconnecting_expect_no_missing_track_request_Async()
        {
            await _harness.ConnectAndJoinAsync();
            await EnableAudioAndVideoAsync();
            var publisher = _harness.PeerConnections.CurrentPublisher;

            _harness.Sfu.StallNextJoinResponses(1);
            _harness.Sfu.SimulateUnexpectedDisconnect();
            await _harness.SettleAsync();
            publisher.CreateMissingTracksRequests.Clear();

            _harness.Client.VideoDeviceManager.SetEnabled(true);

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joining),
                "Precondition: the FAST reconnect is waiting for the SFU join response.");
            Assert.That(_harness.Session.Publisher, Is.SameAs(publisher),
                "Precondition: the FAST reconnect keeps the publisher.");
            Assert.That(publisher.CreateMissingTracksRequests, Is.Empty,
                "Enabling an enabled camera while reconnecting must not create a track.");
        }

        private async Task When_video_suspension_ends_while_joined_expect_missing_video_track_requested_Async()
        {
            await _harness.ConnectAndJoinAsync();
            await EnableAudioAndVideoAsync();
            _harness.Session.SetPublisherVideoSuspended(true);
            var publisher = _harness.PeerConnections.CurrentPublisher;
            publisher.CreateMissingTracksRequests.Clear();

            _harness.Session.SetPublisherVideoSuspended(false);

            Assert.That(publisher.CreateMissingTracksRequests, Is.EqualTo(new[] { (false, true) }),
                "Ending video suspension must ask the publisher to create a missing video track.");
        }

        private async Task When_audio_suspension_ends_while_joined_expect_missing_audio_track_requested_Async()
        {
            await _harness.ConnectAndJoinAsync();
            await EnableAudioAndVideoAsync();
            _harness.Session.SetPublisherAudioSuspended(true);
            var publisher = _harness.PeerConnections.CurrentPublisher;
            publisher.CreateMissingTracksRequests.Clear();

            _harness.Session.SetPublisherAudioSuspended(false);

            Assert.That(publisher.CreateMissingTracksRequests, Is.EqualTo(new[] { (true, false) }),
                "Ending audio suspension must ask the publisher to create a missing audio track.");
        }

        private async Task When_video_suspension_ends_with_camera_disabled_expect_no_missing_track_request_Async()
        {
            await _harness.ConnectAndJoinAsync();
            _harness.Session.SetPublisherVideoSuspended(true);
            var publisher = _harness.PeerConnections.CurrentPublisher;

            _harness.Session.SetPublisherVideoSuspended(false);

            Assert.That(publisher.CreateMissingTracksRequests, Is.Empty,
                "Ending video suspension must not create a track the user turned off.");
        }

        private async Task EnableAudioAndVideoAsync()
        {
            _harness.Session.TrySetPublisherAudioTrackEnabled(true);
            _harness.Session.TrySetPublisherVideoTrackEnabled(true);
            await _harness.SettleAsync();
        }
    }
}
#endif
