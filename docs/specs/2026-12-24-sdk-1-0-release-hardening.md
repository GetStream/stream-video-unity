# Stream Video Unity SDK 1.0 — Release-Hardening Tasks Specification

> **Status:** Ready with assumptions (one product-policy decision required in `Q01` for `T03` camera-off/server-pause display behavior)
> **Created/updated:** 2026-12-24
> **Repository / scope:** Stream Video for Unity (`https://github.com/GetStream/stream-video-unity`, UPM package under `Packages/StreamVideo`) and Stream's custom Unity WebRTC fork (`https://github.com/GetStream/com.unity.webrtc`, vendored into `Packages/StreamVideo/Runtime/Libs/io.stream.unity.webrtc`) for Windows `webrtc.dll` parity only
> **Source snapshot:** Reviewed `origin/main` baseline `38b09049411c6cf08076b1b32435b8b4208cd001` (merge of PR #318 / UNI-369, `package.json` version `0.11.0`); cross-checked against in-flight branch `throwaway/stress-test-20261223-1131` (`70bb3e72a47759ea34521a7186a1a6d758d401d7`, containing unmerged PRs #319, #320, #321, #322)
> **Deliverable:** Five scoped, low-risk, Linear-ready pre-1.0 tasks (`T01`–`T05`) that fix verified correctness bugs, lock in non-breaking 1.0 public/behavioral contracts, and close the Windows native plugin parity gap without introducing high-risk architectural rewrites right before 1.0.
> **Intended reader:** A developer, product/QA owner, or AI agent creating Linear tasks and/or implementing them with **no access to prior conversations**.

> **Handoff rule:** This spec is the authoritative record of the agreed scope, verified root causes, decisions, caveats, and completion criteria. Read it completely before creating issues or editing code. Do not assume undocumented context. Record material changes to the plan and the reasons in Section 4 (Decision Log). Check off a task only when its acceptance and verification conditions pass.

---

## 1. Outcome and definition of done

**Goal:** Ship Stream Video Unity SDK **1.0.0** with five targeted fixes that eliminate verified customer-facing failures (zero video in >5-participant calls/livestreams, stuck remote camera/mute state after reconnect or event races, render-target overwrites and leaked `RawImage` textures on dispose, missing screen-share receiving contract/API on `main`, and a stale Windows `webrtc.dll`), while deliberately deferring internal/additive improvements to **1.1** to avoid destabilizing the 1.0 release.

**User/customer impact:**
- Customers building video calls (>5 participants), livestreams (1 host + many viewers), pinned-speaker/reused-tile UIs, or screen-share receivers get reliable media behavior out of the box using the existing public API.
- Customers upgrading from 1.0.0 to 1.1.0 will not suffer breaking interface changes (`IStreamVideoCallParticipant.ScreenShareAudioTrack`) or sudden observable behavior flips (default video subscription count, `TrackIsEnabledChanged` on server pause, or render-target retarget/camera-off behavior).
- Customers targeting Windows x64 receive the same receive-resize native WebRTC behavior already vendored for Android, iOS, and macOS.

**Definition of done:**
- All five tasks (`T01`–`T05`) pass their deterministic EditMode tests, public API surface checks (`PublicApiSurfaceTests`), and live/device verification gates listed in Section 9.
- No public method signature is broken, no Unity minimum Editor version (`2021.3`) is raised, and no new third-party dependency is added.
- Windows `x86_64/webrtc.dll` matches the UNI-369 WebRTC fork commit already vendored for Android, iOS, and macOS.
- Clean consumer Unity project import and build checks pass across the documented Unity Editor range (Section 7 / Section 9), with any unverified configurations explicitly recorded rather than assumed passed.

---

## 2. Problem statement and full background

### Current behavior / problem

A pre-1.0 release-hardening audit of `origin/main` (`38b09049`, right after PR #318 / UNI-369) raised eight areas (`H1`–`H6`, `G1`, `G2`). Every claim was independently verified against the source at `38b09049` and compared against in-flight PRs on `throwaway/stress-test-20261223-1131` (`70bb3e72`):

1. **Confirmed severe bug — Zero video subscriptions in >5-participant calls and livestreams (H5 → `T01`):**
   - `RtcSession.MaxParticipantsForVideoAutoSubscription` is `5` (`RtcSession.cs:78`; comment at `:1532` still says "first 10").
   - `CallSession.LoadFromDto` (`CallSession.cs:114-160`) populates `_participants` with the **entire** initial roster *before* raising `ParticipantAdded` for each participant.
   - `StreamCall.OnSessionParticipantAdded` (`StreamCall.cs:1072`) calls `RtcSession.NotifyParticipantJoined(participant.SessionId)`, which evaluates `var requestVideo = (ActiveCall.Participants?.Count ?? 0) <= MaxParticipantsForVideoAutoSubscription` (`RtcSession.cs:1540-1541`) — checking **total roster size** (including local user and audio-only/non-publishing viewers), not published remote cameras.
   - Consequently, joining any call with 6+ participants — or a livestream with **1 host and 5+ viewers** — stores `false` in `_incomingVideoRequestedByParticipantSessionId` for **every** participant. The post-join loop (`RtcSession.cs:989-995`) calls `TryAdd` again, which is a no-op because `false` is already stored. Result: **0 remote video tracks are requested**.
   - Additionally, `NotifyParticipantLeft` (`RtcSession.cs:1548-1554`) removes the leaving participant's entry without refilling a freed slot, and `_incomingVideoRequestedByParticipantSessionId` cannot distinguish a policy-assigned `false` from an explicit customer `SetIncomingVideoEnabled(false)`.

2. **Confirmed state-desync bugs across signaling and media lifecycles (H1 → `T02`):**
   - `StreamVideoCallParticipant.ApplySfuParticipant` (`StreamVideoCallParticipant.cs:243-260`) replaces `_publishedTracks` from SFU snapshots (such as FAST reconnect `JoinResponse`), but **never updates `_publisherEnabled` on existing track wrappers**. If a remote user turned their camera/mic off while signaling was down, `participant.IsVideoEnabled` (`VideoTrack?.IsEnabled ?? false`) stays stuck `true`.
   - `NotifyTrackEnabled` (`StreamVideoCallParticipant.cs:348-371`) returns early when no wrapper exists yet, and `SetTrack` (`StreamVideoCallParticipant.cs:278-345`) initializes `_publisherEnabled` from WebRTC's receiver `track.Enabled` (`BaseStreamTrack.cs:37`, which defaults `true` and is forced `true` for audio at `RtcSession.cs:4235`) without consulting `_publishedTracks`. Only `_pausedTracks` is reapplied in `SetTrack` (`:339-342`). If `TrackUnpublished` arrives before `OnSubscriberStreamAdded`, the new wrapper reports `IsEnabled == true` despite `_publishedTracks` not containing that track.
   - `OnSfuTrackPublished` and `OnSfuTrackUnpublished` (`RtcSession.cs:2854-2930`) call `UpdateParticipantTracksState` **before** `EnsureParticipantFromSfuDto` and **before** updating `_publishedTracks`. Observers of `TrackIsEnabledChanged` / `TrackStateChanged` read stale `PublishedTracks`, and events for not-yet-materialized participants are dropped even though the next line creates the participant.
   - `SetTrackPausedByServer` (`StreamVideoCallParticipant.cs:373-389`) updates `IStreamTrack.IsEnabled` and fires `IStreamTrack.EnabledChanged`, but does **not** raise `IStreamVideoCallParticipant.TrackIsEnabledChanged`, contradicting `IStreamVideoCallParticipant.cs:22` (`"A track IStreamTrack.IsEnabled state changed for this participant"`).
   - `DisposeSubscriber()` (`RtcSession.cs:4405-4422`) detaches `subscriber.StreamAdded -= OnSubscriberStreamAdded`, **but does not clear `_pendingTracks`** (`_pendingTracks.Clear()` only runs on full session clear at `RtcSession.cs:2303`). Buffered streams from a disposed subscriber can survive REJOIN/MIGRATE and bind later with a dead `MediaStream`.

3. **Confirmed render-target overwrite and `RawImage` disposal bug (H3 + H4 → `T03`):**
   - `StreamVideoTrack.SetRenderTarget` (`StreamVideoTrack.cs:29-65`) only updates `_targetImage` / `_targetUIToolkitImage` on `this` track. Binding track `B` to a `RawImage` or `UIElements.Image` still bound to live track `A` does **not** revoke `A`. Both tracks write to the same UI target every frame; update iteration order decides which participant appears.
   - Retargeting track `A` from target `X` to target `Y` leaves `X` holding `firstTexture` (currently asserted by `When_retarget_to_*_expect_*_updates_stop` in `Tests/Editor/StreamVideoTrackTests.cs:70-106`), which can later become a destroyed Unity texture after `A` resizes.
   - `StreamVideoTrack.OnDisposing` (`StreamVideoTrack.cs:94-114`) is asymmetric: UI Toolkit `Image` is cleared whenever `IsOwnedTexture(_targetUIToolkitImage.image)` is true, but uGUI `RawImage` is cleared **only** when `_targetImage.texture == null && !ReferenceEquals(_targetImage.texture, null)` (i.e., already destroyed). In the normal disposal order (SDK wrapper disposes before `UnityVideoRenderer`'s 0.1s delayed texture destroy), **`RawImage.texture` is never cleared**, then becomes a destroyed texture 0.1s later.
   - `StreamVideoTrack.Update()` (`StreamVideoTrack.cs:67-92`) never checks `IsEnabled` / `IsPausedByServer`, leaving a frozen last frame on camera-off unless presentation code hides the image (UI Toolkit `ParticipantTileView.SetVideo` does; uGUI `ParticipantView` does not). **Critical Unity caveat:** setting `RawImage.texture = null` renders a **solid white quad** by default unless the `RawImage` is hidden, whereas UI Toolkit `Image.image = null` renders transparent/empty.

4. **Confirmed screen-share discrepancy on `origin/main` — already mostly implemented in PR #319 + #320 (H6 → `T04`):**
   - At `origin/main` (`38b09049`), `README.md:137` advertises *"Receiving a screen share"*, yet `RtcSession.GetDesiredTracksDetails` (`RtcSession.cs:2462-2519`) only requests `Video` and `Audio` (with a `//StreamTodo` noting missing screenshare support), `GetTracks()` (`StreamVideoCallParticipant.cs:150-166`) omits `_screenShareAudioTrack`, and both samples route every `StreamVideoTrack` to the camera target.
   - On `throwaway/stress-test-20261223-1131` (`70bb3e72`), **PR #319** (`126e6c2c` / `ba498e84`) and **PR #320** (`4fdc9ba2`) already add `SfuTrackType.ScreenShare` and `SfuTrackType.ScreenShareAudio` subscriptions, add `IStreamTrack ScreenShareAudioTrack { get; }` to `IStreamVideoCallParticipant`, yield it in `GetTracks()`, fix `IsScreenSharing`, and discriminate screen-share tracks in both UI Toolkit (`CallParticipantTile.cs`) and uGUI (`ParticipantView.cs`).
   - **Important merge caveat observed on `HEAD`:** `CallParticipantTile.cs` on `throwaway/stress-test-20261223-1131` still has `_lastRemoteVideoTexture` because the throwaway branch merged PR #318 at `3894aa5b` before commit `93a1283b` removed that cache on `origin/main`. It must **not** be reintroduced when merging PR #319/#320 onto `main`.
   - **Breaking-change risk if deferred:** Adding `ScreenShareAudioTrack` to the public interface `IStreamVideoCallParticipant` in 1.1 would break any 1.0 customer implementing or mocking `IStreamVideoCallParticipant`. Landing it in 1.0 avoids a post-1.0 breaking interface change.

5. **Confirmed Windows native plugin parity gap (H2 / G2 → `T05`):**
   - `README.md:50` and `package.json` advertise **Windows x64** as a supported 1.0 IL2CPP player.
   - `git log` confirms `Packages/StreamVideo/Runtime/Libs/io.stream.unity.webrtc/Runtime/Plugins/x86_64/webrtc.dll` was last updated in commit `4fb2ea0e` (UNI-357, 2026-12-18) — **before** PR #318 / UNI-369 (`1121e84b`, 2026-12-22), which rebuilt and vendored only Android (`libwebrtc.aar`), iOS (`webrtc.framework/webrtc`), and macOS (`libwebrtc.dylib`).
   - Meanwhile, the vendored C# `VideoStreamTrack.cs` on `origin/main` depends on UNI-369's native receive-resize behavior ("Native conversion keeps a size-mismatched frame queued until the replacement texture can consume it, instead of stretching it into the live texture"). Windows currently runs with a C#/native version mismatch.
   - Furthermore, PR #318's live PlayMode resize verification on devices (iOS 17+ multi-participant, Android, macOS, Windows) was still outstanding.

### Expected behavior

- **Subscriptions (`T01`):** Joining any call or livestream automatically subscribes to up to **5 published remote camera tracks** regardless of total roster size (local user and non-publishing viewers never consume camera slots), preserves explicit `SetIncomingVideoEnabled(true/false)` choices across roster updates and reconnects, and refills freed automatic slots when an auto-selected publisher unpublishes or leaves.
- **State consistency (`T02`):** Remote track `IsEnabled` and `PublishedTracks` agree after FAST reconnect snapshots, out-of-order `TrackUnpublished` before `OnSubscriberStreamAdded`, and `OnSfuTrackPublished`/`Unpublished` callbacks; stale pending tracks are discarded when a `Subscriber` is disposed; `IStreamVideoCallParticipant.TrackIsEnabledChanged` fires on server-pause effective transitions matching its XML doc.
- **Render target ownership & cleanup (`T03`):** Every `RawImage` / `UIElements.Image` has at most one active `StreamVideoTrack` owner; binding a new track atomically revokes the previous owner; retargeting or disposing a track cleans up its owned texture on **both** `RawImage` and UI Toolkit `Image` (live or destroyed); camera-off / server-pause display behavior follows an explicit, documented, tested 1.0 contract.
- **Screen share (`T04`):** `main` matches the advertised 1.0 feature set — receiving screen share video and screen share audio works end-to-end with `IStreamVideoCallParticipant.ScreenShareAudioTrack` finalized before 1.0, and both samples route camera vs. screen share to separate sinks without reintroducing the removed sample texture cache.
- **Windows & cross-platform parity (`T05`):** `x86_64/webrtc.dll` is rebuilt from the UNI-369 WebRTC fork commit and vendored following the repository's vendored-package rule; live inbound resize and >5-participant/livestream behavior are verified on supported platforms.

### How we arrived at this plan

We audited every claim in the proposed 1.0 handoff document (`Stream_Unity_1.0_Implementation_Handoff.md`) directly against `origin/main` (`38b09049`) and `HEAD` (`70bb3e72`), applying a strict **pre-1.0 release triage rule**:
- **Must fix for 1.0** only if: (a) fixing later would be a public API or observable behavioral breaking change, (b) it fixes a verified severe customer bug with a small, low-risk patch, or (c) it closes an advertised platform/feature parity gap.
- **Defer to 1.1** if it is 100% internal or purely additive, high-risk, or unvalidated as an actual device failure.

This triage specifically **rejected** pulling the following high-risk or non-breaking proposals into 1.0:
- Re-architecting the WebRTC C++ fork's texture upload pipeline (`PendingUploadsBeforePublish = 2` → GPU-ordered render-thread completion handshake + `timeScale`-independent retirement across Metal/Vulkan/GLES3/D3D11/D3D12) — 100% internal, non-breaking in 1.1, high regression risk right before 1.0, and device blanking under PR #318 is not yet proven.
- Building a full pre-participant signaling/pause buffer and changing `CallSession.LoadFromDto` partial-snapshot participant removal semantics — non-breaking internal hardening that requires SFU protocol confirmation first.
- Changing track object identity across reconnects (`G1`) — existing `SetRenderTarget` XML docs already document rebinding on `TrackAdded`; keeping that contract avoids breaking existing consumers and lets a higher-level binding helper ship additively in 1.1.
- Adding new public APIs (`ClearRenderTarget()`, disposable participant binding helper, local preview frame-readiness helper) or refactoring the UI Toolkit sample's hidden `RawImage` holder — all additive or sample-only and safe for 1.1.

### Why this matters for downstream Unity customers

Unity SDK customers integrate `io.getstream.video` into established games and apps where:
- Livestream viewers routinely join rooms with 1 host and dozens of viewers (`T01` fixes total black screen in those rooms).
- Reconnects and mobile backgrounding cause SFU snapshots and WebRTC tracks to arrive out of order (`T02` prevents frozen mute/camera badges).
- Games reuse HUD slots, pinned-speaker containers, and pooled lists (`T03` prevents two participants fighting over one `RawImage` and prevents destroyed-texture leaks on dispose).
- Customers mock `IStreamVideoCallParticipant` in unit tests and rely on README-advertised features (`T04` prevents a breaking interface change in 1.1 and makes advertised screen-share receiving actually work).
- Desktop players on Windows x64 expect the same simulcast resize stability as macOS/iOS/Android (`T05`).

---

## 3. Scope and non-goals

**In scope**

- `T01` (H5): Deterministic automatic camera video subscription cap (5 remote published cameras), explicit vs. automatic intent separation, slot refill on unpublish/leave, and deterministic EditMode tests.
- `T02` (H1 surgical subset): State reconciliation in `ApplySfuParticipant` and `SetTrack`, event ordering in `OnSfuTrackPublished`/`Unpublished`, `_pendingTracks.Clear()` in `DisposeSubscriber()`, `TrackIsEnabledChanged` on server pause, and EditMode tests.
- `T03` (H3 + H4): Internal exclusive render-target ownership in `StreamVideoTrack`, live-texture `RawImage` cleanup in `OnDisposing`, explicit 1.0 camera-off/server-pause display contract (pending `Q01`), and EditMode tests.
- `T04` (H6): Merging/integrating PR #319 + #320 onto `main` (finalizing `IStreamVideoCallParticipant.ScreenShareAudioTrack`, screen-share subscriptions, and sample routing without reintroducing `_lastRemoteVideoTexture`), syncing `Packages/StreamVideo/Samples~` and `Assets/Samples`, and verifying live screen-share receipt.
- `T05` (H2 Windows parity + G2 release gate): Rebuilding Windows `x86_64/webrtc.dll` from the UNI-369 WebRTC fork commit, vendoring it properly, and executing the targeted 1.0 platform/Unity-version verification gate.

**Out of scope (explicitly deferred to 1.1)**

- **WebRTC fork native upload-completion handshake & `timeScale`-independent texture retirement (H2):** Keep PR #318's `PendingUploadsBeforePublish = 2` and `DestroyTextureDelaySeconds = 0.1f` unless `T05` live testing proves actual resize blanking on device.
- **Pre-participant signaling/pause buffer & `CallSession.LoadFromDto` partial-snapshot removal changes (H1):** Requires SFU protocol verification on large-call truncated snapshots; non-breaking to improve in 1.1.
- **Track identity stability across reconnects (G1) & high-level binding helper:** Keep documented `TrackAdded` rebind contract for 1.0; ship additive binding helper in 1.1.
- **Additive public APIs:** `ClearRenderTarget()`, local preview frame-readiness property/event, multi-sink/material render abstraction, general audio sink rebinding abstraction.
- **Sample cleanups:** Bounding `_processedTracks` `HashSet` in samples; rewriting UI Toolkit `CallParticipantTile` to drop its hidden `RawImage` texture holder (non-breaking sample-only refactor).
- **Synthetic pixel-pattern readback CI harness & `Time.timeScale = 0` automated stress suite (G2).**

**Must preserve**

- All existing public method/event/interface signatures (with the sole planned pre-1.0 interface addition being `IStreamVideoCallParticipant.ScreenShareAudioTrack` from PR #319 in `T04`).
- `StreamVideoTrack.SetRenderTarget(null)` `ArgumentNullException` behavior for both overloads.
- Existing `PublicApiSurfaceTests` invariants (no WebRTC/protobuf/DTO types in public signatures; SDK-owned tracks remain `sealed`, non-publicly-constructible, non-`IDisposable`).
- Local device mute protections (`LocalTrackPublishedEchoTests` — late local `TrackPublished` echoes must never undo a newer local mute).
- Audio-only rooms and `StreamAudioTrack.SetAudioSourceTarget` behavior (no video UI required to receive audio; video pause/disable never mutes audio).
- **Unity Editor support floor and documented range:** Minimum Unity **2021.3** (`Packages/StreamVideo/package.json` `"unity": "2021.3"`, `README.md:55`, CI matrix `.github/workflows/main.ci.cd.workflow.yml:55-61` testing `2021.3.36f1`, `2021.3.45f2`, `2022.3.62f2`, `2023.2.20f1`, `6000.0.63f1`, `6000.1.17f1`, `6000.2.12f1`; README notes `6000.6` opens the project). Do **not** silently raise the minimum Editor version or use C#/Unity APIs unavailable in Unity 2021.3 (.NET Standard 2.x / .NET 4.x).

---

## 4. Decisions, rationale, and alternatives

| ID | Decision (confirmed/provisional) | Why / evidence | Alternatives rejected and why |
| --- | --- | --- | --- |
| D01 | **Confirmed:** Fix only the 5 targeted items (`T01`–`T05`) for 1.0; defer H2 native upload handshake, H1 pre-participant state machine, and G1/H3 additive APIs to 1.1. | Every deferred item is 100% internal or purely additive (non-breaking after 1.0), whereas changing native GPU sync across 5 graphics backends right before 1.0 carries severe regression risk without proven device blanking. | Doing the entire 8-item handoff spec before 1.0 — rejected due to schedule/stability risk and unproven need for native pipeline rewrite. |
| D02 | **Confirmed:** Keep automatic camera video cap at `5` (`MaxParticipantsForVideoAutoSubscription = 5`), redefined as max **automatically selected remote published camera tracks** (not total roster size). Explicit `SetIncomingVideoEnabled(true)` is allowed beyond the automatic cap; explicit `false` vetoes auto-selection. | Fixes the 0-video bug in >5-person calls and livestreams while preserving mobile bandwidth/decoder protection and customer override authority. | (1) Subscribing to all remote videos by default — rejected (OOM/CPU overload on mobile/livestreams). (2) Auto-subscribing on `SetRenderTarget` — rejected (chicken-and-egg: track does not exist until subscribed, and custom/offscreen consumers don't use UI targets). |
| D03 | **Confirmed:** Keep existing `TrackAdded` reconnection contract for 1.0 (G1): `SetTrack` creates a new `StreamVideoTrack`/`StreamAudioTrack` wrapper and raises `TrackAdded`; apps rebind in `TrackAdded`. | Already explicitly documented on both `StreamVideoTrack.SetRenderTarget` XML docs (`StreamVideoTrack.cs:24-25,48-49`) and implemented in both samples. Avoids risky reconnect refactoring pre-1.0. | Making track wrappers stable across reconnects before 1.0 — rejected as unnecessary scope; additive high-level binding helper planned for 1.1. |
| D04 | **Confirmed:** Land `IStreamVideoCallParticipant.ScreenShareAudioTrack` and screen-share subscriptions (PR #319/#320) in 1.0 rather than 1.1 (unless screen-share receiving is removed from 1.0 README). | Adding a member to a public interface in 1.1 is a breaking source change for customers mocking/implementing `IStreamVideoCallParticipant`, and `README.md:137` already advertises receiving screen share. | Deferring PR #319 to 1.1 while keeping "Receiving a screen share" in 1.0 README — rejected (ships broken advertised feature + causes 1.1 interface break). |
| D05 | **Confirmed:** Align `IStreamVideoCallParticipant.TrackIsEnabledChanged` to fire on effective enabled transitions including `SetTrackPausedByServer` and FAST snapshot reconciliation. | `IStreamVideoCallParticipant.cs:22` already documents `TrackIsEnabledChanged` as `"A track IStreamTrack.IsEnabled state changed for this participant"`, and `IStreamTrack.IsEnabled` includes `!IsPausedByServer`. | Leaving `TrackIsEnabledChanged` inconsistent with `IStreamTrack.IsEnabled` — rejected because fixing it in 1.1 would change event firing semantics post-1.0. |
| D06 | **Confirmed:** Enforce single-owner exclusivity per render target (`RawImage` / `UIElements.Image`) and clear old SDK-owned texture when retargeting a track from target `X` to target `Y` (updating `When_retarget_to_*` tests). | Prevents two live tracks overwriting one UI target and prevents old target `X` from retaining a texture that is later destroyed on resize. Matches `SetRenderTarget` XML doc wording ("last call wins and clears the other target"). | Leaving `X` holding `firstTexture` on retarget — rejected because `firstTexture` is destroyed on next resize, leaving a destroyed texture in `X`. |
| D07 | **Provisional (`Q01`):** Camera-off / server-pause display policy in `StreamVideoTrack.Update()` must be explicitly chosen before `T03` merges. | Clearing `RawImage.texture = null` displays a **solid white quad** in Unity uGUI unless the app also hides the `RawImage`, whereas leaving the texture freezes the last frame unless the app hides it. Changing this after 1.0 is an observable visual breaking change. | Silent change without documenting uGUI `RawImage` behavior — rejected. |

---

## 5. Repository context and existing implementation

### Relevant components and paths

| Repository / file / symbol | Current role and behavior (at `38b09049` unless noted) | Planned change / reason |
| --- | --- | --- |
| `Packages/StreamVideo/Runtime/Core/LowLevelClient/RtcSession.cs` (`MaxParticipantsForVideoAutoSubscription`, `NotifyParticipantJoined`, `NotifyParticipantLeft`, `UpdateIncomingVideoRequested`, `GetDesiredTracksDetails`, `ShouldSubscribeToVideoTrack`) | Uses `ActiveCall.Participants.Count <= 5` in `NotifyParticipantJoined` (`:1540-1541`); stores single `Dictionary<string, bool> _incomingVideoRequestedByParticipantSessionId`; never refills on leave; no screen-share subscription at `38b09049`. | `T01`: Replace with explicit vs. automatic intent + deterministic 5-published-camera budget + refill triggers. `T04`: Merge PR #319 screen-share subscriptions. |
| `Packages/StreamVideo/Runtime/Core/LowLevelClient/RtcSession.cs` (`OnSfuTrackPublished`, `OnSfuTrackUnpublished`, `UpdateParticipantTracksState`, `DisposeSubscriber`, `_pendingTracks`) | Calls `UpdateParticipantTracksState` before `EnsureParticipantFromSfuDto` and before updating `_publishedTracks` (`:2870-2925`); `DisposeSubscriber` (`:4405`) does not clear `_pendingTracks`. | `T02`: Update participant/published-tracks before notifying; clear `_pendingTracks` in `DisposeSubscriber()`. |
| `Packages/StreamVideo/Runtime/Core/StatefulModels/StreamVideoCallParticipant.cs` (`ApplySfuParticipant`, `SetTrack`, `NotifyTrackEnabled`, `SetTrackPausedByServer`, `ClearTrackPausedByServer`, `GetTracks`) | `ApplySfuParticipant` (`:243-260`) updates `_publishedTracks` without syncing existing wrappers; `SetTrack` (`:278-345`) only applies `_pausedTracks`; `SetTrackPausedByServer` (`:373-389`) doesn't fire `TrackIsEnabledChanged`; `GetTracks()` omits `_screenShareAudioTrack` at `38b09049`. | `T02`: Reconcile `_publisherEnabled` in `ApplySfuParticipant` & `SetTrack`; fire `TrackIsEnabledChanged` on effective pause changes. `T04`: Merge PR #319 `ScreenShareAudioTrack` & `GetTracks()` updates. |
| `Packages/StreamVideo/Runtime/Core/StatefulModels/IStreamVideoCallParticipant.cs` | Public participant interface. No `ScreenShareAudioTrack` at `38b09049`; added in PR #319 on `HEAD`. | `T04`: Finalize `ScreenShareAudioTrack` on interface before 1.0. |
| `Packages/StreamVideo/Runtime/Core/StatefulModels/Tracks/BaseStreamTrack.cs` | Initializes `_publisherEnabled = track.Enabled` (`:37`); `IsEnabled => _publisherEnabled && !_serverPaused`. | `T02`: Allow `SetTrack` to set initial `_publisherEnabled` before `TrackAdded` fires without spurious pre-init `EnabledChanged`. |
| `Packages/StreamVideo/Runtime/Core/StatefulModels/Tracks/StreamVideoTrack.cs` (`SetRenderTarget`, `Update`, `OnDisposing`) | No cross-track target ownership; `OnDisposing` clears `RawImage` only when texture is already destroyed (`:104-107`); `Update` ignores `IsEnabled`. | `T03`: Internal exclusive target ownership, symmetric `RawImage`/`Image` live+destroyed cleanup, and `Q01` camera-off/pause contract. |
| `Packages/StreamVideo/Samples~/VideoChatUIToolkit/Scripts/Views/CallParticipantTile.cs` & `Packages/StreamVideo/Samples~/VideoChat/Scripts/UI/ParticipantView.cs` (plus synced `Assets/Samples/...` copies) | At `38b09049`, both samples route all `StreamVideoTrack` to camera target; uGUI `ParticipantView` never hides `_video` on camera-off. PR #319/#320 on `HEAD` add screen-share discrimination, but `HEAD` still carries stale `_lastRemoteVideoTexture` in `CallParticipantTile.cs`. | `T03`/`T04`: Merge PR #319/#320 routing cleanly without `_lastRemoteVideoTexture`; update uGUI `ParticipantView` per `Q01`; keep `Samples~` and `Assets/Samples` in sync. |
| `Packages/StreamVideo/Runtime/Libs/io.stream.unity.webrtc/Runtime/Plugins/x86_64/webrtc.dll` (and `GetStream/com.unity.webrtc` fork) | Last rebuilt at `4fb2ea0e` (UNI-357, 2026-12-18). Missing UNI-369 receive-resize native fix vendored for Android/iOS/macOS in `1121e84b`. | `T05`: Build Windows x64 `webrtc.dll` from UNI-369 fork commit and vendor while preserving `.meta` (`guid: 8ee8d88b4b3820040839caf216f03f46`) and package metadata. |
| `Packages/StreamVideo/Tests/Editor/` (`PublishGatedVideoSubscriptionTests.cs`, `TrackSubscriptionRequestRaceTests.cs`, `PendingRemoteTrackBufferTests.cs`, `ParticipantIndicatorTests.cs`, `LocalTrackPublishedEchoTests.cs`, `StreamVideoTrackTests.cs`, `PublicApiSurfaceTests.cs`, `ScreenShareTests.cs`) | Existing deterministic EditMode test suites using NUnit + NSubstitute + `StreamVideo.Tests.asmdef`. | `T01`–`T04`: Extend existing suites with failing-before / passing-after regression tests. |
| `Packages/StreamVideo/Tests/Runtime/StreamVideoTrackTests.cs` | Live PlayMode test for resolution resize (`When_requested_resolution_changes_expect_render_targets_keep_live_texture_Async`). | `T05`: Execute real multi-participant / resize verification across supported platforms. |

### Key interfaces, dependencies, and data flow

- **Join & initial subscription flow (`T01`):**
  1. `OnSfuJoinResponse` (`RtcSession.cs:2673`) calls `ActiveCall.UpdateFromSfu(joinResponse)` → `CallSession.LoadFromDto` (`CallSession.cs:114`).
  2. `CallSession.LoadFromDto` fills `_participants` with all participants in `dto.Participants`, then loops to fire `ParticipantAdded` for each new participant.
  3. `StreamCall.OnSessionParticipantAdded` (`StreamCall.cs:1062`) calls `RtcSession.NotifyParticipantJoined(participant.SessionId)`.
  4. `DoJoin` (`RtcSession.cs:989-997`) loops `ActiveCall.Participants` calling `NotifyParticipantJoined` for remote participants, then calls `QueueTracksSubscriptionRequest()`.
  5. `GetDesiredTracksDetails()` (`RtcSession.cs:2462`) builds the `UpdateSubscriptionsRequest` from `ShouldSubscribeToAudioTrack`, `ShouldSubscribeToVideoTrack`, and (in PR #319) `ScreenShare`/`ScreenShareAudio`.
- **Signaling vs. media arrival flow (`T02`):**
  - Signaling (`JoinResponse`, `ParticipantJoined`, `TrackPublished`, `TrackUnpublished`, `InboundStateNotification`) updates `_publishedTracks` and `_pausedTracks`.
  - WebRTC (`Subscriber.StreamAdded` → `OnSubscriberStreamAdded` → `TryBindOrBufferSubscriberStream` → `BindSubscriberStream`) creates `StreamVideoTrack` / `StreamAudioTrack` via `participant.SetTrack(...)` and raises `participant.TrackAdded` and `ActiveCall.NotifyTrackAdded`.
  - Either path can arrive first.
- **Render target update flow (`T03`):**
  - Every frame on the main thread, `StreamVideoClient.Update()` ticks `StreamCall` → `StreamVideoCallParticipant.Update()` → `_videoTrack?.Update()` / `_screenShareTrack?.Update()`.
  - `StreamVideoTrack.Update()` reads `_track.Texture` (from `UnityVideoRenderer.Texture`) and assigns it to `_targetImage.texture` or `_targetUIToolkitImage.image`.
- **Vendored WebRTC rule (`T05`):**
  - `Packages/StreamVideo/Runtime/Libs/io.stream.unity.webrtc` is a copy, **not** source of truth (`AGENTS.md`). Changes must live in `GetStream/com.unity.webrtc` first, be built from that merged commit, and then copied over `Runtime/` without replacing `package.json`, README, changelog, license, notices, or Editor `.meta` files.

### Evidence and source snapshot

- `origin/main` inspected commit: `38b09049411c6cf08076b1b32435b8b4208cd001` (2026-12-23, merge of PR #318 / UNI-369).
- Throwaway integration branch inspected commit: `70bb3e72a47759ea34521a7186a1a6d758d401d7` (`throwaway/stress-test-20261223-1131`, containing PR #319 `126e6c2c`/`ba498e84`, PR #320 `4fdc9ba2`, PR #321 `1513b40b`, PR #322 `faa932f3`).
- Plugin commit audit (`git log 38b09049 -- .../Plugins/`):
  - `1121e84b` (UNI-369, 2026-12-22): updated Android `.aar`, iOS `webrtc.framework/webrtc`, macOS `libwebrtc.dylib` only.
  - `4fb2ea0e` (UNI-357, 2026-12-18): last update to Windows `x86_64/webrtc.dll` (`guid: 8ee8d88b4b3820040839caf216f03f46`).
- **Not yet verified in runtime by this spec author:** Actual device execution of PR #318 resize, Windows x64 playback/resize with rebuilt `webrtc.dll`, and live SFU screen-share receiving from browser/mobile publishers. All of these are explicitly assigned to `T04`/`T05` verification gates.

---

## 6. Proposed implementation

### Design overview

1. **`T01` — Deterministic automatic video subscription selector (pure C# in `RtcSession`):**
   - Replace `Dictionary<string, bool> _incomingVideoRequestedByParticipantSessionId` with:
     - Explicit intent storage: `Dictionary<string, VideoSubscriptionIntent>` (or `Dictionary<string, bool> _explicitIncomingVideoPreference`, where presence means explicit `true`/`false` and absence means `Automatic`).
     - Computed/maintained automatic selection set: `HashSet<string> _autoSelectedVideoSessionIds` (sticky across updates while still eligible).
   - Introduce a small internal, pure, deterministic selection helper (unit-testable without mocks or sockets) taking: current remote participants (in roster/join order), known `IsPublishingTrack(TrackType.Video)`, previous `_autoSelectedVideoSessionIds`, explicit preferences, and `MaxParticipantsForVideoAutoSubscription` (`5`).
   - Selection rules:
     - Local participant is never eligible.
     - Explicit `false` is never subscribed and never consumes an auto slot.
     - Explicit `true` is subscribed whenever `IsPublishingTrack(TrackType.Video)` is true and does **not** consume an automatic slot (or verify if explicit `true` should count against the 5-cap; **recommended & aligned with D02:** explicit `true` is an explicit customer override independent of the 5-slot automatic budget).
     - Automatic candidates are remote participants with no explicit preference and `IsPublishingTrack(TrackType.Video) == true`.
     - Keep already-selected still-eligible automatic sessions sticky; if count < 5, fill remaining slots deterministically in roster order (with `StringComparer.Ordinal` SessionId tie-break if needed).
     - Drop an automatic session when it leaves or stops publishing video, immediately freeing its slot for the next eligible candidate.
     - SFU server-pause (`IsPausedByServer`) does **not** evict an auto-selected session (avoids subscription churn under transient bandwidth dips).
   - Trigger recomputation + `QueueTracksSubscriptionRequest()` on: initial join roster load (`OnSfuJoinResponse` / post-join), `ParticipantJoined`, `ParticipantLeft`, `OnSfuTrackPublished` (Video), `OnSfuTrackUnpublished` (Video), and `UpdateIncomingVideoRequested`.
   - Clear explicit + auto sets on call teardown (`ClearCurrentSession` at `RtcSession.cs:2306`), **preserve** explicit intent across FAST and same-session REJOIN/MIGRATE.

2. **`T02` — Surgical participant/track state reconciliation (pure C#):**
   - Track whether SFU signaling has supplied authoritative publication state for a participant (`bool _hasAuthoritativePublishedTracks`, set true in `ApplySfuParticipant`, `AddPublishedTrack`, `RemovePublishedTrack`).
   - In `StreamVideoCallParticipant.ApplySfuParticipant`: after replacing `_publishedTracks`, reconcile every existing remote track wrapper (`Audio`, `Video`, `ScreenShare`, `ScreenShareAudio`) against `_publishedTracks.Contains(type)` via `SetPublisherEnabled(...)`, firing `TrackIsEnabledChanged` if effective `IsEnabled` changed (skip local participant; local device state stays owned by `RtcSession` publisher properties).
   - In `StreamVideoCallParticipant.SetTrack`: after constructing the wrapper and before invoking `TrackAdded`, if `!IsLocalParticipant && _hasAuthoritativePublishedTracks`, initialize `_publisherEnabled` silently (no spurious `EnabledChanged` before `TrackAdded`) to `_publishedTracks.Contains(type)`. Keep existing `_pausedTracks` application right after.
   - In `RtcSession.OnSfuTrackPublished` and `OnSfuTrackUnpublished`: reorder so `EnsureParticipantFromSfuDto` and `_publishedTracks` update (`UpdateIdentityFromSfu` / `AddPublishedTrack` / `RemovePublishedTrack`) + `ClearTrackPausedByServer` (on unpublish) run **before** `UpdateParticipantTracksState` / event emission. Guard local publish echoes exactly as today (`updateLocalParticipantState: false` on `TrackPublished`, and check `cause` on `TrackUnpublished`).
   - In `StreamVideoCallParticipant.SetTrackPausedByServer` and `ClearTrackPausedByServer`: when `track.SetServerPaused(paused)` changes effective `track.IsEnabled`, invoke `TrackIsEnabledChanged.SafeInvoke(this, track, Logs)` (only when effective enabled actually changed — never fire `TrackIsEnabledChanged` when the track is already publisher-disabled).
   - In `RtcSession.DisposeSubscriber()`: call `_pendingTracks.Clear()` so streams buffered from a replaced subscriber cannot bind after REJOIN/MIGRATE.

3. **`T03` — Exclusive render target ownership & symmetric `OnDisposing` cleanup (pure C# in `StreamVideoTrack`):**
   - Introduce an internal main-thread ownership map (e.g. `ConditionalWeakTable<object, StreamVideoTrack>` or two small dictionaries keyed by reference identity with cleanup on detach/dispose and `RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)` reset for Domain Reload Disabled). Using `ConditionalWeakTable<object, StreamVideoTrack>` (available in .NET Standard 2.0 / Unity 2021.3+) guarantees zero strong leaks of destroyed UI objects!
   - Wait — verify Unity `RawImage` / `UIElements.Image` reference equality with `ConditionalWeakTable`: `ConditionalWeakTable` uses `RuntimeHelpers.GetHashCode` / `Object.ReferenceEquals` (never Unity's overloaded `==`), which is **ideal** because destroyed Unity objects never collide! Still clear entries explicitly on detach/dispose and reset any static state on domain-reload-disabled startup if a regular dictionary is used.
   - Ownership operations (all main-thread):
     - `SetRenderTarget(target)`:
       1. Validate `target != null` (preserve `ArgumentNullException`).
       2. If `this` already owns `target` (same reference), return idempotently.
       3. Detach `this` from its previous target (if any), clearing that previous target's texture **only if** it still holds `this`'s last assigned texture (`_lastLiveTexture` or `_track.Texture`, checking `ReferenceEquals` including destroyed Unity objects).
       4. If another `StreamVideoTrack previousOwner` currently owns `target`, revoke `previousOwner`'s reference to `target`. If `this` does not yet have a live frame (`_track.Texture == null`), clear `previousOwner`'s SDK-owned texture from `target` so the old participant's frame does not linger under the new owner. (Preserve unrelated app-supplied fallback textures that were not assigned by `previousOwner`.)
       5. Register `this` as owner of `target`, and if `_track.Texture != null` (and allowed by `Q01` enabled policy), assign immediately or on next `Update()`.
     - `OnDisposing()`:
       1. Release ownership in the table only if `this` is still the registered owner of its target.
       2. For **both** `_targetUIToolkitImage` and `_targetImage` (`RawImage`): if the target is still alive (`target != null`) and its current texture is owned by `this` (live `ReferenceEquals` match against `_track.Texture` or `_lastLiveTexture`, **OR** destroyed Unity object matching `_lastLiveTexture`), clear it safely to true CLR `null` (using the `Texture2D.blackTexture` → `null` sentinel dance when the existing texture is a destroyed Unity object so Unity commits the assignment).
       3. Never destroy the texture itself (owned by `UnityVideoRenderer`) and never touch a target whose ownership was already transferred to another track.
   - `Q01` camera-off / server-pause display contract: implement whichever option the release owner approves in `Q01` consistently for both `RawImage` and `UIElements.Image`, and document it clearly in `StreamVideoTrack.SetRenderTarget` XML docs and `CHANGELOG.md`.

4. **`T04` — Screen-share receiving integration (PR #319 + #320):**
   - Cherry-pick/merge PR #319 and PR #320 onto `main` cleanly (including `IStreamVideoCallParticipant.ScreenShareAudioTrack`, `GetTracks()` yielding `_screenShareAudioTrack`, `GetDesiredTracksDetails` requesting `ScreenShare` and `ScreenShareAudio`, and sample discrimination in `CallParticipantTile.cs` and `ParticipantView.cs`).
   - Explicitly verify `_lastRemoteVideoTexture` is **NOT** reintroduced into `CallParticipantTile.cs`.
   - Sync both `Packages/StreamVideo/Samples~/` and imported `Assets/Samples/Stream Video & Audio Chat SDK/` copies so they match.
   - Verify `PublicApiSurfaceTests` passes with the new `ScreenShareAudioTrack` property.

5. **`T05` — Windows `webrtc.dll` rebuild & 1.0 verification gate:**
   - Check out `GetStream/com.unity.webrtc` at the merged UNI-369 commit (the same fork commit used to produce `1121e84b`'s Android/iOS/macOS binaries).
   - Build Windows x64 `webrtc.dll` with the standard fork build pipeline.
   - Vendor only the rebuilt `x86_64/webrtc.dll` into `Packages/StreamVideo/Runtime/Libs/io.stream.unity.webrtc/Runtime/Plugins/x86_64/webrtc.dll` without altering `webrtc.dll.meta` (`guid: 8ee8d88b4b3820040839caf216f03f46`) or `package.json`/notices.
   - Verify checksum/commit provenance in `Packages/StreamVideo/CHANGELOG.md` and run the Section 9 live verification matrix (Windows x64 Editor + IL2CPP standalone, Android ARM64, iOS 17+ ARM64, macOS Apple Silicon).

### Compatibility / migration

- **Public API signatures:** Zero breaking changes relative to 0.11.0 for existing callers; `IStreamVideoCallParticipant.ScreenShareAudioTrack` (`T04`) is finalized *before* 1.0 so no 1.0 customer faces an interface break in 1.1.
- **Intentional observable behavioral fixes to document in 1.0 changelog:**
  - Calls/livestreams with >5 total participants now auto-subscribe to up to 5 published remote cameras instead of 0 (`T01`).
  - `IStreamVideoCallParticipant.TrackIsEnabledChanged` now fires on server-pause effective transitions matching its XML doc (`T02`).
  - `StreamVideoTrack.SetRenderTarget` now enforces exclusive target ownership and clears the old target on retarget/dispose for both `RawImage` and `UIElements.Image` (`T03`).
  - Camera-off / server-pause display behavior per `Q01` (`T03`).

### Failure modes and caveats

- **uGUI `RawImage.texture = null` white-box trap (`T03` / `Q01`):** In Unity uGUI, setting `RawImage.texture = null` renders a solid white quad using `RawImage.color`. Any sample or doc that relies on clearing `RawImage.texture` on camera-off must also hide/disable the `RawImage` (or show a placeholder over it) when `!participant.IsVideoEnabled`.
- **Unity destroyed-object equality (`T03`):** A destroyed `Texture` compares `== null` in Unity while `!ReferenceEquals(tex, null)`. Both `UIElements.Image.image = null` and `RawImage.texture = null` can silently no-op when the current value is a destroyed `Texture` because Unity's setter checks `if (m_Texture == value) return;`. Keep the `Texture2D.blackTexture` → `null` clear pattern and never destroy `Texture2D.blackTexture`.
- **Domain Reload Disabled (`T03`):** Unity Play Mode with "Enter Play Mode Options → Reload Domain disabled" keeps static fields across Play sessions. Use `ConditionalWeakTable` and avoid strong static references to scene/UI objects.
- **Reintroducing `_lastRemoteVideoTexture` (`T04`):** Do not merge `throwaway/stress-test-20261223-1131` blindly — its `CallParticipantTile.cs` predates `93a1283b` and still contains the deleted sample texture cache.
- **Local participant state echo (`T02`):** Never run remote `ApplySfuParticipant` / `SetTrack` reconciliation against `IsLocalParticipant`; keep existing `LocalTrackPublishedEchoTests` passing.
- **Subscriber `StreamAdded` during reconnect (`T02`):** Clearing `_pendingTracks` in `DisposeSubscriber()` is safe because `DisposeSubscriber()` is only called on teardown or when replacing the subscriber peer (REJOIN/MIGRATE), **not** on FAST reconnect (which reuses `Subscriber`). Verify FAST reconnect does not call `DisposeSubscriber()`.

---

## 7. SDK Consumer Compatibility Contract

The Stream Video Unity SDK is distributed as a UPM package (`io.getstream.video`, under `Packages/StreamVideo`) installed into customers' existing Unity projects. Every task in Section 8 must satisfy the constraints below:

- **Namespace and symbol hygiene:** Keep all new internal helpers (e.g., video auto-subscription selector in `T01`, render-target ownership registry in `T03`) `internal` inside existing `StreamVideo.Core.*` namespaces. Do not add public types, global-namespace symbols, or extension methods. Verify with `PublicApiSurfaceTests`.
- **Assembly isolation:** Respect existing `.asmdef` boundaries (`StreamVideo.Core`, `StreamVideo.Libs`, `Stream.Unity.WebRTC`, `StreamVideo.EditorTools`, `StreamVideo.Tests.Editor`, `RuntimeTests`). Runtime assemblies must never reference Editor-only code. Ensure compatibility with consumers using both default `Assembly-CSharp` and custom `.asmdef` files.
- **Managed dependency coexistence:** Do not add or upgrade managed dependencies (keep `com.unity.nuget.newtonsoft-json` `3.2.0` unchanged). No impact on Stream Chat Unity SDK coexistence.
- **Native dependency coexistence and Unity-version parity:** `Packages/StreamVideo/Runtime/Libs/io.stream.unity.webrtc` is Stream's vendored modified Unity WebRTC package (`3.0.0-pre.8-stream.1`, `"unity": "2020.3"`). Official `com.unity.webrtc` cannot coexist side-by-side (known limitation). In `T05`, rebuilding Windows `x86_64/webrtc.dll` must preserve ABI/import settings (`webrtc.dll.meta` GUID `8ee8d88b4b3820040839caf216f03f46`, Editor x86_64 + Standalone Win64) and must load and run across Video's full documented Unity Editor version range (`2021.3` through `Unity 6`). Follow `AGENTS.md` vendoring rules strictly.
- **Distribution and installation:** Keep all spec/planning docs under `docs/specs/` (outside `Packages/StreamVideo`). Preserve all `.meta` GUIDs. Keep `Packages/StreamVideo/Samples~` and imported `Assets/Samples/Stream Video & Audio Chat SDK/0.11.0/` synchronized when sample scripts change (`T03`/`T04`). Do not modify customer project settings, manifests, or scripting defines.
- **Supported Unity Editor versions:** Preserve the full documented range (`2021.3` minimum through documented Unity 6 releases; see matrix below). Avoid C# 10+ syntax, Unity 2022+/6-only APIs, or raising `package.json`'s `"unity": "2021.3"`.
- **Supported-platform accuracy:** Advertised 1.0 IL2CPP players from `README.md:46-53` (`38b09049`): **Android ARM64 (API 23+, Compile SDK 33+)**, **iOS 17.0+ (device ARM64)**, **Windows x64**, **macOS 12.0+ (Apple Silicon)**. Explicitly excluded: Linux player, WebGL, UWP, Mono player, iOS simulator, Intel Mac. Do not assume Linux CI test execution validates player runtime.
- **Unity lifecycle, stability, and footprint:** All `StreamVideoTrack` render-target operations stay on the Unity main thread; avoid per-frame allocations in `RtcSession.GetDesiredTracksDetails` / auto-subscription recomputation and `StreamVideoTrack.Update`; support Domain Reload Disabled and scene reload without leaking UI objects.
- **Backwards compatibility:** Preserve all 0.11.0 public API signatures, `SetRenderTarget(null)` exceptions, serialized prefabs/assets, and `.meta` GUIDs. Document all intentional 1.0 behavioral fixes (`T01`–`T04`) in `Packages/StreamVideo/CHANGELOG.md`.
- **Customer-project smoke test:** Verify the shipped UPM package (`Packages/StreamVideo`) imported into a clean consumer Unity project (not only the SDK workspace), including consumer `.asmdef` compilation and supported IL2CPP player build(s).

### Mandatory Unity Editor version-range compatibility matrix

**Source resolution (verified 2026-12-24 against `origin/main` `38b09049`):**
- `Packages/StreamVideo/package.json`: `"unity": "2021.3"`, `"version": "0.11.0"`.
- `README.md:46-55`: Minimum editor **Unity 2021.3**; CI tests Android IL2CPP on `2021.3.36f1`, `2021.3.45f2`, `2022.3.62f2`, `2023.2.20f1`, `6000.0.63f1`, `6000.1.17f1`, `6000.2.12f1`; notes `Unity 6000.6` opens the project; links `https://getstream.io/video/docs/unity/platforms/overview/`.
- `.github/workflows/main.ci.cd.workflow.yml:55-61`: Confirms exact 7 CI Editor images above, alternating `STANDARD_2_x` and `NET_4_x`, Android IL2CPP.
- `Packages/StreamVideo/Runtime/Libs/io.stream.unity.webrtc/package.json`: `"unity": "2020.3"` (compatible with Video's `2021.3` floor).

| SDK / component | Oldest supported Editor & source | Other explicitly supported Editor families | Latest explicitly supported Editor family & source | Native/dependency implications | Evidence status |
| --- | --- | --- | --- | --- | --- |
| Stream Video Unity SDK (`io.getstream.video`) | **Unity 2021.3** (`package.json`, `README.md:55`, CI `2021.3.36f1` & `2021.3.45f2`) | `2022.3` (`2022.3.62f2`), `2023.2` (`2023.2.20f1`), `6000.0` (`6000.0.63f1`), `6000.1` (`6000.1.17f1`) | **Unity 6000.2** in CI (`6000.2.12f1`); `README.md:55` notes `6000.6` opens the project (not in CI matrix yet) | Vendored `Google.Protobuf` requires C# 9 (supported in Unity 2021.3+); must build on both `.NET Standard 2.1` and `.NET Framework 4.x`, IL2CPP only | **Confirmed** (2026-12-24 at `38b09049`; live docs page not fetched) |
| Vendored WebRTC fork (`io.stream.unity.webrtc`) | **Unity 2020.3** in fork `package.json`; must satisfy Video's **2021.3** floor | Must match all Video Editor families (`2021.3`–`Unity 6`) | Must match Video's documented Unity 6 family | Windows `x86_64/webrtc.dll` rebuild (`T05`) must load in Editor and Windows x64 IL2CPP players across `2021.3` and `Unity 6` without CRT/ABI regressions | **Confirmed** for metadata; Windows rebuilt binary runtime **Unverified** until `T05` |
| Stream Chat Unity SDK | Not in scope — no Chat SDK changes | N/A | N/A | No shared dependency changes (`Newtonsoft.Json` unchanged) | Excluded (not in scope) |

**Oldest-version API and dependency audit:**
- **C# language ceiling (`2021.3` = C# 9.0):** Do **not** use C# 10+ features (file-scoped namespaces, global usings, `required` properties, record structs, collection expressions `[...]`, primary constructors on classes/structs) in `T01`–`T04`.
- **BCL / .NET Standard 2.1 & .NET 4.x compatibility (`T01`, `T03`):**
  - `ConditionalWeakTable<TKey, TValue>` (`System.Runtime.CompilerServices`) is supported in both `.NET Standard 2.1` and `.NET Framework 4.x` in Unity 2021.3+, **but** `ConditionalWeakTable.AddOrUpdate` is NOT in .NET Framework 4.x! Use only `TryGetValue`, `Add`, and `Remove` (which exist in both profiles).
  - `Dictionary.GetValueOrDefault` is already used in `RtcSession.cs:2522`, and `HashSet<T>` / `List<T>` are universal.
- **UI Toolkit compatibility (`T03`, `T04`):** `UnityEngine.UIElements.Image` and `Image.image` exist in Unity 2021.3+. Do not rely on Unity 6-only UI Toolkit APIs (e.g., `dataSource` binding).
- **Windows native plugin (`T05`):** Ensure rebuilt `x86_64/webrtc.dll` has no unexpected dynamic MSVC runtime dependency absent on standard Windows x64 systems and matches the existing plugin importer settings (`webrtc.dll.meta`).

**Required verification approach:**
- Every PR (`T01`–`T04`) must pass the full GitHub Actions matrix (`2021.3.36f1`, `2021.3.45f2`, `2022.3.62f2`, `2023.2.20f1`, `6000.0.63f1`, `6000.1.17f1`, `6000.2.12f1` across both `STANDARD_2_x` and `NET_4_x`).
- `T05` must verify the rebuilt Windows `webrtc.dll` + packaged SDK in at least **Unity 2021.3** (oldest floor) and **Unity 6000.x** (newest documented CI family) on Windows x64 (Editor + IL2CPP standalone player), plus live device checks on Android ARM64, iOS 17+ ARM64, and macOS Apple Silicon.

**Version-range release gate:** All 7 CI matrix legs green, oldest supported Unity (`2021.3`) clean consumer import + Windows `webrtc.dll` load verified, and no undocumented floor increase. Any platform/Editor cell not executed must be labeled `Unverified` in the release report, never assumed passed.

---

## 8. Ordered implementation tasks

> **Note for Linear ticket creation:** Each task (`T01`–`T05`) is written as a complete, self-contained ticket handoff containing **Analysis**, **Why needed**, **What it solves**, **What's the value**, **How to implement**, **Caveats**, **Done when**, and **How to test**. Tasks `T01`, `T02`, and `T03` can run in parallel after `Q01` is resolved for `T03`; `T04` should merge cleanly with `T01`–`T03`; `T05` is the final native parity & release verification gate.

---

- [ ] **T01 — Fix automatic video subscription budget for >5-participant calls and livestreams (H5)**
  - **Analysis (verified at `38b09049`):**
    - `RtcSession.MaxParticipantsForVideoAutoSubscription` is `5` (`RtcSession.cs:78`; stale comment at `:1532` says "first 10").
    - `CallSession.LoadFromDto` (`CallSession.cs:114-160`) adds all participants from `dto.Participants` into `_participants` *before* raising `ParticipantAdded`.
    - `StreamCall.OnSessionParticipantAdded` (`StreamCall.cs:1072`) calls `RtcSession.NotifyParticipantJoined(participant.SessionId)`, which evaluates `var requestVideo = (ActiveCall.Participants?.Count ?? 0) <= MaxParticipantsForVideoAutoSubscription` (`RtcSession.cs:1540-1541`).
    - Because `_participants.Count` is already the full roster size (including local user and non-publishing viewers), joining any call with ≥6 participants — or a livestream with 1 host and ≥5 viewers — writes `false` into `_incomingVideoRequestedByParticipantSessionId` for **every** participant. The post-join loop (`RtcSession.cs:989-995`) uses `TryAdd`, which is a no-op because `false` is already stored. Result: **0 remote video tracks are requested**.
    - `NotifyParticipantLeft` (`RtcSession.cs:1548-1554`) deletes the departed participant's entry but never refills a slot for remaining publishers.
    - `_incomingVideoRequestedByParticipantSessionId` (`Dictionary<string, bool>`) conflates policy-assigned `false` with an explicit app call to `participant.SetIncomingVideoEnabled(false)`.
  - **Why needed before 1.0:**
    - Core customer scenarios (any 6+ person call, or any livestream with 1 host + 5+ viewers) fail completely with **zero remote video** out of the box.
    - Changing default auto-subscription behavior in 1.1 would be an observable behavioral shift for 1.0 apps that built workarounds or tuned bandwidth around 1.0 defaults.
    - Fix is small, pure C#, zero public signature changes, and low regression risk.
  - **What it solves:**
    - Guarantees up to 5 remote **published** camera videos are automatically subscribed regardless of total roster size, non-publishing viewers, or whether participants arrive in one initial snapshot or incrementally.
    - Preserves explicit `SetIncomingVideoEnabled(true/false)` customer intent across roster updates, publish toggles, and reconnects.
    - Automatically refills a freed slot when an auto-selected publisher leaves or unpublishes video.
  - **What's the value:**
    - Makes livestreams (1 host + N viewers) and mid/large calls work reliably out of the box in 1.0 without forcing customers to write manual subscription workarounds, while still protecting mobile devices from unbounded video decoding.
  - **How to implement:**
    1. Keep `MaxParticipantsForVideoAutoSubscription = 5` (update the misleading "first 10" comment at `RtcSession.cs:1532` to match the real behavior).
    2. Separate subscription intent per session ID in `RtcSession`:
       - Store explicit customer overrides (`_explicitIncomingVideoPreference`: `Dictionary<string, bool>` written only by `UpdateIncomingVideoRequested`, cleared on `NotifyParticipantLeft` and `ClearCurrentSession`).
       - Store currently auto-selected session IDs (`_autoSelectedVideoSessionIds`: `HashSet<string>`, cleared on `ClearCurrentSession`).
    3. Extract a small `internal` pure deterministic selection helper (e.g., `VideoAutoSubscriptionSelector.Reconcile(...)`) that takes current remote participants in roster order, a predicate for `IsPublishingTrack(TrackType.Video)`, explicit preferences, previous auto-selected set, and budget (`5`):
       - Exclude `IsLocalParticipant`.
       - Explicit `false` → never subscribed, never takes a slot.
       - Explicit `true` → subscribed whenever publishing `TrackType.Video`; does **not** consume an automatic slot (per `D02`).
       - Keep previously auto-selected sessions that are still present, have no explicit preference, and are still publishing `TrackType.Video` (sticky selection — no churn on speaking/layout changes or SFU `IsPausedByServer`).
       - While auto-selected count < `5`, add remaining eligible remote publishers (no explicit preference, `IsPublishingTrack(TrackType.Video) == true`) in deterministic roster order.
    4. Invoke reconciliation (and `QueueTracksSubscriptionRequest()` if the desired set changed) from:
       - `OnSfuJoinResponse` / post-join setup (`DoJoin`),
       - `NotifyParticipantJoined` / `NotifyParticipantLeft`,
       - `OnSfuTrackPublished` / `OnSfuTrackUnpublished` (when `TrackType.Video` publication changes),
       - `UpdateIncomingVideoRequested`.
    5. Update `ShouldSubscribeToVideoTrack(IStreamVideoCallParticipant)` to return `IsParticipantPublishingTrack(participant, TrackType.Video)` AND (`explicit == true` OR (`explicit == null` && `_autoSelectedVideoSessionIds.Contains(participant.SessionId)`)).
    6. Leave audio subscription behavior (`_incomingAudioRequestedByParticipantSessionId`, default `true`) and `UpdateRequestedVideoResolution` completely unchanged.
    7. Do not allocate per frame in `Update()`; recompute only on the discrete state-change triggers above.
  - **Touchpoints:**
    - `Packages/StreamVideo/Runtime/Core/LowLevelClient/RtcSession.cs`
    - Optional small internal helper in `Packages/StreamVideo/Runtime/Core/LowLevelClient/`
    - `Packages/StreamVideo/Tests/Editor/PublishGatedVideoSubscriptionTests.cs`
    - `Packages/StreamVideo/Tests/Editor/TrackSubscriptionRequestRaceTests.cs`
    - `Packages/StreamVideo/CHANGELOG.md`
  - **Dependencies:** None (coordinates naturally with `T02` publication state and `T04` screen-share independence, where screen share must remain independent of the 5-camera cap).
  - **Caveats:**
    - Must remain C# 9 / Unity 2021.3 compatible (`.NET Standard 2.1` and `.NET 4.x`).
    - Explicit intent must survive FAST reconnect and same-session REJOIN/MIGRATE (do not wipe `_explicitIncomingVideoPreference` on reconnect, only on `NotifyParticipantLeft` and `ClearCurrentSession`).
    - Do **not** auto-subscribe on `SetRenderTarget` or `UpdateRequestedVideoResolution`.
    - Do **not** count local user, audio-only participants, or non-publishing livestream viewers toward the 5-slot cap.
    - Keep `ScreenShare` / `ScreenShareAudio` (from `T04`) independent of this cap.
  - **Done when:**
    - Joining a snapshot with 1 host + 20 non-publishing viewers subscribes to the host's video automatically.
    - Joining a snapshot with 6 or 12 publishing remote participants subscribes to exactly 5 remote camera videos (not 0, not 12).
    - Explicit `SetIncomingVideoEnabled(false)` vetoes auto-subscription permanently for that session; explicit `SetIncomingVideoEnabled(true)` subscribes beyond the 5-slot cap whenever publishing.
    - Leaving or unpublishing an auto-selected publisher promotes the next waiting publisher automatically.
    - Server pause (`IsPausedByServer`) does not cause slot eviction or RPC churn.
  - **How to test:**
    - Extend `PublishGatedVideoSubscriptionTests.cs` and add pure unit tests for the selector covering:
      - Snapshot join with 1, 5, 6, 12 remote publishers + local participant + non-publishing viewers (same result for snapshot vs. incremental join).
      - Livestream case: 1 active publisher + 10 non-publishing viewers; host publishing *after* joining.
      - Explicit `false` before/after join; explicit `true` for 6th+ publisher; toggling back to `false`.
      - Slot refill when an auto-selected publisher leaves or unpublishes video; no refill churn on server pause.
      - Preservation of explicit preferences across reconnect/re-join snapshot.
      - Verify actual `UpdateSubscriptionsRequest` track list contents (not just internal dictionary state) and verify `TrackSubscriptionRequestRaceTests` still passes.

---

- [ ] **T02 — Reconcile remote participant/track state across signaling, media arrival, and reconnects (H1 surgical subset)**
  - **Analysis (verified at `38b09049`):**
    - **Bug A (FAST reconnect stale state):** `StreamVideoCallParticipant.ApplySfuParticipant` (`StreamVideoCallParticipant.cs:243-260`) replaces `_publishedTracks`, but never updates `_publisherEnabled` on existing track wrappers (`_videoTrack`, `_audioTrack`, `_screenShareTrack`, `_screenShareAudioTrack`). If a remote user unpublishes during a signaling drop and FAST reconnect returns a roster snapshot without `Video`, the retained `_videoTrack` still has `_publisherEnabled == true`, leaving `participant.IsVideoEnabled` permanently stuck `true`.
    - **Bug B (Out-of-order unpublish before WebRTC track):** `NotifyTrackEnabled` (`StreamVideoCallParticipant.cs:348-371`) returns early when no wrapper exists yet. Later, `SetTrack` (`:278-345`) creates `new StreamVideoTrack(...)` which initializes `_publisherEnabled = track.Enabled` (`BaseStreamTrack.cs:37`, WebRTC receiver's local property, always `true` and even forced `true` for audio at `RtcSession.cs:4235`). `SetTrack` only reapplies `_pausedTracks`, not `_publishedTracks`. Result: new wrapper reports `IsEnabled == true` even though `PublishedTracks` does not contain that track.
    - **Bug C (Notification before state commit):** `OnSfuTrackPublished` (`RtcSession.cs:2896-2930`) and `OnSfuTrackUnpublished` (`RtcSession.cs:2854-2894`) call `UpdateParticipantTracksState` *before* `EnsureParticipantFromSfuDto` and *before* updating `_publishedTracks`. Event handlers read stale `PublishedTracks`, and updates for participants materialized by the event's optional `Participant` DTO are dropped.
    - **Bug D (`TrackIsEnabledChanged` doc mismatch on server pause):** `SetTrackPausedByServer` (`StreamVideoCallParticipant.cs:373-389`) updates `IStreamTrack.IsEnabled` and raises `IStreamTrack.EnabledChanged`, but never raises `IStreamVideoCallParticipant.TrackIsEnabledChanged` — contradicting `IStreamVideoCallParticipant.cs:22` (`"A track IStreamTrack.IsEnabled state changed for this participant"`).
    - **Bug E (Stale pending tracks across subscriber replacement):** `DisposeSubscriber()` (`RtcSession.cs:4405-4422`) detaches `StreamAdded`, but never clears `_pendingTracks` (`_pendingTracks.Clear()` only runs in `ClearCurrentSession` at `:2303`). Unassigned buffered streams from an old subscriber can survive REJOIN/MIGRATE and bind later with a disposed `MediaStream`.
  - **Why needed before 1.0:**
    - Fixes real, reproducible stuck-camera / stuck-mute indicators after FAST reconnects and track/signaling races.
    - Aligning `TrackIsEnabledChanged` with `IStreamTrack.IsEnabled` on server pause is an observable event-contract fix that belongs in 1.0 rather than changing event behavior in 1.1.
    - Surgical ~50–80 line pure-C# fix with no speculative state-machine rewrite.
  - **What it solves:**
    - Eliminates disagreement between `PublishedTracks`, `IStreamTrack.IsEnabled`, `IStreamVideoCallParticipant.IsVideoEnabled`/`IsAudioEnabled`, and `TrackIsEnabledChanged`.
    - Prevents dead buffered `MediaStream` instances from an obsolete `Subscriber` being bound after REJOIN/MIGRATE.
  - **What's the value:**
    - Customers' mute icons, camera-off placeholders, and server-pause UI indicators remain accurate across reconnects and mobile network jitter without needing app-side state reconciliation or polling workarounds.
  - **How to implement:**
    1. In `StreamVideoCallParticipant.cs`:
       - Add `private bool _hasAuthoritativePublishedTracks;` set to `true` in `ApplySfuParticipant`, `AddPublishedTrack`, and `RemovePublishedTrack`.
       - In `ApplySfuParticipant` (for `!IsLocalParticipant` only): after updating `_publishedTracks`, reconcile each existing wrapper (`Audio`, `Video`, `ScreenShare`, `ScreenShareAudio`) against `_publishedTracks.Contains(type)` using a helper that updates `_publisherEnabled` and raises `TrackIsEnabledChanged` **only if effective `IsEnabled` changed**.
       - In `SetTrack`: after constructing the wrapper (and setting `Logs`) and **before** calling `TrackAdded.SafeInvoke(...)`, if `!IsLocalParticipant && _hasAuthoritativePublishedTracks`, initialize `_publisherEnabled` directly (e.g., via an `internal void InitializePublisherEnabled(bool enabled)` on `BaseStreamTrack` that sets `_publisherEnabled` without raising `EnabledChanged`) to `_publishedTracks.Contains(type)`. Keep existing `_pausedTracks` application immediately after (also before `TrackAdded`, without spurious pre-expose event).
       - In `NotifyTrackEnabled`: update `streamTrack.SetPublisherEnabled(enabled)` and fire `TrackIsEnabledChanged` **only when effective `IsEnabled` actually changed** (avoid duplicate or misleading notifications when already in that state or server-paused).
       - In `SetTrackPausedByServer` and `ClearTrackPausedByServer`: capture `wasEnabled = track.IsEnabled` before calling `track.SetServerPaused(...)`, and if `track.IsEnabled != wasEnabled`, invoke `TrackIsEnabledChanged.SafeInvoke(this, track, Logs)`.
    2. In `RtcSession.cs`:
       - In `OnSfuTrackUnpublished` and `OnSfuTrackPublished`:
         - First resolve/ensure `participant` (`EnsureParticipantFromSfuDto` if `participantSfuDto != null`).
         - Update `_publishedTracks` (`UpdateIdentityFromSfu(participantSfuDto)` or `AddPublishedTrack`/`RemovePublishedTrack`), and ensure the event's specific `type` is definitely added (on publish) or removed + `ClearTrackPausedByServer(type)` (on unpublish) even if `participantSfuDto.PublishedTracks` lags.
         - **Then** invoke `UpdateParticipantTracksState(...)` so event callbacks observe already-committed `PublishedTracks` and `IsEnabled`.
         - Preserve local participant echo protection (`updateLocalParticipantState: false` on `TrackPublished`, and existing `cause` check on `TrackUnpublished`).
       - In `DisposeSubscriber()`: call `_pendingTracks.Clear()`. Confirm `FAST` reconnect does **not** call `DisposeSubscriber()` (so valid pending tracks survive FAST while obsolete ones are purged on REJOIN/MIGRATE/teardown).
    3. **Explicitly do NOT do in `T02` (deferred to 1.1):** Do not change `CallSession.LoadFromDto` participant removal semantics and do not build a new pre-participant signaling/pause buffer dictionary.
  - **Touchpoints:**
    - `Packages/StreamVideo/Runtime/Core/StatefulModels/StreamVideoCallParticipant.cs`
    - `Packages/StreamVideo/Runtime/Core/StatefulModels/Tracks/BaseStreamTrack.cs`
    - `Packages/StreamVideo/Runtime/Core/LowLevelClient/RtcSession.cs`
    - `Packages/StreamVideo/Tests/Editor/ParticipantIndicatorTests.cs`
    - `Packages/StreamVideo/Tests/Editor/PendingRemoteTrackBufferTests.cs`
    - `Packages/StreamVideo/Tests/Editor/LocalTrackPublishedEchoTests.cs`
    - `Packages/StreamVideo/Tests/Editor/RtcSessionReconnectRecoveryTests.cs`
  - **Dependencies:** None (verify interaction with `T01` subscription triggers when `OnSfuTrackPublished`/`Unpublished` runs).
  - **Caveats:**
    - Never apply remote publication reconciliation to `IsLocalParticipant` — `LocalTrackPublishedEchoTests` and local mute retries must stay green.
    - Do not flip `IStreamTrack.IsEnabled` to `true` when server unpauses a track that is publisher-disabled (`_publisherEnabled == false`).
    - When `_hasAuthoritativePublishedTracks == false` (e.g., unit tests creating a participant directly without SFU DTO), `SetTrack` preserves fallback initialization from `track.Enabled` so existing tests aren't broken.
    - Check whether any existing test expects `TrackIsEnabledChanged` even when `enabled` didn't change; verify and update intentionally if needed.
  - **Done when:**
    - FAST reconnect snapshot removing `Video` flips a retained remote `_videoTrack.IsEnabled` and `participant.IsVideoEnabled` to `false` and fires `EnabledChanged` + `TrackIsEnabledChanged`.
    - `TrackUnpublished` arriving before `OnSubscriberStreamAdded` results in `SetTrack` exposing a wrapper with `IsEnabled == false` inside `TrackAdded`.
    - Inside `TrackIsEnabledChanged` callbacks fired by `OnSfuTrackPublished`/`Unpublished`, `participant.PublishedTracks` already reflects the change.
    - `SetTrackPausedByServer(true/false)` fires `TrackIsEnabledChanged` whenever effective `IsEnabled` changes (and does not fire when publisher is already disabled).
    - `DisposeSubscriber()` purges `_pendingTracks`.
  - **How to test:**
    - Extend `ParticipantIndicatorTests.cs`, `PendingRemoteTrackBufferTests.cs`, and `RtcSessionReconnectRecoveryTests.cs` with deterministic EditMode tests for:
      1. FAST snapshot reconciliation (`PublishedTracks` drops `Video`, then restores `Video`) on a retained wrapper.
      2. `TrackUnpublished` before `SetTrack` → wrapper arrives with `IsEnabled == false` immediately in `TrackAdded` handler.
      3. `OnSfuTrackPublished`/`Unpublished` with and without `Participant` DTO → `PublishedTracks` is already updated inside `TrackIsEnabledChanged` / `TrackStateChanged`.
      4. `SetTrackPausedByServer(true)` and `(false)` while publisher-enabled vs. publisher-disabled → verify `EnabledChanged` and `TrackIsEnabledChanged` fire identically on effective transitions only.
      5. `DisposeSubscriber()` clears `_pendingTracks` so an old buffered stream cannot bind after subscriber replacement.
      6. Re-run `LocalTrackPublishedEchoTests.cs` and `StreamCallMuteTests.cs` to prove zero regression on local mute handling.

---

- [ ] **T03 — Enforce exclusive render target ownership, fix `RawImage` disposal cleanup, and lock in 1.0 camera-off display contract (H3 + H4)**
  - **Analysis (verified at `38b09049`):**
    - **Bug A (Multi-track target overwrite):** `StreamVideoTrack.SetRenderTarget` (`StreamVideoTrack.cs:29-65`) only stores `_targetImage` or `_targetUIToolkitImage` on `this` track. If track `A` is bound to `sharedImage` and track `B` is later bound to `sharedImage` while `A` is still alive, `A` is never revoked. On every SDK `Update()`, both `A` and `B` write to `sharedImage`; whichever updates last wins (wrong participant displayed in pinned-speaker, host-switch, or pooled-tile UIs).
    - **Bug B (Stale texture on retarget):** Moving track `A` from target `X` to target `Y` leaves `X` holding `A`'s texture (`Tests/Editor/StreamVideoTrackTests.cs:70-106` currently asserts `X` retains `firstTexture`). On `A`'s next inbound resize, `firstTexture` is destroyed, leaving `X` holding a destroyed Unity texture.
    - **Bug C (`OnDisposing` asymmetry — `RawImage` never cleared while live):** In `StreamVideoTrack.OnDisposing` (`StreamVideoTrack.cs:94-114`), UI Toolkit `Image` is cleared whenever `IsOwnedTexture(_targetUIToolkitImage.image)` is true, but uGUI `RawImage` is cleared **only** if `_targetImage.texture == null && !ReferenceEquals(_targetImage.texture, null)` (already destroyed). Because `StreamVideoTrack.Dispose()` normally runs *before* `UnityVideoRenderer`'s 0.1s delayed texture destruction, `RawImage.texture` is **not cleared**, the track forgets `_targetImage`, and 0.1s later the `RawImage` holds a destroyed texture.
    - **Contract gap D (Camera-off / server-pause display):** `StreamVideoTrack.Update()` (`:67-92`) never inspects `IsEnabled` or `IsPausedByServer`, so remote camera-off leaves a frozen frame unless the app hides the image (UI Toolkit `ParticipantTileView` does; uGUI `ParticipantView` does not). **Critical Unity caveat:** clearing `RawImage.texture = null` displays a **solid white quad** by default unless the `RawImage` is hidden, whereas UI Toolkit `Image.image = null` renders empty/transparent.
  - **Why needed before 1.0:**
    - `OnDisposing` failing to clear live `RawImage` textures is a direct bug from PR #318.
    - Exclusive target ownership is a small (~50-line) pure-C# fix that prevents wrong-participant rendering in reused views.
    - Retarget cleanup (`X` cleared when moving to `Y`) and camera-off/server-pause display behavior (`Q01`) are **observable 1.0 contracts** that would be breaking behavioral changes if altered in 1.1.
  - **What it solves:**
    - Last `SetRenderTarget` always wins deterministically; an old active or disposing track can never overwrite or clear a target now owned by another track.
    - Disposing or retargeting a track cleanly clears its SDK-owned texture on **both** `RawImage` and `UIElements.Image` (whether the texture is still live or already destroyed) without touching unrelated app-supplied fallback textures.
    - Clear, consistent, documented 1.0 behavior when a remote camera turns off or is paused by the SFU.
  - **What's the value:**
    - Customers building pinned-speaker views, livestream host switchers, spectator HUDs, or pooled participant grids can simply call `SetRenderTarget` without writing custom ownership tables or defensive texture-cleanup hacks.
  - **How to implement:**
    1. **Blocking prerequisite (`Q01`):** Confirm with release owner which 1.0 camera-off / server-pause policy to implement before coding step 4:
       - **Option 1 (Clear on `!IsEnabled`):** When `!IsEnabled` (camera unpublished or SFU paused), `StreamVideoTrack.Update()` stops assigning `_track.Texture` and clears its own SDK-assigned texture from the target (keeping unrelated app fallback textures intact). Document explicitly in `SetRenderTarget` XML docs that uGUI `RawImage` renders solid white when `texture == null`, so uGUI apps should hide the `RawImage` or show a placeholder when `!participant.IsVideoEnabled`; update uGUI `ParticipantView.cs` accordingly.
       - **Option 2 (Keep texture on camera-off; apps gate visibility via `IsVideoEnabled`):** `StreamVideoTrack` only clears on detach/handover/dispose, never on camera-off/pause; explicitly document that apps must hide the view on `!participant.IsVideoEnabled` (and update uGUI `ParticipantView.cs` to do so).
       *(Recommended if consistent direct-binding semantics are desired: Option 1 for publisher-off + agreed policy for server-pause, with uGUI `ParticipantView.cs` updated to toggle `_video.enabled = Participant.IsVideoEnabled && _video.texture != null`.)*
    2. **Internal target ownership registry (`StreamVideoTrack.cs` or internal helper):**
       - Use `ConditionalWeakTable<object, StreamVideoTrack>` (available in .NET Standard 2.1 and .NET 4.x in Unity 2021.3+; **use only `TryGetValue`, `Add`, `Remove`** — do NOT use `AddOrUpdate` which is absent in .NET 4.x). Because `ConditionalWeakTable` keys by reference identity (`RuntimeHelpers.GetHashCode` / `ReferenceEquals`), it never leaks destroyed UI objects and is immune to Unity's overloaded `== null`.
       - On `SetRenderTarget(target)`:
         - Preserve `ArgumentNullException` if `target == null`.
         - If `ReferenceEquals(currentTarget, target)` (idempotent rebind), return.
         - Detach `this` from its previous target (removing `this` from table and clearing that previous target only if it still holds `this`'s owned texture).
         - Check table for an existing `previousOwner` of `target`. If found and `!ReferenceEquals(previousOwner, this)`:
           - Revoke `previousOwner`'s target reference (`previousOwner.RevokeTargetOwnership(...)`) and remove from table.
           - If `this._track.Texture == null`, clear `previousOwner`'s owned texture from `target` (preserving any unrelated app-supplied fallback texture).
         - Register `target -> this` in table and set `_targetImage` / `_targetUIToolkitImage`.
    3. **Symmetric cleanup helper for both `RawImage` and `UIElements.Image`:**
       - Check `IsOwnedTexture(currentTexture)` using `ReferenceEquals` against `_track.Texture` or `_lastLiveTexture` (works for both live textures AND destroyed textures still referenced by `_lastLiveTexture`).
       - For `RawImage`: if `_targetImage != null` and `IsOwnedTexture(_targetImage.texture)` (or destroyed texture owned by this track), clear via `if (_targetImage.texture == null && !ReferenceEquals(_targetImage.texture, null)) { _targetImage.texture = Texture2D.blackTexture; } _targetImage.texture = null;`.
       - For `UIElements.Image`: keep existing `ClearUIToolkitImage` (`Texture2D.blackTexture` sentinel when destroyed, then `null`).
       - Use this exact same cleanup helper on both `OnDisposing()` and target detach/handover.
    4. Implement the chosen `Q01` policy in `StreamVideoTrack.Update()` and update `SetRenderTarget` XML docs (and uGUI `ParticipantView.cs` + synced `Assets/Samples` copy if applicable).
    5. Update `When_retarget_to_raw_image_expect_ui_toolkit_updates_stop` and `When_retarget_to_ui_toolkit_expect_raw_image_updates_stop` in `Tests/Editor/StreamVideoTrackTests.cs` to assert that the old target is cleared (not left holding `firstTexture`), per `D06`.
    6. **Explicitly do NOT do in `T03` (deferred to 1.1):** Do not add a public `ClearRenderTarget()` method unless explicitly requested, do not add any member to `IStreamTrack`, and do not couple to native frame sequence numbers for post-resume gating.
  - **Touchpoints:**
    - `Packages/StreamVideo/Runtime/Core/StatefulModels/Tracks/StreamVideoTrack.cs`
    - `Packages/StreamVideo/Samples~/VideoChat/Scripts/UI/ParticipantView.cs` (and matching `Assets/Samples/Stream Video & Audio Chat SDK/0.11.0/...` copy if updated)
    - `Packages/StreamVideo/Tests/Editor/StreamVideoTrackTests.cs`
    - `Packages/StreamVideo/CHANGELOG.md`
  - **Dependencies:** `Q01` decision for step 4 (ownership and `OnDisposing` fixes can proceed immediately).
  - **Caveats:**
    - Unity 2021.3 `.NET 4.x`: do **not** call `ConditionalWeakTable.AddOrUpdate` (only `TryGetValue`, `Remove`, `Add`).
    - Never destroy `Texture2D.blackTexture` and never leave it assigned after clearing.
    - All `RawImage` / `UIElements.Image` access must remain on the Unity main thread.
    - Preserve `PublicApiSurfaceTests` (no new public types/constructors/`IDisposable`).
  - **Done when:**
    - Binding track `B` to a `RawImage` or `UIElements.Image` owned by live track `A` atomically revokes `A`; subsequent `A.Update()` and `A.Dispose()` never overwrite or clear `B`'s target; if `B` has no first frame yet, `A`'s old frame is cleared.
    - Moving track `A` from target `X` to target `Y` clears `A`'s owned texture from `X` without touching unrelated app textures.
    - Disposing a track while its native texture is still **live** clears **both** `RawImage.texture` and `UIElements.Image.image` to true CLR `null` (`ReferenceEquals(tex, null) == true`).
    - Camera-off / server-pause behavior matches the approved `Q01` contract and is documented in XML docs and changelog.
  - **How to test:**
    - Extend `Packages/StreamVideo/Tests/Editor/StreamVideoTrackTests.cs` with deterministic EditMode tests for both `RawImage` and `UIElements.Image`:
      1. Active tracks `A` and `B` sharing one target: `A.SetRenderTarget(t); A.Update(); B.SetRenderTarget(t);` (both when `B` has no frame and when `B` has a frame), followed by `A.Update()` and `A.Dispose()` in both orders → `A` never overwrites or clears `B`.
      2. Retarget `A` from `X` to `Y` (same type and cross-type) → `X` is cleared to true `null`, `Y` receives updates; user-provided fallback texture on `X` is never cleared if `A` never assigned to `X`.
      3. `OnDisposing` with **live** texture (wrapper disposed before native track) AND with **already-destroyed** texture → both `RawImage` and `UIElements.Image` end up true CLR `null`.
      4. Same-target rebind is idempotent; repeated `Dispose()` is safe; destroyed target (`Object.DestroyImmediate(rawImage)`) does not throw.
      5. Camera-off and server-pause transitions match `Q01` contract (while resize of an enabled receiver still preserves the live frame).
      6. Re-run `PublicApiSurfaceTests`.

---

- [ ] **T04 — Integrate screen-share receiving & `ScreenShareAudioTrack` API onto `main` before 1.0 (H6 / PR #319 + #320)**
  - **Analysis (verified at `38b09049` vs. `HEAD` `70bb3e72`):**
    - On `origin/main` (`38b09049`), `README.md:137` advertises *"Receiving a screen share"*, yet:
      - `RtcSession.GetDesiredTracksDetails` (`RtcSession.cs:2462-2519`) never requests `SfuTrackType.ScreenShare` or `SfuTrackType.ScreenShareAudio` (even contains `//StreamTodo: ... missing screenshare support`).
      - `StreamVideoCallParticipant.GetTracks()` (`StreamVideoCallParticipant.cs:150-166`) omits `_screenShareAudioTrack`, and `IStreamVideoCallParticipant` has no `ScreenShareAudioTrack` property.
      - Both samples (`CallParticipantTile.cs:92-122` and `ParticipantView.cs:166-204`) switch only on `StreamVideoTrack` / `StreamAudioTrack`, binding screen-share video to the camera target and replacing the microphone `AudioSource` if screen-share audio arrives.
    - On `throwaway/stress-test-20261223-1131` (`70bb3e72`), **PR #319** (`126e6c2c` / `ba498e84`) and **PR #320** (`4fdc9ba2`) already fix all of these:
      - `GetDesiredTracksDetails` subscribes to `SfuTrackType.ScreenShare` and `SfuTrackType.ScreenShareAudio` independently of the 5-camera cap and `SetIncomingVideoEnabled`.
      - `IStreamVideoCallParticipant.ScreenShareAudioTrack` is added and `GetTracks()` yields `_screenShareAudioTrack`.
      - `IsScreenSharing` checks `IsPublishingTrack(TrackType.ScreenShare)` when `_screenShareTrack == null`.
      - Both UI Toolkit `CallParticipantTile.cs` and uGUI `ParticipantView.cs` discriminate `ScreenShareTrack` and `ScreenShareAudioTrack` from camera/mic tracks.
    - **Regression hazard spotted on `HEAD`:** `CallParticipantTile.cs` on `throwaway/stress-test-20261223-1131` still has `_lastRemoteVideoTexture` (from merging PR #318 before commit `93a1283b` removed it on `origin/main`).
  - **Why needed before 1.0:**
    - Adding `IStreamTrack ScreenShareAudioTrack { get; }` to the public interface `IStreamVideoCallParticipant` in **1.1** would be a **breaking source change** for any 1.0 consumer implementing or mocking `IStreamVideoCallParticipant`.
    - Shipping 1.0 with `README.md` advertising *"Receiving a screen share"* while `GetDesiredTracksDetails` never subscribes to screen share ships a broken advertised feature.
  - **What it solves:**
    - Makes advertised screen-share receiving (video + audio) actually work on `main`.
    - Locks in the `IStreamVideoCallParticipant` public interface before 1.0.
    - Prevents camera and screen-share tracks from colliding on the same UI target or audio sink in both packaged samples.
  - **What's the value:**
    - Customers get working screen-share reception on day 1 of 1.0, accurate sample code to copy, and guaranteed interface stability from 1.0 to 1.1.
  - **How to implement:**
    1. Merge PR #319 and PR #320 onto `main` cleanly (or if screen-share *publishing* from PR #319 is not ready for 1.0, split out and land the receiving + `ScreenShareAudioTrack` + sample-discrimination slice for 1.0; alternatively, if the team chooses to cut screen-share receiving from 1.0 entirely, remove *"Receiving a screen share"* from `README.md` — confirm scope with release owner).
    2. When merging PR #320's `CallParticipantTile.cs` onto `main`, **ensure `_lastRemoteVideoTexture` stays deleted** (preserving `93a1283b` from `origin/main`).
    3. Verify `Packages/StreamVideo/Samples~/` and `Assets/Samples/Stream Video & Audio Chat SDK/0.11.0/` stay completely identical for both samples.
    4. Verify `T01` (auto camera subscription budget) does **not** gate `SfuTrackType.ScreenShare` or `SfuTrackType.ScreenShareAudio` behind the 5-camera cap or `SetIncomingVideoEnabled`.
    5. Verify `T02` (state reconciliation in `ApplySfuParticipant` & `SetTrack`) handles `TrackType.ScreenShare` and `TrackType.ScreenShareAudio` consistently alongside `Video` and `Audio`.
    6. **Explicitly do NOT do in `T04` (deferred to 1.1):** Do not rewrite `CallParticipantTile`'s hidden `RawImage` holder or refactor `_processedTracks` unless trivial and already part of PR #320.
  - **Touchpoints:**
    - `Packages/StreamVideo/Runtime/Core/StatefulModels/IStreamVideoCallParticipant.cs`
    - `Packages/StreamVideo/Runtime/Core/StatefulModels/StreamVideoCallParticipant.cs`
    - `Packages/StreamVideo/Runtime/Core/LowLevelClient/RtcSession.cs` (`GetDesiredTracksDetails`)
    - `Packages/StreamVideo/Samples~/VideoChatUIToolkit/Scripts/Views/CallParticipantTile.cs` (+ synced `Assets/Samples` copy)
    - `Packages/StreamVideo/Samples~/VideoChat/Scripts/UI/ParticipantView.cs` (+ synced `Assets/Samples` copy)
    - `README.md` (verify supported features list accurately reflects shipped scope)
    - `Packages/StreamVideo/Tests/Editor/ScreenShareTests.cs`, `PublicApiSurfaceTests.cs`
  - **Dependencies:** Coordinates with `T01` (screen-share subscription independence) and `T02` (state sync across all 4 `TrackType`s).
  - **Caveats:**
    - Do not accidentally re-add `_lastRemoteVideoTexture` to `CallParticipantTile.cs`.
    - Do not overwrite microphone `AudioSource` when `ScreenShareAudioTrack` arrives.
    - Keep camera-off (`!IsVideoEnabled`) independent of screen-share visibility (`IsScreenSharing`).
    - Ensure PR #319/#320 changes compile on Unity 2021.3 (`c5ec31d6` already fixed 2021.3/2022.3 EditMode tests — retain that commit).
  - **Done when:**
    - `main` includes `IStreamVideoCallParticipant.ScreenShareAudioTrack`, `GetTracks()` yields all 4 track types, `GetDesiredTracksDetails` requests `ScreenShare` and `ScreenShareAudio` when published, and both samples route camera vs. screen share separately with no `_lastRemoteVideoTexture` cache.
    - `ScreenShareTests.cs` and `PublicApiSurfaceTests.cs` pass on all 7 CI Unity versions.
    - Live receiving test confirms a Unity client receives a screen share published by a browser (or supported publisher) while the publisher's camera is on and while it is off.
  - **How to test:**
    - Run `ScreenShareTests.cs` and `PublicApiSurfaceTests.cs` in EditMode across the CI matrix (2021.3 through 6000.2).
    - Add/verify an EditMode test asserting `GetDesiredTracksDetails` still requests `ScreenShare` and `ScreenShareAudio` in a >5-participant call even when the presenter is outside the 5-camera auto-cap or has `SetIncomingVideoEnabled(false)`.
    - Manual live test: browser publishes camera + screen share (and screen share with camera off) → Unity client displays both separately without overwriting camera or microphone audio.

---

- [ ] **T05 — Rebuild and vendor Windows `x86_64/webrtc.dll` (UNI-369 parity) and run 1.0 cross-platform release verification (H2 Windows + G2)**
  - **Analysis (verified at `38b09049`):**
    - `README.md:50` and `Packages/StreamVideo/package.json` advertise **Windows x64** as a supported 1.0 IL2CPP player.
    - `git log 38b09049 -- .../Plugins/x86_64/webrtc.dll` shows Windows `webrtc.dll` was last rebuilt at `4fb2ea0e` (UNI-357, 2026-12-18).
    - Commit `1121e84b` (PR #318 / UNI-369, 2026-12-22) vendored updated `VideoStreamTrack.cs` plus rebuilt Android (`libwebrtc.aar`), iOS (`webrtc.framework/webrtc`), and macOS (`libwebrtc.dylib`), **but did not rebuild Windows `x86_64/webrtc.dll`**.
    - Consequently, Windows x64 is currently running C# code that assumes UNI-369's native receive-resize behavior against an older native DLL that lacks it.
    - Additionally, PR #318 noted that live PlayMode resize verification and iOS 17+ multi-participant checks were still pending.
  - **Why needed before 1.0:**
    - Shipping 1.0 with an advertised platform (`Windows x64`) running an out-of-sync native DLL against updated vendored C# risks stretched/corrupted/blank frames or crashes on inbound simulcast resize on Windows.
    - Real-device verification of live resize, >5-participant/livestream calls (`T01`), reconnect state sync (`T02`), target handover (`T03`), and screen-share receive (`T04`) is the final confidence gate before tagging 1.0.0.
  - **What it solves:**
    - Restores exact C#/native parity across all four advertised 1.0 platforms (Android ARM64, iOS 17+ ARM64, Windows x64, macOS Apple Silicon).
    - Produces an honest, recorded verification report covering actual tested Editor versions, platforms, graphics APIs, and binary provenance before tagging 1.0.0.
  - **What's the value:**
    - Prevents day-one Windows regressions and eliminates unverified assumptions from PR #318 while avoiding an unnecessary pre-1.0 native rewrite (H2's GPU handshake stays cleanly in 1.1 unless this verification proves actual blanking on device).
  - **How to implement:**
    1. Locate the exact `GetStream/com.unity.webrtc` fork commit used to build the Android/iOS/macOS plugins in `1121e84b` (or the latest merged fork `main` if `T04` / PR #319 also vendors a newer fork commit — verify whether PR #319's external RGBA video source fork commit `8d55372d` is shipping in 1.0 so all 4 platforms come from **one identical fork commit**).
    2. Build Windows x64 `webrtc.dll` from that exact fork commit using the fork's Windows build workflow/toolchain.
    3. Copy the rebuilt binary to `Packages/StreamVideo/Runtime/Libs/io.stream.unity.webrtc/Runtime/Plugins/x86_64/webrtc.dll`, **preserving** `webrtc.dll.meta` (`guid: 8ee8d88b4b3820040839caf216f03f46`, Editor x86_64 + Standalone Win64) and leaving `package.json`, README, license, changelog, and third-party notices untouched (per `AGENTS.md`).
    4. Record the WebRTC fork commit hash and SHA-256 checksums of all 4 shipped native artifacts in `Packages/StreamVideo/CHANGELOG.md` / release notes.
    5. Execute the targeted 1.0 verification plan (Section 9) across the final packaged SDK after `T01`–`T04` are merged.
    6. **Decision trigger:** Only if live device resize testing during this gate reproduces actual blanking/corruption under `PendingUploadsBeforePublish = 2`, open a follow-up blocker for H2's native upload handshake; otherwise keep H2's native refactor in 1.1.
  - **Touchpoints:**
    - `GetStream/com.unity.webrtc` (Windows x64 build from matching merged fork commit)
    - `Packages/StreamVideo/Runtime/Libs/io.stream.unity.webrtc/Runtime/Plugins/x86_64/webrtc.dll`
    - `Packages/StreamVideo/CHANGELOG.md`
    - `Packages/StreamVideo/Tests/Runtime/StreamVideoTrackTests.cs`
  - **Dependencies:** Must run **after** `T01`–`T04` are finalized (especially confirm whether PR #319's WebRTC fork commit is part of 1.0 so Windows `webrtc.dll` matches the exact same fork commit as Android/iOS/macOS!).
  - **Caveats:**
    - Never patch vendored C# or binaries in `stream-video-unity` without matching merged fork commits (`AGENTS.md`).
    - Verify `webrtc.dll` loads cleanly in **both** Unity `2021.3` (oldest floor) and `Unity 6000.x` on Windows x64 (Editor + IL2CPP standalone build, D3D11).
    - Do not count `Assert.Ignore` in `Tests/Runtime/StreamVideoTrackTests.cs:206` (when no inbound resolution change occurred) as a passing resize test — force an actual resolution switch (e.g., 3+ participants or requested resolution drop/raise that actually changes texture dimensions).
    - Linux player, WebGL, UWP, Mono player, iOS simulator, and Intel Mac remain explicitly out of scope.
  - **Done when:**
    - All 4 supported native binaries (Android `.aar`, iOS `webrtc.framework`, macOS `libwebrtc.dylib`, Windows `x86_64/webrtc.dll`) are built from the same merged `GetStream/com.unity.webrtc` commit and verified.
    - All 7 CI Unity version matrix legs pass (`2021.3.36f1` through `6000.2.12f1`).
    - Clean consumer Unity project import + build passes on Unity `2021.3` and Unity `6000.x`.
    - Live call verification passes for: (a) 1-to-1 + 3-participant inbound resolution resize, (b) 6+ participant / 1-host+5-viewer livestream (`T01`), (c) FAST reconnect mute/camera-off sync (`T02`), (d) reused render-target switch & dispose (`T03`), and (e) screen-share receive (`T04`).
  - **How to test:**
    - Windows x64: Open clean consumer project in Unity `2021.3` and `6000.x`, confirm `webrtc.dll` loads with zero `DllNotFoundException`/ABI errors, build Windows x64 IL2CPP player, run live call with forced resolution change (e.g., 720p ↔ 320x240) and verify continuous video without stretch/blanking/crash.
    - Android ARM64 (physical device), iOS 17+ ARM64 (physical device), macOS Apple Silicon (Editor + IL2CPP standalone): run live 3+ participant resize, 6+ participant / livestream viewer join, reconnect mute/camera toggle, and screen-share receive checks.
    - Record actual pass/fail/unverified status per platform & Unity Editor patch in the release run report.

---

## 9. Verification plan and acceptance matrix

### Automated tests

- **EditMode deterministic suites (CI on all 7 Unity versions):**
  - `T01`: `PublishGatedVideoSubscriptionTests.cs`, `TrackSubscriptionRequestRaceTests.cs`, plus new pure selector unit tests.
  - `T02`: `ParticipantIndicatorTests.cs`, `PendingRemoteTrackBufferTests.cs`, `LocalTrackPublishedEchoTests.cs`, `StreamCallMuteTests.cs`, `RtcSessionReconnectRecoveryTests.cs`.
  - `T03`: `StreamVideoTrackTests.cs` (Editor — ownership transfer, retarget clear, live & destroyed `RawImage`/`UIElements.Image` disposal, `Q01` camera-off/pause policy).
  - `T04`: `ScreenShareTests.cs`, `PublicApiSurfaceTests.cs`.
- **PlayMode / live media suites:**
  - `Packages/StreamVideo/Tests/Runtime/StreamVideoTrackTests.cs` (ensure resize actually occurs — do not accept `Assert.Ignore` as pass).
  - Existing `CallsTests.cs`, `ConnectionTests.cs`, `CallAudioTests.cs`, `LivestreamTests.cs` (if PR #322 is also in 1.0).

### Manual integration / package-install checks

1. Create a **clean consumer Unity project** (not this repo) referencing `Packages/StreamVideo` via UPM git URL / local tarball.
2. Import and compile with both default `Assembly-CSharp` and a custom consumer `.asmdef` referencing `StreamVideo.Core`.
3. Verify zero missing references, zero duplicate assembly warnings, and clean IL2CPP builds at both the **2021.3** floor and **Unity 6000.x**.

### Unity Editor version coverage

| Editor test point | Exact Unity Editor patch version | SDK artifact / native fork revision | Scope and acceptance | Evidence / status |
| --- | --- | --- | --- | --- |
| Oldest supported Editor (**mandatory release baseline**) | `2021.3.36f1` (Gradle 6 / `STANDARD_2_x`) and `2021.3.45f2` (Gradle 7 / `NET_4_x`) | Final 1.0 RC package + rebuilt Windows `webrtc.dll` | CI EditMode/Runtime compile & Android IL2CPP build; clean consumer project import; Windows `webrtc.dll` load check | Planned (in CI for Android; Windows check required in `T05`) |
| Representative middle Editor/LTS | `2022.3.62f2` (`NET_4_x`) and `2023.2.20f1` (`STANDARD_2_x`) | Final 1.0 RC package | CI compile, EditMode tests, Android IL2CPP build | Planned (in CI) |
| Newest **explicitly documented** supported Editor | `6000.2.12f1` (`NET_4_x`) (plus `6000.0.63f1`, `6000.1.17f1` in CI; note `6000.6` is only noted as opening the project in README) | Final 1.0 RC package + rebuilt Windows `webrtc.dll` | CI compile, EditMode tests, Android IL2CPP build; clean consumer import & player builds | Planned |
| WebRTC ↔ Video parity check (`T05`) | `2021.3.45f2` (floor) and `6000.2.12f1` (newest CI) | Single merged `GetStream/com.unity.webrtc` commit across Android, iOS, macOS, Windows | Native binaries load in Editor & IL2CPP players; live inbound resize succeeds with no crash/stretch/blanking | Planned (Windows currently **stale** at `4fb2ea0e` / UNI-357) |

### Platform & consumer scenario matrix

| Target / consumer scenario | Relevant SDK and version | Expected result | How to verify | Evidence/status |
| --- | --- | --- | --- | --- |
| Android ARM64 physical device (IL2CPP) | `io.getstream.video` 1.0 RC | Live 3-party resize, >5-user/livestream auto-sub, FAST reconnect sync, screen-share receive | Physical device player build + live call | Not run |
| iOS 17+ ARM64 physical device (IL2CPP, Metal) | `io.getstream.video` 1.0 RC | Live 3-party resize, >5-user/livestream auto-sub, FAST reconnect sync, screen-share receive | Physical device Xcode/IL2CPP build + live call | Not run |
| Windows x64 (Editor + IL2CPP standalone, D3D11) | `io.getstream.video` 1.0 RC + rebuilt `webrtc.dll` | `webrtc.dll` loads cleanly in 2021.3 & 6000.x; live inbound resize succeeds without stretch/blank/crash | Windows build host + live call | Not run (blocked on `T05` DLL rebuild) |
| macOS 12+ Apple Silicon (Editor + IL2CPP, Metal) | `io.getstream.video` 1.0 RC | Live resize, reused render target switch, screen-share receive | Apple Silicon Editor & standalone IL2CPP | Not run |
| Clean consumer project + custom `.asmdef` | `io.getstream.video` 1.0 RC | Clean import, zero public API leakage, builds without modifying customer settings | Fresh Unity `2021.3` & `6000.x` project | Not run |

**Out-of-matrix exclusions:** Linux player, WebGL, UWP, Mono player, iOS simulator, Intel Mac (explicitly unsupported in `README.md:53`).

**Release gate:**
1. `Q01` decided and documented.
2. `T01`–`T05` checked off with all new and existing deterministic EditMode tests green across all 7 CI Unity versions (`2021.3.36f1`–`6000.2.12f1`).
3. Rebuilt Windows `x86_64/webrtc.dll` vendored from the exact same merged `GetStream/com.unity.webrtc` commit as Android, iOS, and macOS, and verified in Windows x64 Editor + IL2CPP player.
4. Live multi-participant resize, >5-participant/livestream join, reconnect mute/camera-off, and screen-share receive verified on supported physical targets (any unrun cell must be explicitly signed off as accepted risk by release owners, never marked passed).

---

## 10. Risks, edge cases, and mitigations

| Risk / edge case | Trigger and impact | Mitigation / owner task |
| --- | --- | --- |
| uGUI `RawImage.texture = null` shows a solid white rectangle | If `T03` clears `RawImage.texture` on camera-off/server-pause and a uGUI app does not hide the `RawImage` when `!IsVideoEnabled` | Resolve `Q01` explicitly; document uGUI behavior in `SetRenderTarget` XML docs; update uGUI `ParticipantView.cs` to hide `_video` when `!IsVideoEnabled` (`T03`). |
| Fork commit drift between PR #318 and PR #319 | `throwaway/stress-test-20261223-1131` has a newer WebRTC fork commit (`8d55372d`, external RGBA video source) than `origin/main` (`1121e84b`, UNI-369). Building Windows DLL from the wrong commit creates ABI/feature mismatch | Confirm exact 1.0 fork commit before building Windows `webrtc.dll` so all 4 platforms match one commit (`T04`, `T05`). |
| Reintroducing deleted `_lastRemoteVideoTexture` cache | Merging `CallParticipantTile.cs` from `throwaway/stress-test-20261223-1131` would resurrect the cache deleted in `93a1283b` | Explicitly check `git diff` of `CallParticipantTile.cs` during `T04` merge; do not mask SDK texture behavior in sample code (`T04`). |
| `.NET 4.x` compile break in Unity 2021.3 | Calling `ConditionalWeakTable.AddOrUpdate` or C# 10+ syntax fails on `2021.3.45f2` `NET_4_x` CI leg | Restrict to C# 9 and `ConditionalWeakTable.TryGetValue`/`Add`/`Remove`; rely on 7-leg CI matrix (`T01`–`T03`). |
| Live resize blanking under `PendingUploadsBeforePublish = 2` | Only theoretical from code inspection so far; could still occur on a slow GPU/low-FPS device | Test live resize on physical iOS/Android/macOS/Windows in `T05`; keep full native upload-completion handshake in 1.1 unless live testing actually reproduces blanking (`T05`). |
| FAST reconnect clearing valid pending tracks | Calling `_pendingTracks.Clear()` on FAST reconnect would drop buffered streams for the reused subscriber | Clear `_pendingTracks` strictly inside `DisposeSubscriber()`, which is not invoked during FAST peer reuse (`T02`). |

---

## 11. Open questions, assumptions, and blockers

| ID | State | Question / assumption | Consequence / how to resolve |
| --- | --- | --- | --- |
| Q01 | **Blocking (`T03` step 4)** | What is the intended 1.0 display contract for `StreamVideoTrack` when a remote publisher turns off their camera (`!_publisherEnabled`) or the SFU pauses video (`IsPausedByServer`)? **Option A:** Clear SDK-owned texture to `null` (update uGUI `ParticipantView` to hide `_video` on `!IsVideoEnabled` and document the `RawImage` white-quad behavior). **Option B:** Leave texture untouched and document that apps must gate visibility on `IsVideoEnabled` / `IsPausedByServer` (still fix `OnDisposing` and target ownership). *(Can also choose clear on camera-off + hold on server-pause.)* | Changing this after 1.0 is an observable visual breaking change. Release owner decides before `T03` merges; `T03` target-ownership and `OnDisposing` work can proceed immediately. |
| Q02 | **Non-blocking / Confirm before `T04` & `T05`** | Is full PR #319 (including mobile screen-share *publishing* and its WebRTC fork commit `8d55372d`) shipping in 1.0, or only the screen-share *receiving* + `ScreenShareAudioTrack` slice on top of UNI-369 (`1121e84b`)? | Determines which merged `GetStream/com.unity.webrtc` commit Windows `x86_64/webrtc.dll` must be built from in `T05` and whether `README.md` lists sending screen share. |
| Q03 | **Assumed (`T01`, `D02`)** | Explicit `SetIncomingVideoEnabled(true)` is assumed to be an override that does **not** consume one of the 5 automatic slots (so a customer pinning a 6th speaker gets 5 automatic + 1 explicit). | Confirm if the team prefers explicit `true` to count toward the 5-slot cap instead; either choice is a 2-line change in the `T01` selector before 1.0. |

---

## 12. References and handoff notes

**Material from the original review:**
- Source audit document: `Stream_Unity_1.0_Implementation_Handoff.md` (reviewed baseline `38b09049411c6cf08076b1b32435b8b4208cd001`, covering `H1`–`H6`, `G1`, `G2`).
- Triage outcome preserved in this spec: all factual code claims at `38b09049` were confirmed true; scope was intentionally narrowed to the 5 critical/contract-setting 1.0 tasks (`T01`–`T05`), deferring non-breaking internal/additive work to 1.1.

**Source references (commit `38b09049411c6cf08076b1b32435b8b4208cd001` unless noted):**
- `Packages/StreamVideo/Runtime/Core/LowLevelClient/RtcSession.cs` (`:78`, `:980-997`, `:1514-1554`, `:2302-2308`, `:2462-2530`, `:2673-2684`, `:2854-2975`, `:3811-3830`, `:4164-4245`, `:4282-4354`, `:4405-4422`)
- `Packages/StreamVideo/Runtime/Core/Models/CallSession.cs` (`:114-160`)
- `Packages/StreamVideo/Runtime/Core/StatefulModels/StreamCall.cs` (`:1062-1095`)
- `Packages/StreamVideo/Runtime/Core/StatefulModels/IStreamVideoCallParticipant.cs` (`:14-118`)
- `Packages/StreamVideo/Runtime/Core/StatefulModels/StreamVideoCallParticipant.cs` (`:35-69`, `:150-166`, `:243-260`, `:278-397`)
- `Packages/StreamVideo/Runtime/Core/StatefulModels/Tracks/IStreamTrack.cs` (`:6-25`)
- `Packages/StreamVideo/Runtime/Core/StatefulModels/Tracks/BaseStreamTrack.cs` (`:19-94`)
- `Packages/StreamVideo/Runtime/Core/StatefulModels/Tracks/StreamVideoTrack.cs` (`:16-153`)
- `Packages/StreamVideo/Runtime/Libs/io.stream.unity.webrtc/Runtime/Scripts/VideoStreamTrack.cs` (`:448-640`)
- `Packages/StreamVideo/Runtime/Libs/io.stream.unity.webrtc/Runtime/Plugins/x86_64/webrtc.dll` (last updated `4fb2ea0e`; `.meta` GUID `8ee8d88b4b3820040839caf216f03f46`)
- `Packages/StreamVideo/Samples~/VideoChatUIToolkit/Scripts/Views/CallParticipantTile.cs` (note `93a1283b` removed `_lastRemoteVideoTexture` on `origin/main`)
- `Packages/StreamVideo/Samples~/VideoChat/Scripts/UI/ParticipantView.cs`
- `Packages/StreamVideo/package.json`, `README.md`, `.github/workflows/main.ci.cd.workflow.yml`
- In-flight PRs inspected on `throwaway/stress-test-20261223-1131` (`70bb3e72`): PR #319 (`126e6c2c`, `c5ec31d6`, `ba498e84`), PR #320 (`4fdc9ba2`).

**Progress notes:**
- `2026-12-24`: Initial spec created from validated audit of `origin/main` (`38b09049`) and in-flight branch (`70bb3e72`). No runtime code modified. Ready for Linear task creation and implementation once `Q01` (and `Q02` for `T04`/`T05`) are confirmed.
