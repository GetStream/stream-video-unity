#if STREAM_TESTS_ENABLED
using System.Collections;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using StreamVideo.Core;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Tests.Shared;
using Unity.WebRTC;
using UnityEngine.TestTools;

namespace StreamVideo.Tests.Runtime
{
    /// <summary>
    /// Tests for <see cref="RTCStatsReport"/> lifetime when several readers request stats from one peer connection.
    /// </summary>
    internal class RTCStatsReportTests : TestsBase
    {
        [UnityTest]
        public IEnumerator When_one_of_two_overlapping_reports_is_disposed_expect_other_report_stays_readable()
            => ConnectAndExecute(When_one_of_two_overlapping_reports_is_disposed_expect_other_report_stays_readable_Async);

        private async Task When_one_of_two_overlapping_reports_is_disposed_expect_other_report_stays_readable_Async(
            ITestClient client)
        {
            await client.JoinRandomCallAsync();

            var session = ((IInternalStreamVideoClient)client.Client).InternalLowLevelClient.RtcSession;
            var peer = session.Subscriber;
            Assert.That(peer, Is.Not.Null, "The joined call has no subscriber peer connection.");

            // libwebrtc answers requests that overlap with a single report.
            var firstRequest = peer.GetStatsReportAsync(CancellationToken.None);
            var secondRequest = peer.GetStatsReportAsync(CancellationToken.None);
            var first = await firstRequest;
            var second = await secondRequest;

            try
            {
                Assert.That(second.Stats, Is.SameAs(first.Stats),
                    "Both requests were expected to receive the same native report. Without it this test does not cover the shared case.");

                first.Dispose();

                var memberCount = second.Stats.Values.Sum(stat => stat.Dict.Count);
                Assert.That(memberCount, Is.GreaterThan(0),
                    "The report that was not disposed returned no stats members.");
            }
            finally
            {
                first.Dispose();
                second.Dispose();
            }
        }
    }
}
#endif
