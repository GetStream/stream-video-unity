#if STREAM_TESTS_ENABLED
using System;
using System.Collections;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using StreamVideo.Core.LowLevelClient;
using StreamVideo.Libs.Logs;
using StreamVideo.Tests.Shared;
using StreamVideo.v1.Sfu.Signal;
using UnityEngine.TestTools;
using SfuError = StreamVideo.v1.Sfu.Models.Error;
using SfuErrorCode = StreamVideo.v1.Sfu.Models.ErrorCode;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for the SFU RPC retry policy in <see cref="RtcSession.RunSfuRpcWithRetryAsync{TResponse}"/>.
    /// </summary>
    internal sealed class SfuRpcRetryTests
    {
        [SetUp]
        public void SetUp()
        {
            _attempts = 0;
            _delays = new List<TimeSpan>();
            _isSameSession = true;
            _cts = new CancellationTokenSource();
        }

        [TearDown]
        public void TearDown()
        {
            _cts.Dispose();
        }

        [UnityTest]
        public IEnumerator When_first_attempt_succeeds_expect_no_retry_and_no_delay()
            => When_first_attempt_succeeds_expect_no_retry_and_no_delay_Async().RunAsIEnumerator();

        private async Task When_first_attempt_succeeds_expect_no_retry_and_no_delay_Async()
        {
            var response = await RunAsync(_ => Respond(null));

            Assert.That(response.Error, Is.Null, "The successful response must be returned.");
            Assert.That(_attempts, Is.EqualTo(1), "A successful call must not be repeated.");
            Assert.That(_delays, Is.Empty, "A successful call must not wait.");
        }

        [UnityTest]
        public IEnumerator When_should_retry_error_then_success_expect_success_after_one_retry()
            => When_should_retry_error_then_success_expect_success_after_one_retry_Async().RunAsIEnumerator();

        private async Task When_should_retry_error_then_success_expect_success_after_one_retry_Async()
        {
            var response = await RunAsync(attempt => Respond(attempt == 1 ? RetryableError() : null));

            Assert.That(response.Error, Is.Null, "The response of the successful retry must be returned.");
            Assert.That(_attempts, Is.EqualTo(2), "One retry is expected after a ShouldRetry error.");
            Assert.That(_delays, Is.EqualTo(new[] { TimeSpan.FromMilliseconds(250) }),
                "The first retry must wait 250 ms.");
        }

        [UnityTest]
        public IEnumerator When_should_retry_error_persists_expect_three_attempts_and_last_response()
            => When_should_retry_error_persists_expect_three_attempts_and_last_response_Async().RunAsIEnumerator();

        private async Task When_should_retry_error_persists_expect_three_attempts_and_last_response_Async()
        {
            var response = await RunAsync(attempt => Respond(RetryableError("attempt " + attempt)));

            Assert.That(_attempts, Is.EqualTo(3), "The call must be attempted three times in total.");
            Assert.That(_delays,
                Is.EqualTo(new[] { TimeSpan.FromMilliseconds(250), TimeSpan.FromMilliseconds(500) }),
                "Retries must wait 250 ms and then 500 ms.");
            Assert.That(response.Error.Message, Is.EqualTo("attempt 3"), "The last response must be returned.");
        }

        [UnityTest]
        public IEnumerator When_error_has_no_should_retry_expect_single_attempt()
            => When_error_has_no_should_retry_expect_single_attempt_Async().RunAsIEnumerator();

        private async Task When_error_has_no_should_retry_expect_single_attempt_Async()
        {
            var error = new SfuError { Code = SfuErrorCode.InternalServerError, ShouldRetry = false };

            var response = await RunAsync(_ => Respond(error));

            Assert.That(response.Error, Is.SameAs(error), "The error response must be returned as is.");
            Assert.That(_attempts, Is.EqualTo(1), "An error without ShouldRetry must fail on the first attempt.");
        }

        [Test]
        public void When_should_retry_error_is_session_fatal_expect_not_retryable(
            [Values(SfuErrorCode.ParticipantNotFound, SfuErrorCode.ParticipantSignalLost,
                SfuErrorCode.ParticipantMediaTransportFailure, SfuErrorCode.ParticipantReconnectFailed,
                SfuErrorCode.CallNotFound)]
            SfuErrorCode code)
        {
            Assert.That(RtcSession.IsRetryableSfuError(new SfuError { Code = code, ShouldRetry = true }), Is.False,
                $"{code} cannot succeed on retry and must not be retried.");
        }

        [UnityTest]
        public IEnumerator When_should_retry_error_is_session_fatal_expect_single_attempt()
            => When_should_retry_error_is_session_fatal_expect_single_attempt_Async().RunAsIEnumerator();

        private async Task When_should_retry_error_is_session_fatal_expect_single_attempt_Async()
        {
            await RunAsync(_ => Respond(new SfuError { Code = SfuErrorCode.CallNotFound, ShouldRetry = true }));

            Assert.That(_attempts, Is.EqualTo(1), "A session-fatal error must fail on the first attempt.");
        }

        [UnityTest]
        public IEnumerator When_fast_transport_failure_then_success_expect_success_after_one_retry()
            => When_fast_transport_failure_then_success_expect_success_after_one_retry_Async().RunAsIEnumerator();

        private async Task When_fast_transport_failure_then_success_expect_success_after_one_retry_Async()
        {
            var response = await RunAsync(attempt
                => attempt == 1 ? throw new HttpRequestException("connection reset") : Respond(null));

            Assert.That(response.Error, Is.Null, "The response of the successful retry must be returned.");
            Assert.That(_attempts, Is.EqualTo(2), "A fast transport failure must be retried.");
        }

        [UnityTest]
        public IEnumerator When_fast_transport_failure_persists_expect_three_attempts_and_rethrow()
            => When_fast_transport_failure_persists_expect_three_attempts_and_rethrow_Async().RunAsIEnumerator();

        private async Task When_fast_transport_failure_persists_expect_three_attempts_and_rethrow_Async()
        {
            var thrown = await CatchAsync<HttpRequestException>(()
                => RunAsync(attempt => throw new HttpRequestException("attempt " + attempt)));

            Assert.That(_attempts, Is.EqualTo(3), "The call must be attempted three times in total.");
            Assert.That(thrown?.Message, Is.EqualTo("attempt 3"), "The last exception must be rethrown.");
        }

        [UnityTest]
        public IEnumerator When_slow_transport_failure_expect_single_attempt()
            => When_slow_transport_failure_expect_single_attempt_Async().RunAsIEnumerator();

        private async Task When_slow_transport_failure_expect_single_attempt_Async()
        {
            var thrown = await CatchAsync<HttpRequestException>(()
                => RunAsync(_ => throw new HttpRequestException("connect timed out"),
                    fastFailureLimit: TimeSpan.Zero));

            Assert.That(thrown, Is.Not.Null, "The transport failure must reach the caller.");
            Assert.That(_attempts, Is.EqualTo(1), "A slow transport failure must not be retried.");
        }

        [UnityTest]
        public IEnumerator When_timeout_expect_single_attempt()
            => When_timeout_expect_single_attempt_Async().RunAsIEnumerator();

        private async Task When_timeout_expect_single_attempt_Async()
        {
            var thrown = await CatchAsync<TimeoutException>(() => RunAsync(_ => throw new TimeoutException()));

            Assert.That(thrown, Is.Not.Null, "The timeout must reach the caller.");
            Assert.That(_attempts, Is.EqualTo(1), "A timeout must not be retried.");
        }

        [UnityTest]
        public IEnumerator When_attempt_is_cancelled_expect_single_attempt()
            => When_attempt_is_cancelled_expect_single_attempt_Async().RunAsIEnumerator();

        private async Task When_attempt_is_cancelled_expect_single_attempt_Async()
        {
            var thrown = await CatchAsync<OperationCanceledException>(()
                => RunAsync(_ => throw new TaskCanceledException()));

            Assert.That(thrown, Is.Not.Null, "The cancellation must reach the caller.");
            Assert.That(_attempts, Is.EqualTo(1), "A cancelled call, including an HttpClient timeout, must not be retried.");
        }

        [UnityTest]
        public IEnumerator When_retry_is_not_allowed_expect_single_attempt()
            => When_retry_is_not_allowed_expect_single_attempt_Async().RunAsIEnumerator();

        private async Task When_retry_is_not_allowed_expect_single_attempt_Async()
        {
            await RunAsync(_ => Respond(RetryableError()), allowRetry: false);

            Assert.That(_attempts, Is.EqualTo(1), "SendStats must not be retried.");
        }

        [UnityTest]
        public IEnumerator When_cancelled_during_backoff_expect_cancellation_without_waiting()
            => When_cancelled_during_backoff_expect_cancellation_without_waiting_Async().RunAsIEnumerator();

        private async Task When_cancelled_during_backoff_expect_cancellation_without_waiting_Async()
        {
            var thrown = await CatchAsync<OperationCanceledException>(() => RunAsync(_ => Respond(RetryableError()),
                delayAsync: (delay, ct) =>
                {
                    _cts.Cancel();
                    return Task.Delay(Timeout.Infinite, ct);
                }));

            Assert.That(thrown, Is.Not.Null,
                "A cancelled join must not continue with the error response as if the call completed.");
            Assert.That(_attempts, Is.EqualTo(1), "No attempt may start after the caller cancelled.");
        }

        [UnityTest]
        public IEnumerator When_cancelled_before_backoff_expect_cancellation_without_waiting()
            => When_cancelled_before_backoff_expect_cancellation_without_waiting_Async().RunAsIEnumerator();

        private async Task When_cancelled_before_backoff_expect_cancellation_without_waiting_Async()
        {
            var thrown = await CatchAsync<OperationCanceledException>(() => RunAsync(_ =>
            {
                _cts.Cancel();
                return Respond(RetryableError());
            }));

            Assert.That(thrown, Is.Not.Null, "Cancellation must reach the caller instead of the error response.");
            Assert.That(_attempts, Is.EqualTo(1), "No attempt may start after the caller cancelled.");
            Assert.That(_delays, Is.Empty, "A cancelled call must not wait.");
        }

        [UnityTest]
        public IEnumerator When_session_changes_before_retry_expect_last_response()
            => When_session_changes_before_retry_expect_last_response_Async().RunAsIEnumerator();

        private async Task When_session_changes_before_retry_expect_last_response_Async()
        {
            var error = RetryableError();

            var response = await RunAsync(_ =>
            {
                _isSameSession = false;
                return Respond(error);
            });

            Assert.That(response.Error, Is.SameAs(error), "The last response must be returned.");
            Assert.That(_attempts, Is.EqualTo(1), "A request for the previous session must not be retried.");
        }

        private int _attempts;
        private List<TimeSpan> _delays;
        private bool _isSameSession;
        private CancellationTokenSource _cts;

        private Task<UpdateMuteStatesResponse> RunAsync(Func<int, Task<UpdateMuteStatesResponse>> attempt,
            bool allowRetry = true, TimeSpan? fastFailureLimit = null,
            Func<TimeSpan, CancellationToken, Task> delayAsync = null)
            => RtcSession.RunSfuRpcWithRetryAsync(_ => attempt(++_attempts), response => response.Error,
                allowRetry, () => _isSameSession, delayAsync ?? RecordDelay,
                fastFailureLimit ?? RtcSession.SfuRpcFastFailureLimit, Substitute.For<ILogs>(), "Test",
                _cts.Token);

        private Task RecordDelay(TimeSpan delay, CancellationToken cancellationToken)
        {
            _delays.Add(delay);
            return Task.CompletedTask;
        }

        private static Task<UpdateMuteStatesResponse> Respond(SfuError error)
            => Task.FromResult(new UpdateMuteStatesResponse { Error = error });

        private static SfuError RetryableError(string message = "retry")
            => new SfuError { Code = SfuErrorCode.InternalServerError, Message = message, ShouldRetry = true };

        private static async Task<TException> CatchAsync<TException>(Func<Task> action)
            where TException : Exception
        {
            try
            {
                await action();
            }
            catch (TException e)
            {
                return e;
            }

            return null;
        }
    }
}
#endif
