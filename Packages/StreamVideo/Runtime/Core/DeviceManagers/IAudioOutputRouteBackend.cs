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

        bool IsMediaHeadsetAttached { get; }

        bool Apply(AudioOutputRoute route, bool isExplicit = true);

        bool IsRouteReady(AudioOutputRoute route);

        bool TryConsumeExternalRouteChange(out AudioOutputRoute activeRoute);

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

        public bool IsMediaHeadsetAttached => false;

        public bool Apply(AudioOutputRoute route, bool isExplicit = true) => false;

        public bool IsRouteReady(AudioOutputRoute route) => true;

        public bool TryConsumeExternalRouteChange(out AudioOutputRoute activeRoute)
        {
            activeRoute = AudioOutputRoute.Speaker;
            return false;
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

        public bool IsMediaHeadsetAttached => NativeAudioDeviceManager.IsMediaHeadsetOutputAttached();

        public bool Apply(AudioOutputRoute route, bool isExplicit = true)
            => NativeAudioDeviceManager.ApplyOutputRoute((int)route, isExplicit);

        public bool IsRouteReady(AudioOutputRoute route)
            => NativeAudioDeviceManager.IsOutputRouteReady((int)route);

        public bool TryConsumeExternalRouteChange(out AudioOutputRoute activeRoute)
        {
            if (NativeAudioDeviceManager.TryConsumeExternalOutputRouteChange(out var route)
                && System.Enum.IsDefined(typeof(AudioOutputRoute), route))
            {
                activeRoute = (AudioOutputRoute)route;
                return true;
            }

            activeRoute = AudioOutputRoute.Speaker;
            return false;
        }

        public void Reset()
            => NativeAudioDeviceManager.ResetOutputRoute();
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
