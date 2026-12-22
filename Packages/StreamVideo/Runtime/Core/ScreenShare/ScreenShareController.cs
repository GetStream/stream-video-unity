using System;
using System.Threading;
using System.Threading.Tasks;
using StreamVideo.Libs.Logs;
using UnityEngine;

namespace StreamVideo.Core.ScreenShare
{
    /// <summary>
    /// Owns one platform capturer for the life of a call. Publisher code consumes
    /// <see cref="CaptureTexture"/> and does not know which backend produced it.
    /// </summary>
    internal sealed class ScreenShareController : IDisposable
    {
        public ScreenShareController(ILogs logs, IScreenShareCapturer capturer)
        {
            _logs = logs;
            _capturer = capturer ?? new UnsupportedScreenShareCapturer("Screen share is not supported on this platform.");
            _capturer.Stopped += OnCapturerStopped;
        }

        public bool IsSupported => _capturer.IsSupported;

        public bool IsSharing { get; private set; }

        public bool IsShareAudioActive => _capturer.IsShareAudioActive;

        public Texture CaptureTexture => _capturer.CaptureTexture;

        public ScreenShareCaptureRequest ActiveRequest { get; private set; }

        public event Action CapturerStopped;

        public async Task StartAsync(ScreenShareCaptureRequest request, CancellationToken cancellationToken)
        {
            if (request == null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            if (IsSharing)
            {
                return;
            }

            if (!_capturer.IsSupported)
            {
                throw new NotSupportedException(
                    "Screen share is not supported on this platform.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            ActiveRequest = request;
            try
            {
                await _capturer.StartAsync(request, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
            }
            catch
            {
                _capturer.Stop();
                ActiveRequest = null;
                throw;
            }

            IsSharing = true;
            if (request.IncludeAudio && !_capturer.IsShareAudioActive)
            {
                _logs?.Warning(
                    "Screen share video started. Share audio is not available on this platform, so the microphone track was left unchanged.");
            }
        }

        public void Stop()
        {
            IsSharing = false;
            ActiveRequest = null;
            _capturer.Stop();
        }

        public void Update()
        {
            if (!IsSharing)
            {
                return;
            }

            _capturer.Update();
        }

        public void Dispose()
        {
            _capturer.Stopped -= OnCapturerStopped;
            Stop();
            _capturer.Dispose();
        }

        private void OnCapturerStopped()
        {
            IsSharing = false;
            ActiveRequest = null;
            CapturerStopped?.Invoke();
        }

        private readonly ILogs _logs;
        private readonly IScreenShareCapturer _capturer;
    }
}
