#if STREAM_TESTS_ENABLED
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using StreamVideo.Core.DeviceManagers;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Tests.Shared;
using StreamVideo.v1.Sfu.Models;
using StreamVideo.v1.Sfu.Signal;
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
            _harness.Session.NativeAudioCaptureHandlerForTests = start => transitions.Add(start);
            _harness.Session.SetAudioRecordingDevice(new MicrophoneDeviceInfo(0, "Test Mic"));
            _harness.Clock.Advance(TimeSpan.FromSeconds(1.0));

            _harness.Session.TrySetPublisherAudioTrackEnabled(true);
            Assert.That(transitions, Is.EqualTo(new[] { true }),
                "The first native audio capture transition must apply immediately.");

            // Rapidly toggle off -> on -> off within the cooldown window.
            _harness.Clock.Advance(TimeSpan.FromSeconds(0.02));
            _harness.Session.TrySetPublisherAudioTrackEnabled(false);
            _harness.Clock.Advance(TimeSpan.FromSeconds(0.02));
            _harness.Session.TrySetPublisherAudioTrackEnabled(true);
            _harness.Clock.Advance(TimeSpan.FromSeconds(0.02));
            _harness.Session.TrySetPublisherAudioTrackEnabled(false);
            Assert.That(transitions, Is.EqualTo(new[] { true }),
                "No intermediate native start/stop calls should run during a tap storm inside the cooldown window.");

            // Before due time, Update() does not flush the deferred stop.
            _harness.Clock.Advance(TimeSpan.FromSeconds(RtcSession.NativeAudioCaptureCooldownSeconds - 0.02f));
            _harness.Session.Update();
            Assert.That(transitions, Is.EqualTo(new[] { true }),
                "Pending native capture update must wait for the cooldown deadline.");

            // Once cooldown elapses, Update() flushes once with the final desired state (false = stopped).
            _harness.Clock.Advance(TimeSpan.FromSeconds(0.03));
            _harness.Session.Update();
            Assert.That(transitions, Is.EqualTo(new[] { true, false }),
                "Rapid capture toggles must settle through Update() to the final muted state with a single stop call.");
        }

        [Test]
        public void When_app_resumes_muted_after_deferred_native_capture_stop_expect_capture_stopped_and_subsequent_unmute_restarts_capture()
        {
            var transitions = new List<bool>();
            _harness.Session.NativeAudioCaptureHandlerForTests = start => transitions.Add(start);
            _harness.Session.SetAudioRecordingDevice(new MicrophoneDeviceInfo(0, "Test Mic"));
            _harness.Session.SetNativeAudioPlaybackOpenForTests(true);
            _harness.Clock.Advance(TimeSpan.FromSeconds(1.0));

            _harness.Session.TrySetPublisherAudioTrackEnabled(true);
            Assert.That(transitions, Is.EqualTo(new[] { true }),
                "Precondition: initial unmute starts native capture.");

            // Mute inside the cooldown window so StopLocalAudioCapture is deferred.
            _harness.Clock.Advance(TimeSpan.FromSeconds(0.02));
            _harness.Session.TrySetPublisherAudioTrackEnabled(false);
            Assert.That(transitions, Is.EqualTo(new[] { true }),
                "Precondition: mute inside cooldown defers native capture stop.");

            // App pauses and resumes while still muted (playback-only resume).
            _harness.Session.RestartAudioDevicesAfterResume(nativeAudioInUse: true, isIos: true);
            Assert.That(transitions, Is.EqualTo(new[] { true, false }),
                "Muted resume must apply the deferred native capture stop instead of leaving capture marked started.");

            // Unmuting after resume must restart native capture rather than skipping it as already started.
            _harness.Clock.Advance(TimeSpan.FromSeconds(RtcSession.NativeAudioCaptureCooldownSeconds + 0.05));
            _harness.Session.TrySetPublisherAudioTrackEnabled(true);
            Assert.That(transitions, Is.EqualTo(new[] { true, false, true }),
                "Unmuting after a muted resume must restart native capture.");
        }

        [Test]
        public void When_audio_suspended_inside_native_capture_cooldown_expect_capture_stopped_immediately()
        {
            var transitions = new List<bool>();
            _harness.Session.NativeAudioCaptureHandlerForTests = start => transitions.Add(start);
            _harness.Session.SetAudioRecordingDevice(new MicrophoneDeviceInfo(0, "Test Mic"));
            _harness.Clock.Advance(TimeSpan.FromSeconds(1.0));

            _harness.Session.TrySetPublisherAudioTrackEnabled(true);
            Assert.That(transitions, Is.EqualTo(new[] { true }),
                "Precondition: initial unmute starts native capture.");

            _harness.Clock.Advance(TimeSpan.FromSeconds(0.02));
            _harness.Session.SetPublisherAudioSuspended(true);
            Assert.That(transitions, Is.EqualTo(new[] { true, false }),
                "Suspending audio on pause must stop native capture immediately even inside the cooldown window.");
        }

        [Test]
        public void When_muted_inside_native_capture_cooldown_and_audio_suspended_expect_capture_stopped_immediately()
        {
            var transitions = new List<bool>();
            _harness.Session.NativeAudioCaptureHandlerForTests = start => transitions.Add(start);
            _harness.Session.SetAudioRecordingDevice(new MicrophoneDeviceInfo(0, "Test Mic"));
            _harness.Clock.Advance(TimeSpan.FromSeconds(1.0));

            _harness.Session.TrySetPublisherAudioTrackEnabled(true);
            Assert.That(transitions, Is.EqualTo(new[] { true }),
                "Precondition: initial unmute starts native capture.");

            // Mute inside cooldown so native stop is deferred.
            _harness.Clock.Advance(TimeSpan.FromSeconds(0.02));
            _harness.Session.TrySetPublisherAudioTrackEnabled(false);
            Assert.That(transitions, Is.EqualTo(new[] { true }),
                "Precondition: mute inside cooldown defers native capture stop.");

            // App pauses and suspends audio while already muted.
            _harness.Clock.Advance(TimeSpan.FromSeconds(0.02));
            _harness.Session.SetPublisherAudioSuspended(true);
            Assert.That(transitions, Is.EqualTo(new[] { true, false }),
                "Suspending audio while already muted must still flush a deferred native capture stop immediately.");

            // Resuming while still muted must not restart or spuriously re-stop capture.
            _harness.Session.SetPublisherAudioSuspended(false);
            _harness.Session.RestartAudioDevicesAfterResume(nativeAudioInUse: true, isIos: true);
            Assert.That(transitions, Is.EqualTo(new[] { true, false }),
                "Resuming while still muted after a forced stop must not emit extra capture transitions.");

            // Unmuting after cooldown must restart native capture cleanly.
            _harness.Clock.Advance(TimeSpan.FromSeconds(RtcSession.NativeAudioCaptureCooldownSeconds + 0.05));
            _harness.Session.TrySetPublisherAudioTrackEnabled(true);
            Assert.That(transitions, Is.EqualTo(new[] { true, false, true }),
                "Unmuting after resume must restart native capture.");
        }

        [Test]
        public void When_muted_inside_native_capture_cooldown_and_flushed_for_background_pause_expect_capture_stopped_immediately()
        {
            var transitions = new List<bool>();
            _harness.Session.NativeAudioCaptureHandlerForTests = start => transitions.Add(start);
            _harness.Session.SetAudioRecordingDevice(new MicrophoneDeviceInfo(0, "Test Mic"));
            _harness.Clock.Advance(TimeSpan.FromSeconds(1.0));

            _harness.Session.TrySetPublisherAudioTrackEnabled(true);
            _harness.Session.FlushPendingNativeAudioCaptureUpdate();
            Assert.That(transitions, Is.EqualTo(new[] { true }),
                "Flushing when no deferred native capture update is pending must be a no-op.");

            // Mute inside cooldown so native stop is deferred.
            _harness.Clock.Advance(TimeSpan.FromSeconds(0.02));
            _harness.Session.TrySetPublisherAudioTrackEnabled(false);
            Assert.That(transitions, Is.EqualTo(new[] { true }),
                "Precondition: mute inside cooldown defers native capture stop.");

            // Background pause with background audio enabled (no suspension) must still flush the deferred stop.
            _harness.Clock.Advance(TimeSpan.FromSeconds(0.02));
            _harness.Session.FlushPendingNativeAudioCaptureUpdate();
            Assert.That(transitions, Is.EqualTo(new[] { true, false }),
                "Flushing pending native capture updates on background pause must stop capture immediately.");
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
            var secondRpcGate = _harness.Sfu.GateNextUpdateMuteStates();

            // Burst ending in muted = true (enabled = false).
            ToggleAudio(enabled: true);
            ToggleAudio(enabled: false);
            ToggleAudio(enabled: true);
            ToggleAudio(enabled: false);
            await _harness.SettleAsync(4);

            // Release the superseded first RPC so the coalesced follow-up RPC enters secondRpcGate.
            firstRpcGate.TrySetResult(true);
            await _harness.SettleAsync(4);

            var beforeRetry = GetAudioMuteRequestsSince(requestsBefore);
            Assert.That(beforeRetry.Count, Is.EqualTo(2),
                "After releasing the first RPC, the final muted state must be attempted immediately.");

            // Fail the follow-up RPC once transiently; the next retry should succeed.
            _harness.Sfu.FailNextUpdateMuteStates(1);
            secondRpcGate.TrySetResult(true);
            await _harness.SettleAsync(4);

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
