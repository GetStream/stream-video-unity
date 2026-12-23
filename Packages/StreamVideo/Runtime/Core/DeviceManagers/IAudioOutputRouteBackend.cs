using System.Collections.Generic;
using StreamVideo.Libs.DeviceManagers;

namespace StreamVideo.Core.DeviceManagers
{
    /// <summary>
    /// Platform apply/query for call output routes. Tests replace this with a fake.
    /// </summary>
    internal interface IAudioOutputRouteBackend
    {
        /// <summary>
        /// Desktop and Editor keep Speaker as the only route and ignore other selections.
        /// </summary>
        bool IsSpeakerOnly { get; }

        bool SupportsEarpiece { get; }

        bool IsHeadsetAttached { get; }

        void Apply(AudioOutputRoute route);

        void Reset();
    }

    internal static class AudioOutputRouteBackendFactory
    {
        public static IAudioOutputRouteBackend CreateDefault()
        {
#if (UNITY_ANDROID || UNITY_IOS) && !UNITY_EDITOR
            return new NativeAudioOutputRouteBackend();
#else
            return SpeakerOnlyAudioOutputRouteBackend.Instance;
#endif
        }
    }

    internal sealed class SpeakerOnlyAudioOutputRouteBackend : IAudioOutputRouteBackend
    {
        public static readonly SpeakerOnlyAudioOutputRouteBackend Instance = new SpeakerOnlyAudioOutputRouteBackend();

        public bool IsSpeakerOnly => true;

        public bool SupportsEarpiece => false;

        public bool IsHeadsetAttached => false;

        public void Apply(AudioOutputRoute route)
        {
        }

        public void Reset()
        {
        }
    }

    internal sealed class NativeAudioOutputRouteBackend : IAudioOutputRouteBackend
    {
        public bool IsSpeakerOnly => false;

        public bool SupportsEarpiece => NativeAudioDeviceManager.SupportsEarpieceOutput();

        public bool IsHeadsetAttached => NativeAudioDeviceManager.IsHeadsetOutputAttached();

        public void Apply(AudioOutputRoute route)
            => NativeAudioDeviceManager.ApplyOutputRoute((int)route);

        public void Reset()
            => NativeAudioDeviceManager.ApplyOutputRoute((int)AudioOutputRoute.Speaker);
    }

    internal static class AudioOutputRouteAvailability
    {
        public static List<AudioOutputRoute> BuildAvailableRoutes(IAudioOutputRouteBackend backend)
        {
            var routes = new List<AudioOutputRoute> { AudioOutputRoute.Speaker };
            if (backend.SupportsEarpiece)
            {
                routes.Add(AudioOutputRoute.Earpiece);
            }

            if (backend.IsHeadsetAttached)
            {
                routes.Add(AudioOutputRoute.Headset);
            }

            return routes;
        }
    }
}
