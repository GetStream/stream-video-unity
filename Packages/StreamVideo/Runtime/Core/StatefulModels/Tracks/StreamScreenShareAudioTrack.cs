using Unity.WebRTC;

namespace StreamVideo.Core.StatefulModels.Tracks
{
    /// <summary>
    /// Remote screen-share audio track of a call participant. The SDK creates and disposes tracks.
    /// </summary>
    public sealed class StreamScreenShareAudioTrack : BaseStreamAudioTrack
    {
        internal StreamScreenShareAudioTrack(AudioStreamTrack track)
            : base(track)
        {
        }
    }
}
