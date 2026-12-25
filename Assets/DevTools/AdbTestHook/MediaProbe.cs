using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using StreamVideo.Core;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Core.StatefulModels;
using Unity.WebRTC;
using UnityEngine;

namespace StreamVideo.DevTools
{
    // One bounded, allowlisted snapshot. The host never needs the Unity log or a raw stats report.
    internal sealed class MediaProbe : IDisposable
    {
        [Serializable]
        private sealed class Sample
        {
            public int sequence, epoch, outages, pauses, action;
            public long joinedBeforeOutageMs;
            public bool paused, failed;
            public string state, session, remote, publisher, subscriber;
            public bool wantAudio, wantVideo, audio, video, remoteAudio, remoteVideo, audioPaused, videoPaused;
            public int subscribeAudio = -1, subscribeVideo = -1;
            public List<StreamCounters> streams = new List<StreamCounters>();
        }

        [Serializable]
        private sealed class StreamCounters
        {
            public string key, kind;
            public bool outbound;
            public long encoded, sent, decoded, packets, bytes;
        }

        private readonly string _path = Path.Combine(Application.persistentDataPath, "adbtest-media");
        private readonly IStreamVideoClient _client;
        private readonly RtcSession _session;
        private PeerConnectionBase _publisher, _subscriber;
        private CancellationTokenSource _pending;
        private int _epoch, _sequence, _outages, _pauses, _action;
        private readonly System.Diagnostics.Stopwatch _joined = new System.Diagnostics.Stopwatch();
        private long _joinedBeforeOutageMs = -1;
        private bool _paused, _failed;
        private float _next;

        internal CallingState State => _session.CallState;

        internal string SfuHost => _session.SfuHost;

        internal event Action StateChanged;

        internal MediaProbe(IStreamVideoClient client)
        {
            _client = client;
            _session = ((IInternalStreamVideoClient)client).InternalLowLevelClient.RtcSession;
            _session.CallStateChanged += OnStateChanged;
        }

        public void Dispose()
        {
            _session.CallStateChanged -= OnStateChanged;
            StateChanged = null;
            _epoch++;
            _pending?.Cancel();
        }

        internal void Pause(bool paused)
        {
            if (paused && !_paused)
                _pauses++;
            _paused = paused;
            Reset();
        }

        internal void Acknowledge(int action, bool failed)
        {
            _action = action;
            _failed = failed;
            Reset();
        }

        private void OnStateChanged(CallingState before, CallingState after)
        {
            if (after == CallingState.Joined)
                _joined.Restart();
            if (after == CallingState.Offline)
            {
                _joinedBeforeOutageMs = _joined.IsRunning ? _joined.ElapsedMilliseconds : -1;
                _outages++;
            }
            Reset();
            StateChanged?.Invoke();
        }

        private void Reset()
        {
            _epoch++;
            _pending?.Cancel();
            _next = 0;
            // Publish transitions immediately: the host cuts the radio again on a new Joined session.
            Write(Header());
        }

        private Sample Header() => new Sample
        {
            sequence = ++_sequence, epoch = _epoch, outages = _outages, pauses = _pauses,
            joinedBeforeOutageMs = _joinedBeforeOutageMs,
            paused = _paused, action = _action, failed = _failed, state = _session.CallState.ToString(),
            session = Alias(_session.SessionId.ToString())
        };

