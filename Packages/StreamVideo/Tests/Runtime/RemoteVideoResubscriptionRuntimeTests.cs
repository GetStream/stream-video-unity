#if STREAM_TESTS_ENABLED
using System;
using System.Collections;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using StreamVideo.Core;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Core.StatefulModels;
using StreamVideo.Core.StatefulModels.Tracks;
using StreamVideo.Tests.Shared;
using Unity.WebRTC;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

namespace StreamVideo.Tests.Runtime
{
    /// <summary>
    /// Live-SFU PlayMode integration tests verifying remote camera video track recovery on
    /// <see cref="RtcSession"/> and <see cref="IStreamVideoCallParticipant"/> after <c>UpdateSubscriptions</c>
    /// unsubscribe RPCs settle on Stream's real SFU.
    /// </summary>
    internal class RemoteVideoResubscriptionRuntimeTests : TestsBase
    {
        [UnityTest, ConditionalIgnore(IgnoreConditionNoCameraKey, IgnoreConditionNoCameraReason)]
        public IEnumerator When_remote_publisher_disables_and_reenables_video_after_unsubscribe_expect_video_track_and_frames_recover()
            => ConnectAndExecute(
                When_remote_publisher_disables_and_reenables_video_after_unsubscribe_expect_video_track_and_frames_recover_Async,
                ignoreFailingMessages: true);

        [UnityTest, ConditionalIgnore(IgnoreConditionNoCameraKey, IgnoreConditionNoCameraReason)]
        public IEnumerator When_remote_publisher_suspends_and_resumes_video_for_background_pause_expect_video_track_and_frames_recover()
            => ConnectAndExecute(
                When_remote_publisher_suspends_and_resumes_video_for_background_pause_expect_video_track_and_frames_recover_Async,
                ignoreFailingMessages: true);

        [UnityTest, ConditionalIgnore(IgnoreConditionNoCameraKey, IgnoreConditionNoCameraReason)]
        public IEnumerator When_incoming_video_preference_disabled_and_reenabled_after_unsubscribe_expect_video_track_and_frames_recover()
            => ConnectAndExecute(
                When_incoming_video_preference_disabled_and_reenabled_after_unsubscribe_expect_video_track_and_frames_recover_Async,
                ignoreFailingMessages: true);

        [UnityTest, ConditionalIgnore(IgnoreConditionNoCameraKey, IgnoreConditionNoCameraReason)]
        public IEnumerator When_repeated_remote_video_unsubscribe_cycles_occur_expect_track_and_frames_recover_every_cycle()
            => ConnectAndExecute(
                When_repeated_remote_video_unsubscribe_cycles_occur_expect_track_and_frames_recover_every_cycle_Async,
                ignoreFailingMessages: true);

        private async Task
            When_remote_publisher_disables_and_reenables_video_after_unsubscribe_expect_video_track_and_frames_recover_Async(
                ITestClient clientA, ITestClient clientB)
        {
            using var context = await StartTwoClientVideoCallAsync(clientA, clientB);
            try
            {
                clientA.Client.VideoDeviceManager.SetEnabled(false);

                await WaitForRemoteClearedAndUnsubscribedAsync(
                    clientB.Client, context.RemotePublisher, context.RawImage, expectedPublisherVideoEnabled: false);

                var trackAddedBefore = context.TrackAddedCount;
                var baselineFrames = await GetInboundVideoFramesDecodedAsync(clientB.Client);

                clientA.Client.VideoDeviceManager.SetEnabled(true);

                await AssertVideoRecoveredAsync(
                    clientB.Client,
                    context.RemotePublisher,
                    context.RawImage,
                    () => context.TrackAddedCount,
                    trackAddedBefore,
                    baselineFrames,
                    context.InitialTextureRendered,
                    "after remote publisher re-enabled camera past SFU unsubscribe");
            }
            finally
            {
                clientA.Client.VideoDeviceManager.SetEnabled(false);
            }
        }

