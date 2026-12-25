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
    /// Renders a video texture inside a container. Cover crops overflow; contain keeps the whole frame visible.
    /// SDK preview and received tracks are already upright, so pass 0 for those.
    /// </summary>
    internal sealed class VideoSurface
    {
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
                scaleMode = ScaleMode.StretchToFill,
                pickingMode = PickingMode.Ignore,
            };
            _image.style.position = Position.Absolute;
            _container.Add(_image);
        }

        /// <summary>
        /// Set the texture to render. Call every frame, the layout is only recalculated when something changes.
        /// </summary>
        /// <param name="texture">Video texture or null to render nothing</param>
        /// <param name="rotationAngle">Clockwise rotation required to display the video upright</param>
        public void SetSource(Texture texture, int rotationAngle)
        {
            if (_image.image != texture)
            {
                _image.image = texture;
            }

            _image.visible = texture != null;
            if (texture == null)
            {
                return;
            }

            var containerSize = _container.contentRect.size;
            var textureSize = new Vector2(texture.width, texture.height);
            if (containerSize == _lastContainerSize && textureSize == _lastTextureSize &&
                rotationAngle == _lastRotationAngle && _fitMode == _lastFitMode)
            {
                return;
            }

            _lastContainerSize = containerSize;
            _lastTextureSize = textureSize;
            _lastRotationAngle = rotationAngle;
            _lastFitMode = _fitMode;

            // Negated comparisons also reject NaN which is reported before the first layout pass
            if (!(containerSize.x > 0) || !(containerSize.y > 0) || textureSize.x <= 0 || textureSize.y <= 0)
            {
                return;
            }

            var isRotatedSideways = Mathf.Abs(rotationAngle) % 180 == 90;
            var displayedWidth = isRotatedSideways ? textureSize.y : textureSize.x;
            var displayedHeight = isRotatedSideways ? textureSize.x : textureSize.y;
            var scale = _fitMode == VideoFitMode.Contain
                ? Mathf.Min(containerSize.x / displayedWidth, containerSize.y / displayedHeight)
                : Mathf.Max(containerSize.x / displayedWidth, containerSize.y / displayedHeight);

            // Size the element before rotation. Rotation is applied around its center.
            var width = textureSize.x * scale;
            var height = textureSize.y * scale;

            var style = _image.style;
            style.width = width;
            style.height = height;
            style.left = (containerSize.x - width) / 2f;
            style.top = (containerSize.y - height) / 2f;
            style.rotate = new Rotate(new Angle(rotationAngle, AngleUnit.Degree));
        }

        private readonly VisualElement _container;
        private readonly Image _image;
        private readonly VideoFitMode _fitMode;

        private Vector2 _lastContainerSize;
        private Vector2 _lastTextureSize;
        private int _lastRotationAngle;
        private VideoFitMode _lastFitMode;
    }
}
