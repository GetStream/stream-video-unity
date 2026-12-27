# UI Toolkit Example Livestreaming Controls

> **Status:** Implemented (CI compile & device verification pending)
> **Created/updated:** 2026-12-26
> **Repository / scope:** Stream Video Unity SDK (`Packages/StreamVideo/Samples~/VideoChatUIToolkit` and imported project copy under `Assets/Samples/Stream Video & Audio Chat SDK/0.11.0/Video Chat UI Toolkit Example`, if kept in sync). Core SDK and native WebRTC fork are unchanged.
> **Source snapshot:** `stream-video-unity` local workspace (`package.json` `0.11.0`, `unity: 2021.3`); PR #322 (`feature/UNI-374-livestream-host-viewer-protocol`) inspected via diff; Android `stream-video-android` and Swift `stream-video-swift` reference SDKs inspected 2026-12-25.
> **Deliverable:** Extended `VideoChatUIToolkit` sample supporting `StreamCallType.Livestream` Host and Viewer flows (call-type selection, backstage waiting/watch via `GetCallAsync`, go-live/stop-live with options, HLS broadcast controls and status, recording controls and listing, Android viewer `Media` audio mode, and host-focused viewer stage) so livestream features from PR #322 can be validated manually in Editor and on devices.
> **Intended reader:** A developer or AI agent who has **not** read the original discussion.

> **Handoff rule:** This spec is the authoritative record of the agreed scope, background, decisions, and completion criteria. Read it completely before editing code. Do not assume undocumented context. Record material changes to the plan and the reasons in the decision log. Check off a task only when its acceptance and verification conditions pass.

## 1. Outcome and definition of done

**Goal:** Extend `Packages/StreamVideo/Samples~/VideoChatUIToolkit` so a developer or QA tester can run two instances of the sample (Editor, desktop, Android, iOS) to end-to-end test all Phase 1 livestreaming features introduced in PR #322, following the same Host/Viewer patterns used in `stream-video-android` and `stream-video-swift`.

**User/customer impact:** Customers who import the `Video Chat UI Toolkit Example` sample from UPM get a working reference for WebRTC livestreaming (host backstage setup, go-live/stop-live, waiting-viewer watch, HLS broadcast state, recordings, and Android viewer audio routing) without breaking the existing `Default` video-calling flow.

**Definition of done:**

- Tasks `T01`–`T10` are checked off.
- `Default` call flow in `VideoChatUIToolkit` behaves identically to today when `Default` is selected.
- `Livestream` Host flow can start a livestream in backstage, publish camera/mic, toggle `GoLiveAsync` / `StopLiveAsync` (with optional `StartHls` / `StartRecording` / `ContinueHls` / `ContinueRecording`), start/stop HLS, start/stop/list recordings, and see live status (`Backstage`, `ParticipantCount`, `Egress`, `Session`, `Recording`).
- `Livestream` Viewer flow can watch a call via `GetCallAsync` without joining, observe `Backstage`, `JoinAheadTimeSeconds`, `StartsAt`, and `ParticipantCount` updates, receive `LiveStarted`, join receive-only (camera/mic off, Android `AudioUsageMode.Media`), render the host's video full-stage, and cleanly handle `StopLiveAsync` (returning to the backstage waiting state or exiting).
- Sample compiles on Unity 2021.3 (minimum supported Editor) and Unity 6, and builds on Android ARM64 IL2CPP and iOS IL2CPP.

## 2. Problem statement and full background

### Current behavior / problem

PR #322 (`Keep livestream host and viewer call state current (UNI-374)`) implements the Phase 1 livestream protocol and state updates in `Packages/StreamVideo/Runtime/Core`, but `Packages/StreamVideo/Samples~/VideoChatUIToolkit` has no livestream support:

1. **Hardcoded call type:** `VideoChatApp.CallType` returns `StreamCallType.Default` (or `StreamCallType.Custom("default-no-recording")` for Pronto). There is no way to start or join `StreamCallType.Livestream`.
2. **No Watch / Backstage waiting path:** `StartCallScreen` only calls `GetCallAsync` to check existence (`CallExistsAsync`) and then pushes the user into `LobbyScreen` → `JoinCallAsync`. There is no way to stay on a waiting screen watching `Backstage`, `LiveStarted`, `JoinAheadTimeSeconds`, and `ParticipantCount` without joining (which fails with HTTP 403 `Unrecoverable` during backstage when `JoinAheadTimeSeconds == 0`).
3. **No Host vs. Viewer separation:** `LobbyScreen` and `VideoChatApp` default to enabling camera/mic (`_enableCameraByDefault = true`, `_enableMicrophoneByDefault = true`) and do not configure `AndroidAudioUsageMode.Media` for viewers.
4. **No Go-Live / HLS / Recording controls or status UI:** `CallScreen` has no buttons for `GoLiveAsync`, `StopLiveAsync`, `StartHLSAsync`, `StopHLSAsync`, `StartRecordingAsync`, `StopRecordingAsync`, or `ListRecordingsAsync`, and displays no readout for `Backstage`, `Egress.Broadcasting`, `Egress.Hls.Status`, `Egress.Hls.PlaylistUrl`, `ParticipantCount`, `Session.LiveStartedAt`, `Captioning`, or `Transcribing`.
5. **Viewer stage shows an empty local tile:** `CallScreen` renders every participant in `_tiles`, including a receive-only local viewer with camera off.

### Expected behavior

Aligned with `stream-video-android` and `stream-video-swift`:

