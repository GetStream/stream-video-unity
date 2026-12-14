using StreamVideo.Core;
using StreamVideo.Core.StatefulModels;
using StreamVideo.Core.StatefulModels.Tracks;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.UIElements;

namespace StreamVideoDocsCodeSamples._03_guides
{
    internal class PlayingVideoAndAudio : MonoBehaviour
    {
        private void BindVideoTrack(StreamVideoTrack videoTrack, RawImage rawImage)
        {
            videoTrack.SetRenderTarget(rawImage);
        }

        private void BindAudioTrack(StreamAudioTrack audioTrack, AudioSource audioSource)
        {
            audioTrack.SetAudioSourceTarget(audioSource);
        }

        public void BindPreview(IStreamVideoClient client, UnityEngine.UIElements.Image previewImage)
        {
            _previewTexture = client.VideoDeviceManager.GetLocalPreviewTexture();
            _previewImage = previewImage;
            _previewImage.scaleMode = ScaleMode.ScaleAndCrop;
            _previewImage.image = _previewTexture;
        }

        private void Update()
        {
            if (_previewTexture == null || _previewImage == null)
            {
                return;
            }

            if (_previewTexture.width != _lastWidth || _previewTexture.height != _lastHeight)
            {
                _lastWidth = _previewTexture.width;
                _lastHeight = _previewTexture.height;
                _previewImage.MarkDirtyRepaint();
            }
        }

        private Texture _previewTexture;
        private UnityEngine.UIElements.Image _previewImage;
        private int _lastWidth;
        private int _lastHeight;
    }
}
