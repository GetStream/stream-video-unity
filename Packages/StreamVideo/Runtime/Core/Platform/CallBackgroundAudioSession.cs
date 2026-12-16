using System;
using StreamVideo.Core.LowLevelClient;

namespace StreamVideo.Core.Platform
{
    /// <summary>
    /// Gates the microphone foreground service and the pause health timer on
    /// <see cref="BackgroundAudioOptIn"/>. The keeper's state switch is unchanged.
    /// Video suspension stays with the client and is not gated.
    /// </summary>
    internal sealed class CallBackgroundAudioSession : IDisposable
    {
        public CallBackgroundAudioSession(
            bool optedIn,
            CallMicrophoneBackgroundKeeper keeper,
            CallBackgroundHealthTimer healthTimer)
        {
            _optedIn = optedIn;
            _keeper = keeper ?? throw new ArgumentNullException(nameof(keeper));
            _healthTimer = healthTimer;
        }

        public void Tick(float unscaledNow)
        {
            if (!_optedIn)
            {
                return;
            }

            _keeper.Tick(unscaledNow);
        }

        public void OnCallingStateChanged(CallingState state, float unscaledNow)
        {
            if (!_optedIn)
            {
                return;
            }

            _state = state;
            _keeper.OnCallingStateChanged(state, unscaledNow);
            RefreshTimer();
        }

        /// <summary>
        /// Same keeper order as before the opt-in gate: resume notification, release while audio
        /// is suspended, then the call state, then clear the suspension when audio is not suspended.
        /// Drop the microphone service before capture stops. On resume, capture is restored by the
        /// client before this method clears the suspension. Android 14 can kill a process that holds
        /// a microphone foreground service without using the microphone.
        /// </summary>
        public void OnApplicationPause(bool pauseStatus, bool suspendAudio, CallingState state, float unscaledNow)
        {
            if (!_optedIn)
            {
                return;
            }

            if (!pauseStatus)
            {
                _keeper.NotifyApplicationResumed();
            }

            if (suspendAudio)
            {
                _keeper.SetAudioSuspended(true, unscaledNow);
            }

            _state = state;
            _keeper.OnCallingStateChanged(state, unscaledNow);

            if (!suspendAudio)
            {
                _keeper.SetAudioSuspended(false, unscaledNow);
            }

            _paused = pauseStatus;
            _audioSuspended = suspendAudio;
            RefreshTimer();
        }

        public string ConsumeTimerError()
            => _healthTimer == null ? null : _healthTimer.ConsumeError();

        public void Dispose()
        {
            _healthTimer?.Dispose();
            _keeper.Dispose();
        }

        private void RefreshTimer()
        {
            if (_healthTimer == null)
            {
                return;
            }

            var keepAlive = !_audioSuspended && CallMicrophoneBackgroundPolicy.KeepsMicrophoneAlive(_state);
            _healthTimer.SetRun(_paused, keepAlive);
        }

        private readonly bool _optedIn;
        private readonly CallMicrophoneBackgroundKeeper _keeper;
        private readonly CallBackgroundHealthTimer _healthTimer;
        private CallingState _state;
        private bool _paused;
        private bool _audioSuspended;
    }
}
