Unreleased:

### Breaking Changes

The public API is frozen for 1.0. Upgrade notes: https://getstream.io/video/docs/unity/guides/upgrade-to-1-0/. The threading contract is at https://getstream.io/video/docs/unity/guides/client-lifecycle/.

- Fixed `QueryCallsAsync` and `QueryMembersAsync` filter and sort wire formats to match the Stream Video API:
  - Added canonical `CallMemberFilter.UserId` (keeping `CallMemberFilter.Id` as a compatibility alias) and changed both to emit `user_id` instead of `id`
  - Normalized `CallMemberFilter.Custom(name)` and `CallFilter.Custom(name)` to emit `custom.<name>` once (preserving already-prefixed `custom.<name>` keys without double-prefixing)
  - Fixed `CallFilter.UpdatedAt` and `CallMemberFilter.UpdatedAt` to emit `updated_at` instead of `update_at`
  - Changed `CallFilter.Members.EqualsTo(...)` to emit a singleton `$in` array (`{"members":{"$in":[userId]}}`) instead of `$eq`, and updated `CallFilter.Members.In(IStreamVideoCallParticipant)` and `In(CallMember)` to read `UserId` instead of `User.Id` (avoiding `NullReferenceException` for SFU-only participants where `User` is `null`)
  - Added `CallMemberSortField.UserId` (`user_id`), kept `CallMemberSortField.CreatedAt` (`created_at`), and removed unsupported Chat sort fields (`Name`, `Role`, `Banned`, `ShadowBanned`, `UpdatedAt`, `LastActive`, `Teams`); the `CallMemberSortField(string)` constructor and `CallMemberSortField.CustomField(string)` remain as unchecked raw escape hatches
  - Removed `QueryOperatorType.And` and `QueryOperatorType.Or` (which could not produce valid root logical groups via `FieldFilterRule`) and pinned the remaining enum integer values (`Exists = 0`, `Contains = 1`, `Equals = 4` through `Autocomplete = 12`)
