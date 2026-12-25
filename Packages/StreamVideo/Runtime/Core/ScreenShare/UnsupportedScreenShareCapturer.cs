using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace StreamVideo.Core.ScreenShare
{
    /// <summary>
    /// Placeholder used on platforms whose capture backend is not shipped yet, and on Linux.
    /// Windows and macOS later replace this with a primary-display capturer that implements
    /// <see cref="IScreenShareCapturer"/>; call and publisher code stay unchanged.
    /// </summary>
    internal sealed class UnsupportedScreenShareCapturer : IScreenShareCapturer
    {
        public UnsupportedScreenShareCapturer(string reason)
        {
            _reason = reason ?? "Screen share is not supported on this platform.";
        }

        public bool IsSupported => false;

        public bool IsCapturing => false;

        public Texture CaptureTexture => null;

        public bool IsShareAudioActive => false;

        public event Action Stopped
        {
            add { }
            remove { }
        }

        public Task StartAsync(ScreenShareCaptureRequest request, CancellationToken cancellationToken)
        {
            _ = request;
            cancellationToken.ThrowIfCancellationRequested();
            throw new NotSupportedException(_reason);
        }

        public void Stop()
        {
        }

        public void Update()
        {
        }

        public void Dispose()
        {
        }

        private readonly string _reason;
    }
}
