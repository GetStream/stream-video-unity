using StreamVideo.Core;
using StreamVideo.Core.Models;
using StreamVideo.Core.StatefulModels;
using UnityEngine;

namespace StreamVideoDocsCodeSamples._03_guides
{
    internal class LivestreamingSamples
    {
        public async void HostBackstageGoLiveAndStop()
        {
            var call = await _client.JoinCallAsync(
                StreamCallType.Livestream,
                "my-livestream-id",
                new JoinCallOptions { Create = true });

            // Camera and microphone stay customer-controlled. Join does not publish by itself.
            _client.VideoDeviceManager.SetEnabled(true);
            _client.AudioDeviceManager.SetEnabled(true);

            if (call.Backstage && call.HasPermissions(OwnCapability.JoinBackstage))
            {
                await call.GoLiveAsync();
                // Optional: await call.GoLiveAsync(new GoLiveOptions { StartHls = true, StartRecording = true });
            }

            await call.StopLiveAsync();
        }

        public async void WatchThenJoinAsViewer()
        {
            // GetCallAsync watches the call. Backstage, join-ahead, and ParticipantCount stay current.
            var watched = await _client.GetCallAsync(StreamCallType.Livestream, "my-livestream-id");
            Debug.Log($"Join ahead seconds: {watched.JoinAheadTimeSeconds}");
            Debug.Log($"Watching participants: {watched.ParticipantCount?.Total}");

            watched.LiveStarted += () => Debug.Log("Livestream is live");

            while (watched.Backstage)
            {
                await System.Threading.Tasks.Task.Delay(500);
            }

            // Viewers do not enable camera or microphone.
            var call = await _client.JoinCallAsync(
                StreamCallType.Livestream,
                "my-livestream-id");

            Debug.Log($"Joined live call. Backstage: {call.Backstage}");
        }

        public async void StopWatchingWithoutJoining()
        {
            var watched = await _client.GetCallAsync(StreamCallType.Livestream, "my-livestream-id");
            if (watched == null)
            {
                return;
            }

            // Stop watching if the user leaves the lobby screen without joining, so the call
            // stops receiving updates and is not restored after coordinator reconnects.
            watched.StopWatching();
        }

        public void SetAndroidViewerAudioMode()
        {
            // Call before joining. Hosts typically keep VoiceCommunication.
            _client.SetAndroidAudioUsageMode(AndroidAudioUsageMode.Media);
        }

        public async void Recording()
        {
            var call = _client.ActiveCall;
            call.RecordingStarted += evt => Debug.Log($"Recording started: {evt.RecordingType}");
            call.RecordingStopped += evt => Debug.Log($"Recording stopped: {evt.RecordingType}");
            call.RecordingReady += recording =>
                Debug.Log($"Recording ready ({recording.RecordingType}): {recording.Filename}");
            call.RecordingFailed += evt => Debug.Log($"Recording failed: {evt.RecordingType}");

            await call.StartRecordingAsync();

            Debug.Log(call.Recording);

            await call.StopRecordingAsync();

            var recordings = await call.ListRecordingsAsync();
            foreach (var recording in recordings)
            {
                Debug.Log($"Recording file ({recording.RecordingType}, session {recording.SessionId}): {recording.Filename}");
            }
        }

        public async void Hls()
        {
            var call = _client.ActiveCall;
            call.HLSBroadcastingStarted += () =>
                Debug.Log($"HLS started. Status: {call.Egress?.Hls?.Status}");
            call.HLSBroadcastingStopped += () => Debug.Log("HLS stopped");
            call.HLSBroadcastingFailed += () => Debug.Log("HLS failed");

            await call.StartHLSAsync();

            // The playlist URL can still be empty until the first segment. Prefer the started event or Status == running.
            var playlistUrl = call.Egress?.Hls?.PlaylistUrl;
            Debug.Log($"HLS playlist present: {!string.IsNullOrEmpty(playlistUrl)}");

            await call.StopHLSAsync();
        }

        private IStreamVideoClient _client;
    }
}
