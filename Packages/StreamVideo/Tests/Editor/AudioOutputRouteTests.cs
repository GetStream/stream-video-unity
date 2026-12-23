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

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for output-route selection on <see cref="StreamAudioDeviceManager"/>.
    /// </summary>
    internal sealed class AudioOutputRouteTests
    {
        [SetUp]
        public void SetUp()
        {
            _logs = Substitute.For<ILogs>();
            _client = Substitute.For<IInternalStreamVideoClient>();
            _backend = new FakeAudioOutputRouteBackend();
            _routeChanges = new List<(AudioOutputRoute previous, AudioOutputRoute current)>();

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

            _manager = CreateManager(_backend);
            _manager.SelectedOutputRouteChanged += (previous, current) => _routeChanges.Add((previous, current));
        }

        [TearDown]
        public void TearDown()
        {
            _manager?.Dispose();
            _editorManager?.Dispose();
            _rtcSession?.Dispose();
        }

        [Test]
        public void When_manager_created_expect_selected_output_route_speaker()
        {
            Assert.That(_manager.SelectedOutputRoute, Is.EqualTo(AudioOutputRoute.Speaker),
                "Default output route must stay Speaker until the app selects otherwise.");
            Assert.That(_manager.AvailableOutputRoutes, Has.Member(AudioOutputRoute.Speaker),
                "Speaker must always be an available output route.");
            Assert.That(_routeChanges, Is.Empty,
                "Creating the manager must not raise SelectedOutputRouteChanged.");
        }

        [Test]
        public void When_select_speaker_from_default_expect_backend_apply_without_event()
        {
            _manager.SelectOutputRoute(AudioOutputRoute.Speaker);

            Assert.That(_manager.SelectedOutputRoute, Is.EqualTo(AudioOutputRoute.Speaker),
                "Selecting Speaker from the default must keep SelectedOutputRoute as Speaker.");
            Assert.That(_backend.LastApplied, Is.EqualTo(AudioOutputRoute.Speaker),
                "The first Speaker selection must apply Speaker on the backend.");
            Assert.That(_backend.ApplyCount, Is.EqualTo(1),
                "The first Speaker selection must apply the route once.");
            Assert.That(_routeChanges, Is.Empty,
                "Selecting Speaker while it is already the reported route must not raise SelectedOutputRouteChanged.");

            _manager.SelectOutputRoute(AudioOutputRoute.Speaker);
            Assert.That(_backend.ApplyCount, Is.EqualTo(1),
                "Selecting Speaker after it was already applied must be a no-op.");
        }

        [Test]
        public void When_select_earpiece_expect_selected_route_and_event_once()
        {
            _manager.SelectOutputRoute(AudioOutputRoute.Earpiece);

            Assert.That(_manager.SelectedOutputRoute, Is.EqualTo(AudioOutputRoute.Earpiece),
                "Selecting Earpiece must update SelectedOutputRoute.");
            Assert.That(_backend.LastApplied, Is.EqualTo(AudioOutputRoute.Earpiece),
                "Selecting Earpiece must apply the route on the backend.");
            Assert.That(_routeChanges, Has.Count.EqualTo(1),
                "Selecting a new route must raise SelectedOutputRouteChanged once.");
            Assert.That(_routeChanges[0].previous, Is.EqualTo(AudioOutputRoute.Speaker),
                "The change event must report Speaker as the previous route.");
            Assert.That(_routeChanges[0].current, Is.EqualTo(AudioOutputRoute.Earpiece),
                "The change event must report Earpiece as the current route.");

            _manager.SelectOutputRoute(AudioOutputRoute.Earpiece);
            Assert.That(_routeChanges, Has.Count.EqualTo(1),
                "Selecting the already selected route must not raise the event again.");
        }

        [Test]
        public void When_earpiece_unsupported_expect_throw_and_previous_route_kept()
        {
            _backend.EarpieceSupported = false;

            var exception = Assert.Throws<InvalidOperationException>(
                () => _manager.SelectOutputRoute(AudioOutputRoute.Earpiece));

            Assert.That(exception.Message, Does.Contain("Earpiece"),
                "The failure must say Earpiece is unavailable.");
            Assert.That(_manager.SelectedOutputRoute, Is.EqualTo(AudioOutputRoute.Speaker),
                "A failed Earpiece selection must leave the previous route selected.");
            Assert.That(_backend.ApplyCount, Is.EqualTo(0),
                "A failed Earpiece selection must not apply a route on the backend.");
            Assert.That(_routeChanges, Is.Empty,
                "A failed Earpiece selection must not raise SelectedOutputRouteChanged.");
            Assert.That(_manager.AvailableOutputRoutes, Has.No.Member(AudioOutputRoute.Earpiece),
                "Earpiece must leave AvailableOutputRoutes when the device has no receiver.");
        }

        [Test]
        public void When_headset_unavailable_expect_throw_and_previous_route_kept()
        {
            _manager.SelectOutputRoute(AudioOutputRoute.Earpiece);
            _routeChanges.Clear();

            var exception = Assert.Throws<InvalidOperationException>(
                () => _manager.SelectOutputRoute(AudioOutputRoute.Headset));

            Assert.That(exception.Message, Does.Contain("Headset"),
                "The failure must say Headset is unavailable.");
            Assert.That(_manager.SelectedOutputRoute, Is.EqualTo(AudioOutputRoute.Earpiece),
                "A failed Headset selection must leave the previous route selected.");
            Assert.That(_backend.LastApplied, Is.EqualTo(AudioOutputRoute.Earpiece),
                "A failed Headset selection must not apply Headset on the backend.");
            Assert.That(_routeChanges, Is.Empty,
                "A failed Headset selection must not raise SelectedOutputRouteChanged.");
        }

        [Test]
        public void When_headset_available_expect_headset_can_be_selected()
        {
            _backend.HeadsetAttached = true;

            Assert.That(_manager.AvailableOutputRoutes, Has.Member(AudioOutputRoute.Headset),
                "Headset must be listed while an accessory is attached.");

            _manager.SelectOutputRoute(AudioOutputRoute.Headset);

            Assert.That(_manager.SelectedOutputRoute, Is.EqualTo(AudioOutputRoute.Headset),
                "Selecting Headset must succeed while an accessory is attached.");
            Assert.That(_backend.LastApplied, Is.EqualTo(AudioOutputRoute.Headset),
                "Selecting Headset must apply Headset on the backend.");
        }

        [Test]
        public void When_reapply_before_explicit_select_expect_backend_not_applied()
        {
            _manager.ReapplySelectedOutputRoute();

            Assert.That(_manager.SelectedOutputRoute, Is.EqualTo(AudioOutputRoute.Speaker),
                "Reapply before an explicit selection must keep the default Speaker route.");
            Assert.That(_backend.ApplyCount, Is.EqualTo(0),
                "Reapply before an explicit selection must not apply a route on the backend.");
        }

        [Test]
        public void When_reapply_expect_stored_route_applied_again()
        {
            _manager.SelectOutputRoute(AudioOutputRoute.Earpiece);
            var applyCountAfterSelect = _backend.ApplyCount;

            _manager.ReapplySelectedOutputRoute();

            Assert.That(_manager.SelectedOutputRoute, Is.EqualTo(AudioOutputRoute.Earpiece),
                "Reapply must keep the stored Earpiece route.");
            Assert.That(_backend.LastApplied, Is.EqualTo(AudioOutputRoute.Earpiece),
                "Reapply must apply the stored route on the backend.");
            Assert.That(_backend.ApplyCount, Is.EqualTo(applyCountAfterSelect + 1),
                "Reapply must apply the stored route again.");
        }

        [Test]
        public void When_headset_disconnects_while_selected_expect_fallback_to_speaker()
        {
            _backend.HeadsetAttached = true;
            _manager.SelectOutputRoute(AudioOutputRoute.Headset);
            _routeChanges.Clear();

            _backend.HeadsetAttached = false;

            Assert.That(_manager.SelectedOutputRoute, Is.EqualTo(AudioOutputRoute.Speaker),
                "Headset disconnect must fall back to Speaker.");
            Assert.That(_backend.LastApplied, Is.EqualTo(AudioOutputRoute.Speaker),
                "Headset disconnect fallback must apply Speaker on the backend.");
            Assert.That(_routeChanges, Has.Count.EqualTo(1),
                "Headset disconnect fallback must raise SelectedOutputRouteChanged once.");
            Assert.That(_routeChanges[0].previous, Is.EqualTo(AudioOutputRoute.Headset),
                "The fallback event must report Headset as the previous route.");
            Assert.That(_routeChanges[0].current, Is.EqualTo(AudioOutputRoute.Speaker),
                "The fallback event must report Speaker as the current route.");
            Assert.That(_manager.AvailableOutputRoutes, Has.No.Member(AudioOutputRoute.Headset),
                "Headset must leave AvailableOutputRoutes after disconnect.");
        }

        [Test]
        public void When_dispose_expect_backend_reset_without_applying_speaker()
        {
            _manager.SelectOutputRoute(AudioOutputRoute.Earpiece);
            var applyCountAfterSelect = _backend.ApplyCount;

            _manager.Dispose();
            _manager = null;

            Assert.That(_backend.ResetCount, Is.EqualTo(1),
                "Disposing the manager must reset the output-route backend once.");
            Assert.That(_backend.ApplyCount, Is.EqualTo(applyCountAfterSelect),
                "Dispose must not apply Speaker on the backend.");
            Assert.That(_backend.LastApplied, Is.EqualTo(AudioOutputRoute.Earpiece),
                "Dispose must leave the last applied route unchanged.");
        }

        [Test]
        public void When_editor_backend_expect_speaker_only_and_other_routes_ignored()
        {
            _editorManager = CreateManager(SpeakerOnlyAudioOutputRouteBackend.Instance);

            Assert.That(_editorManager.AvailableOutputRoutes, Is.EqualTo(new[] { AudioOutputRoute.Speaker }),
                "Editor and desktop must expose Speaker as the only output route.");
            Assert.That(_editorManager.SelectedOutputRoute, Is.EqualTo(AudioOutputRoute.Speaker),
                "Editor and desktop must stay on Speaker.");

            Assert.DoesNotThrow(() => _editorManager.SelectOutputRoute(AudioOutputRoute.Speaker),
                "Selecting Speaker on Editor must succeed.");
            Assert.DoesNotThrow(() => _editorManager.SelectOutputRoute(AudioOutputRoute.Earpiece),
                "Selecting Earpiece on Editor must be a documented no-op.");
            Assert.DoesNotThrow(() => _editorManager.SelectOutputRoute(AudioOutputRoute.Headset),
                "Selecting Headset on Editor must be a documented no-op.");
            Assert.That(_editorManager.SelectedOutputRoute, Is.EqualTo(AudioOutputRoute.Speaker),
                "Editor no-op selections must leave SelectedOutputRoute as Speaker.");
        }

        private StreamAudioDeviceManager CreateManager(IAudioOutputRouteBackend backend)
            => new StreamAudioDeviceManager(
                _rtcSession,
                _client,
                _logs,
                new SilentMicrophoneAdapter(),
                () => 0f,
                () => false,
                backend);

        private sealed class FakeAudioOutputRouteBackend : IAudioOutputRouteBackend
        {
            public bool HeadsetAttached { get; set; }

            public bool EarpieceSupported { get; set; } = true;

            public AudioOutputRoute LastApplied { get; private set; } = AudioOutputRoute.Speaker;

            public int ApplyCount { get; private set; }

            public int ResetCount { get; private set; }

            public bool IsSpeakerOnly => false;

            public bool SupportsEarpiece => EarpieceSupported;

            public bool IsHeadsetAttached => HeadsetAttached;

            public void Apply(AudioOutputRoute route)
            {
                LastApplied = route;
                ApplyCount++;
            }

            public void Reset()
            {
                ResetCount++;
            }
        }

        private sealed class SilentMicrophoneAdapter : IMicrophoneAdapter
        {
            public string[] Devices => Array.Empty<string>();
            public int OutputSampleRate => 48000;
            public UnityEngine.AudioClip Start(string deviceName, bool loop, int lengthSec, int frequency) => null;
            public void End(string deviceName) { }
            public bool IsRecording(string deviceName) => false;
            public int GetPosition(string deviceName) => 0;
        }

        private ILogs _logs;
        private IInternalStreamVideoClient _client;
        private FakeAudioOutputRouteBackend _backend;
        private RtcSession _rtcSession;
        private StreamAudioDeviceManager _manager;
        private StreamAudioDeviceManager _editorManager;
        private List<(AudioOutputRoute previous, AudioOutputRoute current)> _routeChanges;
    }
}
#endif
