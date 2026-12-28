using StreamVideo.Core.InternalDTO.Responses;
using StreamVideo.Core.State;
using StreamVideo.Core.State.Caches;

namespace StreamVideo.Core.Models
{
    public sealed class BackstageSettings : IStateLoadableFrom<BackstageSettingsResponseInternalDTO, BackstageSettings>
    {
        internal BackstageSettings()
        {
        }

        public bool Enabled { get; private set;}

        /// <summary>
        /// Seconds before <c>StartsAt</c> when viewers may join a backstage call.
        /// Zero means viewers cannot join until the call goes live, unless they have join-backstage.
        /// </summary>
        public int JoinAheadTimeSeconds { get; private set; }

        void IStateLoadableFrom<BackstageSettingsResponseInternalDTO, BackstageSettings>.LoadFromDto(BackstageSettingsResponseInternalDTO dto, ICache cache)
        {
            Enabled = dto.Enabled;
            JoinAheadTimeSeconds = dto.JoinAheadTimeSeconds;
        }
    }
}