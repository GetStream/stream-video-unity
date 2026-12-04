using System;
using StreamVideo.Libs.Logs;
using UnityEngine;
#if UNITY_ANDROID && !UNITY_EDITOR
using UnityEngine.Experimental.Rendering;
#endif
using Object = UnityEngine.Object;

namespace StreamVideo.Core.BackgroundFilters
{
    /// <summary>
    /// Android ML Kit selfie segmenter. Async process, last-mask reuse.
    /// The camera copy is a <c>ReadPixels</c> of a linear downscale, taken only when ML Kit is free.
    /// AsyncGPUReadback of that target kept completing while the cutout stayed on the first person.
    /// If that GPU copy is bit-identical for a while and <c>WebCamTexture.GetPixels32</c> is not,
    /// later frames come from the CPU buffer instead. Each submitted frame is a new Android bitmap.
    /// The mask texture is reused. With <c>STREAM_DEBUG_ENABLED</c> and <c>STREAM_LOG_BG_FILTER</c>,
    /// a log every two seconds reports whether the camera bytes and the mask bytes are changing.
    /// Does not ReadPixels the publish texture.
    /// Input is scaled so the short side is <see cref="MinMaskInputSize"/> (ML Kit's 256px floor) while
    /// keeping the camera aspect. The downscaled buffer is rotated upright for ML Kit, then the mask
    /// is rotated back so compositor UVs match <c>WebCamTexture</c> space.
    /// <c>ReadPixels</c> and <c>GetPixels32</c> are bottom-up. Rotation treats row 0 as the top, matching
    /// an Android bitmap, so those bytes are flipped before they are rotated upright. The mask is
    /// flipped back before <c>Texture2D.SetPixelData</c>, where row 0 is the bottom.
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
            if (_useCpuCamera && TrySubmitWebCamCpu(source as WebCamTexture))
            {
                return;
            }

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
            _lastSourceRotation = GetSourceRotationDegrees(source);
#if STREAM_DEBUG_ENABLED && STREAM_LOG_BG_FILTER
            LogSubmitOrientation(source);
#endif
            ReadbackSynchronouslyAndProcess();
            TryPromoteCpuCamera(source);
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
#if UNITY_ANDROID && !UNITY_EDITOR && STREAM_DEBUG_ENABLED && STREAM_LOG_BG_FILTER
            _nextPipelineLogAt = 0f;
#endif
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
            _uprightRgba = null;
            _yDownRgba = null;
            _rgbaSbytes = null;
            _cpuRgba = null;
            _cpuPixels = null;
            _useCpuCamera = false;
            _hasInputHash = false;
            _identicalInputStreak = 0;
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
                var webcamMask = PersonMaskOrientation.UnrotateClockwise(packed, width, height, 1, rotation,
                    out var webcamWidth, out var webcamHeight);
                // ML Kit's bitmap is y-down. SetPixelData is bottom-up, matching the camera texture.
                PersonMaskOrientation.FlipVertical(webcamMask, webcamWidth, webcamHeight, 1);
                UploadMask(webcamMask, webcamWidth, webcamHeight);
            }

#if STREAM_DEBUG_ENABLED && STREAM_LOG_BG_FILTER
            LogPipelineHeartbeat();
#endif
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
        private const int IdenticalFramePromoteInterval = 12;
        private static readonly GraphicsFormat MaskInputFormat = GraphicsFormat.R8G8B8A8_UNorm;

        private int _lastInputHash;
        private bool _hasInputHash;
        private int _identicalInputStreak;
        private bool _useCpuCamera;
#if STREAM_DEBUG_ENABLED && STREAM_LOG_BG_FILTER
        private const float PipelineLogIntervalSeconds = 2f;

        private float _nextPipelineLogAt;
        private int _readbacksCompleted;
        private int _masksUploaded;
        private int _readbacksLogged;
        private int _masksLogged;
        private int _inputChanges;
        private int _inputChangesLogged;
        private int _maskChanges;
        private int _maskChangesLogged;
        private int _lastMaskHash;
        private bool _hasMaskHash;
        private int _lastCentroidX = -1;
        private int _lastCentroidY = -1;
        private int _centroidMinX;
        private int _centroidMaxX;
        private int _centroidMinY;
        private int _centroidMaxY;
        private bool _hasCentroidSpan;
        private Texture _lastSource;
