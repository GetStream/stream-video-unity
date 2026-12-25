#if STREAM_TESTS_ENABLED
using NUnit.Framework;
using StreamVideo.Core.ScreenShare;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for <see cref="ScreenShareTextureCopy"/>.
    /// </summary>
    internal sealed class ScreenShareTextureCopyTests
    {
        [Test]
        public void When_flipping_top_down_rgba_expect_bottom_row_first()
        {
            // 1x2 image: top pixel red, bottom pixel green.
            var topDown = new byte[]
            {
                255, 0, 0, 255,
                0, 255, 0, 255
            };
            var bottomUp = new byte[topDown.Length];

            ScreenShareTextureCopy.FlipRgbaVertical(topDown, bottomUp, 1, 2);

            Assert.That(bottomUp, Is.EqualTo(new byte[]
            {
                0, 255, 0, 255,
                255, 0, 0, 255
            }), "Unity Texture2D raw data stores the bottom row first.");
        }
    }
}
#endif
