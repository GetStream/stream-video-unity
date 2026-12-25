# Add audio output route controls to the Video Chat UI Toolkit sample

> **Status:** Ready for implementation
> **Created/updated:** 2026-12-25
> **Repository / scope:** Stream Video for Unity (`Assets/Samples/Stream Video & Audio Chat SDK/0.11.0/Video Chat UI Toolkit Example` and `Packages/StreamVideo/Samples~/VideoChatUIToolkit`). Runtime SDK (`Packages/StreamVideo/Runtime`) is out of scope — it is already implemented in PR [#321](https://github.com/GetStream/stream-video-unity/pull/321) (`feature/UNI-372-speaker-earpiece-headset-output`). Chat SDK and the vendored WebRTC fork are out of scope.
> **Source snapshot:** Inspected 2026-12-25. PR #321 (`feature/UNI-372-speaker-earpiece-headset-output`) inspected via git; current working tree is `throwaway/stress-test-20261223-1131` (note: PR #321 must be merged into `main` or branched from `feature/UNI-372-speaker-earpiece-headset-output` so `IStreamAudioDeviceManager` output-route members exist). Package `io.getstream.video` (`Packages/StreamVideo/package.json`) reports `"version": "0.11.0"` and `"unity": "2021.3"`. Linear: [UNI-383](https://linear.app/stream/issue/UNI-383/add-a-sample-speaker-route-control) (sample control for [UNI-372](https://linear.app/stream/issue/UNI-372/let-the-app-choose-speaker-earpiece-or-headset-output)).
> **Deliverable:** The UI Toolkit sample (`VideoChatUIToolkit`) provides an in-call audio output route control (button + floating route picker menu) backed by `IStreamAudioDeviceManager.AvailableOutputRoutes`, `SelectedOutputRoute`, `SelectedOutputRouteChanged`, and `SelectOutputRoute(AudioOutputRoute)` so QA and integrators can test Speaker, Earpiece, and Headset routing on iOS and Android devices.
> **Intended reader:** A developer or AI agent who has **not** read the original discussion.

> **Handoff rule:** This spec is the authoritative record of the agreed scope, background, decisions, and completion criteria. Read it completely before editing code. Do not assume undocumented context. Record material changes to the plan and the reasons in the decision log. Check off a task only when its acceptance and verification conditions pass.

## 1. Outcome and definition of done

**Goal:** Add an intuitive, platform-aware audio output route selector to `CallScreen` in the Video Chat UI Toolkit sample, styled consistently with the sample's existing circular call-bar controls and floating pill menus (`effects-menu`), and aligned with Stream's Android and Swift reference SDK UX.

**User/customer impact:** Integrators inspecting the UI Toolkit sample see a clean reference implementation of `IStreamAudioDeviceManager` output routing (`Speaker`, `Earpiece`, `Headset`). QA can join a call without touching the control (verifying default Speaker behavior) and can explicitly switch between Speaker, Earpiece, and attached Headset during a call, observe headset availability/disconnect fallback in real time, and verify route persistence across background/foreground and iOS interruptions.

**Definition of done:**

- `CallScreen.uxml`, `CallScreen.uss`, `Common.uss`, and `CallScreen.cs` include an audio route button in `.call__bar--bottom` and a floating route picker menu (`audio-route-menu`) above the bottom bar.
- The button icon reflects `IStreamAudioDeviceManager.SelectedOutputRoute` (`Speaker`, `Earpiece`, `Headset`).
- The menu lists `Speaker`, `Earpiece`, and `Headset` options, highlights the active route, and disables routes not present in `AvailableOutputRoutes` (e.g., `Headset` when no wired/USB/Bluetooth accessory is connected; `Earpiece` and `Headset` on Editor/Desktop/iPad).
- Joining a call without clicking the control never calls `SelectOutputRoute`, preserving PR #321's default-Speaker / OS-headset-friendly behavior.
- Selecting a route calls `IStreamAudioDeviceManager.SelectOutputRoute(route)` and updates the UI; `SelectedOutputRouteChanged` (e.g., headset disconnect fallback to `Speaker`) updates the UI immediately.
- Both `Assets/Samples/Stream Video & Audio Chat SDK/0.11.0/Video Chat UI Toolkit Example` and `Packages/StreamVideo/Samples~/VideoChatUIToolkit` are updated in sync, including `.meta` files for any new icon PNGs.
- Sample assembly compiles on Unity 2021.3+ (oldest supported Editor) and latest CI/documented Editors.

## 2. Problem statement and full background

### Current behavior / problem

PR #321 (`UNI-372`) added public output-route APIs to `IStreamAudioDeviceManager` (`AvailableOutputRoutes`, `SelectedOutputRoute`, `SelectedOutputRouteChanged`, `SelectOutputRoute(AudioOutputRoute)`), but intentionally left sample UI out of scope (`UNI-383`). As a result:

- `Video Chat UI Toolkit Example` (`CallScreen.uxml` / `CallScreen.cs`) only has `effects-button`, `mic-button`, `camera-button`, `share-button`, and `leave-button`.
- There is no UI in the sample to inspect `AvailableOutputRoutes` or call `SelectOutputRoute` on iOS/Android devices, leaving PR #321's device routing test plan unverified in the sample app.

### Expected behavior

- In `CallScreen`, an audio output route button sits in the bottom control bar alongside the mic/camera/effects controls.
- Tapping the button toggles a floating pill menu above the bottom bar (matching `effects-menu`) with 3 route choices: **Speaker**, **Earpiece**, and **Headset**.
- Unavailable routes (per `AvailableOutputRoutes`) are visibly disabled (`.btn-circle:disabled` opacity `0.45`, non-clickable) rather than silently hidden, so QA can immediately verify whether the OS/SDK detected an attached headset or device earpiece.
- Tapping an available route calls `Client.AudioDeviceManager.SelectOutputRoute(route)` and closes the menu (or keeps the highlight updated).
- If a headset is disconnected while `Headset` is selected, PR #321 falls back to `Speaker` and raises `SelectedOutputRouteChanged`; the UI reflects the fallback without requiring user interaction.

### How we arrived at this plan

We inspected both reference SDKs in the workspace alongside the existing UI Toolkit sample:

1. **Swift SDK (`stream-video-swift`):**
   - `CallControlsView.swift:162-206`, `StatelessSpeakerIconView.swift:10-63`, and `StatelessAudioOutputIconView.swift:10-63` use round icon-only toggle buttons (`CallIconView` with `images.speakerOn` / `images.speakerOff`, `.primary` when active vs `.transparent` when off). SwiftUI's `CallControlsView` does not include a 3-way route picker or `AVRoutePickerView`.
2. **Android SDK (`stream-video-android`):**
   - Compose SDK (`ToggleSpeakerphoneAction.kt:38-66`) and XML (`CallControlsViewBinding.kt:66-76`) provide a single-tap binary speaker toggle (`Icons.AutoMirrored.Filled.VolumeUp` / `Icons.Default.VolumeOff`).
   - The Android `demo-app` (`CallScreen.kt:668-719`, `SettingsMenu.kt:253-267`, `DynamicMenu.kt:238-260`) additionally provides a **popup menu** listing every `StreamAudioDevice` (`Speakerphone`, `Earpiece`, `Wired Headset`, `Bluetooth`) with distinct per-device icons (`SpeakerPhone`, `Headphones`, `HeadsetMic`, `BluetoothAudio`), text labels, and a highlighted selected state (`brandPrimary` tint).
3. **Unity UI Toolkit Sample (`Video Chat UI Toolkit Example`):**
   - `CallScreen.uxml` already uses a floating pill menu (`effects-menu` toggled by `effects-button`) positioned above `.call__bar--bottom` via `PlaceEffectsMenu()` in `CallScreen.cs:568-583` so it overlays `.call__stage` without shrinking video tiles and clears `.meeting-live`.
   - Because Unity's `IStreamAudioDeviceManager` exposes **three** explicit `AudioOutputRoute` values (`Speaker`, `Earpiece`, `Headset`), a binary speaker toggle (like Swift/Android's default bar button) cannot directly select `Headset` vs `Earpiece` vs `Speaker` or let QA force `Speaker` while a headset is attached. Combining a **status-reflecting round bar button** (like Swift/Android) with a **floating pill menu** (like Android `demo-app`'s `SettingsMenu` and Unity's own `effects-menu`) fits the existing UI Toolkit design language and covers all 3 routes cleanly.

