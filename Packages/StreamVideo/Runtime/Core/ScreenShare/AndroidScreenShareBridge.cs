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

        private const string ConsentClassName = "io.getstream.video.unity.screenshare.ScreenShareConsent";
        private const string CaptureClassName = "io.getstream.video.unity.screenshare.ScreenShareCapture";
        private const string ServiceClassName = "io.getstream.video.unity.screenshare.ScreenShareForegroundService";

        public static int ConsentState => ConsentClass.CallStatic<int>("getState");

        public static int DisplayWidth => DisplayMetric("displayWidth");
        public static int DisplayHeight => DisplayMetric("displayHeight");

        public static bool IsForegroundServiceRunning => ServiceClass.CallStatic<bool>("isRunning");

        public static bool HasForegroundServiceFailed => ServiceClass.CallStatic<bool>("hasStartFailed");

        public static bool IsCapturing => CaptureClass.CallStatic<bool>("isCapturing");

        public static bool IsShareAudioActive => CaptureClass.CallStatic<bool>("isShareAudioActive");

        public static void ResetConsent() => ConsentClass.CallStatic("reset");

        public static void LaunchConsent()
        {
            RequestNotificationPermissionIfNeeded();
            using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
            using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
            {
                ConsentClass.CallStatic("launch", activity);
            }
        }

        public static void ClearConsent() => ConsentClass.CallStatic("clear");

        public static void CancelConsent() => ConsentClass.CallStatic("cancel");

        public static bool StartForegroundService()
        {
            using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
            using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
            {
                return ServiceClass.CallStatic<bool>("requestStart", activity);
            }
        }

        public static void StopForegroundService() => ServiceClass.CallStatic("requestStop");

        public static bool StartCapture(int width, int height, int maxWidth, int maxHeight, int fps, bool includeAudio)
        {
            using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
            using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
            {
                var resultCode = ConsentClass.CallStatic<int>("getResultCode");
                using (var data = ConsentClass.CallStatic<AndroidJavaObject>("getResultData"))
                {
                    return CaptureClass.CallStatic<bool>("start", activity, resultCode, data, width, height,
                        maxWidth, maxHeight, fps, includeAudio);
                }
            }
        }

        public static void SetNativeSourceHandle(ulong handle)
            => CaptureClass.CallStatic("setNativeSourceHandle", unchecked((long)handle));

        public static void StopCapture() => CaptureClass.CallStatic("stop");

        public static bool ConsumeStopRequested() => ServiceClass.CallStatic<bool>("consumeStopRequested");

        public static bool CopyLatestFrame(Texture2D texture)
        {
            var bytes = CaptureClass.CallStatic<byte[]>("copyLatestFrame");
            if (bytes == null || bytes.Length == 0 || texture == null)
            {
                return false;
            }

            if (bytes.Length < texture.width * texture.height * 4)
            {
                return false;
            }

            return ScreenShareTextureCopy.LoadTopDownRgba(texture, bytes, ref _uploadScratch);
        }

        private static int DisplayMetric(string methodName)
        {
            using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
            using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
            {
                return CaptureClass.CallStatic<int>(methodName, activity);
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

        private static AndroidJavaClass ConsentClass => _consentClass ?? (_consentClass = new AndroidJavaClass(ConsentClassName));
        private static AndroidJavaClass CaptureClass => _captureClass ?? (_captureClass = new AndroidJavaClass(CaptureClassName));
        private static AndroidJavaClass ServiceClass => _serviceClass ?? (_serviceClass = new AndroidJavaClass(ServiceClassName));

        private static AndroidJavaClass _consentClass;
        private static AndroidJavaClass _captureClass;
        private static AndroidJavaClass _serviceClass;
        private static byte[] _uploadScratch;
    }
}
#endif
