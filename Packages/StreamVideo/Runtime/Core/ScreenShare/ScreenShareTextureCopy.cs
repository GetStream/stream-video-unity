using System;
using UnityEngine;

namespace StreamVideo.Core.ScreenShare
{
    internal static class ScreenShareTextureCopy
    {
        public static Texture2D EnsureTexture(Texture2D texture, int width, int height)
        {
            if (texture != null && texture.width == width && texture.height == height)
            {
                return texture;
            }

            if (texture != null)
            {
                UnityEngine.Object.Destroy(texture);
            }

            var created = new Texture2D(width, height, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };
            return created;
        }

        public static void DestroyTexture(ref Texture2D texture)
        {
            if (texture == null)
            {
                return;
            }

            UnityEngine.Object.Destroy(texture);
            texture = null;
        }

        /// <summary>
        /// Capture buffers are top-down. Unity <see cref="Texture2D"/> raw data is bottom-up,
        /// and the WebRTC publisher then flips that texture again for the encoder.
        /// </summary>
        public static bool LoadTopDownRgba(Texture2D texture, byte[] topDown, ref byte[] scratch)
        {
            if (texture == null || topDown == null)
            {
                return false;
            }

            var width = texture.width;
            var height = texture.height;
            var expected = width * height * 4;
            if (width <= 0 || height <= 0 || topDown.Length < expected)
            {
                return false;
            }

            if (scratch == null || scratch.Length != expected)
            {
                scratch = new byte[expected];
            }

            FlipRgbaVertical(topDown, scratch, width, height);
            texture.LoadRawTextureData(scratch);
            texture.Apply(false);
            return true;
        }

        public static void FlipRgbaVertical(byte[] source, byte[] dest, int width, int height)
        {
            if (source == null)
            {
                throw new ArgumentNullException(nameof(source));
            }

            if (dest == null)
            {
                throw new ArgumentNullException(nameof(dest));
            }

            if (width <= 0 || height <= 0)
            {
                throw new ArgumentException("width and height must be positive.");
            }

            var rowBytes = width * 4;
            var expected = rowBytes * height;
            if (source.Length < expected || dest.Length < expected)
            {
                throw new ArgumentException("RGBA buffers must cover width * height pixels.");
            }

            for (var y = 0; y < height; y++)
            {
                Buffer.BlockCopy(source, y * rowBytes, dest, (height - 1 - y) * rowBytes, rowBytes);
            }
        }
    }
}
