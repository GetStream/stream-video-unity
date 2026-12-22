namespace StreamVideo.Core.Models
{
    /// <summary>
    /// Optional flags for <see cref="StatefulModels.IStreamCall.GoLiveAsync(GoLiveOptions)"/>.
    /// A null or default instance matches <see cref="StatefulModels.IStreamCall.GoLiveAsync()"/> and sends no flags.
    /// </summary>
    public sealed class GoLiveOptions
    {
        /// <summary>
        /// Start HLS broadcast when going live, if the call type allows it.
        /// </summary>
        public bool StartHls { get; set; }

        /// <summary>
        /// Start recording when going live, if the call type allows it.
        /// </summary>
        public bool StartRecording { get; set; }

        internal bool HasFlags => StartHls || StartRecording;
    }
}
