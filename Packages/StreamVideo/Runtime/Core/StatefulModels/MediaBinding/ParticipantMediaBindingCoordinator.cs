using System;
using StreamVideo.Core.StatefulModels.Tracks;
using UnityEngine;
using UnityEngine.UI;
using UiImage = UnityEngine.UIElements.Image;

namespace StreamVideo.Core.StatefulModels.MediaBinding
{
    internal sealed class NoOpDisposable : IDisposable
    {
        internal static readonly NoOpDisposable Instance = new NoOpDisposable();

        private NoOpDisposable()
        {
        }

        public void Dispose()
        {
        }
    }

    internal sealed class ParticipantMediaBindingCoordinator
    {
        internal IDisposable BindVideo(RawImage target, IVideoMediaBindingSource currentSource)
            => _cameraSlot.Bind(target, () => new RawImageVideoTargetAdapter(target), currentSource);

        internal IDisposable BindVideo(UiImage target, IVideoMediaBindingSource currentSource)
            => _cameraSlot.Bind(target, () => new UiToolkitImageVideoTargetAdapter(target), currentSource);

        internal IDisposable BindScreenShare(RawImage target, IVideoMediaBindingSource currentSource)
            => _screenShareSlot.Bind(target, () => new RawImageVideoTargetAdapter(target), currentSource);

        internal IDisposable BindScreenShare(UiImage target, IVideoMediaBindingSource currentSource)
            => _screenShareSlot.Bind(target, () => new UiToolkitImageVideoTargetAdapter(target), currentSource);

        internal IDisposable BindAudio(AudioSource target, BaseStreamAudioTrack currentTrack, bool isLocalParticipant)
        {
            if (isLocalParticipant)
            {
                return NoOpDisposable.Instance;
            }

            return _audioSlot.Bind(target, currentTrack);
        }

        internal void OnVideoSourceReplaced(IVideoMediaBindingSource newSource)
            => _cameraSlot.ReplaceSource(newSource);

        internal void OnScreenShareSourceReplaced(IVideoMediaBindingSource newSource)
            => _screenShareSlot.ReplaceSource(newSource);

        internal void OnAudioTrackReplaced(BaseStreamAudioTrack newTrack)
            => _audioSlot.ReplaceTrack(newTrack);

        internal void OnVideoStateChanged()
            => _cameraSlot.OnSourceStateChanged();

        internal void OnScreenShareStateChanged()
            => _screenShareSlot.OnSourceStateChanged();

        internal void Update()
        {
            _cameraSlot.Update();
            _screenShareSlot.Update();
            _audioSlot.Update();
        }

        internal void ReleaseAll()
        {
            _cameraSlot.ReleaseAll();
            _screenShareSlot.ReleaseAll();
            _audioSlot.ReleaseAll();
        }

        private readonly VideoBindingSlot _cameraSlot = new VideoBindingSlot();
        private readonly VideoBindingSlot _screenShareSlot = new VideoBindingSlot();
        private readonly AudioBindingSlot _audioSlot = new AudioBindingSlot();

        private sealed class SlotBindingHandle : IDisposable
        {
            internal SlotBindingHandle(Action<long> onDispose, long generation)
            {
                _onDispose = onDispose;
                _generation = generation;
            }

            public void Dispose()
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                _onDispose(_generation);
            }

            private readonly Action<long> _onDispose;
            private readonly long _generation;
            private bool _disposed;
        }

        private sealed class VideoBindingSlot : IMediaTargetOwner, IManagedTrackConsumer
        {
            internal IDisposable Bind(
                object targetKey,
                Func<IVideoRenderTargetAdapter> adapterFactory,
                IVideoMediaBindingSource source)
            {
                // Rebinding the same participant, media kind, and target: supersede older handle without flicker.
                if (_adapter != null &&
                    ReferenceEquals(_adapter.TargetKey, targetKey) &&
                    _adapter.IsAlive &&
                    MediaTargetOwnershipRegistry.IsOwner(targetKey, this))
                {
                    _generation++;
                    if (!ReferenceEquals(_source, source))
                    {
                        ReplaceSource(source);
                    }
                    else
                    {
                        Sync(isInitialBind: false);
                    }

                    return new SlotBindingHandle(DisposeGeneration, _generation);
                }

                // Release any previous target held by this slot before claiming the new target.
                ReleaseCurrentBinding(releaseOwnership: true);

                _generation++;
                MediaTargetOwnershipRegistry.Claim(targetKey, this);

                // Construct adapter AFTER Claim so any prior owner's SDK video texture has already been cleared
                // (or its app fallback restored), ensuring we never capture another participant's video as fallback.
                _adapter = adapterFactory();
                _source = source;
                _hasDisplayedLiveFrame = false;
                _source?.AttachConsumer(this);

                Sync(isInitialBind: true);
                return new SlotBindingHandle(DisposeGeneration, _generation);
            }

