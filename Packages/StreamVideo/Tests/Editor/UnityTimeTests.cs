#if STREAM_TESTS_ENABLED
using NUnit.Framework;
using StreamVideo.Libs.Time;
using UnityEngine;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for <see cref="UnityTime"/>.
    /// </summary>
    internal sealed class UnityTimeTests
    {
        [Test]
        public void When_time_scale_is_zero_expect_clock_reads_realtime()
        {
            var previousScale = Time.timeScale;
            try
            {
                Time.timeScale = 0f;
                var clock = new UnityTime();

                Assert.That(clock.Time, Is.EqualTo(Time.realtimeSinceStartup).Within(0.05f),
                    "Signal-loss detection must use realtimeSinceStartup so it still runs while timeScale is 0.");
            }
            finally
            {
                Time.timeScale = previousScale;
            }
        }
    }
}
#endif