### Why this matters for downstream Unity customers

Customers copying the UI Toolkit sample get a drop-in, cross-platform pattern for audio output routing that:
- Works without `#if UNITY_IOS || UNITY_ANDROID` in UI code (desktop/Editor naturally disables `Earpiece` and `Headset` via `AvailableOutputRoutes`).
- Handles `InvalidOperationException` avoidance by disabling `Headset` when unavailable.
- Demonstrates `SelectedOutputRouteChanged` subscription and `AvailableOutputRoutes` snapshot refreshing.

## 3. Scope and non-goals

**In scope**

- Add `audio-route-button` to `.call__bar--bottom` in `CallScreen.uxml` and a floating `audio-route-menu` pill containing `route-speaker`, `route-earpiece`, and `route-headset` buttons.
- Add Material Icons PNGs (white, tinted via USS `-unity-background-image-tint-color`, matching `UI/Icons/MaterialIcons-LICENSE.txt`) for speaker, earpiece, and headset, plus their `.meta` files.
- Bind `CallScreen.cs` to `IStreamAudioDeviceManager.AvailableOutputRoutes`, `SelectedOutputRoute`, `SelectedOutputRouteChanged`, and `SelectOutputRoute`.
- Keep `effects-menu` and `audio-route-menu` mutually exclusive (opening one closes the other) and share menu-lifting logic above `.meeting-live`.
- Sync changes between `Assets/Samples/Stream Video & Audio Chat SDK/0.11.0/Video Chat UI Toolkit Example` and `Packages/StreamVideo/Samples~/VideoChatUIToolkit`.

**Out of scope**

