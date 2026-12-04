#if STREAM_TESTS_ENABLED
using NUnit.Framework;
using StreamVideo.Core.BackgroundFilters;
using UnityEngine;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for <see cref="MaskFrameScale"/>.
    /// </summary>
    internal sealed class MaskFrameScaleTests
    {
        [Test]
        public void When_downscale_nearest_expect_bottom_row_and_column_centers_are_kept()
        {
            // 4x2, row 0 is the bottom row. Destination 2x1 must sample that bottom row, not the top.
            var source = new[]
            {
                new Color32(1, 0, 0, 255), new Color32(2, 0, 0, 255), new Color32(3, 0, 0, 255), new Color32(4, 0, 0, 255),
                new Color32(9, 0, 0, 255), new Color32(8, 0, 0, 255), new Color32(7, 0, 0, 255), new Color32(6, 0, 0, 255),
            };
            var dest = new byte[2 * 1 * 4];

            MaskFrameScale.DownscaleNearest(source, 4, 2, dest, 2, 1);

            Assert.That(dest, Is.EqualTo(new byte[] { 1, 0, 0, 255, 3, 0, 0, 255 }),
                "A 2x1 downscale of a bottom-up buffer must keep the bottom row and the left of each half.");
        }
    }
}
#endif
