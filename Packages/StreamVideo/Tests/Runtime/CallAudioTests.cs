#if STREAM_TESTS_ENABLED
using System;
using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using StreamVideo.Core;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Core.StatefulModels;
using StreamVideo.Core.StatefulModels.Tracks;
using StreamVideo.Tests.Shared;
using Unity.WebRTC;
using UnityEngine;
using UnityEngine.TestTools;
#if UNITY_ANDROID && !UNITY_EDITOR
using UnityEngine.Android;
#endif
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

namespace StreamVideo.Tests.Runtime
{
    /// <summary>
    /// End-to-end audio tests for <see cref="IStreamCall"/>. On Android and iOS player builds these exercise the
    /// native audio capture and playback path, which Editor runs never touch.
    /// </summary>
    internal class CallAudioTests : TestsBase
    {
#if !((UNITY_ANDROID || UNITY_IOS) && !UNITY_EDITOR)
        [Ignore("Native audio capture runs on Android and iOS players only.")]
#endif
        [UnityTest, ConditionalIgnore(IgnoreConditionNoMicrophoneKey, IgnoreConditionNoMicrophoneReason)]
        public IEnumerator When_client_publishes_microphone_expect_other_client_receives_and_plays_audio()
            => ConnectAndExecute(When_client_publishes_microphone_expect_other_client_receives_and_plays_audio_Async);

        private async Task When_client_publishes_microphone_expect_other_client_receives_and_plays_audio_Async(
            ITestClient publisher, ITestClient subscriber)
        {
            await EnsureMicrophonePermissionAsync();

            var publisherCall = await publisher.JoinRandomCallAsync();

            var microphone = publisher.Client.AudioDeviceManager.EnumerateDevices().First();
            publisher.Client.AudioDeviceManager.SelectDevice(microphone, enable: true);

            var subscriberCall = await subscriber.Client.JoinCallAsync(publisherCall.Type, publisherCall.Id,
                create: false, ring: false, notify: false);

            var publisherSessionId = publisherCall.GetLocalParticipant().SessionId;
            IStreamVideoCallParticipant remotePublisher = null;
            var (hasRemotePublisher, _) = await WaitForConditionAsync(() =>
            {
                remotePublisher = subscriberCall.Participants.FirstOrDefault(p => p.SessionId == publisherSessionId);
                return remotePublisher != null;
            }, SignalingTimeoutMs);
            Assert.That(hasRemotePublisher, Is.True,
                "[Signaling] The subscriber never saw the publisher in the call.");

            var (hasAudioTrack, _)
                = await WaitForConditionAsync(() => remotePublisher.AudioTrack != null, SignalingTimeoutMs);
            Assert.That(hasAudioTrack, Is.True,
                "[Signaling] The subscriber never received the publisher's audio track.");

            var audioSourceHost = new GameObject(nameof(CallAudioTests));
            try
            {
                var remoteAudioTrack = (StreamAudioTrack)remotePublisher.AudioTrack;
                remoteAudioTrack.SetAudioSourceTarget(audioSourceHost.AddComponent<AudioSource>());

                var delta = await MeasureAudioFlowAsync(publisher, subscriber);
                Debug.Log("[Audio E2E] Measured audio flow: " + delta);

                Assert.That(delta.CapturedSeconds, Is.GreaterThanOrEqualTo(MinCapturedSeconds),
                    $"[Capture] The publisher captured {delta.CapturedSeconds:F2}s of microphone audio, expected at least {MinCapturedSeconds}s. Microphone capture did not start or stalled. {delta}");
                Assert.That(delta.CapturedEnergy, Is.GreaterThan(0),
                    $"[Capture] The publisher's microphone audio is digitally silent. Capture runs but delivers zeroed samples. {delta}");
                Assert.That(delta.PacketsSent, Is.GreaterThanOrEqualTo(MinPackets),
                    $"[Send] The publisher sent {delta.PacketsSent} audio packets, expected at least {MinPackets}. Captured audio is not reaching the encoder or the network. {delta}");
                Assert.That(delta.PacketsReceived, Is.GreaterThanOrEqualTo(MinPackets),
                    $"[Receive] The subscriber received {delta.PacketsReceived} audio packets, expected at least {MinPackets}. Audio is not arriving from the SFU. {delta}");
                Assert.That(delta.SamplesReceived, Is.GreaterThanOrEqualTo(MinSamplesReceived),
                    $"[Playback] The audio output pulled {delta.SamplesReceived} received samples, expected at least {MinSamplesReceived}. Audio arrives but playback is not running. {delta}");
                Assert.That(delta.ConcealedRatio, Is.LessThanOrEqualTo(MaxConcealedRatio),
                    $"[Playback] {delta.ConcealedRatio:P0} of played samples were concealed, expected at most {MaxConcealedRatio:P0}. Playback is starving or the received audio is broken. {delta}");
                Assert.That(delta.ReceivedEnergy, Is.GreaterThan(0),
                    $"[Playback] The decoded remote audio is digitally silent although the microphone captured sound. {delta}");
#if STREAM_NATIVE_PLAYOUT_PROBE
                Assert.That(delta.PlayoutFrames, Is.GreaterThanOrEqualTo(MinSamplesReceived),
                    $"[Device] The native audio device pulled {delta.PlayoutFrames} frames, expected at least {MinSamplesReceived}. The playout stream is not running. {delta}");
                Assert.That(delta.PlayoutEnergy, Is.GreaterThan(0),
                    $"[Device] The native audio device is playing digital silence although remote audio was decoded. Decoded audio is lost between the remote track and the device mixer. {delta}");
#endif
            }
            finally
            {
                Object.Destroy(audioSourceHost);
            }
        }

