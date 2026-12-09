#if STREAM_TESTS_ENABLED
using System;
using System.Collections;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using StreamVideo.Core;
using StreamVideo.Core.Configs;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Core.LowLevelClient.WebSockets;
using StreamVideo.Core.Models;
using StreamVideo.Core.State;
using StreamVideo.Core.State.Caches;
using StreamVideo.Core.StatefulModels;
using StreamVideo.Libs.Logs;
using StreamVideo.Libs.NetworkMonitors;
using StreamVideo.Libs.Serialization;
using StreamVideo.Libs.Time;
using StreamVideo.Tests.Shared;
using UnityEngine.TestTools;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for <see cref="RtcSession.DoJoin"/> failing a join whose SFU signaling socket dropped
    /// before the call reached <see cref="CallingState.Joined"/>.
    /// </summary>
    internal sealed class RtcSessionJoinSignalingTests
    {
        [SetUp]
        public void SetUp()
        {
            _sockets = new Queue<ISfuWebSocket>();
            var factory = Substitute.For<ISfuWebSocketFactory>();
            factory.Create().Returns(_ => _sockets.Dequeue());

            _session = new JoinSignalingTestRtcSession(
                sfuWebSocketFactory: factory,
                httpClientFactory: _ => null,
                logs: Substitute.For<ILogs>(),
                serializer: Substitute.For<ISerializer>(),
                timeService: Substitute.For<ITimeService>(),
                lowLevelClient: null,
                config: Substitute.For<IStreamClientConfig>(),
                networkMonitor: Substitute.For<INetworkMonitor>());

            _states = new List<CallingState>();
            _session.CallStateChanged += (_, current) => _states.Add(current);
        }

        [TearDown]
        public void TearDown()
        {
            _session?.Dispose();
        }

        [UnityTest]
        public IEnumerator When_sfu_socket_drops_before_join_completes_expect_join_attempt_fails_without_joined()
            => When_sfu_socket_drops_before_join_completes_expect_join_attempt_fails_without_joined_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_sfu_socket_drops_during_first_join_attempt_expect_join_retried_and_joined()
            => When_sfu_socket_drops_during_first_join_attempt_expect_join_retried_and_joined_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_sfu_socket_stays_healthy_expect_join_completes_as_joined()
            => When_sfu_socket_stays_healthy_expect_join_completes_as_joined_Async().RunAsIEnumerator();

        private async Task When_sfu_socket_drops_before_join_completes_expect_join_attempt_fails_without_joined_Async()
        {
            _sockets.Enqueue(SocketWithHealth(true, false));
            _session.CreateNewSfuWebSocket(out _);

            try
            {
                await _session.DoJoin(SampleJoin(), CancellationToken.None);
                Assert.Fail("A join whose SFU socket dropped before it completed must fail.");
            }
            catch (Exception exception) when (!(exception is AssertionException))
            {
                Assert.That(exception.Message, Is.EqualTo("SFU WebSocket disconnected before the join completed"),
                    "The join must fail because the SFU signaling socket was lost.");
            }

            Assert.That(_states, Has.No.Member(CallingState.Joined),
                "A join without SFU signaling must never report Joined. Nothing would reconnect it.");
            Assert.That(_session.CallState, Is.Not.EqualTo(CallingState.Joined),
                "The failed join must leave the call in its pre-join state.");
        }

        private async Task When_sfu_socket_drops_during_first_join_attempt_expect_join_retried_and_joined_Async()
        {
            _sockets.Enqueue(SocketWithHealth(true, false));
            _sockets.Enqueue(SocketWithHealth(true));

            await _session.Join(SampleJoin(), CancellationToken.None);

            Assert.That(_session.Attempts, Is.EqualTo(2),
                "A join that lost SFU signaling must be retried by the join retry loop.");
            Assert.That(_session.CallState, Is.EqualTo(CallingState.Joined),
                "The retried join with a healthy SFU socket must complete as Joined.");
        }

        private async Task When_sfu_socket_stays_healthy_expect_join_completes_as_joined_Async()
        {
            _sockets.Enqueue(SocketWithHealth(true));
            _session.CreateNewSfuWebSocket(out _);

            await _session.DoJoin(SampleJoin(), CancellationToken.None);

            Assert.That(_session.CallState, Is.EqualTo(CallingState.Joined),
                "A join with a healthy SFU socket must complete as Joined.");
        }

        private Queue<ISfuWebSocket> _sockets;
        private JoinSignalingTestRtcSession _session;
        private List<CallingState> _states;

        private static ISfuWebSocket SocketWithHealth(bool first, params bool[] rest)
        {
            var socket = Substitute.For<ISfuWebSocket>();
            socket.IsHealthy.Returns(first, rest);
            socket.DisconnectAsync(Arg.Any<WebSocketCloseStatus>(), Arg.Any<string>())
                .Returns(Task.CompletedTask);
            return socket;
        }

        private static JoinCallData SampleJoin()
        {
            return new JoinCallData(StreamCallType.Default, "call-1", true, false, true);
        }

        private static void SetProperty(object target, string propertyName, object value)
        {
            var property = target.GetType().GetProperty(propertyName);
            Assert.That(property, Is.Not.Null, $"Expected property {propertyName} on {target.GetType().Name}.");
            property.SetValue(target, value);
        }

        private static StreamCall CallWithCredentials()
        {
            var call = new StreamCall("default:call-1",
                Substitute.For<ICacheRepository<StreamCall>>(),
                Substitute.For<IStatefulModelContext>());
            var sfu = new SFU();
            SetProperty(sfu, nameof(SFU.EdgeName), "sfu-a");
            SetProperty(sfu, nameof(SFU.Url), "https://sfu.example/twirp");
            var credentials = new Credentials();
            SetProperty(credentials, nameof(Credentials.Server), sfu);
            SetProperty(credentials, nameof(Credentials.Token), "token");
            SetProperty(call, nameof(StreamCall.Credentials), credentials);
            return call;
        }

        /// <summary>
        /// Runs <see cref="RtcSession.DoJoin"/> on the branch that reuses a healthy SFU socket, so the
        /// join reaches the Joined decision without creating peer connections.
        /// </summary>
        private sealed class JoinSignalingTestRtcSession : RtcSession
        {
            public int Attempts { get; private set; }

            public JoinSignalingTestRtcSession(ISfuWebSocketFactory sfuWebSocketFactory,
                Func<IStreamCall, HttpClient> httpClientFactory,
                ILogs logs, ISerializer serializer, ITimeService timeService,
                StreamVideoLowLevelClient lowLevelClient,
                IStreamClientConfig config, INetworkMonitor networkMonitor)
                : base(sfuWebSocketFactory, httpClientFactory, logs, serializer,
                    timeService, lowLevelClient, config, networkMonitor)
            {
                var call = CallWithCredentials();
                var calls = Substitute.For<ICacheRepository<StreamCall>>();
                calls.TryGet(Arg.Any<string>(), out Arg.Any<StreamCall>())
                    .Returns(callInfo =>
                    {
                        callInfo[1] = call;
                        return true;
                    });

                var cache = Substitute.For<ICache>();
                cache.Calls.Returns(calls);
                SetCache(cache);
            }

            protected override Task JoinAttemptAsync(JoinCallData joinCallData, CancellationToken cancellationToken)
            {
                Attempts++;
                CreateNewSfuWebSocket(out _);
                return base.JoinAttemptAsync(joinCallData, cancellationToken);
            }

            protected override Task JoinRetryDelay(CancellationToken cancellationToken) => Task.CompletedTask;

            protected override void CreatePublisher(IEnumerable<ICEServer> iceServers)
                => throw new InvalidOperationException("The reused SFU socket branch must not create peer connections.");
        }
    }
}
#endif
