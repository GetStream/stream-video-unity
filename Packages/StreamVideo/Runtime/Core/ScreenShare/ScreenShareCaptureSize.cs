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
            // Store the cap as a landscape box. Fit swaps it for a portrait source so a
            // phone share keeps its long side instead of being crushed to 1080 px tall.
            var maxLong = DefaultMaxWidth;
            var maxShort = DefaultMaxHeight;
            if (targetResolution != null && targetResolution.Width > 0 && targetResolution.Height > 0)
            {
                maxLong = Mathf.Min(maxLong, Mathf.Max(targetResolution.Width, targetResolution.Height));
                maxShort = Mathf.Min(maxShort, Mathf.Min(targetResolution.Width, targetResolution.Height));
            }

            ClampToPixelCap(ref maxLong, ref maxShort);
            Align(ref maxLong);
            Align(ref maxShort);

            return new ScreenShareCaptureRequest
            {
                MaxWidth = maxLong,
                MaxHeight = maxShort,
                MaxFps = DefaultMaxFps,
                IncludeAudio = includeAudio
            };
        }

        public static void Fit(int sourceWidth, int sourceHeight, int maxWidth, int maxHeight,
            out int width, out int height)
        {
            OrientMaxToSource(sourceWidth, sourceHeight, ref maxWidth, ref maxHeight);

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

        private static void OrientMaxToSource(int sourceWidth, int sourceHeight, ref int maxWidth, ref int maxHeight)
        {
            if (sourceWidth <= 0 || sourceHeight <= 0 || maxWidth == maxHeight)
            {
                return;
            }

            var sourcePortrait = sourceHeight > sourceWidth;
            var maxPortrait = maxHeight > maxWidth;
            if (sourcePortrait == maxPortrait)
            {
                return;
            }

            var swapped = maxWidth;
            maxWidth = maxHeight;
            maxHeight = swapped;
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
