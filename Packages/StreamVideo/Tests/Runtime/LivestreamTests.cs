#if STREAM_TESTS_ENABLED
using System;
using System.Collections;
using System.Threading.Tasks;
using NUnit.Framework;
using StreamVideo.Core;
using StreamVideo.Core.Exceptions;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Core.Models;
using StreamVideo.Core.StatefulModels;
using StreamVideo.Libs;
using StreamVideo.Tests.Shared;
using UnityEngine;
using UnityEngine.TestTools;

namespace StreamVideo.Tests.Runtime
{
    /// <summary>
    /// Runtime coverage for livestream backstage, go-live, waiting-viewer watch, HLS state, and stop-live leave.
    /// </summary>
    internal class LivestreamTests : TestsBase
    {
        [UnityTest]
        public IEnumerator When_host_joins_livestream_expect_backstage()
            => ConnectAndExecute(When_host_joins_livestream_expect_backstage_Async);

        [UnityTest]
        public IEnumerator When_viewer_joins_before_live_expect_unrecoverable_error()
            => ConnectAndExecute(When_viewer_joins_before_live_expect_unrecoverable_error_Async,
                ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_host_goes_live_expect_waiting_viewer_sees_backstage_false()
            => ConnectAndExecute(When_host_goes_live_expect_waiting_viewer_sees_backstage_false_Async);

        [UnityTest]
        public IEnumerator When_waiting_viewer_watches_expect_participant_count_updates()
            => ConnectAndExecute(When_waiting_viewer_watches_expect_participant_count_updates_Async);

        [UnityTest]
        public IEnumerator When_waiting_viewer_reconnects_expect_watch_restored()
            => ConnectAndExecute(When_waiting_viewer_reconnects_expect_watch_restored_Async);

        [UnityTest]
        public IEnumerator When_viewer_joins_after_live_expect_call_joined()
            => ConnectAndExecute(When_viewer_joins_after_live_expect_call_joined_Async);

        [UnityTest, ConditionalIgnore(IgnoreConditionNoCameraKey, IgnoreConditionNoCameraReason)]
        public IEnumerator When_viewer_joins_after_live_expect_host_video_track()
            => ConnectAndExecute(When_viewer_joins_after_live_expect_host_video_track_Async,
                ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_host_stops_live_expect_viewer_without_backstage_leaves()
            => ConnectAndExecute(When_host_stops_live_expect_viewer_without_backstage_leaves_Async);

        [UnityTest]
        public IEnumerator When_host_starts_and_stops_hls_expect_egress_updates()
            => ConnectAndExecute(When_host_starts_and_stops_hls_expect_egress_updates_Async);

        [UnityTest]
        public IEnumerator When_host_goes_live_with_start_hls_expect_broadcasting()
            => ConnectAndExecute(When_host_goes_live_with_start_hls_expect_broadcasting_Async);

        [UnityTest]
        public IEnumerator When_host_starts_and_stops_recording_expect_recording_flag()
            => ConnectAndExecute(When_host_starts_and_stops_recording_expect_recording_flag_Async);

        private async Task When_host_joins_livestream_expect_backstage_Async(ITestClient host, ITestClient viewer)
        {
            var call = await JoinLivestreamAsHostAsync(host);
            Assert.That(call.Backstage, Is.True, "A new livestream join should start in backstage.");
            Assert.That(call.JoinAheadTimeSeconds, Is.GreaterThanOrEqualTo(0));
            await host.Client.ActiveCall.LeaveAsync();
        }

        private async Task When_viewer_joins_before_live_expect_unrecoverable_error_Async(ITestClient host,
            ITestClient viewer)
        {
            await UseDistinctViewerAsync(viewer);
            try
            {
                var hostCall = await JoinLivestreamAsHostAsync(host);
                StreamApiException error = null;
                try
                {
                    await viewer.Client.JoinCallAsync(StreamCallType.Livestream, hostCall.Id, create: false, ring: false,
                        notify: false);
                }
                catch (StreamApiException e)
                {
                    error = e;
                }

                Assert.That(error, Is.Not.Null, "Joining a backstage livestream without permission must fail.");
                Assert.That(error.Unrecoverable, Is.True, "Backstage join rejection must not retry as a generic join.");
                await host.Client.ActiveCall.LeaveAsync();
            }
            finally
            {
                await RestoreDemoUserAsync(viewer);
            }
        }

        private async Task When_host_goes_live_expect_waiting_viewer_sees_backstage_false_Async(ITestClient host,
            ITestClient viewer)
        {
            await UseDistinctViewerAsync(viewer);
            try
            {
            var hostCall = await JoinLivestreamAsHostAsync(host);
            var watched = await viewer.Client.GetCallAsync(StreamCallType.Livestream, hostCall.Id);
            Assert.That(watched.Backstage, Is.True);

            var liveStarted = false;
            watched.LiveStarted += () => liveStarted = true;

            await hostCall.GoLiveAsync();
            Assert.That(hostCall.Backstage, Is.False,
                "GoLiveAsync must apply the response so Backstage is false immediately.");

            await WaitForConditionAsync(() => !watched.Backstage, timeoutMs: 15000);
            Assert.That(watched.Backstage, Is.False,
                "A waiting viewer who called GetCallAsync must see go-live without joining.");
            await WaitForConditionAsync(() => liveStarted, timeoutMs: 15000);
            Assert.That(liveStarted, Is.True, "LiveStarted must fire after the watched call is updated.");

            await host.Client.ActiveCall.LeaveAsync();
            }
            finally
            {
                await RestoreDemoUserAsync(viewer);
            }
        }

        private async Task When_waiting_viewer_watches_expect_participant_count_updates_Async(ITestClient host,
            ITestClient viewer)
        {
            await UseDistinctViewerAsync(viewer);
            try
            {
            var callId = Guid.NewGuid().ToString();
            await host.Client.GetOrCreateCallAsync(StreamCallType.Livestream, callId);
            var watched = await viewer.Client.GetCallAsync(StreamCallType.Livestream, callId);
            var countBefore = watched.ParticipantCount?.Total ?? 0;

            await host.Client.JoinCallAsync(StreamCallType.Livestream, callId, create: false, ring: false,
                notify: false);

            await WaitForConditionAsync(() => (watched.ParticipantCount?.Total ?? 0) > countBefore, timeoutMs: 15000);
            Assert.That(watched.ParticipantCount.Total, Is.GreaterThan(countBefore),
                "A waiting viewer must see participant count changes after GetCall watch.");

            await host.Client.ActiveCall.LeaveAsync();
            }
            finally
            {
                await RestoreDemoUserAsync(viewer);
            }
        }

        private async Task When_waiting_viewer_reconnects_expect_watch_restored_Async(ITestClient host,
            ITestClient viewer)
        {
            await UseDistinctViewerAsync(viewer);
            try
            {
                var hostCall = await JoinLivestreamAsHostAsync(host);
                var watched = await viewer.Client.GetCallAsync(StreamCallType.Livestream, hostCall.Id);
                Assert.That(watched.Backstage, Is.True, "The waiting viewer should see backstage before go-live.");

                var updatedAfterDrop = false;
                var liveStartedAfterDrop = false;
                watched.Updated += () => updatedAfterDrop = true;
                watched.LiveStarted += () => liveStartedAfterDrop = true;

                var viewerLowLevel = ((IInternalStreamVideoClient)viewer.Client).InternalLowLevelClient;
                var previousConnectionId = ((IConnectionProvider)viewerLowLevel).ConnectionId;
                Assert.That(previousConnectionId, Is.Not.Null.And.Not.Empty,
                    "The waiting viewer must have a coordinator connection ID before dropping.");

                viewerLowLevel.DropCoordinatorConnectionForTests("Test reconnect watch restore");
                Assert.That(viewer.Client.IsConnected, Is.False,
                    "Dropping the coordinator socket must disconnect the waiting viewer before go-live.");

                await hostCall.GoLiveAsync();
                Assert.That(hostCall.Backstage, Is.False, "GoLiveAsync must apply the response immediately.");

                await WaitForConditionAsync(
                    () => viewer.Client.IsConnected &&
                          !string.IsNullOrEmpty(((IConnectionProvider)viewerLowLevel).ConnectionId) &&
                          ((IConnectionProvider)viewerLowLevel).ConnectionId != previousConnectionId,
                    timeoutMs: 15000);
                Assert.That(viewer.Client.IsConnected, Is.True, "The waiting viewer must automatically reconnect.");
                Assert.That(((IConnectionProvider)viewerLowLevel).ConnectionId, Is.Not.EqualTo(previousConnectionId),
                    "Automatic coordinator reconnect must establish a new connection ID.");

                await WaitForConditionAsync(() => !watched.Backstage, timeoutMs: 15000);
                Assert.That(watched.Backstage, Is.False,
                    "Reconnect must restore watch so the waiting viewer sees go-live without joining.");
                await WaitForConditionAsync(() => updatedAfterDrop && liveStartedAfterDrop, timeoutMs: 15000);
                Assert.That(updatedAfterDrop, Is.True,
                    "Reconnect watch restore must raise Updated on the watched call.");
                Assert.That(liveStartedAfterDrop, Is.True,
                    "Reconnect watch restore must raise LiveStarted when the watched call went live.");

                await hostCall.StopLiveAsync();
                await WaitForConditionAsync(() => watched.Backstage, timeoutMs: 15000);
                Assert.That(watched.Backstage, Is.True,
                    "After reconnect, the restored watch must still receive later backstage updates.");

                await host.Client.ActiveCall.LeaveAsync();
            }
            finally
            {
                await RestoreDemoUserAsync(viewer);
            }
        }

        private async Task When_viewer_joins_after_live_expect_call_joined_Async(ITestClient host, ITestClient viewer)
        {
            await UseDistinctViewerAsync(viewer);
            try
            {
            var hostCall = await JoinLivestreamAsHostAsync(host);
            await hostCall.GoLiveAsync();

            var viewerCall = await viewer.Client.JoinCallAsync(StreamCallType.Livestream, hostCall.Id, create: false,
                ring: false, notify: false);
            Assert.That(viewerCall, Is.Not.Null);
            Assert.That(viewer.Client.ActiveCall, Is.Not.Null);

            await viewer.Client.ActiveCall.LeaveAsync();
            await host.Client.ActiveCall.LeaveAsync();
            }
            finally
            {
                await RestoreDemoUserAsync(viewer);
            }
        }

        private async Task When_viewer_joins_after_live_expect_host_video_track_Async(ITestClient host,
            ITestClient viewer)
        {
            await UseDistinctViewerAsync(viewer);
            try
            {
            var hostCall = await JoinLivestreamAsHostAsync(host);
            var cameraDevice = await TestUtils.TryGetFirstWorkingCameraDeviceAsync(host.Client);
            host.Client.VideoDeviceManager.SelectDevice(cameraDevice, enable: true);
            await hostCall.GoLiveAsync();

            var viewerCall = await viewer.Client.JoinCallAsync(StreamCallType.Livestream, hostCall.Id, create: false,
                ring: false, notify: false);

            await WaitForConditionAsync(() =>
            {
                foreach (var participant in viewerCall.Participants)
                {
                    if (participant.IsLocalParticipant)
                    {
                        continue;
                    }

                    if (participant.VideoTrack != null)
                    {
                        return true;
                    }
                }

                return false;
            }, timeoutMs: 20000);

            var receivedVideo = false;
            foreach (var participant in viewerCall.Participants)
            {
                if (!participant.IsLocalParticipant && participant.VideoTrack != null)
                {
                    receivedVideo = true;
                    break;
                }
            }

            Assert.That(receivedVideo, Is.True, "A viewer who joins after go-live should receive the host video track.");

            await viewer.Client.ActiveCall.LeaveAsync();
            await host.Client.ActiveCall.LeaveAsync();
            }
            finally
            {
                await RestoreDemoUserAsync(viewer);
            }
        }

        private async Task When_host_stops_live_expect_viewer_without_backstage_leaves_Async(ITestClient host,
            ITestClient viewer)
        {
            await UseDistinctViewerAsync(viewer);
            try
            {
            var hostCall = await JoinLivestreamAsHostAsync(host);
            await hostCall.GoLiveAsync();
            await viewer.Client.JoinCallAsync(StreamCallType.Livestream, hostCall.Id, create: false, ring: false,
                notify: false);

            await hostCall.StopLiveAsync();
            Assert.That(hostCall.Backstage, Is.True, "StopLiveAsync must apply the response so Backstage is true.");
            Assert.That(host.Client.ActiveCall, Is.Not.Null,
                "The host with join-backstage must be able to stay after stop-live.");

            await WaitForConditionAsync(() => viewer.Client.ActiveCall == null, timeoutMs: 15000);
            Assert.That(viewer.Client.ActiveCall, Is.Null,
                "A viewer without join-backstage must leave after stop-live.");

            if (host.Client.ActiveCall != null)
            {
                await host.Client.ActiveCall.LeaveAsync();
            }
            }
            finally
            {
                await RestoreDemoUserAsync(viewer);
            }
        }

        private async Task When_host_starts_and_stops_hls_expect_egress_updates_Async(ITestClient host,
            ITestClient viewer)
        {
            var hostCall = await JoinLivestreamAsHostAsync(host);
            await hostCall.GoLiveAsync();

            var hlsStarted = false;
            var hlsStopped = false;
            var startedSawBroadcasting = false;
            var stoppedSawBroadcastingCleared = false;
            hostCall.HLSBroadcastingStarted += () =>
            {
                startedSawBroadcasting = hostCall.Egress != null && hostCall.Egress.Broadcasting;
                hlsStarted = true;
            };
            hostCall.HLSBroadcastingStopped += () =>
            {
                stoppedSawBroadcastingCleared = hostCall.Egress == null || !hostCall.Egress.Broadcasting;
                hlsStopped = true;
            };

            try
            {
                await hostCall.StartHLSAsync();
            }
            catch (StreamApiException e)
            {
                Assert.Ignore("HLS start is not available in this environment: " + e.ErrorMessage);
            }

            await WaitForConditionAsync(() => hostCall.Egress != null && hostCall.Egress.Broadcasting, timeoutMs: 20000);
            Assert.That(hostCall.Egress.Broadcasting, Is.True, "Start HLS must update Egress.Broadcasting.");
            await WaitForConditionAsync(
                () => !string.IsNullOrEmpty(hostCall.Egress?.Hls?.PlaylistUrl), timeoutMs: 20000);
            Assert.That(hostCall.Egress.Hls.PlaylistUrl, Is.Not.Null.And.Not.Empty,
                "Start HLS must expose a playlist URL from the response or the started event.");
            await WaitForConditionAsync(() => hlsStarted, timeoutMs: 20000);
            Assert.That(hlsStarted, Is.True, "HLSBroadcastingStarted must fire after HLS starts.");
            Assert.That(startedSawBroadcasting, Is.True,
                "HLSBroadcastingStarted must fire after Egress.Broadcasting is already true.");

            await hostCall.StopHLSAsync();
            await WaitForConditionAsync(() => hostCall.Egress == null || !hostCall.Egress.Broadcasting,
                timeoutMs: 20000);
            Assert.That(hostCall.Egress == null || !hostCall.Egress.Broadcasting, Is.True,
                "Stop HLS must clear broadcasting.");
            await WaitForConditionAsync(() => hlsStopped, timeoutMs: 20000);
            Assert.That(hlsStopped, Is.True, "HLSBroadcastingStopped must fire after HLS stops.");
            Assert.That(stoppedSawBroadcastingCleared, Is.True,
                "HLSBroadcastingStopped must fire after broadcasting is already cleared.");

            await host.Client.ActiveCall.LeaveAsync();
        }

        private async Task When_host_goes_live_with_start_hls_expect_broadcasting_Async(ITestClient host,
            ITestClient viewer)
        {
            var hostCall = await JoinLivestreamAsHostAsync(host);

            try
            {
                await hostCall.GoLiveAsync(new GoLiveOptions { StartHls = true });
            }
            catch (StreamApiException e)
            {
                Assert.Ignore("Go-live with StartHls is not available in this environment: " + e.ErrorMessage);
            }

            Assert.That(hostCall.Backstage, Is.False,
                "GoLiveAsync with StartHls must apply the response so Backstage is false immediately.");

            await WaitForConditionAsync(() => hostCall.Egress != null && hostCall.Egress.Broadcasting, timeoutMs: 20000);
            Assert.That(hostCall.Egress.Broadcasting, Is.True,
                "GoLiveAsync with StartHls must start HLS when the call type allows it.");

            await hostCall.StopHLSAsync();
            await host.Client.ActiveCall.LeaveAsync();
        }

        private async Task When_host_starts_and_stops_recording_expect_recording_flag_Async(ITestClient host,
            ITestClient viewer)
        {
            var hostCall = await JoinLivestreamAsHostAsync(host);
            await hostCall.GoLiveAsync();

            try
            {
                await hostCall.StartRecordingAsync();
            }
            catch (StreamApiException e)
            {
                Assert.Ignore("Recording is not available in this environment: " + e.ErrorMessage);
            }

            await WaitForConditionAsync(() => hostCall.Recording, timeoutMs: 15000);
            Assert.That(hostCall.Recording, Is.True);

            await hostCall.StopRecordingAsync();
            await WaitForConditionAsync(() => !hostCall.Recording, timeoutMs: 15000);

            try
            {
                var recordings = await hostCall.ListRecordingsAsync();
                Assert.That(recordings, Is.Not.Null);
            }
            catch (StreamApiException e)
            {
                Debug.LogWarning("ListRecordingsAsync skipped: " + e.ErrorMessage);
            }

            await host.Client.ActiveCall.LeaveAsync();
        }

        private static async Task<IStreamCall> JoinLivestreamAsHostAsync(ITestClient host)
        {
            var callId = Guid.NewGuid().ToString();
            return await host.Client.JoinCallAsync(StreamCallType.Livestream, callId, create: true, ring: false,
                notify: false);
        }

        // Runtime clients all connect as DemoUser, and that demo user can join backstage.
        // Livestream viewer checks need a second user who does not have join-backstage.
        private static Task UseDistinctViewerAsync(ITestClient viewer) => ReconnectAsync(viewer, "DemoViewer");

        private static Task RestoreDemoUserAsync(ITestClient viewer) => ReconnectAsync(viewer, "DemoUser");

        private static async Task ReconnectAsync(ITestClient client, string userId)
        {
            if (client.Client.ActiveCall != null)
            {
                await client.Client.ActiveCall.LeaveAsync();
            }

            if (client.Client.IsConnected)
            {
                await client.Client.DisconnectAsync();
            }

            var credentials = await new StreamDependenciesFactory().CreateDemoCredentialsProvider()
                .GetDemoCredentialsAsync(userId);
            await client.Client.ConnectUserAsync(credentials);
        }
    }
}
#endif
