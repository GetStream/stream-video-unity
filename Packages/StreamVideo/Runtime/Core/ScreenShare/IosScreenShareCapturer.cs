#if UNITY_IOS && !UNITY_EDITOR
using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace StreamVideo.Core.ScreenShare
{
    internal sealed class IosScreenShareCapturer : IScreenShareCapturer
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
            _request = request;
            StreamVideoScreenShareStart(request.IncludeAudio ? 1 : 0);

            var started = Time.realtimeSinceStartup;
            while (StreamVideoScreenShareGetStartState() == StartPending)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (generation != _startGeneration)
                {
                    throw new OperationCanceledException();
                }

                if (Time.realtimeSinceStartup - started > ConsentTimeoutSeconds)
                {
                    StreamVideoScreenShareStop();
                    throw new TimeoutException("Timed out waiting for ReplayKit consent.");
                }

                await Task.Delay(ConsentPollMs, cancellationToken);
            }

            if (generation != _startGeneration)
            {
                StreamVideoScreenShareStop();
                throw new OperationCanceledException();
            }

            if (StreamVideoScreenShareGetStartState() != StartGranted)
            {
                var errorCode = StreamVideoScreenShareGetLastErrorCode();
                StreamVideoScreenShareStop();
                throw new InvalidOperationException(FormatStartFailureMessage(errorCode));
            }

            _shareAudioActive = request.IncludeAudio && StreamVideoScreenShareIsAudioActive() != 0;
            _maxFps = request.MaxFps > 0 ? request.MaxFps : ScreenShareCaptureSize.DefaultMaxFps;
            _nextCopyTime = 0f;
            _capturing = true;
        }

        public void Stop()
        {
            _startGeneration++;
            _capturing = false;
            _shareAudioActive = false;
            _request = null;
            StreamVideoScreenShareStop();
            ScreenShareTextureCopy.DestroyTexture(ref _texture);
        }

        public void Update()
        {
            if (!_capturing)
            {
                return;
            }

            if (StreamVideoScreenShareIsCapturing() == 0)
            {
                Stop();
                Stopped?.Invoke();
                return;
            }

            var now = Time.realtimeSinceStartup;
            if (now < _nextCopyTime)
            {
                return;
            }

            StreamVideoScreenShareGetSize(out var nativeWidth, out var nativeHeight);
            if (nativeWidth <= 0 || nativeHeight <= 0)
            {
                return;
            }

            var maxWidth = _request != null ? _request.MaxWidth : ScreenShareCaptureSize.DefaultMaxWidth;
            var maxHeight = _request != null ? _request.MaxHeight : ScreenShareCaptureSize.DefaultMaxHeight;
            ScreenShareCaptureSize.Fit(nativeWidth, nativeHeight, maxWidth, maxHeight, out var width, out var height);

            _texture = ScreenShareTextureCopy.EnsureTexture(_texture, width, height);
            if (_texture == null)
            {
                return;
            }

            var expected = _texture.width * _texture.height * 4;
            if (_buffer == null || _buffer.Length != expected)
            {
                _buffer = new byte[expected];
            }

            var handle = GCHandle.Alloc(_buffer, GCHandleType.Pinned);
            try
            {
                if (StreamVideoScreenShareCopyFrame(handle.AddrOfPinnedObject(), _texture.width, _texture.height) != 0
                    && ScreenShareTextureCopy.LoadTopDownRgba(_texture, _buffer, ref _uploadScratch))
                {
                    _nextCopyTime = now + (1f / _maxFps);
                }
            }
            finally
            {
                handle.Free();
            }
        }

        public void Dispose() => Stop();

        private static string FormatStartFailureMessage(int errorCode)
        {
            switch (errorCode)
            {
                case -5801:
                case 0:
                    return "ReplayKit screen share consent was denied or cancelled.";
                case -5802:
                    return "ReplayKit screen sharing is disabled on this device.";
                case -5811:
                    return "ReplayKit screen sharing cannot start during an active phone call.";
                case -5813:
                    return "ReplayKit screen sharing cannot start while CarPlay is active.";
                case -5830:
                    return "ReplayKit screen share failed to start because a previous capture session is still active (-5830).";
                case -1:
                    return "ReplayKit screen sharing is currently unavailable on this device.";
                case -2:
                    return "ReplayKit screen sharing can only start while the app is active in the foreground.";
                default:
                    return "ReplayKit screen share failed to start (error " + errorCode + ").";
            }
        }

        private const int StartPending = 0;
        private const int StartGranted = 1;
        private const int ConsentPollMs = 50;
        private const float ConsentTimeoutSeconds = 30f;

        private Texture2D _texture;
        private byte[] _buffer;
        private byte[] _uploadScratch;
        private bool _capturing;
        private bool _shareAudioActive;
        private int _startGeneration;
        private int _maxFps = ScreenShareCaptureSize.DefaultMaxFps;
        private float _nextCopyTime;
        private ScreenShareCaptureRequest _request;

        [DllImport("__Internal")]
        private static extern void StreamVideoScreenShareStart(int includeAudio);

        [DllImport("__Internal")]
        private static extern void StreamVideoScreenShareStop();

        [DllImport("__Internal")]
        private static extern int StreamVideoScreenShareGetStartState();

        [DllImport("__Internal")]
        private static extern int StreamVideoScreenShareGetLastErrorCode();

        [DllImport("__Internal")]
        private static extern int StreamVideoScreenShareIsCapturing();

        [DllImport("__Internal")]
        private static extern int StreamVideoScreenShareIsAudioActive();

        [DllImport("__Internal")]
        private static extern void StreamVideoScreenShareGetSize(out int width, out int height);

        [DllImport("__Internal")]
        private static extern int StreamVideoScreenShareCopyFrame(IntPtr dest, int width, int height);
    }
}
#endif
