using System.Collections.Generic;
using StreamVideo.Core.InternalDTO.Responses;
using StreamVideo.Core.State;
using StreamVideo.Core.State.Caches;

namespace StreamVideo.Core.Models
{
    public sealed class CallEgress : IStateLoadableFrom<EgressResponseInternalDTO, CallEgress>
    {
        internal CallEgress()
        {
        }

        public bool Broadcasting { get; private set; }

        public CallEgressHLS Hls { get; private set; }

        public IReadOnlyList<CallEgressRTMP> Rtmps => rtmps;

        void IStateLoadableFrom<EgressResponseInternalDTO, CallEgress>.LoadFromDto(EgressResponseInternalDTO dto,
            ICache cache)
        {
            Broadcasting = dto.Broadcasting;
            Hls = cache.TryUpdateOrCreateFromDto(Hls, dto.Hls, () => new CallEgressHLS());
            rtmps.TryReplaceFromDtoCollection(dto.Rtmps, cache, () => new CallEgressRTMP());
        }

        internal void ApplyHlsPlaylistUrl(string playlistUrl)
        {
            if (Hls == null)
            {
                Hls = new CallEgressHLS();
            }

            Hls.ApplyPlaylistUrl(playlistUrl);
            if (!string.IsNullOrEmpty(playlistUrl))
            {
                Broadcasting = true;
            }
        }

        internal void MarkHlsBroadcastStopped()
        {
            Broadcasting = false;
            Hls?.MarkStopped();
        }

        private readonly List<CallEgressRTMP> rtmps = new List<CallEgressRTMP>();
    }
}