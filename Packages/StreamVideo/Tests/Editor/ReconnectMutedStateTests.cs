#if STREAM_TESTS_ENABLED
using System.Collections;
using System.Linq;
using System.Net;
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
        public IEnumerator When_mutes_are_rejected_permanently_expect_no_retry_until_reconnect()
            => When_mutes_are_rejected_permanently_expect_no_retry_until_reconnect_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_mute_retry_is_rejected_permanently_expect_retry_loop_stops()
            => When_mute_retry_is_rejected_permanently_expect_retry_loop_stops_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_audio_is_forbidden_and_video_unavailable_expect_only_video_retried()
            => When_audio_is_forbidden_and_video_unavailable_expect_only_video_retried_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_mute_fails_with_unrecognized_twirp_code_expect_retried()
            => When_mute_fails_with_unrecognized_twirp_code_expect_retried_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_fast_reuses_healthy_socket_expect_pending_mute_retry_preserved()
            => When_fast_reuses_healthy_socket_expect_pending_mute_retry_preserved_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_pending_mute_retry_wakes_during_reconnecting_before_fast_reuse_expect_retried_after_joined()
            => When_pending_mute_retry_wakes_during_reconnecting_before_fast_reuse_expect_retried_after_joined_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_pending_mute_retry_wakes_during_migrating_expect_retried_after_migration_completes()
            => When_pending_mute_retry_wakes_during_migrating_expect_retried_after_migration_completes_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_video_unmute_resend_fails_during_fast_reconnect_expect_unmute_retried()
            => When_video_unmute_resend_fails_during_fast_reconnect_expect_unmute_retried_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_video_unmute_resend_times_out_during_rejoin_expect_unmute_retried()
            => When_video_unmute_resend_times_out_during_rejoin_expect_unmute_retried_Async()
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

        private async Task When_mutes_are_rejected_permanently_expect_no_retry_until_reconnect_Async()
        {
            _harness.Sfu.MuteStateErrors.Enqueue(new Error { Code = ErrorCode.InternalServerError, ShouldRetry = false });
            _harness.Sfu.MuteStateErrors.Enqueue(new Error { Code = ErrorCode.ParticipantNotFound, ShouldRetry = true });

            await _harness.ConnectAndJoinAsync();
            await _harness.AdvanceSecondsAsync(3);

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "Permanent mute rejections must not fail the join.");
            Assert.That(_harness.Sfu.UpdateMuteStatesRequests.Count, Is.EqualTo(2),
                "Neither an explicit rejection nor a missing participant should trigger another send.");

            _harness.Sfu.SimulateUnexpectedDisconnect();
            await _harness.SettleAsync();
            AssertMutedSentAfter(2, SfuTrackType.Audio, "Reconnect must still resend audio.");
            AssertMutedSentAfter(2, SfuTrackType.Video, "Reconnect must still resend video.");
        }

        private async Task When_mute_retry_is_rejected_permanently_expect_retry_loop_stops_Async()
        {
            for (var i = 0; i < RtcSession.SfuRpcMaxAttempts; i++)
            {
                _harness.Sfu.MuteStateErrors.Enqueue(new Error { Code = ErrorCode.InternalServerError, ShouldRetry = true });
            }
            _harness.Sfu.MuteStateErrors.Enqueue(null); // Video succeeds before the delayed audio retry.
            _harness.Sfu.MuteStateErrors.Enqueue(new Error { Code = ErrorCode.CallNotFound, ShouldRetry = true });

            await _harness.ConnectAndJoinAsync();
            await _harness.AdvanceSecondsAsync(3);

            var audioRequests = _harness.Sfu.UpdateMuteStatesRequests.Count(request =>
                request.MuteStates.Any(state => state.TrackType == SfuTrackType.Audio));
            Assert.That(audioRequests, Is.EqualTo(RtcSession.SfuRpcMaxAttempts + 1),
                "Retry after transient errors exhaust the RPC budget, then stop when the call is gone.");
        }

        private async Task When_audio_is_forbidden_and_video_unavailable_expect_only_video_retried_Async()
        {
            _harness.Sfu.FailNextUpdateMuteStates(1, HttpStatusCode.Forbidden, "permission_denied");
            _harness.Sfu.FailNextUpdateMuteStates(1);

            await _harness.ConnectAndJoinAsync();
            await _harness.AdvanceSecondsAsync(3);

            Assert.That(_harness.Sfu.UpdateMuteStatesRequests.Count, Is.EqualTo(3),
                "The two join requests should be followed by just one transient retry.");
            AssertMutedSentAfter(2, SfuTrackType.Video, "Only the unavailable video request should retry.");
        }

        private async Task When_mute_fails_with_unrecognized_twirp_code_expect_retried_Async()
        {
            _harness.Sfu.FailNextUpdateMuteStates(1, HttpStatusCode.BadGateway, "gateway_timeout");

            await _harness.ConnectAndJoinAsync();
            await _harness.AdvanceSecondsAsync(2);

            Assert.That(_harness.Sfu.UpdateMuteStatesRequests.Count, Is.EqualTo(3),
                "An unrecognized Twirp error code must be treated as retryable, not permanent.");
            AssertMutedSentAfter(2, SfuTrackType.Audio, "The failed audio mute must be retried.");
        }

        private async Task When_fast_reuses_healthy_socket_expect_pending_mute_retry_preserved_Async()
        {
            _harness.Clock.AutoAdvanceShortDelays = false;
            _harness.Sfu.FailNextUpdateMuteStates(1);
            await _harness.ConnectAndJoinAsync();
            Assert.That(_harness.Sfu.UpdateMuteStatesRequests.Count, Is.EqualTo(2),
                "The initial audio retry must still be waiting.");

            _harness.Session.QueuePendingReconnectRequest(WebsocketReconnectStrategy.Fast, "Reuse healthy signaling");
            await _harness.SettleAsync();
            await _harness.AdvanceSecondsAsync(2);

            Assert.That(_harness.PeerConnections.CurrentPublisher.RestartIceCount, Is.EqualTo(1),
                "FAST must restart ICE.");
            Assert.That(_harness.Sfu.JoinRequests.Count, Is.EqualTo(1),
                "FAST must reuse the existing signaling socket.");
            Assert.That(_harness.Sfu.UpdateMuteStatesRequests.Count, Is.EqualTo(3),
                "Only the pending audio mute should be retried.");
            AssertMutedSentAfter(2, SfuTrackType.Audio, "Reusing signaling must not lose the pending mute.");
        }

        private async Task When_pending_mute_retry_wakes_during_reconnecting_before_fast_reuse_expect_retried_after_joined_Async()
        {
            _harness.Clock.AutoAdvanceShortDelays = false;
            _harness.Sfu.FailNextUpdateMuteStates(1);
            await _harness.ConnectAndJoinAsync();
            Assert.That(_harness.Sfu.UpdateMuteStatesRequests.Count, Is.EqualTo(2),
                "The initial audio retry must still be waiting.");

            _harness.Coordinator.FailNextGetCallRequests(3);
            _harness.Session.QueuePendingReconnectRequest(WebsocketReconnectStrategy.Fast, "Reuse healthy signaling");
            await _harness.SettleAsync();
            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Reconnecting),
                "Precondition: failed FAST GetCall must put the session in Reconnecting.");

            // Let the 500ms mute retry timer fire while the session is Reconnecting.
            await _harness.AdvanceSecondsAsync(1.0);
            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Reconnecting),
                "Precondition: session must still be Reconnecting after the mute timer wakes.");
            Assert.That(_harness.Sfu.UpdateMuteStatesRequests.Count, Is.EqualTo(2),
                "Mute retry must not send while Reconnecting.");

            // Complete FAST reconnect reusing the healthy socket, then let the resumed retry run.
            await _harness.AdvanceSecondsAsync(10.0);
            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "FAST reconnect must return to Joined.");
            Assert.That(_harness.Sfu.JoinRequests.Count, Is.EqualTo(1),
                "FAST must reuse the existing signaling socket.");
            Assert.That(_harness.Sfu.UpdateMuteStatesRequests.Count, Is.EqualTo(3),
                "The pending audio mute retry must resume after returning to Joined.");
            AssertMutedSentAfter(2, SfuTrackType.Audio,
                "A pending mute retry woken during Reconnecting must still be sent after FAST socket reuse.");
        }

        private async Task When_pending_mute_retry_wakes_during_migrating_expect_retried_after_migration_completes_Async()
        {
            _harness.Clock.AutoAdvanceShortDelays = false;
            await _harness.ConnectAndJoinAsync();

            var muteCountBeforeMigration = _harness.Sfu.UpdateMuteStatesRequests.Count;
            _harness.Sfu.FailNextUpdateMuteStates(1);
            _harness.Sfu.SendGoAway();
            await _harness.SettleAsync();
            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Migrating),
                "Precondition: session must be Migrating while waiting for ParticipantMigrationComplete.");

            // Let the 500ms mute retry timer wake during Migrating.
            await _harness.AdvanceSecondsAsync(1.0);
            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Migrating),
                "Precondition: session must still be Migrating.");
            Assert.That(_harness.Sfu.UpdateMuteStatesRequests.Count, Is.EqualTo(muteCountBeforeMigration + 2),
                "Mute retry must not send while Migrating.");

            _harness.Sfu.SendParticipantMigrationComplete();
            await _harness.SettleAsync();
            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "Migration completion must return to Joined.");

            await _harness.AdvanceSecondsAsync(1.0);
            Assert.That(_harness.Sfu.UpdateMuteStatesRequests.Count, Is.EqualTo(muteCountBeforeMigration + 3),
                "The pending audio mute retry must resume once migration completes.");
            AssertMutedSentAfter(muteCountBeforeMigration + 2, SfuTrackType.Audio,
                "A pending mute retry woken during Migrating must be sent after Joined.");
        }

        private async Task When_video_unmute_resend_fails_during_fast_reconnect_expect_unmute_retried_Async()
        {
            await _harness.ConnectAndJoinAsync();
            await EnableAudioAndVideoAsync();

            var muteCountBeforeDisconnect = _harness.Sfu.UpdateMuteStatesRequests.Count;
            // FAST resends audio first, then video. Fail both so the video unmute is the one left unsynced.
            _harness.Sfu.FailNextUpdateMuteStates(2);
            _harness.Sfu.SimulateUnexpectedDisconnect();
            await _harness.SettleAsync();

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "A failed mute resend must not fail FAST reconnect.");
            Assert.That(CountUnmutedAfter(muteCountBeforeDisconnect, SfuTrackType.Video), Is.GreaterThanOrEqualTo(2),
                "A failed video unmute resend must be retried after FAST reconnect.");
        }

        private async Task When_video_unmute_resend_times_out_during_rejoin_expect_unmute_retried_Async()
        {
            await _harness.ConnectAndJoinAsync();
            await EnableAudioAndVideoAsync();

            var muteCountBeforeDisconnect = _harness.Sfu.UpdateMuteStatesRequests.Count;

            _harness.Network.SetOnline(false);
            _harness.Sfu.FailNextSocketConnects(1);
            await _harness.AdvanceSecondsAsync(20);
            _harness.Sfu.SimulateUnexpectedDisconnect();
            await _harness.SettleAsync();

            await _harness.AdvanceSecondsAsync(40);
            // Rejoin resends audio first, then video. Stall both so video hits SfuRpcTimeoutSeconds.
            _harness.Sfu.StallNextUpdateMuteStates(2);
            _harness.Network.SetOnline(true);
            await _harness.SettleAsync(4);

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joining),
                "Precondition: rejoin must be awaiting the stalled mute resend.");

            await _harness.AdvanceSecondsAsync(_harness.Session.SfuRpcTimeoutSeconds + 1);
            await _harness.AdvanceSecondsAsync(_harness.Session.SfuRpcTimeoutSeconds + 1);
            await _harness.SettleAsync();

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "A timed-out video unmute resend must not fail the rejoin.");
            Assert.That(CountUnmutedAfter(muteCountBeforeDisconnect, SfuTrackType.Video), Is.GreaterThanOrEqualTo(2),
                "A timed-out video unmute resend must be retried after the rejoin.");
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

        private async Task EnableAudioAndVideoAsync()
        {
            _harness.Session.TrySetPublisherAudioTrackEnabled(true);
            _harness.Session.TrySetPublisherVideoTrackEnabled(true);
            await _harness.SettleAsync();
        }

        private async Task EnableThenDisableAudioAndVideoAsync()
        {
            await EnableAudioAndVideoAsync();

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

        private int CountUnmutedAfter(int requestIndex, SfuTrackType trackType)
        {
            var sessionId = _harness.Session.SessionId.ToString();
            return _harness.Sfu.UpdateMuteStatesRequests.Skip(requestIndex).Count(request =>
                request.SessionId == sessionId &&
                request.MuteStates.Any(state => state.TrackType == trackType && !state.Muted));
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
