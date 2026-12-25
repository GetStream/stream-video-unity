using System;
using System.Runtime.CompilerServices;
using Unity.WebRTC;
using UnityEngine;
using UnityEngine.UI;

namespace StreamVideo.Core.StatefulModels.Tracks
{
    /// <summary>
    /// Shared implementation for remote participant video tracks (<see cref="StreamVideoTrack"/> and
    /// <see cref="StreamScreenShareTrack"/>). Tracks are created and disposed by the SDK.
    /// </summary>
    public abstract class BaseStreamVideoTrack : BaseStreamTrack, IStreamVideoTrack
    {
        internal BaseStreamVideoTrack(VideoStreamTrack track)
            : base(track)
        {
            _track = track;
        }

        //StreamTodo: can we remove Unity dependency?
        /// <summary>
        /// Renders this track into a uGUI <see cref="RawImage"/>.
        /// </summary>
        /// <remarks>
        /// Only one render target is active per track, and each render target is owned by at most one track.
        /// Calling <c>SetRenderTarget</c> revokes any previous track bound to <paramref name="targetImage"/> and
        /// clears any SDK-owned texture from this track's previous target without touching application-assigned textures.
        /// Call from the main thread. The target is updated when the incoming resolution changes and the texture
        /// instance is replaced; the previous frame stays visible until the replacement texture is ready.
        /// When the publisher disables the track (for example, turns off the camera or stops screen sharing), the SDK
        /// stops assigning frames and clears any SDK-owned texture on the target back to <c>null</c> without replacing
        /// app-assigned fallback textures. Because a uGUI <see cref="RawImage"/> draws a solid white quad when
        /// <see cref="RawImage.texture"/> is <c>null</c>, disable the <see cref="RawImage"/> while no texture is
        /// assigned (for example, <c>rawImage.enabled = rawImage.texture != null</c>).
        /// When the Stream Server (SFU) pauses the track due to bandwidth constraints
        /// (<see cref="IStreamTrack.IsPausedByServer"/>), the SDK stops assigning new frames and leaves the last
        /// rendered frame in place until delivery resumes; check <see cref="IStreamTrack.IsPausedByServer"/> or
        /// <see cref="IStreamTrack.IsEnabled"/> to show a paused indicator or hide the surface.
        /// After a reconnect the participant receives a new track
        /// (<see cref="StreamVideo.Core.StatefulModels.IStreamVideoCallParticipant.TrackAdded"/>), so call <c>SetRenderTarget</c> again.
        /// </remarks>
        /// <param name="targetImage">Image that receives the video. Must not be null.</param>
        /// <exception cref="ArgumentNullException"><paramref name="targetImage"/> is null.</exception>
        public void SetRenderTarget(RawImage targetImage)
        {
            if (targetImage == null)
            {
                throw new ArgumentNullException(nameof(targetImage));
            }

            if (_isDisposed || ReferenceEquals(_targetImage, targetImage))
            {
                return;
            }

            BindRenderTarget(targetImage, isRawImage: true);
        }

        /// <summary>
        /// Renders this track into a UI Toolkit <see cref="UnityEngine.UIElements.Image"/>.
        /// </summary>
        /// <remarks>
        /// Only one render target is active per track, and each render target is owned by at most one track.
        /// Calling <c>SetRenderTarget</c> revokes any previous track bound to <paramref name="targetImage"/> and
        /// clears any SDK-owned texture from this track's previous target without touching application-assigned textures.
        /// Call from the main thread. <see cref="UnityEngine.UIElements.Image.image"/> stays null until the first
        /// frame. The SDK assigns the new texture instance when the incoming resolution changes and keeps the
        /// previous frame visible until the replacement texture is ready.
        /// When the publisher disables the track (for example, turns off the camera or stops screen sharing), the SDK
        /// stops assigning frames and clears any SDK-owned texture on the target back to <c>null</c> without replacing
        /// app-assigned fallback textures. When the Stream Server (SFU) pauses the track due to bandwidth constraints
        /// (<see cref="IStreamTrack.IsPausedByServer"/>), the SDK stops assigning new frames and leaves the last
        /// rendered frame in place until delivery resumes; check <see cref="IStreamTrack.IsPausedByServer"/> or
        /// <see cref="IStreamTrack.IsEnabled"/> to show a paused indicator or hide the surface.
        /// After a reconnect the participant receives a new track
        /// (<see cref="StreamVideo.Core.StatefulModels.IStreamVideoCallParticipant.TrackAdded"/>), so call <c>SetRenderTarget</c> again.
        /// Set <see cref="UnityEngine.UIElements.Image.scaleMode"/> to <see cref="ScaleMode.ScaleAndCrop"/> and size
        /// the element with USS (absolute fill or flex-grow). Without that, the element sizes itself to the texture
        /// and the layout jumps when the resolution changes.
        /// </remarks>
        /// <param name="targetImage">Element that receives the video. Must not be null.</param>
        /// <exception cref="ArgumentNullException"><paramref name="targetImage"/> is null.</exception>
        public void SetRenderTarget(UnityEngine.UIElements.Image targetImage)
        {
            if (targetImage == null)
            {
                throw new ArgumentNullException(nameof(targetImage));
            }

            if (_isDisposed || ReferenceEquals(_targetUIToolkitImage, targetImage))
            {
                return;
            }

            BindRenderTarget(targetImage, isRawImage: false);
        }

