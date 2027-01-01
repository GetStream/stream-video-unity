namespace StreamVideo.Core.Configs
{
    /// <summary>
    /// Configuration for audio streaming.
    /// </summary>
    public sealed class StreamAudioConfig
    {
        /// <summary>
        /// Enable RED - Increase audio quality in exchange for higher bandwidth because this makes audio packets larger.
        /// Recommended if users are in areas with lossy network or if audio quality is very important.
        /// Might not be suitable for calls with a large number of participants because of the higher bandwidth overhead.
        /// </summary>
        public bool EnableRed { get; set; }

        /// <summary>
        /// Enable DTX (Discontinuous Transmission) - an Opus Audio Codec extension that encodes silence at a lower bitrate.
        /// This can reduce bandwidth and preserve battery on mobile devices.
        /// Not suitable for music streaming. DTX is optimized for human speech and may disrupt music audio quality.
        /// </summary>
        public bool EnableDtx { get; set; }

        /// <summary>
        /// When true, a mobile player suspends microphone capture and speaker playback while backgrounded.
        /// The microphone enabled state is left unchanged. Default is false, so the SDK does not suspend
        /// capture or playback.
        /// By default, calls continue audio and connection health checks during screen lock. Android
        /// runs a microphone foreground service with a "Call in progress" notification. Setting this
        /// property to true releases the service while paused. Video publishing always pauses on mobile.
        /// To disable background calls for an entire build, set <c>STREAM_VIDEO_DISABLE_BACKGROUND_AUDIO</c>
        /// in Player Settings. This also excludes the SDK's Android foreground service and prevents the
        /// SDK from adding the iOS audio background mode. A disconnected socket reconnects on resume.
        /// </summary>
        public bool SuspendAudioOnBackground { get; set; }

        /// <summary>
        /// When true (default), configures the iOS <c>AVAudioSession</c> with
        /// <c>AVAudioSessionCategoryOptionMixWithOthers</c> so call audio can play concurrently with
        /// media from other apps instead of interrupting or being interrupted by them.
        /// Enabling mixing changes what users hear while other media plays during a call; it does not
        /// publish other apps' audio into the call. Set to <c>false</c> to preserve exclusive call
        /// audio on iOS. Ignored on non-iOS platforms.
        /// Snapshotted when the client is created and applied when a call takes iOS audio ownership.
        /// </summary>
        public bool IosMixWithOthers { get; set; } = true;

        internal StreamAudioConfig Clone()
        {
            return new StreamAudioConfig
            {
                EnableRed = EnableRed,
                EnableDtx = EnableDtx,
                SuspendAudioOnBackground = SuspendAudioOnBackground,
                IosMixWithOthers = IosMixWithOthers,
            };
        }
    }
}