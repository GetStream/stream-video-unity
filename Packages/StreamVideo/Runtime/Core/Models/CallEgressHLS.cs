using StreamVideo.Core.InternalDTO.Responses;
using StreamVideo.Core.State;
using StreamVideo.Core.State.Caches;

namespace StreamVideo.Core.Models
{
    public sealed class CallEgressHLS : IStateLoadableFrom<EgressHLSResponseInternalDTO, CallEgressHLS>
    {
        internal CallEgressHLS()
        {
        }

        public string PlaylistUrl { get; private set; }

        /// <summary>
        /// HLS broadcast status from the server, for example <c>running</c>. Empty when HLS is stopped.
        /// The playlist URL can still be empty until the first segment is ready.
        /// </summary>
        public string Status { get; private set; }

        void IStateLoadableFrom<EgressHLSResponseInternalDTO, CallEgressHLS>.LoadFromDto(EgressHLSResponseInternalDTO dto, ICache cache)
        {
            PlaylistUrl = dto.PlaylistUrl;
            Status = dto.Status;
        }

        internal void ApplyPlaylistUrl(string playlistUrl)
        {
            if (!string.IsNullOrEmpty(playlistUrl))
            {
                PlaylistUrl = playlistUrl;
            }
        }

        internal void MarkStopped()
        {
            Status = string.Empty;
        }
    }
}