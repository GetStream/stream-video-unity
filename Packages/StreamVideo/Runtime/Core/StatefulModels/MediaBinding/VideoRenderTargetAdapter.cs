using System;
using UnityEngine;
using UnityEngine.UI;
using UiImage = UnityEngine.UIElements.Image;

namespace StreamVideo.Core.StatefulModels.MediaBinding
{
    internal interface IVideoRenderTargetAdapter
    {
        object TargetKey { get; }
        bool IsAlive { get; }
        bool IsShowingLiveVideo { get; }
        void ApplyEmptyState(bool isInitialBind, Func<Texture, bool> isSourceOwnedTexture);
        void ApplyLiveTexture(Texture texture);
    }

    internal static class VideoRenderTargetClearUtils
    {
        // UI Toolkit skips assignment when the current texture is destroyed, because a destroyed
        // UnityEngine.Object compares equal to null. Assign a live texture first so the clear sticks.
        internal static void ClearUiToolkitImage(UiImage image)
        {
            if (image == null)
            {
                return;
            }

            if (image.image == null && !ReferenceEquals(image.image, null))
            {
                image.image = Texture2D.blackTexture;
            }

            image.image = null;
        }

        // RawImage.texture skips assignment when the current texture is destroyed, because a destroyed
        // UnityEngine.Object compares equal to null. Assign a live texture first so the clear sticks.
        internal static void ClearRawImage(RawImage image)
        {
            if (image == null)
            {
                return;
            }

            if (image.texture == null && !ReferenceEquals(image.texture, null))
            {
                image.texture = Texture2D.blackTexture;
            }

            image.texture = null;
        }
    }

    internal sealed class RawImageVideoTargetAdapter : IVideoRenderTargetAdapter
    {
        internal RawImageVideoTargetAdapter(RawImage target)
        {
            _target = target ?? throw new ArgumentNullException(nameof(target));

            var initialTexture = target.texture;
            if (initialTexture != null)
            {
                _hasFallback = true;
                _fallbackTexture = initialTexture;
                _fallbackEnabled = target.enabled;
            }
        }

        public object TargetKey => _target;

        public bool IsAlive => _target != null;

        public bool IsShowingLiveVideo => _isShowingLiveVideo;

        public void ApplyEmptyState(bool isInitialBind, Func<Texture, bool> isSourceOwnedTexture)
        {
            if (!IsAlive)
            {
                _isShowingLiveVideo = false;
                _lastSdkTexture = null;
                return;
            }

            var currentTexture = _target.texture;
            var holdsSdkTexture = IsSdkOwnedTexture(currentTexture, isSourceOwnedTexture);

            if (!isInitialBind && !ReferenceEquals(currentTexture, null) && !holdsSdkTexture)
            {
                // Preserve any unrelated application texture assigned externally after binding.
                _isShowingLiveVideo = false;
                _lastSdkTexture = null;
                return;
            }

            if (_hasFallback && _fallbackTexture != null)
            {
                if (!ReferenceEquals(currentTexture, _fallbackTexture))
                {
                    _target.texture = _fallbackTexture;
                }

                if (_target.enabled != _fallbackEnabled)
                {
                    _target.enabled = _fallbackEnabled;
                }
            }
            else
            {
                // Disable before clearing texture so uGUI never renders a white quad.
                if (_target.enabled)
                {
                    _target.enabled = false;
                }

                if (!ReferenceEquals(currentTexture, null))
                {
                    VideoRenderTargetClearUtils.ClearRawImage(_target);
                }
            }

            _isShowingLiveVideo = false;
            _lastSdkTexture = null;
        }

        public void ApplyLiveTexture(Texture texture)
        {
            if (!IsAlive || texture == null)
            {
                return;
            }

            // Avoid redundant Unity property writes and never fight external app assignments on unchanged state.
            if (_isShowingLiveVideo && ReferenceEquals(_lastSdkTexture, texture))
            {
                return;
            }

            // Assign texture before enabling so uGUI never renders a white quad.
            if (!ReferenceEquals(_target.texture, texture))
            {
                _target.texture = texture;
            }

            if (!_target.enabled)
            {
                _target.enabled = true;
            }

            _lastSdkTexture = texture;
            _isShowingLiveVideo = true;
        }

