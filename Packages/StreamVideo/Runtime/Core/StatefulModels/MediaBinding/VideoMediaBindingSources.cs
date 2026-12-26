using System;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Core.StatefulModels.Tracks;
using Unity.WebRTC;
using UnityEngine;

namespace StreamVideo.Core.StatefulModels.MediaBinding
{
    internal interface IManagedTrackConsumer
    {
        void OnTrackStateChanged();
        void OnTrackOverriddenByDirectBinding(BaseStreamTrack track);
        void OnTrackDisposing(BaseStreamTrack track);
    }

    internal interface IVideoMediaBindingSource
    {
        bool IsPublisherEnabled { get; }
        bool IsPausedByServer { get; }
        Texture CurrentValidTexture { get; }
        bool OwnsTexture(Texture texture);
        void AttachConsumer(IManagedTrackConsumer consumer);
        void DetachConsumer(IManagedTrackConsumer consumer);
    }

    internal interface IRemoteVideoFrameReadinessProbe : IDisposable
    {
        void Reset();
        void BeginWaitingForFreshFrame();
        bool PollHasFreshFrame();
    }

    /// <summary>
    /// Uses <see cref="RTCRtpReceiver.GetStats"/> (<see cref="RTCInboundRTPStreamStats.framesDecoded"/>) to confirm
    /// that at least one new frame was decoded after a remote publisher re-enables video on a reused
    /// <see cref="VideoStreamTrack"/> at unchanged resolution. Falls back after <see cref="DefaultMaxWaitSeconds"/>
    /// (or immediately if the receiver is no longer alive) so a stuck camera, static source, or stats failure
    /// cannot hide a remote tile or poll <c>GetStats()</c> indefinitely.
    /// </summary>
    internal sealed class WebRtcReceiverFrameReadinessProbe : IRemoteVideoFrameReadinessProbe
    {
        private const float FastPollIntervalSeconds = 0.05f;
        private const float SlowPollIntervalSeconds = 0.2f;
        private const float FastPollWindowSeconds = 0.5f;
        internal const float DefaultMaxWaitSeconds = 3.0f;

        internal WebRtcReceiverFrameReadinessProbe(
            RTCRtpReceiver receiver,
            Func<float> unscaledTimeProvider = null,
            float maxWaitSeconds = DefaultMaxWaitSeconds)
        {
            _receiver = new WeakReference<RTCRtpReceiver>(receiver ?? throw new ArgumentNullException(nameof(receiver)));
            _unscaledTimeProvider = unscaledTimeProvider ?? (() => Time.unscaledTime);
            _maxWaitSeconds = Math.Max(0f, maxWaitSeconds);
        }

        public void Reset()
        {
            CompleteAndDisposeInFlight();
            _baselineFramesDecoded = null;
            _waiting = false;
            _waitStartedAt = 0f;
            _nextPollTime = 0f;
        }

        public void BeginWaitingForFreshFrame()
        {
            Reset();
            _waiting = true;
            _waitStartedAt = _unscaledTimeProvider();
            _nextPollTime = _waitStartedAt;
            TryStartStatsRequest(_waitStartedAt);
        }

        public bool PollHasFreshFrame()
        {
            if (!_waiting)
            {
                return false;
            }

            var now = _unscaledTimeProvider();

            if (_inFlightOp != null)
            {
                if (!_inFlightOp.IsDone)
                {
                    if (HasWaitTimedOut(now))
                    {
                        CompleteAndDisposeInFlight();
                        _waiting = false;
                        return true;
                    }

                    return false;
                }

                var op = _inFlightOp;
                _inFlightOp = null;

                var hasCount = TryExtractFramesDecoded(op, out var framesDecoded);
                if (hasCount)
                {
                    if (!_baselineFramesDecoded.HasValue || framesDecoded < _baselineFramesDecoded.Value)
                    {
                        _baselineFramesDecoded = framesDecoded;
                    }
                    else if (framesDecoded > _baselineFramesDecoded.Value)
                    {
                        _waiting = false;
                        return true;
                    }
                }

                if (HasWaitTimedOut(now))
                {
                    _waiting = false;
                    return true;
                }

                _nextPollTime = now + GetPollInterval(now);
                return false;
            }

            if (HasWaitTimedOut(now))
            {
                _waiting = false;
                return true;
            }

            if (now >= _nextPollTime)
            {
                if (!TryStartStatsRequest(now))
                {
                    _waiting = false;
                    return true;
                }
            }

            return false;
        }

