# Livestreaming for the Unity Video SDK

> **Status:** Phase 1 implemented; Android and iOS device smoke passed
> **Created/updated:** 2026-12-22
> **Repository / scope:** Stream Video Unity SDK (`Packages/StreamVideo`). No WebRTC fork change is required for Phase 1.
> **Source snapshot:** Unity `main` at `dc6a64dce2f06f7d02a69494a50fbcc8ec55ea45`, package `0.11.0`. JS `main` `2daad0761bc435ff056a2067b4e7e4e644b4e289`. Swift `develop` `a8f299368e38b9363f34dd67888381ac4486e755`. Android `develop` `9bc44fd48524b56d4fe5d667018fe9541cac0bf8`. All three sibling checkouts were clean.
> **Deliverable:** A Unity customer can host and watch a WebRTC livestream, including backstage, go-live, stop-live, recording, HLS broadcast control, waiting-viewer state, and replay listing, with call state that stays correct. HLS in-SDK playback is a later phase.
> **Intended reader:** A developer or AI agent who has **not** read the original discussion.

> **Handoff rule:** This spec is the authoritative record of the agreed scope, background, decisions, and completion criteria. Read it completely before editing code. Do not assume undocumented context. Record material changes to the plan and the reasons in the decision log. Check off a task only when its acceptance and verification conditions pass.

## 1. Outcome and definition of done

**Goal:** Livestreaming on Unity matches the shared Stream protocol used by the JavaScript, Swift, and Android SDKs for the WebRTC host and viewer flow, HLS broadcast start/stop/state, waiting-viewer updates, join-ahead, participant counts, and recording listing. A customer can follow the official process without polling or guessing whether `call.Backstage`, `call.Egress`, and `call.ParticipantCount` are current.

**User/customer impact:** Game and app teams on Android, iOS, Windows, and macOS can ship a livestream host and a WebRTC viewer inside their existing Unity projects. Viewers who only watch do not need to publish. Hosts can prepare in backstage, go live, start HLS, stop live, and list recordings. Customers who never use livestreaming keep the current call, audio-room, and package behavior.

**Definition of done:**

- Phase 1 tasks T01–T15 and T18–T24 are checked, with the tests they name. Android physical device smoke is Unavailable. T16 and T17 stay unchecked until Q01 is decided.
- A host can join `StreamCallType.Livestream` in backstage, publish, call `GoLiveAsync`, and a second authenticated viewer can join after `call.Backstage` becomes false and receive the host tracks.
- `StartHLSAsync` / `StopHLSAsync` update `call.Egress.Broadcasting` and `call.Egress.Hls.PlaylistUrl` from the coordinator event names T01 observes.
- A connected viewer who called `GetCallAsync` sees go-live and participant-count updates without joining backstage, or T01/T06 document and test the actual watch behavior.
- Existing `GoLiveAsync()`, `StopLiveAsync()`, `StartHLSAsync()`, and `StopHLSAsync()` keep working with no required arguments.
- Oldest supported editor 2021.3 still compiles. No Unity floor increase. No new required package dependency.
- HLS playback inside the SDK is not required for Phase 1 done. Phase 2 starts only after Q01 is decided.

## 2. Problem statement and full background

### Current behavior / problem

The Unity SDK already exposes a partial livestream surface. Confirmed in this repository:

- `StreamCallType.Livestream`
- `IStreamCall.Backstage`, `GoLiveAsync()`, `StopLiveAsync()`
- `StartRecordingAsync()`, `StopRecordingAsync()`, `Recording`, `RecordingStarted`, `RecordingStopped`
- `StartHLSAsync()`, `StopHLSAsync()`, `Egress`, `Ingress`, `Settings`
- `IStreamCall.ParticipantCount`
- `StreamCall.Session.LiveStartedAt` / `LiveEndedAt`, `StreamCall.Transcribing`
- Docs samples in `Packages/StreamVideo/DocsCodeSamples/03-guides/LivestreamingSamples.cs`
- Public docs at https://getstream.io/video/docs/unity/guides/livestreaming/

That surface is incomplete and, in places, wrong:

1. **HLS coordinator event names are inconsistent across sources, and Unity handlers are empty either way.** `CoordinatorEventType` registers `call.broadcasting_started` and `call.broadcasting_stopped`. The public HLS API page still lists those old names. The events reference, JS `CallState.ts`, Swift `VideoEvent`, Android `VideoEvent.kt`, and Unity's generated DTOs use `call.hls_broadcasting_started`, `call.hls_broadcasting_stopped`, and `call.hls_broadcasting_failed`. `CoordinatorWebSocket.HandleNewWebsocketMessage` looks up `type` in the handler map and drops unknown types. If the server emits the `hls_` names, Unity drops them. If the server still emits the old names, Unity receives them and the handlers do nothing. Live traffic was not captured, so T01 must record the actual `type` strings.

2. **HLS event handlers do nothing.** `OnInternalCallBroadcastingStartedEvent` and `OnInternalCallBroadcastingStoppedEvent` are `StreamTodo` stubs. `call.hls_broadcasting_failed` is not registered.

3. **`GoLiveAsync` / `StopLiveAsync` send no body and discard the response.** Other SDKs can pass `start_hls`, `start_recording`, and related flags. Unity always posts an empty go-live/stop-live request. Local `Backstage` updates only if a later event applies the call payload. `call.live_started` does call `_cache.TryCreateOrUpdate(eventData.Call)`, so backstage can still flip if that event arrives.

4. **`StartHLSAsync` discards `playlist_url` from the start response.** Docs tell customers to read `call.Egress.Hls.PlaylistUrl`. That value stays stale if the HLS events are dropped or ignored.

5. **Waiting-viewer watch is unverified.** `GetOrCreateCallRequestInternalDTO` has no `watch` field. Unity does attach `connection_id` to every request in `RequestUriFactory`. JS `Call.get()` sets local `watching = true` after get. Swift and Android `get()` also send `connection_id`. Whether Unity `GetCallAsync` already receives later `call.live_started` / `call.updated` for that cid is **Unknown** until T01. Joining during backstage without `join-backstage` returns 403. `QueryCallsAsync` is documented as returning an empty `Calls` list in 1.0.

6. **No livestream tests.** Runtime tests join `StreamCallType.Default`. The only backstage assertion is a reconnect test that `Backstage` is restored from GetCall.

7. **HLS viewer playback is absent.** Unity join always expects SFU credentials (`RtcSession.EnsureCallHasJoinCredentials`). Generated join DTOs have no `playback_capabilities` or `playback`. Limits already say the SDK does not play HLS. Unity's built-in `VideoPlayer` does not list `.m3u8` in the 2021.3 file-compatibility table.

8. **Anonymous / guest connect is a documented 1.0 limit.** Other livestream tutorials use anonymous viewers. Unity viewers must use a signed token.

9. **Join-ahead is on the wire and missing from public state.** `CallResponseInternalDTO.JoinAheadTimeSeconds` and `BackstageSettingsResponseInternalDTO.JoinAheadTimeSeconds` exist. Public `BackstageSettings` exposes only `Enabled`. `IStreamCall` has no join-ahead property. Other SDK livestream UIs use join-ahead to let viewers enter before go-live.

10. **HLS layout is missing from generated settings.** Public `HLSSettings` exposes `AutoOn`, `Enabled`, and `QualityTracks`. Generated `HLSSettingsResponseInternalDTO` has the same three fields and no `layout`. Current API and mobile docs say livestream HLS should use the `single-participant` layout, set from the server. Unity cannot currently read that layout.

11. **Recording listing and ready/failed events are absent.** `ListRecordingsResponseInternalDTO` and `CallRecordingInternalDTO` exist. There is no public `ListRecordingsAsync` and no `/recordings` client method. `call.recording_ready` and `call.recording_failed` DTOs exist and are not registered in `CoordinatorEventType`. JS, Swift, and Android expose `listRecordings()` and use it for livestream replays.

12. **Some livestream state is on `StreamCall` only.** `StreamCall.Session` and `StreamCall.Transcribing` are public on the concrete class. `IStreamCall` has neither. `CallResponseInternalDTO.Captioning` is not mapped onto `StreamCall`.

13. **Waiting-viewer participant counts go stale.** `GetCallAsync` maps `session` onto `StreamCall.Session`, and `IStreamCall.ParticipantCount` reads `Session.ParticipantCount`. That snapshot can be current immediately after GetCall. Later `OnInternalCallSessionParticipantJoinedEvent`, `Left`, and `CountsUpdated` update only `ActiveCall`, so a waiting viewer does not see live count changes. `IStreamCall` does not expose `Session`.

14. **High-scale livestream publisher hint is missing.** JS and Android join requests can send `hint_high_scale_livestream_publisher`. Unity `JoinCallRequestInternalDTO` has no such field.

15. **Stop-live viewer leave is untested.** Stop live removes viewers without `join-backstage`. Unity WebRTC sessions leave on SFU `CallEnded` (`RtcSession.OnSfuWebSocketOnCallEnded`). `OnInternalCallSessionEndedEvent` only updates the cache. Whether a Unity viewer actually leaves after stop-live is unverified.

What already works, or is expected to work, without new APIs: joining a live `livestream` call over WebRTC, binding participant tracks, publishing camera/mic as host, recording start/stop, reading ingress/egress after a GetCall or join, Android audio usage modes, and `ParticipantCount` after join.

### Expected behavior

Customer process, matching the API and the other SDKs:

