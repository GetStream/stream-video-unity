using System;
using StreamVideo.Libs.Logs;
using UnityEngine;
#if UNITY_ANDROID && !UNITY_EDITOR
using UnityEngine.Rendering;
#endif
using Object = UnityEngine.Object;

namespace StreamVideo.Core.BackgroundFilters
{
    /// <summary>
    /// Android ML Kit selfie segmenter. Async process, last-mask reuse, downscaled input via AsyncGPUReadback.
    /// GPU readback is pipelined with ML Kit: a new camera frame is read while the previous
    /// <c>processAsync</c> is in flight, then submitted as soon as the segmenter is free.
    /// Does not block <c>OnUpdate</c> and does not ReadPixels the publish texture.
    /// Input is scaled so the short side is <see cref="MinMaskInputSize"/> (ML Kit's 256px floor) while
    /// keeping the camera aspect. The downscaled buffer is rotated upright for ML Kit, then the mask
    /// is rotated back so compositor UVs match <c>WebCamTexture</c> space.
    /// Vulkan AsyncGPUReadback is Y-flipped once into the GLES/Bitmap y-down layout and the mask is
    /// flipped back before upload; GLES is not flipped.
    /// <see cref="TryCreate"/> only checks the ML Kit classpath. <c>Segmentation.getClient</c>
    /// runs on the first <see cref="Resume"/> / <see cref="RequestSegmentation"/>.
    /// <see cref="Dispose"/> is non-blocking: an in-flight Java <c>process</c> releases its own resources
    /// when it finishes.
    /// </summary>
    internal sealed class AndroidMlKitPersonSegmenter : IPersonSegmenter
    {
        public const int MinMaskInputSize = 256;

        /// <summary>
        /// Returns a deferred segmenter when ML Kit is on the classpath. Does not call
        /// <c>Segmentation.getClient</c>.
        /// </summary>
        public static bool TryCreate(ILogs logs, out AndroidMlKitPersonSegmenter segmenter)
        {
            segmenter = null;
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!IsMlKitOnClasspath(logs))
            {
                return false;
            }

            segmenter = new AndroidMlKitPersonSegmenter(logs);
            return true;
#else
            return false;
#endif
        }

        public bool IsSupported => _isSupported;

        public bool HasMask => _maskTexture != null && _hasMask;

        public Texture MaskTexture => _maskTexture;

        public void RequestSegmentation(Texture source)
        {
            if (_disposed || _paused || source == null || _readbackInFlight || !EnsureCreated())
            {
                return;
            }

#if UNITY_ANDROID && !UNITY_EDITOR
            if (_native == null)
            {
                return;
            }

            // Pipeline GPU readback with ML Kit so mask latency is max(readback, process), not the sum.
            EnsureDownscaleRt(source);
            if (_downscaleRt == null)
            {
                return;
            }

            Graphics.Blit(source, _downscaleRt);
#if STREAM_DEBUG_ENABLED && STREAM_LOG_BG_FILTER
            _lastSource = source;
#endif
            _lastSourceRotation = GetSourceRotationDegrees(source);
#if STREAM_DEBUG_ENABLED && STREAM_LOG_BG_FILTER
            LogSubmitOrientation(source);
#endif

            if (SystemInfo.supportsAsyncGPUReadback)
            {
                _readbackInFlight = true;
                if (_readbackCallback == null)
                {
                    _readbackCallback = CreateReadbackCallback();
                }

#if STREAM_DEBUG_ENABLED && STREAM_LOG_BG_FILTER
                _latency.OnReadbackRequested();
#endif
                try
                {
                    AsyncGPUReadback.Request(_downscaleRt, 0, TextureFormat.RGBA32, _readbackCallback);
                }
                catch (Exception e)
                {
                    _readbackInFlight = false;
                    _logs?.Warning("Background filter: mask input readback request failed: " + e.Message);
                }

                return;
            }

            // Last-resort: downscaled input only (never the publish RT).
            ReadbackSynchronouslyAndProcess();
#endif
        }

