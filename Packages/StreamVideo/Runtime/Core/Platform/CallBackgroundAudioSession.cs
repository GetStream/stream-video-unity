using System;
using StreamVideo.Core.LowLevelClient;

namespace StreamVideo.Core.Platform
{
    /// <summary>
    /// Coordinates the microphone foreground service and the pause health timer.
    /// </summary>
    internal sealed class CallBackgroundAudioSession : IDisposable
    {
        public CallBackgroundAudioSession(
            bool backgroundAudioEnabled,
            CallMicrophoneBackgroundKeeper keeper,
            CallBackgroundHealthTimer healthTimer)
        {
            Enabled = backgroundAudioEnabled;
            _keeper = keeper ?? throw new ArgumentNullException(nameof(keeper));
            _healthTimer = healthTimer;
        }

        internal bool Enabled { get; }

        internal bool KeepsAudioAlive => Enabled && !_audioSuspended
            && CallMicrophoneBackgroundPolicy.KeepsMicrophoneAlive(_state);

        public void Tick(float unscaledNow)
        {
            if (!Enabled)
            {
                return;
            }

            _keeper.Tick(unscaledNow);
        }

        public void OnCallingStateChanged(CallingState state, float unscaledNow)
        {
            if (!Enabled)
            {
                return;
            }

            _state = state;
            _keeper.OnCallingStateChanged(state, unscaledNow);
            RefreshTimer();
        }

        /// <summary>
        /// Runs before the client changes capture. Releases the service when audio is about to be
        /// suspended. Does not clear a suspension: Android 14 can kill a process that holds a
        /// microphone foreground service while the microphone is not in use, so the service stays
        /// down until <see cref="OnApplicationPauseAfterCapture"/>.
        /// </summary>
        public void OnApplicationPauseBeforeCapture(bool pauseStatus, bool suspendAudio, CallingState state, float unscaledNow)
        {
            if (!Enabled)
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
                _audioSuspended = true;
            }

            _state = state;
            _paused = pauseStatus;
            _keeper.OnCallingStateChanged(state, unscaledNow);
        }

        /// <summary>
        /// Runs after the client has applied the pause to capture and playback. Clearing the
        /// suspension here is what allows the service to start again on resume.
        /// </summary>
        public void OnApplicationPauseAfterCapture(bool suspendAudio, float unscaledNow)
        {
            if (!Enabled)
            {
                return;
            }

            if (!suspendAudio)
            {
                _keeper.SetAudioSuspended(false, unscaledNow);
            }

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

            _healthTimer.SetRun(_paused, KeepsAudioAlive);
        }

        private readonly CallMicrophoneBackgroundKeeper _keeper;
        private readonly CallBackgroundHealthTimer _healthTimer;
        private CallingState _state;
        private bool _paused;
        private bool _audioSuspended;
    }
}
