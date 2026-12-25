using System;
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
        /// Only one render target is active. The last <c>SetRenderTarget</c> call wins and clears the other target.
        /// Call from the main thread. The target is updated when the incoming resolution changes and the texture
        /// instance is replaced; the previous frame stays visible until the replacement texture is ready. After a
        /// reconnect the participant receives a new track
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

            _targetImage = targetImage;
            _targetUIToolkitImage = null;
        }

        /// <summary>
        /// Renders this track into a UI Toolkit <see cref="UnityEngine.UIElements.Image"/>.
        /// </summary>
        /// <remarks>
        /// Only one render target is active. The last <c>SetRenderTarget</c> call wins and clears the other target.
        /// Call from the main thread. <see cref="UnityEngine.UIElements.Image.image"/> stays null until the first
        /// frame. The SDK assigns the new texture instance when the incoming resolution changes and keeps the
        /// previous frame visible until the replacement texture is ready.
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

            _targetUIToolkitImage = targetImage;
            _targetImage = null;
        }

        internal override void Update()
        {
            base.Update();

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
            if (_targetUIToolkitImage != null && IsOwnedTexture(_targetUIToolkitImage.image))
            {
                ClearUIToolkitImage(_targetUIToolkitImage);
            }

            if (_targetImage != null && _targetImage.texture == null && !ReferenceEquals(_targetImage.texture, null))
            {
                ClearDestroyedRawImageTexture(_targetImage);
            }

            _targetUIToolkitImage = null;
            _targetImage = null;
            _lastLiveTexture = null;

            base.OnDisposing();
        }

        //StreamTodo: remove
        internal RenderTexture TargetTexture => throw new NotSupportedException("This property is deprecated");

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

        private static void ClearDestroyedRawImageTexture(RawImage image)
        {
            image.texture = Texture2D.blackTexture;
            image.texture = null;
        }

        private readonly VideoStreamTrack _track;

        private RawImage _targetImage;
        private UnityEngine.UIElements.Image _targetUIToolkitImage;
        private Texture _lastLiveTexture;
    }
}
