using System;
using System.Threading.Tasks;
using StreamVideo.Core;
using StreamVideo.Core.StatefulModels;
using StreamVideo.Core.StatefulModels.Tracks;
using StreamVideo.Libs;
using UnityEngine.UI;

namespace StreamVideoDocsCodeSamples.Other
{
    internal class GithubRepoCodeExamples
    {
        public async Task QuickStartAsync()
        {
            var client = StreamVideoClient.CreateDefaultClient();
            var tokenProvider = new StreamDependenciesFactory().CreateTokenProvider(
                userId => new Uri($"https://example.com/token?user_id={Uri.EscapeDataString(userId)}"));
            await client.ConnectUserAsync("api-key", "user-id", tokenProvider);
            var call = await client.JoinCallAsync(StreamCallType.Default, "my-call-id", create: true, ring: false, notify: false);

            foreach (var participant in call.Participants)
            {
                foreach (var track in participant.GetTracks())
                {
                    BindTrack(participant, track);
                }

                participant.TrackAdded += BindTrack;
            }

            await client.VideoDeviceManager.RequestCapturePermissionAsync();
            await client.AudioDeviceManager.RequestCapturePermissionAsync();
        }

        private void BindTrack(IStreamVideoCallParticipant participant, IStreamTrack track)
        {
            if (ReferenceEquals(track, participant.ScreenShareTrack) ||
                ReferenceEquals(track, participant.ScreenShareAudioTrack))
            {
                return;
            }

            if (track is StreamVideoTrack videoTrack)
            {
                videoTrack.SetRenderTarget(_rawImage);
            }
        }

        private RawImage _rawImage;
    }
}
