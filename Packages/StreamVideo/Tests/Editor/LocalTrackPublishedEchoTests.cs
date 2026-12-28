#if STREAM_TESTS_ENABLED
using System.Collections;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Core.StatefulModels;
using StreamVideo.Tests.Shared;
using StreamVideo.v1.Sfu.Events;
using StreamVideo.v1.Sfu.Models;
using UnityEngine.TestTools;
using PublicTrackType = StreamVideo.Core.Models.Sfu.TrackType;
using SfuParticipant = StreamVideo.v1.Sfu.Models.Participant;
using SfuTrackType = StreamVideo.v1.Sfu.Models.TrackType;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Regression tests verifying that <see cref="RtcSession"/> does not let a local SFU
    /// <see cref="TrackPublished"/> echo overwrite a local camera or microphone mute, while
    /// preserving server-initiated <see cref="TrackUnpublished"/> handling and remote track updates (UNI-359).
    /// </summary>
    internal sealed class LocalTrackPublishedEchoTests
    {
        [SetUp]
        public void SetUp()
        {
            _savedIgnoreFailingMessages = LogAssert.ignoreFailingMessages;
            LogAssert.ignoreFailingMessages = true;
            _harness = new RtcSessionRecoveryHarness();
        }

        [TearDown]
        public void TearDown()
        {
            LogAssert.ignoreFailingMessages = _savedIgnoreFailingMessages;
            _harness?.Dispose();
            _harness = null;
        }

        [UnityTest]
        public IEnumerator When_local_video_track_published_echo_arrives_after_resume_mute_expect_video_stays_disabled()
            => When_local_video_track_published_echo_arrives_after_resume_mute_expect_video_stays_disabled_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_local_audio_track_published_echo_arrives_after_mute_expect_audio_stays_disabled()
            => When_local_audio_track_published_echo_arrives_after_mute_expect_audio_stays_disabled_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_local_video_is_enabled_and_track_published_arrives_expect_video_remains_enabled()
            => When_local_video_is_enabled_and_track_published_arrives_expect_video_remains_enabled_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_local_video_publish_echo_arrives_expect_participants_resorted()
            => When_local_video_publish_echo_arrives_expect_participants_resorted_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_local_track_unpublished_by_moderation_or_revoked_permission_expect_local_tracks_disabled()
            => When_local_track_unpublished_by_moderation_or_revoked_permission_expect_local_tracks_disabled_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_local_track_unpublished_with_user_muted_expect_local_enabled_state_preserved()
            => When_local_track_unpublished_with_user_muted_expect_local_enabled_state_preserved_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_remote_track_published_arrives_expect_remote_participant_updated_and_local_unchanged()
            => When_remote_track_published_arrives_expect_remote_participant_updated_and_local_unchanged_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_local_track_unpublished_by_moderation_expect_device_manager_handler_sees_committed_published_tracks()
            => When_local_track_unpublished_by_moderation_expect_device_manager_handler_sees_committed_published_tracks_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        private RtcSessionRecoveryHarness _harness;
        private bool _savedIgnoreFailingMessages;

        private async Task When_local_video_track_published_echo_arrives_after_resume_mute_expect_video_stays_disabled_Async()
        {
            await _harness.ConnectAndJoinAsync();
            _harness.Client.EnableMobilePauseForTests();
            _harness.Client.VideoDeviceManager.SetEnabled(true);
            await _harness.SettleAsync();

            // Reproduce M5c: pause suspends video, resume unsuspends while wanted is still true,
            // then local mute runs before the SFU echo of the resume publish arrives.
            _harness.Client.OnApplicationPause(true);
            _harness.Client.OnApplicationPause(false);
            _harness.Client.VideoDeviceManager.SetEnabled(false);

            var publisher = _harness.PeerConnections.CurrentPublisher;
            var createRequestsBeforeEcho = publisher.CreateMissingTracksRequests.Count;
            var enabledChangedCount = 0;
            _harness.Client.VideoDeviceManager.IsEnabledChanged += _ => enabledChangedCount++;

            EnqueueLocalTrackPublished(SfuTrackType.Video);
            await _harness.SettleAsync();

            var localParticipant = GetLocalParticipant();
            Assert.That(_harness.Session.PublisherVideoTrackIsEnabled, Is.False,
                "A late local TrackPublished echo must not flip PublisherVideoTrackIsEnabled back to true.");
            Assert.That(_harness.Session.IsPublisherVideoPublished, Is.False,
                "A late local TrackPublished echo must not mark publisher video published.");
            Assert.That(_harness.Client.VideoDeviceManager.IsEnabled, Is.False,
                "VideoDeviceManager.IsEnabled must stay false after a local TrackPublished echo.");
            Assert.That(localParticipant.IsVideoEnabled, Is.False,
                "Local participant IsVideoEnabled must stay false after a local TrackPublished echo.");
            Assert.That(enabledChangedCount, Is.EqualTo(0),
                "A late local TrackPublished echo must not raise VideoDeviceManager.IsEnabledChanged.");
            Assert.That(publisher.CreateMissingTracksRequests.Count, Is.EqualTo(createRequestsBeforeEcho),
                "A late local TrackPublished echo must not trigger publisher video track creation.");
        }

        private async Task When_local_audio_track_published_echo_arrives_after_mute_expect_audio_stays_disabled_Async()
        {
            await _harness.ConnectAndJoinAsync();
            _harness.Client.AudioDeviceManager.SetEnabled(true);
            _harness.Client.AudioDeviceManager.SetEnabled(false);

            var enabledChangedCount = 0;
            _harness.Client.AudioDeviceManager.IsEnabledChanged += _ => enabledChangedCount++;

            EnqueueLocalTrackPublished(SfuTrackType.Audio);
            await _harness.SettleAsync();

            var localParticipant = GetLocalParticipant();
            Assert.That(_harness.Session.PublisherAudioTrackIsEnabled, Is.False,
                "A late local TrackPublished echo must not flip PublisherAudioTrackIsEnabled back to true.");
            Assert.That(_harness.Session.IsPublisherAudioPublished, Is.False,
                "A late local TrackPublished echo must not mark publisher audio published.");
            Assert.That(_harness.Client.AudioDeviceManager.IsEnabled, Is.False,
                "AudioDeviceManager.IsEnabled must stay false after a local TrackPublished echo.");
            Assert.That(localParticipant.IsAudioEnabled, Is.False,
                "Local participant IsAudioEnabled must stay false after a local TrackPublished echo.");
            Assert.That(enabledChangedCount, Is.EqualTo(0),
                "A late local TrackPublished echo must not raise AudioDeviceManager.IsEnabledChanged.");
        }

        private async Task When_local_video_is_enabled_and_track_published_arrives_expect_video_remains_enabled_Async()
        {
            await _harness.ConnectAndJoinAsync();
            _harness.Client.EnableMobilePauseForTests();
            _harness.Client.VideoDeviceManager.SetEnabled(true);
            await _harness.SettleAsync();

            _harness.Client.OnApplicationPause(true);
            Assert.That(_harness.Session.IsPublisherVideoPublished, Is.False,
                "Precondition: pause should suspend publisher video.");

            _harness.Client.OnApplicationPause(false);
            EnqueueLocalTrackPublished(SfuTrackType.Video);
            await _harness.SettleAsync();

            Assert.That(_harness.Session.PublisherVideoTrackIsEnabled, Is.True,
                "Wanted-on resume must keep PublisherVideoTrackIsEnabled true.");
            Assert.That(_harness.Session.IsPublisherVideoPublished, Is.True,
                "Wanted-on resume must restore IsPublisherVideoPublished to true.");
            Assert.That(_harness.Client.VideoDeviceManager.IsEnabled, Is.True,
                "Wanted-on resume must keep VideoDeviceManager.IsEnabled true.");
        }

        private async Task When_local_video_publish_echo_arrives_expect_participants_resorted_Async()
        {
            _harness.Sfu.InitialParticipants.Add(new SfuParticipant
            {
                UserId = "remote-user",
                SessionId = "remote-session",
                TrackLookupPrefix = "remote-prefix"
            });
            _harness.Sfu.LocalParticipantIndex = 1;
            var call = await _harness.ConnectAndJoinAsync();
            Assert.That(call.SortedParticipants.First().SessionId, Is.EqualTo("remote-session"),
                "Before local video is enabled the cached order should reflect the original muted roster.");

            _harness.Client.VideoDeviceManager.SetEnabled(true);
            await _harness.SettleAsync();
            Assert.That(call.SortedParticipants.First(), Is.SameAs(GetLocalParticipant()),
                "Enabling local video must immediately refresh sorting so the local participant comes first.");

            EnqueueLocalTrackPublished(SfuTrackType.Video);
            await _harness.SettleAsync();

            Assert.That(call.SortedParticipants.First(), Is.SameAs(GetLocalParticipant()),
                "The publish echo must keep sorting refreshed with the participant publishing video first.");
            Assert.That(((StreamVideoCallParticipant)GetLocalParticipant()).IsPublishingTrack(PublicTrackType.Video),
                Is.True,
                "The local publish echo must record Video in PublishedTracks.");
        }

        private async Task When_local_track_unpublished_by_moderation_or_revoked_permission_expect_local_tracks_disabled_Async()
        {
            await _harness.ConnectAndJoinAsync();
            _harness.Client.VideoDeviceManager.SetEnabled(true);
            _harness.Client.AudioDeviceManager.SetEnabled(true);
            await _harness.SettleAsync();

            EnqueueLocalTrackUnpublished(SfuTrackType.Video, TrackUnpublishReason.Moderation);
            EnqueueLocalTrackUnpublished(SfuTrackType.Audio, TrackUnpublishReason.PermissionRevoked);
            await _harness.SettleAsync();

            Assert.That(_harness.Session.PublisherVideoTrackIsEnabled, Is.False,
                "Server moderation TrackUnpublished must still disable local video.");
            Assert.That(_harness.Session.PublisherAudioTrackIsEnabled, Is.False,
                "PermissionRevoked TrackUnpublished must still disable local audio.");
        }

        private async Task When_local_track_unpublished_with_user_muted_expect_local_enabled_state_preserved_Async()
        {
            await _harness.ConnectAndJoinAsync();
            _harness.Client.VideoDeviceManager.SetEnabled(true);
            await _harness.SettleAsync();

            EnqueueLocalTrackUnpublished(SfuTrackType.Video, TrackUnpublishReason.UserMuted);
            await _harness.SettleAsync();

            Assert.That(_harness.Session.PublisherVideoTrackIsEnabled, Is.True,
                "UserMuted TrackUnpublished echo must not overwrite a newer local enable.");
        }

        private async Task When_remote_track_published_arrives_expect_remote_participant_updated_and_local_unchanged_Async()
        {
            _harness.Sfu.InitialParticipants.Add(new SfuParticipant
            {
                UserId = "remote-user",
                SessionId = "remote-session",
                TrackLookupPrefix = "remote-prefix"
            });

            await _harness.ConnectAndJoinAsync();
            _harness.Client.VideoDeviceManager.SetEnabled(false);

            _harness.Sfu.EnqueueEvent(new SfuEvent
            {
                TrackPublished = new TrackPublished
                {
                    UserId = "remote-user",
                    SessionId = "remote-session",
                    Type = SfuTrackType.Video
                }
            });
            await _harness.SettleAsync();

            var remoteParticipant = (StreamVideoCallParticipant)_harness.Session.ActiveCall.Participants
                .Single(p => p.SessionId == "remote-session");
            Assert.That(remoteParticipant.IsPublishingTrack(PublicTrackType.Video), Is.True,
                "Remote TrackPublished must still add the track to the remote participant's PublishedTracks.");
            Assert.That(_harness.Session.PublisherVideoTrackIsEnabled, Is.False,
                "Remote TrackPublished must not alter local PublisherVideoTrackIsEnabled.");
        }

        private async Task When_local_track_unpublished_by_moderation_expect_device_manager_handler_sees_committed_published_tracks_Async()
        {
            await _harness.ConnectAndJoinAsync();
            _harness.Client.VideoDeviceManager.SetEnabled(true);
            EnqueueLocalTrackPublished(SfuTrackType.Video);
            await _harness.SettleAsync();

            var localParticipant = (StreamVideoCallParticipant)GetLocalParticipant();
            Assert.That(localParticipant.IsPublishingTrack(PublicTrackType.Video), Is.True,
                "Precondition: local PublishedTracks includes Video.");

            bool? containsVideoDuringCallback = null;
            _harness.Client.VideoDeviceManager.IsEnabledChanged += _ =>
                containsVideoDuringCallback = localParticipant.IsPublishingTrack(PublicTrackType.Video);

            EnqueueLocalTrackUnpublished(SfuTrackType.Video, TrackUnpublishReason.Moderation);
            await _harness.SettleAsync();

            Assert.That(containsVideoDuringCallback, Is.False,
                "Device manager IsEnabledChanged handler must observe committed PublishedTracks without Video on moderation unpublish.");
            Assert.That(localParticipant.IsPublishingTrack(PublicTrackType.Video), Is.False,
                "Local PublishedTracks must exclude Video after moderation unpublish.");
        }

        private void EnqueueLocalTrackPublished(SfuTrackType trackType)
        {
            _harness.Sfu.EnqueueEvent(new SfuEvent
            {
                TrackPublished = new TrackPublished
                {
                    UserId = "user-1",
                    SessionId = _harness.Session.SessionId.ToString(),
                    Type = trackType
                }
            });
        }

        private void EnqueueLocalTrackUnpublished(SfuTrackType trackType, TrackUnpublishReason cause)
        {
            _harness.Sfu.EnqueueEvent(new SfuEvent
            {
                TrackUnpublished = new TrackUnpublished
                {
                    UserId = "user-1",
                    SessionId = _harness.Session.SessionId.ToString(),
                    Type = trackType,
                    Cause = cause
                }
            });
        }

        private IStreamVideoCallParticipant GetLocalParticipant()
            => _harness.Session.ActiveCall.Participants.Single(p => p.IsLocalParticipant);
    }
}
#endif
