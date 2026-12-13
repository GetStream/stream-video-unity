#if STREAM_TESTS_ENABLED
using System;
using System.Threading;
using System.Threading.Tasks;
using StreamVideo.Libs.Auth;

namespace StreamVideo.Tests.Shared
{
    /// <summary>
    /// <see cref="ITokenProvider"/> test double that counts calls and returns <c>token-{call number}</c> unless a factory is given.
    /// </summary>
    public sealed class FakeTokenProvider : ITokenProvider
    {
        public int CallCount { get; private set; }

        public FakeTokenProvider()
            : this(callNumber => Task.FromResult($"token-{callNumber}"))
        {
        }

        /// <param name="factory">Receives the 1-based call number</param>
        public FakeTokenProvider(Func<int, Task<string>> factory)
        {
            _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        }

        public Task<string> GetTokenAsync(string userId, CancellationToken cancellationToken = default)
            => _factory(++CallCount);

        private readonly Func<int, Task<string>> _factory;
    }
}
#endif