        private async Task
            When_remote_publisher_suspends_and_resumes_video_for_background_pause_expect_video_track_and_frames_recover_Async(
                ITestClient clientA, ITestClient clientB)
        {
            var publisherSession = GetRtcSession(clientA.Client);
            using var context = await StartTwoClientVideoCallAsync(clientA, clientB);
            try
            {
                // Mirrors mobile OnApplicationPause(true): publisher video is suspended on the SFU while
                // VideoDeviceManager.IsEnabled and localParticipant.IsVideoEnabled stay true.
                publisherSession.SetPublisherVideoSuspended(true);
                Assert.That(clientA.Client.VideoDeviceManager.IsEnabled, Is.True,
                    "Precondition: background video suspension must keep VideoDeviceManager.IsEnabled true.");
                Assert.That(context.CallA.GetLocalParticipant().IsVideoEnabled, Is.True,
                    "Precondition: background video suspension must keep local IsVideoEnabled true.");

                await WaitForRemoteClearedAndUnsubscribedAsync(
                    clientB.Client, context.RemotePublisher, context.RawImage, expectedPublisherVideoEnabled: false);

                var trackAddedBefore = context.TrackAddedCount;
                var baselineFrames = await GetInboundVideoFramesDecodedAsync(clientB.Client);

                publisherSession.SetPublisherVideoSuspended(false);

                await AssertVideoRecoveredAsync(
                    clientB.Client,
                    context.RemotePublisher,
                    context.RawImage,
                    () => context.TrackAddedCount,
                    trackAddedBefore,
                    baselineFrames,
                    context.InitialTextureRendered,
                    "after remote publisher resumed from background video suspension");
            }
            finally
            {
                publisherSession.SetPublisherVideoSuspended(false);
            }
        }

        private async Task
            When_incoming_video_preference_disabled_and_reenabled_after_unsubscribe_expect_video_track_and_frames_recover_Async(
                ITestClient clientA, ITestClient clientB)
        {
            using var context = await StartTwoClientVideoCallAsync(clientA, clientB);
            try
            {
                // Cycle 1: Disabled -> settle unsubscribe RPC -> Enabled.
                context.RemotePublisher.SetIncomingVideoPreference(IncomingVideoPreference.Disabled);

                await WaitForRemoteClearedAndUnsubscribedAsync(
                    clientB.Client, context.RemotePublisher, context.RawImage, expectedPublisherVideoEnabled: true);

                var trackAddedBeforeEnabled = context.TrackAddedCount;
                var baselineFramesForEnabled = await GetInboundVideoFramesDecodedAsync(clientB.Client);

                context.RemotePublisher.SetIncomingVideoPreference(IncomingVideoPreference.Enabled);

                await AssertVideoRecoveredAsync(
                    clientB.Client,
                    context.RemotePublisher,
                    context.RawImage,
                    () => context.TrackAddedCount,
                    trackAddedBeforeEnabled,
                    baselineFramesForEnabled,
                    context.InitialTextureRendered,
                    "after SetIncomingVideoPreference(Disabled -> Enabled)");

                // Cycle 2: Disabled -> settle unsubscribe RPC -> Auto.
                context.RemotePublisher.SetIncomingVideoPreference(IncomingVideoPreference.Disabled);

                await WaitForRemoteClearedAndUnsubscribedAsync(
                    clientB.Client, context.RemotePublisher, context.RawImage, expectedPublisherVideoEnabled: true);

                var trackAddedBeforeAuto = context.TrackAddedCount;
                var baselineFramesForAuto = await GetInboundVideoFramesDecodedAsync(clientB.Client);

                context.RemotePublisher.SetIncomingVideoPreference(IncomingVideoPreference.Auto);

                await AssertVideoRecoveredAsync(
                    clientB.Client,
                    context.RemotePublisher,
                    context.RawImage,
                    () => context.TrackAddedCount,
                    trackAddedBeforeAuto,
                    baselineFramesForAuto,
                    context.InitialTextureRendered,
                    "after SetIncomingVideoPreference(Disabled -> Auto)");
            }
            finally
            {
                context.RemotePublisher.SetIncomingVideoPreference(IncomingVideoPreference.Auto);
            }
        }

