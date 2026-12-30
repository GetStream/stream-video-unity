namespace StreamVideo.Core
{
    /// <summary>
    /// Configuration for the native WebRTC audio processing module (APM).
    /// </summary>
    public sealed class AudioProcessingConfig
    {
        /// <summary>
        /// Master switch for the native audio processing module. Defaults to <c>true</c>.
        /// </summary>
        public bool Enabled { get; set; } = true;

        /// <summary>
        /// Enables acoustic echo cancellation (AEC). Defaults to <c>true</c>.
        /// </summary>
        public bool EchoCancellationEnabled { get; set; } = true;

        /// <summary>
        /// Enables automatic gain control (AGC). Defaults to <c>true</c>.
        /// </summary>
        public bool AutoGainEnabled { get; set; } = true;

        /// <summary>
        /// Enables background noise suppression (NS). Defaults to <c>true</c>.
        /// </summary>
        public bool NoiseSuppressionEnabled { get; set; } = true;

        /// <summary>
        /// Aggressiveness level for noise suppression when <see cref="NoiseSuppressionEnabled"/> is <c>true</c>.
        /// Defaults to <see cref="NoiseSuppressionLevel.High"/>.
        /// </summary>
        public NoiseSuppressionLevel NoiseSuppressionLevel { get; set; } = NoiseSuppressionLevel.High;
    }
}
