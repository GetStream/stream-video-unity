using Unity.WebRTC;

namespace StreamVideo.Core.StatefulModels.Tracks
{
    /// <summary>
    /// Remote screen-share video track of a call participant. The SDK creates and disposes tracks.
    /// </summary>
    public sealed class StreamScreenShareTrack : BaseStreamVideoTrack
    {
        internal StreamScreenShareTrack(VideoStreamTrack track)
            : base(track)
        {
        }
    }
}
