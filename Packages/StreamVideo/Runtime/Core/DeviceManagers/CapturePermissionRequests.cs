using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
#if UNITY_ANDROID && !UNITY_EDITOR
using UnityEngine.Android;
#endif
#if UNITY_IOS && !UNITY_EDITOR
using System.Collections;
#endif

namespace StreamVideo.Core.DeviceManagers
{
    internal enum CapturePermissionKind
    {
        Camera = 0,
        Microphone = 1
    }

    internal enum CapturePermissionPlatform
    {
        Editor = 0,
        AndroidPlayer = 1,
        IosPlayer = 2,
        StandalonePlayer = 3,
        Other = 4
    }

    /// <summary>
    /// Decides which players can answer a capture-permission request without an operating-system dialog.
    /// </summary>
    internal static class CapturePermissionPolicy
    {
        internal static CapturePermissionPlatform Current
        {
            get
            {
                // UNITY_EDITOR is first. UNITY_ANDROID and UNITY_IOS are also defined in the Editor
                // when that build target is active, and must not take the player path.
#if UNITY_EDITOR
                return CapturePermissionPlatform.Editor;
#elif UNITY_ANDROID
                return CapturePermissionPlatform.AndroidPlayer;
#elif UNITY_IOS
                return CapturePermissionPlatform.IosPlayer;
#elif UNITY_STANDALONE
                return CapturePermissionPlatform.StandalonePlayer;
#else
                return CapturePermissionPlatform.Other;
#endif
            }
        }

        internal static bool TryResolveWithoutDialog(CapturePermissionPlatform platform, out CapturePermissionStatus status)
        {
            switch (platform)
            {
                case CapturePermissionPlatform.Editor:
                case CapturePermissionPlatform.StandalonePlayer:
                    status = CapturePermissionStatus.Granted;
                    return true;
                case CapturePermissionPlatform.Other:
                    status = CapturePermissionStatus.Unsupported;
                    return true;
                default:
                    status = default;
                    return false;
            }
        }
    }

    /// <summary>
    /// Maps an Android permission callback onto the request that asked for that permission string.
    /// </summary>
    internal static class CapturePermissionCallback
    {
        internal static bool TryMap(string expectedPermission, string reportedPermission, bool granted,
            out CapturePermissionStatus status)
        {
            if (!string.Equals(expectedPermission, reportedPermission, StringComparison.Ordinal))
            {
                status = default;
                return false;
            }

            status = granted ? CapturePermissionStatus.Granted : CapturePermissionStatus.Denied;
            return true;
        }
    }

    /// <summary>
    /// Tracks permission requests that finish from a runner coroutine.
    /// Detaching that runner cancels the ones still waiting. A result that already arrived is left as it is.
    /// </summary>
    internal sealed class PendingCapturePermissionRequests
    {
        internal void Track(TaskCompletionSource<CapturePermissionStatus> completion)
        {
            _pending.Add(completion);
        }

        internal bool TryComplete(TaskCompletionSource<CapturePermissionStatus> completion,
            CapturePermissionStatus status)
        {
            _pending.Remove(completion);
            return completion.TrySetResult(status);
        }

        internal void CancelPending()
        {
            if (_pending.Count == 0)
            {
                return;
            }

            var pending = new TaskCompletionSource<CapturePermissionStatus>[_pending.Count];
            _pending.CopyTo(pending);
            _pending.Clear();

            foreach (var completion in pending)
            {
                completion.TrySetCanceled();
            }
        }

        private readonly List<TaskCompletionSource<CapturePermissionStatus>> _pending =
            new List<TaskCompletionSource<CapturePermissionStatus>>();
    }

    /// <summary>
    /// Shared camera and microphone permission requests.
    /// </summary>
    internal static class CapturePermissionRequests
    {
        internal static void NoteMainThread()
        {
            _mainThreadId = Thread.CurrentThread.ManagedThreadId;
        }

        internal static void CancelPending()
        {
            _pendingRequests.CancelPending();
        }

        internal static bool HasPermission(CapturePermissionKind kind)
        {
            ThrowIfNotMainThread();

            if (CapturePermissionPolicy.TryResolveWithoutDialog(CapturePermissionPolicy.Current, out var status))
            {
                return status == CapturePermissionStatus.Granted;
            }

#if UNITY_ANDROID && !UNITY_EDITOR
            return Permission.HasUserAuthorizedPermission(ToAndroidPermission(kind));
#elif UNITY_IOS && !UNITY_EDITOR
            return Application.HasUserAuthorization(ToIosAuthorization(kind));
#else
            _ = kind;
            return false;
#endif
        }

