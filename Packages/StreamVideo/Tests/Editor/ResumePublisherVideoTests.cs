#if STREAM_TESTS_ENABLED
using System.Collections;
using System.Threading.Tasks;
using NUnit.Framework;
using StreamVideo.Tests.Shared;
using UnityEngine;
using UnityEngine.TestTools;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for <see cref="StreamVideo.Core.LowLevelClient.RtcSession"/> requesting a publisher video track
    /// replacement when video suspension clears. The fake publisher has no peer connection, so these tests cover
    /// when the replacement is requested, not the replacement itself.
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

            if (_firstCamera != null)
            {
                Object.DestroyImmediate(_firstCamera);
                _firstCamera = null;
            }

            if (_secondCamera != null)
            {
                Object.DestroyImmediate(_secondCamera);
                _secondCamera = null;
            }
        }

        [UnityTest]
        public IEnumerator When_unsuspend_while_video_is_published_expect_video_track_replacement_requested()
            => When_unsuspend_while_video_is_published_expect_video_track_replacement_requested_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_unsuspend_while_video_is_disabled_expect_no_track_replacement()
            => When_unsuspend_while_video_is_disabled_expect_no_track_replacement_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_resume_handler_changes_camera_expect_no_second_track_replacement()
            => When_resume_handler_changes_camera_expect_no_second_track_replacement_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        private async Task When_unsuspend_while_video_is_published_expect_video_track_replacement_requested_Async()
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

        private async Task When_resume_handler_changes_camera_expect_no_second_track_replacement_Async()
        {
            await _harness.ConnectAndJoinAsync();
            _firstCamera = new WebCamTexture();
            _secondCamera = new WebCamTexture();
            _harness.Session.VideoInput = _firstCamera;
            _harness.Session.TrySetPublisherVideoTrackEnabled(true);
            var publisher = _harness.PeerConnections.CurrentPublisher;

            _harness.Session.SetPublisherVideoSuspended(true);
            _harness.Session.PublisherVideoSuspendedChanged += () => _harness.Session.VideoInput = _secondCamera;
            _harness.Session.SetPublisherVideoSuspended(false);

            Assert.That(_harness.Session.IsPublisherVideoPublished, Is.True,
                "Clearing suspension publishes video again.");
            Assert.That(publisher.ReplaceVideoTrackFromCurrentInputCount, Is.EqualTo(0),
                "A camera change during resume already replaced the track through VideoInputChanged.");
        }

        private RtcSessionRecoveryHarness _harness;
        private WebCamTexture _firstCamera;
        private WebCamTexture _secondCamera;
    }
}
#endif
