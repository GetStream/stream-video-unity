using UnityEngine;

namespace StreamVideo.Core.BackgroundFilters
{
    /// <summary>
    /// Nearest-neighbor downscale of a bottom-up <see cref="Color32"/> camera buffer into tightly packed RGBA.
    /// Row 0 stays the bottom row, matching <c>WebCamTexture.GetPixels32</c> and <c>Texture2D.ReadPixels</c>.
    /// </summary>
    internal static class MaskFrameScale
    {
        public static void DownscaleNearest(Color32[] source, int srcWidth, int srcHeight, byte[] dest, int dstWidth,
            int dstHeight)
        {
            if (source == null)
            {
                throw new System.ArgumentNullException(nameof(source));
            }

            if (dest == null)
            {
                throw new System.ArgumentNullException(nameof(dest));
            }

            if (srcWidth <= 0 || srcHeight <= 0 || dstWidth <= 0 || dstHeight <= 0)
            {
                throw new System.ArgumentException("Source and destination sizes must be positive.");
            }

            var srcNeeded = srcWidth * srcHeight;
            var dstNeeded = dstWidth * dstHeight * 4;
            if (source.Length < srcNeeded)
            {
                throw new System.ArgumentException("Source is smaller than width*height.", nameof(source));
            }

            if (dest.Length < dstNeeded)
            {
                throw new System.ArgumentException("Destination is smaller than width*height*4.", nameof(dest));
            }

            for (var y = 0; y < dstHeight; y++)
            {
                var sy = y * srcHeight / dstHeight;
                var srcRow = sy * srcWidth;
                var dstRow = y * dstWidth * 4;
                for (var x = 0; x < dstWidth; x++)
                {
                    var sx = x * srcWidth / dstWidth;
                    var pixel = source[srcRow + sx];
                    var i = dstRow + (x * 4);
                    dest[i] = pixel.r;
                    dest[i + 1] = pixel.g;
                    dest[i + 2] = pixel.b;
                    dest[i + 3] = pixel.a;
                }
            }
        }
    }
}
