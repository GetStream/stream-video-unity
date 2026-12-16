namespace StreamVideo.Core.Configs
{
    /// <summary>
    /// Configuration for audio streaming
    /// </summary>
    public interface IStreamAudioConfig
    {
        /// <summary>
        /// Enable RED - Increase audio quality in exchange for higher bandwidth because this makes audio packets larger.
        ///
        /// Recommended if users are in areas with lossy network or if audio quality is very important.
        /// Might not be suitable for calls with large number of participants because of the higher bandwidth overhead.
        /// </summary>
        /// <remarks>
        /// https://bloggeek.me/webrtc-media-resilience/#h-red-redundancy-encoding
        /// </remarks>
        public bool EnableRed { get; set; }
        
        /// <summary>
        /// Enable DTX (Discontinuous Transmission) - an Opus Audio Codec extension that will encode silence at lower bitrate.
        /// This can reduce bandwidth and preserve battery on mobile devices.
        ///
        /// Might be a good choice for conferences where participants are not speaking simultaneously.
        /// Not suitable for music streaming. DTX is optimized for human speech and may disrupt music audio quality.
        /// </summary>
        public bool EnableDtx { get; set; }

        /// <summary>
        /// When true, a mobile player suspends microphone capture and speaker playback while backgrounded.
        /// The microphone enabled state is left unchanged. Default is false, so the SDK does not suspend
        /// capture or playback.
        /// Keeping the call alive in the background is separate and off unless the Android and iOS players
        /// define <c>STREAM_VIDEO_BACKGROUND_AUDIO</c> (Tools/Stream/Toggle STREAM_VIDEO_BACKGROUND_AUDIO
        /// compiler flag). With that define, and with this flag left false, Android starts a microphone
        /// foreground service and shows a "Call in progress" notification, and iOS builds add the audio
        /// background mode. This flag still wins: while it suspends audio, the service is released.
        /// Video publishing pauses on mobile whether or not the define is set. Without the define the
        /// service is not started and iOS builds do not add the background mode. The iOS postprocessor
        /// reads the iOS Player Settings scripting defines. A define passed only through
        /// BuildPlayerOptions.extraScriptingDefines does not change the plist. A socket that dies while
        /// paused reconnects when the player resumes. Background camera video, and rejoining while the
        /// player is still paused, are not supported. The define does not keep the process alive after it
        /// has been killed.
        /// </summary>
        public bool SuspendAudioOnBackground { get; set; }
    }
}