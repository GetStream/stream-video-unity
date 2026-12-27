using System;
using StreamVideo.Core.StatefulModels.MediaBinding;
using Unity.WebRTC;
using UnityEngine;
using Object = UnityEngine.Object;

namespace StreamVideo.Core.StatefulModels.Tracks
{
    /// <summary>
    /// Shared implementation for remote participant audio tracks (<see cref="StreamAudioTrack"/> and
    /// <see cref="StreamScreenShareAudioTrack"/>). Tracks are created and disposed by the SDK.
    /// </summary>
    public abstract class BaseStreamAudioTrack : BaseStreamTrack, IStreamAudioTrack, IMediaTargetOwner
    {
        internal AudioSource TargetAudioSource;

        internal BaseStreamAudioTrack(AudioStreamTrack track)
            : base(track)
        {
            _track = track;
        }

        /// <summary>
        ///     Mutes this audio track locally without affecting other users.
        /// </summary>
        /// <remarks>
        ///     `MuteLocally` mutes this audio track on the local device only.
        ///     Other users in the call will not be affected. This is useful for temporarily
        ///     stopping playback of incoming audio without disconnecting the track.
        ///     This method is only available on Android platform.
        /// </remarks>
        /// <example>
        ///     <code lang="cs"><![CDATA[
        ///         audioStreamTrack.MuteLocally();
        ///     ]]></code>
        /// </example>
        /// <seealso cref="UnmuteLocally"/>
        /// <seealso cref="IsLocallyMuted"/>
        public void MuteLocally()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            _track.MuteLocally();
#else
            throw new NotSupportedException($"The {nameof(MuteLocally)} method is currently only supported on Android platform.");
#endif
        }

        /// <summary>
        ///     Unmutes this audio track locally.
        /// </summary>
        /// <remarks>
        ///     `UnmuteLocally` unmutes a previously muted audio track on the local device.
        ///     This method is only available on Android platform.
        /// </remarks>
        /// <example>
        ///     <code lang="cs"><![CDATA[
        ///         audioStreamTrack.UnmuteLocally();
        ///     ]]></code>
        /// </example>
        /// <seealso cref="MuteLocally"/>
        /// <seealso cref="IsLocallyMuted"/>
        public void UnmuteLocally()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            _track.UnmuteLocally();
#else
            throw new NotSupportedException($"The {nameof(UnmuteLocally)} method is currently only supported on Android platform.");
#endif
        }

        /// <summary>
        ///     Checks if this audio track is locally muted.
        /// </summary>
        /// <remarks>
        ///     `IsLocallyMuted` returns true if the track is currently muted on the local device.
        ///     This method is only available on Android platform.
        /// </remarks>
        /// <returns>True if the track is locally muted, false otherwise.</returns>
        /// <example>
        ///     <code lang="cs"><![CDATA[
        ///         if (audioStreamTrack.IsLocallyMuted())
        ///         {
        ///             Debug.Log("Track is muted locally");
        ///         }
        ///     ]]></code>
        /// </example>
        /// <seealso cref="MuteLocally"/>
        /// <seealso cref="UnmuteLocally"/>
        public bool IsLocallyMuted()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            return _track.IsLocallyMuted();
#else
            throw new NotSupportedException($"The {nameof(IsLocallyMuted)} method is currently only supported on Android platform.");
