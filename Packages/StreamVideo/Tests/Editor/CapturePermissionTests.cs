#if STREAM_TESTS_ENABLED
using System;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using StreamVideo.Core.DeviceManagers;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for <see cref="CapturePermissionPolicy"/>, <see cref="CapturePermissionRequests"/>, and <see cref="PendingCapturePermissionRequests"/>.
    /// </summary>
    internal sealed class CapturePermissionTests
    {
        [SetUp]
        public void SetUp()
        {
            CapturePermissionRequests.NoteMainThread();
            _pendingRequests = new PendingCapturePermissionRequests();
        }

        [Test]
        public void When_running_in_the_editor_expect_editor_platform()
        {
            Assert.That(CapturePermissionPolicy.Current, Is.EqualTo(CapturePermissionPlatform.Editor),
                "UNITY_EDITOR must be resolved before UNITY_ANDROID and UNITY_IOS, including when that build target is active.");
        }

        [Test]
        public void When_platform_is_editor_expect_granted_without_dialog()
        {
            AssertWithoutDialog(CapturePermissionPlatform.Editor, CapturePermissionStatus.Granted,
                "The Editor must not show a capture permission dialog.");
        }

        [Test]
        public void When_platform_is_standalone_expect_granted_without_dialog()
        {
            AssertWithoutDialog(CapturePermissionPlatform.StandalonePlayer, CapturePermissionStatus.Granted,
                "Windows, macOS, and Linux players must not show a capture permission dialog.");
        }

        [Test]
        public void When_platform_is_other_expect_unsupported_without_dialog()
        {
            AssertWithoutDialog(CapturePermissionPlatform.Other, CapturePermissionStatus.Unsupported,
                "Players without a capture permission API, including WebGL and UWP, must not throw or show a dialog.");
        }

        [Test]
        public void When_platform_is_android_player_expect_operating_system_decision()
        {
            AssertNeedsOperatingSystem(CapturePermissionPlatform.AndroidPlayer,
                "Android player permission is an operating-system result, not an automatic grant.");
        }

        [Test]
        public void When_platform_is_ios_player_expect_operating_system_decision()
        {
            AssertNeedsOperatingSystem(CapturePermissionPlatform.IosPlayer,
                "iOS player permission is an operating-system result, not an automatic grant.");
        }

        [TestCase(CapturePermissionKind.Camera)]
        [TestCase(CapturePermissionKind.Microphone)]
        public void When_editor_reads_permission_expect_granted(CapturePermissionKind kind)
        {
            Assert.That(CapturePermissionRequests.HasPermission(kind), Is.True,
                "The Editor reports capture permission as granted and does not show a dialog.");
        }

        [TestCase(CapturePermissionKind.Camera)]
        [TestCase(CapturePermissionKind.Microphone)]
        public void When_editor_requests_permission_expect_granted_without_dialog(CapturePermissionKind kind)
        {
            var request = CapturePermissionRequests.RequestAsync(kind, CancellationToken.None, null);

            Assert.That(request.IsCompleted, Is.True,
                "The Editor must resolve permission without waiting for a system dialog.");
            Assert.That(request.Result, Is.EqualTo(CapturePermissionStatus.Granted),
                "The Editor reports capture permission as granted.");
        }

        [Test]
        public void When_request_is_already_cancelled_expect_operation_canceled()
        {
            Assert.That(
                () => CapturePermissionRequests.RequestAsync(CapturePermissionKind.Camera, new CancellationToken(true), null),
                Throws.TypeOf<OperationCanceledException>(),
                "A cancelled token must throw before a permission dialog is shown.");
        }

        [Test]
        public void When_read_is_off_the_main_thread_expect_invalid_operation()
        {
            AssertOffMainThread(() => CapturePermissionRequests.HasPermission(CapturePermissionKind.Camera),
                "A permission query off the Unity main thread must throw instead of calling the operating system.");
        }

        [Test]
        public void When_request_is_off_the_main_thread_expect_invalid_operation()
        {
            AssertOffMainThread(
                () => CapturePermissionRequests.RequestAsync(CapturePermissionKind.Microphone, CancellationToken.None, null),
                "A permission request off the Unity main thread must throw instead of showing a dialog.");
        }

        [Test]
        public void When_android_callback_permission_differs_expect_ignored()
        {
            var mapped = CapturePermissionCallback.TryMap(
                "android.permission.CAMERA",
                "android.permission.RECORD_AUDIO",
                granted: true,
                out _);

            Assert.That(mapped, Is.False,
                "A callback for a different permission must not complete the camera or microphone request.");
        }

        [Test]
        public void When_android_callback_permission_matches_and_is_granted_expect_granted()
        {
            var mapped = CapturePermissionCallback.TryMap(
                "android.permission.CAMERA",
                "android.permission.CAMERA",
                granted: true,
                out var status);

            Assert.That(mapped, Is.True, "A callback for the requested permission must be accepted.");
            Assert.That(status, Is.EqualTo(CapturePermissionStatus.Granted),
                "PermissionGranted must map to Granted.");
        }

        [Test]
        public void When_android_callback_permission_matches_and_is_denied_expect_denied()
        {
            var mapped = CapturePermissionCallback.TryMap(
                "android.permission.RECORD_AUDIO",
                "android.permission.RECORD_AUDIO",
                granted: false,
                out var status);

            Assert.That(mapped, Is.True, "A callback for the requested permission must be accepted.");
            Assert.That(status, Is.EqualTo(CapturePermissionStatus.Denied),
                "PermissionDenied and PermissionDeniedAndDontAskAgain must map to Denied.");
        }

        [Test]
        public void When_runner_is_detached_expect_pending_request_canceled()
        {
            var completion = new TaskCompletionSource<CapturePermissionStatus>();
            _pendingRequests.Track(completion);

            _pendingRequests.CancelPending();

            Assert.That(completion.Task.IsCanceled, Is.True,
                "Detaching the client runner must cancel an iOS permission request that is still waiting.");
        }

        [Test]
        public void When_request_completed_before_detach_expect_granted_status_kept()
        {
            var completion = new TaskCompletionSource<CapturePermissionStatus>();
            _pendingRequests.Track(completion);
            var completed = _pendingRequests.TryComplete(completion, CapturePermissionStatus.Granted);

            _pendingRequests.CancelPending();

            Assert.That(completed, Is.True, "The operating-system result must complete the request.");
            Assert.That(completion.Task.Status, Is.EqualTo(TaskStatus.RanToCompletion),
                "A request that already finished must keep its status when the runner is detached.");
            Assert.That(completion.Task.Result, Is.EqualTo(CapturePermissionStatus.Granted),
                "A finished request must not be reported as Denied.");
        }

        [Test]
        public void When_result_arrives_after_detach_expect_request_stays_canceled()
        {
            var completion = new TaskCompletionSource<CapturePermissionStatus>();
            _pendingRequests.Track(completion);
            _pendingRequests.CancelPending();

            var completed = _pendingRequests.TryComplete(completion, CapturePermissionStatus.Denied);

            Assert.That(completed, Is.False, "A late operating-system result must not replace cancellation.");
            Assert.That(completion.Task.IsCanceled, Is.True,
                "The request stays canceled after the runner is detached.");
        }

        private static void AssertWithoutDialog(CapturePermissionPlatform platform, CapturePermissionStatus expected,
            string message)
        {
            var resolved = CapturePermissionPolicy.TryResolveWithoutDialog(platform, out var status);

            Assert.That(resolved, Is.True, message);
            Assert.That(status, Is.EqualTo(expected), message);
        }

        private static void AssertNeedsOperatingSystem(CapturePermissionPlatform platform, string message)
        {
            var resolved = CapturePermissionPolicy.TryResolveWithoutDialog(platform, out _);

            Assert.That(resolved, Is.False, message);
        }

        private static void AssertOffMainThread(Action call, string message)
        {
            Exception captured = null;
            var worker = new Thread(() =>
            {
                try
                {
                    call();
                }
                catch (Exception exception)
                {
                    captured = exception;
                }
            });

            worker.Start();
            worker.Join();

            Assert.That(captured, Is.InstanceOf<InvalidOperationException>(), message);
        }

        private PendingCapturePermissionRequests _pendingRequests;
    }
}
#endif
