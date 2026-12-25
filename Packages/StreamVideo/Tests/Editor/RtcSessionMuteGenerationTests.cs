#if STREAM_TESTS_ENABLED
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Tests.Shared;
using StreamVideo.v1.Sfu.Models;
using UnityEngine.TestTools;
using PublicTrackType = StreamVideo.Core.Models.Sfu.TrackType;
using SfuTrackType = StreamVideo.v1.Sfu.Models.TrackType;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for <see cref="RtcSession"/> mute-state generation, single-flight coalescing under rapid toggles,
    /// and native audio capture transition coalescing (UNI-371).
    /// </summary>
    internal sealed class RtcSessionMuteGenerationTests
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

        [Test]
        public void When_generation_matches_expect_mute_state_is_sent()
        {
            Assert.That(RtcSession.IsLatestMuteGeneration(2, 2), Is.True,
                "The newest enable or disable must be sent to the SFU.");
        }

        [Test]
        public void When_generation_is_stale_expect_mute_state_is_dropped()
        {
            Assert.That(RtcSession.IsLatestMuteGeneration(1, 2), Is.False,
                "A background mute that finishes after resume must not overwrite the unmute.");
        }

        [UnityTest]
        public IEnumerator When_mic_toggled_rapidly_ending_muted_expect_single_flight_and_final_muted_state_applied()
            => When_mic_toggled_rapidly_ending_muted_expect_single_flight_and_final_muted_state_applied_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_mic_toggled_rapidly_ending_unmuted_expect_single_flight_and_final_unmuted_state_applied()
            => When_mic_toggled_rapidly_ending_unmuted_expect_single_flight_and_final_unmuted_state_applied_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_in_flight_mute_fails_after_newer_toggle_expect_latest_state_sent_immediately()
            => When_in_flight_mute_fails_after_newer_toggle_expect_latest_state_sent_immediately_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_final_toggle_after_burst_fails_transiently_expect_retried_in_last_requested_state()
            => When_final_toggle_after_burst_fails_transiently_expect_retried_in_last_requested_state_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [Test]
        public void When_native_audio_capture_toggled_rapidly_expect_coalesced_to_final_state_after_cooldown()
        {
            var transitions = new List<bool>();
            var t = 1f;

            var firstApplied = _harness.Session.TryApplyNativeAudioCaptureUpdate(
                nativeAudioInUse: true, track: null, shouldRecord: true, now: t, force: false,
                applyCapture: start => transitions.Add(start));
            Assert.That(firstApplied, Is.True,
                "The first native audio capture transition must apply immediately.");
            Assert.That(transitions, Is.EqualTo(new[] { true }),
                "The initial capture state must be started.");

            // Rapidly toggle off -> on -> off within the cooldown window.
            Assert.That(_harness.Session.TryApplyNativeAudioCaptureUpdate(
                true, null, shouldRecord: false, now: t + 0.02f, force: false,
                applyCapture: start => transitions.Add(start)), Is.False,
                "Rapid toggles inside the cooldown window must not synchronously thrash native capture.");
            Assert.That(_harness.Session.TryApplyNativeAudioCaptureUpdate(
                true, null, shouldRecord: true, now: t + 0.04f, force: false,
                applyCapture: start => transitions.Add(start)), Is.False,
                "Returning to the already-applied state inside cooldown must not call native capture.");
            Assert.That(_harness.Session.TryApplyNativeAudioCaptureUpdate(
                true, null, shouldRecord: false, now: t + 0.06f, force: false,
                applyCapture: start => transitions.Add(start)), Is.False,
                "The final muted toggle inside cooldown must be deferred until cooldown elapses.");
            Assert.That(transitions, Is.EqualTo(new[] { true }),
                "No intermediate native start/stop calls should run during a tap storm.");

            // Before due time, flush is a no-op.
            Assert.That(_harness.Session.FlushPendingNativeAudioCaptureUpdate(
                true, null, shouldRecord: false, now: t + 0.06f + RtcSession.NativeAudioCaptureCooldownSeconds - 0.01f,
                applyCapture: start => transitions.Add(start)), Is.False,
                "Pending native capture update must wait for the cooldown deadline.");

            // At due time, flush applies once with the final desired state (false = stopped).
            Assert.That(_harness.Session.FlushPendingNativeAudioCaptureUpdate(
                true, null, shouldRecord: false, now: t + 0.06f + RtcSession.NativeAudioCaptureCooldownSeconds,
                applyCapture: start => transitions.Add(start)), Is.True,
                "Pending native capture update must apply once the cooldown elapses.");
            Assert.That(transitions, Is.EqualTo(new[] { true, false }),
                "Rapid capture toggles must settle to the final muted state with a single stop call.");
        }

        private async Task When_mic_toggled_rapidly_ending_muted_expect_single_flight_and_final_muted_state_applied_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var requestsBefore = _harness.Sfu.UpdateMuteStatesRequests.Count;

            var firstRpcGate = _harness.Sfu.GateNextUpdateMuteStates();

            // 20 rapid alternating toggles: starts unmuted (true), ends muted (false).
            for (var i = 0; i < 20; i++)
            {
                ToggleAudio(enabled: i % 2 == 0);
            }

            await _harness.SettleAsync(4);

            var inFlightRequests = GetAudioMuteRequestsSince(requestsBefore);
            Assert.That(inFlightRequests.Count, Is.EqualTo(1),
                "Only one audio UpdateMuteStates RPC may be in flight during a rapid tap storm.");
            Assert.That(_harness.Client.AudioDeviceManager.IsEnabled, Is.False,
                "Local AudioDeviceManager.IsEnabled must already reflect the final muted state.");
            Assert.That(_harness.Session.PublisherAudioTrackIsEnabled, Is.False,
                "Local RtcSession publisher audio state must already reflect the final muted state.");

            firstRpcGate.TrySetResult(true);
            await _harness.SettleAsync();

            var settledRequests = GetAudioMuteRequestsSince(requestsBefore);
            Assert.That(settledRequests.Count, Is.EqualTo(2),
                "A 20-tap burst while one RPC is in flight must coalesce to the initial RPC plus one final sync.");
            Assert.That(settledRequests.Last().MuteStates.Single(s => s.TrackType == SfuTrackType.Audio).Muted,
                Is.True,
                "The final UpdateMuteStates request sent to the SFU must match the last requested muted state.");

            // Control remains usable after the tap storm.
            ToggleAudio(enabled: true);
            await _harness.SettleAsync();
            Assert.That(_harness.Client.AudioDeviceManager.IsEnabled, Is.True,
                "Microphone must remain toggleable back on after a rapid tap storm.");
            Assert.That(GetAudioMuteRequestsSince(requestsBefore).Last().MuteStates
                .Single(s => s.TrackType == SfuTrackType.Audio).Muted, Is.False,
                "Subsequent unmute after a tap storm must be sent cleanly to the SFU.");
        }

        private async Task When_mic_toggled_rapidly_ending_unmuted_expect_single_flight_and_final_unmuted_state_applied_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var requestsBefore = _harness.Sfu.UpdateMuteStatesRequests.Count;

            var firstRpcGate = _harness.Sfu.GateNextUpdateMuteStates();

            // 19 rapid alternating toggles: starts unmuted (true), ends unmuted (true).
            for (var i = 0; i < 19; i++)
            {
                ToggleAudio(enabled: i % 2 == 0);
            }

            await _harness.SettleAsync(4);
            Assert.That(GetAudioMuteRequestsSince(requestsBefore).Count, Is.EqualTo(1),
                "Rapid toggles must stay single-flight while the first RPC is pending.");

            firstRpcGate.TrySetResult(true);
            await _harness.SettleAsync();

            var settledRequests = GetAudioMuteRequestsSince(requestsBefore);
            Assert.That(settledRequests.Count, Is.EqualTo(2),
                "A 19-tap burst must coalesce into at most two RPCs.");
            Assert.That(_harness.Client.AudioDeviceManager.IsEnabled, Is.True,
                "Local AudioDeviceManager.IsEnabled must reflect the final unmuted state.");
            Assert.That(settledRequests.Last().MuteStates.Single(s => s.TrackType == SfuTrackType.Audio).Muted,
                Is.False,
                "The final UpdateMuteStates request must match the last requested unmuted state.");
        }

        private async Task When_in_flight_mute_fails_after_newer_toggle_expect_latest_state_sent_immediately_Async()
        {
            _harness.Clock.AutoAdvanceShortDelays = false;
            await _harness.ConnectAndJoinAsync();
            var requestsBefore = _harness.Sfu.UpdateMuteStatesRequests.Count;

            // First RPC is gated and will fail transiently with a retryable SFU error.
            var firstRpcGate = _harness.Sfu.GateNextUpdateMuteStates();
            _harness.Sfu.MuteStateErrors.Enqueue(new Error
            {
                Code = ErrorCode.InternalServerError,
                ShouldRetry = true,
                Message = "transient"
            });

            ToggleAudio(enabled: true);
            await _harness.SettleAsync(4);

            // User taps mute while the first unmute RPC is still in flight.
            ToggleAudio(enabled: false);
            firstRpcGate.TrySetResult(true);
            await _harness.SettleAsync();

            var requests = GetAudioMuteRequestsSince(requestsBefore);
            Assert.That(requests.Count, Is.EqualTo(2),
                "A superseded failed RPC must not burn internal retries; it must immediately send the latest state.");
            Assert.That(requests[0].MuteStates.Single(s => s.TrackType == SfuTrackType.Audio).Muted, Is.False,
                "First request carried the earlier unmute.");
            Assert.That(requests[1].MuteStates.Single(s => s.TrackType == SfuTrackType.Audio).Muted, Is.True,
                "Second request must immediately send the latest muted state.");
            Assert.That(_harness.Session.PublisherAudioTrackIsEnabled, Is.False,
                "Local state must stay muted.");
        }

        private async Task When_final_toggle_after_burst_fails_transiently_expect_retried_in_last_requested_state_Async()
        {
            _harness.Clock.AutoAdvanceShortDelays = false;
            await _harness.ConnectAndJoinAsync();
            var requestsBefore = _harness.Sfu.UpdateMuteStatesRequests.Count;

            var firstRpcGate = _harness.Sfu.GateNextUpdateMuteStates();

            // Burst ending in muted = true (enabled = false).
            ToggleAudio(enabled: true);
            ToggleAudio(enabled: false);
            ToggleAudio(enabled: true);
            ToggleAudio(enabled: false);
            await _harness.SettleAsync(4);

            // Fail the follow-up RPC once transiently; the next retry should succeed.
            _harness.Sfu.FailNextUpdateMuteStates(1);
            firstRpcGate.TrySetResult(true);
            await _harness.SettleAsync();

            var beforeRetry = GetAudioMuteRequestsSince(requestsBefore);
            Assert.That(beforeRetry.Count, Is.EqualTo(2),
                "After releasing the first RPC, the final muted state must be attempted immediately.");

            await _harness.AdvanceSecondsAsync(2.0);

            var afterRetry = GetAudioMuteRequestsSince(requestsBefore);
            Assert.That(afterRetry.Count, Is.EqualTo(3),
                "A transiently failed final mute state must be retried until the SFU applies it.");
            Assert.That(afterRetry.Last().MuteStates.Single(s => s.TrackType == SfuTrackType.Audio).Muted, Is.True,
                "The retried request must carry the last requested muted state.");
        }

        private void ToggleAudio(bool enabled)
        {
            _harness.Client.AudioDeviceManager.SetEnabled(enabled);
            _harness.Session.SendLatestMuteState(PublicTrackType.Audio, _harness.Session.IsPublisherAudioPublished);
        }

        private List<UpdateMuteStatesRequest> GetAudioMuteRequestsSince(int startIndex)
            => _harness.Sfu.UpdateMuteStatesRequests
                .Skip(startIndex)
                .Where(r => r.MuteStates.Any(s => s.TrackType == SfuTrackType.Audio))
                .ToList();

        private RtcSessionRecoveryHarness _harness;
        private bool _savedIgnoreFailingMessages;
    }
}
#endif
