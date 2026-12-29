using System;
using StreamVideo.Core.BackgroundFilters;
using StreamVideo.Libs.Utils;
using UnityEngine;

namespace StreamVideo.Core.LowLevelClient
{
    /// <summary>
    /// Rotates camera frames upright before they are encoded. The SFU does not negotiate the
    /// <c>urn:3gpp:video-orientation</c> RTP header extension, so every Stream SDK publishes upright pixels
    /// and receivers never apply rotation metadata.
    /// The camera is first copied with a default blit into a camera-space RT, the shader only runs between
    /// internal RTs, and the last hop into the WebRTC RT is a bit copy. Same constraints as
    /// <see cref="BackgroundCompositor"/>.
    /// </summary>
    internal sealed class PublisherVideoRotator : IDisposable
    {
        public const string ShaderName = "Hidden/StreamVideo/PublisherVideoRotation";
        public const string ShaderResourcesPath = "StreamVideo/PublisherVideoRotation";
        // WebCamTexture reports 16x16 until the device delivers its first frame.
        internal const int WebCamPlaceholderSize = 16;

        public bool IsSupported
        {
            get
            {
                EnsureMaterial();
                return _material != null;
            }
        }

        /// <summary>
        /// Clockwise rotation (0, 90, 180, 270) and vertical flip that make the camera image upright.
        /// Returns false while the camera is stopped or has not delivered its first frame.
        /// </summary>
        public static bool TryGetUprightOrientation(WebCamTexture camera, out int rotation, out bool verticallyMirrored)
        {
            if (camera == null || !camera.isPlaying
                || camera.width <= WebCamPlaceholderSize || camera.height <= WebCamPlaceholderSize)
            {
                rotation = 0;
                verticallyMirrored = false;
                return false;
            }

            rotation = PersonMaskOrientation.NormalizeClockwiseDegrees(camera.videoRotationAngle);
            verticallyMirrored = camera.videoVerticallyMirrored;
            return true;
        }

        internal static WebCamFrameSnapshot CaptureSnapshot(WebCamTexture camera)
        {
            if (camera == null)
            {
                return default;
            }

            var isPlaying = camera.isPlaying;
            var width = camera.width;
            var height = camera.height;
            var didUpdate = isPlaying && camera.didUpdateThisFrame;
            var hasValidSize = isPlaying && width > WebCamPlaceholderSize && height > WebCamPlaceholderSize;
            var rotation = hasValidSize ? camera.videoRotationAngle : 0;
            var verticallyMirrored = hasValidSize && camera.videoVerticallyMirrored;
            return new WebCamFrameSnapshot(isPlaying, didUpdate, width, height, rotation, verticallyMirrored);
        }

        public static bool IsSideways(int rotation) => rotation == 90 || rotation == 270;

        public static VideoResolution Rotate(VideoResolution resolution, int rotation)
            => IsSideways(rotation) ? new VideoResolution(resolution.Height, resolution.Width) : resolution;

        /// <summary>
        /// 2x2 row-major matrix mapping destination UV to source UV around the texture center.
        /// The vertical flip is applied in camera space, before the rotation.
        /// </summary>
        public static Vector4 GetUvTransform(int rotation, bool verticallyMirrored = false)
        {
            Vector4 transform;
            switch (PersonMaskOrientation.NormalizeClockwiseDegrees(rotation))
            {
                case 90: transform = new Vector4(0f, -1f, 1f, 0f); break;
                case 180: transform = new Vector4(-1f, 0f, 0f, -1f); break;
                case 270: transform = new Vector4(0f, 1f, -1f, 0f); break;
                default: transform = new Vector4(1f, 0f, 0f, 1f); break;
            }

            if (verticallyMirrored)
            {
                transform.z = -transform.z;
                transform.w = -transform.w;
            }

            return transform;
        }

        /// <summary>
        /// Returns an RT with the unrotated size of <paramref name="destination"/> to write the camera frame into,
        /// or null if it could not be created.
        /// </summary>
        public RenderTexture GetCameraSpaceTexture(RenderTexture destination, int rotation)
        {
            var width = IsSideways(rotation) ? destination.height : destination.width;
            var height = IsSideways(rotation) ? destination.width : destination.height;
            _cameraSpaceRt = EnsureRt(_cameraSpaceRt, width, height, destination.format, "StreamPublisherCameraSpace");
            return _cameraSpaceRt;
        }

