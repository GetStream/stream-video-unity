using StreamVideo.Core.StatefulModels;
using StreamVideo.Core.StatefulModels.Tracks;
using UnityEngine.UI;

namespace StreamVideoDocsCodeSamples._03_guides
{
    internal class ScreensharingSamples
    {
        private void BindScreenShare(IStreamVideoCallParticipant participant, RawImage screenShareImage)
        {
            if (participant.IsScreenSharing && participant.ScreenShareTrack is StreamVideoTrack screenTrack)
            {
                screenTrack.SetRenderTarget(screenShareImage);
            }
        }
    }
}
