using System;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Libs.Logs;

namespace StreamVideo.Core.Platform
{
    /// <summary>
    /// Starts the platform hook that lets microphone capture continue in the background, and stops it
    /// when the call is gone or background audio is suspended. Android uses a microphone foreground
    /// service. Other platforms are a no-op because iOS keeps the process through the audio background
    /// mode, which the iOS build adds only when <c>STREAM_VIDEO_BACKGROUND_AUDIO</c> is set.
    /// The client calls this only when that define is set.
    /// </summary>
    internal sealed class CallMicrophoneBackgroundKeeper : IDisposable
    {
        public const float RetrySeconds = 1f;

        /// <summary>
        /// Accepted starts that <see cref="ICallMicrophoneForegroundService.HasStartFailed"/> reports,
        /// including the first. After this many, ticks stop calling <c>Start</c> until the app resumes
        /// or the call no longer needs the microphone.
        /// </summary>
        internal const int MaxFailedForegroundStarts = 3;

        public static CallMicrophoneBackgroundKeeper Create(ILogs logs)
            => new CallMicrophoneBackgroundKeeper(CallMicrophoneForegroundServices.Create(logs));

        public CallMicrophoneBackgroundKeeper(ICallMicrophoneForegroundService service)
        {
            _service = service ?? throw new ArgumentNullException(nameof(service));
        }

        public void OnCallingStateChanged(CallingState state, float now)
        {
            if (_disposed)
            {
                return;
            }

            _state = state;
            Apply(now);
        }

        public void NotifyApplicationResumed()
        {
            if (_disposed)
            {
                return;
            }

            // A permanent startForeground failure stops the 1s retry. Coming back to the app is a
            // new chance: the activity can start a foreground service again.
            _failedStarts = 0;
            _service.NotifyApplicationResumed();
        }

        /// <summary>
        /// While suspended, the microphone service is not held. That includes a start that was
        /// accepted but has not reported running yet. Passing false holds it again when the call
        /// still requires the microphone.
        /// </summary>
        public void SetAudioSuspended(bool suspended, float now)
        {
            if (_disposed)
            {
                return;
            }

            _audioSuspended = suspended;
            Apply(now);
        }

        public void Tick(float now)
        {
            if (_disposed || now < _nextAttemptAt)
            {
                return;
            }

            if (!_holding && !_pendingStart && !ShouldHold)
            {
                return;
            }

            // A start that was accepted and never became running is retried. One that is still in
            // flight is left alone until this interval elapses. startForeground throwing is not a
            // slow start: the service has already stopped itself, and another start each second
            // only repeats that failure.
            if (ShouldHold && _pendingStart && !_service.IsRunning)
            {
                if (_service.HasStartFailed)
                {
                    _failedStarts++;
                }

                _pendingStart = false;
            }

            Apply(now);
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            Release();
        }

        private void Apply(float now)
        {
            _nextAttemptAt = now + RetrySeconds;

            if (!ShouldHold)
            {
                Release();
                return;
            }

            if (_service.IsRunning)
            {
                _holding = true;
                _pendingStart = false;
                _failedStarts = 0;
                return;
            }

            if (_pendingStart || _failedStarts >= MaxFailedForegroundStarts)
            {
                return;
            }

            // Start() is true once the platform has accepted the request. isRunning can still be
            // false until onStartCommand. _holding remembers that request so leave can stop it.
            if (_service.Start())
            {
                _holding = true;
                _pendingStart = !_service.IsRunning;
            }
        }

        private void Release()
        {
            _pendingStart = false;
            _failedStarts = 0;
            if (!_holding)
            {
                return;
            }

            _holding = false;
            _service.Stop();
        }

        private bool ShouldHold
            => CallMicrophoneBackgroundPolicy.KeepsMicrophoneAlive(_state) && !_audioSuspended;

        private readonly ICallMicrophoneForegroundService _service;
        private CallingState _state;
        private bool _holding;
        private bool _pendingStart;
        private int _failedStarts;
        private bool _audioSuspended;
        private bool _disposed;
        private float _nextAttemptAt;
    }

    /// <summary>
    /// Call states in which the microphone must stay available if the app is backgrounded.
    /// Leaving and ringing do not hold it. Reconnect and offline still do, because the call
    /// has not been left.
    /// </summary>
    internal static class CallMicrophoneBackgroundPolicy
    {
        public static bool KeepsMicrophoneAlive(CallingState state)
        {
            switch (state)
            {
                case CallingState.Joining:
                case CallingState.Joined:
                case CallingState.Reconnecting:
                case CallingState.Migrating:
                case CallingState.Offline:
                case CallingState.ReconnectingFailed:
                    return true;
                default:
                    return false;
            }
        }
    }

    internal interface ICallMicrophoneForegroundService
    {
        bool IsRunning { get; }

        /// <summary>
        /// True after the platform accepted <see cref="Start"/> and then <c>startForeground</c> failed,
        /// so the service stopped itself. False while a start is still in flight, while the service
        /// is running, and after <see cref="Stop"/>. A slow start leaves this false.
        /// </summary>
        bool HasStartFailed { get; }

        /// <summary>
        /// Starts the service. Returns true when the platform accepted the request, including when
        /// it is not running yet. Returns false when the platform rejected it, for example because
        /// microphone permission is missing or the Android task has been removed. Must not throw.
        /// </summary>
        bool Start();

        void Stop();

        /// <summary>
        /// The app is in the foreground again. Android may start the microphone service after the
        /// task was removed.
        /// </summary>
        void NotifyApplicationResumed();
    }

    internal static class CallMicrophoneForegroundServices
    {
        public static ICallMicrophoneForegroundService Create(ILogs logs)
        {
            if (logs == null)
            {
                throw new ArgumentNullException(nameof(logs));
            }

#if UNITY_ANDROID && !UNITY_EDITOR
            return new AndroidCallMicrophoneForegroundService(logs);
#else
            return new NoopCallMicrophoneForegroundService();
#endif
        }
    }

    internal sealed class NoopCallMicrophoneForegroundService : ICallMicrophoneForegroundService
    {
        public bool IsRunning { get; private set; }

        public bool HasStartFailed => false;

        public bool Start()
        {
            IsRunning = true;
            return true;
        }

        public void Stop()
        {
            IsRunning = false;
        }

        public void NotifyApplicationResumed()
        {
        }
    }
}
