#if STREAM_TESTS_ENABLED
using NUnit.Framework;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Core.Platform;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for <see cref="CallMicrophoneBackgroundKeeper"/>.
    /// </summary>
    internal sealed class CallMicrophoneBackgroundTests
    {
        [SetUp]
        public void SetUp()
        {
            _service = new RecordingService();
            _keeper = new CallMicrophoneBackgroundKeeper(_service);
        }

        [TearDown]
        public void TearDown()
        {
            _keeper.Dispose();
        }

        [Test]
        public void When_call_stays_active_across_recovery_states_expect_one_start()
        {
            foreach (var state in new[]
                     {
                         CallingState.Joining,
                         CallingState.Joined,
                         CallingState.Reconnecting,
                         CallingState.Migrating,
                         CallingState.Offline,
                         CallingState.ReconnectingFailed,
                         CallingState.Joined
                     })
            {
                _keeper.OnCallingStateChanged(state, Now);
            }

            Assert.That(_service.Starts, Is.EqualTo(1),
                "The microphone service starts once for the call and stays up through reconnect and offline.");
            Assert.That(_service.Stops, Is.EqualTo(0),
                "Recovery states must not stop the microphone service.");
            Assert.That(_service.IsRunning, Is.True,
                "The service stays running while the call has not been left.");
        }

        [Test]
        public void When_ringing_or_idle_expect_service_not_started()
        {
            foreach (var state in new[]
                     {
                         CallingState.Unknown,
                         CallingState.Idle,
                         CallingState.Ringing,
                         CallingState.Left
                     })
            {
                _keeper.OnCallingStateChanged(state, Now);
                _keeper.Tick(Now + 5f);
            }

            Assert.That(_service.Attempts, Is.EqualTo(0),
                "The microphone service starts only after a call is joining or joined.");
            Assert.That(_service.Stops, Is.EqualTo(0),
                "Stopping is unnecessary when the service was never started.");
        }

        [Test]
        public void When_leaving_expect_service_stops_once()
        {
            _keeper.OnCallingStateChanged(CallingState.Joined, Now);
            _keeper.OnCallingStateChanged(CallingState.Leaving, Now + 1f);
            _keeper.OnCallingStateChanged(CallingState.Left, Now + 2f);

            Assert.That(_service.Starts, Is.EqualTo(1),
                "Joining the call starts the microphone service.");
            Assert.That(_service.Stops, Is.EqualTo(1),
                "Leaving the call stops the microphone service once.");
            Assert.That(_service.IsRunning, Is.False,
                "The service is not running after the call is left.");
        }

        [Test]
        public void When_joining_again_after_leave_expect_service_restarts()
        {
            _keeper.OnCallingStateChanged(CallingState.Joined, Now);
            _keeper.OnCallingStateChanged(CallingState.Left, Now + 1f);
            _keeper.OnCallingStateChanged(CallingState.Joining, Now + 2f);

            Assert.That(_service.Starts, Is.EqualTo(2),
                "A later call starts the microphone service again.");
            Assert.That(_service.Stops, Is.EqualTo(1),
                "The previous call's service is stopped before the next start.");
        }

        [Test]
        public void When_start_fails_expect_retry_on_state_change_and_after_interval()
        {
            _service.CanStart = false;
            _keeper.OnCallingStateChanged(CallingState.Joining, 10f);

            Assert.That(_service.Attempts, Is.EqualTo(1),
                "Joining attempts to start the microphone service.");
            Assert.That(_service.Starts, Is.EqualTo(0),
                "A rejected start does not count as running.");

            _keeper.Tick(10.5f);
            Assert.That(_service.Attempts, Is.EqualTo(1),
                "A failed start waits out the retry interval.");

            _service.CanStart = true;
            _keeper.OnCallingStateChanged(CallingState.Joined, 10.6f);
            Assert.That(_service.Starts, Is.EqualTo(1),
                "The next call-state change retries immediately.");
        }

        [Test]
        public void When_service_dies_during_call_expect_restart_after_interval()
        {
            _keeper.OnCallingStateChanged(CallingState.Joined, 10f);
            _service.SimulateStoppedByPlatform();

            _keeper.Tick(10.5f);
            Assert.That(_service.Starts, Is.EqualTo(1),
                "The keeper waits out the interval before checking the service again.");

            _keeper.Tick(11f);
            Assert.That(_service.Starts, Is.EqualTo(2),
                "A microphone service that died during the call is started again.");
            Assert.That(_service.IsRunning, Is.True,
                "The restarted service is running.");
        }

        [Test]
        public void When_leave_before_service_reports_running_expect_stop()
        {
            _service.ReportRunningOnStart = false;

            _keeper.OnCallingStateChanged(CallingState.Joining, Now);
            _keeper.OnCallingStateChanged(CallingState.Joined, Now + 0.1f);

            Assert.That(_service.Starts, Is.EqualTo(1),
                "A second call state does not start the service again while the first request is in flight.");
            Assert.That(_service.IsRunning, Is.False,
                "The platform has not reported the service running yet.");

            _keeper.OnCallingStateChanged(CallingState.Left, Now + 0.2f);
            _keeper.Tick(Now + 5f);

            Assert.That(_service.Stops, Is.EqualTo(1),
                "Leaving before the service reports running still stops the accepted start.");
            Assert.That(_service.Starts, Is.EqualTo(1),
                "A left call does not start the service on a later tick.");
        }

        [Test]
        public void When_accepted_start_never_runs_expect_retry_after_interval()
        {
            _service.ReportRunningOnStart = false;
            _keeper.OnCallingStateChanged(CallingState.Joined, 10f);

            _keeper.Tick(10.5f);
            Assert.That(_service.Starts, Is.EqualTo(1),
                "An accepted start is not issued again before the retry interval.");

            _keeper.Tick(11f);
            Assert.That(_service.Starts, Is.EqualTo(2),
                "A start that never reports running is retried after the interval.");
        }

        [Test]
        public void When_service_reports_running_before_retry_expect_no_second_start()
        {
            _service.ReportRunningOnStart = false;
            _keeper.OnCallingStateChanged(CallingState.Joined, 10f);
            _service.SimulateStartedByPlatform();

            _keeper.Tick(11f);

            Assert.That(_service.Starts, Is.EqualTo(1),
                "A service that reports running before the retry is not started again.");
            Assert.That(_service.Stops, Is.EqualTo(0),
                "Observing a running service does not stop it.");
        }

        [Test]
        public void When_start_rejected_then_left_expect_no_stop()
        {
            _service.CanStart = false;
            _keeper.OnCallingStateChanged(CallingState.Joining, Now);
            _keeper.OnCallingStateChanged(CallingState.Left, Now + 1f);

            Assert.That(_service.Starts, Is.EqualTo(0),
                "A rejected start is not a running service.");
            Assert.That(_service.Stops, Is.EqualTo(0),
                "A start the platform rejected does not need to be stopped.");
        }

        [Test]
        public void When_audio_suspended_during_call_expect_service_stopped()
        {
            _keeper.OnCallingStateChanged(CallingState.Joined, Now);
            _keeper.SetAudioSuspended(true, Now + 1f);
            _keeper.Tick(Now + 5f);
            _keeper.OnCallingStateChanged(CallingState.Left, Now + 6f);

            Assert.That(_service.Stops, Is.EqualTo(1),
                "Suspending background audio stops the microphone service once.");
            Assert.That(_service.Starts, Is.EqualTo(1),
                "The service stays stopped while background audio is suspended.");
            Assert.That(_service.IsRunning, Is.False,
                "The service is not running while background audio is suspended.");
        }

        [Test]
        public void When_audio_suspended_before_service_reports_running_expect_stop()
        {
            _service.ReportRunningOnStart = false;
            _keeper.OnCallingStateChanged(CallingState.Joining, Now);
            _keeper.SetAudioSuspended(true, Now + 0.1f);

            Assert.That(_service.Stops, Is.EqualTo(1),
                "Suspending audio stops a start that has not reported running yet.");
            _keeper.Tick(Now + 5f);
            Assert.That(_service.Starts, Is.EqualTo(1),
                "A suspended call does not start the service again.");
        }

        [Test]
        public void When_joining_while_audio_suspended_expect_service_starts_on_resume()
        {
            _keeper.SetAudioSuspended(true, Now);
            _keeper.OnCallingStateChanged(CallingState.Joining, Now + 0.1f);
            _keeper.OnCallingStateChanged(CallingState.Joined, Now + 0.2f);

            Assert.That(_service.Starts, Is.EqualTo(0),
                "Joining while background audio is suspended does not start the service.");

            _keeper.SetAudioSuspended(false, Now + 1f);

            Assert.That(_service.Starts, Is.EqualTo(1),
                "Resuming background audio starts the service for the active call.");
            Assert.That(_service.IsRunning, Is.True,
                "The service is running after background audio resumes.");
        }

        [Test]
        public void When_foreground_start_keeps_failing_expect_retries_then_no_further_starts()
        {
            _service.ReportStartFailed = true;
            _keeper.OnCallingStateChanged(CallingState.Joined, 10f);

            for (var attempt = 1; attempt < CallMicrophoneBackgroundKeeper.MaxFailedForegroundStarts; attempt++)
            {
                _keeper.Tick(10f + attempt);
            }

            var startsAtLimit = _service.Starts;
            _keeper.Tick(10f + CallMicrophoneBackgroundKeeper.MaxFailedForegroundStarts);
            _keeper.Tick(20f);

            Assert.That(startsAtLimit, Is.EqualTo(CallMicrophoneBackgroundKeeper.MaxFailedForegroundStarts),
                "A startForeground failure is retried a few times in case it was transient.");
            Assert.That(_service.Starts, Is.EqualTo(startsAtLimit),
                "Further ticks must not start a service that already failed to enter the foreground.");
            Assert.That(_service.Stops, Is.EqualTo(0),
                "Giving up does not stop a service the platform already stopped.");
        }

        [Test]
        public void When_foreground_start_fails_then_resume_expect_another_attempt()
        {
            _service.ReportStartFailed = true;
            _keeper.OnCallingStateChanged(CallingState.Joined, 10f);
            for (var second = 1; second <= CallMicrophoneBackgroundKeeper.MaxFailedForegroundStarts; second++)
            {
                _keeper.Tick(10f + second);
            }

            var startsAfterGiveUp = _service.Starts;
            _service.ReportStartFailed = false;
            _keeper.NotifyApplicationResumed();
            _keeper.OnCallingStateChanged(CallingState.Joined, 30f);

            Assert.That(_service.Starts, Is.EqualTo(startsAfterGiveUp + 1),
                "Returning to the app tries the microphone service again.");
            Assert.That(_service.IsRunning, Is.True,
                "A start that succeeds after resume is running.");
        }

        [Test]
        public void When_foreground_start_fails_then_new_call_expect_service_starts()
        {
            _service.ReportStartFailed = true;
            _keeper.OnCallingStateChanged(CallingState.Joined, 10f);
            for (var second = 1; second <= CallMicrophoneBackgroundKeeper.MaxFailedForegroundStarts; second++)
            {
                _keeper.Tick(10f + second);
            }

            _keeper.OnCallingStateChanged(CallingState.Left, 20f);
            _service.ReportStartFailed = false;
            _keeper.OnCallingStateChanged(CallingState.Joining, 21f);

            Assert.That(_service.Stops, Is.EqualTo(1),
                "Leaving still stops a hold that gave up on startForeground.");
            Assert.That(_service.IsRunning, Is.True,
                "A later call starts the microphone service again.");
        }

        [Test]
        public void When_disposed_expect_service_stops_and_later_calls_do_not_start_it()
        {
            _keeper.OnCallingStateChanged(CallingState.Joined, Now);

            _keeper.Dispose();
            _keeper.Dispose();
            _keeper.OnCallingStateChanged(CallingState.Joined, Now + 1f);
            _keeper.Tick(Now + 5f);

            Assert.That(_service.Stops, Is.EqualTo(1),
                "Dispose stops the microphone service once.");
            Assert.That(_service.Starts, Is.EqualTo(1),
                "Dispose ignores later call states.");
        }

        private const float Now = 3f;

        private RecordingService _service;
        private CallMicrophoneBackgroundKeeper _keeper;

        private sealed class RecordingService : ICallMicrophoneForegroundService
        {
            public int Attempts;
            public int Starts;
            public int Stops;
            public bool CanStart = true;
            public bool ReportRunningOnStart = true;
            public bool ReportStartFailed;
            public bool IsRunning { get; private set; }
            public bool HasStartFailed { get; private set; }

            public bool Start()
            {
                Attempts++;
                if (!CanStart)
                {
                    IsRunning = false;
                    HasStartFailed = false;
                    return false;
                }

                Starts++;
                if (ReportStartFailed)
                {
                    IsRunning = false;
                    HasStartFailed = true;
                    return true;
                }

                HasStartFailed = false;
                if (ReportRunningOnStart)
                {
                    IsRunning = true;
                }

                return true;
            }

            public void Stop()
            {
                Stops++;
                IsRunning = false;
                HasStartFailed = false;
            }

            public void NotifyApplicationResumed()
            {
            }

            public void SimulateStoppedByPlatform()
            {
                IsRunning = false;
            }

            public void SimulateStartedByPlatform()
            {
                IsRunning = true;
            }
        }
    }
}
#endif