        public void Pause()
        {
            _paused = true;
            // Suspended GPU readbacks may never callback; do not block Resume.
            _readbackInFlight = false;
#if UNITY_ANDROID && !UNITY_EDITOR
            // A late callback from before the pause must not upload or clear a newer request's flag.
            _readbackCallback = null;
            _hasPendingRgba = false;
#if STREAM_DEBUG_ENABLED && STREAM_LOG_BG_FILTER
            _latency.Reset();
#endif
#endif
        }

        public void Resume()
        {
            if (_disposed || !EnsureCreated())
            {
                return;
            }

            _paused = false;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _paused = true;
#if STREAM_DEBUG_ENABLED
            CameraOrientationDebug.Flush(_logs);
#endif

#if UNITY_ANDROID && !UNITY_EDITOR
#if STREAM_DEBUG_ENABLED && STREAM_LOG_BG_FILTER
            _lastSource = null;
#endif
            DestroyNative();
#endif
            ReleaseResources();
        }

        public void ReleaseResources()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            _hasPendingRgba = false;
            _pendingRgba = null;
            _uprightRgba = null;
            _rgbaSbytes = null;
            DestroyTexture(ref _syncReadbackTexture);
#endif
            _hasMask = false;
            DestroyTexture(ref _maskTexture);
            ReleaseDownscaleRt();
        }

        public void PumpPendingMask()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (_disposed || _native == null || _paused)
            {
                return;
            }

            var width = _native.Call<int>("getMaskWidth");
            var height = _native.Call<int>("getMaskHeight");
            var rotation = _native.Call<int>("getMaskRotation");
            var maskBytes = _native.Call<sbyte[]>("takeMaskIfNew");
            if (maskBytes != null && width > 0 && height > 0)
            {
                var packed = ToByteArray(maskBytes);
                var webcamMask = PersonMaskOrientation.ToReadbackLayout(packed, width, height, rotation,
                    _submittedYFlipped, out var webcamWidth, out var webcamHeight);
                UploadMask(webcamMask, webcamWidth, webcamHeight);
#if STREAM_DEBUG_ENABLED && STREAM_LOG_BG_FILTER
                _latency.OnMaskUploaded(_native.Call<bool>("isBusy"));
#endif
            }

            TrySubmitPending();
#endif
        }

        private const string JavaClass = "io.getstream.unitybackgroundfilters.UnityMlKitPersonSegmenter";

        private readonly ILogs _logs;
        private bool _disposed;
        private bool _paused;
        private bool _hasMask;
        private bool _isSupported = true;
        private bool _readbackInFlight;
        private Texture2D _maskTexture;
        private RenderTexture _downscaleRt;
        private int _lastSourceRotation;
#if UNITY_ANDROID && !UNITY_EDITOR
#if STREAM_DEBUG_ENABLED && STREAM_LOG_BG_FILTER
        private Texture _lastSource;
#endif
        private bool _createAttempted;
        private AndroidJavaObject _native;
        private Action<AsyncGPUReadbackRequest> _readbackCallback;
        private Texture2D _syncReadbackTexture;
        private sbyte[] _rgbaSbytes;
        private byte[] _pendingRgba;
        private byte[] _uprightRgba;
        private int _pendingWidth;
        private int _pendingHeight;
        private int _pendingRotation;
        private bool _pendingYFlipped;
        private bool _hasPendingRgba;
        private bool _submittedYFlipped;
#if STREAM_DEBUG_ENABLED && STREAM_LOG_BG_FILTER
        private readonly MaskLatencyStats _latency = new MaskLatencyStats();