#endif
        private bool _createAttempted;
        private AndroidJavaObject _native;
        private Texture2D _syncReadbackTexture;
        private sbyte[] _rgbaSbytes;
        private byte[] _uprightRgba;
        private byte[] _yDownRgba;
        private byte[] _cpuRgba;
        private Color32[] _cpuPixels;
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

        private bool TrySubmitWebCamCpu(WebCamTexture webcam)
        {
            if (webcam == null)
            {
                return false;
            }

            if (_native.Call<bool>("isBusy"))
            {
                return true;
            }

            if (!TryCopyWebCam(webcam, out var rgba, out var width, out var height))
            {
                return false;
            }

            _lastSourceRotation = GetSourceRotationDegrees(webcam);
#if STREAM_DEBUG_ENABLED && STREAM_LOG_BG_FILTER
            _readbacksCompleted++;
#endif
            NoteInput(rgba, width * height * 4);
            SubmitRgba(CopyAsYDown(rgba, width, height), width, height, _lastSourceRotation);
            return true;
        }

        private void TryPromoteCpuCamera(Texture source)
        {
            if (_useCpuCamera || _identicalInputStreak < IdenticalFramePromoteInterval
                || _identicalInputStreak % IdenticalFramePromoteInterval != 0)
            {
                return;
            }

            var webcam = source as WebCamTexture;
            if (!TryCopyWebCam(webcam, out var rgba, out var width, out var height))
            {
                return;
            }

            var cpuHash = HashSample(rgba, width * height * 4);
            if (cpuHash == _lastInputHash)
            {
                return;
            }

            _useCpuCamera = true;
            _logs?.Warning(
                "Background filter: GPU camera copy is stuck; reading WebCamTexture pixels on the CPU. gfx="
                + SystemInfo.graphicsDeviceType);
        }

        private bool TryCopyWebCam(WebCamTexture webcam, out byte[] rgba, out int width, out int height)
        {
            rgba = null;
            width = 0;
            height = 0;
            if (webcam == null || !webcam.isReadable || webcam.width < 2 || webcam.height < 2)
            {
                return false;
            }

            var count = webcam.width * webcam.height;
            if (_cpuPixels == null || _cpuPixels.Length != count)
            {
                _cpuPixels = new Color32[count];
            }

            try
            {
                _cpuPixels = webcam.GetPixels32(_cpuPixels);
            }
            catch (Exception e)
            {
                _logs?.Warning("Background filter: failed to read WebCamTexture pixels: " + e.Message);
                return false;
            }

            GetMaskInputSize(webcam.width, webcam.height, out width, out height);
            var needed = width * height * 4;
            if (_cpuRgba == null || _cpuRgba.Length < needed)
            {
                _cpuRgba = new byte[needed];
            }

            MaskFrameScale.DownscaleNearest(_cpuPixels, webcam.width, webcam.height, _cpuRgba, width, height);
            rgba = _cpuRgba;
            return true;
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

            // ReadPixels is bottom-up. Rotation and the Android bitmap treat row 0 as the top.
            var rgba = _syncReadbackTexture.GetRawTextureData();
#if STREAM_DEBUG_ENABLED && STREAM_LOG_BG_FILTER
            _readbacksCompleted++;
#endif
            NoteInput(rgba, width * height * 4);
            SubmitRgba(CopyAsYDown(rgba, width, height), width, height, _lastSourceRotation);
        }

        private void SubmitRgba(byte[] rgba, int width, int height, int rotationDegrees)
        {
            if (_disposed || rgba == null || _native == null)
            {
                return;
            }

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

        /// <summary>
        /// <paramref name="bottomUp"/> has row 0 at the bottom, like <c>ReadPixels</c> and
        /// <c>GetPixels32</c>. The copy has row 0 at the top so clockwise rotation matches the bitmap.
        /// </summary>
        private byte[] CopyAsYDown(byte[] bottomUp, int width, int height)
        {
            var needed = width * height * 4;
            if (_yDownRgba == null || _yDownRgba.Length < needed)
            {
                _yDownRgba = new byte[needed];
            }

            Buffer.BlockCopy(bottomUp, 0, _yDownRgba, 0, needed);
            PersonMaskOrientation.FlipVertical(_yDownRgba, width, height, 4);
            return _yDownRgba;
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

            // Caller flipped the y-down mask so row 0 is the bottom of the camera texture.
            _maskTexture.SetPixelData(mask, 0);
            _maskTexture.Apply(false, false);
            _hasMask = true;
#if STREAM_DEBUG_ENABLED && STREAM_LOG_BG_FILTER
            _masksUploaded++;
            NoteMask(mask, width, height);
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

#if STREAM_DEBUG_ENABLED && STREAM_LOG_BG_FILTER
        private void LogPipelineHeartbeat()
        {
            var now = Time.realtimeSinceStartup;
            if (_nextPipelineLogAt <= 0f)
            {
                _nextPipelineLogAt = now + PipelineLogIntervalSeconds;
                return;
            }

            if (now < _nextPipelineLogAt)
            {
                return;
            }

            _nextPipelineLogAt = now + PipelineLogIntervalSeconds;
            var readbacks = _readbacksCompleted - _readbacksLogged;
            var masks = _masksUploaded - _masksLogged;
            var inputChanged = _inputChanges - _inputChangesLogged;
            var maskChanged = _maskChanges - _maskChangesLogged;
            var spanX = _hasCentroidSpan ? _centroidMaxX - _centroidMinX : 0;
            var spanY = _hasCentroidSpan ? _centroidMaxY - _centroidMinY : 0;
            var status = string.Empty;
            if (readbacks == 0)
            {
                status = " readback stopped";
            }
            else if (inputChanged == 0)
            {
                status = " camera frame unchanged";
            }
            else if (masks == 0)
            {
                status = " ML Kit stopped";
            }
            else if (maskChanged == 0)
            {
                status = " mask unchanged";
            }

            _logs?.Info("Background filter: gfx=" + SystemInfo.graphicsDeviceType
                + " cpuCamera=" + _useCpuCamera
                + " readbacks completed=" + readbacks
                + " masks uploaded=" + masks
                + " inputChanged=" + inputChanged
                + " maskChanged=" + maskChanged
                + " rot=" + _lastSourceRotation
                + " centroid=" + _lastCentroidX + "," + _lastCentroidY
                + " centroidSpan=" + spanX + "," + spanY
                + " (total " + _readbacksCompleted + "/" + _masksUploaded + ")"
                + status);
            _readbacksLogged = _readbacksCompleted;
            _masksLogged = _masksUploaded;
            _inputChangesLogged = _inputChanges;
            _maskChangesLogged = _maskChanges;
            _hasCentroidSpan = false;
        }
#endif

        private void NoteInput(byte[] rgba, int length)
        {
            var hash = HashSample(rgba, length);
            if (_hasInputHash)
            {
                if (hash == _lastInputHash)
                {
                    _identicalInputStreak++;
                }
                else
                {
                    _identicalInputStreak = 0;
#if STREAM_DEBUG_ENABLED && STREAM_LOG_BG_FILTER
                    _inputChanges++;
#endif
                }
            }

            _lastInputHash = hash;
            _hasInputHash = true;
        }

#if STREAM_DEBUG_ENABLED && STREAM_LOG_BG_FILTER
        private void NoteMask(byte[] mask, int width, int height)
        {
            var hash = HashSample(mask, width * height);
            if (_hasMaskHash && hash != _lastMaskHash)
            {
                _maskChanges++;
            }

            _lastMaskHash = hash;
            _hasMaskHash = true;

            long sumX = 0;
            long sumY = 0;
            var hits = 0;
            var count = width * height;
            for (var i = 0; i < count; i++)
            {
                if (mask[i] <= 128)
                {
                    continue;
                }

                sumX += i % width;
                sumY += i / width;
                hits++;
            }

            if (hits == 0)
            {
                _lastCentroidX = -1;
                _lastCentroidY = -1;
                return;
            }

            _lastCentroidX = (int)(sumX / hits);
            _lastCentroidY = (int)(sumY / hits);
            if (!_hasCentroidSpan)
            {
                _centroidMinX = _centroidMaxX = _lastCentroidX;
                _centroidMinY = _centroidMaxY = _lastCentroidY;
                _hasCentroidSpan = true;
                return;
            }

            if (_lastCentroidX < _centroidMinX)
            {
                _centroidMinX = _lastCentroidX;
            }

            if (_lastCentroidX > _centroidMaxX)
            {
                _centroidMaxX = _lastCentroidX;
            }

            if (_lastCentroidY < _centroidMinY)
            {
                _centroidMinY = _lastCentroidY;
            }

            if (_lastCentroidY > _centroidMaxY)
            {
                _centroidMaxY = _lastCentroidY;
            }
        }
#endif

        private static int HashSample(byte[] data, int length)
        {
            if (data == null || length <= 0)
            {
                return 0;
            }

            if (length > data.Length)
            {
                length = data.Length;
            }

            unchecked
            {
                var hash = 2166136261;
                for (var i = 0; i < length; i++)
                {
                    hash = (hash ^ data[i]) * 16777619;
                }

                return (int)hash;
            }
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

            // Linear UNorm on both Vulkan and GLES. A default ARGB32 target is sRGB in a
            // linear project, and the two APIs do not hand those bytes back the same way.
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