- `IStreamVideoCallParticipant.JoinedAt` changed from `DateTimeOffset` to `DateTimeOffset?`. Participants whose join timestamp was omitted by the server (for example, SFU updates without `joined_at`) now report `null` instead of `DateTimeOffset.MinValue`, and `IStreamCall.SortedParticipants` now sorts participants with `null` `JoinedAt` after those with a known timestamp (previously `DateTimeOffset.MinValue` sorted first). Migrate callers reading `JoinedAt` by checking `HasValue` / reading `.Value` or providing a fallback with `??`, and update and recompile custom `IStreamVideoCallParticipant` implementers and mocks. SFU and Coordinator participant hydration is also unified so `JoinedAt`, `Name`, `Image`, and cached `User` profiles are populated and preserved across partial updates
- Removed `#if STREAM_DEBUG_ENABLED Task SendDebugLogs(string callId, string participantId)` from `IStreamVideoClient` so the public interface no longer changes with `STREAM_DEBUG_ENABLED` (the internal implementation on `StreamVideoClient` remains behind `STREAM_DEBUG_ENABLED`, and the VideoChat sample no longer invokes it)
- `IStreamCall.QueryMembersAsync` now accepts `CancellationToken cancellationToken = default` as its last parameter (matching `IStreamVideoClient.QueryCallsAsync`). Canceling the caller's token throws `OperationCanceledException` and does not update the cache. Custom `IStreamCall` implementers and mocks must be updated for the new parameter
- `IStreamCall.ReactionAdded` changed from `CallReactionAddedHandler` (`(Reaction, IStreamVideoCallParticipant)`) to `event Action<Reaction>`, and `CallReactionAddedHandler` is removed. Reaction events are user-scoped and do not carry a `session_id`; read the sender from `reaction.User` instead, and update subscribers and custom `IStreamCall` implementers and mocks
- `StreamVideo.Core.ConnectionState` is now internal (no public API exposed or accepted it). Use `IStreamVideoClient.IsConnected` instead
- `IStreamVideoClient.SetAudioProcessingModule` and `IStreamVideoClient.GetAudioProcessingModuleConfig` are removed. The SDK manages native audio processing automatically; there is no public replacement for manual APM tuning. Remove direct calls and update custom `IStreamVideoClient` implementers and mocks
- `IStreamCall.RecordingStarted`, `IStreamCall.RecordingStopped`, and `IStreamCall.RecordingFailed` changed from `event Action` to `event Action<CallRecordingEvent>` (delivering `RecordingType`, `EgressId`, and `CreatedAt`), and `CallRecording` adds `RecordingType` and `SessionId`. Added extensible `RecordingType` (`Composite`, `Individual`, `Raw`) and concurrent per-egress/per-type recording tracking so `IStreamCall.Recording` stays `true` until the last active recording stops or fails. Migrate zero-argument subscribers from `() => ...` to `evt => ...` (or `_ => ...`), and update custom `IStreamCall` implementers and mocks
- `IStreamCall.BlockedUsers` is removed (it always returned an empty list). Read `IStreamCall.BlockedUserIds` (`IReadOnlyList<string>`) and subscribe to `IStreamCall.BlockedUserIdsChanged` instead; blocked user IDs now stay in sync across call refreshes and `call.blocked_user` / `call.unblocked_user` events. Custom `IStreamCall` implementers and mocks must be updated for the replaced property and new event
- `StreamClientConfig.Default` now returns a fresh instance on each access, and clients snapshot `StreamClientConfig` (including `Audio` and `Video`) when created. Configure `StreamClientConfig` before calling `StreamVideoClient.CreateDefaultClient`; mutating `StreamClientConfig.Default` or a config passed to `CreateDefaultClient` afterward no longer affects existing or subsequently created clients
- `IStreamVideoDeviceManager.GetSelectedDeviceWebCamTexture()` is removed from the public API so the public camera contract does not expose Unity `WebCamTexture`. Use `IStreamVideoDeviceManager.GetLocalPreviewTexture()` for local camera preview instead; assign the returned `Texture` once and it stays valid across camera switches, background filters, and resume recovery
- `IStreamVideoCallParticipant.SetIncomingVideoEnabled(bool)` is replaced by `SetIncomingVideoPreference(IncomingVideoPreference)` and `IncomingVideoPreference { get; }`. Migrate `true` to `IncomingVideoPreference.Enabled`, `false` to `IncomingVideoPreference.Disabled`, and use `IncomingVideoPreference.Auto` (default) to return a participant to automatic camera slot selection
- `IStreamVideoCallParticipant.IsVideoEnabled`, `IsAudioEnabled`, and `IsScreenSharing` now report remote publisher media state (independent of local subscription status or SFU bandwidth pauses) instead of received-track delivery state. Check `IStreamTrack.IsEnabled` / `IStreamTrack.IsPausedByServer` and `TrackIsEnabledChanged` for received-track delivery state
- `IStreamCall.MuteSelf` / `MuteSelfAsync` and `MuteOthers` / `MuteOthersAsync` are removed; server mute is user-scoped (across all sessions of each target user), so use `IStreamVideoClient.AudioDeviceManager` / `IStreamVideoClient.VideoDeviceManager` (`Disable()` / `SetEnabled(false)`) for local device mute. `IStreamCall.MuteUsersAsync` and `IStreamCall.MuteAllUsersAsync` now take `MuteOptions` (including `Audio`, `Video`, `ScreenShare`, and `ScreenShareAudio`) instead of positional booleans, and `MuteUsersAsync` deduplicates user IDs and skips empty/whitespace entries (throwing `ArgumentException` if none remain, or `ArgumentNullException` if `options` is `null`). Custom `IStreamCall` implementers and mocks must be updated
- `IStreamCall.StartHLS` and `StopHLS` are renamed to `StartHLSAsync` and `StopHLSAsync`
- `IStreamCall.Credentials` is removed. The SFU token and ICE servers are no longer public, and `Credentials`, `SFU` and `ICEServer` are internal
- `StreamVideoTrack.VideoRotationAngle` is removed. Senders rotate video before encoding, so received video is upright and needs no rotation. Remove any code that rotated the view by this angle. Video from a rotated 0.11 sender appears sideways on 1.0 receivers; upgrade all clients
- `IStreamTrack`, `IStreamVideoCallParticipant`, `IStreamVideoDeviceManager` and `IStreamAudioDeviceManager` no longer implement `IDisposable`. The SDK disposes them; dispose only `IStreamVideoClient`
- `StreamVideoTrack` and `StreamAudioTrack` are sealed and have no public constructors. `BaseStreamTrack<TTrack>` is replaced by the non-generic `BaseStreamTrack`, and no public API exposes `Unity.WebRTC` types
- `IStreamVideoClientEventsListener.WebRTCUpdateCoroutine` and `StreamVideoClient.WebRTCUpdateCoroutine` are removed. The SDK runs the WebRTC update loop; remove any coroutine the app started for it. `Update`, `OnApplicationPause` and `Destroy` stay public for clients created outside Play Mode
- `StreamDependenciesFactory` is sealed, `IStreamDependenciesFactory` is removed, and only `CreateTokenProvider` and `CreateDemoCredentialsProvider` remain public. `TokenProvider` and `StreamDemoCredentialsProvider` are created through the factory
- Internal plumbing is no longer public: HTTP, WebSocket, serialization, logging (`ILogs`, `LogLevel`, `UnityLogs`), time, network monitoring and application info types, `NativeAudioDeviceManager`, `IOSAudioManager`, `IStreamVideoClientRunner`, string and URI helpers, `IAuthProvider`, `IConnectionProvider`, `IStreamVideoLowLevelClient` and `ConnectionHandler`. Use `StreamLogLevel` in `IStreamClientConfig` to control logging
- `IStreamVideoClient.GetCallAsync`, `GetOrCreateCallAsync`, `QueryCallsAsync`, and `IStreamCall.QueryMembersAsync` now throw `OperationCanceledException` (and cancel the in-flight request without updating the cache) if `DisconnectAsync`, switching users, or `Dispose` happens while the request is in flight. `GetCallAsync` returns `null` only for a missing call (HTTP 404 / Stream code 16), and `QueryCallsAsync` / `QueryMembersAsync` return empty results only for successful queries with no matches (with backend failures remaining `StreamApiException`)

