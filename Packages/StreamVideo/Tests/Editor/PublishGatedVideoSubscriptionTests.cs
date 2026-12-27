#if STREAM_TESTS_ENABLED
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using StreamVideo.Core;
using StreamVideo.Core.Configs;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Core.LowLevelClient.WebSockets;
using StreamVideo.Core.Models;
using StreamVideo.Core.State;
using StreamVideo.Core.State.Caches;
using StreamVideo.Core.StatefulModels;
using StreamVideo.Libs.Logs;
using StreamVideo.Libs.NetworkMonitors;
using StreamVideo.Libs.Serialization;
using StreamVideo.Libs.Time;
using StreamVideo.Tests.Shared;
using StreamVideo.v1.Sfu.Events;
using StreamVideo.v1.Sfu.Models;
using StreamVideo.v1.Sfu.Signal;
using UnityEngine.TestTools;
using PublishTrackType = StreamVideo.Core.Models.Sfu.TrackType;
using SfuCallState = StreamVideo.v1.Sfu.Models.CallState;
using SfuParticipantCount = StreamVideo.v1.Sfu.Models.ParticipantCount;
using SfuTrackType = StreamVideo.v1.Sfu.Models.TrackType;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for publish-gated video subscription logic in <see cref="RtcSession"/>.
    /// </summary>
    internal sealed class PublishGatedVideoSubscriptionTests
    {
        [SetUp]
        public void SetUp()
        {
            _currentTime = 0f;
            _timeService = Substitute.For<ITimeService>();
            _timeService.Time.Returns(_ => _currentTime);

            var factory = Substitute.For<ISfuWebSocketFactory>();
            factory.Create().Returns(Substitute.For<ISfuWebSocket>());

            _session = new PublishGatedVideoSubscriptionTestRtcSession(
                sfuWebSocketFactory: factory,
                httpClientFactory: _ => null,
                logs: Substitute.For<ILogs>(),
                serializer: Substitute.For<ISerializer>(),
                timeService: _timeService,
                lowLevelClient: null,
                config: StreamClientConfig.Default,
                networkMonitor: Substitute.For<INetworkMonitor>());
        }

        [TearDown]
        public void TearDown()
        {
            _session?.Dispose();
        }

        [UnityTest]
        public IEnumerator When_incoming_video_requested_but_peer_not_publishing_expect_no_video_in_update_subscriptions()
            => When_incoming_video_requested_but_peer_not_publishing_expect_no_video_in_update_subscriptions_Async()
                .RunAsIEnumerator();

        private async Task
            When_incoming_video_requested_but_peer_not_publishing_expect_no_video_in_update_subscriptions_Async()
        {
            SetupCallWithRemoteParticipant("remote-session", publishedTracks: new[] { PublishTrackType.Audio });
            _session.UpdateIncomingVideoPreference("remote-session", IncomingVideoPreference.Enabled);
            _session.UpdateIncomingAudioRequested("remote-session", true);

            await SendUpdateSubscriptionsAsync();

            Assert.That(ContainsTrackType(_session.LastRequestedTracks, SfuTrackType.Video), Is.False,
                "Video must not be requested when the peer is not publishing it, even if incoming video is enabled.");
            Assert.That(ContainsTrackType(_session.LastRequestedTracks, SfuTrackType.Audio), Is.True,
                "Audio should still be requested when incoming audio is enabled.");
        }

        [UnityTest]
        public IEnumerator When_peer_publishes_video_expect_video_in_update_subscriptions()
            => When_peer_publishes_video_expect_video_in_update_subscriptions_Async().RunAsIEnumerator();

        private async Task When_peer_publishes_video_expect_video_in_update_subscriptions_Async()
        {
            var participant = SetupCallWithRemoteParticipant("remote-session",
                publishedTracks: new[] { PublishTrackType.Audio, PublishTrackType.Video });
            _session.UpdateIncomingVideoPreference("remote-session", IncomingVideoPreference.Enabled);

            await SendUpdateSubscriptionsAsync();

            Assert.That(ContainsTrackType(_session.LastRequestedTracks, SfuTrackType.Video), Is.True,
                "Video should be requested when the peer is publishing and incoming video is enabled.");
            Assert.That(ContainsTrackType(_session.LastRequestedTracks, SfuTrackType.ScreenShare), Is.False,
                "A camera publisher who is not sharing must not add a screenshare subscription.");
            Assert.That(participant.IsPublishingTrack(PublishTrackType.Video), Is.True,
                "Participant publish state should reflect the SFU published tracks.");
        }

        [UnityTest]
        public IEnumerator When_peer_publishes_screenshare_and_camera_video_is_off_expect_screenshare_subscription()
            => When_peer_publishes_screenshare_and_camera_video_is_off_expect_screenshare_subscription_Async()
                .RunAsIEnumerator();

        private async Task
            When_peer_publishes_screenshare_and_camera_video_is_off_expect_screenshare_subscription_Async()
        {
            var participant = SetupCallWithRemoteParticipant("remote-session",
                publishedTracks: new[] { PublishTrackType.Video, PublishTrackType.ScreenShare });
            AddRemoteParticipants(5);
            _session.UpdateIncomingVideoPreference("remote-session", IncomingVideoPreference.Disabled);

            await SendUpdateSubscriptionsAsync();

            var share = _session.LastRequestedTracks.Single(t => t.TrackType == SfuTrackType.ScreenShare);
            Assert.That(share.SessionId, Is.EqualTo("remote-session"),
                "The screenshare subscription must target the participant who is sharing.");
            Assert.That(share.Width, Is.EqualTo(1920u), "Default screenshare width is 1920.");
            Assert.That(share.Height, Is.EqualTo(1920u),
                "Default screenshare height is 1920 so portrait shares stay on the full layer.");
            Assert.That(ContainsTrackType(_session.LastRequestedTracks, SfuTrackType.Video), Is.False,
                "Camera video stays unsubscribed when incoming video is off, even if the peer is publishing it.");
            Assert.That(ContainsTrackType(_session.LastRequestedTracks, SfuTrackType.ScreenShareAudio), Is.False,
                "Screenshare video must not subscribe screenshare audio.");
            Assert.That(participant.IsScreenSharing, Is.True,
                "A remote participant publishing screenshare is sharing before the first frame.");
        }

        [UnityTest]
        public IEnumerator When_peer_publishes_screenshare_audio_expect_type_4_subscription_only()
            => When_peer_publishes_screenshare_audio_expect_type_4_subscription_only_Async().RunAsIEnumerator();

        private async Task When_peer_publishes_screenshare_audio_expect_type_4_subscription_only_Async()
        {
            SetupCallWithRemoteParticipant("remote-session",
                publishedTracks: new[] { PublishTrackType.ScreenShare, PublishTrackType.ScreenShareAudio });
            _session.UpdateIncomingAudioRequested("remote-session", false);

            await SendUpdateSubscriptionsAsync();

            Assert.That(ContainsTrackType(_session.LastRequestedTracks, SfuTrackType.ScreenShareAudio), Is.True,
                "Published screenshare audio is subscribed even when microphone audio is disabled.");
            Assert.That(ContainsTrackType(_session.LastRequestedTracks, SfuTrackType.Audio), Is.False,
                "Disabling incoming microphone audio still drops the microphone subscription.");
        }

        [UnityTest]
        public IEnumerator When_track_published_without_participant_dto_expect_video_in_follow_up_update_subscriptions()
            => When_track_published_without_participant_dto_expect_video_in_follow_up_update_subscriptions_Async()
                .RunAsIEnumerator();

        private async Task
            When_track_published_without_participant_dto_expect_video_in_follow_up_update_subscriptions_Async()
        {
            var participant = SetupCallWithRemoteParticipant("remote-session",
                publishedTracks: new[] { PublishTrackType.Audio });
            _session.UpdateIncomingVideoPreference("remote-session", IncomingVideoPreference.Enabled);

            await SendUpdateSubscriptionsAsync();
            Assert.That(ContainsTrackType(_session.LastRequestedTracks, SfuTrackType.Video), Is.False,
                "Late publish scenario should not include video before the TrackPublished event.");

            InvokeTrackPublished(new TrackPublished
            {
                UserId = "remote-user",
                SessionId = "remote-session",
                Type = SfuTrackType.Video,
            });

            await SendUpdateSubscriptionsAsync();

            Assert.That(participant.IsPublishingTrack(PublishTrackType.Video), Is.True,
                "TrackPublished without participant DTO must still update PublishedTracks.");
            Assert.That(ContainsTrackType(_session.LastRequestedTracks, SfuTrackType.Video), Is.True,
                "A follow-up UpdateSubscriptions must include video once the peer starts publishing.");
        }

        [UnityTest]
        public IEnumerator When_peer_unpublishes_video_expect_video_removed_from_update_subscriptions()
            => When_peer_unpublishes_video_expect_video_removed_from_update_subscriptions_Async()
                .RunAsIEnumerator();

        private async Task When_peer_unpublishes_video_expect_video_removed_from_update_subscriptions_Async()
        {
            var participant = SetupCallWithRemoteParticipant("remote-session",
                publishedTracks: new[] { PublishTrackType.Audio, PublishTrackType.Video });
            _session.UpdateIncomingVideoPreference("remote-session", IncomingVideoPreference.Enabled);
            _session.UpdateIncomingAudioRequested("remote-session", true);

            await SendUpdateSubscriptionsAsync();
            Assert.That(ContainsTrackType(_session.LastRequestedTracks, SfuTrackType.Video), Is.True,
                "Precondition: video should be subscribed while the peer is publishing.");
            Assert.That(ContainsTrackType(_session.LastRequestedTracks, SfuTrackType.Audio), Is.True,
                "Precondition: audio should be subscribed while the peer is publishing.");

            InvokeTrackUnpublished(new TrackUnpublished
            {
                UserId = "remote-user",
                SessionId = "remote-session",
                Type = SfuTrackType.Video,
            });

            await SendUpdateSubscriptionsAsync();

            Assert.That(participant.IsPublishingTrack(PublishTrackType.Video), Is.False,
                "TrackUnpublished without participant DTO must remove video from PublishedTracks.");
            Assert.That(ContainsTrackType(_session.LastRequestedTracks, SfuTrackType.Video), Is.False,
                "Remote camera mute must drop video from UpdateSubscriptions while incoming video remains enabled.");
            Assert.That(
                _session.LastRequestedTracks.Any(t =>
                    t.SessionId == "remote-session" && t.TrackType == SfuTrackType.Audio),
                Is.True,
                "Audio subscription should remain after the peer unpublishes video.");
        }

        [UnityTest]
        public IEnumerator When_livestream_has_one_host_and_twenty_viewers_expect_host_video_subscribed()
            => When_livestream_has_one_host_and_twenty_viewers_expect_host_video_subscribed_Async()
                .RunAsIEnumerator();

        private async Task When_livestream_has_one_host_and_twenty_viewers_expect_host_video_subscribed_Async()
        {
            var roster = new List<Participant>
            {
                CreateSfuParticipant("host-session", "host-user", SfuTrackType.Audio, SfuTrackType.Video)
            };
            for (var i = 0; i < 20; i++)
            {
                roster.Add(CreateSfuParticipant($"viewer-session-{i}", $"viewer-user-{i}"));
            }

            SetupJoinedCallFromSfuSnapshot(roster);

            await SendUpdateSubscriptionsAsync();

            var videoSessionIds = GetRequestedSessionIds(_session.LastRequest, SfuTrackType.Video);
            Assert.That(videoSessionIds, Is.EquivalentTo(new[] { "host-session" }),
                "Joining a livestream with 1 publishing host and 20 viewers must subscribe to the host camera.");
        }

        [UnityTest]
        public IEnumerator When_six_remote_participants_publish_video_expect_exactly_five_cameras_subscribed()
            => When_six_remote_participants_publish_video_expect_exactly_five_cameras_subscribed_Async()
                .RunAsIEnumerator();

        private async Task When_six_remote_participants_publish_video_expect_exactly_five_cameras_subscribed_Async()
        {
            var roster = CreatePublishingRemoteRoster(6);
            SetupJoinedCallFromSfuSnapshot(roster);

            await SendUpdateSubscriptionsAsync();

            var videoSessionIds = GetRequestedSessionIds(_session.LastRequest, SfuTrackType.Video);
            Assert.That(videoSessionIds, Has.Count.EqualTo(5),
                "Exactly five remote cameras must be auto-subscribed when six remotes publish.");
            Assert.That(videoSessionIds, Is.EquivalentTo(new[]
                {
                    "remote-0", "remote-1", "remote-2", "remote-3", "remote-4"
                }),
                "The first five publishing remotes should receive the initial auto-subscription slots.");
        }

        [UnityTest]
        public IEnumerator When_twelve_remote_participants_publish_video_expect_exactly_five_cameras_subscribed()
            => When_twelve_remote_participants_publish_video_expect_exactly_five_cameras_subscribed_Async()
                .RunAsIEnumerator();

        private async Task When_twelve_remote_participants_publish_video_expect_exactly_five_cameras_subscribed_Async()
        {
            var roster = CreatePublishingRemoteRoster(12);
            SetupJoinedCallFromSfuSnapshot(roster);

            await SendUpdateSubscriptionsAsync();

            var videoSessionIds = GetRequestedSessionIds(_session.LastRequest, SfuTrackType.Video);
            Assert.That(videoSessionIds, Has.Count.EqualTo(5),
                "Exactly five remote cameras must be auto-subscribed when twelve remotes publish.");
        }

        [UnityTest]
        public IEnumerator When_explicit_false_set_expect_veto_and_waiting_publisher_promoted()
            => When_explicit_false_set_expect_veto_and_waiting_publisher_promoted_Async().RunAsIEnumerator();

        private async Task When_explicit_false_set_expect_veto_and_waiting_publisher_promoted_Async()
        {
            SetupJoinedCallFromSfuSnapshot(CreatePublishingRemoteRoster(7));
            await SendUpdateSubscriptionsAsync();

            // Veto waiting remote-5 before freeing a slot, then veto auto-selected remote-0
            _session.UpdateIncomingVideoPreference("remote-5", IncomingVideoPreference.Disabled);
            _session.UpdateIncomingVideoPreference("remote-0", IncomingVideoPreference.Disabled);

            await SendUpdateSubscriptionsAsync();

            var videoSessionIds = GetRequestedSessionIds(_session.LastRequest, SfuTrackType.Video);
            Assert.That(videoSessionIds, Has.Count.EqualTo(5),
                "Explicit false on an auto-selected publisher must release its slot for refill.");
            Assert.That(videoSessionIds, Does.Not.Contain("remote-0"),
                "Explicit false on remote-0 must unsubscribe remote-0.");
            Assert.That(videoSessionIds, Does.Not.Contain("remote-5"),
                "Explicit false on waiting remote-5 must prevent remote-5 from being promoted.");
            Assert.That(videoSessionIds, Does.Contain("remote-6"),
                "Next non-vetoed waiting publisher remote-6 must be promoted into the freed slot.");
        }

        [UnityTest]
        public IEnumerator When_explicit_true_set_expect_can_exceed_five_without_consuming_auto_slot()
            => When_explicit_true_set_expect_can_exceed_five_without_consuming_auto_slot_Async().RunAsIEnumerator();

        private async Task When_explicit_true_set_expect_can_exceed_five_without_consuming_auto_slot_Async()
        {
            SetupJoinedCallFromSfuSnapshot(CreatePublishingRemoteRoster(7));
            await SendUpdateSubscriptionsAsync();

            // Explicit Enabled on waiting remote-5 exceeds 5
            _session.UpdateIncomingVideoPreference("remote-5", IncomingVideoPreference.Enabled);
            await SendUpdateSubscriptionsAsync();

            var videoSessionIds = GetRequestedSessionIds(_session.LastRequest, SfuTrackType.Video);
            Assert.That(videoSessionIds, Is.EquivalentTo(new[]
                {
                    "remote-0", "remote-1", "remote-2", "remote-3", "remote-4", "remote-5"
                }),
                "Explicit Enabled on waiting remote-5 must subscribe six cameras total.");

            // Explicit Enabled on auto-selected remote-0 frees its auto slot so remote-6 is also promoted
            _session.UpdateIncomingVideoPreference("remote-0", IncomingVideoPreference.Enabled);
            await SendUpdateSubscriptionsAsync();

            videoSessionIds = GetRequestedSessionIds(_session.LastRequest, SfuTrackType.Video);
            Assert.That(videoSessionIds, Is.EquivalentTo(new[]
                {
                    "remote-0", "remote-1", "remote-2", "remote-3", "remote-4", "remote-5", "remote-6"
                }),
                "Explicit true on an auto-selected publisher must not consume an auto slot, promoting remote-6.");
        }

        [UnityTest]
        public IEnumerator When_auto_selected_participant_leaves_expect_next_waiting_publisher_promoted()
            => When_auto_selected_participant_leaves_expect_next_waiting_publisher_promoted_Async().RunAsIEnumerator();

        private async Task When_auto_selected_participant_leaves_expect_next_waiting_publisher_promoted_Async()
        {
            SetupJoinedCallFromSfuSnapshot(CreatePublishingRemoteRoster(6));
            await SendUpdateSubscriptionsAsync();

            InvokeParticipantLeft(new ParticipantLeft
            {
                CallCid = "test:call",
                Participant = CreateSfuParticipant("remote-1", "user-1", SfuTrackType.Audio, SfuTrackType.Video)
            });

            await SendUpdateSubscriptionsAsync();

            var videoSessionIds = GetRequestedSessionIds(_session.LastRequest, SfuTrackType.Video);
            Assert.That(videoSessionIds, Is.EquivalentTo(new[]
                {
                    "remote-0", "remote-2", "remote-3", "remote-4", "remote-5"
                }),
                "When an auto-selected publisher leaves, the next waiting publisher must be promoted.");
        }

        [UnityTest]
        public IEnumerator When_auto_selected_participant_unpublishes_video_expect_next_waiting_publisher_promoted()
            => When_auto_selected_participant_unpublishes_video_expect_next_waiting_publisher_promoted_Async()
                .RunAsIEnumerator();

        private async Task
            When_auto_selected_participant_unpublishes_video_expect_next_waiting_publisher_promoted_Async()
        {
            SetupJoinedCallFromSfuSnapshot(CreatePublishingRemoteRoster(6));
            await SendUpdateSubscriptionsAsync();

            InvokeTrackUnpublished(new TrackUnpublished
            {
                UserId = "user-2",
                SessionId = "remote-2",
                Type = SfuTrackType.Video
            });

            await SendUpdateSubscriptionsAsync();

            var videoSessionIds = GetRequestedSessionIds(_session.LastRequest, SfuTrackType.Video);
            Assert.That(videoSessionIds, Is.EquivalentTo(new[]
                {
                    "remote-0", "remote-1", "remote-3", "remote-4", "remote-5"
                }),
                "When an auto-selected publisher unpublishes video, the next waiting publisher must be promoted.");

            // Republishing later must not evict the promoted sticky publisher
            InvokeTrackPublished(new TrackPublished
            {
                UserId = "user-2",
                SessionId = "remote-2",
                Type = SfuTrackType.Video
            });

            await SendUpdateSubscriptionsAsync();

            videoSessionIds = GetRequestedSessionIds(_session.LastRequest, SfuTrackType.Video);
            Assert.That(videoSessionIds, Is.EquivalentTo(new[]
                {
                    "remote-0", "remote-1", "remote-3", "remote-4", "remote-5"
                }),
                "Republishing must not evict sticky auto-selected publishers while all five slots are full.");
        }

        [UnityTest]
        public IEnumerator When_server_pauses_auto_selected_video_expect_no_churn_and_slot_retained()
            => When_server_pauses_auto_selected_video_expect_no_churn_and_slot_retained_Async().RunAsIEnumerator();

        private async Task When_server_pauses_auto_selected_video_expect_no_churn_and_slot_retained_Async()
        {
            SetupJoinedCallFromSfuSnapshot(CreatePublishingRemoteRoster(6));
            await SendUpdateSubscriptionsAsync();

            var callsAfterJoin = _session.UpdateSubscriptionsCallCount;
            var pausedParticipant = _session.ActiveCall.Participants.Single(p => p.SessionId == "remote-1");
            var publishedEvents = new List<(ParticipantMediaTrackKind Kind, bool Enabled)>();
            pausedParticipant.PublishedMediaStateChanged += (_, kind, enabled) => publishedEvents.Add((kind, enabled));

            InvokeInboundStateNotification(new InboundStateNotification
            {
                InboundVideoStates =
                {
                    new InboundVideoState
                    {
                        UserId = "user-1",
                        SessionId = "remote-1",
                        TrackType = SfuTrackType.Video,
                        Paused = true
                    }
                }
            });

            AdvanceTimePastDebounce();
            _session.Update();
            await Task.Yield();

            Assert.That(_session.UpdateSubscriptionsCallCount, Is.EqualTo(callsAfterJoin),
                "Server pause must not trigger an UpdateSubscriptions RPC or churn subscriptions.");
            Assert.That(pausedParticipant.IsVideoEnabled, Is.True,
                "Server pause must keep publisher IsVideoEnabled true.");
            Assert.That(publishedEvents, Is.Empty,
                "Server pause must not raise PublishedMediaStateChanged.");

            // Even when an unrelated subscription update runs, the server-paused publisher retains its auto slot
            _session.UpdateIncomingAudioRequested("remote-5", false);
            await SendUpdateSubscriptionsAsync();

            var videoSessionIds = GetRequestedSessionIds(_session.LastRequest, SfuTrackType.Video);
            Assert.That(videoSessionIds, Is.EquivalentTo(new[]
                {
                    "remote-0", "remote-1", "remote-2", "remote-3", "remote-4"
                }),
                "A server-paused publisher must retain its auto slot and must not be replaced by waiting remote-5.");
        }

        [UnityTest]
        public IEnumerator When_sixth_participant_shares_screen_in_full_call_expect_screenshare_independent_of_cap()
            => When_sixth_participant_shares_screen_in_full_call_expect_screenshare_independent_of_cap_Async()
                .RunAsIEnumerator();

        private async Task
            When_sixth_participant_shares_screen_in_full_call_expect_screenshare_independent_of_cap_Async()
        {
            var roster = CreatePublishingRemoteRoster(5);
            roster.Add(CreateSfuParticipant("remote-5", "user-5",
                SfuTrackType.Audio, SfuTrackType.Video, SfuTrackType.ScreenShare));
            SetupJoinedCallFromSfuSnapshot(roster);

            await SendUpdateSubscriptionsAsync();

            var videoSessionIds = GetRequestedSessionIds(_session.LastRequest, SfuTrackType.Video);
            var screenShareSessionIds = GetRequestedSessionIds(_session.LastRequest, SfuTrackType.ScreenShare);

            Assert.That(videoSessionIds, Is.EquivalentTo(new[]
                {
                    "remote-0", "remote-1", "remote-2", "remote-3", "remote-4"
                }),
                "Five remote cameras must remain subscribed.");
            Assert.That(screenShareSessionIds, Is.EquivalentTo(new[] { "remote-5" }),
                "Screen share must be subscribed independently of the five-camera auto-subscription cap.");
        }

        [UnityTest]
        public IEnumerator When_viewer_publishes_video_later_in_large_call_expect_auto_subscribed()
            => When_viewer_publishes_video_later_in_large_call_expect_auto_subscribed_Async().RunAsIEnumerator();

        private async Task When_viewer_publishes_video_later_in_large_call_expect_auto_subscribed_Async()
        {
            var roster = new List<Participant>();
            for (var i = 0; i < 10; i++)
            {
                roster.Add(CreateSfuParticipant($"viewer-{i}", $"viewer-user-{i}", SfuTrackType.Audio));
            }

            SetupJoinedCallFromSfuSnapshot(roster);
            await SendUpdateSubscriptionsAsync();

            Assert.That(GetRequestedSessionIds(_session.LastRequest, SfuTrackType.Video), Is.Empty,
                "No video should be requested while nobody is publishing video.");

            InvokeTrackPublished(new TrackPublished
            {
                UserId = "viewer-user-7",
                SessionId = "viewer-7",
                Type = SfuTrackType.Video
            });

            await SendUpdateSubscriptionsAsync();

            Assert.That(GetRequestedSessionIds(_session.LastRequest, SfuTrackType.Video),
                Is.EquivalentTo(new[] { "viewer-7" }),
                "A participant who starts publishing video later in a large call must be auto-subscribed.");
        }

        [UnityTest]
        public IEnumerator When_six_publishers_join_expect_sixth_reports_video_enabled_and_emits_media_events()
            => When_six_publishers_join_expect_sixth_reports_video_enabled_and_emits_media_events_Async()
                .RunAsIEnumerator();

        private async Task
            When_six_publishers_join_expect_sixth_reports_video_enabled_and_emits_media_events_Async()
        {
            SetupJoinedCallFromSfuSnapshot(CreatePublishingRemoteRoster(6));
            await SendUpdateSubscriptionsAsync();

            var sixth = _session.ActiveCall.Participants.Single(p => p.SessionId == "remote-5");
            Assert.That(sixth.VideoTrack, Is.Null,
                "Precondition: the sixth camera publisher is not subscribed while five slots are full.");
            Assert.That(sixth.IsVideoEnabled, Is.True,
                "The sixth camera publisher must report IsVideoEnabled true even when VideoTrack is null.");
            Assert.That(sixth.IsAudioEnabled, Is.True,
                "Remote publisher IsAudioEnabled must report published audio state even when AudioTrack is null.");
            Assert.That(sixth.IncomingVideoPreference, Is.EqualTo(IncomingVideoPreference.Auto),
                "Default IncomingVideoPreference must be Auto.");

            var publishedEvents = new List<(ParticipantMediaTrackKind Kind, bool Enabled, bool FlagAtCallback)>();
            var receivedTrackEvents = 0;
            sixth.PublishedMediaStateChanged += (p, kind, enabled) =>
                publishedEvents.Add((kind, enabled, p.IsVideoEnabled));
            sixth.TrackIsEnabledChanged += (_, _) => receivedTrackEvents++;

            InvokeTrackUnpublished(new TrackUnpublished
            {
                UserId = "user-5",
                SessionId = "remote-5",
                Type = SfuTrackType.Video
            });

            Assert.That(sixth.IsVideoEnabled, Is.False,
                "Unpublishing camera video must flip the sixth publisher's IsVideoEnabled to false.");
            Assert.That(publishedEvents, Is.EqualTo(new[] { (ParticipantMediaTrackKind.Video, false, false) }),
                "PublishedMediaStateChanged must fire with false even when VideoTrack is null.");
            Assert.That(receivedTrackEvents, Is.EqualTo(0),
                "TrackIsEnabledChanged must not fire when there is no received track.");

            InvokeTrackPublished(new TrackPublished
            {
                UserId = "user-5",
                SessionId = "remote-5",
                Type = SfuTrackType.Video
            });

            Assert.That(sixth.IsVideoEnabled, Is.True,
                "Republishing camera video must flip the sixth publisher's IsVideoEnabled back to true.");
            Assert.That(publishedEvents,
                Is.EqualTo(new[]
                {
                    (ParticipantMediaTrackKind.Video, false, false),
                    (ParticipantMediaTrackKind.Video, true, true)
                }),
                "PublishedMediaStateChanged must fire with true when the unsubscribed publisher re-enables video.");
            Assert.That(receivedTrackEvents, Is.EqualTo(0),
                "TrackIsEnabledChanged must still not fire while VideoTrack remains null.");
        }

        [UnityTest]
        public IEnumerator When_disabled_preference_returned_to_auto_expect_slot_eligibility_restored()
            => When_disabled_preference_returned_to_auto_expect_slot_eligibility_restored_Async().RunAsIEnumerator();

        private async Task When_disabled_preference_returned_to_auto_expect_slot_eligibility_restored_Async()
        {
            SetupJoinedCallFromSfuSnapshot(CreatePublishingRemoteRoster(3));
            await SendUpdateSubscriptionsAsync();

            var target = _session.ActiveCall.Participants.Single(p => p.SessionId == "remote-0");
            target.SetIncomingVideoPreference(IncomingVideoPreference.Disabled);
            Assert.That(target.IncomingVideoPreference, Is.EqualTo(IncomingVideoPreference.Disabled),
                "IncomingVideoPreference must reflect Disabled.");

            await SendUpdateSubscriptionsAsync();
            Assert.That(GetRequestedSessionIds(_session.LastRequest, SfuTrackType.Video),
                Is.EquivalentTo(new[] { "remote-1", "remote-2" }),
                "Disabled participant must be omitted from video subscriptions.");

            target.SetIncomingVideoPreference(IncomingVideoPreference.Auto);
            Assert.That(target.IncomingVideoPreference, Is.EqualTo(IncomingVideoPreference.Auto),
                "IncomingVideoPreference must return to Auto.");
            Assert.That(_session.ShouldSubscribeToRemoteVideo(target), Is.True,
                "Returning to Auto with open slots must reconcile immediately and re-select the participant.");

            await SendUpdateSubscriptionsAsync();
            Assert.That(GetRequestedSessionIds(_session.LastRequest, SfuTrackType.Video),
                Is.EquivalentTo(new[] { "remote-0", "remote-1", "remote-2" }),
                "Participant returned to Auto with open slots must be subscribed again.");
        }

        [UnityTest]
        public IEnumerator When_sixth_publisher_enabled_then_auto_expect_cap_of_five_restored_and_refill_eligible()
            => When_sixth_publisher_enabled_then_auto_expect_cap_of_five_restored_and_refill_eligible_Async()
                .RunAsIEnumerator();

        private async Task
            When_sixth_publisher_enabled_then_auto_expect_cap_of_five_restored_and_refill_eligible_Async()
        {
            SetupJoinedCallFromSfuSnapshot(CreatePublishingRemoteRoster(6));
            await SendUpdateSubscriptionsAsync();

            var sixth = _session.ActiveCall.Participants.Single(p => p.SessionId == "remote-5");
            sixth.SetIncomingVideoPreference(IncomingVideoPreference.Enabled);
            await SendUpdateSubscriptionsAsync();
            Assert.That(GetRequestedSessionIds(_session.LastRequest, SfuTrackType.Video), Has.Count.EqualTo(6),
                "Explicit Enabled on the sixth publisher must subscribe all six cameras.");

            sixth.SetIncomingVideoPreference(IncomingVideoPreference.Auto);
            Assert.That(_session.ShouldSubscribeToRemoteVideo(sixth), Is.False,
                "Returning the sixth publisher to Auto while five sticky slots are full must unsubscribe it immediately.");

            await SendUpdateSubscriptionsAsync();
            Assert.That(GetRequestedSessionIds(_session.LastRequest, SfuTrackType.Video),
                Is.EquivalentTo(new[] { "remote-0", "remote-1", "remote-2", "remote-3", "remote-4" }),
                "Auto cap must return to five without evicting sticky selections.");

            InvokeTrackUnpublished(new TrackUnpublished
            {
                UserId = "user-0",
                SessionId = "remote-0",
                Type = SfuTrackType.Video
            });
            await SendUpdateSubscriptionsAsync();
            Assert.That(GetRequestedSessionIds(_session.LastRequest, SfuTrackType.Video),
                Is.EquivalentTo(new[] { "remote-1", "remote-2", "remote-3", "remote-4", "remote-5" }),
                "Once a slot opens, the participant returned to Auto must be promoted into it.");
        }

        private async Task SendUpdateSubscriptionsAsync()
        {
            var expectedCount = _session.UpdateSubscriptionsCallCount + 1;
            AdvanceTimePastDebounce();
            _session.Update();

            await TestUtils.WaitUntilAsync(() => _session.UpdateSubscriptionsCallCount >= expectedCount,
                "UpdateSubscriptions RPC should be sent.");
        }

        private StreamVideoCallParticipant SetupCallWithRemoteParticipant(string remoteSessionId,
            IEnumerable<PublishTrackType> publishedTracks)
        {
            var call = CreateCallWithRemoteParticipant(_session, remoteSessionId, publishedTracks);
            _session.ActiveCall = call;
            return GetRemoteParticipant(call);
        }

        private void InvokeTrackPublished(TrackPublished trackPublished)
            => InvokeSfuHandler("OnSfuTrackPublished", trackPublished);

        private void InvokeTrackUnpublished(TrackUnpublished trackUnpublished)
            => InvokeSfuHandler("OnSfuTrackUnpublished", trackUnpublished);

        private void InvokeParticipantLeft(ParticipantLeft participantLeft)
            => InvokeSfuHandler("OnSfuParticipantLeft", participantLeft);

        private void InvokeInboundStateNotification(InboundStateNotification notification)
            => InvokeSfuHandler("OnSfuInboundStateNotification", notification);

        private void QueueTracksSubscriptionRequest()
        {
            var method = typeof(RtcSession).GetMethod("QueueTracksSubscriptionRequest",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(method, Is.Not.Null,
                $"Expected private method `QueueTracksSubscriptionRequest` on {nameof(RtcSession)}.");
            method.Invoke(_session, null);
        }

        private void SetupJoinedCallFromSfuSnapshot(IEnumerable<Participant> remoteParticipants,
            bool includeLocalParticipant = true)
        {
            _session.SessionId.Regenerate();
            var localSessionId = _session.SessionId.ToString();

            var cache = Substitute.For<ICache>();
            var context = CreateParticipantContext(_session, cache);

            CacheRepository<StreamVideoCallParticipant> participantRepo = null;
            participantRepo = new CacheRepository<StreamVideoCallParticipant>(
                uniqueId => new StreamVideoCallParticipant(uniqueId, participantRepo, context),
                cache);
            participantRepo.RegisterDtoIdMapping<StreamVideoCallParticipant, Participant>(dto => dto.SessionId);
            cache.CallParticipants.Returns(participantRepo);

            _session.SetCache(cache);

            var call = new StreamCall("test:call",
                Substitute.For<ICacheRepository<StreamCall>>(),
                context);
            _session.ActiveCall = call;

            var callState = new SfuCallState
            {
                ParticipantCount = new SfuParticipantCount()
            };

            if (includeLocalParticipant)
            {
                callState.Participants.Add(CreateSfuParticipant(localSessionId, "local-user",
                    SfuTrackType.Audio, SfuTrackType.Video));
            }

            foreach (var participant in remoteParticipants)
            {
                callState.Participants.Add(participant);
            }

            call.UpdateFromSfu(new JoinResponse { CallState = callState });

            // Mirror DoJoin's post-join subscription setup loop
            foreach (var participant in call.Participants)
            {
                if (!participant.IsLocalParticipant)
                {
                    _session.NotifyParticipantJoined(participant.SessionId);
                }
            }

            QueueTracksSubscriptionRequest();
        }

        private static List<Participant> CreatePublishingRemoteRoster(int count)
        {
            var roster = new List<Participant>(count);
            for (var i = 0; i < count; i++)
            {
                roster.Add(CreateSfuParticipant($"remote-{i}", $"user-{i}", SfuTrackType.Audio, SfuTrackType.Video));
            }

            return roster;
        }

        private static Participant CreateSfuParticipant(string sessionId, string userId,
            params SfuTrackType[] publishedTracks)
        {
            var participant = new Participant
            {
                SessionId = sessionId,
                UserId = userId,
                TrackLookupPrefix = $"prefix-{sessionId}"
            };
            foreach (var track in publishedTracks)
            {
                participant.PublishedTracks.Add(track);
            }

            return participant;
        }

        private static List<string> GetRequestedSessionIds(UpdateSubscriptionsRequest request, SfuTrackType trackType)
        {
            Assert.That(request, Is.Not.Null, "Expected a captured UpdateSubscriptionsRequest.");
            return request.Tracks
                .Where(t => t.TrackType == trackType)
                .Select(t => t.SessionId)
                .ToList();
        }

        private void InvokeSfuHandler(string methodName, object eventArg)
        {
            var method = typeof(RtcSession).GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(method, Is.Not.Null, $"Expected private handler `{methodName}` on {nameof(RtcSession)}.");
            method.Invoke(_session, new[] { eventArg });
        }

        private void AdvanceTimePastDebounce()
        {
            _currentTime += TrackSubscriptionDebounceTime + 0.01f;
        }

        private static bool ContainsTrackType(IReadOnlyList<CapturedTrackSubscription> tracks, SfuTrackType trackType)
            => tracks.Any(t => t.TrackType == trackType);

        private readonly struct CapturedTrackSubscription
        {
            public CapturedTrackSubscription(string sessionId, SfuTrackType trackType, uint width, uint height)
            {
                SessionId = sessionId;
                TrackType = trackType;
                Width = width;
                Height = height;
            }

            public string SessionId { get; }
            public SfuTrackType TrackType { get; }
            public uint Width { get; }
            public uint Height { get; }
        }

        private static StreamVideoCallParticipant GetRemoteParticipant(StreamCall call)
        {
            var callSession = (CallSession)typeof(StreamCall)
                .GetField("_session", BindingFlags.Instance | BindingFlags.NonPublic)
                .GetValue(call);
            var participants = (List<StreamVideoCallParticipant>)typeof(CallSession)
                .GetField("_participants", BindingFlags.Instance | BindingFlags.NonPublic)
                .GetValue(callSession);
            return participants.Single();
        }

        private static StreamCall CreateCallWithRemoteParticipant(RtcSession session, string remoteSessionId,
            IEnumerable<PublishTrackType> publishedTracks)
        {
            var call = new StreamCall("test:call",
                Substitute.For<ICacheRepository<StreamCall>>(),
                Substitute.For<IStatefulModelContext>());

            var participantContext = CreateParticipantContext(session);
            var participant = new StreamVideoCallParticipant(
                remoteSessionId,
                Substitute.For<ICacheRepository<StreamVideoCallParticipant>>(),
                participantContext);

            ((IUpdateableFrom<Participant, StreamVideoCallParticipant>)participant).UpdateFromDto(
                new Participant { SessionId = remoteSessionId, UserId = "remote-user" },
                participantContext.Cache);

            foreach (var publishedTrack in publishedTracks)
            {
                participant.AddPublishedTrack(publishedTrack);
            }

            var callSession = new CallSession();
            var participants = (List<StreamVideoCallParticipant>)typeof(CallSession)
                .GetField("_participants", BindingFlags.Instance | BindingFlags.NonPublic)
                .GetValue(callSession);
            participants.Add(participant);

            typeof(StreamCall)
                .GetField("_session", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(call, callSession);

            return call;
        }

        private void AddRemoteParticipants(int count)
        {
            var callSession = (CallSession)typeof(StreamCall)
                .GetField("_session", BindingFlags.Instance | BindingFlags.NonPublic)
                .GetValue(_session.ActiveCall);
            var participants = (List<StreamVideoCallParticipant>)typeof(CallSession)
                .GetField("_participants", BindingFlags.Instance | BindingFlags.NonPublic)
                .GetValue(callSession);
            for (var i = 0; i < count; i++)
            {
                var participant = new StreamVideoCallParticipant(
                    "extra-" + i,
                    Substitute.For<ICacheRepository<StreamVideoCallParticipant>>(),
                    CreateParticipantContext(_session));
                ((IUpdateableFrom<Participant, StreamVideoCallParticipant>)participant).UpdateFromDto(
                    new Participant { SessionId = "extra-" + i, UserId = "extra-user-" + i },
                    Substitute.For<ICache>());
                participants.Add(participant);
            }
        }

        private static IStatefulModelContext CreateParticipantContext(RtcSession session, ICache cache = null)
        {
            var context = Substitute.For<IStatefulModelContext>();
            context.Cache.Returns(cache ?? Substitute.For<ICache>());
            context.Logs.Returns(Substitute.For<ILogs>());
            context.Serializer.Returns(Substitute.For<ISerializer>());

            var client = Substitute.For<IInternalStreamVideoClient>();
            client.InternalLowLevelClient.Returns(CreateLowLevelClientShim(session));
            context.Client.Returns(client);

            return context;
        }

        private static StreamVideoLowLevelClient CreateLowLevelClientShim(RtcSession session)
        {
            var lowLevelClient = (StreamVideoLowLevelClient)RuntimeHelpers.GetUninitializedObject(
                typeof(StreamVideoLowLevelClient));

            foreach (var field in typeof(StreamVideoLowLevelClient).GetFields(
                         BindingFlags.Instance | BindingFlags.NonPublic))
            {
                if (field.FieldType == typeof(RtcSession))
                {
                    field.SetValue(lowLevelClient, session);
                }
            }

            return lowLevelClient;
        }

        private float _currentTime;
        private ITimeService _timeService;
        private PublishGatedVideoSubscriptionTestRtcSession _session;

        private const float TrackSubscriptionDebounceTime = 0.1f;

        private sealed class PublishGatedVideoSubscriptionTestRtcSession : RtcSession
        {
            public int UpdateSubscriptionsCallCount { get; private set; }
            public UpdateSubscriptionsRequest LastRequest { get; private set; }
            public IReadOnlyList<CapturedTrackSubscription> LastRequestedTracks { get; private set; }
                = Array.Empty<CapturedTrackSubscription>();

            public PublishGatedVideoSubscriptionTestRtcSession(ISfuWebSocketFactory sfuWebSocketFactory,
                Func<IStreamCall, HttpClient> httpClientFactory,
                ILogs logs, ISerializer serializer, ITimeService timeService,
                StreamVideoLowLevelClient lowLevelClient,
                IStreamClientConfig config, INetworkMonitor networkMonitor)
                : base(sfuWebSocketFactory, httpClientFactory, logs, serializer,
                    timeService, lowLevelClient, config, networkMonitor)
            {
            }

            protected override Task<UpdateSubscriptionsResponse> SendUpdateSubscriptionsAsync(
                UpdateSubscriptionsRequest request, CancellationToken cancellationToken)
            {
                UpdateSubscriptionsCallCount++;
                LastRequest = request;
                LastRequestedTracks = CaptureTrackSubscriptions(request);
                return Task.FromResult(new UpdateSubscriptionsResponse());
            }

            private static List<CapturedTrackSubscription> CaptureTrackSubscriptions(object request)
            {
                var result = new List<CapturedTrackSubscription>();
                var tracks = (IEnumerable)request.GetType()
                    .GetProperty("Tracks")!
                    .GetValue(request)!;

                foreach (var track in tracks)
                {
                    var trackType = (SfuTrackType)track.GetType()
                        .GetProperty("TrackType")!
                        .GetValue(track)!;
                    var sessionId = (string)track.GetType()
                        .GetProperty("SessionId")!
                        .GetValue(track)!;
                    var dimension = track.GetType().GetProperty("Dimension")?.GetValue(track);
                    uint width = 0;
                    uint height = 0;
                    if (dimension != null)
                    {
                        width = (uint)dimension.GetType().GetProperty("Width")!.GetValue(dimension)!;
                        height = (uint)dimension.GetType().GetProperty("Height")!.GetValue(dimension)!;
                    }

                    result.Add(new CapturedTrackSubscription(sessionId, trackType, width, height));
                }

                return result;
            }
        }
    }
}
#endif
