using System;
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
        // Default happy path: bind a participant's camera, screen share, and remote audio once and dispose handles on cleanup.
        public void BindParticipant(
            IStreamVideoCallParticipant participant,
            RawImage videoTarget,
            RawImage screenShareTarget,
            AudioSource audioSource)
        {
            UnbindParticipant();

            _videoBinding = participant.SetVideoRenderTarget(videoTarget);

            if (screenShareTarget != null)
            {
                _screenShareBinding = participant.SetScreenShareRenderTarget(screenShareTarget);
            }

            if (audioSource != null)
            {
                _audioBinding = participant.SetAudioSourceTarget(audioSource);
            }
        }

        public void BindParticipantUiToolkit(
            IStreamVideoCallParticipant participant,
            UnityEngine.UIElements.Image videoTarget,
            UnityEngine.UIElements.Image screenShareTarget = null)
        {
            UnbindParticipant();

            videoTarget.scaleMode = ScaleMode.ScaleAndCrop;
            _videoBinding = participant.SetVideoRenderTarget(videoTarget);

            if (screenShareTarget != null)
            {
                screenShareTarget.scaleMode = ScaleMode.ScaleToFit;
                _screenShareBinding = participant.SetScreenShareRenderTarget(screenShareTarget);
            }
        }

        public void UnbindParticipant()
        {
            _videoBinding?.Dispose();
            _screenShareBinding?.Dispose();
            _audioBinding?.Dispose();
            _videoBinding = null;
            _screenShareBinding = null;
            _audioBinding = null;
        }

        // Advanced track-level API (remains available when managing individual tracks directly).
        private void BindVideoTrack(StreamVideoTrack videoTrack, RawImage rawImage)
        {
            videoTrack.SetRenderTarget(rawImage);
        }

        private void BindAudioTrack(StreamAudioTrack audioTrack, AudioSource audioSource)
        {
            audioTrack.SetAudioSourceTarget(audioSource);
        }

        // Pre-call local preview (before a call or participant exists).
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

        private void OnDestroy() => UnbindParticipant();

        private IDisposable _videoBinding;
        private IDisposable _screenShareBinding;
        private IDisposable _audioBinding;

        private Texture _previewTexture;
        private UnityEngine.UIElements.Image _previewImage;
        private int _lastWidth;
        private int _lastHeight;
    }
}