        internal async void Tick(IStreamCall call)
        {
            if (_paused || _pending != null || Time.unscaledTime < _next)
                return;

            // After leave the call is gone, but the host still needs a fresh Left/Idle snapshot.
            if (call == null)
            {
                _next = Time.unscaledTime + 1;
                var idle = Header();
                idle.remote = "";
                Write(idle);
                return;
            }

            _next = Time.unscaledTime + 1;
            if (_publisher != _session.Publisher || _subscriber != _session.Subscriber)
            {
                _publisher = _session.Publisher;
                _subscriber = _session.Subscriber;
                _epoch++;
            }

            var sample = Header();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            _pending = timeout;
            try
            {
                if (_session.CallState == CallingState.Joined && call.Participants.Count == 2)
                {
                    var first = call.Participants[0];
                    var second = call.Participants[1];
                    if (first.IsLocalParticipant != second.IsLocalParticipant)
                    {
                        var remote = first.IsLocalParticipant ? second : first;
                        sample.remote = Alias(remote.SessionId);
                        sample.wantAudio = _client.AudioDeviceManager.IsEnabled;
                        sample.wantVideo = _client.VideoDeviceManager.IsEnabled;
                        sample.audio = _session.IsPublisherAudioPublished;
                        sample.video = _session.IsPublisherVideoPublished;
                        sample.remoteAudio = remote.IsAudioEnabled;
                        sample.remoteVideo = remote.IsVideoEnabled;
                        sample.audioPaused = remote.AudioTrack?.IsPausedByServer == true;
                        sample.videoPaused = remote.VideoTrack?.IsPausedByServer == true;
                        sample.subscribeAudio = Subscription("_incomingAudioRequestedByParticipantSessionId", remote);
                        sample.subscribeVideo = VideoSubscription(remote);
                        sample.publisher = _publisher?.ConnectionState.ToString();
                        sample.subscriber = _subscriber?.ConnectionState.ToString();
                        await ReadStreams(_publisher, true, sample, timeout.Token);
                        timeout.Token.ThrowIfCancellationRequested();
                        await ReadStreams(_subscriber, false, sample, timeout.Token);
                        timeout.Token.ThrowIfCancellationRequested();
                        if (sample.publisher != _publisher?.ConnectionState.ToString() ||
                            sample.subscriber != _subscriber?.ConnectionState.ToString())
                            return;
                    }
                }
            }
            catch (Exception)
            {
                // A disposed peer, timeout or unsupported report is not a zero-valued counter.
                sample.streams.Clear();
            }
            finally
            {
                _pending = null;
            }

            if (_epoch == sample.epoch && _session.ActiveCall == call && _publisher == _session.Publisher &&
                _subscriber == _session.Subscriber && sample.session == Alias(_session.SessionId.ToString()))
                Write(sample);
        }

        // Track presence alone cannot distinguish an intentionally disabled subscription from a lost track.
        // These private fields are used by the SDK itself. Fail closed if their layout changes on a later build.
        private int Subscription(string name, IStreamVideoCallParticipant participant)
        {
            var field = typeof(RtcSession).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance);
            if (field?.GetValue(_session) is Dictionary<string, bool> requested &&
                requested.TryGetValue(participant.SessionId, out var enabled))
                return enabled ? 1 : 0;
            return -1;
        }

        private int VideoSubscription(IStreamVideoCallParticipant participant)
        {
            var field = typeof(RtcSession).GetField("_remoteVideoSubscriptionSelector",
                BindingFlags.NonPublic | BindingFlags.Instance);
            if (field?.GetValue(_session) is RemoteVideoAutoSubscriptionSelector selector)
            {
                if (selector.TryGetExplicit(participant.SessionId, out var enabled))
                    return enabled ? 1 : 0;
                return selector.IsAutoSelected(participant.SessionId) ? 1 : 0;
            }

            return -1;
        }

        private static async Task ReadStreams(PeerConnectionBase peer, bool outbound, Sample sample,
            CancellationToken cancellation)
        {
            if (peer == null || peer.ConnectionState != RTCPeerConnectionState.Connected)
                return;

            using var report = await peer.GetStatsReportAsync(cancellation);
            foreach (var stat in report.Stats.Values)
            {
                if (!(outbound ? stat is RTCOutboundRTPStreamStats : stat is RTCInboundRTPStreamStats))
                    continue;
                var fields = stat.Dict;
                if (!fields.TryGetValue("kind", out var kind) || !(kind is "video" or "audio") ||
                    !fields.TryGetValue("ssrc", out var ssrc) || ssrc == null ||
                    (fields.TryGetValue("active", out var active) && active is false))
                    continue;

                fields.TryGetValue("rid", out var rid);
                sample.streams.Add(new StreamCounters
                {
                    key = Alias($"{stat.Id}:{ssrc}:{rid}"), kind = (string)kind, outbound = outbound,
                    encoded = Counter(fields, "framesEncoded"), sent = Counter(fields, "framesSent"),
                    decoded = Counter(fields, "framesDecoded"),
                    packets = Counter(fields, outbound ? "packetsSent" : "packetsReceived"),
                    bytes = Counter(fields, outbound ? "bytesSent" : "bytesReceived")
                });
            }
        }

        private static long Counter(IDictionary<string, object> fields, string name)
            => fields.TryGetValue(name, out var value) && value != null ? Convert.ToInt64(value) : -1;

        internal static string Alias(string value)
        {
            if (string.IsNullOrEmpty(value))
                return "";
            using var hash = SHA256.Create();
            return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(value)), 0, 8).Replace("-", "");
        }

        private void Write(Sample sample)
        {
            try
            {
                File.WriteAllText(_path, JsonUtility.ToJson(sample));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
