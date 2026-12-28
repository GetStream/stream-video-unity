#if STREAM_TESTS_ENABLED
using System;
using System.Collections;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using StreamVideo.Core;
using StreamVideo.Core.DeviceManagers;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Core.StatefulModels;
using UnityEngine.TestTools;
#if UNITY_EDITOR
using UnityEditor.PackageManager;
#endif

namespace StreamVideo.Tests.Shared
{
    public static class TestUtils
    {
        public const string StreamVideoPackageName = "io.getstream.video";

        /// <summary>
        /// Polls <paramref name="condition"/> until it returns true or <paramref name="timeoutMs"/> elapses.
        /// </summary>
        public static async Task<(bool Met, TimeSpan Elapsed)> WaitForConditionAsync(
            Func<bool> condition, int timeoutMs = 2000, int pollIntervalMs = 10)
        {
            if (condition())
            {
                return (true, TimeSpan.Zero);
            }

            var stopwatch = Stopwatch.StartNew();
            while (stopwatch.ElapsedMilliseconds < timeoutMs)
            {
                await Task.Delay(pollIntervalMs);

                if (condition())
                {
                    return (true, stopwatch.Elapsed);
                }
            }

            return (false, stopwatch.Elapsed);
        }

        /// <summary>
        /// Polls an async <paramref name="condition"/> until it returns true or <paramref name="timeoutMs"/> elapses.
        /// </summary>
        public static async Task<(bool Met, TimeSpan Elapsed)> WaitForConditionAsync(
            Func<Task<bool>> condition, int timeoutMs = 2000, int pollIntervalMs = 10)
        {
            if (await condition())
            {
                return (true, TimeSpan.Zero);
            }

            var stopwatch = Stopwatch.StartNew();
            while (stopwatch.ElapsedMilliseconds < timeoutMs)
            {
                await Task.Delay(pollIntervalMs);

                if (await condition())
                {
                    return (true, stopwatch.Elapsed);
                }
            }

            return (false, stopwatch.Elapsed);
        }

        /// <summary>
        /// Polls <paramref name="condition"/> until it returns true or the timeout elapses,
        /// then asserts it is true with <paramref name="timeoutMessage"/>.
        /// </summary>
        public static async Task WaitUntilAsync(Func<bool> condition, string timeoutMessage, int timeoutMs = 5000)
        {
            var (met, _) = await WaitForConditionAsync(condition, timeoutMs, pollIntervalMs: 10);
            Assert.That(met, Is.True, timeoutMessage);
        }
        
        public static IEnumerator RunAsIEnumerator(this Task task,
            Action onSuccess = null, bool ignoreFailingMessages = false)
        {
            if (ignoreFailingMessages)
            {
                LogAssert.ignoreFailingMessages = true;
            }

            while (!task.IsCompleted)
            {
                //StreamTODO: implement timeout
                yield return null;
            }

            if (ignoreFailingMessages)
            {
                LogAssert.ignoreFailingMessages = false;
            }

            if (task.IsFaulted)
            {
                throw UnwrapAggregateException(task.Exception);
            }

            onSuccess?.Invoke();
        }
        
        //StreamTodo: put this in VideoDeviceManager?
        public static async Task<CameraDeviceInfo> TryGetFirstWorkingCameraDeviceAsync(IStreamVideoClient client)
        {
            var cameraManager = client.VideoDeviceManager;
            foreach (var cameraDevice in cameraManager.EnumerateDevices())
            {
                var isWorking = await cameraManager.TestDeviceAsync(cameraDevice, 0.5f);
                if (isWorking)
                {
                    return cameraDevice;
                }
            }

            return cameraManager.EnumerateDevices().First();
        }

        /// <summary>
        /// Selects and enables the first camera device and resolution that delivers frames on <paramref name="client"/>.
        /// Calls <see cref="Assert.Ignore(string)"/> if no camera produces frames in the current player environment.
        /// </summary>
        public static async Task SelectCameraThatDeliversFramesAsync(IStreamVideoClient client)
        {
            var manager = client.VideoDeviceManager;
            var deviceManager = (StreamVideoDeviceManager)manager;
            foreach (var device in manager.EnumerateDevices())
            {
                foreach (var resolution in CandidateCameraResolutions)
                {
                    manager.SelectDevice(device, resolution, enable: true);
                    var texture = deviceManager.GetSelectedDeviceWebCamTexture();
                    var (delivering, _) = await WaitForConditionAsync(
                        () => texture != null && texture.width > 16 && texture.height > 16,
                        timeoutMs: 2000,
                        pollIntervalMs: 10);
                    if (delivering)
                    {
                        return;
                    }
                }
            }

            Assert.Ignore("No camera delivered frames at a supported resolution in this player.");
        }

        /// <summary>
        /// Waits until <paramref name="subscriberClient"/>'s <see cref="RtcSession"/> has completed the
        /// <c>UpdateSubscriptions</c> RPC covering <paramref name="remoteParticipant"/>'s detached state, plus an
        /// optional settle buffer so the live SFU stops forwarding in-flight RTP before follow-up assertions.
        /// </summary>
        public static async Task WaitForUnsubscribeRpcToSettleAsync(
            IStreamVideoClient subscriberClient,
            IStreamVideoCallParticipant remoteParticipant,
            int timeoutMs = 10000,
            int postRpcSettleDelayMs = 500)
        {
            await WaitUntilAsync(
                () => remoteParticipant.VideoTrack == null,
                "Remote participant VideoTrack should clear after video is unpublished or unsubscribed.",
                timeoutMs);

            var session = ((IInternalStreamVideoClient)subscriberClient).InternalLowLevelClient.RtcSession;
            var requiredGeneration = session.TrackSubscriptionGeneration;

            await WaitUntilAsync(
                () => session.CompletedTrackSubscriptionGeneration >= requiredGeneration
                      && !session.HasPendingTrackSubscriptionSync,
                "Subscriber UpdateSubscriptions RPC should complete on the SFU after unsubscribe.",
                timeoutMs);

            if (postRpcSettleDelayMs > 0)
            {
                await Task.Delay(postRpcSettleDelayMs);
            }

            Assert.That(remoteParticipant.VideoTrack, Is.Null,
                "Remote participant VideoTrack must remain null after the unsubscribe RPC settles.");
        }

        private static readonly VideoResolution[] CandidateCameraResolutions =
        {
            VideoResolution.Res_720p,
            VideoResolution.Res_480p,
            VideoResolution.Res_360p,
            VideoResolution.Res_240p,
            new VideoResolution(160, 120),
        };

#if UNITY_EDITOR
        public static async Task<PackageInfo> GetStreamVideoPackageInfo()
        {
            var listPackagesRequest = Client.List();

            while (!listPackagesRequest.IsCompleted)
            {
                await Task.Delay(1);
            }

            // Get unity package
            var packages = listPackagesRequest.Result;
            return packages.First(p => p.name == StreamVideoPackageName);
        }
#endif

        private static Exception UnwrapAggregateException(Exception exception)
        {
            if (exception is AggregateException aggregateException &&
                aggregateException.InnerExceptions.Count == 1)
            {
                return aggregateException.InnerExceptions[0];
            }

            return exception;
        }
    }
}
#endif