#endif
#endif

        private AndroidMlKitPersonSegmenter(ILogs logs)
        {
            _logs = logs;
        }

        private bool EnsureCreated()
        {
            if (_disposed)
            {
                return false;
            }

#if UNITY_ANDROID && !UNITY_EDITOR
            if (_native != null)
            {
                return true;
            }

            if (_createAttempted)
            {
                return false;
            }

            _createAttempted = true;
            try
            {
                _native = CreateNative();
                if (_native == null)
                {
                    FailCreate("Background filter: ML Kit is not available on this device.");
                    return false;
                }

                if (!_native.Call<bool>("create"))
                {
                    DestroyNative();
                    FailCreate("Background filter: failed to create the ML Kit segmenter.");
                    return false;
                }

#if STREAM_DEBUG_ENABLED
                try
                {
                    _native.Call("setDebugLogs", true);
                }
                catch (Exception e)
                {
                    _logs?.Warning("Background filter: failed to enable ML Kit debug logs: " + e.Message);
                }
#endif
                return true;
            }
            catch (Exception e)
            {
                DestroyNative();
                FailCreate("Background filter: ML Kit init failed: " + e.Message);
                return false;
            }
#else
            return true;
#endif
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private void FailCreate(string message)
        {
            _isSupported = false;
            _logs?.Warning(message);
        }

        private static bool IsMlKitOnClasspath(ILogs logs)
        {
            try
            {
                using (var clazz = new AndroidJavaClass(JavaClass))
                {
                    if (clazz.CallStatic<bool>("isSupported"))
                    {
                        return true;
                    }
                }

                logs?.Warning("Background filter: ML Kit selfie segmentation is not supported.");
                return false;
            }
            catch (Exception e)
            {
                logs?.Warning("Background filter: ML Kit init failed: " + e.Message);
                return false;
            }
        }

        private static AndroidJavaObject CreateNative()
        {
            return new AndroidJavaObject(JavaClass);
        }

        /// <summary>
        /// Reused for every request until <see cref="Pause"/> drops it, so a stale callback is detected by identity
        /// without allocating per readback.
        /// </summary>
        private Action<AsyncGPUReadbackRequest> CreateReadbackCallback()
        {
            Action<AsyncGPUReadbackRequest> callback = null;
            callback = request => OnReadback(request, callback);
            return callback;
        }

        private void OnReadback(AsyncGPUReadbackRequest request, Action<AsyncGPUReadbackRequest> callback)
        {
            if (callback != _readbackCallback)
            {
                return;
            }

            _readbackInFlight = false;

            if (_disposed || _paused || _native == null)
            {
                return;
            }

            if (request.hasError)
            {
                _logs?.Warning("Background filter: mask input readback failed.");
                return;
            }

            var data = request.GetData<byte>();
            var length = data.Length;
            if (_pendingRgba == null || _pendingRgba.Length != length)
            {
                _pendingRgba = new byte[length];
            }

            data.CopyTo(_pendingRgba);
            _pendingWidth = request.width;
            _pendingHeight = request.height;
            var packedBytes = _pendingWidth * _pendingHeight * 4;
            var isOpenGles = SystemInfo.graphicsDeviceType == GraphicsDeviceType.OpenGLES2
                || SystemInfo.graphicsDeviceType == GraphicsDeviceType.OpenGLES3;
            _pendingYFlipped = packedBytes > 0 && _pendingRgba.Length >= packedBytes
                && PersonMaskOrientation.NeedsAsyncGpuReadbackYFlip(SystemInfo.graphicsUVStartsAtTop, isOpenGles);
            if (_pendingYFlipped)
            {
                PersonMaskOrientation.FlipVertical(_pendingRgba, _pendingWidth, _pendingHeight, 4);
            }

            _pendingRotation = _lastSourceRotation;
            _hasPendingRgba = true;
#if STREAM_DEBUG_ENABLED && STREAM_LOG_BG_FILTER
            _latency.OnReadbackCompleted();
#endif
            TrySubmitPending();
        }

        private void TrySubmitPending()
        {
            if (_disposed || !_hasPendingRgba || _paused || _native == null)
            {
                return;
            }

            if (_native.Call<bool>("isBusy"))
            {
                return;
            }

            SubmitRgba(_pendingRgba, _pendingWidth, _pendingHeight, _pendingRotation, _pendingYFlipped);
            _hasPendingRgba = false;
#if STREAM_DEBUG_ENABLED && STREAM_LOG_BG_FILTER
            _latency.OnSubmitted();
#endif
        }

        private void ReadbackSynchronouslyAndProcess()
        {
            var width = _downscaleRt.width;
            var height = _downscaleRt.height;
            if (_syncReadbackTexture == null || _syncReadbackTexture.width != width ||
                _syncReadbackTexture.height != height)
            {
                if (_syncReadbackTexture != null)
                {
                    Object.Destroy(_syncReadbackTexture);
                }

                _syncReadbackTexture = new Texture2D(width, height, TextureFormat.RGBA32, false);
            }

            var prev = RenderTexture.active;
            RenderTexture.active = _downscaleRt;
            _syncReadbackTexture.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);
            _syncReadbackTexture.Apply(false, false);
            RenderTexture.active = prev;

            // ReadPixels stores Texture2D bottom-up on every API; do not Y-flip this path.
            SubmitRgba(_syncReadbackTexture.GetRawTextureData(), width, height, _lastSourceRotation, false);
        }

        private void SubmitRgba(byte[] rgba, int width, int height, int rotationDegrees, bool yFlipped)
        {
            if (_disposed || rgba == null || _native == null)
            {
                return;
            }

            _submittedYFlipped = yFlipped;

            var rotation = PersonMaskOrientation.NormalizeClockwiseDegrees(rotationDegrees);
            var submitRgba = rgba;
            var submitWidth = width;
            var submitHeight = height;
            if (rotation != 0)
            {
                PersonMaskOrientation.GetRotatedSize(width, height, rotation, out submitWidth, out submitHeight);
                var needed = submitWidth * submitHeight * 4;
                if (_uprightRgba == null || _uprightRgba.Length < needed)
                {
                    _uprightRgba = new byte[needed];
                }

                PersonMaskOrientation.RotateClockwise(rgba, width, height, 4, rotation, _uprightRgba);
                submitRgba = _uprightRgba;
            }

#if STREAM_DEBUG_ENABLED && STREAM_LOG_BG_FILTER
            var webcam = _lastSource as WebCamTexture;
            var canRead = CameraOrientationDebug.CanReadWebCamOrientation(webcam);
            var webcamRot = canRead ? webcam.videoRotationAngle : -1;
            CameraOrientationDebug.Log(_logs, "mlkit.submit",
                "rgba=" + width + "x" + height + " bytes=" + rgba.Length
                + " upright=" + submitWidth + "x" + submitHeight
                + " mlkitRotationDegrees=0 (pixels rotated CW " + rotation + ")"
                + " webcamRot=" + webcamRot
                + " mirrored=" + (canRead && webcam.videoVerticallyMirrored)
                + " gfx=" + SystemInfo.graphicsDeviceType
                + " asyncReadback=" + SystemInfo.supportsAsyncGPUReadback);
#endif
            _native.Call("processAsync", ToSByteArray(submitRgba), submitWidth, submitHeight, rotation);
        }

        private static int GetSourceRotationDegrees(Texture source)
        {
            var webcam = source as WebCamTexture;
            if (webcam == null)
            {
                return 0;
            }

            return PersonMaskOrientation.NormalizeClockwiseDegrees(webcam.videoRotationAngle);
        }

        private void UploadMask(byte[] mask, int width, int height)
        {
            if (_disposed || mask == null || mask.Length < width * height)
            {
                return;
            }

            if (_maskTexture == null || _maskTexture.width != width || _maskTexture.height != height)
            {
                if (_maskTexture != null)
                {
                    Object.Destroy(_maskTexture);
                }

                _maskTexture = new Texture2D(width, height, TextureFormat.R8, false)
                {
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp,
                    name = "StreamMlKitPersonMask",
                };
            }

            _maskTexture.SetPixelData(mask, 0);
            _maskTexture.Apply(false, false);
            _hasMask = true;

#if STREAM_DEBUG_ENABLED && STREAM_LOG_BG_FILTER
            var hits = 0;
            var needed = width * height;
            for (var i = 0; i < needed; i++)
            {
                if (mask[i] > 128)
                {
                    hits++;
                }
            }

            var inputW = _downscaleRt != null ? _downscaleRt.width : 0;
            var inputH = _downscaleRt != null ? _downscaleRt.height : 0;
            CameraOrientationDebug.RecordMask(_logs,
                "mask=" + width + "x" + height
                + " input=" + inputW + "x" + inputH
                + " aspectMatch=" + (width * inputH == height * inputW)
                + " | " + CameraOrientationDebug.DescribeWebCam(_lastSource as WebCamTexture),
                hits / (float)Mathf.Max(1, needed));
#endif
        }

        private static byte[] ToByteArray(sbyte[] source)
        {
            if (source == null)
            {
                return null;
            }

            var dest = new byte[source.Length];
            Buffer.BlockCopy(source, 0, dest, 0, source.Length);
            return dest;
        }

        private sbyte[] ToSByteArray(byte[] source)
        {
            if (source == null)
            {
                return null;
            }

            if (_rgbaSbytes == null || _rgbaSbytes.Length < source.Length)
            {
                _rgbaSbytes = new sbyte[source.Length];
            }

            Buffer.BlockCopy(source, 0, _rgbaSbytes, 0, source.Length);
            return _rgbaSbytes;
        }

        private void EnsureDownscaleRt(Texture source)
        {
            if (_disposed)
            {
                return;
            }

            GetMaskInputSize(source.width, source.height, out var width, out var height);
            if (_downscaleRt != null && _downscaleRt.width == width && _downscaleRt.height == height)
            {
                if (!_downscaleRt.IsCreated())
                {
                    _downscaleRt.Create();
                }

                return;
            }

            ReleaseDownscaleRt();

            _downscaleRt = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32)
            {
                name = "StreamBgFilterMaskInput",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
            };
            _downscaleRt.Create();
        }

        private void DestroyNative()
        {
            if (_native == null)
            {
                return;
            }

            try
            {
                _native.Call("destroy");
            }
            catch (Exception e)
            {
                _logs?.Warning("Background filter: ML Kit destroy failed: " + e.Message);
            }

            try
            {
                _native.Dispose();
            }
            catch (Exception e)
            {
                _logs?.Warning("Background filter: ML Kit JNI dispose failed: " + e.Message);
            }

            _native = null;
        }

