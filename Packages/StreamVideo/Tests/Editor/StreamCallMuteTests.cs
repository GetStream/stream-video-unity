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
    /// Tests for <see cref="IStreamCall.MuteUsersAsync(IEnumerable{string}, MuteOptions)"/>,
    /// <see cref="IStreamCall.MuteAllUsersAsync(MuteOptions)"/>, and <see cref="MuteOptions"/>.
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
            _client = CreateClient(_session, _api);
            var logs = Substitute.For<ILogs>();
            var serializer = Substitute.For<ISerializer>();

            _context = Substitute.For<IStatefulModelContext>();
            _context.Cache.Returns(cache);
            _context.Client.Returns(_client);
            _context.Logs.Returns(logs);
            _context.Serializer.Returns(serializer);
        }

        [TearDown]
        public void TearDown()
        {
            _session?.Dispose();
        }

        [Test]
        public void When_inspecting_istreamcall_mute_api_expect_only_mute_options_methods()
        {
            var interfaceMuteMethods = typeof(IStreamCall).GetMethods()
                .Where(m => m.Name.IndexOf("Mute", StringComparison.OrdinalIgnoreCase) >= 0)
                .Select(m => m.Name)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToArray();
            Assert.That(interfaceMuteMethods,
                Is.EqualTo(new[] { nameof(IStreamCall.MuteAllUsersAsync), nameof(IStreamCall.MuteUsersAsync) }),
                "IStreamCall must expose only MuteAllUsersAsync and MuteUsersAsync as mute methods.");

            var callPublicMuteMethods = typeof(StreamCall).GetMethods(BindingFlags.Instance | BindingFlags.Public)
                .Where(m => m.Name.IndexOf("Mute", StringComparison.OrdinalIgnoreCase) >= 0)
                .Select(m => m.Name)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToArray();
            Assert.That(callPublicMuteMethods,
                Is.EqualTo(new[] { nameof(IStreamCall.MuteAllUsersAsync), nameof(IStreamCall.MuteUsersAsync) }),
                "StreamCall must expose only MuteAllUsersAsync and MuteUsersAsync as public mute methods.");

            var muteAllMethods = typeof(IStreamCall).GetMethods()
                .Where(m => m.Name == nameof(IStreamCall.MuteAllUsersAsync))
                .ToArray();
            Assert.That(muteAllMethods.Length, Is.EqualTo(1),
                "IStreamCall must expose a single MuteAllUsersAsync overload.");
            Assert.That(muteAllMethods[0].GetParameters().Select(p => p.ParameterType),
                Is.EqualTo(new[] { typeof(MuteOptions) }),
                "IStreamCall.MuteAllUsersAsync must take MuteOptions.");

            var muteUsersMethods = typeof(IStreamCall).GetMethods()
                .Where(m => m.Name == nameof(IStreamCall.MuteUsersAsync))
                .ToArray();
            Assert.That(muteUsersMethods.Length, Is.EqualTo(3),
                "IStreamCall must expose exactly three MuteUsersAsync overloads (string, user, participant).");
            foreach (var method in muteUsersMethods)
            {
                var parameters = method.GetParameters();
                Assert.That(parameters.Length, Is.EqualTo(2),
                    "Every MuteUsersAsync overload must take a target sequence and MuteOptions.");
                Assert.That(parameters[1].ParameterType, Is.EqualTo(typeof(MuteOptions)),
                    "Every MuteUsersAsync overload must take MuteOptions as its second parameter.");
            }
        }

        [Test]
        public void When_mute_users_async_with_user_ids_expect_payload_maps_all_mute_options()
        {
            var call = CreateCall();
            var options = new MuteOptions
            {
                Audio = true,
                Video = false,
                ScreenShare = true,
                ScreenShareAudio = true
            };

            var task = call.MuteUsersAsync(new[] { "user-a", "user-b" }, options);

            Assert.That(task.IsCompleted && !task.IsFaulted, Is.True,
                "MuteUsersAsync must complete when the API call succeeds.");
            _api.Received(1).MuteUsersAsync(call.Type, call.Id,
                Arg.Is<MuteUsersRequestInternalDTO>(r =>
                    r.MuteAllUsers == false &&
                    r.Audio == true &&
                    r.Video == false &&
                    r.Screenshare == true &&
                    r.ScreenshareAudio == true &&
                    r.UserIds != null &&
                    r.UserIds.SequenceEqual(new[] { "user-a", "user-b" })));
        }

        [Test]
        public void When_mute_users_async_with_all_false_options_expect_request_sent()
        {
            var call = CreateCall();
            var options = new MuteOptions();

            var task = call.MuteUsersAsync(new[] { "user-a" }, options);

            Assert.That(task.IsCompleted && !task.IsFaulted, Is.True,
                "MuteUsersAsync with all-false MuteOptions must still send and complete the request.");
            _api.Received(1).MuteUsersAsync(call.Type, call.Id,
                Arg.Is<MuteUsersRequestInternalDTO>(r =>
                    r.MuteAllUsers == false &&
                    r.Audio == false &&
                    r.Video == false &&
                    r.Screenshare == false &&
                    r.ScreenshareAudio == false &&
                    r.UserIds != null &&
                    r.UserIds.SequenceEqual(new[] { "user-a" })));
        }

        [Test]
        public void When_mute_users_async_with_duplicate_session_participants_expect_user_ids_collapsed_in_order()
        {
            var firstSessionUserA = CreateParticipant("session-a-1", "user-a");
            var secondSessionUserA = CreateParticipant("session-a-2", "user-a");
            var sessionUserB = CreateParticipant("session-b-1", "user-b");
            var call = CreateCall(firstSessionUserA, secondSessionUserA, sessionUserB);
            var options = new MuteOptions
            {
                Audio = true,
                ScreenShareAudio = true
            };

            var task = call.MuteUsersAsync(
                new IStreamVideoCallParticipant[] { firstSessionUserA, null, secondSessionUserA, sessionUserB, firstSessionUserA },
                options);

            Assert.That(task.IsCompleted && !task.IsFaulted, Is.True,
                "MuteUsersAsync(participants) must complete when valid participant user IDs remain.");
            _api.Received(1).MuteUsersAsync(call.Type, call.Id,
                Arg.Is<MuteUsersRequestInternalDTO>(r =>
                    r.MuteAllUsers == false &&
                    r.Audio == true &&
                    r.Video == false &&
                    r.Screenshare == false &&
                    r.ScreenshareAudio == true &&
                    r.UserIds != null &&
                    r.UserIds.SequenceEqual(new[] { "user-a", "user-b" })));
        }

        [Test]
        public void When_mute_users_async_with_users_expect_user_ids_deduplicated_and_null_entries_skipped()
        {
            var call = CreateCall();
            var userA1 = Substitute.For<IStreamVideoUser>();
            userA1.Id.Returns("user-a");
            var userA2 = Substitute.For<IStreamVideoUser>();
            userA2.Id.Returns("user-a");
            var userB = Substitute.For<IStreamVideoUser>();
            userB.Id.Returns("user-b");
            var userBlank = Substitute.For<IStreamVideoUser>();
            userBlank.Id.Returns("   ");

            var task = call.MuteUsersAsync(
                new IStreamVideoUser[] { null, userB, userBlank, userA1, userA2 },
                new MuteOptions { Video = true });

            Assert.That(task.IsCompleted && !task.IsFaulted, Is.True,
                "MuteUsersAsync(users) must complete when valid user IDs remain.");
            _api.Received(1).MuteUsersAsync(call.Type, call.Id,
                Arg.Is<MuteUsersRequestInternalDTO>(r =>
                    r.MuteAllUsers == false &&
                    r.Video == true &&
                    r.UserIds != null &&
                    r.UserIds.SequenceEqual(new[] { "user-b", "user-a" })));
        }

        [Test]
        public void When_mute_users_async_with_whitespace_and_duplicates_expect_filtered_ordinal_and_enumerated_once()
        {
            var call = CreateCall();
            var enumerationCount = 0;

            IEnumerable<string> GetUserIds()
            {
                enumerationCount++;
                yield return null;
                yield return string.Empty;
                yield return "   \t ";
                yield return "user-b";
                yield return "user-a";
                yield return "user-b";
                yield return "User-B";
                yield return "user-a";
            }

            var task = call.MuteUsersAsync(GetUserIds(), new MuteOptions { Audio = true });

            Assert.That(task.IsCompleted && !task.IsFaulted, Is.True,
                "MuteUsersAsync must complete after filtering invalid entries and deduplicating.");
            Assert.That(enumerationCount, Is.EqualTo(1),
                "MuteUsersAsync must enumerate the userIds sequence only once.");
            _api.Received(1).MuteUsersAsync(call.Type, call.Id,
                Arg.Is<MuteUsersRequestInternalDTO>(r =>
                    r.UserIds != null &&
                    r.UserIds.SequenceEqual(new[] { "user-b", "user-a", "User-B" })));
        }

        [Test]
        public void When_mute_users_async_with_no_valid_user_ids_expect_argument_exception()
        {
            var call = CreateCall();
            var options = new MuteOptions { Audio = true };

            Assert.Throws<ArgumentException>(() => call.MuteUsersAsync((IEnumerable<string>)null, options),
                "Null userIds sequence must throw ArgumentException.");
            Assert.Throws<ArgumentException>(() => call.MuteUsersAsync(Array.Empty<string>(), options),
                "Empty userIds sequence must throw ArgumentException.");
            Assert.Throws<ArgumentException>(() => call.MuteUsersAsync(new[] { null, string.Empty, "   ", "\t" }, options),
                "Sequence containing only null/empty/whitespace userIds must throw ArgumentException.");
            Assert.Throws<ArgumentException>(() => call.MuteUsersAsync((IEnumerable<IStreamVideoUser>)null, options),
                "Null users sequence must throw ArgumentException.");
            Assert.Throws<ArgumentException>(() => call.MuteUsersAsync(new IStreamVideoUser[] { null }, options),
                "Users sequence with only null entries must throw ArgumentException.");
            Assert.Throws<ArgumentException>(() => call.MuteUsersAsync((IEnumerable<IStreamVideoCallParticipant>)null, options),
                "Null participants sequence must throw ArgumentException.");
            Assert.Throws<ArgumentException>(() => call.MuteUsersAsync(new IStreamVideoCallParticipant[] { null }, options),
                "Participants sequence with only null entries must throw ArgumentException.");

            _api.DidNotReceiveWithAnyArgs().MuteUsersAsync(default, default, default);
        }

        [Test]
        public void When_mute_users_async_with_null_options_expect_argument_null_exception()
        {
            var call = CreateCall();
            var user = Substitute.For<IStreamVideoUser>();
            user.Id.Returns("user-a");
            var participant = CreateParticipant("session-a", "user-a");

            var stringEx = Assert.Throws<ArgumentNullException>(
                () => call.MuteUsersAsync(new[] { "user-a" }, null),
                "MuteUsersAsync(string) must throw ArgumentNullException when options is null.");
            Assert.That(stringEx.ParamName, Is.EqualTo("options"),
                "ArgumentNullException must identify the options parameter.");

            var userEx = Assert.Throws<ArgumentNullException>(
                () => call.MuteUsersAsync(new[] { user }, null),
                "MuteUsersAsync(users) must throw ArgumentNullException when options is null.");
            Assert.That(userEx.ParamName, Is.EqualTo("options"),
                "ArgumentNullException must identify the options parameter.");

            var participantEx = Assert.Throws<ArgumentNullException>(
                () => call.MuteUsersAsync(new[] { participant }, null),
                "MuteUsersAsync(participants) must throw ArgumentNullException when options is null.");
            Assert.That(participantEx.ParamName, Is.EqualTo("options"),
                "ArgumentNullException must identify the options parameter.");

            _api.DidNotReceiveWithAnyArgs().MuteUsersAsync(default, default, default);
        }

        [Test]
        public void When_mute_users_async_request_fails_expect_returned_task_faulted()
        {
            _api.MuteUsersAsync(Arg.Any<StreamCallType>(), Arg.Any<string>(), Arg.Any<MuteUsersRequestInternalDTO>())
                .Returns(Task.FromException<MuteUsersResponseInternalDTO>(new InvalidOperationException("mute failed")));
            var call = CreateCall();

            var task = call.MuteUsersAsync(new[] { "user-a" }, new MuteOptions { Audio = true });

            Assert.That(task.IsFaulted, Is.True,
                "MuteUsersAsync must surface a failed mute request through the returned task.");
        }

        [Test]
        public void When_mute_all_users_async_expect_mute_all_true_all_flags_mapped_and_user_ids_null()
        {
            var call = CreateCall();
            var options = new MuteOptions
            {
                Audio = true,
                Video = true,
                ScreenShare = false,
                ScreenShareAudio = true
            };

            var task = call.MuteAllUsersAsync(options);

            Assert.That(task.IsCompleted && !task.IsFaulted, Is.True,
                "MuteAllUsersAsync must complete when the API call succeeds.");
            _api.Received(1).MuteUsersAsync(call.Type, call.Id,
                Arg.Is<MuteUsersRequestInternalDTO>(r =>
                    r.MuteAllUsers == true &&
                    r.Audio == true &&
                    r.Video == true &&
                    r.Screenshare == false &&
                    r.ScreenshareAudio == true &&
                    r.UserIds == null));
        }

        [Test]
        public void When_mute_all_users_async_with_all_false_options_expect_request_sent()
        {
            var call = CreateCall();

            var task = call.MuteAllUsersAsync(new MuteOptions());

            Assert.That(task.IsCompleted && !task.IsFaulted, Is.True,
                "MuteAllUsersAsync with all-false MuteOptions must still send and complete the request.");
            _api.Received(1).MuteUsersAsync(call.Type, call.Id,
                Arg.Is<MuteUsersRequestInternalDTO>(r =>
                    r.MuteAllUsers == true &&
                    r.Audio == false &&
                    r.Video == false &&
                    r.Screenshare == false &&
                    r.ScreenshareAudio == false &&
                    r.UserIds == null));
        }

        [Test]
        public void When_mute_all_users_async_with_null_options_expect_argument_null_exception()
        {
            var call = CreateCall();

            var ex = Assert.Throws<ArgumentNullException>(() => call.MuteAllUsersAsync(null),
                "MuteAllUsersAsync must throw ArgumentNullException when options is null.");

            Assert.That(ex.ParamName, Is.EqualTo("options"),
                "ArgumentNullException must identify the options parameter.");
            _api.DidNotReceiveWithAnyArgs().MuteUsersAsync(default, default, default);
        }

        [Test]
        public void When_mute_all_users_async_request_fails_expect_returned_task_faulted()
        {
            _api.MuteUsersAsync(Arg.Any<StreamCallType>(), Arg.Any<string>(), Arg.Any<MuteUsersRequestInternalDTO>())
                .Returns(Task.FromException<MuteUsersResponseInternalDTO>(new InvalidOperationException("mute all failed")));
            var call = CreateCall();

            var task = call.MuteAllUsersAsync(new MuteOptions { Audio = true, ScreenShareAudio = true });

            Assert.That(task.IsFaulted, Is.True,
                "MuteAllUsersAsync must surface a failed mute request through the returned task.");
        }

        [Test]
        public void When_call_handle_invalid_expect_mute_methods_throw_before_calling_api()
        {
            var call = CreateCall();
            _client.When(c => c.ThrowIfHandleInvalid(Arg.Any<object>(), Arg.Any<int>()))
                .Do(_ => throw new InvalidOperationException("stale handle"));

            Assert.Throws<InvalidOperationException>(
                () => call.MuteAllUsersAsync(new MuteOptions { Audio = true }),
                "MuteAllUsersAsync must check handle validity before sending a request.");
            Assert.Throws<InvalidOperationException>(
                () => call.MuteUsersAsync(new[] { "user-a" }, new MuteOptions { Audio = true }),
                "MuteUsersAsync must check handle validity before sending a request.");

            _api.DidNotReceiveWithAnyArgs().MuteUsersAsync(default, default, default);
        }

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

            var realClient = (IInternalStreamVideoClient)RuntimeHelpers.GetUninitializedObject(
                typeof(StreamVideoClient));
            SetBackingField(realClient, "InternalLowLevelClient", lowLevelClient);

            var client = Substitute.For<IInternalStreamVideoClient>();
            client.InternalLowLevelClient.Returns(lowLevelClient);
            client.MuteAllUsersAsync(Arg.Any<IStreamCall>(), Arg.Any<MuteOptions>())
                .Returns(callInfo => realClient.MuteAllUsersAsync(
                    callInfo.Arg<IStreamCall>(),
                    callInfo.Arg<MuteOptions>()));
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
        private IInternalStreamVideoClient _client;
        private IStatefulModelContext _context;
    }
}
#endif