            internal void ReplaceSource(IVideoMediaBindingSource newSource)
            {
                if (_adapter == null)
                {
                    return;
                }

                if (!_adapter.IsAlive)
                {
                    ReleaseCurrentBinding(releaseOwnership: true);
                    return;
                }

                if (ReferenceEquals(_source, newSource))
                {
                    Sync(isInitialBind: false);
                    return;
                }

                var previousSource = _source;
                previousSource?.DetachConsumer(this);

                _source = newSource;
                _hasDisplayedLiveFrame = false;
                _source?.AttachConsumer(this);

                if (TryGetLiveTexture(_source, out var liveTexture))
                {
                    _hasDisplayedLiveFrame = true;
                    _adapter.ApplyLiveTexture(liveTexture);
                    return;
                }

                if (_adapter.IsShowingLiveVideo)
                {
                    _adapter.ApplyEmptyState(
                        isInitialBind: false,
                        previousSource != null ? (Func<Texture, bool>)previousSource.OwnsTexture : null);
                }
            }

            internal void OnSourceStateChanged()
            {
                if (_adapter == null)
                {
                    return;
                }

                if (!_adapter.IsAlive)
                {
                    ReleaseCurrentBinding(releaseOwnership: true);
                    return;
                }

                Sync(isInitialBind: false);
            }

            internal void Update()
            {
                if (_adapter == null)
                {
                    return;
                }

                if (!_adapter.IsAlive)
                {
                    ReleaseCurrentBinding(releaseOwnership: true);
                    return;
                }

                Sync(isInitialBind: false);
            }

            internal void ReleaseAll()
            {
                _generation++;
                ReleaseCurrentBinding(releaseOwnership: true);
            }

            void IMediaTargetOwner.OnTargetOwnershipRevoked(object target)
            {
                if (_adapter == null || !ReferenceEquals(_adapter.TargetKey, target))
                {
                    return;
                }

                _generation++;
                ReleaseCurrentBinding(releaseOwnership: false);
            }

            void IManagedTrackConsumer.OnTrackStateChanged() => OnSourceStateChanged();

            void IManagedTrackConsumer.OnTrackOverriddenByDirectBinding(BaseStreamTrack track)
            {
                if (!ReferenceEquals(_source, track))
                {
                    return;
                }

                // Direct track-level binding explicitly overrides and cancels this managed binding.
                _generation++;
                ReleaseCurrentBinding(releaseOwnership: true);
            }

            void IManagedTrackConsumer.OnTrackDisposing(BaseStreamTrack track)
            {
                if (!ReferenceEquals(_source, track))
                {
                    return;
                }

                var previousSource = _source;
                previousSource.DetachConsumer(this);
                _source = null;
                _hasDisplayedLiveFrame = false;

                if (_adapter == null)
                {
                    return;
                }

                if (!_adapter.IsAlive)
                {
                    ReleaseCurrentBinding(releaseOwnership: true);
                    return;
                }

                if (_adapter.IsShowingLiveVideo)
                {
                    _adapter.ApplyEmptyState(isInitialBind: false, previousSource.OwnsTexture);
                }
            }

            private void DisposeGeneration(long generation)
            {
                if (generation != _generation)
                {
                    return;
                }

                _generation++;
                ReleaseCurrentBinding(releaseOwnership: true);
            }

            private void ReleaseCurrentBinding(bool releaseOwnership)
            {
                var adapter = _adapter;
                var source = _source;

                _adapter = null;
                _source = null;
                _hasDisplayedLiveFrame = false;

                source?.DetachConsumer(this);

                if (adapter != null)
                {
                    if (releaseOwnership)
                    {
                        MediaTargetOwnershipRegistry.Release(adapter.TargetKey, this);
                    }

                    adapter.ApplyEmptyState(
                        isInitialBind: false,
                        source != null ? (Func<Texture, bool>)source.OwnsTexture : null);
                }
            }

            private void Sync(bool isInitialBind)
            {
                if (_adapter == null)
                {
                    return;
                }

                if (_source == null || !_source.IsPublisherEnabled)
                {
                    // Publisher-off has precedence over server pause.
                    _hasDisplayedLiveFrame = false;
                    if (isInitialBind || _adapter.IsShowingLiveVideo)
                    {
                        _adapter.ApplyEmptyState(
                            isInitialBind,
                            _source != null ? (Func<Texture, bool>)_source.OwnsTexture : null);
                    }

                    return;
                }

                if (_source.IsPausedByServer)
                {
                    // Hold the last valid rendered frame if one is displayed; otherwise remain empty/fallback.
                    if (!_hasDisplayedLiveFrame && isInitialBind)
                    {
                        _adapter.ApplyEmptyState(isInitialBind: true, _source.OwnsTexture);
                    }

                    return;
                }

                var texture = _source.CurrentValidTexture;
                if (texture != null)
                {
                    _hasDisplayedLiveFrame = true;
                    _adapter.ApplyLiveTexture(texture);
                    return;
                }

                _hasDisplayedLiveFrame = false;
                if (isInitialBind || _adapter.IsShowingLiveVideo)
                {
                    _adapter.ApplyEmptyState(isInitialBind, _source.OwnsTexture);
                }
            }