        private const int SignalingTimeoutMs = 15_000;
        private const int MeasureTimeoutMs = 15_000;
        private const int StatsPollIntervalMs = 500;

        private const double MinCapturedSeconds = 1.0;

        // Opus sends one packet per 20 ms, so this is about one second of audio.
        private const double MinPackets = 50;

        // One second of audio at 48 kHz.
        private const double MinSamplesReceived = 48_000;

        private const double MaxConcealedRatio = 0.5;

        private static async Task<AudioFlowStats> MeasureAudioFlowAsync(ITestClient publisher,
            ITestClient subscriber)
        {
            var baseline = await CollectAudioFlowStatsAsync(publisher, subscriber);
            var delta = new AudioFlowStats();

            var stopwatch = Stopwatch.StartNew();
            while (stopwatch.ElapsedMilliseconds < MeasureTimeoutMs && !delta.MeetsThresholds())
            {
                await Task.Delay(StatsPollIntervalMs);
                var current = await CollectAudioFlowStatsAsync(publisher, subscriber);
                delta = current.Subtract(baseline);
            }

            return delta;
        }

        private static async Task<AudioFlowStats> CollectAudioFlowStatsAsync(ITestClient publisher,
            ITestClient subscriber)
        {
            var publisherPeer = GetRtcSession(publisher).Publisher;
            var subscriberPeer = GetRtcSession(subscriber).Subscriber;
            Assert.That(publisherPeer, Is.Not.Null, "[Signaling] The publisher has no publisher peer connection.");
            Assert.That(subscriberPeer, Is.Not.Null, "[Signaling] The subscriber has no subscriber peer connection.");

            var stats = new AudioFlowStats();

            using (var report = await publisherPeer.GetStatsReportAsync(CancellationToken.None))
            {
                foreach (var stat in report.Stats.Values.Where(IsAudio))
                {
                    switch (stat.Type)
                    {
                        case RTCStatsType.MediaSource:
                            stats.CapturedSeconds += GetDouble(stat, "totalSamplesDuration");
                            stats.CapturedEnergy += GetDouble(stat, "totalAudioEnergy");
                            break;
                        case RTCStatsType.OutboundRtp:
                            stats.PacketsSent += GetDouble(stat, "packetsSent");
                            break;
                    }
                }
            }

            using (var report = await subscriberPeer.GetStatsReportAsync(CancellationToken.None))
            {
                foreach (var stat in report.Stats.Values.Where(IsAudio))
                {
                    if (stat.Type != RTCStatsType.InboundRtp)
                    {
                        continue;
                    }

                    stats.PacketsReceived += GetDouble(stat, "packetsReceived");
                    stats.SamplesReceived += GetDouble(stat, "totalSamplesReceived");
                    stats.ConcealedSamples += GetDouble(stat, "concealedSamples");
                    stats.ReceivedEnergy += GetDouble(stat, "totalAudioEnergy");
                }
            }

#if STREAM_NATIVE_PLAYOUT_PROBE
            WebRTC.GetAudioPlayoutStats(out var playoutFrames, out var playoutEnergy);
            stats.PlayoutFrames = playoutFrames;
            stats.PlayoutEnergy = playoutEnergy;
#endif

            return stats;
        }