1. Backend signs a user token. Unity connects with `ITokenProvider`.
2. Host joins `StreamCallType.Livestream` with `create: true`. The call starts in backstage. Only `join-backstage` users can join, unless `join_ahead_time_seconds` allows earlier viewer join.
3. Host enables camera and microphone. Viewers do not publish.
4. A waiting viewer calls `GetCallAsync`, observes `Backstage`, `StartsAt`, join-ahead, and participant count, and waits for `call.live_started`.
5. Host calls `GoLiveAsync`. Server sends `call.live_started`. `call.Backstage` becomes false. Viewers may join.
6. Optional: host starts recording and/or HLS, either with go-live flags or with the dedicated methods.
7. WebRTC viewers join after live start, bind host tracks, and on Android set `AndroidAudioUsageMode.Media`. Hosts use `VoiceCommunication`.
8. Host calls `StopLiveAsync`. Call returns to backstage. Viewers without `join-backstage` leave. HLS stops unless `continue_hls` is requested.
9. After recording is ready, the customer lists recordings and plays the returned URL.
10. Optional later: a viewer opts into HLS playback. The backend may return an HLS grant instead of SFU credentials. That path is Phase 2.

### How we arrived at this plan

- Compared JS, Swift, and Android implementations and official docs, then inspected Unity.
- JS, Swift, and Android all treat livestream as a normal call plus backstage, go-live, recording, HLS broadcast, waiting-viewer state, and, more recently, opt-in HLS viewer playback.
- Unity already has the host REST methods, but event handling, response apply, and several public state fields are incomplete.
- A later gap pass found join-ahead, HLS layout, recording listing, captioning, waiting-viewer counts, the high-scale publisher hint, and untested stop-live leave.
- HLS playback is a different product: other SDKs ship platform players (hls.js, AVPlayer, Media3). Unity has no built-in HLS player, and customers already ship their own video plugins. Shipping a player in the core package is a high-risk dependency and collision problem.
- Therefore Phase 1 finishes the protocol and state that WebRTC livestreaming needs. Phase 2 is HLS playback, gated on a player decision.

### Why this matters for downstream Unity customers

Customers install this UPM package into existing games. A livestream feature must not raise the Unity floor, add a required native player, change default join behavior, or auto-enable the camera. Docs currently describe APIs whose HLS state can stay stale. Waiting viewers also need join-ahead, counts, and go-live without joining backstage. That produces support load even when WebRTC viewing works.

## 3. Scope and non-goals

**In scope**

- Phase 1: WebRTC livestream host and viewer, backstage/go-live/stop-live, recording start/stop/list/ready, HLS broadcast control and state, watch-before-join, join-ahead, participant counts for waiting viewers, captioning/transcribing/session exposure, optional high-scale publisher hint, tests, docs samples.
- Additive public API only, keeping current method signatures.
- Android, iOS, Windows, macOS. Linux analysis only: 1.0 docs say Linux is not a supported player.
- Unity 2021.3 through the documented editor families.

**Out of scope**

- Implementing Phase 2 HLS playback in this first delivery, unless Q01 is answered "ship a player now".
- Guest/anonymous connect.
- RTMP/WHIP/SRT ingest publishing from Unity. Reading `call.Ingress.Rtmp.Address` stays.
- Starting RTMP-out broadcasts from the Unity client. Reading `call.Egress.Rtmps` stays.
- Transcription / closed captions start-stop.
- Updating call settings, including HLS layout, from the client. Reading layout is in scope if the live payload contains it.
- Screen-share publishing, custom `RenderTexture` publishing.
- QueryCalls returning a live list. Still a 1.0 limit unless separately fixed.
- A full livestream UI sample with viewer chrome. A small docs sample is in scope.
- WebGL, UWP, Mono players, iOS simulator, Intel Mac.
- Chat SDK. Not applicable — this change is Video only.

**Must preserve**

- Existing `JoinCallAsync(type, id, create, ring, notify)` behavior. Default remains WebRTC. No HLS grant unless the customer opts in later. High-scale hint stays off unless the customer sets it.
- Existing `GoLiveAsync()`, `StopLiveAsync()`, `StartHLSAsync()`, and `StopHLSAsync()` signatures.
- Camera and microphone stay customer-controlled. Join does not start publishing by itself.
- Public namespaces `StreamVideo.*`. No `Unity.WebRTC` types on new public APIs.
- **Unity Editor support floor and documented range:** minimum 2021.3 from `Packages/StreamVideo/package.json`. Official platform overview lists 2021.3, 2022.3, 2023.2 in CI, Unity 6. README also mentions 2023.1 in older baseline notes; CI tests 2023.2. Customers may be frozen on 2021.3.

## 4. Decisions, rationale, and alternatives

| ID | Decision (confirmed/provisional) | Why / evidence | Alternatives rejected and why |
| --- | --- | --- | --- |
| D01 | Phase 1 is WebRTC livestream + HLS broadcast state + waiting-viewer/recording state. Phase 2 is HLS playback. Provisional until Q01. | Other SDKs separate broadcast control from viewer playback. Unity has no HLS player. Limits already tell customers to use an external player. | Shipping AVPlayer/ExoPlayer/Media Foundation players in core now: native plugins, IL2CPP, customer plugin collisions, Windows/macOS HLS gaps, 2021.3 risk. |
| D02 | Keep current no-arg methods. Add optional overloads for go-live/stop-live flags. Confirmed as the compatibility-preserving shape. | Public API is a customer contract. Other SDKs added flags without removing the simple call. | Replacing `GoLiveAsync()` with a required options object: source break. |
| D03 | Apply go-live/stop-live/HLS responses to call state immediately, and still handle coordinator events. Provisional. | Android `goLive` updates state from the response. Unity currently waits for events. HLS events are currently dropped or ignored. | Events only: leaves a window where `Backstage` and `Egress` are stale. |
| D04 | Register every HLS event name the live server actually emits. Keep both old and new names if both appear. Confirmed by T01. | T01 observed `call.hls_broadcasting_started` and `call.hls_broadcasting_stopped`. Old `call.broadcasting_*` did not appear. Failed was not observed because HLS succeeded. Unity registers both families and handles started/stopped/failed. | Register only one family without a live check: could drop the names the server still sends. |
| D05 | A connected viewer who called GetCall must receive `call.live_started` and participant-count updates without joining backstage. Confirmed by T01: GetCall with `connection_id` already watches. | T01 viewer received `call.live_started` after GetCall. PlayMode waiting-viewer tests saw go-live and participant-count updates. Watched cids are re-fetched after coordinator reconnect so the new `connection_id` restores watch. | Tell customers to poll GetCall as the only wait path: works as a fallback, but other SDKs keep call state live after get. |
| D06 | Do not send `playback_capabilities` in Phase 1. Confirmed for Phase 1. | An HLS grant has no SFU credentials. Unity join currently requires those credentials and would fail. | Opt in by default: would break viewers if the backend grants HLS. |
| D07 | Do not add guest/anonymous users in this work. Confirmed by existing 1.0 limits. | Documented limit. Auth is a separate feature. | Copy JS tutorial anonymous viewers: not supported on Unity. |
| D08 | HLS playback, if approved, uses a pluggable player factory, default off, matching Android's opt-in artifact idea. Provisional. | Android keeps Media3 out of core. Unity customers already use AVPro and similar plugins. | Hard dependency on one commercial player: license, size, collision, 2021.3 support. |
| D09 | Viewers must not be forced to enable camera/mic. Confirmed. | Livestream viewers are receive-only. HLS grant also requires the user cannot publish. | Auto-enable devices on join: wrong for viewers and would block a future HLS grant. |
| D10 | Expose join-ahead, captioning, transcribing, and session on the public call API. Do not expose HLS layout. Confirmed by T01. | Live GetCall HLS settings keys were `auto_on`, `enabled`, `follow_recording`, `quality_tracks`. `layout` was absent. Join-ahead, captioning, transcribing, and session are mapped. | Invent `HLSSettings.Layout`: the live payload did not contain it, and generated DTOs omit it. |
| D11 | Add `ListRecordingsAsync` and recording ready/failed events. Provisional. | Other SDKs list recordings for livestream replays. Unity already has the DTOs and start/stop recording. | Tell customers to call the server API only: possible, but unlike the other client SDKs and unlike existing Unity recording start/stop. |
| D12 | Add an optional join hint for high-scale livestream publishers, default off. Confirmed against current public OpenAPI. | Current OpenAPI JoinCallRequest has `hint_high_scale_livestream_publisher`. Unity adds it on a partial DTO and omits it unless true. Generated DTO was not hand-edited. | Always send the hint: would change default join behavior. |
| D13 | Phase 1 keeps RTMP start/stop, transcription start/stop, and settings updates on the server API. Confirmed by current Unity limits/docs. | Unity docs already say those stay on the server API. | Add every API egress/control method now: larger public surface than the current Unity contract. |

Superseded: the first spec revision treated join-ahead, HLS layout, recording listing, captioning, waiting-viewer counts, and the high-scale hint as out of the first plan. The later gap review put them in Phase 1 because customers need them for the documented livestream process.

## 5. Repository context and existing implementation

**Relevant components and paths**

