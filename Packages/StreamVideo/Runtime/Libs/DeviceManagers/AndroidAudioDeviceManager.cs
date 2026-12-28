using System;
using System.Collections.Generic;
using Libs.DeviceManagers;
using UnityEngine;

namespace StreamVideo.Libs.DeviceManagers
{
    /// <summary>
    /// Wrapper for Java native class that provides access to Android's AudioManager
    /// </summary>
    /// <remarks>
    /// This outputs Android's physical devices. This is not the same as Unity's Microphone devices because Unity exposes multiple recording profiles: audio input, camcorder input, voice recognition input
    /// These profiles point to the same physical device. StreamTODO: consider exposing these profiles as well. For starter, user could select if recording should be optimized for voice or not.
    /// </remarks>
    internal static class AndroidAudioDeviceManager
    {
        /// <summary>
        /// When calling <see cref="GetAudioInputDevices"/>, the returned devices Ids represent audio routing options.
        /// </summary>
        /// <param name="audioRoute"></param>
        public static void SetPreferredAudioRoute(NativeAudioDeviceManager.AudioRouting audioRoute)
        {
            CallStatic("setAudioRoute", (int)audioRoute);
        }
        
        /// <summary>
        /// Applies Speaker (0), Earpiece (1), or Headset (2) through <c>android.media.AudioManager</c>.
        /// Uses <c>setCommunicationDevice</c> on Android 12+ (API 31+) with fallback to legacy
        /// <c>setSpeakerphoneOn</c> / <c>startBluetoothSco</c> on API 23-30 or OEM failure.
        /// Returns true when <c>AudioManager</c> routing state changed.
        /// Does not change microphone enumeration.
        /// </summary>
        public static bool ApplyOutputRoute(int route)
        {
            if (route != OutputRouteSpeaker && route != OutputRouteEarpiece && route != OutputRouteHeadset)
            {
                Debug.LogError("[AndroidAudioDeviceManager] Unknown output route: " + route);
                return false;
            }

            try
            {
                using (var audioManager = GetAudioManager())
                {
                    if (audioManager == null)
                    {
                        Debug.LogError("[AndroidAudioDeviceManager] AudioManager is unavailable.");
                        return false;
                    }

                    if (GetSdkInt() >= ApiLevelCommunicationDevice
                        && TryApplyCommunicationDeviceRoute(audioManager, route, out var modernRouteChanged))
                    {
                        return modernRouteChanged;
                    }

                    return ApplyLegacyOutputRoute(audioManager, route);
                }
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                return false;
            }
        }

