#if STREAM_TESTS_ENABLED
using System;
using System.Collections.Generic;
using NUnit.Framework;
using StreamVideo.Core.StatefulModels.MediaBinding;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;
using UiImage = UnityEngine.UIElements.Image;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Deterministic unit tests for <see cref="ParticipantMediaBindingCoordinator"/> covering the rendering
    /// state contract, fresh-frame readiness, fallback textures, ownership transfers, stale handle cleanup,
    /// track replacement, and uGUI / UI Toolkit target adapters.
    /// </summary>
    internal sealed class ParticipantMediaBindingCoordinatorTests
    {
        [SetUp]
        public void SetUp()
        {
            _coordinatorA = new ParticipantMediaBindingCoordinator();
            _coordinatorB = new ParticipantMediaBindingCoordinator();
            _createdObjects = new List<Object>();
            _rawA = CreateRawImage("RawImageA", initiallyEnabled: true);
            _rawB = CreateRawImage("RawImageB", initiallyEnabled: true);
            _uiA = new UiImage();
            _uiB = new UiImage();
        }

        [TearDown]
        public void TearDown()
        {
            _coordinatorA?.ReleaseAll();
            _coordinatorB?.ReleaseAll();

            for (var i = _createdObjects.Count - 1; i >= 0; i--)
            {
                if (_createdObjects[i] != null)
                {
                    Object.DestroyImmediate(_createdObjects[i]);
                }
            }

            _createdObjects.Clear();
        }

        [Test]
        public void When_binding_ugui_before_any_track_expect_immediate_null_texture_and_disabled_image()
        {
            Assert.That(_rawA.enabled, Is.True, "Precondition: prefab RawImage starts enabled.");

            using (_coordinatorA.BindVideo(_rawA, currentSource: null))
            {
                Assert.That(ReferenceEquals(_rawA.texture, null), Is.True,
                    "Binding before a track exists should leave RawImage.texture null.");
                Assert.That(_rawA.enabled, Is.False,
                    "Binding before a track exists should immediately disable RawImage to prevent a white frame.");
            }
        }

        [Test]
        public void When_binding_initially_disabled_ugui_and_first_frame_arrives_expect_texture_assigned_and_enabled()
        {
            var disabledRaw = CreateRawImage("InitiallyDisabled", initiallyEnabled: false);
            var source = new FakeVideoSource { IsPublisherEnabled = true };
            var frame = CreateTexture(320, 180);

            using (_coordinatorA.BindVideo(disabledRaw, source))
            {
                Assert.That(disabledRaw.enabled, Is.False,
                    "RawImage should remain disabled while no valid decoded frame exists.");
                Assert.That(ReferenceEquals(disabledRaw.texture, null), Is.True,
                    "RawImage texture should stay null before first frame.");

                source.SetFrame(frame);

                Assert.That(disabledRaw.texture, Is.SameAs(frame),
                    "First valid frame should be assigned to RawImage.");
                Assert.That(disabledRaw.enabled, Is.True,
                    "Initially disabled RawImage should be enabled automatically once the first frame arrives.");
            }
        }

        [Test]
        public void When_binding_already_live_source_expect_frame_rendered_immediately()
        {
            var disabledRaw = CreateRawImage("LiveTarget", initiallyEnabled: false);
            var frame = CreateTexture(640, 360);
            var source = new FakeVideoSource { IsPublisherEnabled = true };
            source.SetFrame(frame);

            using (_coordinatorA.BindVideo(disabledRaw, source))
            {
                Assert.That(disabledRaw.texture, Is.SameAs(frame),
                    "Binding an already-live source should assign the current texture synchronously.");
                Assert.That(disabledRaw.enabled, Is.True,
                    "Binding an already-live source should enable RawImage synchronously without a blank frame.");
            }

            using (_coordinatorA.BindVideo(_uiA, source))
            {
                Assert.That(_uiA.image, Is.SameAs(frame),
                    "Binding an already-live source to UI Toolkit Image should render immediately.");
            }
        }

        [Test]
        public void When_source_exists_without_valid_frame_expect_empty_state_no_white_quad()
        {
            var source = new FakeVideoSource { IsPublisherEnabled = true };

            using (_coordinatorA.BindVideo(_rawA, source))
            {
                _coordinatorA.Update();

                Assert.That(_rawA.enabled, Is.False,
                    "RawImage must stay disabled when a track exists but has not produced a valid frame.");
                Assert.That(ReferenceEquals(_rawA.texture, null), Is.True,
                    "RawImage texture must stay null when no frame has arrived.");
            }

            using (_coordinatorA.BindVideo(_uiA, source))
            {
                _coordinatorA.Update();

                Assert.That(ReferenceEquals(_uiA.image, null), Is.True,
                    "UI Toolkit Image must stay null when no frame has arrived.");
            }
        }

        [Test]
        public void When_publisher_disables_and_reenables_same_texture_expect_empty_until_fresh_frame_signal()
        {
            var sharedTexture = CreateTexture(320, 180);
            var source = new FakeVideoSource { IsPublisherEnabled = true };
            source.SetFrame(sharedTexture);

            using (_coordinatorA.BindVideo(_rawA, source))
            {
                Assert.That(_rawA.texture, Is.SameAs(sharedTexture), "Precondition: live video displayed.");
                Assert.That(_rawA.enabled, Is.True, "Precondition: RawImage enabled.");

                // Publisher turns camera off: must clear synchronously without waiting for Update.
                source.SetPublisherEnabled(false, invalidateFrame: true);
                Assert.That(_rawA.enabled, Is.False,
                    "Publisher-off must synchronously disable RawImage.");
                Assert.That(ReferenceEquals(_rawA.texture, null), Is.True,
                    "Publisher-off must synchronously clear SDK-owned texture.");

                // Publisher re-enables, but fresh frame has NOT arrived yet (cached texture not valid yet).
                source.SetPublisherEnabled(true, invalidateFrame: false);
                _coordinatorA.Update();
                Assert.That(_rawA.enabled, Is.False,
                    "Must remain hidden after re-enable until a fresh frame is confirmed.");
                Assert.That(ReferenceEquals(_rawA.texture, null), Is.True,
                    "Must not reassign cached pre-mute texture before fresh-frame readiness.");

                // Fresh frame arrives on the same texture instance.
                source.SetFrame(sharedTexture);
                Assert.That(_rawA.texture, Is.SameAs(sharedTexture),
                    "Should display the texture once a fresh frame is confirmed for the new enabled period.");
                Assert.That(_rawA.enabled, Is.True,
                    "RawImage should re-enable once the fresh frame arrives.");
            }
        }

        [Test]
        public void When_sfu_pauses_live_stream_expect_last_valid_frame_held_and_publisher_off_takes_precedence()
        {
            var frame1 = CreateTexture(320, 180);
            var frame2 = CreateTexture(640, 360);
            var source = new FakeVideoSource { IsPublisherEnabled = true };
            source.SetFrame(frame1);

            using (_coordinatorA.BindVideo(_rawA, source))
            {
                Assert.That(_rawA.texture, Is.SameAs(frame1), "Precondition: frame 1 displayed.");
                Assert.That(_rawA.enabled, Is.True, "Precondition: RawImage enabled.");

                // SFU pause holds last valid frame.
                source.SetServerPaused(true);
                _coordinatorA.Update();
                Assert.That(_rawA.texture, Is.SameAs(frame1),
                    "SFU pause must retain the last valid rendered frame.");
                Assert.That(_rawA.enabled, Is.True,
                    "SFU pause must keep RawImage enabled while holding the last frame.");

                // Publisher turns off while SFU paused -> publisher-off wins immediately.
                source.SetPublisherEnabled(false, invalidateFrame: true);
                Assert.That(_rawA.enabled, Is.False,
                    "Publisher-off must clear the held frame even while SFU-paused.");
                Assert.That(ReferenceEquals(_rawA.texture, null), Is.True,
                    "Publisher-off must clear texture even while SFU-paused.");

                // SFU unpauses while publisher is still off -> stays empty.
                source.SetServerPaused(false);
                _coordinatorA.Update();
                Assert.That(_rawA.enabled, Is.False,
                    "Unpausing while publisher is off must keep RawImage hidden.");
                Assert.That(ReferenceEquals(_rawA.texture, null), Is.True,
                    "Unpausing while publisher is off must keep texture null.");

                // Publisher re-enables and delivers a fresh frame.
                source.SetPublisherEnabled(true, invalidateFrame: false);
                source.SetFrame(frame2);
                Assert.That(_rawA.texture, Is.SameAs(frame2),
                    "Resuming with a new frame should update the target texture.");
                Assert.That(_rawA.enabled, Is.True,
                    "Resuming with a new frame should enable RawImage.");
            }
        }

        [Test]
        public void When_sfu_pauses_before_first_frame_expect_empty_or_fallback_not_white()
        {
            var source = new FakeVideoSource { IsPublisherEnabled = true, IsPausedByServer = true };

            using (_coordinatorA.BindVideo(_rawA, source))
            {
                _coordinatorA.Update();

                Assert.That(_rawA.enabled, Is.False,
                    "SFU pause before first frame must keep RawImage disabled (no white quad).");
                Assert.That(ReferenceEquals(_rawA.texture, null), Is.True,
                    "SFU pause before first frame must keep texture null.");
            }
        }

        [Test]
        public void When_resolution_changes_on_ui_toolkit_and_ugui_expect_live_texture_updated()
        {
            var rt = new RenderTexture(160, 90, 0, RenderTextureFormat.ARGB32);
            rt.Create();
            _createdObjects.Add(rt);

            var frame2 = CreateTexture(320, 180);
            var source = new FakeVideoSource { IsPublisherEnabled = true };
            source.SetFrame(rt);

            using (_coordinatorA.BindVideo(_uiA, source))
            {
                Assert.That(_uiA.image, Is.SameAs(rt), "Precondition: UI Toolkit image displays initial RT.");

                // In-place resize (like LocalPreviewRenderer) must stay assigned and mark repaint without throwing.
                rt.Release();
                rt.width = 320;
                rt.height = 180;
                rt.Create();
                source.NotifyChanged();
                Assert.That(_uiA.image, Is.SameAs(rt),
                    "In-place resize should preserve the live texture reference on UI Toolkit Image.");

                // Texture instance replacement (like WebRTC simulcast resize).
                source.SetFrame(frame2);
                Assert.That(_uiA.image, Is.SameAs(frame2),
                    "Texture instance replacement should update UI Toolkit Image.image.");
            }

            using (_coordinatorA.BindVideo(_rawA, source))
            {
                Assert.That(_rawA.texture, Is.SameAs(frame2), "RawImage shows frame2.");
                Assert.That(_rawA.enabled, Is.True, "RawImage stays enabled.");

                source.SetFrame(rt);
                Assert.That(_rawA.texture, Is.SameAs(rt), "RawImage updates to new texture.");
                Assert.That(_rawA.enabled, Is.True, "RawImage stays enabled across resolution change.");
            }
        }

        [Test]
        public void When_app_provides_fallback_texture_expect_preserved_restored_and_never_destroyed()
        {
            var avatar = CreateTexture(64, 64);
            _rawA.texture = avatar;
            _rawA.enabled = true;

            var videoFrame = CreateTexture(320, 180);
            var source = new FakeVideoSource { IsPublisherEnabled = true };

            var handle = _coordinatorA.BindVideo(_rawA, source);
            Assert.That(_rawA.texture, Is.SameAs(avatar),
                "App fallback texture should stay displayed before first video frame.");
            Assert.That(_rawA.enabled, Is.True,
                "App fallback initial enabled state should be preserved.");

            source.SetFrame(videoFrame);
            Assert.That(_rawA.texture, Is.SameAs(videoFrame),
                "Live video frame should replace fallback while streaming.");
            Assert.That(_rawA.enabled, Is.True, "RawImage should be enabled for live video.");

            source.SetPublisherEnabled(false, invalidateFrame: true);
            Assert.That(_rawA.texture, Is.SameAs(avatar),
                "Publisher-off should restore app fallback texture.");
            Assert.That(_rawA.enabled, Is.True,
                "Publisher-off should restore app fallback enabled state.");

            source.SetPublisherEnabled(true, invalidateFrame: false);
            source.SetFrame(videoFrame);
            Assert.That(_rawA.texture, Is.SameAs(videoFrame), "Live video returns.");

            handle.Dispose();
            Assert.That(_rawA.texture, Is.SameAs(avatar),
                "Disposing the binding should restore the app fallback texture.");
            Assert.That(avatar != null, Is.True,
                "Disposing the binding must never destroy the app-provided fallback texture.");
        }

        [Test]
        public void When_app_provides_disabled_fallback_raw_image_expect_initial_enabled_state_restored()
        {
            var avatar = CreateTexture(64, 64);
            var raw = CreateRawImage("DisabledFallback", initiallyEnabled: false);
            raw.texture = avatar;

            var videoFrame = CreateTexture(320, 180);
            var source = new FakeVideoSource { IsPublisherEnabled = true };

            using (_coordinatorA.BindVideo(raw, source))
            {
                Assert.That(raw.texture, Is.SameAs(avatar), "Fallback texture preserved.");
                Assert.That(raw.enabled, Is.False, "Initial disabled state preserved while no video.");

                source.SetFrame(videoFrame);
                Assert.That(raw.texture, Is.SameAs(videoFrame), "Live video assigned.");
                Assert.That(raw.enabled, Is.True, "RawImage enabled while live video plays.");

                source.SetPublisherEnabled(false, invalidateFrame: true);
                Assert.That(raw.texture, Is.SameAs(avatar), "Fallback texture restored.");
                Assert.That(raw.enabled, Is.False, "Initial disabled state restored on publisher-off.");
            }
        }

        [Test]
        public void When_reassigning_target_from_participant_a_to_b_expect_a_stopped_no_stale_fallback_and_old_dispose_safe()
        {
            var frameA = CreateTexture(320, 180);
            var frameA2 = CreateTexture(400, 225);
            var frameB = CreateTexture(640, 360);
            var sourceA = new FakeVideoSource { IsPublisherEnabled = true };
            var sourceB = new FakeVideoSource { IsPublisherEnabled = true };
            sourceA.SetFrame(frameA);

            var handleA = _coordinatorA.BindVideo(_rawA, sourceA);
            Assert.That(_rawA.texture, Is.SameAs(frameA), "Precondition: A renders into RawImage.");

            // Participant B claims the same RawImage while B has no frame yet.
            var handleB = _coordinatorB.BindVideo(_rawA, sourceB);
            Assert.That(ReferenceEquals(_rawA.texture, null), Is.True,
                "Participant A's SDK video must NOT be captured as an app fallback for Participant B.");
            Assert.That(_rawA.enabled, Is.False,
                "RawImage should be hidden until Participant B produces a frame.");

            // Participant A updates must no longer write to _rawA.
            sourceA.SetFrame(frameA2);
            _coordinatorA.Update();
            Assert.That(ReferenceEquals(_rawA.texture, null), Is.True,
                "Revoked Participant A must not write to the reassigned target.");

            // Participant B produces a frame.
            sourceB.SetFrame(frameB);
            Assert.That(_rawA.texture, Is.SameAs(frameB), "Participant B should render into the target.");
            Assert.That(_rawA.enabled, Is.True, "RawImage should be enabled for Participant B.");

            // Disposing stale handle A must NOT affect Participant B.
            handleA.Dispose();
            Assert.That(_rawA.texture, Is.SameAs(frameB),
                "Disposing old Participant A handle must not clear Participant B's video.");
            Assert.That(_rawA.enabled, Is.True,
                "Disposing old Participant A handle must not disable Participant B's RawImage.");

            handleB.Dispose();
            Assert.That(ReferenceEquals(_rawA.texture, null), Is.True,
                "Disposing active Participant B handle should clear the target.");
            Assert.That(_rawA.enabled, Is.False,
                "Disposing active Participant B handle should disable the target.");
        }

        [Test]
        public void When_reassigning_target_with_original_app_fallback_expect_fallback_preserved_for_participant_b()
        {
            var avatar = CreateTexture(64, 64);
            _rawA.texture = avatar;
            _rawA.enabled = true;

            var frameA = CreateTexture(320, 180);
            var sourceA = new FakeVideoSource { IsPublisherEnabled = true };
            sourceA.SetFrame(frameA);
            var sourceB = new FakeVideoSource { IsPublisherEnabled = true };

            var handleA = _coordinatorA.BindVideo(_rawA, sourceA);
            Assert.That(_rawA.texture, Is.SameAs(frameA), "Precondition: A renders live video.");

            // Reassign to B while B has no frame yet -> A restores original avatar, B captures it as fallback.
            using (_coordinatorB.BindVideo(_rawA, sourceB))
            {
                Assert.That(_rawA.texture, Is.SameAs(avatar),
                    "Reassigning a target with an original app fallback should restore that fallback for B.");
                Assert.That(_rawA.enabled, Is.True,
                    "Fallback enabled state should remain preserved for B.");
            }

            handleA.Dispose();
            Assert.That(_rawA.texture, Is.SameAs(avatar),
                "Original app fallback should still be intact after both bindings dispose.");
        }

        [Test]
        public void When_rebinding_same_participant_and_target_repeatedly_expect_no_flicker_and_old_handle_superseded()
        {
            var frame = CreateTexture(320, 180);
            var source = new FakeVideoSource { IsPublisherEnabled = true };
            source.SetFrame(frame);

            var handle1 = _coordinatorA.BindVideo(_rawA, source);
            Assert.That(source.AttachCount, Is.EqualTo(1), "Should attach once.");
            Assert.That(_rawA.texture, Is.SameAs(frame), "Live video rendered.");

            var handle2 = _coordinatorA.BindVideo(_rawA, source);
            Assert.That(source.AttachCount, Is.EqualTo(1),
                "Rebinding the exact same participant, media kind, and target must not duplicate subscriptions.");
            Assert.That(_rawA.texture, Is.SameAs(frame), "Rebinding same target must not clear or flicker.");
            Assert.That(_rawA.enabled, Is.True, "Rebinding same target must keep RawImage enabled.");

            // Superseded handle1 must NOT clear handle2's binding.
            handle1.Dispose();
            Assert.That(_rawA.texture, Is.SameAs(frame),
                "Disposing a superseded handle must be a no-op.");
            Assert.That(_rawA.enabled, Is.True,
                "Disposing a superseded handle must not disable RawImage.");

            // Disposing active handle2 clears the binding; repeated disposal is safe.
            handle2.Dispose();
            handle2.Dispose();
            Assert.That(ReferenceEquals(_rawA.texture, null), Is.True,
                "Disposing the active handle should clear the target.");
            Assert.That(_rawA.enabled, Is.False,
                "Disposing the active handle should disable RawImage.");
        }

        [Test]
        public void When_source_replaced_and_old_source_fires_late_callback_expect_new_source_unaffected()
        {
            var frame1 = CreateTexture(320, 180);
            var frame2 = CreateTexture(640, 360);
            var oldSource = new FakeVideoSource { IsPublisherEnabled = true };
            var newSource = new FakeVideoSource { IsPublisherEnabled = true };
            oldSource.SetFrame(frame1);

            using (_coordinatorA.BindVideo(_rawA, oldSource))
            {
                Assert.That(_rawA.texture, Is.SameAs(frame1), "Precondition: old source rendered.");

                // Replace with new source that has no frame yet -> clears immediately.
                _coordinatorA.OnVideoSourceReplaced(newSource);
                Assert.That(ReferenceEquals(_rawA.texture, null), Is.True,
                    "Track replacement should clear old frame until replacement produces a valid frame.");
                Assert.That(_rawA.enabled, Is.False,
                    "Track replacement should hide RawImage until replacement produces a valid frame.");

                // New source delivers frame.
                newSource.SetFrame(frame2);
                Assert.That(_rawA.texture, Is.SameAs(frame2), "New source frame rendered.");
                Assert.That(_rawA.enabled, Is.True, "RawImage enabled for new source.");

                // Late callbacks from old source must be ignored.
                oldSource.SetPublisherEnabled(false, invalidateFrame: true);
                oldSource.NotifyChanged();
                Assert.That(_rawA.texture, Is.SameAs(frame2),
                    "Late callbacks from replaced source must not clear the new source's texture.");
                Assert.That(_rawA.enabled, Is.True,
                    "Late callbacks from replaced source must not disable the new source's RawImage.");
            }
        }

        [Test]
        public void When_camera_and_screenshare_bound_simultaneously_expect_independent_targets()
        {
            var cameraFrame = CreateTexture(320, 180);
            var screenFrame = CreateTexture(1280, 720);
            var cameraSource = new FakeVideoSource { IsPublisherEnabled = true };
            var screenSource = new FakeVideoSource { IsPublisherEnabled = true };
            cameraSource.SetFrame(cameraFrame);
            screenSource.SetFrame(screenFrame);

            using (_coordinatorA.BindVideo(_rawA, cameraSource))
            using (_coordinatorA.BindScreenShare(_rawB, screenSource))
            {
                Assert.That(_rawA.texture, Is.SameAs(cameraFrame), "Camera target displays camera frame.");
                Assert.That(_rawB.texture, Is.SameAs(screenFrame), "Screen-share target displays screen frame.");

                // Turning camera off must not affect screen share.
                cameraSource.SetPublisherEnabled(false, invalidateFrame: true);
                Assert.That(_rawA.enabled, Is.False, "Camera RawImage hidden when camera turns off.");
                Assert.That(_rawB.texture, Is.SameAs(screenFrame), "Screen-share target unaffected by camera off.");
                Assert.That(_rawB.enabled, Is.True, "Screen-share target stays enabled.");
            }
        }

        [Test]
        public void When_same_target_claimed_by_screenshare_then_camera_expect_exclusive_ownership()
        {
            var cameraFrame = CreateTexture(320, 180);
            var screenFrame = CreateTexture(1280, 720);
            var cameraSource = new FakeVideoSource { IsPublisherEnabled = true };
            var screenSource = new FakeVideoSource { IsPublisherEnabled = true };
            screenSource.SetFrame(screenFrame);
            cameraSource.SetFrame(cameraFrame);

            var screenHandle = _coordinatorA.BindScreenShare(_rawA, screenSource);
            Assert.That(_rawA.texture, Is.SameAs(screenFrame), "Precondition: screen share owns target.");

            using (_coordinatorA.BindVideo(_rawA, cameraSource))
            {
                Assert.That(_rawA.texture, Is.SameAs(cameraFrame),
                    "Camera binding claiming the same target should revoke screen-share ownership.");

                screenHandle.Dispose();
                Assert.That(_rawA.texture, Is.SameAs(cameraFrame),
                    "Disposing revoked screen-share handle must not clear the camera binding.");
            }
        }

        [Test]
        public void When_gameobject_temporarily_disabled_expect_binding_survives_without_activating_parent()
        {
            var frame = CreateTexture(320, 180);
            var source = new FakeVideoSource { IsPublisherEnabled = true };

            var parent = new GameObject("Parent");
            _createdObjects.Add(parent);
            _rawA.transform.SetParent(parent.transform, false);

            using (_coordinatorA.BindVideo(_rawA, source))
            {
                parent.SetActive(false);
                source.SetFrame(frame);
                _coordinatorA.Update();

                Assert.That(parent.activeSelf, Is.False,
                    "SDK must never force an inactive parent GameObject active.");
                Assert.That(_rawA.texture, Is.SameAs(frame),
                    "Binding must survive temporary parent deactivation and still update.");
                Assert.That(_rawA.enabled, Is.True,
                    "RawImage component should be enabled so video is ready when parent reactivates.");

                parent.SetActive(true);
                Assert.That(_rawA.texture, Is.SameAs(frame), "Video remains valid after parent reactivates.");
            }
        }

        [Test]
        public void When_app_replaces_texture_externally_then_binding_releases_expect_app_texture_untouched()
        {
            var sdkFrame = CreateTexture(320, 180);
            var appTexture = CreateTexture(64, 64);
            var source = new FakeVideoSource { IsPublisherEnabled = true };
            source.SetFrame(sdkFrame);

            var rawHandle = _coordinatorA.BindVideo(_rawA, source);
            Assert.That(_rawA.texture, Is.SameAs(sdkFrame), "Precondition: SDK video displayed.");

            // App overwrites RawImage.texture externally.
            _rawA.texture = appTexture;

            // Steady-state updates must NOT fight the app's external assignment.
            _coordinatorA.Update();
            Assert.That(_rawA.texture, Is.SameAs(appTexture),
                "Unchanged-state Update must not overwrite an unrelated application texture.");

            // Releasing the binding must NOT clear or destroy the unrelated application texture.
            rawHandle.Dispose();
            Assert.That(_rawA.texture, Is.SameAs(appTexture),
                "Disposing binding must preserve an unrelated application texture on RawImage.");
            Assert.That(_rawA.enabled, Is.True,
                "Disposing binding must not disable RawImage when holding an unrelated application texture.");
            Assert.That(appTexture != null, Is.True,
                "Disposing binding must never destroy the application texture.");

            // Same check for UI Toolkit Image.
            var uiHandle = _coordinatorA.BindVideo(_uiA, source);
            Assert.That(_uiA.image, Is.SameAs(sdkFrame), "Precondition: SDK video displayed on UI Toolkit Image.");
            _uiA.image = appTexture;
            _coordinatorA.Update();
            Assert.That(_uiA.image, Is.SameAs(appTexture),
                "Unchanged-state Update must not overwrite an unrelated application texture on UI Toolkit Image.");
            uiHandle.Dispose();
            Assert.That(_uiA.image, Is.SameAs(appTexture),
                "Disposing binding must preserve an unrelated application texture on UI Toolkit Image.");
        }

        [Test]
        public void When_target_destroyed_expect_subscriptions_and_ownership_released_on_update()
        {
            var source = new FakeVideoSource { IsPublisherEnabled = true };
            var tempRaw = CreateRawImage("DestroyedTarget", initiallyEnabled: true);

            using (_coordinatorA.BindVideo(tempRaw, source))
            {
                Assert.That(source.ActiveConsumerCount, Is.EqualTo(1), "Precondition: subscribed to source.");

                Object.DestroyImmediate(tempRaw.gameObject);
                _coordinatorA.Update();

                Assert.That(source.ActiveConsumerCount, Is.EqualTo(0),
                    "Destroying the Unity target must release source subscriptions on Update.");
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

        private Texture2D CreateTexture(int width, int height)
        {
            var texture = new Texture2D(width, height);
            _createdObjects.Add(texture);
            return texture;
        }

        private sealed class FakeVideoSource : IVideoMediaBindingSource
        {
            public bool IsPublisherEnabled { get; set; }
            public bool IsPausedByServer { get; set; }
            public Texture CurrentValidTexture => IsPublisherEnabled && !IsPausedByServer ? _validTexture : null;
            public int AttachCount { get; private set; }
            public int ActiveConsumerCount => _consumer != null ? 1 : 0;

            public bool OwnsTexture(Texture texture)
                => !ReferenceEquals(texture, null) && _ownedTextures.Contains(texture);

            public void AttachConsumer(IManagedTrackConsumer consumer)
            {
                if (!ReferenceEquals(_consumer, consumer))
                {
                    _consumer = consumer;
                    AttachCount++;
                }
            }

            public void DetachConsumer(IManagedTrackConsumer consumer)
            {
                if (ReferenceEquals(_consumer, consumer))
                {
                    _consumer = null;
                }
            }

            public void SetFrame(Texture texture)
            {
                if (texture != null)
                {
                    _ownedTextures.Add(texture);
                }

                _validTexture = texture;
                _consumer?.OnTrackStateChanged();
            }

            public void SetPublisherEnabled(bool enabled, bool invalidateFrame)
            {
                IsPublisherEnabled = enabled;
                if (invalidateFrame)
                {
                    _validTexture = null;
                }

                _consumer?.OnTrackStateChanged();
            }

            public void SetServerPaused(bool paused)
            {
                IsPausedByServer = paused;
                _consumer?.OnTrackStateChanged();
            }

            public void NotifyChanged() => _consumer?.OnTrackStateChanged();

            private readonly HashSet<Texture> _ownedTextures = new HashSet<Texture>();
            private IManagedTrackConsumer _consumer;
            private Texture _validTexture;
        }

        private ParticipantMediaBindingCoordinator _coordinatorA;
        private ParticipantMediaBindingCoordinator _coordinatorB;
        private List<Object> _createdObjects;
        private RawImage _rawA;
        private RawImage _rawB;
        private UiImage _uiA;
        private UiImage _uiB;
    }
}
#endif
