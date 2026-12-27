using System;
using StreamVideo.Core.Utils;
using StreamVideo.Libs.Logs;
using Unity.WebRTC;

namespace StreamVideo.Core.StatefulModels.Tracks
{
    public delegate void StreamTrackStateChangeHandler(bool isEnabled);
    
    /// <summary>
    /// Used for tracks of remote participants. Tracks are created and disposed by the SDK.
    /// </summary>
    public abstract class BaseStreamTrack : IStreamTrack
    {
        public event StreamTrackStateChangeHandler EnabledChanged;

        internal ILogs Logs { get; set; }

        /// <summary>
        /// Effective enabled state: true only when the publisher has the track enabled
        /// AND the Stream Server (SFU) has not paused it.
        /// </summary>
        public bool IsEnabled => _publisherEnabled && !_serverPaused;

        /// <summary>
        /// Whether the Stream Server (SFU) has paused this inbound track (e.g. due to insufficient bandwidth).
        /// </summary>
        public bool IsPausedByServer => _serverPaused;

        internal bool IsPublisherEnabled => _publisherEnabled;

        internal BaseStreamTrack(MediaStreamTrack track)
        {
            if (track == null)
            {
                throw new ArgumentNullException(nameof(track));
            }

            _publisherEnabled = track.Enabled;
        }

        internal void Dispose() => OnDisposing();
        
        internal virtual void Update()
        {
        }

        internal bool SetPublisherEnabled(bool enabled)
        {
            if (_publisherEnabled == enabled)
            {
                return false;
            }

            var wasEnabled = IsEnabled;
            _publisherEnabled = enabled;
            OnPublisherEnabledChanged(enabled);
            var effectiveChanged = NotifyIfEffectiveStateChanged(wasEnabled);
            
            //StreamTodo: investigate this. In theory we should disable track whenever the remote user disabled it.
            //But there's and edge case where:
            // 1. host enables video device right after JoinCall
            // 2. host is in a call -> disables the camera (this disabled the track on the watcher user) -> leaves the call
            // 3. host enters the call -> the camera is enabled right after JoinCall -> the watcher sees only black frames because track is disabled on his side
            // Investigate missing implementation Context::StopMediaStreamTrack(webrtc::MediaStreamTrackInterface* track)
            
            // InternalTrack.Enabled = enabled;
            return effectiveChanged;
        }

        internal bool SetServerPaused(bool paused)
        {
            if (_serverPaused == paused)
            {
                return false;
            }

            var wasEnabled = IsEnabled;
            _serverPaused = paused;
            OnServerPausedChanged(paused);
            return NotifyIfEffectiveStateChanged(wasEnabled);
        }

        private protected virtual void OnPublisherEnabledChanged(bool enabled)
        {
        }

        private protected virtual void OnServerPausedChanged(bool paused)
        {
        }

        private protected virtual void OnDisposing()
        {
            
        }

        private bool _publisherEnabled;
        private bool _serverPaused;

        private bool NotifyIfEffectiveStateChanged(bool wasEnabled)
        {
            if (IsEnabled != wasEnabled)
            {
                EnabledChanged.SafeInvoke(IsEnabled, Logs);
                return true;
            }

            return false;
        }
    }
}