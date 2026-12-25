using Unity.WebRTC;

namespace StreamVideo.Core.StatefulModels.Tracks
{
    /// <summary>
    /// Remote camera video track of a call participant. The SDK creates and disposes tracks.
    /// </summary>
    public sealed class StreamVideoTrack : BaseStreamVideoTrack
    {
        internal StreamVideoTrack(VideoStreamTrack track)
            : base(track)
        {
        }
    }
}
