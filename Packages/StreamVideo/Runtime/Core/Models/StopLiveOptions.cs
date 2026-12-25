namespace StreamVideo.Core.Models
{
    /// <summary>
    /// Optional flags for <see cref="StatefulModels.IStreamCall.StopLiveAsync(StopLiveOptions)"/>.
    /// A null or default instance matches <see cref="StatefulModels.IStreamCall.StopLiveAsync()"/> and sends no flags.
    /// </summary>
    public sealed class StopLiveOptions
    {
        /// <summary>
        /// Keep HLS broadcasting after the call returns to backstage.
        /// </summary>
        public bool ContinueHls { get; set; }

        /// <summary>
        /// Keep recording after the call returns to backstage.
        /// </summary>
        public bool ContinueRecording { get; set; }

        internal bool HasFlags => ContinueHls || ContinueRecording;
    }
}