| Repository / file / symbol | Current role and behavior | Planned change / reason |
| --- | --- | --- |
| `Packages/StreamVideo/Runtime/Core/StatefulModels/IStreamCall.cs` | Public call API, including go-live, HLS, recording, `Backstage`, `Egress`, `ParticipantCount` | Add optional overloads, events, `ListRecordingsAsync`, and missing state. Keep current members. |
| `Packages/StreamVideo/Runtime/Core/StatefulModels/StreamCall.cs` | Implements call state. `GoLiveAsync` forwards to client. `StartHLSAsync` ignores the response. `Session` and `Transcribing` exist here only. | Apply responses; raise events; map captioning; expose session/transcribing on the interface. |
| `Packages/StreamVideo/Runtime/Core/StreamVideoClient.cs` | Forwards go-live/HLS. `OnInternalCallLiveStartedEvent` updates cache. HLS handlers are empty. Count handlers update only `ActiveCall`. GetCall watch is unverified. | Handle HLS and recording-ready events; apply responses; confirm or add watch; update watched calls. |
| `Packages/StreamVideo/Runtime/Core/CoordinatorEventType.cs` | HLS events registered as `call.broadcasting_*`. Recording ready/failed are unregistered. | Register the names T01 observes. Register recording ready/failed. |
| `Packages/StreamVideo/Runtime/Core/LowLevelClient/WebSockets/CoordinatorWebSocket.cs` | Dispatches by JSON `type`. Unknown types are dropped. | No dispatcher change if names are registered. |
| `Packages/StreamVideo/Runtime/Core/LowLevelClient/API/Internal/InternalVideoClientApi.cs` | `POST .../go_live` and `.../stop_live` with no body. No list-recordings method. | Send optional request DTOs. Add GET recordings. |
| `Packages/StreamVideo/Runtime/Core/InternalDTO/Requests/GoLiveRequestInternalDTO.cs` | Generated go-live body already exists | Use it. Do not hand-edit generated files unless regeneration is confirmed. |
| `Packages/StreamVideo/Runtime/Core/InternalDTO/Requests/JoinCallRequestInternalDTO.cs` | No `playback_capabilities`. No high-scale hint. | Add hint in Phase 1 if current OpenAPI still has it. Playback fields stay Phase 2. |
| `Packages/StreamVideo/Runtime/Core/InternalDTO/Responses/JoinCallResponseInternalDTO.cs` | No `playback` | Phase 2 only. |
| `Packages/StreamVideo/Runtime/Core/LowLevelClient/RtcSession.cs` | Join always requires SFU token and URL. SFU `CallEnded` leaves the call. | Phase 1 unchanged except verifying stop-live leave. Phase 2 must skip SFU on HLS grant. |
| `Packages/StreamVideo/Runtime/Core/Models/CallEgressHLS.cs` | Exposes `PlaylistUrl` only | Expose `Status` as well. DTO already has it. |
| `Packages/StreamVideo/Runtime/Core/Models/BackstageSettings.cs` | Exposes `Enabled` only | Expose `JoinAheadTimeSeconds`. |
| `Packages/StreamVideo/Runtime/Core/Models/HLSSettings.cs` | `AutoOn`, `Enabled`, `QualityTracks` | Add `Layout` only after T01/T19 confirms the live payload. |
| `Packages/StreamVideo/Runtime/Core/IStreamVideoClient.cs` | GetCall / GetOrCreate / Join. Get already sends `connection_id`. | Confirm watch in T01. Add watch only if get does not already subscribe. Keep current signatures. Add join hint overload only if needed. |
| `Packages/StreamVideo/DocsCodeSamples/03-guides/LivestreamingSamples.cs` | Host go-live, recording, HLS URL | Update for watch, viewer join, Android audio mode, recordings. |
| `Packages/StreamVideo/Tests/Runtime/CallsTests.cs` | Default call type only | Add livestream runtime tests. |
| `Packages/StreamVideo/Runtime/Core/StreamVideoClient.cs` `SetAndroidAudioUsageMode` | Public Android audio mode | Document in livestream sample. No behavior change. |
| `Packages/StreamVideo/Runtime/Core/InternalDTO/Responses/ListRecordingsResponseInternalDTO.cs` | Generated list-recordings payload | Map to a public recording model. |
| `Packages/StreamVideo/Runtime/Core/InternalDTO/Events/CallRecordingReadyEventInternalDTO.cs` | Generated ready event | Register and expose. |

**Key interfaces, dependencies, and data flow**

WebRTC livestream, current Unity path:

1. `JoinCallAsync` → coordinator join → SFU credentials required → SFU session → participants/tracks.
2. Host calls `VideoDeviceManager.SetEnabled(true)` / `AudioDeviceManager.SetEnabled(true)` to publish.
3. `GoLiveAsync` posts `/call/{type}/{id}/go_live` with no body.
4. Coordinator `call.live_started` updates the cached call, including `Backstage`.
5. Viewer joins after live. Tracks arrive through the existing participant APIs.
6. Stop live: server returns the call to backstage and removes viewers. Unity WebRTC leave is expected from SFU `CallEnded`. This livestream path is untested.

HLS broadcast, current Unity path:

1. `StartHLSAsync` posts `/start_broadcasting` and ignores `playlist_url`.
2. Coordinator events are registered under old names and ignored even if delivered.
3. Customer reads `call.Egress?.Hls?.PlaylistUrl`, which updates only if some other call payload arrives.

Waiting viewer, current Unity path:

1. `GetCallAsync` fetches once and sends `connection_id`.
2. Whether later `call.live_started` arrives is unknown.
3. GetCall maps `session`, so `ParticipantCount` can be current at fetch time. Later participant joined/left/count events are ignored unless that call is `ActiveCall`.

Join credentials check:

```1353:1372:Packages/StreamVideo/Runtime/Core/LowLevelClient/RtcSession.cs
        private static void EnsureCallHasJoinCredentials(StreamCall call)
        {
            if (call == null)
            {
                throw new InvalidOperationException("Join call response did not contain call data.");
            }

            var credentials = call.Credentials;
            if (credentials == null || string.IsNullOrEmpty(credentials.Token))
            {
                throw new InvalidOperationException(
                    $"Join call response for `{call.Cid}` is missing credentials or token.");
            }
            // ...
        }
```

**Evidence and source snapshot**

- Unity repo `main` `dc6a64dc`, inspected 2026-12-21.
- JS `packages/client/src/Call.ts`: `join({ enableHlsPlayback })`, `goLive`, `startHLS`, `listRecordings`, HLS join skips SFU.
- Swift `Sources/StreamVideo/Call.swift`, `CallController.swift`, `WebRTCCoordinator+HLSPlayback.swift`, `HLSPlayer.swift`.
- Android `CallJoinCoordinator.kt`, `CallApiClient.kt`, `stream-video-android-hls`.
- Official docs listed in section 12.
- T01 live evidence, 2026-12-22, demo environment, secrets redacted:
  - HLS event `type` strings: `call.hls_broadcasting_started`, `call.hls_broadcasting_stopped`. Old `call.broadcasting_*` did not appear. `call.hls_broadcasting_failed` was not observed because HLS succeeded.
  - GetCall with `connection_id` already watches. After the viewer called GetCall, go-live delivered `call.live_started` to that viewer. No `watch` field was required.
  - Live HLS settings keys: `auto_on`, `enabled`, `follow_recording`, `quality_tracks`. `layout` was absent.
  - `join_ahead_time_seconds` was `0`. `settings.backstage.join_ahead_time_seconds` was null.
  - Early viewer join returned HTTP 403, code 17, `unrecoverable: true`, missing JoinBackstage.
  - Go-live response set `backstage: false`. Stop-live response set `backstage: true`. Start HLS returned a playlist URL; later GetCall showed HLS status `running`.
  - Stop-live REST-only capture saw `call.updated` and count updates, not `call.session_ended`. PlayMode later confirmed a viewer without join-backstage leaves and the host stays.
  - `GET .../recordings` returned 403 for the default demo user role: ListRecordings not allowed.
- HLS API docs still list `call.broadcasting_*`. Events reference and the other three SDKs use `call.hls_broadcasting_*`.
- JS list recordings path: `GET /api/v2/video/call/{type}/{id}/recordings`. Unity `InternalVideoClientApi` prefixes endpoints with `/call/...` and `RequestUriFactory` adds the `video` path segment.

## 6. Proposed implementation

**Design (Phase 1):**

1. Live-check HLS event names against the demo environment. Register the names the server actually sends. Handle started/stopped/failed.
2. On started: apply `event.call` to the cached call, copy `hls_playlist_url` if egress is empty, raise `HLSBroadcastingStarted`.
3. On stopped/failed: set broadcasting/HLS state to stopped, raise the matching event. Stopped/failed payloads have no `call` object, so update egress locally, matching JS `updateFromHLSBroadcastStopped`.
4. `GoLiveAsync` / `StopLiveAsync` apply the returned `call` immediately.
5. Add overloads:
   - `GoLiveAsync()` unchanged.
   - `GoLiveAsync(GoLiveOptions options)` **(proposed)** with `StartHls`, `StartRecording`. Do not add transcription/captions start unless product wants them.
   - `StopLiveAsync()` unchanged.
   - `StopLiveAsync(StopLiveOptions options)` **(proposed)** with `ContinueHls`, `ContinueRecording`.
6. `StartHLSAsync` applies `playlist_url` from the response when present. Playlist can still be empty until the first segment; customers wait for the started event or a later call update.
7. Watch: T01 first. GetCall already sends `connection_id`. If that already delivers `call.live_started`, document it and add a test. If not, add the watch mechanism the live API expects, without breaking current GetCall signatures.
8. Public events on `IStreamCall` **(proposed, additive)**:
   - `event Action LiveStarted`
   - `event Action HLSBroadcastingStarted`
   - `event Action HLSBroadcastingStopped`
   - `event Action HLSBroadcastingFailed`
   - `event Action<CallRecording> RecordingReady` **(proposed)**
   - `event Action RecordingFailed` **(proposed)**
   Adding interface members breaks implementers and mocks only.
