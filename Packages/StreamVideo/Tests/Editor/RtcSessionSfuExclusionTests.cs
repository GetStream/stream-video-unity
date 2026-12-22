#if STREAM_TESTS_ENABLED
using System;
using System.Collections;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.WebSockets;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using StreamVideo.Core;
using StreamVideo.Core.Configs;
using StreamVideo.Core.Exceptions;
using StreamVideo.Core.InternalDTO.Models;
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
using StreamVideo.v1.Sfu.Models;
using UnityEngine.TestTools;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for <see cref="RtcSession"/> SFU exclusion on join.
    /// </summary>
    internal sealed class RtcSessionSfuExclusionTests
    {
        [SetUp]
        public void SetUp()
        {
            var factory = Substitute.For<ISfuWebSocketFactory>();
            factory.Create().Returns(Substitute.For<ISfuWebSocket>());

            _session = new ExclusionTestRtcSession(
                sfuWebSocketFactory: factory,
                httpClientFactory: _ => null,
                logs: Substitute.For<ILogs>(),
                serializer: Substitute.For<ISerializer>(),
                timeService: Substitute.For<ITimeService>(),
                lowLevelClient: null,
                config: Substitute.For<IStreamClientConfig>(),
                networkMonitor: Substitute.For<INetworkMonitor>());
        }

        [TearDown]
        public void TearDown()
        {
            _session?.Dispose();
        }

        [Test]
        public void When_sfu_fails_twice_expect_failure_count_stored_and_sfu_excluded()
        {
            var failures = new Dictionary<string, int>();
            var seen = new List<string>();
            var data = SampleJoin();

            var afterFirst = RtcSession.ApplySfuJoinFailure(failures, seen, data, "sfu-a", false);
            var afterSecond = RtcSession.ApplySfuJoinFailure(failures, seen, afterFirst, "sfu-a", false);

            Assert.That(failures["sfu-a"], Is.EqualTo(2),
                "The per-SFU failure count has to be stored. A count that is only computed is always 1, so exclusion never runs.");
            Assert.That(afterFirst.MigratingFromSfu, Is.Empty,
                "The first failure on an SFU must not exclude it yet.");
            Assert.That(afterSecond.MigratingFromSfu, Is.EqualTo("sfu-a"),
                "The second failure on the same SFU must exclude it on the next join.");
            Assert.That(afterSecond.MigratingFromSfuList, Is.EqualTo(new[] { "sfu-a" }),
                "migrating_from_list must name the SFU that failed twice.");
        }

        [Test]
        public void When_failures_are_on_different_sfus_expect_neither_excluded_until_one_repeats()
        {
            var failures = new Dictionary<string, int>();
            var seen = new List<string>();
            var data = SampleJoin();

            data = RtcSession.ApplySfuJoinFailure(failures, seen, data, "sfu-a", false);
            data = RtcSession.ApplySfuJoinFailure(failures, seen, data, "sfu-b", false);
            data = RtcSession.ApplySfuJoinFailure(failures, seen, data, "sfu-a", false);

            Assert.That(data.MigratingFromSfu, Is.EqualTo("sfu-a"),
                "Exclusion follows the SFU that failed twice, not the total number of failures.");
            Assert.That(data.MigratingFromSfuList, Is.EqualTo(new[] { "sfu-a", "sfu-b" }),
                "The exclusion list keeps every SFU that failed during this join, in the order they were seen.");
            Assert.That(failures["sfu-b"], Is.EqualTo(1),
                "A single failure on another SFU must not be counted as two failures on the first.");
        }

        [Test]
        public void When_sfu_id_is_missing_expect_no_exclusion()
        {
            var failures = new Dictionary<string, int>();
            var seen = new List<string>();
            var data = SampleJoin();

            var result = RtcSession.ApplySfuJoinFailure(failures, seen, data, null, true);

            Assert.That(result.MigratingFromSfu, Is.Empty,
                "A failure before the coordinator names an SFU must not send an empty migrating_from.");
            Assert.That(failures, Is.Empty,
                "An unknown SFU must not be stored as a failure.");
        }

        [Test]
        public void When_sfu_returns_a_join_error_expect_immediate_exclusion()
        {
            var failures = new Dictionary<string, int>();
            var seen = new List<string>();

            var result = RtcSession.ApplySfuJoinFailure(
                failures, seen, SampleJoin(), "sfu-a", switchImmediately: true);

            Assert.That(result.MigratingFromSfu, Is.EqualTo("sfu-a"),
                "SFU_FULL, SFU_SHUTTING_DOWN, and participant-limit errors exclude that SFU on the next join.");
            Assert.That(RtcSession.IsSfuSwitchError(ErrorCode.SfuFull), Is.True,
                "SFU_FULL is a join error that switches SFU immediately.");
            Assert.That(RtcSession.IsSfuSwitchError(ErrorCode.SfuShuttingDown), Is.True,
                "SFU_SHUTTING_DOWN is a join error that switches SFU immediately.");
            Assert.That(RtcSession.IsSfuSwitchError(ErrorCode.CallParticipantLimitReached), Is.True,
                "CALL_PARTICIPANT_LIMIT_REACHED is a join error that switches SFU immediately.");
            Assert.That(RtcSession.IsSfuSwitchError(ErrorCode.ParticipantSignalLost), Is.False,
                "Signal loss is not an SFU-capacity error and must not exclude the SFU on the first failure.");
            Assert.That(
                RtcSession.IsImmediateSfuExclusion(new SfuJoinException(ErrorCode.SfuShuttingDown, "shutting down")),
                Is.True,
                "A shutting-down SFU error during join must be recognized as an immediate exclusion.");
            Assert.That(
                RtcSession.IsImmediateSfuExclusion(new SfuJoinException(ErrorCode.ParticipantSignalLost, "lost")),
                Is.False,
                "Signal loss is not an SFU join error and must not exclude the SFU on the first failure.");
            Assert.That(
                RtcSession.IsImmediateSfuExclusion(new NegotiationException(ErrorCode.SfuFull)),
                Is.False,
                "An ICE restart failure carries an SFU code but is not a rejected join.");
        }

        [Test]
        public void When_migrate_join_has_no_source_expect_request_carries_current_sfu()
        {
            var data = RtcSession.WithMigrationSource(SampleJoin(), "sfu-a");
            var request = RtcSession.BuildJoinCallRequest(data, "amsterdam");

            Assert.That(request.MigratingFrom, Is.EqualTo("sfu-a"),
                "A MIGRATE join must tell the coordinator which SFU the participant is leaving.");
            Assert.That(request.MigratingFromList, Is.EqualTo(new[] { "sfu-a" }),
                "A MIGRATE join must exclude the SFU it is leaving.");
            Assert.That(request.Location, Is.EqualTo("amsterdam"),
                "The join request must still send the location hint.");
            Assert.That(request.Create, Is.True, "Create must be copied onto the join request.");
            Assert.That(request.Ring, Is.False, "Ring must be copied onto the join request.");
            Assert.That(request.Notify, Is.True, "Notify must be copied onto the join request.");
        }

        [Test]
        public void When_migrating_from_is_already_set_expect_migration_source_keeps_it()
        {
            var excluded = SampleJoin().CloneWithMigratingFrom("sfu-b", new[] { "sfu-b", "sfu-a" });

            var data = RtcSession.WithMigrationSource(excluded, "sfu-a");

            Assert.That(data.MigratingFromSfu, Is.EqualTo("sfu-b"),
                "An SFU already chosen for exclusion must not be replaced by the current edge.");
            Assert.That(data.MigratingFromSfuList, Is.EqualTo(new[] { "sfu-b", "sfu-a" }),
                "The exclusion list already on the join must be kept.");
        }

        [Test]
        public void When_join_has_no_sfu_exclusion_expect_migrating_fields_omitted()
        {
            var request = RtcSession.BuildJoinCallRequest(SampleJoin(), "amsterdam");

            Assert.That(request.MigratingFrom, Is.Null,
                "A normal join must omit migrating_from. An empty string would still be sent.");
            Assert.That(request.MigratingFromList, Is.Null,
                "A normal join must omit migrating_from_list.");
            Assert.That(request.HintHighScaleLivestreamPublisher, Is.Null,
                "A default join must omit the high-scale livestream publisher hint.");
        }

        [Test]
        public void When_migration_fields_are_cleared_expect_call_identity_kept()
        {
            var cleared = SampleJoin().CloneWithMigratingFromSfu("sfu-a").WithoutMigration();

            Assert.That(cleared.Id, Is.EqualTo("call-1"),
                "Clearing migration data must keep the call that was joined.");
            Assert.That(cleared.MigratingFromSfu, Is.Empty,
                "A later rejoin must not keep excluding the SFU from the join that succeeded.");
            Assert.That(cleared.MigratingFromSfuList, Is.Empty,
                "The exclusion list is only for the join that needed another SFU.");
        }

        [UnityTest]
        public IEnumerator When_same_sfu_fails_twice_expect_next_coordinator_join_carries_migrating_from()
            => When_same_sfu_fails_twice_expect_next_coordinator_join_carries_migrating_from_Async().RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_join_error_excludes_sfu_expect_next_attempt_carries_migrating_from()
            => When_join_error_excludes_sfu_expect_next_attempt_carries_migrating_from_Async().RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_other_sfu_error_fails_once_expect_same_sfu_on_the_next_attempt()
            => When_other_sfu_error_fails_once_expect_same_sfu_on_the_next_attempt_Async().RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_join_error_is_unrecoverable_expect_no_retry()
            => When_join_error_is_unrecoverable_expect_no_retry_Async().RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_sfu_is_unknown_expect_retries_do_not_send_migrating_from()
            => When_sfu_is_unknown_expect_retries_do_not_send_migrating_from_Async().RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_cached_credentials_skip_the_coordinator_expect_two_failures_request_another_sfu()
            => When_cached_credentials_skip_the_coordinator_expect_two_failures_request_another_sfu_Async()
                .RunAsIEnumerator();

        private async Task When_same_sfu_fails_twice_expect_next_coordinator_join_carries_migrating_from_Async()
        {
            _session.FailNext("sfu-a");
            _session.FailNext("sfu-a");

            await _session.JoinCall(SampleJoin());

            Assert.That(_session.Attempts.Count, Is.EqualTo(RtcSession.CallJoinMaxRetries),
                "Two failures leave one attempt, and that attempt is the join that excludes the SFU.");
            Assert.That(_session.Attempts[0].MigratingFromSfu, Is.Empty,
                "The first attempt has not failed yet, so it must not exclude an SFU.");
            Assert.That(_session.Attempts[1].MigratingFromSfu, Is.Empty,
                "One failure is not enough to exclude an SFU.");
            Assert.That(_session.Attempts[2].MigratingFromSfu, Is.EqualTo("sfu-a"),
                "After two JoinResponse failures on SFU A, the next coordinator join must send migrating_from = A.");
            Assert.That(_session.Attempts[2].MigratingFromSfuList, Is.EqualTo(new[] { "sfu-a" }),
                "The next coordinator join must send migrating_from_list containing A.");
            Assert.That(_session.CurrentJoinCallData.Id, Is.EqualTo("call-1"),
                "The joined call id must survive clearing the exclusion fields.");
            Assert.That(_session.CurrentJoinCallData.MigratingFromSfu, Is.Empty,
                "After the excluding join succeeds, migrating_from must not stick for a later rejoin.");
        }

        private async Task When_join_error_excludes_sfu_expect_next_attempt_carries_migrating_from_Async()
        {
            _session.FailNext("sfu-a", new SfuJoinException(ErrorCode.SfuFull, "SFU is full"));

            await _session.JoinCall(SampleJoin());

            Assert.That(_session.Attempts.Count, Is.EqualTo(2),
                "A join error that means the SFU cannot take the call retries once, against a different SFU.");
            Assert.That(_session.Attempts[1].MigratingFromSfu, Is.EqualTo("sfu-a"),
                "SFU_FULL must exclude that SFU on the next coordinator join without waiting for a second failure.");
        }

        private async Task When_other_sfu_error_fails_once_expect_same_sfu_on_the_next_attempt_Async()
        {
            _session.FailNext("sfu-a", new SfuJoinException(ErrorCode.ParticipantSignalLost, "signal lost"));

            await _session.JoinCall(SampleJoin());

            Assert.That(_session.Attempts[1].MigratingFromSfu, Is.Empty,
                "A non-capacity SFU error must not exclude the SFU after a single failure.");
        }

        private async Task When_join_error_is_unrecoverable_expect_no_retry_Async()
        {
            _session.FailNext("sfu-a", new StreamApiException(
                new APIErrorInternalDTO { Unrecoverable = true, Message = "Call has ended" }));

            try
            {
                await _session.JoinCall(SampleJoin());
                Assert.Fail("An unrecoverable coordinator error must propagate from Join.");
            }
            catch (StreamApiException)
            {
            }

            Assert.That(_session.Attempts.Count, Is.EqualTo(1),
                "An unrecoverable join error must not be retried and must not be counted as an SFU failure.");
        }

        private async Task When_sfu_is_unknown_expect_retries_do_not_send_migrating_from_Async()
        {
            _session.FailNext(null);
            _session.FailNext(string.Empty);
            _session.FailNext(null);

            try
            {
                await _session.JoinCall(SampleJoin());
                Assert.Fail("Join must still fail once every attempt has failed.");
            }
            catch (Exception exception)
            {
                Assert.That(exception.Message, Is.EqualTo("SFU join timed out"),
                    "The last attempt's error is the one Join propagates.");
            }

            Assert.That(_session.Attempts.Count, Is.EqualTo(RtcSession.CallJoinMaxRetries),
                "A missing SFU id still uses the normal retry count.");
            foreach (var attempt in _session.Attempts)
            {
                Assert.That(attempt.MigratingFromSfu, Is.Empty,
                    "Retries that never learned an SFU id must not send migrating_from.");
            }
        }

        private async Task When_cached_credentials_skip_the_coordinator_expect_two_failures_request_another_sfu_Async()
        {
            var factory = Substitute.For<ISfuWebSocketFactory>();
            factory.Create().Returns(_ =>
            {
                var socket = Substitute.For<ISfuWebSocket>();
                socket.DisconnectAsync(Arg.Any<WebSocketCloseStatus>(), Arg.Any<string>())
                    .Returns(Task.CompletedTask);
                return socket;
            });

            var session = new CredentialCacheTestRtcSession(
                sfuWebSocketFactory: factory,
                httpClientFactory: _ => null,
                logs: Substitute.For<ILogs>(),
                serializer: Substitute.For<ISerializer>(),
                timeService: Substitute.For<ITimeService>(),
                lowLevelClient: null,
                config: Substitute.For<IStreamClientConfig>(),
                networkMonitor: Substitute.For<INetworkMonitor>());

            try
            {
                await session.Join(SampleJoin(), CancellationToken.None);
                Assert.Fail("Join must fail when every SFU attempt fails.");
            }
            catch (InvalidOperationException exception)
            {
                Assert.That(exception.Message, Is.EqualTo("SFU join timed out"),
                    "The last attempt's error is the one Join propagates.");
            }
            finally
            {
                session.Dispose();
            }

            Assert.That(session.CoordinatorJoins.Count, Is.EqualTo(2),
                "Cached credentials skip the coordinator on the retry. After two failures the next attempt must call it again.");
            Assert.That(session.CoordinatorJoins[0].MigratingFromSfu, Is.Empty,
                "The first coordinator join has not failed on an SFU yet.");
            Assert.That(session.CoordinatorJoins[1].MigratingFromSfu, Is.EqualTo("sfu-a"),
                "After two failures on the cached SFU, the next coordinator join must send migrating_from = A.");
            Assert.That(session.CoordinatorJoins[1].MigratingFromSfuList, Is.EqualTo(new[] { "sfu-a" }),
                "The excluding coordinator join must send migrating_from_list containing A.");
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

        private static StreamCall CallWithEdge(string edgeName)
        {
            var call = new StreamCall("default:call-1",
                Substitute.For<ICacheRepository<StreamCall>>(),
                Substitute.For<IStatefulModelContext>());
            var sfu = new SFU();
            SetProperty(sfu, nameof(SFU.EdgeName), edgeName);
            SetProperty(sfu, nameof(SFU.Url), "https://sfu.example/twirp");
            var credentials = new Credentials();
            SetProperty(credentials, nameof(Credentials.Server), sfu);
            SetProperty(credentials, nameof(Credentials.Token), "token");
            SetProperty(call, nameof(StreamCall.Credentials), credentials);
            return call;
        }

        private ExclusionTestRtcSession _session;

        private sealed class ExclusionTestRtcSession : RtcSession
        {
            public List<JoinCallData> Attempts { get; } = new List<JoinCallData>();

            public ExclusionTestRtcSession(ISfuWebSocketFactory sfuWebSocketFactory,
                Func<IStreamCall, HttpClient> httpClientFactory,
                ILogs logs, ISerializer serializer, ITimeService timeService,
                StreamVideoLowLevelClient lowLevelClient,
                IStreamClientConfig config, INetworkMonitor networkMonitor)
                : base(sfuWebSocketFactory, httpClientFactory, logs, serializer,
                    timeService, lowLevelClient, config, networkMonitor)
            {
            }

            public void FailNext(string sfuId, Exception exception = null)
            {
                _failedSfuIds.Enqueue(sfuId);
                _failures.Enqueue(exception ?? new Exception("SFU join timed out"));
            }

            public Task JoinCall(JoinCallData data)
            {
                return Join(data, CancellationToken.None);
            }

            protected override Task JoinRetryDelay(CancellationToken cancellationToken)
            {
                return Task.CompletedTask;
            }

            protected override string LastJoinedSfuEdgeName => _edgeName;

            protected override Task JoinAttemptAsync(JoinCallData joinCallData, CancellationToken cancellationToken)
            {
                Attempts.Add(joinCallData);
                if (_failures.Count == 0)
                {
                    StoreJoinCallData(joinCallData);
                    return Task.CompletedTask;
                }

                _edgeName = _failedSfuIds.Dequeue();
                throw _failures.Dequeue();
            }

            private readonly Queue<Exception> _failures = new Queue<Exception>();
            private readonly Queue<string> _failedSfuIds = new Queue<string>();
            private string _edgeName;
        }

        /// <summary>
        /// Runs <see cref="RtcSession.DoJoin"/> through credential selection. Peer connection
        /// creation throws so the attempt fails after the SFU id is known.
        /// </summary>
        private sealed class CredentialCacheTestRtcSession : RtcSession
        {
            public List<JoinCallData> CoordinatorJoins { get; } = new List<JoinCallData>();

            public CredentialCacheTestRtcSession(ISfuWebSocketFactory sfuWebSocketFactory,
                Func<IStreamCall, HttpClient> httpClientFactory,
                ILogs logs, ISerializer serializer, ITimeService timeService,
                StreamVideoLowLevelClient lowLevelClient,
                IStreamClientConfig config, INetworkMonitor networkMonitor)
                : base(sfuWebSocketFactory, httpClientFactory, logs, serializer,
                    timeService, lowLevelClient, config, networkMonitor)
            {
                var calls = Substitute.For<ICacheRepository<StreamCall>>();
                calls.TryGet(Arg.Any<string>(), out Arg.Any<StreamCall>())
                    .Returns(callInfo =>
                    {
                        callInfo[1] = _cachedCall;
                        return _cachedCall != null;
                    });

                var cache = Substitute.For<ICache>();
                cache.Calls.Returns(calls);
                SetCache(cache);
            }

            protected override Task JoinRetryDelay(CancellationToken cancellationToken)
            {
                return Task.CompletedTask;
            }

            protected override Task<StreamCall> ExecuteJoinRequest(JoinCallData data,
                CancellationToken cancellationToken)
            {
                CoordinatorJoins.Add(data);
                if (_cachedCall == null)
                {
                    _cachedCall = CallWithEdge("sfu-a");
                }

                return Task.FromResult(_cachedCall);
            }

            protected override void CreatePublisher(IEnumerable<ICEServer> iceServers)
            {
                throw new InvalidOperationException("SFU join timed out");
            }

            private StreamCall _cachedCall;
        }
    }
}
#endif