            private static bool TryGetLiveTexture(IVideoMediaBindingSource source, out Texture texture)
            {
                if (source != null && source.IsPublisherEnabled && !source.IsPausedByServer)
                {
                    texture = source.CurrentValidTexture;
                    return texture != null;
                }

                texture = null;
                return false;
            }

            private IVideoRenderTargetAdapter _adapter;
            private IVideoMediaBindingSource _source;
            private bool _hasDisplayedLiveFrame;
            private long _generation;
        }

        private sealed class AudioBindingSlot : IMediaTargetOwner, IManagedTrackConsumer
        {
            internal IDisposable Bind(AudioSource target, BaseStreamAudioTrack track)
            {
                // Rebinding the same participant and AudioSource: supersede older handle without restarting playback.
                if (!ReferenceEquals(_target, null) &&
                    ReferenceEquals(_target, target) &&
                    _target != null &&
                    MediaTargetOwnershipRegistry.IsOwner(target, this))
                {
                    _generation++;
                    if (!ReferenceEquals(_track, track))
                    {
                        ReplaceTrack(track);
                    }

                    return new SlotBindingHandle(DisposeGeneration, _generation);
                }

                ReleaseCurrentBinding(releaseOwnership: true);

                _generation++;
                MediaTargetOwnershipRegistry.Claim(target, this);

                _target = target;
                _track = track;
                _track?.AttachManagedConsumer(this, _target);

                return new SlotBindingHandle(DisposeGeneration, _generation);
            }

            internal void ReplaceTrack(BaseStreamAudioTrack newTrack)
            {
                if (ReferenceEquals(_target, null))
                {
                    return;
                }

                if (_target == null)
                {
                    ReleaseCurrentBinding(releaseOwnership: true);
                    return;
                }

                if (ReferenceEquals(_track, newTrack))
                {
                    return;
                }

                var previousTrack = _track;
                _track = newTrack;

                previousTrack?.DetachManagedConsumer(this, stopPlayback: newTrack == null);
                _track?.AttachManagedConsumer(this, _target);
            }

            internal void Update()
            {
                if (!ReferenceEquals(_target, null) && _target == null)
                {
                    ReleaseCurrentBinding(releaseOwnership: true);
                }
            }

            internal void ReleaseAll()
            {
                _generation++;
                ReleaseCurrentBinding(releaseOwnership: true);
            }

            void IMediaTargetOwner.OnTargetOwnershipRevoked(object target)
            {
                if (!ReferenceEquals(_target, target))
                {
                    return;
                }

                _generation++;
                ReleaseCurrentBinding(releaseOwnership: false);
            }

            void IManagedTrackConsumer.OnTrackStateChanged()
            {
            }

            void IManagedTrackConsumer.OnTrackOverriddenByDirectBinding(BaseStreamTrack track)
            {
                if (!ReferenceEquals(_track, track))
                {
                    return;
                }

                _generation++;
                ReleaseCurrentBinding(releaseOwnership: true);
            }

            void IManagedTrackConsumer.OnTrackDisposing(BaseStreamTrack track)
            {
                if (!ReferenceEquals(_track, track))
                {
                    return;
                }

                var previousTrack = _track;
                _track = null;
                previousTrack.DetachManagedConsumer(this, stopPlayback: true);

                if (!ReferenceEquals(_target, null) && _target == null)
                {
                    ReleaseCurrentBinding(releaseOwnership: true);
                }
            }

            private void DisposeGeneration(long generation)
            {
                if (generation != _generation)
                {
                    return;
                }

                _generation++;
                ReleaseCurrentBinding(releaseOwnership: true);
            }

            private void ReleaseCurrentBinding(bool releaseOwnership)
            {
                var target = _target;
                var track = _track;

                _target = null;
                _track = null;

                track?.DetachManagedConsumer(this, stopPlayback: true);

                if (!ReferenceEquals(target, null) && releaseOwnership)
                {
                    MediaTargetOwnershipRegistry.Release(target, this);
                }
            }

            private AudioSource _target;
            private BaseStreamAudioTrack _track;
            private long _generation;
        }
    }
}
