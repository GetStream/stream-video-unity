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
            public bool IsRunning { get; private set; }

            public bool Start()
            {
                Attempts++;
                if (!CanStart)
                {
                    IsRunning = false;
                    return false;
                }

                Starts++;
                IsRunning = true;
                return true;
            }

            public void Stop()
            {
                Stops++;
                IsRunning = false;
            }

            public void SimulateStoppedByPlatform()
            {
                IsRunning = false;
            }
        }
    }
}
#endif