9. `CallEgressHLS.Status` **(proposed additive property)**.
10. Public read-only state **(proposed, additive)**:
    - `BackstageSettings.JoinAheadTimeSeconds`
    - `IStreamCall.JoinAheadTimeSeconds` if the call payload carries it separately from settings
    - `HLSSettings.Layout` only if the live payload includes layout
    - `IStreamCall.Captioning`
    - `IStreamCall.Transcribing`
    - `IStreamCall.Session`
11. `ListRecordingsAsync()` **(proposed)** returns recording filename, URL, start, and end. Do not log recording URLs if they are signed.
12. Waiting-viewer counts: after watch is confirmed, apply participant joined/left/count events to the watched cached call, not only `ActiveCall`.
13. Optional join hint **(proposed)**: keep current `JoinCallAsync(...)`. Add an overload or options object that can send `hint_high_scale_livestream_publisher`. Default remains unset/false.
14. Stop-live: assert that a viewer without `join-backstage` leaves. If SFU `CallEnded` already does this, add the test only. If the viewer stays joined, leave from the coordinator backstage/session update.
15. Docs sample: host backstage → publish → go live with optional HLS; viewer watches, waits for `Backstage == false`, joins, binds tracks, sets Android media mode; list recordings after ready.

**Design (Phase 2, not started until Q01):**

- Join option `enableHlsPlayback`, default false.
- First join only sends `playback_capabilities: ["hls"]` when a player is available.
- Grant validation: asked-for type, https URL, player present. No fallback to WebRTC after a grant.
- Skip SFU, peer connections, and publishing.
- `PlaybackType` on the call. Participants empty.
- Leave when the call ends, or when backstage returns and the user cannot join backstage.
- Player factory owned by the customer or an optional package. Core does not take a hard dependency on AVPro or Media3.
- Do not log playlist URLs; they can contain credentials.

**Compatibility / migration:**

- Existing customer code that calls the current methods keeps compiling.
- New interface members break custom `IStreamCall` implementers and mocks.
- Default join stays WebRTC. High-scale hint stays off by default.
- GetCall watching is a behavior change if get currently does not subscribe. That is the intended fix, but confirm current watch semantics first (Q03).

**Failure modes and caveats:**

- Viewer joins during backstage: 403, unless join-ahead allows it. Surface the API error; do not retry as a generic join failure forever.
- HLS start is not instant. Empty playlist URL is not success-with-URL.
- Stop live removes viewers. Unity must handle the resulting leave/end the same way as other remote ends.
- Android viewer audio mode is customer-set today. Do not change it automatically without a product decision; wrong mode harms hosts.
- iOS audio session is configured for voice calls. A future HLS viewer needs a playback session, as Swift does. Phase 1 WebRTC viewers stay on the current call session.
- Main thread: all public APIs stay on the Unity main thread.
- IL2CPP: new DTOs and events must survive stripping via existing `link.xml` / linker processor path.
- Generated DTOs are stale relative to current OpenAPI for HLS layout and possibly the high-scale hint. Confirm live payloads before adding public fields that the current DTO cannot deserialize.

## 7. SDK Consumer Compatibility Contract

This section is mandatory for changes to Stream's Unity Video SDK, Unity Chat SDK, or its custom WebRTC fork. **The SDK is a plugin installed into customers' existing Unity projects.** The implementation must minimize conflicts with customer assemblies, third-party plugins, project settings, and build tooling. Working in the SDK sample/editor alone is insufficient.

- **Namespace and symbol hygiene:** New public types stay under `StreamVideo.Core` / `StreamVideo.Core.Models`. Proposed names: `GoLiveOptions`, `StopLiveOptions`, `CallRecording`. Avoid global types and WebRTC types.
- **Assembly isolation:** Runtime changes stay in existing StreamVideo runtime assemblies. Tests stay in existing test assemblies. No new asmdef.
- **Managed dependency coexistence:** No new NuGet/UPM dependency in Phase 1. Newtonsoft remains the existing package dependency.
- **Native dependency coexistence and Unity-version parity:** Phase 1 does not change the WebRTC fork. Phase 2 players must not collide with `webrtc` native names or with customer AVPro/ExoPlayer copies. Fork is out of scope for Phase 1.
- **Distribution and installation:** UPM package `io.getstream.video`. New files need `.meta` GUIDs. Docs samples stay in `DocsCodeSamples`. Do not change customer manifests.
- **Supported Unity Editor versions:** Keep 2021.3. No new C# feature beyond what 2021.3 already compiles in this repo. No `package.json` `unity` bump.
- **Supported-platform accuracy:** Phase 1 WebRTC livestream must work on documented players: Android ARM64, iOS 17+ device ARM64, Windows x64, macOS 12+ Apple Silicon, IL2CPP. Linux is not a 1.0 player. CI runs Editor and Runtime tests plus Android IL2CPP player builds on Ubuntu runners. That does not prove Linux players, iOS devices, Windows players, or macOS players.
- **Unity lifecycle, stability, and footprint:** Event handlers unsubscribe on dispose. Watch state must not leak after leave/disconnect. No extra per-frame work when unused.
- **Backwards compatibility:** Additive APIs only. Existing method signatures remain.
- **Customer-project smoke test:** Import the package into a clean 2021.3 project and a current Unity 6 project. Host + viewer WebRTC livestream on Android and iOS devices. Desktop players on Windows and macOS if hardware is available.
- **Chat SDK coexistence:** Phase 1 adds no new assembly, DLL, or native binary. Customers who also install Chat should keep the current coexistence behavior. T18 may import Chat if a Chat package is available; that check is optional unless a new dependency appears.

### Mandatory Unity Editor version-range compatibility matrix

**Source resolution:** `Packages/StreamVideo/package.json` requires `2021.3`. https://getstream.io/video/docs/unity/platforms/overview/ lists minimum 2021.3 and CI editors 2021.3.36f1, 2021.3.45f2, 2022.3.62f2, 2023.2.20f1, 6000.0.63f1, 6000.1.17f1, 6000.2.12f1. README also says 6000.6 opens the project. Local project editor is 2021.3.26f1. Inspected 2026-12-21.

| SDK / component | Oldest supported Editor & source | Other explicitly supported Editor families | Latest explicitly supported Editor family & source | Native/dependency implications | Evidence status |
| --- | --- | --- | --- | --- | --- |
| Chat SDK | Not applicable — out of scope | Not applicable | Not applicable | None | Not applicable |
| Video SDK | 2021.3; `package.json` and platform overview | 2022.3, 2023.2 CI, Unity 6 CI families | Unity 6 CI through 6000.2.12f1; 6000.6 opens, not in CI | Phase 1 managed only | Confirmed from repo + docs |
| Native Unity WebRTC fork | Must match Video 2021.3 | Same as Video | Same as Video | Phase 1 does not rebuild natives | Not applicable for Phase 1 |

**Oldest-version API and dependency audit:** Phase 1 uses existing `Task`, events, and Newtonsoft DTOs already used on 2021.3. No new UnityEditor API. No new player setting. `GoLiveOptions`, `StopLiveOptions`, and `CallRecording` must be simple classes with no C# features missing on 2021.3. Verify `record` is not used.

**Required verification approach:** Compile and run EditMode tests on 2021.3.45f2 or the local 2021.3.26f1, plus one Unity 6 editor. Runtime livestream tests need network and demo credentials. Android IL2CPP player on a device for host publish + viewer receive. iOS device for the same. Windows and macOS player smoke if machines exist. Do not claim a platform passed from Editor-only evidence.

**Version-range release gate:** 2021.3 compile and tests remain green. No floor increase. Missing device or editor environments stay unverified.

**Applicability and decisions for this change:** Namespace, additive API, no new dependency, main-thread events, and 2021.3 compile are the main gates. Native fork parity is N/A for Phase 1. Chat coexistence is N/A.

## 8. Ordered implementation tasks

- [x] **T01 — Confirm live HLS event names, GetCall watch, HLS layout, and stop-live leave**
  - **Why / background:** Unity registers `call.broadcasting_*`. The HLS API page still lists those names. The events reference and JS/Swift/Android use `call.hls_broadcasting_*`. GetCall sends `connection_id`; whether that watches is unverified. Generated HLS settings have no `layout`. Stop-live viewer leave is untested.
  - **Work:** Against the demo environment, start HLS on a joined call and log coordinator `type` values. Call GetCall/GetOrCreate from a second connected client that has not joined, then go live, and see whether `call.live_started` / `call.updated` / participant-count events arrive. Inspect GetCall JSON for `settings.broadcasting.hls.layout` and `join_ahead_time_seconds`. After stop-live, record whether a viewer without `join-backstage` leaves. Record exact `type` strings. Do not commit tokens or raw credential logs.
  - **Touchpoints:** Demo environment, coordinator websocket, `CoordinatorEventType.cs`, GetCall response JSON.
  - **Dependencies:** None.
  - **Caveats:** Public repo. Do not paste secrets. If both old and new names appear, handle both. Do not log playlist or recording URLs.
  - **Done when:** Written evidence of event `type` strings, get/create watch behavior, whether layout is present, and whether stop-live leaves the viewer.
  - **Verify:** Manual runtime log from a PlayMode session, with secrets redacted.

