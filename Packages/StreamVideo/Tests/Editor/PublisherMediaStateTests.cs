#if STREAM_TESTS_ENABLED
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using StreamVideo.Core.InternalDTO.Events;
using StreamVideo.Core.InternalDTO.Responses;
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
using SfuCallState = StreamVideo.v1.Sfu.Models.CallState;
using SfuError = StreamVideo.v1.Sfu.Models.Error;
using SfuParticipant = StreamVideo.v1.Sfu.Models.Participant;
using SfuParticipantCount = StreamVideo.v1.Sfu.Models.ParticipantCount;
using SfuTrackType = StreamVideo.v1.Sfu.Models.TrackType;
using UiImage = UnityEngine.UIElements.Image;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for publisher-vs-received media state, <see cref="IncomingVideoPreference"/>, and unsubscribe
    /// <see cref="StreamVideoTrack"/> cleanup on <see cref="StreamVideoCallParticipant"/>.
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
        public IEnumerator When_snapshot_unpublishes_video_expect_video_track_disposed_and_target_cleared()
            => When_snapshot_unpublishes_video_expect_video_track_disposed_and_target_cleared_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_remote_audio_state_changes_without_received_track_expect_flag_follows_publisher()
            => When_remote_audio_state_changes_without_received_track_expect_flag_follows_publisher_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_local_background_suspended_expect_flags_unchanged()
            => When_local_background_suspended_expect_flags_unchanged_Async()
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
        public IEnumerator When_track_published_snapshot_drops_other_track_expect_video_track_cleared()
            => When_track_published_snapshot_drops_other_track_expect_video_track_cleared_Async()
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
        public IEnumerator When_remote_participant_leaves_with_empty_snapshot_expect_no_spurious_track_events()
            => When_remote_participant_leaves_with_empty_snapshot_expect_no_spurious_track_events_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_late_video_stream_arrives_for_unselected_auto_or_unpublished_participant_expect_no_zombie_track_and_recovery_on_resubscribe()
            => When_late_video_stream_arrives_for_unselected_auto_or_unpublished_participant_expect_no_zombie_track_and_recovery_on_resubscribe_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_reconnect_join_response_changes_published_tracks_expect_track_event_sees_full_roster_and_preserves_other_slots()
            => When_reconnect_join_response_changes_published_tracks_expect_track_event_sees_full_roster_and_preserves_other_slots_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_reenabling_while_unsubscribe_rpc_in_flight_expect_detached_track_not_reattached_and_error_recovers()
            => When_reenabling_while_unsubscribe_rpc_in_flight_expect_detached_track_not_reattached_and_error_recovers_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_auto_slot_freed_by_unpublish_expect_waiting_detached_track_reattached()
            => When_auto_slot_freed_by_unpublish_expect_waiting_detached_track_reattached_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_reconnect_join_response_stops_multiple_videos_with_reentrant_preference_call_expect_all_track_events_fired()
            => When_reconnect_join_response_stops_multiple_videos_with_reentrant_preference_call_expect_all_track_events_fired_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_auto_slot_freed_by_coordinator_participant_left_expect_waiting_detached_track_reattached()
            => When_auto_slot_freed_by_coordinator_participant_left_expect_waiting_detached_track_reattached_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_remote_republishes_video_after_unsubscribe_rpc_succeeds_expect_video_track_recovered_on_resubscribe()
            => When_remote_republishes_video_after_unsubscribe_rpc_succeeds_expect_video_track_recovered_on_resubscribe_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_fresh_ontrack_arrives_before_resubscribe_rpc_completes_expect_no_double_track_added_and_new_track_kept()
            => When_fresh_ontrack_arrives_before_resubscribe_rpc_completes_expect_no_double_track_added_and_new_track_kept_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_detached_video_track_ends_before_resubscribe_expect_stale_entry_discarded_and_track_stays_null()
            => When_detached_video_track_ends_before_resubscribe_expect_stale_entry_discarded_and_track_stays_null_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_detached_video_track_reports_ended_while_resubscribe_in_flight_expect_sync_prunes_entry_and_track_stays_null()
            => When_detached_video_track_reports_ended_while_resubscribe_in_flight_expect_sync_prunes_entry_and_track_stays_null_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_resubscribe_rpc_returns_error_expect_video_track_stays_null_until_retry_succeeds()
            => When_resubscribe_rpc_returns_error_expect_video_track_stays_null_until_retry_succeeds_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_disabled_again_while_resubscribe_rpc_in_flight_expect_stale_resubscribe_does_not_reattach_and_unsubscribes()
            => When_disabled_again_while_resubscribe_rpc_in_flight_expect_stale_resubscribe_does_not_reattach_and_unsubscribes_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_auto_slot_opens_after_sixth_publisher_unsubscribed_expect_promoted_participant_recovers_on_resubscribe()
            => When_auto_slot_opens_after_sixth_publisher_unsubscribed_expect_promoted_participant_recovers_on_resubscribe_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_reentrant_preference_disable_inside_resubscribe_track_added_expect_followup_unsubscribe_runs_and_other_tracks_reattach()
            => When_reentrant_preference_disable_inside_resubscribe_track_added_expect_followup_unsubscribe_runs_and_other_tracks_reattach_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_fast_reconnect_join_response_republishes_unsubscribed_video_expect_video_track_recovered()
            => When_fast_reconnect_join_response_republishes_unsubscribed_video_expect_video_track_recovered_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_fast_reconnect_snapshot_drops_video_expect_retained_remote_disabled_and_both_events_fired()
            => When_fast_reconnect_snapshot_drops_video_expect_retained_remote_disabled_and_both_events_fired_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_track_unpublished_before_set_track_expect_track_disabled_inside_track_added()
            => When_track_unpublished_before_set_track_expect_track_disabled_inside_track_added_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_remote_track_published_or_unpublished_expect_event_handlers_see_committed_published_tracks()
            => When_remote_track_published_or_unpublished_expect_event_handlers_see_committed_published_tracks_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_server_pause_toggles_expect_track_is_enabled_changed_only_on_effective_transitions()
            => When_server_pause_toggles_expect_track_is_enabled_changed_only_on_effective_transitions_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_pending_track_buffered_expect_fast_reconnect_preserves_and_rejoin_purges()
            => When_pending_track_buffered_expect_fast_reconnect_preserves_and_rejoin_purges_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_coordinator_created_participant_receives_first_participant_updated_expect_sort_and_video_subscription_reconciled()
            => When_coordinator_created_participant_receives_first_participant_updated_expect_sort_and_video_subscription_reconciled_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_coordinator_created_participant_receives_participant_joined_expect_sort_and_video_subscription_reconciled()
            => When_coordinator_created_participant_receives_participant_joined_expect_sort_and_video_subscription_reconciled_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_fast_reconnect_snapshot_changes_published_tracks_expect_sorted_participants_reordered()
            => When_fast_reconnect_snapshot_changes_published_tracks_expect_sorted_participants_reordered_Async()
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

            var receivedTrackEvents = new List<(IStreamTrack Track, bool Enabled)>();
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

            var receivedTrackEvents = 0;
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

            remote.SetIncomingVideoPreference(IncomingVideoPreference.Disabled);

            Assert.That(remote.IncomingVideoPreference, Is.EqualTo(IncomingVideoPreference.Disabled),
                "IncomingVideoPreference must reflect Disabled.");
            Assert.That(remote.VideoTrack, Is.Null,
                "Setting IncomingVideoPreference.Disabled must immediately dispose and null VideoTrack.");
            Assert.That(ReferenceEquals(raw.texture, null), Is.True,
                "Disposing VideoTrack on Disabled must clear SDK-owned RawImage texture to CLR null.");
            Assert.That(remote.IsVideoEnabled, Is.True,
                "Local unsubscribe (Disabled) must keep publisher IsVideoEnabled true.");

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

        private async Task When_snapshot_unpublishes_video_expect_video_track_disposed_and_target_cleared_Async()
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
        }

        private async Task When_remote_audio_state_changes_without_received_track_expect_flag_follows_publisher_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var remote = await AddRemoteParticipantAsync("remote-audio", "user-audio", SfuTrackType.Audio);

            Assert.That(remote.AudioTrack, Is.Null,
                "Precondition: no received audio track is attached.");
            Assert.That(remote.IsAudioEnabled, Is.True,
                "Remote IsAudioEnabled must be true when Audio is in PublishedTracks even without AudioTrack.");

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
        }

        private async Task When_local_background_suspended_expect_flags_unchanged_Async()
        {
            var call = await _harness.ConnectAndJoinAsync();
            var local = call.GetLocalParticipant();
            _harness.Client.EnableMobilePauseForTests();

            _harness.Client.AudioDeviceManager.SetEnabled(true);
            _harness.Client.VideoDeviceManager.SetEnabled(true);
            await _harness.SettleAsync();

            Assert.That(local.IsAudioEnabled, Is.True, "Local IsAudioEnabled must be true after enabling mic.");
            Assert.That(local.IsVideoEnabled, Is.True, "Local IsVideoEnabled must be true after enabling camera.");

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

            _harness.Client.OnApplicationPause(false);
            Assert.That(local.IsAudioEnabled, Is.True,
                "Resuming from background must keep local IsAudioEnabled true.");
            Assert.That(local.IsVideoEnabled, Is.True,
                "Resuming from background must keep local IsVideoEnabled true.");

            _harness.Client.AudioDeviceManager.SetEnabled(false);
            _harness.Client.VideoDeviceManager.SetEnabled(false);
            await _harness.SettleAsync();

            Assert.That(local.IsAudioEnabled, Is.False, "Disabling local mic must set IsAudioEnabled to false.");
            Assert.That(local.IsVideoEnabled, Is.False, "Disabling local camera must set IsVideoEnabled to false.");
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

        private async Task When_track_published_snapshot_drops_other_track_expect_video_track_cleared_Async()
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

            // Once UpdateSubscriptions succeeds without this participant's Video, re-enabling waits for the
            // follow-up re-subscribe RPC and then reattaches the live track with requireFreshFrame upgraded to true.
            remote.SetIncomingVideoPreference(IncomingVideoPreference.Disabled);
            await _harness.AdvanceSecondsAsync(0.2);
            Assert.That(remote.VideoTrack, Is.Null,
                "VideoTrack must remain null after unsubscribe RPC succeeds.");
            Assert.That(GetDetachedVideoTrackUnsubscribedOnSfu(remote.SessionId), Is.True,
                "Successful unsubscribe RPC must mark the detached entry as unsubscribed on the SFU.");
            Assert.That(GetDetachedVideoTrackRequireFreshFrame(remote.SessionId), Is.True,
                "Successful unsubscribe RPC must upgrade RequireFreshFrame so pre-unsubscribe frames cannot flash.");

            var trackAddedCount = 0;
            remote.TrackAdded += (_, _) => trackAddedCount++;

            var resubscribeGate = _harness.Sfu.GateNextUpdateSubscriptions();
            try
            {
                remote.SetIncomingVideoPreference(IncomingVideoPreference.Enabled);
                Assert.That(remote.VideoTrack, Is.Null,
                    "After the SFU confirmed an unsubscribe, re-enabling must wait for the follow-up re-subscribe RPC before reattaching.");
                Assert.That(trackAddedCount, Is.EqualTo(0),
                    "TrackAdded must not fire before the re-subscribe RPC completes.");

                await _harness.AdvanceSecondsAsync(0.2);
                Assert.That(remote.VideoTrack, Is.Null,
                    "VideoTrack must remain null while the re-subscribe RPC is still in flight.");
                Assert.That(trackAddedCount, Is.EqualTo(0),
                    "TrackAdded must not fire while the re-subscribe RPC is still in flight.");
            }
            finally
            {
                resubscribeGate.TrySetResult(true);
            }

            await _harness.SettleAsync();
            remote.Update();

            Assert.That(remote.VideoTrack, Is.Not.Null,
                "Once the follow-up re-subscribe RPC succeeds, the live detached VideoTrack must be reattached.");
            Assert.That(trackAddedCount, Is.EqualTo(1),
                "Reattaching the detached VideoTrack after re-subscribe must raise TrackAdded once.");
            Assert.That(raw.texture, Is.SameAs(media.Texture),
                "Managed binding must resume displaying video after post-unsubscribe re-subscribe recovery.");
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
        }

        private async Task When_remote_participant_leaves_with_empty_snapshot_expect_no_spurious_track_events_Async()
        {
            var call = await _harness.ConnectAndJoinAsync();
            var remote = await AddRemoteParticipantAsync("remote-leave", "user-leave",
                SfuTrackType.Audio, SfuTrackType.Video);

            var media = TryCreateSendingVideoTrack(160, 90);
            remote.SetTrack(PublicTrackType.Video, media, out _);

            var trackEnabledEvents = 0;
            remote.TrackIsEnabledChanged += (_, _) => trackEnabledEvents++;

            var leftSessionIds = new List<string>();
            call.ParticipantLeft += (sessionId, _) => leftSessionIds.Add(sessionId);
            var generationBeforeLeave = _harness.Session.TrackSubscriptionGeneration;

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
            Assert.That(trackEnabledEvents, Is.EqualTo(0),
                "ParticipantLeft with an empty PublishedTracks snapshot must not fire spurious TrackIsEnabledChanged events.");
            Assert.That(_harness.Session.TrackSubscriptionGeneration, Is.EqualTo(generationBeforeLeave + 1),
                "SFU ParticipantLeft must invoke NotifyParticipantLeft and queue track subscriptions once.");
        }

        private async Task
            When_late_video_stream_arrives_for_unselected_auto_or_unpublished_participant_expect_no_zombie_track_and_recovery_on_resubscribe_Async()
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
            var first = (StreamVideoCallParticipant)call.Participants.Single(p => p.SessionId == "remote-0");
            var sixth = (StreamVideoCallParticipant)call.Participants.Single(p => p.SessionId == "remote-5");

            var bindMethod = typeof(RtcSession).GetMethod(
                "BindSubscriberStream",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(bindMethod, Is.Not.Null, "Expected internal RtcSession.BindSubscriberStream method.");

            // Case 1: 6th publisher toggles Enabled -> Auto before a late OnTrack arrives while 5 slots are full.
            sixth.SetIncomingVideoPreference(IncomingVideoPreference.Enabled);
            sixth.SetIncomingVideoPreference(IncomingVideoPreference.Auto);

            var sixthTrackAddedCount = 0;
            sixth.TrackAdded += (_, _) => sixthTrackAddedCount++;

            var sixthMedia = TryCreateSendingVideoTrack(160, 90);
            var sixthStream = new MediaStream();
            _disposables.Add(sixthStream);
            sixthStream.AddTrack(sixthMedia);

            var sixthBound = (bool)bindMethod.Invoke(
                _harness.Session,
                new object[] { sixth, "TRACK_TYPE_VIDEO", sixthStream });

            Assert.That(sixthBound, Is.True,
                "Late OnTrack for an unselected Auto participant must be handled and stashed rather than queued as pending.");
            Assert.That(sixth.VideoTrack, Is.Null,
                "Unselected Auto participant must keep VideoTrack null after a late OnTrack.");
            Assert.That(sixthTrackAddedCount, Is.EqualTo(0),
                "Ignored late OnTrack for an unselected Auto participant must not raise TrackAdded.");

            // Re-enabling before UpdateSubscriptions sends an unsubscribe must recover the detached track.
            sixth.SetIncomingVideoPreference(IncomingVideoPreference.Enabled);
            Assert.That(sixth.VideoTrack, Is.Not.Null,
                "Re-enabling before unsubscribe RPC must reattach the stashed late VideoTrack.");
            Assert.That(sixthTrackAddedCount, Is.EqualTo(1),
                "Reattaching the stashed late VideoTrack must raise TrackAdded.");

            // Case 2: Auto-selected participant unpublishes Video before an in-flight OnTrack arrives.
            _harness.Sfu.EnqueueEvent(new SfuEvent
            {
                TrackUnpublished = new TrackUnpublished
                {
                    UserId = first.UserId,
                    SessionId = first.SessionId,
                    Type = SfuTrackType.Video
                }
            });
            await _harness.SettleAsync();

            var firstTrackAddedCount = 0;
            first.TrackAdded += (_, _) => firstTrackAddedCount++;

            var firstMedia = TryCreateSendingVideoTrack(160, 90);
            var firstStream = new MediaStream();
            _disposables.Add(firstStream);
            firstStream.AddTrack(firstMedia);

            var firstBound = (bool)bindMethod.Invoke(
                _harness.Session,
                new object[] { first, "TRACK_TYPE_VIDEO", firstStream });

            Assert.That(firstBound, Is.True,
                "Late OnTrack arriving after TrackUnpublished must be handled and stashed rather than queued as pending.");
            Assert.That(first.VideoTrack, Is.Null,
                "Unpublished remote participant must keep VideoTrack null after a late OnTrack.");
            Assert.That(firstTrackAddedCount, Is.EqualTo(0),
                "Ignored late OnTrack after TrackUnpublished must not raise TrackAdded.");

            // Republishing while still within the pre-unsubscribe window recovers the stashed track.
            _harness.Sfu.EnqueueEvent(new SfuEvent
            {
                TrackPublished = new TrackPublished
                {
                    UserId = first.UserId,
                    SessionId = first.SessionId,
                    Type = SfuTrackType.Video
                }
            });
            await _harness.SettleAsync();

            Assert.That(first.VideoTrack, Is.Not.Null,
                "Republishing before unsubscribe RPC must recover the stashed late VideoTrack.");
            Assert.That(firstTrackAddedCount, Is.EqualTo(1),
                "Recovering the stashed late VideoTrack on republish must raise TrackAdded.");
        }

        private async Task
            When_reconnect_join_response_changes_published_tracks_expect_track_event_sees_full_roster_and_preserves_other_slots_Async()
        {
            var call = await _harness.ConnectAndJoinAsync();
            var remote0 = await AddRemoteParticipantAsync("remote-0", "user-0", SfuTrackType.Audio, SfuTrackType.Video);
            var remote1 = await AddRemoteParticipantAsync("remote-1", "user-1", SfuTrackType.Audio, SfuTrackType.Video);
            var remote2 = await AddRemoteParticipantAsync("remote-2", "user-2", SfuTrackType.Audio, SfuTrackType.Video);
            await _harness.AdvanceSecondsAsync(0.2);

            var media0 = TryCreateSendingVideoTrack(160, 90);
            var media2 = TryCreateSendingVideoTrack(160, 90);
            remote0.SetTrack(PublicTrackType.Video, media0, out _);
            remote2.SetTrack(PublicTrackType.Video, media2, out _);

            var observedParticipantCount = -1;
            var observedRemote2InRoster = false;
            var callbackInvocations = 0;
            remote0.TrackIsEnabledChanged += (_, _) =>
            {
                callbackInvocations++;
                observedParticipantCount = call.Participants.Count;
                observedRemote2InRoster = call.Participants.Any(p => p.SessionId == remote2.SessionId);
                // Re-entrant preference call reconciles subscriptions against ActiveCall.Participants.
                remote0.SetIncomingVideoPreference(IncomingVideoPreference.Auto);
            };

            var local = (StreamVideoCallParticipant)call.GetLocalParticipant();
            var reconnectState = new SfuCallState
            {
                ParticipantCount = new SfuParticipantCount { Total = 4 },
                Participants =
                {
                    new SfuParticipant
                    {
                        SessionId = local.SessionId,
                        UserId = local.UserId,
                        TrackLookupPrefix = local.TrackLookupPrefix
                    },
                    new SfuParticipant
                    {
                        SessionId = remote0.SessionId,
                        UserId = remote0.UserId,
                        TrackLookupPrefix = remote0.TrackLookupPrefix,
                        PublishedTracks = { SfuTrackType.Audio }
                    },
                    new SfuParticipant
                    {
                        SessionId = remote1.SessionId,
                        UserId = remote1.UserId,
                        TrackLookupPrefix = remote1.TrackLookupPrefix,
                        PublishedTracks = { SfuTrackType.Audio, SfuTrackType.Video }
                    },
                    new SfuParticipant
                    {
                        SessionId = remote2.SessionId,
                        UserId = remote2.UserId,
                        TrackLookupPrefix = remote2.TrackLookupPrefix,
                        PublishedTracks = { SfuTrackType.Audio, SfuTrackType.Video }
                    }
                }
            };

            ((StreamCall)call).UpdateFromSfu(new JoinResponse { CallState = reconnectState });

            Assert.That(callbackInvocations, Is.EqualTo(1),
                "TrackIsEnabledChanged must fire once when reconnect JoinResponse drops remote-0's published video.");
            Assert.That(observedParticipantCount, Is.EqualTo(4),
                "Callbacks during reconnect JoinResponse must observe the complete rebuilt call.Participants roster.");
            Assert.That(observedRemote2InRoster, Is.True,
                "Later participants in JoinResponse must already be present in call.Participants when earlier callbacks fire.");
            Assert.That(remote0.IsVideoEnabled, Is.False,
                "remote-0 must report IsVideoEnabled false after reconnect snapshot drops Video.");
            Assert.That(remote0.VideoTrack, Is.Null,
                "remote-0 VideoTrack must be cleared after reconnect snapshot drops Video.");
            Assert.That(remote2.VideoTrack, Is.Not.Null,
                "Re-entrant reconciliation during reconnect JoinResponse must preserve remote-2's auto-selected VideoTrack.");
        }

        private async Task
            When_reenabling_while_unsubscribe_rpc_in_flight_expect_detached_track_not_reattached_and_error_recovers_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var remote = await AddRemoteParticipantAsync("remote-inflight", "user-inflight",
                SfuTrackType.Audio, SfuTrackType.Video);
            await _harness.AdvanceSecondsAsync(0.2);

            var media = TryCreateSendingVideoTrack(160, 90);
            remote.SetTrack(PublicTrackType.Video, media, out _);

            var trackAddedCount = 0;
            remote.TrackAdded += (_, _) => trackAddedCount++;

            // Part 1: Unsubscribe RPC succeeds; re-enabling while in flight must NOT reattach the old track.
            var successGate = _harness.Sfu.GateNextUpdateSubscriptions();
            try
            {
                var sentBeforeDisable = _harness.Sfu.UpdateSubscriptionsRequests.Count;
                remote.SetIncomingVideoPreference(IncomingVideoPreference.Disabled);
                await _harness.AdvanceSecondsAsync(0.2);

                Assert.That(_harness.Sfu.UpdateSubscriptionsRequests.Count, Is.EqualTo(sentBeforeDisable + 1),
                    "Unsubscribe UpdateSubscriptions RPC should now be in flight.");

                remote.SetIncomingVideoPreference(IncomingVideoPreference.Enabled);

                Assert.That(remote.VideoTrack, Is.Null,
                    "Re-enabling while an unsubscribe RPC is in flight must not reattach the detached VideoTrack.");
                Assert.That(trackAddedCount, Is.EqualTo(0),
                    "Re-enabling while an unsubscribe RPC is in flight must not fire TrackAdded for the unsubscribed track.");
            }
            finally
            {
                successGate.TrySetResult(true);
            }

            await _harness.SettleAsync();
            Assert.That(remote.VideoTrack, Is.Null,
                "After the unsubscribe RPC succeeds, VideoTrack must remain null until the follow-up re-subscribe RPC completes.");
            Assert.That(trackAddedCount, Is.EqualTo(0),
                "No TrackAdded should fire when only the unsubscribe RPC has completed.");
            Assert.That(GetDetachedVideoTrackUnsubscribedOnSfu(remote.SessionId), Is.True,
                "Successful unsubscribe RPC must mark the detached entry as unsubscribed on the SFU.");
            Assert.That(GetDetachedVideoTrackRequireFreshFrame(remote.SessionId), Is.True,
                "Successful unsubscribe RPC must require a fresh frame on reattach.");

            await _harness.AdvanceSecondsAsync(0.2);
            Assert.That(
                _harness.Sfu.UpdateSubscriptionsRequests.Last().Tracks.Any(t =>
                    t.SessionId == remote.SessionId && t.TrackType == SfuTrackType.Video),
                Is.True,
                "A follow-up UpdateSubscriptions RPC must re-subscribe to remote video.");
            Assert.That(remote.VideoTrack, Is.Not.Null,
                "Once the follow-up re-subscribe RPC succeeds, the live detached VideoTrack must be reattached.");
            Assert.That(trackAddedCount, Is.EqualTo(1),
                "Reattaching the detached VideoTrack on follow-up re-subscribe must raise TrackAdded once.");

            // Part 2: Unsubscribe RPC fails; re-enabling while in flight recovers the still-live track once the error returns.
            var media2 = TryCreateSendingVideoTrack(160, 90);
            remote.SetTrack(PublicTrackType.Video, media2, out _);
            trackAddedCount = 0;

            var errorGate = _harness.Sfu.GateNextUpdateSubscriptions();
            _harness.Sfu.UpdateSubscriptionsErrors.Enqueue(new SfuError
            {
                Code = ErrorCode.InternalServerError,
                Message = "Simulated UpdateSubscriptions rejection",
                ShouldRetry = false
            });

            try
            {
                var sentBeforeErrorDisable = _harness.Sfu.UpdateSubscriptionsRequests.Count;
                remote.SetIncomingVideoPreference(IncomingVideoPreference.Disabled);
                await _harness.AdvanceSecondsAsync(0.2);

                Assert.That(_harness.Sfu.UpdateSubscriptionsRequests.Count, Is.EqualTo(sentBeforeErrorDisable + 1),
                    "Failing unsubscribe UpdateSubscriptions RPC should now be in flight.");

                remote.SetIncomingVideoPreference(IncomingVideoPreference.Enabled);

                Assert.That(remote.VideoTrack, Is.Null,
                    "VideoTrack must stay null while the unsubscribe RPC is still in flight.");
                Assert.That(trackAddedCount, Is.EqualTo(0),
                    "TrackAdded must not fire before the in-flight unsubscribe RPC resolves.");
            }
            finally
            {
                errorGate.TrySetResult(true);
            }

            await _harness.SettleAsync();
            Assert.That(remote.VideoTrack, Is.Not.Null,
                "When the unsubscribe RPC fails, a participant re-enabled during flight must recover its still-live VideoTrack.");
            Assert.That(trackAddedCount, Is.EqualTo(1),
                "Recovering the detached VideoTrack after a failed unsubscribe RPC must raise TrackAdded.");
        }

        private async Task When_auto_slot_freed_by_unpublish_expect_waiting_detached_track_reattached_Async()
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
            await _harness.AdvanceSecondsAsync(0.2);

            var first = (StreamVideoCallParticipant)call.Participants.Single(p => p.SessionId == "remote-0");
            var sixth = (StreamVideoCallParticipant)call.Participants.Single(p => p.SessionId == "remote-5");

            // Give the 6th publisher a live track via Enabled, then return to Auto before UpdateSubscriptions runs
            // so its live native track is stashed in the pre-unsubscribe detached cache.
            sixth.SetIncomingVideoPreference(IncomingVideoPreference.Enabled);
            var sixthMedia = TryCreateSendingVideoTrack(160, 90);
            sixth.SetTrack(PublicTrackType.Video, sixthMedia, out _);

            var sixthTrackAddedCount = 0;
            sixth.TrackAdded += (_, _) => sixthTrackAddedCount++;

            sixth.SetIncomingVideoPreference(IncomingVideoPreference.Auto);
            Assert.That(sixth.VideoTrack, Is.Null,
                "Precondition: returning 6th publisher to Auto while 5 slots are full detaches VideoTrack.");

            // remote-0 unpublishes Video, freeing a sticky auto slot before UpdateSubscriptions unsubscribes remote-5.
            _harness.Sfu.EnqueueEvent(new SfuEvent
            {
                TrackUnpublished = new TrackUnpublished
                {
                    UserId = first.UserId,
                    SessionId = first.SessionId,
                    Type = SfuTrackType.Video
                }
            });
            await _harness.SettleAsync();

            Assert.That(sixth.VideoTrack, Is.Not.Null,
                "Freeing an auto slot on TrackUnpublished must promote the waiting participant and reattach its detached VideoTrack.");
            Assert.That(sixthTrackAddedCount, Is.EqualTo(1),
                "Reattaching the promoted participant's detached VideoTrack must raise TrackAdded.");
        }

        private async Task
            When_reconnect_join_response_stops_multiple_videos_with_reentrant_preference_call_expect_all_track_events_fired_Async()
        {
            var call = await _harness.ConnectAndJoinAsync();
            var remote0 = await AddRemoteParticipantAsync("remote-0", "user-0", SfuTrackType.Audio, SfuTrackType.Video);
            var remote1 = await AddRemoteParticipantAsync("remote-1", "user-1", SfuTrackType.Audio, SfuTrackType.Video);
            var remote2 = await AddRemoteParticipantAsync("remote-2", "user-2", SfuTrackType.Audio, SfuTrackType.Video);
            await _harness.AdvanceSecondsAsync(0.2);

            var media0 = TryCreateSendingVideoTrack(160, 90);
            var media1 = TryCreateSendingVideoTrack(160, 90);
            var media2 = TryCreateSendingVideoTrack(160, 90);
            remote0.SetTrack(PublicTrackType.Video, media0, out _);
            remote1.SetTrack(PublicTrackType.Video, media1, out _);
            remote2.SetTrack(PublicTrackType.Video, media2, out _);

            var remote0Events = new List<bool>();
            var remote1Events = new List<bool>();
            remote0.TrackIsEnabledChanged += (_, track) =>
            {
                remote0Events.Add(track.IsEnabled);
                // Re-entrant reconcile while remote-1 is still awaiting CompleteSfuSnapshotSync.
                remote0.SetIncomingVideoPreference(IncomingVideoPreference.Auto);
                // Calling SetIncomingVideoPreference directly on still-pending remote-1 must also defer clearing
                // until CompleteSfuSnapshotSync fires TrackIsEnabledChanged(false) and marks requireFreshFrame=true.
                remote1.SetIncomingVideoPreference(IncomingVideoPreference.Disabled);
                // remote-2 is still publishing Video, so explicitly disabling it must still clear its track.
                remote2.SetIncomingVideoPreference(IncomingVideoPreference.Disabled);
            };
            remote1.TrackIsEnabledChanged += (_, track) => remote1Events.Add(track.IsEnabled);

            var local = (StreamVideoCallParticipant)call.GetLocalParticipant();
            var reconnectState = new SfuCallState
            {
                ParticipantCount = new SfuParticipantCount { Total = 4 },
                Participants =
                {
                    new SfuParticipant
                    {
                        SessionId = local.SessionId,
                        UserId = local.UserId,
                        TrackLookupPrefix = local.TrackLookupPrefix
                    },
                    new SfuParticipant
                    {
                        SessionId = remote0.SessionId,
                        UserId = remote0.UserId,
                        TrackLookupPrefix = remote0.TrackLookupPrefix,
                        PublishedTracks = { SfuTrackType.Audio }
                    },
                    new SfuParticipant
                    {
                        SessionId = remote1.SessionId,
                        UserId = remote1.UserId,
                        TrackLookupPrefix = remote1.TrackLookupPrefix,
                        PublishedTracks = { SfuTrackType.Audio }
                    },
                    new SfuParticipant
                    {
                        SessionId = remote2.SessionId,
                        UserId = remote2.UserId,
                        TrackLookupPrefix = remote2.TrackLookupPrefix,
                        PublishedTracks = { SfuTrackType.Audio, SfuTrackType.Video }
                    }
                }
            };

            ((StreamCall)call).UpdateFromSfu(new JoinResponse { CallState = reconnectState });

            Assert.That(remote0Events, Is.EqualTo(new[] { false }),
                "remote-0 must fire TrackIsEnabledChanged(false) when reconnect snapshot drops Video.");
            Assert.That(remote1Events, Is.EqualTo(new[] { false }),
                "Re-entrant preference calls from remote-0's callback must not swallow remote-1's TrackIsEnabledChanged(false).");
            Assert.That(remote0.VideoTrack, Is.Null,
                "remote-0 VideoTrack must be cleared after reconnect snapshot drops Video.");
            Assert.That(remote1.VideoTrack, Is.Null,
                "remote-1 VideoTrack must be cleared after its TrackIsEnabledChanged(false) completes.");
            Assert.That(remote2.VideoTrack, Is.Null,
                "remote-2 VideoTrack must still be cleared when remote-0's callback explicitly disables it.");
            Assert.That(GetDetachedVideoTrackRequireFreshFrame(remote1.SessionId), Is.True,
                "remote-1 detached VideoTrack must require a fresh frame on reattach because reconnect dropped its Video.");
            Assert.That(GetDetachedVideoTrackRequireFreshFrame(remote2.SessionId), Is.False,
                "remote-2 detached VideoTrack must not require a fresh frame because it is still publishing Video.");
        }

        private async Task
            When_auto_slot_freed_by_coordinator_participant_left_expect_waiting_detached_track_reattached_Async()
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
            await _harness.AdvanceSecondsAsync(0.2);

            var first = (StreamVideoCallParticipant)call.Participants.Single(p => p.SessionId == "remote-0");
            var sixth = (StreamVideoCallParticipant)call.Participants.Single(p => p.SessionId == "remote-5");

            // Give the 6th publisher a live track via Enabled, then return to Auto before UpdateSubscriptions runs
            // so its live native track is stashed in the pre-unsubscribe detached cache.
            sixth.SetIncomingVideoPreference(IncomingVideoPreference.Enabled);
            var sixthMedia = TryCreateSendingVideoTrack(160, 90);
            sixth.SetTrack(PublicTrackType.Video, sixthMedia, out _);

            sixth.SetIncomingVideoPreference(IncomingVideoPreference.Auto);
            Assert.That(sixth.VideoTrack, Is.Null,
                "Precondition: returning 6th publisher to Auto while 5 slots are full detaches VideoTrack.");

            var eventOrder = new List<string>();
            var firstStillInSortedDuringTrackAdded = false;
            call.ParticipantLeft += (_, _) => eventOrder.Add("ParticipantLeft");
            sixth.TrackAdded += (_, _) =>
            {
                eventOrder.Add("TrackAdded");
                firstStillInSortedDuringTrackAdded = call.SortedParticipants.Any(p => p.SessionId == first.SessionId);
            };

            var streamCall = (StreamCall)call;
            streamCall.UpdateFromCoordinator(new CallSessionParticipantLeftEventInternalDTO
            {
                CallCid = call.Cid,
                Participant = new CallParticipantResponseInternalDTO
                {
                    UserSessionId = first.SessionId,
                    Role = "user",
                    User = new UserResponseInternalDTO
                    {
                        Id = first.UserId,
                        Custom = new Dictionary<string, object>()
                    }
                }
            }, streamCall.Cache);

            Assert.That(sixth.VideoTrack, Is.Not.Null,
                "Freeing an auto slot on coordinator ParticipantLeft must promote the waiting participant and reattach its detached VideoTrack.");
            Assert.That(eventOrder, Is.EqualTo(new[] { "ParticipantLeft", "TrackAdded" }),
                "ParticipantLeft must fire before the promoted participant's TrackAdded.");
            Assert.That(firstStillInSortedDuringTrackAdded, Is.False,
                "SortedParticipants must already exclude the departed participant when TrackAdded fires for the promoted participant.");
        }

        private async Task
            When_remote_republishes_video_after_unsubscribe_rpc_succeeds_expect_video_track_recovered_on_resubscribe_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var remote = await AddRemoteParticipantAsync("remote-p5", "user-p5",
                SfuTrackType.Audio, SfuTrackType.Video);
            await _harness.AdvanceSecondsAsync(0.2);

            var media = TryCreateSendingVideoTrack(160, 90);
            remote.SetTrack(PublicTrackType.Video, media, out _);

            var raw = CreateRawImage("RemoteP5Raw", initiallyEnabled: false);
            using var handle = remote.SetVideoRenderTarget(raw);
            Assert.That(raw.texture, Is.SameAs(media.Texture),
                "Precondition: managed binding displays live remote video.");

            var trackAddedCount = 0;
            remote.TrackAdded += (_, _) => trackAddedCount++;

            // Remote publisher turns video off (or backgrounds mobile app) and unsubscribe RPC completes on SFU.
            _harness.Sfu.EnqueueEvent(new SfuEvent
            {
                TrackUnpublished = new TrackUnpublished
                {
                    UserId = remote.UserId,
                    SessionId = remote.SessionId,
                    Type = SfuTrackType.Video
                }
            });
            await _harness.SettleAsync();
            await _harness.AdvanceSecondsAsync(0.2);

            Assert.That(remote.IsVideoEnabled, Is.False,
                "TrackUnpublished must set remote IsVideoEnabled to false.");
            Assert.That(remote.VideoTrack, Is.Null,
                "TrackUnpublished must clear VideoTrack.");
            Assert.That(ReferenceEquals(raw.texture, null), Is.True,
                "Managed RawImage must clear while remote video is unpublished.");
            Assert.That(GetDetachedVideoTrackUnsubscribedOnSfu(remote.SessionId), Is.True,
                "Unsubscribe RPC must retain the live track marked as unsubscribed on the SFU.");
            Assert.That(GetDetachedVideoTrackRequireFreshFrame(remote.SessionId), Is.True,
                "Unsubscribed detached video track must require a fresh frame on reattach.");

            // Remote publisher resumes video; SFU reuses the existing receiver without emitting a new OnTrack.
            var resubscribeGate = _harness.Sfu.GateNextUpdateSubscriptions();
            try
            {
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

                Assert.That(remote.IsVideoEnabled, Is.True,
                    "TrackPublished must immediately flip remote IsVideoEnabled back to true.");
                Assert.That(remote.VideoTrack, Is.Null,
                    "VideoTrack must remain null until the follow-up re-subscribe RPC completes.");
                Assert.That(trackAddedCount, Is.EqualTo(0),
                    "TrackAdded must not fire before the re-subscribe RPC completes.");

                await _harness.AdvanceSecondsAsync(0.2);
                Assert.That(remote.VideoTrack, Is.Null,
                    "VideoTrack must remain null while the re-subscribe RPC is in flight.");
            }
            finally
            {
                resubscribeGate.TrySetResult(true);
            }

            await _harness.SettleAsync();
            remote.Update();

            Assert.That(remote.VideoTrack, Is.Not.Null,
                "Once the re-subscribe RPC succeeds, VideoTrack must recover without requiring a new OnTrack.");
            Assert.That(remote.VideoTrack.IsEnabled, Is.True,
                "Recovered VideoTrack must report IsEnabled true.");
            Assert.That(trackAddedCount, Is.EqualTo(1),
                "Recovering VideoTrack after re-subscribe must raise TrackAdded once.");
            Assert.That(raw.texture, Is.SameAs(media.Texture),
                "Managed binding must resume rendering once VideoTrack recovers.");
        }

        private async Task
            When_fresh_ontrack_arrives_before_resubscribe_rpc_completes_expect_no_double_track_added_and_new_track_kept_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var remote = await AddRemoteParticipantAsync("remote-fresh", "user-fresh",
                SfuTrackType.Audio, SfuTrackType.Video);
            await _harness.AdvanceSecondsAsync(0.2);

            var oldMedia = TryCreateSendingVideoTrack(160, 90);
            remote.SetTrack(PublicTrackType.Video, oldMedia, out _);

            _harness.Sfu.EnqueueEvent(new SfuEvent
            {
                TrackUnpublished = new TrackUnpublished
                {
                    UserId = remote.UserId,
                    SessionId = remote.SessionId,
                    Type = SfuTrackType.Video
                }
            });
            await _harness.SettleAsync();
            await _harness.AdvanceSecondsAsync(0.2);
            Assert.That(GetDetachedVideoTrackUnsubscribedOnSfu(remote.SessionId), Is.True,
                "Precondition: old track is retained as unsubscribed on the SFU.");

            var trackAddedCount = 0;
            remote.TrackAdded += (_, _) => trackAddedCount++;

            var bindMethod = typeof(RtcSession).GetMethod(
                "BindSubscriberStream",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(bindMethod, Is.Not.Null, "Expected internal RtcSession.BindSubscriberStream method.");

            var newMedia = TryCreateSendingVideoTrack(320, 180);
            var newStream = new MediaStream();
            _disposables.Add(newStream);
            newStream.AddTrack(newMedia);

            var resubscribeGate = _harness.Sfu.GateNextUpdateSubscriptions();
            try
            {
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
                await _harness.AdvanceSecondsAsync(0.2);

                // SFU renegotiates and delivers a brand-new OnTrack while the re-subscribe RPC is in flight.
                var bound = (bool)bindMethod.Invoke(
                    _harness.Session,
                    new object[] { remote, "TRACK_TYPE_VIDEO", newStream });
                Assert.That(bound, Is.True, "Fresh OnTrack should bind cleanly.");
                Assert.That(((StreamVideoTrack)remote.VideoTrack).NativeTrack, Is.SameAs(newMedia),
                    "Fresh OnTrack must attach the new native VideoStreamTrack.");
                Assert.That(trackAddedCount, Is.EqualTo(1),
                    "Fresh OnTrack must raise TrackAdded once.");
                Assert.That(HasDetachedVideoTrack(remote.SessionId), Is.False,
                    "Attaching a fresh OnTrack must discard the old detached entry.");
            }
            finally
            {
                resubscribeGate.TrySetResult(true);
            }

            await _harness.SettleAsync();

            Assert.That(((StreamVideoTrack)remote.VideoTrack).NativeTrack, Is.SameAs(newMedia),
                "Completing the re-subscribe RPC must keep the fresh OnTrack and never overwrite it with the old detached track.");
            Assert.That(trackAddedCount, Is.EqualTo(1),
                "Completing the re-subscribe RPC must not double-fire TrackAdded when a fresh OnTrack already attached.");
        }

        private async Task
            When_detached_video_track_ends_before_resubscribe_expect_stale_entry_discarded_and_track_stays_null_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var remote = await AddRemoteParticipantAsync("remote-ended", "user-ended",
                SfuTrackType.Audio, SfuTrackType.Video);
            await _harness.AdvanceSecondsAsync(0.2);

            var media = TryCreateSendingVideoTrack(160, 90);
            remote.SetTrack(PublicTrackType.Video, media, out _);

            _harness.Sfu.EnqueueEvent(new SfuEvent
            {
                TrackUnpublished = new TrackUnpublished
                {
                    UserId = remote.UserId,
                    SessionId = remote.SessionId,
                    Type = SfuTrackType.Video
                }
            });
            await _harness.SettleAsync();
            await _harness.AdvanceSecondsAsync(0.2);
            Assert.That(HasDetachedVideoTrack(remote.SessionId), Is.True,
                "Precondition: live detached track is retained after unsubscribe.");

            // Dispose the native track while unsubscribed so IsLiveVideoTrack treats it as no longer live
            // (RenderTexture-backed sending tracks keep ReadyState.Live on Stop() in com.unity.webrtc).
            media.Dispose();

            var trackAddedCount = 0;
            remote.TrackAdded += (_, _) => trackAddedCount++;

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
            Assert.That(HasDetachedVideoTrack(remote.SessionId), Is.False,
                "Disposed detached track entry must be pruned by TryReattachDetachedVideoTracks on TrackPublished.");

            await _harness.AdvanceSecondsAsync(0.2);

            Assert.That(remote.VideoTrack, Is.Null,
                "A disposed detached native VideoStreamTrack must not be reattached on re-subscribe.");
            Assert.That(trackAddedCount, Is.EqualTo(0),
                "Disposed detached track must not fire TrackAdded.");
            Assert.That(HasDetachedVideoTrack(remote.SessionId), Is.False,
                "Disposed detached track entry must remain absent after subscription sync.");
        }

        private async Task
            When_detached_video_track_reports_ended_while_resubscribe_in_flight_expect_sync_prunes_entry_and_track_stays_null_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var remote = await AddRemoteParticipantAsync("remote-ended-inflight", "user-ended-inflight",
                SfuTrackType.Audio, SfuTrackType.Video);
            await _harness.AdvanceSecondsAsync(0.2);

            var media = TryCreateSendingVideoTrack(160, 90);
            remote.SetTrack(PublicTrackType.Video, media, out _);

            _harness.Sfu.EnqueueEvent(new SfuEvent
            {
                TrackUnpublished = new TrackUnpublished
                {
                    UserId = remote.UserId,
                    SessionId = remote.SessionId,
                    Type = SfuTrackType.Video
                }
            });
            await _harness.SettleAsync();
            await _harness.AdvanceSecondsAsync(0.2);
            Assert.That(HasDetachedVideoTrack(remote.SessionId), Is.True,
                "Precondition: live detached track is retained after unsubscribe.");
            Assert.That(GetDetachedVideoTrackUnsubscribedOnSfu(remote.SessionId), Is.True,
                "Precondition: detached track is unsubscribed on the SFU.");

            var trackAddedCount = 0;
            remote.TrackAdded += (_, _) => trackAddedCount++;

            var resubscribeGate = _harness.Sfu.GateNextUpdateSubscriptions();
            var readyStateChecks = 0;
            var sentBeforeRepublish = _harness.Sfu.UpdateSubscriptionsRequests.Count;
            try
            {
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
                if (_harness.Sfu.UpdateSubscriptionsRequests.Count == sentBeforeRepublish)
                {
                    await _harness.AdvanceSecondsAsync(0.2);
                }

                Assert.That(_harness.Sfu.UpdateSubscriptionsRequests.Count, Is.EqualTo(sentBeforeRepublish + 1),
                    "Re-subscribe UpdateSubscriptions RPC should now be in flight.");
                Assert.That(HasDetachedVideoTrack(remote.SessionId), Is.True,
                    "Detached track must still be retained while the re-subscribe RPC is in flight.");

                // Simulate a non-disposed native track transitioning to TrackState.Ended while the RPC is in flight.
                _harness.Session.VideoTrackReadyStateProviderForTests = track =>
                {
                    if (ReferenceEquals(track, media))
                    {
                        readyStateChecks++;
                        return TrackState.Ended;
                    }

                    return track.ReadyState;
                };

                resubscribeGate.TrySetResult(true);
                await _harness.SettleAsync();
            }
            finally
            {
                resubscribeGate.TrySetResult(true);
                _harness.Session.VideoTrackReadyStateProviderForTests = null;
            }

            Assert.That(readyStateChecks, Is.EqualTo(1),
                "UpdateDetachedVideoTracksAfterSubscriptionSync must check and prune the ended track before TryReattachDetachedVideoTracks runs.");
            Assert.That(remote.VideoTrack, Is.Null,
                "A detached native VideoStreamTrack reporting TrackState.Ended must not be reattached on re-subscribe.");
            Assert.That(trackAddedCount, Is.EqualTo(0),
                "Ended detached track must not fire TrackAdded.");
            Assert.That(HasDetachedVideoTrack(remote.SessionId), Is.False,
                "Ended detached track entry must be pruned by UpdateDetachedVideoTracksAfterSubscriptionSync.");
        }

        private async Task
            When_resubscribe_rpc_returns_error_expect_video_track_stays_null_until_retry_succeeds_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var remote = await AddRemoteParticipantAsync("remote-resub-err", "user-resub-err",
                SfuTrackType.Audio, SfuTrackType.Video);
            await _harness.AdvanceSecondsAsync(0.2);

            var media = TryCreateSendingVideoTrack(160, 90);
            remote.SetTrack(PublicTrackType.Video, media, out _);

            _harness.Sfu.EnqueueEvent(new SfuEvent
            {
                TrackUnpublished = new TrackUnpublished
                {
                    UserId = remote.UserId,
                    SessionId = remote.SessionId,
                    Type = SfuTrackType.Video
                }
            });
            await _harness.SettleAsync();
            await _harness.AdvanceSecondsAsync(0.2);

            var trackAddedCount = 0;
            remote.TrackAdded += (_, _) => trackAddedCount++;

            // First re-subscribe RPC fails with an SFU error; debounce retry succeeds.
            _harness.Sfu.UpdateSubscriptionsErrors.Enqueue(new SfuError
            {
                Code = ErrorCode.InternalServerError,
                Message = "Simulated re-subscribe rejection",
                ShouldRetry = false
            });

            var failingGate = _harness.Sfu.GateNextUpdateSubscriptions();
            var retryGate = _harness.Sfu.GateNextUpdateSubscriptions();
            var sentBeforeRepublish = _harness.Sfu.UpdateSubscriptionsRequests.Count;
            try
            {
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
                if (_harness.Sfu.UpdateSubscriptionsRequests.Count == sentBeforeRepublish)
                {
                    await _harness.AdvanceSecondsAsync(0.2);
                }

                Assert.That(_harness.Sfu.UpdateSubscriptionsRequests.Count, Is.EqualTo(sentBeforeRepublish + 1),
                    "First failing re-subscribe RPC should now be in flight.");

                failingGate.TrySetResult(true);
                await _harness.SettleAsync();

                Assert.That(_harness.Sfu.UpdateSubscriptionsRequests.Count, Is.EqualTo(sentBeforeRepublish + 1),
                    "Retry should not fire before the debounce interval elapses.");
                Assert.That(remote.VideoTrack, Is.Null,
                    "VideoTrack must remain null when the re-subscribe RPC fails on an unsubscribed track.");
                Assert.That(trackAddedCount, Is.EqualTo(0),
                    "Failed re-subscribe RPC must not raise TrackAdded.");
                Assert.That(GetDetachedVideoTrackUnsubscribedOnSfu(remote.SessionId), Is.True,
                    "Failed re-subscribe RPC must keep UnsubscribedOnSfu true.");

                // Next debounce tick starts the retry RPC.
                await _harness.AdvanceSecondsAsync(0.2);
                Assert.That(_harness.Sfu.UpdateSubscriptionsRequests.Count, Is.EqualTo(sentBeforeRepublish + 2),
                    "A retry UpdateSubscriptions RPC should start after the failing attempt.");
            }
            finally
            {
                failingGate.TrySetResult(true);
                retryGate.TrySetResult(true);
            }

            await _harness.SettleAsync();
            Assert.That(remote.VideoTrack, Is.Not.Null,
                "VideoTrack must recover once the retried re-subscribe RPC succeeds.");
            Assert.That(trackAddedCount, Is.EqualTo(1),
                "TrackAdded must fire once after the retry succeeds.");
        }

        private async Task
            When_disabled_again_while_resubscribe_rpc_in_flight_expect_stale_resubscribe_does_not_reattach_and_unsubscribes_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var remote = await AddRemoteParticipantAsync("remote-toggle-back", "user-toggle-back",
                SfuTrackType.Audio, SfuTrackType.Video);
            await _harness.AdvanceSecondsAsync(0.2);

            var media = TryCreateSendingVideoTrack(160, 90);
            remote.SetTrack(PublicTrackType.Video, media, out _);

            remote.SetIncomingVideoPreference(IncomingVideoPreference.Disabled);
            await _harness.AdvanceSecondsAsync(0.2);
            Assert.That(GetDetachedVideoTrackUnsubscribedOnSfu(remote.SessionId), Is.True,
                "Precondition: track is unsubscribed on the SFU.");

            var trackAddedCount = 0;
            remote.TrackAdded += (_, _) => trackAddedCount++;

            var resubscribeGate = _harness.Sfu.GateNextUpdateSubscriptions();
            try
            {
                var sentBeforeEnable = _harness.Sfu.UpdateSubscriptionsRequests.Count;
                remote.SetIncomingVideoPreference(IncomingVideoPreference.Enabled);
                await _harness.AdvanceSecondsAsync(0.2);
                Assert.That(_harness.Sfu.UpdateSubscriptionsRequests.Count, Is.EqualTo(sentBeforeEnable + 1),
                    "Re-subscribe RPC should be in flight.");

                // User disables again while the re-subscribe RPC is still in flight.
                remote.SetIncomingVideoPreference(IncomingVideoPreference.Disabled);
            }
            finally
            {
                resubscribeGate.TrySetResult(true);
            }

            await _harness.SettleAsync();
            Assert.That(remote.VideoTrack, Is.Null,
                "Completing a stale re-subscribe RPC must not reattach VideoTrack when preference is now Disabled.");
            Assert.That(trackAddedCount, Is.EqualTo(0),
                "Stale re-subscribe RPC must not fire TrackAdded when preference is now Disabled.");

            // Follow-up unsubscribe RPC must run and omit remote video.
            await _harness.AdvanceSecondsAsync(0.2);
            Assert.That(
                _harness.Sfu.UpdateSubscriptionsRequests.Last().Tracks.Any(t =>
                    t.SessionId == remote.SessionId && t.TrackType == SfuTrackType.Video),
                Is.False,
                "A follow-up UpdateSubscriptions RPC must unsubscribe remote video again.");
            Assert.That(remote.VideoTrack, Is.Null,
                "VideoTrack must remain null after the follow-up unsubscribe RPC.");
            Assert.That(GetDetachedVideoTrackUnsubscribedOnSfu(remote.SessionId), Is.True,
                "Detached entry must return to UnsubscribedOnSfu=true after the follow-up unsubscribe RPC.");
        }

        private async Task
            When_auto_slot_opens_after_sixth_publisher_unsubscribed_expect_promoted_participant_recovers_on_resubscribe_Async()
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
            await _harness.AdvanceSecondsAsync(0.2);

            var first = (StreamVideoCallParticipant)call.Participants.Single(p => p.SessionId == "remote-0");
            var sixth = (StreamVideoCallParticipant)call.Participants.Single(p => p.SessionId == "remote-5");

            sixth.SetIncomingVideoPreference(IncomingVideoPreference.Enabled);
            await _harness.AdvanceSecondsAsync(0.2);
            var sixthMedia = TryCreateSendingVideoTrack(160, 90);
            sixth.SetTrack(PublicTrackType.Video, sixthMedia, out _);

            // Return 6th participant to Auto and let the unsubscribe RPC complete on the SFU.
            sixth.SetIncomingVideoPreference(IncomingVideoPreference.Auto);
            await _harness.AdvanceSecondsAsync(0.2);
            Assert.That(sixth.VideoTrack, Is.Null,
                "6th participant VideoTrack must be null after returning to Auto without a free slot.");
            Assert.That(GetDetachedVideoTrackUnsubscribedOnSfu(sixth.SessionId), Is.True,
                "6th participant detached track must be marked UnsubscribedOnSfu after unsubscribe RPC.");
            Assert.That(GetDetachedVideoTrackRequireFreshFrame(sixth.SessionId), Is.True,
                "6th participant detached track must require a fresh frame after unsubscribe RPC.");

            var sixthTrackAddedCount = 0;
            sixth.TrackAdded += (_, _) => sixthTrackAddedCount++;

            var resubscribeGate = _harness.Sfu.GateNextUpdateSubscriptions();
            try
            {
                _harness.Sfu.EnqueueEvent(new SfuEvent
                {
                    TrackUnpublished = new TrackUnpublished
                    {
                        UserId = first.UserId,
                        SessionId = first.SessionId,
                        Type = SfuTrackType.Video
                    }
                });
                await _harness.SettleAsync();

                Assert.That(sixth.VideoTrack, Is.Null,
                    "Promoted 6th participant must wait for the follow-up re-subscribe RPC before reattaching.");
                Assert.That(sixthTrackAddedCount, Is.EqualTo(0),
                    "Promoted 6th participant must not raise TrackAdded before re-subscribe RPC completes.");

                await _harness.AdvanceSecondsAsync(0.2);
            }
            finally
            {
                resubscribeGate.TrySetResult(true);
            }

            await _harness.SettleAsync();

            Assert.That(
                _harness.Sfu.UpdateSubscriptionsRequests.Last().Tracks.Any(t =>
                    t.SessionId == sixth.SessionId && t.TrackType == SfuTrackType.Video),
                Is.True,
                "Follow-up UpdateSubscriptions RPC must subscribe to the promoted 6th participant's video.");
            Assert.That(sixth.VideoTrack, Is.Not.Null,
                "Promoted 6th participant must recover its live detached VideoTrack once the re-subscribe RPC succeeds.");
            Assert.That(sixthTrackAddedCount, Is.EqualTo(1),
                "Promoted 6th participant recovery must raise TrackAdded once.");
        }

        private async Task
            When_reentrant_preference_disable_inside_resubscribe_track_added_expect_followup_unsubscribe_runs_and_other_tracks_reattach_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var remote1 = await AddRemoteParticipantAsync("remote-reent-1", "user-reent-1",
                SfuTrackType.Audio, SfuTrackType.Video);
            var remote2 = await AddRemoteParticipantAsync("remote-reent-2", "user-reent-2",
                SfuTrackType.Audio, SfuTrackType.Video);
            await _harness.AdvanceSecondsAsync(0.2);

            var media1 = TryCreateSendingVideoTrack(160, 90);
            var media2 = TryCreateSendingVideoTrack(160, 90);
            remote1.SetTrack(PublicTrackType.Video, media1, out _);
            remote2.SetTrack(PublicTrackType.Video, media2, out _);

            remote1.SetIncomingVideoPreference(IncomingVideoPreference.Disabled);
            remote2.SetIncomingVideoPreference(IncomingVideoPreference.Disabled);
            await _harness.AdvanceSecondsAsync(0.2);

            Assert.That(GetDetachedVideoTrackUnsubscribedOnSfu(remote1.SessionId), Is.True,
                "Precondition: remote1 is unsubscribed on the SFU.");
            Assert.That(GetDetachedVideoTrackUnsubscribedOnSfu(remote2.SessionId), Is.True,
                "Precondition: remote2 is unsubscribed on the SFU.");

            // Re-entrantly disable remote1 inside its own TrackAdded handler during multi-track reattachment.
            remote1.TrackAdded += (_, _) => remote1.SetIncomingVideoPreference(IncomingVideoPreference.Disabled);

            var sentBeforeEnable = _harness.Sfu.UpdateSubscriptionsRequests.Count;
            remote1.SetIncomingVideoPreference(IncomingVideoPreference.Enabled);
            remote2.SetIncomingVideoPreference(IncomingVideoPreference.Enabled);
            await _harness.AdvanceSecondsAsync(0.2);

            Assert.That(_harness.Sfu.UpdateSubscriptionsRequests.Count, Is.EqualTo(sentBeforeEnable + 1),
                "Re-subscribe RPC including both remotes should have completed.");
            Assert.That(remote1.VideoTrack, Is.Null,
                "Re-entrant Disabled inside TrackAdded must clear remote1's VideoTrack.");
            Assert.That(remote2.VideoTrack, Is.Not.Null,
                "Re-entrant SetIncomingVideoPreference inside remote1.TrackAdded must not abort reattaching remote2.");

            // The re-entrant preference change must have kept a follow-up unsubscribe RPC queued.
            await _harness.AdvanceSecondsAsync(0.2);
            Assert.That(_harness.Sfu.UpdateSubscriptionsRequests.Count, Is.GreaterThanOrEqualTo(sentBeforeEnable + 2),
                "Re-entrant Disabled inside TrackAdded must trigger a follow-up UpdateSubscriptions RPC.");
            Assert.That(
                _harness.Sfu.UpdateSubscriptionsRequests.Last().Tracks.Any(t =>
                    t.SessionId == remote1.SessionId && t.TrackType == SfuTrackType.Video),
                Is.False,
                "Follow-up UpdateSubscriptions RPC must omit remote1's video.");
            Assert.That(
                _harness.Sfu.UpdateSubscriptionsRequests.Last().Tracks.Any(t =>
                    t.SessionId == remote2.SessionId && t.TrackType == SfuTrackType.Video),
                Is.True,
                "Follow-up UpdateSubscriptions RPC must keep remote2's video subscribed.");
        }

        private async Task
            When_fast_reconnect_join_response_republishes_unsubscribed_video_expect_video_track_recovered_Async()
        {
            _harness.Sfu.InitialParticipants.Add(new SfuParticipant
            {
                SessionId = "remote-fast-rec",
                UserId = "user-fast-rec",
                TrackLookupPrefix = "prefix-remote-fast-rec",
                PublishedTracks = { SfuTrackType.Audio, SfuTrackType.Video }
            });

            var call = await _harness.ConnectAndJoinAsync();
            await _harness.AdvanceSecondsAsync(0.2);

            var remote = (StreamVideoCallParticipant)call.Participants.Single(p => p.SessionId == "remote-fast-rec");
            var media = TryCreateSendingVideoTrack(160, 90);
            remote.SetTrack(PublicTrackType.Video, media, out _);

            // Remote unpublishes before offline and unsubscribe RPC succeeds.
            _harness.Sfu.EnqueueEvent(new SfuEvent
            {
                TrackUnpublished = new TrackUnpublished
                {
                    UserId = remote.UserId,
                    SessionId = remote.SessionId,
                    Type = SfuTrackType.Video
                }
            });
            await _harness.SettleAsync();
            await _harness.AdvanceSecondsAsync(0.2);

            Assert.That(remote.VideoTrack, Is.Null, "Precondition: VideoTrack is null after unsubscribe.");
            Assert.That(GetDetachedVideoTrackUnsubscribedOnSfu(remote.SessionId), Is.True,
                "Precondition: detached track is marked UnsubscribedOnSfu before FAST reconnect.");

            var trackAddedCount = 0;
            remote.TrackAdded += (_, _) => trackAddedCount++;

            // Trigger FAST reconnect; FakeSfu.InitialParticipants still has remote publishing Video, simulating
            // the remote republishing while this client was offline.
            var requestsBeforeReconnect = _harness.Sfu.UpdateSubscriptionsRequests.Count;
            _harness.Sfu.SendError(ErrorCode.ParticipantSignalLost, WebsocketReconnectStrategy.Fast);
            await _harness.SettleAsync();
            await _harness.AdvanceSecondsAsync(0.2);

            Assert.That(_harness.Sfu.JoinRequests.Last().ReconnectDetails.Strategy,
                Is.EqualTo(WebsocketReconnectStrategy.Fast),
                "Precondition: reconnect should have used FAST strategy (preserving Subscriber peer).");
            Assert.That(_harness.Sfu.UpdateSubscriptionsRequests.Count, Is.GreaterThan(requestsBeforeReconnect),
                "FAST reconnect must queue a post-join UpdateSubscriptions sync against the JoinResponse roster.");
            Assert.That(remote.IsVideoEnabled, Is.True,
                "JoinResponse snapshot must restore remote IsVideoEnabled to true.");
            Assert.That(remote.VideoTrack, Is.Not.Null,
                "After FAST reconnect syncs subscriptions for the republished remote, the live detached VideoTrack must recover.");
            Assert.That(trackAddedCount, Is.EqualTo(1),
                "Recovering the detached VideoTrack after FAST reconnect must raise TrackAdded once.");
        }

        private async Task
            When_fast_reconnect_snapshot_drops_video_expect_retained_remote_disabled_and_both_events_fired_Async()
        {
            var remoteSfu = new SfuParticipant
            {
                SessionId = "remote-fast-drop",
                UserId = "user-fast-drop",
                TrackLookupPrefix = "prefix-remote-fast-drop",
                PublishedTracks = { SfuTrackType.Audio, SfuTrackType.Video, SfuTrackType.ScreenShare }
            };
            _harness.Sfu.InitialParticipants.Add(remoteSfu);

            var call = await _harness.ConnectAndJoinAsync();
            _harness.Client.VideoDeviceManager.SetEnabled(true);
            await _harness.SettleAsync();

            var local = (StreamVideoCallParticipant)call.GetLocalParticipant();
            var remote = (StreamVideoCallParticipant)call.Participants.Single(p => p.SessionId == "remote-fast-drop");
            var videoMedia = TryCreateSendingVideoTrack(160, 90);
            var shareMedia = TryCreateSendingVideoTrack(320, 180);
            remote.SetTrack(PublicTrackType.Video, videoMedia, out var videoTrack);
            remote.SetTrack(PublicTrackType.ScreenShare, shareMedia, out var shareTrack);

            var videoTrackEvents = new List<(bool TrackEnabled, bool ParticipantVideoEnabled, bool ContainsVideo)>();
            videoTrack.EnabledChanged += enabled => videoTrackEvents.Add((
                enabled,
                remote.IsVideoEnabled,
                remote.PublishedTracks.Contains(PublicTrackType.Video)));

            var shareTrackEvents = new List<bool>();
            shareTrack.EnabledChanged += enabled => shareTrackEvents.Add(enabled);

            var participantTrackEvents =
                new List<(IStreamTrack Track, bool TrackEnabled, bool ParticipantVideoEnabled, bool ContainsVideo)>();
            remote.TrackIsEnabledChanged += (_, track) => participantTrackEvents.Add((
                track,
                track.IsEnabled,
                remote.IsVideoEnabled,
                remote.PublishedTracks.Contains(PublicTrackType.Video)));

            var localTrackEvents = 0;
            local.TrackIsEnabledChanged += (_, _) => localTrackEvents++;

            // Simulate remote disabling Video and ScreenShare while this client was offline, then FAST reconnect.
            remoteSfu.PublishedTracks.Clear();
            remoteSfu.PublishedTracks.Add(SfuTrackType.Audio);

            _harness.Sfu.SendError(ErrorCode.ParticipantSignalLost, WebsocketReconnectStrategy.Fast);
            await _harness.SettleAsync();

            Assert.That(_harness.Sfu.JoinRequests.Last().ReconnectDetails.Strategy,
                Is.EqualTo(WebsocketReconnectStrategy.Fast),
                "Precondition: reconnect should have used FAST strategy.");
            Assert.That(call.Participants.Single(p => p.SessionId == "remote-fast-drop"), Is.SameAs(remote),
                "FAST reconnect must retain the remote participant instance.");
            Assert.That(remote.IsVideoEnabled, Is.False,
                "FAST snapshot without Video must flip retained remote IsVideoEnabled to false.");
            Assert.That(remote.IsScreenSharing, Is.False,
                "FAST snapshot without ScreenShare must flip retained remote IsScreenSharing to false.");
            Assert.That(videoTrack.IsEnabled, Is.False,
                "FAST snapshot without Video must flip retained VideoTrack.IsEnabled to false.");
            Assert.That(shareTrack.IsEnabled, Is.False,
                "FAST snapshot without ScreenShare must flip retained ScreenShareTrack.IsEnabled to false.");
            Assert.That(remote.VideoTrack, Is.Null,
                "FAST snapshot without Video must clear VideoTrack.");

            Assert.That(videoTrackEvents, Has.Count.EqualTo(1),
                "FAST snapshot without Video must fire IStreamTrack.EnabledChanged once.");
            Assert.That(videoTrackEvents[0], Is.EqualTo((false, false, false)),
                "EnabledChanged handler must observe IsEnabled=false, IsVideoEnabled=false, and committed PublishedTracks.");

            Assert.That(shareTrackEvents, Is.EqualTo(new[] { false }),
                "FAST snapshot without ScreenShare must fire ScreenShareTrack.EnabledChanged(false).");

            var videoParticipantEvents = participantTrackEvents.Where(e => ReferenceEquals(e.Track, videoTrack)).ToList();
            Assert.That(videoParticipantEvents, Has.Count.EqualTo(1),
                "FAST snapshot without Video must fire IStreamVideoCallParticipant.TrackIsEnabledChanged once for Video.");
            Assert.That(videoParticipantEvents[0].TrackEnabled, Is.False);
            Assert.That(videoParticipantEvents[0].ParticipantVideoEnabled, Is.False);
            Assert.That(videoParticipantEvents[0].ContainsVideo, Is.False,
                "TrackIsEnabledChanged handler must see committed PublishedTracks without Video.");

            Assert.That(participantTrackEvents.Count(e => ReferenceEquals(e.Track, shareTrack) && !e.TrackEnabled),
                Is.EqualTo(1),
                "FAST snapshot without ScreenShare must fire TrackIsEnabledChanged(false) for ScreenShare.");

            Assert.That(local.IsVideoEnabled, Is.True,
                "Remote snapshot reconciliation must never alter local participant IsVideoEnabled.");
            Assert.That(localTrackEvents, Is.EqualTo(0),
                "Remote snapshot reconciliation must never fire TrackIsEnabledChanged on the local participant.");
        }

        private async Task
            When_track_unpublished_before_set_track_expect_track_disabled_inside_track_added_Async()
        {
            var call = await _harness.ConnectAndJoinAsync();
            var remote = await AddRemoteParticipantAsync("remote-unpub-first", "user-unpub-first",
                SfuTrackType.Audio, SfuTrackType.ScreenShare, SfuTrackType.Video);

            // Unpublish Audio, ScreenShare, and Video before WebRTC delivers any MediaStream / SetTrack.
            foreach (var sfuTrackType in new[] { SfuTrackType.Audio, SfuTrackType.ScreenShare, SfuTrackType.Video })
            {
                _harness.Sfu.EnqueueEvent(new SfuEvent
                {
                    TrackUnpublished = new TrackUnpublished
                    {
                        UserId = remote.UserId,
                        SessionId = remote.SessionId,
                        Type = sfuTrackType
                    }
                });
            }

            await _harness.SettleAsync();

            var observedInParticipantTrackAdded = new List<(IStreamTrack Track, bool IsEnabled)>();
            remote.TrackAdded += (_, track) => observedInParticipantTrackAdded.Add((track, track.IsEnabled));

            var observedInCallTrackAdded = new List<(IStreamTrack Track, bool IsEnabled)>();
            call.ParticipantTrackAdded += (_, track) => observedInCallTrackAdded.Add((track, track.IsEnabled));

            var trackEnabledEvents = new List<(IStreamTrack Track, bool IsEnabled)>();
            remote.TrackIsEnabledChanged += (_, track) => trackEnabledEvents.Add((track, track.IsEnabled));

            var bindMethod = typeof(RtcSession).GetMethod(
                "BindSubscriberStream",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(bindMethod, Is.Not.Null, "Expected internal RtcSession.BindSubscriberStream method.");

            // ScreenShare bound through BindSubscriberStream after TrackUnpublished.
            var shareMedia = TryCreateSendingVideoTrack(160, 90);
            var shareStream = new MediaStream();
            _disposables.Add(shareStream);
            shareStream.AddTrack(shareMedia);
            bindMethod.Invoke(_harness.Session, new object[] { remote, "TRACK_TYPE_SCREEN_SHARE", shareStream });

            // Audio bound through BindSubscriberStream after TrackUnpublished (even though BindSubscriberStream sets track.Enabled = true).
            var audioMedia = TryCreateAudioTrack();
            var audioStream = new MediaStream();
            _disposables.Add(audioStream);
            audioStream.AddTrack(audioMedia);
            bindMethod.Invoke(_harness.Session, new object[] { remote, "TRACK_TYPE_AUDIO", audioStream });

            // Direct SetTrack(Video) after TrackUnpublished.
            var videoMedia = TryCreateSendingVideoTrack(160, 90);
            remote.SetTrack(PublicTrackType.Video, videoMedia, out var videoTrack);

            Assert.That(observedInParticipantTrackAdded, Has.Count.EqualTo(3),
                "TrackAdded must fire for each attached track.");
            Assert.That(observedInParticipantTrackAdded.All(entry => !entry.IsEnabled), Is.True,
                "All tracks attached after TrackUnpublished must expose IsEnabled == false inside participant TrackAdded.");
            Assert.That(observedInCallTrackAdded, Has.Count.EqualTo(2),
                "Call ParticipantTrackAdded must fire for each stream bound via BindSubscriberStream.");
            Assert.That(observedInCallTrackAdded.All(entry => !entry.IsEnabled), Is.True,
                "Tracks attached after TrackUnpublished must expose IsEnabled == false inside call ParticipantTrackAdded.");
            Assert.That(videoTrack.IsEnabled, Is.False,
                "Direct SetTrack after TrackUnpublished must initialize VideoTrack.IsEnabled to false.");
            Assert.That(trackEnabledEvents, Is.Empty,
                "Initializing an unpublished track inside SetTrack must not raise spurious TrackIsEnabledChanged events.");

            // Subsequent TrackPublished flips the retained Audio and ScreenShare tracks back to enabled and fires both events.
            var audioEnabledChanged = new List<bool>();
            remote.AudioTrack.EnabledChanged += enabled => audioEnabledChanged.Add(enabled);

            _harness.Sfu.EnqueueEvent(new SfuEvent
            {
                TrackPublished = new TrackPublished
                {
                    UserId = remote.UserId,
                    SessionId = remote.SessionId,
                    Type = SfuTrackType.Audio
                }
            });
            await _harness.SettleAsync();

            Assert.That(remote.AudioTrack.IsEnabled, Is.True,
                "Subsequent TrackPublished(Audio) must enable the previously unpublished AudioTrack.");
            Assert.That(audioEnabledChanged, Is.EqualTo(new[] { true }),
                "Subsequent TrackPublished(Audio) must fire AudioTrack.EnabledChanged(true).");
            Assert.That(trackEnabledEvents, Has.Count.EqualTo(1),
                "Subsequent TrackPublished(Audio) must fire participant TrackIsEnabledChanged once.");
            Assert.That(trackEnabledEvents[0].IsEnabled, Is.True);
        }

        private async Task
            When_remote_track_published_or_unpublished_expect_event_handlers_see_committed_published_tracks_Async()
        {
            var call = await _harness.ConnectAndJoinAsync();
            await AddRemoteParticipantAsync("remote-order-other", "user-order-other",
                SfuTrackType.Audio, SfuTrackType.Video);
            var remote = await AddRemoteParticipantAsync("remote-order", "user-order",
                SfuTrackType.Audio, SfuTrackType.ScreenShare);

            var shareMedia = TryCreateSendingVideoTrack(160, 90);
            remote.SetTrack(PublicTrackType.ScreenShare, shareMedia, out var shareTrack);

            var observedInTrackEnabled = new List<(bool EventEnabled, bool ContainsShare, bool IsScreenSharing, string Name)>();
            shareTrack.EnabledChanged += enabled => observedInTrackEnabled.Add((
                enabled,
                remote.PublishedTracks.Contains(PublicTrackType.ScreenShare),
                remote.IsScreenSharing,
                remote.Name));

            var observedInParticipantEvent = new List<(bool TrackEnabled, bool ContainsShare, bool IsScreenSharing, string Name)>();
            remote.TrackIsEnabledChanged += (_, track) => observedInParticipantEvent.Add((
                track.IsEnabled,
                remote.PublishedTracks.Contains(PublicTrackType.ScreenShare),
                remote.IsScreenSharing,
                remote.Name));

            var observedInSortedEvent = new List<(bool ContainsShare, bool IsScreenSharing)>();
            call.SortedParticipantsUpdated += () => observedInSortedEvent.Add((
                remote.PublishedTracks.Contains(PublicTrackType.ScreenShare),
                remote.IsScreenSharing));

            _harness.Sfu.EnqueueEvent(new SfuEvent
            {
                TrackUnpublished = new TrackUnpublished
                {
                    UserId = remote.UserId,
                    SessionId = remote.SessionId,
                    Type = SfuTrackType.ScreenShare,
                    Participant = new SfuParticipant
                    {
                        SessionId = remote.SessionId,
                        UserId = remote.UserId,
                        Name = "AfterUnpublish",
                        TrackLookupPrefix = remote.TrackLookupPrefix,
                        PublishedTracks = { SfuTrackType.Audio }
                    }
                }
            });
            await _harness.SettleAsync();

            _harness.Sfu.EnqueueEvent(new SfuEvent
            {
                TrackPublished = new TrackPublished
                {
                    UserId = remote.UserId,
                    SessionId = remote.SessionId,
                    Type = SfuTrackType.ScreenShare,
                    Participant = new SfuParticipant
                    {
                        SessionId = remote.SessionId,
                        UserId = remote.UserId,
                        Name = "AfterPublish",
                        TrackLookupPrefix = remote.TrackLookupPrefix,
                        PublishedTracks = { SfuTrackType.Audio, SfuTrackType.ScreenShare }
                    }
                }
            });
            await _harness.SettleAsync();

            Assert.That(observedInTrackEnabled, Is.EqualTo(new[]
            {
                (false, false, false, "AfterUnpublish"),
                (true, true, true, "AfterPublish")
            }), "IStreamTrack.EnabledChanged handlers must observe committed PublishedTracks and participant DTO fields.");

            Assert.That(observedInParticipantEvent, Is.EqualTo(new[]
            {
                (false, false, false, "AfterUnpublish"),
                (true, true, true, "AfterPublish")
            }), "TrackIsEnabledChanged handlers must observe committed PublishedTracks and participant DTO fields.");

            Assert.That(observedInSortedEvent, Has.Count.GreaterThanOrEqualTo(2),
                "SortedParticipantsUpdated should run after TrackUnpublished and TrackPublished.");
            Assert.That(observedInSortedEvent[0], Is.EqualTo((false, false)),
                "SortedParticipantsUpdated on TrackUnpublished must observe committed PublishedTracks.");
            Assert.That(observedInSortedEvent[observedInSortedEvent.Count - 1], Is.EqualTo((true, true)),
                "SortedParticipantsUpdated on TrackPublished must observe committed PublishedTracks.");
        }

        private async Task
            When_server_pause_toggles_expect_track_is_enabled_changed_only_on_effective_transitions_Async()
        {
            var call = await _harness.ConnectAndJoinAsync();
            var local = (StreamVideoCallParticipant)call.GetLocalParticipant();
            var remote = await AddRemoteParticipantAsync("remote-pause-eff", "user-pause-eff",
                SfuTrackType.Audio, SfuTrackType.Video, SfuTrackType.ScreenShare);

            var shareMedia = TryCreateSendingVideoTrack(160, 90);
            remote.SetTrack(PublicTrackType.ScreenShare, shareMedia, out var shareTrack);

            var trackEvents = new List<bool>();
            shareTrack.EnabledChanged += enabled => trackEvents.Add(enabled);

            var participantEvents = new List<bool>();
            remote.TrackIsEnabledChanged += (_, track) => participantEvents.Add(track.IsEnabled);

            // Pause while publisher enabled -> effective transition true -> false (1 event).
            remote.SetTrackPausedByServer(PublicTrackType.ScreenShare, true);
            // Duplicate pause -> no-op (0 events).
            remote.SetTrackPausedByServer(PublicTrackType.ScreenShare, true);
            // Unpause -> effective transition false -> true (1 event).
            remote.SetTrackPausedByServer(PublicTrackType.ScreenShare, false);
            // Duplicate unpause -> no-op (0 events).
            remote.SetTrackPausedByServer(PublicTrackType.ScreenShare, false);

            Assert.That(trackEvents, Is.EqualTo(new[] { false, true }),
                "EnabledChanged must fire only on effective server-pause transitions.");
            Assert.That(participantEvents, Is.EqualTo(new[] { false, true }),
                "TrackIsEnabledChanged must fire only on effective server-pause transitions.");

            // Unpublish ScreenShare -> effective transition true -> false (1 event), then pause/unpause must emit 0 events.
            remote.ApplyRemoteTrackUnpublished(PublicTrackType.ScreenShare, null);
            Assert.That(participantEvents, Is.EqualTo(new[] { false, true, false }),
                "Unpublishing an enabled ScreenShare must fire TrackIsEnabledChanged(false).");

            remote.SetTrackPausedByServer(PublicTrackType.ScreenShare, true);
            remote.SetTrackPausedByServer(PublicTrackType.ScreenShare, false);
            Assert.That(participantEvents, Is.EqualTo(new[] { false, true, false }),
                "Server pause/unpause while publisher is disabled must not raise TrackIsEnabledChanged.");

            // Unspecified track type and local participant must be safely ignored.
            Assert.DoesNotThrow(() => remote.SetTrackPausedByServer(PublicTrackType.Unspecified, true),
                "SetTrackPausedByServer with Unspecified track type must not throw.");
            var localEvents = 0;
            local.TrackIsEnabledChanged += (_, _) => localEvents++;
            Assert.DoesNotThrow(() => local.SetTrackPausedByServer(PublicTrackType.Video, true),
                "SetTrackPausedByServer on local participant must be a safe no-op.");
            Assert.That(localEvents, Is.EqualTo(0),
                "Server pause must never fire TrackIsEnabledChanged on the local participant.");
        }

        private async Task When_pending_track_buffered_expect_fast_reconnect_preserves_and_rejoin_purges_Async()
        {
            await _harness.ConnectAndJoinAsync();
            Assert.That(_harness.PeerConnections.CreatedSubscribers, Has.Count.EqualTo(1),
                "Precondition: initial join creates one Subscriber.");

            var onStreamAdded = typeof(RtcSession).GetMethod(
                "OnSubscriberStreamAdded",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(onStreamAdded, Is.Not.Null, "Expected private RtcSession.OnSubscriberStreamAdded method.");

            var pendingStream = CreateMediaStreamWithId("unknown-prefix:TRACK_TYPE_VIDEO");
            _disposables.Add(pendingStream);
            onStreamAdded.Invoke(_harness.Session, new object[] { pendingStream });

            Assert.That(GetPendingTrackCount(), Is.EqualTo(1),
                "Precondition: stream for unknown TrackLookupPrefix must be buffered in _pendingTracks.");

            // FAST reconnect reuses the existing Subscriber and must preserve buffered pending tracks.
            _harness.Sfu.SendError(ErrorCode.ParticipantSignalLost, WebsocketReconnectStrategy.Fast);
            await _harness.SettleAsync();

            Assert.That(_harness.PeerConnections.CreatedSubscribers, Has.Count.EqualTo(1),
                "FAST reconnect must reuse the existing Subscriber.");
            Assert.That(GetPendingTrackCount(), Is.EqualTo(1),
                "FAST reconnect must preserve _pendingTracks because the Subscriber is reused.");

            // Full REJOIN disposes and recreates the Subscriber, which must purge stale _pendingTracks.
            _harness.Sfu.RespondNextJoinWithReconnectedFalse();
            _harness.Sfu.SimulateUnexpectedDisconnect();
            await _harness.SettleAsync();

            Assert.That(_harness.PeerConnections.CreatedSubscribers, Has.Count.EqualTo(2),
                "REJOIN must create a replacement Subscriber.");
            Assert.That(GetPendingTrackCount(), Is.EqualTo(0),
                "REJOIN must purge _pendingTracks via DisposeSubscriber so dead MediaStreams cannot bind.");
        }

        private async Task
            When_coordinator_created_participant_receives_first_participant_updated_expect_sort_and_video_subscription_reconciled_Async()
        {
            var call = await _harness.ConnectAndJoinAsync();
            var audioOnlyRemote = await AddRemoteParticipantAsync("remote-coord-audio", "user-coord-audio",
                SfuTrackType.Audio);

            var streamCall = (StreamCall)call;
            streamCall.UpdateFromCoordinator(new CallSessionParticipantJoinedEventInternalDTO
            {
                CallCid = call.Cid,
                Participant = new CallParticipantResponseInternalDTO
                {
                    UserSessionId = "remote-coord-first",
                    Role = "user",
                    User = new UserResponseInternalDTO
                    {
                        Id = "user-coord-first",
                        Custom = new Dictionary<string, object>()
                    }
                }
            }, streamCall.Cache);
            await _harness.SettleAsync();
            await _harness.AdvanceSecondsAsync(0.2);

            var coordinatorParticipant =
                (StreamVideoCallParticipant)call.Participants.Single(p => p.SessionId == "remote-coord-first");
            Assert.That(coordinatorParticipant.IsVideoEnabled, Is.False,
                "Precondition: coordinator-created participant has no published tracks before its first SFU snapshot.");
            var initialOrder = call.SortedParticipants.Select(p => p.SessionId).ToList();
            Assert.That(initialOrder.IndexOf(audioOnlyRemote.SessionId),
                Is.LessThan(initialOrder.IndexOf(coordinatorParticipant.SessionId)),
                "Precondition: existing audio-only participant sorts ahead of coordinator-created participant without published media.");

            var sortUpdatedCount = 0;
            call.SortedParticipantsUpdated += () => sortUpdatedCount++;
            var requestsBeforeUpdate = _harness.Sfu.UpdateSubscriptionsRequests.Count;

            _harness.Sfu.EnqueueEvent(new SfuEvent
            {
                ParticipantUpdated = new ParticipantUpdated
                {
                    Participant = new SfuParticipant
                    {
                        SessionId = coordinatorParticipant.SessionId,
                        UserId = coordinatorParticipant.UserId,
                        TrackLookupPrefix = "prefix-remote-coord-first",
                        PublishedTracks = { SfuTrackType.Audio, SfuTrackType.Video }
                    }
                }
            });
            await _harness.SettleAsync();
            await _harness.AdvanceSecondsAsync(0.2);

            Assert.That(coordinatorParticipant.IsVideoEnabled, Is.True,
                "First SFU ParticipantUpdated must apply PublishedTracks on a coordinator-created participant.");
            Assert.That(sortUpdatedCount, Is.EqualTo(1),
                "First SFU ParticipantUpdated adding published media on a coordinator-created participant must refresh sorted participants.");
            var updatedOrder = call.SortedParticipants.Select(p => p.SessionId).ToList();
            Assert.That(updatedOrder.IndexOf(coordinatorParticipant.SessionId),
                Is.LessThan(updatedOrder.IndexOf(audioOnlyRemote.SessionId)),
                "Coordinator-created participant publishing video must sort ahead of audio-only participant.");
            Assert.That(_harness.Sfu.UpdateSubscriptionsRequests.Count, Is.GreaterThan(requestsBeforeUpdate),
                "First SFU ParticipantUpdated adding published media must queue an UpdateSubscriptions RPC.");
            Assert.That(
                _harness.Sfu.UpdateSubscriptionsRequests.Last().Tracks.Any(t =>
                    t.SessionId == coordinatorParticipant.SessionId && t.TrackType == SfuTrackType.Video),
                Is.True,
                "Reconciled UpdateSubscriptions RPC must subscribe to the coordinator-created participant's Video track.");
        }

        private async Task
            When_coordinator_created_participant_receives_participant_joined_expect_sort_and_video_subscription_reconciled_Async()
        {
            var call = await _harness.ConnectAndJoinAsync();
            var audioOnlyRemote = await AddRemoteParticipantAsync("remote-coord-join-audio", "user-coord-join-audio",
                SfuTrackType.Audio);

            var streamCall = (StreamCall)call;
            streamCall.UpdateFromCoordinator(new CallSessionParticipantJoinedEventInternalDTO
            {
                CallCid = call.Cid,
                Participant = new CallParticipantResponseInternalDTO
                {
                    UserSessionId = "remote-coord-join-first",
                    Role = "user",
                    User = new UserResponseInternalDTO
                    {
                        Id = "user-coord-join-first",
                        Custom = new Dictionary<string, object>()
                    }
                }
            }, streamCall.Cache);
            await _harness.AdvanceSecondsAsync(0.2);

            // Execute a fresh UpdateSubscriptions at the current fake clock time so the next SettleAsync
            // stays inside the debounce window and proves OnSfuParticipantJoined reconciles synchronously.
            audioOnlyRemote.SetIncomingAudioEnabled(true);
            await _harness.SettleAsync();

            var coordinatorParticipant =
                (StreamVideoCallParticipant)call.Participants.Single(p => p.SessionId == "remote-coord-join-first");
            Assert.That(coordinatorParticipant.IsVideoEnabled, Is.False,
                "Precondition: coordinator-created participant has no published tracks before SFU ParticipantJoined.");
            Assert.That(_harness.Session.ShouldSubscribeToRemoteVideo(coordinatorParticipant), Is.False,
                "Precondition: coordinator-created participant must not hold a video subscription slot before publishing.");
            var initialOrder = call.SortedParticipants.Select(p => p.SessionId).ToList();
            Assert.That(initialOrder.IndexOf(audioOnlyRemote.SessionId),
                Is.LessThan(initialOrder.IndexOf(coordinatorParticipant.SessionId)),
                "Precondition: existing audio-only participant sorts ahead of coordinator-created participant without published media.");

            var sortUpdatedCount = 0;
            var participantJoinedCount = 0;
            call.SortedParticipantsUpdated += () => sortUpdatedCount++;
            call.ParticipantJoined += _ => participantJoinedCount++;
            var requestsBeforeJoined = _harness.Sfu.UpdateSubscriptionsRequests.Count;

            _harness.Sfu.EnqueueEvent(new SfuEvent
            {
                ParticipantJoined = new ParticipantJoined
                {
                    CallCid = call.Cid,
                    Participant = new SfuParticipant
                    {
                        SessionId = coordinatorParticipant.SessionId,
                        UserId = coordinatorParticipant.UserId,
                        TrackLookupPrefix = "prefix-remote-coord-join-first",
                        PublishedTracks = { SfuTrackType.Audio, SfuTrackType.Video }
                    }
                }
            });
            await _harness.SettleAsync();

            Assert.That(_harness.Sfu.UpdateSubscriptionsRequests.Count, Is.EqualTo(requestsBeforeJoined),
                "Precondition: UpdateSubscriptions must still be debounced before advancing fake time.");
            Assert.That(participantJoinedCount, Is.EqualTo(0),
                "SFU ParticipantJoined for a coordinator-created participant must not raise ParticipantJoined a second time.");
            Assert.That(coordinatorParticipant.IsVideoEnabled, Is.True,
                "SFU ParticipantJoined must apply PublishedTracks on a coordinator-created participant.");
            Assert.That(_harness.Session.ShouldSubscribeToRemoteVideo(coordinatorParticipant), Is.True,
                "SFU ParticipantJoined must reconcile RemoteVideoAutoSubscriptionSelector synchronously.");
            Assert.That(sortUpdatedCount, Is.EqualTo(1),
                "SFU ParticipantJoined adding published media on a coordinator-created participant must refresh sorted participants.");
            var updatedOrder = call.SortedParticipants.Select(p => p.SessionId).ToList();
            Assert.That(updatedOrder.IndexOf(coordinatorParticipant.SessionId),
                Is.LessThan(updatedOrder.IndexOf(audioOnlyRemote.SessionId)),
                "Coordinator-created participant publishing video via ParticipantJoined must sort ahead of audio-only participant.");

            await _harness.AdvanceSecondsAsync(0.2);

            Assert.That(_harness.Sfu.UpdateSubscriptionsRequests.Count, Is.GreaterThan(requestsBeforeJoined),
                "SFU ParticipantJoined must queue an UpdateSubscriptions RPC.");
            Assert.That(
                _harness.Sfu.UpdateSubscriptionsRequests.Last().Tracks.Any(t =>
                    t.SessionId == coordinatorParticipant.SessionId && t.TrackType == SfuTrackType.Video),
                Is.True,
                "Queued UpdateSubscriptions RPC must subscribe to the coordinator-created participant's Video track.");
        }

        private async Task
            When_fast_reconnect_snapshot_changes_published_tracks_expect_sorted_participants_reordered_Async()
        {
            var call = await _harness.ConnectAndJoinAsync();
            var remoteA = await AddRemoteParticipantAsync("remote-fast-sort-a", "user-fast-sort-a",
                SfuTrackType.Audio, SfuTrackType.Video);
            var remoteB = await AddRemoteParticipantAsync("remote-fast-sort-b", "user-fast-sort-b",
                SfuTrackType.Audio);

            var initialOrder = call.SortedParticipants.Select(p => p.SessionId).ToList();
            Assert.That(initialOrder.IndexOf(remoteA.SessionId), Is.LessThan(initialOrder.IndexOf(remoteB.SessionId)),
                "Precondition: video-publishing remote-a sorts ahead of audio-only remote-b.");

            var sortUpdatedCount = 0;
            call.SortedParticipantsUpdated += () => sortUpdatedCount++;

            var localSessionId = _harness.Session.SessionId.ToString();
            var reconnectState = new SfuCallState
            {
                ParticipantCount = new SfuParticipantCount { Total = 3 },
                Participants =
                {
                    new SfuParticipant
                    {
                        SessionId = localSessionId,
                        UserId = "local-user",
                        TrackLookupPrefix = "prefix-local",
                        PublishedTracks = { SfuTrackType.Audio }
                    },
                    new SfuParticipant
                    {
                        SessionId = remoteA.SessionId,
                        UserId = remoteA.UserId,
                        TrackLookupPrefix = remoteA.TrackLookupPrefix,
                        PublishedTracks = { SfuTrackType.Audio }
                    },
                    new SfuParticipant
                    {
                        SessionId = remoteB.SessionId,
                        UserId = remoteB.UserId,
                        TrackLookupPrefix = remoteB.TrackLookupPrefix,
                        PublishedTracks = { SfuTrackType.Audio, SfuTrackType.Video }
                    }
                }
            };

            ((StreamCall)call).UpdateFromSfu(new JoinResponse { CallState = reconnectState });

            Assert.That(remoteA.IsVideoEnabled, Is.False,
                "Reconnect snapshot dropping Video must set remote-a IsVideoEnabled to false.");
            Assert.That(remoteB.IsVideoEnabled, Is.True,
                "Reconnect snapshot adding Video must set remote-b IsVideoEnabled to true.");
            Assert.That(sortUpdatedCount, Is.EqualTo(1),
                "Reconnect JoinResponse changing retained participants' published media must raise SortedParticipantsUpdated.");
            var updatedOrder = call.SortedParticipants.Select(p => p.SessionId).ToList();
            Assert.That(updatedOrder.IndexOf(remoteB.SessionId), Is.LessThan(updatedOrder.IndexOf(remoteA.SessionId)),
                "After reconnect snapshot swaps video publishers, remote-b must sort ahead of remote-a.");
        }

        private int GetPendingTrackCount()
        {
            var field = typeof(RtcSession).GetField(
                "_pendingTracks",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, "Expected private RtcSession._pendingTracks field.");
            return ((IReadOnlyCollection<object>)field.GetValue(_harness.Session)).Count;
        }

        private static MediaStream CreateMediaStreamWithId(string streamId)
        {
            var contextProperty = typeof(WebRTC).GetProperty(
                "Context",
                BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.That(contextProperty, Is.Not.Null, "Expected internal WebRTC.Context property.");
            var context = contextProperty.GetValue(null);
            var ptr = (IntPtr)context.GetType()
                .GetMethod("CreateMediaStream", BindingFlags.Instance | BindingFlags.Public)
                .Invoke(context, new object[] { streamId });
            return (MediaStream)Activator.CreateInstance(
                typeof(MediaStream),
                BindingFlags.Instance | BindingFlags.NonPublic,
                binder: null,
                args: new object[] { ptr },
                culture: null);
        }

        private bool HasDetachedVideoTrack(string sessionId)
            => GetDetachedVideoTrackDictionary().Contains(sessionId);

        private bool GetDetachedVideoTrackRequireFreshFrame(string sessionId)
        {
            var entry = GetDetachedVideoTrackEntry(sessionId);
            var requireFreshFrameProp = entry.GetType().GetProperty("RequireFreshFrame");
            Assert.That(requireFreshFrameProp, Is.Not.Null, "Expected DetachedVideoTrackEntry.RequireFreshFrame property.");
            return (bool)requireFreshFrameProp.GetValue(entry);
        }

        private bool GetDetachedVideoTrackUnsubscribedOnSfu(string sessionId)
        {
            var entry = GetDetachedVideoTrackEntry(sessionId);
            var unsubscribedProp = entry.GetType().GetProperty("UnsubscribedOnSfu");
            Assert.That(unsubscribedProp, Is.Not.Null, "Expected DetachedVideoTrackEntry.UnsubscribedOnSfu property.");
            return (bool)unsubscribedProp.GetValue(entry);
        }

        private object GetDetachedVideoTrackEntry(string sessionId)
        {
            var dict = GetDetachedVideoTrackDictionary();
            Assert.That(dict.Contains(sessionId), Is.True,
                $"Expected detached live video entry for session '{sessionId}'.");
            return dict[sessionId];
        }

        private IDictionary GetDetachedVideoTrackDictionary()
        {
            var field = typeof(RtcSession).GetField(
                "_detachedLiveVideoBySessionId",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, "Expected RtcSession._detachedLiveVideoBySessionId field.");
            return (IDictionary)field.GetValue(_harness.Session);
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

        private AudioStreamTrack TryCreateAudioTrack()
        {
            try
            {
                var track = new AudioStreamTrack();
                _disposables.Add(track);
                return track;
            }
            catch (Exception exception)
            {
                Assert.Ignore(
                    "AudioStreamTrack cannot be constructed in this Editor session (" +
                    exception.GetType().Name + ": " + exception.Message + ").");
                return null;
            }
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
