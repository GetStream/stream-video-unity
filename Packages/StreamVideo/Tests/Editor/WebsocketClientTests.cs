#if STREAM_TESTS_ENABLED
using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Reflection;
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
    }
}
#endif