        private async Task
            When_repeated_remote_video_unsubscribe_cycles_occur_expect_track_and_frames_recover_every_cycle_Async(
                ITestClient clientA, ITestClient clientB)
        {
            var publisherSession = GetRtcSession(clientA.Client);
            using var context = await StartTwoClientVideoCallAsync(clientA, clientB);
            try
            {
                // Cycle 1: remote publisher camera disable -> enable.
                clientA.Client.VideoDeviceManager.SetEnabled(false);
                await WaitForRemoteClearedAndUnsubscribedAsync(
                    clientB.Client, context.RemotePublisher, context.RawImage, expectedPublisherVideoEnabled: false);

                var trackAdded1 = context.TrackAddedCount;
                var baselineFrames1 = await GetInboundVideoFramesDecodedAsync(clientB.Client);
                clientA.Client.VideoDeviceManager.SetEnabled(true);
                await AssertVideoRecoveredAsync(
                    clientB.Client,
                    context.RemotePublisher,
                    context.RawImage,
                    () => context.TrackAddedCount,
                    trackAdded1,
                    baselineFrames1,
                    context.InitialTextureRendered,
                    "on cycle 1 (publisher SetEnabled false -> true)");

                // Cycle 2: local subscriber preference Disabled -> Enabled.
                context.RemotePublisher.SetIncomingVideoPreference(IncomingVideoPreference.Disabled);
                await WaitForRemoteClearedAndUnsubscribedAsync(
                    clientB.Client, context.RemotePublisher, context.RawImage, expectedPublisherVideoEnabled: true);

                var trackAdded2 = context.TrackAddedCount;
                var baselineFrames2 = await GetInboundVideoFramesDecodedAsync(clientB.Client);
                context.RemotePublisher.SetIncomingVideoPreference(IncomingVideoPreference.Enabled);
                await AssertVideoRecoveredAsync(
                    clientB.Client,
                    context.RemotePublisher,
                    context.RawImage,
                    () => context.TrackAddedCount,
                    trackAdded2,
                    baselineFrames2,
                    context.InitialTextureRendered,
                    "on cycle 2 (preference Disabled -> Enabled)");

                // Cycle 3: remote publisher background suspend -> resume.
                publisherSession.SetPublisherVideoSuspended(true);
                await WaitForRemoteClearedAndUnsubscribedAsync(
                    clientB.Client, context.RemotePublisher, context.RawImage, expectedPublisherVideoEnabled: false);

                var trackAdded3 = context.TrackAddedCount;
                var baselineFrames3 = await GetInboundVideoFramesDecodedAsync(clientB.Client);
                publisherSession.SetPublisherVideoSuspended(false);
                await AssertVideoRecoveredAsync(
                    clientB.Client,
                    context.RemotePublisher,
                    context.RawImage,
                    () => context.TrackAddedCount,
                    trackAdded3,
                    baselineFrames3,
                    context.InitialTextureRendered,
                    "on cycle 3 (publisher background suspend -> resume)");
            }
            finally
            {
                publisherSession.SetPublisherVideoSuspended(false);
                clientA.Client.VideoDeviceManager.SetEnabled(false);
                context.RemotePublisher.SetIncomingVideoPreference(IncomingVideoPreference.Auto);
            }
        }

        private static async Task<VideoCallTestContext> StartTwoClientVideoCallAsync(
            ITestClient clientA, ITestClient clientB)
        {
            var callA = await clientA.JoinRandomCallAsync();
            var callB = await clientB.Client.JoinCallAsync(
                callA.Type, callA.Id, create: false, ring: false, notify: false);

            var publisherSessionId = callA.GetLocalParticipant().SessionId;
            var (joined, joinElapsed) = await WaitForConditionAsync(
                () => callB.Participants.Any(p => p.SessionId == publisherSessionId),
                timeoutMs: SignalingTimeoutMs);
            Assert.That(joined, Is.True,
                "Subscriber client should see the publishing participant. Waited " + joinElapsed.TotalSeconds + "s.");

            var remotePublisher = callB.Participants.First(p => p.SessionId == publisherSessionId);
            remotePublisher.UpdateRequestedVideoResolution(VideoResolution.Res_480p);

            var host = new GameObject("RemoteVideoResubscriptionRuntimeTests.RemoteRaw");
            var rawImage = host.AddComponent<RawImage>();
            var context = new VideoCallTestContext(clientA.Client, callA, remotePublisher, host, rawImage);

            try
            {
                await TestUtils.SelectCameraThatDeliversFramesAsync(clientA.Client);

                var (trackArrived, trackElapsed) = await WaitForConditionAsync(
                    () => remotePublisher.IsVideoEnabled
                          && remotePublisher.VideoTrack != null
                          && remotePublisher.VideoTrack.IsEnabled,
                    timeoutMs: MediaTimeoutMs);
                Assert.That(trackArrived, Is.True,
                    "Precondition: subscriber should receive initial remote VideoTrack. Waited " +
                    trackElapsed.TotalSeconds + "s.");

                var initialFrames = await WaitForInboundVideoFramesDecodedAsync(
                    clientB.Client,
                    minimumFramesDecoded: MinDecodedFramesDelta,
                    timeoutMs: MediaTimeoutMs);
                Assert.That(initialFrames, Is.GreaterThanOrEqualTo(MinDecodedFramesDelta),
                    "Precondition: subscriber should decode initial remote video RTP frames before unsubscribe.");

                var (rendered, renderElapsed) = await WaitForConditionAsync(
                    () => rawImage.enabled && rawImage.texture != null && rawImage.texture.width > 0,
                    timeoutMs: InitialTextureTimeoutMs);
                if (!rendered)
                {
                    if (Application.isBatchMode)
                    {
                        Debug.LogWarning(
                            "[RemoteVideoResubscriptionRuntimeTests] Initial RawImage texture upload did not occur in batch mode " +
                            "(WebRTC.Update WaitForEndOfFrame limit); continuing with VideoTrack and inbound RTP assertions.");
                    }
                    else
                    {
                        Assert.Fail(
                            "Precondition: RawImage should render initial remote video texture. Waited " +
                            renderElapsed.TotalSeconds + "s.");
                    }
                }

                context.InitialTextureRendered = rendered;

                // Let any initial join/resolution UpdateSubscriptions RPC settle before starting unsubscribe checks.
                var subscriberSession = GetRtcSession(clientB.Client);
                await TestUtils.WaitUntilAsync(
                    () => !subscriberSession.HasPendingTrackSubscriptionSync,
                    "Initial subscriber UpdateSubscriptions RPC should settle before unsubscribe test.",
                    timeoutMs: SignalingTimeoutMs);

                return context;
            }
            catch
            {
                context.Dispose();
                throw;
            }
        }

