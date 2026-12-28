using StreamVideo.Core.InternalDTO.Responses;
using StreamVideo.Core.State;
using StreamVideo.Core.State.Caches;

namespace StreamVideo.Core.Models
{
    public sealed class CallSettings : IStateLoadableFrom<CallSettingsResponseInternalDTO, CallSettings>
    {
        internal CallSettings()
        {
        }

        public AudioSettings Audio { get; private set;}

        public BackstageSettings Backstage { get; private set;}

        public BroadcastSettings Broadcasting { get; private set;}

        public GeofenceSettings Geofencing { get; private set;}

        public RecordSettings Recording { get; private set;}

        public RingSettings Ring { get; private set;}

        public ScreensharingSettings Screensharing { get; private set;}

        public TranscriptionSettings Transcription { get; private set;}

        public VideoSettings Video { get; private set;}

        void IStateLoadableFrom<CallSettingsResponseInternalDTO, CallSettings>.LoadFromDto(CallSettingsResponseInternalDTO dto, ICache cache)
        {
            Audio = cache.TryUpdateOrCreateFromDto(Audio, dto.Audio, () => new AudioSettings());
            Backstage = cache.TryUpdateOrCreateFromDto(Backstage, dto.Backstage, () => new BackstageSettings());
            Broadcasting = cache.TryUpdateOrCreateFromDto(Broadcasting, dto.Broadcasting, () => new BroadcastSettings());
            Geofencing = cache.TryUpdateOrCreateFromDto(Geofencing, dto.Geofencing, () => new GeofenceSettings());
            Recording = cache.TryUpdateOrCreateFromDto(Recording, dto.Recording, () => new RecordSettings());
            Ring = cache.TryUpdateOrCreateFromDto(Ring, dto.Ring, () => new RingSettings());
            Screensharing = cache.TryUpdateOrCreateFromDto(Screensharing, dto.Screensharing, () => new ScreensharingSettings());
            Transcription = cache.TryUpdateOrCreateFromDto(Transcription, dto.Transcription, () => new TranscriptionSettings());
            Video = cache.TryUpdateOrCreateFromDto(Video, dto.Video, () => new VideoSettings());
        }
    }
}