- Modifying `Packages/StreamVideo/Runtime` audio routing (already handled by PR #321).
- Adding audio output route controls to `LobbyScreen` or `Samples~/VideoChat` (the legacy uGUI sample).
- Adding OS-level `AVRoutePickerView` (AirPlay sheet) or Android Bluetooth permission prompts.
- Adding a separate "mute remote audio output" button (`audioOutputOn` in Swift) — this spec is strictly for `AudioOutputRoute` selection.

**Must preserve**

- Do **not** call `SelectOutputRoute` automatically on join, start, or `DeviceSelector` initialization. Default behavior (untouched `SelectedOutputRoute == Speaker` without forcing loudspeaker over an attached headset) must remain testable by simply not tapping the route menu.
- Existing `mic-button`, `camera-button`, `share-button`, `effects-button`, `leave-button`, and `flip-camera-button` behavior and layout in portrait and landscape.
- **Unity Editor support floor and documented range:** Unity `2021.3` (`Packages/StreamVideo/package.json`) through `2022.3`, `2023.2`, `6000.0`, `6000.1`, `6000.2` (`README.md`).

## 4. Decisions, rationale, and alternatives

| ID | Decision (confirmed/provisional) | Why / evidence | Alternatives rejected and why |
| --- | --- | --- | --- |
| D01 | Confirmed: Use a round icon button (`audio-route-button`) in `.call__bar--bottom` that opens a floating pill menu (`audio-route-menu`) above the bottom bar, matching `effects-button` / `effects-menu`. | Unity exposes 3 routes (`Speaker`, `Earpiece`, `Headset`). A floating pill menu matches existing `CallScreen.uxml` / `CallScreen.uss` patterns and Android `demo-app`'s device picker, without crowding the bottom bar or shrinking the video stage. | A single binary speaker toggle (like Swift `SpeakerIconView` or Android `ToggleSpeakerphoneAction`) cannot explicitly choose `Headset` vs `Earpiece` or test forcing `Speaker` while a headset is attached. |
| D02 | Confirmed: Show all 3 route buttons (`Speaker`, `Earpiece`, `Headset`) in `audio-route-menu` and disable unavailable ones via `SetEnabled(false)` rather than hiding them. | Disabling unavailable routes lets QA immediately verify whether `AvailableOutputRoutes` detected an attached headset or earpiece, and prevents `InvalidOperationException` when `Headset` is unavailable. | Hiding unavailable routes makes it ambiguous whether headset detection failed or the UI failed to render. |
| D03 | Confirmed: Keep `LobbyScreen` unchanged; place the control only on `CallScreen`. | Both Swift (`CallControlsView`) and Android (`DemoAudioCallContent` / `SettingsMenu`) place audio output controls on the call screen. Keeping `LobbyScreen` clean avoids unnecessary clutter and keeps default-Speaker testing trivial. | Adding a `DropdownField` to `LobbyScreen` would only appear on desktop (where `.lobby__devices` is hidden on mobile anyway). |
| D04 | Provisional: Use icon-only circular `.btn-circle` buttons inside `audio-route-menu` (with `tooltip` attributes), matching `effects-menu` (`effect-none`, `effect-blur`). | Keeps `audio-route-menu` compact on narrow portrait phone screens and reuses `.call__effects` / `.btn-circle.is-selected` USS rules directly. | Text labels inside a horizontal pill could overflow 320–360px portrait widths; a vertical list popup is heavier and requires new list-row styles. |
| D05 | Confirmed: Refresh `AvailableOutputRoutes` when opening `audio-route-menu`, on `SelectedOutputRouteChanged`, and during `OnUpdate()` while the menu is open. | `IStreamAudioDeviceManager.AvailableOutputRoutes` is a snapshot with no dedicated plug/unplug event in PR #321. Polling it only when the menu is open (or on button update) keeps overhead negligible while reflecting hot-plugged headsets immediately. | Caching routes only on `Bind()` would miss headsets plugged in mid-call. |

## 5. Repository context and existing implementation

**Relevant components and paths**

| Repository / file / symbol | Current role and behavior | Planned change / reason |
| --- | --- | --- |
| `Packages/StreamVideo/Runtime/Core/DeviceManagers/IStreamAudioDeviceManager.cs` | Defines `AvailableOutputRoutes`, `SelectedOutputRoute`, `SelectedOutputRouteChanged`, `SelectOutputRoute(AudioOutputRoute)` (added in PR #321). | Read-only dependency. |
| `Packages/StreamVideo/Runtime/Core/DeviceManagers/AudioOutputRoute.cs` | Enum `Speaker = 0`, `Earpiece = 1`, `Headset = 2` and `SelectedOutputRouteChangeHandler` (added in PR #321). | Read-only dependency. |
| `Assets/Samples/Stream Video & Audio Chat SDK/0.11.0/Video Chat UI Toolkit Example/UI/Screens/CallScreen.uxml` | Defines `.call__bar--bottom` (`effects-button`, `mic-button`, `camera-button`, `share-button`) and `effects-menu`. | Add `audio-route-button` in `.call__bar--bottom` and `audio-route-menu` with `route-speaker`, `route-earpiece`, `route-headset`. |
| `Assets/Samples/Stream Video & Audio Chat SDK/0.11.0/Video Chat UI Toolkit Example/UI/Styles/CallScreen.uss` | Styles `.call__effects`, `.btn-circle.is-selected`, `.btn-circle:disabled`, and `.icon--*`. | Add `.icon--speaker`, `.icon--earpiece`, `.icon--headset` and generalize `.call__effects` / `.call__menu` positioning if needed. |
| `Assets/Samples/Stream Video & Audio Chat SDK/0.11.0/Video Chat UI Toolkit Example/UI/Icons/` | Stores white Material Icons PNGs (`icon_*.png`) and `MaterialIcons-LICENSE.txt`. | Add `icon_volume_up.png`, `icon_phone_in_talk.png`, `icon_headset.png` (and `.meta` files). |
| `Assets/Samples/Stream Video & Audio Chat SDK/0.11.0/Video Chat UI Toolkit Example/Scripts/Screens/CallScreen.cs` | Binds call controls, updates button states in `OnUpdate()`, manages `_effectsOpen` and `PlaceEffectsMenu()`. | Bind `audio-route-button` & `audio-route-menu`, subscribe/unsubscribe to `SelectedOutputRouteChanged`, update icon/selection/availability. |
| `Packages/StreamVideo/Samples~/VideoChatUIToolkit/` | UPM sample source directory, kept identical to `Assets/Samples/.../Video Chat UI Toolkit Example/`. | Mirror all sample edits and `.meta` files. |

**Key interfaces, dependencies, and data flow:**

- `CallScreen` accesses `App.Client.AudioDeviceManager` (type `IStreamAudioDeviceManager`).
- `CallScreen` is constructed once in `VideoChatApp.Start()`, shown via `ShowJoining(callId)` before the call connects, bound via `Bind(IStreamCall)` on `CallStarted`, and hidden/unbound via `OnHide()` -> `Unbind()`.
- `CallScreen.OnUpdate()` runs every frame while visible; `CallControls.UpdateDeviceButton` updates `mic-button` and `camera-button` there.
- `PlaceEffectsMenu()` (`CallScreen.cs:568-583`) sets `style.bottom` on `.call__effects` to `BottomBarHeight + 8f` (plus `_meetingLive.layout.height + 8f` when `.meeting-live` is visible).

**Evidence and source snapshot:**

- PR #321 (`feature/UNI-372-speaker-earpiece-headset-output`) inspected via `git show` on 2026-12-25.
- `Assets/Samples/.../Video Chat UI Toolkit Example` and `Packages/StreamVideo/Samples~/VideoChatUIToolkit` verified identical via `diff -rq` on 2026-12-25.
- `Packages/StreamVideo/package.json` (`"unity": "2021.3"`) and `README.md` inspected on 2026-12-25.

## 6. Proposed implementation

**Design:**

1. **Icons (`UI/Icons/`):**
   - Add 3 white Material Icons PNGs matching the existing icons (e.g., 48×48 or 24×24 white-on-transparent PNGs so `-unity-background-image-tint-color` tints them cleanly):
     - `icon_volume_up.png` (Speaker)
     - `icon_phone_in_talk.png` (Earpiece)
     - `icon_headset.png` (Headset)
   - Register `.icon--speaker`, `.icon--earpiece`, and `.icon--headset` in `CallScreen.uss` (or `Common.uss`).

2. **UXML (`CallScreen.uxml`):**
   - In `.call__bar--bottom` `.call__bar-group`, add `audio-route-button` (e.g., right after `mic-button`):
     ```xml
     <ui:Button name="audio-route-button" tooltip="Audio output" text="" class="btn btn-circle">
         <ui:VisualElement name="audio-route-icon" class="icon icon--speaker" />
     </ui:Button>
     ```
   - Alongside `effects-menu`, add `audio-route-menu`:
     ```xml
     <ui:VisualElement name="audio-route-menu" class="call__effects hidden">
         <ui:Button name="route-speaker" tooltip="Speaker" text="" class="btn btn-circle call__effect">
             <ui:VisualElement class="icon icon--speaker" />
         </ui:Button>
         <ui:Button name="route-earpiece" tooltip="Earpiece" text="" class="btn btn-circle call__effect">
             <ui:VisualElement class="icon icon--earpiece" />
         </ui:Button>
         <ui:Button name="route-headset" tooltip="Headset" text="" class="btn btn-circle">
             <ui:VisualElement class="icon icon--headset" />
         </ui:Button>
     </ui:VisualElement>
     ```
   - Note: `audio-route-menu` reuses `.call__effects` styling (or a shared `.call__menu` class) so it gets the exact same white rounded pill border, padding, and absolute bottom positioning. Centering or aligning `audio-route-menu` horizontally (e.g., `align-self: center` or `left: 50%` / `margin-left` or `right: 12px` depending on button position) keeps it visually anchored near `audio-route-button`.

3. **USS (`CallScreen.uss`):**
   - Reuse `.call .btn-circle.is-selected` (accent `#2F66F6` background, `#FFFFFF` icon tint) and `.call .btn-circle:disabled` (`opacity: 0.45`).
   - Add a position modifier if needed (e.g., `.call__audio-routes` centered or right-aligned above the bottom bar) while sharing the pill appearance with `.call__effects`.

4. **C# (`CallScreen.cs`):**
   - Query `audio-route-button`, `audio-route-icon`, `audio-route-menu`, `route-speaker`, `route-earpiece`, `route-headset`.
   - Subscribe to `App.Client.AudioDeviceManager.SelectedOutputRouteChanged` when `ShowJoining` / `Bind` runs (and unsubscribe in `Unbind()`, guarding against double-subscription).
   - Clicking `audio-route-button` toggles `_audioRouteMenuOpen`. When `_audioRouteMenuOpen` becomes `true`, set `_effectsOpen = false` (and vice versa in `ToggleEffectsMenu()`).
   - Clicking `route-speaker` / `route-earpiece` / `route-headset` calls `SelectAudioOutputRoute(route)`:
     - Guard `App.Client?.AudioDeviceManager == null`.
     - Wrap `SelectOutputRoute(route)` in a `try/catch (InvalidOperationException)` (in case a headset disconnected in the frame between `OnUpdate` and click) and log warning/refresh controls.
     - Close `_audioRouteMenuOpen = false` and call `UpdateAudioRouteControls()`.
   - `UpdateAudioRouteControls()`:
     - Read `SelectedOutputRoute` and update `audio-route-icon` class (`icon--speaker`, `icon--earpiece`, `icon--headset`) and `audio-route-button` `.is-selected` when `_audioRouteMenuOpen` is true.
     - Set `audio-route-menu` visibility (`HiddenClass` when `!_audioRouteMenuOpen`).
     - If `_audioRouteMenuOpen`:
       - Position `audio-route-menu` using the same lift calculation as `PlaceEffectsMenu()` (`PlaceFloatingMenu(_audioRouteMenu)`).
       - Query `AvailableOutputRoutes` and set `SetEnabled(hasSpeaker / hasEarpiece / hasHeadset)` on each button.
       - Set `.is-selected` on whichever route matches `SelectedOutputRoute`.

**Compatibility / migration:** No breaking changes. Sample-only addition. Requires PR #321 (`IStreamAudioDeviceManager` output-route members) to be present in `Packages/StreamVideo`.

**Failure modes and caveats:**
- Calling `SelectOutputRoute(AudioOutputRoute.Headset)` if the headset disconnects right before the tap throws `InvalidOperationException`; catch and refresh UI.
- `AudioDeviceManager` is owned by `IStreamVideoClient` (`App.Client`); check `App.Client != null` in `OnHide()` / `Unbind()` during teardown.
- Do **not** call `SelectOutputRoute` on `ShowJoining()` or `Bind()` — otherwise QA cannot test the untouched default-Speaker path.

## 7. SDK Consumer Compatibility Contract

This change modifies only the **UPM sample** (`Samples~/VideoChatUIToolkit` and its imported `Assets/Samples/...` copy), not the `Packages/StreamVideo` runtime SDK.

- **Namespace and symbol hygiene:** All new code stays `internal` inside `StreamVideo.ExampleProject.UIToolkit.Screens.CallScreen`. No public SDK symbols added.
- **Assembly isolation:** `StreamVideo.ExampleProject.UIToolkit.asmdef` only references `Packages/StreamVideo` runtime. No Editor-only APIs used in runtime sample scripts.
- **Managed dependency coexistence:** No new managed dependencies. Uses `UnityEngine.UIElements` and `StreamVideo.Core.DeviceManagers`.
- **Native dependency coexistence and Unity-version parity:** Not applicable — no native code or WebRTC fork changes.
- **Distribution and installation:** Sample assets live in `Packages/StreamVideo/Samples~/VideoChatUIToolkit` and `Assets/Samples/Stream Video & Audio Chat SDK/0.11.0/Video Chat UI Toolkit Example`. All new PNGs must have Unity-generated `.meta` files so UPM sample import preserves texture/sprite import settings.
- **Supported Unity Editor versions:** Must compile and render with `UnityEngine.UIElements` on Unity `2021.3` through `6000.2.x` (uses only `Button`, `VisualElement`, `EnableInClassList`, `SetEnabled`, `style.bottom` — already proven in `CallScreen.cs` on 2021.3).
- **Supported-platform accuracy:** Works on iOS 17+ ARM64, Android ARM64, Windows x64, macOS 12+ Apple Silicon, and Unity Editor. On Editor/Desktop, `AvailableOutputRoutes` returns `[Speaker]`, so Earpiece and Headset buttons appear disabled.
- **Unity lifecycle, stability, and footprint:** Subscribes to `SelectedOutputRouteChanged` on bind/show and unsubscribes in `Unbind()`. Queries `AvailableOutputRoutes` only when the menu is open or on route change.
- **Backwards compatibility:** Additive sample UI only.
- **Customer-project smoke test:** Importing `Video Chat UI Toolkit Example` from Package Manager into a 2021.3 project must compile without missing `.meta` or broken UXML/USS references.

### Mandatory Unity Editor version-range compatibility matrix

| SDK / component | Oldest supported Editor & source | Other explicitly supported Editor families | Latest explicitly supported Editor family & source | Native/dependency implications | Evidence status |
| --- | --- | --- | --- | --- | --- |
| Video SDK (`Packages/StreamVideo`) & UI Toolkit Sample | `2021.3` (`Packages/StreamVideo/package.json`, `README.md`; CI floor `2021.3.36f1`) | `2022.3` (`2022.3.62f2`), `2023.2` (`2023.2.20f1`), `6000.0` (`6000.0.63f1`), `6000.1` (`6000.1.17f1`) | `6000.2` (`6000.2.12f1`, `README.md`) | Uses `UnityEngine.UIElements` (`Button`, `VisualElement`) already used in `CallScreen.cs`. Depends on PR #321 `IStreamAudioDeviceManager` API. | Confirmed (`package.json` & `README.md` inspected 2026-12-25) |

**Oldest-version API and dependency audit:** No version-specific risk identified after inspection of `CallScreen.cs`, `CallScreen.uxml`, and `CallScreen.uss`; all UI Toolkit APIs used (`Button`, `VisualElement`, `EnableInClassList`, `SetEnabled`, `style.bottom`) are already used in `CallScreen.cs` and `LobbyScreen.cs` on 2021.3.

**Required verification approach:** Compile the UI Toolkit sample assembly (`StreamVideo.ExampleProject.UIToolkit`) on PR #321's branch in Unity Editor, and run manual device tests on iOS 17+ and Android ARM64 builds of `VideoChatUIToolkit.unity`.

**Version-range release gate:** Sample compiles without errors on 2021.3+ and passes manual device routing checks on iOS and Android.

## 8. Ordered implementation tasks

- [ ] **T01 — Add Material Icons for Speaker, Earpiece, and Headset**
  - **Why / background:** `UI/Icons/` currently lacks speaker, earpiece, and headset icons. Existing icons are white Material Icons PNGs tinted via USS `-unity-background-image-tint-color`.
  - **Work:** Add `icon_volume_up.png`, `icon_phone_in_talk.png`, and `icon_headset.png` (white-on-transparent PNGs matching existing icon dimensions/import settings) to `Assets/Samples/Stream Video & Audio Chat SDK/0.11.0/Video Chat UI Toolkit Example/UI/Icons/`, and let Unity generate `.meta` files (or copy import settings from `icon_mic.png.meta` with new unique GUIDs). Add `.icon--speaker`, `.icon--earpiece`, and `.icon--headset` rules in `CallScreen.uss` (or `Common.uss`).
  - **Touchpoints:** `UI/Icons/`, `UI/Styles/CallScreen.uss`.
  - **Dependencies:** None.
  - **Caveats:** Do not reuse existing `.meta` GUIDs.
  - **Done when:** All 3 icon classes resolve to valid white PNGs in UI Toolkit and tint properly in normal, selected, and disabled states.
  - **Verify:** Inspect `CallScreen.uxml` in Unity UI Builder or Play Mode.

- [ ] **T02 — Add `audio-route-button` and `audio-route-menu` to `CallScreen.uxml` and `CallScreen.uss`**
  - **Why / background:** `CallScreen` needs a bottom-bar trigger button and a floating 3-option route picker pill matching `effects-menu`.
  - **Work:** Add `audio-route-button` (with `audio-route-icon`) inside `.call__bar--bottom` `.call__bar-group` in `CallScreen.uxml`. Add `audio-route-menu` containing `route-speaker`, `route-earpiece`, and `route-headset` buttons using `.call__effects` / `.btn-circle` styling. Adjust horizontal alignment in `CallScreen.uss` if needed so `audio-route-menu` sits cleanly above the bottom bar in both portrait and landscape.
  - **Touchpoints:** `UI/Screens/CallScreen.uxml`, `UI/Styles/CallScreen.uss`.
  - **Dependencies:** T01.
  - **Caveats:** Keep `audio-route-menu` hidden by default (`hidden` class) and `position: absolute` so it does not shrink `.call__stage`.
  - **Done when:** Button and menu render cleanly in portrait and landscape without overlapping `.call__timer` or clipping off-screen.
  - **Verify:** Visual inspection in Game view (portrait & landscape) and Device Simulator.

- [ ] **T03 — Wire `CallScreen.cs` to `IStreamAudioDeviceManager` output routes**
  - **Why / background:** Connects the new UI controls to PR #321's `AvailableOutputRoutes`, `SelectedOutputRoute`, `SelectedOutputRouteChanged`, and `SelectOutputRoute`.
  - **Work:**
    1. Query `audio-route-button`, `audio-route-icon`, `audio-route-menu`, `route-speaker`, `route-earpiece`, `route-headset` in `CallScreen` constructor.
    2. Add `using StreamVideo.Core.DeviceManagers;` in `CallScreen.cs`.
    3. Subscribe to `App.Client.AudioDeviceManager.SelectedOutputRouteChanged` when `ShowJoining` / `Bind` runs (guarding against duplicate subscriptions) and unsubscribe in `Unbind()`.
    4. Toggle `_audioRouteMenuOpen` on `audio-route-button.clicked`, closing `_effectsOpen` if open (and closing `_audioRouteMenuOpen` in `ToggleEffectsMenu()`).
    5. On `route-speaker`, `route-earpiece`, `route-headset` click, call `App.Client.AudioDeviceManager.SelectOutputRoute(route)` inside a `try/catch (InvalidOperationException)` (logging a warning if the headset disconnected mid-click), close `_audioRouteMenuOpen`, and call `UpdateAudioRouteControls()`.
    6. Implement `UpdateAudioRouteControls()` and call it in `OnUpdate()`, `ShowJoining()`, `Bind()`, `Unbind()`, and `OnSelectedOutputRouteChanged`: update `audio-route-icon` class (`icon--speaker` / `icon--earpiece` / `icon--headset`), update `audio-route-button` `.is-selected`, toggle `audio-route-menu` `HiddenClass`, reuse `PlaceFloatingMenu(_audioRouteMenu)` to clear `.meeting-live`, and when open, query `AvailableOutputRoutes` to set `SetEnabled(...)` and `.is-selected` on the 3 route buttons.
  - **Touchpoints:** `Assets/Samples/Stream Video & Audio Chat SDK/0.11.0/Video Chat UI Toolkit Example/Scripts/Screens/CallScreen.cs`.
  - **Dependencies:** T02, and PR #321 (`feature/UNI-372-speaker-earpiece-headset-output`) merged or checked out as base.
  - **Caveats:** Never call `SelectOutputRoute` automatically during `ShowJoining()` or `Bind()`. Guard `App.Client != null` in `Unbind()`/`OnHide()`.
  - **Done when:** Project compiles with zero warnings/errors; Editor Play Mode shows `Speaker` selected and `Earpiece`/`Headset` disabled; tapping `Speaker` keeps `Speaker` selected.
  - **Verify:** Compile in Unity Editor and test in Play Mode.

- [x] **T04 — Sync `Assets/Samples/...` changes to `Packages/StreamVideo/Samples~/VideoChatUIToolkit`**
  - **Why / background:** UPM packages ship `Samples~/VideoChatUIToolkit`, which must stay identical to `Assets/Samples/Stream Video & Audio Chat SDK/0.11.0/Video Chat UI Toolkit Example`.
  - **Work:** Copy all modified and added files (`.uxml`, `.uss`, `.cs`, `.png`, and `.meta`) from `Assets/Samples/Stream Video & Audio Chat SDK/0.11.0/Video Chat UI Toolkit Example` to `Packages/StreamVideo/Samples~/VideoChatUIToolkit` and verify `diff -rq` reports zero differences.
  - **Touchpoints:** `Packages/StreamVideo/Samples~/VideoChatUIToolkit/`.
  - **Dependencies:** T01, T02, T03.
  - **Caveats:** Preserve `.meta` files so UPM sample import works cleanly.
  - **Done when:** `diff -rq` between the two sample folders is empty.
  - **Verify:** Run `diff -rq` in terminal.

- [ ] **T05 — Device QA verification of PR #321 via UI Toolkit sample**
  - **Why / background:** Completes the unverified device test plan from PR #321 (`UNI-372`).
  - **Work:** Build `VideoChatUIToolkit.unity` for **iOS 17+ ARM64** and **Android ARM64** (IL2CPP) and execute all scenarios in Section 9 (default Speaker, Earpiece, Speaker, Headset, force Speaker with headset attached, headset unplug fallback, background/foreground persistence, iOS interruption/callkit/Siri if applicable, two-way audio).
  - **Touchpoints:** Device builds on iOS and Android.
  - **Dependencies:** T04.
  - **Caveats:** Requires physical iOS and Android devices and a wired/USB/Bluetooth headset.
  - **Done when:** All iOS and Android device scenarios in Section 9 pass with two-way audio and expected route persistence.
  - **Verify:** Manual device test log with OS version, device model, headset type, and pass/fail per scenario.

## 9. Verification plan and acceptance matrix

**Automated tests:** No new EditMode tests required for the sample UI; PR #321's `AudioOutputRouteTests`, `StreamAudioDeviceManagerTests`, `PublicApiSurfaceTests`, and `ResumeAudioAfterPauseTests` cover the SDK layer.

**Manual integration / package-install checks:**
- Import `Video Chat UI Toolkit Example` from `Packages/StreamVideo` into a clean Unity 2021.3+ project and verify `VideoChatUIToolkit.unity` compiles and opens without missing scripts, icons, or styles.

**Unity Editor version coverage:**

| Editor test point | Exact Unity Editor patch version | SDK artifact / native fork revision | Scope and acceptance | Evidence / status |
| --- | --- | --- | --- | --- |
| Oldest supported Editor | `2021.3.36f1` (CI floor) | `Packages/StreamVideo` with PR #321 + sample | Sample compiles and opens `VideoChatUIToolkit.unity` | Planned |
| Newest documented CI Editor | `6000.2.12f1` | `Packages/StreamVideo` with PR #321 + sample | Sample compiles and opens `VideoChatUIToolkit.unity` | Planned |

**Device & platform verification matrix:**

| Target / consumer scenario | Relevant SDK and version | Expected result | How to verify | Evidence/status |
| --- | --- | --- | --- | --- |
| Editor / Desktop (macOS/Windows) | `VideoChatUIToolkit` + PR #321 | `audio-route-button` shows Speaker; `audio-route-menu` shows Speaker selected, Earpiece & Headset disabled | Enter Play Mode in `VideoChatUIToolkit.unity` | Not run |
| iOS 17+ device: Untouched default | `VideoChatUIToolkit` + PR #321 | Join call without opening menu -> audio plays on Speaker (or attached headset if already connected); two-way audio works | Physical iPhone build, join call with another participant | Not run |
| iOS 17+ device: Earpiece ↔ Speaker | `VideoChatUIToolkit` + PR #321 | `Earpiece` enabled; tapping switches audio to receiver; tapping `Speaker` switches back to loudspeaker | Physical iPhone build (no headset), toggle routes | Not run |
| iOS 17+ device: Headset & force Speaker | `VideoChatUIToolkit` + PR #321 | Plug/connect headset -> `Headset` becomes enabled in menu; selecting `Headset` routes to headset; selecting `Speaker` forces loudspeaker even with headset attached | Physical iPhone + AirPods or Lightning/USB-C headset | Not run |
| iOS 17+ device: Headset disconnect fallback | `VideoChatUIToolkit` + PR #321 | While `Headset` is selected, disconnect headset -> `SelectedOutputRouteChanged` fires -> UI switches back to `Speaker` and `Headset` disables | Physical iPhone + disconnect headset mid-call | Not run |
| iOS 17+ device: Background / foreground | `VideoChatUIToolkit` + PR #321 | Select `Earpiece` (or `Headset`), background app for 5s, foreground -> route stays `Earpiece` (or `Headset`), two-way audio continues | Physical iPhone build | Not run |
| Android ARM64 device: All routes + background/foreground | `VideoChatUIToolkit` + PR #321 | Same Speaker, Earpiece, Headset, force Speaker, disconnect fallback, and background/foreground checks | Physical Android phone + wired/USB/Bluetooth headset | Not run |

**Out-of-matrix exclusions:** iPad Earpiece (iPads have no receiver, so `Earpiece` is expected disabled), iOS Simulator, WebGL, Linux.

**Release gate:** Sample compiles on Unity 2021.3+ and all iOS/Android device rows above pass.

## 10. Risks, edge cases, and mitigations

| Risk / edge case | Trigger and impact | Mitigation / owner task |
| --- | --- | --- |
| Calling `SelectOutputRoute` on join hides default-Speaker bugs | If UI calls `SelectOutputRoute(Speaker)` automatically, PR #321's default non-forcing Speaker behavior is never tested | T03 explicitly forbids calling `SelectOutputRoute` until user taps a menu option |
| Headset unplugged between `OnUpdate` and tap | `SelectOutputRoute(Headset)` throws `InvalidOperationException` | T03 wraps `SelectOutputRoute` in `try/catch (InvalidOperationException)` and refreshes UI |
| `effects-menu` and `audio-route-menu` overlap | Both menus are `position: absolute` above `.call__bar--bottom` | T03 makes opening one close the other |
| `Assets/Samples/...` and `Packages/StreamVideo/Samples~` drift | UPM consumers miss the new controls | T04 enforces `diff -rq` parity |

## 11. Open questions, assumptions, and blockers

| ID | State | Question / assumption | Consequence / how to resolve |
| --- | --- | --- | --- |
| Q01 | Non-blocking | Base branch for implementation must include PR #321 (`feature/UNI-372-speaker-earpiece-headset-output`). | Merge PR #321 first or branch from `feature/UNI-372-speaker-earpiece-headset-output`. |
| Q02 | Assumed | Icon-only buttons with `tooltip` attributes inside `audio-route-menu` are sufficient for QA without visible text labels. | If text labels are preferred over icons, switch `audio-route-menu` to a vertical pill of icon+label rows in T02. |

## 12. References and handoff notes

**Material from the original discussion:**
- PR #321 (`feature/UNI-372-speaker-earpiece-headset-output`): `Let the app choose speaker, earpiece, or headset output (UNI-372)`.
- Reference SDK analysis:
  - Swift (`stream-video-swift`): `CallControlsView.swift`, `StatelessSpeakerIconView.swift`, `StatelessAudioOutputIconView.swift`, `SpeakerManager.swift`.
  - Android (`stream-video-android`): `ToggleSpeakerphoneAction.kt`, `CallControlsViewBinding.kt`, `SettingsMenu.kt`, `DynamicMenu.kt`, `StreamAudioDevice.kt`.
- Existing UI Toolkit sample: `Assets/Samples/Stream Video & Audio Chat SDK/0.11.0/Video Chat UI Toolkit Example/Scripts/Screens/CallScreen.cs`, `UI/Screens/CallScreen.uxml`, `UI/Styles/CallScreen.uss`.

**Source references:**
- `docs/specs/2026-12-22-speaker-earpiece-headset-output-routing.md` (on `feature/UNI-372-speaker-earpiece-headset-output`)
- `Packages/StreamVideo/package.json`
- `README.md`
