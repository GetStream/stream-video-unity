using System;
using StreamVideo.Core.StatefulModels;
using UnityEngine;
using UnityEngine.UI;

namespace StreamVideoDocsCodeSamples._01_basics
{
    internal class ParticipantView : MonoBehaviour
    {
        // This is how we'll identify that this view belongs to a specific participant
        public string SessionId => _participant.SessionId;

        // Call this method to setup view for a participant (works for both local and remote participants)
        public void Init(IStreamVideoCallParticipant participant)
        {
            if (_participant != null)
            {
                Debug.LogError("Participant view already initialized.");
                return;
            }

            _participant = participant ?? throw new ArgumentNullException(nameof(participant));

            // The SDK manages track arrival, first-frame readiness, camera-off hiding, server-pause hold,
            // local preview, and track replacement across reconnects.
            _videoBinding = _participant.SetVideoRenderTarget(_video);

            if (_audioSource != null)
            {
                // Plays remote participant audio; safe no-op for the local participant.
                _audioBinding = _participant.SetAudioSourceTarget(_audioSource);
            }

            _name.text = _participant.Name;
        }

        public void OnDestroy()
        {
            _videoBinding?.Dispose();
            _audioBinding?.Dispose();
            _videoBinding = null;
            _audioBinding = null;
        }

        [SerializeField]
        private Text _name; // This will show participant name

        [SerializeField]
        private RawImage _video; // This will show participant video

        [SerializeField]
        private AudioSource _audioSource; // This will play participant audio

        private IStreamVideoCallParticipant _participant;
        private IDisposable _videoBinding;
        private IDisposable _audioBinding;
    }
}
