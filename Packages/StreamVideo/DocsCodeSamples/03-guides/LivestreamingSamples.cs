using StreamVideo.Core;
using StreamVideo.Core.Models;
using UnityEngine;

namespace StreamVideoDocsCodeSamples._03_guides
{
    internal class LivestreamingSamples
    {
        public async void GoLiveAndStop()
        {
            var call = await _client.JoinCallAsync(
                StreamCallType.Livestream,
                "my-livestream-id",
                create: true,
                ring: false,
                notify: false);

            if (call.Backstage && call.HasPermissions(OwnCapability.JoinBackstage))
            {
                await call.GoLiveAsync();
            }

            await call.StopLiveAsync();
        }

        public async void Recording()
        {
            var call = _client.ActiveCall;
            call.RecordingStarted += () => Debug.Log("Recording started");
            call.RecordingStopped += () => Debug.Log("Recording stopped");

            await call.StartRecordingAsync();

            Debug.Log(call.Recording);

            await call.StopRecordingAsync();
        }

        public async void Hls()
        {
            var call = _client.ActiveCall;
            await call.StartHLSAsync();

            var playlistUrl = call.Egress?.Hls?.PlaylistUrl;
            Debug.Log($"HLS playlist URL: {playlistUrl}");

            await call.StopHLSAsync();
        }

        private IStreamVideoClient _client;
    }
}