- [x] **T02 — Register and handle HLS broadcasting events**
  - **Why / background:** HLS state and playlist URL depend on these events. Handlers are empty, and failed is unregistered.
  - **Work:** Register the names confirmed in T01. On started, update the call from `event.Call` and expose the playlist URL. On stopped/failed, mark broadcasting/HLS stopped. Apply events to the watched cached call, not only `ActiveCall`.
  - **Touchpoints:** `CoordinatorEventType.cs`, `StreamVideoLowLevelClient.cs`, `StreamVideoClient.cs`, `StreamCall.cs`.
  - **Dependencies:** T01.
  - **Caveats:** Stopped/failed events have no `call` object. Do not log playlist URLs at info level in production.
  - **Done when:** After start HLS, `Egress.Broadcasting` and `Egress.Hls.PlaylistUrl` update without a manual GetCall. After stop, broadcasting becomes false.
  - **Verify:** Editor tests with injected events; runtime test in T10.

- [x] **T03 — Apply go-live and stop-live responses to call state**
  - **Why / background:** Unity discards `GoLiveResponse.call`. Android applies it. Events can be delayed.
  - **Work:** After a successful go-live/stop-live, update the cached call from the response. Keep waiting for `call.live_started` / `call.updated` as well. `GoLiveAsync` still completes when the HTTP call succeeds.
  - **Touchpoints:** `InternalVideoClientApi.cs`, `StreamVideoClient.cs`, `StreamCall.cs`.
  - **Dependencies:** None.
  - **Caveats:** Response DTO already contains `Call`. Do not change the public `Task` return type.
  - **Done when:** Immediately after `await GoLiveAsync()`, `call.Backstage` is false if the response says so.
  - **Verify:** Runtime test T10; editor test with a fake API if the harness allows.

- [x] **T04 — Add optional go-live and stop-live flags**
  - **Why / background:** Other SDKs and the API support `start_hls`, `start_recording`, `continue_hls`, `continue_recording`. Unity DTOs already exist.
  - **Work:** Add `GoLiveAsync()` unchanged and `GoLiveAsync(GoLiveOptions)` **(proposed)**. Same for stop-live. Post the generated request DTOs. Null/default options match today's empty body.
  - **Touchpoints:** `IStreamCall.cs`, `StreamCall.cs`, `InternalVideoClientApi.cs`, `GoLiveRequestInternalDTO.cs`, `StopLiveRequestInternalDTO.cs`.
  - **Dependencies:** T03.
  - **Caveats:** Additive interface members break implementers/mocks. Do not add transcription/caption flags unless product asks. Generated DTOs: confirm regeneration policy before hand-editing.
  - **Done when:** `GoLiveAsync()` still works. `GoLiveAsync` with `StartHls = true` starts HLS when the call type allows it.
  - **Verify:** Runtime test; docs sample compiles.

- [x] **T05 — Apply StartHLS response playlist URL and expose HLS status**
  - **Why / background:** Start response includes `playlist_url`. `CallEgressHLS` drops `status`.
  - **Work:** After start, update egress from the response if the URL is present. Add `CallEgressHLS.Status` **(proposed)**. Customers still wait if status is not `running`.
  - **Touchpoints:** `StreamCall.StartHLSAsync`, `CallEgressHLS.cs`, `EgressHLSResponseInternalDTO.cs`.
  - **Dependencies:** T02.
  - **Caveats:** URL may be empty until the first segment. Do not block `StartHLSAsync` until the playlist is playable.
  - **Done when:** Status is readable. Playlist URL appears from response or started event.
  - **Verify:** Runtime HLS test.

- [x] **T06 — Waiting viewer receives go-live without joining**
  - **Why / background:** Viewers must wait for `call.live_started` without joining backstage. Unity GetCall sends `connection_id`. Whether that already watches is unverified.
  - **Work:** After T01, if GetCall already receives later call events, add a regression test and document it. If it does not, add the watch behavior the live API expects. Keep current GetCall signatures.
  - **Touchpoints:** `Packages/StreamVideo/Runtime/Core/Web/RequestUriFactory.cs`, `StreamVideoClient.GetCallAsync`, `GetOrCreateCallAsync`, `GetOrCreateCallRequestInternalDTO.cs`.
  - **Dependencies:** T01.
  - **Caveats:** Watching many calls can increase websocket traffic. Disconnect/reconnect must restore watch, or document the gap. Do not add a `watch` field unless T01 shows it is required.
  - **Done when:** A connected viewer can `GetCallAsync` a backstage livestream and observe `Backstage` become false after the host goes live, without joining.
  - **Verify:** Two-client runtime test in T10. Reconnect restores watch by re-fetching watched calls on coordinator connect.

- [x] **T07 — Add public livestream events**
  - **Why / background:** Customers currently poll `Backstage` / `Egress` or use `Updated`. Other SDKs expose live and HLS events.
  - **Work:** Raise `LiveStarted`, `HLSBroadcastingStarted`, `HLSBroadcastingStopped`, `HLSBroadcastingFailed` on the main thread after state is updated. Keep `Updated` firing when call state changes.
  - **Touchpoints:** `IStreamCall.cs`, `StreamCall.cs`.
  - **Dependencies:** T02, T03.
  - **Caveats:** Additive interface members. Events must not fire after leave for a previous call.
  - **Done when:** A subscriber sees live started and HLS started/stopped in order with state already updated.
  - **Verify:** Editor and runtime tests. Runtime now asserts `LiveStarted` on the waiting viewer and `HLSBroadcastingStarted` / `HLSBroadcastingStopped` after egress state updates.

- [x] **T08 — Viewer join errors and receive-only guidance**
  - **Why / background:** Backstage join without permission is 403, unless join-ahead allows it. Viewers must not be told to enable camera.
  - **Work:** Ensure join failure surfaces `StreamApiException` with the server message. Docs sample: viewer does not enable devices. Do not auto-disable devices if the customer enabled them; document the choice. If join-ahead is set, a viewer inside that window may join; document that.
  - **Touchpoints:** join path, `LivestreamingSamples.cs`, public docs source if present in this repo.
  - **Dependencies:** T19 for join-ahead docs.
  - **Caveats:** Do not swallow 403 as a reconnect loop.
  - **Done when:** Early viewer join fails clearly when join-ahead is 0. After live start, the same viewer can join and receive tracks without publishing.
  - **Verify:** Runtime test T10.

- [x] **T09 — Editor tests for event names, state, and options**
  - **Why / background:** HLS dispatch and DTO mapping can be tested without a live call.
  - **Work:** Follow the repository test conventions. Cover: handler registration keys; started event updates egress; stopped event clears broadcasting; go-live options serialize; default go-live posts no flags; `CallEgressHLS.Status` maps; join-ahead maps; recording DTO maps; captioning maps.
  - **Touchpoints:** `Packages/StreamVideo/Tests/Editor/`.
  - **Dependencies:** T02, T04, T05, T19, T20, T21.
  - **Caveats:** Wrap files in `#if STREAM_TESTS_ENABLED`. No new asmdef. Editor tests: `StreamVideo.Tests.Editor`, no `TestsBase` unless a connection is required. Runtime tests inherit `TestsBase`. Method names use `When_<condition>_expect_<outcome>`.
  - **Done when:** New editor tests pass locally.
  - **Verify:** EditMode run.

- [x] **T10 — Runtime livestream tests**
  - **Why / background:** Protocol behavior needs two demo clients.
  - **Work:** Add `LivestreamTests` in `Tests/Runtime`. Cases: host joins livestream and sees backstage; viewer join before go-live fails when join-ahead is 0; host go-live; viewer get/watch sees live; waiting viewer sees participant count change after host join if watch works; viewer joins and receives host video if a camera exists; stop-live returns backstage and the viewer without backstage permission leaves; start/stop HLS updates egress; recording start/stop still works on livestream; list recordings after a recording if the demo app allows it. Use `ConnectAndExecute`. Do not require HLS playback.
  - **Touchpoints:** `Packages/StreamVideo/Tests/Runtime/LivestreamTests.cs`.
  - **Dependencies:** T02–T08, T19–T23.
  - **Caveats:** Demo environment rate limits. HLS or recording may be disabled on the demo app; if start HLS or recording fails for that reason, record it and keep a mocked editor test. Camera tests use existing ignore keys.
  - **Done when:** Tests pass against demo, or skipped with a recorded environment reason.
  - **Verify:** PlayMode runtime tests.

- [x] **T11 — Docs samples and public docs alignment**
  - **Why / background:** Current sample never shows the viewer wait/join path, Android audio modes, join-ahead, or recordings.
  - **Work:** Update `LivestreamingSamples.cs`. Keep samples compiling. If this repo owns docs source, update the livestream guide; otherwise list the external docs edits needed: watch, viewer flow, HLS event-driven URL, no in-SDK player, Android audio modes, no anonymous users, join-ahead, recordings.
  - **Touchpoints:** `DocsCodeSamples/03-guides/LivestreamingSamples.cs`.
  - **Dependencies:** T04, T06, T07, T19, T20, T21.
  - **Caveats:** DocsCodeSamples is editor-only and must compile against the real API.
  - **Done when:** Sample compiles and matches the supported process.
  - **Verify:** Editor compile of DocsCodeSamples.

