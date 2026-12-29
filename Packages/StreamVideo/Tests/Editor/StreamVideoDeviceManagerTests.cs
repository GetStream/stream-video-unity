#if STREAM_TESTS_ENABLED
using System;
using System.Collections.Generic;
using NSubstitute;
using NUnit.Framework;
using StreamVideo.Core;
using StreamVideo.Core.Configs;
using StreamVideo.Core.DeviceManagers;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Core.LowLevelClient.WebSockets;
using StreamVideo.Libs.Logs;
using StreamVideo.Libs.NetworkMonitors;
using StreamVideo.Libs.Serialization;
using StreamVideo.Libs.Time;
using UnityEngine;
using Object = UnityEngine.Object;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for <see cref="StreamVideoDeviceManager"/> and <see cref="VideoDeviceError"/>.
    /// </summary>
    internal sealed class StreamVideoDeviceManagerTests
    {
        [SetUp]
        public void SetUp()
        {
            _driver = new FakeCameraCaptureDriver();
            _logs = Substitute.For<ILogs>();
            _client = Substitute.For<IInternalStreamVideoClient>();
            _errors = new List<VideoDeviceError>();
            _enabledChanges = new List<bool>();
            _eventTimeline = new List<string>();

            var sfuFactory = Substitute.For<ISfuWebSocketFactory>();
            sfuFactory.Create().Returns(Substitute.For<ISfuWebSocket>());

            _rtcSession = new RtcSession(
                sfuWebSocketFactory: sfuFactory,
                httpClientFactory: _ => null,
                logs: _logs,
                serializer: Substitute.For<ISerializer>(),
                timeService: Substitute.For<ITimeService>(),
                lowLevelClient: null,
                config: StreamClientConfig.Default,
                networkMonitor: Substitute.For<INetworkMonitor>());

            _manager = new StreamVideoDeviceManager(
                _rtcSession,
                _client,
                _logs,
                _driver,
                hasCapturePermission: () => true);

            _manager.IsEnabledChanged += enabled =>
            {
                _enabledChanges.Add(enabled);
                _eventTimeline.Add($"enabled:{enabled}");
            };
            _manager.DeviceError += error =>
            {
                _errors.Add(error);
                _eventTimeline.Add($"error:{error.Kind}");
            };
        }

        [TearDown]
        public void TearDown()
        {
            _manager?.Dispose();
            _rtcSession?.Dispose();
            _driver?.DisposeAll();
        }

        [Test]
        public void When_selecting_same_device_resolution_and_fps_expect_existing_camera_reused()
        {
            var front = new CameraDeviceInfo("Front Camera", true, _manager);
            _manager.SelectDevice(front, VideoResolution.Res_720p, enable: false, requestedFPS: 30);
            var firstCamera = _manager.GetSelectedDeviceWebCamTexture();

            _manager.SelectDevice(front, VideoResolution.Res_720p, enable: false, requestedFPS: 30);

            Assert.That(_driver.CreatedCount, Is.EqualTo(1),
                "Selecting the same camera with identical resolution and FPS must not recreate the WebCamTexture.");
            Assert.That(_manager.GetSelectedDeviceWebCamTexture(), Is.SameAs(firstCamera),
                "The existing WebCamTexture instance must be reused when device, resolution, and FPS are unchanged.");
            Assert.That(_driver.Destroyed, Is.Empty,
                "Reusing the existing WebCamTexture must not destroy it.");
        }

        [Test]
        public void When_selecting_different_device_name_at_same_resolution_and_fps_expect_new_camera_created()
        {
            var front = new CameraDeviceInfo("Front Camera", true, _manager);
            var rear = new CameraDeviceInfo("Rear Camera", false, _manager);
            _manager.SelectDevice(front, VideoResolution.Res_720p, enable: false, requestedFPS: 30);
            var firstCamera = _manager.GetSelectedDeviceWebCamTexture();

            _manager.SelectDevice(rear, VideoResolution.Res_720p, enable: false, requestedFPS: 30);
            var secondCamera = _manager.GetSelectedDeviceWebCamTexture();

            Assert.That(_driver.CreatedCount, Is.EqualTo(2),
                "Switching to a different camera device name must create a new WebCamTexture.");
            Assert.That(secondCamera, Is.Not.SameAs(firstCamera),
                "A new WebCamTexture instance must replace the previous one when the device name changes.");
            Assert.That(secondCamera.deviceName, Is.EqualTo("Rear Camera"),
                "The newly created WebCamTexture must target the newly selected device.");
            Assert.That(_driver.Destroyed, Is.EqualTo(new[] { firstCamera }),
                "Switching to a different camera device must destroy the replaced WebCamTexture.");
        }

        [Test]
        public void When_selecting_same_device_with_different_fps_expect_new_camera_created()
        {
            var front = new CameraDeviceInfo("Front Camera", true, _manager);
            _manager.SelectDevice(front, VideoResolution.Res_720p, enable: false, requestedFPS: 30);
            var firstCamera = _manager.GetSelectedDeviceWebCamTexture();

            _manager.SelectDevice(front, VideoResolution.Res_720p, enable: false, requestedFPS: 60);
            var secondCamera = _manager.GetSelectedDeviceWebCamTexture();

            Assert.That(_driver.CreatedCount, Is.EqualTo(2),
                "Changing requested FPS on the same camera must create a new WebCamTexture.");
            Assert.That(secondCamera, Is.Not.SameAs(firstCamera),
                "A new WebCamTexture instance must be created when FPS changes.");
            Assert.That(secondCamera.requestedFPS, Is.EqualTo(60f).Within(0.01f),
                "The newly created WebCamTexture must use the updated FPS.");
            Assert.That(_driver.Destroyed, Is.EqualTo(new[] { firstCamera }),
                "Changing requested FPS must destroy the replaced WebCamTexture.");
        }

        [Test]
        public void When_selecting_same_device_with_different_resolution_expect_new_camera_created()
        {
            var front = new CameraDeviceInfo("Front Camera", true, _manager);
            _manager.SelectDevice(front, VideoResolution.Res_720p, enable: false, requestedFPS: 30);
            var firstCamera = _manager.GetSelectedDeviceWebCamTexture();

            _manager.SelectDevice(front, VideoResolution.Res_1080p, enable: false, requestedFPS: 30);
            var secondCamera = _manager.GetSelectedDeviceWebCamTexture();

            Assert.That(_driver.CreatedCount, Is.EqualTo(2),
                "Changing requested resolution on the same camera must create a new WebCamTexture.");
            Assert.That(secondCamera, Is.Not.SameAs(firstCamera),
                "A new WebCamTexture instance must be created when resolution changes.");
            Assert.That(secondCamera.requestedWidth, Is.EqualTo(1920),
                "The newly created WebCamTexture must use the updated width.");
            Assert.That(secondCamera.requestedHeight, Is.EqualTo(1080),
                "The newly created WebCamTexture must use the updated height.");
            Assert.That(_driver.Destroyed, Is.EqualTo(new[] { firstCamera }),
                "Changing requested resolution must destroy the replaced WebCamTexture.");
        }

        [Test]
        public void When_switching_enabled_camera_expect_new_source_assigned_before_previous_texture_destroyed()
        {
            var front = new CameraDeviceInfo("Front Camera", true, _manager);
            var rear = new CameraDeviceInfo("Rear Camera", false, _manager);
            _manager.SelectDevice(front, VideoResolution.Res_720p, enable: true, requestedFPS: 30);
            var firstCamera = _manager.GetSelectedDeviceWebCamTexture();

            var order = new List<string>();
            _client.When(c => c.SetCameraInputSource(Arg.Any<WebCamTexture>()))
                .Do(_ => order.Add("assign"));
            _driver.OnDestroyed = _ => order.Add("destroy");

            _manager.SelectDevice(rear, VideoResolution.Res_720p, enable: true, requestedFPS: 30);
            var secondCamera = _manager.GetSelectedDeviceWebCamTexture();

            Assert.That(secondCamera, Is.Not.Null.And.Not.SameAs(firstCamera),
                "Switching enabled cameras must install a new WebCamTexture.");
            Assert.That(_driver.Destroyed, Is.EqualTo(new[] { firstCamera }),
                "Switching enabled cameras must destroy the replaced WebCamTexture.");
            Assert.That(order, Is.EqualTo(new[] { "assign", "destroy" }),
                "The new camera input source must be assigned before the previous WebCamTexture is destroyed.");
        }

        [Test]
        public void When_camera_play_does_not_enter_playing_state_expect_start_failed_error_and_disabled()
        {
            var front = new CameraDeviceInfo("Broken Camera", true, _manager);
            _driver.PlaySucceeds = false;

            _manager.SelectDevice(front, VideoResolution.Res_720p, enable: true);

            Assert.That(_manager.IsEnabled, Is.False,
                "IsEnabled must revert to false when WebCamTexture.Play fails to enter playing state.");
            Assert.That(_rtcSession.PublisherVideoTrackIsEnabled, Is.False,
                "RtcSession publisher video state must revert to false on camera start failure.");
            Assert.That(_manager.IsWaitingForCameraStart, Is.False,
                "A synchronous camera start failure must not leave a pending start.");
            Assert.That(_manager.IsCaptureActive, Is.False,
                "Capture must not be active when camera Play fails.");
            Assert.That(_eventTimeline, Is.EqualTo(new[] { "enabled:True", "enabled:False", "error:StartFailed" }),
                "IsEnabledChanged must emit requested true, revert to false, and then raise DeviceError.");
            Assert.That(_errors.Count, Is.EqualTo(1),
                "Exactly one DeviceError must be raised when camera Play fails.");
            Assert.That(_errors[0].Device, Is.EqualTo(front),
                "VideoDeviceError must identify the camera device that failed.");
            Assert.That(_errors[0].Kind, Is.EqualTo(VideoDeviceErrorKind.StartFailed),
                "VideoDeviceError.Kind must be StartFailed when WebCamTexture.Play fails.");
            Assert.That(_errors[0].Message, Is.Not.Empty,
                "VideoDeviceError must include a diagnostic message.");
            _client.DidNotReceive().SetCameraInputSource(Arg.Any<WebCamTexture>());
        }

        [Test]
        public void When_camera_play_throws_expect_start_failed_error_and_disabled()
        {
            var front = new CameraDeviceInfo("Faulty Camera", true, _manager);
            _driver.PlayException = new InvalidOperationException("Camera hardware busy");

            _manager.SelectDevice(front, VideoResolution.Res_720p, enable: true);

            Assert.That(_manager.IsEnabled, Is.False,
                "IsEnabled must revert to false when WebCamTexture.Play throws.");
            Assert.That(_manager.IsWaitingForCameraStart, Is.False,
                "An exception from WebCamTexture.Play must not leave a pending start.");
            Assert.That(_eventTimeline, Is.EqualTo(new[] { "enabled:True", "enabled:False", "error:StartFailed" }),
                "Throwing Play must revert requested state before raising DeviceError.");
            Assert.That(_errors.Count, Is.EqualTo(1),
                "Exactly one DeviceError must be raised when Play throws.");
            Assert.That(_errors[0].Kind, Is.EqualTo(VideoDeviceErrorKind.StartFailed),
                "VideoDeviceError.Kind must be StartFailed when Play throws.");
            Assert.That(_errors[0].Device, Is.EqualTo(front),
                "VideoDeviceError must reference the camera that threw.");
            _logs.Received(1).Exception(Arg.Any<InvalidOperationException>());
        }

        [Test]
        public void When_camera_create_throws_on_enable_expect_start_failed_error_and_disabled()
        {
            var front = new CameraDeviceInfo("Front Camera", true, _manager);
            var broken = new CameraDeviceInfo("Uncreatable Camera", false, _manager);

            _manager.SelectDevice(front, VideoResolution.Res_720p, enable: true);
            var previousCamera = _manager.GetSelectedDeviceWebCamTexture();
            _driver.SetDidUpdateThisFrame(previousCamera, true);
            AdvanceTo(0.1f);
            _eventTimeline.Clear();
            _errors.Clear();

            _driver.CreateException = new InvalidOperationException("Driver unavailable");
            _manager.SelectDevice(broken, VideoResolution.Res_720p, enable: true);

            Assert.That(_manager.IsEnabled, Is.False,
                "IsEnabled must revert to false when creating the newly selected camera throws.");
            Assert.That(_manager.GetSelectedDeviceWebCamTexture(), Is.Null,
                "Active camera must be cleared when creating the newly selected camera throws.");
            Assert.That(_driver.Destroyed, Is.EqualTo(new[] { previousCamera }),
                "Previous WebCamTexture must be destroyed when creating the newly selected camera throws.");
            Assert.That(_eventTimeline, Is.EqualTo(new[] { "enabled:False", "error:StartFailed" }),
                "Create failure while enabled must revert IsEnabled to false before raising DeviceError.");
            Assert.That(_errors.Count, Is.EqualTo(1),
                "Exactly one DeviceError must be raised when camera creation throws.");
            Assert.That(_errors[0].Device, Is.EqualTo(broken),
                "VideoDeviceError must identify the device whose creation failed.");
            Assert.That(_errors[0].Kind, Is.EqualTo(VideoDeviceErrorKind.StartFailed),
                "VideoDeviceError.Kind must be StartFailed when camera creation throws.");
        }

        [Test]
        public void When_camera_create_returns_null_while_replacing_existing_camera_expect_previous_texture_destroyed()
        {
            var front = new CameraDeviceInfo("Front Camera", true, _manager);
            var broken = new CameraDeviceInfo("Null Camera", false, _manager);

            _manager.SelectDevice(front, VideoResolution.Res_720p, enable: false);
            var previousCamera = _manager.GetSelectedDeviceWebCamTexture();

            _driver.CreateReturnsNull = true;
            _manager.SelectDevice(broken, VideoResolution.Res_720p, enable: false);

            Assert.That(_manager.GetSelectedDeviceWebCamTexture(), Is.Null,
                "Active camera must be cleared when camera creation returns null.");
            Assert.That(_driver.Destroyed, Is.EqualTo(new[] { previousCamera }),
                "Previous WebCamTexture must be destroyed when replacement creation returns null.");
            Assert.That(_errors, Is.Empty,
                "Selecting with enable: false must not raise DeviceError when replacement creation returns null.");
        }

        [Test]
        public void When_enabling_after_camera_create_failure_and_create_still_fails_expect_reverted_and_device_error()
        {
            var broken = new CameraDeviceInfo("Uncreatable Camera", false, _manager);
            _driver.CreateException = new InvalidOperationException("Driver unavailable");

            _manager.SelectDevice(broken, VideoResolution.Res_720p, enable: true);
            Assert.That(_manager.IsEnabled, Is.False,
                "Precondition: initial SelectDevice create failure keeps IsEnabled false.");
            Assert.That(_errors.Count, Is.EqualTo(1),
                "Precondition: initial SelectDevice create failure raises one DeviceError.");

            _eventTimeline.Clear();
            _errors.Clear();

            _manager.Enable();

            Assert.That(_manager.IsEnabled, Is.False,
                "Retrying Enable when camera creation still fails must revert IsEnabled to false instead of leaving a silent dead state.");
            Assert.That(_eventTimeline, Is.EqualTo(new[] { "enabled:True", "enabled:False", "error:StartFailed" }),
                "Retry create failure must emit IsEnabledChanged(true), revert with IsEnabledChanged(false), and raise DeviceError.");
            Assert.That(_errors.Count, Is.EqualTo(1),
                "Exactly one DeviceError must be raised when retry camera creation fails.");
            Assert.That(_errors[0].Device, Is.EqualTo(broken),
                "VideoDeviceError must identify the selected camera whose creation failed on retry.");
            Assert.That(_errors[0].Kind, Is.EqualTo(VideoDeviceErrorKind.StartFailed),
                "Retry create failure must report VideoDeviceErrorKind.StartFailed.");
        }

        [Test]
        public void When_enabling_after_camera_create_failure_recovers_expect_camera_created_with_requested_settings_and_started()
        {
            var rear = new CameraDeviceInfo("Recoverable Camera", false, _manager);
            _driver.CreateReturnsNull = true;

            _manager.SelectDevice(rear, VideoResolution.Res_1080p, enable: false, requestedFPS: 60);
            Assert.That(_manager.GetSelectedDeviceWebCamTexture(), Is.Null,
                "Precondition: failed create leaves active camera null.");
            Assert.That(_manager.SelectedDevice, Is.EqualTo(rear),
                "Precondition: SelectedDevice records the chosen device.");
            Assert.That(_errors, Is.Empty,
                "Selecting with enable: false must not raise DeviceError before capture is requested.");

            _driver.CreateReturnsNull = false;
            _manager.Enable();

            var camera = _manager.GetSelectedDeviceWebCamTexture();
            Assert.That(camera, Is.Not.Null,
                "Enable must recreate the WebCamTexture for the selected device after an earlier create failure.");
            Assert.That(camera.deviceName, Is.EqualTo("Recoverable Camera"),
                "The recreated WebCamTexture must target the previously selected device.");
            Assert.That(camera.requestedWidth, Is.EqualTo(1920),
                "The recreated WebCamTexture must preserve the requested width from SelectDevice.");
            Assert.That(camera.requestedHeight, Is.EqualTo(1080),
                "The recreated WebCamTexture must preserve the requested height from SelectDevice.");
            Assert.That(camera.requestedFPS, Is.EqualTo(60f).Within(0.01f),
                "The recreated WebCamTexture must preserve the requested FPS from SelectDevice.");
            Assert.That(_driver.IsPlaying(camera), Is.True,
                "The recreated camera must be started on Enable.");
            Assert.That(_manager.IsEnabled, Is.True,
                "IsEnabled must stay true when retry creation and Play succeed.");
            Assert.That(_manager.IsWaitingForCameraStart, Is.True,
                "The recreated camera must enter pending-start monitoring until the first frame arrives.");
            _client.Received(1).SetCameraInputSource(camera);

            _driver.SetDidUpdateThisFrame(camera, true);
            AdvanceTo(0.1f);

            Assert.That(_manager.IsCaptureActive, Is.True,
                "Capture must become active once the recreated camera delivers a frame.");
            Assert.That(_errors, Is.Empty,
                "No DeviceError should be raised when lazy recreation succeeds.");
        }

        [Test]
        public void When_switching_to_failing_camera_while_already_enabled_expect_disabled_and_not_reenabled()
        {
            var front = new CameraDeviceInfo("Working Camera", true, _manager);
            var broken = new CameraDeviceInfo("Broken Camera", false, _manager);

            _manager.SelectDevice(front, VideoResolution.Res_720p, enable: true);
            _driver.SetDidUpdateThisFrame(_manager.GetSelectedDeviceWebCamTexture(), true);
            AdvanceTo(0.1f);
            _eventTimeline.Clear();
            _errors.Clear();

            _driver.PlaySucceeds = false;
            _manager.SelectDevice(broken, VideoResolution.Res_720p, enable: true);

            Assert.That(_manager.IsEnabled, Is.False,
                "Switching while enabled to a camera whose Play fails must revert IsEnabled to false and not re-enable it.");
            Assert.That(_eventTimeline, Is.EqualTo(new[] { "enabled:False", "error:StartFailed" }),
                "Switching to a broken camera while enabled must emit IsEnabledChanged(false) before DeviceError.");
            Assert.That(_errors.Count, Is.EqualTo(1),
                "Exactly one DeviceError must fire for the broken camera.");
            Assert.That(_errors[0].Device, Is.EqualTo(broken),
                "VideoDeviceError must reference the newly selected broken camera.");
        }

        [Test]
        public void When_camera_delivers_no_frame_within_timeout_expect_disabled_and_start_timed_out_error()
        {
            var front = new CameraDeviceInfo("Stuck Camera", true, _manager);

            _manager.SelectDevice(front, VideoResolution.Res_720p, enable: true);

            Assert.That(_manager.IsEnabled, Is.True,
                "IsEnabled reflects requested state immediately while waiting for the first frame.");
            Assert.That(_manager.IsWaitingForCameraStart, Is.True,
                "Manager must enter pending-start state until the camera delivers its first frame.");
            Assert.That(_manager.IsCaptureActive, Is.False,
                "Capture must not be marked active before a frame arrives.");
            Assert.That(_eventTimeline, Is.EqualTo(new[] { "enabled:True" }),
                "IsEnabledChanged(true) must fire immediately for the requested state.");

            AdvanceTo(0f);
            AdvanceTo(StreamVideoDeviceManager.CameraStartTimeoutSeconds - 0.05f);

            Assert.That(_manager.IsEnabled, Is.True,
                "Camera must stay enabled before the start timeout expires.");
            Assert.That(_manager.IsWaitingForCameraStart, Is.True,
                "Manager must continue polling until the start timeout elapses.");
            Assert.That(_errors, Is.Empty,
                "No error should be raised before the camera start timeout expires.");

            AdvanceTo(StreamVideoDeviceManager.CameraStartTimeoutSeconds);

            Assert.That(_manager.IsWaitingForCameraStart, Is.False,
                "Pending start must clear when the camera start timeout expires.");
            Assert.That(_manager.IsCaptureActive, Is.False,
                "A timed-out camera must not be marked as actively capturing.");
            Assert.That(_manager.IsEnabled, Is.False,
                "IsEnabled must revert to false when camera start times out.");
            Assert.That(_rtcSession.PublisherVideoTrackIsEnabled, Is.False,
                "RtcSession publisher video state must revert to false on camera timeout.");
            Assert.That(_driver.IsPlaying(_manager.GetSelectedDeviceWebCamTexture()), Is.False,
                "The timed-out camera must be stopped.");
            Assert.That(_eventTimeline, Is.EqualTo(new[] { "enabled:True", "enabled:False", "error:StartTimedOut" }),
                "Timeout must emit IsEnabledChanged(false) before raising DeviceError(StartTimedOut).");
            Assert.That(_errors.Count, Is.EqualTo(1),
                "Exactly one DeviceError must be raised on camera start timeout.");
            Assert.That(_errors[0].Kind, Is.EqualTo(VideoDeviceErrorKind.StartTimedOut),
                "VideoDeviceError.Kind must be StartTimedOut when no frame arrives within the timeout.");
            Assert.That(_errors[0].Device, Is.EqualTo(front),
                "VideoDeviceError must identify the camera that timed out.");
            Assert.That(_errors[0].Message, Is.Not.Empty,
                "VideoDeviceError must include a diagnostic message.");
        }

        [Test]
        public void When_first_update_comes_long_after_camera_start_expect_timeout_window_to_start_on_first_update()
        {
            var front = new CameraDeviceInfo("Slow Startup Camera", true, _manager);
            _driver.UnscaledTime = 0f;

            _manager.SelectDevice(front, VideoResolution.Res_720p, enable: true);

            AdvanceTo(100f);
            Assert.That(_manager.IsEnabled, Is.True,
                "A startup hitch or scene load before the first Update must not expire the camera start timeout immediately.");
            Assert.That(_manager.IsWaitingForCameraStart, Is.True,
                "Pending start must remain active after anchoring the deadline on the first Update.");
            Assert.That(_errors, Is.Empty,
                "No timeout error should be raised on the first Update after a long startup delay.");

            AdvanceTo(100f + StreamVideoDeviceManager.CameraStartTimeoutSeconds - 0.05f);
            Assert.That(_manager.IsEnabled, Is.True,
                "Camera must stay enabled until the full start timeout elapses after the first Update.");
            Assert.That(_errors, Is.Empty,
                "No timeout error should fire before the anchored timeout elapses.");

            AdvanceTo(100f + StreamVideoDeviceManager.CameraStartTimeoutSeconds);
            Assert.That(_manager.IsEnabled, Is.False,
                "IsEnabled must revert to false once the full start timeout elapses after the first Update.");
            Assert.That(_errors.Count, Is.EqualTo(1),
                "Exactly one timeout error must fire once the anchored window expires.");
            Assert.That(_errors[0].Kind, Is.EqualTo(VideoDeviceErrorKind.StartTimedOut),
                "Expired anchored window must report VideoDeviceErrorKind.StartTimedOut.");
        }

        [Test]
        public void When_disabling_camera_expect_capture_stopped_before_is_enabled_changed_fires()
        {
            var front = new CameraDeviceInfo("Front Camera", true, _manager);
            _manager.SelectDevice(front, VideoResolution.Res_720p, enable: true);
            var camera = _manager.GetSelectedDeviceWebCamTexture();
            _driver.SetDidUpdateThisFrame(camera, true);
            AdvanceTo(0.1f);

            bool? isPlayingInDisableCallback = null;
            _manager.IsEnabledChanged += enabled =>
            {
                if (!enabled)
                {
                    isPlayingInDisableCallback = _driver.IsPlaying(camera);
                }
            };

            _manager.Disable();

            Assert.That(isPlayingInDisableCallback, Is.EqualTo(false),
                "WebCamTexture capture must already be stopped before IsEnabledChanged(false) notifies listeners.");
        }

        [Test]
        public void When_camera_delivers_frame_before_timeout_expect_capture_active_and_no_error()
        {
            var front = new CameraDeviceInfo("USB Camera", true, _manager);

            _manager.SelectDevice(front, VideoResolution.Res_720p, enable: true);
            var camera = _manager.GetSelectedDeviceWebCamTexture();

            AdvanceTo(0.25f);
            Assert.That(_manager.IsWaitingForCameraStart, Is.True,
                "Precondition: still waiting before first frame arrives.");

            _driver.SetDidUpdateThisFrame(camera, true);
            AdvanceTo(0.50f);

            Assert.That(_manager.IsWaitingForCameraStart, Is.False,
                "Waiting must finish once DidUpdateThisFrame reports true.");
            Assert.That(_manager.IsCaptureActive, Is.True,
                "Capture must become active once a frame arrives.");
            Assert.That(_manager.IsEnabled, Is.True,
                "A healthy camera must remain enabled.");

            _driver.SetDidUpdateThisFrame(camera, false);
            AdvanceTo(StreamVideoDeviceManager.CameraStartTimeoutSeconds + 2f);

            Assert.That(_manager.IsEnabled, Is.True,
                "A camera that delivered a frame before the deadline must not time out later.");
            Assert.That(_errors, Is.Empty,
                "No error should be raised when the camera starts within the timeout.");
        }

        [Test]
        public void When_camera_stops_playing_before_first_frame_expect_start_failed_error()
        {
            var front = new CameraDeviceInfo("Flaky Camera", true, _manager);

            _manager.SelectDevice(front, VideoResolution.Res_720p, enable: true);
            var camera = _manager.GetSelectedDeviceWebCamTexture();

            _driver.Stop(camera);
            AdvanceTo(0.5f);

            Assert.That(_manager.IsEnabled, Is.False,
                "IsEnabled must revert to false if the camera stops playing before delivering a frame.");
            Assert.That(_manager.IsWaitingForCameraStart, Is.False,
                "Pending start must clear when the camera stops playing.");
            Assert.That(_errors.Count, Is.EqualTo(1),
                "Exactly one DeviceError must fire when the camera stops before delivering a frame.");
            Assert.That(_errors[0].Kind, Is.EqualTo(VideoDeviceErrorKind.StartFailed),
                "Stopping before the first frame must report StartFailed rather than waiting for timeout.");
            Assert.That(_errors[0].Device, Is.EqualTo(front),
                "VideoDeviceError must identify the camera that stopped.");
        }

        [Test]
        public void When_disabled_before_camera_start_timeout_expect_pending_start_cancelled_without_error()
        {
            var front = new CameraDeviceInfo("Slow Camera", true, _manager);

            _manager.SelectDevice(front, VideoResolution.Res_720p, enable: true);
            AdvanceTo(0.5f);

            _manager.Disable();
            AdvanceTo(StreamVideoDeviceManager.CameraStartTimeoutSeconds + 1f);

            Assert.That(_manager.IsWaitingForCameraStart, Is.False,
                "Disabling the camera must cancel the pending start.");
            Assert.That(_manager.IsCaptureActive, Is.False,
                "Capture must remain inactive after disabling.");
            Assert.That(_driver.IsPlaying(_manager.GetSelectedDeviceWebCamTexture()), Is.False,
                "Disabling while waiting for start must stop the camera.");
            Assert.That(_errors, Is.Empty,
                "User-initiated Disable must not raise a timeout error.");
        }

        [Test]
        public void When_suspended_before_camera_start_timeout_expect_pending_start_cancelled_and_preference_preserved()
        {
            var front = new CameraDeviceInfo("Slow Camera", true, _manager);

            _manager.SelectDevice(front, VideoResolution.Res_720p, enable: true);
            AdvanceTo(0.5f);

            _rtcSession.SetPublisherVideoSuspended(true);
            AdvanceTo(StreamVideoDeviceManager.CameraStartTimeoutSeconds + 1f);

            Assert.That(_manager.IsWaitingForCameraStart, Is.False,
                "Background suspension must cancel the pending camera start.");
            Assert.That(_manager.IsEnabled, Is.True,
                "Requested IsEnabled state must stay true while video is suspended in the background.");
            Assert.That(_errors, Is.Empty,
                "Background suspension during pending start must not raise a DeviceError.");
        }

        [Test]
        public void When_retrying_same_camera_after_failure_expect_second_attempt_starts_capture()
        {
            var front = new CameraDeviceInfo("Recovered Camera", true, _manager);
            _driver.PlaySucceeds = false;

            _manager.SelectDevice(front, VideoResolution.Res_720p, enable: true);
            Assert.That(_manager.IsEnabled, Is.False,
                "Precondition: first attempt failed and reverted IsEnabled to false.");
            Assert.That(_errors.Count, Is.EqualTo(1),
                "Precondition: first attempt raised one error.");

            _driver.PlaySucceeds = true;
            _manager.Enable();
            var camera = _manager.GetSelectedDeviceWebCamTexture();
            _driver.SetDidUpdateThisFrame(camera, true);
            AdvanceTo(0.2f);

            Assert.That(_manager.IsEnabled, Is.True,
                "Re-enabling the camera after recovery must keep IsEnabled true.");
            Assert.That(_manager.IsCaptureActive, Is.True,
                "The recovered camera must become actively capturing once frames arrive.");
            Assert.That(_errors.Count, Is.EqualTo(1),
                "No additional error should be raised when the retry succeeds.");
        }

        [Test]
        public void When_device_error_subscriber_throws_expect_exception_logged_and_remaining_subscribers_invoked()
        {
            var front = new CameraDeviceInfo("Denied Camera", true, _manager);

            var trailingErrors = new List<VideoDeviceError>();
            _manager.DeviceError += _ => throw new InvalidOperationException("Subscriber failure");
            _manager.DeviceError += error => trailingErrors.Add(error);

            _manager.SelectDevice(front, VideoResolution.Res_720p, enable: true);
            AdvanceTo(0f);

            Assert.That(() => AdvanceTo(StreamVideoDeviceManager.CameraStartTimeoutSeconds), Throws.Nothing,
                "A throwing DeviceError subscriber must not break the device manager update loop.");
            Assert.That(_manager.IsEnabled, Is.False,
                "IsEnabled must still revert to false when a subscriber throws.");
            Assert.That(trailingErrors.Count, Is.EqualTo(1),
                "Remaining DeviceError subscribers must still run after an earlier subscriber throws.");
            _logs.Received(1).Exception(Arg.Any<InvalidOperationException>());
        }

        [Test]
        public void When_comparing_video_device_errors_expect_value_equality_and_readable_string()
        {
            var front = new CameraDeviceInfo("Front Camera", true, _manager);
            var rear = new CameraDeviceInfo("Rear Camera", false, _manager);

            var a = new VideoDeviceError(front, VideoDeviceErrorKind.StartFailed, "failed");
            var b = new VideoDeviceError(front, VideoDeviceErrorKind.StartFailed, "failed");
            var differentKind = new VideoDeviceError(front, VideoDeviceErrorKind.StartTimedOut, "failed");
            var differentDevice = new VideoDeviceError(rear, VideoDeviceErrorKind.StartFailed, "failed");
            var nullMessage = new VideoDeviceError(front, VideoDeviceErrorKind.StartFailed, null);

            Assert.That(a, Is.EqualTo(b), "Identical VideoDeviceError values must compare equal.");
            Assert.That(a == b, Is.True, "Operator == must return true for identical VideoDeviceError values.");
            Assert.That(a != differentKind, Is.True, "Operator != must detect different VideoDeviceErrorKind values.");
            Assert.That(a.Equals(differentDevice), Is.False, "Different devices must not compare equal.");
            Assert.That(a.GetHashCode(), Is.EqualTo(b.GetHashCode()), "Equal VideoDeviceError values must share a hash code.");
            Assert.That(nullMessage.Message, Is.EqualTo(string.Empty), "Null message must normalize to empty string.");
            Assert.That(a.ToString(), Does.Contain("StartFailed").And.Contain("Front Camera").And.Contain("failed"),
                "ToString must include error kind, device, and message.");
        }

        [Test]
        public void When_reselecting_same_playing_device_resolution_and_fps_expect_camera_not_restarted()
        {
            var front = new CameraDeviceInfo("Front Camera", true, _manager);
            _manager.SelectDevice(front, VideoResolution.Res_720p, enable: true, requestedFPS: 30);
            var camera = _manager.GetSelectedDeviceWebCamTexture();
            var playCountAfterFirstSelect = _driver.PlayCount;
            var stopCountAfterFirstSelect = _driver.StopCount;

            _manager.SelectDevice(front, VideoResolution.Res_720p, enable: true, requestedFPS: 30);

            Assert.That(_manager.GetSelectedDeviceWebCamTexture(), Is.SameAs(camera),
                "Reselecting the already-playing camera must keep the same WebCamTexture instance.");
            Assert.That(_driver.StopCount, Is.EqualTo(stopCountAfterFirstSelect),
                "Reselecting the same playing camera must not stop capture.");
            Assert.That(_driver.PlayCount, Is.EqualTo(playCountAfterFirstSelect),
                "Reselecting the same playing camera must not restart capture.");
        }

        [Test]
        public void When_switching_camera_while_preview_has_valid_frame_expect_preview_invalidated()
        {
            var front = new CameraDeviceInfo("Front Camera", true, _manager);
            var rear = new CameraDeviceInfo("Rear Camera", false, _manager);
            _manager.SelectDevice(front, VideoResolution.Res_720p, enable: true, requestedFPS: 30);

            var frame = new Texture2D(64, 48);
            try
            {
                _rtcSession.LocalPreview.GetOrCreate();
                _rtcSession.LocalPreview.Render(frame, null);
                Assert.That(_rtcSession.LocalPreview.HasValidFrame, Is.True,
                    "Precondition: local preview has a valid frame before camera switch.");

                _manager.SelectDevice(rear, VideoResolution.Res_720p, enable: true, requestedFPS: 30);

                Assert.That(_rtcSession.LocalPreview.HasValidFrame, Is.False,
                    "Switching cameras must invalidate the local preview until the new camera settles.");
            }
            finally
            {
                Object.DestroyImmediate(frame);
            }
        }

        private void AdvanceTo(float targetTime)
        {
            _driver.UnscaledTime = targetTime;
            _manager.Update();
        }

        private sealed class FakeCameraCaptureDriver : StreamVideoDeviceManager.ICameraCaptureDriver
        {
            public float UnscaledTime { get; set; }
            public bool PlaySucceeds { get; set; } = true;
            public bool CreateReturnsNull { get; set; }
            public Exception PlayException { get; set; }
            public Exception CreateException { get; set; }
            public int CreatedCount => _ownedTextures.Count;
            public int PlayCount { get; private set; }
            public int StopCount { get; private set; }
            public List<WebCamTexture> Destroyed { get; } = new List<WebCamTexture>();
            public Action<WebCamTexture> OnDestroyed { get; set; }

            public bool IsPlaying(WebCamTexture camera) => camera != null && _playing.Contains(camera);

            public bool DidUpdateThisFrame(WebCamTexture camera) => camera != null && _updatedThisFrame.Contains(camera);

            public void SetDidUpdateThisFrame(WebCamTexture camera, bool didUpdate)
            {
                if (didUpdate)
                {
                    _updatedThisFrame.Add(camera);
                }
                else
                {
                    _updatedThisFrame.Remove(camera);
                }
            }

            public void Play(WebCamTexture camera)
            {
                PlayCount++;
                if (PlayException != null)
                {
                    throw PlayException;
                }

                if (PlaySucceeds && camera != null)
                {
                    _playing.Add(camera);
                }
            }

            public void Stop(WebCamTexture camera)
            {
                StopCount++;
                _playing.Remove(camera);
            }

            public WebCamTexture Create(string deviceName, int width, int height, int fps)
            {
                if (CreateException != null)
                {
                    throw CreateException;
                }

                if (CreateReturnsNull)
                {
                    return null;
                }

                var texture = new WebCamTexture(deviceName, width, height, fps);
                _ownedTextures.Add(texture);
                return texture;
            }

            public void Destroy(WebCamTexture camera)
            {
                Destroyed.Add(camera);
                _playing.Remove(camera);
                _updatedThisFrame.Remove(camera);
                OnDestroyed?.Invoke(camera);
            }

            public void DisposeAll()
            {
                for (var i = 0; i < _ownedTextures.Count; i++)
                {
                    if (_ownedTextures[i] != null)
                    {
                        Object.DestroyImmediate(_ownedTextures[i]);
                    }
                }

                _ownedTextures.Clear();
            }

            private readonly HashSet<WebCamTexture> _playing = new HashSet<WebCamTexture>();
            private readonly HashSet<WebCamTexture> _updatedThisFrame = new HashSet<WebCamTexture>();
            private readonly List<WebCamTexture> _ownedTextures = new List<WebCamTexture>();
        }

        private FakeCameraCaptureDriver _driver;
        private ILogs _logs;
        private IInternalStreamVideoClient _client;
        private List<VideoDeviceError> _errors;
        private List<bool> _enabledChanges;
        private List<string> _eventTimeline;
        private RtcSession _rtcSession;
        private StreamVideoDeviceManager _manager;
    }
}
#endif
