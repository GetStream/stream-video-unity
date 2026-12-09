#if STREAM_TESTS_ENABLED
using System;
using System.Collections;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using StreamVideo.Core.Configs;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Core.LowLevelClient.WebSockets;
using StreamVideo.Core.StatefulModels;
using StreamVideo.Libs.Logs;
using StreamVideo.Libs.NetworkMonitors;
using StreamVideo.Libs.Serialization;
using StreamVideo.Libs.Time;
using StreamVideo.Tests.Shared;
using StreamVideo.v1.Sfu.Events;
using UnityEngine.TestTools;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for the SFU join timeout in <see cref="RtcSession"/>.
    /// </summary>
    internal sealed class RtcSessionSfuJoinTimeoutTests
    {
        [SetUp]
        public void SetUp()
        {
            _connectCompletion = new TaskCompletionSource<JoinResponse>();
            _timeoutCompletion = new TaskCompletionSource<bool>();

            var sfuWebSocket = Substitute.For<ISfuWebSocket>();
            sfuWebSocket.ConnectAsync(Arg.Any<SfuConnectRequest>(), Arg.Any<CancellationToken>())
                .Returns(_connectCompletion.Task);

            var factory = Substitute.For<ISfuWebSocketFactory>();
            factory.Create().Returns(sfuWebSocket);

            _session = new JoinTimeoutTestRtcSession(
                sfuWebSocketFactory: factory,
                httpClientFactory: _ => null,
                logs: Substitute.For<ILogs>(),
                serializer: Substitute.For<ISerializer>(),
                timeService: Substitute.For<ITimeService>(),
                lowLevelClient: null,
                config: Substitute.For<IStreamClientConfig>(),
                networkMonitor: Substitute.For<INetworkMonitor>())
            {
                DelayProvider = (_, __) => _timeoutCompletion.Task
            };
            _session.CreateNewSfuWebSocket(out _);
        }

        [TearDown]
        public void TearDown()
        {
            _session?.Dispose();
        }

        [UnityTest]
        public IEnumerator When_join_response_arrives_after_timeout_fires_but_before_it_is_handled_expect_join_response_kept()
            => When_join_response_arrives_after_timeout_fires_but_before_it_is_handled_expect_join_response_kept_Async()
                .RunAsIEnumerator();

        private async Task When_join_response_arrives_after_timeout_fires_but_before_it_is_handled_expect_join_response_kept_Async()
        {
            var connectTask = _session.ConnectSfuWithTimeout(new SfuConnectRequest(), CancellationToken.None);
            Assert.That(connectTask.IsCompleted, Is.False,
                "The SFU connect must be pending before the timeout fires.");

            var joinResponse = new JoinResponse { Reconnected = true };
            _timeoutCompletion.SetResult(true);
            _connectCompletion.SetResult(joinResponse);

            var result = await connectTask;

            Assert.That(result, Is.SameAs(joinResponse),
                "A join that completed when the timeout fired must be returned instead of failing with a timeout.");
        }

        private TaskCompletionSource<JoinResponse> _connectCompletion;
        private TaskCompletionSource<bool> _timeoutCompletion;
        private JoinTimeoutTestRtcSession _session;

        private sealed class JoinTimeoutTestRtcSession : RtcSession
        {
            public JoinTimeoutTestRtcSession(ISfuWebSocketFactory sfuWebSocketFactory,
                Func<IStreamCall, HttpClient> httpClientFactory,
                ILogs logs, ISerializer serializer, ITimeService timeService,
                StreamVideoLowLevelClient lowLevelClient,
                IStreamClientConfig config, INetworkMonitor networkMonitor)
                : base(sfuWebSocketFactory, httpClientFactory, logs, serializer,
                    timeService, lowLevelClient, config, networkMonitor)
            {
            }

            public Task<JoinResponse> ConnectSfuWithTimeout(SfuConnectRequest request,
                CancellationToken cancellationToken)
                => ConnectSfuWithTimeoutAsync(request, cancellationToken);
        }
    }
}
#endif
