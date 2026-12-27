#if STREAM_TESTS_ENABLED
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using StreamVideo.Core.Exceptions;
using StreamVideo.Tests.Shared.DisposableAssets;
using UnityEngine;
using UnityEngine.TestTools;
using Debug = UnityEngine.Debug;

namespace StreamVideo.Tests.Shared
{
    public delegate Task NoClientTestHandler();
    
    public delegate Task SingleClientTestHandler(ITestClient client);

    public delegate Task TwoClientsTestHandler(ITestClient client1, ITestClient client2);

    public class TestsBase
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void SetupTestsConditionalFlags()
        {
            if (!IgnoreConditionKeyNoCameraDeviceIsSet)
            {
                var value = WebCamTexture.devices.Length == 0;
                ConditionalIgnoreAttribute.AddConditionalIgnoreMapping(IgnoreConditionNoCameraKey,value);
                Debug.Log($"Setting up conditional ignore key `{IgnoreConditionNoCameraKey}`: {value}");
                IgnoreConditionKeyNoCameraDeviceIsSet = true;
            }

            if (!IgnoreConditionKeyNoMicrophoneDeviceIsSet)
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                // Android lists microphones only after RECORD_AUDIO is granted, which tests request themselves.
                var value = false;
#else
                var value = Microphone.devices.Length == 0;
#endif
                ConditionalIgnoreAttribute.AddConditionalIgnoreMapping(IgnoreConditionNoMicrophoneKey, value);
                Debug.Log($"Setting up conditional ignore key `{IgnoreConditionNoMicrophoneKey}`: {value}");
                IgnoreConditionKeyNoMicrophoneDeviceIsSet = true;
            }
        }
        
        [OneTimeSetUp]
        public void OneTimeUp()
        {
            StreamTestClientProvider.Instance.AddLock(this);
        }

        // NUnit 3.5 rejects [OneTimeTearDown] methods that return Task.
        // UnityOneTimeTearDown exists only in Unity 6's test framework.
        // ReleaseLockAsync does not disconnect until the run-finished callback, so the
        // task is already complete here and GetResult does not block the editor thread.
        [OneTimeTearDown]
        public void OneTimeTearDown()
        {
            Debug.LogWarning("[One Time] TearDown");

            var release = StreamTestClientProvider.Instance.ReleaseLockAsync(this);
            if (release.IsCompleted)
            {
                release.GetAwaiter().GetResult();
            }
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            Debug.LogWarning("[Per Test] TearDown");

            StreamTestClientProvider.Instance.ResetCoordinatorReconnectPause();
            yield return StreamTestClientProvider.Instance.LeaveAllActiveCallsAsync().RunAsIEnumerator();
            DisposableAssetsProvider.DisposeInstances();
        }

        protected const string IgnoreConditionNoCameraKey = "IgnoreIfNoCameraDevice";

        protected const string IgnoreConditionNoCameraReason = "Camera device is not available";

        protected const string IgnoreConditionNoMicrophoneKey = "IgnoreIfNoMicrophoneDevice";

        protected const string IgnoreConditionNoMicrophoneReason = "Microphone device is not available";

        protected DisposableAssetsProvider DisposableAssetsProvider { get; } = new DisposableAssetsProvider();

        protected static async Task<(bool, TimeSpan)> WaitForConditionAsync(Func<bool> condition, int timeoutMs = 2000)
        {
            if (condition())
            {
                return (true, TimeSpan.Zero);
            }

            var stopwatch = new Stopwatch();
            stopwatch.Start();
            while (stopwatch.ElapsedMilliseconds < timeoutMs)
            {
                await Task.Delay(1);

                if (condition())
                {
                    return (true, stopwatch.Elapsed);
                }
            }

            return (false, stopwatch.Elapsed);
        }

        protected static IEnumerator ConnectAndExecute(Func<Task> test)
        {
            yield return ConnectAndExecuteAsync(_ => test()).RunAsIEnumerator();
        }

        protected static IEnumerator ConnectAndExecute(SingleClientTestHandler test, bool ignoreFailingMessages = false)
        {
            yield return ConnectAndExecuteAsync(clients => test(clients[0]), clientsToSpawn: 1)
                .RunAsIEnumerator(ignoreFailingMessages: ignoreFailingMessages);
        }

        protected static IEnumerator ConnectAndExecute(TwoClientsTestHandler test, bool ignoreFailingMessages = false)
        {
            yield return ConnectAndExecuteAsync(clients => test(clients[0], clients[1]), clientsToSpawn: 2)
                .RunAsIEnumerator(ignoreFailingMessages: ignoreFailingMessages);
        }

        protected static IEnumerator Execute(NoClientTestHandler test)
        {
            yield return test().RunAsIEnumerator();
        }

        private static bool IgnoreConditionKeyNoCameraDeviceIsSet;
        private static bool IgnoreConditionKeyNoMicrophoneDeviceIsSet;

        private static async Task ConnectAndExecuteAsync(Func<ITestClient[], Task> test, int clientsToSpawn = 1)
        {
            var clients = await StreamTestClientProvider.Instance.GetConnectedTestClientsAsync(clientsToSpawn);
            const int maxAttempts = 7;
            var currentAttempt = 0;
            var completed = false;
            var exceptions = new List<Exception>();
            while (maxAttempts > currentAttempt)
            {
                currentAttempt++;
                try
                {
                    await test(clients);
                    completed = true;
                    break;
                }
                catch (StreamApiException e)
                {
                    exceptions.Add(e);
                    if (e.IsRateLimitExceededError())
                    {
                        var seconds = (int)Math.Max(1, Math.Min(60, Math.Pow(2, currentAttempt)));
                        await Task.Delay(1000 * seconds);
                        continue;
                    }

                    throw;
                }
            }

            if (!completed)
            {
                throw new AggregateException($"Failed all attempts. Last Exception: {exceptions.Last().Message} ",
                    exceptions);
            }
        }
    }
}
#endif