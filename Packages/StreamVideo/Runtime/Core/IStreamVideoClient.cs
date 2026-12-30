using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using StreamVideo.Core.QueryBuilders.Sort.Calls;
using StreamVideo.Core.DeviceManagers;
using StreamVideo.Core.Models;
using StreamVideo.Core.QueryBuilders.Filters;
using StreamVideo.Core.StatefulModels;
using StreamVideo.Libs.Auth;
using StreamVideo.Libs.VideoClientInstanceRunner;

namespace StreamVideo.Core
{
    /// <summary>
    /// This is the main client to connect to Stream service and create calls that enable participants to share video &amp; audio streams.
    /// This interface is SDK-implemented (consumer-only); only <see cref="ITokenProvider"/> and <see cref="IFieldFilterRule"/>
    /// are customer-implementable. Future 1.x releases may add members to SDK interfaces.
    /// </summary>
    public interface IStreamVideoClient : IStreamVideoClientEventsListener, IDisposable
    {
        /// <summary>
        /// Called when client is connected. Returns local user object of type <see cref="IStreamVideoUser"/>
        /// </summary>
        event ConnectHandler Connected;
        
        /// <summary>
        /// Called when the coordinator WebSocket connection is disconnected. Contains the <see cref="DisconnectReason"/> for the disconnection.
        /// Not fired for SFU or media peer-connection drops.
        /// </summary>
        event DisconnectedHandler Disconnected;

        /// <summary>
        /// Event fired when the local user has joined a call.
        /// </summary>
        event CallHandler CallJoined;

        /// <summary>
        /// Event fired when the active call is about to be left. You can still access full call data because the leaving process is just starting.
        /// </summary>
        event CallHandler CallLeaving;

        /// <summary>
        /// Event fired after the local user has left the active call and <see cref="ActiveCall"/> has been cleared.
        /// For <see cref="CallLeaveReason.ClientDisconnected"/>, the leaving call handle remains valid for cleanup
        /// during this callback and is invalidated once the callback completes.
        /// </summary>
        event CallLeftHandler CallLeft;

        /// <summary>
        /// Currently ongoing call session. This will be NULL if there's no call active.
        /// You can subscribe to <see cref="CallJoined"/> and <see cref="CallLeft"/> events to get notified when a call is joined or left.
        /// The client can only be in a single call at a time.
        /// </summary>
        IStreamCall ActiveCall { get; }
        
        /// <summary>
        /// Object representing locally connected user
        /// </summary>
        IStreamVideoUser LocalUser { get; }
        
        /// <summary>
        /// Is user currently connected to the Stream server.
        /// </summary>
        bool IsConnected { get; }
        
        /// <summary>
        /// Manager for video recording devices. Use it to interact with camera devices.
        /// </summary>
        IStreamVideoDeviceManager VideoDeviceManager { get; }
        
        /// <summary>
        /// Manager for audio recording devices. Use it to interact with microphone devices.
        /// </summary>
        IStreamAudioDeviceManager AudioDeviceManager { get; }

        /// <summary>
        /// Connect user to Stream server. Returns local user object of type <see cref="IStreamVideoUser"/>
        /// </summary>
        /// <param name="credentials">Credentials required to connect user: api_key, user_id, and user_token</param>
        Task<IStreamVideoUser> ConnectUserAsync(AuthCredentials credentials);
        
        Task<IStreamVideoUser> ConnectUserAsync(AuthCredentials credentials, CancellationToken cancellationToken);

        /// <summary>
        /// Connect user to Stream server with tokens from <paramref name="tokenProvider"/>. Returns local user object of type <see cref="IStreamVideoUser"/>.
        /// The provider is called once to connect, and again whenever the server rejects the token as expired. The
        /// failed request or reconnect is then retried with the new token, and an active call keeps running.
        /// If the provider fails, <see cref="Exceptions.TokenProviderException"/> is thrown to the caller of the failed operation.
        /// A failure during an automatic reconnect is retried with the next reconnect attempt.
        /// </summary>
        /// <param name="apiKey">Your application API key</param>
        /// <param name="userId">ID of the user to connect</param>
        /// <param name="tokenProvider">Returns a fresh token for the user. You can use <see cref="TokenProvider"/> to request it from your backend</param>
        Task<IStreamVideoUser> ConnectUserAsync(string apiKey, string userId, ITokenProvider tokenProvider);

        /// <inheritdoc cref="ConnectUserAsync(string, string, ITokenProvider)"/>
        Task<IStreamVideoUser> ConnectUserAsync(string apiKey, string userId, ITokenProvider tokenProvider,
            CancellationToken cancellationToken);

        /// <summary>
        /// Disconnect user from Stream server.
        /// </summary>
        Task DisconnectAsync();

