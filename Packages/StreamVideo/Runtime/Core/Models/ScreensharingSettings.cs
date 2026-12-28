using StreamVideo.Core.InternalDTO.Responses;
using StreamVideo.Core.State;
using StreamVideo.Core.State.Caches;

namespace StreamVideo.Core.Models
{
    public sealed class ScreensharingSettings : IStateLoadableFrom<ScreensharingSettingsResponseInternalDTO, ScreensharingSettings>
    {
        internal ScreensharingSettings()
        {
        }

        public bool AccessRequestEnabled { get; private set;}

        public bool Enabled { get; private set;}

        /// <summary>
        /// Server-requested maximum capture size. Null when the call settings omit it.
        /// </summary>
        public TargetResolution TargetResolution { get; private set;}

        void IStateLoadableFrom<ScreensharingSettingsResponseInternalDTO, ScreensharingSettings>.LoadFromDto(ScreensharingSettingsResponseInternalDTO dto, ICache cache)
        {
            AccessRequestEnabled = dto.AccessRequestEnabled;
            Enabled = dto.Enabled;
            TargetResolution = dto.TargetResolution == null
                ? null
                : cache.TryUpdateOrCreateFromDto(TargetResolution, dto.TargetResolution, () => new TargetResolution());
        }
    }
}