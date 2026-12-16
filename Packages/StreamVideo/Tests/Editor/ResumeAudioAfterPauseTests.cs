#if STREAM_TESTS_ENABLED
using System;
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

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for <see cref="RtcSession.RestartAudioDevicesAfterResume()"/> and
    /// <see cref="StreamVideoClient.OnApplicationPause"/>.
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
            Assert.That(_client.IosAudioResumeRetryPending, Is.False,
                "Pause must not schedule the iOS retry.");
        }

        [Test]
        public void When_ios_session_is_not_vpio_ready_expect_one_update_retry()
        {
            _client.EnableMobilePauseForTests();
            _client.IosAudioResumeRetryForTests = true;
            PublishMicrophone(CallingState.Joined);

            _client.OnApplicationPause(false);

            Assert.That(_session.RestartCalls, Is.EqualTo(1),
                "Resume restarts audio once before the next Update.");
            Assert.That(_client.IosAudioResumeRetryPending, Is.True,
                "An iOS session that is still not hardware-VPIO-ready after the restart schedules one retry.");

            _client.Update();

            Assert.That(_session.RestartCalls, Is.EqualTo(2),
                "The next Update runs the audio restart once more.");
            Assert.That(_client.IosAudioResumeRetryPending, Is.False,
                "The retry flag is cleared when it runs.");

            _client.Update();

            Assert.That(_session.RestartCalls, Is.EqualTo(2),
                "The iOS retry must not loop.");
        }

        [Test]
        public void When_ios_session_becomes_ready_during_restart_expect_no_second_restart()
        {
            _client.EnableMobilePauseForTests();
            _client.IosAudioResumeRetryForTests = true;
            _session.OnRestart = () => _client.IosAudioResumeRetryForTests = false;
            PublishMicrophone(CallingState.Joined);

            _client.OnApplicationPause(false);

            Assert.That(_session.RestartCalls, Is.EqualTo(1),
                "Resume restarts audio once.");
            Assert.That(_client.IosAudioResumeRetryPending, Is.False,
                "The retry is decided after the restart. A session that became hardware-VPIO-ready must not schedule another restart.");

            _client.Update();

            Assert.That(_session.RestartCalls, Is.EqualTo(1),
                "Update must not restart audio when the resume restart left the session hardware-VPIO-ready.");
        }

        [Test]
        public void When_ios_session_becomes_ready_before_update_expect_retry_is_skipped()
        {
            _client.EnableMobilePauseForTests();
            _client.IosAudioResumeRetryForTests = true;
            PublishMicrophone(CallingState.Joined);

            _client.OnApplicationPause(false);

            Assert.That(_client.IosAudioResumeRetryPending, Is.True,
                "A session that is still not hardware-VPIO-ready after the restart schedules one retry.");
            Assert.That(_session.RestartCalls, Is.EqualTo(1),
                "Resume restarts audio once before Update re-checks the session.");

            _client.IosAudioResumeRetryForTests = false;
            _client.Update();

            Assert.That(_session.RestartCalls, Is.EqualTo(1),
                "Update reads the session again and skips the retry when it is now hardware-VPIO-ready.");
            Assert.That(_client.IosAudioResumeRetryPending, Is.False,
                "A skipped retry does not stay pending.");
        }

        [Test]
        public void When_ios_retry_is_not_needed_expect_update_does_not_restart_again()
        {
            _client.EnableMobilePauseForTests();
            _client.IosAudioResumeRetryForTests = false;
            PublishMicrophone(CallingState.Joined);

            _client.OnApplicationPause(false);
            _client.Update();

            Assert.That(_session.RestartCalls, Is.EqualTo(1),
                "Android, and an iOS session that is already VPIO-ready, do not restart again from Update.");
            Assert.That(_client.IosAudioResumeRetryPending, Is.False,
                "No iOS retry is scheduled when the session does not need one.");
        }

        [Test]
        public void When_pause_happens_before_update_expect_ios_retry_is_cleared()
        {
            _client.EnableMobilePauseForTests();
            _client.IosAudioResumeRetryForTests = true;

            _client.OnApplicationPause(false);
            _client.OnApplicationPause(true);
            _client.Update();

            Assert.That(_client.IosAudioResumeRetryPending, Is.False,
                "Pause clears a pending iOS retry.");
            Assert.That(_session.RestartCalls, Is.EqualTo(1),
                "A cleared retry must not run on a later Update.");
        }

        [Test]
        public void When_ios_audio_is_unsupported_expect_no_resume_retry()
        {
            Assert.That(StreamVideoClient.NeedsIosAudioResumeRetry(iosAudioSupported: false, hardwareVpioActive: false),
                Is.False, "Editor, Android, and desktop do not schedule the iOS retry.");
            Assert.That(StreamVideoClient.NeedsIosAudioResumeRetry(iosAudioSupported: false, hardwareVpioActive: true),
                Is.False, "An unsupported iOS audio session does not schedule a retry.");
            Assert.That(StreamVideoClient.NeedsIosAudioResumeRetry(iosAudioSupported: true, hardwareVpioActive: true),
                Is.False, "A hardware-VPIO-ready session does not schedule a retry.");
            Assert.That(StreamVideoClient.NeedsIosAudioResumeRetry(iosAudioSupported: true, hardwareVpioActive: false),
                Is.True, "iOS schedules one retry when the session is not hardware-VPIO-ready.");

            _client.IosAudioResumeRetryForTests = null;
            Assert.That(_client.IosSessionNeedsResumeRetry(), Is.False,
                "The Editor probe must not throw and must not request a retry.");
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

            public Action OnRestart { get; set; }

            public bool PublisherAudioTrackPresent { get; set; }

            public ICallMicrophoneForegroundService ForegroundService { get; set; }

            public bool? ServiceWasRunningAtRestart { get; private set; }

            internal override void RestartAudioDevicesAfterResume()
            {
                OnRestart?.Invoke();
                RestartCalls++;
                if (ForegroundService != null)
                {
                    ServiceWasRunningAtRestart = ForegroundService.IsRunning;
                }

                base.RestartAudioDevicesAfterResume();
            }

            protected override bool HasPublisherAudioTrackForResume() => PublisherAudioTrackPresent;
        }
    }
}
#endif
