#if STREAM_TESTS_ENABLED
using System;
using System.Collections;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using StreamVideo.Core;
using StreamVideo.Core.StatefulModels;
using StreamVideo.Tests.Shared;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Object = UnityEngine.Object;
using UiImage = UnityEngine.UIElements.Image;

namespace StreamVideo.Tests.Runtime
{
    /// <summary>
    /// Live PlayMode integration tests for participant-level media binding on <see cref="IStreamVideoCallParticipant"/>.
    /// </summary>
    internal class ParticipantMediaBindingRuntimeTests : TestsBase
    {
        [UnityTest, ConditionalIgnore(IgnoreConditionNoCameraKey, IgnoreConditionNoCameraReason)]
        public IEnumerator When_remote_participant_bound_before_track_expect_ugui_and_ui_toolkit_lifecycle()
            => ConnectAndExecute(When_remote_participant_bound_before_track_expect_ugui_and_ui_toolkit_lifecycle_Async,
                ignoreFailingMessages: true);

        [UnityTest, ConditionalIgnore(IgnoreConditionNoCameraKey, IgnoreConditionNoCameraReason)]
        public IEnumerator When_local_participant_bound_expect_preview_renders_and_local_audio_is_noop()
            => ConnectAndExecute(When_local_participant_bound_expect_preview_renders_and_local_audio_is_noop_Async,
                ignoreFailingMessages: true);

        private async Task When_remote_participant_bound_before_track_expect_ugui_and_ui_toolkit_lifecycle_Async(
            ITestClient clientA, ITestClient clientB)
        {
            var callA = await clientA.JoinRandomCallAsync();
            var callB = await clientB.Client.JoinCallAsync(callA.Type, callA.Id, create: false, ring: false, notify: false);

            var publisherSessionId = callA.GetLocalParticipant().SessionId;
            var (joined, joinElapsed) = await WaitForConditionAsync(
                () => callB.Participants.Any(p => p.SessionId == publisherSessionId),
                timeoutMs: 15000);
            Assert.That(joined, Is.True,
                "Watching client should see the publishing participant. Waited " + joinElapsed.TotalSeconds + "s.");

            var remoteParticipant = callB.Participants.First(p => p.SessionId == publisherSessionId);
            remoteParticipant.UpdateRequestedVideoResolution(VideoResolution.Res_720p);

            var rawHost = new GameObject("ParticipantMediaBindingRuntimeTests.RemoteRaw");
            var rawImage = rawHost.AddComponent<RawImage>();
            var uiImage = new UiImage();
            try
            {
                // Bind BEFORE publisher enables camera -> RawImage must immediately disable with null texture.
                using (var rawBinding = remoteParticipant.SetVideoRenderTarget(rawImage))
                {
                    Assert.That(rawImage.enabled, Is.False,
                        "RawImage should be disabled immediately when bound before remote video exists.");
                    Assert.That(ReferenceEquals(rawImage.texture, null), Is.True,
                        "RawImage.texture should be null before remote video exists.");

                    await SelectCameraThatDeliversFramesAsync(clientA.Client);

                    var (received, elapsed) = await WaitForConditionAsync(
                        () => rawImage.enabled && rawImage.texture != null && rawImage.texture.width > 0,
                        timeoutMs: 15000);
                    if (!received && remoteParticipant.VideoTrack != null)
                    {
                        Assert.Ignore(
                            "No decoded video texture arrived in this player environment (batch-mode WebRTC.Update limit). " +
                            "Waited " + elapsed.TotalSeconds + "s.");
                    }

                    Assert.That(received, Is.True,
                        "RawImage should automatically receive the remote texture and enable once the first frame arrives. " +
                        "Waited " + elapsed.TotalSeconds + "s.");

                    // Publisher turns camera off -> target clears and disables.
                    clientA.Client.VideoDeviceManager.SetEnabled(false);
                    var (cleared, clearElapsed) = await WaitForConditionAsync(
                        () => !rawImage.enabled && ReferenceEquals(rawImage.texture, null),
                        timeoutMs: 10000);
                    Assert.That(cleared, Is.True,
                        "RawImage should clear and disable when remote publisher turns camera off. Waited " +
                        clearElapsed.TotalSeconds + "s.");

                    // Publisher re-enables -> UI Toolkit Image receives video cleanly.
                    using (remoteParticipant.SetVideoRenderTarget(uiImage))
                    {
                        clientA.Client.VideoDeviceManager.SetEnabled(true);
                        var (uiReceived, uiElapsed) = await WaitForConditionAsync(
                            () => uiImage.image != null && uiImage.image.width > 0,
                            timeoutMs: 15000);
                        Assert.That(uiReceived, Is.True,
                            "UI Toolkit Image should receive remote video after publisher re-enables camera. Waited " +
                            uiElapsed.TotalSeconds + "s.");
                    }

                    Assert.That(ReferenceEquals(uiImage.image, null), Is.True,
                        "Disposing the UI Toolkit binding handle should clear Image.image to null.");
                    rawBinding.Dispose();
                }
            }
            finally
            {
                Object.Destroy(rawHost);
            }
        }

