using System;
using StreamVideo.Libs.Logs;
using UnityEngine;
#if UNITY_ANDROID && !UNITY_EDITOR
using StreamVideo.Core.LowLevelClient;
using UnityEngine.Experimental.Rendering;
#endif
using Object = UnityEngine.Object;

namespace StreamVideo.Core.BackgroundFilters
{
    /// <summary>
    /// Android ML Kit selfie segmenter. Async process, last-mask reuse.
    /// The camera is blitted into a small target that is copied with <c>ReadPixels</c> only when ML Kit
    /// can accept a frame. Does not ReadPixels the publish texture.
    /// Input is scaled so the short side is <see cref="MinMaskInputSize"/> (ML Kit's 256px floor) while
    /// keeping the camera aspect. The bottom-up <c>ReadPixels</c> bytes are turned into the upright image
    /// the publisher sends (<see cref="PersonMaskOrientation.CameraToUpright"/>), and the mask is mapped
    /// back before <c>Texture2D.SetPixelData</c> so compositor UVs match <c>WebCamTexture</c> space.
    /// The rotation and flip travel with the frame through Java, so a mask is always mapped back with the
    /// values it was submitted with, even if the camera switches in between.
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
            if (_disposed || _paused || source == null || !EnsureCreated())
            {
                return;
            }

#if UNITY_ANDROID && !UNITY_EDITOR
            if (_native == null)
            {
                return;
            }

#if STREAM_DEBUG_ENABLED && STREAM_LOG_BG_FILTER
            _lastSource = source;
#endif
            // ML Kit is the slow part. Copy the camera only when it can accept a frame,
            // so ReadPixels does not flush the GPU on frames that would be dropped.
            if (_native.Call<bool>("isBusy"))
            {
                return;
            }

            EnsureDownscaleRt(source);
            if (_downscaleRt == null)
            {
                return;
            }

            Graphics.Blit(source, _downscaleRt);
            PublisherVideoRotator.TryGetUprightOrientation(source as WebCamTexture, out _lastSourceRotation,
                out var verticallyMirrored);
#if STREAM_DEBUG_ENABLED && STREAM_LOG_BG_FILTER
            LogSubmitOrientation(source);
#endif
            ReadbackSynchronouslyAndProcess(PersonMaskOrientation.NeedsFlipBeforeRotation(verticallyMirrored));
#endif
        }

        public void Pause()
        {
            _paused = true;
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
            _readbackRgba = null;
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

            // The getters describe the mask returned by the last takeMaskIfNew.
            var maskBytes = _native.Call<sbyte[]>("takeMaskIfNew");
            if (maskBytes == null)
            {
                return;
            }

            var width = _native.Call<int>("getMaskWidth");
            var height = _native.Call<int>("getMaskHeight");
            var rotation = _native.Call<int>("getMaskRotation");
            var flipped = _native.Call<bool>("getMaskFlipped");
            if (width <= 0 || height <= 0)
            {
                return;
            }

            var cameraMask = PersonMaskOrientation.UprightToCamera(ToByteArray(maskBytes), width, height, 1,
                rotation, flipped, out var cameraWidth, out var cameraHeight);
            UploadMask(cameraMask, cameraWidth, cameraHeight);
#endif
        }

        private const string JavaClass = "io.getstream.unitybackgroundfilters.UnityMlKitPersonSegmenter";

        private readonly ILogs _logs;
        private bool _disposed;
        private bool _paused;
        private bool _hasMask;
        private bool _isSupported = true;
        private Texture2D _maskTexture;
        private RenderTexture _downscaleRt;
        private int _lastSourceRotation;
#if UNITY_ANDROID && !UNITY_EDITOR
        private static readonly GraphicsFormat MaskInputFormat = GraphicsFormat.R8G8B8A8_UNorm;

#if STREAM_DEBUG_ENABLED && STREAM_LOG_BG_FILTER
        private Texture _lastSource;
#endif
        private bool _createAttempted;
        private AndroidJavaObject _native;
        private Texture2D _syncReadbackTexture;
        private sbyte[] _rgbaSbytes;
        private byte[] _readbackRgba;
        private byte[] _uprightRgba;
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

        private void ReadbackSynchronouslyAndProcess(bool flip)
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
            RenderTexture.active = prev;

            // ReadPixels stores Texture2D bottom-up on every API.
            var raw = _syncReadbackTexture.GetRawTextureData<byte>();
            if (_readbackRgba == null || _readbackRgba.Length != raw.Length)
            {
                _readbackRgba = new byte[raw.Length];
            }

            raw.CopyTo(_readbackRgba);
            SubmitRgba(_readbackRgba, width, height, _lastSourceRotation, flip);
        }

        private void SubmitRgba(byte[] rgba, int width, int height, int rotationDegrees, bool flip)
        {
            if (_disposed || rgba == null || _native == null)
            {
                return;
            }

            var rotation = PersonMaskOrientation.NormalizeClockwiseDegrees(rotationDegrees);
            PersonMaskOrientation.GetRotatedSize(width, height, rotation, out var submitWidth, out var submitHeight);
            var needed = submitWidth * submitHeight * 4;
            if (rotation != 0 && (_uprightRgba == null || _uprightRgba.Length < needed))
            {
                _uprightRgba = new byte[needed];
            }

            var submitRgba = PersonMaskOrientation.CameraToUpright(rgba, width, height, 4, rotation, flip,
                _uprightRgba);

#if STREAM_DEBUG_ENABLED && STREAM_LOG_BG_FILTER
            var webcam = _lastSource as WebCamTexture;
            var canRead = CameraOrientationDebug.CanReadWebCamOrientation(webcam);
            var webcamRot = canRead ? webcam.videoRotationAngle : -1;
            CameraOrientationDebug.Log(_logs, "mlkit.submit",
                "rgba=" + width + "x" + height + " bytes=" + rgba.Length
                + " upright=" + submitWidth + "x" + submitHeight
                + " mlkitRotationDegrees=0 (pixels rotated CW " + rotation + ")"
                + " flipped=" + flip
                + " webcamRot=" + webcamRot
                + " mirrored=" + (canRead && webcam.videoVerticallyMirrored)
                + " gfx=" + SystemInfo.graphicsDeviceType
                + " asyncReadback=" + SystemInfo.supportsAsyncGPUReadback);
#endif
            _native.Call("processAsync", ToSByteArray(submitRgba), submitWidth, submitHeight, rotation, flip);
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
            if (_downscaleRt != null && _downscaleRt.width == width && _downscaleRt.height == height
                && _downscaleRt.graphicsFormat == MaskInputFormat)
            {
                if (!_downscaleRt.IsCreated())
                {
                    _downscaleRt.Create();
                }

                return;
            }

            ReleaseDownscaleRt();

            // Explicit linear UNorm. A default ARGB32 target is sRGB in a Linear project.
            var descriptor = new RenderTextureDescriptor(width, height, MaskInputFormat, 0)
            {
                msaaSamples = 1,
                useMipMap = false,
                autoGenerateMips = false,
            };
            _downscaleRt = new RenderTexture(descriptor)
            {
                name = "StreamBgFilterMaskInput",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
            };
            _downscaleRt.Create();
            if (!_downscaleRt.IsCreated())
            {
                _logs?.Warning("Background filter: failed to create the mask input texture.");
                ReleaseDownscaleRt();
            }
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
    }
}
