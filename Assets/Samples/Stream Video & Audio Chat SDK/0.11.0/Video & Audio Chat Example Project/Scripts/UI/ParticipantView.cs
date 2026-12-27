using System;
using System.Collections.Generic;
using StreamVideo.Core;
using StreamVideo.Core.StatefulModels;
using StreamVideo.Core.StatefulModels.Tracks;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace StreamVideo.ExampleProject.UI
{
    public class ParticipantView : MonoBehaviour
    {
        public IStreamVideoCallParticipant Participant { get; private set; }

        public void Init(IStreamVideoCallParticipant participant, StreamVideoManager videoManager)
        {
            _videoManager = videoManager ?? throw new ArgumentNullException(nameof(videoManager));

            if (Participant != null)
            {
                throw new NotSupportedException("reusing participant view for new participant is not supported yet");
            }

            Participant = participant ?? throw new ArgumentNullException(nameof(participant));

            OnIsSpeakingChanged(Participant.IsSpeaking);
            OnAudioLevelChanged(Participant.AudioLevel);

            // Bind camera (local preview or remote), screen share, and remote audio through the same participant API.
            _videoBinding = Participant.SetVideoRenderTarget(_video);
            _screenShareBinding = Participant.SetScreenShareRenderTarget(GetOrCreateScreenShareTarget());
            _audioSource = gameObject.AddComponent<AudioSource>();
            _audioBinding = Participant.SetAudioSourceTarget(_audioSource);

            // TrackAdded is still used here for app-specific local mute state re-application and screen-share audio.
            foreach (var track in Participant.GetTracks())
            {
                HandleTrack(Participant, track, source: "GetTracks");
            }

            Participant.TrackAdded += OnParticipantTrackAdded;
            Participant.AudioLevelChanged += OnAudioLevelChanged;
            Participant.IsSpeakingChanged += OnIsSpeakingChanged;

            _name.text = Participant.Name;
        }

        public void UpdateIsDominantSpeaker(bool isDominantSpeaker)
        {
            var frameColor = isDominantSpeaker ? _dominantSpeakerFrameColor : _defaultSpeakerFrameColor;
            _videoFrame.color = frameColor;
        }

        // Called by Unity Engine
        protected void Awake()
        {
            _videoRectTransform = _video.GetComponent<RectTransform>();
            _muteLocallyToggleButton.onClick.AddListener(OnMuteLocallyToggleClicked);
        }

        // Called by Unity Engine
        protected void Update()
        {
            CropVideoToFillRect();

            var rect = _videoRectTransform.rect;
            var videoRenderedSize = new Vector2(rect.width, rect.height);
            var forcedRequestedSize = new Vector2(_forceRequestedResolutionWidth, _forceRequestedResolutionHeight);
            var finalRequestedSize = _forceRequestedResolution ? forcedRequestedSize : videoRenderedSize;

            if (_lastRequestedResolution != finalRequestedSize)
            {
                _lastRequestedResolution = finalRequestedSize;
                var videoResolution = new VideoResolution((int)finalRequestedSize.x, (int)finalRequestedSize.y);

                // To optimize bandwidth we always request the video resolution that matches what we're actually rendering
                Participant.UpdateRequestedVideoResolution(videoResolution);
                Debug.Log($"Rendered resolution changed for participant `{Participant.UserId}`. Requested video resolution update to: {videoResolution}");
            }
        }

        // Called by Unity Engine
        protected void OnDestroy()
        {
            _videoBinding?.Dispose();
            _screenShareBinding?.Dispose();
            _audioBinding?.Dispose();
            _videoBinding = null;
            _screenShareBinding = null;
            _audioBinding = null;

            if (Participant != null)
            {
                Participant.TrackAdded -= OnParticipantTrackAdded;
                Participant.AudioLevelChanged -= OnAudioLevelChanged;
                Participant.IsSpeakingChanged -= OnIsSpeakingChanged;
            }
        }

        [SerializeField]
        private TMP_Text _name;

        [SerializeField]
        private RawImage _video;

        [SerializeField]
        private RawImage _videoFrame;

        [SerializeField]
        private Color32 _dominantSpeakerFrameColor;

        [SerializeField]
        private Color32 _defaultSpeakerFrameColor;

        [SerializeField]
        private bool _forceRequestedResolution = false;

        [SerializeField]
        private int _forceRequestedResolutionWidth = 300;

        [SerializeField]
        private int _forceRequestedResolutionHeight = 300;

        [SerializeField]
        private GameObject _isMutedIcon;

        [SerializeField]
        private Button _muteLocallyToggleButton;

        [SerializeField]
        private TMP_Text _audioLevel;

        [SerializeField]
        private GameObject _isSpeakingIcon;

        private IDisposable _videoBinding;
        private IDisposable _screenShareBinding;
        private IDisposable _audioBinding;
        private AudioSource _audioSource;
        private AudioSource _screenShareAudioSource;
        private RawImage _screenShareTarget;
        private RectTransform _videoRectTransform;
        private Vector2 _lastRequestedResolution;
        private StreamVideoManager _videoManager;
        private readonly HashSet<IStreamTrack> _processedTracks = new HashSet<IStreamTrack>();

        /// <summary>
        /// Video is upright, so its aspect ratio changes at runtime (e.g. when a mobile user rotates the device or switches cameras).
        /// The texture can also be resized in place, so we check its size every frame instead of only when it's assigned.
        /// We crop the video edges so it fills the whole rect without being stretched
        /// </summary>
        private void CropVideoToFillRect()
        {
            var texture = _video.texture;
            var rect = _videoRectTransform.rect;
            if (texture == null || texture.width <= 0 || texture.height <= 0 || rect.width <= 0 || rect.height <= 0)
            {
                return;
            }

            var textureAspectRatio = (float)texture.width / texture.height;
            var rectAspectRatio = rect.width / rect.height;
            var visibleSize = textureAspectRatio > rectAspectRatio
                ? new Vector2(rectAspectRatio / textureAspectRatio, 1)
                : new Vector2(1, textureAspectRatio / rectAspectRatio);

            _video.uvRect = new Rect((Vector2.one - visibleSize) / 2, visibleSize);
        }

        private RawImage GetOrCreateScreenShareTarget()
        {
            if (_screenShareTarget != null)
            {
                return _screenShareTarget;
            }

            var host = new GameObject("ScreenShare", typeof(RectTransform));
            host.transform.SetParent(_video.transform, false);
            var rect = host.GetComponent<RectTransform>();
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
            _screenShareTarget = host.AddComponent<RawImage>();
            _screenShareTarget.raycastTarget = false;
            return _screenShareTarget;
        }

        private void OnParticipantTrackAdded(IStreamVideoCallParticipant participant, IStreamTrack track)
            => HandleTrack(participant, track, source: "TrackAdded");

        private void HandleTrack(IStreamVideoCallParticipant participant, IStreamTrack track, string source)
        {
            if (!_processedTracks.Add(track))
            {
                return;
            }

            switch (track)
            {
                case StreamAudioTrack streamAudioTrack:
                    // Apply cached local mute state in case participant rejoined
                    if (_videoManager.IsParticipantMutedLocally(participant))
                    {
                        streamAudioTrack.MuteLocally();
                        UpdateMuteIcon();
                    }

                    break;

                case StreamScreenShareAudioTrack screenShareAudioTrack:
                    if (_screenShareAudioSource == null)
                    {
                        _screenShareAudioSource = gameObject.AddComponent<AudioSource>();
                    }

                    screenShareAudioTrack.SetAudioSourceTarget(_screenShareAudioSource);
                    break;
            }
        }

        private void OnMuteLocallyToggleClicked()
        {
            if (Participant == null)
            {
                return;
            }

            var isMuted = _videoManager.IsParticipantMutedLocally(Participant);
            var newIsMuted = !isMuted;

            var actionLabel = newIsMuted ? "Muted" : "Unmuted";
            Debug.Log(actionLabel + " participant with user ID: " + Participant.UserId);

            if (newIsMuted)
            {
                _videoManager.MuteLocally(Participant);
            }
            else
            {
                _videoManager.UnmuteLocally(Participant);
            }

            UpdateMuteIcon();
        }

        private void UpdateMuteIcon()
        {
            var isMuted = _videoManager.IsParticipantMutedLocally(Participant);
            _isMutedIcon.SetActive(isMuted);
        }

        private void OnIsSpeakingChanged(bool isSpeaking)
        {
            _isSpeakingIcon.SetActive(isSpeaking);
        }

        private void OnAudioLevelChanged(float audioLevel)
        {
            _audioLevel.text = audioLevel.ToString();
        }
    }
}