        /// <summary>
        /// Returns true when Android's <c>AudioManager</c> reports the requested output route as active.
        /// Used to avoid restarting native Oboe streams mid-transition while Bluetooth SCO is still negotiating.
        /// </summary>
        public static bool IsOutputRouteReady(int route)
        {
            try
            {
                using (var audioManager = GetAudioManager())
                {
                    if (audioManager == null)
                    {
                        return true;
                    }

                    if (GetSdkInt() >= ApiLevelCommunicationDevice
                        && TryCheckCommunicationDeviceReady(audioManager, route, out var isReady))
                    {
                        return isReady;
                    }

                    var mode = audioManager.Call<int>("getMode");
                    var speakerphoneOn = audioManager.Call<bool>("isSpeakerphoneOn");
                    var bluetoothScoOn = audioManager.Call<bool>("isBluetoothScoOn");

                    switch (route)
                    {
                        case OutputRouteSpeaker:
                            return speakerphoneOn && !bluetoothScoOn;
                        case OutputRouteEarpiece:
                            return mode == ModeInCommunication && !speakerphoneOn && !bluetoothScoOn;
                        case OutputRouteHeadset:
                            var headset = QueryHeadsetKind(audioManager);
                            if (headset == HeadsetKind.Bluetooth)
                            {
                                return mode == ModeInCommunication && bluetoothScoOn;
                            }

                            return mode == ModeInCommunication && !speakerphoneOn && !bluetoothScoOn;
                        default:
                            return true;
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                return true;
            }
        }

        /// <summary>
        /// Clears communication device, Bluetooth SCO, speakerphone override, and communication mode
        /// without forcing the loudspeaker on.
        /// </summary>
        public static void ResetOutputRoute()
        {
            try
            {
                using (var audioManager = GetAudioManager())
                {
                    if (audioManager == null)
                    {
                        return;
                    }

                    if (GetSdkInt() >= ApiLevelCommunicationDevice)
                    {
                        TryClearCommunicationDevice(audioManager);
                    }

                    StopBluetoothSco(audioManager);
                    audioManager.Call("setSpeakerphoneOn", false);
                    audioManager.Call("setMode", ModeNormal);
                }
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }
        }

        public static bool SupportsEarpieceOutput()
        {
            try
            {
                using (var audioManager = GetAudioManager())
                {
                    if (audioManager == null)
                    {
                        return true;
                    }

                    if (!TryGetOutputDeviceTypes(audioManager, out var types))
                    {
                        return true;
                    }

                    return types.Contains(TypeBuiltinEarpiece);
                }
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                return true;
            }
        }

        public static bool IsHeadsetOutputAttached()
        {
            try
            {
                using (var audioManager = GetAudioManager())
                {
                    if (audioManager == null)
                    {
                        return false;
                    }

                    if (GetSdkInt() >= ApiLevelCommunicationDevice
                        && TryHasCommunicationHeadsetDevice(audioManager, out var hasCommunicationHeadset))
                    {
                        return hasCommunicationHeadset;
                    }

                    return QueryHeadsetKind(audioManager) != HeadsetKind.None;
                }
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                return false;
            }
        }

        /// <summary>
        /// Returns true when an external media playback device (wired/USB headset or headphones,
        /// Bluetooth A2DP, BLE audio, or hearing aid) is attached. Excludes HFP SCO so dual-profile
        /// Bluetooth headsets track the actual A2DP media route transition.
        /// </summary>
        public static bool IsMediaHeadsetOutputAttached()
        {
            try
            {
                using (var audioManager = GetAudioManager())
                {
                    if (audioManager == null || !TryGetOutputDeviceTypes(audioManager, out var types))
                    {
                        return false;
                    }

                    foreach (var type in types)
                    {
                        if (IsWiredOrUsbDeviceType(type)
                            || type == TypeBluetoothA2dp
                            || type == TypeBleHeadset
                            || type == TypeBleSpeaker
                            || type == TypeHearingAid)
                        {
                            return true;
                        }
                    }

                    return false;
                }
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                return false;
            }
        }

        /// <summary>
        /// Gets the current audio route and prints it to Unity console.
        /// </summary>
        public static void GetAudioRoute()
        {
            var routeId = CallStatic<int>("getAudioRoute");
            var routeName = GetRouteName(routeId);
            //Debug.Log($"[AndroidAudioDeviceManager] Current audio route: {routeName} (ID: {routeId})");
        }
        
        private static string GetRouteName(int routeId)
        {
            switch (routeId)
            {
                case 0: return "Earpiece";
                case 1: return "Speaker";
                case 2: return "Bluetooth";
                case 3: return "Wired Headset";
                case 4: return "USB Headset";
                default: return $"Unknown ({routeId})";
            }
        }
        
        /// <summary>
        /// For Android, the devices represent available audio routing options instead of physical devices.
        /// </summary>
        /// <param name="result"></param>
        public static void GetAudioInputDevices(ref NativeAudioDeviceManager.AudioDeviceInfo[] result)
            => GetAudioInputDevices(ref result, ref _audioInputDevicesBuffer);
        
        private static void GetAudioInputDevices(ref NativeAudioDeviceManager.AudioDeviceInfo[] result,
            ref string[] internalBuffer)
        {
            AudioDeviceManagerHelper.ClearBuffer(ref internalBuffer);
            AudioDeviceManagerHelper.ClearBuffer(ref result);
        
            var javaArray = CallStatic<AndroidJavaObject>("getAvailableAudioInputDevices");
        
            AndroidJavaArrayToStringArray(javaArray, ref internalBuffer);
        
            var index = 0;
            foreach (var entry in internalBuffer)
            {
                if (entry == null || !ParseDeviceString(entry, out var deviceInfo))
                {
                    continue;
                }
        
                result[index++] = deviceInfo;
            }
        }

        // Java class name with full namespace. This file needs to be included in the .aar file
        private const string AndroidAudioWrapperJavaClassFullPath
            = "io.getstream.unityaudiomanagerwrapper.UnityAudioManagerWrapper";

        private static string[] _audioInputDevicesBuffer = new string[128];

        private static void AndroidJavaArrayToStringArray(AndroidJavaObject javaArray, ref string[] result)
        {
            var arrayPtr = javaArray.GetRawObject();
            var length = AndroidJNI.GetArrayLength(arrayPtr);

            if (result == null || result.Length < length)
            {
                result = new string[AudioDeviceManagerHelper.FindClosestPowerOfTwo(length)];
            }

            for (var i = 0; i < length; i++)
            {
                // Creates local reference to Java object
                var element = AndroidJNI.GetObjectArrayElement(arrayPtr, i);
                result[i] = AndroidJNI.GetStringUTFChars(element);

                // Deletes local reference to avoid memory leaks
                AndroidJNI.DeleteLocalRef(element);
            }
        }

        private static bool ParseDeviceString(string deviceString, out NativeAudioDeviceManager.AudioDeviceInfo audioDeviceInfo)
        {
            var parts = deviceString.Split('|');
            if (parts.Length < 2)
            {
                Debug.LogError("Invalid device string format: " + deviceString);
                audioDeviceInfo = default;
                return false;
            }

            var id = int.Parse(parts[0]);
            var name = parts[1];

            audioDeviceInfo = new NativeAudioDeviceManager.AudioDeviceInfo(
                id,
                name
            );

            return true;
        }

        private const int OutputRouteSpeaker = 0;
        private const int OutputRouteEarpiece = 1;
        private const int OutputRouteHeadset = 2;
        private const int ApiLevelCommunicationDevice = 31;
        private const int GetDevicesOutputs = 2;
        private const int TypeBuiltinEarpiece = 1;
        private const int TypeBuiltinSpeaker = 2;
        private const int TypeWiredHeadset = 3;
        private const int TypeWiredHeadphones = 4;
        private const int TypeBluetoothSco = 7;
        private const int TypeBluetoothA2dp = 8;
        private const int TypeUsbDevice = 11;
        private const int TypeUsbAccessory = 12;
        private const int TypeUsbHeadset = 22;
        private const int TypeHearingAid = 23;
        private const int TypeBleHeadset = 26;
        private const int TypeBleSpeaker = 27;
        private const int ModeNormal = 0;
        private const int ModeInCommunication = 3;

        private static int _cachedSdkInt = -1;

        private enum HeadsetKind
        {
            None,
            WiredOrUsb,
            Bluetooth
        }

        private static int GetSdkInt()
        {
            if (_cachedSdkInt >= 0)
            {
                return _cachedSdkInt;
            }

            try
            {
                using (var versionClass = new AndroidJavaClass("android.os.Build$VERSION"))
                {
                    _cachedSdkInt = versionClass.GetStatic<int>("SDK_INT");
                }
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                _cachedSdkInt = 0;
            }

            return _cachedSdkInt;
        }

        private static bool ApplyLegacyOutputRoute(AndroidJavaObject audioManager, int route)
        {
            var currentMode = audioManager.Call<int>("getMode");
            var currentSpeakerphoneOn = audioManager.Call<bool>("isSpeakerphoneOn");
            var currentBluetoothScoOn = audioManager.Call<bool>("isBluetoothScoOn");

            var headset = QueryHeadsetKind(audioManager);
            int targetMode;
            bool targetSpeakerphoneOn;
            bool targetBluetoothScoOn;
            switch (route)
            {
                case OutputRouteSpeaker:
                    targetMode = ModeNormal;
                    targetSpeakerphoneOn = true;
                    targetBluetoothScoOn = false;
                    break;
                case OutputRouteEarpiece:
                    targetMode = ModeInCommunication;
                    targetSpeakerphoneOn = false;
                    targetBluetoothScoOn = false;
                    break;
                case OutputRouteHeadset:
                    targetMode = ModeInCommunication;
                    targetSpeakerphoneOn = false;
                    targetBluetoothScoOn = headset == HeadsetKind.Bluetooth;
                    break;
                default:
                    return false;
            }

            if (currentMode == targetMode
                && currentSpeakerphoneOn == targetSpeakerphoneOn
                && currentBluetoothScoOn == targetBluetoothScoOn)
            {
                return false;
            }

            switch (route)
            {
                case OutputRouteSpeaker:
                    StopBluetoothSco(audioManager);
                    audioManager.Call("setMode", ModeNormal);
                    audioManager.Call("setSpeakerphoneOn", true);
                    break;
                case OutputRouteEarpiece:
                    StopBluetoothSco(audioManager);
                    audioManager.Call("setSpeakerphoneOn", false);
                    audioManager.Call("setMode", ModeInCommunication);
                    break;
                case OutputRouteHeadset:
                    audioManager.Call("setSpeakerphoneOn", false);
                    if (targetBluetoothScoOn)
                    {
                        audioManager.Call("setMode", ModeInCommunication);
                        StartBluetoothSco(audioManager);
                    }
                    else
                    {
                        StopBluetoothSco(audioManager);
                        audioManager.Call("setMode", ModeInCommunication);
                    }
                    break;
            }

            return true;
        }

        private static bool TryApplyCommunicationDeviceRoute(
            AndroidJavaObject audioManager, int route, out bool routeChanged)
        {
            routeChanged = false;
            AndroidJavaObject targetDevice = null;
            try
            {
                targetDevice = FindPreferredCommunicationDevice(audioManager, route);
                if (targetDevice == null)
                {
                    return false;
                }

                var targetId = targetDevice.Call<int>("getId");
                var currentMode = audioManager.Call<int>("getMode");
                var alreadySelected = false;

                using (var currentDevice = audioManager.Call<AndroidJavaObject>("getCommunicationDevice"))
                {
                    if (currentDevice != null && currentDevice.GetRawObject() != IntPtr.Zero)
                    {
                        alreadySelected = currentMode == ModeInCommunication
                                          && currentDevice.Call<int>("getId") == targetId;
                    }
                }

                if (alreadySelected)
                {
                    routeChanged = false;
                    return true;
                }

                // setCommunicationDevice requires MODE_IN_COMMUNICATION to route call streams.
                if (currentMode != ModeInCommunication)
                {
                    audioManager.Call("setMode", ModeInCommunication);
                }

                var applied = audioManager.Call<bool>("setCommunicationDevice", targetDevice);
                if (!applied)
                {
                    return false;
                }

                routeChanged = true;
                return true;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[AndroidAudioDeviceManager] setCommunicationDevice failed, falling back to legacy routing: " + e.Message);
                return false;
            }
            finally
            {
                targetDevice?.Dispose();
            }
        }

        private static bool TryCheckCommunicationDeviceReady(
            AndroidJavaObject audioManager, int route, out bool isReady)
        {
            isReady = false;
            try
            {
                using (var currentDevice = audioManager.Call<AndroidJavaObject>("getCommunicationDevice"))
                {
                    if (currentDevice == null || currentDevice.GetRawObject() == IntPtr.Zero)
                    {
                        return false;
                    }

                    var mode = audioManager.Call<int>("getMode");
                    if (mode != ModeInCommunication)
                    {
                        isReady = false;
                        return true;
                    }

                    var deviceType = currentDevice.Call<int>("getType");
                    switch (route)
                    {
                        case OutputRouteSpeaker:
                            isReady = deviceType == TypeBuiltinSpeaker;
                            return true;
                        case OutputRouteEarpiece:
                            isReady = deviceType == TypeBuiltinEarpiece;
                            return true;
                        case OutputRouteHeadset:
                            if (IsWiredOrUsbDeviceType(deviceType))
                            {
                                isReady = true;
                                return true;
                            }

                            if (deviceType == TypeBluetoothSco)
                            {
                                // On Android 12+, getCommunicationDevice() can report BT_SCO before HFP SCO audio
                                // finishes negotiating (~700-1000 ms). Wait for isBluetoothScoOn() as well.
                                isReady = audioManager.Call<bool>("isBluetoothScoOn");
                                return true;
                            }

                            if (deviceType == TypeBleHeadset || deviceType == TypeHearingAid)
                            {
                                isReady = true;
                                return true;
                            }

                            isReady = false;
                            return true;
                        default:
                            isReady = true;
                            return true;
                    }
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool TryHasCommunicationHeadsetDevice(AndroidJavaObject audioManager, out bool hasHeadset)
        {
            hasHeadset = false;
            try
            {
                using (var deviceList = audioManager.Call<AndroidJavaObject>("getAvailableCommunicationDevices"))
                {
                    if (deviceList == null || deviceList.GetRawObject() == IntPtr.Zero)
                    {
                        return false;
                    }

                    var count = deviceList.Call<int>("size");
                    for (var i = 0; i < count; i++)
                    {
                        using (var candidate = deviceList.Call<AndroidJavaObject>("get", i))
                        {
                            if (candidate == null || candidate.GetRawObject() == IntPtr.Zero)
                            {
                                continue;
                            }

                            if (GetCommunicationDevicePriority(OutputRouteHeadset, candidate.Call<int>("getType")) < int.MaxValue)
                            {
                                hasHeadset = true;
                                return true;
                            }
                        }
                    }

                    return true;
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static AndroidJavaObject FindPreferredCommunicationDevice(AndroidJavaObject audioManager, int route)
        {
            using (var deviceList = audioManager.Call<AndroidJavaObject>("getAvailableCommunicationDevices"))
            {
                if (deviceList == null || deviceList.GetRawObject() == IntPtr.Zero)
                {
                    return null;
                }

                var count = deviceList.Call<int>("size");
                AndroidJavaObject bestDevice = null;
                var bestPriority = int.MaxValue;

                for (var i = 0; i < count; i++)
                {
                    var candidate = deviceList.Call<AndroidJavaObject>("get", i);
                    if (candidate == null || candidate.GetRawObject() == IntPtr.Zero)
                    {
                        candidate?.Dispose();
                        continue;
                    }

                    var priority = GetCommunicationDevicePriority(route, candidate.Call<int>("getType"));
                    if (priority < bestPriority)
                    {
                        bestDevice?.Dispose();
                        bestDevice = candidate;
                        bestPriority = priority;
                    }
                    else
                    {
                        candidate.Dispose();
                    }
                }

                return bestDevice;
            }
        }

        private static int GetCommunicationDevicePriority(int route, int deviceType)
        {
            switch (route)
            {
                case OutputRouteSpeaker:
                    return deviceType == TypeBuiltinSpeaker ? 0 : int.MaxValue;
                case OutputRouteEarpiece:
                    return deviceType == TypeBuiltinEarpiece ? 0 : int.MaxValue;
                case OutputRouteHeadset:
                    if (IsWiredOrUsbDeviceType(deviceType))
                    {
                        return 0;
                    }

                    if (deviceType == TypeBluetoothSco)
                    {
                        return 1;
                    }

                    if (deviceType == TypeBleHeadset)
                    {
                        return 2;
                    }

                    if (deviceType == TypeHearingAid)
                    {
                        return 3;
                    }

                    return int.MaxValue;
                default:
                    return int.MaxValue;
            }
        }

        private static void TryClearCommunicationDevice(AndroidJavaObject audioManager)
        {
            try
            {
                audioManager.Call("clearCommunicationDevice");
            }
            catch (Exception e)
            {
                Debug.LogWarning("[AndroidAudioDeviceManager] clearCommunicationDevice failed: " + e.Message);
            }
        }

        private static bool IsWiredOrUsbDeviceType(int deviceType)
        {
            return deviceType == TypeWiredHeadset
                   || deviceType == TypeWiredHeadphones
                   || deviceType == TypeUsbHeadset
                   || deviceType == TypeUsbDevice
                   || deviceType == TypeUsbAccessory;
        }

        private static bool IsBluetoothDeviceType(int deviceType)
        {
            return deviceType == TypeBluetoothSco
                   || deviceType == TypeBluetoothA2dp
                   || deviceType == TypeBleHeadset
                   || deviceType == TypeBleSpeaker
                   || deviceType == TypeHearingAid;
        }

        private static AndroidJavaObject GetAudioManager()
        {
            using (var unityPlayer = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
            using (var currentActivity = unityPlayer.GetStatic<AndroidJavaObject>("currentActivity"))
            {
                return currentActivity?.Call<AndroidJavaObject>("getSystemService", "audio");
            }
        }

        private static HeadsetKind QueryHeadsetKind(AndroidJavaObject audioManager)
        {
            if (!TryGetOutputDeviceTypes(audioManager, out var types))
            {
                return HeadsetKind.None;
            }

            foreach (var type in types)
            {
                if (IsWiredOrUsbDeviceType(type))
                {
                    return HeadsetKind.WiredOrUsb;
                }
            }

            foreach (var type in types)
            {
                if (IsBluetoothDeviceType(type))
                {
                    return HeadsetKind.Bluetooth;
                }
            }

            return HeadsetKind.None;
        }

        private static bool TryGetOutputDeviceTypes(AndroidJavaObject audioManager, out HashSet<int> types)
        {
            types = new HashSet<int>();
            AndroidJavaObject devices = null;
            try
            {
                devices = audioManager.Call<AndroidJavaObject>("getDevices", GetDevicesOutputs);
                if (devices == null)
                {
                    return false;
                }

                var arrayPtr = devices.GetRawObject();
                if (arrayPtr == IntPtr.Zero)
                {
                    return false;
                }

                var length = AndroidJNI.GetArrayLength(arrayPtr);
                var deviceInfoClass = AndroidJNI.FindClass("android/media/AudioDeviceInfo");
                if (deviceInfoClass == IntPtr.Zero)
                {
                    return false;
                }

                try
                {
                    var getType = AndroidJNI.GetMethodID(deviceInfoClass, "getType", "()I");
                    if (getType == IntPtr.Zero)
                    {
                        return false;
                    }

                    var emptyArgs = Array.Empty<jvalue>();
                    for (var i = 0; i < length; i++)
                    {
                        var element = AndroidJNI.GetObjectArrayElement(arrayPtr, i);
                        if (element == IntPtr.Zero)
                        {
                            continue;
                        }

                        try
                        {
                            types.Add(AndroidJNI.CallIntMethod(element, getType, emptyArgs));
                        }
                        finally
                        {
                            AndroidJNI.DeleteLocalRef(element);
                        }
                    }
                }
                finally
                {
                    AndroidJNI.DeleteLocalRef(deviceInfoClass);
                }

                return true;
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                return false;
            }
            finally
            {
                devices?.Dispose();
            }
        }

        private static void StartBluetoothSco(AndroidJavaObject audioManager)
        {
            audioManager.Call("startBluetoothSco");
            audioManager.Call("setBluetoothScoOn", true);
        }

        private static void StopBluetoothSco(AndroidJavaObject audioManager)
        {
            try
            {
                if (audioManager.Call<bool>("isBluetoothScoOn"))
                {
                    audioManager.Call("setBluetoothScoOn", false);
                    audioManager.Call("stopBluetoothSco");
                }
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }
        }

        private static TReturn CallStatic<TReturn>(string methodName)
        {
            using (var unityPlayer = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
            using (var currentActivity = unityPlayer.GetStatic<AndroidJavaObject>("currentActivity"))
            using (var helperClass = new AndroidJavaClass(AndroidAudioWrapperJavaClassFullPath))
            {
                return helperClass.CallStatic<TReturn>(methodName, currentActivity);
            }
        }
        
        private static void CallStatic(string methodName, params object[] args)
        {
            using (var unityPlayer = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
            using (var currentActivity = unityPlayer.GetStatic<AndroidJavaObject>("currentActivity"))
            using (var helperClass = new AndroidJavaClass(AndroidAudioWrapperJavaClassFullPath))
            {
                var fullArgs = new object[args.Length + 1];
                fullArgs[0] = currentActivity;
                Array.Copy(args, 0, fullArgs, 1, args.Length);
                helperClass.CallStatic(methodName, fullArgs);
            }
        }
    }
}