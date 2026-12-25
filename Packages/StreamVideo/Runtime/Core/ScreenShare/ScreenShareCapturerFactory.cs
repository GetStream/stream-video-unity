using UnityEngine;

namespace StreamVideo.Core.ScreenShare
{
    /// <summary>
    /// Selects the capture backend for the current player. Editor is treated as desktop,
    /// matching camera and microphone permission handling. Desktop backends are not shipped
    /// in this pass; the factory still routes Windows and macOS so those implementations
    /// can land without changing call or publisher code.
    /// </summary>
    internal static class ScreenShareCapturerFactory
    {
        public static IScreenShareCapturer Create()
        {
#if UNITY_EDITOR
            return CreateDesktopOrUnsupported();
#elif UNITY_ANDROID
            return new AndroidScreenShareCapturer();
#elif UNITY_IOS
            return new IosScreenShareCapturer();
#elif UNITY_STANDALONE_WIN || UNITY_STANDALONE_OSX
            return CreateDesktopOrUnsupported();
#else
            return new UnsupportedScreenShareCapturer(
                "Screen share is not supported on this platform.");
#endif
        }

        public static bool IsSupported()
        {
            using (var capturer = Create())
            {
                return capturer.IsSupported;
            }
        }

        private static IScreenShareCapturer CreateDesktopOrUnsupported()
        {
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.OpenGLCore
                || SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.OpenGLES2
                || SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.OpenGLES3)
            {
                return new UnsupportedScreenShareCapturer(
                    "Screen share requires Direct3D, Vulkan, or Metal. OpenGL is not supported.");
            }

#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
            // T12 replaces this with a primary-display capturer.
            return new UnsupportedScreenShareCapturer(
                "Windows screen share is not available in this build.");
#elif UNITY_EDITOR_OSX || UNITY_STANDALONE_OSX
            // T13 replaces this with ScreenCaptureKit on macOS 12.3+.
            return new UnsupportedScreenShareCapturer(
                "macOS screen share is not available in this build.");
#else
            return new UnsupportedScreenShareCapturer(
                "Screen share is not supported on this platform.");
#endif
        }
    }
}
