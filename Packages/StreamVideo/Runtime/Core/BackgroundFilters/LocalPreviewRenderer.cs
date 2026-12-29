using System;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Libs.Utils;
using UnityEngine;

namespace StreamVideo.Core.BackgroundFilters
{
    /// <summary>
    /// SDK-owned local self-view texture. The instance stays the same until <see cref="Release"/>:
    /// it is resized in place and refilled each frame with the upright image, either the published frame
    /// or, while nothing is published, the camera rotated by its <see cref="WebCamTexture.videoRotationAngle"/>.
    /// </summary>
    internal sealed class LocalPreviewRenderer : IDisposable
    {
        internal LocalPreviewRenderer(Func<Texture, WebCamFrameSnapshot?> snapshotProvider = null)
        {
            _snapshotProvider = snapshotProvider;
        }

        internal event Action FrameStateChanged;

        internal RenderTexture Texture => _texture;

        internal bool HasValidFrame { get; private set; }

        internal Texture LastSource { get; private set; }

        internal int AppliedCameraRotation => _cameraRotation;

        internal bool AppliedCameraVerticallyMirrored => _cameraVerticallyMirrored;

        internal WebCamOrientationGate OrientationGate => _orientationGate;

        /// <summary>
        /// Returns the preview texture, creating it on first access. Main thread only.
        /// </summary>
        public RenderTexture GetOrCreate()
        {
            if (_texture != null)
            {
                return _texture;
            }

            _texture = new RenderTexture(PlaceholderSize, PlaceholderSize, 0, RenderTextureFormat.ARGB32)
            {
                name = "StreamLocalPreview",
            };
            _texture.Create();
            ClearToBlack(_texture);
            LastSource = null;
            HasValidFrame = false;
            _orientationGate.Clear();
            return _texture;
        }

        /// <summary>
        /// Marks the preview as awaiting a fresh, orientation-settled camera frame (for example when the camera
        /// is turned off, suspended, restarted, or switched). Keeps the texture instance intact for direct callers
        /// while preventing managed participant bindings from showing a stale or transitional frame.
        /// </summary>
        internal void InvalidateFrame()
        {
            _orientationGate.Reset(ignoreNextUpdate: true);
            if (!HasValidFrame)
            {
                return;
            }

            HasValidFrame = false;
            FrameStateChanged?.Invoke();
        }

        /// <param name="camera">Local camera, shown rotated upright while <paramref name="published"/> is null.</param>
        /// <param name="published">Upright frame sent to other participants, or null while nothing is published.</param>
        /// <param name="allowCameraFallback">
        /// When false and <paramref name="published"/> is null, advances orientation tracking without blitting
        /// the raw <paramref name="camera"/> so self-view holds steady while a publisher settles.
        /// </param>
        public void Render(Texture camera, RenderTexture published, bool allowCameraFallback = true)
        {
            if (_texture == null || camera == null)
            {
                return;
            }

            var isCameraTracked = TryGetCameraSnapshot(camera, out var snapshot);
            var rotation = 0;
            var verticallyMirrored = false;

            if (isCameraTracked)
            {
                if (!_orientationGate.TryObserve(camera, snapshot, out rotation, out verticallyMirrored))
                {
                    return;
                }
            }
            else if (camera.width <= 0 || camera.height <= 0)
            {
                return;
            }

            var wasValid = HasValidFrame;
            var prevWidth = _texture.width;
            var prevHeight = _texture.height;

            // Keep camera orientation synced even while copying the published RT so falling back to the
            // camera (for example when leaving a call) never blits with a stale orientation.
            var orientationChanged = ApplyCameraOrientation(isCameraTracked, rotation, verticallyMirrored);

            if (published != null)
            {
                EnsureSize(published.width, published.height);
                if (BackgroundCompositor.CanCopyTexture(published, _texture))
                {
                    Graphics.CopyTexture(published, _texture);
                }
                else
                {
                    Graphics.Blit(published, _texture);
                }

                LastSource = published;
                MarkFrameRendered(wasValid, prevWidth, prevHeight);
                return;
            }

            if (!allowCameraFallback)
            {
                return;
            }

            if (RenderCamera(camera, isCameraTracked, snapshot, orientationChanged))
            {
                MarkFrameRendered(wasValid, prevWidth, prevHeight);
            }
        }

