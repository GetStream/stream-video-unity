namespace StreamVideo.Core.StatefulModels
{
    /// <summary>
    /// Identifies a kind of media published by a call participant.
    /// </summary>
    public enum ParticipantMediaTrackKind
    {
        /// <summary>
        /// Microphone audio stream.
        /// </summary>
        Audio = 0,

        /// <summary>
        /// Camera video stream.
        /// </summary>
        Video = 1,

        /// <summary>
        /// Screen-share video stream.
        /// </summary>
        ScreenShare = 2,

        /// <summary>
        /// Screen-share audio stream.
        /// </summary>
        ScreenShareAudio = 3,
    }

    /// <summary>
    /// Handles changes to a participant's publisher-side media state.
    /// </summary>
    /// <param name="participant">The participant whose published media state changed.</param>
    /// <param name="trackKind">The kind of published media that changed.</param>
    /// <param name="isEnabled">Whether the participant is currently publishing this media kind.</param>
    public delegate void ParticipantPublishedMediaStateChangedHandler(
        IStreamVideoCallParticipant participant,
        ParticipantMediaTrackKind trackKind,
        bool isEnabled);
}
