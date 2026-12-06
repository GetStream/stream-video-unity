#if STREAM_TESTS_ENABLED && !UNITY_EDITOR
using NUnit.Framework.Interfaces;
using UnityEngine;

namespace StreamVideo.Tests.Shared
{
    /// <summary>
    /// Writes one line per test result to the player log, so device runs can be scored from logcat or the player log
    /// without the Editor's player connection.
    /// </summary>
    internal static class PlayerTestResultLogger
    {
        public const string ResultMarker = "[StreamTestResult]";
        public const string RunFinishedMarker = "[StreamTestRunFinished]";

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Subscribe()
        {
            UnityTestRunnerCallbacks.TestFinishedCallback += OnTestFinished;
            UnityTestRunnerCallbacks.RunFinishedCallback += OnRunFinished;
        }

        private static void OnTestFinished(ITestResult result)
        {
            if (result.Test.IsSuite)
            {
                return;
            }

            Log($"{ResultMarker} {result.ResultState.Status} | {result.FullName} | {OneLine(result.Message)}");
        }

        private static void OnRunFinished(ITestResult result)
        {
            Log($"{RunFinishedMarker} passed={result.PassCount} failed={result.FailCount} "
                + $"skipped={result.SkipCount} inconclusive={result.InconclusiveCount}");

            // A device farm's Game Loop test ends when the app closes. Otherwise it waits for its timeout.
            if (IsLaunchedByGameLoop())
            {
                Application.Quit();
            }
        }

        private static bool IsLaunchedByGameLoop()
        {
#if UNITY_ANDROID
            // A throw here stops the RunFinishedCallback multicast, so later handlers never dispose clients.
            try
            {
                using (var unityPlayer = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var activity = unityPlayer.GetStatic<AndroidJavaObject>("currentActivity"))
                using (var intent = activity.Call<AndroidJavaObject>("getIntent"))
                {
                    return intent.Call<string>("getAction") == "com.google.intent.action.TEST_LOOP";
                }
            }
            catch (System.Exception exception)
            {
                Debug.LogWarning("Could not read the Android launch intent. " + exception.Message);
                return false;
            }
#else
            return false;
#endif
        }

        private static void Log(string message)
            => Debug.LogFormat(LogType.Log, LogOption.NoStacktrace, null, "{0}", message);

        private static string OneLine(string text)
            => string.IsNullOrEmpty(text) ? string.Empty : text.Replace('\r', ' ').Replace('\n', ' ');
    }
}
#endif
