using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace StreamVideo.Core.ScreenShare
{
    /// <summary>
    /// Platform screen capture that produces a Unity <see cref="Texture"/> for the existing
    /// WebRTC <c>VideoStreamTrack</c>. Android, iOS, Windows, and macOS implement this same
    /// contract so publisher and call lifecycle stay platform-agnostic.
    /// </summary>
    internal interface IScreenShareCapturer : IDisposable
    {
        bool IsSupported { get; }

        bool IsCapturing { get; }

        Texture CaptureTexture { get; }

        /// <summary>
        /// True when <see cref="ScreenShareCaptureRequest.IncludeAudio"/> was requested and
        /// the backend started capturing share audio. False when audio was skipped.
        /// </summary>
        bool IsShareAudioActive { get; }

        /// <summary>
        /// Raised on the Unity main thread when the OS ends capture (system stop, permission
        /// revoke, ReplayKit stop). The session then unpublishes.
        /// </summary>
        event Action Stopped;

        Task StartAsync(ScreenShareCaptureRequest request, CancellationToken cancellationToken);

        void Stop();

        /// <summary>
        /// Copies the latest captured frame into <see cref="CaptureTexture"/>. Called from
        /// the session update loop. No-op when not capturing.
        /// </summary>
        void Update();
    }
}
