#if STREAM_TESTS_ENABLED
using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using StreamVideo.Libs.Logs;
using StreamVideo.Libs.Websockets;
using StreamVideo.Tests.Shared;
using UnityEngine.TestTools;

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

        [UnityTest]
        public IEnumerator When_500_message_burst_arrives_expect_all_messages_drained_within_one_second()
            => When_500_message_burst_arrives_expect_all_messages_drained_within_one_second_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_multi_frame_message_arrives_expect_chunks_reassembled_into_single_message()
            => When_multi_frame_message_arrives_expect_chunks_reassembled_into_single_message_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_receive_queue_reaches_capacity_expect_backpressure_pauses_receive_until_dequeued()
            => When_receive_queue_reaches_capacity_expect_backpressure_pauses_receive_until_dequeued_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_server_sends_close_after_message_burst_expect_queued_messages_preserved_and_disconnected_fired()
            => When_server_sends_close_after_message_burst_expect_queued_messages_preserved_and_disconnected_fired_Async()
                .RunAsIEnumerator();

        private static async Task When_500_message_burst_arrives_expect_all_messages_drained_within_one_second_Async()
        {
            const int burstCount = 500;
            using var fakeSocket = new FakeWebSocket();
            for (var i = 0; i < burstCount; i++)
            {
                fakeSocket.EnqueueTextMessage($"event-{i}");
            }

            using var client = new WebsocketClient(
                Substitute.For<ILogs>(),
                (_, _) => Task.FromResult<WebSocket>(fakeSocket));

            var stopwatch = Stopwatch.StartNew();
            await client.ConnectAsync(new Uri("ws://localhost:3031/ws"), CancellationToken.None);

            var received = new List<string>(burstCount);
            var deadline = TimeSpan.FromSeconds(1);
            while (received.Count < burstCount && stopwatch.Elapsed < deadline)
            {
                while (client.TryDequeueMessage(out var msg))
                {
                    received.Add(Encoding.UTF8.GetString(msg));
                }

                if (received.Count < burstCount)
                {
                    await Task.Delay(5);
                }
            }

            stopwatch.Stop();

            Assert.That(received.Count, Is.EqualTo(burstCount),
                "All 500 inbound WebSocket messages in the burst must be received.");
            Assert.That(stopwatch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(1)),
                $"A 500-message burst must be drained within 1 second, but took {stopwatch.Elapsed.TotalMilliseconds:F1} ms.");
            Assert.That(client.ReceiveQueueCount, Is.EqualTo(0),
                "Inbound receive queue must be empty after draining the burst.");
            Assert.That(received[0], Is.EqualTo("event-0"),
                "First message in burst must match FIFO order.");
            Assert.That(received[burstCount - 1], Is.EqualTo($"event-{burstCount - 1}"),
                "Last message in burst must match FIFO order.");

            await client.DisconnectAsync(WebSocketCloseStatus.NormalClosure, "test complete");
        }

        private static async Task When_multi_frame_message_arrives_expect_chunks_reassembled_into_single_message_Async()
        {
            using var fakeSocket = new FakeWebSocket();
            var payload = new byte[10 * 1024];
            for (var i = 0; i < payload.Length; i++)
            {
                payload[i] = (byte)(i % 251);
            }

            fakeSocket.EnqueueFragmentedMessage(payload, WebSocketMessageType.Binary, maxChunkSize: 1500);

            using var client = new WebsocketClient(
                Substitute.For<ILogs>(),
                (_, _) => Task.FromResult<WebSocket>(fakeSocket));

            await client.ConnectAsync(new Uri("ws://localhost:3031/ws"), CancellationToken.None);

            await TestUtils.WaitUntilAsync(
                () => client.ReceiveQueueCount == 1,
                "Multi-frame message must be reassembled and enqueued as a single message.",
                timeoutMs: 1000);

            Assert.That(client.TryDequeueMessage(out var received), Is.True,
                "TryDequeueMessage must return true when the reassembled message is queued.");
            Assert.That(received, Is.EqualTo(payload),
                "Reassembled multi-frame message payload must match the original bytes.");

            await client.DisconnectAsync(WebSocketCloseStatus.NormalClosure, "test complete");
        }

        private static async Task When_receive_queue_reaches_capacity_expect_backpressure_pauses_receive_until_dequeued_Async()
        {
            const int maxQueueSize = 4;
            const int totalMessages = 10;
            using var fakeSocket = new FakeWebSocket();
            for (var i = 0; i < totalMessages; i++)
            {
                fakeSocket.EnqueueTextMessage($"msg-{i}");
            }

            using var client = new WebsocketClient(
                Substitute.For<ILogs>(),
                (_, _) => Task.FromResult<WebSocket>(fakeSocket),
                maxReceiveQueueSize: maxQueueSize);

            await client.ConnectAsync(new Uri("ws://localhost:3031/ws"), CancellationToken.None);

            await TestUtils.WaitUntilAsync(
                () => client.ReceiveQueueCount == maxQueueSize,
                "Receive queue must fill up to maxReceiveQueueSize.",
                timeoutMs: 1000);

            await Task.Delay(30);

            Assert.That(client.ReceiveQueueCount, Is.EqualTo(maxQueueSize),
                "Receive loop must apply back-pressure and not exceed maxReceiveQueueSize while consumer has not dequeued.");
            Assert.That(fakeSocket.ReceiveCallCount, Is.EqualTo(maxQueueSize),
                "FakeWebSocket.ReceiveAsync must not be called beyond maxReceiveQueueSize while queue is full.");

            var received = new List<string>(totalMessages);
            await TestUtils.WaitUntilAsync(
                () =>
                {
                    while (client.TryDequeueMessage(out var bytes))
                    {
                        received.Add(Encoding.UTF8.GetString(bytes));
                    }

                    return received.Count == totalMessages;
                },
                "Remaining messages must be drained promptly once TryDequeueMessage frees space in the queue.",
                timeoutMs: 1000);

            for (var i = 0; i < totalMessages; i++)
            {
                Assert.That(received[i], Is.EqualTo($"msg-{i}"),
                    $"Message at index {i} must be preserved in order across back-pressure pause/resume.");
            }

            await client.DisconnectAsync(WebSocketCloseStatus.NormalClosure, "test complete");
        }

        private static async Task When_server_sends_close_after_message_burst_expect_queued_messages_preserved_and_disconnected_fired_Async()
        {
            const int messageCount = 25;
            using var fakeSocket = new FakeWebSocket();
            for (var i = 0; i < messageCount; i++)
            {
                fakeSocket.EnqueueTextMessage($"before-close-{i}");
            }

            fakeSocket.EnqueueCloseFrame();

            var disconnected = false;
            using var client = new WebsocketClient(
                Substitute.For<ILogs>(),
                (_, _) => Task.FromResult<WebSocket>(fakeSocket));
            client.Disconnected += () => disconnected = true;

            await client.ConnectAsync(new Uri("ws://localhost:3031/ws"), CancellationToken.None);

            await TestUtils.WaitUntilAsync(
                () => disconnected,
                "Server-initiated Close frame must trigger Disconnected event.",
                timeoutMs: 1000);

            Assert.That(client.ReceiveQueueCount, Is.EqualTo(messageCount),
                "Messages received prior to a server-initiated Close frame must remain in ReceiveQueue until dequeued.");

            var drained = new List<string>(messageCount);
            while (client.TryDequeueMessage(out var msg))
            {
                drained.Add(Encoding.UTF8.GetString(msg));
            }

            Assert.That(drained.Count, Is.EqualTo(messageCount),
                "All messages received before the server Close frame must be retrievable via TryDequeueMessage.");
        }

        private static int GetGeneration(WebsocketClient client)
            => (int)typeof(WebsocketClient)
                .GetField("_socketGeneration", BindingFlags.Instance | BindingFlags.NonPublic)
                .GetValue(client);

        private sealed class FakeWebSocket : WebSocket
        {
            public int ReceiveCallCount => Volatile.Read(ref _receiveCallCount);

            public override WebSocketCloseStatus? CloseStatus => _closeStatus;
            public override string CloseStatusDescription => _closeStatusDescription;
            public override WebSocketState State => _state;
            public override string SubProtocol => null;

            public void EnqueueTextMessage(string text)
                => EnqueueFragmentedMessage(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, int.MaxValue);

            public void EnqueueFragmentedMessage(
                byte[] payload,
                WebSocketMessageType messageType,
                int maxChunkSize)
            {
                if (payload.Length == 0)
                {
                    _frames.Enqueue(new Frame(Array.Empty<byte>(), messageType, true));
                    _framesSignal.Release();
                    return;
                }

                var offset = 0;
                while (offset < payload.Length)
                {
                    var count = Math.Min(maxChunkSize, payload.Length - offset);
                    var chunk = new byte[count];
                    Buffer.BlockCopy(payload, offset, chunk, 0, count);
                    offset += count;
                    var endOfMessage = offset >= payload.Length;
                    _frames.Enqueue(new Frame(chunk, messageType, endOfMessage));
                    _framesSignal.Release();
                }
            }

            public void EnqueueCloseFrame()
            {
                _frames.Enqueue(new Frame(Array.Empty<byte>(), WebSocketMessageType.Close, true));
                _framesSignal.Release();
            }

            public override void Abort()
            {
                _state = WebSocketState.Aborted;
            }

            public override Task CloseAsync(
                WebSocketCloseStatus closeStatus,
                string statusDescription,
                CancellationToken cancellationToken)
            {
                _closeStatus = closeStatus;
                _closeStatusDescription = statusDescription;
                _state = WebSocketState.Closed;
                return Task.CompletedTask;
            }

            public override Task CloseOutputAsync(
                WebSocketCloseStatus closeStatus,
                string statusDescription,
                CancellationToken cancellationToken)
            {
                _closeStatus = closeStatus;
                _closeStatusDescription = statusDescription;
                _state = WebSocketState.CloseSent;
                return Task.CompletedTask;
            }

            public override void Dispose()
            {
                _state = WebSocketState.Closed;
            }

            public override async Task<WebSocketReceiveResult> ReceiveAsync(
                ArraySegment<byte> buffer,
                CancellationToken cancellationToken)
            {
                await _framesSignal.WaitAsync(cancellationToken).ConfigureAwait(false);
                Interlocked.Increment(ref _receiveCallCount);

                if (!_frames.TryDequeue(out var frame))
                {
                    throw new InvalidOperationException("Expected queued frame in FakeWebSocket.");
                }

                if (frame.MessageType == WebSocketMessageType.Close)
                {
                    _closeStatus = WebSocketCloseStatus.NormalClosure;
                    _closeStatusDescription = "Server closed";
                    _state = WebSocketState.CloseReceived;
                    return new WebSocketReceiveResult(
                        0,
                        WebSocketMessageType.Close,
                        true,
                        _closeStatus,
                        _closeStatusDescription);
                }

                Buffer.BlockCopy(frame.Data, 0, buffer.Array, buffer.Offset, frame.Data.Length);
                return new WebSocketReceiveResult(frame.Data.Length, frame.MessageType, frame.EndOfMessage);
            }

            public override Task SendAsync(
                ArraySegment<byte> buffer,
                WebSocketMessageType messageType,
                bool endOfMessage,
                CancellationToken cancellationToken)
                => Task.CompletedTask;

            private readonly struct Frame
            {
                public readonly byte[] Data;
                public readonly WebSocketMessageType MessageType;
                public readonly bool EndOfMessage;

                public Frame(byte[] data, WebSocketMessageType messageType, bool endOfMessage)
                {
                    Data = data;
                    MessageType = messageType;
                    EndOfMessage = endOfMessage;
                }
            }

            private readonly ConcurrentQueue<Frame> _frames = new ConcurrentQueue<Frame>();
            private readonly SemaphoreSlim _framesSignal = new SemaphoreSlim(0);
            private volatile WebSocketState _state = WebSocketState.Open;
            private WebSocketCloseStatus? _closeStatus;
            private string _closeStatusDescription;
            private int _receiveCallCount;
        }
    }
}
#endif
