using System;
using System.Diagnostics;
using System.Threading;
using StreamVideo.Core.LowLevelClient;

namespace StreamVideo.Core.Platform
{
    /// <summary>
    /// Sends one health-check enqueue for each socket the caller owns.
    /// Implementations must not touch Unity APIs. The pause timer calls this off the main thread.
    /// </summary>
    internal interface IBackgroundHealthChecks
    {
        void ResetClocks();

        void Enqueue(float monotonicSeconds);
    }

    /// <summary>
    /// Enqueues SFU and coordinator health checks while the player is paused.
    /// The clock is a <see cref="Stopwatch"/>, not <c>Time.realtimeSinceStartup</c>, because that
    /// Unity time is main-thread only. Each socket keeps its own last-send for this clock.
    /// <see cref="Tick"/> is the test seam. Production starts a <see cref="Timer"/>.
    /// </summary>
    internal sealed class CallBackgroundHealthTimer : IDisposable
    {
        public const int PeriodMilliseconds = 1000;

        public CallBackgroundHealthTimer(IBackgroundHealthChecks healthChecks, bool useThreadingTimer = true)
        {
            _healthChecks = healthChecks ?? throw new ArgumentNullException(nameof(healthChecks));
            _useThreadingTimer = useThreadingTimer;
        }

        /// <summary>
        /// <paramref name="paused"/> is the app-pause flag. <paramref name="keepAlive"/> is true when
        /// the call still requires the microphone and background audio is not suspended.
        /// The timer runs only while both are true, so a foreground <c>Update</c> is not double-sent.
        /// </summary>
        public void SetRun(bool paused, bool keepAlive)
        {
            _paused = paused;
            _keepAlive = keepAlive;
            var run = paused && keepAlive;
            if (run == _running)
            {
                return;
            }

            _running = run;
            if (!run)
            {
                StopTimer();
                return;
            }

            _healthChecks.ResetClocks();
            _clock.Restart();
            if (!_useThreadingTimer)
            {
                return;
            }

            _timer = new Timer(OnTimer, null, PeriodMilliseconds, PeriodMilliseconds);
        }

        /// <summary>
        /// Test seam. Production sends from <see cref="Timer"/> via <see cref="OnTimer"/>.
        /// </summary>
        internal void Tick(float monotonicSeconds)
        {
            if (!_paused || !_keepAlive)
            {
                return;
            }

            _healthChecks.Enqueue(monotonicSeconds);
        }

        internal string ConsumeError()
            => Interlocked.Exchange(ref _timerError, null);

        public void Dispose()
        {
            _paused = false;
            _keepAlive = false;
            _running = false;
            StopTimer();
        }

        private void OnTimer(object state)
        {
            if (!_paused || !_keepAlive)
            {
                return;
            }

            try
            {
                _healthChecks.Enqueue((float)_clock.Elapsed.TotalSeconds);
            }
            catch (Exception exception)
            {
                Interlocked.Exchange(ref _timerError, exception.GetType().Name + ": " + exception.Message);
            }
        }

        private void StopTimer()
        {
            var timer = _timer;
            _timer = null;
            timer?.Dispose();
        }

        private readonly IBackgroundHealthChecks _healthChecks;
        private readonly bool _useThreadingTimer;
        private readonly Stopwatch _clock = new Stopwatch();
        private Timer _timer;
        private volatile bool _paused;
        private volatile bool _keepAlive;
        private bool _running;
        private string _timerError;
    }

    internal sealed class LowLevelBackgroundHealthChecks : IBackgroundHealthChecks
    {
        public LowLevelBackgroundHealthChecks(StreamVideoLowLevelClient client)
        {
            _client = client ?? throw new ArgumentNullException(nameof(client));
        }

        public void ResetClocks() => _client.ResetBackgroundHealthClocks();

        public void Enqueue(float monotonicSeconds) => _client.EnqueueBackgroundHealthChecks(monotonicSeconds);

        private readonly StreamVideoLowLevelClient _client;
    }
}