        public void Release()
        {
            var wasValid = HasValidFrame;
            HasValidFrame = false;
            LastSource = null;
            _rotator?.Dispose();
            _rotator = null;
            _orientationGate.Clear();
            _cameraRotation = 0;
            _cameraVerticallyMirrored = false;

            if (_texture != null)
            {
                if (RenderTexture.active == _texture)
                {
                    RenderTexture.active = null;
                }

                _texture.Release();
                _texture.SmartDestroy();
                _texture = null;
            }

            if (wasValid)
            {
                FrameStateChanged?.Invoke();
            }
        }

        public void Dispose() => Release();

        // WebCamTexture reports 16x16 until the device delivers its first frame
        private const int PlaceholderSize = PublisherVideoRotator.WebCamPlaceholderSize;

        private readonly Func<Texture, WebCamFrameSnapshot?> _snapshotProvider;
        private readonly WebCamOrientationGate _orientationGate = new WebCamOrientationGate();

        private RenderTexture _texture;
        private PublisherVideoRotator _rotator;
        private int _cameraRotation;
        private bool _cameraVerticallyMirrored;

        private bool TryGetCameraSnapshot(Texture camera, out WebCamFrameSnapshot snapshot)
        {
            if (_snapshotProvider != null)
            {
                var provided = _snapshotProvider(camera);
                if (provided.HasValue)
                {
                    snapshot = provided.Value;
                    return true;
                }

                snapshot = default;
                return false;
            }

            if (camera is WebCamTexture webCam)
            {
                snapshot = PublisherVideoRotator.CaptureSnapshot(webCam);
                return true;
            }

            snapshot = default;
            return false;
        }

        private void MarkFrameRendered(bool wasValid, int prevWidth, int prevHeight)
        {
            HasValidFrame = true;
            if (!wasValid || _texture.width != prevWidth || _texture.height != prevHeight)
            {
                FrameStateChanged?.Invoke();
            }
        }

        private bool RenderCamera(Texture camera, bool isCameraTracked, WebCamFrameSnapshot snapshot,
            bool orientationChanged)
        {
            var sourceWidth = isCameraTracked ? snapshot.Width : camera.width;
            var sourceHeight = isCameraTracked ? snapshot.Height : camera.height;
            var size = PublisherVideoRotator.Rotate(new VideoResolution(sourceWidth, sourceHeight), _cameraRotation);
            var resized = EnsureSize((int)size.Width, (int)size.Height);

            if (!resized && !orientationChanged && camera == LastSource && isCameraTracked && !snapshot.DidUpdateThisFrame)
            {
                return false;
            }

            if (_cameraRotation == 0 && !_cameraVerticallyMirrored)
            {
                Graphics.Blit(camera, _texture);
            }
            else
            {
                // The rotation shader must not sample the WebCamTexture directly, see BackgroundCompositor
                var cameraSpace = _rotator.GetCameraSpaceTexture(_texture, _cameraRotation);
                if (cameraSpace == null)
                {
                    return false;
                }

                Graphics.Blit(camera, cameraSpace);
                if (!_rotator.TryRotate(cameraSpace, _texture, _cameraRotation, _cameraVerticallyMirrored))
                {
                    return false;
                }
            }

            LastSource = camera;
            return true;
        }

        private bool ApplyCameraOrientation(bool isCameraTracked, int rotation, bool verticallyMirrored)
        {
            if (!isCameraTracked)
            {
                rotation = 0;
                verticallyMirrored = false;
            }
            else if (rotation != 0 || verticallyMirrored)
            {
                _rotator = _rotator ?? new PublisherVideoRotator();
                if (!_rotator.IsSupported)
                {
                    rotation = 0;
                    verticallyMirrored = false;
                }
            }

            var changed = _cameraRotation != rotation || _cameraVerticallyMirrored != verticallyMirrored;
            _cameraRotation = rotation;
            _cameraVerticallyMirrored = verticallyMirrored;
            return changed;
        }

        private bool EnsureSize(int width, int height)
        {
            if (_texture.width == width && _texture.height == height)
            {
                return false;
            }

            if (RenderTexture.active == _texture)
            {
                RenderTexture.active = null;
            }

            _texture.Release();
            _texture.width = width;
            _texture.height = height;
            _texture.Create();
            return true;
        }

        private static void ClearToBlack(RenderTexture texture)
        {
            var previous = RenderTexture.active;
            RenderTexture.active = texture;
            GL.Clear(false, true, Color.black);
            RenderTexture.active = previous;
        }
    }
}