#endif
        }

        public void SetAudioSourceTarget(AudioSource audioSource)
        {
            if (audioSource == null)
            {
                throw new ArgumentNullException($"{nameof(audioSource)} cannot be null");
            }

            if (_isDisposed)
            {
                return;
            }

            OverrideManagedConsumerIfPresent();

            if (ReferenceEquals(TargetAudioSource, audioSource) &&
                MediaTargetOwnershipRegistry.IsOwner(audioSource, this))
            {
                return;
            }

            ReleaseAudioSource(releaseOwnership: true, stopPlayback: true);
            MediaTargetOwnershipRegistry.Claim(audioSource, this);
            BindAudioSourceInternal(audioSource);
        }

        internal void AttachManagedConsumer(IManagedTrackConsumer consumer, AudioSource audioSource)
        {
            if (_isDisposed || audioSource == null)
            {
                return;
            }

            if (ReferenceEquals(_managedConsumer, consumer) &&
                ReferenceEquals(TargetAudioSource, audioSource) &&
                TargetAudioSource != null)
            {
                return;
            }

            if (!ReferenceEquals(TargetAudioSource, null))
            {
                ReleaseAudioSource(releaseOwnership: _managedConsumer == null, stopPlayback: true);
            }

            _managedConsumer = consumer;
            BindAudioSourceInternal(audioSource);
        }

        internal void DetachManagedConsumer(IManagedTrackConsumer consumer, bool stopPlayback)
        {
            if (!ReferenceEquals(_managedConsumer, consumer))
            {
                return;
            }

            _managedConsumer = null;
            ReleaseAudioSource(releaseOwnership: false, stopPlayback: stopPlayback);
        }

        void IMediaTargetOwner.OnTargetOwnershipRevoked(object target)
        {
            if (ReferenceEquals(TargetAudioSource, target))
            {
                ReleaseAudioSource(releaseOwnership: false, stopPlayback: true);
            }
        }

        private protected override void OnDisposing()
        {
            _isDisposed = true;

            var consumer = _managedConsumer;
            _managedConsumer = null;
            if (consumer != null)
            {
                consumer.OnTrackDisposing(this);
                ReleaseAudioSource(releaseOwnership: false, stopPlayback: true);
            }
            else
            {
                ReleaseAudioSource(releaseOwnership: true, stopPlayback: true);
            }

            base.OnDisposing();
        }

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

        private void BindAudioSourceInternal(AudioSource audioSource)
        {
            // Destroy any retired WebRTC AudioCustomFilter on the target GameObject synchronously before SetTrack so
            // AudioStreamRenderer.AddFilter creates a fresh filter instead of attaching to a dying one.
            MediaTargetOwnershipRegistry.DestroyRetiredAudioFilterNow(audioSource.gameObject);

            // If this track previously detached a filter on another GameObject that is still pending end-of-frame
            // Destroy, destroy it now so AudioStreamRenderer sees _filter == null and attaches to the new target.
            if (_detachedAudioFilter != null)
            {
                var detached = _detachedAudioFilter;
                _detachedAudioFilter = null;
                Object.DestroyImmediate(detached);
            }

            TargetAudioSource = audioSource;
            _originalLoop = audioSource.loop;
            _hasSavedLoop = true;

            audioSource.SetTrack(_track);
            audioSource.loop = true;
            audioSource.Play();

            _ownedAudioFilter = FindAudioCustomFilter(audioSource.gameObject);
            MediaTargetOwnershipRegistry.AcquireAudioFilter(_ownedAudioFilter, this);
        }

        private void ReleaseAudioSource(bool releaseOwnership, bool stopPlayback)
        {
            var target = TargetAudioSource;
            var filter = _ownedAudioFilter;
            var hadSavedLoop = _hasSavedLoop;
            var originalLoop = _originalLoop;

            TargetAudioSource = null;
            _ownedAudioFilter = null;
            _hasSavedLoop = false;

            if (releaseOwnership && !ReferenceEquals(target, null))
            {
                MediaTargetOwnershipRegistry.Release(target, this);
            }

            if (filter != null && MediaTargetOwnershipRegistry.ReleaseAudioFilter(filter, this))
            {
                filter.enabled = false;
                MediaTargetOwnershipRegistry.RegisterRetiredAudioFilter(filter.gameObject, filter);

                if (Application.isPlaying)
                {
                    _detachedAudioFilter = filter;
                    Object.Destroy(filter);
                }
                else
                {
                    Object.DestroyImmediate(filter);
                }
            }

            if (target != null && target.clip == null)
            {
                if (stopPlayback)
                {
                    target.Stop();
                }

                if (hadSavedLoop)
                {
                    target.loop = originalLoop;
                }
            }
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
                if (behaviour != null &&
                    behaviour.GetType().FullName == AudioCustomFilterTypeName)
                {
                    return behaviour;
                }
            }

            return null;
        }

        private const string AudioCustomFilterTypeName = "Unity.WebRTC.AudioCustomFilter";

        private readonly AudioStreamTrack _track;

        private IManagedTrackConsumer _managedConsumer;
        private MonoBehaviour _ownedAudioFilter;
        private MonoBehaviour _detachedAudioFilter;
        private bool _originalLoop;
        private bool _hasSavedLoop;
        private bool _isDisposed;
    }
}
