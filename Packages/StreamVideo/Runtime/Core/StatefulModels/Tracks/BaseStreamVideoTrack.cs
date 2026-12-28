using System;
using StreamVideo.Core.StatefulModels.MediaBinding;
using Unity.WebRTC;
using UnityEngine;
using UnityEngine.UI;

namespace StreamVideo.Core.StatefulModels.Tracks
{
    /// <summary>
    /// Shared implementation for remote participant video tracks (<see cref="StreamVideoTrack"/> and
    /// <see cref="StreamScreenShareTrack"/>). Tracks are created and disposed by the SDK.
    /// </summary>
    public abstract class BaseStreamVideoTrack : BaseStreamTrack, IStreamVideoTrack, IMediaTargetOwner,
        IVideoMediaBindingSource
    {
        internal BaseStreamVideoTrack(VideoStreamTrack track)
            : base(track)
        {
            _track = track;
            _track.OnVideoReceived += OnTrackVideoReceived;
        }

        //StreamTodo: can we remove Unity dependency?
        /// <summary>
        /// Renders this track into a uGUI <see cref="RawImage"/>.
        /// </summary>
        /// <remarks>
        /// Only one render target is active per track, and each render target is owned by at most one track or
        /// participant media binding. Calling <c>SetRenderTarget</c> revokes any previous owner bound to
        /// <paramref name="targetImage"/>, cancels any participant-level binding governing this track, and clears any
        /// SDK-owned texture from this track's previous target without touching application-assigned textures.
        /// Call from the main thread. The target is updated when the incoming resolution changes and the texture
        /// instance is replaced; the previous frame stays visible until the replacement texture is ready.
        /// When the publisher disables the track (for example, turns off the camera or stops screen sharing), the SDK
        /// stops assigning frames and clears any SDK-owned texture on the target back to <c>null</c> without replacing
        /// app-assigned fallback textures. Because a uGUI <see cref="RawImage"/> draws a solid white quad when
        /// <see cref="RawImage.texture"/> is <c>null</c>, disable the <see cref="RawImage"/> while no texture is
        /// assigned (for example, <c>rawImage.enabled = rawImage.texture != null</c>), or use
        /// <see cref="IStreamVideoCallParticipant.SetVideoRenderTarget(RawImage)"/> /
        /// <see cref="IStreamVideoCallParticipant.SetScreenShareRenderTarget(RawImage)"/> to have the SDK manage
        /// visibility automatically.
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

            if (_isDisposed)
            {
                return;
            }

            OverrideManagedConsumerIfPresent();

            if (ReferenceEquals(_targetImage, targetImage) && MediaTargetOwnershipRegistry.IsOwner(targetImage, this))
            {
                return;
            }

            BindRenderTarget(targetImage, isRawImage: true);
        }

        /// <summary>
        /// Renders this track into a UI Toolkit <see cref="UnityEngine.UIElements.Image"/>.
        /// </summary>
        /// <remarks>
        /// Only one render target is active per track, and each render target is owned by at most one track or
        /// participant media binding. Calling <c>SetRenderTarget</c> revokes any previous owner bound to
        /// <paramref name="targetImage"/>, cancels any participant-level binding governing this track, and clears any
        /// SDK-owned texture from this track's previous target without touching application-assigned textures.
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

            if (_isDisposed)
            {
                return;
            }

            OverrideManagedConsumerIfPresent();

            if (ReferenceEquals(_targetUIToolkitImage, targetImage) &&
                MediaTargetOwnershipRegistry.IsOwner(targetImage, this))
            {
                return;
            }

