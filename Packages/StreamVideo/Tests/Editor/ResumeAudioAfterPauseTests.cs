#if STREAM_TESTS_ENABLED
using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Reflection;
using NSubstitute;
using NUnit.Framework;
using StreamVideo.Core;
using StreamVideo.Core.Configs;
using StreamVideo.Core.DeviceManagers;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Core.LowLevelClient.WebSockets;
using StreamVideo.Core.Platform;
using StreamVideo.Core.StatefulModels;
using StreamVideo.Libs.AppInfo;
using StreamVideo.Libs.Http;
using StreamVideo.Libs.Logs;
using StreamVideo.Libs.NetworkMonitors;
using StreamVideo.Libs.Serialization;
using StreamVideo.Libs.Time;
using StreamVideo.Libs.Websockets;
using UnityEngine;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for <see cref="RtcSession.RestartAudioDevicesAfterResume()"/>,
    /// <see cref="StreamVideoClient.OnApplicationPause"/> and
    /// <see cref="StreamVideoClient.UpdateAudioDeviceRecovery"/>.
    /// The Editor is not a mobile player, so pause tests call
    /// <see cref="StreamVideoClient.EnableMobilePauseForTests"/> and pass
    /// <c>nativeAudioInUse: true</c> with the platform under test. Native calls stay behind the player const.
    /// </summary>
    internal sealed class ResumeAudioAfterPauseTests
    {
        [SetUp]
        public void SetUp() => CreateClient(suspendAudioOnBackground: false);

        [TearDown]
        public void TearDown()
        {
            _client?.Dispose();
            _client = null;
            _session = null;
        }

        [Test]
        public void When_ios_microphone_resumes_expect_capture_attached_after_playback_opens_and_no_mute_request()
        {
            PublishMicrophone(CallingState.Joined);
            _session.SetNativeAudioPlaybackOpenForTests(true);
            var audioGeneration = Field<int>("_audioMuteGeneration");
            var videoGeneration = Field<int>("_videoMuteGeneration");

            _session.RestartAudioDevicesAfterResume(nativeAudioInUse: true, isIos: true);

            AssertSteps(CaptureAndPlayback,
                "Stopping iOS playback detaches capture. Reopen the duplex unit before attaching the microphone.");
            AssertNoMuteRpc(audioGeneration, videoGeneration);
            Assert.That(_session.PublisherAudioTrackIsEnabled, Is.True,
                "Resume must not change the user microphone mute.");
            Assert.That(Field<bool>("_publisherAudioSuspended"), Is.False,
                "Resume must not suspend the microphone.");
            Assert.That(Field<bool>("_audioPlaybackPausedByUser"), Is.False,
                "Resume must not mark the speaker paused when the user had not.");
        }

        [Test]
        public void When_android_resumes_expect_independent_capture_then_playback_restarts()
        {
            PublishMicrophone(CallingState.Joined);
            _session.SetNativeAudioPlaybackOpenForTests(true);

            _session.RestartAudioDevicesAfterResume(nativeAudioInUse: true, isIos: false);

            AssertSteps(new[]
            {
                RtcSession.AudioDeviceResumeStep.StopCapture,
                RtcSession.AudioDeviceResumeStep.ConfigureIosSession,
                RtcSession.AudioDeviceResumeStep.StartCapture,
                RtcSession.AudioDeviceResumeStep.StopPlayback,
                RtcSession.AudioDeviceResumeStep.ConfigureIosSession,
                RtcSession.AudioDeviceResumeStep.StartPlayback,
                RtcSession.AudioDeviceResumeStep.ApplyPlaybackState
            }, "Android has separate devices and must keep the existing capture-first order.");
        }

        [Test]
        public void When_microphone_is_user_muted_expect_capture_is_not_restarted()
        {
            _session.PublisherAudioTrackPresent = true;
            _session.SetAudioRecordingDevice(Microphone);
            _session.CallState = CallingState.Joined;
            _session.SetNativeAudioPlaybackOpenForTests(true);

            _session.RestartAudioDevicesAfterResume(nativeAudioInUse: true, isIos: true);

            AssertSteps(PlaybackOnly,
                "A user-muted microphone must not be stopped or started. Playback still restarts while the playback device is open.");
        }

        [Test]
        public void When_microphone_is_suspended_expect_capture_is_not_restarted()
        {
            PublishMicrophone(CallingState.Joined);
            _session.SetNativeAudioPlaybackOpenForTests(true);
            _session.SetPublisherAudioSuspended(true);

            _session.RestartAudioDevicesAfterResume(nativeAudioInUse: true, isIos: true);

            AssertSteps(PlaybackOnly,
                "A suspended microphone must not be started.");
            Assert.That(_session.PublisherAudioTrackIsEnabled, Is.True,
                "Suspension is not the user mute. Resume must leave the user mute unchanged.");
            Assert.That(Field<bool>("_publisherAudioSuspended"), Is.True,
                "The resume helper must not clear audio suspension. The caller clears it first.");
        }

        [Test]
        public void When_publisher_audio_track_is_missing_expect_capture_is_not_restarted()
        {
            _session.PublisherAudioTrackPresent = false;
            _session.TrySetPublisherAudioTrackEnabled(true);
            _session.SetAudioRecordingDevice(Microphone);
            _session.CallState = CallingState.Joined;
            _session.SetNativeAudioPlaybackOpenForTests(true);

            _session.RestartAudioDevicesAfterResume(nativeAudioInUse: true, isIos: true);

            AssertSteps(PlaybackOnly,
                "Resume does not start capture when the publisher has no audio track.");
        }

        [Test]
        public void When_recording_device_is_invalid_expect_capture_is_not_restarted()
        {
            _session.PublisherAudioTrackPresent = true;
            _session.TrySetPublisherAudioTrackEnabled(true);
            _session.CallState = CallingState.Joined;
            _session.SetNativeAudioPlaybackOpenForTests(true);

            _session.RestartAudioDevicesAfterResume(nativeAudioInUse: true, isIos: true);

            AssertSteps(PlaybackOnly,
                "Resume does not start capture without a valid recording device.");
        }

        [Test]
        public void When_speaker_was_paused_expect_playback_restart_reapplies_mute()
        {
            PublishMicrophone(CallingState.Joined);
            _session.SetNativeAudioPlaybackOpenForTests(true);
            _session.PauseMobileAudioPlayback();
            var audioGeneration = Field<int>("_audioMuteGeneration");
            var videoGeneration = Field<int>("_videoMuteGeneration");

            _session.RestartAudioDevicesAfterResume(nativeAudioInUse: true, isIos: true);

            AssertSteps(CaptureAndPlayback,
                "Playback restart must be followed by reapplying the speaker mute.");
            Assert.That(Field<bool>("_audioPlaybackPausedByUser"), Is.True,
                "Resume must not clear a user speaker mute. ApplyAudioPlaybackState reads that flag.");
            AssertNoMuteRpc(audioGeneration, videoGeneration);
        }

        [TestCase(CallingState.Joined)]
        [TestCase(CallingState.Reconnecting)]
        [TestCase(CallingState.Migrating)]
        [TestCase(CallingState.Offline)]
        [TestCase(CallingState.ReconnectingFailed)]
        [TestCase(CallingState.Joining)]
        public void When_playback_is_open_expect_resume_restarts_it(CallingState state)
        {
            PublishMicrophone(state);
            _session.SetNativeAudioPlaybackOpenForTests(true);

            _session.RestartAudioDevicesAfterResume(nativeAudioInUse: true, isIos: true);

            AssertSteps(CaptureAndPlayback,
                "Resume stop-starts playback while the device from the last successful join is still open, including a rejoin that is currently Joining. State: " + state + ".");
        }

        [TestCase(CallingState.Joined)]
        [TestCase(CallingState.Joining)]
        [TestCase(CallingState.Reconnecting)]
        [TestCase(CallingState.Leaving)]
        [TestCase(CallingState.Left)]
        [TestCase(CallingState.Idle)]
        [TestCase(CallingState.Unknown)]
        public void When_playback_was_never_started_expect_resume_does_not_restart_it(CallingState state)
        {
            PublishMicrophone(state);

            _session.RestartAudioDevicesAfterResume(nativeAudioInUse: true, isIos: true);

            AssertSteps(CaptureOnly,
                "Resume does not stop or start playback before a join has opened it. State: " + state + ".");
        }

        [Test]
        public void When_native_audio_is_off_expect_no_resume_actions()
        {
            PublishMicrophone(CallingState.Joined);

            _session.RestartAudioDevicesAfterResume(nativeAudioInUse: false, isIos: true);

            AssertSteps(Array.Empty<RtcSession.AudioDeviceResumeStep>(),
                "With native audio bindings off, resume does not touch capture or playback.");
        }

        [Test]
        public void When_editor_pause_expect_audio_restart_is_not_called()
        {
            PublishMicrophone(CallingState.Joined);

            _client.OnApplicationPause(false);
            _client.OnApplicationPause(true);

            Assert.That(_session.RestartCalls, Is.EqualTo(0),
                "Editor and desktop OnApplicationPause returns before any audio restart.");
        }

        [Test]
        public void When_application_resumes_expect_audio_restart_before_microphone_service()
        {
            _client.Dispose();
            CreateClient(suspendAudioOnBackground: true);
            _client.EnableMobilePauseForTests();

            var service = new NoopCallMicrophoneForegroundService();
            ReplaceBackgroundSession(new CallBackgroundAudioSession(
                backgroundAudioEnabled: true, new CallMicrophoneBackgroundKeeper(service), healthTimer: null));
            _session.ForegroundService = service;
            PublishMicrophone(CallingState.Joined);

            Assert.That(service.IsRunning, Is.True,
                "A joined call holds the microphone service before the pause.");

            _client.OnApplicationPause(true);

            Assert.That(service.IsRunning, Is.False,
                "Suspending audio on pause releases the microphone service.");
            Assert.That(_session.RestartCalls, Is.EqualTo(0),
                "Pause must not restart audio devices.");

            _client.OnApplicationPause(false);

            Assert.That(_session.ServiceWasRunningAtRestart, Is.False,
                "Capture restart must run before the microphone service is allowed to start.");
            Assert.That(service.IsRunning, Is.True,
                "The service starts again once capture has been restored.");
            Assert.That(_session.RestartCalls, Is.EqualTo(1),
                "Mobile resume restarts audio devices once.");
        }

        [Test]
        public void When_application_pauses_expect_audio_restart_is_not_called()
        {
            _client.EnableMobilePauseForTests();
            PublishMicrophone(CallingState.Joined);

            _client.OnApplicationPause(true);

            Assert.That(_session.RestartCalls, Is.EqualTo(0),
                "Mobile pause must not restart audio devices.");
            Assert.That(_client.AudioDeviceCheckPending, Is.False,
                "Pause must not schedule the audio device check.");
        }

        [Test]
        public void When_ios_call_continues_during_lock_expect_heartbeats_and_no_audio_restart_on_unlock()
        {
            var health = Substitute.For<IBackgroundHealthChecks>();
            var timer = new CallBackgroundHealthTimer(health, useThreadingTimer: false);
            PrepareBackgroundCall(backgroundAudioEnabled: true, timer);
            _session.TrySetPublisherVideoTrackEnabled(true);
            var audioGeneration = Field<int>("_audioMuteGeneration");

            _client.OnApplicationPause(true);
            for (var second = 1; second <= 120; second++)
            {
                timer.Tick(second);
            }

            Assert.That(_session.IsPublisherAudioPublished, Is.True, "Lock must leave the microphone published.");
            Assert.That(Field<bool>("_audioPlaybackSuspended"), Is.False, "The speaker must stay active.");
            Assert.That(_session.IsPublisherVideoPublished, Is.False, "Camera publishing must stop on lock.");
            Assert.That(_session.CallState, Is.EqualTo(CallingState.Joined), "Lock is not a leave request.");
            Assert.That(_session.RestartCalls, Is.Zero, "Lock must not close the shared device.");
            health.Received(120).Enqueue(Arg.Any<float>());

            _session.FramesPlayed = 5000;
            _client.OnApplicationPause(false);
            timer.Tick(121);
            health.DidNotReceive().Enqueue(121);
            SampleAndAdvanceFrames(Time.unscaledTime, framesAtSample: 5100, framesAtVerify: 5200);

            Assert.That(_session.RestartCalls, Is.Zero, "Unlock must not interrupt working two-way audio.");
            Assert.That(Field<int>("_audioMuteGeneration"), Is.EqualTo(audioGeneration),
                "Lock and unlock must not send an audio mute update.");
            Assert.That(_session.IsPublisherVideoPublished, Is.True, "Unlock restores the requested camera state.");
        }

        [Test]
        public void When_build_opts_out_expect_both_audio_directions_suspended_only_during_lock()
        {
            PrepareBackgroundCall(backgroundAudioEnabled: false, timer: null);
            _client.OnApplicationPause(true);

            Assert.That(_session.IsPublisherAudioPublished, Is.False, "The microphone must not publish while locked.");
            Assert.That(Field<bool>("_audioPlaybackSuspended"), Is.True, "The speaker must suspend too.");
            Assert.That(_session.CallState, Is.EqualTo(CallingState.Joined), "Suspending audio is not a leave.");

            _client.OnApplicationPause(false);

            Assert.That(_session.IsPublisherAudioPublished, Is.True, "Unlock restores the enabled microphone.");
            Assert.That(Field<bool>("_audioPlaybackSuspended"), Is.False, "Unlock restores playback.");
        }

        [TestCase(true, 100, false)]
        [TestCase(true, 5000, true)]
        [TestCase(false, 5000, false)]
        public void When_background_audio_stalls_is_interrupted_or_disabled_expect_immediate_restart(
            bool backgroundAudioEnabled, int framesAtResume, bool interruption)
        {
            PrepareBackgroundCall(backgroundAudioEnabled, timer: null);
            _client.OnApplicationPause(true);
            _session.FramesPlayed = (ulong)framesAtResume;
            _client.IosAudioDeviceRestartRequestedForTests = interruption;

            _client.OnApplicationPause(false);

            Assert.That(_session.RestartCalls, Is.EqualTo(1),
                "Only uninterrupted, advancing background audio can skip the restart.");
            AssertSteps(CaptureAndPlayback, "Recovery must reopen playback before reattaching capture.");
        }

        [Test]
        public void When_ios_audio_stalls_near_unlock_expect_retry_without_unmuting_microphone()
        {
            PrepareBackgroundCall(backgroundAudioEnabled: true, timer: null);
            _session.TrySetPublisherAudioTrackEnabled(false);
            _client.OnApplicationPause(true);
            _session.FramesPlayed = 400;
            _client.OnApplicationPause(false);

            Assert.That(_session.RestartCalls, Is.Zero, "Background frames initially indicate a running device.");
            SampleAndAdvanceFrames(Time.unscaledTime, framesAtSample: 400, framesAtVerify: 400);

            Assert.That(_session.RestartCalls, Is.EqualTo(1), "A stall after earlier progress needs recovery.");
            AssertSteps(PlaybackOnly, "An intentionally muted microphone must stay muted during recovery.");
        }

        [Test]
        public void When_audio_device_runs_after_resume_expect_no_second_restart()
        {
            var now = ResumeWithFramesPlayed(100);

            Assert.That(_session.RestartCalls, Is.EqualTo(1),
                "Resume restarts audio once.");
            Assert.That(_client.AudioDeviceCheckPending, Is.True,
                "Resume schedules the audio device check.");

            now = SampleAndAdvanceFrames(now, framesAtSample: 100, framesAtVerify: 600);

            Assert.That(_session.RestartCalls, Is.EqualTo(1),
                "A device whose played frames grow is running and must not be restarted.");
            Assert.That(_client.AudioDeviceCheckPending, Is.False,
                "The check ends once the device is running.");

            _client.UpdateAudioDeviceRecovery(now + 10f);

            Assert.That(_session.RestartCalls, Is.EqualTo(1),
                "A finished check must not restart audio later.");
        }

        [Test]
        public void When_check_is_not_due_expect_no_restart()
        {
            var now = ResumeWithFramesPlayed(100);

            _client.UpdateAudioDeviceRecovery(now + 0.5f);

            Assert.That(_session.RestartCalls, Is.EqualTo(1),
                "The check waits for the settle delay before it reads the device.");
            Assert.That(_client.AudioDeviceCheckPending, Is.True,
                "The check stays pending before the settle delay.");
        }

        [Test]
        public void When_audio_device_stopped_after_resume_expect_restart()
        {
            var now = ResumeWithFramesPlayed(100);

            SampleAndAdvanceFrames(now, framesAtSample: 300, framesAtVerify: 300);

            Assert.That(_session.RestartCalls, Is.EqualTo(2),
                "Frames played right after the resume restart do not count. A device that stopped later, as a late interruption does, must be restarted.");
            AssertSteps(CaptureAndPlayback, "A retry must also attach the microphone after reopening playback.");
            Assert.That(_client.AudioDeviceCheckPending, Is.True,
                "The device is checked again after the restart.");
        }

        [Test]
        public void When_audio_device_stays_stopped_expect_bounded_restarts()
        {
            var now = ResumeWithFramesPlayed(100);

            for (var i = 0; i < 10; i++)
            {
                now = SampleAndAdvanceFrames(now, framesAtSample: 100, framesAtVerify: 100);
            }

            Assert.That(_session.RestartCalls, Is.EqualTo(6),
                "A device that never runs is restarted at most five times after the resume restart.");
            Assert.That(_client.AudioDeviceCheckPending, Is.False,
                "The check gives up after the last restart.");
            Assert.That(_session.CallState, Is.EqualTo(CallingState.Joined),
                "Exhausting audio retries must not end the call.");
        }

        [Test]
        public void When_audio_device_frames_cannot_be_read_expect_check_ends_without_restart()
        {
            var now = ResumeWithFramesPlayed(null);

            _client.UpdateAudioDeviceRecovery(now + 1.1f);

            Assert.That(_session.RestartCalls, Is.EqualTo(1),
                "Without a frame count, as on Android, the check does not restart audio.");
            Assert.That(_client.AudioDeviceCheckPending, Is.False,
                "The check ends when there is nothing to measure.");
        }

        [Test]
        public void When_pause_happens_during_check_expect_check_is_cancelled()
        {
            var now = ResumeWithFramesPlayed(100);

            _client.OnApplicationPause(true);
            SampleAndAdvanceFrames(now, framesAtSample: 100, framesAtVerify: 100);

            Assert.That(_client.AudioDeviceCheckPending, Is.False,
                "Pause cancels the audio device check.");
            Assert.That(_session.RestartCalls, Is.EqualTo(1),
                "A cancelled check must not restart audio.");
        }

        [Test]
        public void When_leaving_during_audio_recovery_expect_no_retry_in_the_next_call()
        {
            var now = ResumeWithFramesPlayed(100);
            _session.CallState = CallingState.Leaving;
            _session.CallState = CallingState.Left;
            _session.CallState = CallingState.Joined;

            SampleAndAdvanceFrames(now, framesAtSample: 100, framesAtVerify: 100);

            Assert.That(_session.RestartCalls, Is.EqualTo(1),
                "A previous call's recovery must not reopen the new call's device.");
        }

        [Test]
        public void When_ios_interruption_is_reported_before_resume_expect_one_duplex_restart()
        {
            _client.EnableMobilePauseForTests();
            PublishMicrophone(CallingState.Joined);
            _session.SetNativeAudioPlaybackOpenForTests(true);
            _client.OnApplicationPause(true);
            _client.IosAudioDeviceRestartRequestedForTests = true;

            _client.OnApplicationPause(false);
            _client.UpdateAudioDeviceRecovery(Time.unscaledTime);

            Assert.That(_session.RestartCalls, Is.EqualTo(1),
                "An interruption already reported on unlock must not tear down the new device a second time.");
            AssertSteps(CaptureAndPlayback, "Resume must reattach the microphone to the reopened device.");
            Assert.That(_client.AudioDeviceCheckPending, Is.True, "The single restart still needs verification.");
        }

        [Test]
        public void When_ios_interruption_arrives_after_resume_and_user_mutes_expect_playback_only()
        {
            var now = ResumeWithFramesPlayed(100);
            _session.TrySetPublisherAudioTrackEnabled(false);
            _client.IosAudioDeviceRestartRequestedForTests = true;

            _client.UpdateAudioDeviceRecovery(now + 0.1f);

            Assert.That(_session.RestartCalls, Is.EqualTo(2), "A late interruption needs another restart.");
            AssertSteps(PlaybackOnly, "A late restart must honor the current microphone mute.");
        }

        [Test]
        public void When_ios_interruption_is_over_expect_restart_and_check()
        {
            PublishMicrophone(CallingState.Joined);
            _session.SetNativeAudioPlaybackOpenForTests(true);
            _session.FramesPlayed = 100;
            _client.IosAudioDeviceRestartRequestedForTests = true;

            _client.UpdateAudioDeviceRecovery(0f);

            Assert.That(_session.RestartCalls, Is.EqualTo(1),
                "An interruption that is over restarts capture and playback without a resume.");
            Assert.That(_client.AudioDeviceCheckPending, Is.True,
                "The interruption restart is checked like a resume restart.");
            Assert.That(_client.IosAudioDeviceRestartRequestedForTests, Is.False,
                "The restart request is consumed.");

            _client.UpdateAudioDeviceRecovery(0.1f);

            Assert.That(_session.RestartCalls, Is.EqualTo(1),
                "A consumed request must not restart audio again.");
        }

        [Test]
        public void When_ios_interruption_is_over_during_check_expect_attempts_reset()
        {
            var now = ResumeWithFramesPlayed(100);
            for (var i = 0; i < 5; i++)
            {
                now = SampleAndAdvanceFrames(now, framesAtSample: 100, framesAtVerify: 100);
            }

            Assert.That(_session.RestartCalls, Is.EqualTo(6),
                "Five check restarts follow the resume restart.");

            _client.IosAudioDeviceRestartRequestedForTests = true;
            _client.UpdateAudioDeviceRecovery(now);
            for (var i = 0; i < 2; i++)
            {
                now = SampleAndAdvanceFrames(now, framesAtSample: 100, framesAtVerify: 100);
            }

            Assert.That(_session.RestartCalls, Is.EqualTo(9),
                "An interruption end restarts audio and starts a new check with a fresh attempt budget.");
        }

        [Test]
        public void When_ios_interruption_began_without_end_and_frames_advanced_before_interruption_expect_immediate_restart_on_resume()
        {
            PrepareBackgroundCall(backgroundAudioEnabled: true, timer: null);
            _client.OnApplicationPause(true);
            _session.FramesPlayed = 5000;
            _client.IosAudioInterruptionPendingForTests = true;

            _client.OnApplicationPause(false);

            Assert.That(_session.RestartCalls, Is.EqualTo(1),
                "A background interruption without InterruptionEnded must restart audio immediately on resume even when frames advanced before the interruption.");
            AssertSteps(CaptureAndPlayback,
                "Resume after a background interruption must reopen playback before reattaching capture.");
            Assert.That(_client.IosAudioInterruptionPendingForTests, Is.False,
                "Resume must consume the pending interruption flag.");
            Assert.That(_client.AudioDeviceCheckPending, Is.True,
                "The audio device check still runs as a safety net after resume.");

            _client.UpdateAudioDeviceRecovery(Time.unscaledTime);

            Assert.That(_session.RestartCalls, Is.EqualTo(1),
                "Consuming the pending interruption flag on resume must not trigger a duplicate restart on the next Update.");
        }

        [Test]
        public void When_ios_interruption_began_while_foregrounded_expect_update_does_not_restart_before_end_or_resume()
        {
            PublishMicrophone(CallingState.Joined);
            _session.SetNativeAudioPlaybackOpenForTests(true);
            _session.FramesPlayed = 100;
            _client.IosAudioInterruptionPendingForTests = true;

            _client.UpdateAudioDeviceRecovery(0f);
            _client.UpdateAudioDeviceRecovery(1f);

            Assert.That(_session.RestartCalls, Is.Zero,
                "UpdateAudioDeviceRecovery must not consume InterruptionBegan or steal audio while a foreground interruption is still active.");
            Assert.That(_client.IosAudioInterruptionPendingForTests, Is.True,
                "The pending interruption flag stays set until interruption-ended, reconfigure, or foreground resume.");
        }

        [Test]
        public void When_ios_audio_session_is_clobbered_on_resume_while_frames_continue_expect_audio_restarted()
        {
            PrepareBackgroundCall(backgroundAudioEnabled: true, timer: null);
            _client.OnApplicationPause(true);
            _session.FramesPlayed = 5000;
            _client.IosAudioSessionReadyForTests = false;

            _client.OnApplicationPause(false);

            Assert.That(_session.RestartCalls, Is.EqualTo(1),
                "When AVAudioSession is clobbered on resume (e.g. Unity FMOD AmbientSound / 24 kHz / 43 ms), audio must recover immediately even when frames kept advancing.");
            AssertSteps(CaptureAndPlayback,
                "Recovery from a clobbered AVAudioSession must reopen playback and reattach capture after reconfiguring the session.");

            _client.IosAudioSessionReadyForTests = true;
            _client.UpdateAudioDeviceRecovery(Time.unscaledTime);

            Assert.That(_session.RestartCalls, Is.EqualTo(1),
                "The immediately following Update must not trigger a second restart.");
        }

        [Test]
        public void When_ios_audio_session_is_clobbered_on_resume_while_mic_muted_expect_playback_only_restart()
        {
            PrepareBackgroundCall(backgroundAudioEnabled: true, timer: null);
            _session.TrySetPublisherAudioTrackEnabled(false);
            _client.OnApplicationPause(true);
            _session.FramesPlayed = 5000;
            _client.IosAudioSessionReadyForTests = false;

            _client.OnApplicationPause(false);

            Assert.That(_session.RestartCalls, Is.EqualTo(1),
                "A clobbered AVAudioSession during an active playback call must recover even when the microphone is user-muted.");
            AssertSteps(PlaybackOnly,
                "Recovery from a clobbered AVAudioSession must honor the user microphone mute.");
        }

        [Test]
        public void When_ios_audio_session_is_clobbered_with_no_active_call_expect_no_reconfigure_or_restart()
        {
            _client.EnableMobilePauseForTests();
            _client.OnApplicationPause(true);
            _client.IosAudioSessionReadyForTests = false;
            _client.IosAudioInterruptionPendingForTests = true;

            _client.OnApplicationPause(false);

            Assert.That(_session.RestartCalls, Is.Zero,
                "Returning to the foreground with no active call must not reconfigure AVAudioSession or restart audio devices.");
            Assert.That(_session.LastAudioResumeActions, Is.Empty,
                "No native audio resume steps should run outside an active call.");
            Assert.That(_client.IosAudioInterruptionPendingForTests, Is.False,
                "Stale interruption state is still cleared on resume.");
        }

        [Test]
        public void When_ios_background_audio_continues_healthy_without_interruption_expect_no_unnecessary_restart()
        {
            PrepareBackgroundCall(backgroundAudioEnabled: true, timer: null);
            _client.OnApplicationPause(true);
            _session.FramesPlayed = 5000;
            _client.IosAudioSessionReadyForTests = true;

            _client.OnApplicationPause(false);
            SampleAndAdvanceFrames(Time.unscaledTime, framesAtSample: 5100, framesAtVerify: 5200);

            Assert.That(_session.RestartCalls, Is.Zero,
                "Uninterrupted background audio with a healthy AVAudioSession must not be torn down on resume.");
        }

        [Test]
        public void When_both_ios_restart_request_and_interruption_pending_are_set_before_resume_expect_single_restart_and_both_consumed()
        {
            PrepareBackgroundCall(backgroundAudioEnabled: true, timer: null);
            _client.OnApplicationPause(true);
            _session.FramesPlayed = 5000;
            _client.IosAudioDeviceRestartRequestedForTests = true;
            _client.IosAudioInterruptionPendingForTests = true;

            _client.OnApplicationPause(false);
            _client.UpdateAudioDeviceRecovery(Time.unscaledTime);

            Assert.That(_session.RestartCalls, Is.EqualTo(1),
                "Resume must consolidate both iOS restart flags into one duplex restart without repeating on the next Update.");
            Assert.That(_client.IosAudioDeviceRestartRequestedForTests, Is.False,
                "The interruption-ended restart request must be consumed on resume.");
            Assert.That(_client.IosAudioInterruptionPendingForTests, Is.False,
                "The interruption-began pending flag must also be consumed on resume without short-circuit skipping.");
        }

        [Test]
        public void When_call_acquires_and_releases_ios_audio_ownership_expect_mixing_snapshot_passed_once_and_reset_on_teardown()
        {
            var ownershipEvents = new List<bool?>();
            _session.IosAudioOwnershipHandlerForTests = value => ownershipEvents.Add(value);

            _session.AcquireIosAudioSessionOwnershipIfNeeded();
            _session.AcquireIosAudioSessionOwnershipIfNeeded();

            Assert.That(ownershipEvents, Is.EqualTo(new bool?[] { true }),
                "Default IosMixWithOthers (true) must be snapshotted and forwarded once when a call takes ownership.");

            _session.StopAsync("test-leave", CallLeaveReason.UserLeft);

            Assert.That(ownershipEvents, Is.EqualTo(new bool?[] { true, null }),
                "Stopping the call must reset iOS audio ownership so the next call takes a fresh snapshot.");

            _session.AcquireIosAudioSessionOwnershipIfNeeded();

            Assert.That(ownershipEvents, Is.EqualTo(new bool?[] { true, null, true }),
                "A subsequent call must acquire iOS audio ownership again.");
        }

        [Test]
        public void When_ios_mix_with_others_disabled_in_config_expect_false_snapshotted_for_call_owner()
        {
            _client.Dispose();
            CreateClient(suspendAudioOnBackground: false, iosMixWithOthers: false);
            var ownershipEvents = new List<bool?>();
            _session.IosAudioOwnershipHandlerForTests = value => ownershipEvents.Add(value);

            _session.AcquireIosAudioSessionOwnershipIfNeeded();

            Assert.That(ownershipEvents, Is.EqualTo(new bool?[] { false }),
                "Explicit IosMixWithOthers=false must be forwarded to native iOS session ownership.");
        }

        [Test]
        public void When_native_recovery_already_verified_in_background_and_session_healthy_expect_resume_skips_restart()
        {
            PrepareBackgroundCall(backgroundAudioEnabled: true, timer: null);
            _client.OnApplicationPause(true);
            _session.FramesPlayed = 5000;
            _client.IosAudioSessionReadyForTests = true;
            _client.IosAudioInterruptionPendingForTests = true;
            _session.NativeRecoveryStatus = new RtcSession.NativeAudioRecoveryStatus(
                ownerGeneration: 1,
                interruptionSequence: 2,
                desiredStateRevision: 3,
                state: RtcSession.NativeAudioRecoveryState.Recovered,
                failureReason: 0,
                verifiedDirections: RtcSession.NativeAudioRecoveryStatus.DirectionPlayback |
                                    RtcSession.NativeAudioRecoveryStatus.DirectionCapture,
                requestedDirections: RtcSession.NativeAudioRecoveryStatus.DirectionPlayback |
                                     RtcSession.NativeAudioRecoveryStatus.DirectionCapture,
                attemptsUsed: 1,
                completedInBackground: true,
                playoutDelta: 480,
                captureDelta: 12,
                lastTransitionElapsedMs: 310);

            _client.OnApplicationPause(false);

            Assert.That(_session.RestartCalls, Is.Zero,
                "Audio already verified healthy by native background recovery must not be torn down on resume.");
            Assert.That(_session.ForegroundReconcileCalls, Is.Zero,
                "Healthy verified background recovery must not trigger an extra foreground reconcile.");
            Assert.That(_client.IosAudioInterruptionPendingForTests, Is.False,
                "Legacy interruption flag must still be consumed so Update does not trigger a stale restart.");
            Assert.That(_client.AudioDeviceCheckPending, Is.True,
                "The delayed foreground safety check still runs to catch late FMOD clobbers or stalls.");
        }

        [Test]
        public void When_native_recovery_in_flight_on_resume_expect_join_without_duplicate_restart_and_watchdog_deferred()
        {
            PrepareBackgroundCall(backgroundAudioEnabled: true, timer: null);
            _client.OnApplicationPause(true);
            _session.FramesPlayed = 100;
            _client.IosAudioDeviceRestartRequestedForTests = true;
            _session.NativeRecoveryStatus = new RtcSession.NativeAudioRecoveryStatus(
                ownerGeneration: 1,
                interruptionSequence: 2,
                desiredStateRevision: 3,
                state: RtcSession.NativeAudioRecoveryState.Verifying,
                failureReason: 0,
                verifiedDirections: 0,
                requestedDirections: RtcSession.NativeAudioRecoveryStatus.DirectionPlayback |
                                     RtcSession.NativeAudioRecoveryStatus.DirectionCapture,
                attemptsUsed: 1,
                completedInBackground: false,
                playoutDelta: 0,
                captureDelta: 0,
                lastTransitionElapsedMs: 120);

            var now = Time.unscaledTime;
            _client.OnApplicationPause(false);

            Assert.That(_session.RestartCalls, Is.Zero,
                "Foreground resume must join in-flight native recovery instead of starting a duplicate restart.");

            // While native recovery remains in flight, UpdateAudioDeviceRecovery must defer managed watchdog restarts.
            _client.UpdateAudioDeviceRecovery(now + 1.1f);
            _client.UpdateAudioDeviceRecovery(now + 1.7f);
            Assert.That(_session.RestartCalls, Is.Zero,
                "Managed watchdog must not race an in-flight native recovery.");
            Assert.That(_client.AudioDeviceCheckPending, Is.True,
                "The deferred safety check remains armed until native recovery finishes.");
        }

        [Test]
        public void When_native_recovery_verified_in_background_but_fmod_clobbers_session_on_foreground_expect_reconcile_triggered()
        {
            PrepareBackgroundCall(backgroundAudioEnabled: true, timer: null);
            _client.OnApplicationPause(true);
            _session.FramesPlayed = 5000;
            _client.IosAudioSessionReadyForTests = false;
            _session.NativeRecoveryStatus = new RtcSession.NativeAudioRecoveryStatus(
                ownerGeneration: 1,
                interruptionSequence: 2,
                desiredStateRevision: 3,
                state: RtcSession.NativeAudioRecoveryState.Recovered,
                failureReason: 0,
                verifiedDirections: RtcSession.NativeAudioRecoveryStatus.DirectionPlayback |
                                    RtcSession.NativeAudioRecoveryStatus.DirectionCapture,
                requestedDirections: RtcSession.NativeAudioRecoveryStatus.DirectionPlayback |
                                     RtcSession.NativeAudioRecoveryStatus.DirectionCapture,
                attemptsUsed: 1,
                completedInBackground: true,
                playoutDelta: 480,
                captureDelta: 12,
                lastTransitionElapsedMs: 310);
            _session.ReconcileResultStatus = new RtcSession.NativeAudioRecoveryStatus(
                ownerGeneration: 1,
                interruptionSequence: 2,
                desiredStateRevision: 3,
                state: RtcSession.NativeAudioRecoveryState.RetryScheduled,
                failureReason: 0,
                verifiedDirections: 0,
                requestedDirections: RtcSession.NativeAudioRecoveryStatus.DirectionPlayback |
                                     RtcSession.NativeAudioRecoveryStatus.DirectionCapture,
                attemptsUsed: 0,
                completedInBackground: false,
                playoutDelta: 0,
                captureDelta: 0,
                lastTransitionElapsedMs: 320);

            _client.OnApplicationPause(false);

            Assert.That(_session.ForegroundReconcileCalls, Is.EqualTo(1),
                "A late FMOD session clobber on foreground entry must trigger foreground native reconciliation.");
            Assert.That(_session.LastForegroundReconcileForce, Is.True,
                "FMOD session clobber must pass forceIfSessionUnhealthy=true.");
            Assert.That(_session.RestartCalls, Is.Zero,
                "When native foreground reconciliation queues the rebuild, managed fallback must not run a duplicate restart.");
        }

        [Test]
        public void When_native_foreground_interruption_active_on_resume_expect_reconcile_does_not_steal_interruption()
        {
            PrepareBackgroundCall(backgroundAudioEnabled: true, timer: null);
            _client.OnApplicationPause(true);
            _session.FramesPlayed = 100;
            var interrupted = new RtcSession.NativeAudioRecoveryStatus(
                ownerGeneration: 1,
                interruptionSequence: 3,
                desiredStateRevision: 4,
                state: RtcSession.NativeAudioRecoveryState.Interrupted,
                failureReason: 5,
                verifiedDirections: 0,
                requestedDirections: RtcSession.NativeAudioRecoveryStatus.DirectionPlayback |
                                     RtcSession.NativeAudioRecoveryStatus.DirectionCapture,
                attemptsUsed: 0,
                completedInBackground: false,
                playoutDelta: 0,
                captureDelta: 0,
                lastTransitionElapsedMs: 200);
            _session.NativeRecoveryStatus = interrupted;
            _session.ReconcileResultStatus = interrupted;

            _client.OnApplicationPause(false);
            _client.UpdateAudioDeviceRecovery(Time.unscaledTime + 2f);

            Assert.That(_session.RestartCalls, Is.Zero,
                "Foreground reconciliation and Update must not steal an active foreground interruption.");
        }

        [Test]
        public void When_playout_advances_but_capture_detached_during_watchdog_expect_restart_triggered()
        {
            var now = ResumeWithFramesPlayed(100);
            _session.UseHealthCounters = true;
            _session.CaptureCallbacks = 10;
            _session.CaptureAttached = false;

            // Sample after settle delay: playout advances (100 -> 600), but capture is detached.
            now += 1.1f;
            _session.FramesPlayed = 200;
            _client.UpdateAudioDeviceRecovery(now);

            now += 0.6f;
            _session.FramesPlayed = 600;
            _client.UpdateAudioDeviceRecovery(now);

            Assert.That(_session.RestartCalls, Is.EqualTo(2),
                "Playout advancing while an expected microphone capture is detached must trigger recovery.");
            AssertSteps(CaptureAndPlayback,
                "Recovery must reopen playback before reattaching the detached microphone.");
        }

        [Test]
        public void When_capture_only_call_has_advancing_capture_without_playback_expect_watchdog_does_not_false_restart()
        {
            _client.EnableMobilePauseForTests();
            PublishMicrophone(CallingState.Joined);
            _session.SetNativeAudioPlaybackOpenForTests(false);
            _session.UseHealthCounters = true;
            _session.FramesPlayed = 0;
            _session.CaptureAttached = true;
            _session.CaptureCallbacks = 10;

            var now = Time.unscaledTime;
            _client.OnApplicationPause(false);
            Assert.That(_session.RestartCalls, Is.EqualTo(1),
                "Resume restarts capture once when playback was never opened.");

            now += 1.1f;
            _session.CaptureCallbacks = 15;
            _client.UpdateAudioDeviceRecovery(now);

            now += 0.6f;
            _session.CaptureCallbacks = 30;
            _client.UpdateAudioDeviceRecovery(now);

            Assert.That(_session.RestartCalls, Is.EqualTo(1),
                "A healthy capture-only call without open playback must not trigger false playout-stall restarts.");
            Assert.That(_client.AudioDeviceCheckPending, Is.False,
                "The watchdog check completes once expected capture callbacks advance.");
        }

        [Test]
        public void When_late_fmod_clobber_happens_during_delayed_foreground_check_expect_restart_triggered()
        {
            var now = ResumeWithFramesPlayed(100);
            _client.IosAudioSessionReadyForTests = true;

            now += 1.1f;
            _session.FramesPlayed = 200;
            _client.UpdateAudioDeviceRecovery(now);

            // Late FMOD overwrite between sample and verify while frames continue advancing.
            _client.IosAudioSessionReadyForTests = false;
            now += 0.6f;
            _session.FramesPlayed = 600;
            _client.UpdateAudioDeviceRecovery(now);

            Assert.That(_session.RestartCalls, Is.EqualTo(2),
                "A late AVAudioSession clobber detected during the delayed foreground check must trigger recovery even when playout frames advance.");
        }

        [Test]
        public void When_app_backgrounds_expect_native_recovery_policy_published_before_unity_pauses()
        {
            PrepareBackgroundCall(backgroundAudioEnabled: true, timer: null);
            var published = new List<(bool bgEligible, bool mix, bool suspended)>();
            _session.NativeAudioRecoveryPolicyHandlerForTests = (bgEligible, mix, route, perm, devValid, suspended) =>
                published.Add((bgEligible, mix, suspended));

            _client.OnApplicationPause(true);

            Assert.That(published, Has.Count.EqualTo(1),
                "Backgrounding must publish desired native recovery policy before Unity pauses.");
            Assert.That(published[0].bgEligible, Is.True,
                "Background-enabled call without SuspendAudioOnBackground must publish backgroundAudioEligible=true.");
            Assert.That(published[0].suspended, Is.False,
                "Background-enabled call must publish managedAudioSuspended=false.");
        }

        [Test]
        public void When_native_foreground_recovery_exhausts_without_pause_expect_managed_watchdog_retries_within_shared_budget_and_stops()
        {
            PublishMicrophone(CallingState.Joined);
            _session.SetNativeAudioPlaybackOpenForTests(true);
            _session.FramesPlayed = 100;

            var now = 10f;
            _session.NativeRecoveryStatus = new RtcSession.NativeAudioRecoveryStatus(
                ownerGeneration: 1,
                interruptionSequence: 2,
                desiredStateRevision: 3,
                state: RtcSession.NativeAudioRecoveryState.Rebuilding,
                failureReason: 0,
                verifiedDirections: 0,
                requestedDirections: RtcSession.NativeAudioRecoveryStatus.DirectionPlayback |
                                     RtcSession.NativeAudioRecoveryStatus.DirectionCapture,
                attemptsUsed: 1,
                completedInBackground: false,
                playoutDelta: 0,
                captureDelta: 0,
                lastTransitionElapsedMs: 100);
            _client.UpdateAudioDeviceRecovery(now);

            Assert.That(_client.AudioDeviceCheckPending, Is.False,
                "In-flight native foreground recovery must not arm a competing managed watchdog.");

            _session.NativeRecoveryStatus = new RtcSession.NativeAudioRecoveryStatus(
                ownerGeneration: 1,
                interruptionSequence: 2,
                desiredStateRevision: 3,
                state: RtcSession.NativeAudioRecoveryState.PendingForeground,
                failureReason: RtcSession.NativeAudioRecoveryStatus.FailureReasonRetriesExhausted,
                verifiedDirections: 0,
                requestedDirections: RtcSession.NativeAudioRecoveryStatus.DirectionPlayback |
                                     RtcSession.NativeAudioRecoveryStatus.DirectionCapture,
                attemptsUsed: 3,
                completedInBackground: false,
                playoutDelta: 0,
                captureDelta: 0,
                lastTransitionElapsedMs: 2500);
            now += 2.5f;
            _client.UpdateAudioDeviceRecovery(now);

            Assert.That(_client.AudioDeviceCheckPending, Is.True,
                "Exhausted foreground native recovery must arm the managed watchdog without requiring a pause/resume cycle.");
            Assert.That(_session.RestartCalls, Is.Zero,
                "Arming the watchdog waits for the settle/sample window before running a managed restart.");

            for (var i = 0; i < 5; i++)
            {
                now = SampleAndAdvanceFrames(now, framesAtSample: 100, framesAtVerify: 100);
            }

            Assert.That(_session.RestartCalls, Is.EqualTo(2),
                "Managed fallback shares the 5-attempt budget with the 3 native attempts and performs at most 2 restarts.");
            Assert.That(_client.AudioDeviceCheckPending, Is.False,
                "The watchdog stops once the shared attempt budget is exhausted.");

            _client.UpdateAudioDeviceRecovery(now + 5f);

            Assert.That(_client.AudioDeviceCheckPending, Is.False,
                "The same exhausted (ownerGeneration, interruptionSequence) must not re-arm an infinite retry loop.");
            Assert.That(_session.RestartCalls, Is.EqualTo(2),
                "No additional restarts may fire after the shared budget is exhausted.");
        }

        [Test]
        public void When_new_native_foreground_interruption_fails_after_prior_exhaustion_expect_fresh_shared_budget()
        {
            PublishMicrophone(CallingState.Joined);
            _session.SetNativeAudioPlaybackOpenForTests(true);
            _session.FramesPlayed = 100;

            var now = 10f;
            _session.NativeRecoveryStatus = new RtcSession.NativeAudioRecoveryStatus(
                ownerGeneration: 1,
                interruptionSequence: 2,
                desiredStateRevision: 3,
                state: RtcSession.NativeAudioRecoveryState.PendingForeground,
                failureReason: RtcSession.NativeAudioRecoveryStatus.FailureReasonRetriesExhausted,
                verifiedDirections: 0,
                requestedDirections: RtcSession.NativeAudioRecoveryStatus.DirectionPlayback |
                                     RtcSession.NativeAudioRecoveryStatus.DirectionCapture,
                attemptsUsed: 3,
                completedInBackground: false,
                playoutDelta: 0,
                captureDelta: 0,
                lastTransitionElapsedMs: 2500);
            _client.UpdateAudioDeviceRecovery(now);
            for (var i = 0; i < 3; i++)
            {
                now = SampleAndAdvanceFrames(now, framesAtSample: 100, framesAtVerify: 100);
            }
            Assert.That(_session.RestartCalls, Is.EqualTo(2),
                "First exhausted foreground sequence uses its 2 remaining managed attempts.");

            // A subsequent interruption sequence ends with ActivationDenied after 1 native attempt.
            _session.NativeRecoveryStatus = new RtcSession.NativeAudioRecoveryStatus(
                ownerGeneration: 1,
                interruptionSequence: 3,
                desiredStateRevision: 3,
                state: RtcSession.NativeAudioRecoveryState.PendingForeground,
                failureReason: RtcSession.NativeAudioRecoveryStatus.FailureReasonActivationDenied,
                verifiedDirections: 0,
                requestedDirections: RtcSession.NativeAudioRecoveryStatus.DirectionPlayback |
                                     RtcSession.NativeAudioRecoveryStatus.DirectionCapture,
                attemptsUsed: 1,
                completedInBackground: false,
                playoutDelta: 0,
                captureDelta: 0,
                lastTransitionElapsedMs: 5000);
            now += 1f;
            _client.UpdateAudioDeviceRecovery(now);

            Assert.That(_client.AudioDeviceCheckPending, Is.True,
                "A new foreground interruption sequence must arm the managed fallback watchdog.");

            now = SampleAndAdvanceFrames(now, framesAtSample: 100, framesAtVerify: 100);
            Assert.That(_session.RestartCalls, Is.EqualTo(3),
                "The new interruption sequence must start with a fresh shared budget instead of inheriting the prior exhaustion.");

            // Recovery succeeds once frames advance after the managed restart.
            now = SampleAndAdvanceFrames(now, framesAtSample: 100, framesAtVerify: 600);
            Assert.That(_client.AudioDeviceCheckPending, Is.False,
                "The watchdog clears once playout advances after the managed fallback restart.");
            Assert.That(_session.RestartCalls, Is.EqualTo(3),
                "No extra restart runs once audio is healthy.");
        }

        [Test]
        public void When_native_recovery_fails_with_permission_denied_expect_no_managed_restart_loop()
        {
            PublishMicrophone(CallingState.Joined);
            _session.SetNativeAudioPlaybackOpenForTests(false);
            _session.FramesPlayed = 0;
            _session.NativeRecoveryStatus = new RtcSession.NativeAudioRecoveryStatus(
                ownerGeneration: 1,
                interruptionSequence: 2,
                desiredStateRevision: 3,
                state: RtcSession.NativeAudioRecoveryState.Failed,
                failureReason: RtcSession.NativeAudioRecoveryStatus.FailureReasonPermissionDenied,
                verifiedDirections: 0,
                requestedDirections: RtcSession.NativeAudioRecoveryStatus.DirectionCapture,
                attemptsUsed: 1,
                completedInBackground: false,
                playoutDelta: 0,
                captureDelta: 0,
                lastTransitionElapsedMs: 100);

            _client.UpdateAudioDeviceRecovery(10f);

            Assert.That(_client.AudioDeviceCheckPending, Is.False,
                "PermissionDenied must not arm managed audio restart retries.");
            Assert.That(_session.RestartCalls, Is.Zero,
                "PermissionDenied must not restart audio devices.");
        }

        private void PrepareBackgroundCall(bool backgroundAudioEnabled, CallBackgroundHealthTimer timer)
        {
            _client.EnableMobilePauseForTests();
            ReplaceBackgroundSession(new CallBackgroundAudioSession(backgroundAudioEnabled,
                new CallMicrophoneBackgroundKeeper(new NoopCallMicrophoneForegroundService()), timer));
            PublishMicrophone(CallingState.Joined);
            _session.SetNativeAudioPlaybackOpenForTests(true);
            _session.FramesPlayed = 100;
        }

        private float ResumeWithFramesPlayed(ulong? framesPlayed)
        {
            _client.EnableMobilePauseForTests();
            PublishMicrophone(CallingState.Joined);
            _session.SetNativeAudioPlaybackOpenForTests(true);
            _session.FramesPlayed = framesPlayed;

            var now = Time.unscaledTime;
            _client.OnApplicationPause(false);
            return now;
        }

        /// <summary>
        /// Runs one check cycle: the sample after the settle delay, then the verify read.
        /// </summary>
        private float SampleAndAdvanceFrames(float now, ulong framesAtSample, ulong framesAtVerify)
        {
            now += 1.1f;
            _session.FramesPlayed = framesAtSample;
            _client.UpdateAudioDeviceRecovery(now);

            now += 0.6f;
            _session.FramesPlayed = framesAtVerify;
            _client.UpdateAudioDeviceRecovery(now);
            return now;
        }

        private void PublishMicrophone(CallingState state)
        {
            _session.PublisherAudioTrackPresent = true;
            _session.TrySetPublisherAudioTrackEnabled(true);
            _session.SetAudioRecordingDevice(Microphone);
            _session.CallState = state;
        }

        private void AssertSteps(RtcSession.AudioDeviceResumeStep[] expected, string message)
        {
            Assert.That(_session.LastAudioResumeActions, Is.EqualTo(expected),
                message + " Actual: " + string.Join(", ", _session.LastAudioResumeActions) + ".");
        }

        private void AssertNoMuteRpc(int audioGeneration, int videoGeneration)
        {
            Assert.That(Field<int>("_audioMuteGeneration"), Is.EqualTo(audioGeneration),
                "Resume must not send UpdateMuteStates for audio.");
            Assert.That(Field<int>("_videoMuteGeneration"), Is.EqualTo(videoGeneration),
                "Resume must not send UpdateMuteStates for video.");
        }

        private T Field<T>(string name)
        {
            var field = typeof(RtcSession).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, "RtcSession." + name + " should exist so the test can observe it.");
            return (T)field.GetValue(_session);
        }

        private void CreateClient(bool suspendAudioOnBackground, bool iosMixWithOthers = true)
        {
            var config = new StreamClientConfig { LogLevel = StreamLogLevel.FailureOnly };
            config.Audio.SuspendAudioOnBackground = suspendAudioOnBackground;
            config.Audio.IosMixWithOthers = iosMixWithOthers;
            var logs = Substitute.For<ILogs>();
            var serializer = new NewtonsoftJsonSerializer();
            var time = Substitute.For<ITimeService>();
            var network = Substitute.For<INetworkMonitor>();

            _client = new StreamVideoClient(
                Substitute.For<IWebsocketClient>(),
                () => Substitute.For<IWebsocketClient>(),
                Substitute.For<IHttpClient>(),
                serializer,
                time,
                network,
                CreateApplicationInfo(),
                logs,
                config,
                lowLevel =>
                {
                    _session = new RecordingRtcSession(
                        Substitute.For<ISfuWebSocketFactory>(),
                        _ => null,
                        logs,
                        serializer,
                        time,
                        lowLevel,
                        config,
                        network);
                    return _session;
                });
        }

        private void ReplaceBackgroundSession(CallBackgroundAudioSession session)
        {
            var field = typeof(StreamVideoClient).GetField(
                "_backgroundAudio", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, "StreamVideoClient._backgroundAudio should exist.");
            var previous = (CallBackgroundAudioSession)field.GetValue(_client);
            previous.Dispose();
            field.SetValue(_client, session);
        }

        private static IApplicationInfo CreateApplicationInfo()
        {
            var application = Substitute.For<IApplicationInfo>();
            application.OperatingSystemFamily.Returns("macOS");
            application.OperatingSystem.Returns("15");
            application.CpuArchitecture.Returns("arm64");
            application.DeviceName.Returns("test");
            application.DeviceModel.Returns("test");
            return application;
        }

        private static readonly MicrophoneDeviceInfo Microphone = new MicrophoneDeviceInfo(0, "microphone");

        private static readonly RtcSession.AudioDeviceResumeStep[] CaptureOnly =
        {
            RtcSession.AudioDeviceResumeStep.StopCapture,
            RtcSession.AudioDeviceResumeStep.ConfigureIosSession,
            RtcSession.AudioDeviceResumeStep.StartCapture
        };

        private static readonly RtcSession.AudioDeviceResumeStep[] PlaybackOnly =
        {
            RtcSession.AudioDeviceResumeStep.StopPlayback,
            RtcSession.AudioDeviceResumeStep.ConfigureIosSession,
            RtcSession.AudioDeviceResumeStep.StartPlayback,
            RtcSession.AudioDeviceResumeStep.ApplyPlaybackState
        };

        private static readonly RtcSession.AudioDeviceResumeStep[] CaptureAndPlayback =
        {
            RtcSession.AudioDeviceResumeStep.StopCapture,
            RtcSession.AudioDeviceResumeStep.StopPlayback,
            RtcSession.AudioDeviceResumeStep.ConfigureIosSession,
            RtcSession.AudioDeviceResumeStep.StartPlayback,
            RtcSession.AudioDeviceResumeStep.StartCapture,
            RtcSession.AudioDeviceResumeStep.ApplyPlaybackState
        };

        private StreamVideoClient _client;
        private RecordingRtcSession _session;

        private sealed class RecordingRtcSession : RtcSession
        {
            public RecordingRtcSession(
                ISfuWebSocketFactory sfuWebSocketFactory,
                Func<IStreamCall, HttpClient> httpClientFactory,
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

            public int RestartCalls { get; private set; }

            public bool PublisherAudioTrackPresent { get; set; }

            public ICallMicrophoneForegroundService ForegroundService { get; set; }

            public bool? ServiceWasRunningAtRestart { get; private set; }

            internal override void RestartAudioDevicesAfterResume()
            {
                RestartCalls++;
                if (ForegroundService != null)
                {
                    ServiceWasRunningAtRestart = ForegroundService.IsRunning;
                }

                base.RestartAudioDevicesAfterResume(nativeAudioInUse: true, isIos: true);
            }

            protected override bool HasPublisherAudioTrackForResume() => PublisherAudioTrackPresent;

            public ulong? FramesPlayed { get; set; }

            public RtcSession.NativeAudioRecoveryStatus? NativeRecoveryStatus { get; set; }

            public RtcSession.NativeAudioRecoveryStatus? ReconcileResultStatus { get; set; }

            public int ForegroundReconcileCalls { get; private set; }

            public bool LastForegroundReconcileForce { get; private set; }

            public bool UseHealthCounters { get; set; }

            public ulong CaptureCallbacks { get; set; }

            public bool CaptureAttached { get; set; } = true;

            internal override bool TryGetNativeAudioFramesPlayed(out ulong framesPlayed)
            {
                framesPlayed = FramesPlayed ?? 0;
                return FramesPlayed.HasValue;
            }

            internal override bool TryGetNativeAudioRecoveryStatus(out RtcSession.NativeAudioRecoveryStatus status)
            {
                if (NativeRecoveryStatus.HasValue)
                {
                    status = NativeRecoveryStatus.Value;
                    return true;
                }

                status = default;
                return false;
            }

            internal override bool TryTriggerForegroundNativeAudioReconcile(
                bool forceIfSessionUnhealthy, out RtcSession.NativeAudioRecoveryStatus status)
            {
                ForegroundReconcileCalls++;
                LastForegroundReconcileForce = forceIfSessionUnhealthy;
                if (ReconcileResultStatus.HasValue)
                {
                    status = ReconcileResultStatus.Value;
                    return true;
                }

                if (NativeRecoveryStatus.HasValue)
                {
                    status = NativeRecoveryStatus.Value;
                    return true;
                }

                status = default;
                return false;
            }

            internal override bool TryGetNativeAudioHealthCounters(
                out ulong playoutFrames, out ulong captureCallbacks, out bool captureAttached)
            {
                if (UseHealthCounters && FramesPlayed.HasValue)
                {
                    playoutFrames = FramesPlayed.Value;
                    captureCallbacks = CaptureCallbacks;
                    captureAttached = CaptureAttached;
                    return true;
                }

                playoutFrames = 0;
                captureCallbacks = 0;
                captureAttached = false;
                return false;
            }
        }
    }
}
#endif