- [x] **T12 — Platform smoke: Android and iOS devices**
  - **Why / background:** User priority is Android and iOS. CI does not run devices or iOS builds.
  - **Work:** IL2CPP player. Host publishes camera/mic in backstage, goes live, optional HLS start. Second device or editor viewer joins after live and renders/plays host media. Android viewer uses Media mode; host uses VoiceCommunication. Background/lock during a live call uses existing background-audio behavior. Stop live and confirm the viewer leaves.
  - **Touchpoints:** Sample or a minimal customer-style scene. No package dependency on sample code.
  - **Dependencies:** T02–T08, T23.
  - **Caveats:** Permissions prompts. iOS 17+ device. Not simulator.
  - **Done when:** Host and viewer complete the flow on one Android device and one iOS device, or the missing device is marked Unavailable.
  - **Verify:** Manual device checklist in section 9.

- [x] **T13 — Platform smoke: Windows and macOS players**
  - **Why / background:** Desktop players are supported, but CI does not build them.
  - **Work:** Same host/viewer WebRTC flow on Windows x64 and macOS Apple Silicon IL2CPP players. Editor host + player viewer is acceptable if two machines are missing, but record that.
  - **Touchpoints:** Desktop players.
  - **Dependencies:** T02–T08, T23.
  - **Caveats:** Editor success is not player success.
  - **Done when:** Each available desktop player completes host publish and viewer receive.
  - **Verify:** Manual checklist.

- [x] **T14 — Oldest and current Unity editor compile**
  - **Why / background:** Customers freeze editors. Local project is 2021.3.26f1. CI includes 2021.3.36f1, 2021.3.45f2, and Unity 6.
  - **Work:** Compile package and DocsCodeSamples on 2021.3 and one Unity 6 editor. Run EditMode tests on both if available.
  - **Touchpoints:** package compile, tests.
  - **Dependencies:** T09, T11.
  - **Caveats:** One patch does not prove the whole family.
  - **Done when:** Both editors compile. Failures on 2021.3 block release.
  - **Verify:** Editor compile/test logs.

- [x] **T15 — CHANGELOG and limits/docs**
  - **Why / background:** Additive API and behavior changes need release notes.
  - **Work:** CHANGELOG: HLS event handling, watch, optional go-live flags, new events, join-ahead, recordings list, captioning/session exposure, optional high-scale hint. Limits: still no in-SDK HLS player, no anonymous users, unless Phase 2 ships.
  - **Touchpoints:** `CHANGELOG.md`.
  - **Dependencies:** T04, T06, T07, T19, T20, T21, T24.
  - **Caveats:** Public changelog. No internal hostnames.
  - **Done when:** Unreleased section describes customer-visible changes.
  - **Verify:** Review.

- [ ] **T16 — Phase 2 spike: HLS player options (blocked on Q01)**
  - **Why / background:** Unity VideoPlayer does not document HLS. Other SDKs play HLS with platform players.
  - **Work:** Spike only after Q01. Compare: customer-provided player factory; optional first-party players for iOS AVPlayer and Android Media3; desktop options. Measure 2021.3, IL2CPP, Vulkan/OpenGLES, plugin collisions, size.
  - **Touchpoints:** none in core until the spike ends.
  - **Dependencies:** Q01.
  - **Caveats:** Do not add a required dependency during the spike.
  - **Done when:** Written recommendation with platform matrix.
  - **Verify:** Spike notes. No production player yet.

- [ ] **T17 — Phase 2 HLS join path (blocked on T16)**
  - **Why / background:** Other SDKs can receive an HLS grant with no SFU credentials.
  - **Work:** Add join DTOs, opt-in flag, grant validation, skip SFU, playback type, leave-on-end/backstage. Default off.
  - **Touchpoints:** join DTOs, `RtcSession`, `IStreamCall`, player factory.
  - **Dependencies:** T16, Q01.
  - **Caveats:** Never send capabilities unless a player can play the grant. Rejoin must not request HLS. Do not log playlist URLs.
  - **Done when:** Opt-in viewer can join a granted HLS livestream without SFU, or stays on WebRTC when not granted.
  - **Verify:** Runtime test with demo delivery settings, plus editor grant tests.

- [x] **T18 — Clean consumer project import**
  - **Why / background:** SDK repo success is not customer success.
  - **Work:** New Unity 2021.3 project, add the package, compile, run a host/viewer script. Repeat on Unity 6 if available. Confirm no new manifest requirements.
  - **Touchpoints:** external consumer project, not committed if it contains credentials.
  - **Dependencies:** T11, T14.
  - **Caveats:** Do not commit API secrets.
  - **Done when:** Package imports and the livestream script compiles on the oldest editor.
  - **Verify:** Consumer project compile log.

- [x] **T19 — Expose join-ahead and HLS layout as read-only state**
  - **Why / background:** Waiting UIs need join-ahead. HLS viewers need to know the composite layout. DTOs already have join-ahead. Generated HLS settings have no layout.
  - **Work:** Map `BackstageSettings.JoinAheadTimeSeconds` from the existing DTO. If `CallResponseInternalDTO.JoinAheadTimeSeconds` is populated independently, expose it on `IStreamCall` as well. After T01, if the live HLS settings payload includes `layout`, add it to the generated DTO through the project's DTO process and expose `HLSSettings.Layout`. If layout is absent, document that Unity cannot read it until DTOs are regenerated, and do not invent a value.
  - **Touchpoints:** `BackstageSettings.cs`, `HLSSettings.cs`, `HLSSettingsResponseInternalDTO.cs`, `IStreamCall.cs`, `StreamCall.cs`.
  - **Dependencies:** T01.
  - **Caveats:** Client cannot update layout; docs already say settings updates use the server API. Do not hand-edit generated DTOs unless regeneration is confirmed.
  - **Done when:** Join-ahead is readable after GetCall/join. Layout is readable if the live payload contains it.
  - **Verify:** Editor mapping tests; runtime GetCall assertion.

- [x] **T20 — List recordings and handle recording ready/failed**
  - **Why / background:** Livestream replays need a recording URL. Other SDKs list recordings. Unity has the DTOs and start/stop, not list or ready/failed events.
  - **Work:** Add `GET /call/{type}/{id}/recordings` using the existing response DTO. Add `IStreamCall.ListRecordingsAsync()` **(proposed)** returning public `CallRecording` objects with filename, URL, start, and end. Register `call.recording_ready` and `call.recording_failed`. Raise the proposed events after state is updated. Apply them to the watched cached call.
  - **Touchpoints:** `InternalVideoClientApi.cs`, `IStreamCall.cs`, `StreamCall.cs`, `CoordinatorEventType.cs`, `StreamVideoLowLevelClient.cs`, `StreamVideoClient.cs`, `Packages/StreamVideo/Runtime/Core/InternalDTO/Models/CallRecordingInternalDTO.cs`, `ListRecordingsResponseInternalDTO.cs`, new `CallRecording` model.
  - **Dependencies:** None for list. T01 is not required for recording event names; those names are already on the generated DTOs.
  - **Caveats:** Recording URLs can expire and may be signed. Do not log full URLs. Additive interface members. Confirm the exact path against current OpenAPI before coding.
  - **Done when:** After a recording exists, `ListRecordingsAsync` returns it. Ready/failed events fire when the server sends them.
  - **Verify:** Editor mapping tests; runtime test if the demo app allows recording.

- [x] **T21 — Expose captioning, transcribing, and session on IStreamCall**
  - **Why / background:** Livestream UIs show live/ended/session state. `Session` and `Transcribing` exist on `StreamCall` only. `Captioning` is unmapped.
  - **Work:** Map `Captioning` from `CallResponseInternalDTO`. Add `IStreamCall.Captioning`, `IStreamCall.Transcribing`, and `IStreamCall.Session` **(proposed)** pointing at the existing `StreamCall` members. Keep `StreamCall.Session` behavior.
  - **Touchpoints:** `IStreamCall.cs`, `StreamCall.cs`.
  - **Dependencies:** None.
  - **Caveats:** Additive interface members. `Session` can be null before a session starts. Do not add start/stop caption or transcription methods.
  - **Done when:** A customer using `IStreamCall` can read captioning, transcribing, and session live timestamps.
  - **Verify:** Editor tests; docs sample compiles.

- [x] **T22 — Update participant counts on watched calls**
  - **Why / background:** Livestream UIs show watcher count before and during join. GetCall already maps `session`, so `IStreamCall.ParticipantCount` can be current at fetch time. Count handlers currently ignore every call except `ActiveCall`, so later updates never reach a waiting viewer.
  - **Work:** After T01/T06, apply participant joined/left/count events to the cached watched call even when it is not the active joined call. Keep SFU health-check counts as the source of truth while joined, matching current `CallSession` behavior. While not joined, keep using coordinator counts, as `CallSession.UpdateParticipantCountFromCoordinator` already does.
  - **Touchpoints:** `StreamVideoClient.OnInternalCallSessionParticipantJoinedEvent`, `Left`, `CountsUpdated`, `CallSession.cs`.
  - **Dependencies:** T01, T06.
  - **Caveats:** Do not invent counts. If watch is absent, document that counts stay at the last GetCall snapshot.
  - **Done when:** A waiting viewer who called GetCall sees `ParticipantCount` change when the host joins, if watch is available.
  - **Verify:** Two-client runtime test in T10.

