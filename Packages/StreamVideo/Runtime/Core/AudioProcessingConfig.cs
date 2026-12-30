namespace StreamVideo.Core
{
    /// <summary>
    /// Internal configuration snapshot for the native WebRTC audio processing module (APM).
    /// Read the active native state via <see cref="IInternalStreamVideoClient.GetAudioProcessingConfig"/>,
    /// mutate only the target field(s), and apply via <see cref="IInternalStreamVideoClient.SetAudioProcessingConfig"/>.
    /// </summary>
    internal sealed class AudioProcessingConfig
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

        internal AudioProcessingConfig Clone()
        {
            return new AudioProcessingConfig
            {
                Enabled = Enabled,
                EchoCancellationEnabled = EchoCancellationEnabled,
                AutoGainEnabled = AutoGainEnabled,
                NoiseSuppressionEnabled = NoiseSuppressionEnabled,
                NoiseSuppressionLevel = NoiseSuppressionLevel,
            };
        }
    }
}
