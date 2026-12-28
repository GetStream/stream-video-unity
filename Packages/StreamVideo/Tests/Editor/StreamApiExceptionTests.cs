#if STREAM_TESTS_ENABLED
using System.Collections.Generic;
using System.Threading.Tasks;
using NUnit.Framework;
using StreamVideo.Core.Exceptions;
using StreamVideo.Core.InternalDTO.Models;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for <see cref="StreamApiException"/> formatting and concurrent construction safety.
    /// </summary>
    internal sealed class StreamApiExceptionTests
    {
        [Test]
        public void When_constructing_stream_api_exception_with_fields_expect_formatted_message()
        {
            var dto = new APIErrorInternalDTO
            {
                Message = "Bad request",
                Code = 4,
                StatusCode = 400,
                MoreInfo = "https://getstream.io/docs",
                ExceptionFields = new Dictionary<string, string>
                {
                    ["field_a"] = "invalid",
                    ["field_b"] = "required"
                }
            };

            var exception = new StreamApiException(dto);

            Assert.That(exception.Message, Does.Contain("field_a: invalid"),
                "Exception message must include formatted exception fields.");
            Assert.That(exception.Message, Does.Contain("field_b: required"),
                "Exception message must include all formatted exception fields.");
            Assert.That(exception.ExceptionFields["field_a"], Is.EqualTo("invalid"),
                "ExceptionFields dictionary must copy provided fields.");
        }

        [Test]
        public void When_constructing_stream_api_exception_concurrently_expect_no_cross_contamination_or_errors()
        {
            const int iterations = 200;
            var results = new string[iterations];

            Parallel.For(0, iterations, i =>
            {
                var dto = new APIErrorInternalDTO
                {
                    Message = "Error " + i,
                    Code = i,
                    StatusCode = 500,
                    MoreInfo = "info-" + i,
                    ExceptionFields = new Dictionary<string, string>
                    {
                        ["key_" + i] = "val_" + i,
                        ["extra_" + i] = "extra_val_" + i
                    }
                };

                results[i] = new StreamApiException(dto).Message;
            });

            for (var i = 0; i < iterations; i++)
            {
                var expectedSuffix = $"Exception fields: key_{i}: val_{i}, extra_{i}: extra_val_{i}";
                Assert.That(results[i], Does.EndWith(expectedSuffix),
                    $"Concurrent StreamApiException construction at iteration {i} must not interleave shared StringBuilder state.");
            }
        }
    }
}
#endif
