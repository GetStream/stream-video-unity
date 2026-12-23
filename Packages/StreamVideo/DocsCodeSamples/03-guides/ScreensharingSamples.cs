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

        private void BindScreenShare(IStreamVideoCallParticipant participant, RawImage screenShareImage,
            AudioSource screenShareAudio)
        {
            if (participant.IsScreenSharing && participant.ScreenShareTrack is StreamVideoTrack screenTrack)
            {
                screenTrack.SetRenderTarget(screenShareImage);
            }

            if (participant.ScreenShareAudioTrack is StreamAudioTrack shareAudio)
            {
                shareAudio.SetAudioSourceTarget(screenShareAudio);
            }
        }
    }
}
