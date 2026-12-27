using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using StreamVideo.Core;
using StreamVideo.Core.Models;
using StreamVideo.Core.StatefulModels;
using StreamVideo.Libs;
using UnityEngine;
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
            var call = await client.JoinCallAsync(StreamCallType.Default, "my-call-id", new JoinCallOptions { Create = true });

            foreach (var participant in call.Participants)
            {
                // Give each participant its own RawImage; dispose the handle when its view is destroyed or recycled
                var participantImage = CreateParticipantRawImage(participant);
                _bindings.Add(participant.SetVideoRenderTarget(participantImage));
            }

            await client.VideoDeviceManager.RequestCapturePermissionAsync();
            await client.AudioDeviceManager.RequestCapturePermissionAsync();
        }

        public void DisposeBindings()
        {
            foreach (var binding in _bindings)
            {
                binding.Dispose();
            }

            _bindings.Clear();
        }

        private RawImage CreateParticipantRawImage(IStreamVideoCallParticipant participant)
            => new GameObject(participant.SessionId).AddComponent<RawImage>();

        private readonly List<IDisposable> _bindings = new List<IDisposable>();
    }
}
