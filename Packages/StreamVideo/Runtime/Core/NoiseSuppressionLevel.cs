namespace StreamVideo.Core
{
    /// <summary>
    /// Internal aggressiveness level for WebRTC native audio noise suppression.
    /// Numeric values match the native WebRTC audio processing module mapping (0..3).
    /// </summary>
    internal enum NoiseSuppressionLevel
    {
        Low = 0,
        Moderate = 1,
        High = 2,
        VeryHigh = 3,
    }
}