        /// <summary>
        /// Join an existing call. To create the call if it does not exist, pass <see cref="JoinCallOptions"/> with <see cref="JoinCallOptions.Create"/> set to <c>true</c>.
        /// Joining watches the call for coordinator updates while it is the active call and refreshes it automatically
        /// after coordinator reconnects. Leaving the active call via <see cref="IStreamCall.LeaveAsync"/> removes it
        /// from watched-call reconnect restoration; call <see cref="IStreamCall.StopWatching"/> after leaving (or inside
        /// <see cref="CallLeft"/>) if you also want to suppress remaining coordinator updates on the current connection.
        /// The client supports a single active media call at a time.
        /// </summary>
        Task<IStreamCall> JoinCallAsync(StreamCallType callType, string callId);

        /// <inheritdoc cref="JoinCallAsync(StreamCallType, string)"/>
        Task<IStreamCall> JoinCallAsync(StreamCallType callType, string callId, CancellationToken cancellationToken);

        /// <summary>
        /// Join a call with optional join settings. A <c>null</c> <paramref name="options"/> matches <see cref="JoinCallAsync(StreamCallType, string)"/>.
        /// Joining watches the call for coordinator updates while it is the active call and refreshes it automatically
        /// after coordinator reconnects. Leaving the active call via <see cref="IStreamCall.LeaveAsync"/> removes it
        /// from watched-call reconnect restoration; call <see cref="IStreamCall.StopWatching"/> after leaving (or inside
        /// <see cref="CallLeft"/>) if you also want to suppress remaining coordinator updates on the current connection.
        /// The client supports a single active media call at a time.
        /// </summary>
        Task<IStreamCall> JoinCallAsync(StreamCallType callType, string callId, JoinCallOptions options);

        /// <inheritdoc cref="JoinCallAsync(StreamCallType, string, JoinCallOptions)"/>
        Task<IStreamCall> JoinCallAsync(StreamCallType callType, string callId, JoinCallOptions options,
            CancellationToken cancellationToken);
        
        /// <summary>
        /// Gets <see cref="IStreamCall"/> information without joining it and starts watching the call for coordinator
        /// updates while connected (unless the call has already ended). Watched calls are automatically restored after
        /// coordinator reconnects until <see cref="IStreamCall.StopWatching"/> is called, the call is left or ended,
        /// or <see cref="DisconnectAsync"/>, switching users, or <see cref="IDisposable.Dispose"/> occurs.
        /// Returns <c>null</c> only if the call does not exist.
        /// Throws <see cref="OperationCanceledException"/> if <see cref="DisconnectAsync"/>, switching to another user,
        /// or <see cref="IDisposable.Dispose"/> happens while the request is in flight, and
        /// <see cref="Exceptions.StreamApiException"/> on backend failures.
        /// </summary>
        Task<IStreamCall> GetCallAsync(StreamCallType callType, string callId);
        
        /// <summary>
        /// Gets <see cref="IStreamCall"/> information without joining it and starts watching the call for coordinator
        /// updates while connected (unless the call has already ended). Watched calls are automatically restored after
        /// coordinator reconnects until <see cref="IStreamCall.StopWatching"/> is called, the call is left or ended,
        /// or <see cref="DisconnectAsync"/>, switching users, or <see cref="IDisposable.Dispose"/> occurs.
        /// Returns <c>null</c> only if the call does not exist.
        /// Throws <see cref="OperationCanceledException"/> if <paramref name="cancellationToken"/> is canceled or if
        /// <see cref="DisconnectAsync"/>, switching to another user, or <see cref="IDisposable.Dispose"/> happens
        /// while the request is in flight, and <see cref="Exceptions.StreamApiException"/> on backend failures.
        /// </summary>
        Task<IStreamCall> GetCallAsync(StreamCallType callType, string callId,
            CancellationToken cancellationToken);

        /// <summary>
        /// Get a call with a specified Type and ID without joining it; if it does not exist, it will be created.
        /// Starts watching the call for coordinator updates while connected (unless the call has already ended).
        /// Watched calls are automatically restored after coordinator reconnects until <see cref="IStreamCall.StopWatching"/>
        /// is called, the call is left or ended, or <see cref="DisconnectAsync"/>, switching users, or
        /// <see cref="IDisposable.Dispose"/> occurs.
        /// Throws <see cref="OperationCanceledException"/> if <see cref="DisconnectAsync"/>, switching to another user,
        /// or <see cref="IDisposable.Dispose"/> happens while the request is in flight, and
        /// <see cref="Exceptions.StreamApiException"/> on backend failures.
        /// </summary>
        /// <param name="callType">Call type - this defines the permissions and other settings for the call. Read more in the <a href="https://getstream.io/video/docs/unity/guides/call-types/">Call Types Docs</a></param>
        /// <param name="callId">Call ID</param>
        /// <returns>Call object of type <see cref="IStreamCall"/>.</returns>
        Task<IStreamCall> GetOrCreateCallAsync(StreamCallType callType, string callId);
        