### Improvements

- Added `IStreamCall.StopWatching()` to stop observing coordinator updates on a watched call and remove it from coordinator reconnect restoration. Documented the watched-call lifecycle: `GetCallAsync` and `GetOrCreateCallAsync` start watching while connected and restore watches after reconnect, `JoinCallAsync` watches while joined and leaving the active call removes it from reconnect restoration (call `StopWatching()` after leaving to also suppress remaining coordinator updates on the current connection), `LeaveAsync` on a watched non-active call remains a safe no-op that does not stop watching, and `QueryCallsAsync` remains unwatched (`watch: false`). This additive interface member breaks custom `IStreamCall` implementers and mocks only
- Defined `IDeviceManager<T>.IsEnabled`, `IsEnabledChanged`, `Enable`, `Disable`, `SetEnabled`, and `SelectDevice` as the requested device state (distinct from asynchronous OS capture startup and call publishing), and added `IStreamVideoDeviceManager.DeviceError` (`VideoDeviceError`, `VideoDeviceErrorKind.StartFailed` / `StartTimedOut`, `VideoDeviceErrorHandler`) mirroring `IStreamAudioDeviceManager.DeviceError`. When camera or microphone capture fails to start or times out waiting for its first frame/sample, capture stops, `IsEnabled` reverts to `false` (raising `IsEnabledChanged(false)`), and `DeviceError` fires with each subscriber isolated against exceptions. The new `IStreamVideoDeviceManager.DeviceError` member breaks custom `IStreamVideoDeviceManager` implementers and mocks only
- Separated participant publisher-side media state from received-track delivery state on `IStreamVideoCallParticipant`: `IsVideoEnabled`, `IsAudioEnabled`, and `IsScreenSharing` report remote publisher state independently of subscription status or SFU pauses (including when `VideoTrack` is `null`). Replaced `SetIncomingVideoEnabled(bool)` with `IncomingVideoPreference` (`Auto`, `Enabled`, `Disabled`) and `SetIncomingVideoPreference(IncomingVideoPreference)` (main thread), and immediately dispose and clear stale received `VideoTrack`s on unsubscribe or remote unpublish while preserving app fallback textures and managed bindings. These interface changes break custom `IStreamVideoCallParticipant` implementers and mocks only
- Added participant-level media binding on `IStreamVideoCallParticipant`: `SetVideoRenderTarget(RawImage)`, `SetVideoRenderTarget(UnityEngine.UIElements.Image)`, `SetScreenShareRenderTarget(RawImage)`, `SetScreenShareRenderTarget(UnityEngine.UIElements.Image)`, and `SetAudioSourceTarget(AudioSource)`. Each returns an `IDisposable` handle so stale view disposal cannot clear a newer binding. The SDK owns async track arrival, fresh-frame readiness (local camera preview and remote camera re-enable), publisher-off clearing vs. SFU pause frame holding (publisher-off takes precedence), app-provided fallback preservation, single-owner target exclusivity shared with the track-level API, and automatic rebinding on track replacement across fast reconnects, SFU migrations, and full rejoins where the participant keeps its `SessionId` (sessions that receive a new `SessionId` on full rejoin—including the local participant—release the old binding and are bound from `ParticipantJoined`). Managed uGUI `RawImage` bindings own both `texture` and `enabled` on transitions; managed UI Toolkit `Image` bindings bind directly to `Image` with automatic repaint invalidation on in-place preview resizes. Local audio binding is a safe no-op. Existing track-level `BaseStreamVideoTrack.SetRenderTarget(RawImage)` preserves its non-ownership of `RawImage.enabled` (an explicit pre-1.0 compatibility decision). Both samples and docs code samples now use the participant-level API. These additive interface members break custom `IStreamVideoCallParticipant` implementers and mocks only
- Livestream host and viewer state now follows the shared Stream protocol. `GoLiveAsync` and `StopLiveAsync` apply the returned call immediately. Optional `GoLiveOptions` and `StopLiveOptions` can start or keep HLS and recording. `GetCallAsync` watches the call, so a waiting viewer sees `Backstage`, `LiveStarted`, and `ParticipantCount` change without joining. After a coordinator reconnect, watched calls are fetched again so watch continues on the new connection. `GetCallAsync` returns `null` only for a missing call (HTTP 404 / Stream code 16), `QueryCallsAsync` and `QueryMembersAsync` return empty results only for successful queries with no matches, and `GetCallAsync`, `GetOrCreateCallAsync`, `QueryCallsAsync`, and `QueryMembersAsync` cancel the in-flight request and throw `OperationCanceledException` without updating the cache if `DisconnectAsync`, switching users, or `Dispose` happens while the request is in flight (with backend failures remaining `StreamApiException`). `QueryCallsAsync` now accepts an optional `CancellationToken`. HLS start and stop update `Egress`, including `CallEgressHLS.Status`. Added `ListRecordingsAsync`, recording ready and failed events, join-ahead, captioning, transcribing, and session on `IStreamCall`. Optional `JoinCallOptions.HintHighScaleLivestreamPublisher` is off by default. HLS layout is not exposed because the live settings payload did not include it. There is still no in-SDK HLS player and no anonymous users. The new `IStreamCall` members and `QueryCallsAsync` optional `CancellationToken` parameter break custom interface implementers and mocks; see Breaking Changes for session-cancellation behavior.
- Added `AvailableOutputRoutes`, `SelectedOutputRoute`, `SelectedOutputRouteChanged`, and `SelectOutputRoute` on `IStreamAudioDeviceManager` so the app can choose Speaker, Earpiece, or an attached Headset. The default route stays Speaker and still allows a connected headset. `SelectOutputRoute(Speaker)` forces the loudspeaker. Returning from background restores an explicitly selected route. `SelectDevice` remains microphone selection. These additive members break implementers and mocks only.
- Sample apps with empty credentials sign in as a short name stored on that install, such as `Nova-k7m2`, so each device is its own demo user and the call shows a readable name. The same install keeps that user across launches. An install that already stored a `{platform}-{guid}` id replaces it once. Apps that set their own API key, user id, and token are unchanged
- Android, iOS, macOS, and Windows native WebRTC libraries are M145, from fork `b621c65`. iOS requires 17.0. macOS is arm64 and requires 12.0. Linux is unchanged. `RTCInboundRTPStreamStats.interruptionCount` reads the 32-bit value M145 reports, or the 64-bit value the Linux library still reports.
- iOS player builds warn when Camera Usage Description or Microphone Usage Description is empty. The build continues, and those Player Settings are left unchanged
- Added `HasCapturePermission` and `RequestCapturePermissionAsync` on `IStreamVideoDeviceManager` and `IStreamAudioDeviceManager`. The Editor and desktop players report granted and do not show a permission dialog, including when the active build target is Android or iOS. Denial is a returned status. Disposing the client cancels an iOS permission request that is still waiting, and that cancellation is not reported as denied. These additive members break implementers and mocks only.
- Call reconnection now waits longer between failed attempts, from about 0.25 s up to 5 s, instead of retrying every 500 ms
- A call that cannot reconnect is now left and `IStreamVideoClient.CallEnded` is raised. This happens after 10 rejoin attempts within 120 seconds, or on an unrecoverable server error. Previously the call kept retrying indefinitely, or stayed in a failed state without notifying the app
- Added `IStreamClientConfig.ReconnectTimeoutSeconds` to leave the call when recovering the connection takes longer than the given time, including time spent offline. The default of 0 keeps retrying until the rejoin attempt limit is reached, and keeps an offline call until the network returns. This additive member breaks implementers and mocks only
- Added `IStreamVideoClient.ConnectUserAsync(apiKey, userId, ITokenProvider)` for short-lived tokens. The provider is called on connect and whenever the server rejects the token as expired. A failed request is retried once with the new token, and a rejected reconnect to the Stream server is retried with backoff. An active call keeps running during a refresh. A provider failure throws `TokenProviderException` to the caller of the failed connect or request. The `AuthCredentials` overloads behave as before. These additive members break implementers and mocks only
- iOS: the WebRTC framework now includes a `PrivacyInfo.xcprivacy` privacy manifest, so it appears in the Xcode privacy report. It declares the system boot time API (reason `35F9.1`) and the data sent to Stream: user ID, performance data, and other diagnostic data, linked to the user and not used for tracking
- The SFU join request identifies the device by its model, for example `iPhone15,2` or `MacBookPro18,3`. Previously it sent the user-assigned device name, which on desktop and Android is often the owner's name
- Call traces, which include SDP offers and answers and ICE candidates, are sent only when the join call response enables them with `stats_options.enable_rtc_stats`, a server-side app setting, matching the JavaScript and Swift SDKs. Previously they were always sent. Traces no longer include the TURN credential
- **Upgrade notice:** Android and iOS calls now keep microphone, speaker and health checks running by default during screen lock and backgrounding. Video publishing pauses. The old `STREAM_VIDEO_BACKGROUND_AUDIO` define is no longer required. iOS builds add `audio` to `UIBackgroundModes`. Android uses a microphone foreground service with a "Call in progress" notification. Review microphone disclosures and declare foreground service use in Google Play Console for apps targeting Android 14 or later. A disconnected socket reconnects on resume.
- Set `SuspendAudioOnBackground = true` to suspend audio while paused. To opt out at build time, add `STREAM_VIDEO_DISABLE_BACKGROUND_AUDIO` in Player Settings or use Tools → Stream → Toggle Mobile Background Audio. This excludes the SDK's Android service and foreground service permissions and skips adding the iOS audio mode. Existing app declarations are preserved.

