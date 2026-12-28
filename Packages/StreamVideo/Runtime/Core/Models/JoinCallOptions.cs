namespace StreamVideo.Core.Models
{
    /// <summary>
    /// Optional parameters for <see cref="IStreamVideoClient.JoinCallAsync(StreamCallType, string, JoinCallOptions)"/>.
    /// </summary>
    public sealed class JoinCallOptions
    {
        /// <summary>
        /// When <c>true</c>, creates the call on the server if it does not already exist.
        /// Defaults to <c>false</c>.
        /// </summary>
        public bool Create { get; set; }

        /// <summary>
        /// Hint that the local participant is publishing to a large livestream audience.
        /// Default is <c>false</c>, and the join request omits the hint unless this is <c>true</c>.
        /// </summary>
        public bool HintHighScaleLivestreamPublisher { get; set; }
    }
}
