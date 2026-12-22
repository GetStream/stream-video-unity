namespace StreamVideo.Core.Models
{
    /// <summary>
    /// Optional join flags. A null or default instance matches the existing join overloads.
    /// </summary>
    public sealed class JoinCallOptions
    {
        /// <summary>
        /// Hint that the local participant is publishing to a large livestream audience.
        /// Default is false, and the join request omits the hint unless this is true.
        /// </summary>
        public bool HintHighScaleLivestreamPublisher { get; set; }
    }
}