        /// <summary>
        /// Writes <paramref name="source"/> rotated clockwise by <paramref name="rotation"/> into
        /// <paramref name="destination"/>, flipping it vertically first if <paramref name="verticallyMirrored"/>.
        /// The destination must already have the rotated size.
        /// </summary>
        public bool TryRotate(Texture source, RenderTexture destination, int rotation, bool verticallyMirrored = false)
        {
            if (source == null || destination == null || !IsSupported)
            {
                return false;
            }

            _rotatedRt = EnsureRt(_rotatedRt, destination.width, destination.height, destination.format,
                "StreamPublisherRotated");
            if (_rotatedRt == null)
            {
                return false;
            }

            _material.SetVector(UvTransformId, GetUvTransform(rotation, verticallyMirrored));
            Graphics.Blit(source, _rotatedRt, _material);

            if (BackgroundCompositor.CanCopyTexture(_rotatedRt, destination))
            {
                Graphics.CopyTexture(_rotatedRt, destination);
            }
            else
            {
                Graphics.Blit(_rotatedRt, destination);
            }

            return true;
        }

        public void Dispose()
        {
            ReleaseRt(ref _cameraSpaceRt);
            ReleaseRt(ref _rotatedRt);
            if (_material != null)
            {
                _material.SmartDestroy();
                _material = null;
            }
        }

        private static readonly int UvTransformId = Shader.PropertyToID("_UvTransform");

        private Material _material;
        private bool _materialLoadAttempted;
        private RenderTexture _cameraSpaceRt;
        private RenderTexture _rotatedRt;

        private void EnsureMaterial()
        {
            if (_material != null || _materialLoadAttempted)
            {
                return;
            }

            _materialLoadAttempted = true;
            _material = BackgroundCompositor.CreateMaterial(ShaderName, ShaderResourcesPath);
        }

        private static RenderTexture EnsureRt(RenderTexture current, int width, int height,
            RenderTextureFormat format, string name)
        {
            if (current != null && current.IsCreated() && current.width == width && current.height == height
                && current.format == format)
            {
                return current;
            }

            ReleaseRt(ref current);

            var rt = new RenderTexture(width, height, 0, format)
            {
                name = name,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
            };
            rt.Create();
            if (rt.IsCreated())
            {
                return rt;
            }

            ReleaseRt(ref rt);
            return null;
        }

        private static void ReleaseRt(ref RenderTexture rt)
        {
            if (rt == null)
            {
                return;
            }

            if (RenderTexture.active == rt)
            {
                RenderTexture.active = null;
            }

            rt.Release();
            rt.SmartDestroy();
            rt = null;
        }
    }