- [x] **T23 — Verify or fix stop-live viewer leave**
  - **Why / background:** Stop live removes viewers. Unity currently relies on SFU `CallEnded`. Session-ended only updates cache.
  - **Work:** Use T01 evidence. If the viewer already leaves, add a runtime assertion. If the viewer stays joined after backstage returns, leave the call when the local user no longer has join permission and the call is backstage, matching the WebRTC viewer contract.
  - **Touchpoints:** `RtcSession.OnSfuWebSocketOnCallEnded`, `StreamVideoClient.OnInternalCallUpdatedEvent`, `OnInternalCallSessionEndedEvent`.
  - **Dependencies:** T01.
  - **Caveats:** Hosts with `join-backstage` must stay in the call after stop-live. Do not leave the host.
  - **Done when:** Viewer without backstage permission leaves after stop-live. Host remains able to stay.
  - **Verify:** Runtime test T10; device smoke T12.

- [x] **T24 — Optional high-scale livestream publisher hint**
  - **Why / background:** Other SDKs can hint that the local user is a high-scale livestream publisher. Unity join DTO has no field.
  - **Work:** Confirm the current OpenAPI field name. Add it to the join DTO through the project's DTO process if missing. Keep current `JoinCallAsync` signatures. Add an additive overload or options object, default off.
  - **Touchpoints:** `JoinCallRequestInternalDTO.cs`, `IStreamVideoClient.JoinCallAsync`, `StreamVideoClient.JoinCallAsync`.
  - **Dependencies:** None.
  - **Caveats:** Default join must not send the hint. Additive API only. Do not hand-edit generated DTOs unless regeneration is confirmed.
  - **Done when:** Default join is unchanged. A host can opt into the hint and the join request includes it.
  - **Verify:** Editor serialization test; optional runtime join.

## 9. Verification plan and acceptance matrix

**Automated tests:**

- Editor: T09.
- Runtime: T10, demo environment, two clients.
- Existing call tests must stay green. Livestream work must not change default-call join.

**Manual integration / package-install checks:**

- T12 Android/iOS devices.
- T13 Windows/macOS players.
- T18 clean consumer import on 2021.3.
- HLS playback is out of Phase 1. Manual check: copy `PlaylistUrl` into an external player only as a customer-side experiment, not as SDK proof.

**How to test the customer process:**

1. Dashboard or default `livestream` call type, backstage enabled.
2. Two authenticated users. Host has `join-backstage`, `send-audio`, `send-video`, `start-broadcast-call`. Viewer has `join-call` and no publish, or publish unused.
3. Host joins, enables camera/mic, viewer GetCall watches and waits. Viewer reads join-ahead, `StartsAt`, and `ParticipantCount`.
4. Viewer join before go-live fails when join-ahead is 0.
5. Host `GoLiveAsync`. Viewer sees `Backstage == false`, joins, binds tracks.
6. Host `StartHLSAsync`. Both see broadcasting and a playlist URL after the started event.
7. Host `StopLiveAsync`. Viewer without backstage permission leaves. Host can remain. Call is backstage again.
8. Repeat with `GoLiveAsync` + `StartHls`.
9. Start recording, stop it, wait for ready if the demo app supports it, then `ListRecordingsAsync`.
10. Android: set audio usage before join.
11. iOS: camera/mic usage descriptions present.

**Unity Editor version coverage:**

| Editor test point | Exact Unity Editor patch version | SDK artifact / native fork revision | Scope and acceptance | Evidence / status |
| --- | --- | --- | --- | --- |
| Oldest supported Editor | 2021.3.26f1 local binary missing; tests ran on 2021.3.21f1 | current branch package | Compile, EditMode, DocsCodeSamples | Passed on 2021.3.21f1. Full EditMode 724/724. LivestreamStateTests 18/18 after coordinator registration-key coverage. One PlayMode early-join run failed on a transient websocket connect, then passed on retry. |
| Representative middle | 2022.3.69f1 local; spec listed 2022.3.62f2 | current branch package | EditMode + runtime if CI | EditMode LivestreamStateTests 17/17 passed. PlayMode LivestreamTests 11/11 passed on 2022.3.69f1, including reconnect watch restore. |
| Newest documented CI editor | 6000.2.4f1 local; CI lists 6000.2.12f1 | current branch package | Compile, EditMode, runtime | EditMode LivestreamStateTests 17/17 passed. PlayMode LivestreamTests 11/11 passed on 6000.2.4f1, including reconnect watch restore. |
| WebRTC ↔ Video parity | N/A for Phase 1 | fork unchanged | N/A | Not applicable |

| Target / consumer scenario | Relevant SDK and version | Expected result | How to verify | Evidence/status |
| --- | --- | --- | --- | --- |
| Unity Editor 2021.3 PlayMode | Video package | Host/viewer WebRTC livestream | Runtime tests | LivestreamTests 11 tests on 2021.3.21f1: 10 passed on the first full run, including reconnect watch restore. `When_host_goes_live_expect_waiting_viewer_sees_backstage_false` failed once with a connection reset, then passed on retry. CallsTests 3/3 passed. Remaining default-call suites: BackgroundFilterTests 3/3, CallPinsTests 4/4, CustomDataTests 3/3, RTCStatsReportTests 1/1. CallAudioTests skipped in Editor (Android/iOS players only). ConnectionTests is commented out. StreamVideoTrackTests skipped or aborted: decoded texture did not arrive, then Metal shared-memory allocation failed while another Unity editor was open. CallsTests video receive still passed. |
| Android ARM64 IL2CPP device | Video package | Host publish, viewer receive, audio modes, stop-live leave | T12 | Passed: SM-A356B Android 16 IL2CPP. Host published and went live; macOS and iPhone viewers received host video and left after stop-live. Mac and iPhone hosts + Android viewer received host video and left after stop-live. Host capture used `VOICE_COMMUNICATION`. Sleep during a live host call kept `ActiveCall`; resume succeeded. |
| iOS 17+ device | Video package | Host publish, viewer receive, stop-live leave | T12 | Passed: iPhone 12 IL2CPP host published and went live; macOS viewer received host video and left after stop-live. macOS host + iPhone viewer received host video and left after stop-live. Lock/background during the live call was not exercised; smoke recorded `backgrounded=False`. |
| Windows x64 IL2CPP | Video package | Host/viewer WebRTC | T13 | Unavailable: this machine is macOS |
| macOS Apple Silicon IL2CPP | Video package | Host/viewer WebRTC | T13 | Passed: two IL2CPP players, host selected camera, viewer received host video, stop-live left the viewer |
| Linux player | Video package | Not a 1.0 target | Do not claim support | Excluded |
| Clean consumer import | 2021.3 and Unity 6 | Package compiles, no new deps | T18 | Compile passed on 2021.3.21f1 and 6000.2.4f1. Unity 6 macOS IL2CPP consumer host/viewer run passed. |
| HLS in-SDK playback | Phase 2 | Not in Phase 1 | T16/T17 | Not started |

**Out-of-matrix exclusions:** WebGL, UWP, Mono players, iOS simulator, Intel Mac, Linux player. HLS playback. Anonymous users.

**Release gate:** T01–T15 and T18–T24 complete for Phase 1. 2021.3 compile. Android and iOS device checks, or explicit Unavailable with owner. No unverified check marked passed. Phase 2 is not a Phase 1 release gate.

## 10. Risks, edge cases, and mitigations

| Risk / edge case | Trigger and impact | Mitigation / owner task |
| --- | --- | --- |
| HLS events dropped or ignored | Server may send `call.hls_broadcasting_*` or `call.broadcasting_*`; Unity registers only the old names and handlers are empty | T01, T02 |
| Playlist URL treated as immediately playable | Start returns before first segment | T05, docs: wait for started/running |
| Viewer joins too early | Backstage 403 unless join-ahead allows it | T08, T10, T19 |
| GetCall may not watch | Viewer cannot see go-live if `connection_id` does not subscribe | T01, T06 |
| Waiting viewer counts stay stale | Count handlers update only `ActiveCall` | T22 |
| Stop live kicks viewers | Viewer session ends; host with backstage permission should stay | T23, T10 |
| HLS start disabled on demo app | Runtime HLS test fails for environment reasons | T10 records skip; editor tests still cover mapping |
| Recording disabled on demo app | List/ready tests cannot run live | T10 records skip; T20 editor mapping remains |
| HLS layout missing from DTOs | Public layout cannot be read | T01, T19; do not invent a value |
| Go-live flags start unexpected recording/HLS | Call type `available` vs `auto-on` | Document flags; default overload sends no flags |
| Android audio mode | Viewer left in VoiceCommunication | Docs/sample; do not auto-switch without decision |
| iOS voice session vs future HLS playback | HLS needs playback category | Phase 2, follow Swift `HLSAudioSession` |
| Interface additions | Custom `IStreamCall` mocks break | CHANGELOG, additive-member note |
| Customer HLS player collision | Phase 2 native plugin vs AVPro | D08, T16 |
| 2021.3 compile break | New syntax or API | T14 |
| Logging playlist or recording URLs | URLs may contain credentials | Do not log full URLs |
| Linux / unsupported players | Accidental support claim | Docs stay aligned with platform overview |
| High-scale hint sent by default | Changes join behavior for every call | T24 default off |

## 11. Open questions, assumptions, and blockers

