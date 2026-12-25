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
    /// <see cref="VideoStreamTrack"/> at unchanged resolution.
    /// </summary>
    internal sealed class WebRtcReceiverFrameReadinessProbe : IRemoteVideoFrameReadinessProbe
    {
        private const float PollIntervalSeconds = 0.05f;

        internal WebRtcReceiverFrameReadinessProbe(RTCRtpReceiver receiver, Func<float> unscaledTimeProvider = null)
        {
            _receiver = new WeakReference<RTCRtpReceiver>(receiver ?? throw new ArgumentNullException(nameof(receiver)));
            _unscaledTimeProvider = unscaledTimeProvider ?? (() => Time.unscaledTime);
        }

        public void Reset()
        {
            CompleteAndDisposeInFlight();
            _baselineFramesDecoded = null;
            _waiting = false;
            _nextPollTime = 0f;
        }

        public void BeginWaitingForFreshFrame()
        {
            Reset();
            _waiting = true;
            TryStartStatsRequest();
        }

        public bool PollHasFreshFrame()
        {
            if (!_waiting)
            {
                return false;
            }

            if (_inFlightOp != null)
            {
                if (!_inFlightOp.IsDone)
                {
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

                _nextPollTime = _unscaledTimeProvider() + PollIntervalSeconds;
                return false;
            }

            if (_unscaledTimeProvider() >= _nextPollTime)
            {
                TryStartStatsRequest();
            }

            return false;
        }

        public void Dispose()
        {
            Reset();
        }

        private void TryStartStatsRequest()
        {
            if (!_receiver.TryGetTarget(out var receiver) || receiver == null)
            {
                return;
            }

            try
            {
                _inFlightOp = receiver.GetStats();
            }
            catch (Exception)
            {
                _inFlightOp = null;
                _nextPollTime = _unscaledTimeProvider() + PollIntervalSeconds;
            }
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

        private RTCStatsReportAsyncOperation _inFlightOp;
        private ulong? _baselineFramesDecoded;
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
