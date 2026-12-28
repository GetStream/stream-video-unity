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
using StreamVideo.Core.StatefulModels.MediaBinding;
using StreamVideo.Core.StatefulModels.Tracks;
using StreamVideo.Tests.Shared;
using StreamVideo.v1.Sfu.Events;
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
    /// Integration tests for participant-level media binding on <see cref="StreamVideoCallParticipant"/>,
    /// including target validation, <see cref="IStreamVideoCallParticipant.TrackIsEnabledChanged"/> semantics,
    /// fresh-frame probe gating, direct track-level overrides, local preview and no-op local audio, remote audio
    /// reuse, reconnect identity behavior, and call/client teardown.
    /// </summary>
    internal sealed class ParticipantMediaBindingIntegrationTests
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
        public IEnumerator When_target_is_null_or_destroyed_or_participant_disposed_expect_rejected()
            => When_target_is_null_or_destroyed_or_participant_disposed_expect_rejected_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_local_participant_bound_expect_preview_lifecycle_noop_audio_and_empty_screenshare()
            => When_local_participant_bound_expect_preview_lifecycle_noop_audio_and_empty_screenshare_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_remote_track_paused_or_disabled_expect_track_is_enabled_changed_matches_effective_state()
            => When_remote_track_paused_or_disabled_expect_track_is_enabled_changed_matches_effective_state_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_remote_video_reenabled_with_same_texture_expect_fresh_frame_probe_gates_display()
            => When_remote_video_reenabled_with_same_texture_expect_fresh_frame_probe_gates_display_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_remote_video_fresh_frame_wait_times_out_expect_fallback_display_and_polling_stops()
            => When_remote_video_fresh_frame_wait_times_out_expect_fallback_display_and_polling_stops_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_remote_video_server_paused_during_fresh_frame_wait_expect_probe_restarts_on_unpause()
            => When_remote_video_server_paused_during_fresh_frame_wait_expect_probe_restarts_on_unpause_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_direct_track_binding_overrides_managed_binding_expect_cancelled_and_not_resurrected()
            => When_direct_track_binding_overrides_managed_binding_expect_cancelled_and_not_resurrected_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_remote_audio_track_replaced_or_transferred_expect_single_owner_and_app_settings_preserved()
            => When_remote_audio_track_replaced_or_transferred_expect_single_owner_and_app_settings_preserved_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_two_audio_sources_share_gameobject_expect_releasing_one_preserves_other_filter()
            => When_two_audio_sources_share_gameobject_expect_releasing_one_preserves_other_filter_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_managed_audio_track_disposed_directly_expect_playback_stopped_and_loop_restored()
            => When_managed_audio_track_disposed_directly_expect_playback_stopped_and_loop_restored_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_fast_reconnect_completes_expect_same_participant_bindings_reattach_replacement_tracks()
            => When_fast_reconnect_completes_expect_same_participant_bindings_reattach_replacement_tracks_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_full_rejoin_completes_expect_remote_binding_preserved_and_old_local_session_released()
            => When_full_rejoin_completes_expect_remote_binding_preserved_and_old_local_session_released_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_call_left_or_client_disposed_expect_active_bindings_released()
            => When_call_left_or_client_disposed_expect_active_bindings_released_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        private async Task When_target_is_null_or_destroyed_or_participant_disposed_expect_rejected_Async()
        {
            var call = await _harness.ConnectAndJoinAsync();
            var local = call.GetLocalParticipant();

            Assert.Throws<ArgumentNullException>(() => local.SetVideoRenderTarget((RawImage)null),
                "Null RawImage must be rejected.");
            Assert.Throws<ArgumentNullException>(() => local.SetVideoRenderTarget((UiImage)null),
                "Null UI Toolkit Image must be rejected.");
            Assert.Throws<ArgumentNullException>(() => local.SetScreenShareRenderTarget((RawImage)null),
                "Null screen-share RawImage must be rejected.");
            Assert.Throws<ArgumentNullException>(() => local.SetScreenShareRenderTarget((UiImage)null),
                "Null screen-share UI Toolkit Image must be rejected.");
            Assert.Throws<ArgumentNullException>(() => local.SetAudioSourceTarget(null),
                "Null AudioSource must be rejected.");

            var destroyedRaw = CreateRawImage("DestroyedRaw");
            Object.DestroyImmediate(destroyedRaw.gameObject);
            Assert.Throws<ArgumentNullException>(() => local.SetVideoRenderTarget(destroyedRaw),
                "Destroyed RawImage must be rejected.");
            Assert.Throws<ArgumentNullException>(() => local.SetScreenShareRenderTarget(destroyedRaw),
                "Destroyed screen-share RawImage must be rejected.");

            var destroyedAudio = CreateAudioSource("DestroyedAudio");
            Object.DestroyImmediate(destroyedAudio.gameObject);
            Assert.Throws<ArgumentNullException>(() => local.SetAudioSourceTarget(destroyedAudio),
                "Destroyed AudioSource must be rejected.");

            var remote = await AddRemoteParticipantAsync("remote-disposed", "user-remote-disposed");
            ((IDisposable)remote).Dispose();

            var liveRaw = CreateRawImage("LiveRaw");
            var liveAudio = CreateAudioSource("LiveAudio");
            Assert.Throws<ObjectDisposedException>(() => remote.SetVideoRenderTarget(liveRaw),
                "Disposed participant must reject SetVideoRenderTarget(RawImage).");
            Assert.Throws<ObjectDisposedException>(() => remote.SetVideoRenderTarget(new UiImage()),
                "Disposed participant must reject SetVideoRenderTarget(Image).");
            Assert.Throws<ObjectDisposedException>(() => remote.SetScreenShareRenderTarget(liveRaw),
                "Disposed participant must reject SetScreenShareRenderTarget(RawImage).");
            Assert.Throws<ObjectDisposedException>(() => remote.SetScreenShareRenderTarget(new UiImage()),
                "Disposed participant must reject SetScreenShareRenderTarget(Image).");
            Assert.Throws<ObjectDisposedException>(() => remote.SetAudioSourceTarget(liveAudio),
                "Disposed participant must reject SetAudioSourceTarget(AudioSource).");
        }

        private async Task When_local_participant_bound_expect_preview_lifecycle_noop_audio_and_empty_screenshare_Async()
        {
            var call = await _harness.ConnectAndJoinAsync();
            var local = call.GetLocalParticipant();

            var videoRaw = CreateRawImage("LocalVideoRaw", initiallyEnabled: true);
            var videoUi = new UiImage();
            var screenRaw = CreateRawImage("LocalScreenRaw", initiallyEnabled: true);
            var localAudio = CreateAudioSource("LocalAudio");
            localAudio.volume = 0.42f;
            localAudio.spatialBlend = 0.75f;
            localAudio.loop = false;

            using var videoHandle = local.SetVideoRenderTarget(videoRaw);
            using var screenHandle = local.SetScreenShareRenderTarget(screenRaw);
            using var audioHandle = local.SetAudioSourceTarget(localAudio);

            // Before camera is enabled and produces a frame, video & screen share must be hidden/empty.
            Assert.That(videoRaw.enabled, Is.False,
                "Local camera RawImage should be disabled before the camera produces a valid frame.");
            Assert.That(ReferenceEquals(videoRaw.texture, null), Is.True,
                "Local camera RawImage texture should be null before a valid frame exists.");
            Assert.That(screenRaw.enabled, Is.False,
                "Local screen-share RawImage should stay disabled where local preview textures are unsupported.");
            Assert.That(ReferenceEquals(screenRaw.texture, null), Is.True,
                "Local screen-share RawImage texture should stay null.");

            // Local audio binding must be a safe no-op that never touches AudioSource settings or plays audio.
            Assert.That(localAudio.isPlaying, Is.False, "Local AudioSource must never play microphone loopback.");
            Assert.That(localAudio.volume, Is.EqualTo(0.42f), "Local AudioSource volume must be untouched.");
            Assert.That(localAudio.spatialBlend, Is.EqualTo(0.75f), "Local AudioSource spatialBlend must be untouched.");
            Assert.That(localAudio.loop, Is.False, "Local AudioSource loop must be untouched.");

            // Enable local camera and simulate a camera frame arriving into LocalPreview.
            _harness.Session.TrySetPublisherVideoTrackEnabled(true);
            var fakeCameraFrame = CreateTexture(128, 72);
            _harness.Session.LocalPreview.Render(fakeCameraFrame, published: null);

            Assert.That(videoRaw.texture, Is.SameAs(_harness.Session.LocalPreview.Texture),
                "Local RawImage should display the local preview texture once a real frame is rendered.");
            Assert.That(videoRaw.enabled, Is.True,
                "Local RawImage should be enabled once the local preview produces a valid frame.");

            // Turning local camera off clears and hides synchronously on the main thread.
            _harness.Session.TrySetPublisherVideoTrackEnabled(false);
            Assert.That(videoRaw.enabled, Is.False,
                "Disabling local camera must synchronously hide RawImage.");
            Assert.That(ReferenceEquals(videoRaw.texture, null), Is.True,
                "Disabling local camera must synchronously clear RawImage.texture.");

            // Re-enabling without a new frame stays empty until a fresh frame renders.
            _harness.Session.TrySetPublisherVideoTrackEnabled(true);
            Assert.That(videoRaw.enabled, Is.False,
                "Re-enabling local camera must stay empty until a fresh frame is rendered.");

            _harness.Session.LocalPreview.Render(fakeCameraFrame, published: null);
            Assert.That(videoRaw.enabled, Is.True,
                "Local RawImage should re-enable once a fresh local frame renders.");
            Assert.That(videoRaw.texture, Is.SameAs(_harness.Session.LocalPreview.Texture),
                "Local RawImage should display the local preview texture again.");

            // Switching to UI Toolkit Image transfers ownership cleanly and displays immediately since preview is live.
            using var uiHandle = local.SetVideoRenderTarget(videoUi);
            Assert.That(videoUi.image, Is.SameAs(_harness.Session.LocalPreview.Texture),
                "UI Toolkit Image should immediately display the live local preview.");
            Assert.That(videoRaw.enabled, Is.False,
                "Previous RawImage should be cleared and disabled when local binding switches to UI Toolkit Image.");
        }

        private async Task When_remote_track_paused_or_disabled_expect_track_is_enabled_changed_matches_effective_state_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var remote = await AddRemoteParticipantAsync("remote-events", "user-remote-events");
            var mediaTrack = TryCreateSendingVideoTrack(160, 90);
            remote.SetTrack(PublicTrackType.Video, mediaTrack, out var streamTrack);

            var events = new List<bool>();
            remote.TrackIsEnabledChanged += (_, track) => events.Add(track.IsEnabled);

            // Initially enabled -> server pause flips effective IsEnabled to false (1 event).
            remote.SetTrackPausedByServer(PublicTrackType.Video, true);
            Assert.That(streamTrack.IsEnabled, Is.False, "Effective IsEnabled should be false while server-paused.");
            Assert.That(events, Is.EqualTo(new[] { false }),
                "TrackIsEnabledChanged should fire once when SFU server pause changes effective IsEnabled.");

            // Publisher disables while already server-paused -> effective IsEnabled stays false (0 additional events).
            remote.NotifyTrackEnabled(PublicTrackType.Video, false);
            Assert.That(events, Is.EqualTo(new[] { false }),
                "TrackIsEnabledChanged must not fire redundantly when effective IsEnabled did not change.");

            // Server unpauses while publisher is still off -> effective IsEnabled stays false (0 additional events).
            remote.SetTrackPausedByServer(PublicTrackType.Video, false);
            Assert.That(events, Is.EqualTo(new[] { false }),
                "TrackIsEnabledChanged must not fire when unpausing while publisher remains disabled.");

            // Publisher re-enables -> effective IsEnabled becomes true (1 event).
            remote.NotifyTrackEnabled(PublicTrackType.Video, true);
            Assert.That(streamTrack.IsEnabled, Is.True, "Effective IsEnabled should be true after re-enable.");
            Assert.That(events, Is.EqualTo(new[] { false, true }),
                "TrackIsEnabledChanged should fire once when effective IsEnabled transitions back to true.");
        }

        private async Task When_remote_video_reenabled_with_same_texture_expect_fresh_frame_probe_gates_display_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var remote = await AddRemoteParticipantAsync("remote-fresh", "user-remote-fresh");
            var mediaTrack = TryCreateSendingVideoTrack(160, 90);
            var probe = new FakeFrameReadinessProbe();
            remote.SetTrack(PublicTrackType.Video, mediaTrack, out _, probe);

            var raw = CreateRawImage("RemoteFreshRaw", initiallyEnabled: false);
            using var handle = remote.SetVideoRenderTarget(raw);

            Assert.That(raw.texture, Is.SameAs(mediaTrack.Texture), "Precondition: initial live frame displayed.");
            Assert.That(raw.enabled, Is.True, "Precondition: RawImage enabled.");

            // Publisher turns camera off -> clears synchronously.
            remote.NotifyTrackEnabled(PublicTrackType.Video, false);
            Assert.That(raw.enabled, Is.False, "Publisher-off must hide RawImage synchronously.");
            Assert.That(ReferenceEquals(raw.texture, null), Is.True, "Publisher-off must clear texture synchronously.");

            // Publisher turns camera back on with same texture instance -> probe not ready yet.
            remote.NotifyTrackEnabled(PublicTrackType.Video, true);
            remote.Update();
            Assert.That(probe.BeginWaitingCount, Is.EqualTo(1),
                "Fresh-frame probe should start waiting on publisher re-enable.");
            Assert.That(raw.enabled, Is.False,
                "RawImage must stay hidden while fresh-frame probe has not confirmed a new decoded frame.");
            Assert.That(ReferenceEquals(raw.texture, null), Is.True,
                "RawImage must not display cached pre-mute texture before fresh-frame confirmation.");

            // Probe confirms a new decoded frame arrived on the same texture instance.
            probe.IsFreshFrameReady = true;
            remote.Update();
            Assert.That(raw.texture, Is.SameAs(mediaTrack.Texture),
                "RawImage should display the video texture once the probe confirms a fresh decoded frame.");
            Assert.That(raw.enabled, Is.True,
                "RawImage should enable once the fresh frame is confirmed.");
        }

        private async Task When_remote_video_fresh_frame_wait_times_out_expect_fallback_display_and_polling_stops_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var remote = await AddRemoteParticipantAsync("remote-fresh-timeout", "user-remote-fresh-timeout");
            var mediaTrack = TryCreateSendingVideoTrack(160, 90);
            var receiver = TryCreateVideoReceiver();
            var fakeTime = 10f;
            var probe = new WebRtcReceiverFrameReadinessProbe(
                receiver,
                () => fakeTime,
                WebRtcReceiverFrameReadinessProbe.DefaultMaxWaitSeconds);
            remote.SetTrack(PublicTrackType.Video, mediaTrack, out _, probe);

            var raw = CreateRawImage("RemoteFreshTimeoutRaw", initiallyEnabled: false);
            using var handle = remote.SetVideoRenderTarget(raw);

            Assert.That(raw.texture, Is.SameAs(mediaTrack.Texture), "Precondition: initial live frame displayed.");
            Assert.That(raw.enabled, Is.True, "Precondition: RawImage enabled.");

            remote.NotifyTrackEnabled(PublicTrackType.Video, false);
            Assert.That(raw.enabled, Is.False, "Publisher-off must hide RawImage synchronously.");

            remote.NotifyTrackEnabled(PublicTrackType.Video, true);
            remote.Update();
            Assert.That(raw.enabled, Is.False,
                "RawImage must stay hidden immediately after re-enable before a fresh frame or timeout.");

            fakeTime = 10f + WebRtcReceiverFrameReadinessProbe.DefaultMaxWaitSeconds - 0.1f;
            remote.Update();
            Assert.That(raw.enabled, Is.False,
                "RawImage must stay hidden while within the bounded fresh-frame wait window.");

            fakeTime = 10f + WebRtcReceiverFrameReadinessProbe.DefaultMaxWaitSeconds;
            remote.Update();
            Assert.That(raw.texture, Is.SameAs(mediaTrack.Texture),
                "RawImage should fall back to the track texture once the bounded fresh-frame wait expires.");
            Assert.That(raw.enabled, Is.True,
                "RawImage should re-enable once the bounded fresh-frame wait expires.");
            Assert.That(probe.PollHasFreshFrame(), Is.False,
                "Probe should stop waiting and polling once the wait window expires.");
        }

        private async Task When_remote_video_server_paused_during_fresh_frame_wait_expect_probe_restarts_on_unpause_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var remote = await AddRemoteParticipantAsync("remote-fresh-pause", "user-remote-fresh-pause");
            var mediaTrack = TryCreateSendingVideoTrack(160, 90);
            var probe = new FakeFrameReadinessProbe();
            remote.SetTrack(PublicTrackType.Video, mediaTrack, out _, probe);

            var raw = CreateRawImage("RemoteFreshPauseRaw", initiallyEnabled: false);
            using var handle = remote.SetVideoRenderTarget(raw);

            remote.NotifyTrackEnabled(PublicTrackType.Video, false);
            remote.SetTrackPausedByServer(PublicTrackType.Video, true);

            // Re-enabling while server-paused must defer starting the fresh-frame wait until unpause.
            remote.NotifyTrackEnabled(PublicTrackType.Video, true);
            Assert.That(probe.BeginWaitingCount, Is.EqualTo(0),
                "Fresh-frame probe must not start waiting while the track is paused by the server.");
            Assert.That(raw.enabled, Is.False,
                "RawImage must stay hidden while awaiting a fresh frame during server pause.");

            // Server unpauses -> probe starts waiting.
            remote.SetTrackPausedByServer(PublicTrackType.Video, false);
            Assert.That(probe.BeginWaitingCount, Is.EqualTo(1),
                "Fresh-frame probe should start waiting once server pause clears.");

            // Server pauses again before a fresh frame arrives -> probe resets cleanly.
            var resetBeforePause = probe.ResetCount;
            remote.SetTrackPausedByServer(PublicTrackType.Video, true);
            Assert.That(probe.ResetCount, Is.EqualTo(resetBeforePause + 1),
                "Fresh-frame probe should reset when server pause interrupts waiting.");

            // Server unpauses again -> probe restarts waiting and clears once a fresh frame arrives.
            remote.SetTrackPausedByServer(PublicTrackType.Video, false);
            Assert.That(probe.BeginWaitingCount, Is.EqualTo(2),
                "Fresh-frame probe should restart waiting after server unpause.");

            probe.IsFreshFrameReady = true;
            remote.Update();
            Assert.That(raw.texture, Is.SameAs(mediaTrack.Texture),
                "RawImage should display the video texture once the probe confirms a fresh frame after unpause.");
            Assert.That(raw.enabled, Is.True,
                "RawImage should enable once the fresh frame is confirmed after unpause.");
        }

        private async Task When_direct_track_binding_overrides_managed_binding_expect_cancelled_and_not_resurrected_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var remote = await AddRemoteParticipantAsync("remote-override", "user-remote-override");
            var mediaTrack1 = TryCreateSendingVideoTrack(160, 90);
            var mediaTrack2 = TryCreateSendingVideoTrack(320, 180);
            remote.SetTrack(PublicTrackType.Video, mediaTrack1, out _);

            var managedRaw = CreateRawImage("ManagedRaw", initiallyEnabled: true);
            var directRaw = CreateRawImage("DirectRaw", initiallyEnabled: true);

            var managedHandle = remote.SetVideoRenderTarget(managedRaw);
            Assert.That(managedRaw.texture, Is.SameAs(mediaTrack1.Texture),
                "Precondition: participant binding displays track 1 on managedRaw.");

            // Direct track-level SetRenderTarget to another target must override & cancel participant binding.
            remote.VideoTrack.SetRenderTarget(directRaw);
            remote.Update();

            Assert.That(ReferenceEquals(managedRaw.texture, null), Is.True,
                "Direct track override should clear the displaced managed target.");
            Assert.That(managedRaw.enabled, Is.False,
                "Direct track override should hide the displaced managed target.");
            Assert.That(directRaw.texture, Is.SameAs(mediaTrack1.Texture),
                "Direct track binding should render on directRaw.");

            // A subsequent track replacement (e.g. reconnect) must NOT resurrect the cancelled managed binding.
            remote.SetTrack(PublicTrackType.Video, mediaTrack2, out _);
            remote.Update();
            Assert.That(ReferenceEquals(managedRaw.texture, null), Is.True,
                "Replacement track must not resurrect a participant binding cancelled by direct track binding.");
            Assert.That(managedRaw.enabled, Is.False,
                "Displaced managed RawImage must stay disabled after track replacement.");

            managedHandle.Dispose();
        }

        private async Task When_remote_audio_track_replaced_or_transferred_expect_single_owner_and_app_settings_preserved_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var remoteA = await AddRemoteParticipantAsync("remote-audio-a", "user-audio-a");
            var remoteB = await AddRemoteParticipantAsync("remote-audio-b", "user-audio-b");

            var audioMedia1 = TryCreateAudioTrack();
            var audioMedia2 = TryCreateAudioTrack();
            var audioMediaB = TryCreateAudioTrack();

            var source = CreateAudioSource("RemoteAudioSource");
            source.volume = 0.65f;
            source.spatialBlend = 1.0f;
            source.loop = false;

            var handleA = remoteA.SetAudioSourceTarget(source);
            remoteA.SetTrack(PublicTrackType.Audio, audioMedia1, out _);
            Assert.That(remoteA.AudioTrack.TargetAudioSource, Is.SameAs(source),
                "Arriving remote audio track should automatically bind to the registered AudioSource.");
            Assert.That(source.volume, Is.EqualTo(0.65f), "App-owned volume must not be modified.");
            Assert.That(source.spatialBlend, Is.EqualTo(1.0f), "App-owned spatialBlend must not be modified.");
            Assert.That(source.loop, Is.True, "Bound WebRTC AudioSource should loop while actively streaming.");

            // Track replacement reuses the same AudioSource cleanly and preserves the original loop=false setting.
            var oldTrack = remoteA.AudioTrack;
            remoteA.SetTrack(PublicTrackType.Audio, audioMedia2, out _);
            Assert.That(oldTrack.TargetAudioSource, Is.Null,
                "Replaced audio track should release the AudioSource.");
            Assert.That(remoteA.AudioTrack.TargetAudioSource, Is.SameAs(source),
                "Replacement audio track should bind to the same AudioSource.");
            Assert.That(source.loop, Is.True, "Replacement audio track should remain looping while bound.");

            // Ownership transfer to participant B revokes A without stopping B.
            remoteB.SetTrack(PublicTrackType.Audio, audioMediaB, out _);
            var handleB = remoteB.SetAudioSourceTarget(source);
            Assert.That(remoteA.AudioTrack.TargetAudioSource, Is.Null,
                "Transferring AudioSource to participant B must detach participant A's audio track.");
            Assert.That(remoteB.AudioTrack.TargetAudioSource, Is.SameAs(source),
                "Participant B's audio track should own the AudioSource.");

            // Disposing stale handle A must NOT affect participant B.
            handleA.Dispose();
            Assert.That(remoteB.AudioTrack.TargetAudioSource, Is.SameAs(source),
                "Disposing old participant A handle must not detach participant B's audio.");

            handleB.Dispose();
            Assert.That(remoteB.AudioTrack.TargetAudioSource, Is.Null,
                "Disposing active participant B handle should detach the audio track.");
            Assert.That(source.volume, Is.EqualTo(0.65f), "Volume preserved after release.");
            Assert.That(source.spatialBlend, Is.EqualTo(1.0f), "SpatialBlend preserved after release.");
            Assert.That(source.loop, Is.False,
                "Original app loop=false must be restored after track replacement and final release.");
        }

        private async Task When_two_audio_sources_share_gameobject_expect_releasing_one_preserves_other_filter_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var remote = await AddRemoteParticipantAsync("remote-shared-audio-go", "user-shared-audio-go");

            var micTrack1 = TryCreateAudioTrack();
            var micTrack2 = TryCreateAudioTrack();
            var screenShareAudioTrack = TryCreateAudioTrack();

            var sharedHost = new GameObject("SharedAudioHost");
            _createdObjects.Add(sharedHost);
            var micSource = sharedHost.AddComponent<AudioSource>();
            var screenShareSource = sharedHost.AddComponent<AudioSource>();

            var micHandle = remote.SetAudioSourceTarget(micSource);
            remote.SetTrack(PublicTrackType.Audio, micTrack1, out _);
            remote.SetTrack(PublicTrackType.ScreenShareAudio, screenShareAudioTrack, out _);
            remote.ScreenShareAudioTrack.SetAudioSourceTarget(screenShareSource);

            var sharedFilter = FindAudioCustomFilter(sharedHost);
            Assert.That(sharedFilter, Is.Not.Null,
                "Precondition: binding WebRTC audio tracks should attach an AudioCustomFilter on the shared GameObject.");
            Assert.That(sharedFilter.enabled, Is.True,
                "Precondition: shared AudioCustomFilter should be enabled while both tracks are bound.");

            // Replacing the mic track while screen-share audio shares the GameObject must keep the filter alive.
            remote.SetTrack(PublicTrackType.Audio, micTrack2, out _);
            Assert.That(FindAudioCustomFilter(sharedHost), Is.SameAs(sharedFilter),
                "Replacing one audio track on a shared GameObject must not destroy the shared AudioCustomFilter.");
            Assert.That(sharedFilter.enabled, Is.True,
                "Shared AudioCustomFilter must remain enabled while the other AudioSource is still bound.");

            // Releasing the mic binding completely while screen-share audio is still bound must keep the filter alive.
            micHandle.Dispose();
            Assert.That(FindAudioCustomFilter(sharedHost), Is.SameAs(sharedFilter),
                "Disposing one audio binding on a shared GameObject must not destroy the filter used by another track.");
            Assert.That(sharedFilter.enabled, Is.True,
                "Shared AudioCustomFilter must remain enabled while screen-share audio is still bound.");

            // Once the last bound track on the shared GameObject is disposed, the filter is torn down.
            ((BaseStreamTrack)remote.ScreenShareAudioTrack).Dispose();
            Assert.That(FindAudioCustomFilter(sharedHost), Is.Null,
                "AudioCustomFilter should be cleaned up once no bound audio tracks remain on the GameObject.");
        }

        private async Task When_managed_audio_track_disposed_directly_expect_playback_stopped_and_loop_restored_Async()
        {
            await _harness.ConnectAndJoinAsync();
            var remote = await AddRemoteParticipantAsync("remote-audio-dispose", "user-audio-dispose");
            var audioMedia = TryCreateAudioTrack();

            var source = CreateAudioSource("DisposedTrackAudioSource");
            source.loop = false;

            using var handle = remote.SetAudioSourceTarget(source);
            remote.SetTrack(PublicTrackType.Audio, audioMedia, out _);
            Assert.That(remote.AudioTrack.TargetAudioSource, Is.SameAs(source),
                "Precondition: audio track bound to AudioSource.");
            Assert.That(source.loop, Is.True, "Precondition: bound AudioSource is looping.");

            ((BaseStreamTrack)remote.AudioTrack).Dispose();
            Assert.That(remote.AudioTrack.TargetAudioSource, Is.Null,
                "Disposing a managed audio track directly must release TargetAudioSource.");
            Assert.That(source.isPlaying, Is.False,
                "Disposing a managed audio track directly must stop AudioSource playback.");
            Assert.That(source.loop, Is.False,
                "Disposing a managed audio track directly must restore the original AudioSource.loop setting.");
        }

        private async Task When_fast_reconnect_completes_expect_same_participant_bindings_reattach_replacement_tracks_Async()
        {
            _harness.Sfu.InitialParticipants.Add(new SfuParticipant
            {
                SessionId = "remote-fast-1",
                UserId = "user-fast-1",
                TrackLookupPrefix = "prefix-fast-1",
                PublishedTracks = { SfuTrackType.Video },
            });

            var call = await _harness.ConnectAndJoinAsync();
            var remote = (StreamVideoCallParticipant)call.Participants.Single(p => p.SessionId == "remote-fast-1");
            var local = (StreamVideoCallParticipant)call.GetLocalParticipant();
            var originalLocalSessionId = local.SessionId;

            var media1 = TryCreateSendingVideoTrack(160, 90);
            var media2 = TryCreateSendingVideoTrack(320, 180);
            remote.SetTrack(PublicTrackType.Video, media1, out _);

            var raw = CreateRawImage("FastReconnectRaw", initiallyEnabled: true);
            using var handle = remote.SetVideoRenderTarget(raw);
            Assert.That(raw.texture, Is.SameAs(media1.Texture), "Precondition: remote video bound before reconnect.");

            // Trigger FAST reconnect (SFU WebSocket drops while peer connections remain healthy).
            _harness.Sfu.SimulateUnexpectedDisconnect();
            await _harness.SettleAsync();

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "Call should recover to Joined after fast reconnect.");
            Assert.That(call.GetLocalParticipant().SessionId, Is.EqualTo(originalLocalSessionId),
                "Local participant SessionId should remain unchanged across fast reconnect.");
            Assert.That(call.Participants.Single(p => p.SessionId == "remote-fast-1"), Is.SameAs(remote),
                "Remote participant instance should be preserved across fast reconnect.");

            // Replacement track after fast reconnect attaches automatically to the same target.
            remote.SetTrack(PublicTrackType.Video, media2, out _);
            remote.Update();
            Assert.That(raw.texture, Is.SameAs(media2.Texture),
                "Replacement track after fast reconnect should automatically render to the bound target.");
            Assert.That(raw.enabled, Is.True, "Target should remain enabled with replacement video.");
        }

        private async Task When_full_rejoin_completes_expect_remote_binding_preserved_and_old_local_session_released_Async()
        {
            _harness.Sfu.InitialParticipants.Add(new SfuParticipant
            {
                SessionId = "remote-rejoin-1",
                UserId = "user-rejoin-1",
                TrackLookupPrefix = "prefix-rejoin-1",
                PublishedTracks = { SfuTrackType.Video },
            });

            var call = await _harness.ConnectAndJoinAsync();
            var remote = (StreamVideoCallParticipant)call.Participants.Single(p => p.SessionId == "remote-rejoin-1");
            var oldLocal = (StreamVideoCallParticipant)call.GetLocalParticipant();
            var oldLocalSessionId = oldLocal.SessionId;

            var remoteRaw = CreateRawImage("RemoteRejoinRaw", initiallyEnabled: true);
            var localRaw = CreateRawImage("LocalRejoinRaw", initiallyEnabled: true);

            var media1 = TryCreateSendingVideoTrack(160, 90);
            var media2 = TryCreateSendingVideoTrack(320, 180);
            remote.SetTrack(PublicTrackType.Video, media1, out _);

            using var remoteHandle = remote.SetVideoRenderTarget(remoteRaw);
            using var oldLocalHandle = oldLocal.SetVideoRenderTarget(localRaw);

            _harness.Session.TrySetPublisherVideoTrackEnabled(true);
            var cameraFrame = CreateTexture(128, 72);
            _harness.Session.LocalPreview.Render(cameraFrame, published: null);
            Assert.That(localRaw.enabled, Is.True, "Precondition: old local participant renders preview.");

            // Force full REJOIN by rejecting FAST reconnect with reconnected=false.
            _harness.Sfu.RespondNextJoinWithReconnectedFalse();
            _harness.Sfu.SimulateUnexpectedDisconnect();
            await _harness.SettleAsync();

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "Call should recover to Joined after full rejoin.");

            var newLocal = call.GetLocalParticipant();
            Assert.That(newLocal.SessionId, Is.Not.EqualTo(oldLocalSessionId),
                "Full rejoin regenerates the local participant SessionId.");
            Assert.That(ReferenceEquals(newLocal, oldLocal), Is.False,
                "Full rejoin replaces the local participant object with a new session.");

            // Old local session's binding was released when the old session was removed/disposed.
            Assert.That(ReferenceEquals(localRaw.texture, null), Is.True,
                "Departed local session's binding must be cleared on full rejoin (never silently transferred).");
            Assert.That(localRaw.enabled, Is.False,
                "Departed local session's RawImage must be disabled on full rejoin.");
            Assert.Throws<ObjectDisposedException>(() => oldLocal.SetVideoRenderTarget(localRaw),
                "Departed local participant instance should be disposed after full rejoin.");

            // Binding the new local participant from the new session works cleanly.
            using var newLocalHandle = newLocal.SetVideoRenderTarget(localRaw);
            Assert.That(localRaw.texture, Is.SameAs(_harness.Session.LocalPreview.Texture),
                "New local participant should bind cleanly to the preview target.");
            Assert.That(localRaw.enabled, Is.True,
                "New local participant target should enable immediately when preview is live.");

            // Remote participant kept its SessionId across full rejoin, so its binding survived automatically.
            Assert.That(call.Participants.Single(p => p.SessionId == "remote-rejoin-1"), Is.SameAs(remote),
                "Remote participant keeping its SessionId should keep its participant instance across full rejoin.");
            remote.SetTrack(PublicTrackType.Video, media2, out _);
            remote.Update();
            Assert.That(remoteRaw.texture, Is.SameAs(media2.Texture),
                "Remote participant binding must survive full rejoin and reattach the replacement track.");
        }

        private async Task When_call_left_or_client_disposed_expect_active_bindings_released_Async()
        {
            var call = await _harness.ConnectAndJoinAsync();
            var remote = await AddRemoteParticipantAsync("remote-teardown", "user-teardown");
            var media = TryCreateSendingVideoTrack(160, 90);
            remote.SetTrack(PublicTrackType.Video, media, out _);

            var raw = CreateRawImage("TeardownRaw", initiallyEnabled: true);
            var handle = remote.SetVideoRenderTarget(raw);
            Assert.That(raw.texture, Is.SameAs(media.Texture), "Precondition: remote video displayed.");
            Assert.That(raw.enabled, Is.True, "Precondition: RawImage enabled.");

            await call.LeaveAsync();
            await _harness.SettleAsync();

            Assert.That(ReferenceEquals(raw.texture, null), Is.True,
                "Leaving the call must release active participant media bindings and clear SDK-owned texture.");
            Assert.That(raw.enabled, Is.False,
                "Leaving the call must disable SDK-managed RawImage.");

            // Repeated handle dispose after leave is safe.
            handle.Dispose();
        }

        private async Task<StreamVideoCallParticipant> AddRemoteParticipantAsync(string sessionId, string userId)
        {
            var activeCall = _harness.Session.ActiveCall;
            _harness.Sfu.EnqueueEvent(new SfuEvent
            {
                ParticipantJoined = new ParticipantJoined
                {
                    CallCid = activeCall.Cid,
                    Participant = new SfuParticipant
                    {
                        SessionId = sessionId,
                        UserId = userId,
                        TrackLookupPrefix = "prefix-" + sessionId,
                        PublishedTracks =
                        {
                            SfuTrackType.Audio,
                            SfuTrackType.Video,
                            SfuTrackType.ScreenShare,
                            SfuTrackType.ScreenShareAudio,
                        },
                    },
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

        private RTCRtpReceiver TryCreateVideoReceiver()
        {
            try
            {
                var pc = new RTCPeerConnection();
                _disposables.Add(pc);
                var transceiver = pc.AddTransceiver(TrackKind.Video);
                return transceiver.Receiver;
            }
            catch (Exception exception)
            {
                Assert.Ignore(
                    "RTCPeerConnection/RTCRtpReceiver cannot be constructed in this Editor session (" +
                    exception.GetType().Name + ": " + exception.Message + ").");
                return null;
            }
        }

        private AudioStreamTrack TryCreateAudioTrack()
        {
            try
            {
                var track = new AudioStreamTrack();
                AttachAudioStreamRenderer(track);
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

        private static void AttachAudioStreamRenderer(AudioStreamTrack track)
        {
            var rendererField = typeof(AudioStreamTrack).GetField(
                "_streamRenderer",
                BindingFlags.Instance | BindingFlags.NonPublic);
            if (rendererField == null || rendererField.GetValue(track) != null)
            {
                return;
            }

            var rendererType = typeof(AudioStreamTrack).GetNestedType(
                "AudioStreamRenderer",
                BindingFlags.NonPublic);
            var constructor = rendererType?.GetConstructor(
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                null,
                new[] { typeof(AudioStreamTrack) },
                null);
            if (constructor == null)
            {
                throw new InvalidOperationException(
                    "AudioStreamTrack.AudioStreamRenderer(AudioStreamTrack) constructor not found.");
            }

            rendererField.SetValue(track, constructor.Invoke(new object[] { track }));
        }

        private static MonoBehaviour FindAudioCustomFilter(GameObject host)
        {
            if (host == null)
            {
                return null;
            }

            var behaviours = host.GetComponents<MonoBehaviour>();
            for (var i = 0; i < behaviours.Length; i++)
            {
                var behaviour = behaviours[i];
                if (behaviour != null && behaviour.GetType().FullName == "Unity.WebRTC.AudioCustomFilter")
                {
                    return behaviour;
                }
            }

            return null;
        }

        private RawImage CreateRawImage(string name, bool initiallyEnabled = true)
        {
            var go = new GameObject(name);
            _createdObjects.Add(go);
            var raw = go.AddComponent<RawImage>();
            raw.enabled = initiallyEnabled;
            return raw;
        }

        private AudioSource CreateAudioSource(string name)
        {
            var go = new GameObject(name);
            _createdObjects.Add(go);
            return go.AddComponent<AudioSource>();
        }

        private Texture2D CreateTexture(int width, int height)
        {
            var texture = new Texture2D(width, height);
            _createdObjects.Add(texture);
            return texture;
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

        private sealed class FakeFrameReadinessProbe : IRemoteVideoFrameReadinessProbe
        {
            public int BeginWaitingCount { get; private set; }
            public int ResetCount { get; private set; }
            public bool IsFreshFrameReady { get; set; }

            public void Reset()
            {
                ResetCount++;
                IsFreshFrameReady = false;
            }

            public void BeginWaitingForFreshFrame()
            {
                BeginWaitingCount++;
            }

            public bool PollHasFreshFrame() => IsFreshFrameReady;

            public void Dispose()
            {
            }
        }

        private RtcSessionRecoveryHarness _harness;
        private List<Object> _createdObjects;
        private List<IDisposable> _disposables;
        private bool _savedIgnoreFailingMessages;
    }
}
#endif