### Bug Fixes

- Fixed `IStreamVideoCallParticipant.TrackIsEnabledChanged` so it fires if and only if a track's effective `IsEnabled` value changes, including on SFU server pause and resume transitions
- Fixed automatic remote camera subscription requesting zero cameras when joining a call with more than five participants (including livestreams with one host and many viewers). The SDK now counts the five-camera auto-subscription limit against publishing remote cameras rather than total roster size, keeps selections sticky, refills open slots when a subscribed participant leaves or stops publishing video without churning on server pause, and tracks explicit `SetIncomingVideoPreference` overrides separately so `Disabled` opts out, `Enabled` subscribes whenever publishing without consuming an auto slot, and `Auto` returns to automatic selection. Screen share remains independent of the camera cap.
- Returning from background retries starting the active camera if the OS is still unlocking. If it produces no frames within 2 seconds, the same camera texture is restarted once. Only if it still produces no frames after another 2 seconds is the internal camera texture replaced without raising `SelectedDeviceChanged`. `GetLocalPreviewTexture()` is unaffected. Video still does not publish while the app is backgrounded.
- A fast reconnect, returning from background on Android and iOS, or `SetEnabled(true)` on a camera or microphone that is already enabled in a joined call, now creates the video or audio track when the publisher has none. Previously the local user could show the camera as on while other participants received no video, until the camera was turned off and on or the call was joined again. `SetEnabled(true)` with a published track still does nothing
- Fixed Android microphone service startup failing with `NoSuchMethodError` and moved the service declaration into the library manifest Gradle merges.
- On unlock, iOS keeps a running background audio device open. After an interruption or a stall, it reopens playback before reattaching the microphone and checks for audio frames, retrying up to five times. Android still restarts capture and playback on resume. Restarts preserve mute settings and do not send a mute update.
- `ConnectUserAsync` fails with `TimeoutException` when the connection is not established within 10 seconds. Previously it could wait indefinitely
- `ConnectUserAsync` fails with `StreamApiException` when the server rejects the connection, for example because of an invalid token. Previously it was cancelled or waited indefinitely
- Cancelling the token passed to `ConnectUserAsync` now also cancels it while it waits for the server to accept the connection
- An automatic reconnect to the Stream server that never completes no longer stalls. The next attempt is scheduled after 10 seconds, while a connection rejected by the server stops retrying and leaves the client disconnected
- Joining with `ring` or `notify` rings and notifies the call members once. Previously every rejoin during reconnection, and some join retries, rang and notified them again
- A microphone or camera turned off while the call is rejoining stays off. Previously the rejoin could turn it back on
- A short network interruption no longer restarts the media connection. The SDK now waits 2.5 seconds for the connection to recover before restarting it
- A call no longer stays offline when the network drops and returns while the call is reconnecting. Previously the return of the network could be missed, and the call stayed offline until the network changed again

