using System.Threading;
using System.Threading.Tasks;

namespace StreamVideo.Core.Auth
{
    /// <summary>
    /// Replaces a user token the server rejected as expired
    /// </summary>
    internal interface IAuthTokenRefresher
    {
        /// <summary>
        /// True when a token provider is set. Static tokens cannot be refreshed.
        /// </summary>
        bool CanRefreshToken { get; }

        /// <summary>
        /// Completes when the current token differs from <paramref name="rejectedToken"/>. Concurrent callers share
        /// one provider call. Throws <see cref="Exceptions.TokenProviderException"/> when the provider fails.
        /// </summary>
        Task RefreshTokenAsync(string rejectedToken, CancellationToken cancellationToken);
    }
}
