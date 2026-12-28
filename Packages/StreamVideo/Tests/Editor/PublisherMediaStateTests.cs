#if STREAM_TESTS_ENABLED
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Core.StatefulModels;
using StreamVideo.Core.StatefulModels.Tracks;
using StreamVideo.Tests.Shared;
using StreamVideo.v1.Sfu.Events;
using StreamVideo.v1.Sfu.Models;
using Unity.WebRTC;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Object = UnityEngine.Object;
using PublicTrackType = StreamVideo.Core.Models.Sfu.TrackType;
using SfuParticipant = StreamVideo.v1.Sfu.Models.Participant;
using SfuTrackType = StreamVideo.v1.Sfu.Models.TrackType;
using UiImage = UnityEngine.UIElements.Image;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for publisher-vs-received media state, <see cref="IStreamVideoCallParticipant.PublishedMediaStateChanged"/>,
    /// <see cref="IncomingVideoPreference"/>, and unsubscribe <see cref="StreamVideoTrack"/> cleanup on
    /// <see cref="StreamVideoCallParticipant"/>.
    /// </summary>
    internal sealed class PublisherMediaStateTests
    {
        [SetUp]
        public void SetUp()
        {
            _savedIgnoreFailingMessages = LogAssert.ignoreFailingMessages;
            LogAssert.ignoreFailingMessages = true;
            _harness = new RtcSessionRecoveryHarness();
            _createdObjects = new List<Object>();
            _disposables = new List<IDisposable>();
            EnsureWebRtcSyncContext();
        }

        [TearDown]
        public void TearDown()
        {
            for (var i = _disposables.Count - 1; i >= 0; i--)
            {
                _disposables[i]?.Dispose();
            }

            _disposables.Clear();
            _harness?.Dispose();
            _harness = null;

            for (var i = _createdObjects.Count - 1; i >= 0; i--)
            {
                if (_createdObjects[i] != null)
                {
                    Object.DestroyImmediate(_createdObjects[i]);
                }
            }

            _createdObjects.Clear();
            LogAssert.ignoreFailingMessages = _savedIgnoreFailingMessages;
        }

        [UnityTest]
        public IEnumerator When_server_pauses_video_and_screenshare_expect_publisher_flags_true_and_last_frame_held()
            => When_server_pauses_video_and_screenshare_expect_publisher_flags_true_and_last_frame_held_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_remote_publisher_turns_video_off_while_server_paused_expect_target_cleared_and_track_disposed()
            => When_remote_publisher_turns_video_off_while_server_paused_expect_target_cleared_and_track_disposed_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_preference_disabled_with_direct_targets_expect_video_track_disposed_and_fallback_preserved()
            => When_preference_disabled_with_direct_targets_expect_video_track_disposed_and_fallback_preserved_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_preference_disabled_with_managed_binding_expect_cleared_and_rebound_on_resubscribe()
            => When_preference_disabled_with_managed_binding_expect_cleared_and_rebound_on_resubscribe_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_enabled_sixth_publisher_returns_to_auto_expect_video_track_disposed_and_target_cleared()
            => When_enabled_sixth_publisher_returns_to_auto_expect_video_track_disposed_and_target_cleared_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_snapshot_unpublishes_video_expect_video_track_disposed_and_published_event_fired()
            => When_snapshot_unpublishes_video_expect_video_track_disposed_and_published_event_fired_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_remote_audio_state_changes_without_received_track_expect_flag_and_event_follow_publisher()
            => When_remote_audio_state_changes_without_received_track_expect_flag_and_event_follow_publisher_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_local_background_suspended_expect_flags_unchanged_and_no_published_media_event()
            => When_local_background_suspended_expect_flags_unchanged_and_no_published_media_event_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_participant_updated_changes_published_tracks_expect_sorted_participants_reordered()
            => When_participant_updated_changes_published_tracks_expect_sorted_participants_reordered_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_set_incoming_video_preference_called_off_main_thread_expect_invalid_operation_exception()
            => When_set_incoming_video_preference_called_off_main_thread_expect_invalid_operation_exception_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_track_published_snapshot_drops_other_track_expect_video_track_cleared_and_published_event_fired()
            => When_track_published_snapshot_drops_other_track_expect_video_track_cleared_and_published_event_fired_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_fast_preference_toggle_before_subscription_sent_expect_video_track_recovered()
            => When_fast_preference_toggle_before_subscription_sent_expect_video_track_recovered_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_fast_remote_unpublish_republish_before_subscription_sent_expect_video_track_recovered()
            => When_fast_remote_unpublish_republish_before_subscription_sent_expect_video_track_recovered_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_remote_participant_leaves_with_empty_snapshot_expect_no_spurious_published_media_events()
            => When_remote_participant_leaves_with_empty_snapshot_expect_no_spurious_published_media_events_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        private async Task When_server_pauses_video_and_screenshare_expect_publisher_flags_true_and_last_frame_held_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var remote = await AddRemoteParticipantAsync("remote-pause", "user-pause",
                SfuTrackType.Audio, SfuTrackType.Video, SfuTrackType.ScreenShare);

            var cameraMedia = TryCreateSendingVideoTrack(160, 90);
            var shareMedia = TryCreateSendingVideoTrack(320, 180);
            remote.SetTrack(PublicTrackType.Video, cameraMedia, out var videoTrack);
            remote.SetTrack(PublicTrackType.ScreenShare, shareMedia, out var shareTrack);

            var cameraRaw = CreateRawImage("PauseCameraRaw", initiallyEnabled: true);
            var shareUi = new UiImage();
            remote.VideoTrack.SetRenderTarget(cameraRaw);
            remote.ScreenShareTrack.SetRenderTarget(shareUi);
            remote.Update();

            Assert.That(cameraRaw.texture, Is.SameAs(cameraMedia.Texture),
                "Precondition: camera RawImage displays live frame.");
            Assert.That(shareUi.image, Is.SameAs(shareMedia.Texture),
                "Precondition: screen-share UI Toolkit Image displays live frame.");

            var publishedEvents = new List<(ParticipantMediaTrackKind Kind, bool Enabled)>();
            var receivedTrackEvents = new List<(IStreamTrack Track, bool Enabled)>();
            remote.PublishedMediaStateChanged += (_, kind, enabled) => publishedEvents.Add((kind, enabled));
            remote.TrackIsEnabledChanged += (_, track) => receivedTrackEvents.Add((track, track.IsEnabled));

            _harness.Sfu.EnqueueEvent(new SfuEvent
            {
                InboundStateNotification = new InboundStateNotification
                {
                    InboundVideoStates =
                    {
                        new InboundVideoState
                        {
                            UserId = "user-pause",
                            SessionId = "remote-pause",
                            TrackType = SfuTrackType.Video,
                            Paused = true
                        },
                        new InboundVideoState
                        {
                            UserId = "user-pause",
                            SessionId = "remote-pause",
                            TrackType = SfuTrackType.ScreenShare,
                            Paused = true
                        }
                    }
                }
            });
            await _harness.SettleAsync();
            remote.Update();

            Assert.That(videoTrack.IsPausedByServer, Is.True,
                "VideoTrack.IsPausedByServer must be true when SFU pauses video.");
            Assert.That(videoTrack.IsEnabled, Is.False,
                "VideoTrack.IsEnabled must be false while SFU-paused.");
            Assert.That(shareTrack.IsPausedByServer, Is.True,
                "ScreenShareTrack.IsPausedByServer must be true when SFU pauses screen share.");
            Assert.That(shareTrack.IsEnabled, Is.False,
                "ScreenShareTrack.IsEnabled must be false while SFU-paused.");

            Assert.That(remote.IsVideoEnabled, Is.True,
                "Participant IsVideoEnabled must stay true during SFU bandwidth pause.");
            Assert.That(remote.IsScreenSharing, Is.True,
                "Participant IsScreenSharing must stay true during SFU bandwidth pause.");
            Assert.That(publishedEvents, Is.Empty,
                "SFU pause must not raise PublishedMediaStateChanged.");
            Assert.That(receivedTrackEvents, Has.Count.EqualTo(2),
                "TrackIsEnabledChanged must fire once for each paused received track.");

            Assert.That(cameraRaw.texture, Is.SameAs(cameraMedia.Texture),
                "UNI-404: camera RawImage must hold the last rendered frame during SFU pause.");
            Assert.That(shareUi.image, Is.SameAs(shareMedia.Texture),
                "UNI-404: screen-share UI Toolkit Image must hold the last rendered frame during SFU pause.");
        }

        private async Task When_remote_publisher_turns_video_off_while_server_paused_expect_target_cleared_and_track_disposed_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var remote = await AddRemoteParticipantAsync("remote-unpub", "user-unpub",
                SfuTrackType.Audio, SfuTrackType.Video);

            var cameraMedia = TryCreateSendingVideoTrack(160, 90);
            remote.SetTrack(PublicTrackType.Video, cameraMedia, out _);

            var raw = CreateRawImage("UnpubCameraRaw", initiallyEnabled: true);
            remote.VideoTrack.SetRenderTarget(raw);
            remote.Update();
            Assert.That(raw.texture, Is.SameAs(cameraMedia.Texture),
                "Precondition: RawImage shows live video.");

            // Server pauses first -> frame stays held and TrackIsEnabledChanged fires once (false).
            remote.SetTrackPausedByServer(PublicTrackType.Video, true);
            remote.Update();
            Assert.That(raw.texture, Is.SameAs(cameraMedia.Texture),
                "Precondition: SFU pause holds last frame.");

            var publishedEvents = new List<(ParticipantMediaTrackKind Kind, bool Enabled, bool TrackNullAtCallback)>();
            var receivedTrackEvents = 0;
            remote.PublishedMediaStateChanged += (p, kind, enabled) =>
                publishedEvents.Add((kind, enabled, p.VideoTrack == null));
            remote.TrackIsEnabledChanged += (_, _) => receivedTrackEvents++;

            _harness.Sfu.EnqueueEvent(new SfuEvent
            {
                TrackUnpublished = new TrackUnpublished
                {
                    UserId = "user-unpub",
                    SessionId = "remote-unpub",
                    Type = SfuTrackType.Video
                }
            });
            await _harness.SettleAsync();

            Assert.That(remote.IsVideoEnabled, Is.False,
                "TrackUnpublished must set remote IsVideoEnabled to false.");
            Assert.That(remote.VideoTrack, Is.Null,
                "TrackUnpublished must dispose and clear VideoTrack.");
            Assert.That(ReferenceEquals(raw.texture, null), Is.True,
                "UNI-404/407: publisher turning camera off must clear the SDK-owned render target even when server-paused.");
            Assert.That(publishedEvents, Is.EqualTo(new[] { (ParticipantMediaTrackKind.Video, false, true) }),
                "PublishedMediaStateChanged must fire once with Video=false after VideoTrack is cleared.");
            Assert.That(receivedTrackEvents, Is.EqualTo(0),
                "Unpublishing an already server-paused track must not fire a spurious TrackIsEnabledChanged.");
        }

        private async Task When_preference_disabled_with_direct_targets_expect_video_track_disposed_and_fallback_preserved_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var remote = await AddRemoteParticipantAsync("remote-disable", "user-disable",
                SfuTrackType.Audio, SfuTrackType.Video);

            var media1 = TryCreateSendingVideoTrack(160, 90);
            remote.SetTrack(PublicTrackType.Video, media1, out _);

            var raw = CreateRawImage("DisableDirectRaw", initiallyEnabled: true);
            remote.VideoTrack.SetRenderTarget(raw);
            remote.Update();
            Assert.That(raw.texture, Is.SameAs(media1.Texture),
                "Precondition: RawImage renders SDK texture.");

            var publishedEvents = new List<(ParticipantMediaTrackKind Kind, bool Enabled)>();
            remote.PublishedMediaStateChanged += (_, kind, enabled) => publishedEvents.Add((kind, enabled));

            remote.SetIncomingVideoPreference(IncomingVideoPreference.Disabled);

            Assert.That(remote.IncomingVideoPreference, Is.EqualTo(IncomingVideoPreference.Disabled),
                "IncomingVideoPreference must reflect Disabled.");
            Assert.That(remote.VideoTrack, Is.Null,
                "Setting IncomingVideoPreference.Disabled must immediately dispose and null VideoTrack.");
            Assert.That(ReferenceEquals(raw.texture, null), Is.True,
                "Disposing VideoTrack on Disabled must clear SDK-owned RawImage texture to CLR null.");
            Assert.That(remote.IsVideoEnabled, Is.True,
                "Local unsubscribe (Disabled) must keep publisher IsVideoEnabled true.");
            Assert.That(publishedEvents, Is.Empty,
                "Changing IncomingVideoPreference must not raise PublishedMediaStateChanged.");

            // Verify app fallback texture is NOT cleared on Disabled.
            var fallback = new Texture2D(16, 16);
            _createdObjects.Add(fallback);
            var uiImage = new UiImage { image = fallback };

            remote.SetIncomingVideoPreference(IncomingVideoPreference.Enabled);
            var media2 = TryCreateSendingVideoTrack(160, 90);
            remote.SetTrack(PublicTrackType.Video, media2, out _);
            remote.VideoTrack.SetRenderTarget(uiImage);
            remote.Update();
            Assert.That(uiImage.image, Is.SameAs(media2.Texture),
                "Precondition: UI Toolkit Image renders live video.");

            // App replaces texture with its own fallback before disabling incoming video.
            uiImage.image = fallback;
            remote.SetIncomingVideoPreference(IncomingVideoPreference.Disabled);

            Assert.That(remote.VideoTrack, Is.Null,
                "Second Disabled must dispose and null VideoTrack.");
            Assert.That(uiImage.image, Is.SameAs(fallback),
                "UNI-407: disposing VideoTrack on Disabled must preserve an app-assigned fallback texture.");
        }

        private async Task When_preference_disabled_with_managed_binding_expect_cleared_and_rebound_on_resubscribe_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var remote = await AddRemoteParticipantAsync("remote-managed", "user-managed",
                SfuTrackType.Audio, SfuTrackType.Video);

            var media1 = TryCreateSendingVideoTrack(160, 90);
            var media2 = TryCreateSendingVideoTrack(320, 180);
            remote.SetTrack(PublicTrackType.Video, media1, out _);

            var fallback = new Texture2D(16, 16);
            _createdObjects.Add(fallback);
            var raw = CreateRawImage("DisableManagedRaw", initiallyEnabled: true);
            raw.texture = fallback;

            using var handle = remote.SetVideoRenderTarget(raw);
            Assert.That(raw.texture, Is.SameAs(media1.Texture),
                "Precondition: managed binding displays live video.");
            Assert.That(raw.enabled, Is.True,
                "Precondition: managed RawImage is enabled.");

            remote.SetIncomingVideoPreference(IncomingVideoPreference.Disabled);

            Assert.That(remote.VideoTrack, Is.Null,
                "Disabled must dispose and clear VideoTrack.");
            Assert.That(raw.texture, Is.SameAs(fallback),
                "UNI-410: managed binding must restore the captured app fallback texture when VideoTrack is disposed.");
            Assert.That(raw.enabled, Is.True,
                "UNI-410: managed RawImage must restore its initial enabled state when restoring a fallback texture.");
            Assert.That(remote.IsVideoEnabled, Is.True,
                "Publisher IsVideoEnabled must remain true while locally unsubscribed.");

            // Re-subscribe and attach a replacement track -> existing UNI-410 handle automatically resumes rendering.
            remote.SetIncomingVideoPreference(IncomingVideoPreference.Enabled);
            remote.SetTrack(PublicTrackType.Video, media2, out _);
            remote.Update();

            Assert.That(raw.texture, Is.SameAs(media2.Texture),
                "UNI-410: existing managed bind handle must automatically display the replacement track after re-subscribing.");
            Assert.That(raw.enabled, Is.True,
                "Managed RawImage must be enabled when replacement video arrives.");
        }

        private async Task When_enabled_sixth_publisher_returns_to_auto_expect_video_track_disposed_and_target_cleared_Async()
        {
            for (var i = 0; i < 6; i++)
            {
                _harness.Sfu.InitialParticipants.Add(new SfuParticipant
                {
                    SessionId = $"remote-{i}",
                    UserId = $"user-{i}",
                    TrackLookupPrefix = $"prefix-{i}",
                    PublishedTracks = { SfuTrackType.Audio, SfuTrackType.Video }
                });
            }

            var call = await _harness.ConnectAndJoinAsync();
            var sixth = (StreamVideoCallParticipant)call.Participants.Single(p => p.SessionId == "remote-5");

            // Explicitly subscribe the sixth publisher and attach a received video track.
            sixth.SetIncomingVideoPreference(IncomingVideoPreference.Enabled);
            var media = TryCreateSendingVideoTrack(160, 90);
            sixth.SetTrack(PublicTrackType.Video, media, out _);

            var raw = CreateRawImage("SixthAutoRaw", initiallyEnabled: true);
            sixth.VideoTrack.SetRenderTarget(raw);
            sixth.Update();
            Assert.That(raw.texture, Is.SameAs(media.Texture),
                "Precondition: explicitly enabled sixth publisher displays live video.");

            // Returning to Auto while five sticky slots are held by remote-0..remote-4 unsubscribes remote-5.
            sixth.SetIncomingVideoPreference(IncomingVideoPreference.Auto);

            Assert.That(sixth.IncomingVideoPreference, Is.EqualTo(IncomingVideoPreference.Auto),
                "Preference must be Auto.");
            Assert.That(sixth.VideoTrack, Is.Null,
                "Returning to Auto without an open auto slot must immediately dispose and clear VideoTrack.");
            Assert.That(ReferenceEquals(raw.texture, null), Is.True,
                "Losing subscription on Enabled -> Auto must clear the SDK-owned render target.");
            Assert.That(sixth.IsVideoEnabled, Is.True,
                "Sixth publisher IsVideoEnabled must remain true while publishing.");
        }

        private async Task When_snapshot_unpublishes_video_expect_video_track_disposed_and_published_event_fired_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var remote = await AddRemoteParticipantAsync("remote-snap", "user-snap",
                SfuTrackType.Audio, SfuTrackType.Video);

            var media = TryCreateSendingVideoTrack(160, 90);
            remote.SetTrack(PublicTrackType.Video, media, out _);

            var raw = CreateRawImage("SnapshotUnpubRaw", initiallyEnabled: true);
            remote.VideoTrack.SetRenderTarget(raw);
            remote.Update();
            Assert.That(raw.texture, Is.SameAs(media.Texture),
                "Precondition: RawImage renders live video.");

            var publishedEvents = new List<(ParticipantMediaTrackKind Kind, bool Enabled)>();
            remote.PublishedMediaStateChanged += (_, kind, enabled) => publishedEvents.Add((kind, enabled));

            _harness.Sfu.EnqueueEvent(new SfuEvent
            {
                ParticipantUpdated = new ParticipantUpdated
                {
                    Participant = new SfuParticipant
                    {
                        SessionId = "remote-snap",
                        UserId = "user-snap",
                        TrackLookupPrefix = "prefix-remote-snap",
                        PublishedTracks = { SfuTrackType.Audio }
                    }
                }
            });
            await _harness.SettleAsync();

            Assert.That(remote.IsVideoEnabled, Is.False,
                "ParticipantUpdated removing Video from PublishedTracks must set IsVideoEnabled to false.");
            Assert.That(remote.VideoTrack, Is.Null,
                "ParticipantUpdated removing Video must dispose and clear VideoTrack.");
            Assert.That(ReferenceEquals(raw.texture, null), Is.True,
                "ParticipantUpdated removing Video must clear SDK-owned render target.");
            Assert.That(publishedEvents, Is.EqualTo(new[] { (ParticipantMediaTrackKind.Video, false) }),
                "ParticipantUpdated removing Video must raise PublishedMediaStateChanged once.");
        }

        private async Task When_remote_audio_state_changes_without_received_track_expect_flag_and_event_follow_publisher_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var remote = await AddRemoteParticipantAsync("remote-audio", "user-audio", SfuTrackType.Audio);

            Assert.That(remote.AudioTrack, Is.Null,
                "Precondition: no received audio track is attached.");
            Assert.That(remote.IsAudioEnabled, Is.True,
                "Remote IsAudioEnabled must be true when Audio is in PublishedTracks even without AudioTrack.");

            var events = new List<(ParticipantMediaTrackKind Kind, bool Enabled)>();
            remote.PublishedMediaStateChanged += (_, kind, enabled) => events.Add((kind, enabled));

            _harness.Sfu.EnqueueEvent(new SfuEvent
            {
                TrackUnpublished = new TrackUnpublished
                {
                    UserId = "user-audio",
                    SessionId = "remote-audio",
                    Type = SfuTrackType.Audio
                }
            });
            await _harness.SettleAsync();

            Assert.That(remote.IsAudioEnabled, Is.False,
                "TrackUnpublished(Audio) must set IsAudioEnabled to false.");

            _harness.Sfu.EnqueueEvent(new SfuEvent
            {
                TrackPublished = new TrackPublished
                {
                    UserId = "user-audio",
                    SessionId = "remote-audio",
                    Type = SfuTrackType.Audio
                }
            });
            await _harness.SettleAsync();

            Assert.That(remote.IsAudioEnabled, Is.True,
                "TrackPublished(Audio) must set IsAudioEnabled back to true.");
            Assert.That(events,
                Is.EqualTo(new[]
                {
                    (ParticipantMediaTrackKind.Audio, false),
                    (ParticipantMediaTrackKind.Audio, true)
                }),
                "PublishedMediaStateChanged must fire for remote audio mute and unmute without a received track.");
        }

        private async Task When_local_background_suspended_expect_flags_unchanged_and_no_published_media_event_Async()
        {
            var call = await _harness.ConnectAndJoinAsync();
            var local = call.GetLocalParticipant();
            _harness.Client.EnableMobilePauseForTests();

            var events = new List<(ParticipantMediaTrackKind Kind, bool Enabled)>();
            local.PublishedMediaStateChanged += (_, kind, enabled) => events.Add((kind, enabled));

            _harness.Client.AudioDeviceManager.SetEnabled(true);
            _harness.Client.VideoDeviceManager.SetEnabled(true);
            await _harness.SettleAsync();

            Assert.That(local.IsAudioEnabled, Is.True, "Local IsAudioEnabled must be true after enabling mic.");
            Assert.That(local.IsVideoEnabled, Is.True, "Local IsVideoEnabled must be true after enabling camera.");
            Assert.That(events,
                Is.EqualTo(new[]
                {
                    (ParticipantMediaTrackKind.Audio, true),
                    (ParticipantMediaTrackKind.Video, true)
                }),
                "Enabling local mic and camera must emit PublishedMediaStateChanged.");

            events.Clear();

            // Mobile background pause and resume must preserve local IsAudioEnabled/IsVideoEnabled as true.
            _harness.Client.OnApplicationPause(true);
            Assert.That(_harness.Session.IsPublisherAudioPublished, Is.False,
                "Precondition: background pause suspends audio publishing.");
            Assert.That(_harness.Session.IsPublisherVideoPublished, Is.False,
                "Precondition: background pause suspends video publishing.");
            Assert.That(local.IsAudioEnabled, Is.True,
                "Mobile background suspension must keep local IsAudioEnabled true.");
            Assert.That(local.IsVideoEnabled, Is.True,
                "Mobile background suspension must keep local IsVideoEnabled true.");
            Assert.That(events, Is.Empty,
                "Mobile background pause must not raise PublishedMediaStateChanged.");

            _harness.Client.OnApplicationPause(false);
            Assert.That(local.IsAudioEnabled, Is.True,
                "Resuming from background must keep local IsAudioEnabled true.");
            Assert.That(local.IsVideoEnabled, Is.True,
                "Resuming from background must keep local IsVideoEnabled true.");
            Assert.That(events, Is.Empty,
                "Resuming from background must not raise PublishedMediaStateChanged.");

            _harness.Client.AudioDeviceManager.SetEnabled(false);
            _harness.Client.VideoDeviceManager.SetEnabled(false);
            await _harness.SettleAsync();

            Assert.That(local.IsAudioEnabled, Is.False, "Disabling local mic must set IsAudioEnabled to false.");
            Assert.That(local.IsVideoEnabled, Is.False, "Disabling local camera must set IsVideoEnabled to false.");
            Assert.That(events,
                Is.EqualTo(new[]
                {
                    (ParticipantMediaTrackKind.Audio, false),
                    (ParticipantMediaTrackKind.Video, false)
                }),
                "Disabling local mic and camera must emit PublishedMediaStateChanged.");
        }

        private async Task When_participant_updated_changes_published_tracks_expect_sorted_participants_reordered_Async()
        {
            var call = await _harness.ConnectAndJoinAsync();
            var first = await AddRemoteParticipantAsync("remote-sort-1", "user-sort-1", SfuTrackType.Audio);
            var second = await AddRemoteParticipantAsync("remote-sort-2", "user-sort-2", SfuTrackType.Audio);

            var initialOrder = call.SortedParticipants.Select(p => p.SessionId).ToList();
            Assert.That(initialOrder.IndexOf(first.SessionId), Is.LessThan(initialOrder.IndexOf(second.SessionId)),
                "Precondition: first joined audio-only participant sorts ahead of second.");

            var sortUpdatedCount = 0;
            call.SortedParticipantsUpdated += () => sortUpdatedCount++;

            _harness.Sfu.EnqueueEvent(new SfuEvent
            {
                ParticipantUpdated = new ParticipantUpdated
                {
                    Participant = new SfuParticipant
                    {
                        SessionId = second.SessionId,
                        UserId = second.UserId,
                        TrackLookupPrefix = second.TrackLookupPrefix,
                        PublishedTracks = { SfuTrackType.Audio, SfuTrackType.Video }
                    }
                }
            });
            await _harness.SettleAsync();

            var orderWithVideo = call.SortedParticipants.Select(p => p.SessionId).ToList();
            Assert.That(second.IsVideoEnabled, Is.True,
                "ParticipantUpdated adding Video must set IsVideoEnabled to true.");
            Assert.That(sortUpdatedCount, Is.EqualTo(1),
                "ParticipantUpdated changing published media state must raise SortedParticipantsUpdated.");
            Assert.That(orderWithVideo.IndexOf(second.SessionId), Is.LessThan(orderWithVideo.IndexOf(first.SessionId)),
                "Participant publishing video must sort ahead of audio-only participant.");

            _harness.Sfu.EnqueueEvent(new SfuEvent
            {
                ParticipantUpdated = new ParticipantUpdated
                {
                    Participant = new SfuParticipant
                    {
                        SessionId = second.SessionId,
                        UserId = second.UserId,
                        TrackLookupPrefix = second.TrackLookupPrefix,
                        PublishedTracks = { SfuTrackType.Audio }
                    }
                }
            });
            await _harness.SettleAsync();

            var orderAfterVideoOff = call.SortedParticipants.Select(p => p.SessionId).ToList();
            Assert.That(second.IsVideoEnabled, Is.False,
                "ParticipantUpdated removing Video must set IsVideoEnabled to false.");
            Assert.That(sortUpdatedCount, Is.EqualTo(2),
                "ParticipantUpdated removing Video must raise SortedParticipantsUpdated.");
            Assert.That(orderAfterVideoOff.IndexOf(first.SessionId), Is.LessThan(orderAfterVideoOff.IndexOf(second.SessionId)),
                "Removing Video must restore the original participant sort order.");
        }

        private async Task When_set_incoming_video_preference_called_off_main_thread_expect_invalid_operation_exception_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var remote = await AddRemoteParticipantAsync("remote-thread", "user-thread", SfuTrackType.Video);

            Exception thrown = null;
            await Task.Run(() =>
            {
                try
                {
                    remote.SetIncomingVideoPreference(IncomingVideoPreference.Disabled);
                }
                catch (Exception ex)
                {
                    thrown = ex;
                }
            });

            Assert.That(thrown, Is.TypeOf<InvalidOperationException>(),
                "Calling SetIncomingVideoPreference off the Unity main thread must throw InvalidOperationException.");
            Assert.That(remote.IncomingVideoPreference, Is.EqualTo(IncomingVideoPreference.Auto),
                "Rejected off-main-thread call must not mutate IncomingVideoPreference.");
        }

        private async Task When_track_published_snapshot_drops_other_track_expect_video_track_cleared_and_published_event_fired_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var remote = await AddRemoteParticipantAsync("remote-pub-drop", "user-pub-drop", SfuTrackType.Video);

            var media = TryCreateSendingVideoTrack(160, 90);
            remote.SetTrack(PublicTrackType.Video, media, out _);

            var raw = CreateRawImage("PubDropRaw", initiallyEnabled: true);
            remote.VideoTrack.SetRenderTarget(raw);
            remote.Update();
            Assert.That(raw.texture, Is.SameAs(media.Texture),
                "Precondition: RawImage displays live video.");

            var publishedEvents = new List<(ParticipantMediaTrackKind Kind, bool Enabled)>();
            remote.PublishedMediaStateChanged += (_, kind, enabled) => publishedEvents.Add((kind, enabled));

            _harness.Sfu.EnqueueEvent(new SfuEvent
            {
                TrackPublished = new TrackPublished
                {
                    UserId = remote.UserId,
                    SessionId = remote.SessionId,
                    Type = SfuTrackType.Audio,
                    Participant = new SfuParticipant
                    {
                        SessionId = remote.SessionId,
                        UserId = remote.UserId,
                        TrackLookupPrefix = remote.TrackLookupPrefix,
                        PublishedTracks = { SfuTrackType.Audio }
                    }
                }
            });
            await _harness.SettleAsync();

            Assert.That(remote.IsAudioEnabled, Is.True,
                "TrackPublished(Audio) must mark Audio as enabled.");
            Assert.That(remote.IsVideoEnabled, Is.False,
                "Embedded snapshot dropping Video must mark Video as disabled.");
            Assert.That(remote.VideoTrack, Is.Null,
                "Embedded snapshot dropping Video on TrackPublished must dispose and clear VideoTrack.");
            Assert.That(ReferenceEquals(raw.texture, null), Is.True,
                "Embedded snapshot dropping Video on TrackPublished must clear SDK-owned render target.");
            Assert.That(publishedEvents,
                Is.EqualTo(new[]
                {
                    (ParticipantMediaTrackKind.Audio, true),
                    (ParticipantMediaTrackKind.Video, false)
                }),
                "PublishedMediaStateChanged must report both the added Audio track and the dropped Video track.");
        }

        private async Task When_fast_preference_toggle_before_subscription_sent_expect_video_track_recovered_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var remote = await AddRemoteParticipantAsync("remote-fast-pref", "user-fast-pref",
                SfuTrackType.Audio, SfuTrackType.Video);
            await _harness.AdvanceSecondsAsync(0.2);

            var media = TryCreateSendingVideoTrack(160, 90);
            remote.SetTrack(PublicTrackType.Video, media, out _);

            var raw = CreateRawImage("FastPrefRaw", initiallyEnabled: false);
            using var handle = remote.SetVideoRenderTarget(raw);
            Assert.That(raw.texture, Is.SameAs(media.Texture),
                "Precondition: managed binding displays live video.");

            // Fast toggle Disabled -> Enabled before UpdateSubscriptions sends an unsubscribe to the SFU.
            remote.SetIncomingVideoPreference(IncomingVideoPreference.Disabled);
            Assert.That(remote.VideoTrack, Is.Null,
                "Disabled must clear VideoTrack immediately.");
            Assert.That(ReferenceEquals(raw.texture, null), Is.True,
                "Disabled must clear RawImage immediately.");

            remote.SetIncomingVideoPreference(IncomingVideoPreference.Enabled);
            remote.Update();

            Assert.That(remote.VideoTrack, Is.Not.Null,
                "Re-enabling before an unsubscribe RPC reaches the SFU must recover the still-live VideoTrack.");
            Assert.That(raw.texture, Is.SameAs(media.Texture),
                "Managed binding must resume displaying video after fast preference recovery.");

            // Once UpdateSubscriptions actually sends without this participant's Video, do NOT re-attach the old track.
            remote.SetIncomingVideoPreference(IncomingVideoPreference.Disabled);
            await _harness.AdvanceSecondsAsync(0.2);
            Assert.That(remote.VideoTrack, Is.Null,
                "VideoTrack must remain null after unsubscribe RPC is sent.");

            remote.SetIncomingVideoPreference(IncomingVideoPreference.Enabled);
            Assert.That(remote.VideoTrack, Is.Null,
                "After the SFU has been sent an unsubscribe, re-enabling must wait for a fresh OnTrack instead of reattaching the unsubscribed track.");
        }

        private async Task When_fast_remote_unpublish_republish_before_subscription_sent_expect_video_track_recovered_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var remote = await AddRemoteParticipantAsync("remote-fast-unpub", "user-fast-unpub",
                SfuTrackType.Audio, SfuTrackType.Video);
            await _harness.AdvanceSecondsAsync(0.2);

            var media = TryCreateSendingVideoTrack(160, 90);
            remote.SetTrack(PublicTrackType.Video, media, out _);

            var raw = CreateRawImage("FastUnpubRaw", initiallyEnabled: false);
            using var handle = remote.SetVideoRenderTarget(raw);
            Assert.That(raw.texture, Is.SameAs(media.Texture),
                "Precondition: managed binding displays live video.");

            var publishedEvents = new List<(ParticipantMediaTrackKind Kind, bool Enabled)>();
            remote.PublishedMediaStateChanged += (_, kind, enabled) => publishedEvents.Add((kind, enabled));

            // Enqueue unpublish and republish back-to-back before UpdateSubscriptions sends an unsubscribe.
            _harness.Sfu.EnqueueEvent(new SfuEvent
            {
                TrackUnpublished = new TrackUnpublished
                {
                    UserId = remote.UserId,
                    SessionId = remote.SessionId,
                    Type = SfuTrackType.Video
                }
            });
            _harness.Sfu.EnqueueEvent(new SfuEvent
            {
                TrackPublished = new TrackPublished
                {
                    UserId = remote.UserId,
                    SessionId = remote.SessionId,
                    Type = SfuTrackType.Video
                }
            });
            await _harness.SettleAsync();
            remote.Update();

            Assert.That(remote.IsVideoEnabled, Is.True,
                "IsVideoEnabled must be true after republish.");
            Assert.That(remote.VideoTrack, Is.Not.Null,
                "Fast remote unpublish/republish before unsubscribe RPC must recover the still-live VideoTrack.");
            Assert.That(raw.texture, Is.SameAs(media.Texture),
                "Managed binding must resume rendering after fast unpublish/republish recovery.");
            Assert.That(publishedEvents,
                Is.EqualTo(new[]
                {
                    (ParticipantMediaTrackKind.Video, false),
                    (ParticipantMediaTrackKind.Video, true)
                }),
                "PublishedMediaStateChanged must reflect both the unpublish and republish transitions.");
        }

        private async Task When_remote_participant_leaves_with_empty_snapshot_expect_no_spurious_published_media_events_Async()
        {
            var call = await _harness.ConnectAndJoinAsync();
            var remote = await AddRemoteParticipantAsync("remote-leave", "user-leave",
                SfuTrackType.Audio, SfuTrackType.Video);

            var media = TryCreateSendingVideoTrack(160, 90);
            remote.SetTrack(PublicTrackType.Video, media, out _);

            var publishedEvents = new List<(ParticipantMediaTrackKind Kind, bool Enabled)>();
            remote.PublishedMediaStateChanged += (_, kind, enabled) => publishedEvents.Add((kind, enabled));

            var leftSessionIds = new List<string>();
            call.ParticipantLeft += (sessionId, _) => leftSessionIds.Add(sessionId);

            _harness.Sfu.EnqueueEvent(new SfuEvent
            {
                ParticipantLeft = new ParticipantLeft
                {
                    CallCid = call.Cid,
                    Participant = new SfuParticipant
                    {
                        SessionId = remote.SessionId,
                        UserId = remote.UserId
                    }
                }
            });
            await _harness.SettleAsync();

            Assert.That(leftSessionIds, Is.EqualTo(new[] { remote.SessionId }),
                "ParticipantLeft must fire for the departing participant.");
            Assert.That(call.Participants.Any(p => p.SessionId == remote.SessionId), Is.False,
                "Departing participant must be removed from call.Participants.");
            Assert.That(publishedEvents, Is.Empty,
                "ParticipantLeft with an empty PublishedTracks snapshot must not fire spurious PublishedMediaStateChanged events.");
        }

        private async Task<StreamVideoCallParticipant> AddRemoteParticipantAsync(
            string sessionId,
            string userId,
            params SfuTrackType[] publishedTracks)
        {
            var activeCall = _harness.Session.ActiveCall;
            var sfuParticipant = new SfuParticipant
            {
                SessionId = sessionId,
                UserId = userId,
                TrackLookupPrefix = "prefix-" + sessionId,
            };
            foreach (var track in publishedTracks)
            {
                sfuParticipant.PublishedTracks.Add(track);
            }

            _harness.Sfu.EnqueueEvent(new SfuEvent
            {
                ParticipantJoined = new ParticipantJoined
                {
                    CallCid = activeCall.Cid,
                    Participant = sfuParticipant,
                },
            });
            await _harness.SettleAsync();
            return (StreamVideoCallParticipant)activeCall.Participants.Single(p => p.SessionId == sessionId);
        }

        private VideoStreamTrack TryCreateSendingVideoTrack(int width, int height)
        {
            try
            {
                var format = WebRTC.GetSupportedGraphicsFormat(SystemInfo.graphicsDeviceType);
                var rt = new RenderTexture(width, height, 0, format);
                rt.Create();
                _createdObjects.Add(rt);
                var track = new VideoStreamTrack(rt);
                _disposables.Add(track);
                return track;
            }
            catch (Exception exception)
            {
                Assert.Ignore(
                    "VideoStreamTrack cannot be constructed in this Editor session (" +
                    exception.GetType().Name + ": " + exception.Message + ").");
                return null;
            }
        }

        private RawImage CreateRawImage(string name, bool initiallyEnabled)
        {
            var go = new GameObject(name);
            _createdObjects.Add(go);
            var raw = go.AddComponent<RawImage>();
            raw.enabled = initiallyEnabled;
            return raw;
        }

        private static void EnsureWebRtcSyncContext()
        {
            var field = typeof(WebRTC).GetField("s_syncContext", BindingFlags.NonPublic | BindingFlags.Static);
            if (field == null || field.GetValue(null) != null)
            {
                return;
            }

            field.SetValue(null, new InlineSynchronizationContext());
        }

        private sealed class InlineSynchronizationContext : SynchronizationContext
        {
            public override void Post(SendOrPostCallback callback, object state) => callback(state);

            public override void Send(SendOrPostCallback callback, object state) => callback(state);
        }

        private RtcSessionRecoveryHarness _harness;
        private List<Object> _createdObjects;
        private List<IDisposable> _disposables;
        private bool _savedIgnoreFailingMessages;
    }
}
#endif
