namespace StreamVideo.Core.Configs
{
    /// <summary>
    /// Configuration for video streaming.
    /// </summary>
    public sealed class StreamVideoConfig
    {
        public VideoResolution DefaultParticipantVideoResolution { get; set; } = VideoResolution.Res_1080p;

        internal StreamVideoConfig Clone()
        {
            return new StreamVideoConfig
            {
                DefaultParticipantVideoResolution = DefaultParticipantVideoResolution,
            };
        }
    }
}