        private static async Task WaitForRemoteClearedAndUnsubscribedAsync(
            IStreamVideoClient subscriberClient,
            IStreamVideoCallParticipant remotePublisher,
            RawImage rawImage,
            bool expectedPublisherVideoEnabled)
        {
            var (cleared, clearElapsed) = await WaitForConditionAsync(
                () => remotePublisher.IsVideoEnabled == expectedPublisherVideoEnabled
                      && remotePublisher.VideoTrack == null
                      && !rawImage.enabled
                      && ReferenceEquals(rawImage.texture, null),
                timeoutMs: SignalingTimeoutMs);
            Assert.That(cleared, Is.True,
                $"Remote video should clear (expected IsVideoEnabled={expectedPublisherVideoEnabled}, VideoTrack=null, RawImage disabled/null). " +
                $"Actual IsVideoEnabled={remotePublisher.IsVideoEnabled}, VideoTrack={(remotePublisher.VideoTrack != null)}, " +
                $"rawEnabled={rawImage.enabled}, rawTextureNull={ReferenceEquals(rawImage.texture, null)}. Waited {clearElapsed.TotalSeconds}s.");

            await TestUtils.WaitForUnsubscribeRpcToSettleAsync(
                subscriberClient,
                remotePublisher,
                timeoutMs: SignalingTimeoutMs,
                postRpcSettleDelayMs: PostUnsubscribeSettleDelayMs);

            Assert.That(remotePublisher.IsVideoEnabled, Is.EqualTo(expectedPublisherVideoEnabled),
                "Remote IsVideoEnabled should match expected publisher state after unsubscribe settles.");
            Assert.That(rawImage.enabled, Is.False,
                "RawImage must stay disabled while unsubscribed.");
            Assert.That(ReferenceEquals(rawImage.texture, null), Is.True,
                "RawImage.texture must stay null while unsubscribed.");
        }

        private static async Task AssertVideoRecoveredAsync(
            IStreamVideoClient subscriberClient,
            IStreamVideoCallParticipant remotePublisher,
            RawImage rawImage,
            Func<int> getTrackAddedCount,
            int trackAddedBefore,
            ulong baselineFramesDecoded,
            bool expectRenderedTexture,
            string contextDescription)
        {
            var (trackRecovered, trackElapsed) = await WaitForConditionAsync(
                () => remotePublisher.IsVideoEnabled
                      && remotePublisher.VideoTrack != null
                      && remotePublisher.VideoTrack.IsEnabled
                      && getTrackAddedCount() > trackAddedBefore,
                timeoutMs: MediaTimeoutMs);

            Assert.That(trackRecovered, Is.True,
                $"Remote VideoTrack should recover {contextDescription}. " +
                $"Actual IsVideoEnabled={remotePublisher.IsVideoEnabled}, hasVideoTrack={remotePublisher.VideoTrack != null}, " +
                $"trackIsEnabled={remotePublisher.VideoTrack?.IsEnabled}, trackAddedDelta={getTrackAddedCount() - trackAddedBefore}. " +
                $"Waited {trackElapsed.TotalSeconds:F2}s.");

            var targetFrames = baselineFramesDecoded + MinDecodedFramesDelta;
            var decodedFrames = await WaitForInboundVideoFramesDecodedAsync(
                subscriberClient,
                minimumFramesDecoded: targetFrames,
                timeoutMs: MediaTimeoutMs);
            Assert.That(decodedFrames, Is.GreaterThanOrEqualTo(targetFrames),
                $"Subscriber inbound video framesDecoded should advance {contextDescription} " +
                $"(baseline={baselineFramesDecoded}, target>={targetFrames}, actual={decodedFrames}).");

            if (expectRenderedTexture)
            {
                var (rendered, renderElapsed) = await WaitForConditionAsync(
                    () => rawImage.enabled && rawImage.texture != null && rawImage.texture.width > 0,
                    timeoutMs: MediaTimeoutMs);
                Assert.That(rendered, Is.True,
                    $"Managed RawImage should resume rendering live video {contextDescription}. " +
                    $"Waited {renderElapsed.TotalSeconds:F2}s.");
            }
        }

