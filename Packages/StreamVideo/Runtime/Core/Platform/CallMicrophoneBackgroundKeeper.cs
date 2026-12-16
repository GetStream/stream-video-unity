using System;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Libs.Logs;

namespace StreamVideo.Core.Platform
{
    /// <summary>
    /// Starts the platform hook that lets microphone capture continue in the background, and stops it
    /// when the call is gone. Android uses a microphone foreground service. Other platforms are a no-op
    /// because iOS keeps the process through the audio background mode added at build time.
    /// </summary>
    internal sealed class CallMicrophoneBackgroundKeeper : IDisposable
    {
        public const float RetrySeconds = 1f;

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

        public void Tick(float now)
        {
            if (_disposed || now < _nextAttemptAt)
            {
                return;
            }

            if (!_holding && !CallMicrophoneBackgroundPolicy.KeepsMicrophoneAlive(_state))
            {
                return;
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

            if (!CallMicrophoneBackgroundPolicy.KeepsMicrophoneAlive(_state))
            {
                Release();
                return;
            }

            if (_service.IsRunning)
            {
                _holding = true;
                return;
            }

            _holding = false;
            if (_service.Start() && _service.IsRunning)
            {
                _holding = true;
            }
        }

        private void Release()
        {
            if (!_holding)
            {
                return;
            }

            _holding = false;
            _service.Stop();
        }

        private readonly ICallMicrophoneForegroundService _service;
        private CallingState _state;
        private bool _holding;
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
        /// Starts the service. Returns false when the platform rejected it, for example because
        /// microphone permission is missing. Must not throw.
        /// </summary>
        bool Start();

        void Stop();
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

        public bool Start()
        {
            IsRunning = true;
            return true;
        }

        public void Stop()
        {
            IsRunning = false;
        }
    }
}
