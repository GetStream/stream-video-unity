#if STREAM_TESTS_ENABLED
using System;
using System.Reflection;
using System.Threading;
using NUnit.Framework;
using StreamVideo.Core.StatefulModels.Tracks;
using Unity.WebRTC;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;
using UiImage = UnityEngine.UIElements.Image;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for <see cref="StreamVideoTrack"/> render targets.
    /// A sending <see cref="VideoStreamTrack"/> has a stable destination texture until its source size changes.
    /// </summary>
    internal sealed class StreamVideoTrackTests
    {
        [SetUp]
        public void SetUp()
        {
            _uiImage = new UiImage();
            _rawHost = new GameObject("StreamVideoTrackTests");
            _rawImage = _rawHost.AddComponent<RawImage>();
            EnsureWebRtcSyncContext();

            try
            {
                _source = CreateTexture(160, 90);
                _mediaTrack = new VideoStreamTrack(_source);
                _track = new StreamVideoTrack(_mediaTrack);
            }
            catch (Exception exception)
            {
                Assert.Ignore(
                    "A sending VideoStreamTrack cannot be constructed in this Editor session (" +
                    exception.GetType().Name + ": " + exception.Message +
                    "). WebRTC.Context is created on assembly reload and is not publicly initializable.");
            }
        }

        [TearDown]
        public void TearDown()
        {
            _track?.Dispose();
            _mediaTrack?.Dispose();
            DestroyTexture(_source);
            DestroyTexture(_replacement);
            if (_rawHost != null)
            {
                Object.DestroyImmediate(_rawHost);
            }
        }

        [Test]
        public void When_ui_toolkit_render_target_set_expect_image_receives_texture()
        {
            _track.SetRenderTarget(_uiImage);

            _track.Update();

            Assert.That(_uiImage.image, Is.SameAs(_mediaTrack.Texture),
                "The UI Toolkit image should show the track texture after Update.");
            Assert.That(_uiImage.image.width, Is.GreaterThan(0),
                "The received texture should have a non-zero width.");
        }

        [Test]
        public void When_retarget_to_raw_image_expect_ui_toolkit_cleared_and_updates_stop()
        {
            _track.SetRenderTarget(_uiImage);
            _track.Update();
            var firstTexture = _mediaTrack.Texture;
            Assert.That(_uiImage.image, Is.SameAs(firstTexture),
                "Precondition: the UI Toolkit image should show the initial track texture.");

            _track.SetRenderTarget(_rawImage);
            Assert.That(ReferenceEquals(_uiImage.image, null), Is.True,
                "Retargeting away from a UI Toolkit image should immediately clear the SDK-owned texture.");

            _replacement = CreateTexture(320, 180);
            _mediaTrack.ReplaceSourceTexture(_replacement);
            _track.Update();

            Assert.That(_mediaTrack.Texture, Is.Not.SameAs(firstTexture),
                "A source size change should replace the sending texture instance.");
            Assert.That(_rawImage.texture, Is.SameAs(_mediaTrack.Texture),
                "The RawImage should receive the new texture after retargeting.");
            Assert.That(ReferenceEquals(_uiImage.image, null), Is.True,
                "The UI Toolkit image should remain null and stop updating after a RawImage target is set.");
        }

        [Test]
        public void When_retarget_to_ui_toolkit_expect_raw_image_cleared_and_updates_stop()
        {
            _track.SetRenderTarget(_rawImage);
            _track.Update();
            var firstTexture = _mediaTrack.Texture;
            Assert.That(_rawImage.texture, Is.SameAs(firstTexture),
                "Precondition: the RawImage should show the initial track texture.");

            _track.SetRenderTarget(_uiImage);
            Assert.That(ReferenceEquals(_rawImage.texture, null), Is.True,
                "Retargeting away from a RawImage should immediately clear the SDK-owned texture.");

            _replacement = CreateTexture(320, 180);
            _mediaTrack.ReplaceSourceTexture(_replacement);
            _track.Update();

            Assert.That(_uiImage.image, Is.SameAs(_mediaTrack.Texture),
                "The UI Toolkit image should receive the new texture after retargeting.");
            Assert.That(ReferenceEquals(_rawImage.texture, null), Is.True,
                "The RawImage should remain null and stop updating after a UI Toolkit target is set.");
        }

        [Test]
        public void When_retarget_between_same_target_types_expect_previous_target_cleared()
        {
            var secondRawHost = new GameObject("StreamVideoTrackTests.SecondRawImage");
            var secondRawImage = secondRawHost.AddComponent<RawImage>();
            var secondUiImage = new UiImage();
            try
            {
                _track.SetRenderTarget(_rawImage);
                _track.Update();
                Assert.That(_rawImage.texture, Is.SameAs(_mediaTrack.Texture),
                    "Precondition: first RawImage shows the track texture.");

                _track.SetRenderTarget(secondRawImage);
                Assert.That(ReferenceEquals(_rawImage.texture, null), Is.True,
                    "Retargeting to another RawImage should clear the previous RawImage to true CLR null.");

                _track.Update();
                Assert.That(secondRawImage.texture, Is.SameAs(_mediaTrack.Texture),
                    "The new RawImage should receive the track texture.");
                Assert.That(ReferenceEquals(_rawImage.texture, null), Is.True,
                    "The previous RawImage should remain null after subsequent updates.");

                _track.SetRenderTarget(_uiImage);
                Assert.That(ReferenceEquals(secondRawImage.texture, null), Is.True,
                    "Retargeting from the second RawImage to a UI Toolkit image should clear it.");

                _track.Update();
                Assert.That(_uiImage.image, Is.SameAs(_mediaTrack.Texture),
                    "Precondition: first UI Toolkit image shows the track texture.");

                _track.SetRenderTarget(secondUiImage);
                Assert.That(ReferenceEquals(_uiImage.image, null), Is.True,
                    "Retargeting to another UI Toolkit image should clear the previous image to true CLR null.");

                _track.Update();
                Assert.That(secondUiImage.image, Is.SameAs(_mediaTrack.Texture),
                    "The new UI Toolkit image should receive the track texture.");
                Assert.That(ReferenceEquals(_uiImage.image, null), Is.True,
                    "The previous UI Toolkit image should remain null after subsequent updates.");
            }
            finally
            {
                Object.DestroyImmediate(secondRawHost);
            }
        }

        [Test]
        public void When_retarget_to_same_target_expect_texture_preserved()
        {
            _track.SetRenderTarget(_rawImage);
            _track.Update();
            var liveTexture = _mediaTrack.Texture;

            _track.SetRenderTarget(_rawImage);
            Assert.That(_rawImage.texture, Is.SameAs(liveTexture),
                "Calling SetRenderTarget with the already-bound RawImage should be a no-op and keep its texture.");

            _track.SetRenderTarget(_uiImage);
            _track.Update();

            _track.SetRenderTarget(_uiImage);
            Assert.That(_uiImage.image, Is.SameAs(liveTexture),
                "Calling SetRenderTarget with the already-bound UI Toolkit image should be a no-op and keep its texture.");
        }

        [Test]
        public void When_retarget_from_target_with_app_fallback_expect_fallback_preserved()
        {
            var fallback = new Texture2D(16, 16);
            try
            {
                _rawImage.texture = fallback;
                _track.SetRenderTarget(_rawImage);
                _track.SetRenderTarget(_uiImage);
                Assert.That(_rawImage.texture, Is.SameAs(fallback),
                    "Retargeting before the track writes a frame should not clear an application fallback on RawImage.");

                _uiImage.image = fallback;
                _track.SetRenderTarget(_rawImage);
                Assert.That(_uiImage.image, Is.SameAs(fallback),
                    "Retargeting before the track writes a frame should not clear an application fallback on UI Toolkit image.");

                _track.Update();
                _rawImage.texture = fallback;
                _track.SetRenderTarget(_uiImage);
                Assert.That(_rawImage.texture, Is.SameAs(fallback),
                    "Retargeting should not clear an application texture that replaced the track texture on RawImage.");

                _track.Update();
                _uiImage.image = fallback;
                _track.SetRenderTarget(_rawImage);
                Assert.That(_uiImage.image, Is.SameAs(fallback),
                    "Retargeting should not clear an application texture that replaced the track texture on UI Toolkit image.");
            }
            finally
            {
                Object.DestroyImmediate(fallback);
            }
        }

        [Test]
        public void When_retarget_from_target_holding_destroyed_owned_texture_expect_target_cleared()
        {
            var receiveSource = new VideoTrackSource();
            VideoStreamTrack receiveMedia = null;
            StreamVideoTrack receiveTrack = null;
            try
            {
                receiveMedia = CreateReceiveVideoTrack(receiveSource);
                receiveTrack = new StreamVideoTrack(receiveMedia);
                receiveTrack.SetRenderTarget(_rawImage);

                receiveMedia.m_renderer.OnVideoFrameResizeInternal(320, 180);
                receiveTrack.Update();
                Assert.That(_rawImage.texture, Is.Not.Null,
                    "Precondition: RawImage holds the receive track texture.");

                receiveMedia.Dispose();
                receiveMedia = null;

                receiveTrack.SetRenderTarget(_uiImage);
                Assert.That(ReferenceEquals(_rawImage.texture, null), Is.True,
                    "Retargeting should clear a destroyed SDK-owned texture from RawImage to true CLR null.");

                receiveTrack.Dispose();
                receiveTrack = null;

                receiveMedia = CreateReceiveVideoTrack(receiveSource);
                receiveTrack = new StreamVideoTrack(receiveMedia);
                receiveTrack.SetRenderTarget(_uiImage);

                receiveMedia.m_renderer.OnVideoFrameResizeInternal(320, 180);
                receiveTrack.Update();
                Assert.That(_uiImage.image, Is.Not.Null,
                    "Precondition: UI Toolkit image holds the receive track texture.");

                receiveMedia.Dispose();
                receiveMedia = null;

                receiveTrack.SetRenderTarget(_rawImage);
                Assert.That(ReferenceEquals(_uiImage.image, null), Is.True,
                    "Retargeting should clear a destroyed SDK-owned texture from UI Toolkit image to true CLR null.");
            }
            finally
            {
                receiveTrack?.Dispose();
                receiveMedia?.Dispose();
                receiveSource.Dispose();
            }
        }

        [Test]
        public void When_second_track_binds_raw_image_expect_first_track_revoked_and_cannot_overwrite_or_clear()
        {
            var otherSource = CreateTexture(192, 108);
            VideoStreamTrack otherMedia = null;
            StreamVideoTrack otherTrack = null;
            try
            {
                otherMedia = new VideoStreamTrack(otherSource);
                otherTrack = new StreamVideoTrack(otherMedia);

                _track.SetRenderTarget(_rawImage);
                _track.Update();
                Assert.That(_rawImage.texture, Is.SameAs(_mediaTrack.Texture),
                    "Precondition: first track renders into RawImage.");

                otherTrack.SetRenderTarget(_rawImage);
                Assert.That(ReferenceEquals(_rawImage.texture, null), Is.True,
                    "Taking over RawImage should revoke the first track and clear its SDK-owned texture.");

                _track.Update();
                Assert.That(ReferenceEquals(_rawImage.texture, null), Is.True,
                    "Revoked first track must not write to RawImage after takeover.");

                otherTrack.Update();
                Assert.That(_rawImage.texture, Is.SameAs(otherMedia.Texture),
                    "Second track should render into RawImage after takeover.");

                _track.Update();
                Assert.That(_rawImage.texture, Is.SameAs(otherMedia.Texture),
                    "Revoked first track must not overwrite the second track's texture on RawImage.");

                _track.Dispose();
                _track = null;
                Assert.That(_rawImage.texture, Is.SameAs(otherMedia.Texture),
                    "Disposing the revoked first track must not clear the second track's texture on RawImage.");

                otherTrack.Dispose();
                otherTrack = null;
                Assert.That(ReferenceEquals(_rawImage.texture, null), Is.True,
                    "Disposing the current owner should clear RawImage to true CLR null.");
            }
            finally
            {
                otherTrack?.Dispose();
                otherMedia?.Dispose();
                DestroyTexture(otherSource);
            }
        }

        [Test]
        public void When_second_track_binds_ui_toolkit_image_expect_first_track_revoked_and_cannot_overwrite_or_clear()
        {
            var otherSource = CreateTexture(192, 108);
            VideoStreamTrack otherMedia = null;
            StreamVideoTrack otherTrack = null;
            try
            {
                otherMedia = new VideoStreamTrack(otherSource);
                otherTrack = new StreamVideoTrack(otherMedia);

                _track.SetRenderTarget(_uiImage);
                _track.Update();
                Assert.That(_uiImage.image, Is.SameAs(_mediaTrack.Texture),
                    "Precondition: first track renders into UI Toolkit image.");

                otherTrack.SetRenderTarget(_uiImage);
                Assert.That(ReferenceEquals(_uiImage.image, null), Is.True,
                    "Taking over UI Toolkit image should revoke the first track and clear its SDK-owned texture.");

                _track.Update();
                Assert.That(ReferenceEquals(_uiImage.image, null), Is.True,
                    "Revoked first track must not write to UI Toolkit image after takeover.");

                otherTrack.Update();
                Assert.That(_uiImage.image, Is.SameAs(otherMedia.Texture),
                    "Second track should render into UI Toolkit image after takeover.");

                _track.Update();
                Assert.That(_uiImage.image, Is.SameAs(otherMedia.Texture),
                    "Revoked first track must not overwrite the second track's texture on UI Toolkit image.");

                _track.Dispose();
                _track = null;
                Assert.That(_uiImage.image, Is.SameAs(otherMedia.Texture),
                    "Disposing the revoked first track must not clear the second track's texture on UI Toolkit image.");

                otherTrack.Dispose();
                otherTrack = null;
                Assert.That(ReferenceEquals(_uiImage.image, null), Is.True,
                    "Disposing the current owner should clear UI Toolkit image to true CLR null.");
            }
            finally
            {
                otherTrack?.Dispose();
                otherMedia?.Dispose();
                DestroyTexture(otherSource);
            }
        }

        [Test]
        public void When_screenshare_track_binds_camera_track_target_expect_camera_track_revoked()
        {
            var screenSource = CreateTexture(192, 108);
            VideoStreamTrack screenMedia = null;
            StreamScreenShareTrack screenTrack = null;
            try
            {
                screenMedia = new VideoStreamTrack(screenSource);
                screenTrack = new StreamScreenShareTrack(screenMedia);

                _track.SetRenderTarget(_rawImage);
                _track.Update();
                screenTrack.SetRenderTarget(_rawImage);
                screenTrack.Update();
                _track.Update();

                Assert.That(_rawImage.texture, Is.SameAs(screenMedia.Texture),
                    "Screen-share track taking over a camera track's RawImage should revoke the camera track.");

                _track.SetRenderTarget(_uiImage);
                _track.Update();
                screenTrack.SetRenderTarget(_uiImage);
                Assert.That(ReferenceEquals(_rawImage.texture, null), Is.True,
                    "Retargeting the screen-share track to UI Toolkit image should clear its previous RawImage.");

                screenTrack.Update();
                _track.Update();
                Assert.That(_uiImage.image, Is.SameAs(screenMedia.Texture),
                    "Screen-share track taking over a camera track's UI Toolkit image should revoke the camera track.");
            }
            finally
            {
                screenTrack?.Dispose();
                screenMedia?.Dispose();
                DestroyTexture(screenSource);
            }
        }

        [Test]
        public void When_second_track_binds_target_with_app_fallback_expect_fallback_preserved()
        {
            var fallback = new Texture2D(16, 16);
            var otherSource = CreateTexture(192, 108);
            VideoStreamTrack otherMedia = null;
            StreamVideoTrack otherTrack = null;
            try
            {
                otherMedia = new VideoStreamTrack(otherSource);
                otherTrack = new StreamVideoTrack(otherMedia);

                _rawImage.texture = fallback;
                _track.SetRenderTarget(_rawImage);
                otherTrack.SetRenderTarget(_rawImage);
                _track.Update();
                Assert.That(_rawImage.texture, Is.SameAs(fallback),
                    "Revoking a track that has not written its texture should not clear an application fallback on RawImage.");

                _uiImage.image = fallback;
                _track.SetRenderTarget(_uiImage);
                otherTrack.SetRenderTarget(_uiImage);
                _track.Update();
                Assert.That(_uiImage.image, Is.SameAs(fallback),
                    "Revoking a track that has not written its texture should not clear an application fallback on UI Toolkit image.");
            }
            finally
            {
                otherTrack?.Dispose();
                otherMedia?.Dispose();
                DestroyTexture(otherSource);
                Object.DestroyImmediate(fallback);
            }
        }

        [Test]
        public void When_set_render_target_null_expect_argument_null_exception()
        {
            Assert.Throws<ArgumentNullException>(() => _track.SetRenderTarget((RawImage)null),
                "A null RawImage should be rejected.");
            Assert.Throws<ArgumentNullException>(() => _track.SetRenderTarget((UiImage)null),
                "A null UI Toolkit image should be rejected.");
        }

        [Test]
        public void When_screenshare_track_render_target_set_expect_target_receives_texture()
        {
            var screenShareTrack = new StreamScreenShareTrack(_mediaTrack);
            try
            {
                screenShareTrack.SetRenderTarget(_rawImage);
                screenShareTrack.Update();
                Assert.That(_rawImage.texture, Is.SameAs(_mediaTrack.Texture),
                    "StreamScreenShareTrack should render into a RawImage target.");

                screenShareTrack.SetRenderTarget(_uiImage);
                screenShareTrack.Update();
                Assert.That(_uiImage.image, Is.SameAs(_mediaTrack.Texture),
                    "StreamScreenShareTrack should render into a UI Toolkit Image target.");
            }
            finally
            {
                screenShareTrack.Dispose();
            }
        }

        [Test]
        public void When_track_disposed_expect_ui_toolkit_image_cleared()
        {
            _track.SetRenderTarget(_uiImage);
            _track.Update();
            Assert.That(_uiImage.image, Is.SameAs(_mediaTrack.Texture),
                "Precondition: the image shows this track before dispose.");

            _track.Dispose();
            _track = null;

            Assert.That(ReferenceEquals(_uiImage.image, null), Is.True,
                "Dispose should clear the UI Toolkit image to true CLR null when it still shows this track's live texture.");
        }

        [Test]
        public void When_track_disposed_with_live_texture_expect_raw_image_cleared()
        {
            _track.SetRenderTarget(_rawImage);
            _track.Update();
            Assert.That(_rawImage.texture, Is.SameAs(_mediaTrack.Texture),
                "Precondition: RawImage shows this track's live texture before dispose.");

            _track.Dispose();
            _track = null;

            Assert.That(ReferenceEquals(_rawImage.texture, null), Is.True,
                "Dispose should clear RawImage to true CLR null when it still shows this track's live texture.");
        }

        [Test]
        public void When_track_disposed_with_app_fallback_expect_fallback_preserved()
        {
            var fallback = new Texture2D(16, 16);
            var otherSource = CreateTexture(192, 108);
            VideoStreamTrack otherMedia = null;
            StreamVideoTrack otherTrack = null;
            try
            {
                otherMedia = new VideoStreamTrack(otherSource);
                otherTrack = new StreamVideoTrack(otherMedia);

                _track.SetRenderTarget(_rawImage);
                _track.Update();
                _rawImage.texture = fallback;
                _track.Dispose();
                _track = null;

                Assert.That(_rawImage.texture, Is.SameAs(fallback),
                    "Dispose should not clear an application fallback texture on RawImage.");

                otherTrack.SetRenderTarget(_uiImage);
                otherTrack.Update();
                _uiImage.image = fallback;
                otherTrack.Dispose();
                otherTrack = null;

                Assert.That(_uiImage.image, Is.SameAs(fallback),
                    "Dispose should not clear an application fallback texture on UI Toolkit image.");
            }
            finally
            {
                otherTrack?.Dispose();
                otherMedia?.Dispose();
                DestroyTexture(otherSource);
                Object.DestroyImmediate(fallback);
            }
        }

        [Test]
        public void When_track_disposed_after_raw_image_destroyed_expect_no_exception()
        {
            _track.SetRenderTarget(_rawImage);
            _track.Update();
            Object.DestroyImmediate(_rawHost);
            _rawHost = null;
            _rawImage = null;

            Assert.DoesNotThrow(() =>
            {
                _track.Dispose();
                _track = null;
            }, "Dispose should cleanly release ownership when the bound RawImage was already destroyed.");
        }

        [Test]
        public void When_set_render_target_after_dispose_expect_ignored_and_live_owner_kept()
        {
            var otherSource = CreateTexture(192, 108);
            VideoStreamTrack otherMedia = null;
            StreamVideoTrack otherTrack = null;
            try
            {
                otherMedia = new VideoStreamTrack(otherSource);
                otherTrack = new StreamVideoTrack(otherMedia);

                otherTrack.SetRenderTarget(_rawImage);
                otherTrack.Update();

                _track.Dispose();
                _track.SetRenderTarget(_rawImage);
                _track.Update();

                Assert.That(_rawImage.texture, Is.SameAs(otherMedia.Texture),
                    "Calling SetRenderTarget on a disposed track must not revoke or overwrite a live owner.");

                otherTrack.Dispose();
                otherTrack = null;
                Assert.That(ReferenceEquals(_rawImage.texture, null), Is.True,
                    "Live owner should retain ownership and clear RawImage on dispose.");
            }
            finally
            {
                otherTrack?.Dispose();
                otherMedia?.Dispose();
                DestroyTexture(otherSource);
            }
        }

        [Test]
        public void When_disposed_track_image_shows_another_track_expect_texture_kept()
        {
            var otherSource = CreateTexture(192, 108);
            VideoStreamTrack otherMedia = null;
            StreamVideoTrack otherTrack = null;
            try
            {
                otherMedia = new VideoStreamTrack(otherSource);
                otherTrack = new StreamVideoTrack(otherMedia);
                _track.SetRenderTarget(_uiImage);
                _track.Update();
                otherTrack.SetRenderTarget(_uiImage);
                otherTrack.Update();

                _track.Dispose();
                _track = null;

                Assert.That(_uiImage.image, Is.SameAs(otherMedia.Texture),
                    "Dispose should not clear an image that another track has since taken over.");
            }
            finally
            {
                otherTrack?.Dispose();
                otherMedia?.Dispose();
                DestroyTexture(otherSource);
            }
        }

        [Test]
        public void When_receive_track_has_no_first_frame_expect_targets_stay_null()
        {
            var receiveSource = new VideoTrackSource();
            VideoStreamTrack receiveMedia = null;
            StreamVideoTrack receiveTrack = null;
            try
            {
                receiveMedia = CreateReceiveVideoTrack(receiveSource);
                receiveTrack = new StreamVideoTrack(receiveMedia);

                receiveTrack.SetRenderTarget(_rawImage);
                receiveTrack.Update();
                Assert.That(_rawImage.texture, Is.Null,
                    "RawImage should remain null before the first remote video frame arrives.");

                receiveTrack.SetRenderTarget(_uiImage);
                receiveTrack.Update();
                Assert.That(_uiImage.image, Is.Null,
                    "UI Toolkit image should remain null before the first remote video frame arrives.");
            }
            finally
            {
                receiveTrack?.Dispose();
                receiveMedia?.Dispose();
                receiveSource.Dispose();
            }
        }

        [Test]
        public void When_receive_track_resizes_expect_targets_keep_live_texture_until_replacement_uploaded()
        {
            var receiveSource = new VideoTrackSource();
            VideoStreamTrack receiveMedia = null;
            StreamVideoTrack receiveTrack = null;
            try
            {
                receiveMedia = CreateReceiveVideoTrack(receiveSource);
                receiveTrack = new StreamVideoTrack(receiveMedia);
                receiveTrack.SetRenderTarget(_rawImage);

                receiveMedia.m_renderer.OnVideoFrameResizeInternal(720, 1280);
                receiveTrack.Update();
                var firstTexture = receiveMedia.Texture;
                Assert.That(firstTexture, Is.Not.Null,
                    "Precondition: first resize should allocate a live texture.");
                Assert.That(_rawImage.texture, Is.SameAs(firstTexture),
                    "RawImage should show the initial remote texture.");

                // Inbound simulcast switch from full (720x1280) to quarter (180x320)
                receiveMedia.m_renderer.OnVideoFrameResizeInternal(180, 320);
                receiveTrack.Update();

                Assert.That(receiveMedia.Texture, Is.SameAs(firstTexture),
                    "Receive renderer should keep exposing the last live texture while the replacement is pending.");
                Assert.That(_rawImage.texture, Is.SameAs(firstTexture),
                    "RawImage should keep showing the last live texture across resize.");
                Assert.That(_rawImage.texture != null, Is.True,
                    "Held RawImage texture must remain alive during resize.");

                receiveTrack.SetRenderTarget(_uiImage);
                receiveTrack.Update();
                Assert.That(_uiImage.image, Is.SameAs(firstTexture),
                    "UI Toolkit image should also keep showing the last live texture during resize.");

                for (int i = 0; i < UnityVideoRenderer.PendingUploadsBeforePublish - 1; i++)
                {
                    receiveMedia.UpdateTexture();
                    receiveTrack.Update();
                    Assert.That(_uiImage.image, Is.SameAs(firstTexture),
                        "Target should remain on the previous texture until the replacement upload completes.");
                }

                receiveMedia.UpdateTexture();
                receiveTrack.Update();

                Assert.That(receiveMedia.Texture, Is.Not.Null,
                    "Replacement texture should be published after upload.");
                Assert.That(receiveMedia.Texture, Is.Not.SameAs(firstTexture),
                    "Published texture should be the new instance at the resized dimensions.");
                Assert.That(receiveMedia.Texture.width, Is.EqualTo(180),
                    "Published texture width should match the new inbound resolution.");
                Assert.That(receiveMedia.Texture.height, Is.EqualTo(320),
                    "Published texture height should match the new inbound resolution.");
                Assert.That(_uiImage.image, Is.SameAs(receiveMedia.Texture),
                    "UI Toolkit image should switch to the uploaded replacement texture.");
            }
            finally
            {
                receiveTrack?.Dispose();
                receiveMedia?.Dispose();
                receiveSource.Dispose();
            }
        }

        [Test]
        public void When_receive_track_rapidly_resizes_expect_pending_superseded_and_no_blank_frame()
        {
            var receiveSource = new VideoTrackSource();
            VideoStreamTrack receiveMedia = null;
            StreamVideoTrack receiveTrack = null;
            try
            {
                receiveMedia = CreateReceiveVideoTrack(receiveSource);
                receiveTrack = new StreamVideoTrack(receiveMedia);
                receiveTrack.SetRenderTarget(_rawImage);

                receiveMedia.m_renderer.OnVideoFrameResizeInternal(720, 1280);
                receiveTrack.Update();
                var fullTexture = receiveMedia.Texture;

                // Rapid f -> q -> f before pending texture is published
                receiveMedia.m_renderer.OnVideoFrameResizeInternal(180, 320);
                receiveMedia.UpdateTexture();
                receiveMedia.m_renderer.OnVideoFrameResizeInternal(720, 1280);
                receiveTrack.Update();

                Assert.That(receiveMedia.Texture, Is.SameAs(fullTexture),
                    "Returning to the displayed size should keep the live texture.");
                Assert.That(receiveMedia.m_renderer.PendingTexture, Is.Null,
                    "Returning to the displayed size should discard the superseded pending texture.");
                Assert.That(_rawImage.texture, Is.SameAs(fullTexture),
                    "RawImage should remain on the live full-size texture.");

                // Rapid f -> q -> h before promotion should transition directly to h
                receiveMedia.m_renderer.OnVideoFrameResizeInternal(180, 320);
                receiveMedia.m_renderer.OnVideoFrameResizeInternal(360, 640);
                receiveTrack.Update();
                Assert.That(_rawImage.texture, Is.SameAs(fullTexture),
                    "RawImage should keep showing the live texture while rapid resizes settle.");

                for (int i = 0; i < UnityVideoRenderer.PendingUploadsBeforePublish; i++)
                {
                    receiveMedia.UpdateTexture();
                    receiveTrack.Update();
                }

                Assert.That(_rawImage.texture, Is.Not.Null,
                    "RawImage should display the final resized texture.");
                Assert.That(_rawImage.texture.width, Is.EqualTo(360),
                    "Final texture width should match the last requested resize.");
                Assert.That(_rawImage.texture.height, Is.EqualTo(640),
                    "Final texture height should match the last requested resize.");
            }
            finally
            {
                receiveTrack?.Dispose();
                receiveMedia?.Dispose();
                receiveSource.Dispose();
            }
        }

        [Test]
        public void When_track_texture_transiently_null_or_destroyed_expect_targets_keep_last_live_texture()
        {
            var fallback = new Texture2D(16, 16);
            var originalDest = _mediaTrack.m_source.destTexture_;
            try
            {
                _track.SetRenderTarget(_rawImage);
                _track.Update();
                var liveTexture = _mediaTrack.Texture;
                Assert.That(_rawImage.texture, Is.SameAs(liveTexture),
                    "Precondition: RawImage shows the live track texture.");

                _mediaTrack.m_source.destTexture_ = null;
                _track.Update();
                Assert.That(_rawImage.texture, Is.SameAs(liveTexture),
                    "RawImage must not be cleared when the plugin texture is transiently null.");

                var destroyedRt = CreateTexture(32, 32);
                DestroyTexture(destroyedRt);
                _mediaTrack.m_source.destTexture_ = destroyedRt;
                _track.Update();
                Assert.That(_rawImage.texture, Is.SameAs(liveTexture),
                    "RawImage must not receive a destroyed texture reference.");

                _uiImage.image = fallback;
                _track.SetRenderTarget(_uiImage);
                _mediaTrack.m_source.destTexture_ = null;
                _track.Update();
                Assert.That(_uiImage.image, Is.SameAs(fallback),
                    "UI Toolkit image must not be cleared when the plugin texture is transiently null.");

                _mediaTrack.m_source.destTexture_ = destroyedRt;
                _track.Update();
                Assert.That(_uiImage.image, Is.SameAs(fallback),
                    "UI Toolkit image must not receive a destroyed texture reference.");
            }
            finally
            {
                _mediaTrack.m_source.destTexture_ = originalDest;
                Object.DestroyImmediate(fallback);
            }
        }

        [Test]
        public void When_track_disposed_while_media_texture_is_null_expect_ui_toolkit_image_cleared()
        {
            var originalDest = _mediaTrack.m_source.destTexture_;
            try
            {
                _track.SetRenderTarget(_uiImage);
                _track.Update();
                Assert.That(_uiImage.image, Is.SameAs(originalDest),
                    "Precondition: UI Toolkit image shows the track texture.");

                // Simulate _track.Texture returning null before StreamVideoTrack.Dispose runs
                _mediaTrack.m_source.destTexture_ = null;
                _track.Dispose();
                _track = null;

                Assert.That(ReferenceEquals(_uiImage.image, null), Is.True,
                    "Dispose should clear the UI Toolkit image using the last live texture even when _track.Texture is null.");
            }
            finally
            {
                _mediaTrack.m_source.destTexture_ = originalDest;
            }
        }

        [Test]
        public void When_track_disposed_after_media_track_disposed_expect_raw_image_destroyed_texture_cleared()
        {
            var receiveSource = new VideoTrackSource();
            VideoStreamTrack receiveMedia = null;
            StreamVideoTrack receiveTrack = null;
            try
            {
                receiveMedia = CreateReceiveVideoTrack(receiveSource);
                receiveTrack = new StreamVideoTrack(receiveMedia);
                receiveTrack.SetRenderTarget(_rawImage);

                receiveMedia.m_renderer.OnVideoFrameResizeInternal(320, 180);
                receiveTrack.Update();
                Assert.That(_rawImage.texture, Is.Not.Null,
                    "Precondition: RawImage shows the receive track texture.");

                receiveMedia.Dispose();
                receiveMedia = null;

                receiveTrack.Dispose();
                receiveTrack = null;

                Assert.That(ReferenceEquals(_rawImage.texture, null), Is.True,
                    "Dispose should clear a RawImage that still holds this track's destroyed texture.");
            }
            finally
            {
                receiveTrack?.Dispose();
                receiveMedia?.Dispose();
                receiveSource.Dispose();
            }
        }

        [Test]
        public void When_track_disposed_after_media_track_disposed_expect_ui_toolkit_image_cleared()
        {
            var receiveSource = new VideoTrackSource();
            VideoStreamTrack receiveMedia = null;
            StreamVideoTrack receiveTrack = null;
            try
            {
                receiveMedia = CreateReceiveVideoTrack(receiveSource);
                receiveTrack = new StreamVideoTrack(receiveMedia);
                receiveTrack.SetRenderTarget(_uiImage);

                receiveMedia.m_renderer.OnVideoFrameResizeInternal(320, 180);
                receiveTrack.Update();
                Assert.That(_uiImage.image, Is.Not.Null,
                    "Precondition: UI Toolkit image shows the receive track texture.");

                receiveMedia.Dispose();
                receiveMedia = null;

                receiveTrack.Dispose();
                receiveTrack = null;

                // Unity's overloaded == treats a destroyed Texture as null, so this must
                // check the actual reference. Media dispose destroys the texture in Edit Mode.
                Assert.That(ReferenceEquals(_uiImage.image, null), Is.True,
                    "UI Toolkit image should be cleared after both tracks are disposed.");
            }
            finally
            {
                receiveTrack?.Dispose();
                receiveMedia?.Dispose();
                receiveSource.Dispose();
            }
        }

        [Test]
        public void When_publisher_disables_track_expect_raw_image_and_ui_toolkit_targets_cleared()
        {
            _track.SetRenderTarget(_rawImage);
            _track.Update();
            Assert.That(_rawImage.texture, Is.SameAs(_mediaTrack.Texture),
                "Precondition: RawImage should show the track texture while publisher is enabled.");

            _track.SetPublisherEnabled(false);
            _track.Update();
            Assert.That(ReferenceEquals(_rawImage.texture, null), Is.True,
                "RawImage texture should be cleared to null when the publisher disables the track.");

            _track.SetPublisherEnabled(true);
            _track.Update();
            Assert.That(_rawImage.texture, Is.SameAs(_mediaTrack.Texture),
                "RawImage should resume rendering when the publisher re-enables the track.");

            _track.SetRenderTarget(_uiImage);
            _track.Update();
            Assert.That(_uiImage.image, Is.SameAs(_mediaTrack.Texture),
                "Precondition: UI Toolkit image should show the track texture while publisher is enabled.");

            _track.SetPublisherEnabled(false);
            _track.Update();
            Assert.That(ReferenceEquals(_uiImage.image, null), Is.True,
                "UI Toolkit image should be cleared to null when the publisher disables the track.");

            _track.SetPublisherEnabled(true);
            _track.Update();
            Assert.That(_uiImage.image, Is.SameAs(_mediaTrack.Texture),
                "UI Toolkit image should resume rendering when the publisher re-enables the track.");
        }

        [Test]
        public void When_publisher_disables_track_expect_app_fallback_textures_preserved()
        {
            var fallback = new Texture2D(16, 16);
            try
            {
                _track.SetRenderTarget(_rawImage);
                _track.Update();
                _track.SetPublisherEnabled(false);
                _track.Update();
                Assert.That(ReferenceEquals(_rawImage.texture, null), Is.True,
                    "Precondition: SDK-owned RawImage texture should be cleared on publisher disable.");

                _rawImage.texture = fallback;
                _track.Update();
                Assert.That(_rawImage.texture, Is.SameAs(fallback),
                    "RawImage app fallback texture must not be cleared or overwritten while publisher is disabled.");

                _track.SetPublisherEnabled(true);
                _track.SetPublisherEnabled(false);
                _track.Update();
                Assert.That(_rawImage.texture, Is.SameAs(fallback),
                    "RawImage app fallback texture must remain untouched when publisher disables before SDK writes.");

                _track.SetPublisherEnabled(true);
                _track.SetRenderTarget(_uiImage);
                _track.Update();
                _track.SetPublisherEnabled(false);
                _track.Update();
                Assert.That(ReferenceEquals(_uiImage.image, null), Is.True,
                    "Precondition: SDK-owned UI Toolkit image texture should be cleared on publisher disable.");

                _uiImage.image = fallback;
                _track.Update();
                Assert.That(_uiImage.image, Is.SameAs(fallback),
                    "UI Toolkit app fallback texture must not be cleared or overwritten while publisher is disabled.");
            }
            finally
            {
                Object.DestroyImmediate(fallback);
            }
        }

        [Test]
        public void When_publisher_disables_track_while_media_texture_null_or_destroyed_expect_targets_cleared()
        {
            var originalDest = _mediaTrack.m_source.destTexture_;
            try
            {
                _track.SetRenderTarget(_rawImage);
                _track.Update();
                Assert.That(_rawImage.texture, Is.SameAs(originalDest),
                    "Precondition: RawImage shows the track texture.");

                _mediaTrack.m_source.destTexture_ = null;
                _track.SetPublisherEnabled(false);
                _track.Update();
                Assert.That(ReferenceEquals(_rawImage.texture, null), Is.True,
                    "RawImage should be cleared using last live texture even when _track.Texture is null.");

                _mediaTrack.m_source.destTexture_ = originalDest;
                _track.SetPublisherEnabled(true);
                _track.SetRenderTarget(_uiImage);
                _track.Update();
                Assert.That(_uiImage.image, Is.SameAs(originalDest),
                    "Precondition: UI Toolkit image shows the track texture.");

                _mediaTrack.m_source.destTexture_ = null;
                _track.SetPublisherEnabled(false);
                _track.Update();
                Assert.That(ReferenceEquals(_uiImage.image, null), Is.True,
                    "UI Toolkit image should be cleared using last live texture even when _track.Texture is null.");
            }
            finally
            {
                _mediaTrack.m_source.destTexture_ = originalDest;
            }

            var receiveSource = new VideoTrackSource();
            VideoStreamTrack rawReceiveMedia = null;
            StreamVideoTrack rawReceiveTrack = null;
            VideoStreamTrack uiReceiveMedia = null;
            StreamVideoTrack uiReceiveTrack = null;
            try
            {
                rawReceiveMedia = CreateReceiveVideoTrack(receiveSource);
                rawReceiveTrack = new StreamVideoTrack(rawReceiveMedia);
                rawReceiveTrack.SetRenderTarget(_rawImage);
                rawReceiveMedia.m_renderer.OnVideoFrameResizeInternal(320, 180);
                rawReceiveTrack.Update();
                Assert.That(_rawImage.texture, Is.Not.Null,
                    "Precondition: RawImage shows the receive track texture.");

                rawReceiveMedia.Dispose();
                rawReceiveMedia = null;
                rawReceiveTrack.SetPublisherEnabled(false);
                rawReceiveTrack.Update();
                Assert.That(ReferenceEquals(_rawImage.texture, null), Is.True,
                    "RawImage holding a destroyed SDK texture should be cleared to true null on publisher disable.");

                uiReceiveMedia = CreateReceiveVideoTrack(receiveSource);
                uiReceiveTrack = new StreamVideoTrack(uiReceiveMedia);
                uiReceiveTrack.SetRenderTarget(_uiImage);
                uiReceiveMedia.m_renderer.OnVideoFrameResizeInternal(320, 180);
                uiReceiveTrack.Update();
                Assert.That(_uiImage.image, Is.Not.Null,
                    "Precondition: UI Toolkit image shows the receive track texture.");

                uiReceiveMedia.Dispose();
                uiReceiveMedia = null;
                uiReceiveTrack.SetPublisherEnabled(false);
                uiReceiveTrack.Update();
                Assert.That(ReferenceEquals(_uiImage.image, null), Is.True,
                    "UI Toolkit image holding a destroyed SDK texture should be cleared to true null on publisher disable.");
            }
            finally
            {
                rawReceiveTrack?.Dispose();
                rawReceiveMedia?.Dispose();
                uiReceiveTrack?.Dispose();
                uiReceiveMedia?.Dispose();
                receiveSource.Dispose();
            }
        }

        [Test]
        public void When_server_pauses_track_expect_targets_hold_last_frame_and_resume_on_unpause()
        {
            _track.SetRenderTarget(_rawImage);
            _track.Update();
            var firstTexture = _mediaTrack.Texture;

            _track.SetServerPaused(true);
            _replacement = CreateTexture(320, 180);
            _mediaTrack.ReplaceSourceTexture(_replacement);
            var secondTexture = _mediaTrack.Texture;
            Assert.That(secondTexture, Is.Not.SameAs(firstTexture),
                "Precondition: source resize should allocate a replacement texture.");

            _track.Update();
            Assert.That(_rawImage.texture, Is.SameAs(firstTexture),
                "RawImage should hold the last rendered frame while paused by the server.");

            _track.SetServerPaused(false);
            _track.Update();
            Assert.That(_rawImage.texture, Is.SameAs(secondTexture),
                "RawImage should resume updating when server pause clears.");

            _track.SetRenderTarget(_uiImage);
            _track.Update();
            Assert.That(_uiImage.image, Is.SameAs(secondTexture),
                "Precondition: UI Toolkit image should show the current texture before server pause.");

            _track.SetServerPaused(true);
            _mediaTrack.ReplaceSourceTexture(_source);
            var thirdTexture = _mediaTrack.Texture;
            Assert.That(thirdTexture, Is.Not.SameAs(secondTexture),
                "Precondition: second source resize should allocate a new texture.");

            _track.Update();
            Assert.That(_uiImage.image, Is.SameAs(secondTexture),
                "UI Toolkit image should hold the last rendered frame while paused by the server.");

            _track.SetServerPaused(false);
            _track.Update();
            Assert.That(_uiImage.image, Is.SameAs(thirdTexture),
                "UI Toolkit image should resume updating when server pause clears.");
        }

        [Test]
        public void When_server_pauses_track_and_app_sets_fallback_expect_fallback_preserved_until_unpause()
        {
            var fallback = new Texture2D(16, 16);
            try
            {
                _track.SetRenderTarget(_rawImage);
                _track.Update();
                _track.SetServerPaused(true);

                _rawImage.texture = fallback;
                _track.Update();
                Assert.That(_rawImage.texture, Is.SameAs(fallback),
                    "RawImage app fallback texture should not be overwritten while paused by the server.");

                _track.SetServerPaused(false);
                _track.Update();
                Assert.That(_rawImage.texture, Is.SameAs(_mediaTrack.Texture),
                    "RawImage should resume receiving track frames after server pause clears.");

                _track.SetRenderTarget(_uiImage);
                _track.Update();
                _track.SetServerPaused(true);

                _uiImage.image = fallback;
                _track.Update();
                Assert.That(_uiImage.image, Is.SameAs(fallback),
                    "UI Toolkit app fallback texture should not be overwritten while paused by the server.");

                _track.SetServerPaused(false);
                _track.Update();
                Assert.That(_uiImage.image, Is.SameAs(_mediaTrack.Texture),
                    "UI Toolkit image should resume receiving track frames after server pause clears.");
            }
            finally
            {
                Object.DestroyImmediate(fallback);
            }
        }

        [Test]
        public void When_publisher_disables_while_server_paused_expect_targets_cleared_and_stay_cleared_on_unpause()
        {
            _track.SetRenderTarget(_rawImage);
            _track.Update();
            _track.SetServerPaused(true);
            _track.Update();
            Assert.That(_rawImage.texture, Is.SameAs(_mediaTrack.Texture),
                "Precondition: RawImage holds last frame when only server-paused.");

            _track.SetPublisherEnabled(false);
            _track.Update();
            Assert.That(ReferenceEquals(_rawImage.texture, null), Is.True,
                "RawImage should clear when the publisher disables the track even if already server-paused.");

            _track.SetServerPaused(false);
            _track.Update();
            Assert.That(ReferenceEquals(_rawImage.texture, null), Is.True,
                "RawImage must stay cleared after server unpause while publisher remains disabled.");

            _track.SetPublisherEnabled(true);
            _track.Update();
            Assert.That(_rawImage.texture, Is.SameAs(_mediaTrack.Texture),
                "RawImage should resume rendering once both publisher is enabled and server is unpaused.");

            _track.SetRenderTarget(_uiImage);
            _track.Update();
            _track.SetServerPaused(true);
            _track.Update();
            Assert.That(_uiImage.image, Is.SameAs(_mediaTrack.Texture),
                "Precondition: UI Toolkit image holds last frame when only server-paused.");

            _track.SetPublisherEnabled(false);
            _track.Update();
            Assert.That(ReferenceEquals(_uiImage.image, null), Is.True,
                "UI Toolkit image should clear when the publisher disables the track even if already server-paused.");

            _track.SetServerPaused(false);
            _track.Update();
            Assert.That(ReferenceEquals(_uiImage.image, null), Is.True,
                "UI Toolkit image must stay cleared after server unpause while publisher remains disabled.");

            _track.SetPublisherEnabled(true);
            _track.Update();
            Assert.That(_uiImage.image, Is.SameAs(_mediaTrack.Texture),
                "UI Toolkit image should resume rendering once both publisher is enabled and server is unpaused.");
        }

        [Test]
        public void When_publisher_disables_or_server_pauses_screenshare_track_expect_split_contract_applied()
        {
            var screenShareTrack = new StreamScreenShareTrack(_mediaTrack);
            try
            {
                screenShareTrack.SetRenderTarget(_rawImage);
                screenShareTrack.Update();
                Assert.That(_rawImage.texture, Is.SameAs(_mediaTrack.Texture),
                    "Precondition: screen-share track renders into RawImage.");

                screenShareTrack.SetServerPaused(true);
                screenShareTrack.Update();
                Assert.That(_rawImage.texture, Is.SameAs(_mediaTrack.Texture),
                    "Screen-share RawImage should hold the last frame while paused by the server.");

                screenShareTrack.SetPublisherEnabled(false);
                screenShareTrack.Update();
                Assert.That(ReferenceEquals(_rawImage.texture, null), Is.True,
                    "Screen-share RawImage should clear when the publisher stops screen sharing.");

                screenShareTrack.SetServerPaused(false);
                screenShareTrack.SetPublisherEnabled(true);
                screenShareTrack.SetRenderTarget(_uiImage);
                screenShareTrack.Update();
                Assert.That(_uiImage.image, Is.SameAs(_mediaTrack.Texture),
                    "Precondition: screen-share track renders into UI Toolkit image.");

                screenShareTrack.SetPublisherEnabled(false);
                screenShareTrack.Update();
                Assert.That(ReferenceEquals(_uiImage.image, null), Is.True,
                    "Screen-share UI Toolkit image should clear when the publisher stops screen sharing.");
            }
            finally
            {
                screenShareTrack.Dispose();
            }
        }

        private static VideoStreamTrack CreateReceiveVideoTrack(VideoTrackSource source)
        {
            return new VideoStreamTrack(WebRTC.Context.CreateVideoTrack(Guid.NewGuid().ToString(), source.self));
        }

        // Edit Mode does not run RuntimeInitializeOnLoadMethod, so WebRTC's sync context stays null
        // and disposing a track throws. Play Mode installs the real context. This only fills the gap.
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

        private static RenderTexture CreateTexture(int width, int height)
        {
            var format = WebRTC.GetSupportedGraphicsFormat(SystemInfo.graphicsDeviceType);
            var texture = new RenderTexture(width, height, 0, format);
            texture.Create();
            return texture;
        }

        private static void DestroyTexture(RenderTexture texture)
        {
            if (texture == null)
            {
                return;
            }

            texture.Release();
            Object.DestroyImmediate(texture);
        }

        private StreamVideoTrack _track;
        private VideoStreamTrack _mediaTrack;
        private RenderTexture _source;
        private RenderTexture _replacement;
        private GameObject _rawHost;
        private RawImage _rawImage;
        private UiImage _uiImage;
    }
}
#endif