#if STREAM_DEBUG_ENABLED && STREAM_LOG_BG_FILTER
        private void LogSubmitOrientation(Texture source)
        {
            var webcam = source as WebCamTexture;
            CameraOrientationDebug.Log(_logs, "mlkit.downscale",
                CameraOrientationDebug.DescribeTexture("source", source)
                + " | " + CameraOrientationDebug.DescribeTexture("downscale", _downscaleRt)
                + " | " + (webcam != null
                    ? CameraOrientationDebug.DescribeWebCam(webcam)
                    : "sourceIsWebCam=false")
                + " blit=Graphics.Blit(source, downscale) then CPU rotate upright for ML Kit"
                + " sourceRot=" + _lastSourceRotation);
        }
#endif

        private static void GetMaskInputSize(int sourceWidth, int sourceHeight, out int width, out int height)
        {
            sourceWidth = Mathf.Max(2, sourceWidth);
            sourceHeight = Mathf.Max(2, sourceHeight);
            var shortSide = Mathf.Min(sourceWidth, sourceHeight);
            if (shortSide <= MinMaskInputSize)
            {
                width = sourceWidth;
                height = sourceHeight;
                return;
            }

            var scale = MinMaskInputSize / (float)shortSide;
            width = Mathf.Max(2, Mathf.RoundToInt(sourceWidth * scale));
            height = Mathf.Max(2, Mathf.RoundToInt(sourceHeight * scale));
        }
