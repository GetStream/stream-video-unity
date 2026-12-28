#if STREAM_TESTS_ENABLED
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using StreamVideo.Core;
using StreamVideo.Core.Configs;
using StreamVideo.Core.Exceptions;
using StreamVideo.Core.InternalDTO.Events;
using StreamVideo.Core.InternalDTO.Models;
using StreamVideo.Core.InternalDTO.Responses;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Core.LowLevelClient.WebSockets;
using StreamVideo.Core.Models;
using StreamVideo.Core.State;
using StreamVideo.Core.State.Caches;
using StreamVideo.Core.StatefulModels;
using StreamVideo.Libs.AppInfo;
using StreamVideo.Libs.Auth;
using StreamVideo.Libs.Http;
using StreamVideo.Libs.Logs;
using StreamVideo.Libs.NetworkMonitors;
using StreamVideo.Libs.Serialization;
using StreamVideo.Libs.Time;
using StreamVideo.Libs.Websockets;
using StreamVideo.Tests.Shared;
using UnityEngine.TestTools;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for <see cref="ReconnectScheduler"/>, <see cref="CoordinatorWebSocket"/>, and
    /// <see cref="StreamVideoLowLevelClient"/> coordinator WebSocket reconnect lifecycle (V1-020 / UNI-249).
    /// </summary>
    internal sealed class CoordinatorReconnectLifecycleTests
    {
        [SetUp]
        public void SetUp()
        {
            _currentTime = 100f;
            _timeService = Substitute.For<ITimeService>();
            _timeService.Time.Returns(_ => _currentTime);
            _networkMonitor = Substitute.For<INetworkMonitor>();
        }

        [Test]
        public void When_disconnected_expect_first_reconnect_within_one_second_and_later_attempts_at_most_five_seconds_apart()
        {
            var target = new FakeReconnectTarget();
            var samples = new Queue<double>(new[] { 0.0, 1.0, 0.5, 0.25, 0.75, 1.0, 0.5 });
            using var scheduler = new ReconnectScheduler(
                _timeService,
                _networkMonitor,
                shouldReconnect: () => true,
                randomProvider: () => samples.Count > 0 ? samples.Dequeue() : 0.5);
            scheduler.SetTarget(target);

            // Attempt 0 (sample 0.0 -> min = 0.25s)
            target.SetState(ConnectionState.Disconnected);
            Assert.That(scheduler.NextReconnectTime, Is.Not.Null,
                "First unexpected disconnect must schedule a reconnect.");
            var firstDelay = scheduler.NextReconnectTime.Value - _currentTime;
            Assert.That(firstDelay, Is.InRange(0.25, 1.0),
                "First reconnect attempt must be scheduled within [0.25s, 1.0s] (S-21).");

            // Attempt 1..6: advance clock past each scheduled time, transition through Connecting -> Disconnected
            for (var attempt = 1; attempt <= 6; attempt++)
            {
                _currentTime = (float)scheduler.NextReconnectTime.Value + 0.01f;
                target.SetState(ConnectionState.Connecting);
                Assert.That(scheduler.NextReconnectTime, Is.Null,
                    "Entering Connecting must clear the pending NextReconnectTime.");

                target.SetState(ConnectionState.Disconnected);
                Assert.That(scheduler.NextReconnectTime, Is.Not.Null,
                    $"Attempt {attempt} must schedule a reconnect time.");

                var delay = scheduler.NextReconnectTime.Value - _currentTime;
                Assert.That(delay, Is.InRange(0.25, 5.0),
                    $"Attempt {attempt} delay ({delay}s) must stay within [0.25s, 5.0s] and never jump to 64s.");
            }
        }

        [Test]
        public void When_exponential_backoff_uses_jitter_expect_distinct_delays_within_window()
        {
            var lowTarget = new FakeReconnectTarget();
            var highTarget = new FakeReconnectTarget();
            using var lowScheduler = new ReconnectScheduler(
                _timeService,
                _networkMonitor,
                shouldReconnect: () => true,
                randomProvider: () => 0.1);
            using var highScheduler = new ReconnectScheduler(
                _timeService,
                _networkMonitor,
                shouldReconnect: () => true,
                randomProvider: () => 0.9);
            lowScheduler.SetTarget(lowTarget);
            highScheduler.SetTarget(highTarget);

            lowTarget.SetState(ConnectionState.Disconnected);
            highTarget.SetState(ConnectionState.Disconnected);

            var lowDelay = lowScheduler.NextReconnectTime.Value - _currentTime;
            var highDelay = highScheduler.NextReconnectTime.Value - _currentTime;

            Assert.That(lowDelay, Is.InRange(0.25, 0.5),
                "Attempt 0 low jitter sample must stay within [0.25s, 0.5s].");
            Assert.That(highDelay, Is.InRange(0.25, 0.5),
                "Attempt 0 high jitter sample must stay within [0.25s, 0.5s].");
            Assert.That(highDelay, Is.GreaterThan(lowDelay),
                "Different jitter samples must produce distinct retry delays.");
        }

        [Test]
        public void When_repeated_drops_recover_expect_attempt_counter_resets_and_delay_does_not_accumulate()
        {
            var target = new FakeReconnectTarget();
            using var scheduler = new ReconnectScheduler(
                _timeService,
                _networkMonitor,
                shouldReconnect: () => true,
                randomProvider: () => 1.0);
            scheduler.SetTarget(target);

            // Burn 4 failed attempts so backoff reaches the 5s ceiling
            for (var i = 0; i < 4; i++)
            {
                target.SetState(ConnectionState.Disconnected);
                _currentTime = (float)scheduler.NextReconnectTime.Value + 0.01f;
                target.SetState(ConnectionState.Connecting);
            }

            // Now connect successfully
            target.SetState(ConnectionState.Connected);
            Assert.That(scheduler.NextReconnectTime, Is.Null,
                "Connecting successfully must clear NextReconnectTime.");

            // Drop again: attempt counter must have reset so the next retry is <= 0.5s (not 5s)
            _currentTime += 10f;
            target.SetState(ConnectionState.Disconnected);
            Assert.That(scheduler.NextReconnectTime, Is.Not.Null,
                "Disconnect after a prior recovery must schedule a reconnect.");
            var delayAfterRecovery = scheduler.NextReconnectTime.Value - _currentTime;
            Assert.That(delayAfterRecovery, Is.InRange(0.25, 0.5),
                "Repeated drops after a successful connect must reset the attempt counter and retry within <= 1s.");
        }

        [UnityTest]
        public IEnumerator When_coordinator_disconnects_after_explicit_disconnect_and_relogin_expect_auto_reconnect_restored()
            => When_coordinator_disconnects_after_explicit_disconnect_and_relogin_expect_auto_reconnect_restored_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_coordinator_reconnects_during_active_call_expect_active_call_state_refreshed()
            => When_coordinator_reconnects_during_active_call_expect_active_call_state_refreshed_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_initial_connect_drops_before_connection_ok_expect_no_background_reconnect_scheduled()
            => When_initial_connect_drops_before_connection_ok_expect_no_background_reconnect_scheduled_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_reconnect_attempt_fails_in_websocket_connect_expect_stays_in_wait_to_reconnect_and_recovers()
            => When_reconnect_attempt_fails_in_websocket_connect_expect_stays_in_wait_to_reconnect_and_recovers_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_network_online_fires_before_login_or_after_dispose_expect_no_reconnect_scheduled()
            => When_network_online_fires_before_login_or_after_dispose_expect_no_reconnect_scheduled_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_coordinator_reconnects_while_call_not_active_expect_no_refresh_request()
            => When_coordinator_reconnects_while_call_not_active_expect_no_refresh_request_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_connection_ok_never_arrives_expect_timeout_and_no_background_reconnect()
            => When_connection_ok_never_arrives_expect_timeout_and_no_background_reconnect_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_socket_open_hangs_expect_timeout()
            => When_socket_open_hangs_expect_timeout_Async().RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_connection_ok_is_queued_when_deadline_passes_expect_connected()
            => When_connection_ok_is_queued_when_deadline_passes_expect_connected_Async().RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_caller_cancels_while_waiting_for_connection_ok_expect_cancelled_and_disconnected()
            => When_caller_cancels_while_waiting_for_connection_ok_expect_cancelled_and_disconnected_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_server_rejects_connect_with_connection_error_expect_stream_api_exception()
            => When_server_rejects_connect_with_connection_error_expect_stream_api_exception_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_error_message_arrives_after_connected_expect_connection_kept()
            => When_error_message_arrives_after_connected_expect_connection_kept_Async().RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_background_reconnect_times_out_expect_next_reconnect_scheduled_and_recovers()
            => When_background_reconnect_times_out_expect_next_reconnect_scheduled_and_recovers_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_background_reconnect_is_rejected_with_connection_error_expect_reconnect_stopped_and_relogin_recovers()
            => When_background_reconnect_is_rejected_with_connection_error_expect_reconnect_stopped_and_relogin_recovers_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_background_reconnect_receives_rate_limit_error_expect_retries_and_recovers()
            => When_background_reconnect_receives_rate_limit_error_expect_retries_and_recovers_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_background_reconnect_is_rejected_with_expired_token_and_token_provider_set_expect_token_refreshed_and_reconnected()
            => When_background_reconnect_is_rejected_with_expired_token_and_token_provider_set_expect_token_refreshed_and_reconnected_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_token_provider_fails_during_background_reconnect_expect_next_attempt_scheduled_and_recovers()
            => When_token_provider_fails_during_background_reconnect_expect_next_attempt_scheduled_and_recovers_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_expired_token_error_arrives_after_connected_with_token_provider_expect_reconnect_with_refreshed_token()
            => When_expired_token_error_arrives_after_connected_with_token_provider_expect_reconnect_with_refreshed_token_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_expired_token_error_arrives_after_connected_without_token_provider_expect_connection_kept()
            => When_expired_token_error_arrives_after_connected_without_token_provider_expect_connection_kept_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_token_provider_returns_same_rejected_token_during_reconnect_expect_reconnect_stopped()
            => When_token_provider_returns_same_rejected_token_during_reconnect_expect_reconnect_stopped_Async()
                .RunAsIEnumerator();

        [UnityTest]
        public IEnumerator When_refreshed_token_is_rejected_with_expired_token_during_reconnect_expect_reconnect_stopped()
            => When_refreshed_token_is_rejected_with_expired_token_during_reconnect_expect_reconnect_stopped_Async()
                .RunAsIEnumerator();

        private async Task When_connection_ok_never_arrives_expect_timeout_and_no_background_reconnect_Async()
        {
            using var harness = new CoordinatorClientHarness(_timeService, _networkMonitor, () => _currentTime);
            harness.AutoRespondWithConnectionOk = false;

            var connectTask = harness.Client.ConnectUserAsync("api-key", "user-1", "dev-token");
            harness.Client.Update();

            _currentTime += CoordinatorWebSocket.DefaultConnectTimeoutSeconds - 0.1f;
            harness.Client.Update();
            Assert.That(connectTask.IsCompleted, Is.False,
                "Connect must still be pending before the connect timeout elapses.");

            _currentTime += 0.2f;
            harness.Client.Update();
            await Task.Yield();

            Assert.That(connectTask.IsFaulted, Is.True,
                "Connect must fail once the connect timeout elapses without connection.ok.");
            Assert.That(connectTask.Exception?.InnerException, Is.InstanceOf<TimeoutException>(),
                "A connect that never receives connection.ok must fail with TimeoutException.");
            Assert.That(harness.Client.ConnectionState, Is.EqualTo(ConnectionState.Disconnected),
                "A timed-out caller-initiated connect must leave the client Disconnected.");

            _currentTime += 5.0f;
            harness.Client.Update();
            Assert.That(harness.Client.ConnectionState, Is.EqualTo(ConnectionState.Disconnected),
                "A timed-out caller-initiated connect must not schedule a background reconnect.");

            harness.AutoRespondWithConnectionOk = true;
            await harness.ConnectUserAsync("conn-retry");
            Assert.That(harness.Client.ConnectionState, Is.EqualTo(ConnectionState.Connected),
                "A connect retried after a timeout must succeed.");
        }

        private async Task When_socket_open_hangs_expect_timeout_Async()
        {
            using var harness = new CoordinatorClientHarness(_timeService, _networkMonitor, () => _currentTime);
            harness.HangNextSocketConnect = true;

            var connectTask = harness.Client.ConnectUserAsync("api-key", "user-1", "dev-token");
            harness.Client.Update();

            _currentTime += CoordinatorWebSocket.DefaultConnectTimeoutSeconds + 0.1f;
            harness.Client.Update();

            try
            {
                await connectTask;
                Assert.Fail("A socket open that never completes must fail the connect.");
            }
            catch (TimeoutException)
            {
            }

            Assert.That(harness.Client.ConnectionState, Is.EqualTo(ConnectionState.Disconnected),
                "A connect that timed out while opening the socket must leave the client Disconnected.");
        }

        private async Task When_connection_ok_is_queued_when_deadline_passes_expect_connected_Async()
        {
            using var harness = new CoordinatorClientHarness(_timeService, _networkMonitor, () => _currentTime);
            harness.AutoRespondWithConnectionOk = false;

            var connectTask = harness.Client.ConnectUserAsync("api-key", "user-1", "dev-token");
            harness.Client.Update();

            harness.EnqueueConnectionOk();
            _currentTime += CoordinatorWebSocket.DefaultConnectTimeoutSeconds + 0.1f;
            harness.Client.Update();

            Assert.That(harness.LastConnectCancellationToken.IsCancellationRequested, Is.False,
                "Receiving connection.ok must clear the connect timeout before TryTimeOutPendingConnect cancels the socket token.");

            await connectTask;
            Assert.That(harness.Client.ConnectionState, Is.EqualTo(ConnectionState.Connected),
                "A connection.ok processed in the frame the deadline passes must win over the timeout.");
        }

        private async Task When_caller_cancels_while_waiting_for_connection_ok_expect_cancelled_and_disconnected_Async()
        {
            using var harness = new CoordinatorClientHarness(_timeService, _networkMonitor, () => _currentTime);
            harness.AutoRespondWithConnectionOk = false;
            using var cts = new CancellationTokenSource();

            var connectTask = harness.Client.ConnectUserAsync("api-key", "user-1", "dev-token", cts.Token);
            harness.Client.Update();
            Assert.That(connectTask.IsCompleted, Is.False,
                "Connect must be pending while waiting for connection.ok.");

            cts.Cancel();

            try
            {
                await connectTask;
                Assert.Fail("Cancelling the caller token must cancel the pending connect.");
            }
            catch (OperationCanceledException)
            {
            }

            Assert.That(harness.Client.ConnectionState, Is.EqualTo(ConnectionState.Disconnected),
                "A cancelled connect must leave the client Disconnected.");
        }

        private async Task When_server_rejects_connect_with_connection_error_expect_stream_api_exception_Async()
        {
            using var harness = new CoordinatorClientHarness(_timeService, _networkMonitor, () => _currentTime);
            harness.AutoRespondWithConnectionOk = false;

            var connectTask = harness.Client.ConnectUserAsync("api-key", "user-1", "invalid-token");
            harness.Client.Update();

            harness.EnqueueConnectionError(new APIErrorInternalDTO
            {
                Code = 40,
                StatusCode = 401,
                Message = "Token signature is invalid",
            });
            harness.Client.Update();

            try
            {
                await connectTask;
                Assert.Fail("A connection.error before connection.ok must fail the connect.");
            }
            catch (StreamApiException e)
            {
                Assert.That(e.Code, Is.EqualTo(40),
                    "The exception must carry the error code returned by the server.");
                Assert.That(e.StatusCode, Is.EqualTo(401),
                    "The exception must carry the HTTP status code returned by the server.");
            }

            Assert.That(harness.Client.ConnectionState, Is.EqualTo(ConnectionState.Disconnected),
                "A rejected connect must leave the client Disconnected.");
        }

        private async Task When_error_message_arrives_after_connected_expect_connection_kept_Async()
        {
            using var harness = new CoordinatorClientHarness(_timeService, _networkMonitor, () => _currentTime);
            await harness.ConnectUserAsync("conn-1");

            harness.EnqueueConnectionError(new APIErrorInternalDTO { Code = 4, Message = "Some error" });
            harness.Client.Update();

            Assert.That(harness.Client.ConnectionState, Is.EqualTo(ConnectionState.Connected),
                "An error message received after connection.ok must not drop the connection.");
        }

        private async Task When_background_reconnect_times_out_expect_next_reconnect_scheduled_and_recovers_Async()
        {
            using var harness = new CoordinatorClientHarness(_timeService, _networkMonitor, () => _currentTime);
            await harness.ConnectUserAsync("conn-1");

            harness.AutoRespondWithConnectionOk = false;
            harness.SimulateUnexpectedCoordinatorDrop();
            harness.Client.Update();
            Assert.That(harness.Client.ConnectionState, Is.EqualTo(ConnectionState.WaitToReconnect),
                "Unexpected drop must schedule a reconnect.");

            _currentTime += 1.0f;
            harness.Client.Update();
            Assert.That(harness.Client.ConnectionState, Is.EqualTo(ConnectionState.Connecting),
                "The scheduled reconnect must start connecting.");

            _currentTime += CoordinatorWebSocket.DefaultConnectTimeoutSeconds + 0.1f;
            harness.Client.Update();
            await Task.Yield();

            Assert.That(harness.Client.ConnectionState, Is.EqualTo(ConnectionState.WaitToReconnect),
                "A timed-out background reconnect must schedule the next attempt instead of staying Connecting.");

            harness.AutoRespondWithConnectionOk = true;
            harness.NextConnectionId = "conn-2";
            _currentTime += 6.0f;
            harness.Client.Update();
            harness.Client.Update();

            Assert.That(harness.Client.ConnectionState, Is.EqualTo(ConnectionState.Connected),
                "The coordinator must recover on the attempt after a timed-out reconnect.");
        }

        private async Task When_background_reconnect_is_rejected_with_connection_error_expect_reconnect_stopped_and_relogin_recovers_Async()
        {
            using var harness = new CoordinatorClientHarness(_timeService, _networkMonitor, () => _currentTime);
            await harness.ConnectUserAsync("conn-1");

            harness.AutoRespondWithConnectionOk = false;
            harness.SimulateUnexpectedCoordinatorDrop();
            harness.Client.Update();
            Assert.That(harness.Client.ConnectionState, Is.EqualTo(ConnectionState.WaitToReconnect),
                "Unexpected drop must schedule a reconnect.");

            _currentTime += 1.0f;
            harness.Client.Update();
            Assert.That(harness.Client.ConnectionState, Is.EqualTo(ConnectionState.Connecting),
                "The scheduled reconnect must start connecting.");

            harness.EnqueueConnectionError(new APIErrorInternalDTO
            {
                Code = 40,
                StatusCode = 401,
                Message = "Token is expired",
            });
            harness.Client.Update();
            await Task.Yield();

            Assert.That(harness.Client.ConnectionState, Is.EqualTo(ConnectionState.Disconnected),
                "An auth rejection during background reconnect must stop the scheduler and leave the client Disconnected.");

            _currentTime += 10.0f;
            harness.Client.Update();
            _networkMonitor.NetworkAvailabilityChanged += Raise.Event<NetworkAvailabilityChangedEventHandler>(true);
            harness.Client.Update();
            Assert.That(harness.Client.ConnectionState, Is.EqualTo(ConnectionState.Disconnected),
                "A rejected token must not be retried in the background.");

            harness.AutoRespondWithConnectionOk = true;
            await harness.ConnectUserAsync("conn-2");
            Assert.That(harness.Client.ConnectionState, Is.EqualTo(ConnectionState.Connected),
                "A later ConnectUserAsync with fresh credentials must succeed.");
        }

        private async Task When_background_reconnect_receives_rate_limit_error_expect_retries_and_recovers_Async()
        {
            using var harness = new CoordinatorClientHarness(_timeService, _networkMonitor, () => _currentTime);
            await harness.ConnectUserAsync("conn-1");

            harness.AutoRespondWithConnectionOk = false;
            harness.SimulateUnexpectedCoordinatorDrop();
            harness.Client.Update();

            _currentTime += 1.0f;
            harness.Client.Update();
            Assert.That(harness.Client.ConnectionState, Is.EqualTo(ConnectionState.Connecting),
                "The scheduled reconnect must start connecting.");

            harness.EnqueueConnectionError(new APIErrorInternalDTO
            {
                Code = StreamApiException.RateLimitErrorStreamCode,
                StatusCode = StreamApiException.RateLimitErrorHttpStatusCode,
                Message = "Too many requests",
            });
            harness.Client.Update();
            await Task.Yield();

            Assert.That(harness.Client.ConnectionState, Is.EqualTo(ConnectionState.WaitToReconnect),
                "A transient rate-limit error during background reconnect must schedule the next retry.");

            _currentTime += 3.0f;
            harness.Client.Update();
            Assert.That(harness.Client.ConnectionState, Is.EqualTo(ConnectionState.Connecting),
                "The next retry after a rate-limit error must start connecting.");

            harness.EnqueueConnectionError(new APIErrorInternalDTO
            {
                Code = 4,
                Message = "Transient error without StatusCode",
            });
            harness.Client.Update();
            await Task.Yield();

            Assert.That(harness.Client.ConnectionState, Is.EqualTo(ConnectionState.WaitToReconnect),
                "A connection.error that omits StatusCode must not stop background reconnect.");

            harness.AutoRespondWithConnectionOk = true;
            harness.NextConnectionId = "conn-2";
            _currentTime += 6.0f;
            harness.Client.Update();
            harness.Client.Update();

            Assert.That(harness.Client.ConnectionState, Is.EqualTo(ConnectionState.Connected),
                "The coordinator must recover on the retry after transient errors.");
        }

        private async Task When_background_reconnect_is_rejected_with_expired_token_and_token_provider_set_expect_token_refreshed_and_reconnected_Async()
        {
            using var harness = new CoordinatorClientHarness(_timeService, _networkMonitor, () => _currentTime);
            var tokenProvider = new FakeTokenProvider();
            await harness.ConnectUserAsync("conn-1", tokenProvider);
            harness.Client.RtcSession.ActiveCall = harness.CreateActiveCall("default", "call-1");
            harness.Client.RtcSession.CallState = CallingState.Joined;

            harness.AutoRespondWithConnectionOk = false;
            harness.SimulateUnexpectedCoordinatorDrop();
            harness.Client.Update();

            _currentTime += 1.0f;
            harness.Client.Update();
            Assert.That(harness.Client.ConnectionState, Is.EqualTo(ConnectionState.Connecting),
                "The scheduled reconnect must start connecting.");

            harness.EnqueueConnectionError(ExpiredTokenError);
            harness.Client.Update();
            await Task.Yield();

            Assert.That(harness.Client.ConnectionState, Is.EqualTo(ConnectionState.WaitToReconnect),
                "An expired token during background reconnect with a token provider must schedule the next attempt.");
            Assert.That(tokenProvider.CallCount, Is.EqualTo(1),
                "The token must be refreshed right before the next attempt, not when it is rejected.");

            harness.AutoRespondWithConnectionOk = true;
            harness.NextConnectionId = "conn-2";
            _currentTime += 6.0f;
            harness.Client.Update();
            harness.Client.Update();

            Assert.That(harness.Client.ConnectionState, Is.EqualTo(ConnectionState.Connected),
                "The coordinator must reconnect with the refreshed token.");
            Assert.That(tokenProvider.CallCount, Is.EqualTo(2),
                "The token provider must be called once for the rejected token.");
            Assert.That(harness.SentAuthTokens.Last(), Is.EqualTo("token-2"),
                "The reconnect must authenticate with the refreshed token.");
            Assert.That(harness.Client.RtcSession.CallState, Is.EqualTo(CallingState.Joined),
                "Refreshing the coordinator token must not disturb the active call.");
        }

        private async Task When_token_provider_fails_during_background_reconnect_expect_next_attempt_scheduled_and_recovers_Async()
        {
            using var harness = new CoordinatorClientHarness(_timeService, _networkMonitor, () => _currentTime);
            var tokenProvider = new FakeTokenProvider(callNumber => callNumber == 2
                ? Task.FromException<string>(new InvalidOperationException("Token backend unavailable"))
                : Task.FromResult($"token-{callNumber}"));
            await harness.ConnectUserAsync("conn-1", tokenProvider);

            harness.AutoRespondWithConnectionOk = false;
            harness.SimulateUnexpectedCoordinatorDrop();
            harness.Client.Update();

            _currentTime += 1.0f;
            harness.Client.Update();
            harness.EnqueueConnectionError(ExpiredTokenError);
            harness.Client.Update();
            await Task.Yield();

            harness.AutoRespondWithConnectionOk = true;
            harness.NextConnectionId = "conn-2";
            _currentTime += 6.0f;
            harness.Client.Update();
            await Task.Yield();

            Assert.That(tokenProvider.CallCount, Is.EqualTo(2),
                "The next reconnect attempt must ask the token provider for a new token.");
            Assert.That(harness.Client.ConnectionState, Is.EqualTo(ConnectionState.WaitToReconnect),
                "A token provider failure during background reconnect must schedule another attempt instead of giving up.");
            Assert.That(harness.SentAuthTokens.Count, Is.EqualTo(2),
                "An attempt whose token refresh failed must not authenticate with the rejected token.");

            _currentTime += 6.0f;
            harness.Client.Update();
            harness.Client.Update();

            Assert.That(harness.Client.ConnectionState, Is.EqualTo(ConnectionState.Connected),
                "The coordinator must recover once the token provider succeeds.");
            Assert.That(harness.SentAuthTokens.Last(), Is.EqualTo("token-3"),
                "The recovered connection must use the token from the successful provider call.");
        }

        private async Task When_expired_token_error_arrives_after_connected_with_token_provider_expect_reconnect_with_refreshed_token_Async()
        {
            using var harness = new CoordinatorClientHarness(_timeService, _networkMonitor, () => _currentTime);
            var tokenProvider = new FakeTokenProvider();
            await harness.ConnectUserAsync("conn-1", tokenProvider);

            harness.NextConnectionId = "conn-2";
            harness.EnqueueConnectionError(ExpiredTokenError);
            harness.Client.Update();

            Assert.That(harness.Client.ConnectionState, Is.EqualTo(ConnectionState.WaitToReconnect),
                "An expired token error after connect must drop the coordinator socket and schedule a reconnect.");

            _currentTime += 1.0f;
            harness.Client.Update();
            harness.Client.Update();
            await Task.Yield();

            Assert.That(harness.Client.ConnectionState, Is.EqualTo(ConnectionState.Connected),
                "The coordinator must reconnect after the expired token error.");
            Assert.That(tokenProvider.CallCount, Is.EqualTo(2),
                "The token provider must be called once for the expired token.");
            Assert.That(harness.SentAuthTokens.Last(), Is.EqualTo("token-2"),
                "The reconnect must authenticate with the refreshed token.");
            Assert.That(((IConnectionProvider)harness.Client).ConnectionId, Is.EqualTo("conn-2"),
                "The client must use the connection id of the new socket.");
        }

        private async Task When_expired_token_error_arrives_after_connected_without_token_provider_expect_connection_kept_Async()
        {
            using var harness = new CoordinatorClientHarness(_timeService, _networkMonitor, () => _currentTime);
            await harness.ConnectUserAsync("conn-1");

            harness.EnqueueConnectionError(ExpiredTokenError);
            harness.Client.Update();

            Assert.That(harness.Client.ConnectionState, Is.EqualTo(ConnectionState.Connected),
                "Without a token provider an expired token error after connect must keep the connection.");
        }

        private async Task When_token_provider_returns_same_rejected_token_during_reconnect_expect_reconnect_stopped_Async()
        {
            using var harness = new CoordinatorClientHarness(_timeService, _networkMonitor, () => _currentTime);
            var tokenProvider = new FakeTokenProvider(_ => Task.FromResult("token-1"));
            await harness.ConnectUserAsync("conn-1", tokenProvider);

            harness.AutoRespondWithConnectionOk = false;
            harness.SimulateUnexpectedCoordinatorDrop();
            harness.Client.Update();

            _currentTime += 1.0f;
            harness.Client.Update();
            harness.EnqueueConnectionError(ExpiredTokenError);
            harness.Client.Update();
            await Task.Yield();

            Assert.That(harness.Client.ConnectionState, Is.EqualTo(ConnectionState.WaitToReconnect),
                "The first expired token error must schedule a reconnect to refresh the token.");

            _currentTime += 6.0f;
            harness.Client.Update();
            await Task.Yield();

            Assert.That(tokenProvider.CallCount, Is.EqualTo(2),
                "The reconnect attempt must query the token provider once.");
            Assert.That(harness.Client.ConnectionState, Is.EqualTo(ConnectionState.Disconnected),
                "Returning the same rejected token must stop the reconnect scheduler and leave the client Disconnected.");
            Assert.That(harness.SentAuthTokens.Count, Is.EqualTo(2),
                "The already-rejected token must not be sent again after the refresh returns it unchanged.");

            _currentTime += 10.0f;
            harness.Client.Update();
            await Task.Yield();

            Assert.That(tokenProvider.CallCount, Is.EqualTo(2),
                "No further provider calls may be made after the reconnect scheduler stops.");
        }

        private async Task When_refreshed_token_is_rejected_with_expired_token_during_reconnect_expect_reconnect_stopped_Async()
        {
            using var harness = new CoordinatorClientHarness(_timeService, _networkMonitor, () => _currentTime);
            var tokenProvider = new FakeTokenProvider();
            await harness.ConnectUserAsync("conn-1", tokenProvider);

            harness.AutoRespondWithConnectionOk = false;
            harness.SimulateUnexpectedCoordinatorDrop();
            harness.Client.Update();

            _currentTime += 1.0f;
            harness.Client.Update();
            harness.EnqueueConnectionError(ExpiredTokenError);
            harness.Client.Update();
            await Task.Yield();

            _currentTime += 6.0f;
            harness.Client.Update();
            harness.EnqueueConnectionError(ExpiredTokenError);
            harness.Client.Update();
            await Task.Yield();

            Assert.That(tokenProvider.CallCount, Is.EqualTo(2),
                "The reconnect attempt must refresh the token once before sending it.");
            Assert.That(harness.SentAuthTokens.Last(), Is.EqualTo("token-2"),
                "The reconnect attempt must send the refreshed token.");
            Assert.That(harness.Client.ConnectionState, Is.EqualTo(ConnectionState.Disconnected),
                "When the freshly refreshed token is also rejected with code 40, the reconnect scheduler must stop.");

            _currentTime += 10.0f;
            harness.Client.Update();
            await Task.Yield();

            Assert.That(tokenProvider.CallCount, Is.EqualTo(2),
                "No further provider calls may be made after a refreshed token is rejected.");
        }

        private async Task When_reconnect_attempt_fails_in_websocket_connect_expect_stays_in_wait_to_reconnect_and_recovers_Async()
        {
            using var harness = new CoordinatorClientHarness(_timeService, _networkMonitor, () => _currentTime);
            await harness.ConnectUserAsync("conn-1");

            var disconnectedEvents = 0;
            harness.Client.Disconnected += () => disconnectedEvents++;

            // Drop the active coordinator connection
            harness.SimulateUnexpectedCoordinatorDrop();
            harness.Client.Update();
            Assert.That(harness.Client.ConnectionState, Is.EqualTo(ConnectionState.WaitToReconnect),
                "Unexpected drop must schedule a reconnect.");
            Assert.That(disconnectedEvents, Is.EqualTo(1),
                "Initial drop must fire Disconnected once.");

            // First reconnect attempt throws WebSocketException and raises ConnectionFailed (as WebsocketClient does)
            harness.FailNextSocketConnect = true;
            _currentTime += 1.0f;
            harness.Client.Update();
            await Task.Yield();

            Assert.That(harness.Client.ConnectionState, Is.EqualTo(ConnectionState.WaitToReconnect),
                "Failed reconnect attempt must schedule the next retry and enter WaitToReconnect.");
            Assert.That(disconnectedEvents, Is.EqualTo(2),
                "Failed reconnect attempt must fire Disconnected once.");

            // Next frame Update() must NOT process a stale _websocketConnectionFailed flag
            _currentTime += 0.02f;
            harness.Client.Update();
            Assert.That(harness.Client.ConnectionState, Is.EqualTo(ConnectionState.WaitToReconnect),
                "Subsequent Update() must keep ConnectionState in WaitToReconnect and not clobber it to Disconnected.");
            Assert.That(disconnectedEvents, Is.EqualTo(2),
                "Subsequent Update() must not fire a duplicate Disconnected event for the same failed attempt.");

            // Advance past the second retry window and verify recovery
            harness.NextConnectionId = "conn-2";
            _currentTime += 3.0f;
            harness.Client.Update();
            harness.Client.Update();

            Assert.That(harness.Client.ConnectionState, Is.EqualTo(ConnectionState.Connected),
                "Coordinator must recover on the next scheduled retry after a failed WebSocket connect.");
        }

        private async Task When_network_online_fires_before_login_or_after_dispose_expect_no_reconnect_scheduled_Async()
        {
            var harness = new CoordinatorClientHarness(_timeService, _networkMonitor, () => _currentTime);

            // Firing network online before ConnectUserAsync must NOT schedule a reconnect
            _networkMonitor.NetworkAvailabilityChanged += Raise.Event<NetworkAvailabilityChangedEventHandler>(true);
            harness.Client.Update();
            Assert.That(harness.Client.ConnectionState, Is.EqualTo(ConnectionState.Disconnected),
                "Network online event before initial login must not schedule a reconnect.");

            await harness.ConnectUserAsync("conn-1");
            harness.Dispose();
            Assert.That(harness.Client.ConnectionState, Is.EqualTo(ConnectionState.Closing),
                "Disposing the client must transition ConnectionState to Closing.");

            // Firing network online after Dispose must NOT transition out of Closing
            _networkMonitor.NetworkAvailabilityChanged += Raise.Event<NetworkAvailabilityChangedEventHandler>(true);
            Assert.That(harness.Client.ConnectionState, Is.EqualTo(ConnectionState.Closing),
                "Network online event after Dispose must not schedule a reconnect or leave Closing state.");
        }

        private async Task When_coordinator_reconnects_while_call_not_active_expect_no_refresh_request_Async()
        {
            using var harness = new CoordinatorClientHarness(_timeService, _networkMonitor, () => _currentTime);
            await harness.ConnectUserAsync("conn-1");

            // Simulate a leftover ActiveCall reference after an aborted/failed join (CallState = Unknown)
            harness.Client.RtcSession.ActiveCall = harness.CreateActiveCall("default", "call-inactive");
            harness.Client.RtcSession.CallState = CallingState.Unknown;

            harness.SimulateUnexpectedCoordinatorDrop();
            harness.Client.Update();

            _currentTime += 1.0f;
            harness.NextConnectionId = "conn-2";
            harness.Client.Update();
            harness.Client.Update();
            await Task.Yield();

            Assert.That(harness.Client.ConnectionState, Is.EqualTo(ConnectionState.Connected),
                "Coordinator must reconnect.");
            Assert.That(harness.GetCallRequestCount, Is.EqualTo(0),
                "Coordinator reconnect must not fetch call state when RtcSession is not in an active call state.");
        }

        private async Task When_initial_connect_drops_before_connection_ok_expect_no_background_reconnect_scheduled_Async()
        {
            using var harness = new CoordinatorClientHarness(_timeService, _networkMonitor, () => _currentTime);
            harness.AutoRespondWithConnectionOk = false;

            var failedConnectTask = harness.Client.ConnectUserAsync("api-key", "user-1", "dev-token");
            Assert.That(harness.Client.ConnectionState, Is.EqualTo(ConnectionState.Connecting),
                "Client must be Connecting while waiting for connection.ok.");

            // Drop the socket before connection.ok arrives
            harness.SimulateUnexpectedCoordinatorDrop();
            harness.Client.Update();

            try
            {
                await failedConnectTask;
                Assert.Fail("Socket drop before connection.ok must cancel the pending ConnectUserAsync.");
            }
            catch (TaskCanceledException)
            {
            }

            Assert.That(harness.Client.ConnectionState, Is.EqualTo(ConnectionState.Disconnected),
                "Failed initial connect must leave ConnectionState as Disconnected, not WaitToReconnect.");

            // Advance time: must NOT auto-reconnect in the background
            _currentTime += 5.0f;
            harness.Client.Update();
            Assert.That(harness.Client.ConnectionState, Is.EqualTo(ConnectionState.Disconnected),
                "Failed initial connect must not schedule a background auto-reconnect.");

            // Caller retries ConnectUserAsync and succeeds
            harness.AutoRespondWithConnectionOk = true;
            await harness.ConnectUserAsync("conn-retry");
            Assert.That(harness.Client.ConnectionState, Is.EqualTo(ConnectionState.Connected),
                "Subsequent caller-initiated ConnectUserAsync must succeed cleanly.");
        }

        private async Task When_coordinator_disconnects_after_explicit_disconnect_and_relogin_expect_auto_reconnect_restored_Async()
        {
            using var harness = new CoordinatorClientHarness(_timeService, _networkMonitor, () => _currentTime);

            // 1. Initial login
            await harness.ConnectUserAsync("conn-1");
            Assert.That(harness.Client.ConnectionState, Is.EqualTo(ConnectionState.Connected),
                "Client must be Connected after initial ConnectUserAsync.");

            // 2. Explicit user disconnect (or token-expiry DisconnectAsync)
            await harness.Client.DisconnectAsync();
            Assert.That(harness.Client.ConnectionState, Is.EqualTo(ConnectionState.Disconnected),
                "Explicit DisconnectAsync must leave ConnectionState as Disconnected, not WaitToReconnect.");

            // Advance time while explicitly disconnected: must NOT auto-reconnect
            _currentTime += 10f;
            harness.Client.Update();
            Assert.That(harness.Client.ConnectionState, Is.EqualTo(ConnectionState.Disconnected),
                "Coordinator must stay disconnected after an explicit user DisconnectAsync.");

            // 3. Re-login on the same client instance
            await harness.ConnectUserAsync("conn-2");
            Assert.That(harness.Client.ConnectionState, Is.EqualTo(ConnectionState.Connected),
                "Client must reconnect on explicit ConnectUserAsync after a prior DisconnectAsync.");

            // 4. Unexpected coordinator drop after re-login
            harness.SimulateUnexpectedCoordinatorDrop();
            harness.Client.Update();
            Assert.That(harness.Client.ConnectionState, Is.EqualTo(ConnectionState.WaitToReconnect),
                "Unexpected coordinator drop after re-login must schedule an automatic reconnect.");

            // Advance time by 1s (first attempt is scheduled in [0.25s, 0.5s])
            _currentTime += 1.0f;
            harness.NextConnectionId = "conn-3";
            harness.Client.Update();
            harness.Client.Update();

            Assert.That(harness.Client.ConnectionState, Is.EqualTo(ConnectionState.Connected),
                "Coordinator must automatically reconnect within 1 second after an unexpected drop following re-login.");
            Assert.That(((IConnectionProvider)harness.Client).ConnectionId, Is.EqualTo("conn-3"),
                "Coordinator must update ConnectionId from the reconnected session.");
        }

        private async Task When_coordinator_reconnects_during_active_call_expect_active_call_state_refreshed_Async()
        {
            using var harness = new CoordinatorClientHarness(_timeService, _networkMonitor, () => _currentTime);
            await harness.ConnectUserAsync("conn-initial");

            var activeCall = harness.CreateActiveCall("default", "call-42");
            harness.Client.RtcSession.ActiveCall = activeCall;
            harness.Client.RtcSession.CallState = CallingState.Joined;

            Assert.That(activeCall.Recording, Is.False,
                "Active call Recording should initially be false before coordinator reconnect refresh.");

            // Configure GetCall response with updated state (Recording = true and custom data)
            harness.RefreshedCallResponse = new GetCallResponseInternalDTO
            {
                Call = new CallResponseInternalDTO
                {
                    Cid = "default:call-42",
                    Type = "default",
                    Id = "call-42",
                    Recording = true,
                    Backstage = true,
                    Custom = new Dictionary<string, object> { ["topic"] = "recovered" }
                },
                Members = new List<MemberResponseInternalDTO>(),
                OwnCapabilities = new List<OwnCapabilityInternalEnumDTO>()
            };

            // Simulate coordinator WebSocket drop mid-call
            harness.SimulateUnexpectedCoordinatorDrop();
            harness.Client.Update();

            Assert.That(harness.Client.ConnectionState, Is.EqualTo(ConnectionState.WaitToReconnect),
                "Coordinator drop mid-call must enter WaitToReconnect.");
            Assert.That(harness.Client.RtcSession.CallState, Is.EqualTo(CallingState.Joined),
                "Coordinator WebSocket drop must not disturb the active RtcSession CallingState.");

            // Advance clock by 1s so the scheduled reconnect fires and receives connection.ok
            _currentTime += 1.0f;
            harness.NextConnectionId = "conn-recovered";
            harness.Client.Update();
            harness.Client.Update();

            await Task.Yield();

            Assert.That(harness.Client.ConnectionState, Is.EqualTo(ConnectionState.Connected),
                "Coordinator WebSocket must be Connected after reconnect.");
            Assert.That(harness.GetCallRequestCount, Is.EqualTo(1),
                "Reconnecting the coordinator while a call is active must fetch the active call state once.");
            Assert.That(harness.LastGetCallUri?.ToString(), Does.Contain("/video/call/default/call-42"),
                "Active call refresh must request the active call's type and id.");
            Assert.That(harness.LastGetCallUri?.ToString(), Does.Contain("connection_id=conn-recovered"),
                "Active call refresh must use the new coordinator connection_id.");
            Assert.That(activeCall.Recording, Is.True,
                "Active call Recording state must be updated from the GetCall response after coordinator reconnect.");
            Assert.That(activeCall.Backstage, Is.True,
                "Active call Backstage state must be updated from the GetCall response after coordinator reconnect.");
            Assert.That(activeCall.CustomData.Get<string>("topic"), Is.EqualTo("recovered"),
                "Active call CustomData must be refreshed after coordinator reconnect.");
            Assert.That(harness.Client.RtcSession.CallState, Is.EqualTo(CallingState.Joined),
                "Refreshing the active call on coordinator reconnect must leave RtcSession CallState Joined.");
        }

        private static APIErrorInternalDTO ExpiredTokenError => new APIErrorInternalDTO
        {
            Code = 40,
            StatusCode = 401,
            Message = "Token is expired",
        };

        private float _currentTime;
        private ITimeService _timeService;
        private INetworkMonitor _networkMonitor;

        private sealed class FakeReconnectTarget : IReconnectTarget
        {
            public event ConnectionStateChangeHandler ConnectionStateChanged;
            public ConnectionState ConnectionState { get; private set; }

            public void SetState(ConnectionState nextState)
            {
                var previous = ConnectionState;
                ConnectionState = nextState;
                ConnectionStateChanged?.Invoke(previous, nextState);
            }
        }

        private sealed class CoordinatorClientHarness : IDisposable
        {
            public StreamVideoLowLevelClient Client { get; }
            public string NextConnectionId { get; set; } = "conn-1";
            public bool AutoRespondWithConnectionOk { get; set; } = true;
            public bool FailNextSocketConnect { get; set; }
            public bool HangNextSocketConnect { get; set; }
            public APIErrorInternalDTO NextConnectionError { get; set; }
            public CancellationToken LastConnectCancellationToken { get; private set; }
            public GetCallResponseInternalDTO RefreshedCallResponse { get; set; }
            public int GetCallRequestCount { get; private set; }
            public Uri LastGetCallUri { get; private set; }
            public List<string> SentAuthTokens { get; } = new List<string>();

            public CoordinatorClientHarness(
                ITimeService timeService,
                INetworkMonitor networkMonitor,
                Func<float> currentTime)
            {
                _currentTime = currentTime;
                _wsMessages = new Queue<byte[]>();

                _coordinatorWsClient = Substitute.For<IWebsocketClient>();
                _coordinatorWsClient.ConnectAsync(Arg.Any<Uri>(), Arg.Any<CancellationToken>())
                    .Returns(call =>
                    {
                        LastConnectCancellationToken = call.Arg<CancellationToken>();

                        if (HangNextSocketConnect)
                        {
                            HangNextSocketConnect = false;
                            return Task.Delay(Timeout.Infinite, call.Arg<CancellationToken>());
                        }

                        if (FailNextSocketConnect)
                        {
                            FailNextSocketConnect = false;
                            _wsConnected = false;
                            _coordinatorWsClient.ConnectionFailed += Raise.Event<Action>();
                            return Task.FromException(new WebSocketException("Simulated connect failure"));
                        }

                        _wsConnected = true;
                        return Task.CompletedTask;
                    });
                _coordinatorWsClient.DisconnectAsync(Arg.Any<WebSocketCloseStatus>(), Arg.Any<string>())
                    .Returns(_ =>
                    {
                        _wsConnected = false;
                        return Task.CompletedTask;
                    });
                _coordinatorWsClient.IsConnected.Returns(_ => _wsConnected);
                _coordinatorWsClient.IsConnecting.Returns(false);
                _coordinatorWsClient.When(x => x.Send(Arg.Any<string>()))
                    .Do(_ =>
                    {
                        if (AutoRespondWithConnectionOk)
                        {
                            EnqueueConnectionOk();
                        }
                    });
                _coordinatorWsClient.TryDequeueMessage(out Arg.Any<byte[]>())
                    .Returns(call =>
                    {
                        if (_wsMessages.Count == 0)
                        {
                            call[0] = null;
                            return false;
                        }

                        call[0] = _wsMessages.Dequeue();
                        return true;
                    });

                _httpClient = Substitute.For<IHttpClient>();
                _httpClient.HeadAsync(
                        Arg.Any<Uri>(),
                        Arg.Any<ICollection<KeyValuePair<string, IEnumerable<string>>>>(),
                        Arg.Any<CancellationToken>())
                    .Returns(call =>
                    {
                        var headers = call.Arg<ICollection<KeyValuePair<string, IEnumerable<string>>>>();
                        headers.Add(new KeyValuePair<string, IEnumerable<string>>("x-amz-cf-pop", new[] { "FRA50" }));
                        return Task.FromResult(new HttpResponse(true, 200, string.Empty));
                    });
                _httpClient.SendHttpRequestAsync(
                        Arg.Any<HttpMethodType>(),
                        Arg.Any<Uri>(),
                        Arg.Any<object>(),
                        Arg.Any<CancellationToken>())
                    .Returns(call =>
                    {
                        var uri = call.Arg<Uri>();
                        if (uri.AbsolutePath.Contains("/video/call/"))
                        {
                            GetCallRequestCount++;
                            LastGetCallUri = uri;
                            return Task.FromResult(new HttpResponse(true, 200, "{\"call\":{}}"));
                        }

                        return Task.FromResult(new HttpResponse(true, 200, "{}"));
                    });

                _serializer = Substitute.For<ISerializer>();
                _serializer.Serialize(Arg.Any<object>()).Returns("{}");
                _serializer.When(x => x.Serialize(Arg.Any<WSAuthMessageInternalDTO>()))
                    .Do(call => SentAuthTokens.Add(call.Arg<WSAuthMessageInternalDTO>().Token));
                _serializer.TryPeekValue(Arg.Any<string>(), "error", out Arg.Any<APIErrorInternalDTO>())
                    .Returns(call =>
                    {
                        if (!call.ArgAt<string>(0).Contains(CoordinatorEventType.ConnectionError))
                        {
                            return false;
                        }

                        call[2] = NextConnectionError;
                        return true;
                    });
                _serializer.TryPeekValue(Arg.Any<string>(), "type", out Arg.Any<string>())
                    .Returns(call =>
                    {
                        call[2] = CoordinatorEventType.ConnectionOk;
                        return true;
                    });
                _serializer.Deserialize<ConnectedEventInternalDTO>(Arg.Any<string>())
                    .Returns(_ => new ConnectedEventInternalDTO
                    {
                        ConnectionId = NextConnectionId,
                        Me = new OwnUserResponseInternalDTO { Id = "user-1" }
                    });
                _serializer.Deserialize<GetCallResponseInternalDTO>(Arg.Any<string>())
                    .Returns(_ => RefreshedCallResponse);
                _serializer.TryConvertTo<string>(Arg.Any<object>())
                    .Returns(call => call.Arg<object>()?.ToString());
                _serializer.TryConvertTo<string>(Arg.Any<object>(), out Arg.Any<string>())
                    .Returns(call =>
                    {
                        var raw = call.ArgAt<object>(0);
                        if (raw is string str)
                        {
                            call[1] = str;
                            return true;
                        }

                        call[1] = null;
                        return raw == null;
                    });

                var appInfo = Substitute.For<IApplicationInfo>();
                appInfo.OperatingSystemFamily.Returns("macOS");
                appInfo.OperatingSystem.Returns("15.0");
                appInfo.CpuArchitecture.Returns("arm64");
                appInfo.DeviceName.Returns("Mac");
                appInfo.DeviceModel.Returns("Mac");

                var logs = Substitute.For<ILogs>();
                Client = new StreamVideoLowLevelClient(
                    _coordinatorWsClient,
                    () => Substitute.For<IWebsocketClient>(),
                    _httpClient,
                    _serializer,
                    timeService,
                    networkMonitor,
                    appInfo,
                    logs,
                    StreamClientConfig.Default);
            }

            public async Task ConnectUserAsync(string connectionId)
            {
                NextConnectionId = connectionId;
                var connectTask = Client.ConnectUserAsync("api-key", "user-1", "dev-token");
                Client.Update();
                await connectTask;
            }

            public async Task ConnectUserAsync(string connectionId, ITokenProvider tokenProvider)
            {
                NextConnectionId = connectionId;
                var connectTask = Client.ConnectUserAsync("api-key", "user-1", tokenProvider);
                Client.Update();
                await connectTask;
            }

            public void EnqueueConnectionOk()
                => _wsMessages.Enqueue(Encoding.UTF8.GetBytes("{\"type\":\"connection.ok\"}"));

            public void EnqueueConnectionError(APIErrorInternalDTO error)
            {
                NextConnectionError = error;
                _wsMessages.Enqueue(Encoding.UTF8.GetBytes("{\"type\":\"connection.error\",\"error\":{}}"));
            }

            public void SimulateUnexpectedCoordinatorDrop()
            {
                _wsConnected = false;
                _coordinatorWsClient.Disconnected += Raise.Event<Action>();
            }

            public StreamCall CreateActiveCall(string callType, string callId)
            {
                var cid = $"{callType}:{callId}";
                var repository = Substitute.For<ICacheRepository<StreamCall>>();
                var cache = Substitute.For<ICache>();
                cache.Calls.Returns(repository);
                var context = Substitute.For<IStatefulModelContext>();
                var internalClient = Substitute.For<IInternalStreamVideoClient>();
                internalClient.InternalLowLevelClient.Returns(Client);
                context.Client.Returns(internalClient);
                context.Cache.Returns(cache);
                context.Logs.Returns(Substitute.For<ILogs>());
                context.Serializer.Returns(_serializer);

                var call = new StreamCall(cid, repository, context);
                ((IUpdateableFrom<CallResponseInternalDTO, StreamCall>)call).UpdateFromDto(
                    new CallResponseInternalDTO
                    {
                        Cid = cid,
                        Type = callType,
                        Id = callId,
                        Recording = false,
                        Backstage = false,
                        Custom = new Dictionary<string, object>()
                    },
                    cache);

                return call;
            }

            public void Dispose()
            {
                Client?.Dispose();
            }

            private readonly Func<float> _currentTime;
            private readonly Queue<byte[]> _wsMessages;
            private readonly IWebsocketClient _coordinatorWsClient;
            private readonly IHttpClient _httpClient;
            private readonly ISerializer _serializer;
            private bool _wsConnected;
        }
    }
}
#endif
