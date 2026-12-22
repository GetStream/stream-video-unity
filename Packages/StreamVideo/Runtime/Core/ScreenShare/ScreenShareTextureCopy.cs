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
                Object.Destroy(texture);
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

            Object.Destroy(texture);
            texture = null;
        }
    }
}