        internal static Task<CapturePermissionStatus> RequestAsync(CapturePermissionKind kind,
            CancellationToken cancellationToken, MonoBehaviour coroutineRunner)
        {
            ThrowIfNotMainThread();
            cancellationToken.ThrowIfCancellationRequested();

            if (CapturePermissionPolicy.TryResolveWithoutDialog(CapturePermissionPolicy.Current, out var status))
            {
                return Task.FromResult(status);
            }

#if UNITY_ANDROID && !UNITY_EDITOR
            _ = coroutineRunner;
            return RequestAndroid(kind);
#elif UNITY_IOS && !UNITY_EDITOR
            return RequestIos(kind, coroutineRunner);
#else
            _ = kind;
            _ = coroutineRunner;
            return Task.FromResult(CapturePermissionStatus.Unsupported);
#endif
        }

        private static void ThrowIfNotMainThread()
        {
            var currentThreadId = Thread.CurrentThread.ManagedThreadId;
            if (_mainThreadId == 0)
            {
                _mainThreadId = currentThreadId;
                return;
            }

            if (currentThreadId != _mainThreadId)
            {
                throw new InvalidOperationException(
                    "Camera and microphone permission must be called from the Unity main thread.");
            }
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private static Task<CapturePermissionStatus> RequestAndroid(CapturePermissionKind kind)
        {
            var permission = ToAndroidPermission(kind);
            if (Permission.HasUserAuthorizedPermission(permission))
            {
                return Task.FromResult(CapturePermissionStatus.Granted);
            }

            var completion = new TaskCompletionSource<CapturePermissionStatus>();
            var callbacks = new PermissionCallbacks();
            callbacks.PermissionGranted += reported =>
                CompleteIfMatches(completion, permission, reported, granted: true);
            callbacks.PermissionDenied += reported =>
                CompleteIfMatches(completion, permission, reported, granted: false);
            callbacks.PermissionDeniedAndDontAskAgain += reported =>
                CompleteIfMatches(completion, permission, reported, granted: false);
            Permission.RequestUserPermission(permission, callbacks);
            return completion.Task;
        }

        private static void CompleteIfMatches(TaskCompletionSource<CapturePermissionStatus> completion,
            string expectedPermission, string reportedPermission, bool granted)
        {
            if (CapturePermissionCallback.TryMap(expectedPermission, reportedPermission, granted, out var status))
            {
                completion.TrySetResult(status);
            }
        }

        private static string ToAndroidPermission(CapturePermissionKind kind)
        {
            switch (kind)
            {
                case CapturePermissionKind.Camera:
                    return Permission.Camera;
                case CapturePermissionKind.Microphone:
                    return Permission.Microphone;
                default:
                    throw new ArgumentOutOfRangeException(nameof(kind), kind, null);
            }
        }
#endif

#if UNITY_IOS && !UNITY_EDITOR
        private static Task<CapturePermissionStatus> RequestIos(CapturePermissionKind kind, MonoBehaviour coroutineRunner)
        {
            var authorization = ToIosAuthorization(kind);
            if (Application.HasUserAuthorization(authorization))
            {
                return Task.FromResult(CapturePermissionStatus.Granted);
            }

            if (coroutineRunner == null)
            {
                throw new InvalidOperationException(
                    "iOS capture permission needs the Stream client runner. Create the client with CreateDefaultClient while the application is playing.");
            }

            var completion = new TaskCompletionSource<CapturePermissionStatus>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            _pendingRequests.Track(completion);
            coroutineRunner.StartCoroutine(WaitForIosAuthorization(authorization, completion));
            return completion.Task;
        }

        private static IEnumerator WaitForIosAuthorization(UserAuthorization authorization,
            TaskCompletionSource<CapturePermissionStatus> completion)
        {
            yield return Application.RequestUserAuthorization(authorization);
            var status = Application.HasUserAuthorization(authorization)
                ? CapturePermissionStatus.Granted
                : CapturePermissionStatus.Denied;
            _pendingRequests.TryComplete(completion, status);
        }

        private static UserAuthorization ToIosAuthorization(CapturePermissionKind kind)
        {
            switch (kind)
            {
                case CapturePermissionKind.Camera:
                    return UserAuthorization.WebCam;
                case CapturePermissionKind.Microphone:
                    return UserAuthorization.Microphone;
                default:
                    throw new ArgumentOutOfRangeException(nameof(kind), kind, null);
            }
        }
#endif

        private static readonly PendingCapturePermissionRequests _pendingRequests = new PendingCapturePermissionRequests();
        private static int _mainThreadId;
    }
}