| ID | State | Question / assumption | Consequence / how to resolve |
| --- | --- | --- | --- |
| Q01 | Blocking for Phase 2 only | Should Unity ship in-SDK HLS playback, a player factory, or keep "bring your own player"? | Phase 1 can proceed. Phase 2 waits. |
| Q02 | Assumed | Phase 1 does not add transcription/caption go-live flags. | Add later if product wants parity with every API flag. |
| Q03 | Answered | Does current GetCall already watch because every request sends `connection_id`? | Yes. T01 viewer received `call.live_started` after GetCall. T06 is a test plus docs, plus reconnect restore. |
| Q04 | Non-blocking | Does the demo app allow HLS broadcast and recording for runtime tests? | T10. If not, keep editor coverage and a manual dashboard check. |
| Q05 | Assumed | Default join remains WebRTC even after Phase 2. | Matches JS/Swift/Android defaults. |
| Q06 | Non-blocking | If GetCall does not currently watch, should it start watching by default? | Prefer yes, because waiting viewers need `call.live_started`. Confirm with T01 before changing get behavior. |
| Q07 | Answered | Does the live HLS settings payload include `layout` even though Unity's generated DTO does not? | No. T01 live keys were `auto_on`, `enabled`, `follow_recording`, `quality_tracks`. Layout stays unexposed. |
| Q08 | Assumed | Phase 1 adds list recordings and ready/failed events because other client SDKs expose them for livestream replays. | If product wants recordings to stay server-only, drop T20 and keep the current limit. |

If Q01 stays open, Phase 1 is still implementable.

## 12. References and handoff notes

**Material from the original discussion:** User asked how livestreaming is implemented in JS, Swift, and Android, for a Unity plan, the customer process, and how to test, with Android and iOS first, plus Windows, macOS, Linux, and the supported Unity version range. A later question asked whether any SDK implementation was missing; that review added join-ahead, HLS layout, recording listing, captioning/session exposure, waiting-viewer counts, stop-live leave, and the high-scale publisher hint. No Linear issue matched this Video livestream work. Current Unity branch is `main` with unrelated local changes; this spec does not modify those files.

**Source references:**

- Unity: `IStreamCall.cs`, `StreamCall.cs`, `StreamVideoClient.cs`, `CoordinatorEventType.cs`, `InternalVideoClientApi.cs`, `RtcSession.cs`, `BackstageSettings.cs`, `HLSSettings.cs`, `CallSession.cs`, `LivestreamingSamples.cs`, `CHANGELOG.md`, `README.md`, `Packages/StreamVideo/package.json`.
- JS: `packages/client/src/Call.ts`, `store/CallState.ts`, `hls/HlsPlaybackManager.ts`, `Call.hls.test.ts`. Repo `main` `2daad076`.
- Swift: `Sources/StreamVideo/Call.swift`, `Controllers/CallController.swift`, `WebRTCCoordinator+Connecting.swift`, `WebRTCCoordinator+HLSPlayback.swift`, `HLSPlayer.swift`, `HLSAudioSession.swift`. Repo `develop` `a8f29936`.
- Android: `CallApiClient.kt`, `CallJoinCoordinator.kt`, `stream-video-android-hls`. Repo `develop` `9bc44fd4`.
- Docs:
  - https://getstream.io/video/docs/unity/guides/livestreaming/
  - https://getstream.io/video/docs/unity/guides/limits/
  - https://getstream.io/video/docs/unity/platforms/overview/
  - https://getstream.io/video/docs/api/streaming/overview/
  - https://getstream.io/video/docs/api/streaming/backstage/
  - https://getstream.io/video/docs/api/streaming/hls/
  - https://getstream.io/video/docs/api/call-lifecycle/
  - https://getstream.io/video/docs/api/webhooks/events/
  - https://getstream.io/video/docs/javascript/guides/hls-playback/
  - https://getstream.io/video/docs/ios/guides/livestreaming/
  - https://getstream.io/video/docs/android/guides/livestreaming/
  - https://docs.unity3d.com/2021.3/Documentation/Manual/VideoSources-FileCompatibility.html

**Cross-SDK findings used by this spec:**

JavaScript (`main` `2daad076`):
- Livestream is a normal `Call`. Host uses `goLive(data)` / `stopLive(data)`, `startHLS()`, `stopHLS()`, `listRecordings()`.
- `get()` / `getOrCreate()` set local `watching = true` and send `connection_id`.
- Viewer join defaults to WebRTC. `join({ enableHlsPlayback: true })` sends `playback_capabilities: ['hls']` only on the first join, and only if `isHlsPlaybackSupported()` (web yes, React Native only after a player is registered).
- Join request can include `hint_high_scale_livestream_publisher`.
- If the join response has `playback`, `joinHlsPlayback` skips SFU, sets `playbackType` to hls, and the app binds a `<video>` via `bindHlsVideoElement` / hls.js.
- Grant checks: asked-for type, https URL. No WebRTC fallback after a grant. Rejoin never asks for HLS.
- `CallState` handles `call.live_started` and `call.hls_broadcasting_started|stopped|failed`. Started applies `event.call`. Stopped/failed clear broadcasting locally. HLS viewers follow a new playlist when status is `running`. HLS viewers leave on call end or backstage unless they can join backstage.
- Tests: `Call.hls.test.ts`, `CallState.test.ts`.
- Recommendation: Adopt protocol and state handling. Adapt player binding. Do not copy browser autoplay/PiP.

Swift (`develop` `a8f29936`):
- `Call.join(..., enableHLSPlayback: false)`. First join may send `playbackCapabilities: ["hls"]`. Rejoin/migrate send none.
- `WebRTCAuthenticator` rejects an unsolicited grant. HLS grant blanks SFU setup, turns audio/video off, configures `HLSAudioSession` for playback, and enters `HLSPlaybackStage`. No SFU reconnect.
- `HLSPlayer` is an `AVPlayer` subclass. UI uses `HLSVideoRendererView` or `LivestreamPlayer`.
- `goLive(startHls:startRecording:startTranscription:)`, `startHLS()`, `listRecordings()`. `CallState` applies `call.live_started` and HLS started/stopped. Failed is currently a no-op in `CallState.updateState`; do not copy that.
- HLS viewer leaves on call end, or on backstage unless the join was already backstage.
- Tests: `CallController_Tests.swift`, `WebRTCCoordinatorStateMachine_HLSPlaybackStageTests.swift`.
- Recommendation: Adopt protocol. Adapt player and audio session. Do not copy SwiftUI/CallKit.

Android (`develop` `9bc44fd4`):
- `Call.join(enableHlsPlayback = false)`. Capabilities are sent only if the flag is true **and** `hlsPlayerFactory` is registered. No factory means the flag is ignored, because a grant has no SFU credentials.
- Join request can include `hintHighScaleLivestreamPublisher`.
- `joinPlayback` validates HLS type, https URL, and player. Returns `EmptyRtcSession`. No SFU reconnect. Participants empty.
- Player lives in optional artifact `stream-video-android-hls` (Media3 ExoPlayer). Core has only `HlsPlayer` / factory interfaces.
- `CallApiClient.goLive` applies `GoLiveResponse.call`. `startHLS` applies playlist URL immediately. `listRecordings` exists.
- `CallState` applies `call.live_started` and `call.updated`. `CallEventManager` follows HLS playlist on started. Broadcasting also updates from call payloads.
- HLS viewer leaves on session end or backstage unless the user can join backstage.
- Tests: `CallJoinCoordinatorTest.kt` HLS cases around line 1783.
- Recommendation: Adopt protocol and the opt-in player split. Adapt away from Compose UI.

Consensus among inspected SDKs: livestream is a call type; backstage + go-live; WebRTC viewers join after live; HLS broadcast is separate from HLS viewer playback; HLS playback is opt-in, first-join only, and skips SFU; recordings can be listed from the client. Unity does not yet match HLS event handling, go-live flags, immediate go-live/HLS state apply, recording listing, join-ahead exposure, or HLS playback. Waiting-viewer watch on Unity is unverified.

**Progress notes:** Spec written 2026-12-21. Updated the same day to include the later gap review. Phase 1 protocol and state implemented 2026-12-22 on `feature/UNI-374-livestream-host-viewer-protocol`. T01–T11, T13–T15, T18–T22, and T24 are checked from editor, PlayMode, consumer compile, macOS IL2CPP players, and redacted live evidence. Waiting-viewer reconnect restored watch on 2021.3.21f1, 2022.3.69f1, and 6000.2.4f1 PlayMode. PlayMode and iOS device smoke confirmed stop-live leave, so T23 is checked. T12 is checked: SM-A356B Android 16 host and viewer smoke passed with macOS and iPhone peers; iPhone 12 host and viewer smoke passed with macOS and Android peers. Android sleep during a live host call kept the call joined. iOS lock/background was not exercised. T16/T17 stay blocked on Q01.

External docs edits still needed, because the livestream guide lives outside this repo:
- `GetCallAsync` watches the call; waiting viewers can observe `Backstage`, `LiveStarted`, join-ahead, and `ParticipantCount` without joining.
- Viewer flow: wait for live, join without enabling camera/mic, leave after stop-live unless the user can join backstage.
- HLS playlist URL can stay empty until the first segment; wait for `HLSBroadcastingStarted` or status `running`.
- Coordinator HLS events are `call.hls_broadcasting_*`.
- No in-SDK HLS player and no anonymous users.
- Android viewers should set `AndroidAudioUsageMode.Media` before join; hosts typically keep `VoiceCommunication`.
- Join-ahead and `ListRecordingsAsync` / `RecordingReady`.
- HLS layout is not readable from the current live payload.

T20 runtime listing was skipped: demo user `ListRecordings` returned 403. Editor mapping covers the DTO. Recording start/stop did update `Recording` in PlayMode.
