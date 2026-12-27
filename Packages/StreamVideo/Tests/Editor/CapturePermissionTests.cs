#if STREAM_TESTS_ENABLED
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using StreamVideo.Core;
using StreamVideo.Core.Configs;
using StreamVideo.Core.DeviceManagers;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Core.LowLevelClient.WebSockets;
using StreamVideo.ExampleProject.UIToolkit.Views;
using StreamVideo.Libs.Logs;
using StreamVideo.Libs.NetworkMonitors;
using StreamVideo.Libs.Serialization;
using StreamVideo.Libs.Time;
using UnityEngine;
using UnityEngine.UIElements;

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

    /// <summary>
    /// Tests for <see cref="StreamVideoDeviceManager"/> when camera capture permission is denied or revoked (UNI-371).
    /// </summary>
    internal sealed class VideoCapturePermissionGuardTests
    {
        [SetUp]
        public void SetUp()
        {
            _hasCapturePermission = true;
            _enabledChanges = new List<bool>();
            _driver = new StubCameraCaptureDriver();
            _logs = Substitute.For<ILogs>();
            _client = Substitute.For<IInternalStreamVideoClient>();

            var sfuFactory = Substitute.For<ISfuWebSocketFactory>();
            sfuFactory.Create().Returns(Substitute.For<ISfuWebSocket>());

            _rtcSession = new RtcSession(
                sfuWebSocketFactory: sfuFactory,
                httpClientFactory: _ => null,
                logs: _logs,
                serializer: Substitute.For<ISerializer>(),
                timeService: Substitute.For<ITimeService>(),
                lowLevelClient: null,
                config: Substitute.For<IStreamClientConfig>(),
                networkMonitor: Substitute.For<INetworkMonitor>());

            _manager = new StreamVideoDeviceManager(
                _rtcSession,
                _client,
                _logs,
                _driver,
                hasCapturePermission: () => _hasCapturePermission);
            _manager.IsEnabledChanged += enabled => _enabledChanges.Add(enabled);
        }

        [TearDown]
        public void TearDown()
        {
            _manager?.Dispose();
            _rtcSession?.Dispose();
            _driver?.DisposeAll();
        }

        [Test]
        public void When_camera_permission_is_denied_expect_enable_rejected_and_camera_not_started()
        {
            _hasCapturePermission = false;

            _manager.Enable();
            _manager.SetEnabled(true);

            Assert.That(_manager.HasCapturePermission, Is.False,
                "HasCapturePermission must report false when camera permission is denied.");
            Assert.That(_manager.IsEnabled, Is.False,
                "Enabling the camera without capture permission must keep IsEnabled false.");
            Assert.That(_rtcSession.PublisherVideoTrackIsEnabled, Is.False,
                "RtcSession must not mark publisher video enabled when camera permission is denied.");
            Assert.That(_driver.PlayCallCount, Is.EqualTo(0),
                "Camera capture must not start when permission is denied.");
            Assert.That(_enabledChanges, Is.Empty,
                "IsEnabledChanged must not fire when camera enable is rejected due to denied permission.");
        }

        [Test]
        public void When_camera_permission_is_denied_expect_select_device_with_enable_keeps_camera_disabled()
        {
            var device = new CameraDeviceInfo("Front Camera", isFrontFacing: true, _manager);
            _hasCapturePermission = false;

            _manager.SelectDevice(device, VideoResolution.Res_720p, enable: true);

            Assert.That(_manager.IsEnabled, Is.False,
                "SelectDevice(enable: true) must keep camera disabled when camera permission is denied.");
            Assert.That(_rtcSession.PublisherVideoTrackIsEnabled, Is.False,
                "RtcSession publisher video must stay disabled when camera permission is denied.");
            Assert.That(_driver.PlayCallCount, Is.EqualTo(0),
                "Camera must not start playing when camera permission is denied.");
        }

        [Test]
        public void When_camera_permission_is_revoked_while_enabled_expect_sync_disables_camera()
        {
            var device = new CameraDeviceInfo("Front Camera", isFrontFacing: true, _manager);
            _manager.SelectDevice(device, VideoResolution.Res_720p, enable: true);
            Assert.That(_manager.IsEnabled, Is.True, "Precondition: camera starts enabled with permission.");

            _hasCapturePermission = false;
            _manager.SyncCapturePermissionState();

            Assert.That(_manager.IsEnabled, Is.False,
                "SyncCapturePermissionState must disable an enabled camera once permission is revoked.");
            Assert.That(_rtcSession.PublisherVideoTrackIsEnabled, Is.False,
                "RtcSession publisher video must be disabled once permission is revoked.");
            Assert.That(_driver.IsPlaying(_manager.GetSelectedDeviceWebCamTexture()), Is.False,
                "Active camera playback must stop once permission is revoked.");
        }

        private sealed class StubCameraCaptureDriver : StreamVideoDeviceManager.ICameraCaptureDriver
        {
            public float UnscaledTime => 0f;
            public int PlayCallCount { get; private set; }

            public bool IsPlaying(WebCamTexture camera) => camera != null && _playing.Contains(camera);

            public bool DidUpdateThisFrame(WebCamTexture camera) => false;

            public void Play(WebCamTexture camera)
            {
                PlayCallCount++;
                if (camera != null)
                {
                    _playing.Add(camera);
                }
            }

            public void Stop(WebCamTexture camera)
            {
                if (camera != null)
                {
                    _playing.Remove(camera);
                }
            }

            public WebCamTexture Create(string deviceName, int width, int height, int fps)
            {
                var texture = new WebCamTexture(deviceName, width, height, fps);
                _created.Add(texture);
                return texture;
            }

            public void Destroy(WebCamTexture camera)
            {
                if (camera != null)
                {
                    _playing.Remove(camera);
                    UnityEngine.Object.DestroyImmediate(camera);
                }
            }

            public void DisposeAll()
            {
                for (var i = 0; i < _created.Count; i++)
                {
                    if (_created[i] != null)
                    {
                        UnityEngine.Object.DestroyImmediate(_created[i]);
                    }
                }

                _created.Clear();
                _playing.Clear();
            }

            private readonly HashSet<WebCamTexture> _playing = new HashSet<WebCamTexture>();
            private readonly List<WebCamTexture> _created = new List<WebCamTexture>();
        }

        private bool _hasCapturePermission;
        private List<bool> _enabledChanges;
        private StubCameraCaptureDriver _driver;
        private ILogs _logs;
        private IInternalStreamVideoClient _client;
        private RtcSession _rtcSession;
        private StreamVideoDeviceManager _manager;
    }

    /// <summary>
    /// Tests for <see cref="CallControls"/> device button state when capture permission is granted or denied (UNI-371).
    /// </summary>
    internal sealed class CallControlsPermissionTests
    {
        [Test]
        public void When_device_is_unavailable_expect_button_disabled_and_shown_off()
        {
            var button = new Button();
            var icon = new VisualElement();

            CallControls.UpdateDeviceButton(button, icon, isEnabled: true, "icon--mic", "icon--mic-off",
                isAvailable: false);

            Assert.That(button.enabledSelf, Is.False,
                "A control for a denied permission must be disabled so the user cannot toggle it with no effect.");
            Assert.That(button.ClassListContains("is-off"), Is.True,
                "An unavailable device button must display the off state.");
            Assert.That(button.ClassListContains("is-unavailable"), Is.True,
                "An unavailable device button must carry the unavailable class.");
            Assert.That(icon.ClassListContains("icon--mic-off"), Is.True,
                "An unavailable device button must display the off icon.");
            Assert.That(icon.ClassListContains("icon--mic"), Is.False,
                "An unavailable device button must never display the active icon even if isEnabled was true.");
        }

        [Test]
        public void When_device_is_available_and_enabled_expect_button_enabled_and_shown_on()
        {
            var button = new Button();
            var icon = new VisualElement();

            CallControls.UpdateDeviceButton(button, icon, isEnabled: true, "icon--videocam", "icon--videocam-off",
                isAvailable: true);

            Assert.That(button.enabledSelf, Is.True,
                "A permitted device button must stay interactable.");
            Assert.That(button.ClassListContains("is-off"), Is.False,
                "An enabled device button must not have the off class.");
            Assert.That(button.ClassListContains("is-unavailable"), Is.False,
                "An available device button must not have the unavailable class.");
            Assert.That(icon.ClassListContains("icon--videocam"), Is.True,
                "An enabled device button must display the active icon.");
            Assert.That(icon.ClassListContains("icon--videocam-off"), Is.False,
                "An enabled device button must not display the off icon.");
        }

        [Test]
        public void When_toggling_device_without_permission_expect_toggle_rejected_and_enabled_device_disabled()
        {
            var setCalls = new List<bool>();

            var toggledFromOff = CallControls.TryToggleDevice(hasPermission: false, currentEnabled: false,
                enabled => setCalls.Add(enabled));
            Assert.That(toggledFromOff, Is.False,
                "Toggling a denied device from off must be rejected.");
            Assert.That(setCalls, Is.Empty,
                "A denied off device must not invoke SetEnabled(true).");

            var toggledFromOn = CallControls.TryToggleDevice(hasPermission: false, currentEnabled: true,
                enabled => setCalls.Add(enabled));
            Assert.That(toggledFromOn, Is.False,
                "Toggling a denied device that was still on must be rejected.");
            Assert.That(setCalls, Is.EqualTo(new[] { false }),
                "A denied device that was still enabled must be forced off.");
        }

        [Test]
        public void When_toggling_device_with_permission_expect_state_flips()
        {
            var state = true;

            Assert.That(CallControls.TryToggleDevice(hasPermission: true, state, next => state = next), Is.True,
                "Toggling a permitted device must succeed.");
            Assert.That(state, Is.False, "First toggle must mute the enabled device.");

            Assert.That(CallControls.TryToggleDevice(hasPermission: true, state, next => state = next), Is.True,
                "Toggling again must succeed.");
            Assert.That(state, Is.True, "Second toggle must unmute the disabled device.");
        }
    }
}
#endif
