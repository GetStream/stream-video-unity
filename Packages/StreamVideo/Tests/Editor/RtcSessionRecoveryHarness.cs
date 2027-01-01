#if STREAM_TESTS_ENABLED
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Google.Protobuf;
using NSubstitute;
using NUnit.Framework;
using StreamVideo.Core;
using StreamVideo.Core.BackgroundFilters;
using StreamVideo.Core.Configs;
using StreamVideo.Core.InternalDTO.Events;
using StreamVideo.Core.InternalDTO.Models;
using StreamVideo.Core.InternalDTO.Requests;
using StreamVideo.Core.InternalDTO.Responses;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Core.LowLevelClient.WebSockets;
using StreamVideo.Core.Models;
using StreamVideo.Core.StatefulModels;
using StreamVideo.Core.Trace;
using StreamVideo.Libs.AppInfo;
using StreamVideo.Libs.Auth;
using StreamVideo.Libs.Http;
using StreamVideo.Libs.Logs;
using StreamVideo.Libs.NetworkMonitors;
using StreamVideo.Libs.Serialization;
using StreamVideo.Libs.Time;
using StreamVideo.Libs.Websockets;
using StreamVideo.v1.Sfu.Events;
using StreamVideo.v1.Sfu.Models;
using StreamVideo.v1.Sfu.Signal;
using Unity.WebRTC;
using SfuError = StreamVideo.v1.Sfu.Models.Error;
using SfuErrorEvent = StreamVideo.v1.Sfu.Events.Error;
using SfuICETrickle = StreamVideo.v1.Sfu.Models.ICETrickle;
using SfuParticipant = StreamVideo.v1.Sfu.Models.Participant;
using SfuTrackType = StreamVideo.v1.Sfu.Models.TrackType;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Deterministic virtual clock implementing <see cref="ITimeService"/> and virtual timer scheduling
    /// for <see cref="RtcSession"/> recovery tests.
    /// </summary>
    internal sealed class VirtualClock : ITimeService
    {
        public float Time { get; private set; } = 10f;
        public float DeltaTime { get; private set; } = 0.016f;
        public DateTime UtcNow { get; private set; } = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

        /// <summary>
        /// When true, short retry delays (&lt;= <see cref="AutoAdvanceThreshold"/>) complete automatically on the next yield
        /// while advancing virtual time by the delay amount.
        /// </summary>
        public bool AutoAdvanceShortDelays { get; set; } = true;

        public TimeSpan AutoAdvanceThreshold { get; set; } = TimeSpan.FromSeconds(1);

        public int ScheduledDelayCount => _timers.Count;
        public List<TimeSpan> RequestedDelays { get; } = new List<TimeSpan>();

        public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return Task.FromCanceled(cancellationToken);
            }

            RequestedDelays.Add(delay);
            if (delay <= TimeSpan.Zero)
            {
                return Task.CompletedTask;
            }

            var tcs = new TaskCompletionSource<bool>();
            var entry = new ScheduledTimer(UtcNow + delay, tcs, cancellationToken);
            _timers.Add(entry);

            if (AutoAdvanceShortDelays && delay <= AutoAdvanceThreshold)
            {
                _ = AutoCompleteShortTimerAsync(entry, delay);
            }

            return tcs.Task;
        }

        public void Advance(TimeSpan duration, Action onStep = null)
        {
            if (duration <= TimeSpan.Zero)
            {
                FlushDueTimers();
                onStep?.Invoke();
                return;
            }

            var targetUtc = UtcNow + duration;
            var step = TimeSpan.FromSeconds(0.5);

            while (UtcNow < targetUtc)
            {
                var nextUtc = UtcNow + step;
                if (nextUtc > targetUtc)
                {
                    nextUtc = targetUtc;
                }

                var deltaSeconds = (float)(nextUtc - UtcNow).TotalSeconds;
                DeltaTime = deltaSeconds;
                Time += deltaSeconds;
                UtcNow = nextUtc;

                FlushDueTimers();
                onStep?.Invoke();
            }
        }

        public async Task AdvanceSecondsAsync(double seconds, Action onStep = null)
        {
            var remaining = TimeSpan.FromSeconds(seconds);
            var slice = TimeSpan.FromSeconds(0.5);

            while (remaining > TimeSpan.Zero)
            {
                var step = remaining < slice ? remaining : slice;
                remaining -= step;
                Advance(step, onStep);
                await Task.Yield();
            }

            FlushDueTimers();
            onStep?.Invoke();
            await Task.Yield();
        }

        public void FlushDueTimers()
        {
            for (var i = _timers.Count - 1; i >= 0; i--)
            {
                var timer = _timers[i];
                if (timer.IsCompleted)
                {
                    _timers.RemoveAt(i);
                    continue;
                }

                if (timer.DueUtc <= UtcNow)
                {
                    _timers.RemoveAt(i);
                    timer.Complete();
                }
            }
        }

        private async Task AutoCompleteShortTimerAsync(ScheduledTimer timer, TimeSpan delay)
        {
            await Task.Yield();
            if (timer.IsCompleted)
            {
                return;
            }

            if (timer.DueUtc > UtcNow)
            {
                var delta = (float)(timer.DueUtc - UtcNow).TotalSeconds;
                DeltaTime = delta;
                Time += delta;
                UtcNow = timer.DueUtc;
            }

            _timers.Remove(timer);
            timer.Complete();
        }

        private readonly List<ScheduledTimer> _timers = new List<ScheduledTimer>();

        private sealed class ScheduledTimer
        {
            public DateTime DueUtc { get; }
            public bool IsCompleted => _tcs.Task.IsCompleted;

            public ScheduledTimer(DateTime dueUtc, TaskCompletionSource<bool> tcs, CancellationToken token)
            {
                DueUtc = dueUtc;
                _tcs = tcs;
                if (token.CanBeCanceled)
                {
                    _registration = token.Register(() =>
                    {
                        _registration.Dispose();
                        _tcs.TrySetCanceled(token);
                    });
                }
            }

            public void Complete()
            {
                _registration.Dispose();
                _tcs.TrySetResult(true);
            }

            private readonly TaskCompletionSource<bool> _tcs;
            private CancellationTokenRegistration _registration;
        }
    }

    /// <summary>
    /// Scriptable <see cref="INetworkMonitor"/> test double.
    /// </summary>
    internal sealed class FakeNetworkMonitor : INetworkMonitor
    {
        public event NetworkAvailabilityChangedEventHandler NetworkAvailabilityChanged;

        public bool IsNetworkAvailable { get; private set; } = true;

        public void SetOnline(bool isOnline)
        {
            IsNetworkAvailable = isOnline;
            NetworkAvailabilityChanged?.Invoke(isOnline);
        }

        public void Update()
        {
        }

        public void Dispose()
        {
        }
    }

    /// <summary>
    /// In-process fake SFU behind <see cref="IWebsocketClient"/> and Twirp <see cref="HttpMessageHandler"/>.
    /// Scripts <see cref="JoinResponse"/>, <see cref="SfuErrorEvent"/>, <see cref="GoAway"/>,
    /// <see cref="ParticipantMigrationComplete"/>, <see cref="ICERestart"/>, <see cref="SubscriberOffer"/>,
    /// and transport disconnects/stalls.
    /// </summary>
    internal sealed class FakeSfu
    {
        public List<FakeSfuSocketClient> CreatedSockets { get; } = new List<FakeSfuSocketClient>();
        public FakeSfuSocketClient CurrentSocket => CreatedSockets.LastOrDefault();

        public List<JoinRequest> JoinRequests { get; } = new List<JoinRequest>();
        public List<LeaveCallRequest> LeaveRequests { get; } = new List<LeaveCallRequest>();
        public List<SetPublisherRequest> SetPublisherRequests { get; } = new List<SetPublisherRequest>();
        public List<SendAnswerRequest> SendAnswerRequests { get; } = new List<SendAnswerRequest>();
        public List<ICERestartRequest> IceRestartRequests { get; } = new List<ICERestartRequest>();
        public List<UpdateSubscriptionsRequest> UpdateSubscriptionsRequests { get; } = new List<UpdateSubscriptionsRequest>();
        public List<UpdateMuteStatesRequest> UpdateMuteStatesRequests { get; } = new List<UpdateMuteStatesRequest>();
        public List<SfuICETrickle> IceTrickleRequests { get; } = new List<SfuICETrickle>();

        public int HealthCheckRequestsReceived { get; private set; }
        public bool AutoRespondToHealthChecks { get; set; } = true;
        public int FastReconnectDeadlineSeconds { get; set; } = 30;
        public ErrorCode? NextIceRestartErrorCode { get; set; }
        public int RetryableAnswerErrorsLeft { get; set; }
        public Queue<SfuError> MuteStateErrors { get; } = new Queue<SfuError>();
        public Queue<SfuError> UpdateSubscriptionsErrors { get; } = new Queue<SfuError>();
        public List<SfuParticipant> InitialParticipants { get; } = new List<SfuParticipant>();
        public int LocalParticipantIndex { get; set; }
        public HashSet<string> BrokenEdges { get; } = new HashSet<string>(StringComparer.Ordinal);

        public FakeSfu(Action schedulePump)
        {
            _schedulePump = schedulePump;
        }

        public IWebsocketClient CreateSocketClient()
        {
            var socket = new FakeSfuSocketClient(this);
            CreatedSockets.Add(socket);
            return socket;
        }

        public HttpClient CreateTwirpHttpClient(IStreamCall call)
        {
            var baseUrl = (call as StreamCall)?.Credentials?.Server?.Url?.Replace("/twirp", "") ?? "https://sfu-a.example";
            return new HttpClient(new SfuTwirpHandler(this))
            {
                BaseAddress = new Uri(baseUrl)
            };
        }

        public void StallNextJoinResponses(int count = 1) => _stalledJoinCount += count;

        public TaskCompletionSource<bool> StallNextSendAnswer()
            => _sendAnswerGate = new TaskCompletionSource<bool>();

        public void ReleaseStalledJoinResponse()
        {
            var send = _sendStalledResponse ?? throw new InvalidOperationException("No stalled SFU join.");
            _sendStalledResponse = null;
            send();
        }

        public void FailNextSocketConnects(int count = 1, Exception exception = null)
        {
            for (var i = 0; i < count; i++)
            {
                _connectFailures.Enqueue(exception ?? new WebSocketException("Simulated SFU WS connect failure"));
            }
        }

        public void RejectNextJoinsWithSfuError(
            int count,
            ErrorCode code,
            WebsocketReconnectStrategy strategy,
            string message = null)
        {
            for (var i = 0; i < count; i++)
            {
                _joinRejections.Enqueue((code, strategy, message ?? code.ToString()));
            }
        }

        public void RespondNextJoinWithReconnectedFalse() => _respondNextWithReconnectedFalse = true;

        /// <summary>
        /// The next <paramref name="count"/> UpdateMuteStates calls return a Twirp error.
        /// </summary>
        public void FailNextUpdateMuteStates(int count, HttpStatusCode status = HttpStatusCode.ServiceUnavailable,
            string code = "unavailable")
        {
            for (var i = 0; i < count; i++)
            {
                _muteHttpFailures.Enqueue((status, code));
            }
        }

        public int UpdateMuteStatesFailuresLeft => _muteHttpFailures.Count;

        /// <summary>
        /// The next <paramref name="count"/> UpdateMuteStates calls hang until cancelled.
        /// </summary>
        public void StallNextUpdateMuteStates(int count = 1) => _stalledUpdateMuteStatesLeft += count;

        /// <summary>
        /// Holds the next UpdateMuteStates call until the returned completion source is resolved or cancelled.
        /// </summary>
        public TaskCompletionSource<bool> GateNextUpdateMuteStates()
        {
            var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _muteStateGates.Enqueue(gate);
            return gate;
        }

        /// <summary>
        /// Holds the next UpdateSubscriptions call until the returned completion source is resolved or cancelled.
        /// </summary>
        public TaskCompletionSource<bool> GateNextUpdateSubscriptions()
        {
            var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _updateSubscriptionsGates.Enqueue(gate);
            return gate;
        }

        /// <summary>
        /// The next <paramref name="count"/> SetPublisher calls hang until cancelled.
        /// </summary>
        public void StallNextSetPublisher(int count = 1) => _stalledSetPublisherLeft += count;

        public void SimulateUnexpectedDisconnect()
        {
            CurrentSocket?.SimulateUnexpectedDisconnect();
            _schedulePump?.Invoke();
        }

        public void SendError(
            ErrorCode code,
            WebsocketReconnectStrategy strategy,
            bool shouldRetry = true,
            string message = "SFU error")
        {
            EnqueueEvent(new SfuEvent
            {
                Error = new SfuErrorEvent
                {
                    Error_ = new SfuError
                    {
                        Code = code,
                        Message = message,
                        ShouldRetry = shouldRetry
                    },
                    ReconnectStrategy = strategy
                }
            });
        }

        public void SendGoAway(GoAwayReason reason = GoAwayReason.ShuttingDown)
        {
            EnqueueEvent(new SfuEvent
            {
                GoAway = new GoAway { Reason = reason }
            });
        }

        public void SendParticipantMigrationComplete(FakeSfuSocketClient socket = null)
        {
            EnqueueEvent(new SfuEvent
            {
                ParticipantMigrationComplete = new ParticipantMigrationComplete()
            }, socket);
        }

        public void SendIceRestart(PeerType peerType)
        {
            EnqueueEvent(new SfuEvent
            {
                IceRestart = new ICERestart { PeerType = peerType }
            });
        }

        public void SendSubscriberOffer(string sdp = "v=0\r\no=- 1 1 IN IP4 127.0.0.1\r\ns=sub-offer\r\nt=0 0\r\n")
        {
            EnqueueEvent(new SfuEvent
            {
                SubscriberOffer = new SubscriberOffer { Sdp = sdp }
            });
        }

        public void SendCallEnded(CallEndedReason reason = CallEndedReason.Ended)
        {
            EnqueueEvent(new SfuEvent
            {
                CallEnded = new StreamVideo.v1.Sfu.Events.CallEnded { Reason = reason }
            });
        }

        /// <param name="socket">Socket that receives the event. Defaults to <see cref="CurrentSocket"/>.</param>
        public void EnqueueEvent(SfuEvent sfuEvent, FakeSfuSocketClient socket = null)
        {
            (socket ?? CurrentSocket)?.EnqueueInbound(sfuEvent.ToByteArray());
            _schedulePump?.Invoke();
        }

        private void HandleClientPayload(FakeSfuSocketClient socket, byte[] bytes)
        {
            var request = SfuRequest.Parser.ParseFrom(bytes);
            switch (request.RequestPayloadCase)
            {
                case SfuRequest.RequestPayloadOneofCase.JoinRequest:
                    JoinRequests.Add(request.JoinRequest);
                    if (_stalledJoinCount == 0 && _joinRejections.Count > 0)
                    {
                        var rejection = _joinRejections.Dequeue();
                        socket.EnqueueInbound(new SfuEvent
                        {
                            Error = new SfuErrorEvent
                            {
                                Error_ = new SfuError
                                {
                                    Code = rejection.code,
                                    Message = rejection.message,
                                    ShouldRetry = true
                                },
                                ReconnectStrategy = rejection.strategy
                            }
                        }.ToByteArray());
                        _schedulePump?.Invoke();
                        return;
                    }

                    var reconnected = true;
                    if (_stalledJoinCount == 0 && _respondNextWithReconnectedFalse)
                    {
                        _respondNextWithReconnectedFalse = false;
                        reconnected = false;
                    }

                    var callState = new CallState
                    {
                        ParticipantCount = new StreamVideo.v1.Sfu.Models.ParticipantCount
                        {
                            Total = (uint)(1 + InitialParticipants.Count)
                        }
                    };
                    foreach (var remote in InitialParticipants)
                    {
                        callState.Participants.Add(remote.Clone());
                    }
                    callState.Participants.Insert(LocalParticipantIndex, new SfuParticipant
                    {
                        UserId = "user-1",
                        SessionId = request.JoinRequest.SessionId,
                        TrackLookupPrefix = "local-prefix"
                    });

                    var response = new SfuEvent
                    {
                        JoinResponse = new JoinResponse
                        {
                            Reconnected = reconnected,
                            FastReconnectDeadlineSeconds = FastReconnectDeadlineSeconds,
                            CallState = callState
                        }
                    };
                    if (_stalledJoinCount > 0)
                    {
                        _stalledJoinCount--;
                        _sendStalledResponse = () => EnqueueEvent(response, socket);
                        return;
                    }

                    EnqueueEvent(response, socket);
                    break;

                case SfuRequest.RequestPayloadOneofCase.LeaveCallRequest:
                    LeaveRequests.Add(request.LeaveCallRequest);
                    socket.LeaveRequestCount++;
                    break;

                case SfuRequest.RequestPayloadOneofCase.HealthCheckRequest:
                    HealthCheckRequestsReceived++;
                    if (AutoRespondToHealthChecks)
                    {
                        socket.EnqueueInbound(new SfuEvent
                        {
                            HealthCheckResponse = new HealthCheckResponse()
                        }.ToByteArray());
                    }
                    break;
            }
        }

        private readonly Action _schedulePump;
        private readonly Queue<Exception> _connectFailures = new Queue<Exception>();
        private readonly Queue<(ErrorCode code, WebsocketReconnectStrategy strategy, string message)> _joinRejections
            = new Queue<(ErrorCode, WebsocketReconnectStrategy, string)>();
        private int _stalledJoinCount;
        private TaskCompletionSource<bool> _sendAnswerGate;
        private Action _sendStalledResponse;
        private readonly Queue<(HttpStatusCode status, string code)> _muteHttpFailures
            = new Queue<(HttpStatusCode, string)>();
        private readonly Queue<TaskCompletionSource<bool>> _muteStateGates
            = new Queue<TaskCompletionSource<bool>>();
        private readonly Queue<TaskCompletionSource<bool>> _updateSubscriptionsGates
            = new Queue<TaskCompletionSource<bool>>();
        private int _stalledUpdateMuteStatesLeft;
        private int _stalledSetPublisherLeft;
        private bool _respondNextWithReconnectedFalse;

        private bool IsBrokenEdge(Uri uri)
        {
            if (uri == null || BrokenEdges.Count == 0)
            {
                return false;
            }

            var host = uri.Host ?? string.Empty;
            foreach (var edge in BrokenEdges)
            {
                if (string.Equals(host, edge, StringComparison.Ordinal) ||
                    host.StartsWith(edge + ".", StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        private static async Task WaitUntilCancelledAsync(CancellationToken cancellationToken)
        {
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken)))
            {
                await tcs.Task;
            }
        }

        internal sealed class FakeSfuSocketClient : IWebsocketClient
        {
            public event Action Connected;
            public event Action Disconnected;
            public event Action ConnectionFailed;

            public bool IsConnected { get; private set; }
            public bool IsConnecting { get; private set; }
            public int ReceiveQueueCount => _inbound.Count;
            public int SendQueueCount => 0;
            public bool WasCleanlyDisconnected { get; private set; }
            public string LastCloseReason { get; private set; }
            public int LeaveRequestCount { get; set; }

            public FakeSfuSocketClient(FakeSfu owner)
            {
                _owner = owner;
            }

            public Task ConnectAsync(Uri uri, CancellationToken cancellationToken = default)
            {
                cancellationToken.ThrowIfCancellationRequested();
                _connectionTokenRegistration.Dispose();
                if (_owner._connectFailures.Count > 0)
                {
                    var ex = _owner._connectFailures.Dequeue();
                    IsConnected = false;
                    ConnectionFailed?.Invoke();
                    return Task.FromException(ex);
                }

                if (_owner.IsBrokenEdge(uri))
                {
                    IsConnected = false;
                    ConnectionFailed?.Invoke();
                    return Task.FromException(new WebSocketException("Simulated unreachable SFU edge: " + uri.Host));
                }

                IsConnected = true;
                if (cancellationToken.CanBeCanceled)
                {
                    _connectionTokenRegistration = cancellationToken.Register(() =>
                    {
                        if (IsConnected)
                        {
                            SimulateUnexpectedDisconnect();
                        }
                    });
                }

                Connected?.Invoke();
                return Task.CompletedTask;
            }

            public Task DisconnectAsync(
                WebSocketCloseStatus closeStatus = WebSocketCloseStatus.NormalClosure,
                string closeMessage = null)
            {
                _connectionTokenRegistration.Dispose();
                WasCleanlyDisconnected = true;
                LastCloseReason = closeMessage;
                IsConnected = false;
                return Task.CompletedTask;
            }

            public void Send(byte[] data) => _owner.HandleClientPayload(this, data);

            public void Send(string message)
            {
            }

            public void ClearSendQueue()
            {
            }

            public bool TryDequeueMessage(out byte[] message)
            {
                if (_inbound.Count == 0)
                {
                    message = null;
                    return false;
                }

                message = _inbound.Dequeue();
                return true;
            }

            public void EnqueueInbound(byte[] data) => _inbound.Enqueue(data);

            public void SimulateUnexpectedDisconnect()
            {
                IsConnected = false;
                _pendingDisconnect = true;
                Disconnected?.Invoke();
            }

            public void Update()
            {
                if (_pendingDisconnect)
                {
                    _pendingDisconnect = false;
                }
            }

            public void Dispose()
            {
                _connectionTokenRegistration.Dispose();
                IsConnected = false;
            }

            private readonly FakeSfu _owner;
            private readonly Queue<byte[]> _inbound = new Queue<byte[]>();
            private CancellationTokenRegistration _connectionTokenRegistration;
            private bool _pendingDisconnect;
        }

        private sealed class SfuTwirpHandler : HttpMessageHandler
        {
            public SfuTwirpHandler(FakeSfu owner)
            {
                _owner = owner;
            }

            protected override async Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request,
                CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var payload = request.Content != null
                    ? await request.Content.ReadAsByteArrayAsync()
                    : Array.Empty<byte>();
                var path = request.RequestUri?.AbsolutePath ?? string.Empty;

                IMessage responseMessage;
                if (path.EndsWith("/SetPublisher", StringComparison.Ordinal))
                {
                    _owner.SetPublisherRequests.Add(SetPublisherRequest.Parser.ParseFrom(payload));
                    if (_owner._stalledSetPublisherLeft > 0)
                    {
                        _owner._stalledSetPublisherLeft--;
                        await WaitUntilCancelledAsync(cancellationToken);
                    }

                    responseMessage = new SetPublisherResponse { Sdp = "v=0\r\ns=pub-answer\r\n" };
                }
                else if (path.EndsWith("/SendAnswer", StringComparison.Ordinal))
                {
                    _owner.SendAnswerRequests.Add(SendAnswerRequest.Parser.ParseFrom(payload));
                    var gate = _owner._sendAnswerGate;
                    if (gate != null)
                    {
                        _owner._sendAnswerGate = null;
                        using var registration = cancellationToken.Register(() => gate.TrySetCanceled(cancellationToken));
                        await gate.Task;
                    }

                    var answer = new SendAnswerResponse();
                    if (_owner.RetryableAnswerErrorsLeft > 0)
                    {
                        _owner.RetryableAnswerErrorsLeft--;
                        answer.Error = new SfuError { Code = ErrorCode.Unspecified, ShouldRetry = true, Message = "Retry answer" };
                    }

                    responseMessage = answer;
                }
                else if (path.EndsWith("/IceRestart", StringComparison.Ordinal))
                {
                    _owner.IceRestartRequests.Add(ICERestartRequest.Parser.ParseFrom(payload));
                    var iceRestartResponse = new ICERestartResponse();
                    if (_owner.NextIceRestartErrorCode.HasValue)
                    {
                        var code = _owner.NextIceRestartErrorCode.Value;
                        _owner.NextIceRestartErrorCode = null;
                        iceRestartResponse.Error = new SfuError
                        {
                            Code = code,
                            Message = code.ToString()
                        };
                    }

                    responseMessage = iceRestartResponse;
                }
                else if (path.EndsWith("/UpdateSubscriptions", StringComparison.Ordinal))
                {
                    _owner.UpdateSubscriptionsRequests.Add(UpdateSubscriptionsRequest.Parser.ParseFrom(payload));
                    if (_owner._updateSubscriptionsGates.Count > 0)
                    {
                        var gate = _owner._updateSubscriptionsGates.Dequeue();
                        using var registration = cancellationToken.Register(() => gate.TrySetCanceled(cancellationToken));
                        await gate.Task;
                    }

                    responseMessage = new UpdateSubscriptionsResponse
                    {
                        Error = _owner.UpdateSubscriptionsErrors.Count > 0
                            ? _owner.UpdateSubscriptionsErrors.Dequeue()
                            : null
                    };
                }
                else if (path.EndsWith("/UpdateMuteStates", StringComparison.Ordinal))
                {
                    _owner.UpdateMuteStatesRequests.Add(UpdateMuteStatesRequest.Parser.ParseFrom(payload));
                    if (_owner._stalledUpdateMuteStatesLeft > 0)
                    {
                        _owner._stalledUpdateMuteStatesLeft--;
                        await WaitUntilCancelledAsync(cancellationToken);
                    }

                    if (_owner._muteStateGates.Count > 0)
                    {
                        var gate = _owner._muteStateGates.Dequeue();
                        using var registration = cancellationToken.Register(() => gate.TrySetCanceled(cancellationToken));
                        await gate.Task;
                    }

                    if (_owner._muteHttpFailures.Count > 0)
                    {
                        var (status, code) = _owner._muteHttpFailures.Dequeue();
                        return new HttpResponseMessage(status)
                        {
                            Content = new StringContent($"{{\"code\":\"{code}\",\"msg\":\"Simulated rejection\"}}")
                        };
                    }

                    responseMessage = new UpdateMuteStatesResponse
                    {
                        Error = _owner.MuteStateErrors.Count > 0 ? _owner.MuteStateErrors.Dequeue() : null
                    };
                }
                else if (path.EndsWith("/IceTrickle", StringComparison.Ordinal))
                {
                    _owner.IceTrickleRequests.Add(SfuICETrickle.Parser.ParseFrom(payload));
                    responseMessage = new ICETrickleResponse();
                }
                else if (path.EndsWith("/SendStats", StringComparison.Ordinal))
                {
                    responseMessage = new SendStatsResponse();
                }
                else
                {
                    responseMessage = new SendStatsResponse();
                }

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(responseMessage.ToByteArray())
                };
            }

            private readonly FakeSfu _owner;
        }
    }

    /// <summary>
    /// In-process fake coordinator implementing <see cref="IWebsocketClient"/> and <see cref="IHttpClient"/>.
    /// </summary>
    internal sealed class FakeCoordinator : IWebsocketClient, IHttpClient
    {
        public event Action Connected;
        public event Action Disconnected;
        public event Action ConnectionFailed;

        public bool IsConnected { get; private set; }
        public bool IsConnecting => false;
        public int ReceiveQueueCount => _wsInbound.Count;
        public int SendQueueCount => 0;

        public List<JoinCallRequestInternalDTO> JoinRequests { get; } = new List<JoinCallRequestInternalDTO>();
        public List<string> AssignedEdges { get; } = new List<string>();
        public int GetCallRequestCount { get; private set; }
        public string LastAuthToken { get; private set; }
        public string DefaultEdgeName { get; set; } = "sfu-a";
        public string FallbackEdgeName { get; set; } = "sfu-b";
        public Func<JoinCallRequestInternalDTO, int, string> EdgeSelector { get; set; }
        public bool EnableRtcStats { get; set; } = true;
        public bool SendStatsOptions { get; set; } = true;
        public List<CallParticipantResponseInternalDTO> InitialCallParticipants { get; }
            = new List<CallParticipantResponseInternalDTO>();

        public FakeCoordinator(ISerializer serializer, Action schedulePump)
        {
            _serializer = serializer;
            _schedulePump = schedulePump;
        }

        public void FailNextJoinRequests(int count, int code = 500, bool unrecoverable = false, string message = "Join error")
        {
            for (var i = 0; i < count; i++)
            {
                _joinFailures.Enqueue(new APIErrorInternalDTO
                {
                    Code = code,
                    StatusCode = unrecoverable ? 400 : 500,
                    Unrecoverable = unrecoverable,
                    Message = message
                });
            }
        }

        public void FailNextGetCallRequests(int count, int code = 500, string message = "GetCall error")
        {
            for (var i = 0; i < count; i++)
            {
                _getCallFailures.Enqueue(new APIErrorInternalDTO
                {
                    Code = code,
                    StatusCode = 500,
                    Unrecoverable = false,
                    Message = message
                });
            }
        }

        public void FailNextRequestWithExpiredToken() => FailNextRequestsWithExpiredToken(1);

        public void FailNextRequestsWithExpiredToken(int count) => _expiredTokenFailuresLeft = count;

        public TaskCompletionSource<bool> BlockNextJoinRequest()
        {
            _blockedJoinGate = new TaskCompletionSource<bool>();
            return _blockedJoinGate;
        }

        public void SimulateUnexpectedDrop()
        {
            IsConnected = false;
            Disconnected?.Invoke();
        }

        public void SendCallEndedEvent(string callCid)
        {
            var separator = callCid.IndexOf(':');
            var callType = separator > 0 ? callCid.Substring(0, separator) : "default";
            var callId = separator > 0 ? callCid.Substring(separator + 1) : callCid;

            var payload = new Dictionary<string, object>
            {
                ["type"] = CoordinatorEventType.CallEnded,
                ["call_cid"] = callCid,
                ["call"] = BuildCallDto(callType, callId)
            };

            _wsInbound.Enqueue(Encoding.UTF8.GetBytes(_serializer.Serialize(payload)));
            _schedulePump?.Invoke();
        }

        public void SendCallUpdatedEvent(string callCid, bool backstage, DateTimeOffset? endedAt = null)
        {
            var separator = callCid.IndexOf(':');
            var callType = separator > 0 ? callCid.Substring(0, separator) : "default";
            var callId = separator > 0 ? callCid.Substring(separator + 1) : callCid;

            var callDto = BuildCallDto(callType, callId);
            callDto.Backstage = backstage;
            callDto.EndedAt = endedAt;

            var payload = new Dictionary<string, object>
            {
                ["type"] = CoordinatorEventType.CallUpdated,
                ["call_cid"] = callCid,
                ["call"] = callDto,
                ["capabilities_by_role"] = new Dictionary<string, List<string>>()
            };

            _wsInbound.Enqueue(Encoding.UTF8.GetBytes(_serializer.Serialize(payload)));
            _schedulePump?.Invoke();
        }

        public Task ConnectAsync(Uri uri, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IsConnected = true;
            Connected?.Invoke();
            return Task.CompletedTask;
        }

        public Task DisconnectAsync(
            WebSocketCloseStatus closeStatus = WebSocketCloseStatus.NormalClosure,
            string closeMessage = null)
        {
            IsConnected = false;
            return Task.CompletedTask;
        }

        public void Send(byte[] data)
        {
        }

        public void Send(string message)
        {
            var connectionOk = new Dictionary<string, object>
            {
                ["type"] = CoordinatorEventType.ConnectionOk,
                ["connection_id"] = $"conn-{++_connectionCount}",
                ["me"] = new OwnUserResponseInternalDTO
                {
                    Id = "user-1",
                    Name = "User One",
                    Custom = new Dictionary<string, object>()
                }
            };
            _wsInbound.Enqueue(Encoding.UTF8.GetBytes(_serializer.Serialize(connectionOk)));
            _schedulePump?.Invoke();
        }

        public void ClearSendQueue()
        {
        }

        public bool TryDequeueMessage(out byte[] message)
        {
            if (_wsInbound.Count == 0)
            {
                message = null;
                return false;
            }

            message = _wsInbound.Dequeue();
            return true;
        }

        public void Update()
        {
        }

        public void Dispose()
        {
            IsConnected = false;
        }

        public void SetDefaultAuthenticationHeader(string value) => LastAuthToken = value;

        public void AddDefaultCustomHeader(string key, string value)
        {
        }

        public Task<HttpResponse> HeadAsync(
            Uri uri,
            ICollection<KeyValuePair<string, IEnumerable<string>>> responseHeaders,
            CancellationToken cancellationToken = default)
        {
            responseHeaders?.Add(new KeyValuePair<string, IEnumerable<string>>("x-amz-cf-pop", new[] { "FRA50" }));
            return Task.FromResult(new HttpResponse(true, 200, string.Empty));
        }

        public Task<HttpResponse> GetAsync(Uri uri, CancellationToken cancellationToken = default)
            => SendHttpRequestAsync(HttpMethodType.Get, uri, null, cancellationToken);

        public Task<HttpResponse> PostAsync(Uri uri, object content, CancellationToken cancellationToken = default)
            => SendHttpRequestAsync(HttpMethodType.Post, uri, content, cancellationToken);

        public Task<HttpResponse> PutAsync(Uri uri, object content, CancellationToken cancellationToken = default)
            => SendHttpRequestAsync(HttpMethodType.Put, uri, content, cancellationToken);

        public Task<HttpResponse> DeleteAsync(Uri uri, CancellationToken cancellationToken = default)
            => SendHttpRequestAsync(HttpMethodType.Delete, uri, null, cancellationToken);

        public Task<HttpResponse> PatchAsync(Uri uri, object content, CancellationToken cancellationToken = default)
            => SendHttpRequestAsync(HttpMethodType.Patch, uri, content, cancellationToken);

        public async Task<HttpResponse> SendHttpRequestAsync(
            HttpMethodType methodType,
            Uri uri,
            object content = null,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (_expiredTokenFailuresLeft > 0)
            {
                _expiredTokenFailuresLeft--;
                var expiredError = new APIErrorInternalDTO
                {
                    Code = 40,
                    StatusCode = 401,
                    Message = "Token is expired"
                };
                return new HttpResponse(false, 401, _serializer.Serialize(expiredError));
            }

            var path = uri.AbsolutePath;
            if (path.EndsWith("/join", StringComparison.Ordinal))
            {
                if (_blockedJoinGate != null)
                {
                    var gate = _blockedJoinGate;
                    _blockedJoinGate = null;
                    using var reg = cancellationToken.Register(() => gate.TrySetCanceled(cancellationToken));
                    await gate.Task;
                }

                cancellationToken.ThrowIfCancellationRequested();

                var joinReq = content is string bodyJson && !string.IsNullOrEmpty(bodyJson)
                    ? _serializer.Deserialize<JoinCallRequestInternalDTO>(bodyJson)
                    : new JoinCallRequestInternalDTO();
                JoinRequests.Add(joinReq);

                if (_joinFailures.Count > 0)
                {
                    var error = _joinFailures.Dequeue();
                    return new HttpResponse(false, error.StatusCode, _serializer.Serialize(error));
                }

                var edge = SelectEdge(joinReq);
                AssignedEdges.Add(edge);
                var (callType, callId) = ExtractCallIdentity(path);
                var joinResponse = BuildJoinCallResponse(callType, callId, edge);
                return new HttpResponse(true, 200, _serializer.Serialize(joinResponse));
            }

            if (path.Contains("/call/"))
            {
                GetCallRequestCount++;
                if (_getCallFailures.Count > 0)
                {
                    var error = _getCallFailures.Dequeue();
                    return new HttpResponse(false, error.StatusCode, _serializer.Serialize(error));
                }

                var (callType, callId) = ExtractCallIdentity(path);
                var getResponse = new GetCallResponseInternalDTO
                {
                    Call = BuildCallDto(callType, callId),
                    Members = new List<MemberResponseInternalDTO>(),
                    OwnCapabilities = new List<OwnCapabilityInternalEnumDTO>()
                };
                return new HttpResponse(true, 200, _serializer.Serialize(getResponse));
            }

            return new HttpResponse(true, 200, "{}");
        }

        private string SelectEdge(JoinCallRequestInternalDTO request)
        {
            if (EdgeSelector != null)
            {
                return EdgeSelector(request, JoinRequests.Count);
            }

            var excluded = request?.MigratingFrom;
            if (!string.IsNullOrEmpty(excluded) && string.Equals(excluded, DefaultEdgeName, StringComparison.Ordinal))
            {
                return FallbackEdgeName;
            }

            if (request?.MigratingFromList != null && request.MigratingFromList.Contains(DefaultEdgeName))
            {
                return FallbackEdgeName;
            }

            return DefaultEdgeName;
        }

        private JoinCallResponseInternalDTO BuildJoinCallResponse(string callType, string callId, string edgeName)
        {
            return new JoinCallResponseInternalDTO
            {
                Call = BuildCallDto(callType, callId),
                Credentials = new CredentialsInternalDTO
                {
                    Token = $"sfu-token-{edgeName}",
                    Server = new SFUResponseInternalDTO
                    {
                        EdgeName = edgeName,
                        Url = $"https://{edgeName}.example/twirp",
                        WsEndpoint = $"wss://{edgeName}.example/ws"
                    },
                    IceServers = new List<ICEServerInternalDTO>
                    {
                        new ICEServerInternalDTO
                        {
                            Username = "turn-user",
                            Password = "turn-password",
                            Urls = new List<string> { "stun:stun.example.com:3478" }
                        }
                    }
                },
                Members = new List<MemberResponseInternalDTO>(),
                OwnCapabilities = new List<OwnCapabilityInternalEnumDTO>(),
                StatsOptions = SendStatsOptions
                    ? new StatsOptionsInternalDTO
                    {
                        EnableRtcStats = EnableRtcStats,
                        ReportingIntervalMs = 10000
                    }
                    : null
            };
        }

        private CallResponseInternalDTO BuildCallDto(string callType, string callId)
        {
            return new CallResponseInternalDTO
            {
                Cid = $"{callType}:{callId}",
                Type = callType,
                Id = callId,
                CreatedBy = new UserResponseInternalDTO
                {
                    Id = "user-1",
                    Name = "User 1",
                    Custom = new Dictionary<string, object>()
                },
                Custom = new Dictionary<string, object>(),
                Session = new CallSessionResponseInternalDTO
                {
                    Id = $"session-{callId}",
                    Participants = new List<CallParticipantResponseInternalDTO>(InitialCallParticipants)
                }
            };
        }

        private static (string callType, string callId) ExtractCallIdentity(string path)
        {
            var segments = path.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            for (var i = 0; i < segments.Length - 2; i++)
            {
                if (string.Equals(segments[i], "call", StringComparison.Ordinal))
                {
                    return (segments[i + 1], segments[i + 2]);
                }
            }

            return ("default", "call-1");
        }

        private readonly ISerializer _serializer;
        private readonly Action _schedulePump;
        private readonly Queue<byte[]> _wsInbound = new Queue<byte[]>();
        private readonly Queue<APIErrorInternalDTO> _joinFailures = new Queue<APIErrorInternalDTO>();
        private readonly Queue<APIErrorInternalDTO> _getCallFailures = new Queue<APIErrorInternalDTO>();
        private TaskCompletionSource<bool> _blockedJoinGate;
        private int _expiredTokenFailuresLeft;
        private int _connectionCount;
    }

    /// <summary>
    /// Fake <see cref="IPeerConnectionFactory"/> and non-native <see cref="PublisherPeerConnection"/> /
    /// <see cref="SubscriberPeerConnection"/> test doubles.
    /// </summary>
    internal sealed class FakePeerConnectionFactory : IPeerConnectionFactory
    {
        public List<FakePublisherPeerConnection> CreatedPublishers { get; } = new List<FakePublisherPeerConnection>();
        public List<FakeSubscriberPeerConnection> CreatedSubscribers { get; } = new List<FakeSubscriberPeerConnection>();

        public FakePublisherPeerConnection CurrentPublisher => CreatedPublishers.LastOrDefault();
        public FakeSubscriberPeerConnection CurrentSubscriber => CreatedSubscribers.LastOrDefault();

        /// <summary>
        /// Runs inside <see cref="PublisherPeerConnection.InitPublisherTracksAsync"/> of every publisher created afterwards.
        /// </summary>
        public Action PublisherInitTracksHook { get; set; }

        /// <summary>
        /// Awaited inside <see cref="PublisherPeerConnection.InitPublisherTracksAsync"/> of every publisher created afterwards.
        /// </summary>
        public Func<ISfuClient, Task> PublisherInitTracksAsyncHook { get; set; }

        public PublisherPeerConnection CreatePublisher(
            ILogs logs,
            IEnumerable<ICEServer> iceServers,
            IMediaInputProvider mediaInputProvider,
            StreamAudioConfig audioConfig,
            PublisherVideoSettings publisherVideoSettings,
            ISfuClient sfuClient,
            Tracer tracer,
            ISerializer serializer,
            BackgroundFilterController backgroundFilterController)
        {
            var publisher = new FakePublisherPeerConnection(
                logs,
                mediaInputProvider,
                audioConfig,
                publisherVideoSettings,
                sfuClient,
                tracer,
                serializer,
                backgroundFilterController)
            {
                InitTracksHook = PublisherInitTracksHook,
                InitTracksAsyncHook = PublisherInitTracksAsyncHook
            };
            CreatedPublishers.Add(publisher);
            return publisher;
        }

        public SubscriberPeerConnection CreateSubscriber(
            ILogs logs,
            IEnumerable<ICEServer> iceServers,
            Tracer tracer,
            ISerializer serializer,
            ISfuClient sfuClient)
        {
            var subscriber = new FakeSubscriberPeerConnection(logs, tracer, serializer, sfuClient);
            CreatedSubscribers.Add(subscriber);
            return subscriber;
        }
    }

    internal sealed class FakePublisherPeerConnection : PublisherPeerConnection
    {
        public override RTCSignalingState SignalingState => MutableSignalingState;
        public override RTCPeerConnectionState ConnectionState => MutableConnectionState;
        public override RTCIceConnectionState IceConnectionState => MutableIceConnectionState;

        public RTCSignalingState MutableSignalingState { get; set; } = RTCSignalingState.Stable;
        public RTCPeerConnectionState MutableConnectionState { get; set; } = RTCPeerConnectionState.Connected;
        public RTCIceConnectionState MutableIceConnectionState { get; set; } = RTCIceConnectionState.Connected;

        public Tracer PeerTracer => Tracer;
        public int InitTracksCount { get; private set; }
        public int RestartIceCount { get; private set; }
        public int DisposeCount { get; private set; }
        public bool IsDisposed => DisposeCount != 0;
        public Task RestartIceTask { get; set; } = Task.CompletedTask;
        public Exception NextRestartIceException { get; set; }
        public Action CreateOfferHook { get; set; }
        public Action InitTracksHook { get; set; }
        public Func<ISfuClient, Task> InitTracksAsyncHook { get; set; }
        public TaskCompletionSource<bool> GetStatsReportGate { get; set; }
        public List<RTCIceCandidateInit> AddedIceCandidates { get; } = new List<RTCIceCandidateInit>();
        public List<TrackInfo> AnnouncedTracks { get; } = new List<TrackInfo>
        {
            new TrackInfo { TrackId = "audio-1", TrackType = SfuTrackType.Audio, Mid = "0" },
            new TrackInfo { TrackId = "video-1", TrackType = SfuTrackType.Video, Mid = "1" }
        };
        public List<(bool audio, bool video)> CreateMissingTracksRequests { get; }
            = new List<(bool audio, bool video)>();
        public int RestartIceCountAtLastCreateMissingTracksRequest { get; private set; }

        public FakePublisherPeerConnection(
            ILogs logs,
            IMediaInputProvider mediaInputProvider,
            StreamAudioConfig audioConfig,
            PublisherVideoSettings publisherVideoSettings,
            ISfuClient sfuClient,
            Tracer tracer,
            ISerializer serializer,
            BackgroundFilterController backgroundFilterController)
            : base(logs, mediaInputProvider, audioConfig, publisherVideoSettings, sfuClient, tracer, serializer, backgroundFilterController)
        {
        }

        public override Task<RTCSessionDescription> CreateOfferAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CreateOfferHook?.Invoke();
            return Task.FromResult(new RTCSessionDescription
            {
                type = RTCSdpType.Offer,
                sdp = "v=0\r\ns=fake-pub-offer\r\n"
            });
        }

        public override async Task InitPublisherTracksAsync()
        {
            InitTracksCount++;
            SavePublishedTrackOrder(SfuTrackType.Audio);
            SavePublishedTrackOrder(SfuTrackType.Video);
            InitTracksHook?.Invoke();
            if (InitTracksAsyncHook != null)
            {
                await InitTracksAsyncHook(SfuClient);
            }
        }

        // A new PublisherPeerConnection has no transceivers or local SDP until InitPublisherTracksAsync runs
        public override IEnumerable<TrackInfo> GetAnnouncedTracksForReconnect()
            => InitTracksCount > 0 ? AnnouncedTracks : Enumerable.Empty<TrackInfo>();

        internal override bool TryCreateMissingTracks(bool audio, bool video)
        {
            CreateMissingTracksRequests.Add((audio, video));
            RestartIceCountAtLastCreateMissingTracksRequest = RestartIceCount;
            return base.TryCreateMissingTracks(audio, video);
        }

        public override Task RestartIce()
        {
            if (SfuClient.CallState == CallingState.Reconnecting || SfuClient.CallState == CallingState.Joining)
            {
                return Task.CompletedTask;
            }

            RestartIceCount++;
            if (NextRestartIceException != null)
            {
                var ex = NextRestartIceException;
                NextRestartIceException = null;
                return Task.FromException(ex);
            }

            return RestartIceTask;
        }

        public override async Task<RTCStatsReport> GetStatsReportAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var gate = GetStatsReportGate;
            if (gate != null)
            {
                GetStatsReportGate = null;
                using var registration = cancellationToken.Register(() => gate.TrySetCanceled(cancellationToken));
                await gate.Task;
            }

            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }

        public override void AddIceCandidate(RTCIceCandidateInit iceCandidateInit)
            => AddedIceCandidates.Add(iceCandidateInit);

        public void SimulateIceState(RTCIceConnectionState state)
        {
            MutableIceConnectionState = state;
            OnIceConnectionChange(state);
        }

        public void SimulateConnectionState(RTCPeerConnectionState state)
        {
            MutableConnectionState = state;
            OnConnectionStateChange(state);
        }

        protected override void OnDisposing()
        {
            DisposeCount++;
            base.OnDisposing();
        }
    }

    internal sealed class FakeSubscriberPeerConnection : SubscriberPeerConnection
    {
        public override RTCSignalingState SignalingState => MutableSignalingState;
        public override RTCPeerConnectionState ConnectionState => MutableConnectionState;
        public override RTCIceConnectionState IceConnectionState => MutableIceConnectionState;

        public RTCSignalingState MutableSignalingState { get; set; } = RTCSignalingState.Stable;
        public RTCPeerConnectionState MutableConnectionState { get; set; } = RTCPeerConnectionState.Connected;
        public RTCIceConnectionState MutableIceConnectionState { get; set; } = RTCIceConnectionState.Connected;

        public Tracer PeerTracer => Tracer;
        public int RestartIceCount { get; private set; }
        public bool IceRestartPending => IsIceRestarting;
        public int SetRemoteDescriptionCount { get; private set; }
        public int SetLocalDescriptionCount { get; private set; }
        public int PendingIceCandidatesAddedCount { get; private set; }
        public int DisposeCount { get; private set; }
        public bool IsDisposed => DisposeCount != 0;
        public TaskCompletionSource<bool> RemoteDescriptionGate { get; set; }
        public List<RTCIceCandidateInit> AddedIceCandidates { get; } = new List<RTCIceCandidateInit>();

        public FakeSubscriberPeerConnection(
            ILogs logs,
            Tracer tracer,
            ISerializer serializer,
            ISfuClient sfuClient)
            : base(logs, tracer, serializer, sfuClient)
        {
        }

        public override Task<RTCSessionDescription> CreateOfferAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new RTCSessionDescription
            {
                type = RTCSdpType.Offer,
                sdp = "v=0\r\ns=fake-sub-offer\r\n"
            });
        }

        public override Task<RTCSessionDescription> CreateAnswerAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new RTCSessionDescription
            {
                type = RTCSdpType.Answer,
                sdp = "v=0\r\ns=fake-sub-answer\r\n"
            });
        }

        public override async Task SetRemoteDescriptionAsync(RTCSessionDescription offer, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SetRemoteDescriptionCount++;
            var gate = RemoteDescriptionGate;
            if (gate != null)
            {
                using var registration = cancellationToken.Register(() => gate.TrySetCanceled(cancellationToken));
                await gate.Task;
            }
        }

        public override Task SetLocalDescriptionAsync(ref RTCSessionDescription offer, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SetLocalDescriptionCount++;
            return Task.CompletedTask;
        }

        public override void AddPendingIceCandidates() => PendingIceCandidatesAddedCount++;

        public override void AddIceCandidate(RTCIceCandidateInit iceCandidateInit)
            => AddedIceCandidates.Add(iceCandidateInit);

        public override Task RestartIce()
        {
            RestartIceCount++;
            return base.RestartIce();
        }

        public override Task<RTCStatsReport> GetStatsReportAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<RTCStatsReport>(null);
        }

        public void SimulateIceState(RTCIceConnectionState state)
        {
            MutableIceConnectionState = state;
            OnIceConnectionChange(state);
        }

        public void SimulateConnectionState(RTCPeerConnectionState state)
        {
            MutableConnectionState = state;
            OnConnectionStateChange(state);
        }

        protected override void OnDisposing()
        {
            DisposeCount++;
            base.OnDisposing();
        }
    }

    /// <summary>
    /// Counts overlapping strategy attempts without replacing any <see cref="RtcSession"/> recovery logic.
    /// </summary>
    internal sealed class RecordingRecoverySession : RtcSession
    {
        public int PeakConcurrentAttempts { get; private set; }
        public int? OverrideFinalStatsTimeoutMs { get; set; }
        public List<(string reason, CallLeaveReason leaveReason)> StopCalls { get; }
            = new List<(string reason, CallLeaveReason leaveReason)>();

        public RecordingRecoverySession(ISfuWebSocketFactory factory, Func<IStreamCall, HttpClient> httpClientFactory,
            ILogs logs, ISerializer serializer, ITimeService clock, StreamVideoLowLevelClient client,
            StreamClientConfig config, INetworkMonitor network)
            : base(factory, httpClientFactory, logs, serializer, clock, client, config, network)
        {
        }

        internal override Task StopAsync(string reason, int finalStatsTimeoutMs,
            CallLeaveReason leaveReason = CallLeaveReason.Unknown)
        {
            StopCalls.Add((reason, leaveReason));
            return base.StopAsync(reason, OverrideFinalStatsTimeoutMs ?? finalStatsTimeoutMs, leaveReason);
        }

        protected override Task ReconnectFast() => CountAttemptAsync(base.ReconnectFast);
        protected override Task ReconnectRejoin() => CountAttemptAsync(base.ReconnectRejoin);
        protected override Task ReconnectMigrate() => CountAttemptAsync(base.ReconnectMigrate);

        private async Task CountAttemptAsync(Func<Task> run)
        {
            PeakConcurrentAttempts = Math.Max(PeakConcurrentAttempts, ++_activeAttempts);
            try
            {
                await run();
            }
            finally
            {
                _activeAttempts--;
            }
        }

        private int _activeAttempts;
    }

    /// <summary>
    /// In-process harness driving the real <see cref="StreamVideoClient"/>, <see cref="StreamVideoLowLevelClient"/>,
    /// <see cref="RtcSession"/>, and <see cref="SfuWebSocket"/> against <see cref="FakeSfu"/>,
    /// <see cref="FakeCoordinator"/>, <see cref="FakeNetworkMonitor"/>, <see cref="FakePeerConnectionFactory"/>,
    /// and <see cref="VirtualClock"/>.
    /// </summary>
    internal sealed class RtcSessionRecoveryHarness : IDisposable
    {
        public VirtualClock Clock { get; }
        public FakeNetworkMonitor Network { get; }
        public FakeCoordinator Coordinator { get; }
        public FakeSfu Sfu { get; }
        public FakePeerConnectionFactory PeerConnections { get; }
        public StreamClientConfig Config { get; }
        public StreamVideoClient Client { get; }
        public StreamVideoLowLevelClient LowLevelClient => ((IInternalStreamVideoClient)Client).InternalLowLevelClient;
        public RecordingRecoverySession Session => (RecordingRecoverySession)LowLevelClient.RtcSession;
        public List<(CallingState previous, CallingState current)> StateTransitions { get; }
            = new List<(CallingState previous, CallingState current)>();

        public RtcSessionRecoveryHarness(StreamClientConfig config = null)
        {
            Clock = new VirtualClock();
            Network = new FakeNetworkMonitor();
            PeerConnections = new FakePeerConnectionFactory();
            Config = config ?? new StreamClientConfig();

            var serializer = new NewtonsoftJsonSerializer();
            var logs = Substitute.For<ILogs>();
            var appInfo = CreateApplicationInfo();

            Coordinator = new FakeCoordinator(serializer, SchedulePump);
            Sfu = new FakeSfu(SchedulePump);

            Client = new StreamVideoClient(
                Coordinator,
                Sfu.CreateSocketClient,
                Coordinator,
                serializer,
                Clock,
                Network,
                appInfo,
                logs,
                Config,
                lowLevelClient =>
                {
                    var uriFactory = new StreamVideo.Core.Web.RequestUriFactory(
                        authProvider: lowLevelClient,
                        connectionProvider: lowLevelClient,
                        () => "stream-video-unity-test");
                    var sfuFactory = new SfuWebSocketFactory(
                        Sfu.CreateSocketClient,
                        authProvider: lowLevelClient,
                        uriFactory,
                        serializer,
                        Clock,
                        Network,
                        logs,
                        appInfo,
                        StreamVideoLowLevelClient.SDKVersion);

                    var rtcSession = new RecordingRecoverySession(
                        sfuFactory,
                        Sfu.CreateTwirpHttpClient,
                        logs,
                        serializer,
                        Clock,
                        lowLevelClient,
                        Config,
                        Network)
                    {
                        PeerConnectionFactory = PeerConnections,
                        DelayProvider = Clock.DelayAsync
                    };
                    return rtcSession;
                });

            Session.CallStateChanged += (prev, curr) => StateTransitions.Add((prev, curr));
        }

        public async Task<IStreamCall> ConnectAndJoinAsync(
            string callId = "call-1",
            bool create = true)
        {
            var credentials = new AuthCredentials(
                "test-api-key",
                "user-1",
                StreamVideoClient.CreateDeveloperAuthToken("user-1"));
            await Client.ConnectUserAsync(credentials);
            var call = await Client.JoinCallAsync(StreamCallType.Default, callId, new JoinCallOptions { Create = create });
            await SettleAsync();
            return call;
        }

        public async Task ConnectWithTokenProviderAndJoinAsync(
            ITokenProvider tokenProvider,
            string callId = "call-1")
        {
            await Client.ConnectUserAsync("test-api-key", "user-1", tokenProvider);
            await Client.JoinCallAsync(StreamCallType.Default, callId, new JoinCallOptions { Create = true });
            await SettleAsync();
        }

        public void Tick()
        {
            if (_isDisposed)
            {
                return;
            }

            Clock.FlushDueTimers();
            Client.Update();
        }

        public async Task SettleAsync(int turns = 3)
        {
            var minTurns = Math.Min(turns, 4);
            var maxTurns = Math.Max(turns, 32);
            for (var i = 0; i < maxTurns; i++)
            {
                Tick();
                await Task.Yield();
                if (i >= minTurns &&
                    (Session == null || !Session.IsReconnectInProgress) &&
                    Clock.ScheduledDelayCount == 0)
                {
                    break;
                }
            }

            Tick();
        }

        public async Task AdvanceSecondsAsync(double seconds)
        {
            await Clock.AdvanceSecondsAsync(seconds, Tick);
            await SettleAsync();
        }

        public void Dispose()
        {
            if (_isDisposed)
            {
                return;
            }

            _isDisposed = true;
            Client?.Dispose();
        }

        private void SchedulePump()
        {
            if (_pumpScheduled || _isDisposed)
            {
                return;
            }

            _pumpScheduled = true;
            _ = PumpTurnAsync();
        }

        private async Task PumpTurnAsync()
        {
            await Task.Yield();
            _pumpScheduled = false;
            if (_isDisposed)
            {
                return;
            }

            for (var i = 0; i < 6 && !_isDisposed; i++)
            {
                Tick();
                await Task.Yield();
            }
        }

        private static IApplicationInfo CreateApplicationInfo()
        {
            var app = Substitute.For<IApplicationInfo>();
            app.OperatingSystemFamily.Returns("macOS");
            app.OperatingSystem.Returns("15.0");
            app.CpuArchitecture.Returns("arm64");
            app.DeviceName.Returns("TestMac");
            app.DeviceModel.Returns("MacBookPro");
            return app;
        }

        private bool _pumpScheduled;
        private bool _isDisposed;
    }
}
#endif
