using System;

namespace StreamVideo.Core.LowLevelClient
{
    /// <summary>
    /// Provides connection id
    /// </summary>
    internal interface IConnectionProvider
    {
        Uri ServerUri { get; }
        string ConnectionId { get; }
    }
}