0.11.0:

### Improvements

- Remote video subscriptions are now more reliable when participants join a call at different times — the SDK waits until a participant is actually publishing video before requesting their stream, and automatically re-subscribes when they start publishing
- Improved handling of large calls where remote media can arrive before full participant information is available — tracks are held and matched once the participant is known
- Subscriber connection setup is now serialized, preventing overlapping negotiations from interfering with each other

### Bug Fixes

- `IStreamVideoCallParticipant.IsDominantSpeaker` is set from `DominantSpeakerChanged` and from the dominant-speaker flag in the SFU join response. Later participant snapshots do not change it. It stays with that session when the event arrives before the participant joins, and when that same session leaves and joins again. It is false for everyone when the selection matches nobody in the call
- `IStreamCall.DominantSpeaker` is that same participant. It is null when nobody in the call is selected, including while the selected participant is absent
- Fixed remote video not appearing when a participant starts publishing their camera after others have already joined the call
- Fixed subscription changes being lost when made while a previous subscription request was still in progress
- Fixed remote video tracks being dropped when they arrived before the participant's track identifier was available
- Fixed ICE restart not being applied to the connection that receives remote media, which could leave video stuck after a network recovery
- Fixed incorrect parsing of remote track identifiers in edge cases that could prevent video from binding to the right participant
- Fixed occasional crash when collecting WebRTC call statistics
- Fixed Unity console warnings when reading camera rotation before the camera has finished initializing

