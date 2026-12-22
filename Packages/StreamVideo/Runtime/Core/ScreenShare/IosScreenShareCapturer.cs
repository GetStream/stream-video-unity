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
            StreamVideoScreenShareStart(request.IncludeAudio ? 1 : 0);

            var waitedMs = 0;
            while (StreamVideoScreenShareGetStartState() == StartPending)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await Task.Yield();
                waitedMs += 16;
                if (waitedMs > 30000)
                {
                    StreamVideoScreenShareStop();
                    throw new TimeoutException("Timed out waiting for ReplayKit consent.");
                }
            }

            if (StreamVideoScreenShareGetStartState() != StartGranted)
            {
                StreamVideoScreenShareStop();
                throw new InvalidOperationException("ReplayKit screen share consent was denied or cancelled.");
            }

            _shareAudioActive = request.IncludeAudio && StreamVideoScreenShareIsAudioActive() != 0;
            _capturing = true;
        }

        public void Stop()
        {
            _capturing = false;
            _shareAudioActive = false;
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

            StreamVideoScreenShareGetSize(out var width, out var height);
            if (width <= 0 || height <= 0)
            {
                return;
            }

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
                if (StreamVideoScreenShareCopyFrame(handle.AddrOfPinnedObject(), _texture.width, _texture.height) != 0)
                {
                    _texture.LoadRawTextureData(_buffer);
                    _texture.Apply(false);
                }
            }
            finally
            {
                handle.Free();
            }
        }

        public void Dispose() => Stop();

        private const int StartPending = 0;
        private const int StartGranted = 1;

        private Texture2D _texture;
        private byte[] _buffer;
        private bool _capturing;
        private bool _shareAudioActive;

        [DllImport("__Internal")]
        private static extern void StreamVideoScreenShareStart(int includeAudio);

        [DllImport("__Internal")]
        private static extern void StreamVideoScreenShareStop();

        [DllImport("__Internal")]
        private static extern int StreamVideoScreenShareGetStartState();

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