    /// <summary>
    /// Snapshot of a <see cref="WebCamTexture"/> frame used to gate rendering until its
    /// size and orientation metadata have settled after a start, toggle, switch, or resume.
    /// </summary>
    internal readonly struct WebCamFrameSnapshot : IEquatable<WebCamFrameSnapshot>
    {
        public WebCamFrameSnapshot(bool isPlaying, bool didUpdateThisFrame, int width, int height,
            int rotation, bool verticallyMirrored)
        {
            IsPlaying = isPlaying;
            DidUpdateThisFrame = didUpdateThisFrame;
            Width = width;
            Height = height;
            Rotation = PersonMaskOrientation.NormalizeClockwiseDegrees(rotation);
            VerticallyMirrored = verticallyMirrored;
        }

        public bool IsPlaying { get; }
        public bool DidUpdateThisFrame { get; }
        public int Width { get; }
        public int Height { get; }
        public int Rotation { get; }
        public bool VerticallyMirrored { get; }

        public bool HasValidDimensions
            => Width > PublisherVideoRotator.WebCamPlaceholderSize
               && Height > PublisherVideoRotator.WebCamPlaceholderSize;

        public bool MatchesOrientationAndSize(WebCamFrameSnapshot other)
            => Width == other.Width
               && Height == other.Height
               && Rotation == other.Rotation
               && VerticallyMirrored == other.VerticallyMirrored;

        public bool Equals(WebCamFrameSnapshot other)
            => IsPlaying == other.IsPlaying
               && DidUpdateThisFrame == other.DidUpdateThisFrame
               && MatchesOrientationAndSize(other);

        public override bool Equals(object obj) => obj is WebCamFrameSnapshot other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                var hash = IsPlaying.GetHashCode();
                hash = (hash * 397) ^ DidUpdateThisFrame.GetHashCode();
                hash = (hash * 397) ^ Width;
                hash = (hash * 397) ^ Height;
                hash = (hash * 397) ^ Rotation;
                hash = (hash * 397) ^ VerticallyMirrored.GetHashCode();
                return hash;
            }
        }
    }

    /// <summary>
    /// Gates publisher blits and local preview rendering until a <see cref="WebCamTexture"/> delivers
    /// consecutive fresh frames with stable dimensions, <see cref="WebCamTexture.videoRotationAngle"/>,
    /// and <see cref="WebCamTexture.videoVerticallyMirrored"/>.
    /// Prevents transient mirrored, upside-down, or double-flipped frames right after enabling,
    /// toggling, switching, or resuming the camera.
    /// </summary>
    internal sealed class WebCamOrientationGate
    {
        internal const int RequiredStableFrames = 2;

        internal bool IsSettled => _isSettled;
        internal int Rotation => _rotation;
        internal bool VerticallyMirrored => _verticallyMirrored;

        /// <summary>
        /// Resets the gate so the next frames must re-settle before rendering is allowed.
        /// Call when the camera is stopped, disabled, suspended, switched, or restarted.
        /// </summary>
        /// <param name="ignoreNextUpdate">
        /// When true, the first observation after reset cannot count toward stability.
        /// Guards against a stale <see cref="WebCamTexture.didUpdateThisFrame"/> left over from before
        /// a stop, pause, or toggle on the same frame.
        /// </param>
        internal void Reset(bool ignoreNextUpdate = true)
        {
            _isSettled = false;
            _hasCandidate = false;
            _stableFrameCount = 0;
            _ignoreNextUpdate = ignoreNextUpdate;
            _rotation = 0;
            _verticallyMirrored = false;
        }

        /// <summary>
        /// Clears all state including the tracked camera reference.
        /// </summary>
        internal void Clear(bool ignoreNextUpdate = false)
        {
            _trackedCamera = null;
            Reset(ignoreNextUpdate);
        }

        /// <summary>
        /// Copies settled orientation state from <paramref name="other"/> when it is already settled
        /// for <paramref name="cameraKey"/>. Used when a new publisher takes over an already-running
        /// camera (call join, rejoin, or SFU migration) so it does not re-gate a settled camera.
        /// </summary>
        internal bool TrySeedFromSettled(WebCamOrientationGate other, object cameraKey)
        {
            if (other == null || cameraKey == null || !other._isSettled
                || !ReferenceEquals(other._trackedCamera, cameraKey))
            {
                return false;
            }

            _trackedCamera = cameraKey;
            _isSettled = true;
            _hasCandidate = true;
            _candidate = other._candidate;
            _stableFrameCount = RequiredStableFrames;
            _ignoreNextUpdate = false;
            _rotation = other._rotation;
            _verticallyMirrored = other._verticallyMirrored;
            return true;
        }

        /// <summary>
        /// Observes a camera frame and returns true once orientation metadata is safe to render.
        /// Automatically resets when <paramref name="cameraKey"/> changes to a different camera instance
        /// or when playback stops.
        /// </summary>
        internal bool TryObserve(object cameraKey, WebCamFrameSnapshot snapshot, out int rotation,
            out bool verticallyMirrored)
        {
            if (!ReferenceEquals(_trackedCamera, cameraKey))
            {
                var preserveIgnore = _trackedCamera == null && _ignoreNextUpdate;
                _trackedCamera = cameraKey;
                Reset(ignoreNextUpdate: preserveIgnore);
            }

            if (!snapshot.IsPlaying || !snapshot.HasValidDimensions)
            {
                Reset(ignoreNextUpdate: false);
                rotation = 0;
                verticallyMirrored = false;
                return false;
            }

            if (_isSettled)
            {
                _rotation = snapshot.Rotation;
                _verticallyMirrored = snapshot.VerticallyMirrored;
                rotation = _rotation;
                verticallyMirrored = _verticallyMirrored;
                return true;
            }

            if (_ignoreNextUpdate)
            {
                _ignoreNextUpdate = false;
                rotation = 0;
                verticallyMirrored = false;
                return false;
            }

            if (!snapshot.DidUpdateThisFrame)
            {
                rotation = 0;
                verticallyMirrored = false;
                return false;
            }

            if (!_hasCandidate || !_candidate.MatchesOrientationAndSize(snapshot))
            {
                _candidate = snapshot;
                _hasCandidate = true;
                _stableFrameCount = 1;
                rotation = 0;
                verticallyMirrored = false;
                return false;
            }

            _stableFrameCount++;
            if (_stableFrameCount < RequiredStableFrames)
            {
                rotation = 0;
                verticallyMirrored = false;
                return false;
            }

            _isSettled = true;
            _rotation = snapshot.Rotation;
            _verticallyMirrored = snapshot.VerticallyMirrored;
            rotation = _rotation;
            verticallyMirrored = _verticallyMirrored;
            return true;
        }

        private object _trackedCamera;
        private bool _isSettled;
        private bool _hasCandidate;
        private WebCamFrameSnapshot _candidate;
        private int _stableFrameCount;
        private bool _ignoreNextUpdate;
        private int _rotation;
        private bool _verticallyMirrored;
    }
}
