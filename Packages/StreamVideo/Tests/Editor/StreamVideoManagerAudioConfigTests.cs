#if STREAM_TESTS_ENABLED
using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using StreamVideo.Core;
using StreamVideo.Core.Configs;
using StreamVideo.Core.DeviceManagers;
using StreamVideo.Core.Models;
using StreamVideo.Core.StatefulModels;
using StreamVideo.ExampleProject;
using StreamVideo.Libs.Auth;
using StreamVideo.Tests.Shared;
using UnityEngine;
using UnityEngine.TestTools;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for <see cref="StreamVideoManager"/> audio config toggle handling and client recreation before join.
    /// </summary>
    internal sealed class StreamVideoManagerAudioConfigTests
    {
        [SetUp]
        public void SetUp()
        {
            _capturedConfigs = new List<StreamClientConfig>();
            _createdClients = new List<IStreamVideoClient>();
            _credentialsResolveCount = 0;

            _hostObject = new GameObject(nameof(StreamVideoManagerAudioConfigTests));
            _manager = _hostObject.AddComponent<StreamVideoManager>();
            _manager.ClientFactory = config =>
            {
                _capturedConfigs.Add(config);
                var client = CreateMockClient(isConnected: _nextClientInitiallyConnected);
                _createdClients.Add(client);
                return client;
            };
            _manager.CredentialsResolver = () =>
            {
                _credentialsResolveCount++;
                return Task.FromResult(TestCredentials);
            };
            _nextClientInitiallyConnected = true;
        }

        [TearDown]
        public void TearDown()
        {
            if (_hostObject != null)
            {
                UnityEngine.Object.DestroyImmediate(_hostObject);
                _hostObject = null;
            }

            _manager = null;
        }

        [Test]
        public void When_toggling_red_and_dtx_after_init_expect_previous_config_not_mutated()
        {
            _manager.Init();
            Assert.That(_capturedConfigs.Count, Is.EqualTo(1),
                "Init should create exactly one client.");

            var initialConfig = _capturedConfigs[0];
            Assert.That(initialConfig.Audio.EnableRed, Is.False,
                "Initial client config should have EnableRed disabled by default.");
            Assert.That(initialConfig.Audio.EnableDtx, Is.False,
                "Initial client config should have EnableDtx disabled by default.");

            _manager.SetAudioREDundancyEncoding(true);
            _manager.SetAudioDtx(true);

            Assert.That(initialConfig.Audio.EnableRed, Is.False,
                "Toggling RED after Init must not mutate the StreamClientConfig already passed to client creation.");
            Assert.That(initialConfig.Audio.EnableDtx, Is.False,
                "Toggling DTX after Init must not mutate the StreamClientConfig already passed to client creation.");
        }

        [UnityTest]
        public IEnumerator When_joining_without_audio_config_changes_expect_existing_client_reused()
            => When_joining_without_audio_config_changes_expect_existing_client_reused_Async().RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_enabling_red_before_join_expect_client_recreated_reconnected_and_devices_restored()
            => When_enabling_red_before_join_expect_client_recreated_reconnected_and_devices_restored_Async().RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_default_speaker_route_on_recreate_expect_select_output_route_not_forced()
            => When_default_speaker_route_on_recreate_expect_select_output_route_not_forced_Async().RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_toggling_red_off_after_leaving_call_expect_next_join_recreates_client_with_red_disabled()
            => When_toggling_red_off_after_leaving_call_expect_next_join_recreates_client_with_red_disabled_Async().RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_toggling_red_while_call_is_active_expect_join_does_not_recreate_client()
            => When_toggling_red_while_call_is_active_expect_join_does_not_recreate_client_Async().RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_enabling_dtx_before_join_expect_client_recreated_with_dtx_enabled()
            => When_enabling_dtx_before_join_expect_client_recreated_with_dtx_enabled_Async().RunAsIEnumerator();

        private async Task When_joining_without_audio_config_changes_expect_existing_client_reused_Async()
        {
            _manager.Init();
            var initialClient = _manager.Client;

            var clientChangedCount = 0;
            _manager.ClientChanged += (_, __) => clientChangedCount++;

            // Toggle RED on then back off so desired state still matches the active client.
            _manager.SetAudioREDundancyEncoding(true);
            _manager.SetAudioREDundancyEncoding(false);

            await _manager.JoinAsync("room-default", create: true);

            Assert.That(_createdClients.Count, Is.EqualTo(1),
                "Client should not be recreated when audio toggles match the current client config.");
            Assert.That(_manager.Client, Is.SameAs(initialClient),
                "Active client reference should remain unchanged.");
            Assert.That(clientChangedCount, Is.EqualTo(0),
                "ClientChanged must not fire when client is reused.");
            initialClient.DidNotReceive().Dispose();
            await initialClient.Received(1).JoinCallAsync(
                Arg.Any<StreamCallType>(),
                "room-default",
                Arg.Is<JoinCallOptions>(o => o != null && o.Create));
        }

        private async Task When_enabling_red_before_join_expect_client_recreated_reconnected_and_devices_restored_Async()
        {
            var expectedResolution = VideoResolution.Res_720p;
            const int expectedFps = 24;

            _manager.SetSenderVideoSettings(expectedResolution, expectedFps);
            _manager.Init();

            var firstClient = _createdClients[0];
            var oldCamera = new CameraDeviceInfo("Front Cam", isFrontFacing: true, firstClient.VideoDeviceManager);
            var oldMicrophone = new MicrophoneDeviceInfo("Built-in Mic");
            firstClient.VideoDeviceManager.SelectedDevice.Returns(oldCamera);
            firstClient.VideoDeviceManager.IsEnabled.Returns(true);
            firstClient.AudioDeviceManager.SelectedDevice.Returns(oldMicrophone);
            firstClient.AudioDeviceManager.IsEnabled.Returns(true);
            firstClient.AudioDeviceManager.SelectedOutputRoute.Returns(AudioOutputRoute.Headset);

            IStreamVideoClient capturedPrevious = null;
            IStreamVideoClient capturedCurrent = null;
            var clientChangedCount = 0;
            _manager.ClientChanged += (previous, current) =>
            {
                capturedPrevious = previous;
                capturedCurrent = current;
                clientChangedCount++;
            };

            _manager.SetAudioREDundancyEncoding(true);
            await _manager.JoinAsync("room-red", create: true);

            Assert.That(_createdClients.Count, Is.EqualTo(2),
                "Enabling RED before join should recreate the client.");
            Assert.That(_capturedConfigs[0], Is.Not.SameAs(_capturedConfigs[1]),
                "Recreated client must receive a fresh StreamClientConfig instance.");
            Assert.That(_capturedConfigs[0].Audio.EnableRed, Is.False,
                "Initial client config must remain untouched.");
            Assert.That(_capturedConfigs[1].Audio.EnableRed, Is.True,
                "Recreated client config must have EnableRed enabled.");

            var secondClient = _createdClients[1];
            Assert.That(_manager.Client, Is.SameAs(secondClient),
                "Manager Client property should point to the recreated client.");
            Assert.That(clientChangedCount, Is.EqualTo(1),
                "ClientChanged should fire once when recreating the client.");
            Assert.That(capturedPrevious, Is.SameAs(firstClient),
                "ClientChanged should report the previous client.");
            Assert.That(capturedCurrent, Is.SameAs(secondClient),
                "ClientChanged should report the newly created client.");

            await firstClient.Received(1).DisconnectAsync();
            firstClient.Received(1).Dispose();
            await firstClient.DidNotReceive().JoinCallAsync(
                Arg.Any<StreamCallType>(),
                Arg.Any<string>(),
                Arg.Any<JoinCallOptions>());

            secondClient.VideoDeviceManager.Received(1).SelectDevice(
                Arg.Is<CameraDeviceInfo>(c => c.Name == "Front Cam" && c.IsFrontFacing),
                expectedResolution,
                true,
                expectedFps);
            secondClient.AudioDeviceManager.Received(1).SelectDevice(
                Arg.Is<MicrophoneDeviceInfo>(m => m.Name == "Built-in Mic"),
                true);
            secondClient.AudioDeviceManager.Received(1).SelectOutputRoute(AudioOutputRoute.Headset);

            await secondClient.Received(1).ConnectUserAsync(TestCredentials);
            await secondClient.Received(1).JoinCallAsync(
                Arg.Any<StreamCallType>(),
                "room-red",
                Arg.Is<JoinCallOptions>(o => o != null && o.Create));
        }

        private async Task When_default_speaker_route_on_recreate_expect_select_output_route_not_forced_Async()
        {
            _manager.Init();
            var firstClient = _createdClients[0];
            firstClient.AudioDeviceManager.SelectedOutputRoute.Returns(AudioOutputRoute.Speaker);

            _manager.SetAudioREDundancyEncoding(true);
            await _manager.JoinAsync("room-speaker", create: false);

            Assert.That(_createdClients.Count, Is.EqualTo(2),
                "Enabling RED before join should recreate the client.");
            var secondClient = _createdClients[1];
            secondClient.AudioDeviceManager.DidNotReceive().SelectOutputRoute(Arg.Any<AudioOutputRoute>());
        }

        private async Task When_toggling_red_off_after_leaving_call_expect_next_join_recreates_client_with_red_disabled_Async()
        {
            _manager.Init();

            _manager.SetAudioREDundancyEncoding(true);
            await _manager.JoinAsync("room-1", create: true);

            Assert.That(_createdClients.Count, Is.EqualTo(2),
                "Enabling RED before the first join should recreate the client.");
            var secondClient = _createdClients[1];
            var activeCall = Substitute.For<IStreamCall>();
            secondClient.ActiveCall.Returns(activeCall);
            secondClient.CallJoined += Raise.Event<CallHandler>(activeCall);
            secondClient.ActiveCall.Returns((IStreamCall)null);
            secondClient.CallLeft += Raise.Event<CallLeftHandler>(activeCall, CallLeaveReason.UserLeft);

            _manager.SetAudioREDundancyEncoding(false);
            await _manager.JoinAsync("room-2", create: true);

            Assert.That(_createdClients.Count, Is.EqualTo(3),
                "Disabling RED after leaving a call should recreate the client on the next join.");
            Assert.That(_capturedConfigs[1].Audio.EnableRed, Is.True,
                "Second client should have been created with EnableRed enabled.");
            Assert.That(_capturedConfigs[2].Audio.EnableRed, Is.False,
                "Third client should have been created with EnableRed disabled.");
            Assert.That(_credentialsResolveCount, Is.EqualTo(1),
                "Resolved credentials should be cached and reused across client recreations.");

            secondClient.Received(1).Dispose();
            var thirdClient = _createdClients[2];
            await thirdClient.Received(1).ConnectUserAsync(TestCredentials);
            await thirdClient.Received(1).JoinCallAsync(
                Arg.Any<StreamCallType>(),
                "room-2",
                Arg.Is<JoinCallOptions>(o => o != null && o.Create));
        }

        private async Task When_toggling_red_while_call_is_active_expect_join_does_not_recreate_client_Async()
        {
            _manager.Init();
            var initialClient = _createdClients[0];
            var activeCall = Substitute.For<IStreamCall>();
            initialClient.ActiveCall.Returns(activeCall);
            initialClient.CallJoined += Raise.Event<CallHandler>(activeCall);

            _manager.SetAudioREDundancyEncoding(true);

            LogAssert.Expect(LogType.Warning, "Cannot recreate client for updated audio config while a call is active.");
            await _manager.JoinAsync("room-active", create: false);

            Assert.That(_createdClients.Count, Is.EqualTo(1),
                "Client must not be recreated while a call is active.");
            Assert.That(_manager.Client, Is.SameAs(initialClient),
                "Active client must remain unchanged while a call is active.");
            initialClient.DidNotReceive().Dispose();
        }

        private async Task When_enabling_dtx_before_join_expect_client_recreated_with_dtx_enabled_Async()
        {
            _manager.Init();
            _manager.SetAudioDtx(true);

            await _manager.JoinAsync("room-dtx", create: true);

            Assert.That(_createdClients.Count, Is.EqualTo(2),
                "Enabling DTX before join should recreate the client with the updated config.");
            Assert.That(_capturedConfigs[1].Audio.EnableDtx, Is.True,
                "Recreated client config must have EnableDtx enabled.");
            Assert.That(_capturedConfigs[1].Audio.EnableRed, Is.False,
                "Recreated client config must keep EnableRed disabled when only DTX was toggled.");
        }

        private static IStreamVideoClient CreateMockClient(bool isConnected)
        {
            var client = Substitute.For<IStreamVideoClient>();
            var videoManager = Substitute.For<IStreamVideoDeviceManager>();
            var audioManager = Substitute.For<IStreamAudioDeviceManager>();

            videoManager.EnumerateDevices().Returns(new[]
            {
                new CameraDeviceInfo("Front Cam", isFrontFacing: true, videoManager),
            });
            audioManager.EnumerateDevices().Returns(new[]
            {
                new MicrophoneDeviceInfo("Built-in Mic"),
            });
            audioManager.SelectedOutputRoute.Returns(AudioOutputRoute.Speaker);

            client.VideoDeviceManager.Returns(videoManager);
            client.AudioDeviceManager.Returns(audioManager);
            client.IsConnected.Returns(isConnected);
            // NSubstitute auto-creates substitutes for interface properties, so ActiveCall
            // would otherwise be non-null and look like an active call.
            client.ActiveCall.Returns((IStreamCall)null);
            client.DisconnectAsync().Returns(Task.CompletedTask);
            client.ConnectUserAsync(Arg.Any<AuthCredentials>())
                .Returns(Task.FromResult(Substitute.For<IStreamVideoUser>()));
            client.JoinCallAsync(Arg.Any<StreamCallType>(), Arg.Any<string>(), Arg.Any<JoinCallOptions>())
                .Returns(Task.FromResult(Substitute.For<IStreamCall>()));

            return client;
        }

        private static readonly AuthCredentials TestCredentials = new AuthCredentials("api-key", "user-1", "token-1");

        private GameObject _hostObject;
        private StreamVideoManager _manager;
        private List<StreamClientConfig> _capturedConfigs;
        private List<IStreamVideoClient> _createdClients;
        private int _credentialsResolveCount;
        private bool _nextClientInitiallyConnected;
    }
}
#endif
