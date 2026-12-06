#if STREAM_TESTS_ENABLED
using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Google.Protobuf;
using NSubstitute;
using NUnit.Framework;
using StreamVideo.Core.Auth;
using StreamVideo.Core.Exceptions;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Core.LowLevelClient.WebSockets;
using StreamVideo.Core.Web;
using StreamVideo.Libs.AppInfo;
using StreamVideo.Libs.Logs;
using StreamVideo.Libs.Serialization;
using StreamVideo.Libs.Time;
using StreamVideo.Libs.Websockets;
using StreamVideo.Tests.Shared;
using StreamVideo.v1.Sfu.Events;
using StreamVideo.v1.Sfu.Models;
using UnityEngine.TestTools;
using SfuError = StreamVideo.v1.Sfu.Models.Error;
using SfuErrorEvent = StreamVideo.v1.Sfu.Events.Error;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for <see cref="SfuWebSocket"/> failing a pending join on SFU capacity errors.
    /// </summary>
    internal sealed class SfuWebSocketJoinErrorTests
    {
        [SetUp]
        public void SetUp()
        {
            _messages = new Queue<byte[]>();
            var client = Substitute.For<IWebsocketClient>();
            client.ConnectAsync(Arg.Any<Uri>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
            client.TryDequeueMessage(out Arg.Any<byte[]>())
                .Returns(call =>
                {
                    if (_messages.Count == 0)
                    {
                        call[0] = null;
                        return false;
                    }

                    call[0] = _messages.Dequeue();
                    return true;
                });

            var uris = Substitute.For<IRequestUriFactory>();
            uris.CreateSfuConnectionUri(Arg.Any<string>()).Returns(new Uri("wss://sfu.example/ws"));

            var application = Substitute.For<IApplicationInfo>();
            application.OperatingSystemFamily.Returns("macOS");
            application.OperatingSystem.Returns("14");
            application.CpuArchitecture.Returns("arm64");
            application.DeviceName.Returns("test");
            application.DeviceModel.Returns("test");

            _socket = new SfuWebSocket(
                client,
                Substitute.For<IReconnectScheduler>(),
                Substitute.For<IAuthProvider>(),
                uris,
                Substitute.For<ISerializer>(),
                Substitute.For<ITimeService>(),
                Substitute.For<ILogs>(),
                application,
                new Version(1, 0, 0));
            _socket.InitNewSession("session-1", "https://sfu.example/twirp", "token", "subscriber-sdp", "publisher-sdp");
        }

        [TearDown]
        public void TearDown()
        {
            _socket?.Dispose();
        }

        [UnityTest]
        public IEnumerator When_sfu_is_full_before_join_response_expect_connect_fails()
            => When_sfu_is_full_before_join_response_expect_connect_fails_Async().RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_other_sfu_error_arrives_during_join_expect_connect_keeps_waiting()
            => When_other_sfu_error_arrives_during_join_expect_connect_keeps_waiting_Async().RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_sfu_is_full_after_join_response_expect_error_event()
            => When_sfu_is_full_after_join_response_expect_error_event_Async().RunAsIEnumerator();

        private async Task When_sfu_is_full_before_join_response_expect_connect_fails_Async()
        {
            SfuErrorEvent raised = null;
            _socket.Error += error => raised = error;
            _messages.Enqueue(JoinError(ErrorCode.SfuFull, WebsocketReconnectStrategy.Migrate));

            var connectTask = _socket.ConnectAsync(default, CancellationToken.None);
            _socket.Update();

            try
            {
                await connectTask;
                Assert.Fail("SFU_FULL before JoinResponse must fail the connect.");
            }
            catch (SfuJoinException exception)
            {
                Assert.That(exception.Code, Is.EqualTo(ErrorCode.SfuFull),
                    "The failed connect must carry the SFU error code so the join retry can exclude that edge.");
                Assert.That(exception.Message, Is.EqualTo("SFU is full"),
                    "The failed connect must keep the SFU error message.");
            }

            Assert.That(raised, Is.Null,
                "A join error must fail the pending connect and must not also start a reconnect.");
        }

        private async Task When_other_sfu_error_arrives_during_join_expect_connect_keeps_waiting_Async()
        {
            SfuErrorEvent raised = null;
            _socket.Error += error => raised = error;
            _messages.Enqueue(JoinError(ErrorCode.ParticipantSignalLost, WebsocketReconnectStrategy.Fast));

            var connectTask = _socket.ConnectAsync(default, CancellationToken.None);
            _socket.Update();

            Assert.That(connectTask.IsCompleted, Is.False,
                "Signal loss during join is not an SFU capacity error and must leave the connect waiting for JoinResponse.");
            Assert.That(raised, Is.Not.Null,
                "A non-join SFU error must still be delivered to the session.");
            Assert.That(raised.Error_.Code, Is.EqualTo(ErrorCode.ParticipantSignalLost),
                "The delivered error must be the one the SFU sent.");

            _socket.Dispose();
            _socket = null;

            try
            {
                await connectTask;
                Assert.Fail("Disposing the socket must stop the pending connect.");
            }
            catch (OperationCanceledException)
            {
            }
        }

        private async Task When_sfu_is_full_after_join_response_expect_error_event_Async()
        {
            _messages.Enqueue(new SfuEvent { JoinResponse = new JoinResponse() }.ToByteArray());
            var connectTask = _socket.ConnectAsync(default, CancellationToken.None);
            _socket.Update();
            var response = await connectTask;

            Assert.That(response, Is.Not.Null,
                "A JoinResponse must still complete the connect.");

            SfuErrorEvent raised = null;
            _socket.Error += error => raised = error;
            _messages.Enqueue(JoinError(ErrorCode.SfuFull, WebsocketReconnectStrategy.Migrate));
            _socket.Update();

            Assert.That(raised, Is.Not.Null,
                "SFU_FULL after the join has completed must be delivered as an SFU error.");
            Assert.That(raised.Error_.Code, Is.EqualTo(ErrorCode.SfuFull),
                "The delivered error must be SFU_FULL.");
        }

        private static byte[] JoinError(ErrorCode code, WebsocketReconnectStrategy strategy)
        {
            return new SfuEvent
            {
                Error = new SfuErrorEvent
                {
                    Error_ = new SfuError
                    {
                        Code = code,
                        Message = code == ErrorCode.SfuFull ? "SFU is full" : code.ToString()
                    },
                    ReconnectStrategy = strategy
                }
            }.ToByteArray();
        }

        private Queue<byte[]> _messages;
        private SfuWebSocket _socket;
    }
}
#endif
