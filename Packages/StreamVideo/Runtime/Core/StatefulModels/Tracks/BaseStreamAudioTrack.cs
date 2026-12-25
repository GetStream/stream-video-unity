using System;
using Unity.WebRTC;
using UnityEngine;

namespace StreamVideo.Core.StatefulModels.Tracks
{
    /// <summary>
    /// Shared implementation for remote participant audio tracks (<see cref="StreamAudioTrack"/> and
    /// <see cref="StreamScreenShareAudioTrack"/>). Tracks are created and disposed by the SDK.
    /// </summary>
    public abstract class BaseStreamAudioTrack : BaseStreamTrack, IStreamAudioTrack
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

            TargetAudioSource = audioSource;
            TargetAudioSource.SetTrack(_track);
            TargetAudioSource.loop = true;
            TargetAudioSource.Play();
        }

        private readonly AudioStreamTrack _track;
    }
}
