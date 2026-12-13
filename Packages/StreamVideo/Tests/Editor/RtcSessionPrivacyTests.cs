#if STREAM_TESTS_ENABLED
using System.Collections;
using System.Threading.Tasks;
using NUnit.Framework;
using StreamVideo.Core;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Tests.Shared;
using UnityEngine.TestTools;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for the data <see cref="RtcSession"/> sends to Stream: the device details in the SFU join request
    /// and the traces gated by the coordinator's stats_options.enable_rtc_stats (UNI-262 / V1-033).
    /// </summary>
    internal sealed class RtcSessionPrivacyTests
    {
        [SetUp]
        public void SetUp()
        {
            _harness = new RtcSessionRecoveryHarness();
        }

        [TearDown]
        public void TearDown()
        {
            _harness?.Dispose();
            _harness = null;
        }

        [UnityTest]
        public IEnumerator When_joining_expect_sfu_join_request_sends_device_model_instead_of_device_name()
            => When_joining_expect_sfu_join_request_sends_device_model_instead_of_device_name_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_coordinator_enables_rtc_stats_expect_tracers_enabled()
            => When_coordinator_enables_rtc_stats_expect_tracers_enabled_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_coordinator_disables_rtc_stats_expect_tracers_disabled()
            => When_coordinator_disables_rtc_stats_expect_tracers_disabled_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_join_response_has_no_stats_options_expect_tracers_disabled()
            => When_join_response_has_no_stats_options_expect_tracers_disabled_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        private async Task When_joining_expect_sfu_join_request_sends_device_model_instead_of_device_name_Async()
        {
            await _harness.ConnectAndJoinAsync();

            Assert.That(_harness.Sfu.JoinRequests, Is.Not.Empty, "The join must send an SFU join request.");
            var device = _harness.Sfu.JoinRequests[0].ClientDetails.Device;
            Assert.That(device.Name, Is.EqualTo("MacBookPro"),
                "The SFU join request must identify the device by its model.");
            Assert.That(device.Name, Does.Not.Contain("TestMac"),
                "The user-assigned device name is personal data and must not be sent.");
        }

        private async Task When_coordinator_enables_rtc_stats_expect_tracers_enabled_Async()
        {
            _harness.Coordinator.EnableRtcStats = true;

            await _harness.ConnectAndJoinAsync();

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined), "Precondition: the call must be joined.");
            Assert.That(_harness.PeerConnections.CurrentPublisher.PeerTracer.IsEnabled, Is.True,
                "With enable_rtc_stats on, the publisher must record traces.");
            Assert.That(_harness.PeerConnections.CurrentSubscriber.PeerTracer.IsEnabled, Is.True,
                "With enable_rtc_stats on, the subscriber must record traces.");
        }

        private async Task When_coordinator_disables_rtc_stats_expect_tracers_disabled_Async()
        {
            _harness.Coordinator.EnableRtcStats = false;

            await _harness.ConnectAndJoinAsync();

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined), "Precondition: the call must be joined.");
            var publisherTracer = _harness.PeerConnections.CurrentPublisher.PeerTracer;
            var subscriberTracer = _harness.PeerConnections.CurrentSubscriber.PeerTracer;
            Assert.That(publisherTracer.IsEnabled, Is.False,
                "With enable_rtc_stats off, the publisher must not record traces.");
            Assert.That(subscriberTracer.IsEnabled, Is.False,
                "With enable_rtc_stats off, the subscriber must not record traces.");
            Assert.That(publisherTracer.Take().Snapshot, Is.Empty,
                "With enable_rtc_stats off, no publisher SDP or ICE trace may be buffered for upload.");
            Assert.That(subscriberTracer.Take().Snapshot, Is.Empty,
                "With enable_rtc_stats off, no subscriber SDP or ICE trace may be buffered for upload.");
        }

        private async Task When_join_response_has_no_stats_options_expect_tracers_disabled_Async()
        {
            _harness.Coordinator.SendStatsOptions = false;

            await _harness.ConnectAndJoinAsync();

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined), "Precondition: the call must be joined.");
            Assert.That(_harness.PeerConnections.CurrentPublisher.PeerTracer.IsEnabled, Is.False,
                "Without stats_options, the publisher must not record traces.");
            Assert.That(_harness.PeerConnections.CurrentSubscriber.PeerTracer.IsEnabled, Is.False,
                "Without stats_options, the subscriber must not record traces.");
        }

        private RtcSessionRecoveryHarness _harness;
    }
}
#endif
