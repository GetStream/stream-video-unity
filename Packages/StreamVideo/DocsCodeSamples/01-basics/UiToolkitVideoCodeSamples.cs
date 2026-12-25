using System;
using StreamVideo.Core.StatefulModels;
using UnityEngine;
using UnityEngine.UIElements;

namespace StreamVideoDocsCodeSamples._01_basics
{
    /// <summary>
    /// Binds a participant's camera video (local preview or remote camera) directly to a UI Toolkit Image.
    /// Size the element with USS (absolute fill or flex-grow) and place any avatar placeholder underneath it.
    /// When no valid video frame is available or the publisher turns video off, the SDK sets
    /// <see cref="Image.image"/> to <c>null</c> (or restores a captured app fallback); when paused by the server,
    /// the last valid frame stays visible.
    /// </summary>
    internal class UiToolkitVideoCodeSamples : MonoBehaviour
    {
        public void BindParticipant(IStreamVideoCallParticipant participant)
        {
            if (participant == null)
            {
                throw new ArgumentNullException(nameof(participant));
            }

            Unbind();
            _videoBinding = participant.SetVideoRenderTarget(_video);
        }

        public void Unbind()
        {
            _videoBinding?.Dispose();
            _videoBinding = null;
        }

        private void OnEnable()
        {
            _video = _document.rootVisualElement.Q<Image>("video");
            _video.scaleMode = ScaleMode.ScaleAndCrop;
        }

        private void OnDestroy() => Unbind();

        [SerializeField]
        private UIDocument _document;

        private Image _video;
        private IDisposable _videoBinding;
    }
}
