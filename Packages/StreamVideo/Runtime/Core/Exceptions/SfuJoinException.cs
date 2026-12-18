using System;
using StreamVideo.v1.Sfu.Models;

namespace StreamVideo.Core.Exceptions
{
    /// <summary>
    /// The SFU rejected the in-flight join. Thrown only while <c>JoinResponse</c> is still pending.
    /// </summary>
    internal sealed class SfuJoinException : Exception
    {
        public SfuJoinException(ErrorCode code, string message,
            WebsocketReconnectStrategy strategy = WebsocketReconnectStrategy.Unspecified)
            : base(string.IsNullOrEmpty(message) ? $"SFU join failed with {code}." : message)
        {
            Code = code;
            Strategy = strategy;
        }

        public ErrorCode Code { get; }
        public WebsocketReconnectStrategy Strategy { get; }

        public static bool IsJoinErrorCode(ErrorCode code)
        {
            return code == ErrorCode.SfuFull
                   || code == ErrorCode.SfuShuttingDown
                   || code == ErrorCode.CallParticipantLimitReached;
        }
    }
}
