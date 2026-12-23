using StreamVideo.Core.Models;
using UnityEngine;

namespace StreamVideo.Core.ScreenShare
{
    /// <summary>
    /// Capture defaults and clamps shared by every platform backend.
    /// </summary>
    internal static class ScreenShareCaptureSize
    {
        public const int DefaultMaxWidth = 1920;
        public const int DefaultMaxHeight = 1080;
        public const int DefaultMaxFps = 15;
        public const int MaxPixelCount = 3840 * 2160;

        public static ScreenShareCaptureRequest CreateRequest(TargetResolution targetResolution, bool includeAudio)
        {
            var maxWidth = DefaultMaxWidth;
            var maxHeight = DefaultMaxHeight;
            if (targetResolution != null && targetResolution.Width > 0 && targetResolution.Height > 0)
            {
                maxWidth = Mathf.Min(maxWidth, targetResolution.Width);
                maxHeight = Mathf.Min(maxHeight, targetResolution.Height);
            }

            ClampToPixelCap(ref maxWidth, ref maxHeight);
            Align(ref maxWidth);
            Align(ref maxHeight);

            return new ScreenShareCaptureRequest
            {
                MaxWidth = maxWidth,
                MaxHeight = maxHeight,
                MaxFps = DefaultMaxFps,
                IncludeAudio = includeAudio
            };
        }

        public static void Fit(int sourceWidth, int sourceHeight, int maxWidth, int maxHeight,
            out int width, out int height)
        {
            if (sourceWidth <= 0 || sourceHeight <= 0)
            {
                width = maxWidth;
                height = maxHeight;
                Align(ref width);
                Align(ref height);
                return;
            }

            var scale = Mathf.Min(1f, Mathf.Min(maxWidth / (float)sourceWidth, maxHeight / (float)sourceHeight));
            width = Mathf.Max(2, Mathf.RoundToInt(sourceWidth * scale));
            height = Mathf.Max(2, Mathf.RoundToInt(sourceHeight * scale));
            ClampToPixelCap(ref width, ref height);
            Align(ref width);
            Align(ref height);
        }

        private static void ClampToPixelCap(ref int width, ref int height)
        {
            var pixels = (long)width * height;
            if (pixels <= MaxPixelCount || pixels <= 0)
            {
                return;
            }

            var scale = Mathf.Sqrt(MaxPixelCount / (float)pixels);
            width = Mathf.Max(2, Mathf.FloorToInt(width * scale));
            height = Mathf.Max(2, Mathf.FloorToInt(height * scale));
        }

        private static void Align(ref int value)
        {
            value = Mathf.Max(2, value - (value % 2));
        }
    }
}