        public void Dispose()
        {
            Reset();
        }

        private bool HasWaitTimedOut(float now) => now - _waitStartedAt >= _maxWaitSeconds;

        private float GetPollInterval(float now)
            => now - _waitStartedAt < FastPollWindowSeconds ? FastPollIntervalSeconds : SlowPollIntervalSeconds;

        private bool TryStartStatsRequest(float now)
        {
            if (!_receiver.TryGetTarget(out var receiver) || receiver == null)
            {
                return false;
            }

            try
            {
                _inFlightOp = receiver.GetStats();
            }
            catch (Exception)
            {
                _inFlightOp = null;
                _nextPollTime = now + GetPollInterval(now);
            }

            return true;
        }

        private void CompleteAndDisposeInFlight()
        {
            if (_inFlightOp == null)
            {
                return;
            }

            var op = _inFlightOp;
            _inFlightOp = null;
            if (op.IsDone)
            {
                op.Value?.Dispose();
            }
        }

        private static bool TryExtractFramesDecoded(RTCStatsReportAsyncOperation op, out ulong framesDecoded)
        {
            framesDecoded = 0;
            if (op == null || op.IsError)
            {
                return false;
            }

            var report = op.Value;
            if (report == null)
            {
                return false;
            }

            try
            {
                var found = false;
                ulong totalFramesDecoded = 0;
                foreach (var stat in report.Stats.Values)
                {
                    if (stat is RTCInboundRTPStreamStats inbound &&
                        (string.IsNullOrEmpty(inbound.kind) || inbound.kind == "video"))
                    {
                        totalFramesDecoded += inbound.framesDecoded;
                        found = true;
                    }
                }

                framesDecoded = totalFramesDecoded;
                return found;
            }
            finally
            {
                report.Dispose();
            }
        }

        private readonly WeakReference<RTCRtpReceiver> _receiver;
        private readonly Func<float> _unscaledTimeProvider;
        private readonly float _maxWaitSeconds;

        private RTCStatsReportAsyncOperation _inFlightOp;
        private ulong? _baselineFramesDecoded;
        private float _waitStartedAt;
        private float _nextPollTime;
        private bool _waiting;
    }

    internal sealed class LocalPreviewVideoBindingSource : IVideoMediaBindingSource
    {
        internal LocalPreviewVideoBindingSource(RtcSession rtcSession)
        {
            _rtcSession = rtcSession ?? throw new ArgumentNullException(nameof(rtcSession));
        }

        public bool IsPublisherEnabled => _rtcSession.IsPublisherVideoPublished;

        public bool IsPausedByServer => false;

        public Texture CurrentValidTexture
        {
            get
            {
                var preview = _rtcSession.LocalPreview;
                if (!IsPublisherEnabled || !preview.HasValidFrame)
                {
                    return null;
                }

                var texture = preview.Texture;
                if (texture != null)
                {
                    _lastPreviewTexture = texture;
                }

                return texture;
            }
        }

        public bool OwnsTexture(Texture texture)
        {
            if (ReferenceEquals(texture, null))
            {
                return false;
            }

            return ReferenceEquals(texture, _rtcSession.LocalPreview.Texture) ||
                   (!ReferenceEquals(_lastPreviewTexture, null) && ReferenceEquals(texture, _lastPreviewTexture));
        }

        public void AttachConsumer(IManagedTrackConsumer consumer)
        {
            if (_consumer != null && ReferenceEquals(_consumer, consumer))
            {
                return;
            }

            if (_consumer != null)
            {
                _rtcSession.LocalPreviewStateChanged -= OnLocalPreviewStateChanged;
            }

            _consumer = consumer;
            if (_consumer != null)
            {
                // Ensure the preview render texture exists so RtcSession.UpdateLocalPreview renders into it.
                _lastPreviewTexture = _rtcSession.LocalPreview.GetOrCreate();
                _rtcSession.LocalPreviewStateChanged += OnLocalPreviewStateChanged;
            }
        }

        public void DetachConsumer(IManagedTrackConsumer consumer)
        {
            if (!ReferenceEquals(_consumer, consumer))
            {
                return;
            }

            _rtcSession.LocalPreviewStateChanged -= OnLocalPreviewStateChanged;
            _consumer = null;
        }

        private void OnLocalPreviewStateChanged()
        {
            _consumer?.OnTrackStateChanged();
        }

        private readonly RtcSession _rtcSession;
        private IManagedTrackConsumer _consumer;
        private Texture _lastPreviewTexture;
    }
}