        private static RtcSession GetRtcSession(ITestClient client)
            => ((IInternalStreamVideoClient)client.Client).InternalLowLevelClient.RtcSession;

        private static bool IsAudio(RTCStats stat)
            => stat.Dict.TryGetValue("kind", out var kind) && "audio".Equals(kind as string);

        private static double GetDouble(RTCStats stat, string key)
            => stat.Dict.TryGetValue(key, out var value) && value != null
                ? Convert.ToDouble(value, CultureInfo.InvariantCulture)
                : 0;

#if UNITY_ANDROID && !UNITY_EDITOR
        private static async Task EnsureMicrophonePermissionAsync()
        {
            if (Permission.HasUserAuthorizedPermission(Permission.Microphone))
            {
                return;
            }

            Permission.RequestUserPermission(Permission.Microphone);
            var (isGranted, _) = await WaitForConditionAsync(
                () => Permission.HasUserAuthorizedPermission(Permission.Microphone), timeoutMs: 30_000);
            Assert.That(isGranted, Is.True,
                "Microphone permission was not granted. Accept the prompt on the device or run: adb shell pm grant "
                + Application.identifier + " android.permission.RECORD_AUDIO");
        }
#else
        private static Task EnsureMicrophonePermissionAsync() => Task.CompletedTask;
#endif

        private sealed class AudioFlowStats
        {
            public double CapturedSeconds { get; set; }
            public double PacketsSent { get; set; }
            public double PacketsReceived { get; set; }
            public double SamplesReceived { get; set; }
            public double ConcealedSamples { get; set; }
            public double CapturedEnergy { get; set; }
            public double ReceivedEnergy { get; set; }
            public double PlayoutFrames { get; set; }
            public double PlayoutEnergy { get; set; }

            public double ConcealedRatio => SamplesReceived > 0 ? ConcealedSamples / SamplesReceived : 0;

            public bool MeetsThresholds()
                => CapturedSeconds >= MinCapturedSeconds && PacketsSent >= MinPackets
                                                         && PacketsReceived >= MinPackets
                                                         && SamplesReceived >= MinSamplesReceived
                                                         && CapturedEnergy > 0 && ReceivedEnergy > 0
                                                         && ConcealedRatio <= MaxConcealedRatio
#if STREAM_NATIVE_PLAYOUT_PROBE
                                                         && PlayoutFrames >= MinSamplesReceived
                                                         && PlayoutEnergy > 0
#endif
            ;

            public AudioFlowStats Subtract(AudioFlowStats other)
                => new AudioFlowStats
                {
                    CapturedSeconds = CapturedSeconds - other.CapturedSeconds,
                    PacketsSent = PacketsSent - other.PacketsSent,
                    PacketsReceived = PacketsReceived - other.PacketsReceived,
                    SamplesReceived = SamplesReceived - other.SamplesReceived,
                    ConcealedSamples = ConcealedSamples - other.ConcealedSamples,
                    CapturedEnergy = CapturedEnergy - other.CapturedEnergy,
                    ReceivedEnergy = ReceivedEnergy - other.ReceivedEnergy,
                    PlayoutFrames = PlayoutFrames - other.PlayoutFrames,
                    PlayoutEnergy = PlayoutEnergy - other.PlayoutEnergy,
                };

            public override string ToString()
                => $"Captured: {CapturedSeconds:F2}s (energy {CapturedEnergy:G4}), Sent: {PacketsSent} packets, "
                   + $"Received: {PacketsReceived} packets, Played: {SamplesReceived} samples "
                   + $"(energy {ReceivedEnergy:G4}), Concealed: {ConcealedSamples} samples, "
                   + $"Device: {PlayoutFrames} frames (energy {PlayoutEnergy:G4})";
        }
    }
}
#endif
