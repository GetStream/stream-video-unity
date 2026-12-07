#if STREAM_TESTS_ENABLED
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Google.Protobuf;
using NSubstitute;
using NUnit.Framework;
using StreamVideo.Core;
using StreamVideo.Core.Auth;
using StreamVideo.Core.Configs;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Core.LowLevelClient.WebSockets;
using StreamVideo.Core.Models;
using StreamVideo.Core.State.Caches;
using StreamVideo.Core.StatefulModels;
using StreamVideo.Core.Web;
using StreamVideo.Libs.AppInfo;
using StreamVideo.Libs.Auth;
using StreamVideo.Libs.Http;
using StreamVideo.Libs.Logs;
using StreamVideo.Libs.NetworkMonitors;
using StreamVideo.Libs.Serialization;
using StreamVideo.Libs.Time;
using StreamVideo.Libs.Utils;
using StreamVideo.Libs.VideoClientInstanceRunner;
using StreamVideo.Libs.Websockets;
using StreamVideo.Tests.Shared;
using StreamVideo.v1.Sfu.Events;
using UnityEngine;
using UnityEngine.TestTools;
using SfuParticipant = StreamVideo.v1.Sfu.Models.Participant;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for exception isolation in <see cref="SfuWebSocket"/>, <see cref="StreamVideoClient"/>,
    /// <see cref="StreamCall"/>, and <see cref="StreamMonoBehaviourWrapper.UnityStreamVideoClientRunner"/>.
    /// </summary>
    internal sealed class EventHandlerIsolationTests
    {
        [SetUp]
        public void SetUp()
        {
            _sfuMessages = new Queue<byte[]>();
            _sfuWebsocketClient = CreateQueuedWebsocketClient(_sfuMessages);
        }

        [TearDown]
        public void TearDown()
        {
            if (_runnerGameObject != null)
            {
                _runnerGameObject.SmartDestroy();
                _runnerGameObject = null;
            }

            _client?.Dispose();
            _client = null;

            _sfuWebSocket?.Dispose();
            _sfuWebSocket = null;
        }

        [Test]
        public void When_customer_callback_throws_on_sfu_message_expect_next_message_processed_and_error_logged_under_failure_only()
        {
            var logs = new UnityLogs(StreamLogLevel.FailureOnly.ToLogLevel());
            _client = CreateClientWithRealSfuSocket(logs, out var session);
            var call = AttachActiveCall(session, logs);

            var secondSubscriberCalled = false;
            call.ParticipantJoined += _ => throw new InvalidOperationException("Customer ParticipantJoined boom");
            call.ParticipantJoined += _ => secondSubscriberCalled = true;

            IStreamVideoCallParticipant electedSpeaker = null;
            call.DominantSpeakerChanged += (current, _) => electedSpeaker = current;

            _sfuMessages.Enqueue(new SfuEvent
            {
                ParticipantJoined = new ParticipantJoined
                {
                    CallCid = call.Cid,
                    Participant = new SfuParticipant
                    {
                        UserId = "user-2",
                        SessionId = "session-2",
                    }
                }
            }.ToByteArray());

            _sfuMessages.Enqueue(new SfuEvent
            {
                DominantSpeakerChanged = new DominantSpeakerChanged
                {
                    UserId = "user-2",
                    SessionId = "session-2",
                }
            }.ToByteArray());

            LogAssert.Expect(LogType.Error, new Regex("Customer ParticipantJoined boom"));

            _client.Update();

            LogAssert.NoUnexpectedReceived();
            Assert.That(secondSubscriberCalled, Is.True,
                "A throwing subscriber on a public event must not prevent subsequent subscribers on the same event from running.");
            Assert.That(call.Participants.Count, Is.EqualTo(1),
                "The participant from the first SFU message must remain added to the call.");
            Assert.That(electedSpeaker, Is.Not.Null,
                "The second SFU message in the queue must still be processed after the first message's callback threw.");
            Assert.That(electedSpeaker.SessionId, Is.EqualTo("session-2"),
                "The dominant speaker from the second SFU message must be applied.");
        }

        [Test]
        public void When_sfu_handler_throws_expect_next_message_processed_and_error_logged_under_failure_only()
        {
            var logs = new UnityLogs(StreamLogLevel.FailureOnly.ToLogLevel());
            _sfuWebSocket = CreateSfuWebSocket(_sfuWebsocketClient, logs);

            var dominantSpeakerReceived = false;
            _sfuWebSocket.ParticipantJoined += _ => throw new InvalidOperationException("Internal SFU handler boom");
            _sfuWebSocket.DominantSpeakerChanged += _ => dominantSpeakerReceived = true;

            _sfuMessages.Enqueue(new SfuEvent
            {
                ParticipantJoined = new ParticipantJoined
                {
                    CallCid = "default:call-1",
                    Participant = new SfuParticipant { UserId = "u1", SessionId = "s1" }
                }
            }.ToByteArray());

            _sfuMessages.Enqueue(new SfuEvent
            {
                DominantSpeakerChanged = new DominantSpeakerChanged
                {
                    UserId = "u1",
                    SessionId = "s1"
                }
            }.ToByteArray());

            LogAssert.Expect(LogType.Error, new Regex("Internal SFU handler boom"));

            _sfuWebSocket.Update();

            LogAssert.NoUnexpectedReceived();
            Assert.That(dominantSpeakerReceived, Is.True,
                "An exception in an SFU message handler must not prevent later queued SFU messages from being processed.");
        }

        [Test]
        public void When_unknown_sfu_event_received_expect_one_warning_and_later_message_processed()
        {
            var logs = Substitute.For<ILogs>();
            _sfuWebSocket = CreateSfuWebSocket(_sfuWebsocketClient, logs);

            var dominantSpeakerReceived = false;
            _sfuWebSocket.DominantSpeakerChanged += _ => dominantSpeakerReceived = true;

            // Unknown protobuf field tag 99 (wire type 2 = length-delimited, length 0): (99 << 3) | 2 = 794 = 0x9A, 0x06, 0x00
            _sfuMessages.Enqueue(new byte[] { 0x9A, 0x06, 0x00 });
            _sfuMessages.Enqueue(new SfuEvent
            {
                DominantSpeakerChanged = new DominantSpeakerChanged
                {
                    UserId = "u1",
                    SessionId = "s1"
                }
            }.ToByteArray());

            _sfuWebSocket.Update();

            logs.Received(1).Warning(Arg.Any<string>());
            logs.DidNotReceive().Error(Arg.Any<string>());
            logs.DidNotReceive().Exception(Arg.Any<Exception>());
            Assert.That(dominantSpeakerReceived, Is.True,
                "An unknown SFU wire event must log one warning, be ignored, and allow subsequent messages to be processed.");
        }

        [Test]
        public void When_unhandled_sfu_event_enum_dispatched_expect_one_warning_and_no_exception()
        {
            var logs = Substitute.For<ILogs>();
            _sfuWebSocket = CreateSfuWebSocket(_sfuWebsocketClient, logs);

            var sfuEvent = new SfuEvent();
            var caseField = typeof(SfuEvent).GetField("eventPayloadCase_", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(caseField, Is.Not.Null, "Expected eventPayloadCase_ field on SfuEvent.");
            caseField.SetValue(sfuEvent, (SfuEvent.EventPayloadOneofCase)999);

            Assert.DoesNotThrow(() => _sfuWebSocket.DispatchEvent(sfuEvent),
                "An unknown EventPayloadOneofCase value must not throw ArgumentOutOfRangeException.");
            logs.Received(1).Warning(Arg.Any<string>());
        }

        [UnityTest]
        public IEnumerator When_connected_callback_throws_expect_connect_user_async_succeeds_and_logs_error_under_failure_only()
            => When_connected_callback_throws_expect_connect_user_async_succeeds_and_logs_error_under_failure_only_Async().RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_call_started_callback_throws_expect_join_call_async_succeeds_and_logs_error_under_failure_only()
            => When_call_started_callback_throws_expect_join_call_async_succeeds_and_logs_error_under_failure_only_Async().RunAsIEnumerator();

        [Test]
        public void When_runner_update_throws_expect_coroutine_continues_on_next_frame()
        {
            _runnerGameObject = new GameObject("TestRunner");
            var runner = _runnerGameObject.AddComponent<StreamMonoBehaviourWrapper.UnityStreamVideoClientRunner>();

            var updateCount = 0;
            var listener = Substitute.For<IStreamVideoClientEventsListener>();
            listener.When(x => x.Update()).Do(_ =>
            {
                updateCount++;
                if (updateCount == 1)
                {
                    throw new InvalidOperationException("Update loop boom");
                }
            });

            runner.BindClient(listener, startCoroutines: false);
            var enumerator = runner.UpdateCoroutine();

            LogAssert.Expect(LogType.Error, new Regex("Update loop boom"));

            var aliveAfterThrow = enumerator.MoveNext();
            var aliveOnSecondFrame = enumerator.MoveNext();

            LogAssert.NoUnexpectedReceived();
            Assert.That(aliveAfterThrow, Is.True,
                "UpdateCoroutine must catch exceptions from Update() and stay alive.");
            Assert.That(aliveOnSecondFrame, Is.True,
                "UpdateCoroutine must continue executing subsequent frames after an exception.");
            Assert.That(updateCount, Is.EqualTo(2),
                "Update() must be called again on the frame following an exception.");
        }

        [Test]
        public void When_runner_destroyed_expect_stored_coroutine_stopped_and_client_destroyed()
        {
            _runnerGameObject = new GameObject("TestRunner");
            var runner = _runnerGameObject.AddComponent<StreamMonoBehaviourWrapper.UnityStreamVideoClientRunner>();

            var listener = Substitute.For<IStreamVideoClientEventsListener>();
            listener.WebRTCUpdateCoroutine().Returns((IEnumerator)null);

            runner.BindClient(listener, startCoroutines: true);
            Assert.That(runner.HasRunningUpdateCoroutine, Is.True,
                "BindClient with startCoroutines must store the running UpdateCoroutine handle.");

            runner.OnDestroy();

            Assert.That(runner.HasRunningUpdateCoroutine, Is.False,
                "OnDestroy must stop and clear the stored UpdateCoroutine handle.");
            listener.Received(1).Destroy();
        }

        private async Task When_connected_callback_throws_expect_connect_user_async_succeeds_and_logs_error_under_failure_only_Async()
        {
            var coordinatorMessages = new Queue<byte[]>();
            var coordinatorWs = CreateQueuedWebsocketClient(coordinatorMessages);
            coordinatorWs.When(x => x.Send(Arg.Any<string>())).Do(_ =>
            {
                const string connectedJson = "{\"type\":\"connection.ok\",\"connection_id\":\"conn-1\",\"me\":{\"id\":\"user-1\",\"name\":\"User One\",\"custom\":{}}}";
                coordinatorMessages.Enqueue(Encoding.UTF8.GetBytes(connectedJson));
            });

            var httpClient = Substitute.For<IHttpClient>();
            httpClient.HeadAsync(
                    Arg.Any<Uri>(),
                    Arg.Any<ICollection<KeyValuePair<string, IEnumerable<string>>>>(),
                    Arg.Any<CancellationToken>())
                .Returns(callInfo =>
                {
                    var headers = callInfo.ArgAt<ICollection<KeyValuePair<string, IEnumerable<string>>>>(1);
                    headers?.Add(new KeyValuePair<string, IEnumerable<string>>("x-amz-cf-pop", new[] { "AMS50" }));
                    return Task.FromResult(new HttpResponse(true, 200, string.Empty));
                });

            var logs = new UnityLogs(StreamLogLevel.FailureOnly.ToLogLevel());
            _client = new StreamVideoClient(
                coordinatorWs,
                () => _sfuWebsocketClient,
                httpClient,
                new NewtonsoftJsonSerializer(),
                Substitute.For<ITimeService>(),
                Substitute.For<INetworkMonitor>(),
                CreateApplicationInfo(),
                logs,
                new StreamClientConfig { LogLevel = StreamLogLevel.FailureOnly });

            var secondConnectedHandlerCalled = false;
            _client.Connected += _ => throw new InvalidOperationException("Connected callback boom");
            _client.Connected += _ => secondConnectedHandlerCalled = true;

            LogAssert.Expect(LogType.Error, new Regex("Connected callback boom"));

            var credentials = new AuthCredentials("api-key", "user-1", StreamVideoClient.CreateDeveloperAuthToken("user-1"));
            var connectTask = _client.ConnectUserAsync(credentials);

            _client.Update();
            var user = await connectTask;

            LogAssert.NoUnexpectedReceived();
            Assert.That(user, Is.Not.Null,
                "ConnectUserAsync must succeed and return the local user even when a Connected handler throws.");
            Assert.That(user.Id, Is.EqualTo("user-1"),
                "The returned user must match the connected user.");
            Assert.That(secondConnectedHandlerCalled, Is.True,
                "Subsequent Connected subscribers must still be invoked when an earlier subscriber throws.");
        }

        private async Task When_call_started_callback_throws_expect_join_call_async_succeeds_and_logs_error_under_failure_only_Async()
        {
            var logs = new UnityLogs(StreamLogLevel.FailureOnly.ToLogLevel());
            _client = CreateClientWithRealSfuSocket(logs, out var session);
            var expectedCall = AttachActiveCall(session, logs);

            var secondCallStartedHandlerCalled = false;
            _client.CallStarted += _ => throw new InvalidOperationException("CallStarted callback boom");
            _client.CallStarted += _ => secondCallStartedHandlerCalled = true;

            LogAssert.Expect(LogType.Error, new Regex("CallStarted callback boom"));

            var joinedCall = await _client.JoinCallAsync(StreamCallType.Default, "call-1", create: true, ring: false, notify: false);

            LogAssert.NoUnexpectedReceived();
            Assert.That(joinedCall, Is.SameAs(expectedCall),
                "JoinCallAsync must succeed and return ActiveCall even when a CallStarted handler throws.");
            Assert.That(secondCallStartedHandlerCalled, Is.True,
                "Subsequent CallStarted subscribers must still be invoked when an earlier subscriber throws.");
        }

        private StreamVideoClient CreateClientWithRealSfuSocket(ILogs logs, out StubJoinRtcSession rtcSession)
        {
            var coordinatorWs = CreateQueuedWebsocketClient(new Queue<byte[]>());
            var appInfo = CreateApplicationInfo();
            var serializer = new NewtonsoftJsonSerializer();
            var timeService = Substitute.For<ITimeService>();
            var networkMonitor = Substitute.For<INetworkMonitor>();
            var config = new StreamClientConfig { LogLevel = StreamLogLevel.FailureOnly };

            StubJoinRtcSession createdSession = null;
            var client = new StreamVideoClient(
                coordinatorWs,
                () => _sfuWebsocketClient,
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
                        _sfuWebsocketClient,
                        Substitute.For<IReconnectScheduler>(),
                        Substitute.For<IAuthProvider>(),
                        uriFactory,
                        serializer,
                        timeService,
                        logs,
                        appInfo,
                        new Version(1, 0, 0)));

                    createdSession = new StubJoinRtcSession(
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

            createdSession.CreateNewSfuWebSocket(out _);
            rtcSession = createdSession;
            return client;
        }

        private StreamCall AttachActiveCall(RtcSession session, ILogs logs)
        {
            var cacheField = typeof(StreamVideoClient).GetField("_cache", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(cacheField, Is.Not.Null, "Expected _cache field on StreamVideoClient.");
            var cache = (ICache)cacheField.GetValue(_client);

            var context = new StreamVideo.Core.State.StatefulModelContext(cache, _client, new NewtonsoftJsonSerializer(), logs);
            var call = new StreamCall("default:call-1", cache.Calls, context);
            var callSession = new CallSession();

            var sessionProperty = typeof(StreamCall).GetProperty(nameof(StreamCall.Session),
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            Assert.That(sessionProperty, Is.Not.Null, "Expected Session property on StreamCall.");
            sessionProperty.SetValue(call, callSession);

            session.ActiveCall = call;
            return call;
        }

        private static SfuWebSocket CreateSfuWebSocket(IWebsocketClient websocketClient, ILogs logs)
        {
            var uris = Substitute.For<IRequestUriFactory>();
            uris.CreateSfuConnectionUri(Arg.Any<string>()).Returns(new Uri("wss://sfu.example/ws"));

            return new SfuWebSocket(
                websocketClient,
                Substitute.For<IReconnectScheduler>(),
                Substitute.For<IAuthProvider>(),
                uris,
                Substitute.For<ISerializer>(),
                Substitute.For<ITimeService>(),
                logs,
                CreateApplicationInfo(),
                new Version(1, 0, 0));
        }

        private static IWebsocketClient CreateQueuedWebsocketClient(Queue<byte[]> queue)
        {
            var client = Substitute.For<IWebsocketClient>();
            client.ConnectAsync(Arg.Any<Uri>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
            client.DisconnectAsync(Arg.Any<System.Net.WebSockets.WebSocketCloseStatus>(), Arg.Any<string>())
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

        private static IApplicationInfo CreateApplicationInfo()
        {
            var application = Substitute.For<IApplicationInfo>();
            application.OperatingSystemFamily.Returns("macOS");
            application.OperatingSystem.Returns("15");
            application.CpuArchitecture.Returns("arm64");
            application.DeviceName.Returns("test");
            application.DeviceModel.Returns("test");
            return application;
        }

        private Queue<byte[]> _sfuMessages;
        private IWebsocketClient _sfuWebsocketClient;
        private SfuWebSocket _sfuWebSocket;
        private StreamVideoClient _client;
        private GameObject _runnerGameObject;

        private sealed class StubJoinRtcSession : RtcSession
        {
            public StubJoinRtcSession(
                ISfuWebSocketFactory sfuWebSocketFactory,
                Func<IStreamCall, System.Net.Http.HttpClient> httpClientFactory,
                ILogs logs,
                ISerializer serializer,
                ITimeService timeService,
                StreamVideoLowLevelClient lowLevelClient,
                IStreamClientConfig config,
                INetworkMonitor networkMonitor)
                : base(sfuWebSocketFactory, httpClientFactory, logs, serializer, timeService, lowLevelClient, config, networkMonitor)
            {
            }

            protected override Task JoinAttemptAsync(JoinCallData joinCallData, CancellationToken cancellationToken)
            {
                StoreJoinCallData(joinCallData);
                CallState = CallingState.Joined;
                return Task.CompletedTask;
            }
        }
    }
}
#endif
