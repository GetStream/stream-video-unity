namespace StreamVideo.Core
{
    /// <summary>
    /// Optional settings for <see cref="StatefulModels.IStreamCall.StartScreenShareAsync"/>.
    /// </summary>
    public sealed class ScreenShareOptions
    {
        /// <summary>
        /// When true, mix platform share audio into the existing microphone track where the
        /// platform can capture it. Default is false. Unity does not publish a separate
        /// screenshare-audio track. If the microphone is muted, share audio is not sent and
        /// <see cref="StatefulModels.IStreamVideoCallParticipant.IsAudioEnabled"/> stays false.
        /// </summary>
        public bool IncludeAudio { get; set; }
    }
}
