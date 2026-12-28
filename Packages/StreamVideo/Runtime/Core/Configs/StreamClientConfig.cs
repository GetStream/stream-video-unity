namespace StreamVideo.Core.Configs
{
    /// <summary>
    /// Configuration for <see cref="StreamVideoClient"/>.
    /// The SDK snapshots this configuration when a client is created; mutating it afterward has no effect
    /// on existing clients.
    /// </summary>
    public sealed class StreamClientConfig
    {
        /// <summary>
        /// Returns a fresh default client configuration. Used when no configuration is passed to
        /// <see cref="StreamVideoClient.CreateDefaultClient"/>.
        /// </summary>
        public static StreamClientConfig Default => new StreamClientConfig();

        /// <summary>
        /// Creates a new configuration with default values.
        /// </summary>
        public StreamClientConfig()
        {
            Audio = new StreamAudioConfig();
            Video = new StreamVideoConfig();
        }

        /// <summary>
        /// What type of logs are being emitted. Available options:
        /// FailureOnly - only errors will be logged. This option is recommended for production.
        /// All - all errors and warnings will be logged. This can be useful during development.
        /// Debug - includes All logs plus additional diagnostic logs for debugging.
        /// Disabled - no logs will be emitted.
        /// </summary>
        public StreamLogLevel LogLevel { get; set; } = StreamLogLevel.FailureOnly;

        /// <summary>
        /// Audio related configuration.
        /// </summary>
        public StreamAudioConfig Audio { get; }

        /// <summary>
        /// Video related configuration.
        /// </summary>
        public StreamVideoConfig Video { get; }

        /// <summary>
        /// How long, in seconds, the SDK keeps trying to recover a call after the connection is lost, including
        /// time spent offline. When the time runs out, the call is left and <see cref="IStreamVideoClient.CallLeft"/>
        /// is raised with <see cref="CallLeaveReason.ConnectionFailed"/>. While reconnecting, the time is checked
        /// before each attempt, so the call can end up to a few seconds later. The time restarts once the call is recovered.
        /// 0 or less (default) keeps retrying, and an offline call waits for the network indefinitely.
        /// Independently of this value, the call is left after 10 rejoin attempts within 120 seconds.
        /// </summary>
        public float ReconnectTimeoutSeconds { get; set; }

        internal StreamClientConfig Clone() => new StreamClientConfig(this);

        private StreamClientConfig(StreamClientConfig source)
        {
            LogLevel = source.LogLevel;
            Audio = source.Audio?.Clone() ?? new StreamAudioConfig();
            Video = source.Video?.Clone() ?? new StreamVideoConfig();
            ReconnectTimeoutSeconds = source.ReconnectTimeoutSeconds;
        }
    }
}