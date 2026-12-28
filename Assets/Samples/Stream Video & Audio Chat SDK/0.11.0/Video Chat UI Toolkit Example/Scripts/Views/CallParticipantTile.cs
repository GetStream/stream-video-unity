using System;
using StreamVideo.Core;
using StreamVideo.Core.StatefulModels;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace StreamVideo.ExampleProject.UIToolkit.Views
{
    /// <summary>
    /// Binds a call participant to a <see cref="ParticipantTileView"/>: renders camera video directly on the
    /// UI Toolkit <see cref="Image"/>, plays remote audio, and updates participant metadata.
    /// </summary>
    internal sealed class CallParticipantTile : IDisposable
    {
        public IStreamVideoCallParticipant Participant { get; }
        public VisualElement Root => _view.Root;

        public CallParticipantTile(IStreamVideoCallParticipant participant, VisualElement root, VideoChatApp app)
        {
            Participant = participant ?? throw new ArgumentNullException(nameof(participant));
            _app = app;
            _view = new ParticipantTileView(root);
            _view.SetName(GetDisplayName(participant));

            // Bind camera video (local preview or remote camera) directly to the UI Toolkit Image.
            _videoBinding = Participant.SetVideoRenderTarget(_view.VideoImage);

            // Bind remote audio (safe no-op for the local participant).
            _audioSourceHost = new GameObject("Audio: " + Participant.UserId);
            _audioSourceHost.transform.SetParent(_app.transform, worldPositionStays: false);
            _audioSource = _audioSourceHost.AddComponent<AudioSource>();
            _audioBinding = Participant.SetAudioSourceTarget(_audioSource);
        }

        public void Update(bool highlightSpeaker)
        {
            if (!Participant.IsLocalParticipant)
            {
                UpdateRequestedResolution();
            }

            _view.SetName(GetDisplayName(Participant));
            var isAudioEnabled = Participant.IsLocalParticipant
                ? _app.HasMicrophoneCapturePermission && Participant.IsAudioEnabled
                : Participant.IsAudioEnabled;
            _view.SetAudio(isAudioEnabled, isAudioEnabled && Participant.IsSpeaking);
            _view.SetConnectionQuality(Participant.ConnectionQuality);
            _view.SetHighlighted(highlightSpeaker && Participant.IsDominantSpeaker);
        }

        public void SetAudioMuted(bool muted)
        {
            if (_audioSource != null)
            {
                _audioSource.mute = muted;
            }
        }

        public void Dispose()
        {
            _videoBinding?.Dispose();
            _audioBinding?.Dispose();
            _videoBinding = null;
            _audioBinding = null;

            if (_audioSourceHost != null)
            {
                Object.Destroy(_audioSourceHost);
                _audioSourceHost = null;
                _audioSource = null;
            }

            Root.RemoveFromHierarchy();
        }

        private readonly VideoChatApp _app;
        private readonly ParticipantTileView _view;

        private IDisposable _videoBinding;
        private IDisposable _audioBinding;
        private GameObject _audioSourceHost;
        private AudioSource _audioSource;
        private Vector2Int _lastRequestedResolution;

        private static string GetDisplayName(IStreamVideoCallParticipant participant)
            => string.IsNullOrEmpty(participant.Name) ? participant.UserId : participant.Name;

        /// <summary>
        /// Request the video resolution that matches the rendered size to save bandwidth
        /// </summary>
        private void UpdateRequestedResolution()
        {
            var size = Root.layout.size * _app.UIScale;
            if (!(size.x > 0) || !(size.y > 0))
            {
                return;
            }

            var resolution = new Vector2Int(Mathf.RoundToInt(size.x), Mathf.RoundToInt(size.y));
            if (resolution == _lastRequestedResolution)
            {
                return;
            }

            _lastRequestedResolution = resolution;
            Participant.UpdateRequestedVideoResolution(new VideoResolution(resolution.x, resolution.y));
        }
    }
}