0.10.0:

### iOS Audio

- Added active echo cancellation and noise reduction for the iOS platform
- The SDK automatically configures the iOS audio session for voice calls — prioritizing low latency and best voice quality
- When leaving a call, the audio session is restored so other apps can resume audio normally
- **Recommended:** set Unity **Project Settings → Audio → DSP Buffer Size** to **Best Latency** (or **Good Latency**) before starting a call. If Unity locks a large audio buffer first, its session configuration can conflict with the SDK and reduce echo-cancellation effectiveness

### Improvements

- Added `client.CallLeaving` event — fired while the call is still active, before state is cleared. Use this when you need access to call data during the leave flow; `CallEnded` fires after the call state has already been reset
- Added support for fetching demo credentials (API key + user token) for quick testing and sample apps — not intended for production use
- Published video quality now adapts dynamically when the server requests a quality change during a call
- Remote participant video can now be paused and resumed by the server when needed (e.g. to save bandwidth)
- Expanded debug tracing and fixed WebRTC stats reporting for more accurate call diagnostics in the Stream dashboard

### Bug Fixes

- Fixed reconnection stopping permanently after a brief network drop during an in-progress reconnect
- Fixed occasional crash when disposing the client while a call update was still in progress
- Fixed being unable to join again after a previous join attempt failed

0.9.0:

### Reconnection Flow

- The SDK now automatically handles reconnection when the connection to the video server is lost during an active call. The reconnection uses a multi-strategy approach:
  - **Fast Reconnect** — attempts to quickly re-establish the connection while preserving the existing WebRTC connections. This minimizes disruption and allows the call to resume almost instantly with audio and video tracks automatically restored.
  - **Full Rejoin** — if Fast Reconnect fails (after multiple attempts or a timeout deadline), the SDK falls back to a full rejoin — creating new WebRTC connections and re-publishing all tracks automatically.
  - The SDK starts with Fast Reconnect and automatically escalates to Full Rejoin when needed. Previously published tracks and subscriptions are restored automatically after a successful reconnect.
