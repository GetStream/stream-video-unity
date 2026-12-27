using UnityEngine;
using UnityEngine.UIElements;

namespace StreamVideo.ExampleProject.UIToolkit.Views
{
    /// <summary>
    /// How a video texture is scaled inside its container.
    /// </summary>
    internal enum VideoFitMode
    {
        /// <summary>
        /// Fill the container and crop overflow. Used by camera tiles.
        /// </summary>
        Cover,

        /// <summary>
        /// Keep the whole texture visible. Used by the screenshare surface.
        /// </summary>
        Contain,
    }

    /// <summary>
    /// Hosts a UI Toolkit <see cref="Image"/> sized to fill its container using <see cref="ScaleMode.ScaleAndCrop"/>
    /// (cover) or <see cref="ScaleMode.ScaleToFit"/> (contain). SDK preview and received tracks are upright, so
    /// participant bindings can bind directly to <see cref="TargetImage"/> with no per-frame texture polling.
    /// </summary>
    internal sealed class VideoSurface
    {
        public Image TargetImage => _image;

        public VideoSurface(VisualElement container)
            : this(container, VideoFitMode.Cover)
        {
        }

        public VideoSurface(VisualElement container, VideoFitMode fitMode)
        {
            _container = container;
            _fitMode = fitMode;
            _image = new Image
            {
                scaleMode = fitMode == VideoFitMode.Contain ? ScaleMode.ScaleToFit : ScaleMode.ScaleAndCrop,
                pickingMode = PickingMode.Ignore,
            };

            var style = _image.style;
            style.position = Position.Absolute;
            style.left = 0;
            style.top = 0;
            style.right = 0;
            style.bottom = 0;

            _container.Add(_image);
        }

        /// <summary>
        /// Directly assigns a texture (used by the pre-call lobby preview before any participant exists).
        /// </summary>
        /// <param name="texture">Video texture or null to render nothing.</param>
        /// <param name="rotationAngle">Clockwise rotation in degrees (0 for upright SDK textures).</param>
        public void SetSource(Texture texture, int rotationAngle)
        {
            if (!ReferenceEquals(_image.image, texture))
            {
                _image.image = texture;
            }

            if (texture == null)
            {
                _lastWidth = 0;
                _lastHeight = 0;
                return;
            }

            if (texture.width != _lastWidth || texture.height != _lastHeight)
            {
                _lastWidth = texture.width;
                _lastHeight = texture.height;
                _image.MarkDirtyRepaint();
            }

            if (rotationAngle != _lastRotationAngle)
            {
                _lastRotationAngle = rotationAngle;
                _image.style.rotate = new Rotate(new Angle(rotationAngle, AngleUnit.Degree));
            }
        }

        private readonly VisualElement _container;
        private readonly Image _image;
        private readonly VideoFitMode _fitMode;

        private int _lastWidth;
        private int _lastHeight;
        private int _lastRotationAngle;
    }
}
