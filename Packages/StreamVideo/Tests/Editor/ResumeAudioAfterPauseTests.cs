#if STREAM_TESTS_ENABLED
using System;
using System.Net.Http;
using System.Reflection;
using System.Threading.Tasks;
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
    /// <c>nativeAudioInUse: true</c>. Native stop and start stay behind the player const.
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
        public void When_published_microphone_resumes_expect_stop_then_start_and_no_mute_request()
        {
            PublishMicrophone(CallingState.Joined);
            _session.SetNativeAudioPlaybackOpenForTests(true);
            var audioGeneration = Field<int>("_audioMuteGeneration");
            var videoGeneration = Field<int>("_videoMuteGeneration");

            _session.RestartAudioDevicesAfterResume(nativeAudioInUse: true);

            AssertSteps(CaptureAndPlayback,
                "A published microphone must be stopped before it is started, then playback restarts and the speaker mute is applied again.");
            AssertNoMuteRpc(audioGeneration, videoGeneration);
            Assert.That(_session.PublisherAudioTrackIsEnabled, Is.True,
                "Resume must not change the user microphone mute.");
            Assert.That(Field<bool>("_publisherAudioSuspended"), Is.False,
                "Resume must not suspend the microphone.");
            Assert.That(Field<bool>("_audioPlaybackPausedByUser"), Is.False,
                "Resume must not mark the speaker paused when the user had not.");
        }

        [Test]
        public void When_microphone_is_user_muted_expect_capture_is_not_restarted()
        {
            _session.PublisherAudioTrackPresent = true;
            _session.SetAudioRecordingDevice(Microphone);
            _session.CallState = CallingState.Joined;
            _session.SetNativeAudioPlaybackOpenForTests(true);

            _session.RestartAudioDevicesAfterResume(nativeAudioInUse: true);

            AssertSteps(PlaybackOnly,
                "A user-muted microphone must not be stopped or started. Playback still restarts while the playback device is open.");
        }

        [Test]
        public void When_microphone_is_suspended_expect_capture_is_not_restarted()
        {
            PublishMicrophone(CallingState.Joined);
            _session.SetNativeAudioPlaybackOpenForTests(true);
            _session.SetPublisherAudioSuspended(true);

            _session.RestartAudioDevicesAfterResume(nativeAudioInUse: true);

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

            _session.RestartAudioDevicesAfterResume(nativeAudioInUse: true);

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

            _session.RestartAudioDevicesAfterResume(nativeAudioInUse: true);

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

            _session.RestartAudioDevicesAfterResume(nativeAudioInUse: true);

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

            _session.RestartAudioDevicesAfterResume(nativeAudioInUse: true);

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
        [TestCase(CallingState.Ringing)]
        public void When_playback_was_never_started_expect_resume_does_not_restart_it(CallingState state)
        {
            PublishMicrophone(state);

            _session.RestartAudioDevicesAfterResume(nativeAudioInUse: true);

            AssertSteps(CaptureOnly,
                "Resume does not stop or start playback before a join has opened it. State: " + state + ".");
        }

        [Test]
        public void When_only_capture_is_restarted_expect_playback_keeps_running()
        {
            PublishMicrophone(CallingState.Joined);
            _session.SetNativeAudioPlaybackOpenForTests(true);

            _session.RestartAudioCaptureAfterResume(nativeAudioInUse: true);

            AssertSteps(CaptureOnly,
                "A capture restart stop-starts the microphone as a toggle does and leaves playback running.");
        }

        [Test]
        public void When_native_audio_is_off_expect_no_resume_actions()
        {
            PublishMicrophone(CallingState.Joined);

            _session.RestartAudioDevicesAfterResume(nativeAudioInUse: false);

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
                optedIn: true, new CallMicrophoneBackgroundKeeper(service), healthTimer: null));
            _session.ForegroundService = service;
            PublishMicrophone(CallingState.Joined);

            Assert.That(service.IsRunning, Is.True,
                "A joined opted-in call holds the microphone service before the pause.");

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
        }

        [Test]
        public void When_audio_device_frames_cannot_be_read_expect_check_ends_without_restart()
        {
            var now = ResumeWithFramesPlayed(null);

            _client.UpdateAudioDeviceRecovery(now + 1.1f);

            Assert.That(_session.RestartCalls, Is.EqualTo(1),
                "Without a frame count, as on Android or with a muted speaker, the check does not restart audio.");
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
        public void When_microphone_stopped_while_playback_runs_expect_capture_only_restart()
        {
            var now = ResumeWithFramesPlayed(100);
            _session.InputProgress = 10;

            Sample(now, framesAtSample: 100, framesAtVerify: 600, inputAtSample: 10, inputAtVerify: 10);

            Assert.That(_session.RestartCaptureCalls, Is.EqualTo(1),
                "A published microphone whose input stopped growing is restarted as a toggle does.");
            Assert.That(_session.RestartCalls, Is.EqualTo(1),
                "Running playback is not restarted when only the microphone stopped.");
            Assert.That(_client.AudioDeviceCheckPending, Is.True,
                "The devices are checked again after the capture restart.");
        }

        [Test]
        public void When_microphone_and_playback_run_expect_no_restart()
        {
            var now = ResumeWithFramesPlayed(100);

            Sample(now, framesAtSample: 100, framesAtVerify: 600, inputAtSample: 10, inputAtVerify: 10.5);

            Assert.That(_session.RestartCalls + _session.RestartCaptureCalls, Is.EqualTo(1),
                "Growing playback frames and microphone input mean nothing needs a restart.");
            Assert.That(_client.AudioDeviceCheckPending, Is.False,
                "The check ends once both run.");
        }

        [Test]
        public void When_microphone_and_playback_stopped_expect_full_restart()
        {
            var now = ResumeWithFramesPlayed(100);

            Sample(now, framesAtSample: 100, framesAtVerify: 100, inputAtSample: 10, inputAtVerify: 10);

            Assert.That(_session.RestartCalls, Is.EqualTo(2),
                "Stopped playback restarts capture and playback together.");
            Assert.That(_session.RestartCaptureCalls, Is.EqualTo(0),
                "The full restart already covers capture.");
        }

        [Test]
        public void When_only_microphone_is_measurable_expect_it_is_checked()
        {
            var now = ResumeWithFramesPlayed(null);

            Sample(now, framesAtSample: null, framesAtVerify: null, inputAtSample: 10, inputAtVerify: 10);

            Assert.That(_session.RestartCaptureCalls, Is.EqualTo(1),
                "Without a playback frame count, a stopped microphone is still restarted.");
        }

        [Test]
        public void When_microphone_stays_stopped_expect_bounded_capture_restarts()
        {
            var now = ResumeWithFramesPlayed(100);

            for (var i = 0; i < 10; i++)
            {
                now = Sample(now, framesAtSample: 100, framesAtVerify: 600, inputAtSample: 10, inputAtVerify: 10);
            }

            Assert.That(_session.RestartCaptureCalls, Is.EqualTo(5),
                "A microphone that never runs is restarted at most five times.");
            Assert.That(_client.AudioDeviceCheckPending, Is.False,
                "The check gives up after the last restart.");
        }

        [Test]
        public void When_microphone_stats_are_pending_expect_check_waits()
        {
            var now = ResumeWithFramesPlayed(100);
            var pending = new TaskCompletionSource<double?>();
            _session.InputProgressTask = pending.Task;

            _client.UpdateAudioDeviceRecovery(now + 1.1f);
            _client.UpdateAudioDeviceRecovery(now + 1.2f);

            Assert.That(_session.InputProgressRequests, Is.EqualTo(1),
                "The check does not request stats again while a request is in flight.");

            pending.SetResult(10);
            _session.InputProgressTask = null;
            _session.InputProgress = 10;
            _client.UpdateAudioDeviceRecovery(now + 1.3f);
            _session.FramesPlayed = 600;
            _client.UpdateAudioDeviceRecovery(now + 1.9f);

            Assert.That(_session.RestartCaptureCalls, Is.EqualTo(1),
                "Once the stats arrive, the check compares them like any other sample.");
        }

        [Test]
        public void When_microphone_stats_fail_expect_microphone_is_not_measured()
        {
            var now = ResumeWithFramesPlayed(100);
            var failed = new TaskCompletionSource<double?>();
            failed.SetException(new InvalidOperationException("stats"));
            _session.InputProgressTask = failed.Task;

            Sample(now, framesAtSample: 100, framesAtVerify: 600, inputAtSample: null, inputAtVerify: null);

            Assert.That(_session.RestartCalls + _session.RestartCaptureCalls, Is.EqualTo(1),
                "A failed stats request does not count as a stopped microphone.");
            Assert.That(_client.AudioDeviceCheckPending, Is.False,
                "The check ends on running playback.");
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

        /// <summary>
        /// Like <see cref="SampleAndAdvanceFrames"/>, with the microphone input progress too.
        /// </summary>
        private float Sample(float now, ulong? framesAtSample, ulong? framesAtVerify, double? inputAtSample,
            double? inputAtVerify)
        {
            now += 1.1f;
            _session.FramesPlayed = framesAtSample;
            _session.InputProgress = inputAtSample;
            _client.UpdateAudioDeviceRecovery(now);

            now += 0.6f;
            _session.FramesPlayed = framesAtVerify;
            _session.InputProgress = inputAtVerify;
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

        private void CreateClient(bool suspendAudioOnBackground)
        {
            var config = new StreamClientConfig { LogLevel = StreamLogLevel.FailureOnly };
            config.Audio.SuspendAudioOnBackground = suspendAudioOnBackground;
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
            RtcSession.AudioDeviceResumeStep.ConfigureIosSession,
            RtcSession.AudioDeviceResumeStep.StartCapture,
            RtcSession.AudioDeviceResumeStep.StopPlayback,
            RtcSession.AudioDeviceResumeStep.ConfigureIosSession,
            RtcSession.AudioDeviceResumeStep.StartPlayback,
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
                IStreamClientConfig config,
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

                base.RestartAudioDevicesAfterResume();
            }

            protected override bool HasPublisherAudioTrackForResume() => PublisherAudioTrackPresent;

            public ulong? FramesPlayed { get; set; }

            internal override bool TryGetNativeAudioFramesPlayed(out ulong framesPlayed)
            {
                framesPlayed = FramesPlayed ?? 0;
                return FramesPlayed.HasValue;
            }

            public int RestartCaptureCalls { get; private set; }

            internal override void RestartAudioCaptureAfterResume()
            {
                RestartCaptureCalls++;
                base.RestartAudioCaptureAfterResume();
            }

            public double? InputProgress { get; set; }

            /// <summary>
            /// Returned instead of <see cref="InputProgress"/> when set.
            /// </summary>
            public Task<double?> InputProgressTask { get; set; }

            public int InputProgressRequests { get; private set; }

            internal override Task<double?> GetPublisherAudioInputProgressAsync()
            {
                InputProgressRequests++;
                return InputProgressTask ?? Task.FromResult(InputProgress);
            }
        }
    }
}
#endif
