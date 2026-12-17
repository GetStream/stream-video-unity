#if STREAM_TESTS_ENABLED
using System.Collections;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Tests.Shared;
using StreamVideo.v1.Sfu.Models;
using UnityEngine.TestTools;
using SfuTrackType = StreamVideo.v1.Sfu.Models.TrackType;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// A track the user turned off must be reported muted to the SFU after a join, a fast reconnect, a rejoin
    /// or a migration (UNI-317).
    /// </summary>
    internal sealed class ReconnectMutedStateTests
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
        public IEnumerator When_fast_reconnect_with_audio_and_video_disabled_expect_muted_states_resent()
            => When_fast_reconnect_with_audio_and_video_disabled_expect_muted_states_resent_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_rejoin_with_audio_and_video_disabled_expect_muted_states_resent()
            => When_rejoin_with_audio_and_video_disabled_expect_muted_states_resent_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_join_with_audio_and_video_disabled_expect_muted_states_sent()
            => When_join_with_audio_and_video_disabled_expect_muted_states_sent_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_migrating_with_audio_and_video_disabled_expect_muted_states_resent()
            => When_migrating_with_audio_and_video_disabled_expect_muted_states_resent_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_mute_state_requests_fail_during_join_expect_join_completes()
            => When_mute_state_requests_fail_during_join_expect_join_completes_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_audio_disabled_while_joined_expect_no_mute_resend_and_no_reconnect()
            => When_audio_disabled_while_joined_expect_no_mute_resend_and_no_reconnect_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        private RtcSessionRecoveryHarness _harness;
        private bool _savedIgnoreFailingMessages;

        private async Task When_join_with_audio_and_video_disabled_expect_muted_states_sent_Async()
        {
            await _harness.ConnectAndJoinAsync();

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined));
            AssertMutedSentAfter(0, SfuTrackType.Audio,
                "A join with the microphone off must send audio as muted.");
            AssertMutedSentAfter(0, SfuTrackType.Video,
                "A join with the camera off must send video as muted.");
            AssertCaptureStaysOff();
        }

        private async Task When_migrating_with_audio_and_video_disabled_expect_muted_states_resent_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var initialSessionId = _harness.Session.SessionId.ToString();
            await EnableThenDisableAudioAndVideoAsync();

            var muteCountBeforeMigration = _harness.Sfu.UpdateMuteStatesRequests.Count;
            _harness.Sfu.SendGoAway();
            await _harness.SettleAsync();
            _harness.Sfu.SendParticipantMigrationComplete();
            await _harness.SettleAsync();

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "Migration must return to Joined.");
            Assert.That(_harness.Sfu.JoinRequests.Last().ReconnectDetails.Strategy,
                Is.EqualTo(WebsocketReconnectStrategy.Migrate), "Recovery after GoAway must use MIGRATE.");
            Assert.That(_harness.Session.SessionId.ToString(), Is.EqualTo(initialSessionId),
                "Migration must keep the session.");

            AssertMutedSentAfter(muteCountBeforeMigration, SfuTrackType.Audio,
                "Migration must resend audio as muted when the microphone is off.");
            AssertMutedSentAfter(muteCountBeforeMigration, SfuTrackType.Video,
                "Migration must resend video as muted when the camera is off.");
            AssertCaptureStaysOff();
        }

        private async Task When_mute_state_requests_fail_during_join_expect_join_completes_Async()
        {
            _harness.Sfu.FailNextUpdateMuteStates(2);

            await _harness.ConnectAndJoinAsync();

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "A failed mute state request must not fail the join.");
            Assert.That(_harness.Sfu.JoinRequests.Count, Is.EqualTo(1),
                "A failed mute state request must not make the join retry.");
            Assert.That(_harness.Sfu.UpdateMuteStatesFailuresLeft, Is.EqualTo(0),
                "Both the audio and the video mute state requests must get the scripted failure.");
            AssertMutedSentAfter(0, SfuTrackType.Audio,
                "A join with the microphone off must try to send audio as muted.");
            AssertMutedSentAfter(0, SfuTrackType.Video,
                "A failed audio mute state request must not skip the video one.");
        }

        private async Task When_fast_reconnect_with_audio_and_video_disabled_expect_muted_states_resent_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var initialSessionId = _harness.Session.SessionId.ToString();
            var publisher = _harness.PeerConnections.CurrentPublisher;
            await EnableThenDisableAudioAndVideoAsync();

            var muteCountBeforeDisconnect = _harness.Sfu.UpdateMuteStatesRequests.Count;
            _harness.Sfu.SimulateUnexpectedDisconnect();
            await _harness.SettleAsync();

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "FAST reconnect must return to Joined.");
            Assert.That(_harness.Session.SessionId.ToString(), Is.EqualTo(initialSessionId),
                "FAST reconnect must keep the session.");
            Assert.That(_harness.PeerConnections.CurrentPublisher, Is.SameAs(publisher),
                "FAST reconnect must reuse the publisher.");

            AssertMutedSentAfter(muteCountBeforeDisconnect, SfuTrackType.Audio,
                "FAST reconnect must resend audio as muted when the microphone is off.");
            AssertMutedSentAfter(muteCountBeforeDisconnect, SfuTrackType.Video,
                "FAST reconnect must resend video as muted when the camera is off.");
            AssertCaptureStaysOff();
        }

        private async Task When_rejoin_with_audio_and_video_disabled_expect_muted_states_resent_Async()
        {
            await _harness.ConnectAndJoinAsync();
            await EnableThenDisableAudioAndVideoAsync();

            var muteCountBeforeDisconnect = _harness.Sfu.UpdateMuteStatesRequests.Count;

            _harness.Network.SetOnline(false);
            _harness.Sfu.FailNextSocketConnects(1);
            await _harness.AdvanceSecondsAsync(20);
            _harness.Sfu.SimulateUnexpectedDisconnect();
            await _harness.SettleAsync();

            // Past the fast reconnect deadline, so recovery must rejoin
            await _harness.AdvanceSecondsAsync(40);
            _harness.Network.SetOnline(true);
            await _harness.SettleAsync();

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "Rejoin after a long outage must return to Joined.");
            Assert.That(_harness.Sfu.JoinRequests.Last().ReconnectDetails.Strategy,
                Is.EqualTo(WebsocketReconnectStrategy.Rejoin),
                "Recovery after the fast reconnect deadline must use REJOIN.");

            AssertMutedSentAfter(muteCountBeforeDisconnect, SfuTrackType.Audio,
                "Rejoin must send audio as muted when the microphone is off.");
            AssertMutedSentAfter(muteCountBeforeDisconnect, SfuTrackType.Video,
                "Rejoin must send video as muted when the camera is off.");
            AssertCaptureStaysOff();
        }

        // The fake publisher has no native audio track, so the online send from ApplyPublisherAudioOutputState
        // returns early. Any request seen here can only come from the join resend, which must not run.
        private async Task When_audio_disabled_while_joined_expect_no_mute_resend_and_no_reconnect_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var initialSessionId = _harness.Session.SessionId.ToString();
            var joinRequestCount = _harness.Sfu.JoinRequests.Count;
            _harness.Session.TrySetPublisherAudioTrackEnabled(true);
            await _harness.SettleAsync();
            Assert.That(_harness.PeerConnections.CurrentPublisher.PublisherAudioTrack, Is.Null,
                "Precondition: the fake publisher has no audio track, so the online mute sends nothing.");

            var muteCountBefore = _harness.Sfu.UpdateMuteStatesRequests.Count;
            _harness.Session.TrySetPublisherAudioTrackEnabled(false);
            await _harness.SettleAsync();

            Assert.That(_harness.Sfu.UpdateMuteStatesRequests.Count, Is.EqualTo(muteCountBefore),
                "Disabling the microphone while joined must not resend the mute states.");
            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "An online mute must not leave the Joined state.");
            Assert.That(_harness.Sfu.JoinRequests.Count, Is.EqualTo(joinRequestCount),
                "An online mute must not trigger a reconnect.");
            Assert.That(_harness.Session.SessionId.ToString(), Is.EqualTo(initialSessionId),
                "An online mute must keep the session.");
            Assert.That(_harness.Session.IsPublisherAudioPublished, Is.False,
                "The microphone must stay off after an online mute.");
        }

        private async Task EnableThenDisableAudioAndVideoAsync()
        {
            _harness.Session.TrySetPublisherAudioTrackEnabled(true);
            _harness.Session.TrySetPublisherVideoTrackEnabled(true);
            await _harness.SettleAsync();

            _harness.Session.TrySetPublisherAudioTrackEnabled(false);
            _harness.Session.TrySetPublisherVideoTrackEnabled(false);
            await _harness.SettleAsync();
        }

        private void AssertMutedSentAfter(int requestIndex, SfuTrackType trackType, string message)
        {
            var sessionId = _harness.Session.SessionId.ToString();
            var muted = _harness.Sfu.UpdateMuteStatesRequests.Skip(requestIndex).Any(request =>
                request.SessionId == sessionId &&
                request.MuteStates.Any(state => state.TrackType == trackType && state.Muted));
            Assert.That(muted, Is.True, message + " The request must carry the current session id.");
        }

        private void AssertCaptureStaysOff()
        {
            Assert.That(_harness.Session.IsPublisherAudioPublished, Is.False,
                "Resending the mute state must not turn the microphone back on.");
            Assert.That(_harness.Session.IsPublisherVideoPublished, Is.False,
                "Resending the mute state must not turn the camera back on.");
        }
    }
}
#endif