#endif

        private void ReleaseDownscaleRt()
        {
            if (_downscaleRt == null)
            {
                return;
            }

            try
            {
                if (RenderTexture.active == _downscaleRt)
                {
                    RenderTexture.active = null;
                }

                _downscaleRt.Release();
                Object.Destroy(_downscaleRt);
            }
            catch (Exception e)
            {
                _logs?.Warning("Background filter: failed to release mask input RT: " + e.Message);
            }

            _downscaleRt = null;
        }

        private void DestroyTexture(ref Texture2D texture)
        {
            if (texture == null)
            {
                return;
            }

            try
            {
                Object.Destroy(texture);
            }
            catch (Exception e)
            {
                _logs?.Warning("Background filter: failed to destroy texture: " + e.Message);
            }

            texture = null;
        }

#if UNITY_ANDROID && !UNITY_EDITOR && STREAM_DEBUG_ENABLED && STREAM_LOG_BG_FILTER
        /// <summary>
        /// Mask age = camera frame read for segmentation until its mask is uploaded. Split into readback,
        /// waiting for ML Kit to be free, and ML Kit processing (includes up to one Unity frame of pickup).
        /// Logs averages and maxima every <see cref="WindowSeconds"/>. Grep logcat for <c>BgFilterLatency</c>.
        /// </summary>
        private sealed class MaskLatencyStats
        {
            public void OnReadbackRequested() => _requestTime = Now;

            public void OnReadbackCompleted()
            {
                var now = Now;
                _pendingCaptureTime = _requestTime;
                _pendingReadyTime = now;
                _readback.Add(now - _requestTime);
            }

            public void OnSubmitted()
            {
                _previous = _last;
                _last = new Submission(_pendingCaptureTime, _pendingReadyTime, Now);
            }

            /// <param name="nativeBusy">A newer frame was submitted before this mask was picked up,
            /// so the mask belongs to the previous submission.</param>
            public void OnMaskUploaded(bool nativeBusy)
            {
                var submission = nativeBusy ? _previous : _last;
                if (!submission.IsValid)
                {
                    return;
                }

                var now = Now;
                _age.Add(now - submission.CaptureTime);
                _queued.Add(submission.SubmitTime - submission.ReadyTime);
                _mlKit.Add(now - submission.SubmitTime);

                if (_windowStart <= 0)
                {
                    _windowStart = now;
                    _windowStartFrame = Time.frameCount;
                    return;
                }

                var window = now - _windowStart;
                if (window < WindowSeconds)
                {
                    return;
                }

                var line = "[BgFilterLatency] masksPerSec=" + (_age.Count / window).ToString("0.0")
                    + " unityFps=" + ((Time.frameCount - _windowStartFrame) / window).ToString("0.0")
                    + " | ms avg/max: age=" + _age + " readback=" + _readback + " waitForMlKit=" + _queued
                    + " mlKit=" + _mlKit
                    + " | " + SystemInfo.graphicsDeviceType;
                Debug.LogFormat(LogType.Warning, LogOption.NoStacktrace, null, "{0}", line);

                _age.Clear();
                _readback.Clear();
                _queued.Clear();
                _mlKit.Clear();
                _windowStart = now;
                _windowStartFrame = Time.frameCount;
            }

            public void Reset()
            {
                _last = default;
                _previous = default;
                _windowStart = 0;
                _age.Clear();
                _readback.Clear();
                _queued.Clear();
                _mlKit.Clear();
            }

            private const double WindowSeconds = 2.0;

            private readonly Metric _age = new Metric();
            private readonly Metric _readback = new Metric();
            private readonly Metric _queued = new Metric();
            private readonly Metric _mlKit = new Metric();

            private double _requestTime;
            private double _pendingCaptureTime;
            private double _pendingReadyTime;
            private Submission _last;
            private Submission _previous;
            private double _windowStart;
            private int _windowStartFrame;

            private static double Now => Time.realtimeSinceStartupAsDouble;

            private readonly struct Submission
            {
                public readonly double CaptureTime;
                public readonly double ReadyTime;
                public readonly double SubmitTime;

                public bool IsValid => SubmitTime > 0;

                public Submission(double captureTime, double readyTime, double submitTime)
                {
                    CaptureTime = captureTime;
                    ReadyTime = readyTime;
                    SubmitTime = submitTime;
                }
            }

            private sealed class Metric
            {
                public int Count { get; private set; }

                public void Add(double seconds)
                {
                    Count++;
                    _sum += seconds;
                    _max = Math.Max(_max, seconds);
                }

                public void Clear()
                {
                    Count = 0;
                    _sum = 0;
                    _max = 0;
                }

                public override string ToString()
                    => Count == 0
                        ? "n/a"
                        : (_sum / Count * 1000).ToString("0") + "/" + (_max * 1000).ToString("0");

                private double _sum;
                private double _max;
            }
        }
#endif
    }
}