        private bool IsSdkOwnedTexture(Texture currentTexture, Func<Texture, bool> isSourceOwnedTexture)
        {
            if (ReferenceEquals(currentTexture, null))
            {
                return false;
            }

            if (!ReferenceEquals(_lastSdkTexture, null) && ReferenceEquals(currentTexture, _lastSdkTexture))
            {
                return true;
            }

            return isSourceOwnedTexture != null && isSourceOwnedTexture(currentTexture);
        }

        private readonly RawImage _target;
        private readonly bool _hasFallback;
        private readonly Texture _fallbackTexture;
        private readonly bool _fallbackEnabled;

        private Texture _lastSdkTexture;
        private bool _isShowingLiveVideo;
    }

    internal sealed class UiToolkitImageVideoTargetAdapter : IVideoRenderTargetAdapter
    {
        internal UiToolkitImageVideoTargetAdapter(UiImage target)
        {
            _target = target ?? throw new ArgumentNullException(nameof(target));

            var initialTexture = target.image;
            if (initialTexture != null)
            {
                _hasFallback = true;
                _fallbackTexture = initialTexture;
            }
        }

        public object TargetKey => _target;

        public bool IsAlive => _target != null;

        public bool IsShowingLiveVideo => _isShowingLiveVideo;

        public void ApplyEmptyState(bool isInitialBind, Func<Texture, bool> isSourceOwnedTexture)
        {
            if (!IsAlive)
            {
                _isShowingLiveVideo = false;
                _lastSdkTexture = null;
                _lastWidth = 0;
                _lastHeight = 0;
                return;
            }

            var currentTexture = _target.image;
            var holdsSdkTexture = IsSdkOwnedTexture(currentTexture, isSourceOwnedTexture);

            if (!isInitialBind && !ReferenceEquals(currentTexture, null) && !holdsSdkTexture)
            {
                // Preserve any unrelated application texture assigned externally after binding.
                _isShowingLiveVideo = false;
                _lastSdkTexture = null;
                _lastWidth = 0;
                _lastHeight = 0;
                return;
            }

            if (_hasFallback && _fallbackTexture != null)
            {
                if (!ReferenceEquals(currentTexture, _fallbackTexture))
                {
                    _target.image = _fallbackTexture;
                }
            }
            else if (!ReferenceEquals(currentTexture, null))
            {
                VideoRenderTargetClearUtils.ClearUiToolkitImage(_target);
            }

            _isShowingLiveVideo = false;
            _lastSdkTexture = null;
            _lastWidth = 0;
            _lastHeight = 0;
        }

        public void ApplyLiveTexture(Texture texture)
        {
            if (!IsAlive || texture == null)
            {
                return;
            }

            var width = texture.width;
            var height = texture.height;

            if (_isShowingLiveVideo && ReferenceEquals(_lastSdkTexture, texture))
            {
                if (width != _lastWidth || height != _lastHeight)
                {
                    _lastWidth = width;
                    _lastHeight = height;
                    if (ReferenceEquals(_target.image, texture))
                    {
                        _target.MarkDirtyRepaint();
                    }
                }

                return;
            }

            if (!ReferenceEquals(_target.image, texture))
            {
                _target.image = texture;
            }

            _lastWidth = width;
            _lastHeight = height;
            _lastSdkTexture = texture;
            _isShowingLiveVideo = true;
        }

        private bool IsSdkOwnedTexture(Texture currentTexture, Func<Texture, bool> isSourceOwnedTexture)
        {
            if (ReferenceEquals(currentTexture, null))
            {
                return false;
            }

            if (!ReferenceEquals(_lastSdkTexture, null) && ReferenceEquals(currentTexture, _lastSdkTexture))
            {
                return true;
            }

            return isSourceOwnedTexture != null && isSourceOwnedTexture(currentTexture);
        }

        private readonly UiImage _target;
        private readonly bool _hasFallback;
        private readonly Texture _fallbackTexture;

        private Texture _lastSdkTexture;
        private bool _isShowingLiveVideo;
        private int _lastWidth;
        private int _lastHeight;
    }
}
