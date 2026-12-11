using StreamVideo.Core.LowLevelClient;

namespace StreamVideo.Core.Configs
{
    /// <summary>
    /// Configuration for <see cref="IStreamVideoLowLevelClient"/>
    /// </summary>
    public interface IStreamClientConfig
    {
        /// <summary>
        /// What type of logs are being emitted. Available options:
        /// FailureOnly - only errors will be logged. This option is recommended for production
        /// All - all errors will be logged. This can be useful during development
        /// Debug - This included All logs + some additional that can be useful for debugging
        /// Disabled - no logs will be emitted. Not recommended in general - this could be only viable if you're capturing all of the thrown exceptions and handling the logging on your own.
        /// </summary>
        StreamLogLevel LogLevel { get; set; }

        /// <summary>
        /// Audio related configuration
        /// </summary>
        IStreamAudioConfig Audio { get; }
        
        /// <summary>
        /// Video related configuration
        /// </summary>
        IStreamVideoConfig Video { get; }

        /// <summary>
        /// How long, in seconds, the SDK keeps trying to recover a call after the connection is lost, including
        /// time spent offline. When the time runs out, the call is left and <see cref="IStreamVideoClient.CallEnded"/>
        /// is raised. While reconnecting, the time is checked before each attempt, so the call can end up to a few
        /// seconds later. The time restarts once the call is recovered.
        /// 0 or less (default) keeps retrying, and an offline call waits for the network indefinitely.
        /// Independently of this value, the call is left after 10 rejoin attempts within 120 seconds.
        /// </summary>
        float ReconnectTimeoutSeconds { get; set; }
    }
}