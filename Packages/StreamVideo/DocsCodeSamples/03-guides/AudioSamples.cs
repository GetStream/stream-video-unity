using System.Collections.Generic;
using StreamVideo.Core;
using UnityEngine;
using StreamVideo.Core.StatefulModels;
using StreamVideo.Core.StatefulModels.Tracks;

namespace StreamVideoDocsCodeSamples._03_guides
{
    internal class AudioSamples
    {
        public void SetAndroidVoiceCommunication()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            _client.SetAndroidAudioUsageMode(AndroidAudioUsageMode.VoiceCommunication);
#endif
        }

        public void PauseAndResumeMobilePlayback()
        {
            _client.PauseMobileAudioPlayback();
            _client.ResumeMobileAudioPlayback();
        }

        private readonly HashSet<string> _locallyMutedUserIds = new HashSet<string>();

        private void OnParticipantTrackAdded(IStreamVideoCallParticipant participant, IStreamTrack track)
        {
            if (track is StreamAudioTrack audioTrack && _locallyMutedUserIds.Contains(participant.UserId))
            {
                audioTrack.MuteLocally();
            }
        }

        public void ConfigureAudioProcessingModule()
        {
            _client.SetAudioProcessingModule(
                enabled: true,
                echoCancellationEnabled: true,
                autoGainEnabled: true,
                noiseSuppressionEnabled: true,
                noiseSuppressionLevel: 2);

            _client.GetAudioProcessingModuleConfig(
                out var enabled,
                out var echoCancellation,
                out var autoGain,
                out var noiseSuppression,
                out var noiseSuppressionLevel);
            Debug.Log($"{enabled} {echoCancellation} {autoGain} {noiseSuppression} {noiseSuppressionLevel}");
        }

        private IStreamVideoClient _client;
    }
}
