using System;
using System.Threading.Tasks;
using StreamVideo.Core.StatefulModels;
using StreamVideo.Core.StatefulModels.Tracks;
using UnityEngine;
using UnityEngine.UI;

namespace StreamVideoDocsCodeSamples._03_guides
{
    internal class ScreensharingSamples
    {
        private async Task ShareThisDeviceAsync(IStreamCall call)
        {
            if (!call.IsScreenShareSupported)
            {
                Debug.Log("This platform cannot publish a screen share.");
                return;
            }

            await call.StartScreenShareAsync();
        }

        private Task StopSharingAsync(IStreamCall call) => call.StopScreenShareAsync();

        // Default participant-level binding: safe before or after the screen-share track arrives.
        private IDisposable BindScreenShareVideo(IStreamVideoCallParticipant participant, RawImage screenShareImage)
            => participant.SetScreenShareRenderTarget(screenShareImage);

        // Advanced track-level binding (also needed for separate remote screen-share audio).
        private void BindScreenShareTracks(IStreamVideoCallParticipant participant, RawImage screenShareImage,
            AudioSource screenShareAudio)
        {
            if (participant.IsScreenSharing && participant.ScreenShareTrack != null)
            {
                participant.ScreenShareTrack.SetRenderTarget(screenShareImage);
            }

            if (participant.ScreenShareAudioTrack != null)
            {
                participant.ScreenShareAudioTrack.SetAudioSourceTarget(screenShareAudio);
            }
        }

        private void OnParticipantTrackAdded(IStreamVideoCallParticipant participant, IStreamTrack track,
            RawImage cameraImage, AudioSource micAudio, RawImage screenShareImage, AudioSource screenShareAudio)
        {
            switch (track)
            {
                case StreamVideoTrack videoTrack:
                    videoTrack.SetRenderTarget(cameraImage);
                    break;
                case StreamAudioTrack audioTrack:
                    audioTrack.SetAudioSourceTarget(micAudio);
                    break;
                case StreamScreenShareTrack screenShareTrack:
                    screenShareTrack.SetRenderTarget(screenShareImage);
                    break;
                case StreamScreenShareAudioTrack screenShareAudioTrack:
                    screenShareAudioTrack.SetAudioSourceTarget(screenShareAudio);
                    break;
            }
        }
    }
}
