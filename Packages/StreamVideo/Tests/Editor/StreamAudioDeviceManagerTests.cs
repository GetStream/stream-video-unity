#if STREAM_TESTS_ENABLED
using System;
using System.Collections.Generic;
using System.Diagnostics;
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
    /// Tests for <see cref="StreamAudioDeviceManager"/> and <see cref="AudioDeviceError"/>.
    /// </summary>
    internal sealed class StreamAudioDeviceManagerTests
    {
        [SetUp]
        public void SetUp()
        {
            _now = 0f;
            _hasActiveAudioTrack = true;
            _hasCapturePermission = true;
            _errors = new List<AudioDeviceError>();
            _enabledChanges = new List<bool>();
            _clip = AudioClip.Create("test-mic", 48000, 1, 48000, false);
            _microphone = new FakeMicrophoneAdapter(_clip);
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
                config: new StreamClientConfig(),
                networkMonitor: Substitute.For<INetworkMonitor>());

            _manager = new StreamAudioDeviceManager(
                _rtcSession,
                _client,
                _logs,
                _microphone,
                () => _now,
                () => _hasActiveAudioTrack,
                hasCapturePermission: () => _hasCapturePermission);

            _manager.DeviceError += error => _errors.Add(error);
            _manager.IsEnabledChanged += enabled => _enabledChanges.Add(enabled);
        }

        [TearDown]
        public void TearDown()
        {
            _manager?.Dispose();
            _rtcSession?.Dispose();

            if (_clip != null)
            {
                Object.DestroyImmediate(_clip);
                _clip = null;
            }
        }

        [Test]
        public void When_microphone_position_stays_at_zero_expect_start_returns_without_blocking_main_thread()
        {
            var device = new MicrophoneDeviceInfo("Stuck Microphone");
            _microphone.Position = 0;

            var stopwatch = Stopwatch.StartNew();
            _manager.SelectDevice(device, enable: true);
            stopwatch.Stop();

            Assert.That(stopwatch.ElapsedMilliseconds, Is.LessThan(100),
                "Selecting and enabling a microphone whose write position is 0 must not busy-wait on the main thread.");
            Assert.That(_microphone.GetPositionCallCount, Is.EqualTo(1),
                "StartRecording should check GetPosition at most once on the start frame instead of spinning.");
            Assert.That(_manager.IsWaitingForMicrophoneStart, Is.True,
                "The manager must enter the non-blocking pending-start state when initial position is 0.");
            Assert.That(_manager.IsRecordingActive, Is.False,
                "Playback of the microphone buffer must wait until the device reports samples.");
            Assert.That(_errors, Is.Empty,
                "No timeout error should be raised before the 2-second start window elapses.");
        }

        [Test]
        public void When_microphone_does_not_advance_within_timeout_expect_muted_and_typed_timeout_error_raised()
        {
            var device = new MicrophoneDeviceInfo("Denied Microphone");
            _microphone.Position = 0;

            _manager.SelectDevice(device, enable: true);
            AdvanceTo(StreamAudioDeviceManager.MicrophoneStartTimeoutSeconds - 0.05f);

            Assert.That(_manager.IsWaitingForMicrophoneStart, Is.True,
                "The manager must keep polling across frames until the 2-second timeout is reached.");
            Assert.That(_manager.IsEnabled, Is.True,
                "The device remains enabled while still within the start timeout window.");
            Assert.That(_errors, Is.Empty,
                "No error should be raised before the timeout expires.");

            AdvanceTo(StreamAudioDeviceManager.MicrophoneStartTimeoutSeconds);

            Assert.That(_manager.IsWaitingForMicrophoneStart, Is.False,
                "The pending start must be cleared when the timeout expires.");
            Assert.That(_manager.IsRecordingActive, Is.False,
                "A timed-out microphone must not start playing its audio source.");
            Assert.That(_manager.IsEnabled, Is.False,
                "The audio track must be muted (IsEnabled = false) when microphone start times out.");
            Assert.That(_rtcSession.PublisherAudioTrackIsEnabled, Is.False,
                "RtcSession publisher audio state must be muted on microphone start timeout.");
            Assert.That(_microphone.EndCallCount, Is.EqualTo(1),
                "Microphone.End must be called to release the timed-out recording session.");
            Assert.That(_errors.Count, Is.EqualTo(1),
                "Exactly one typed device error must be raised on timeout.");
            Assert.That(_errors[0].Kind, Is.EqualTo(AudioDeviceErrorKind.StartTimedOut),
                "The error kind must identify a microphone start timeout.");
            Assert.That(_errors[0].Device, Is.EqualTo(device),
                "The error must identify the microphone device that timed out.");
            Assert.That(_errors[0].Message, Is.Not.Empty,
                "The error must include a diagnostic message.");
        }

        [Test]
        public void When_microphone_starts_after_several_frames_expect_recording_active_and_no_error()
        {
            var device = new MicrophoneDeviceInfo("USB Microphone");
            _microphone.Position = 0;

            _manager.SelectDevice(device, enable: true);
            AdvanceTo(0.25f);
            AdvanceTo(0.50f);

            Assert.That(_manager.IsWaitingForMicrophoneStart, Is.True,
                "Precondition: still waiting while GetPosition is 0.");
            Assert.That(_manager.IsRecordingActive, Is.False,
                "Precondition: not active before samples arrive.");

            _microphone.Position = 128;
            AdvanceTo(0.60f);

            Assert.That(_manager.IsWaitingForMicrophoneStart, Is.False,
                "Waiting must finish on the frame GetPosition becomes positive.");
            Assert.That(_manager.IsRecordingActive, Is.True,
                "Recording must become active once GetPosition > 0.");
            Assert.That(_manager.IsEnabled, Is.True,
                "A healthy microphone must remain enabled.");
            Assert.That(_manager.TargetAudioSource.clip, Is.SameAs(_clip),
                "The target AudioSource must keep the started AudioClip.");

            AdvanceTo(StreamAudioDeviceManager.MicrophoneStartTimeoutSeconds + 1f);

            Assert.That(_manager.IsRecordingActive, Is.True,
                "A microphone that started before the deadline must not time out later.");
            Assert.That(_errors, Is.Empty,
                "No error should be raised when the microphone starts within the timeout.");
        }

        [Test]
        public void When_microphone_position_is_positive_immediately_expect_recording_starts_on_first_call()
        {
            var device = new MicrophoneDeviceInfo("Built-in Microphone");
            _microphone.Position = 256;

            _manager.SelectDevice(device, enable: true);

            Assert.That(_manager.IsWaitingForMicrophoneStart, Is.False,
                "No frame polling is needed when GetPosition is already positive.");
            Assert.That(_manager.IsRecordingActive, Is.True,
                "Recording must be active immediately when GetPosition > 0.");
            Assert.That(_manager.IsEnabled, Is.True,
                "The microphone must stay enabled.");
            Assert.That(_errors, Is.Empty,
                "No device error should be raised for a healthy microphone.");
        }

        [Test]
        public void When_microphone_start_returns_null_clip_expect_immediate_start_failed_error_and_muted()
        {
            var device = new MicrophoneDeviceInfo("Missing Microphone");
            _microphone.ClipToReturn = null;

            _manager.SelectDevice(device, enable: true);

            Assert.That(_manager.IsWaitingForMicrophoneStart, Is.False,
                "Null clip from Microphone.Start must fail immediately without polling.");
            Assert.That(_manager.IsRecordingActive, Is.False,
                "Recording must not be active when Microphone.Start returns null.");
            Assert.That(_manager.IsEnabled, Is.False,
                "The audio track must be muted when Microphone.Start returns null.");
            Assert.That(_errors.Count, Is.EqualTo(1),
                "A typed device error must be raised immediately when Microphone.Start returns null.");
            Assert.That(_errors[0].Kind, Is.EqualTo(AudioDeviceErrorKind.StartFailed),
                "The error kind must be StartFailed when Microphone.Start returns null.");
            Assert.That(_errors[0].Device, Is.EqualTo(device),
                "The error must reference the device that failed to start.");
        }

        [Test]
        public void When_microphone_start_throws_expect_immediate_start_failed_error_and_muted()
        {
            var device = new MicrophoneDeviceInfo("Faulty Microphone");
            _microphone.StartException = new InvalidOperationException("Audio subsystem unavailable");

            _manager.SelectDevice(device, enable: true);

            Assert.That(_manager.IsWaitingForMicrophoneStart, Is.False,
                "An exception from Microphone.Start must not leave a pending start.");
            Assert.That(_manager.IsRecordingActive, Is.False,
                "Recording must not be active when Microphone.Start throws.");
            Assert.That(_manager.IsEnabled, Is.False,
                "The audio track must be muted when Microphone.Start throws.");
            Assert.That(_errors.Count, Is.EqualTo(1),
                "A typed device error must be raised when Microphone.Start throws.");
            Assert.That(_errors[0].Kind, Is.EqualTo(AudioDeviceErrorKind.StartFailed),
                "The error kind must be StartFailed when Microphone.Start throws.");
        }

        [Test]
        public void When_disabled_before_start_timeout_expect_pending_start_cancelled_without_error()
        {
            var device = new MicrophoneDeviceInfo("Slow Microphone");
            _microphone.Position = 0;

            _manager.SelectDevice(device, enable: true);
            AdvanceTo(0.5f);

            _manager.Disable();
            AdvanceTo(StreamAudioDeviceManager.MicrophoneStartTimeoutSeconds + 1f);

            Assert.That(_manager.IsWaitingForMicrophoneStart, Is.False,
                "Disabling the microphone must cancel the pending start.");
            Assert.That(_manager.IsRecordingActive, Is.False,
                "Recording must remain inactive after disabling.");
            Assert.That(_microphone.EndCallCount, Is.EqualTo(1),
                "Disabling while waiting for start must stop the underlying Microphone session.");
            Assert.That(_errors, Is.Empty,
                "User-initiated Disable must not raise a timeout error.");
        }

        [Test]
        public void When_switching_device_while_enabled_expect_previous_stopped_and_new_device_started()
        {
            var firstDevice = new MicrophoneDeviceInfo("Stuck Mic");
            var secondDevice = new MicrophoneDeviceInfo("Working Mic");
            _microphone.Position = 0;

            _manager.SelectDevice(firstDevice, enable: true);
            Assert.That(_manager.IsWaitingForMicrophoneStart, Is.True,
                "Precondition: first device is waiting for samples.");

            _microphone.Position = 512;
            _manager.SelectDevice(secondDevice, enable: true);

            Assert.That(_microphone.LastEndedDevice, Is.EqualTo(firstDevice.Name),
                "Switching devices must end recording on the previous device.");
            Assert.That(_microphone.LastStartedDevice, Is.EqualTo(secondDevice.Name),
                "Switching devices while enabled must start recording on the newly selected device.");
            Assert.That(_manager.IsWaitingForMicrophoneStart, Is.False,
                "The second device reported samples immediately and should not stay waiting.");
            Assert.That(_manager.IsRecordingActive, Is.True,
                "The second device must be actively recording.");
            Assert.That(_errors, Is.Empty,
                "Switching away from a slow device before timeout must not raise an error.");
        }

        [Test]
        public void When_retrying_same_device_after_timeout_expect_second_attempt_starts_recording()
        {
            var device = new MicrophoneDeviceInfo("Recovered Microphone");
            _microphone.Position = 0;

            _manager.SelectDevice(device, enable: true);
            AdvanceTo(StreamAudioDeviceManager.MicrophoneStartTimeoutSeconds);

            Assert.That(_manager.IsEnabled, Is.False,
                "Precondition: first attempt timed out and muted the device.");
            Assert.That(_errors.Count, Is.EqualTo(1),
                "Precondition: first attempt raised one timeout error.");

            _microphone.Position = 256;
            _manager.SelectDevice(device, enable: true);

            Assert.That(_manager.IsEnabled, Is.True,
                "Re-enabling the device after recovery must set IsEnabled back to true.");
            Assert.That(_manager.IsRecordingActive, Is.True,
                "The recovered microphone must start recording.");
            Assert.That(_errors.Count, Is.EqualTo(1),
                "No additional error should be raised when the retry succeeds.");
        }

        [Test]
        public void When_device_error_subscriber_throws_expect_exception_logged_and_update_completes()
        {
            var device = new MicrophoneDeviceInfo("Denied Microphone");
            _microphone.Position = 0;

            var trailingSubscriberErrors = new List<AudioDeviceError>();
            _manager.DeviceError += _ => throw new InvalidOperationException("Subscriber failure");
            _manager.DeviceError += error => trailingSubscriberErrors.Add(error);

            _manager.SelectDevice(device, enable: true);

            Assert.That(() => AdvanceTo(StreamAudioDeviceManager.MicrophoneStartTimeoutSeconds), Throws.Nothing,
                "A throwing DeviceError subscriber must not break the device manager update loop.");
            Assert.That(_manager.IsEnabled, Is.False,
                "The track must still be muted when a subscriber throws.");
            Assert.That(trailingSubscriberErrors.Count, Is.EqualTo(1),
                "A throwing DeviceError subscriber must not prevent subsequent subscribers from running.");
            _logs.Received(1).Exception(Arg.Any<InvalidOperationException>());
        }

        [Test]
        public void When_microphone_start_fails_synchronously_expect_requested_state_reverted_before_device_error()
        {
            var device = new MicrophoneDeviceInfo("Missing Microphone");
            _microphone.ClipToReturn = null;

            var timeline = new List<string>();
            _manager.IsEnabledChanged += enabled => timeline.Add($"enabled:{enabled}");
            _manager.DeviceError += error => timeline.Add($"error:{error.Kind}");

            _manager.SelectDevice(device, enable: true);

            Assert.That(_manager.IsEnabled, Is.False,
                "IsEnabled must be reverted to false after synchronous microphone start failure.");
            Assert.That(timeline, Is.EqualTo(new[] { "enabled:True", "enabled:False", "error:StartFailed" }),
                "IsEnabledChanged must emit requested true, revert to false, and then raise DeviceError.");
        }

        [Test]
        public void When_microphone_start_times_out_expect_requested_state_reverted_before_device_error()
        {
            var device = new MicrophoneDeviceInfo("Stuck Microphone");
            _microphone.Position = 0;

            var timeline = new List<string>();
            _manager.IsEnabledChanged += enabled => timeline.Add($"enabled:{enabled}");
            _manager.DeviceError += error => timeline.Add($"error:{error.Kind}");

            _manager.SelectDevice(device, enable: true);

            Assert.That(timeline, Is.EqualTo(new[] { "enabled:True" }),
                "IsEnabledChanged(true) must fire immediately for the requested state while capture startup is pending.");

            AdvanceTo(StreamAudioDeviceManager.MicrophoneStartTimeoutSeconds);

            Assert.That(_manager.IsEnabled, Is.False,
                "IsEnabled must revert to false when microphone start times out.");
            Assert.That(timeline, Is.EqualTo(new[] { "enabled:True", "enabled:False", "error:StartTimedOut" }),
                "Timeout must emit IsEnabledChanged(false) before raising DeviceError(StartTimedOut).");
        }

        [Test]
        public void When_audio_is_suspended_during_pending_start_expect_hardware_track_stays_disabled_on_completion()
        {
            var device = new MicrophoneDeviceInfo("USB Microphone");
            _microphone.Position = 0;

            _manager.SelectDevice(device, enable: true);
            _rtcSession.SetPublisherAudioSuspended(true);

            _microphone.Position = 128;
            AdvanceTo(0.25f);

            Assert.That(_manager.IsRecordingActive, Is.True,
                "Local microphone recording should finish starting once samples arrive.");
            Assert.That(_manager.IsEnabled, Is.True,
                "User-facing IsEnabled preference remains true while suspended.");
            Assert.That(_manager.LastHardwareTrackEnabled, Is.False,
                "Completing microphone start while audio is suspended must not re-enable the publisher hardware track.");
        }

        [Test]
        public void When_active_audio_track_disappears_during_pending_start_expect_recording_stopped_without_error_and_preference_preserved()
        {
            var device = new MicrophoneDeviceInfo("USB Microphone");
            _microphone.Position = 0;

            _manager.SelectDevice(device, enable: true);
            Assert.That(_manager.IsWaitingForMicrophoneStart, Is.True,
                "Precondition: manager is waiting for microphone start.");

            _hasActiveAudioTrack = false;
            AdvanceTo(StreamAudioDeviceManager.MicrophoneStartTimeoutSeconds + 1f);

            Assert.That(_manager.IsWaitingForMicrophoneStart, Is.False,
                "Pending start must be cancelled when the publisher audio track is no longer active.");
            Assert.That(_manager.IsRecordingActive, Is.False,
                "Recording must not become active without an active publisher audio track.");
            Assert.That(_microphone.EndCallCount, Is.EqualTo(1),
                "Microphone session must be ended when the active audio track disappears.");
            Assert.That(_manager.IsEnabled, Is.True,
                "User-facing IsEnabled preference must remain true for future calls.");
            Assert.That(_errors, Is.Empty,
                "Tearing down the publisher track during pending start must not raise a device error.");
        }

        [Test]
        public void When_microphone_permission_is_denied_expect_enable_rejected_and_recording_not_started()
        {
            var device = new MicrophoneDeviceInfo("Denied Mic");
            _microphone.Position = 256;
            _manager.SelectDevice(device, enable: false);

            _hasCapturePermission = false;
            _manager.Enable();
            _manager.SetEnabled(true);

            Assert.That(_manager.HasCapturePermission, Is.False,
                "HasCapturePermission must reflect the denied permission state.");
            Assert.That(_manager.IsEnabled, Is.False,
                "Enabling the microphone without capture permission must keep IsEnabled false.");
            Assert.That(_rtcSession.PublisherAudioTrackIsEnabled, Is.False,
                "RtcSession must not mark the publisher audio track enabled when permission is denied.");
            Assert.That(_microphone.StartCallCount, Is.EqualTo(0),
                "Microphone capture must not start when permission is denied.");
            Assert.That(_enabledChanges, Is.Empty,
                "IsEnabledChanged must not fire when enabling is rejected due to denied permission.");
        }

        [Test]
        public void When_microphone_permission_is_denied_expect_select_device_with_enable_keeps_device_disabled()
        {
            var device = new MicrophoneDeviceInfo("Denied Mic");
            _microphone.Position = 256;
            _hasCapturePermission = false;

            _manager.SelectDevice(device, enable: true);

            Assert.That(_manager.SelectedDevice, Is.EqualTo(device),
                "Selecting a valid device may still record the selected device.");
            Assert.That(_manager.IsEnabled, Is.False,
                "SelectDevice(enable: true) must keep IsEnabled false when microphone permission is denied.");
            Assert.That(_rtcSession.PublisherAudioTrackIsEnabled, Is.False,
                "RtcSession must keep publisher audio disabled when microphone permission is denied.");
            Assert.That(_microphone.StartCallCount, Is.EqualTo(0),
                "Microphone capture must not start when permission is denied.");
        }

        [Test]
        public void When_microphone_permission_is_revoked_while_enabled_expect_sync_disables_microphone()
        {
            var device = new MicrophoneDeviceInfo("Revoked Mic");
            _microphone.Position = 256;
            _manager.SelectDevice(device, enable: true);
            Assert.That(_manager.IsEnabled, Is.True, "Precondition: microphone starts enabled with permission.");

            _hasCapturePermission = false;
            _manager.SyncCapturePermissionState();

            Assert.That(_manager.IsEnabled, Is.False,
                "SyncCapturePermissionState must disable an enabled microphone once permission is revoked.");
            Assert.That(_rtcSession.PublisherAudioTrackIsEnabled, Is.False,
                "RtcSession publisher audio must be disabled once permission is revoked.");
            Assert.That(_manager.IsRecordingActive, Is.False,
                "Microphone recording must stop once permission is revoked.");
        }

        private void AdvanceTo(float targetTime)
        {
            _now = targetTime;
            _manager.Update();
        }

        private sealed class FakeMicrophoneAdapter : IMicrophoneAdapter
        {
            public FakeMicrophoneAdapter(AudioClip defaultClip)
            {
                ClipToReturn = defaultClip;
            }

            public string[] Devices { get; set; } = { "Built-in Microphone" };
            public int OutputSampleRate { get; set; } = 48000;
            public AudioClip ClipToReturn { get; set; }
            public Exception StartException { get; set; }
            public int Position { get; set; }
            public int StartCallCount { get; private set; }
            public int EndCallCount { get; private set; }
            public int GetPositionCallCount { get; private set; }
            public string LastStartedDevice { get; private set; }
            public string LastEndedDevice { get; private set; }

            public AudioClip Start(string deviceName, bool loop, int lengthSec, int frequency)
            {
                StartCallCount++;
                LastStartedDevice = deviceName;

                if (StartException != null)
                {
                    throw StartException;
                }

                if (ClipToReturn != null)
                {
                    _recordingDevices.Add(deviceName);
                }

                return ClipToReturn;
            }

            public void End(string deviceName)
            {
                EndCallCount++;
                LastEndedDevice = deviceName;
                _recordingDevices.Remove(deviceName);
            }

            public bool IsRecording(string deviceName) => _recordingDevices.Contains(deviceName);

            public int GetPosition(string deviceName)
            {
                GetPositionCallCount++;
                return Position;
            }

            private readonly HashSet<string> _recordingDevices = new HashSet<string>(StringComparer.Ordinal);
        }

        private float _now;
        private bool _hasActiveAudioTrack;
        private bool _hasCapturePermission;
        private List<AudioDeviceError> _errors;
        private List<bool> _enabledChanges;
        private AudioClip _clip;
        private FakeMicrophoneAdapter _microphone;
        private ILogs _logs;
        private IInternalStreamVideoClient _client;
        private RtcSession _rtcSession;
        private StreamAudioDeviceManager _manager;
    }
}
#endif
