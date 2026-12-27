using StreamVideo.Core.InternalDTO.Responses;
using StreamVideo.Core.State;
using StreamVideo.Core.State.Caches;
using StreamVideo.Core.Utils;

namespace StreamVideo.Core.Models
{
    public sealed class VideoSettings : IStateLoadableFrom<VideoSettingsResponseInternalDTO, VideoSettings>
    {
        internal VideoSettings()
        {
        }

        public bool AccessRequestEnabled { get; private set;}

        public bool CameraDefaultOn { get; private set;}

        public VideoSettingsCameraFacing CameraFacing { get; private set;}

        public bool Enabled { get; private set;}

        public TargetResolution TargetResolution { get; private set;}

        void IStateLoadableFrom<VideoSettingsResponseInternalDTO, VideoSettings>.LoadFromDto(VideoSettingsResponseInternalDTO dto, ICache cache)
        {
            AccessRequestEnabled = dto.AccessRequestEnabled;
            CameraDefaultOn = dto.CameraDefaultOn;
            CameraFacing = CameraFacing.TryCreateOrLoadFromDto(dto.CameraFacing);
            Enabled = dto.Enabled;
            TargetResolution = cache.TryUpdateOrCreateFromDto(TargetResolution, dto.TargetResolution, () => new TargetResolution());
        }
    }
}