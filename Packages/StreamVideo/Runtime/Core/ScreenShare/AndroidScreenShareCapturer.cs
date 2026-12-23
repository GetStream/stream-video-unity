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
            var generation = ++_startGeneration;
            AndroidScreenShareBridge.ResetConsent();
            AndroidScreenShareBridge.LaunchConsent();

            var consentStarted = Time.realtimeSinceStartup;
            while (AndroidScreenShareBridge.ConsentState == AndroidScreenShareBridge.ConsentPending)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ThrowIfStartCancelled(generation);
                if (Time.realtimeSinceStartup - consentStarted > ConsentTimeoutSeconds)
                {
                    Stop();
                    throw new TimeoutException("Timed out waiting for screen share consent.");
                }

                await Task.Delay(ConsentPollMs, cancellationToken);
            }

            ThrowIfStartCancelled(generation);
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

            var serviceStarted = Time.realtimeSinceStartup;
            while (!AndroidScreenShareBridge.IsForegroundServiceRunning)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ThrowIfStartCancelled(generation);
                if (AndroidScreenShareBridge.HasForegroundServiceFailed)
                {
                    Stop();
                    throw new InvalidOperationException(
                        "Android screen share foreground service failed to start.");
                }

                if (Time.realtimeSinceStartup - serviceStarted > ServiceTimeoutSeconds)
                {
                    Stop();
                    throw new TimeoutException("Timed out waiting for the screen share foreground service.");
                }

                await Task.Delay(ConsentPollMs, cancellationToken);
            }

            ThrowIfStartCancelled(generation);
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

            ThrowIfStartCancelled(generation);
            AndroidScreenShareBridge.ClearConsent();
            _texture = ScreenShareTextureCopy.EnsureTexture(_texture, width, height);
            _shareAudioActive = request.IncludeAudio && AndroidScreenShareBridge.IsShareAudioActive;
            _maxFps = request.MaxFps > 0 ? request.MaxFps : ScreenShareCaptureSize.DefaultMaxFps;
            _lastCopiedFrameId = 0;
            _nextCopyTime = 0f;
            _capturing = true;
        }

        public void Stop()
        {
            _startGeneration++;
            _capturing = false;
            _shareAudioActive = false;
            AndroidScreenShareBridge.StopCapture();
            AndroidScreenShareBridge.StopForegroundService();
            AndroidScreenShareBridge.CancelConsent();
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

            if (_texture == null)
            {
                return;
            }

            var now = Time.realtimeSinceStartup;
            if (now < _nextCopyTime)
            {
                return;
            }

            var frameId = AndroidScreenShareBridge.LatestFrameId;
            if (frameId == _lastCopiedFrameId)
            {
                return;
            }

            if (AndroidScreenShareBridge.CopyLatestFrame(_texture))
            {
                _lastCopiedFrameId = AndroidScreenShareBridge.LatestFrameId;
                _nextCopyTime = now + (1f / _maxFps);
            }
        }

        public void Dispose() => Stop();

        private void ThrowIfStartCancelled(int generation)
        {
            if (generation != _startGeneration)
            {
                throw new OperationCanceledException();
            }
        }

        private const int ConsentPollMs = 50;
        private const float ConsentTimeoutSeconds = 60f;
        private const float ServiceTimeoutSeconds = 5f;

        private Texture2D _texture;
        private bool _capturing;
        private bool _shareAudioActive;
        private int _startGeneration;
        private int _maxFps = ScreenShareCaptureSize.DefaultMaxFps;
        private int _lastCopiedFrameId;
        private float _nextCopyTime;
    }
}
#endif
