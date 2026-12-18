#if STREAM_TESTS_ENABLED
using System.Reflection;
using System.Threading;
using NUnit.Framework;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Core.Platform;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for <see cref="CallBackgroundAudioSession"/>.
    /// </summary>
    internal sealed class CallBackgroundAudioSessionTests
    {
        [SetUp]
        public void SetUp()
        {
            _service = new RecordingService();
            _health = new RecordingHealth();
            _timer = new CallBackgroundHealthTimer(_health, useThreadingTimer: false);
            _keeper = new CallMicrophoneBackgroundKeeper(_service);
        }

        [TearDown]
        public void TearDown()
        {
            _session?.Dispose();
            _timer.Dispose();
        }

        [Test]
        public void When_background_audio_disabled_expect_pause_does_not_start_the_service_or_enqueue_health_checks()
        {
            _session = new CallBackgroundAudioSession(backgroundAudioEnabled: false, _keeper, _timer);

            _session.OnCallingStateChanged(CallingState.Joined, Now);
            Pause(true, suspendAudio: false, CallingState.Joined, Now);
            _session.Tick(Now + 1f);
            for (var second = 1; second <= 12; second++)
            {
                _timer.Tick(second);
            }

            Assert.That(_service.Starts, Is.EqualTo(0),
                "A build opt-out must prevent the microphone service from starting.");
            Assert.That(_health.Resets, Is.EqualTo(0),
                "The pause timer does not start after opting out.");
            Assert.That(_health.Enqueues, Is.EqualTo(0),
                "A paused call with background audio disabled enqueues no health checks.");
        }

        [Test]
        public void When_background_audio_enabled_and_joined_expect_service_starts_and_pause_enqueues()
        {
            _session = new CallBackgroundAudioSession(backgroundAudioEnabled: true, _keeper, _timer);

            _session.OnCallingStateChanged(CallingState.Joined, Now);
            Pause(true, suspendAudio: false, CallingState.Joined, Now);
            _timer.Tick(6f);

            Assert.That(_service.Starts, Is.EqualTo(1),
                "A joined call starts the microphone service.");
            Assert.That(_service.IsRunning, Is.True,
                "The service stays up while the call is joined and audio is not suspended.");
            Assert.That(_health.Resets, Is.EqualTo(1),
                "Entering the paused keep-alive state starts the health-check clock.");
            Assert.That(_health.Enqueues, Is.EqualTo(1),
                "A paused call enqueues health checks from the pause timer.");
        }

        [Test]
        public void When_background_audio_enabled_and_audio_suspended_expect_service_stops_and_timer_is_idle()
        {
            _session = new CallBackgroundAudioSession(backgroundAudioEnabled: true, _keeper, _timer);
            _session.OnCallingStateChanged(CallingState.Joined, Now);

            Pause(true, suspendAudio: true, CallingState.Joined, Now + 1f);
            _timer.Tick(12f);

            Assert.That(_service.Stops, Is.EqualTo(1),
                "SuspendAudioOnBackground releases the microphone service even in a default build.");
            Assert.That(_service.IsRunning, Is.False,
                "The service is not held while background audio is suspended.");
            Assert.That(_health.Enqueues, Is.EqualTo(0),
                "The pause timer does not send while background audio is suspended.");
        }

        [Test]
        public void When_production_timer_starts_expect_threading_timer()
        {
            var health = new RecordingHealth();
            var timer = new CallBackgroundHealthTimer(health);
            try
            {
                timer.SetRun(paused: true, keepAlive: true);

                var started = typeof(CallBackgroundHealthTimer)
                    .GetField("_timer", BindingFlags.Instance | BindingFlags.NonPublic)
                    .GetValue(timer);

                Assert.That(started, Is.InstanceOf<Timer>(),
                    "The production pause path uses System.Threading.Timer, not Update.");
                Assert.That(timer.ConsumeError(), Is.Null,
                    "Starting the timer does not throw.");
            }
            finally
            {
                timer.Dispose();
            }
        }

        [Test]
        public void When_background_audio_enabled_and_call_left_expect_service_stops()
        {
            _session = new CallBackgroundAudioSession(backgroundAudioEnabled: true, _keeper, _timer);
            _session.OnCallingStateChanged(CallingState.Joined, Now);
            Pause(true, suspendAudio: false, CallingState.Joined, Now);

            _session.OnCallingStateChanged(CallingState.Left, Now + 1f);
            _timer.Tick(12f);

            Assert.That(_service.IsRunning, Is.False,
                "Leaving the call stops the microphone service.");
            Assert.That(_health.Enqueues, Is.EqualTo(0),
                "The pause timer stops when the call is no longer in a keep-alive state.");
        }

        [Test]
        public void When_resuming_after_suspension_expect_service_starts_only_after_capture_update()
        {
            _session = new CallBackgroundAudioSession(backgroundAudioEnabled: true, _keeper, _timer);
            _session.OnCallingStateChanged(CallingState.Joined, Now);
            Pause(true, suspendAudio: true, CallingState.Joined, Now);

            _session.OnApplicationPauseBeforeCapture(false, suspendAudio: false, CallingState.Joined, Now + 1f);

            Assert.That(_service.IsRunning, Is.False,
                "Resume must not start the microphone service before capture is restored.");

            _session.OnApplicationPauseAfterCapture(suspendAudio: false, Now + 1f);

            Assert.That(_service.IsRunning, Is.True,
                "The service starts again once capture has been restored.");
        }

        private void Pause(bool pauseStatus, bool suspendAudio, CallingState state, float now)
        {
            _session.OnApplicationPauseBeforeCapture(pauseStatus, suspendAudio, state, now);
            _session.OnApplicationPauseAfterCapture(suspendAudio, now);
        }

        private const float Now = 3f;

        private RecordingService _service;
        private RecordingHealth _health;
        private CallBackgroundHealthTimer _timer;
        private CallMicrophoneBackgroundKeeper _keeper;
        private CallBackgroundAudioSession _session;

        private sealed class RecordingService : ICallMicrophoneForegroundService
        {
            public int Starts { get; private set; }
            public int Stops { get; private set; }
            public bool IsRunning { get; private set; }

            public bool HasStartFailed => false;

            public bool Start()
            {
                Starts++;
                IsRunning = true;
                return true;
            }

            public void Stop()
            {
                Stops++;
                IsRunning = false;
            }

            public void NotifyApplicationResumed()
            {
            }
        }

        private sealed class RecordingHealth : IBackgroundHealthChecks
        {
            public int Resets { get; private set; }
            public int Enqueues { get; private set; }

            public void ResetClocks() => Resets++;

            public void Enqueue(float monotonicSeconds) => Enqueues++;
        }
    }
}
#endif
