using StreamVideo.Core.State;
using StreamVideo.Core.State.Caches;
using SfuParticipantCount = StreamVideo.v1.Sfu.Models.ParticipantCount;

namespace StreamVideo.Core.Models.Sfu
{
    public sealed class ParticipantCount : IStateLoadableFrom<SfuParticipantCount, ParticipantCount>
    {
        internal ParticipantCount()
        {
        }

        public uint Total { get; private set; }
        public uint Anonymous { get; private set; }
        
        void IStateLoadableFrom<SfuParticipantCount, ParticipantCount>.LoadFromDto(SfuParticipantCount dto, ICache cache)
        {
            Total = dto.Total;
            Anonymous = dto.Anonymous;
        }
    }
}