#if STREAM_TESTS_ENABLED
using System.Collections;
using System.Threading.Tasks;
using NUnit.Framework;
using StreamVideo.Tests.Shared;
using UnityEngine.TestTools;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for <see cref="StreamVideo.Core.LowLevelClient.RtcSession"/> replacing the publisher video track
    /// when video suspension clears.
    /// </summary>
    internal sealed class ResumePublisherVideoTests
    {
        [SetUp]
        public void SetUp() => _harness = new RtcSessionRecoveryHarness();

        [TearDown]
        public void TearDown()
        {
            _harness?.Dispose();
            _harness = null;
        }

        [UnityTest]
        public IEnumerator When_unsuspend_while_video_is_published_expect_video_track_replaced()
            => When_unsuspend_while_video_is_published_expect_video_track_replaced_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_unsuspend_while_video_is_disabled_expect_no_track_replacement()
            => When_unsuspend_while_video_is_disabled_expect_no_track_replacement_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        private async Task When_unsuspend_while_video_is_published_expect_video_track_replaced_Async()
        {
            await _harness.ConnectAndJoinAsync();
            _harness.Session.TrySetPublisherVideoTrackEnabled(true);
            var publisher = _harness.PeerConnections.CurrentPublisher;

            _harness.Session.SetPublisherVideoSuspended(true);

            Assert.That(publisher.ReplaceVideoTrackFromCurrentInputCount, Is.EqualTo(0),
                "Suspending video keeps the current track.");

            _harness.Session.SetPublisherVideoSuspended(false);

            Assert.That(publisher.ReplaceVideoTrackFromCurrentInputCount, Is.EqualTo(1),
                "Clearing video suspension replaces the track, because the same camera raises no input change.");
            Assert.That(publisher.InitTracksCount, Is.EqualTo(1),
                "Resume replaces the track on the existing publisher and does not create new transceivers.");

            _harness.Session.SetPublisherVideoSuspended(false);

            Assert.That(publisher.ReplaceVideoTrackFromCurrentInputCount, Is.EqualTo(1),
                "Clearing suspension again is a no-op.");
        }

        private async Task When_unsuspend_while_video_is_disabled_expect_no_track_replacement_Async()
        {
            await _harness.ConnectAndJoinAsync();
            _harness.Session.TrySetPublisherVideoTrackEnabled(false);
            var publisher = _harness.PeerConnections.CurrentPublisher;

            _harness.Session.SetPublisherVideoSuspended(true);
            _harness.Session.SetPublisherVideoSuspended(false);

            Assert.That(_harness.Session.IsPublisherVideoPublished, Is.False,
                "A camera the user had turned off stays unpublished across pause.");
            Assert.That(publisher.ReplaceVideoTrackFromCurrentInputCount, Is.EqualTo(0),
                "Resume does not replace a track when video is not published.");
        }

        private RtcSessionRecoveryHarness _harness;
    }
}
#endif
