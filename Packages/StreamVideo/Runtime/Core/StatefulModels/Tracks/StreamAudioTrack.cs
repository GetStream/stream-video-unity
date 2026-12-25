using Unity.WebRTC;

namespace StreamVideo.Core.StatefulModels.Tracks
{
    /// <summary>
    /// Remote microphone audio track of a call participant. The SDK creates and disposes tracks.
    /// </summary>
    public sealed class StreamAudioTrack : BaseStreamAudioTrack
    {
        internal StreamAudioTrack(AudioStreamTrack track)
            : base(track)
        {
        }
    }
}