        private static async Task<ulong> WaitForInboundVideoFramesDecodedAsync(
            IStreamVideoClient subscriberClient,
            ulong minimumFramesDecoded,
            int timeoutMs)
        {
            var stopwatch = Stopwatch.StartNew();
            var latest = await GetInboundVideoFramesDecodedAsync(subscriberClient);
            while (latest < minimumFramesDecoded && stopwatch.ElapsedMilliseconds < timeoutMs)
            {
                await Task.Delay(StatsPollIntervalMs);
                latest = await GetInboundVideoFramesDecodedAsync(subscriberClient);
            }

            return latest;
        }

        private static async Task<ulong> GetInboundVideoFramesDecodedAsync(IStreamVideoClient subscriberClient)
        {
            var subscriberPeer = GetRtcSession(subscriberClient).Subscriber;
            Assert.That(subscriberPeer, Is.Not.Null,
                "Subscriber peer connection should exist while checking inbound video RTP stats.");

            using (var report = await subscriberPeer.GetStatsReportAsync(CancellationToken.None))
            {
                ulong totalFramesDecoded = 0;
                foreach (var stat in report.Stats.Values)
                {
                    if (stat is RTCInboundRTPStreamStats inbound &&
                        string.Equals(inbound.kind, "video", StringComparison.Ordinal))
                    {
                        totalFramesDecoded += inbound.framesDecoded;
                    }
                }

                return totalFramesDecoded;
            }
        }

        private static RtcSession GetRtcSession(IStreamVideoClient client)
            => ((IInternalStreamVideoClient)client).InternalLowLevelClient.RtcSession;

        private const int SignalingTimeoutMs = 15_000;
        private const int MediaTimeoutMs = 15_000;
        private const int InitialTextureTimeoutMs = 5_000;
        private const int StatsPollIntervalMs = 200;
        private const int PostUnsubscribeSettleDelayMs = 500;
        private const ulong MinDecodedFramesDelta = 3;

        private sealed class VideoCallTestContext : IDisposable
        {
            public VideoCallTestContext(
                IStreamVideoClient publisherClient,
                IStreamCall callA,
                IStreamVideoCallParticipant remotePublisher,
                GameObject rawHost,
                RawImage rawImage)
            {
                _publisherClient = publisherClient;
                CallA = callA;
                RemotePublisher = remotePublisher;
                _rawHost = rawHost;
                RawImage = rawImage;
                RemotePublisher.TrackAdded += OnTrackAdded;
                _videoBinding = RemotePublisher.SetVideoRenderTarget(rawImage);
            }

            public IStreamCall CallA { get; }
            public IStreamVideoCallParticipant RemotePublisher { get; }
            public RawImage RawImage { get; }
            public bool InitialTextureRendered { get; set; }
            public int TrackAddedCount => _trackAddedCount;

            public void Dispose()
            {
                RemotePublisher.TrackAdded -= OnTrackAdded;
                _videoBinding?.Dispose();
                _publisherClient?.VideoDeviceManager?.SetEnabled(false);
                if (_rawHost != null)
                {
                    Object.Destroy(_rawHost);
                }
            }

            private void OnTrackAdded(IStreamVideoCallParticipant participant, IStreamTrack track)
            {
                if (track is IStreamVideoTrack && ReferenceEquals(track, participant.VideoTrack))
                {
                    _trackAddedCount++;
                }
            }

            private readonly IStreamVideoClient _publisherClient;
            private readonly GameObject _rawHost;
            private readonly IDisposable _videoBinding;
            private int _trackAddedCount;
        }
    }
}
#endif
