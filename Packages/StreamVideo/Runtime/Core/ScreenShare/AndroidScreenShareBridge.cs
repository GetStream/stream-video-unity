#if UNITY_ANDROID && !UNITY_EDITOR
using System;
using UnityEngine;

namespace StreamVideo.Core.ScreenShare
{
    internal static class AndroidScreenShareBridge
    {
        public const int ConsentPending = 0;
        public const int ConsentGranted = 1;
        public const int ConsentDenied = 2;

        private const string ConsentClass = "io.getstream.video.unity.screenshare.ScreenShareConsent";
        private const string CaptureClass = "io.getstream.video.unity.screenshare.ScreenShareCapture";
        private const string ServiceClass = "io.getstream.video.unity.screenshare.ScreenShareForegroundService";

        public static int ConsentState
        {
            get
            {
                using (var consent = new AndroidJavaClass(ConsentClass))
                {
                    return consent.CallStatic<int>("getState");
                }
            }
        }

        public static int DisplayWidth => DisplayMetric("displayWidth");
        public static int DisplayHeight => DisplayMetric("displayHeight");

        public static bool IsForegroundServiceRunning
        {
            get
            {
                using (var service = new AndroidJavaClass(ServiceClass))
                {
                    return service.CallStatic<bool>("isRunning");
                }
            }
        }

        public static bool HasForegroundServiceFailed
        {
            get
            {
                using (var service = new AndroidJavaClass(ServiceClass))
                {
                    return service.CallStatic<bool>("hasStartFailed");
                }
            }
        }

        public static bool IsCapturing
        {
            get
            {
                using (var capture = new AndroidJavaClass(CaptureClass))
                {
                    return capture.CallStatic<bool>("isCapturing");
                }
            }
        }

        public static bool IsShareAudioActive
        {
            get
            {
                using (var capture = new AndroidJavaClass(CaptureClass))
                {
                    return capture.CallStatic<bool>("isShareAudioActive");
                }
            }
        }

        public static void ResetConsent()
        {
            using (var consent = new AndroidJavaClass(ConsentClass))
            {
                consent.CallStatic("reset");
            }
        }

        public static void LaunchConsent()
        {
            RequestNotificationPermissionIfNeeded();
            using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
            using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
            using (var consent = new AndroidJavaClass(ConsentClass))
            {
                consent.CallStatic("launch", activity);
            }
        }

        public static void ClearConsent()
        {
            using (var consent = new AndroidJavaClass(ConsentClass))
            {
                consent.CallStatic("clear");
            }
        }

        public static bool StartForegroundService()
        {
            using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
            using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
            using (var service = new AndroidJavaClass(ServiceClass))
            {
                return service.CallStatic<bool>("requestStart", activity);
            }
        }

        public static void StopForegroundService()
        {
            using (var service = new AndroidJavaClass(ServiceClass))
            {
                service.CallStatic("requestStop");
            }
        }

        public static bool StartCapture(int width, int height, int fps, bool includeAudio)
        {
            using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
            using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
            using (var consent = new AndroidJavaClass(ConsentClass))
            using (var capture = new AndroidJavaClass(CaptureClass))
            {
                var resultCode = consent.CallStatic<int>("getResultCode");
                using (var data = consent.CallStatic<AndroidJavaObject>("getResultData"))
                {
                    return capture.CallStatic<bool>("start", activity, resultCode, data, width, height, fps,
                        includeAudio);
                }
            }
        }

        public static void StopCapture()
        {
            using (var capture = new AndroidJavaClass(CaptureClass))
            {
                capture.CallStatic("stop");
            }
        }

        public static bool ConsumeStopRequested()
        {
            using (var service = new AndroidJavaClass(ServiceClass))
            {
                return service.CallStatic<bool>("consumeStopRequested");
            }
        }

        public static void CopyLatestFrame(Texture2D texture)
        {
            using (var capture = new AndroidJavaClass(CaptureClass))
            {
                var bytes = capture.CallStatic<byte[]>("copyLatestFrame");
                if (bytes == null || bytes.Length == 0 || texture == null)
                {
                    return;
                }

                if (bytes.Length < texture.width * texture.height * 4)
                {
                    return;
                }

                texture.LoadRawTextureData(bytes);
                texture.Apply(false);
            }
        }

        private static int DisplayMetric(string methodName)
        {
            using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
            using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
            using (var capture = new AndroidJavaClass(CaptureClass))
            {
                return capture.CallStatic<int>(methodName, activity);
            }
        }

        private static void RequestNotificationPermissionIfNeeded()
        {
            using (var version = new AndroidJavaClass("android.os.Build$VERSION"))
            {
                if (version.GetStatic<int>("SDK_INT") < 33)
                {
                    return;
                }
            }

            const string permission = "android.permission.POST_NOTIFICATIONS";
            if (!UnityEngine.Android.Permission.HasUserAuthorizedPermission(permission))
            {
                UnityEngine.Android.Permission.RequestUserPermission(permission);
            }
        }
    }
}
#endif
