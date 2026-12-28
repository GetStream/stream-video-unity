using System;

namespace StreamVideo.Libs.DeviceManagers
{
    // StreamTodo: implement detecting when device list changed so we can be notified about devices being added/removed and not have to query the list periodically.
    internal static class NativeAudioDeviceManager
    {
        internal readonly struct AudioDeviceInfo : IEquatable<AudioDeviceInfo>
        {
            public readonly int Id;
            public readonly string Name;

            public AudioDeviceInfo(int id, string name)
            {
                Id = id;
                Name = name;
            }

            public override string ToString() => $"Audio Device -> ID: {Id}, Name: {Name}";

            public bool Equals(AudioDeviceInfo other)
            {
                return Id == other.Id &&
                       Name == other.Name;
            }

            public override bool Equals(object obj)
            {
                return obj is AudioDeviceInfo other && Equals(other);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = 17;
                    hash = hash * 23 + Id;
                    hash = hash * 23 + (Name != null ? Name.GetHashCode() : 0);
                    return hash;
                }
            }

            public static bool operator ==(AudioDeviceInfo left, AudioDeviceInfo right)
            {
                return left.Equals(right);
            }

            public static bool operator !=(AudioDeviceInfo left, AudioDeviceInfo right)
            {
                return !left.Equals(right);
            }
        }

        /// <summary>
        /// This maps to cases in the `setAudioRoute` Java method in the UnityAudioManagerWrapper java class. (AndroidAudioManagerWrapper.aar file)
        /// </summary>
        internal enum AudioRouting
        {
            Earpiece = 0,
            Speaker = 1,
            Bluetooth = 2,
        }
        
        public static void SetPreferredAudioRoute(AudioRouting audioRoute)
        {
#if UNITY_ANDROID
            AndroidAudioDeviceManager.SetPreferredAudioRoute(audioRoute);
#elif UNITY_IOS
            // StreamTODO: route via AVAudioSession (setPreferredInput / overrideOutputAudioPort).
#else
            UnityEngine.Debug.LogWarning($"{nameof(SetPreferredAudioRoute)} is not supported on this platform: " + UnityEngine.Application.platform);
#endif
        }

        /// <summary>
        /// Applies Speaker (0), Earpiece (1), or Headset (2) on Android and iOS players.
        /// Returns true when native routing state changed. Editor and desktop builds ignore the request.
        /// </summary>
        public static bool ApplyOutputRoute(int route, bool isExplicit = true)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            return AndroidAudioDeviceManager.ApplyOutputRoute(route);
#elif UNITY_IOS && !UNITY_EDITOR
            if (!isExplicit && route == 0)
            {
                StreamVideo.Libs.iOSAudioManagers.IOSAudioManager.ResetOutputRoute();
                return true;
            }

            StreamVideo.Libs.iOSAudioManagers.IOSAudioManager.SetOutputRoute(route);
            return true;
#else
            return false;
#endif
        }

        /// <summary>
        /// Clears SDK route state after an explicit output route selection. Android stops Bluetooth SCO,
        /// clears speakerphone override, and restores normal mode without forcing speakerphone.
        /// iOS restores the default stored Speaker route.
        /// </summary>
        public static void ResetOutputRoute()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            AndroidAudioDeviceManager.ResetOutputRoute();
#elif UNITY_IOS && !UNITY_EDITOR
            StreamVideo.Libs.iOSAudioManagers.IOSAudioManager.ResetOutputRoute();
#endif
        }

        public static bool SupportsEarpieceOutput()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            return AndroidAudioDeviceManager.SupportsEarpieceOutput();
#elif UNITY_IOS && !UNITY_EDITOR
            return StreamVideo.Libs.iOSAudioManagers.IOSAudioManager.SupportsEarpiece();
#else
            return false;
#endif
        }

        public static bool IsHeadsetOutputAttached()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            return AndroidAudioDeviceManager.IsHeadsetOutputAttached();
#elif UNITY_IOS && !UNITY_EDITOR
            return StreamVideo.Libs.iOSAudioManagers.IOSAudioManager.IsHeadsetAttached();
#else
            return false;
#endif
        }

        public static bool IsMediaHeadsetOutputAttached()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            return AndroidAudioDeviceManager.IsMediaHeadsetOutputAttached();
#else
            return IsHeadsetOutputAttached();
#endif
        }

        public static bool IsOutputRouteReady(int route)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            return AndroidAudioDeviceManager.IsOutputRouteReady(route);
#else
            return true;
#endif
        }

        public static bool TryConsumeExternalOutputRouteChange(out int route)
        {
#if UNITY_IOS && !UNITY_EDITOR
            return StreamVideo.Libs.iOSAudioManagers.IOSAudioManager.TryConsumeActiveOutputRouteChange(out route);
#else
            route = 0;
            return false;
#endif
        }

        public static void GetAudioInputDevices(ref AudioDeviceInfo[] result)
        {
#if UNITY_ANDROID
            AndroidAudioDeviceManager.GetAudioInputDevices(ref result);
#elif UNITY_IOS
            IOSAudioDeviceManager.GetAudioInputDevices(ref result);
#else
            UnityEngine.Debug.LogWarning($"{nameof(GetAudioInputDevices)} is not supported on this platform: " + UnityEngine.Application.platform);
#endif
        }
        
        /// <summary>
        /// Gets the current audio route and prints it to Unity console.
        /// </summary>
        public static void GetAudioRoute()
        {
#if UNITY_ANDROID
            AndroidAudioDeviceManager.GetAudioRoute();
#elif UNITY_IOS
            // StreamTODO: query AVAudioSession.currentRoute.
#else
            UnityEngine.Debug.LogWarning($"{nameof(GetAudioRoute)} is not supported on this platform: " + UnityEngine.Application.platform);
#endif
        }
    }
}