        /// <summary>
        /// Get a call with a specified Type and ID without joining it; if it does not exist, it will be created.
        /// Starts watching the call for coordinator updates while connected (unless the call has already ended).
        /// Watched calls are automatically restored after coordinator reconnects until <see cref="IStreamCall.StopWatching"/>
        /// is called, the call is left or ended, or <see cref="DisconnectAsync"/>, switching users, or
        /// <see cref="IDisposable.Dispose"/> occurs.
        /// Throws <see cref="OperationCanceledException"/> if <paramref name="cancellationToken"/> is canceled or if
        /// <see cref="DisconnectAsync"/>, switching to another user, or <see cref="IDisposable.Dispose"/> happens
        /// while the request is in flight, and <see cref="Exceptions.StreamApiException"/> on backend failures.
        /// </summary>
        /// <param name="callType">Call type - this defines the permissions and other settings for the call. Read more in the <a href="https://getstream.io/video/docs/unity/guides/call-types/">Call Types Docs</a></param>
        /// <param name="callId">Call ID</param>
        /// <param name="cancellationToken">Token to cancel the request.</param>
        /// <returns>Call object of type <see cref="IStreamCall"/>.</returns>
        Task<IStreamCall> GetOrCreateCallAsync(StreamCallType callType, string callId, CancellationToken cancellationToken);

        /// <summary>
        /// Query calls matching optional filter and sort criteria without watching them (<c>watch: false</c>). Returned
        /// calls are not watched server-side and are not registered for reconnect restoration, though cached handles
        /// still apply any coordinator events delivered to the client unless suppressed; call
        /// <see cref="GetCallAsync(StreamCallType, string)"/> or <see cref="GetOrCreateCallAsync(StreamCallType, string)"/>
        /// to watch a specific call, and <see cref="IStreamCall.StopWatching"/> to stop watching.
        /// Returns an empty <see cref="QueryCallsResult"/> only for a successful query with no matches.
        /// Throws <see cref="OperationCanceledException"/> if <paramref name="cancellationToken"/> is canceled or if
        /// <see cref="DisconnectAsync"/>, switching to another user, or <see cref="IDisposable.Dispose"/> happens
        /// while the request is in flight, and <see cref="Exceptions.StreamApiException"/> on backend failures.
        /// </summary>
        /// <param name="filters">Optional field filter rules. Multiple rules targeting the same field are merged.</param>
        /// <param name="sort">Optional sort specification.</param>
        /// <param name="limit">Maximum number of calls to return per page.</param>
        /// <param name="prev">Cursor for the previous page.</param>
        /// <param name="next">Cursor for the next page.</param>
        /// <param name="cancellationToken">Optional token to cancel the request.</param>
        Task<QueryCallsResult> QueryCallsAsync(IEnumerable<IFieldFilterRule> filters = null, CallSort sort = null,
            int limit = 25, string prev = null, string next = null, CancellationToken cancellationToken = default);

#if STREAM_DEBUG_ENABLED
        Task SendDebugLogs(string callId, string participantId);
#endif
        /// <summary>
        /// Reads the current native WebRTC audio processing module configuration.
        /// Supported on mobile platforms using the native audio pipeline (Android and iOS players);
        /// throws <see cref="NotSupportedException"/> on unsupported platforms.
        /// </summary>
        AudioProcessingConfig GetAudioProcessingConfig();

        /// <summary>
        /// Applies the given native WebRTC audio processing module configuration.
        /// Throws <see cref="ArgumentNullException"/> if <paramref name="config"/> is <c>null</c>,
        /// <see cref="ArgumentOutOfRangeException"/> if <see cref="AudioProcessingConfig.NoiseSuppressionLevel"/>
        /// is not a defined <see cref="NoiseSuppressionLevel"/> value, and <see cref="NotSupportedException"/>
        /// on platforms that do not use the native audio pipeline.
        /// </summary>
        void SetAudioProcessingConfig(AudioProcessingConfig config);


        /// <summary>
        /// Mutes native SDK audio playback (silences remote participants on the device's
        /// speakers). The native audio device stays open so resume is instant. No-op on platforms
        /// that don't use the native audio pipeline (Editor, Standalone).
        /// </summary>
        void PauseMobileAudioPlayback();

        /// <summary>
        /// Resumes playback previously muted via <see cref="PauseMobileAudioPlayback"/>.
        /// </summary>
        void ResumeMobileAudioPlayback();

        /// <summary>
        /// Set Android Audio usage mode
        /// </summary>
        /// <param name="usageMode"></param>
        void SetAndroidAudioUsageMode(AndroidAudioUsageMode usageMode);
    }
}