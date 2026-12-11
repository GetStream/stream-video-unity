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
using Google.Protobuf;
using NSubstitute;
using NUnit.Framework;
using StreamVideo.Core;
using StreamVideo.Core.Auth;
using StreamVideo.Core.InternalDTO.Events;
using StreamVideo.Core.InternalDTO.Models;
using StreamVideo.Core.InternalDTO.Responses;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Core.LowLevelClient.WebSockets;
using StreamVideo.Core.Models;
using StreamVideo.Core.Web;
using StreamVideo.Libs.AppInfo;
using StreamVideo.Libs.Logs;
using StreamVideo.Libs.Serialization;
using StreamVideo.Libs.Time;
using StreamVideo.Libs.Websockets;
using StreamVideo.Tests.Shared;
using StreamVideo.v1.Sfu.Events;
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
        public IEnumerator When_server_sends_close_after_message_burst_expect_disconnected_only_after_queued_messages_dequeued()
            => When_server_sends_close_after_message_burst_expect_disconnected_only_after_queued_messages_dequeued_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_server_close_races_user_disconnect_expect_disconnected_raised_once()
            => When_server_close_races_user_disconnect_expect_disconnected_raised_once_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_disconnect_runs_during_handshake_expect_connect_canceled_and_socket_disposed()
            => When_disconnect_runs_during_handshake_expect_connect_canceled_and_socket_disposed_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_superseded_handshake_completes_after_newer_connect_expect_newer_socket_kept()
            => When_superseded_handshake_completes_after_newer_connect_expect_newer_socket_kept_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_superseded_handshake_fails_during_newer_handshake_expect_newer_connect_unaffected()
            => When_superseded_handshake_fails_during_newer_handshake_expect_newer_connect_unaffected_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_superseded_handshake_fails_after_newer_connect_expect_newer_socket_kept()
            => When_superseded_handshake_fails_after_newer_connect_expect_newer_socket_kept_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_receive_fails_with_non_websocket_exception_expect_disconnect_on_update()
            => When_receive_fails_with_non_websocket_exception_expect_disconnect_on_update_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_sfu_server_closes_right_after_join_response_expect_join_completes_before_disconnect()
            => When_sfu_server_closes_right_after_join_response_expect_join_completes_before_disconnect_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_coordinator_server_closes_right_after_connection_ok_expect_connect_completes_before_disconnect()
            => When_coordinator_server_closes_right_after_connection_ok_expect_connect_completes_before_disconnect_Async()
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

        private static async Task When_server_sends_close_after_message_burst_expect_disconnected_only_after_queued_messages_dequeued_Async()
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
            await WaitForServerCloseAsync(client);

            client.Update();

            Assert.That(disconnected, Is.False,
                "Disconnected must not be raised while messages received before the server Close frame are still queued.");
            Assert.That(client.ReceiveQueueCount, Is.EqualTo(messageCount),
                "Messages received prior to a server-initiated Close frame must remain in ReceiveQueue until dequeued.");

            var drained = new List<string>(messageCount);
            while (client.TryDequeueMessage(out var msg))
            {
                drained.Add(Encoding.UTF8.GetString(msg));
            }

            Assert.That(drained.Count, Is.EqualTo(messageCount),
                "All messages received before the server Close frame must be retrievable via TryDequeueMessage.");

            client.Update();

            Assert.That(disconnected, Is.True,
                "Disconnected must be raised on the first Update after the pre-close messages are dequeued.");
        }

        private static async Task When_server_close_races_user_disconnect_expect_disconnected_raised_once_Async()
        {
            using var fakeSocket = new FakeWebSocket();
            var disconnectedCount = 0;
            using var client = new WebsocketClient(
                Substitute.For<ILogs>(),
                (_, _) => Task.FromResult<WebSocket>(fakeSocket));
            client.Disconnected += () => disconnectedCount++;

            await client.ConnectAsync(new Uri("ws://localhost:3031/ws"), CancellationToken.None);

            fakeSocket.BlockDispose();
            try
            {
                fakeSocket.EnqueueCloseFrame();
                await TestUtils.WaitUntilAsync(
                    () => fakeSocket.IsDisposed,
                    "The server close must start releasing the socket.",
                    timeoutMs: 1000);

                await client.DisconnectAsync(WebSocketCloseStatus.NormalClosure, "user left");

                Assert.That(disconnectedCount, Is.EqualTo(1),
                    "DisconnectAsync must raise Disconnected while the server close is still releasing the socket.");
            }
            finally
            {
                fakeSocket.ReleaseDispose();
            }

            await TestUtils.WaitUntilAsync(
                () => fakeSocket.HasDisposeReturned,
                "The server close must finish releasing the socket.",
                timeoutMs: 1000);
            await Task.Delay(50);
            client.Update();

            Assert.That(disconnectedCount, Is.EqualTo(1),
                "A server close that raced a user disconnect must not raise Disconnected a second time.");
        }

        private static async Task When_disconnect_runs_during_handshake_expect_connect_canceled_and_socket_disposed_Async()
        {
            using var fakeSocket = new FakeWebSocket();
            var handshake = new TaskCompletionSource<WebSocket>();
            var connected = false;
            using var client = new WebsocketClient(
                Substitute.For<ILogs>(),
                (_, _) => handshake.Task);
            client.Connected += () => connected = true;

            var connectTask = client.ConnectAsync(new Uri("ws://localhost:3031/ws"), CancellationToken.None);
            await client.DisconnectAsync(WebSocketCloseStatus.NormalClosure, "user left");
            handshake.SetResult(fakeSocket);
            await WaitForCompletionAsync(connectTask);

            Assert.That(connectTask.IsCanceled, Is.True,
                "A connect whose handshake finishes after DisconnectAsync must end as canceled.");
            Assert.That(connected, Is.False,
                "Connected must not be raised for a socket that was disconnected during the handshake.");
            Assert.That(client.State, Is.EqualTo(WebSocketState.None),
                "The socket from a disconnected handshake must not become the current socket.");
            Assert.That(fakeSocket.IsDisposed, Is.True,
                "The socket from a disconnected handshake must be disposed.");
        }

        private static async Task When_superseded_handshake_completes_after_newer_connect_expect_newer_socket_kept_and_stale_socket_disposed_Async()
        {
            using var staleSocket = new FakeWebSocket();
            using var currentSocket = new FakeWebSocket();
            var staleHandshake = new TaskCompletionSource<WebSocket>();
            var handshakes = new Queue<Task<WebSocket>>(new[]
            {
                staleHandshake.Task, Task.FromResult<WebSocket>(currentSocket)
            });
            var connectedCount = 0;
            using var client = new WebsocketClient(
                Substitute.For<ILogs>(),
                (_, _) => handshakes.Dequeue());
            client.Connected += () => connectedCount++;

            var staleConnectTask = client.ConnectAsync(new Uri("ws://localhost:3031/ws"), CancellationToken.None);
            await client.ConnectAsync(new Uri("ws://localhost:3031/ws"), CancellationToken.None);
            staleHandshake.SetResult(staleSocket);
            await WaitForCompletionAsync(staleConnectTask);

            Assert.That(staleConnectTask.IsCanceled, Is.True,
                "A connect whose handshake finishes after a newer connect must end as canceled.");
            Assert.That(connectedCount, Is.EqualTo(1),
                "Connected must be raised only for the newer connect.");
            Assert.That(client.State, Is.EqualTo(WebSocketState.Open),
                "The newer socket must stay the current socket after the superseded handshake finishes.");
            Assert.That(currentSocket.IsDisposed, Is.False,
                "The superseded connect must not dispose the newer socket.");
            Assert.That(staleSocket.IsDisposed, Is.True,
                "The socket from a superseded handshake must be disposed.");
        }

        private static async Task When_superseded_handshake_fails_after_newer_connect_expect_newer_socket_kept_and_no_connection_failed_Async()
        {
            using var currentSocket = new FakeWebSocket();
            var staleHandshake = new TaskCompletionSource<WebSocket>();
            var handshakes = new Queue<Task<WebSocket>>(new[]
            {
                staleHandshake.Task, Task.FromResult<WebSocket>(currentSocket)
            });
            var connectionFailed = false;
            using var client = new WebsocketClient(
                Substitute.For<ILogs>(),
                (_, _) => handshakes.Dequeue());
            client.ConnectionFailed += () => connectionFailed = true;

            var staleConnectTask = client.ConnectAsync(new Uri("ws://localhost:3031/ws"), CancellationToken.None);
            await client.ConnectAsync(new Uri("ws://localhost:3031/ws"), CancellationToken.None);
            staleHandshake.SetException(new WebSocketException("Simulated stale handshake failure"));
            await WaitForCompletionAsync(staleConnectTask);

            Assert.That(staleConnectTask.IsFaulted, Is.True,
                "A superseded connect whose handshake fails must still surface its exception.");
            Assert.That(connectionFailed, Is.False,
                "ConnectionFailed must not be raised for a superseded connect.");
            Assert.That(client.State, Is.EqualTo(WebSocketState.Open),
                "The newer socket must stay the current socket after the superseded handshake fails.");
            Assert.That(currentSocket.IsDisposed, Is.False,
                "The superseded connect must not dispose the newer socket.");
        }

        private static async Task When_superseded_handshake_completes_after_newer_connect_expect_newer_socket_kept_Async()
        {
            using var staleSocket = new FakeWebSocket();
            using var liveSocket = new FakeWebSocket();
            var staleHandshake = new TaskCompletionSource<WebSocket>();
            var handshakes = new Queue<Task<WebSocket>>(new[]
            {
                staleHandshake.Task, Task.FromResult<WebSocket>(liveSocket)
            });
            using var client = new WebsocketClient(Substitute.For<ILogs>(), (_, _) => handshakes.Dequeue());

            var staleConnect = client.ConnectAsync(new Uri("ws://localhost:3031/ws"), CancellationToken.None);
            await client.DisconnectAsync(WebSocketCloseStatus.NormalClosure, "reconnect");
            await client.ConnectAsync(new Uri("ws://localhost:3031/ws"), CancellationToken.None);

            staleHandshake.SetResult(staleSocket);
            await WaitForCompletionAsync(staleConnect);

            Assert.That(staleConnect.IsCanceled, Is.True,
                "A connect superseded during its handshake must end as canceled.");
            Assert.That(client.State, Is.EqualTo(WebSocketState.Open),
                "A superseded handshake must not replace the newer connection's socket.");
            Assert.That(liveSocket.IsDisposed, Is.False,
                "A superseded handshake must not dispose the newer connection's socket.");
            Assert.That(staleSocket.IsDisposed, Is.True,
                "A superseded handshake must dispose its own socket.");

            await client.DisconnectAsync(WebSocketCloseStatus.NormalClosure, "test complete");

            Assert.That(liveSocket.IsDisposed, Is.True,
                "DisconnectAsync must still be able to close the newer connection's socket.");
        }

        private static async Task When_superseded_handshake_fails_during_newer_handshake_expect_newer_connect_unaffected_Async()
        {
            using var liveSocket = new FakeWebSocket();
            var staleHandshake = new TaskCompletionSource<WebSocket>();
            var liveHandshake = new TaskCompletionSource<WebSocket>();
            var handshakes = new Queue<Task<WebSocket>>(new[] { staleHandshake.Task, liveHandshake.Task });
            var handshakeTokens = new List<CancellationToken>();
            var connectionFailed = false;
            var connected = false;
            using var client = new WebsocketClient(
                Substitute.For<ILogs>(),
                (_, token) =>
                {
                    handshakeTokens.Add(token);
                    return handshakes.Dequeue();
                });
            client.ConnectionFailed += () => connectionFailed = true;
            client.Connected += () => connected = true;

            var staleConnect = client.ConnectAsync(new Uri("ws://localhost:3031/ws"), CancellationToken.None);
            await client.DisconnectAsync(WebSocketCloseStatus.NormalClosure, "reconnect");
            var liveConnect = client.ConnectAsync(new Uri("ws://localhost:3031/ws"), CancellationToken.None);
            await TestUtils.WaitUntilAsync(
                () => handshakeTokens.Count == 2,
                "The newer connect must start its handshake.",
                timeoutMs: 1000);

            staleHandshake.SetException(new WebSocketException("stale handshake failed"));
            await WaitForCompletionAsync(staleConnect);

            Assert.That(staleConnect.IsFaulted, Is.True,
                "The superseded connect must still surface its own handshake failure to its caller.");
            Assert.That(connectionFailed, Is.False,
                "A superseded handshake failure must not raise ConnectionFailed for the newer connection.");
            Assert.That(handshakeTokens[1].IsCancellationRequested, Is.False,
                "A superseded handshake failure must not cancel the newer connection's handshake.");

            liveHandshake.SetResult(liveSocket);
            await WaitForCompletionAsync(liveConnect);

            Assert.That(liveConnect.Status, Is.EqualTo(TaskStatus.RanToCompletion),
                "The newer connect must complete after a superseded handshake fails.");
            Assert.That(connected, Is.True,
                "The newer connect must raise Connected.");
            Assert.That(client.State, Is.EqualTo(WebSocketState.Open),
                "The newer connection's socket must be the current socket.");

            await client.DisconnectAsync(WebSocketCloseStatus.NormalClosure, "test complete");
        }

        private static async Task When_superseded_handshake_fails_after_newer_connect_expect_newer_socket_kept_Async()
        {
            using var liveSocket = new FakeWebSocket();
            var staleHandshake = new TaskCompletionSource<WebSocket>();
            var handshakes = new Queue<Task<WebSocket>>(new[]
            {
                staleHandshake.Task, Task.FromResult<WebSocket>(liveSocket)
            });
            var connectionFailed = false;
            using var client = new WebsocketClient(Substitute.For<ILogs>(), (_, _) => handshakes.Dequeue());
            client.ConnectionFailed += () => connectionFailed = true;

            var staleConnect = client.ConnectAsync(new Uri("ws://localhost:3031/ws"), CancellationToken.None);
            await client.DisconnectAsync(WebSocketCloseStatus.NormalClosure, "reconnect");
            await client.ConnectAsync(new Uri("ws://localhost:3031/ws"), CancellationToken.None);

            staleHandshake.SetException(new WebSocketException("stale handshake failed"));
            await WaitForCompletionAsync(staleConnect);

            Assert.That(connectionFailed, Is.False,
                "A superseded handshake failure must not raise ConnectionFailed for the live connection.");
            Assert.That(client.State, Is.EqualTo(WebSocketState.Open),
                "A superseded handshake failure must not clear the live connection's socket.");
            Assert.That(liveSocket.IsDisposed, Is.False,
                "A superseded handshake failure must not dispose the live connection's socket.");

            await client.DisconnectAsync(WebSocketCloseStatus.NormalClosure, "test complete");
        }

        private static async Task When_receive_fails_with_non_websocket_exception_expect_disconnect_on_update_Async()
        {
            using var fakeSocket = new FakeWebSocket();
            fakeSocket.EnqueueTextMessage("before-failure");
            fakeSocket.EnqueueReceiveFailure(new InvalidOperationException("Simulated receive failure"));

            var disconnected = false;
            using var client = new WebsocketClient(
                Substitute.For<ILogs>(),
                (_, _) => Task.FromResult<WebSocket>(fakeSocket));
            client.Disconnected += () => disconnected = true;

            await client.ConnectAsync(new Uri("ws://localhost:3031/ws"), CancellationToken.None);

            await TestUtils.WaitUntilAsync(
                () =>
                {
                    client.Update();
                    return disconnected;
                },
                "A receive failure that is not a WebSocketException must disconnect the socket instead of silently stopping the reader.",
                timeoutMs: 1000);
        }

        private static async Task When_sfu_server_closes_right_after_join_response_expect_join_completes_before_disconnect_Async()
        {
            using var fakeSocket = new FakeWebSocket();
            fakeSocket.EnqueueBinaryMessage(new SfuEvent { JoinResponse = new JoinResponse() }.ToByteArray());
            fakeSocket.EnqueueCloseFrame();

            var client = new WebsocketClient(
                Substitute.For<ILogs>(),
                (_, _) => Task.FromResult<WebSocket>(fakeSocket));

            var uris = Substitute.For<IRequestUriFactory>();
            uris.CreateSfuConnectionUri(Arg.Any<string>()).Returns(new Uri("wss://sfu.example/ws"));

            var application = Substitute.For<IApplicationInfo>();
            application.OperatingSystemFamily.Returns("macOS");
            application.OperatingSystem.Returns("14");
            application.CpuArchitecture.Returns("arm64");
            application.DeviceName.Returns("test");
            application.DeviceModel.Returns("test");

            var sfu = new SfuWebSocket(
                client,
                Substitute.For<IReconnectScheduler>(),
                Substitute.For<IAuthProvider>(),
                uris,
                Substitute.For<ISerializer>(),
                Substitute.For<ITimeService>(),
                Substitute.For<ILogs>(),
                application,
                new Version(1, 0, 0));
            sfu.InitNewSession("session-1", "https://sfu.example/twirp", "token", "subscriber-sdp", "publisher-sdp");

            var states = new List<ConnectionState>();
            sfu.ConnectionStateChanged += (_, current) => states.Add(current);

            try
            {
                var connectTask = sfu.ConnectAsync(default, CancellationToken.None);
                await WaitForServerCloseAsync(client);

                sfu.Update();
                await WaitForCompletionAsync(connectTask);

                Assert.That(connectTask.Status, Is.EqualTo(TaskStatus.RanToCompletion),
                    "A JoinResponse received before the server Close frame must complete the join, not cancel it.");
                Assert.That(connectTask.Result, Is.Not.Null,
                    "The completed join must return the JoinResponse.");
                Assert.That(sfu.ConnectionState, Is.EqualTo(ConnectionState.Connected),
                    "The JoinResponse must be processed while the socket close is still pending.");

                sfu.Update();

                Assert.That(sfu.ConnectionState, Is.EqualTo(ConnectionState.Disconnected),
                    "The server close must be applied on the Update after the JoinResponse, not dropped.");
                Assert.That(states, Is.EqualTo(new[]
                    {
                        ConnectionState.Connecting, ConnectionState.Connected, ConnectionState.Disconnected
                    }),
                    "The SFU socket must connect before it is disconnected, never disconnect and then report Connected.");
            }
            finally
            {
                sfu.Dispose();
            }
        }

        private static async Task When_coordinator_server_closes_right_after_connection_ok_expect_connect_completes_before_disconnect_Async()
        {
            using var fakeSocket = new FakeWebSocket();
            fakeSocket.EnqueueTextMessage("{\"type\":\"connection.ok\"}");
            fakeSocket.EnqueueCloseFrame();

            var client = new WebsocketClient(
                Substitute.For<ILogs>(),
                (_, _) => Task.FromResult<WebSocket>(fakeSocket));

            var uris = Substitute.For<IRequestUriFactory>();
            uris.CreateCoordinatorConnectionUri().Returns(new Uri("wss://coordinator.example/ws"));

            var serializer = Substitute.For<ISerializer>();
            serializer.Serialize(Arg.Any<object>()).Returns("{}");
            serializer.TryPeekValue(Arg.Any<string>(), "error", out Arg.Any<APIErrorInternalDTO>())
                .Returns(false);
            serializer.TryPeekValue(Arg.Any<string>(), "type", out Arg.Any<string>())
                .Returns(call =>
                {
                    call[2] = CoordinatorEventType.ConnectionOk;
                    return true;
                });
            serializer.Deserialize<ConnectedEventInternalDTO>(Arg.Any<string>())
                .Returns(_ => new ConnectedEventInternalDTO
                {
                    ConnectionId = "conn-1",
                    Me = new OwnUserResponseInternalDTO { Id = "user-1" }
                });

            var coordinator = new CoordinatorWebSocket(
                client,
                Substitute.For<IReconnectScheduler>(),
                Substitute.For<IAuthProvider>(),
                uris,
                serializer,
                Substitute.For<ITimeService>(),
                Substitute.For<ILogs>());

            var states = new List<ConnectionState>();
            coordinator.ConnectionStateChanged += (_, current) => states.Add(current);

            try
            {
                var connectTask = coordinator.ConnectAsync(default, CancellationToken.None);
                await WaitForServerCloseAsync(client);

                coordinator.Update();
                await WaitForCompletionAsync(connectTask);

                Assert.That(connectTask.Status, Is.EqualTo(TaskStatus.RanToCompletion),
                    "A connection.ok received before the server Close frame must complete the connect, not cancel it.");
                Assert.That(coordinator.ConnectionState, Is.EqualTo(ConnectionState.Connected),
                    "The connection.ok must be processed while the socket close is still pending.");
                Assert.That(coordinator.ConnectionId, Is.EqualTo("conn-1"),
                    "The connection.ok received before the server Close frame must be applied.");

                coordinator.Update();

                Assert.That(coordinator.ConnectionState, Is.EqualTo(ConnectionState.Disconnected),
                    "The server close must be applied on the Update after connection.ok, not dropped.");
                Assert.That(states, Is.EqualTo(new[]
                    {
                        ConnectionState.Connecting, ConnectionState.Connected, ConnectionState.Disconnected
                    }),
                    "The coordinator must connect before it is disconnected, never disconnect and then report Connected.");
            }
            finally
            {
                coordinator.Dispose();
            }
        }

        private static Task WaitForServerCloseAsync(WebsocketClient client)
        {
            var field = typeof(WebsocketClient)
                .GetField("_serverCloseGeneration", BindingFlags.Instance | BindingFlags.NonPublic);
            return TestUtils.WaitUntilAsync(
                () => (int)field.GetValue(client) == GetGeneration(client),
                "The receive loop must read the server Close frame and close the socket.",
                timeoutMs: 1000);
        }

        private static Task WaitForCompletionAsync(Task task)
            => TestUtils.WaitUntilAsync(() => task.IsCompleted, "The connect task must finish.", timeoutMs: 1000);

        private static int GetGeneration(WebsocketClient client)
            => (int)typeof(WebsocketClient)
                .GetField("_socketGeneration", BindingFlags.Instance | BindingFlags.NonPublic)
                .GetValue(client);

        private sealed class FakeWebSocket : WebSocket
        {
            public int ReceiveCallCount => Volatile.Read(ref _receiveCallCount);
            public bool IsDisposed => _isDisposed;
            public bool HasDisposeReturned => _hasDisposeReturned;

            public override WebSocketCloseStatus? CloseStatus => _closeStatus;
            public override string CloseStatusDescription => _closeStatusDescription;
            public override WebSocketState State => _state;
            public override string SubProtocol => null;

            public void EnqueueTextMessage(string text)
                => EnqueueFragmentedMessage(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, int.MaxValue);

            public void EnqueueBinaryMessage(byte[] payload)
                => EnqueueFragmentedMessage(payload, WebSocketMessageType.Binary, int.MaxValue);

            public void EnqueueReceiveFailure(Exception exception)
            {
                _frames.Enqueue(new Frame(exception));
                _framesSignal.Release();
            }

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

            public void BlockDispose() => _disposeGate.Reset();

            public void ReleaseDispose() => _disposeGate.Set();

            public override void Dispose()
            {
                _state = WebSocketState.Closed;
                _isDisposed = true;
                _disposeGate.Wait();
                _hasDisposeReturned = true;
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

                if (frame.Failure != null)
                {
                    throw frame.Failure;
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
                public readonly Exception Failure;

                public Frame(byte[] data, WebSocketMessageType messageType, bool endOfMessage)
                {
                    Data = data;
                    MessageType = messageType;
                    EndOfMessage = endOfMessage;
                    Failure = null;
                }

                public Frame(Exception failure)
                {
                    Data = null;
                    MessageType = default;
                    EndOfMessage = true;
                    Failure = failure;
                }
            }

            private readonly ConcurrentQueue<Frame> _frames = new ConcurrentQueue<Frame>();
            private readonly SemaphoreSlim _framesSignal = new SemaphoreSlim(0);
            private readonly ManualResetEventSlim _disposeGate = new ManualResetEventSlim(true);
            private volatile WebSocketState _state = WebSocketState.Open;
            private volatile bool _isDisposed;
            private volatile bool _hasDisposeReturned;
            private WebSocketCloseStatus? _closeStatus;
            private string _closeStatusDescription;
            private int _receiveCallCount;
        }
    }
}
#endif