- When the device goes back online (e.g., after toggling airplane mode or losing Wi-Fi), the SDK automatically initiates reconnection if a call was active.

### Improvements

- Call capabilities are now updated in real-time when changed server-side
- Participant connection quality is now tracked and updated from the server
- Participant state changes are now properly reflected when updated server-side
- Trigger connection restart if requested by the server
- The call is now properly closed when the server signals that the call has ended
- WebSocket `Disconnected` event is now always fired from the Unity main thread, preventing potential threading issues in event handlers

### Bug Fixes

- Fixed `RenderTexture` leak — creating `RenderTexture` multiple times during a single session was not releasing the old ones
- Fixed `LeaveCallAsync` getting stuck on the stats collection task
- Fixed a race condition when attempting to connect while the underlying WebSocket is already connecting
- Fixed editor errors when destroying audio containers in edit mode

0.8.22:

- Added `participant.IsSpeakingChanged` and `participant.AudioLevelChanged` events to notify when the participant starts/stops speaking or when the volume changes

0.8.21:

- Added an option to mute an audio track locally. This mute is applied only to the current audio track on the local device. Note that a new audio track instance is created each time the same user leaves and rejoins the call. Therefore, it’s up to the integrator to cache the mute state and reapply it whenever the participant joins and adds an audio track. An example of caching can be found in this PR: https://github.com/GetStream/stream-video-unity/pull/203

0.8.20:

- Introduce `Client.SetAndroidAudioUsageMode` to allow setting Android audio mode (media or voice communication)
- Add `NativeAudioDeviceManager.GetAudioRoute()` to easily inspect current audio route on Android for debug purposes

0.8.19:

- Fix for this crash in `unity::webrtc::VideoFrameAdapter::ToI420`
- Potential fix for audio delay after pausing the app
- Fix SFU WebSocket reconnecting when Coordinator Websocket connection was lost

0.8.18:

- Force hardware AEC in calls
- Potential fix for audio delay after previously pausing/resuming the audio

0.8.17:

- Recompiled the native Android library with NDK 28 to fix missing 16KB alignment requirement for Android builds

0.8.16:

- from now on, each participant needs to explicitly set which tracks of other participants he wants to request by calling: `participant.SetIncomingVideoEnabled`. This needs to be set for all `call.Participants` when joining the call and also in reaction to `call.ParticipantJoined` event. Previously, the SDK was auto-subscribing to every joined participants but there's a server limit of 40 subscriptions. Audio subscriptions have no limit, but can also be controlled.
`participant.SetIncomingVideoEnabled` - request receiving video for this participant
`participant.SetIncomingAudioEnabled` - request receiving audio for this participant
- A typical pattern is to control the video request based on the rendering state of the UI. So the video should only be requested for participants who are currently rendered on screen. The rendering resolution should be passed to `participant.UpdateRequestedVideoResolution` to request video resolution matching the rendered resolution.

0.8.15:

- Add support for cancellation tokens. GetCallAsync/JoinCallAsync/ConnectUserAsync operations can now be cancelled via CancellationToken
- call.LeaveAsync will cancel any previous in-progress join operation
- Fixed WS reconnection issue
- Improved WebSocket disconnection handling
- Added an additional callback when the video server had disconnected.

0.8.14:

- Change `call.GetLocalParticipant()` to return null if local participant is not found
- potential fix for missing local participant in `call.Participants`
- Added `client.PauseAndroidAudioPlayback()` and `client.ResumeAndroidAudioPlayback()` methods to stop/resume all audio played by the SDK on Android. This is for better handling when the app is minimized.

0.8.13:

- Fix `call.Participants` sometimes not containing the local participant.

0.8.12:

- Better handling of `LeaveCallAsync`. This should solve the "`LeaveCallAsync` takes a long time sometimes"
- Respect video resolution set via SelectDevice. Previously, the broadcast video resolution was fixed.
- Potential crash fix in the native plugin
- Improvement to the broadcasted video handling - this can potentially improve video performance for watching users

0.8.11:

- Fix `NullReferenceException` in `SubscribeToTracksAsync` 
- Revert kicking the user out of the call when the SFU WebSocket disconnects

0.8.10:

- Fix `track.EnabledChanged` not firing for the first change

0.8.9:

- Fix `_videoTrack.EnabledChange` callback
- Add `the IStreamCall.ParticipantCount` - presents participants count to any call size (`IStreamCall.Participants` shows first 250 participants)
- Fix participant leaving the call not being immediately signaled to other users

0.8.8:

- Add stats and debug info monitoring - this will be available to browse in our new dashboard for debugging purposes
- Fix `InvalidOperationException: Collection was modified`  when the call object is updated
- Fix the black screen appearing for a watcher user when the broadcaster disables the video track before leaving the call and enables it when entering the call

0.8.7:

- Upgraded internal com.unity.webrtc package to the latest version
- The most important change here is "Support 16kb pagesizes for Android"

0.8.6:

## Improvements:
- Optimized video track
- Fixed clearing participants tracks allocations
- Improve participant leaving the call detection -> other users will be immediately notified if the leaving user left gracefuly
- Fix Android crash in the C++ layer when the AudioTrackSinkAdapter destructor is called

0.8.5:

- Fix `ArgumentNullException: Value cannot be null. Parameter name: value in UserId` exception when building `TrackSubscriptionDetails`

0.8.4:

## Android improvements:
- Fix user muting -> previously, a muted audio track would break permanently
- Add `call.MuteSelf(audio: true, video: false, screenShare: false))` and `call.MuteOthers(audio: true, video: false, screenShare: false)` helpers methods for easier muting of self or others' audio/video tracks
- Optimize + reduce build size
- Enabled built-in, hardware echo cancellation capabilities. This affects modern devices with the built-in AEC module.

0.8.3
## Android improvements:
- Enabled built-in, hardware echo cancellation capabilities. This affects modern devices with the built-in AEC module.

0.8.2
## Added:
- Enabled generating developer tokens. This allows generating authentication tokens inside the Unity app without needing a backend server. This is only suitable for the development phase and should not be used in production. The newly available static methods are: `StreamVideoClient.CreateDeveloperAuthToken(userId)` and `StreamVideoClient.SanitizeUserId(userName)` (for removing disallowed chars from a userId). This feature requires having the `Disable Auth Checks` flag enabled in Stream Dashboard.

0.8.1
- Fix IOS build process failing due to missing symbols like: `_StartAudioCapture`, `_StopAudioPlayback`, `_GetAudioProcessingModuleConfig`, `_PeerConnectionCanTrickleIceCandidates`

0.8.0

Android platform improvements
- Added echo cancellation and noise reduction to audio
- Fixed video rotation in portrait mode
- Fixed Unity ExecutionEngineException: Attempting to call method `StreamVideo.Libs.Serialization.NewtonsoftJsonSerializer::TryConvertTo<System.Single>` for which no ahead of time (AOT) code was generated.
- Improvements to call stability

0.7.0:

## Improvements:
- Added option to toggle local user camera/microphone track on/off
Improved documentation
- Added option to control video resolution per call participant - essential for bandwidth optimization. Called via `participant.UpdateRequestedVideoResolution`
- Added option to control published video resolution and FPS - the resolution & FPS are copied from the passed WebCamTexture instance
- Improved setting of custom data for call and participant objects
- Added sorted participants property to the call object -> [Call state Docs](https://getstream.io/video/docs/unity/guides/call-and-participant-state/#properties)
- Improved state management
- Added option to "pin" participants in a call (this state is reflected in "sorted participants")

## Bugfixes:
- Fixed Null Reference Exception when local camera is set to NULL
- Fixed Null Reference Exception when the client is disposed multiple times
- Fixed Null Reference Exception when the client is disposed during an async operation

## Example Project:
- Separated layout into two screens: pre-call and in-call screens
- Refactored call layout to present the dominant speaker in a big window and the rest of the participants in a scrollable list below
- Added camera/microphone controls to the Call Screen -> You can now toggle cam/mic on/off or change to another device during the call.
- Added devices monitoring - devices list will dynamically update if a device is removed or a new one is plugged in
- Fixed various UI bugs

v0.5.0:

Fixes:
* Fix null ref exception when previous dominant speaker is null

Improvements:
* Add support for changing the camera device during the call
* Add support for changing the microphone device during the call
* Update DTOs to the latest OpenAPI spec

Sample Project
* Fixes:
* Improvements:
	* Implement showing dominant speaker
	* Update getting the demo credentials to the latest requirements

v0.0.1:

Initial release