        internal override void Update()
        {
            base.Update();

            if (_isDisposed)
            {
                return;
            }

            if (!IsPublisherEnabled)
            {
                ClearOwnedTargetTexture();
                return;
            }

            if (IsPausedByServer)
            {
                return;
            }

            var texture = _track.Texture;
            if (texture == null)
            {
                return;
            }

            _lastLiveTexture = texture;

            if (_targetImage != null)
            {
                _targetImage.texture = texture;
                return;
            }

            if (_targetUIToolkitImage != null)
            {
                if (!ReferenceEquals(_targetUIToolkitImage.image, texture))
                {
                    _targetUIToolkitImage.image = texture;
                }
            }
        }

        private protected override void OnDisposing()
        {
#if STREAM_DEBUG_ENABLED
            UnityEngine.Debug.LogWarning("[Participant] Video track disposed.");
#endif
            _isDisposed = true;
            ReleaseRenderTarget();
            _lastLiveTexture = null;

            base.OnDisposing();
        }

        //StreamTodo: remove
        internal RenderTexture TargetTexture => throw new NotSupportedException("This property is deprecated");

        private void BindRenderTarget(object target, bool isRawImage)
        {
            ReleaseRenderTarget();

            if (TargetOwners.TryGetValue(target, out var previousOwner) && !ReferenceEquals(previousOwner, this))
            {
                previousOwner.ReleaseRenderTarget();
            }

            TargetOwners.Remove(target);
            TargetOwners.Add(target, this);

            if (isRawImage)
            {
                _targetImage = (RawImage)target;
            }
            else
            {
                _targetUIToolkitImage = (UnityEngine.UIElements.Image)target;
            }
        }

        private void ReleaseRenderTarget()
        {
            if (!ReferenceEquals(_targetImage, null))
            {
                var target = _targetImage;
                _targetImage = null;
                RemoveTargetOwnership(target);

                if (target != null && IsOwnedTexture(target.texture))
                {
                    ClearRawImage(target);
                }
            }

            if (_targetUIToolkitImage != null)
            {
                var target = _targetUIToolkitImage;
                _targetUIToolkitImage = null;
                RemoveTargetOwnership(target);

                if (IsOwnedTexture(target.image))
                {
                    ClearUIToolkitImage(target);
                }
            }
        }

        private void RemoveTargetOwnership(object target)
        {
            if (TargetOwners.TryGetValue(target, out var owner) && ReferenceEquals(owner, this))
            {
                TargetOwners.Remove(target);
            }
        }

        private void ClearOwnedTargetTexture()
        {
            if (_targetImage != null && IsOwnedTexture(_targetImage.texture))
            {
                ClearRawImage(_targetImage);
            }

            if (_targetUIToolkitImage != null && IsOwnedTexture(_targetUIToolkitImage.image))
            {
                ClearUIToolkitImage(_targetUIToolkitImage);
            }
        }

        private bool IsOwnedTexture(Texture imageTexture)
        {
            if (ReferenceEquals(imageTexture, null))
            {
                return false;
            }

            return ReferenceEquals(imageTexture, _track.Texture) ||
                   (!ReferenceEquals(_lastLiveTexture, null) && ReferenceEquals(imageTexture, _lastLiveTexture));
        }

        // UI Toolkit skips assignment when the current texture is destroyed, because a destroyed
        // UnityEngine.Object compares equal to null. Assign a live texture first so the clear sticks.
        private static void ClearUIToolkitImage(UnityEngine.UIElements.Image image)
        {
            if (image.image == null && !ReferenceEquals(image.image, null))
            {
                image.image = Texture2D.blackTexture;
            }

            image.image = null;
        }

        // RawImage.texture skips assignment when the current texture is destroyed, because a destroyed
        // UnityEngine.Object compares equal to null. Assign a live texture first so the clear sticks.
        private static void ClearRawImage(RawImage image)
        {
            if (image.texture == null && !ReferenceEquals(image.texture, null))
            {
                image.texture = Texture2D.blackTexture;
            }

            image.texture = null;
        }

        private static readonly ConditionalWeakTable<object, BaseStreamVideoTrack> TargetOwners =
            new ConditionalWeakTable<object, BaseStreamVideoTrack>();

        private readonly VideoStreamTrack _track;

        private RawImage _targetImage;
        private UnityEngine.UIElements.Image _targetUIToolkitImage;
        private Texture _lastLiveTexture;
        private bool _isDisposed;
    }
}
