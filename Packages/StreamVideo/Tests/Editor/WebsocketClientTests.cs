#if STREAM_TESTS_ENABLED
using System;
using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Reflection;
using System.Threading;
using NSubstitute;
using NUnit.Framework;
using StreamVideo.Libs.Logs;
using StreamVideo.Libs.Websockets;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for <see cref="WebsocketClient"/>.
    /// </summary>
    internal sealed class WebsocketClientTests
    {
        [Test]
        public void When_background_socket_exception_is_queued_expect_disconnect_on_update()
        {
            var disconnected = false;
            var client = new WebsocketClient(Substitute.For<ILogs>());
            client.Disconnected += () => disconnected = true;
            var queue = (ConcurrentQueue<WebSocketException>)typeof(WebsocketClient)
                .GetField("_threadWebsocketExceptionsLog", BindingFlags.Instance | BindingFlags.NonPublic)
                .GetValue(client);
            queue.Enqueue(new WebSocketException("connection reset"));

            client.Update();

            Assert.That(disconnected, Is.True,
                "A socket exception queued on a background thread must disconnect when Update runs.");
        }

        [Test]
        public void When_connect_starts_with_queued_messages_expect_queues_cleared()
        {
            var client = new WebsocketClient(Substitute.For<ILogs>());
            client.Send("stale-outbound");
            var receiveQueue = (ConcurrentQueue<byte[]>)typeof(WebsocketClient)
                .GetField("_receiveQueue", BindingFlags.Instance | BindingFlags.NonPublic)
                .GetValue(client);
            receiveQueue.Enqueue(new byte[] { 1, 2, 3 });
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            var connectTask = client.ConnectAsync(new Uri("ws://localhost:3031/ws"), cts.Token);

            Assert.That(connectTask.IsCanceled, Is.True,
                "ConnectAsync with a canceled token should fault as canceled after cleaning up old state.");
            Assert.That(client.SendQueueCount, Is.EqualTo(0),
                "ConnectAsync must clear stale outbound messages before opening the new socket.");
            Assert.That(client.ReceiveQueueCount, Is.EqualTo(0),
                "ConnectAsync must clear stale inbound messages before opening the new socket.");
        }

        [Test]
        public void When_socket_exception_comes_from_replaced_socket_expect_no_disconnect_on_update()
        {
            var disconnected = false;
            var client = new WebsocketClient(Substitute.For<ILogs>());
            client.Disconnected += () => disconnected = true;
            var staleGeneration = GetGeneration(client);
            client.AdvanceGeneration();

            client.EnqueueWebsocketException(new WebSocketException("late failure"), staleGeneration);
            client.Update();

            Assert.That(disconnected, Is.False,
                "A late exception from a replaced socket must not disconnect the current socket.");
        }

        [Test]
        public void When_socket_exception_comes_from_current_socket_expect_disconnect_on_update()
        {
            var disconnected = false;
            var client = new WebsocketClient(Substitute.For<ILogs>());
            client.Disconnected += () => disconnected = true;

            client.EnqueueWebsocketException(new WebSocketException("connection reset"), GetGeneration(client));
            client.Update();

            Assert.That(disconnected, Is.True,
                "An exception from the current socket must disconnect when Update runs.");
        }

        [Test]
        public void When_connect_starts_with_queued_socket_exception_expect_no_disconnect_on_update()
        {
            var disconnected = false;
            var client = new WebsocketClient(Substitute.For<ILogs>());
            client.Disconnected += () => disconnected = true;
            client.EnqueueWebsocketException(new WebSocketException("old socket failure"), GetGeneration(client));
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            _ = client.ConnectAsync(new Uri("ws://localhost:3031/ws"), cts.Token);
            client.Update();

            Assert.That(disconnected, Is.False,
                "ConnectAsync must drop socket exceptions queued by the previous socket.");
        }

        private static int GetGeneration(WebsocketClient client)
            => (int)typeof(WebsocketClient)
                .GetField("_socketGeneration", BindingFlags.Instance | BindingFlags.NonPublic)
                .GetValue(client);
    }
}
#endif
