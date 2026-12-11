#if STREAM_TESTS_ENABLED
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using StreamVideo.Core;
using StreamVideo.Core.Auth;
using StreamVideo.Core.Configs;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Core.LowLevelClient.WebSockets;
using StreamVideo.Core.State;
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
using StreamVideo.Libs.VideoClientInstanceRunner;
using StreamVideo.Libs.Websockets;
using StreamVideo.Tests.Shared;
using StreamVideo.v1.Sfu.Events;
using UnityEngine.TestTools;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for <see cref="StreamVideoClient"/> teardown through
    /// <see cref="IStreamVideoClientEventsListener.Destroy"/>.
    /// </summary>
    internal sealed class StreamVideoClientDestroyTests
    {
        [SetUp]
        public void SetUp()
        {
            _logs = new RecordingLogs();
            _coordinatorMessages = new Queue<byte[]>();
            _disconnect = () => Task.CompletedTask;
            _hangCancel = new CancellationTokenSource();
        }

        [TearDown]
        public void TearDown()
        {
            _hangCancel?.Cancel();
            _hangCancel?.Dispose();
            _hangCancel = null;

            _client?.Dispose();
            _client = null;
        }

        [Test]
        public void When_sfu_is_connected_expect_leave_request_before_dispose_on_calling_thread()
        {
            var callingThread = Thread.CurrentThread.ManagedThreadId;
            var events = new List<string>();
            var session = CreateClientWithConnectedSfu(events);

            var listener = (IStreamVideoClientEventsListener)_client;
            var disposeThread = 0;
            listener.Destroyed += () =>
            {
                disposeThread = Thread.CurrentThread.ManagedThreadId;
                events.Add("disposed");
            };

            var stopwatch = Stopwatch.StartNew();
            listener.Destroy();
            stopwatch.Stop();

            Assert.That(events, Is.EqualTo(new[] { "leave:session-1:Clearing current session", "disposed" }),
                "Destroy must hand LeaveCallRequest with the SFU session id to the socket before it disposes the client.");
            Assert.That(disposeThread, Is.EqualTo(callingThread),
                "Dispose must run on the thread that called Destroy.");
            Assert.That(session.CallState, Is.EqualTo(CallingState.Left),
                "Stop must finish and reach Left before Destroy returns.");
            Assert.That(stopwatch.ElapsedMilliseconds, Is.LessThan(1000),
                "A connected SFU leave must finish inside Destroy's one second budget.");
        }

        [Test]
        public void When_call_is_joined_expect_leave_request_before_dispose_and_call_left()
        {
            var callingThread = Thread.CurrentThread.ManagedThreadId;
            var events = new List<string>();
            var session = CreateClientWithConnectedSfu(events);
            session.ActiveCall = new StreamCall("default:call-1",
                Substitute.For<ICacheRepository<StreamCall>>(),
                Substitute.For<IStatefulModelContext>());
            session.CallState = CallingState.Joined;

            var listener = (IStreamVideoClientEventsListener)_client;
            var disposeThread = 0;
            listener.Destroyed += () =>
            {
                disposeThread = Thread.CurrentThread.ManagedThreadId;
                events.Add("disposed");
            };

            var stopwatch = Stopwatch.StartNew();
            listener.Destroy();
            stopwatch.Stop();

            Assert.That(events, Is.EqualTo(new[] { "leave:session-1:Clearing current session", "disposed" }),
                "Destroy of a joined call must hand LeaveCallRequest to the SFU socket before it disposes the client.");
            Assert.That(disposeThread, Is.EqualTo(callingThread),
                "Dispose must run on the thread that called Destroy.");
            Assert.That(session.CallState, Is.EqualTo(CallingState.Left),
                "Stop of a joined call must reach Left before Destroy returns.");
            Assert.That(session.ActiveCall, Is.Null,
                "Stop of a joined call must clear the active call before Destroy returns.");
            Assert.That(_logs.Warnings.Any(warning => warning.Contains("timed out")), Is.False,
                "A joined call stop that finishes must not be logged as a Destroy timeout.");
            Assert.That(stopwatch.ElapsedMilliseconds, Is.LessThan(1000),
                "A joined call leave must finish inside Destroy's one second budget.");
        }

        [UnityTest]
        public IEnumerator When_queued_callback_throws_expect_destroy_completes_and_logs()
            => When_queued_callback_throws_expect_destroy_completes_and_logs_Async().RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_disconnect_keeps_yielding_expect_destroy_returns_within_one_second()
            => When_disconnect_keeps_yielding_expect_destroy_returns_within_one_second_Async().RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_disconnect_resumes_after_timeout_expect_continuation_runs_on_original_context()
            => When_disconnect_resumes_after_timeout_expect_continuation_runs_on_original_context_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_coordinator_disconnect_yields_expect_resume_and_dispose_on_calling_thread()
            => When_coordinator_disconnect_yields_expect_resume_and_dispose_on_calling_thread_Async().RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_coordinator_disconnect_throws_expect_client_still_disposed()
            => When_coordinator_disconnect_throws_expect_client_still_disposed_Async().RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_coordinator_disconnect_hangs_expect_destroy_returns_within_one_second_and_disposes()
            => When_coordinator_disconnect_hangs_expect_destroy_returns_within_one_second_and_disposes_Async()
                .RunAsIEnumerator();

        [Test]
        public void When_destroy_called_twice_expect_single_dispose()
        {
            _client = CreateClient();
            var listener = (IStreamVideoClientEventsListener)_client;
            var disposed = 0;
            listener.Destroyed += () => disposed++;

            listener.Destroy();
            listener.Destroy();
            _client.Dispose();

            Assert.That(disposed, Is.EqualTo(1),
                "A second Destroy, and Dispose after Destroy, must not dispose the client again.");
        }

        private async Task When_coordinator_disconnect_yields_expect_resume_and_dispose_on_calling_thread_Async()
        {
            var callingThread = Thread.CurrentThread.ManagedThreadId;
            var events = new List<string>();
            _disconnect = async () =>
            {
                events.Add("disconnect-start");
                await Task.Yield();
                events.Add("disconnect-resume:" + Thread.CurrentThread.ManagedThreadId);
            };

            _client = CreateClient();
            await ConnectCoordinatorAsync();

            var listener = (IStreamVideoClientEventsListener)_client;
            listener.Destroyed += () => events.Add("disposed:" + Thread.CurrentThread.ManagedThreadId);

            var stopwatch = Stopwatch.StartNew();
            listener.Destroy();
            stopwatch.Stop();

            Assert.That(events, Is.EqualTo(new[]
                {
                    "disconnect-start",
                    "disconnect-resume:" + callingThread,
                    "disposed:" + callingThread
                }),
                "A yielded coordinator disconnect must resume on the Destroy thread before dispose.");
            Assert.That(stopwatch.ElapsedMilliseconds, Is.LessThan(1000),
                "A disconnect that only yields must not consume Destroy's timeout.");
            Assert.That(_logs.Warnings.Any(warning => warning.Contains("timed out")), Is.False,
                "A finished disconnect must not be logged as a Destroy timeout.");
        }

        private async Task When_coordinator_disconnect_throws_expect_client_still_disposed_Async()
        {
            _disconnect = () => Task.FromException(new InvalidOperationException("coordinator disconnect failed"));
            _client = CreateClient();
            await ConnectCoordinatorAsync();

            var listener = (IStreamVideoClientEventsListener)_client;
            var disposed = 0;
            listener.Destroyed += () => disposed++;

            listener.Destroy();

            Assert.That(disposed, Is.EqualTo(1),
                "Destroy must dispose the client when coordinator disconnect faults.");
            Assert.That(_logs.Exceptions.Any(exception => exception.ToString().Contains("coordinator disconnect failed")),
                Is.True,
                "Destroy must log the coordinator disconnect failure.");
        }

        private async Task When_coordinator_disconnect_hangs_expect_destroy_returns_within_one_second_and_disposes_Async()
        {
            _disconnect = () =>
            {
                var delay = Task.Delay(TimeSpan.FromSeconds(30), _hangCancel.Token);
                delay.ContinueWith(
                    task => task.Exception?.Handle(_ => true),
                    TaskContinuationOptions.OnlyOnFaulted);
                return delay;
            };

            _client = CreateClient();
            await ConnectCoordinatorAsync();

            var listener = (IStreamVideoClientEventsListener)_client;
            var disposed = 0;
            listener.Destroyed += () => disposed++;

            var stopwatch = Stopwatch.StartNew();
            listener.Destroy();
            stopwatch.Stop();

            Assert.That(stopwatch.ElapsedMilliseconds, Is.GreaterThanOrEqualTo(900),
                "Destroy must wait for a hanging coordinator disconnect instead of returning immediately.");
            Assert.That(stopwatch.ElapsedMilliseconds, Is.LessThan(2000),
                "Destroy must give up within about one second instead of waiting out the 30 second hang.");
            Assert.That(disposed, Is.EqualTo(1),
                "Destroy must dispose the client after the disconnect timeout.");
            Assert.That(_logs.Warnings.Any(warning => warning.Contains("timed out")), Is.True,
                "Destroy must log that disconnect timed out.");
        }

        private async Task When_queued_callback_throws_expect_destroy_completes_and_logs_Async()
        {
            _disconnect = async () =>
            {
                SynchronizationContext.Current.Post(
                    _ => throw new InvalidOperationException("queued callback failed"), null);
                await Task.Yield();
            };

            _client = CreateClient();
            await ConnectCoordinatorAsync();

            var listener = (IStreamVideoClientEventsListener)_client;
            var disposed = 0;
            listener.Destroyed += () => disposed++;

            Assert.DoesNotThrow(() => listener.Destroy(),
                "A throwing callback queued during Destroy must not escape Destroy.");
            Assert.That(disposed, Is.EqualTo(1),
                "Destroy must dispose the client when a queued callback throws.");
            Assert.That(_logs.Exceptions.Any(exception => exception.Message == "queued callback failed"), Is.True,
                "Destroy must log the exception thrown by a queued callback.");
            Assert.That(_logs.Warnings.Any(warning => warning.Contains("timed out")), Is.False,
                "Work queued after the throwing callback must still run so disconnect finishes in time.");
        }

        private async Task When_disconnect_keeps_yielding_expect_destroy_returns_within_one_second_Async()
        {
            var keepYielding = true;
            _disconnect = async () =>
            {
                while (keepYielding)
                {
                    await Task.Yield();
                }
            };

            _client = CreateClient();
            await ConnectCoordinatorAsync();

            var listener = (IStreamVideoClientEventsListener)_client;
            var disposed = 0;
            listener.Destroyed += () => disposed++;

            var stopwatch = Stopwatch.StartNew();
            listener.Destroy();
            stopwatch.Stop();
            keepYielding = false;

            Assert.That(stopwatch.ElapsedMilliseconds, Is.LessThan(2000),
                "A disconnect that keeps re-posting itself must not keep Destroy past its timeout.");
            Assert.That(disposed, Is.EqualTo(1),
                "Destroy must dispose the client after the disconnect timeout.");
            Assert.That(_logs.Warnings.Any(warning => warning.Contains("timed out")), Is.True,
                "Destroy must log that disconnect timed out.");
        }

        private async Task When_disconnect_resumes_after_timeout_expect_continuation_runs_on_original_context_Async()
        {
            var mainThread = Thread.CurrentThread.ManagedThreadId;
            var originalContext = SynchronizationContext.Current;
            var release = new TaskCompletionSource<bool>();
            var resumedThread = 0;
            _disconnect = async () =>
            {
                await release.Task;
                resumedThread = Thread.CurrentThread.ManagedThreadId;
            };

            _client = CreateClient();
            await ConnectCoordinatorAsync();

            var listener = (IStreamVideoClientEventsListener)_client;
            var disposed = 0;
            listener.Destroyed += () => disposed++;

            listener.Destroy();

            Assert.That(SynchronizationContext.Current, Is.SameAs(originalContext),
                "Destroy must restore the synchronization context that was current before it ran.");
            Assert.That(disposed, Is.EqualTo(1),
                "Destroy must dispose the client after the disconnect timeout.");
            Assert.That(resumedThread, Is.EqualTo(0),
                "The disconnect must still be pending when Destroy returns.");

            await Task.Run(() => release.SetResult(true));

            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (resumedThread == 0 && DateTime.UtcNow < deadline)
            {
                await Task.Yield();
            }

            Assert.That(originalContext, Is.Not.Null,
                "Unity tests must run with a main-thread synchronization context.");
            Assert.That(resumedThread, Is.EqualTo(mainThread),
                "A continuation that resumes after Destroy must run on the original context instead of being dropped.");
        }

        private RtcSession CreateClientWithConnectedSfu(List<string> events)
        {
            var sfuWebSocket = Substitute.For<IWebsocketClient>();
            sfuWebSocket.DisconnectAsync(Arg.Any<WebSocketCloseStatus>(), Arg.Any<string>())
                .Returns(Task.CompletedTask);
            sfuWebSocket.When(x => x.Send(Arg.Any<byte[]>())).Do(call =>
            {
                var request = SfuRequest.Parser.ParseFrom(call.Arg<byte[]>());
                if (request.RequestPayloadCase != SfuRequest.RequestPayloadOneofCase.LeaveCallRequest)
                {
                    return;
                }

                events.Add($"leave:{request.LeaveCallRequest.SessionId}:{request.LeaveCallRequest.Reason}");
            });

            var connectedSfu = new ConnectedSfuWebSocket(
                sfuWebSocket,
                Substitute.For<IReconnectScheduler>(),
                Substitute.For<IAuthProvider>(),
                Substitute.For<IRequestUriFactory>(),
                new NewtonsoftJsonSerializer(),
                Substitute.For<ITimeService>(),
                _logs,
                CreateApplicationInfo(),
                new Version(1, 0, 0));
            var sfuFactory = Substitute.For<ISfuWebSocketFactory>();
            sfuFactory.Create().Returns(connectedSfu);

            RtcSession session = null;
            _client = CreateClient(lowLevel =>
            {
                session = new RtcSession(
                    sfuFactory,
                    _ => null,
                    _logs,
                    new NewtonsoftJsonSerializer(),
                    Substitute.For<ITimeService>(),
                    lowLevel,
                    new StreamClientConfig { LogLevel = StreamLogLevel.FailureOnly },
                    Substitute.For<INetworkMonitor>());
                return session;
            });

            session.CreateNewSfuWebSocket(out _);
            connectedSfu.InitNewSession("session-1", "wss://sfu.example/ws", "token", "subscriber-sdp", "publisher-sdp");
            connectedSfu.MarkConnected();
            return session;
        }

        private async Task ConnectCoordinatorAsync()
        {
            var credentials = new AuthCredentials(
                "api-key",
                "user-1",
                StreamVideoClient.CreateDeveloperAuthToken("user-1"));
            var connectTask = _client.ConnectUserAsync(credentials);
            _client.Update();

            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (!connectTask.IsCompleted && DateTime.UtcNow < deadline)
            {
                _client.Update();
                await Task.Yield();
            }

            Assert.That(connectTask.IsCompleted, Is.True,
                "Coordinator connect must complete after connection.ok is processed.");
            await connectTask;
            Assert.That(_client.IsConnected, Is.True,
                "Coordinator must be connected before Destroy exercises disconnect.");
        }

        private StreamVideoClient CreateClient(Func<StreamVideoLowLevelClient, RtcSession> rtcSessionFactory = null)
        {
            var http = Substitute.For<IHttpClient>();
            http.HeadAsync(
                    Arg.Any<Uri>(),
                    Arg.Any<ICollection<KeyValuePair<string, IEnumerable<string>>>>(),
                    Arg.Any<CancellationToken>())
                .Returns(call =>
                {
                    var headers = call.ArgAt<ICollection<KeyValuePair<string, IEnumerable<string>>>>(1);
                    headers?.Add(new KeyValuePair<string, IEnumerable<string>>("x-amz-cf-pop", new[] { "AMS50" }));
                    return Task.FromResult(new HttpResponse(true, 200, string.Empty));
                });

            return new StreamVideoClient(
                CreateCoordinatorSocket(),
                () => Substitute.For<IWebsocketClient>(),
                http,
                new NewtonsoftJsonSerializer(),
                Substitute.For<ITimeService>(),
                Substitute.For<INetworkMonitor>(),
                CreateApplicationInfo(),
                _logs,
                new StreamClientConfig { LogLevel = StreamLogLevel.FailureOnly },
                rtcSessionFactory);
        }

        private IWebsocketClient CreateCoordinatorSocket()
        {
            var connected = false;
            var socket = Substitute.For<IWebsocketClient>();
            socket.ConnectAsync(Arg.Any<Uri>(), Arg.Any<CancellationToken>())
                .Returns(_ =>
                {
                    connected = true;
                    return Task.CompletedTask;
                });
            socket.DisconnectAsync(Arg.Any<WebSocketCloseStatus>(), Arg.Any<string>())
                .Returns(_ =>
                {
                    connected = false;
                    return _disconnect();
                });
            socket.IsConnected.Returns(_ => connected);
            socket.IsConnecting.Returns(false);
            socket.When(x => x.Send(Arg.Any<string>())).Do(_ =>
            {
                const string connectedJson =
                    "{\"type\":\"connection.ok\",\"connection_id\":\"conn-1\",\"me\":{\"id\":\"user-1\",\"name\":\"User One\",\"custom\":{}}}";
                _coordinatorMessages.Enqueue(Encoding.UTF8.GetBytes(connectedJson));
            });
            socket.TryDequeueMessage(out Arg.Any<byte[]>())
                .Returns(call =>
                {
                    if (_coordinatorMessages.Count == 0)
                    {
                        call[0] = null;
                        return false;
                    }

                    call[0] = _coordinatorMessages.Dequeue();
                    return true;
                });
            return socket;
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

        private RecordingLogs _logs;
        private Queue<byte[]> _coordinatorMessages;
        private Func<Task> _disconnect;
        private CancellationTokenSource _hangCancel;
        private StreamVideoClient _client;

        private sealed class ConnectedSfuWebSocket : SfuWebSocket
        {
            public ConnectedSfuWebSocket(
                IWebsocketClient websocketClient,
                IReconnectScheduler reconnectScheduler,
                IAuthProvider authProvider,
                IRequestUriFactory requestUriFactory,
                ISerializer serializer,
                ITimeService timeService,
                ILogs logs,
                IApplicationInfo applicationInfo,
                Version sdkVersion)
                : base(websocketClient, reconnectScheduler, authProvider, requestUriFactory, serializer, timeService,
                    logs, applicationInfo, sdkVersion)
            {
            }

            public void MarkConnected() => ConnectionState = ConnectionState.Connected;
        }

        private sealed class RecordingLogs : ILogs
        {
            public string Prefix { get; set; }

            public List<string> Warnings { get; } = new List<string>();

            public List<Exception> Exceptions { get; } = new List<Exception>();

            public void Info(string message)
            {
            }

            public void Warning(string message) => Warnings.Add(message);

            public void Error(string message)
            {
            }

            public void Exception(Exception exception) => Exceptions.Add(exception);
        }
    }
}
#endif
