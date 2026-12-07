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
    }
}
#endif
