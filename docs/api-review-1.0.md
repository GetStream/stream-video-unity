# Stream Video Unity SDK 1.0 public API review

Status: proposed for sign-off ([UNI-257](https://linear.app/stream/issue/UNI-257/v1-028-freeze-the-public-api-behind-compatibility-shims), gate G7).

From 1.0 onward, the public surface of `StreamVideo.Core` and `StreamVideo.Libs` is a customer contract. Versions 0.x were experimental, so this review breaks it once instead of adding compatibility shims. The CHANGELOG lists every break with a migration note.

The CI API baseline ([UNI-258](https://linear.app/stream/issue/UNI-258)) should snapshot the surface described here. `Tests/Editor/PublicApiSurfaceTests.cs` already guards the most important rules below.

## Rules

1. Public signatures do not expose `Unity.WebRTC`, `Google.Protobuf`, `StreamVideo.v1` (SFU protobuf), or `StreamVideo.Core.InternalDTO` types.
2. Objects the SDK creates and disposes do not expose `IDisposable`. The app disposes only `IStreamVideoClient`.
3. Operations that call the server return `Task` and end in `Async`. Failures surface through the task.
4. Credentials for internal services (SFU token, ICE servers) are not public.
5. Plumbing that exists for the SDK's own wiring (HTTP, WebSocket, serialization, logging, time, network monitoring) is `internal`.
6. Types meant to be created only by the SDK have no public constructors, and classes that must not be extended are `sealed`.

## Decisions

### Changed in 1.0

| Area | Before (0.11) | 1.0 |
| --- | --- | --- |
| Tracks | `BaseStreamTrack<TTrack>` with a public constructor taking a `Unity.WebRTC` track | Non-generic `BaseStreamTrack`; `StreamVideoTrack` and `StreamAudioTrack` are sealed with internal constructors |
| Track, participant and device manager disposal | `IStreamTrack`, `IStreamVideoCallParticipant`, `IStreamVideoDeviceManager`, `IStreamAudioDeviceManager` were `IDisposable` | Not `IDisposable`; disposed by the SDK |
| SFU credentials | `IStreamCall.Credentials` exposed the SFU URL, SFU token and ICE servers | Removed; `Credentials`, `SFU` and `ICEServer` are internal |
| Muting | `void MuteSelf(...)`, `void MuteOthers(...)` dropped server errors | `Task MuteSelfAsync(...)`, `Task MuteOthersAsync(...)` |
| HLS | `StartHLS()`, `StopHLS()` returned `Task` without the `Async` suffix | `StartHLSAsync()`, `StopHLSAsync()` |
| WebRTC update loop | `IStreamVideoClientEventsListener.WebRTCUpdateCoroutine()` was public, and docs suggested running it from app code | Removed from the public API; the SDK's runner drives it |
| Video rotation | `StreamVideoTrack.VideoRotationAngle`; receivers rotated the view | Removed; senders rotate frames before encoding, so received video is upright |
| Local camera preview | `IStreamVideoDeviceManager.GetSelectedDeviceWebCamTexture()` returned `WebCamTexture` | Removed from the public API; use `IStreamVideoDeviceManager.GetLocalPreviewTexture()` (`Texture`) |
| Libs plumbing | `IHttpClient`, `IWebsocketClient`, `ISerializer`, `ILogs`, `ITimeService`, `INetworkMonitor`, `IApplicationInfo`, their implementations, `NativeAudioDeviceManager`, `IOSAudioManager`, string and URI helpers, `IStreamVideoClientRunner`, `IStreamDependenciesFactory` | Internal or removed |
| `StreamDependenciesFactory` | Public virtual factory for all plumbing | Sealed; only `CreateTokenProvider` and `CreateDemoCredentialsProvider` are public |
| `TokenProvider`, `StreamDemoCredentialsProvider` | Public constructors taking internal plumbing | Created through `StreamDependenciesFactory` |
| Core plumbing | `IAuthProvider`, `IConnectionProvider`, `IStreamVideoLowLevelClient`, `ConnectionStateChangeHandler`, `ConnectionHandler`, `QueryOperatorTypeExt` | Internal |
| Native audio processing | `IStreamVideoClient.SetAudioProcessingModule(...)`, `IStreamVideoClient.GetAudioProcessingModuleConfig(...)` | Removed from the public API; SDK manages native APM automatically. Typed `AudioProcessingConfig` / `NoiseSuppressionLevel` stay internal on `IInternalStreamVideoClient` for SDK debugging |

### Kept public on purpose

- `IStreamVideoClientEventsListener.Update()`, `Destroy()` and `OnApplicationPause(bool)`. In Play Mode, `StreamVideoClient.CreateDefaultClient` creates a hidden runner that calls them. Outside Play Mode the runner does not start, and apps must call them. They are documented as manual-runner hooks.
- `StreamVideoClient` as a class. It has no public constructor, so it cannot be created or subclassed outside the SDK. Its static helpers (`CreateDefaultClient`, `CreateDeveloperAuthToken`, `SanitizeUserId`) are used by apps and samples.
- `CoreAssemblyLinkXmlInstaller`, `LibsAssemblyLinkXmlInstaller` and `PackageXmlInstallerBase`. Unity discovers build callbacks by reflection. Making them internal could silently disable the IL2CPP stripping protection.
- `StreamApiExceptionExtensions.IsRateLimitExceededError`, which apps use for retry decisions.
- `TaskUtils.LogIfFailed(this Task)`, used by samples and apps to observe fire-and-forget tasks. The overload that takes the internal `ILogs` is internal.
- The `StreamVideo.Libs.KeyboardAvoidance` types, which are a supported mobile UI helper.
- The delegates `ParticipantJoinedHandler`, `ParticipantLeftHandler` and `ParticipantTrackChangedHandler`. `IStreamCall` events use them, so they are part of the contract even though they live in the `StreamVideo.Core.LowLevelClient` namespace. Moving them would break every subscriber for no functional gain.

### Follow-ups (not blocking this gate)

- `CallingState` and `CallingStateChangedHandler` are public but not reachable from any public member. Public call state is planned in V1-025; decide there whether to expose or internalize them.
- `ITokenProvider` is public, but `IStreamVideoClient` has no public way to accept one. Token refresh is planned in V1-010.
- `IStreamCall` events use delegates from the `LowLevelClient` namespace (see above). Any namespace cleanup must wait for a major release.

## Threading contract

- Call every SDK API from Unity's main thread. The SDK is not thread-safe.
- `Update()` must run once per frame on the main thread. The SDK's runner does this in Play Mode. WebSocket messages are received on a background thread, queued, and handled during `Update()`, so SDK events are raised on the main thread.
- `async` SDK methods resume on Unity's main-thread `SynchronizationContext`. `Core` code does not use `ConfigureAwait(false)`, so a task awaited on the main thread completes there. Awaiting an SDK task from a background thread is not supported.
- Event handlers run synchronously on the main thread. An exception thrown by a handler is caught and logged and does not break SDK state, and remaining handlers still run.
- `IDeviceManager<T>.IsEnabled` and `IsEnabledChanged` represent the **requested** device state set by `Enable()`, `Disable()`, `SetEnabled()`, and `SelectDevice()`, distinct from asynchronous OS capture startup and call publishing. If camera or microphone capture fails to start or times out, the SDK stops capture, reverts `IsEnabled` to `false` (raising `IsEnabledChanged(false)`), and raises `IStreamVideoDeviceManager.DeviceError` or `IStreamAudioDeviceManager.DeviceError`.
- `IStreamVideoClient.Dispose()` must be called on the main thread. After it returns, SDK-owned objects (calls, participants, tracks, device managers) must not be used.
- Not verified on device: the threads used by the custom WebRTC fork for its own callbacks. The SDK relies on the fork dispatching them through Unity's `SynchronizationContext`, as upstream `com.unity.webrtc` does.

## Mixed-version calls and video rotation

Clients up to 0.11 sent unrotated frames and published the camera angle as the `videoRotationAngle` key in participant custom data. Receivers rotated the view by that angle. From 1.0, senders rotate frames before encoding (`PublisherVideoRotator`) and no longer publish the key.

| Sender | Receiver | Result |
| --- | --- | --- |
| 1.0 | 1.0 | Upright |
| 1.0 | 0.11 | Upright. The 0.11 receiver finds no angle and does not rotate |
| 0.11 | 1.0 | **Sideways when the sender's camera is rotated (for example, a phone in portrait)** |
| 0.11 | 0.11 | Upright |

Known limitation: 1.0 does not read `videoRotationAngle`, so video from a rotated 0.11 sender appears sideways. Upgrade all clients to 1.0. Clients must never send the key again, because 0.11 receivers would rotate already-upright video a second time.

## Editor and non-Play-Mode use

- The default runner only starts in Play Mode. Outside Play Mode, call `Update()` every frame, `OnApplicationPause(bool)` on pause and resume, and `Destroy()` (or `Dispose()`) at teardown.
- The SDK no longer exposes the WebRTC update loop. Outside Play Mode, remote video textures update only if the app runs `Unity.WebRTC.WebRTC.Update()` as a coroutine itself (for example with Editor Coroutines). Proposed for sign-off: calls outside Play Mode are not a supported 1.0 scenario.
