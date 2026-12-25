using System;
using UnityEngine;

namespace StreamVideo.Core.StatefulModels.Tracks
{
    /// <summary>
    /// Audio track of a call participant (microphone or screen-share audio). The SDK creates and disposes tracks.
    /// </summary>
    public interface IStreamAudioTrack : IStreamTrack
    {
        /// <summary>
        /// Mutes this audio track locally without affecting other users.
        /// Currently only supported on Android.
        /// </summary>
        void MuteLocally();

        /// <summary>
        /// Unmutes this audio track locally.
        /// Currently only supported on Android.
        /// </summary>
        void UnmuteLocally();

        /// <summary>
        /// Checks if this audio track is locally muted.
        /// Currently only supported on Android.
        /// </summary>
        bool IsLocallyMuted();

        /// <summary>
        /// Binds this audio track to a Unity <see cref="AudioSource"/> and starts playback.
        /// </summary>
        /// <param name="audioSource">Audio source that plays this track. Must not be null.</param>
        /// <exception cref="ArgumentNullException"><paramref name="audioSource"/> is null.</exception>
        void SetAudioSourceTarget(AudioSource audioSource);
    }
}