            BindRenderTarget(targetImage, isRawImage: false);
        }

        internal VideoStreamTrack NativeTrack => _track;

        internal void SetFrameReadinessProbe(IRemoteVideoFrameReadinessProbe probe)
        {
            if (ReferenceEquals(_frameReadinessProbe, probe))
            {
                return;
            }

            _frameReadinessProbe?.Dispose();
            _frameReadinessProbe = probe;
        }

        internal void RequireFreshFrameBeforeDisplay()
        {
            if (_isDisposed || _frameReadinessProbe == null)
            {
                return;
            }

            _awaitingFreshFrame = true;
            _staleTextureBeforeDisable = _track.Texture ?? _lastLiveTexture;
            if (IsPublisherEnabled && !IsPausedByServer)
            {
                _frameReadinessProbe.BeginWaitingForFreshFrame();
            }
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

            var texture = TryGetReadyTexture(pollProbe: true);
            if (texture == null)
            {
                return;
            }

            _lastLiveTexture = texture;

            if (_managedConsumer != null)
            {
                _managedConsumer.OnTrackStateChanged();
            }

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

        bool IVideoMediaBindingSource.IsPublisherEnabled => IsPublisherEnabled;

        bool IVideoMediaBindingSource.IsPausedByServer => IsPausedByServer;

        Texture IVideoMediaBindingSource.CurrentValidTexture
        {
            get
            {
                if (_isDisposed || !IsPublisherEnabled || IsPausedByServer)
                {
                    return null;
                }

                return TryGetReadyTexture(pollProbe: false);
            }
        }

        bool IVideoMediaBindingSource.OwnsTexture(Texture texture) => IsOwnedTexture(texture);

        void IVideoMediaBindingSource.AttachConsumer(IManagedTrackConsumer consumer)
        {
            if (_isDisposed)
            {
                return;
            }

            // A managed participant binding takes over from any direct track target.
            ReleaseRenderTarget(releaseOwnership: true);
            _managedConsumer = consumer;
        }

        void IVideoMediaBindingSource.DetachConsumer(IManagedTrackConsumer consumer)
        {
            if (ReferenceEquals(_managedConsumer, consumer))
            {
                _managedConsumer = null;
            }
        }

        void IMediaTargetOwner.OnTargetOwnershipRevoked(object target)
        {
            if (ReferenceEquals(_targetImage, target) || ReferenceEquals(_targetUIToolkitImage, target))
            {
                ReleaseRenderTarget(releaseOwnership: false);
            }
        }

        private protected override void OnPublisherEnabledChanged(bool enabled)
        {
            if (_isDisposed)
            {
                return;
            }

            if (!enabled)
            {
                ClearOwnedTargetTexture();
                if (_frameReadinessProbe != null)
                {
                    _awaitingFreshFrame = true;
                    _staleTextureBeforeDisable = _track.Texture ?? _lastLiveTexture;
                    _frameReadinessProbe.Reset();
                }
            }
            else if (_awaitingFreshFrame && !IsPausedByServer && _frameReadinessProbe != null)
            {
                _frameReadinessProbe.BeginWaitingForFreshFrame();
            }

            _managedConsumer?.OnTrackStateChanged();
        }

        private protected override void OnServerPausedChanged(bool paused)
        {
            if (_isDisposed)
            {
                return;
            }

            if (_awaitingFreshFrame && _frameReadinessProbe != null)
            {
                if (paused)
                {
                    _frameReadinessProbe.Reset();
                }
                else if (IsPublisherEnabled)
                {
                    _frameReadinessProbe.BeginWaitingForFreshFrame();
                }
            }

            _managedConsumer?.OnTrackStateChanged();
        }

        private protected override void OnDisposing()
        {
#if STREAM_DEBUG_ENABLED
            UnityEngine.Debug.LogWarning("[Participant] Video track disposed.");
#endif
            _isDisposed = true;
            _track.OnVideoReceived -= OnTrackVideoReceived;

            var consumer = _managedConsumer;
            _managedConsumer = null;
            consumer?.OnTrackDisposing(this);

            ReleaseRenderTarget(releaseOwnership: true);
            _frameReadinessProbe?.Dispose();
            _frameReadinessProbe = null;
            _staleTextureBeforeDisable = null;
            _lastLiveTexture = null;

            base.OnDisposing();
        }

        //StreamTodo: remove
        internal RenderTexture TargetTexture => throw new NotSupportedException("This property is deprecated");

        private void OverrideManagedConsumerIfPresent()
        {
            if (_managedConsumer == null)
            {
                return;
            }

            var consumer = _managedConsumer;
            _managedConsumer = null;
            consumer.OnTrackOverriddenByDirectBinding(this);
        }

        private void OnTrackVideoReceived(Texture texture)
        {
            if (_isDisposed)
            {
                return;
            }

            _awaitingFreshFrame = false;
            _staleTextureBeforeDisable = null;
            _frameReadinessProbe?.Reset();

            if (texture != null)
            {
                _lastLiveTexture = texture;
            }

            _managedConsumer?.OnTrackStateChanged();
        }

        private Texture TryGetReadyTexture(bool pollProbe)
        {
            var texture = _track.Texture;
            if (texture == null)
            {
                return null;
            }

            if (_awaitingFreshFrame)
            {
                if (!ReferenceEquals(texture, _staleTextureBeforeDisable))
                {
                    _awaitingFreshFrame = false;
                    _staleTextureBeforeDisable = null;
                    _frameReadinessProbe?.Reset();
                }
                else if (pollProbe && _frameReadinessProbe != null && _frameReadinessProbe.PollHasFreshFrame())
                {
                    _awaitingFreshFrame = false;
                    _staleTextureBeforeDisable = null;
                }
                else
                {
                    return null;
                }
            }

            _lastLiveTexture = texture;
            return texture;
        }

        private void BindRenderTarget(object target, bool isRawImage)
        {
            ReleaseRenderTarget(releaseOwnership: true);
            MediaTargetOwnershipRegistry.Claim(target, this);

            if (isRawImage)
            {
                _targetImage = (RawImage)target;
            }
            else
            {
                _targetUIToolkitImage = (UnityEngine.UIElements.Image)target;
            }
        }

        private void ReleaseRenderTarget(bool releaseOwnership)
        {
            if (!ReferenceEquals(_targetImage, null))
            {
                var target = _targetImage;
                _targetImage = null;
                if (releaseOwnership)
                {
                    MediaTargetOwnershipRegistry.Release(target, this);
                }

                if (target != null && IsOwnedTexture(target.texture))
                {
                    VideoRenderTargetClearUtils.ClearRawImage(target);
                }
            }

            if (_targetUIToolkitImage != null)
            {
                var target = _targetUIToolkitImage;
                _targetUIToolkitImage = null;
                if (releaseOwnership)
                {
                    MediaTargetOwnershipRegistry.Release(target, this);
                }

                if (IsOwnedTexture(target.image))
                {
                    VideoRenderTargetClearUtils.ClearUiToolkitImage(target);
                }
            }
        }

        private void ClearOwnedTargetTexture()
        {
            if (_targetImage != null && IsOwnedTexture(_targetImage.texture))
            {
                VideoRenderTargetClearUtils.ClearRawImage(_targetImage);
            }

            if (_targetUIToolkitImage != null && IsOwnedTexture(_targetUIToolkitImage.image))
            {
                VideoRenderTargetClearUtils.ClearUiToolkitImage(_targetUIToolkitImage);
            }
        }

        private bool IsOwnedTexture(Texture imageTexture)
        {
            if (ReferenceEquals(imageTexture, null))
            {
                return false;
            }

            return ReferenceEquals(imageTexture, _track.Texture) ||
                   (!ReferenceEquals(_lastLiveTexture, null) && ReferenceEquals(imageTexture, _lastLiveTexture)) ||
                   (!ReferenceEquals(_staleTextureBeforeDisable, null) &&
                    ReferenceEquals(imageTexture, _staleTextureBeforeDisable));
        }

        private readonly VideoStreamTrack _track;

        private RawImage _targetImage;
        private UnityEngine.UIElements.Image _targetUIToolkitImage;
        private Texture _lastLiveTexture;
        private Texture _staleTextureBeforeDisable;
        private IRemoteVideoFrameReadinessProbe _frameReadinessProbe;
        private IManagedTrackConsumer _managedConsumer;
        private bool _awaitingFreshFrame;
        private bool _isDisposed;
    }
}
