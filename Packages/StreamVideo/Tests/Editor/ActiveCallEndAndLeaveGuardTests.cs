#if STREAM_TESTS_ENABLED
using System;
using System.Collections;
using System.Collections.Generic;
using System.Net.WebSockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using StreamVideo.Core;
using StreamVideo.Core.Auth;
using StreamVideo.Core.Configs;
using StreamVideo.Core.InternalDTO.Events;
using StreamVideo.Core.InternalDTO.Responses;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Core.LowLevelClient.WebSockets;
using StreamVideo.Core.State.Caches;
using StreamVideo.Core.StatefulModels;
using StreamVideo.Core.Web;
using StreamVideo.Libs.AppInfo;
using StreamVideo.Libs.Http;
using StreamVideo.Libs.Logs;
using StreamVideo.Libs.NetworkMonitors;
using StreamVideo.Libs.Serialization;
using StreamVideo.Libs.Time;
using StreamVideo.Libs.Websockets;
using StreamVideo.Tests.Shared;
using UnityEngine.TestTools;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for <see cref="StreamVideoClient"/> and <see cref="StreamCall"/> active-call guards on
    /// <c>call.ended</c> coordinator events and <see cref="IStreamCall.LeaveAsync"/> (V1-026 / UNI-255).
    /// </summary>
    internal sealed class ActiveCallEndAndLeaveGuardTests
    {
        [SetUp]
        public void SetUp()
        {
            _coordinatorMessages = new Queue<byte[]>();
            _logs = Substitute.For<ILogs>();
            _serializer = new NewtonsoftJsonSerializer();
            _client = CreateClient(_coordinatorMessages, _logs, _serializer, out _rtcSession, out _cache);
        }

        [TearDown]
        public void TearDown()
        {
            _client?.Dispose();
            _client = null;
        }

        [Test]
        public void When_call_ended_event_received_for_non_active_cached_call_expect_active_call_stays_joined_and_warning_logged()
        {
            var callA = CreateCachedCall("default", "call-a");
            var callB = CreateCachedCall("default", "call-b");
            _rtcSession.ActiveCall = callA;
            _rtcSession.CallState = CallingState.Joined;

            var callLeavingFired = false;
            var callLeftFired = false;
            var callBEndedFired = false;
            _client.CallLeaving += _ => callLeavingFired = true;
            _client.CallLeft += (_, __) => callLeftFired = true;
            callB.Ended += () => callBEndedFired = true;

            var endedAt = new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);
            EnqueueCallEndedEvent("default", "call-b", endedAt);

            _client.Update();

            Assert.That(_rtcSession.CallState, Is.EqualTo(CallingState.Joined),
                "Receiving call.ended for cached call B must keep active call A in Joined state.");
            Assert.That(_client.ActiveCall, Is.SameAs(callA),
                "Receiving call.ended for cached call B must leave ActiveCall pointing to call A.");
            Assert.That(callLeavingFired, Is.False,
                "Receiving call.ended for cached call B must not fire CallLeaving.");
            Assert.That(callLeftFired, Is.False,
                "Receiving call.ended for cached call B must not fire CallLeft.");
            Assert.That(callBEndedFired, Is.True,
                "Receiving call.ended for cached call B must fire IStreamCall.Ended on call B.");
            Assert.That(callB.EndedAt, Is.EqualTo(endedAt),
                "Cached call B state must still be updated from the call.ended event payload.");
            _logs.Received(1).Warning(Arg.Is<string>(msg =>
                msg.Contains("default:call-b") && msg.Contains("default:call-a")));
            _logs.DidNotReceive().Error(Arg.Any<string>());
            _logs.DidNotReceive().Exception(Arg.Any<Exception>());
        }

        [UnityTest]
        public IEnumerator When_leave_async_called_on_non_active_cached_call_expect_active_call_stays_joined_and_warning_logged()
            => When_leave_async_called_on_non_active_cached_call_expect_active_call_stays_joined_and_warning_logged_Async()
                .RunAsIEnumerator();

        [Test]
        public void When_call_ended_event_received_for_active_call_expect_active_call_leaves()
        {
            var callA = CreateCachedCall("default", "call-a");
            CreateCachedCall("default", "call-b");
            _rtcSession.ActiveCall = callA;
            _rtcSession.CallState = CallingState.Joined;

            IStreamCall leavingCall = null;
            IStreamCall leftCall = null;
            CallLeaveReason? leftReason = null;
            var callAEndedFired = false;
            _client.CallLeaving += c => leavingCall = c;
            _client.CallLeft += (c, reason) =>
            {
                leftCall = c;
                leftReason = reason;
            };
            callA.Ended += () => callAEndedFired = true;

            EnqueueCallEndedEvent("default", "call-a", new DateTimeOffset(2026, 12, 9, 10, 5, 0, TimeSpan.Zero));

            _client.Update();

            Assert.That(_rtcSession.CallState, Is.EqualTo(CallingState.Left),
                "Receiving call.ended for active call A must transition RtcSession to Left.");
            Assert.That(_client.ActiveCall, Is.Null,
                "Receiving call.ended for active call A must clear ActiveCall.");
            Assert.That(callAEndedFired, Is.True,
                "Receiving call.ended for active call A must fire callA.Ended.");
            Assert.That(leavingCall, Is.SameAs(callA),
                "CallLeaving must fire with active call A.");
            Assert.That(leftCall, Is.SameAs(callA),
                "CallLeft must fire with active call A.");
            Assert.That(leftReason, Is.EqualTo(CallLeaveReason.CallEndedByServer),
                "CallLeft reason must be CallEndedByServer when ended via coordinator call.ended.");
            _logs.DidNotReceive().Error(Arg.Any<string>());
            _logs.DidNotReceive().Exception(Arg.Any<Exception>());
        }

        [UnityTest]
        public IEnumerator When_leave_async_called_on_active_call_expect_active_call_leaves()
            => When_leave_async_called_on_active_call_expect_active_call_leaves_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_no_active_call_and_cached_call_ends_or_leaves_expect_no_op_and_warnings_logged()
            => When_no_active_call_and_cached_call_ends_or_leaves_expect_no_op_and_warnings_logged_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_leave_async_called_during_first_join_before_active_call_set_expect_joining_call_leaves_and_other_call_ignored()
            => When_leave_async_called_during_first_join_before_active_call_set_expect_joining_call_leaves_and_other_call_ignored_Async()
                .RunAsIEnumerator();

        [Test]
        public void When_call_ended_event_received_during_first_join_before_active_call_set_expect_joining_call_leaves_and_other_call_ignored()
        {
            CreateCachedCall("default", "call-a");
            var callB = CreateCachedCall("default", "call-b");
            _rtcSession.BeginPendingJoin(new JoinCallData(StreamCallType.Default, "call-a", create: true, ring: false, notify: false));

            Assert.That(_client.ActiveCall, Is.Null,
                "Precondition: ActiveCall is still null while ExecuteJoinRequest is in flight.");
            Assert.That(_rtcSession.CallState, Is.EqualTo(CallingState.Joining),
                "Precondition: CallState is Joining.");

            var endedAtB = new DateTimeOffset(2026, 12, 9, 10, 15, 0, TimeSpan.Zero);
            EnqueueCallEndedEvent("default", "call-b", endedAtB);
            _client.Update();

            Assert.That(_rtcSession.CallState, Is.EqualTo(CallingState.Joining),
                "Receiving call.ended for cached call B while call A is joining must keep CallState in Joining.");
            Assert.That(callB.EndedAt, Is.EqualTo(endedAtB),
                "Cached call B state must still be updated from the call.ended event payload.");
            _logs.Received(1).Warning(Arg.Is<string>(msg =>
                msg.Contains("default:call-b") && msg.Contains("default:call-a")));

            var endedAtA = new DateTimeOffset(2026, 12, 9, 10, 16, 0, TimeSpan.Zero);
            EnqueueCallEndedEvent("default", "call-a", endedAtA);
            _client.Update();

            Assert.That(_rtcSession.CallState, Is.EqualTo(CallingState.Left),
                "Receiving call.ended for call A while call A is joining must stop the session and transition to Left.");
            _logs.DidNotReceive().Error(Arg.Any<string>());
            _logs.DidNotReceive().Exception(Arg.Any<Exception>());
        }

        private async Task When_leave_async_called_on_non_active_cached_call_expect_active_call_stays_joined_and_warning_logged_Async()
        {
            var callA = CreateCachedCall("default", "call-a");
            var callB = CreateCachedCall("default", "call-b");
            _rtcSession.ActiveCall = callA;
            _rtcSession.CallState = CallingState.Joined;

            var callLeavingFired = false;
            var callLeftFired = false;
            _client.CallLeaving += _ => callLeavingFired = true;
            _client.CallLeft += (_, __) => callLeftFired = true;

            await callB.LeaveAsync();

            Assert.That(_rtcSession.CallState, Is.EqualTo(CallingState.Joined),
                "Calling LeaveAsync on cached call B must keep active call A in Joined state.");
            Assert.That(_client.ActiveCall, Is.SameAs(callA),
                "Calling LeaveAsync on cached call B must leave ActiveCall pointing to call A.");
            Assert.That(callLeavingFired, Is.False,
                "Calling LeaveAsync on cached call B must not fire CallLeaving.");
            Assert.That(callLeftFired, Is.False,
                "Calling LeaveAsync on cached call B must not fire CallLeft.");
            _logs.Received(1).Warning(Arg.Is<string>(msg =>
                msg.Contains("default:call-b") && msg.Contains("default:call-a")));
            _logs.DidNotReceive().Error(Arg.Any<string>());
            _logs.DidNotReceive().Exception(Arg.Any<Exception>());
        }

        private async Task When_leave_async_called_on_active_call_expect_active_call_leaves_Async()
        {
            var callA = CreateCachedCall("default", "call-a");
            CreateCachedCall("default", "call-b");
            _rtcSession.ActiveCall = callA;
            _rtcSession.CallState = CallingState.Joined;

            IStreamCall leavingCall = null;
            IStreamCall leftCall = null;
            CallLeaveReason? leftReason = null;
            _client.CallLeaving += c => leavingCall = c;
            _client.CallLeft += (c, reason) =>
            {
                leftCall = c;
                leftReason = reason;
            };

            await callA.LeaveAsync();

            Assert.That(_rtcSession.CallState, Is.EqualTo(CallingState.Left),
                "Calling LeaveAsync on active call A must transition RtcSession to Left.");
            Assert.That(_client.ActiveCall, Is.Null,
                "Calling LeaveAsync on active call A must clear ActiveCall.");
            Assert.That(leavingCall, Is.SameAs(callA),
                "CallLeaving must fire with active call A.");
            Assert.That(leftCall, Is.SameAs(callA),
                "CallLeft must fire with active call A.");
            Assert.That(leftReason, Is.EqualTo(CallLeaveReason.UserLeft),
                "CallLeft reason must be UserLeft when leaving via LeaveAsync.");
            _logs.DidNotReceive().Error(Arg.Any<string>());
            _logs.DidNotReceive().Exception(Arg.Any<Exception>());
        }

        private async Task When_no_active_call_and_cached_call_ends_or_leaves_expect_no_op_and_warnings_logged_Async()
        {
            var callB = CreateCachedCall("default", "call-b");
            Assert.That(_client.ActiveCall, Is.Null,
                "Precondition: ActiveCall must be null.");
            Assert.That(_rtcSession.CallState, Is.EqualTo(CallingState.Unknown),
                "Precondition: CallState must be Unknown when no call has been joined.");

            var callLeavingFired = false;
            var callLeftFired = false;
            _client.CallLeaving += _ => callLeavingFired = true;
            _client.CallLeft += (_, __) => callLeftFired = true;

            await callB.LeaveAsync();

            EnqueueCallEndedEvent("default", "call-b", new DateTimeOffset(2026, 12, 9, 10, 10, 0, TimeSpan.Zero));
            _client.Update();

            Assert.That(_rtcSession.CallState, Is.EqualTo(CallingState.Unknown),
                "Leaving or receiving call.ended when no call is active must leave CallState as Unknown.");
            Assert.That(_client.ActiveCall, Is.Null,
                "ActiveCall must remain null.");
            Assert.That(callLeavingFired, Is.False,
                "CallLeaving must not fire when no call is active.");
            Assert.That(callLeftFired, Is.False,
                "CallLeft must not fire when no call is active.");
            _logs.Received(2).Warning(Arg.Is<string>(msg => msg.Contains("default:call-b")));
            _logs.DidNotReceive().Error(Arg.Any<string>());
            _logs.DidNotReceive().Exception(Arg.Any<Exception>());
        }

        private async Task When_leave_async_called_during_first_join_before_active_call_set_expect_joining_call_leaves_and_other_call_ignored_Async()
        {
            var callA = CreateCachedCall("default", "call-a");
            var callB = CreateCachedCall("default", "call-b");
            _rtcSession.BeginPendingJoin(new JoinCallData(StreamCallType.Default, "call-a", create: true, ring: false, notify: false));

            Assert.That(_client.ActiveCall, Is.Null,
                "Precondition: ActiveCall is still null while ExecuteJoinRequest is in flight.");
            Assert.That(_rtcSession.CallState, Is.EqualTo(CallingState.Joining),
                "Precondition: CallState is Joining.");

            await callB.LeaveAsync();

            Assert.That(_rtcSession.CallState, Is.EqualTo(CallingState.Joining),
                "Calling LeaveAsync on cached call B while call A is joining must keep CallState in Joining.");
            _logs.Received(1).Warning(Arg.Is<string>(msg =>
                msg.Contains("default:call-b") && msg.Contains("default:call-a")));

            await callA.LeaveAsync();

            Assert.That(_rtcSession.CallState, Is.EqualTo(CallingState.Left),
                "Calling LeaveAsync on call A while call A is joining must stop the session and transition to Left.");
            _logs.DidNotReceive().Error(Arg.Any<string>());
            _logs.DidNotReceive().Exception(Arg.Any<Exception>());
        }

        private StreamCall CreateCachedCall(string callType, string callId)
        {
            var cid = $"{callType}:{callId}";
            return _cache.TryCreateOrUpdate(new CallResponseInternalDTO
            {
                Cid = cid,
                Type = callType,
                Id = callId,
                CreatedBy = new UserResponseInternalDTO
                {
                    Id = "user-1",
                    Custom = new Dictionary<string, object>()
                },
                Custom = new Dictionary<string, object>()
            });
        }

        private void EnqueueCallEndedEvent(string callType, string callId, DateTimeOffset endedAt)
        {
            var cid = $"{callType}:{callId}";
            var dto = new CallEndedEventInternalDTO
            {
                Type = CoordinatorEventType.CallEnded,
                CallCid = cid,
                CreatedAt = endedAt,
                User = new UserResponseInternalDTO
                {
                    Id = "user-1",
                    Custom = new Dictionary<string, object>()
                },
                Call = new CallResponseInternalDTO
                {
                    Cid = cid,
                    Type = callType,
                    Id = callId,
                    EndedAt = endedAt,
                    CreatedBy = new UserResponseInternalDTO
                    {
                        Id = "user-1",
                        Custom = new Dictionary<string, object>()
                    },
                    Custom = new Dictionary<string, object>()
                }
            };

            var json = _serializer.Serialize(dto);
            _coordinatorMessages.Enqueue(Encoding.UTF8.GetBytes(json));
        }

        private static StreamVideoClient CreateClient(
            Queue<byte[]> coordinatorMessages,
            ILogs logs,
            ISerializer serializer,
            out TestRtcSession rtcSession,
            out ICache cache)
        {
            var coordinatorWs = CreateQueuedWebsocketClient(coordinatorMessages);
            var sfuWs = CreateQueuedWebsocketClient(new Queue<byte[]>());
            var timeService = Substitute.For<ITimeService>();
            var networkMonitor = Substitute.For<INetworkMonitor>();
            var appInfo = Substitute.For<IApplicationInfo>();
            appInfo.OperatingSystemFamily.Returns("macOS");
            appInfo.OperatingSystem.Returns("15");
            appInfo.CpuArchitecture.Returns("arm64");
            appInfo.DeviceName.Returns("test");
            appInfo.DeviceModel.Returns("test");
            var config = new StreamClientConfig { LogLevel = StreamLogLevel.FailureOnly };

            TestRtcSession createdSession = null;
            var client = new StreamVideoClient(
                coordinatorWs,
                () => sfuWs,
                Substitute.For<IHttpClient>(),
                serializer,
                timeService,
                networkMonitor,
                appInfo,
                logs,
                config,
                lowLevelClient =>
                {
                    var uriFactory = Substitute.For<IRequestUriFactory>();
                    uriFactory.CreateSfuConnectionUri(Arg.Any<string>()).Returns(new Uri("wss://sfu.example/ws"));

                    var sfuFactory = Substitute.For<ISfuWebSocketFactory>();
                    sfuFactory.Create().Returns(_ => new SfuWebSocket(
                        sfuWs,
                        Substitute.For<IReconnectScheduler>(),
                        Substitute.For<IAuthProvider>(),
                        uriFactory,
                        serializer,
                        timeService,
                        logs,
                        appInfo,
                        new Version(1, 0, 0)));

                    createdSession = new TestRtcSession(
                        sfuFactory,
                        _ => null,
                        logs,
                        serializer,
                        timeService,
                        lowLevelClient,
                        config,
                        networkMonitor);
                    return createdSession;
                });

            var cacheField = typeof(StreamVideoClient).GetField("_cache", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(cacheField, Is.Not.Null, "Expected _cache field on StreamVideoClient.");
            cache = (ICache)cacheField.GetValue(client);
            rtcSession = createdSession;
            return client;
        }

        private static IWebsocketClient CreateQueuedWebsocketClient(Queue<byte[]> queue)
        {
            var client = Substitute.For<IWebsocketClient>();
            client.ConnectAsync(Arg.Any<Uri>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
            client.DisconnectAsync(Arg.Any<WebSocketCloseStatus>(), Arg.Any<string>())
                .Returns(Task.CompletedTask);
            client.TryDequeueMessage(out Arg.Any<byte[]>())
                .Returns(call =>
                {
                    if (queue.Count == 0)
                    {
                        call[0] = null;
                        return false;
                    }

                    call[0] = queue.Dequeue();
                    return true;
                });
            return client;
        }

        private Queue<byte[]> _coordinatorMessages;
        private ILogs _logs;
        private ISerializer _serializer;
        private StreamVideoClient _client;
        private TestRtcSession _rtcSession;
        private ICache _cache;

        private sealed class TestRtcSession : RtcSession
        {
            public TestRtcSession(
                ISfuWebSocketFactory sfuWebSocketFactory,
                Func<IStreamCall, System.Net.Http.HttpClient> httpClientFactory,
                ILogs logs,
                ISerializer serializer,
                ITimeService timeService,
                StreamVideoLowLevelClient lowLevelClient,
                StreamClientConfig config,
                INetworkMonitor networkMonitor)
                : base(sfuWebSocketFactory, httpClientFactory, logs, serializer, timeService, lowLevelClient, config, networkMonitor)
            {
            }

            public void BeginPendingJoin(JoinCallData joinCallData)
            {
                StoreJoinCallData(joinCallData);
                CallState = CallingState.Joining;
            }
        }
    }
}
#endif