1. **Call Type selection:** On `StartCallScreen`, the user can select `Default` or `Livestream`.
2. **Host flow (`Livestream`):**
   - Tapping **Start Livestream (Host)** generates a call ID and opens `LobbyScreen` with camera/mic enabled and an optional toggle for `JoinCallOptions { HintHighScaleLivestreamPublisher = true }`.
   - Android Host keeps `AndroidAudioUsageMode.VoiceCommunication`.
   - Joining with `create: true` enters `CallScreen` in `BACKSTAGE` state.
   - `CallScreen` exposes Host controls (gated on `OwnCapability.JoinBackstage` / `OwnCapability.StartBroadcastCall`): **Go Live / Stop Live** (with `GoLiveOptions` / `StopLiveOptions` toggles), **Start / Stop HLS**, and **Record / Stop / List Recordings**.
3. **Viewer flow (`Livestream`):**
   - Tapping **Watch / Join Livestream (Viewer)** bypasses `LobbyScreen` (camera and mic remain disabled) and sets `AndroidAudioUsageMode.Media` on Android before joining.
   - First calls `GetCallAsync(StreamCallType.Livestream, callId)` and binds the watched `IStreamCall` to `CallScreen` in a **Waiting / Backstage** overlay (showing `Backstage`, `StartsAt` countdown, `JoinAheadTimeSeconds`, and live `ParticipantCount`), plus a **"Try Early Join"** button (to test 403 rejection) and an **"Auto-join on LiveStarted"** toggle.
   - When `LiveStarted` fires (or the user taps **Join Stream**), calls `JoinCallAsync(..., create: false)` receive-only and renders the publishing host's video full-stage without an empty local viewer tile, overlaid with a `LIVE` badge, live `ParticipantCount`, `Session.LiveStartedAt` duration, and status drawer.
   - When the host calls `StopLiveAsync`, the viewer leaves (`CallEnded`) and—if watching in auto-wait mode (matching Swift's `JoinPolicy.live`)—re-fetches `GetCallAsync` to return to the Waiting / Backstage overlay for the next go-live.

### How we arrived at this plan

- Inspected `Packages/StreamVideo/Samples~/VideoChatUIToolkit` (`VideoChatApp.cs`, `StartCallScreen.cs/.uxml`, `LobbyScreen.cs/.uxml`, `CallScreen.cs/.uxml`).
- Inspected PR #322 (`feature/UNI-374-livestream-host-viewer-protocol`) and `docs/specs/2026-12-21-livestreaming.md` to confirm all available Phase 1 APIs and test gaps.
- Inspected `stream-video-android` (`StreamCallActivityComposeDelegate`, `LivestreamPlayer`, `LivestreamBackstage`, `LiveHost`, `LiveGuest`, `LivestreamEnded`, `DefaultCallConfigurations`, `SettingsMenu`) and `stream-video-swift` (`LivestreamPlayer` with `.live` join policy, `DemoCallTopView`, `SimpleCallingView`, `DemoVideoViewOverlay`) to align Unity's sample UX and state transitions with the other Stream Video SDKs.

### Why this matters for downstream Unity customers

The UI Toolkit example is shipped inside the `io.getstream.video` UPM package (`Samples~/VideoChatUIToolkit`). Keeping it clean, 2021.3-compatible, and aligned with Stream's cross-SDK livestreaming UX gives customers a copy-pasteable reference and lets QA validate device audio routing, iOS lock/background recovery, and host/viewer state transitions without writing throwaway test scenes.

## 3. Scope and non-goals

**In scope**

- Extending `Packages/StreamVideo/Samples~/VideoChatUIToolkit` scripts, `.uxml`, and `.uss` files (plus `.meta` files for any new assets).
- Call-type toggle (`Default` vs `Livestream`).
- Host flow: Lobby setup, optional high-scale publisher hint, Backstage indicator, Go Live / Stop Live (with options), HLS start/stop & egress status/playlist URL copy, Recording start/stop/list.
- Viewer flow: Lobby bypass, Android `AudioUsageMode.Media` (plus debug toggle), `GetCallAsync` watch before join, `LiveStarted` + `ParticipantCount` + `JoinAheadTimeSeconds` + `StartsAt` display, receive-only WebRTC join, host-only stage rendering, and Stop Live return-to-watch/exit handling.

**Out of scope**

- Modifying `Packages/StreamVideo/Runtime/Core` or `io.stream.unity.webrtc` (this spec assumes PR #322 is already merged or checked out as the base).
- In-SDK HLS video playback (Phase 2 in `docs/specs/2026-12-21-livestreaming.md`; Phase 1 displays `Egress.Hls.Status` and lets the tester copy `PlaylistUrl` for external players).
- Guest/anonymous authentication.
- Changing the legacy `Samples~/VideoChat` sample.

**Must preserve**

- Existing `Default` call flow (`Start New Call`, `Join Call`, `LobbyScreen`, `CallScreen` grid, screenshare, background blur) must remain unchanged when `Default` is selected.
- Existing `StreamVideo.ExampleProject.UIToolkit.asmdef` assembly references (`StreamVideo.Libs`, `StreamVideo.Core`, `UnityEngine.UI`).
- **Unity Editor support floor and documented range:** Minimum `2021.3` (`Packages/StreamVideo/package.json` `"unity": "2021.3"`). All UI Toolkit APIs, C# syntax, and `DropdownField`/`Toggle`/`Button` usage must compile and work on Unity 2021.3 through Unity 6.

## 4. Decisions, rationale, and alternatives

| ID | Decision (confirmed/provisional) | Why / evidence | Alternatives rejected and why |
| --- | --- | --- | --- |
| D01 | Extend `VideoChatUIToolkit` in place with a `Default` / `Livestream` selector rather than creating a separate sample. Provisional. | Keeps one maintained UI Toolkit sample in `package.json`; avoids duplicating `AccountHeader`, `VideoSurface`, `ScreenAdapter`, and `DeviceSelector`. | New `Samples~/LivestreamUIToolkit` folder: duplicates ~15 files and increases maintenance burden. |
| D02 | Bypass `LobbyScreen` for Livestream Viewers (matching Swift `SimpleCallingView` and Android `LiveGuest`). Confirmed. | Viewers must not publish or be prompted to enable camera/mic; `LobbyScreen` is explicitly a camera/mic setup screen. | Showing `LobbyScreen` with disabled buttons: extra tap and risks accidental device activation. |
| D03 | Implement Swift-style `JoinPolicy.live` watch-then-join on `CallScreen` (watch via `GetCallAsync` first, auto-join or manual join on `LiveStarted`, optionally return to watch on `StopLiveAsync`). Provisional. | Directly tests PR #322's `GetCallAsync` watch, `LiveStarted`, `ParticipantCount` updates, and `StopLiveAsync` viewer leave in one flow. | Always kicking back to `StartCallScreen` on `StopLiveAsync`: forces re-entering the Call ID to test a second go-live. |
| D04 | Gate Host broadcast controls on `call.HasPermissions(OwnCapability.JoinBackstage)` / `OwnCapability.StartBroadcastCall` (matching Swift `DemoCallTopView`). Confirmed. | Prevents viewers from seeing non-functional Go Live / HLS buttons, while allowing hosts to control the stream. | Always showing Host buttons to everyone: causes confusing 403 errors for viewers. |
| D05 | Set `AndroidAudioUsageMode.Media` automatically for Viewers (with no call-bar toggle) and `VoiceCommunication` for Hosts (keeping the Host lobby debug dropdown). Hide the call audio output route button/menu for livestream viewers on all platforms. Confirmed. | Matches Android `DefaultCallConfigurations.livestreamGuestCall` and Android/Swift `LivestreamPlayer` UX: viewers are listeners who get mute, not VoIP speaker/earpiece routing. Having both Media/Voice and the call route menu caused conflicting route jumps and looked like a duplicate speaker button. | Showing Media/Voice pill and Speaker/Earpiece/Headset menu for viewers: conflicts with media playback and duplicates speaker icons. |
| D06 | Use UI Toolkit controls compatible with Unity 2021.3 (`Button`, `Toggle`, `Label`, `VisualElement`, `DropdownField` already used in `LobbyScreen.uxml`). Confirmed. | `LobbyScreen.uxml` already uses `DropdownField` on 2021.3; avoids newer Unity 6-only UXML controls. | Using Unity 6-only UI Toolkit APIs: breaks the 2021.3 floor. |

## 5. Repository context and existing implementation

**Relevant components and paths**

| Repository / file / symbol | Current role and behavior | Planned change / reason |
| --- | --- | --- |
| `Packages/StreamVideo/Samples~/VideoChatUIToolkit/Scripts/VideoChatApp.cs` | Owns `IStreamVideoClient`, hardcodes `CallType`, manages `StartCallScreen` / `LobbyScreen` / `CallScreen`, handles `OnCallStarted` / `OnCallEnded` | Add `SelectedCallType`, `IsLivestreamViewer`, `HintHighScalePublisher`, `WatchLivestreamAsync`, `SetAndroidAudioUsageMode` calls, and viewer `StopLive` re-watch handling |
| `Packages/StreamVideo/Samples~/VideoChatUIToolkit/UI/Screens/StartCallScreen.uxml` & `Scripts/Screens/StartCallScreen.cs` | Call ID input, Join button, Start New Call button | Add `Default`/`Livestream` selector, Viewer **Watch / Join** action, and Host **Start Livestream** action |
| `Packages/StreamVideo/Samples~/VideoChatUIToolkit/UI/Screens/LobbyScreen.uxml` & `Scripts/Screens/LobbyScreen.cs` | Camera/mic preview and device dropdowns | Add optional **High-Scale Publisher Hint** toggle (visible for Livestream Host) and **Android Audio Mode** selector |
| `Packages/StreamVideo/Samples~/VideoChatUIToolkit/UI/Screens/CallScreen.uxml` & `Scripts/Screens/CallScreen.cs` | Participant grid, timer, mic/cam/flip/share/effects/leave buttons | Add `BindWatched(IStreamCall)` waiting state, Livestream status drawer (`Backstage`, `ParticipantCount`, `JoinAheadTimeSeconds`, `StartsAt`, `Session`, `Egress`, `Recording`, `Captioning`, `Transcribing`), Host controls (`GoLive`, `StopLive`, `StartHLS`, `StopHLS`, `Start/Stop/ListRecordings`), and viewer-only stage filtering |
| `Packages/StreamVideo/Samples~/VideoChatUIToolkit/UI/Styles/*.uss` | Layout and component styles | Style livestream status pill, waiting overlay, and compact host/HLS/recording drawer for portrait and landscape |

**Key interfaces, dependencies, and data flow:**

- **PR #322 APIs consumed on `IStreamCall` and `IStreamVideoClient`:**
  - `Client.GetCallAsync(StreamCallType.Livestream, callId)` (watches call for `LiveStarted`, `Updated`, `ParticipantCount`, `HLSBroadcasting*`, `Recording*`)
  - `Client.JoinCallAsync(StreamCallType.Livestream, callId, create, ring, notify, JoinCallOptions, cancellationToken)`
  - `Client.SetAndroidAudioUsageMode(AndroidAudioUsageMode)`
  - `IStreamCall.Backstage`, `JoinAheadTimeSeconds`, `StartsAt`, `ParticipantCount`, `Egress` (`Broadcasting`, `Hls.Status`, `Hls.PlaylistUrl`), `Recording`, `Captioning`, `Transcribing`, `Session` (`LiveStartedAt`, `LiveEndedAt`)
  - `IStreamCall.GoLiveAsync(GoLiveOptions)`, `StopLiveAsync(StopLiveOptions)`, `StartHLSAsync()`, `StopHLSAsync()`, `StartRecordingAsync()`, `StopRecordingAsync()`, `ListRecordingsAsync()`
  - `IStreamCall.LiveStarted`, `HLSBroadcastingStarted`, `HLSBroadcastingStopped`, `HLSBroadcastingFailed`, `RecordingReady`, `RecordingFailed`

**Evidence and source snapshot:**

- Inspected `VideoChatApp.cs`, `StartCallScreen.cs/.uxml`, `LobbyScreen.cs/.uxml`, `CallScreen.cs/.uxml`, and `StreamVideo.ExampleProject.UIToolkit.asmdef` in `stream-video-unity`.
- Inspected Android (`stream-video-android`) and Swift (`stream-video-swift`) livestream UIs on 2026-12-25.

## 6. Proposed implementation

**Design:**

1. **Mode & Role State (`VideoChatApp`):**
   - `CallMode` (`Default` vs `Livestream`) and `LivestreamRole` (`Host` vs `Viewer`).
   - When `CallMode == Default`, all existing code paths run unchanged.
   - When `CallMode == Livestream && LivestreamRole == Host`, `StartCallScreen` opens `LobbyScreen` (camera/mic on, `AndroidAudioUsageMode.VoiceCommunication`), then joins with `create: true` and optional `JoinCallOptions { HintHighScaleLivestreamPublisher = ... }`.
   - When `CallMode == Livestream && LivestreamRole == Viewer`, `StartCallScreen` sets `VideoDeviceManager.SetEnabled(false)`, `AudioDeviceManager.SetEnabled(false)`, and `AndroidAudioUsageMode.Media`, then calls `WatchLivestreamAsync(callId)` (`GetCallAsync`), opening `CallScreen` in **Watching** mode.
2. **Watching & Backstage State (`CallScreen`):**
   - Add `ShowWatching(IStreamCall watchedCall)` alongside `ShowJoining` and `Bind`.
   - Subscribe to `watchedCall.LiveStarted`, `Updated`, `HLSBroadcastingStarted`, `HLSBroadcastingStopped`, `HLSBroadcastingFailed`, `RecordingReady`, `RecordingFailed`.
   - Display a waiting card when `watchedCall.Backstage && !isJoined`:
     - Countdown to `watchedCall.StartsAt` (or `"Waiting for host to go live..."`), `JoinAheadTimeSeconds`, and live `ParticipantCount?.Total`.
     - **"Join Stream"** button (calls `App.JoinCallAsync`, allowing testers to also verify 403 `Unrecoverable` error display when joining before live with `JoinAheadTimeSeconds == 0`) + **"Auto-join when live"** toggle (default on).
   - When `watchedCall.LiveStarted` fires (or `Backstage` becomes `false`) and auto-join is enabled, call `App.JoinCallAsync(watchedCall.Id, create: false)`.
3. **Host Broadcast Drawer (`CallScreen`):**
   - Collapsible panel (so it works on both phone portrait and desktop landscape) visible when `call.HasPermissions(OwnCapability.JoinBackstage)` or `OwnCapability.StartBroadcastCall`:
     - **Go Live** / **Stop Live** button + toggles for `StartHls`, `StartRecording`, `ContinueHls`, `ContinueRecording`.
     - **Start HLS** / **Stop HLS** button + `Egress.Hls.Status` label + copyable `PlaylistUrl` button.
     - **Start/Stop Recording** + **List Recordings** button displaying filenames (or `"ListRecordings 403"` if the demo role lacks permission).
     - Live readout of `Backstage`, `ParticipantCount.Total`, `Session.LiveStartedAt`, `Captioning`, and `Transcribing`.
4. **Viewer Stage & Stop-Live Handling:**
   - Hide mic/cam/flip/effects/screenshare buttons when `IsLivestreamViewer` is true; keep Leave and an Audio Mute/Unmute + Android `Media`/`VoiceCommunication` toggle accessible.
   - In `AddParticipant`, when `IsLivestreamViewer` is true, skip adding the local participant tile if they are not publishing (`!participant.IsLocal || participant.VideoTracks.Any()`), so the host's video fills the stage.
   - On `StopLiveAsync`, when `OnCallEnded` fires for a viewer, if "Auto-watch" is enabled, re-fetch `GetCallAsync` and return `CallScreen` to `ShowWatching` (matching Swift's `.live` policy); otherwise return to `StartCallScreen`.

**Compatibility / migration:**

- Sample-only change; no breaking changes to `StreamVideo.Core` or existing `Default` sample behavior.
- If `Assets/Samples/Stream Video & Audio Chat SDK/0.11.0/Video Chat UI Toolkit Example/` is checked into the repo or used locally, keep it synchronized with `Packages/StreamVideo/Samples~/VideoChatUIToolkit/` (or re-import the sample in Unity).

**Failure modes and caveats:**

- **Early viewer join (403):** Joining during backstage with `JoinAheadTimeSeconds == 0` throws `StreamApiException` (`Unrecoverable = true`). Surface the error message in the Waiting overlay without tearing down the watched call.
- **Event unsubscription:** `CallScreen.Unbind()` must unsubscribe from both `_watchedCall` and `_call` events to prevent duplicate `LiveStarted` triggers or leaks across re-watches.
- **Demo role 403 on `ListRecordingsAsync`:** Catch `StreamApiException` on `ListRecordingsAsync` and show the status message in the drawer instead of crashing.
- **Sensitive URLs:** Do not log full signed `PlaylistUrl` or recording URLs to `Debug.Log`.

## 7. SDK Consumer Compatibility Contract

This section evaluates compatibility for the `VideoChatUIToolkit` UPM sample distributed inside `io.getstream.video`.

- **Namespace and symbol hygiene:** Keep all new types inside `StreamVideo.ExampleProject.UIToolkit` and `StreamVideo.ExampleProject.UIToolkit.Screens` / `.Views`.
- **Assembly isolation:** Keep all edits inside `StreamVideo.ExampleProject.UIToolkit.asmdef`. Do not add Editor-only dependencies without `#if UNITY_EDITOR` guards.
- **Managed dependency coexistence:** No new packages or DLLs. Uses existing `StreamVideo.Core`, `StreamVideo.Libs`, and `UnityEngine.UIElements`.
- **Native dependency coexistence and Unity-version parity:** Not applicable — no native plugin or WebRTC fork changes.
- **Distribution and installation:** Sample lives in `Packages/StreamVideo/Samples~/VideoChatUIToolkit/`. Every new `.cs`, `.uxml`, or `.uss` file must have a Unity-generated `.meta` file so UPM sample import preserves GUIDs.
- **Supported Unity Editor versions:** Must compile and run on Unity `2021.3` (`package.json` `"unity": "2021.3"`) through Unity 6. Avoid C# features unsupported on 2021.3 (no `record`, no Unity 6-only UXML elements). Note `StartCallScreen.cs` already uses `#if UNITY_2022_3_OR_NEWER` for `touchScreenKeyboard`.
- **Supported-platform accuracy:** Must work on Android ARM64 IL2CPP, iOS 17+ IL2CPP, Windows x64, and macOS Apple Silicon. Respect `Application.isMobilePlatform` guards already used in `LobbyScreen.cs`.
- **Unity lifecycle, stability, and footprint:** Cleanly unsubscribe `IStreamCall` events in `Unbind()` and `OnDestroy()`. Keep `Update()` polling minimal (only update countdown/duration text when visible).
- **Backwards compatibility:** `Default` call flow and existing `VideoChatApp` public members remain intact.
- **Customer-project smoke test:** Import the updated `Video Chat UI Toolkit Example` sample via Package Manager into a clean 2021.3 or Unity 6 project and verify it compiles and runs Host/Viewer livestreaming.

### Mandatory Unity Editor version-range compatibility matrix

| SDK / component | Oldest supported Editor & source | Other explicitly supported Editor families | Latest explicitly supported Editor family & source | Native/dependency implications | Evidence status |
| --- | --- | --- | --- | --- | --- |
| Video SDK (`VideoChatUIToolkit` sample) | `2021.3` (`Packages/StreamVideo/package.json`) | `2022.3`, `2023.2` CI, Unity 6 (`6000.0`–`6000.2`) | Unity `6000.2` (CI) / `6000.6` (local project) | Managed + UI Toolkit only; no native changes | Confirmed from `package.json` |
| Chat SDK | Not applicable — Video sample only | Not applicable | Not applicable | None | Not applicable |
| Native Unity WebRTC fork | Not applicable — unchanged | Not applicable | Not applicable | None | Not applicable |

**Oldest-version API and dependency audit:** UI Toolkit elements used (`VisualElement`, `Label`, `Button`, `Toggle`, `DropdownField`, `TextField`) are already present in `StartCallScreen.uxml` and `LobbyScreen.uxml` on Unity 2021.3. Keep C# to C# 9 / .NET Standard 2.0/2.1 patterns already used in `VideoChatUIToolkit`.

**Required verification approach:** Compile on Unity 2021.3 and Unity 6; run two-device/player smoke tests (Android ARM64 IL2CPP + iOS IL2CPP + macOS/Editor).

**Version-range release gate:** Clean compile on 2021.3 and Unity 6, `Default` call smoke pass, and two-peer `Livestream` Host + Viewer pass on Android and iOS.

**Applicability and decisions for this change:** Namespace hygiene, `.meta` generation, 2021.3 UI Toolkit/C# compatibility, and clean sample re-import are the primary gates.

## 8. Ordered implementation tasks

- [x] **T01 — Add CallType, Role, and Watch state to `VideoChatApp`**
  - **Why / background:** `VideoChatApp.CallType` is currently hardcoded to `Default`, and there is no `GetCallAsync` watch entry point or viewer audio/device setup.
  - **Work:** Add `CallTypeMode` (`Default` / `Livestream`), `LivestreamRole` (`Host` / `Viewer`), `HintHighScalePublisher`, and `AutoWatchOnStopLive` state. Add `WatchLivestreamAsync(string callId)` calling `Client.GetCallAsync(StreamCallType.Livestream, callId)` without joining. Configure `SetAndroidAudioUsageMode` (`Media` for Viewer, `VoiceCommunication` for Host) and `JoinCallOptions` on `JoinCallAsync`. Update `OnCallEnded` to optionally return viewers to watch mode.
  - **Touchpoints:** `Packages/StreamVideo/Samples~/VideoChatUIToolkit/Scripts/VideoChatApp.cs`.
  - **Dependencies:** PR #322 APIs (`JoinCallOptions`, `GetCallAsync` watch).
  - **Caveats:** Preserve existing `Default` call behavior (including Pronto `default-no-recording`).
  - **Done when:** `VideoChatApp` can switch between `Default`, `Livestream (Host)`, and `Livestream (Viewer)` and initiate watch or join flows.
  - **Verify:** Compiles in Editor; `Default` call flow still connects.

- [x] **T02 — Extend `StartCallScreen` with Call Type and Host/Viewer actions**
  - **Why / background:** Testers need to choose `Default` vs `Livestream` and enter as Host or Viewer from the entry screen.
  - **Work:** Add a `Default` / `Livestream` toggle/selector to `StartCallScreen.uxml` and `StartCallScreen.cs`. In `Livestream` mode, route **Start Livestream (Host)** → `LobbyScreen` (`create: true`) and **Watch / Join Livestream (Viewer)** → `VideoChatApp.WatchLivestreamAsync(callId)` (bypassing `LobbyScreen`).
  - **Touchpoints:** `Packages/StreamVideo/Samples~/VideoChatUIToolkit/UI/Screens/StartCallScreen.uxml`, `Scripts/Screens/StartCallScreen.cs`, `UI/Styles/StartCallScreen.uss`.
  - **Dependencies:** T01.
  - **Caveats:** Keep Call ID validation and mobile keyboard avoidance working.
  - **Done when:** Selecting `Default` shows the existing UI; selecting `Livestream` lets a user start as Host or watch as Viewer.
  - **Verify:** Manual UI navigation in Editor PlayMode.

- [x] **T03 — Extend `LobbyScreen` for Host livestream options & Android audio testing**
  - **Why / background:** Hosts need to test `JoinCallOptions { HintHighScaleLivestreamPublisher = true }`, and testers may want to inspect/override `AndroidAudioUsageMode` before joining.
  - **Work:** Add a **High-Scale Publisher Hint** toggle (shown only when `Livestream` + `Host`) and an optional **Android Audio Mode** (`VoiceCommunication` / `Media`) dropdown/toggle in `LobbyScreen.uxml` / `LobbyScreen.cs`.
  - **Touchpoints:** `Packages/StreamVideo/Samples~/VideoChatUIToolkit/UI/Screens/LobbyScreen.uxml`, `Scripts/Screens/LobbyScreen.cs`, `UI/Styles/LobbyScreen.uss`.
  - **Dependencies:** T01.
  - **Caveats:** Keep mobile device-list hiding (`Application.isMobilePlatform`) intact.
  - **Done when:** Host can toggle the high-scale hint before joining.
  - **Verify:** Editor PlayMode check.

- [x] **T04 — Add `CallScreen` Watching / Backstage overlay and live state readout**
  - **Why / background:** Waiting viewers need to see `Backstage`, `LiveStarted`, `ParticipantCount`, `JoinAheadTimeSeconds`, `StartsAt`, and `Session` updates without joining, and test early-join 403 errors.
  - **Work:** Add `ShowWatching(IStreamCall watchedCall)` to `CallScreen.cs`. Subscribe to `LiveStarted`, `Updated`, `HLSBroadcastingStarted`, `HLSBroadcastingStopped`, `HLSBroadcastingFailed`, `RecordingReady`, `RecordingFailed`. Render a Waiting/Backstage overlay with `StartsAt` countdown, `JoinAheadTimeSeconds`, live `ParticipantCount?.Total`, **Join Stream** button, **Auto-join on LiveStarted** toggle, and error banner for early-join 403s.
  - **Touchpoints:** `Packages/StreamVideo/Samples~/VideoChatUIToolkit/UI/Screens/CallScreen.uxml`, `Scripts/Screens/CallScreen.cs`, `UI/Styles/CallScreen.uss`.
  - **Dependencies:** T01, T02.
  - **Caveats:** Unsubscribe all events cleanly in `Unbind()` when transitioning from watched to joined or leaving.
  - **Done when:** A waiting viewer sees `ParticipantCount` and `Backstage` flip to `false` on `LiveStarted` and auto-joins (or joins manually).
  - **Verify:** Two-client PlayMode test (Host + Waiting Viewer).

- [x] **T05 — Add Host Go-Live, HLS, and Recording controls to `CallScreen`**
  - **Why / background:** Hosts need UI buttons to exercise `GoLiveAsync`, `StopLiveAsync`, `StartHLSAsync`, `StopHLSAsync`, and recording APIs without writing code.
  - **Work:** Add a collapsible **Livestream Controls** drawer in `CallScreen.uxml` / `CallScreen.cs`, visible when `call.HasPermissions(OwnCapability.JoinBackstage)` or `OwnCapability.StartBroadcastCall`:
    - **Go Live / Stop Live** button + toggles for `StartHls`, `StartRecording`, `ContinueHls`, `ContinueRecording`.
    - **Start / Stop HLS** button + `Egress.Broadcasting`, `Egress.Hls.Status`, and copyable `PlaylistUrl` indicator (never log full URL).
    - **Start / Stop Recording** + **List Recordings** button displaying filenames (handling 403 gracefully).
    - Status labels for `Backstage`, `ParticipantCount`, `Session.LiveStartedAt`, `Captioning`, `Transcribing`, and `Recording`.
  - **Touchpoints:** `Packages/StreamVideo/Samples~/VideoChatUIToolkit/UI/Screens/CallScreen.uxml`, `Scripts/Screens/CallScreen.cs`, `UI/Styles/CallScreen.uss`.
  - **Dependencies:** T04.
  - **Caveats:** Drawer must fit portrait phone screens and landscape desktop screens without overlapping bottom call controls.
  - **Done when:** Host can go live, start/stop HLS, start/stop/list recordings, and stop live from the UI.
  - **Verify:** Two-client PlayMode test.

- [x] **T06 — Add Viewer stage filtering and audio mode toggle in `CallScreen`**
  - **Why / background:** Matches Android/Swift `LivestreamPlayer` UX (no empty local tile for viewers) and allows live A/B testing of `AndroidAudioUsageMode.Media` vs `VoiceCommunication`.
  - **Work:** When `IsLivestreamViewer` is true, hide mic/cam/flip/effects/screenshare buttons, omit non-publishing local viewer tile from `_tiles`, and expose an audio mute + Android audio mode toggle.
  - **Touchpoints:** `Packages/StreamVideo/Samples~/VideoChatUIToolkit/Scripts/Screens/CallScreen.cs`, `CallScreen.uxml`.
  - **Dependencies:** T04.
  - **Caveats:** Ensure host still sees their local camera tile.
  - **Done when:** Viewer sees host video full-stage without a local blank tile.
  - **Verify:** Two-client PlayMode + Android device check.

- [ ] **T07 — Sync `.meta` files, imported `Assets/Samples` copy, and verify 2021.3 + Unity 6 compile**
  - **Why / background:** UPM samples require valid `.meta` files and must compile on the oldest supported Editor (`2021.3`).
  - **Work:** Generate/commit `.meta` files for any new scripts/UXML/USS assets. Update or re-import `Assets/Samples/...` if needed. Compile on Unity 2021.3 and Unity 6.
  - **Touchpoints:** `Packages/StreamVideo/Samples~/VideoChatUIToolkit/**/*`, `Assets/Samples/Stream Video & Audio Chat SDK/0.11.0/Video Chat UI Toolkit Example/**/*`.
  - **Dependencies:** T01–T06.
  - **Caveats:** Do not introduce 2022.3+ / Unity 6-only UI Toolkit APIs without `#if` guards.
  - **Done when:** Zero compile errors on 2021.3 and Unity 6.
  - **Verify:** Editor compile / sample import check.

- [ ] **T08 — Device & player verification (Android, iOS, macOS/Windows)**
  - **Why / background:** Closes the remaining manual verification items from PR #322 (`Watch and listen on device screens`, `Confirm Android viewer Media audio routing`, `Lock the iPhone during a live call`, `Windows player`).
  - **Work:** Build IL2CPP players using the extended `VideoChatUIToolkit` sample and run the Host/Viewer matrix.
  - **Touchpoints:** Device builds.
  - **Dependencies:** T07.
  - **Caveats:** Record unavailable hardware honestly rather than marking passed.
  - **Done when:** Host/viewer audio+video, Android `Media` audio routing, iPhone lock/unlock recovery, and stop-live viewer leave are verified on devices.
  - **Verify:** Manual device checklist in Section 9.

## 9. Verification plan and acceptance matrix

**Automated tests:** Existing `LivestreamStateTests` (EditMode) and `LivestreamTests` (PlayMode) in PR #322 continue to cover core SDK behavior; no new runtime tests are required for the sample itself, though `VideoChatUIToolkit` must compile in CI.

**Manual integration / package-install checks:**

1. Import `Video Chat UI Toolkit Example` from `Packages/StreamVideo` into a clean Unity 2021.3 project and verify zero compile errors.
2. Run a `Default` call between two peers to confirm no regressions.
3. Run a `Livestream` between Host (device/Editor) and Viewer (Android + iOS):
   - Viewer watches via `GetCallAsync`, sees `Backstage == true` and live `ParticipantCount`, and gets 403 on early join.
   - Host calls `GoLiveAsync` (and `GoLiveAsync(StartHls = true)`), Viewer auto-joins, sees/hears Host full-stage with `AndroidAudioUsageMode.Media`.
   - Host starts/stops HLS and verifies `Egress.Hls.Status` + `PlaylistUrl` updates.
   - Lock iPhone during live call and verify recovery on unlock.
   - Host calls `StopLiveAsync`, Viewer leaves and returns to Backstage watch (or Start screen).

**Unity Editor version coverage:**

| Editor test point | Exact Unity Editor patch version | SDK artifact / native fork revision | Scope and acceptance | Evidence / status |
| --- | --- | --- | --- | --- |
| Oldest supported Editor (**mandatory release baseline**) | `2021.3.21f1` / `2021.3.45f2` | `io.getstream.video` `0.11.0` + PR #322 | Sample import & compile, `Default` + `Livestream` Editor PlayMode | Planned |
| Newest **explicitly documented** supported Editor | `6000.2.4f1` / `6000.2.12f1` | `io.getstream.video` `0.11.0` + PR #322 | Sample compile, `Default` + `Livestream` PlayMode & player builds | Planned |
| WebRTC ↔ Video parity check | N/A | Fork unchanged | N/A | Not applicable |

| Target / consumer scenario | Relevant SDK and version | Expected result | How to verify | Evidence/status |
| --- | --- | --- | --- | --- |
| Android ARM64 IL2CPP (Viewer & Host) | Video `0.11.0` + PR #322 | Host publishes; Viewer hears via `Media` routing, sees host full-stage, leaves on Stop Live | Physical Android device build | Planned |
| iOS 17+ ARM64 IL2CPP (Viewer & Host) | Video `0.11.0` + PR #322 | Host publishes; Viewer watches, locks/unlocks iPhone mid-stream, leaves on Stop Live | Physical iPhone build | Planned |
| macOS Apple Silicon / Windows x64 IL2CPP | Video `0.11.0` + PR #322 | Host/Viewer WebRTC flow + Host drawer controls work | Desktop IL2CPP build | Planned |

**Out-of-matrix exclusions:** In-SDK HLS video playback (Phase 2), anonymous/guest users, WebGL, UWP, Mono players, Linux player, iOS simulator.

**Release gate:** `T01`–`T07` complete, clean compile on Unity 2021.3 and Unity 6, `Default` call smoke pass, and Android/iOS device verification of `Livestream` Host + Viewer flows (or explicit `Unavailable` if hardware is missing).

## 10. Risks, edge cases, and mitigations

| Risk / edge case | Trigger and impact | Mitigation / owner task |
| --- | --- | --- |
| Early viewer join throws 403 | Tester clicks Join while `Backstage == true && JoinAheadTimeSeconds == 0` | Catch `StreamApiException`, display message in Waiting overlay, keep watching (`T04`) |
| Stale event subscriptions | Viewer re-watches after `StopLive` or leaves and re-enters | Unsubscribe `_watchedCall` and `_call` events in `CallScreen.Unbind()` (`T04`) |
| Portrait phone layout overflow | Adding Host controls crowds `CallScreen` bottom bar | Use a collapsible Livestream drawer (`T05`) |
| `ListRecordingsAsync` 403 on demo app | Default demo role lacks `ListRecordings` permission | Catch `StreamApiException` and display status text cleanly (`T05`) |
| Unity 2021.3 compile break | Using newer C# or Unity 6 UXML attributes | Audit against 2021.3 (`T07`) |

## 11. Open questions, assumptions, and blockers

| ID | State | Question / assumption | Consequence / how to resolve |
| --- | --- | --- | --- |
| Q01 | Assumed | This work will be implemented on top of PR #322 (`feature/UNI-374-livestream-host-viewer-protocol`), which adds `LiveStarted`, `GoLiveOptions`, `StopLiveOptions`, `ListRecordingsAsync`, `JoinAheadTimeSeconds`, `CallEgressHLS.Status`, and `JoinCallOptions`. | Cannot compile `T01`/`T04`/`T05` against `main` until PR #322 is merged or branched from. |
| Q02 | Non-blocking | Should `Assets/Samples/Stream Video & Audio Chat SDK/0.11.0/Video Chat UI Toolkit Example` be updated in the same PR or re-imported via Unity Package Manager? | Keep `Packages/StreamVideo/Samples~/VideoChatUIToolkit` as source of truth and sync `Assets/Samples` if tracked (`T07`). |

## 12. References and handoff notes

**Material from the original discussion:** User requested a spec for extending Unity's UI Toolkit example to test PR #322's livestream features, modeled on how Android (`stream-video-android`) and Swift (`stream-video-swift`) implement livestream UIs.

**Source references:**

- Unity sample: `Packages/StreamVideo/Samples~/VideoChatUIToolkit/Scripts/VideoChatApp.cs`, `Screens/StartCallScreen.cs`, `Screens/LobbyScreen.cs`, `Screens/CallScreen.cs`, and corresponding `.uxml`/`.uss` files; `Packages/StreamVideo/package.json`.
- Unity livestream spec: `docs/specs/2026-12-21-livestreaming.md` (PR #322).
- Android reference: `StreamCallActivityComposeDelegate.kt`, `LivestreamPlayer.kt`, `LivestreamBackstage.kt`, `LivestreamEnded.kt`, `LiveHost.kt`, `LiveGuest.kt`, `DefaultCallConfigurations.kt`, `SettingsMenu.kt`.
- Swift reference: `LivestreamPlayer.swift`, `DemoCallTopView.swift`, `SimpleCallingView.swift`, `DemoVideoViewOverlay.swift`, `CallViewModel.swift`.

**Progress notes:** Spec created 2026-12-25. Implementation of `T01`–`T06` and `Assets/Samples` sync completed 2026-12-26; `SetAndroidAudioUsageMode` calls are guarded under `#if UNITY_ANDROID && !UNITY_EDITOR` because the Core SDK throws `NotSupportedException` on non-Android platforms and in the Editor. Viewer audio mute combines `PauseMobileAudioPlayback`/`ResumeMobileAudioPlayback` (mobile) with remote `AudioSource.mute` (Editor/desktop). On 2026-12-27, aligned viewer controls with Android/Swift `LivestreamPlayer` (removed viewer call-bar Media/Voice pill, hid call audio output route button/menu for viewers while keeping automatic Android `Media` mode and mute) and fixed rewatch auto-join after `StopLive` when the host goes live again before `GetCallAsync` completes. CI compilation on Unity 2021.3 / Unity 6 (`T07`) and physical device verification (`T08`) remain.
