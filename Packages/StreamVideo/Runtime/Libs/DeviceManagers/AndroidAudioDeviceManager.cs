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
        /// Returns true when <c>AudioManager</c> mode, speakerphone, or Bluetooth SCO state changed.
        /// Does not change microphone enumeration.
        /// </summary>
        public static bool ApplyOutputRoute(int route)
        {
            try
            {
                using (var audioManager = GetAudioManager())
                {
                    if (audioManager == null)
                    {
                        Debug.LogError("[AndroidAudioDeviceManager] AudioManager is unavailable.");
                        return false;
                    }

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
                            Debug.LogError("[AndroidAudioDeviceManager] Unknown output route: " + route);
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
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                return false;
            }
        }

        /// <summary>
        /// Clears Bluetooth SCO, speakerphone override, and communication mode without forcing
        /// the loudspeaker on.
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
                    return audioManager != null && QueryHeadsetKind(audioManager) != HeadsetKind.None;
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
        private const int GetDevicesOutputs = 2;
        private const int TypeBuiltinEarpiece = 1;
        private const int TypeWiredHeadset = 3;
        private const int TypeWiredHeadphones = 4;
        private const int TypeBluetoothSco = 7;
        private const int TypeBluetoothA2dp = 8;
        private const int TypeUsbDevice = 11;
        private const int TypeUsbAccessory = 12;
        private const int TypeUsbHeadset = 22;
        private const int ModeNormal = 0;
        private const int ModeInCommunication = 3;

        private enum HeadsetKind
        {
            None,
            WiredOrUsb,
            Bluetooth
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

            var wiredOrUsb = types.Contains(TypeWiredHeadset)
                             || types.Contains(TypeWiredHeadphones)
                             || types.Contains(TypeUsbHeadset)
                             || types.Contains(TypeUsbDevice)
                             || types.Contains(TypeUsbAccessory);
            if (wiredOrUsb)
            {
                return HeadsetKind.WiredOrUsb;
            }

            if (types.Contains(TypeBluetoothSco) || types.Contains(TypeBluetoothA2dp))
            {
                return HeadsetKind.Bluetooth;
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