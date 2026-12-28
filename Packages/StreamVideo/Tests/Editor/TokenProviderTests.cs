#if STREAM_TESTS_ENABLED
using System;
using System.Collections;
using System.Threading;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using StreamVideo.Core;
using StreamVideo.Core.Exceptions;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Core.StatefulModels;
using StreamVideo.Libs.Auth;
using StreamVideo.Libs.Http;
using StreamVideo.Tests.Shared;
using UnityEngine.TestTools;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for <see cref="IStreamVideoClient.ConnectUserAsync(string, string, ITokenProvider)"/> and the coordinator
    /// REST token refresh in <see cref="StreamVideoLowLevelClient"/> (UNI-238).
    /// </summary>
    internal sealed class TokenProviderTests
    {
        [SetUp]
        public void SetUp()
        {
            _savedIgnoreFailingMessages = LogAssert.ignoreFailingMessages;
            LogAssert.ignoreFailingMessages = true;
            _harness = new RtcSessionRecoveryHarness();
        }

        [TearDown]
        public void TearDown()
        {
            LogAssert.ignoreFailingMessages = _savedIgnoreFailingMessages;
            _harness?.Dispose();
            _harness = null;
        }

        [UnityTest]
        public IEnumerator When_connecting_with_token_provider_expect_provider_token_used_and_connected_raised()
            => When_connecting_with_token_provider_expect_provider_token_used_and_connected_raised_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_token_provider_fails_on_connect_expect_token_provider_exception()
            => When_token_provider_fails_on_connect_expect_token_provider_exception_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_concurrent_requests_fail_with_expired_token_expect_single_token_refresh()
            => When_concurrent_requests_fail_with_expired_token_expect_single_token_refresh_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_token_provider_fails_on_refresh_expect_token_provider_exception_and_call_kept()
            => When_token_provider_fails_on_refresh_expect_token_provider_exception_and_call_kept_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_retry_after_refresh_is_rejected_with_expired_token_expect_stream_api_exception()
            => When_retry_after_refresh_is_rejected_with_expired_token_expect_stream_api_exception_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_connecting_with_credentials_after_token_provider_expect_token_provider_not_used()
            => When_connecting_with_credentials_after_token_provider_expect_token_provider_not_used_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_connecting_with_credentials_while_already_connected_with_token_provider_expect_invalid_operation_and_token_provider_kept()
            => When_connecting_with_credentials_while_already_connected_with_token_provider_expect_invalid_operation_and_token_provider_kept_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_token_provider_called_with_cancelled_token_expect_operation_canceled_and_http_not_called()
            => When_token_provider_called_with_cancelled_token_expect_operation_canceled_and_http_not_called_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_token_provider_cancelled_mid_request_expect_cancellation_token_forwarded_and_operation_canceled()
            => When_token_provider_cancelled_mid_request_expect_cancellation_token_forwarded_and_operation_canceled_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_unity_web_request_http_client_called_with_cancelled_token_expect_operation_canceled()
            => When_unity_web_request_http_client_called_with_cancelled_token_expect_operation_canceled_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_connect_with_token_provider_cancelled_before_fetch_expect_operation_canceled()
            => When_connect_with_token_provider_cancelled_before_fetch_expect_operation_canceled_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_connect_with_token_provider_cancelled_mid_fetch_expect_operation_canceled()
            => When_connect_with_token_provider_cancelled_mid_fetch_expect_operation_canceled_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        [UnityTest]
        public IEnumerator When_token_provider_throws_operation_canceled_without_caller_cancel_expect_token_provider_exception()
            => When_token_provider_throws_operation_canceled_without_caller_cancel_expect_token_provider_exception_Async()
                .RunAsIEnumerator(ignoreFailingMessages: true);

        private async Task When_connecting_with_token_provider_expect_provider_token_used_and_connected_raised_Async()
        {
            var tokenProvider = new FakeTokenProvider();
            IStreamVideoUser connectedEventUser = null;
            _harness.Client.Connected += user => connectedEventUser = user;

            var localUser = await _harness.Client.ConnectUserAsync("test-api-key", "user-1", tokenProvider);

            Assert.That(tokenProvider.CallCount, Is.EqualTo(1),
                "Connecting must request exactly one token from the token provider.");
            Assert.That(_harness.Coordinator.LastAuthToken, Is.EqualTo("token-1"),
                "Requests must be authorized with the token from the token provider.");
            Assert.That(_harness.Client.IsConnected, Is.True,
                "The client must be connected after ConnectUserAsync with a token provider completes.");
            Assert.That(localUser, Is.Not.Null.And.SameAs(_harness.Client.LocalUser),
                "ConnectUserAsync must return the local user.");
            Assert.That(connectedEventUser, Is.SameAs(localUser),
                "ConnectUserAsync with a token provider must raise Connected with the local user.");
        }

        private async Task When_token_provider_fails_on_connect_expect_token_provider_exception_Async()
        {
            var providerError = new InvalidOperationException("Token backend unavailable");
            var tokenProvider = new FakeTokenProvider(_ => Task.FromException<string>(providerError));

            try
            {
                await _harness.Client.ConnectUserAsync("test-api-key", "user-1", tokenProvider);
                Assert.Fail("A token provider failure on connect must fail ConnectUserAsync.");
            }
            catch (TokenProviderException e)
            {
                Assert.That(e.InnerException, Is.SameAs(providerError),
                    "TokenProviderException must carry the token provider's exception.");
            }

            Assert.That(_harness.Client.IsConnected, Is.False,
                "A token provider failure on connect must leave the client disconnected.");
        }

        private async Task When_concurrent_requests_fail_with_expired_token_expect_single_token_refresh_Async()
        {
            var refreshGate = new TaskCompletionSource<string>();
            var tokenProvider = new FakeTokenProvider(callNumber => callNumber == 1
                ? Task.FromResult("token-1")
                : refreshGate.Task);
            await _harness.ConnectWithTokenProviderAndJoinAsync(tokenProvider);

            _harness.Coordinator.FailNextRequestsWithExpiredToken(2);
            var firstRequest = _harness.Client.GetCallAsync(StreamCallType.Default, "call-1");
            var secondRequest = _harness.Client.GetCallAsync(StreamCallType.Default, "call-1");
            await _harness.SettleAsync();

            Assert.That(tokenProvider.CallCount, Is.EqualTo(2),
                "Requests rejected with the same expired token must share one token provider call.");

            refreshGate.SetResult("token-2");
            await Task.WhenAll(firstRequest, secondRequest);

            Assert.That(firstRequest.Result, Is.Not.Null,
                "The first request must succeed on retry with the refreshed token.");
            Assert.That(secondRequest.Result, Is.Not.Null,
                "The second request must succeed on retry with the refreshed token.");
            Assert.That(tokenProvider.CallCount, Is.EqualTo(2),
                "Retrying both requests must not call the token provider again.");
            Assert.That(_harness.Coordinator.LastAuthToken, Is.EqualTo("token-2"),
                "Retries must be authorized with the refreshed token.");
            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "A token refresh must not disturb the active call.");
        }

        private async Task When_token_provider_fails_on_refresh_expect_token_provider_exception_and_call_kept_Async()
        {
            var providerError = new InvalidOperationException("Token backend unavailable");
            var tokenProvider = new FakeTokenProvider(callNumber => callNumber == 1
                ? Task.FromResult("token-1")
                : Task.FromException<string>(providerError));
            await _harness.ConnectWithTokenProviderAndJoinAsync(tokenProvider);
            var sessionId = _harness.Session.SessionId.ToString();

            _harness.Coordinator.FailNextRequestWithExpiredToken();

            try
            {
                await _harness.Client.GetCallAsync(StreamCallType.Default, "call-1");
                Assert.Fail("A token provider failure on refresh must fail the request.");
            }
            catch (TokenProviderException e)
            {
                Assert.That(e.InnerException, Is.SameAs(providerError),
                    "TokenProviderException must carry the token provider's exception.");
            }

            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "A token provider failure on refresh must not stop the active call.");
            Assert.That(_harness.Session.SessionId.ToString(), Is.EqualTo(sessionId),
                "A token provider failure on refresh must keep the active call session.");
            Assert.That(_harness.Client.IsConnected, Is.True,
                "A token provider failure on refresh must not disconnect the client.");
        }

        private async Task When_retry_after_refresh_is_rejected_with_expired_token_expect_stream_api_exception_Async()
        {
            var tokenProvider = new FakeTokenProvider();
            await _harness.ConnectWithTokenProviderAndJoinAsync(tokenProvider);

            _harness.Coordinator.FailNextRequestsWithExpiredToken(2);

            try
            {
                await _harness.Client.GetCallAsync(StreamCallType.Default, "call-1");
                Assert.Fail("A retry rejected with an expired token must fail the request.");
            }
            catch (StreamApiException e)
            {
                Assert.That(e.Code, Is.EqualTo(40),
                    "The exception must carry the expired token error code from the retry.");
            }

            Assert.That(tokenProvider.CallCount, Is.EqualTo(2),
                "A request must refresh the token at most once.");
            Assert.That(_harness.Session.CallState, Is.EqualTo(CallingState.Joined),
                "A rejected retry must not stop the active call.");
        }

        private async Task When_connecting_with_credentials_after_token_provider_expect_token_provider_not_used_Async()
        {
            var tokenProvider = new FakeTokenProvider();
            await _harness.Client.ConnectUserAsync("test-api-key", "user-1", tokenProvider);
            await _harness.Client.DisconnectAsync();

            await _harness.Client.ConnectUserAsync(new AuthCredentials("test-api-key", "user-1", "static-token"));
            Assert.That(_harness.Coordinator.LastAuthToken, Is.EqualTo("static-token"),
                "Connecting with credentials must use the given token.");

            _harness.Coordinator.FailNextRequestWithExpiredToken();
            try
            {
                await _harness.Client.GetCallAsync(StreamCallType.Default, "call-1");
                Assert.Fail("Without a token provider an expired token must fail the request as before.");
            }
            catch (TimeoutException)
            {
            }

            Assert.That(tokenProvider.CallCount, Is.EqualTo(1),
                "A token provider from an earlier connect must not be used after connecting with credentials.");
        }

        private async Task When_connecting_with_credentials_while_already_connected_with_token_provider_expect_invalid_operation_and_token_provider_kept_Async()
        {
            var tokenProvider = new FakeTokenProvider();
            await _harness.ConnectWithTokenProviderAndJoinAsync(tokenProvider);

            try
            {
                await _harness.Client.ConnectUserAsync(new AuthCredentials("test-api-key", "user-1", "static-token"));
                Assert.Fail("Connecting with credentials while already connected must fail.");
            }
            catch (InvalidOperationException)
            {
            }

            _harness.Coordinator.FailNextRequestWithExpiredToken();
            var refreshedCall = await _harness.Client.GetCallAsync(StreamCallType.Default, "call-1");

            Assert.That(refreshedCall, Is.Not.Null,
                "A rejected ConnectUserAsync on a connected client must keep the active token provider for subsequent refreshes.");
            Assert.That(tokenProvider.CallCount, Is.EqualTo(2),
                "The live session's token provider must still be called when the token expires.");
            Assert.That(_harness.Coordinator.LastAuthToken, Is.EqualTo("token-2"),
                "The retried request must use the refreshed token from the original provider.");
        }

        private async Task When_token_provider_called_with_cancelled_token_expect_operation_canceled_and_http_not_called_Async()
        {
            var httpClient = Substitute.For<IHttpClient>();
            var urlFactoryCalled = false;
            var provider = new TokenProvider(httpClient, userId =>
            {
                urlFactoryCalled = true;
                return new Uri("https://example.com/token?user=" + userId);
            });

            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();

                try
                {
                    await provider.GetTokenAsync("user-1", cts.Token);
                    Assert.Fail("GetTokenAsync must throw OperationCanceledException when the token is already cancelled.");
                }
                catch (OperationCanceledException)
                {
                }
            }

            Assert.That(urlFactoryCalled, Is.False,
                "An already-cancelled token must short-circuit before invoking the URI factory.");
            await httpClient.DidNotReceive().GetAsync(Arg.Any<Uri>(), Arg.Any<CancellationToken>());
        }

        private async Task When_token_provider_cancelled_mid_request_expect_cancellation_token_forwarded_and_operation_canceled_Async()
        {
            var httpClient = Substitute.For<IHttpClient>();
            var receivedToken = CancellationToken.None;
            var requestStarted = new TaskCompletionSource<bool>();
            var pendingResponse = new TaskCompletionSource<HttpResponse>();

            httpClient.GetAsync(Arg.Any<Uri>(), Arg.Any<CancellationToken>())
                .Returns(callInfo =>
                {
                    receivedToken = callInfo.Arg<CancellationToken>();
                    requestStarted.TrySetResult(true);
                    receivedToken.Register(() => pendingResponse.TrySetCanceled(receivedToken));
                    return pendingResponse.Task;
                });

            var provider = new TokenProvider(httpClient, userId => new Uri("https://example.com/token?user=" + userId));

            using (var cts = new CancellationTokenSource())
            {
                var tokenTask = provider.GetTokenAsync("user-1", cts.Token);
                await requestStarted.Task;

                Assert.That(receivedToken, Is.EqualTo(cts.Token),
                    "TokenProvider must forward the caller's CancellationToken to IHttpClient.GetAsync.");

                cts.Cancel();

                try
                {
                    await tokenTask;
                    Assert.Fail("Cancelling mid-request must propagate OperationCanceledException.");
                }
                catch (OperationCanceledException)
                {
                }
            }
        }

        private async Task When_unity_web_request_http_client_called_with_cancelled_token_expect_operation_canceled_Async()
        {
            var client = new UnityWebRequestHttpClient();
            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();

                try
                {
                    await client.GetAsync(new Uri("https://example.com/token"), cts.Token);
                    Assert.Fail("UnityWebRequestHttpClient.GetAsync must honor an already-cancelled CancellationToken.");
                }
                catch (OperationCanceledException)
                {
                }
            }
        }

        private async Task When_connect_with_token_provider_cancelled_before_fetch_expect_operation_canceled_Async()
        {
            var httpClient = Substitute.For<IHttpClient>();
            var provider = new TokenProvider(httpClient, userId => new Uri("https://example.com/token?user=" + userId));

            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();

                try
                {
                    await _harness.Client.ConnectUserAsync("test-api-key", "user-1", provider, cts.Token);
                    Assert.Fail("ConnectUserAsync must throw OperationCanceledException when cancelled before token fetch.");
                }
                catch (OperationCanceledException)
                {
                }
            }

            Assert.That(_harness.Client.IsConnected, Is.False,
                "Cancelling ConnectUserAsync before token fetch must leave the client disconnected.");
            await httpClient.DidNotReceive().GetAsync(Arg.Any<Uri>(), Arg.Any<CancellationToken>());
        }

        private async Task When_connect_with_token_provider_cancelled_mid_fetch_expect_operation_canceled_Async()
        {
            var httpClient = Substitute.For<IHttpClient>();
            var requestStarted = new TaskCompletionSource<bool>();
            var pendingResponse = new TaskCompletionSource<HttpResponse>();

            httpClient.GetAsync(Arg.Any<Uri>(), Arg.Any<CancellationToken>())
                .Returns(callInfo =>
                {
                    var ct = callInfo.Arg<CancellationToken>();
                    requestStarted.TrySetResult(true);
                    ct.Register(() => pendingResponse.TrySetCanceled(ct));
                    return pendingResponse.Task;
                });

            var provider = new TokenProvider(httpClient, userId => new Uri("https://example.com/token?user=" + userId));

            using (var cts = new CancellationTokenSource())
            {
                var connectTask = _harness.Client.ConnectUserAsync("test-api-key", "user-1", provider, cts.Token);
                await requestStarted.Task;

                cts.Cancel();

                try
                {
                    await connectTask;
                    Assert.Fail("ConnectUserAsync must throw OperationCanceledException when cancelled during token fetch.");
                }
                catch (OperationCanceledException)
                {
                }
            }

            Assert.That(_harness.Client.IsConnected, Is.False,
                "Cancelling ConnectUserAsync mid token fetch must leave the client disconnected.");
        }

        private async Task When_token_provider_throws_operation_canceled_without_caller_cancel_expect_token_provider_exception_Async()
        {
            var providerTimeout = new TaskCanceledException("Internal provider timeout");
            var tokenProvider = new FakeTokenProvider(_ => Task.FromException<string>(providerTimeout));

            try
            {
                await _harness.Client.ConnectUserAsync("test-api-key", "user-1", tokenProvider, CancellationToken.None);
                Assert.Fail("An internal provider cancellation without caller cancellation must fail with TokenProviderException.");
            }
            catch (TokenProviderException e)
            {
                Assert.That(e.InnerException, Is.SameAs(providerTimeout),
                    "TokenProviderException must wrap internal provider cancellations when the caller did not cancel.");
            }

            Assert.That(_harness.Client.IsConnected, Is.False,
                "A failed token provider call must leave the client disconnected.");
        }

        private bool _savedIgnoreFailingMessages;
        private RtcSessionRecoveryHarness _harness;
    }
}
#endif
