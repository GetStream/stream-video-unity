#if UNITY_ANDROID && !UNITY_EDITOR
using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace StreamVideo.Core.ScreenShare
{
    internal sealed class AndroidScreenShareCapturer : IScreenShareCapturer
    {
        public bool IsSupported => true;

        public bool IsCapturing => _capturing;

        public Texture CaptureTexture => _texture;

        public bool IsShareAudioActive => _shareAudioActive;

        public event Action Stopped;

        public async Task StartAsync(ScreenShareCaptureRequest request, CancellationToken cancellationToken)
        {
            if (request == null)
            {
                throw new ArgumentNullException(nameof(request));
            }

            if (_capturing)
            {
                return;
            }

            cancellationToken.ThrowIfCancellationRequested();
            AndroidScreenShareBridge.ResetConsent();
            AndroidScreenShareBridge.LaunchConsent();

            while (AndroidScreenShareBridge.ConsentState == AndroidScreenShareBridge.ConsentPending)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await Task.Yield();
            }

            if (AndroidScreenShareBridge.ConsentState != AndroidScreenShareBridge.ConsentGranted)
            {
                AndroidScreenShareBridge.ClearConsent();
                throw new InvalidOperationException("Screen share consent was denied or cancelled.");
            }

            cancellationToken.ThrowIfCancellationRequested();

            if (!AndroidScreenShareBridge.StartForegroundService())
            {
                AndroidScreenShareBridge.ClearConsent();
                throw new InvalidOperationException("Android could not start the screen share foreground service.");
            }

            var waitedMs = 0;
            while (!AndroidScreenShareBridge.IsForegroundServiceRunning)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (AndroidScreenShareBridge.HasForegroundServiceFailed)
                {
                    Stop();
                    throw new InvalidOperationException(
                        "Android screen share foreground service failed to start.");
                }

                await Task.Yield();
                waitedMs += 16;
                if (waitedMs > 5000)
                {
                    Stop();
                    throw new TimeoutException("Timed out waiting for the screen share foreground service.");
                }
            }

            ScreenShareCaptureSize.Fit(
                AndroidScreenShareBridge.DisplayWidth,
                AndroidScreenShareBridge.DisplayHeight,
                request.MaxWidth,
                request.MaxHeight,
                out var width,
                out var height);

            if (!AndroidScreenShareBridge.StartCapture(width, height, request.MaxFps, request.IncludeAudio))
            {
                Stop();
                throw new InvalidOperationException("Android MediaProjection capture failed to start.");
            }

            AndroidScreenShareBridge.ClearConsent();
            _texture = ScreenShareTextureCopy.EnsureTexture(_texture, width, height);
            _shareAudioActive = request.IncludeAudio && AndroidScreenShareBridge.IsShareAudioActive;
            _capturing = true;
        }

        public void Stop()
        {
            _capturing = false;
            _shareAudioActive = false;
            AndroidScreenShareBridge.StopCapture();
            AndroidScreenShareBridge.StopForegroundService();
            AndroidScreenShareBridge.ClearConsent();
            ScreenShareTextureCopy.DestroyTexture(ref _texture);
        }

        public void Update()
        {
            if (!_capturing)
            {
                return;
            }

            if (AndroidScreenShareBridge.ConsumeStopRequested() || !AndroidScreenShareBridge.IsCapturing)
            {
                Stop();
                Stopped?.Invoke();
                return;
            }

            if (_texture != null)
            {
                AndroidScreenShareBridge.CopyLatestFrame(_texture);
            }
        }

        public void Dispose() => Stop();

        private Texture2D _texture;
        private bool _capturing;
        private bool _shareAudioActive;
    }
}
#endif
