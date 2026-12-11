using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace StreamVideo.Libs.Auth
{
    /// <summary>
    /// Provides JWT authorization tokens for Stream Video. Pass it to <c>IStreamVideoClient.ConnectUserAsync</c>.
    /// </summary>
    public interface ITokenProvider
    {
        /// <summary>
        /// Get a new JWT token for the provided user id. Called on connect and whenever the server rejects the
        /// current token as expired, so it must return a fresh token rather than a cached one.
        /// </summary>
        Task<string> GetTokenAsync(string userId, CancellationToken cancellationToken = default);
    }
}