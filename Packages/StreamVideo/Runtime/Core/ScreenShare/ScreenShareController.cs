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

        public bool IsStarting { get; private set; }

        public bool IsSharing { get; private set; }

        public int StartGeneration => _startGeneration;

        public bool IsShareAudioActive => _capturer.IsShareAudioActive;

        public Texture CaptureTexture => _capturer.CaptureTexture;

        public bool UsesNativeVideoSource => _capturer is INativeVideoScreenShareCapturer;

        public int CaptureWidth => (_capturer as INativeVideoScreenShareCapturer)?.CaptureWidth ?? 0;

        public int CaptureHeight => (_capturer as INativeVideoScreenShareCapturer)?.CaptureHeight ?? 0;

        public void BindNativeVideoSource(ulong sourceHandle)
            => (_capturer as INativeVideoScreenShareCapturer)?.BindNativeVideoSource(sourceHandle);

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

            if (IsStarting)
            {
                throw new InvalidOperationException("A screen share is already starting.");
            }

            if (!_capturer.IsSupported)
            {
                throw new NotSupportedException(
                    "Screen share is not supported on this platform.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            var generation = ++_startGeneration;
            IsStarting = true;
            ActiveRequest = request;
            try
            {
                await _capturer.StartAsync(request, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (generation != _startGeneration)
                {
                    if (!IsStarting && !IsSharing)
                    {
                        _capturer.Stop();
                    }

                    throw new OperationCanceledException();
                }
            }
            catch
            {
                if (generation == _startGeneration)
                {
                    _capturer.Stop();
                    ActiveRequest = null;
                    IsStarting = false;
                }

                throw;
            }

            IsStarting = false;
            IsSharing = true;
            if (request.IncludeAudio && !_capturer.IsShareAudioActive)
            {
                _logs?.Warning(
                    "Screen share video started. Share audio is not available on this platform, so the microphone track was left unchanged.");
            }
        }

        public void Stop()
        {
            _startGeneration++;
            IsStarting = false;
            IsSharing = false;
            ActiveRequest = null;
            BindNativeVideoSource(0);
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
            IsStarting = false;
            IsSharing = false;
            ActiveRequest = null;
            BindNativeVideoSource(0);
            CapturerStopped?.Invoke();
        }

        private readonly ILogs _logs;
        private readonly IScreenShareCapturer _capturer;
        private int _startGeneration;
    }
}
