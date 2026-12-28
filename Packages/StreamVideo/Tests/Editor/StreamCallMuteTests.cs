#if STREAM_TESTS_ENABLED
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using StreamVideo.Core;
using StreamVideo.Core.Configs;
using StreamVideo.Core.InternalDTO.Requests;
using StreamVideo.Core.InternalDTO.Responses;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Core.LowLevelClient.API.Internal;
using StreamVideo.Core.LowLevelClient.WebSockets;
using StreamVideo.Core.Models;
using StreamVideo.Core.State;
using StreamVideo.Core.State.Caches;
using StreamVideo.Core.StatefulModels;
using StreamVideo.Libs.Logs;
using StreamVideo.Libs.NetworkMonitors;
using StreamVideo.Libs.Serialization;
using StreamVideo.Libs.Time;
using SfuParticipant = StreamVideo.v1.Sfu.Models.Participant;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for <see cref="IStreamCall.MuteSelfAsync"/> and <see cref="IStreamCall.MuteOthersAsync"/>.
    /// </summary>
    internal sealed class StreamCallMuteTests
    {
        [SetUp]
        public void SetUp()
        {
            var factory = Substitute.For<ISfuWebSocketFactory>();
            factory.Create().Returns(Substitute.For<ISfuWebSocket>());

            _session = new RtcSession(
                sfuWebSocketFactory: factory,
                httpClientFactory: _ => null,
                logs: Substitute.For<ILogs>(),
                serializer: Substitute.For<ISerializer>(),
                timeService: Substitute.For<ITimeService>(),
                lowLevelClient: null,
                config: StreamClientConfig.Default,
                networkMonitor: Substitute.For<INetworkMonitor>());
            _session.SessionId.Regenerate();

            _api = Substitute.For<IInternalVideoClientApi>();
            _api.MuteUsersAsync(Arg.Any<StreamCallType>(), Arg.Any<string>(), Arg.Any<MuteUsersRequestInternalDTO>())
                .Returns(Task.FromResult(new MuteUsersResponseInternalDTO()));

            var cache = Substitute.For<ICache>();
            var client = CreateClient(_session, _api);
            var logs = Substitute.For<ILogs>();
            var serializer = Substitute.For<ISerializer>();

            _context = Substitute.For<IStatefulModelContext>();
            _context.Cache.Returns(cache);
            _context.Client.Returns(client);
            _context.Logs.Returns(logs);
            _context.Serializer.Returns(serializer);
        }

        [TearDown]
        public void TearDown()
        {
            _session?.Dispose();
        }

        [Test]
        public void When_mute_self_async_request_fails_expect_returned_task_faulted()
        {
            _api.MuteUsersAsync(Arg.Any<StreamCallType>(), Arg.Any<string>(), Arg.Any<MuteUsersRequestInternalDTO>())
                .Returns(Task.FromException<MuteUsersResponseInternalDTO>(new InvalidOperationException("mute failed")));
            var call = CreateCall(CreateParticipant(LocalSessionId, "local-user"));

            var task = call.MuteSelfAsync(audio: true, video: false, screenShare: false);

            Assert.That(task.IsFaulted, Is.True,
                "MuteSelfAsync must surface a failed mute request through the returned task.");
        }

        [Test]
        public void When_mute_self_async_expect_request_targets_only_local_user()
        {
            var call = CreateCall(CreateParticipant(LocalSessionId, "local-user"),
                CreateParticipant("remote-session", "remote-user"));

            var task = call.MuteSelfAsync(audio: true, video: true, screenShare: false);

            Assert.That(task.IsCompleted && !task.IsFaulted, Is.True, "MuteSelfAsync must complete with the request.");
            _api.Received(1).MuteUsersAsync(Arg.Any<StreamCallType>(), Arg.Any<string>(),
                Arg.Is<MuteUsersRequestInternalDTO>(r =>
                    r.UserIds.SequenceEqual(new[] { "local-user" }) && r.Audio == true && r.Video == true &&
                    r.Screenshare == false));
        }

        [Test]
        public void When_mute_others_async_expect_request_excludes_local_user()
        {
            var call = CreateCall(CreateParticipant(LocalSessionId, "local-user"),
                CreateParticipant("remote-session-a", "remote-a"),
                CreateParticipant("remote-session-b", "remote-b"));

            var task = call.MuteOthersAsync(audio: true, video: false, screenShare: false);

            Assert.That(task.IsCompleted && !task.IsFaulted, Is.True, "MuteOthersAsync must complete with the request.");
            _api.Received(1).MuteUsersAsync(Arg.Any<StreamCallType>(), Arg.Any<string>(),
                Arg.Is<MuteUsersRequestInternalDTO>(r =>
                    r.UserIds.OrderBy(id => id).SequenceEqual(new[] { "remote-a", "remote-b" })));
        }

        [Test]
        public void When_mute_others_async_without_other_participants_expect_completed_without_request()
        {
            var call = CreateCall(CreateParticipant(LocalSessionId, "local-user"));

            var task = call.MuteOthersAsync(audio: true, video: false, screenShare: false);

            Assert.That(task.Status, Is.EqualTo(TaskStatus.RanToCompletion),
                "MuteOthersAsync must complete successfully when nobody else is in the call.");
            _api.DidNotReceiveWithAnyArgs().MuteUsersAsync(default, default, default);
        }

        private string LocalSessionId => _session.SessionId.ToString();

        private StreamVideoCallParticipant CreateParticipant(string sessionId, string userId)
        {
            var participant = new StreamVideoCallParticipant(
                sessionId,
                Substitute.For<ICacheRepository<StreamVideoCallParticipant>>(),
                _context);

            ((IUpdateableFrom<SfuParticipant, StreamVideoCallParticipant>)participant)
                .UpdateFromDto(new SfuParticipant { SessionId = sessionId, UserId = userId }, _context.Cache);

            return participant;
        }

        private StreamCall CreateCall(params StreamVideoCallParticipant[] participants)
        {
            var call = new StreamCall("default:call-1",
                Substitute.For<ICacheRepository<StreamCall>>(),
                _context);
            var callSession = new CallSession();
            var participantsField = typeof(CallSession).GetField("_participants",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(participantsField, Is.Not.Null, "Expected CallSession._participants.");
            ((List<StreamVideoCallParticipant>)participantsField.GetValue(callSession)).AddRange(participants);

            var sessionField = typeof(StreamCall).GetField("_session",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(sessionField, Is.Not.Null, "Expected StreamCall._session.");
            sessionField.SetValue(call, callSession);
            _session.ActiveCall = call;
            return call;
        }

        private static IInternalStreamVideoClient CreateClient(RtcSession session, IInternalVideoClientApi api)
        {
            var lowLevelClient = (StreamVideoLowLevelClient)RuntimeHelpers.GetUninitializedObject(
                typeof(StreamVideoLowLevelClient));
            SetBackingField(lowLevelClient, "RtcSession", session);
            SetBackingField(lowLevelClient, "InternalVideoClientApi", api);

            var client = Substitute.For<IInternalStreamVideoClient>();
            client.InternalLowLevelClient.Returns(lowLevelClient);
            return client;
        }

        private static void SetBackingField(object target, string propertyName, object value)
        {
            var field = target.GetType().GetField($"<{propertyName}>k__BackingField",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, $"Expected the {propertyName} property backing field.");
            field.SetValue(target, value);
        }

        private RtcSession _session;
        private IInternalVideoClientApi _api;
        private IStatefulModelContext _context;
    }
}
#endif