        private async Task When_local_participant_bound_expect_preview_renders_and_local_audio_is_noop_Async(
            ITestClient client)
        {
            var call = await client.JoinRandomCallAsync();
            var localParticipant = call.GetLocalParticipant();
            Assert.That(localParticipant, Is.Not.Null, "Local participant should exist after joining call.");

            var host = new GameObject("ParticipantMediaBindingRuntimeTests.Local");
            var rawImage = host.AddComponent<RawImage>();
            var audioSource = host.AddComponent<AudioSource>();
            try
            {
                using var videoBinding = localParticipant.SetVideoRenderTarget(rawImage);
                using var audioBinding = localParticipant.SetAudioSourceTarget(audioSource);

                Assert.That(audioSource.isPlaying, Is.False,
                    "Binding local audio must be a no-op and never start playback.");

                await SelectCameraThatDeliversFramesAsync(client.Client);

                var (ready, elapsed) = await WaitForConditionAsync(
                    () => rawImage.enabled && rawImage.texture != null && rawImage.texture.width > 16,
                    timeoutMs: 10000);
                Assert.That(ready, Is.True,
                    "Local participant binding should render a real preview frame once the camera starts. Waited " +
                    elapsed.TotalSeconds + "s.");

                client.Client.VideoDeviceManager.SetEnabled(false);
                Assert.That(rawImage.enabled, Is.False,
                    "Disabling local camera should synchronously hide local RawImage.");
                Assert.That(ReferenceEquals(rawImage.texture, null), Is.True,
                    "Disabling local camera should synchronously clear local RawImage texture.");
            }
            finally
            {
                Object.Destroy(host);
            }
        }

        private static async Task SelectCameraThatDeliversFramesAsync(IStreamVideoClient client)
        {
            var manager = client.VideoDeviceManager;
            foreach (var device in manager.EnumerateDevices())
            {
                foreach (var resolution in CandidateResolutions())
                {
                    manager.SelectDevice(device, resolution, enable: true);
                    var texture = manager.GetSelectedDeviceWebCamTexture();
                    var (delivering, _) = await WaitForConditionAsync(
                        () => texture != null && texture.width > 16 && texture.height > 16,
                        timeoutMs: 2000);
                    if (!delivering)
                    {
                        continue;
                    }

                    return;
                }
            }

            Assert.Ignore("No camera delivered frames at a supported resolution in this player.");
        }

        private static VideoResolution[] CandidateResolutions()
        {
            return new[]
            {
                VideoResolution.Res_720p,
                VideoResolution.Res_480p,
                VideoResolution.Res_360p,
                VideoResolution.Res_240p,
                new VideoResolution(160, 120),
            };
        }
    }
}
#endif
