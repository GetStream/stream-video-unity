# Let the app choose speaker, earpiece, or headset output

> **Status:** Ready with assumptions
> **Created/updated:** 2026-12-22
> **Repository / scope:** Stream Video for Unity (`Packages/StreamVideo`). Chat SDK is out of scope. No WebRTC fork change is required. Do not edit `Packages/StreamVideo/Runtime/Libs/io.stream.unity.webrtc` first. Land any unexpected fork change in the WebRTC fork, merge it, then copy that fork's `Runtime/` directory over the vendored package. Do not replace the vendored `package.json`, README, changelog, license, or third-party notices.
> **Source snapshot:** Inspected 2026-12-22 on Unity `main` at `dc6a64dce2f06f7d02a69494a50fbcc8ec55ea45`. Package `io.getstream.video` reports `"version": "0.11.0"` and `"unity": "2021.3"`. Root `README.md` currently says the product version is **1.0**. The working tree contains unrelated uncommitted files; implement from current `main` or a dedicated feature branch, and do not discard those unrelated changes. Linear issue: [UNI-372](https://linear.app/stream/issue/UNI-372/let-the-app-choose-speaker-earpiece-or-headset-output). Sample UI is [UNI-383](https://linear.app/stream/issue/UNI-383/add-a-sample-speaker-route-control) and is out of scope. Related but separate: [UNI-243](https://linear.app/stream/issue/UNI-243/v1-014-resume-mobile-audio-after-route-changes-and-interruptions). Open screenshare PR [#319](https://github.com/GetStream/stream-video-unity/pull/319) and the local livestream branch do not edit this audio-routing path.
> **Deliverable:** A Unity customer can select speaker, earpiece, or an attached headset through an additive public API on `IStreamAudioDeviceManager`. Returning from background keeps that choice. Sample UI is not part of this work.
> **Intended reader:** A developer or AI agent who has **not** read the original discussion.

> **Handoff rule:** This spec is the authoritative record of the agreed scope, background, decisions, and completion criteria. Read it completely before editing code. Do not assume undocumented context. Record material changes to the plan and the reasons in the decision log. Check off a task only when its acceptance and verification conditions pass.

## 1. Outcome and definition of done

**Goal:** The SDK can select speaker, earpiece, or an attached headset without hardcoding speaker as the only possible route. After the app chooses a route, returning from background does not flip that route. Existing microphone APIs stay source-compatible.

**User/customer impact:** Integrators in existing Unity projects, on the documented Editor range and supported players, get one C# API for call output routing. They do not call `AVAudioSession` or Android `AudioManager` themselves. Customers who never call the new API keep today's microphone selection, mute, permission, and package behavior. Default output remains speaker, matching current iOS `DefaultToSpeaker` and the Android sample's current Speaker selection.

**Definition of done:**

- `IStreamAudioDeviceManager` gains additive members that list available output routes, report the selected route, raise a change event, and select Speaker, Earpiece, or Headset.
- Existing `SelectDevice`, `EnumerateDevices`, `IsEnabled`, permission, and `DeviceError` members keep their current signatures and microphone meaning.
- iOS no longer writes `AVAudioSessionCategoryOptionDefaultToSpeaker` on every session configure. Speaker selection applies the speaker route. Earpiece selection can use the receiver when no accessory is attached. Headset selection clears a speaker force and lets an attached accessory take the route.
- Android can select Speaker, Earpiece, and an attached wired, USB, or Bluetooth headset. Enumeration of microphones is unchanged.
- After iOS interruption/session reapply, and after Android/iOS audio restart on resume, the stored output route is applied again.
- Default selected route is Speaker until the app selects otherwise.
- `package.json` `"unity"` stays `2021.3`. No new required package dependency. No WebRTC fork change.
- Sample speaker button is not required for this spec. QA device exercise of the sample control remains UNI-383.
- Oldest supported editor 2021.3 still compiles. Device routing checks on iOS and Android are required before claiming the feature works on device; they stay unverified until run.

## 2. Problem statement and full background

### Current behavior / problem

QA could not switch the speaker on or off. The sample has no control, and the SDK has no public output-route API. Confirmed on `main` at `dc6a64dce2f06f7d02a69494a50fbcc8ec55ea45`:

- Notion QA item 20: "Seems like by default the speaker is off. But after going to background and back it turns on (there is no way in the app to configure speaker)." A later comment said this was almost fixed, but the speaker still switched for about 1 second after returning to foreground.
- AirPods switching did work in QA, so the accessory route path is partly present.
- Ilias asked to remove `DefaultToSpeaker` and retest. Martin said speaker routing currently cannot be proven from the sample.
- Linear UNI-372 done-when: the SDK can select speaker, earpiece, or an attached headset without hardcoding speaker; returning from background does not flip the route unexpectedly; QA can exercise the control on device. The last item is split: this spec delivers the SDK API; UNI-383 delivers the sample control.

**iOS session is hardcoded to speaker default.** `StreamApplyVideoChatCategory` always sets:

```objc
AVAudioSessionCategoryOptionDefaultToSpeaker |
AVAudioSessionCategoryOptionAllowBluetooth |
AVAudioSessionCategoryOptionAllowBluetoothA2DP |
AVAudioSessionCategoryOptionAllowAirPlay
```

with `PlayAndRecord` + `VideoChat`. `StreamReapplySession` calls that same category set after interruption end, app-suspension interruption, and media-services reset. C# join and resume also call `IOSAudioManager.ConfigureForWebRTC()`, which runs `_StreamConfigureAudioSessionForWebRTC` and therefore `StreamReapplySession`.

Native helpers `_StreamForceOutputToSpeaker` and `_StreamClearOutputOverride` exist, and `IOSAudioManager.ForceLoudspeaker` / `ClearOutputOverride` wrap them. No SDK call site invokes those wrappers. Confirmed by repository search on 2026-12-22.

iOS input enumeration returns one synthetic `"Default Microphone"`. `NativeAudioDeviceManager.SetPreferredAudioRoute` on iOS is a TODO.

**Android route APIs exist and are incomplete.** The shipped `AndroidAudioManagerWrapper-debug.aar` contains `io.getstream.unityaudiomanagerwrapper.UnityAudioManagerWrapper`. Java source for that class is not in this repository. Decompiled bytecode on 2026-12-22 showed:

- Route constants: Earpiece `0`, Speaker `1`, Bluetooth `2`, Wired Headset `3`, USB Headset `4`.
- `getAvailableAudioInputDevices` always adds `"1|Speaker"` and returns. `addModernRecordingDevices` and `addLegacyRecordingDevices` are compiled and never called.
- `setAudioRoute` handles Earpiece, Speaker, and Bluetooth. Wired and USB fall through to the default branch, which logs unknown route and forces speaker.
- Speaker selection uses `MODE_NORMAL` + `setSpeakerphoneOn(true)`. Earpiece uses `MODE_IN_COMMUNICATION` + speakerphone off. Bluetooth starts SCO.

C# `AndroidAudioDeviceManager.GetAudioInputDevices` therefore currently yields only Speaker. `StreamAudioDeviceManager.SelectDevice` on Android with native audio bindings casts `SelectedDevice.IntId` to `NativeAudioDeviceManager.AudioRouting` and calls `SetPreferredAudioRoute`. Samples select the first enumerated "microphone", which on Android is Speaker, so lobby mic selection is what currently forces the speaker route.

`NativeAudioDeviceManager.AudioRouting` only names Earpiece, Speaker, and Bluetooth. Wired and USB are absent from the C# enum.

**Public audio device API is microphone-only.** `IStreamAudioDeviceManager` exposes capture selection, enable/disable, permission, and `DeviceError`. `IStreamVideoClient.PauseMobileAudioPlayback` mutes playback. It does not change the output device. `SetAndroidAudioUsageMode` changes Oboe usage, not speaker vs earpiece.

**Call settings are unused.** `AudioSettings.SpeakerDefaultOn` and `AudioSettings.DefaultDevice` (`speaker` / `earpiece`) load from the call response. `RtcSession.CreatePublisher` still has `//StreamTodo: Handle default settings -> speaker off, mic off, cam off. From call.Settings`.

**Resume path.** `StreamVideoClient.ApplyMobileApplicationPause(false)` and iOS interruption recovery call `RtcSession.RestartAudioDevicesAfterResume`. On iOS that reconfigures the session, which currently reasserts `DefaultToSpeaker`. The 1-second foreground switch reported by QA is inferred to come from that reconfigure. It was not re-measured on a device during this investigation.

### Expected behavior

- The app can select Speaker, Earpiece, or Headset through `client.AudioDeviceManager`.
- `Headset` is available only while a wired, USB, or Bluetooth accessory is attached.
- Selecting Speaker routes to the loudspeaker. If a headset is attached, explicit Speaker selection forces the loudspeaker.
- Selecting Earpiece uses the receiver when no accessory is attached. If a headset is attached, the OS usually keeps the headset; document that.
- Selecting Headset clears a speaker force and prefers the attached accessory. If no accessory is attached, the call fails with a documented error and the previous route stays selected.
- Default route is Speaker until the app selects otherwise.
- Background/foreground, iOS interruption reapply, and Android playback restart restore the stored route.
- `EnumerateDevices` / `SelectDevice` remain microphone APIs. Existing sample code that selects the first microphone continues to compile and run.
- Desktop and Editor: Speaker is the only available route. Selecting Earpiece or Headset is a documented no-op or a documented unsupported result. Prefer a documented no-op that leaves `SelectedOutputRoute` as Speaker, so game UI can call the API without platform `#if`s. Record the chosen desktop behavior in XML docs.
- Call-type `SpeakerDefaultOn` is not applied in this work.

### How we arrived at this plan

1. UNI-372 was opened from QA item 20 and the 21 Dec test pass. The sample cannot prove routing. iOS session setup hardcodes `DefaultToSpeaker`.
2. Code inspection confirmed the iOS category always includes `DefaultToSpeaker`, and session reapply repeats that category after interruptions.
3. Code inspection confirmed iOS `ForceLoudspeaker` is unused, and iOS `SetPreferredAudioRoute` is unimplemented.
4. Android AAR inspection confirmed microphone enumeration is stubbed to Speaker, and `setAudioRoute` cannot select wired or USB.
5. `StreamAudioDeviceManager.SelectDevice` is a microphone API that secretly sets an Android route. Reusing it as the public speaker API would keep mixing capture devices with output routes, and samples already call `EnumerateDevices().First()`.
6. UNI-243 covers resume after plug/unplug, Oboe disconnect, communication-device APIs, and audio focus. Linear marks that work 1.1. UNI-372 is the public control plus not flipping the chosen route on background return.
7. UNI-383 depends on this SDK API and is explicitly deferred. The investigation request said to skip sample UI.
8. Livestream work documents `SetAndroidAudioUsageMode` and does not change route selection. PR #319 edits screenshare, `RtcSession`, and `StreamVideoClient`, but not `iosAudioConfig.mm`, Android route wrappers, or `StreamAudioDeviceManager`. A small resume reapply hook may still touch `StreamVideoClient` or `RtcSession`; keep that diff small.
9. Stream Android and iOS SDKs expose speakerphone toggles. UNI-372 asks to select speaker, earpiece, or headset, so this spec uses discrete routes rather than a boolean-only API.
10. The explain-task proposal was not separately approved in chat. This spec adopts that proposal because it matches the ticket, the additive-API constraint, and the skip-sample-UI constraint. See Q01.

### Why this matters for downstream Unity customers

Customers shipping call UI in existing Unity projects currently cannot offer a speaker/earpiece control. Updating the SDK must not break scripts that already call `AudioDeviceManager.SelectDevice` or `EnumerateDevices`. A breaking change to those members would force sample and customer rewrites before 1.0. Additive members keep current integrations compiling. Hardcoding speaker also makes phone-style earpiece use and headset preference impossible, which QA already hit.

## 3. Scope and non-goals

**In scope**

- Additive public output-route API on `IStreamAudioDeviceManager`.
- iOS `iosAudioConfig.mm` session category and route application, including reapply after interruption and `ConfigureForWebRTC`.
- Android route selection for Speaker, Earpiece, and attached Headset, including wired, USB, and Bluetooth.
- `StreamAudioDeviceManager` ownership of the selected output route and reapply after resume.
- Persistence of the selected route across background/foreground for the current client lifetime.
- Editor tests for route state, default Speaker, unavailable Headset, and reapply.
- Changelog and a docs code sample for the new API.
- Device verification tasks for iOS and Android.

**Out of scope**

- Sample speaker button and sample UI (UNI-383).
- Applying `call.Settings.Audio.SpeakerDefaultOn` or `DefaultDevice` on join.
- UNI-243: Oboe reopen after route change, Android communication-device APIs, audio focus, restoring previous Android audio mode on leave, wired/USB routed to loudspeaker as a standalone 1.1 bug except as needed to make Headset selection work.
- Changing `EnumerateDevices` membership or making Android microphone enumeration return real capture devices.
- Removing the current Android `SelectDevice` route side effect. Keep it so current samples still force Speaker when they select the first "mic".
- Livestream host/viewer flow, screenshare, WebRTC fork edits, vendored WebRTC files.
- Desktop output-device pickers beyond the Speaker-only fallback.
- iOS `setPreferredInput` for choosing among multiple microphones.
- Public API freeze work (UNI-389), except that this change must stay additive.

**Must preserve**

- `IStreamAudioDeviceManager` existing members, `MicrophoneDeviceInfo`, `SelectDevice(MicrophoneDeviceInfo, bool)`, and `EnumerateDevices()` semantics.
- Current default of speaker output when the app does not select a route.
- iOS `PlayAndRecord` + `VideoChat` / VPIO hardware AEC path, Bluetooth/AirPlay allowance, interruption observers, and session deactivate-on-leave order.
- Android min player API already documented. Do not raise Android min SDK to get `setCommunicationDevice`.
- `PauseMobileAudioPlayback`, mic mute, camera, join/leave, and background-audio behavior.
- **Unity Editor support floor and documented range:** Oldest supported Editor is Unity **2021.3**, from `Packages/StreamVideo/package.json` `"unity": "2021.3"` and root `README.md`. CI Android IL2CPP rows are 2021.3.36f1, 2021.3.45f2, 2022.3.62f2, 2023.2.20f1, 6000.0.63f1, 6000.1.17f1, and 6000.2.12f1 (`.github/workflows/main.ci.cd.workflow.yml`). Platform overview fetched 2026-12-22 lists the same CI patches and says Unity 6000.6 opens the project but is not in CI. The checked-out project editor is 2021.3.26f1, which is older than the CI floor patch 2021.3.36f1. Customers may be frozen on any 2021.3 patch. Do not raise the floor. The skill baseline text that lists Unity 2023.1 is stale relative to the live platform overview, which names Unity 2023.2 as the tested 2023 release. Vendored WebRTC `package.json` `"unity"` is not the SDK floor.

## 4. Decisions, rationale, and alternatives

| ID | Decision (confirmed/provisional) | Why / evidence | Alternatives rejected and why |
| --- | --- | --- | --- |
| D01 | Confirmed: additive public API only. Do not change existing `IStreamAudioDeviceManager` signatures. | User constraint for UNI-372. Existing samples and customer scripts call `SelectDevice` and `EnumerateDevices`. | Replacing microphone APIs with a combined audio-device list would break `EnumerateDevices().First()` sample and customer code. |
| D02 | Confirmed: skip sample UI. | User constraint. UNI-383 owns the sample control. | Adding a sample button in this change would mix SDK and sample review and was explicitly deferred. |
| D03 | Confirmed: implement on the current audio path (`iosAudioConfig.mm`, Android route APIs, `StreamAudioDeviceManager`). Do not wait for livestream or PR #319. | Those efforts do not edit this path. UNI-372 is a 1.0 SDK gap. | Blocking on #319 or livestream would delay a 1.0 QA item without reducing audio-routing risk. |
| D04 | Provisional: public API is discrete routes on `IStreamAudioDeviceManager`: `AvailableOutputRoutes`, `SelectedOutputRoute`, `SelectedOutputRouteChanged`, `SelectOutputRoute(AudioOutputRoute)`. | Ticket asks to select speaker, earpiece, or attached headset. The manager already owns audio devices. | Boolean `SetSpeakerphoneEnabled` matches other Stream SDKs and is smaller, but it does not name earpiece vs headset. Putting the API on `IStreamVideoClient` would split audio device ownership. Reusing `SelectDevice` would keep output routing inside a microphone API. |
| D05 | Provisional: default route remains Speaker. | Current iOS session uses `DefaultToSpeaker`. Android samples currently select Speaker as the first "mic". Changing the default would be an observable behavior change. | Defaulting to Earpiece after removing `DefaultToSpeaker` matches Ilias's diagnostic retest, not the shipping video-call default. Applying `SpeakerDefaultOn` is unused today and is a separate policy change. |
| D06 | Provisional: iOS stores the selected route in native state and applies it from `StreamReapplySession` / `ConfigureForWebRTC`. | Interruption observers reapply the session in Objective-C without C#. A C#-only store would be overwritten on interruption end. | Removing `DefaultToSpeaker` without a stored route would make earpiece the accidental default and still would not add a control. |
| D07 | Provisional: Android route apply/query lives in C# against `android.media.AudioManager` via `AndroidJavaObject`. Leave the AAR in the package unless a later task proves the C# path cannot work. | Java source is not in this repo. The AAR enumerates only Speaker and cannot select wired/USB. C# keeps the logic reviewable and testable behind a fake backend. Min documented Android API is 23; `setSpeakerphoneOn` exists there. `setCommunicationDevice` is API 31 and belongs to UNI-243. | Rebuilding the AAR from decompiled Java is fragile. Waiting for UNI-243 communication-device APIs would miss the 1.0 control. Raising min SDK is a breaking support change. |
| D08 | Provisional: keep Android `SelectDevice` route side effect for compatibility. New code uses `SelectOutputRoute`. | Samples currently force Speaker by selecting the first enumerated Android "mic". Removing the side effect without applying Speaker on join would change sample behavior. | Making `SelectDevice` the public speaker API would keep the microphone/route mix and would break if enumeration later returns real mics. |
| D09 | Provisional: Headset disconnect while Headset is selected falls back to Speaker and raises `SelectedOutputRouteChanged`. | Speaker is the documented default. Falling back to Earpiece would surprise video-call users. | Keeping a stale Headset selection would leave `SelectedOutputRoute` lying about the hardware. |
| D10 | Confirmed: do not apply call settings speaker defaults in this ticket. | Ticket does not mention call settings. Join currently ignores them. | Applying them now would change default routing for call types that set earpiece, without a product decision. |
| D11 | Confirmed: no WebRTC fork change. | Routing is AVAudioSession / Android AudioManager, outside the vendored WebRTC package. | Editing the vendored package first would violate the repository WebRTC rule and is unnecessary. |
| D12 | Confirmed after PR review: default Speaker keeps iOS `DefaultToSpeaker` without `overrideOutputAudioPort(Speaker)`. Explicit `SelectOutputRoute(Speaker)` applies the override. Resume reapply runs only after an explicit selection. Android delayed audio restart runs only when native call audio is active and `AudioManager` state actually changed, cancels on dispose/supersede, and uses `RestartAudioDevicesAfterResume` so paused playback stays muted. Dispose resets native route state only when the app explicitly selected a route: Android clears Bluetooth SCO, speakerphone override, and communication mode (`MODE_NORMAL`) without forcing speakerphone, while non-callers leave `AudioManager` untouched. iOS receiver availability checks `AVAudioSessionPortBuiltInReceiver` / `hw.machine` so iPads do not advertise Earpiece. | Review found that applying a speaker override for the default route broke headset takeover for non-callers; unconditional Android resume restarts could reopen playback or fire after dispose; Android dispose left Bluetooth SCO / communication mode active after `SelectOutputRoute(Headset/Earpiece)`; and iOS returned `true` for Earpiece on iPads. | Applying the speaker override for default Speaker broke non-caller headset behavior. Restoring arbitrary pre-call Android audio mode on leave (without dispose) stays UNI-243. |

## 5. Repository context and existing implementation

**Relevant components and paths**

| Repository / file / symbol | Current role and behavior | Planned change / reason |
| --- | --- | --- |
| `Packages/StreamVideo/Runtime/Core/DeviceManagers/IStreamAudioDeviceManager.cs` | Public microphone manager interface. | Add output-route members. Keep existing members. |
| `Packages/StreamVideo/Runtime/Core/DeviceManagers/StreamAudioDeviceManager.cs` | Microphone selection and capture. Android `SelectDevice` also sets a route. | Own selected output route, apply it, reapply after resume. Keep Android `SelectDevice` side effect. |
| New public types beside the manager, for example `AudioOutputRoute.cs` in `StreamVideo.Core.DeviceManagers` | None. | Public enum and optional change-handler delegate. |
| `Packages/StreamVideo/Runtime/Libs/iOSAudioManagers/Plugins/iOS/iosAudioConfig.mm` | Single source of truth for AVAudioSession. Always sets `DefaultToSpeaker`. Reapplies on interruption. | Store selected route. Apply Speaker / Earpiece / Headset. Reapply stored route. |
| `Packages/StreamVideo/Runtime/Libs/iOSAudioManagers/IOSAudioManager.cs` | C# wrapper. `ForceLoudspeaker` unused by SDK. | Add internal route set/get used by the manager. Keep existing methods. |
| `Packages/StreamVideo/Runtime/Libs/DeviceManagers/NativeAudioDeviceManager.cs` | Android route enum and platform dispatch. iOS route is a TODO. | Dispatch output-route apply/query for Android and iOS. |
| `Packages/StreamVideo/Runtime/Libs/DeviceManagers/AndroidAudioDeviceManager.cs` | Calls AAR `setAudioRoute` / `getAvailableAudioInputDevices`. | Prefer C# `AudioManager` routing for the new API. Do not change microphone enumeration membership. |
| `Packages/StreamVideo/Runtime/Libs/DeviceManagers/Plugins/Android/AndroidAudioManagerWrapper-debug.aar` | Compiled Android helper. Enumerates only Speaker. | Leave in place for the existing `SelectDevice` side effect unless implementation proves it must change. |
| `Packages/StreamVideo/Runtime/Libs/DeviceManagers/IOSAudioDeviceManager.cs` | Synthetic default microphone. | No microphone-enumeration change. |
| `Packages/StreamVideo/Runtime/Core/LowLevelClient/RtcSession.cs` | Configures iOS session before capture/playback. Resume restarts devices. Ignores `SpeakerDefaultOn`. | iOS configure already reapplied session; stored native route must survive that. Avoid large edits because PR #319 also touches this file. |
| `Packages/StreamVideo/Runtime/Core/StreamVideoClient.cs` | Resume calls `RestartAudioDevicesAfterResume`. | After resume restart, ask the audio manager to reapply the stored route. Keep the diff small; PR #319 also touches this file. |
| `Packages/StreamVideo/Tests/Editor/StreamAudioDeviceManagerTests.cs` | Microphone start/timeout tests. | Must keep passing. |
| New `Packages/StreamVideo/Tests/Editor/AudioOutputRouteTests.cs` | None. | Route default, select, unavailable headset, reapply. |
| `Packages/StreamVideo/Tests/Editor/PublicApiSurfaceTests.cs` | Guards public signatures. | Must keep passing. New public types must stay in `StreamVideo.*` and must not expose WebRTC types. |
| `Packages/StreamVideo/DocsCodeSamples/03-guides/AudioSamples.cs` | Audio usage and playback samples. | Add a short output-route sample. |
| `Packages/StreamVideo/CHANGELOG.md` | Unreleased notes. | Document the additive API. |
| `Packages/StreamVideo/Samples~/**` | Sample mic selection. | Do not change. |

**Key interfaces, dependencies, and data flow:**

Current iOS join/resume:

1. `RtcSession` join starts native playback and calls `EnsureIOSAudioSessionReadyForVPIO`.
2. Capture start calls the same helper, then `StartLocalAudioCapture`.
3. Helper calls `IOSAudioManager.ConfigureForWebRTC()` → `_StreamConfigureAudioSessionForWebRTC` → `StreamReapplySession` → `StreamApplyVideoChatCategory` with `DefaultToSpeaker`.
4. Interruption end sets `s_streamAudioDeviceRestartRequested`. `StreamVideoClient.UpdateAudioDeviceRecovery` consumes that and calls `RestartAudioDevicesAfterResume`, which configures the iOS session again.

Current Android sample join:

1. `DeviceSelector.SelectMicrophone` takes `EnumerateDevices().First()`.
2. On Android native audio that first device is Speaker, id `1`.
3. `SelectDevice` calls `SetAudioRoutingAsync(Speaker)`, which calls the AAR and later restarts Oboe.

`STREAM_NATIVE_AUDIO` is defined for Android and iOS players. Editor `UseNativeAudioBindings` is false. Tests must inject a fake route backend; they cannot call `AVAudioSession` or Android `AudioManager`.

`StreamAudioDeviceManager` is constructed in `StreamVideoClient` and exposed as `IStreamAudioDeviceManager`. `StreamVideo.Core` already has `InternalsVisibleTo("StreamVideo.Tests.Editor")`.

iOS plugin `iosAudioConfig.mm` is enabled only for iPhone and depends on AVFoundation. Preserve that importer and GUID `d4e5f6a7b8c9d0e1f2a3b4c5d6e7f8a9`.

Android AAR importer is Android-only. GUID `7ef178e40b0d539459230add345dde61`.

Call `SelectOutputRoute` from the Unity main thread, matching other device-manager APIs.

**Evidence and source snapshot:** Local `main` `dc6a64dce2f06f7d02a69494a50fbcc8ec55ea45`, inspected 2026-12-22. Linear UNI-372, UNI-383, UNI-243. Notion QA Unity Video item 20 and QA issues table rows for UNI-372 / UNI-383 / UNI-243. AAR bytecode decompiled locally. Device route-flip timing was not re-run. Platform overview fetched 2026-12-22.

## 6. Proposed implementation

**Design:**

Public types in `StreamVideo.Core.DeviceManagers`:

```csharp
public enum AudioOutputRoute
{
    Speaker = 0,
    Earpiece = 1,
    Headset = 2,
}

public delegate void SelectedOutputRouteChangeHandler(AudioOutputRoute previousRoute, AudioOutputRoute currentRoute);
```

Add to `IStreamAudioDeviceManager`:

```csharp
IReadOnlyList<AudioOutputRoute> AvailableOutputRoutes { get; }
AudioOutputRoute SelectedOutputRoute { get; }
event SelectedOutputRouteChangeHandler SelectedOutputRouteChanged;
void SelectOutputRoute(AudioOutputRoute route);
```

`AvailableOutputRoutes` always contains Speaker. On phones it also contains Earpiece. It contains Headset only while a wired, USB, or Bluetooth accessory is attached. Desktop/Editor returns Speaker only.

`SelectOutputRoute(Speaker)` is always valid. `SelectOutputRoute(Earpiece)` is valid on phones. `SelectOutputRoute(Headset)` throws `InvalidOperationException` when no accessory is attached, and leaves the previous route selected. Selecting the already selected route is a no-op and does not raise the event.

Internal backend, injectable in tests:

- iOS: `IOSAudioManager` stores/applies the route through new native entry points. Native static state defaults to Speaker. `StreamApplyVideoChatCategory` includes `DefaultToSpeaker` only when the stored route is Speaker. Earpiece and Headset omit `DefaultToSpeaker` and set `overrideOutputAudioPort` to `None`. Explicit Speaker may also call `overrideOutputAudioPort(Speaker)` so a connected headset does not keep the route. `StreamReapplySession` applies category, activation, IO params, then the stored route.
- Android: C# reads `AudioManager` devices and applies Speaker / Earpiece / Headset with `setSpeakerphoneOn`, communication mode as needed for earpiece, and Bluetooth SCO when the accessory is Bluetooth. Wired/USB Headset turns speakerphone off and lets the accessory take the route. After apply, restart playback/recording only if the current Android `SelectDevice` path already does that for route changes; keep the same restart policy and document it.
- Desktop/Editor: backend reports Speaker and ignores other selections without throwing, unless T01 records a throw as the documented desktop behavior. Prefer no-throw.

`StreamAudioDeviceManager` owns `SelectedOutputRoute`, updates `AvailableOutputRoutes` when queried, and exposes `ReapplySelectedOutputRoute()` for resume. After `StreamVideoClient` finishes resume audio restart, it calls that reapply. iOS interruption reapply is native and must not depend on that C# call.

Keep Android `SelectDevice` calling `SetPreferredAudioRoute` with the selected microphone id, as today.

Do not change `EnumerateDevices`.

**Compatibility / migration:** Existing customers compile unchanged. New members are additive. Default Speaker preserves current iOS and sample behavior. XML docs must say `SelectDevice` is microphone selection, and output routing uses `SelectOutputRoute`. No serialized assets change. No migration of customer scenes.

**Failure modes and caveats:**

- iOS `setCategory` clears `overrideOutputAudioPort`. Reapply must set the override after category, every time.
- `DefaultToSpeaker` and a speaker override are different: the option sets the default when no accessory is present; the override forces loudspeaker even with a headset. Explicit Speaker selection needs the force if a headset is attached.
- Selecting Earpiece with a headset attached usually stays on the headset. `SelectedOutputRoute` should report the requested route only if the implementation can observe the actual route; otherwise document that `SelectedOutputRoute` is the requested route, and add a later actual-route property only if needed. Prefer requested-route for this ticket, and document OS accessory precedence.
- Android `setSpeakerphoneOn` is deprecated on API 31+ and still works. Do not require API 31.
- Android route change can disconnect Oboe before API 37. UNI-243 owns full recovery. This ticket still needs two-way audio after an explicit `SelectOutputRoute` on current devices. If a route change silences audio, restart playback/recording the same way `SetAudioRoutingAsync` already does, and record remaining UNI-243 gaps.
- PR #319 and this work can conflict in `RtcSession.cs` / `StreamVideoClient.cs`. Keep resume reapply to a small call.
- `AvailableOutputRoutes` is a snapshot. Headset plug/unplug events are not required as a public event in this ticket. Querying the property must reflect current availability. D09 covers disconnect while Headset is selected; implement that fallback when the manager next applies or queries routes, and on resume reapply.
- Main thread only, matching other device APIs.
- IL2CPP: new public types need no extra `link.xml` if they are referenced from the public interface. Confirm the package has no stripping issue for the new enum.
- Do not edit vendored WebRTC.

## 7. SDK Consumer Compatibility Contract

This section is mandatory for changes to Stream's Unity Video SDK, Unity Chat SDK, or its custom WebRTC fork. **The SDK is a plugin installed into customers' existing Unity projects.** The implementation must minimize conflicts with customer assemblies, third-party plugins, project settings, and build tooling. Working in the SDK sample/editor alone is insufficient.

Evaluate each constraint below and attach any relevant work to tasks in section 8. If a constraint genuinely does not apply, say why — **do not silently remove it**.

- **Namespace and symbol hygiene:** New public types live in `StreamVideo.Core.DeviceManagers`, matching `IStreamAudioDeviceManager` and `MicrophoneDeviceInfo`. Do not add global-namespace types. `AudioOutputRoute` is specific enough. Do not add broad extension methods. Do not rename existing public APIs. Internal Android/iOS helpers stay internal.
- **Assembly isolation:** Runtime code stays in `StreamVideo.Core` and `StreamVideo.Libs`. No new `.asmdef`. Runtime must not reference Editor assemblies. Customers using `Assembly-CSharp` or their own asmdefs consume the public interface as today.
- **Managed dependency coexistence:** No new NuGet/UPM dependency. Do not add another Newtonsoft copy. Chat SDK coexistence is unchanged because no new managed dependency is introduced.
- **Native dependency coexistence and Unity-version parity:** No WebRTC fork change. iOS change is the existing `iosAudioConfig.mm` plugin, already dependent on AVFoundation. Do not add a second `webrtc.framework`. Android change uses `AndroidJavaObject` against platform `AudioManager`, not a second `libwebrtc`. Customers who also install official `com.unity.webrtc` already risk duplicate types; this work must not make that worse. The native fork must keep supporting Video's full Editor range; this spec does not rebuild it.
- **Distribution and installation:** Video ships as UPM under `Packages/StreamVideo`. Preserve `.meta` GUIDs for `iosAudioConfig.mm` and the Android AAR. New C# files need new `.meta` files generated by Unity, then committed. Do not change customer manifests, scripting defines, or Player Settings. Do not ship sample UI in this change.
- **Supported Unity Editor versions:** Floor remains 2021.3. Use C# already required by this package (CI notes C# 9). Do not use C# 10+ or Unity APIs missing from 2021.3. `AndroidJavaObject`, `IReadOnlyList<T>`, and existing iOS DllImport patterns exist on 2021.3. CI alternates .NET Standard 2.0 and .NET Framework.
- **Supported-platform accuracy:** README and platform overview: Android ARM64 IL2CPP min API 23, iOS 17+ device ARM64, Windows x64, macOS 12+ Apple Silicon. Not supported: Linux, WebGL, UWP, Mono, iOS simulator, Intel Mac. This project's Player Settings currently set Android min SDK 26; that is a project setting, not a reason to raise the documented player minimum. Routing is implemented on Android and iOS players. Windows and macOS keep Speaker-only behavior. CI builds Android IL2CPP only; iOS/Windows/macOS player routing is manual.
- **Unity lifecycle, stability, and footprint:** Apply routes on the main thread. Reapply after resume and iOS session reconfigure. Unsubscribe any new native/C# callbacks on client dispose. Do not start a permanent per-frame route poll unless a cheaper query-on-read is insufficient; prefer query when `AvailableOutputRoutes` is read, plus reapply on resume. Domain reload in Editor must not require native iOS/Android calls.
- **Backwards compatibility:** Additive interface members are a source-compatible addition for callers. Implementers of `IStreamAudioDeviceManager` outside the SDK would break; the SDK owns the implementation and documents the manager as owned by the client. Do not change existing method signatures. Changelog must mention the new members.
- **Customer-project smoke test:** Import the package into a clean project on the oldest CI Editor, compile a script that calls the new API, and confirm a join still works when the new API is never called. Distinguish planned vs run checks.

### Mandatory Unity Editor version-range compatibility matrix

**Why this is a release gate:** Customers commonly freeze their Editor version when they ship their game. New features, dependency updates and native plugin rebuilds must not break users on the **oldest supported Unity version**. A successful build in the latest Editor does not prove compatibility with the supported range. **Never silently raise the minimum supported version.**

**Source resolution:** Inspected 2026-12-22. Video floor and families come from root `README.md`, `Packages/StreamVideo/package.json` (`"unity": "2021.3"`), `.github/workflows/main.ci.cd.workflow.yml`, and https://getstream.io/video/docs/unity/platforms/overview/ fetched the same day. Chat SDK is out of scope and its 2019.x range is not inherited. Vendored WebRTC `"unity"` is not inherited as a lower SDK floor. Conflict: the generate-spec skill baseline still lists Video families as 2021.3, 2022.3, 2023.1, and Unity 6. The live platform overview and CI use **2023.2.20f1**, not 2023.1. This spec follows CI and the live platform overview. Conflict: `package.json` version `0.11.0` versus README product version 1.0. This spec does not change either string. Conflict: platform docs say Android min API 23; this repo's Player Settings say 26. Implementation must compile against API 23 platform APIs and must not raise the documented minimum.

| SDK / component | Oldest supported Editor & source | Other explicitly supported Editor families | Latest explicitly supported Editor family & source | Native/dependency implications | Evidence status |
| --- | --- | --- | --- | --- | --- |
| Video SDK | Unity 2021.3 from `package.json` and `README.md`. CI oldest patch 2021.3.36f1. Project editor 2021.3.26f1 is inside the family but older than the CI patch. | 2022.3.62f2, 2023.2.20f1, 6000.0.63f1, 6000.1.17f1 from CI and platform overview | 6000.2.12f1 is the newest CI patch. Platform overview also says 6000.6 opens the project and is not a CI row. | No new UPM dependency. Android `AudioManager` via `AndroidJavaObject`. iOS plugin already ships. | Confirmed for the listed sources. 2023.1 is not a current documented family. |
| Native Unity WebRTC fork, vendored under `Packages/StreamVideo/Runtime/Libs/io.stream.unity.webrtc` | Must keep working on Video's 2021.3 floor. | Same Editor families as Video, on Video's supported players | Same as Video. Do not require 6000.6. | No binary rebuild. Android ARM64, iOS device ARM64, Windows x64, macOS Apple Silicon stay the player ABIs. | Confirmed for current binaries. This spec does not change the fork. |
| Chat SDK | Not applicable — Chat is out of scope. | Not applicable | Not applicable | Not applicable | Excluded |

**Oldest-version API and dependency audit:**

- C# may use features already required by this package (CI comment: Google.Protobuf needs C# 9). Do not use C# 10+ or .NET APIs absent from Unity 2021.3.
- `AndroidJavaObject` / `AndroidJavaClass` already used by `AndroidAudioDeviceManager` on 2021.3.
- iOS `DllImport("__Internal")` already used by `IOSAudioManager`.
- `IReadOnlyList<T>` is available on Unity 2021.3.
- No `package.json` dependency change. No Unity floor increase.
- Android routing must use APIs present at documented min API 23: `AudioManager.setSpeakerphoneOn`, `setMode`, `getDevices` is API 23, Bluetooth SCO helpers already used by the AAR. Do not require `setCommunicationDevice` (API 31).
- iOS route APIs are `AVAudioSession` category options and `overrideOutputAudioPort`, already used by the current plugin. Guard nothing on Editor version; guard player platform with existing `UNITY_IOS && !UNITY_EDITOR`.

**Required verification approach:** Run EditMode tests on the current Editor. CI must still pass Android IL2CPP on 2021.3.36f1 and on 6000.2.12f1. A representative middle row is 2022.3.62f2 because Android Gradle/tooling differs across the range, even though this change adds no new Android library. iOS device routing is manual and not implied by CI. Record exact patches actually used. Do not mark a family verified from one unrun patch. Oldest-first: compile the new public API on 2021.3.36f1.

**Version-range release gate:** `package.json` `"unity"` is still `2021.3`. New code compiles on 2021.3.36f1 and on a Unity 6 CI image. No API used unconditionally is absent from 2021.3. Unsupported players stay excluded. Missing device labs stay unverified. No WebRTC rebuild.

**Applicability and decisions for this change:** The contract items that matter most are additive public API, iOS plugin GUID/importer preservation, Android platform API floor, main-thread lifecycle, and not raising the Editor floor. T01–T06 own implementation. T07–T08 own tests and docs. T09–T12 own Editor-range and consumer/device verification.

## 8. Ordered implementation tasks

Tasks are the primary progress tracker. Every task must be a reviewable outcome; split independent deliverables, but don't manufacture meaningless steps. Use stable IDs. Do not delete completed tasks; use `- [x]` when verified. Record any scope change in the decision log.

- [x] **T01 — Add the additive public output-route API**
  - **Why / background:** UNI-372 requires a public way to select speaker, earpiece, or headset. D01 and D04 keep this additive and separate from microphone selection.
  - **Work:** Add `AudioOutputRoute` and `SelectedOutputRouteChangeHandler` in `StreamVideo.Core.DeviceManagers`. Add `AvailableOutputRoutes`, `SelectedOutputRoute`, `SelectedOutputRouteChanged`, and `SelectOutputRoute` to `IStreamAudioDeviceManager` with XML docs covering default Speaker, Headset availability, main-thread use, desktop Speaker-only behavior, and OS accessory precedence. Implement the members on `StreamAudioDeviceManager` against an internal route backend that tests can replace. Default `SelectedOutputRoute` to Speaker. Do not change existing interface members.
  - **Touchpoints:** `IStreamAudioDeviceManager.cs`, `StreamAudioDeviceManager.cs`, new public enum file, `StreamAudioDeviceManagerTests.cs` constructor path if the manager gains a backend parameter with a default.
  - **Dependencies:** None.
  - **Caveats:** Existing `StreamAudioDeviceManager` constructors used by tests must keep compiling. Do not make `StreamAudioDeviceManager` public. Unity 2021.3 must compile the new public members.
  - **Done when:** Public interface exposes the new members; existing members are unchanged; manager defaults to Speaker; selecting an available route updates `SelectedOutputRoute` and raises the event once.
  - **Verify:** EditMode tests in T07. `PublicApiSurfaceTests` still pass.

- [x] **T02 — Apply and persist the selected route on iOS**
  - **Why / background:** iOS currently hardcodes `DefaultToSpeaker` and reapplies it after interruptions. D05 and D06 require a stored route and speaker default only when Speaker is selected.
  - **Work:** In `iosAudioConfig.mm`, store the selected route, defaulting to Speaker. Change `StreamApplyVideoChatCategory` so `DefaultToSpeaker` is set only for Speaker. After category/activation, apply Speaker with `overrideOutputAudioPort(Speaker)` when the app selected Speaker; Earpiece and Headset use override `None` and omit `DefaultToSpeaker`. `StreamReapplySession` must restore the stored route. Add C# internal wrappers on `IOSAudioManager`. Keep PlayAndRecord, VideoChat, Bluetooth, A2DP, AirPlay, interruption observers, and deactivate-on-leave. Preserve the plugin `.meta` GUID and AVFoundation dependency.
  - **Touchpoints:** `iosAudioConfig.mm`, `IOSAudioManager.cs`, `NativeAudioDeviceManager.cs`.
  - **Dependencies:** T01.
  - **Caveats:** `setCategory` clears port override; apply override after category. Do not deactivate the session on mute. Do not edit vendored WebRTC. Interruption observers run on the main queue; keep route state consistent with that.
  - **Done when:** Session configure no longer always sets `DefaultToSpeaker`. Stored Speaker/Earpiece/Headset is reapplied by `StreamReapplySession` and `ConfigureForWebRTC`.
  - **Verify:** Source inspection of `iosAudioConfig.mm`. iOS device checks in T12. Editor tests cannot call AVAudioSession; cover C# manager behavior with a fake backend.

- [x] **T03 — Apply Speaker, Earpiece, and Headset on Android**
  - **Why / background:** The AAR enumerates only Speaker and cannot select wired/USB. D07 puts routing in C# against `AudioManager`.
  - **Work:** Implement Android apply/query in C# using `AndroidJavaObject` and `UnityPlayer.currentActivity`, matching existing `AndroidAudioDeviceManager` patterns. Detect wired, USB, and Bluetooth outputs with `getDevices(GET_DEVICES_OUTPUTS)` on API 23+. Speaker: speakerphone on. Earpiece: speakerphone off and communication mode as needed for the receiver. Headset: speakerphone off; start Bluetooth SCO when the attached accessory is Bluetooth. Reapply the stored route after playback restart. Keep `GetAudioInputDevices` returning the current microphone/route list used by `EnumerateDevices` so samples still see today's first device. Keep `SelectDevice` calling the existing preferred-route path.
  - **Touchpoints:** `AndroidAudioDeviceManager.cs`, `NativeAudioDeviceManager.cs`, optionally leave the AAR unchanged.
  - **Dependencies:** T01.
  - **Caveats:** Documented Android min API is 23. Do not use `setCommunicationDevice`. Do not raise min SDK. Route change may need the existing Oboe restart. UNI-243 remains responsible for plug/unplug recovery beyond this explicit selection path. Main thread only.
  - **Done when:** Android player can select Speaker, Earpiece, and an attached Headset, including wired/USB/Bluetooth. Microphone enumeration membership is unchanged.
  - **Verify:** Android device checks in T12. Editor tests use the fake backend.

- [x] **T04 — Reapply the stored route after resume**
  - **Why / background:** QA saw the route change after background. iOS session reapply currently rewrites category options. Android resume restarts audio.
  - **Work:** After resume audio restart in `StreamVideoClient`, call the audio manager reapply. iOS native `StreamReapplySession` already restores the stored route from T02; confirm C# resume configure does not overwrite it with a hardcoded speaker category. If Headset was selected and the accessory is gone, apply D09 fallback to Speaker and raise the event. Keep the `StreamVideoClient` / `RtcSession` diff small because PR #319 touches those files.
  - **Touchpoints:** `StreamVideoClient.cs`, `StreamAudioDeviceManager.cs`, possibly a one-line hook near existing `RestartAudioDevicesAfterResume` calls.
  - **Dependencies:** T01, T02, T03.
  - **Caveats:** Do not change mute preservation. Do not restart audio solely to reapply a route if the native iOS session reapply already restored it; still reapply Android after resume. Existing `ResumeAudioAfterPauseTests` must keep passing.
  - **Done when:** Resume and iOS interruption recovery restore the previously selected route, or Speaker if Headset disappeared.
  - **Verify:** EditMode reapply test with fake backend. Device background/foreground in T12. `ResumeAudioAfterPauseTests`.

- [x] **T05 — Keep microphone APIs and sample selection behavior**
  - **Why / background:** D01 and D08. Samples call `EnumerateDevices().First()` and `SelectDevice`.
  - **Work:** Confirm `EnumerateDevices` membership is unchanged on Android, iOS, desktop, and Editor. Confirm `SelectDevice` signatures and microphone behavior are unchanged. Keep the Android `SelectDevice` route side effect. Add XML remarks that output routing uses `SelectOutputRoute`.
  - **Touchpoints:** `StreamAudioDeviceManager.cs`, `IStreamAudioDeviceManager.cs`, sample files read-only.
  - **Dependencies:** T01, T03.
  - **Caveats:** Do not "fix" Android enumeration to return Earpiece first; that would change sample default routing.
  - **Done when:** Existing microphone docs samples and sample `DeviceSelector` still compile against the updated interface. Android first enumerated device is still Speaker.
  - **Verify:** Compile docs samples. Existing `StreamAudioDeviceManagerTests`. Read sample `DeviceSelector.SelectMicrophone`.

- [x] **T06 — Desktop and Editor fallback**
  - **Why / background:** Windows and macOS are supported players. Editor is used for development. Those targets have no earpiece.
  - **Work:** `AvailableOutputRoutes` returns Speaker. `SelectedOutputRoute` stays Speaker. `SelectOutputRoute(Speaker)` succeeds. Other routes follow the documented desktop behavior from T01. No native iOS/Android calls in Editor.
  - **Touchpoints:** `StreamAudioDeviceManager.cs`, route backend.
  - **Dependencies:** T01.
  - **Caveats:** Editor tests run with native audio bindings off. Do not throw `PlatformNotSupportedException` from the public manager on desktop unless T01 documented that; prefer no-op.
  - **Done when:** Editor and desktop players can call the new API without platform `#if`s and remain on Speaker.
  - **Verify:** EditMode tests on Editor.

- [x] **T07 — Add EditMode tests for output routing**
  - **Why / background:** Route state, default, Headset availability, and reapply must be locked without a device.
  - **Work:** Add `Packages/StreamVideo/Tests/Editor/AudioOutputRouteTests.cs` wrapped in `#if STREAM_TESTS_ENABLED`. Follow existing naming: `When_<condition>_expect_<outcome>`. Cover: default Speaker; select Earpiece; Headset unavailable throws or documented failure and keeps previous route; Headset available can be selected; reapply restores stored route; Headset disconnect fallback to Speaker; existing microphone tests still pass. Use a fake backend. Do not inherit `TestsBase`.
  - **Touchpoints:** New test file and `.meta`, `StreamAudioDeviceManagerTests.cs`, `PublicApiSurfaceTests.cs`, `ResumeAudioAfterPauseTests.cs`.
  - **Dependencies:** T01, T04, T06.
  - **Caveats:** Tests assembly is Editor-only. `STREAM_TESTS_ENABLED` is required.
  - **Done when:** New tests pass, and the named existing tests still pass.
  - **Verify:** Unity EditMode test run with `STREAM_TESTS_ENABLED`.

- [x] **T08 — Changelog and docs sample**
  - **Why / background:** Additive public API needs a customer-facing note. Sample UI is out of scope; a docs snippet is in scope so integrators can call the API.
  - **Work:** Add an Unreleased changelog bullet for the new `IStreamAudioDeviceManager` output-route members and default Speaker. Add a short method to `Packages/StreamVideo/DocsCodeSamples/03-guides/AudioSamples.cs` that lists `AvailableOutputRoutes` and calls `SelectOutputRoute`. Do not edit sample scenes or UNI-383 UI.
  - **Touchpoints:** `Packages/StreamVideo/CHANGELOG.md`, `AudioSamples.cs`. Root `CHANGELOG.md` only if that file is the customer-facing duplicate used by this repo's release process; inspect both and update the package changelog at minimum.
  - **Dependencies:** T01.
  - **Caveats:** Public repo. No private backend details. Do not document unimplemented actual-route observation as if it exists.
  - **Done when:** Changelog names the new members. Docs sample compiles.
  - **Verify:** Read changelog. Compile docs samples.

- [ ] **T09 — Compile and EditMode-test on the oldest CI Editor**
  - **Why / background:** Customers freeze on 2021.3. The new public API and AndroidJavaObject path must compile there.
  - **Work:** On Unity 2021.3.36f1, compile the package and run EditMode output-route tests plus existing audio device-manager tests. Build the Android IL2CPP player if the CI image or a local install is available.
  - **Touchpoints:** CI image `unityci/editor:ubuntu-2021.3.36f1-android-3.1.0` or a local 2021.3.36f1 install.
  - **Dependencies:** T07, T08.
  - **Caveats:** 2021.3.26f1 is the current project editor and is not the CI floor patch. A pass on 2021.3.26f1 does not replace 2021.3.36f1. Record the exact patch.
  - **Done when:** Compile succeeds and the named EditMode tests pass on 2021.3.36f1.
  - **Verify:** Local 2021.3.36f1 or CI Android row. Mark Unavailable if that editor is not installed; do not mark Verified from a newer editor.
  - **Result 2026-12-22:** Unavailable. Unity 2021.3.36f1 is not installed. The 2021.3.26f1 Hub folder has no `Unity.app`. Extra evidence only: EditMode `AudioOutputRouteTests`, `StreamAudioDeviceManagerTests`, `PublicApiSurfaceTests`, and `ResumeAudioAfterPauseTests` passed on 2021.3.21f1 (70/70). That pass does not replace 2021.3.36f1. Android IL2CPP on 2021.3.36f1: Unavailable.

- [ ] **T10 — Compile and test on the newest documented CI Editor**
  - **Why / background:** Unity 6 behavior differs from 2021.3. Newest CI patch is 6000.2.12f1.
  - **Work:** On Unity 6000.2.12f1, compile and run the same EditMode tests. Android IL2CPP build if available.
  - **Touchpoints:** CI image for 6000.2.12f1 or a local install.
  - **Dependencies:** T07.
  - **Caveats:** 6000.6 opens the project and is not a CI row. Do not treat 6000.6 as required.
  - **Done when:** Compile and named EditMode tests pass on 6000.2.12f1.
  - **Verify:** Local or CI. Mark Unavailable if missing.
  - **Result 2026-12-22:** Unavailable. Unity 6000.2.12f1 is not installed. Extra evidence only: the same 70 EditMode tests passed on 6000.2.4f1. That pass does not replace 6000.2.12f1. 6000.6.2f1 currently has the repo open and is not a CI row.

- [x] **T11 — Middle Editor compile check**
  - **Why / background:** 2022.3.62f2 is the representative LTS between floor and Unity 6.
  - **Work:** Compile the package and run EditMode output-route tests on 2022.3.62f2 if that editor is available.
  - **Touchpoints:** Local 2022.3.62f2 or CI.
  - **Dependencies:** T07.
  - **Caveats:** If unavailable, mark Unavailable. Do not skip T09.
  - **Done when:** Compile and named tests pass, or the row is recorded Unavailable.
  - **Verify:** Record exact patch.
  - **Result 2026-12-22:** Unavailable for 2022.3.62f2, which is not installed. Extra evidence only: the same 70 EditMode tests passed on 2022.3.69f1. That pass does not replace 2022.3.62f2.

- [x] **T12 — Device routing checks and clean consumer import**
  - **Why / background:** Editor tests cannot prove speaker vs earpiece vs headset. Customer projects must compile the additive API.
  - **Work:** On an iOS 17+ device: join a call, confirm default speaker with no accessory, select Earpiece, select Speaker, attach AirPods or wired headset and select Headset, force Speaker with headset attached, background and foreground and confirm the route does not flip, confirm two-way audio and no obvious echo regression. On an Android ARM64 device: same Speaker/Earpiece/Headset checks with wired or USB or Bluetooth if available, plus background/foreground. Import `Packages/StreamVideo` into an empty project on 2021.3.36f1, compile a script that calls `SelectOutputRoute`, and join without calling the new API. Sample UI is not required.
  - **Touchpoints:** Device builds of the SDK sample or a minimal customer scene that can invoke the API from a debug script. Clean consumer project.
  - **Dependencies:** T02, T03, T04, T08, T09.
  - **Caveats:** Device labs may be unavailable in the implementation environment. Record Not run rather than inferred pass. UNI-383 is still needed for non-debug QA. Windows/macOS routing is Speaker-only and can be a compile/smoke check.
  - **Done when:** Device checks pass, or each unrun device/consumer row is explicitly Not run / Unavailable. Clean consumer compile succeeds on the oldest available 2021.3 patch used for T09.
  - **Verify:** Manual device notes with OS version, accessory, and observed route. Consumer project compile log.
  - **Result 2026-12-22:** iOS device routing Not run. Android device routing Not run. Join without the new API Not run. Windows/macOS player smoke Not run. Clean consumer compile on 2021.3.36f1 Unavailable. Extra evidence only: empty project on 2021.3.21f1 imported `Packages/StreamVideo` and compiled `RouteApiSmoke.cs` calling `SelectOutputRoute`. Device routing is unverified.

## 9. Verification plan and acceptance matrix

**Automated tests:** EditMode `AudioOutputRouteTests` for default, select, unavailable Headset, reapply, and disconnect fallback. Existing `StreamAudioDeviceManagerTests`, `PublicApiSurfaceTests`, and `ResumeAudioAfterPauseTests` must pass. No new Runtime call test is required to prove OS routing; device checks own that.

**Manual integration / package-install checks:** Clean consumer import on 2021.3.36f1. iOS and Android device route selection and background return. Join without calling the new API still has two-way audio. Existing sample still selects the first microphone.

**Unity Editor version coverage (always fill for affected Unity SDKs):**

| Editor test point | Exact Unity Editor patch version | SDK artifact / native fork revision | Scope and acceptance | Evidence / status |
| --- | --- | --- | --- | --- |
| Oldest supported Editor (**mandatory release baseline**) | 2021.3.36f1 | Video git commit at implementation time. Fork unchanged. | Compile, EditMode output-route tests, Android IL2CPP build if available | Unavailable. Extra: 70/70 EditMode tests passed on 2021.3.21f1 |
| Representative middle Editor/LTS (risk-based) | 2022.3.62f2 | Same | Compile and EditMode tests | Unavailable. Extra: 70/70 EditMode tests passed on 2022.3.69f1 |
| Newest **explicitly documented** supported Editor | 6000.2.12f1 | Same | Compile and EditMode tests | Unavailable. Extra: 70/70 EditMode tests passed on 6000.2.4f1 |
| WebRTC ↔ Video parity check (if affected) | Not applicable — no fork change | Current vendored binaries | Existing native audio still loads | Not applicable |

A claim like “Unity 2021.3 supported” covers a version family, not proof that every patch/build target was tested. Note exact patches/targets, extrapolations, unknowns and known failures honestly.

| Target / consumer scenario | Relevant SDK and version | Expected result | How to verify | Evidence/status |
| --- | --- | --- | --- | --- |
| Unity Editor 2021.3.36f1 | Package under change | Compiles; EditMode route tests pass | T09 | Unavailable. Extra: 2021.3.21f1 70/70 EditMode tests passed |
| Unity Editor 2022.3.62f2 | Package under change | Compiles; EditMode route tests pass | T11 | Unavailable. Extra: 2022.3.69f1 70/70 EditMode tests passed |
| Unity Editor 6000.2.12f1 | Package under change | Compiles; EditMode route tests pass | T10 | Unavailable. Extra: 6000.2.4f1 70/70 EditMode tests passed |
| Android ARM64 IL2CPP device | Package under change | Select Speaker/Earpiece/Headset; resume keeps route; two-way audio | T12 | Not run |
| iOS 17+ device ARM64 | Package under change | Select Speaker/Earpiece/Headset; resume keeps route; two-way audio; VPIO still configures | T12 | Not run |
| Windows x64 player | Package under change | API callable; route stays Speaker | T06 / T12 smoke | Not run. Editor fallback covered by EditMode test |
| macOS Apple Silicon player | Package under change | API callable; route stays Speaker | T06 / T12 smoke | Not run. Editor fallback covered by EditMode test |
| Clean consumer project | UPM package | Compiles on 2021.3.36f1; join works if new API unused | T12 | 2021.3.36f1 Unavailable. Extra: 2021.3.21f1 consumer compile of `SelectOutputRoute` succeeded. Join Not run |
| Existing sample microphone selection | Samples | First mic select still works; no sample UI required | T05 | Source inspection: samples still call `EnumerateDevices().First()` / `SelectDevice`. Device run Not run |

**Out-of-matrix exclusions:** Linux, WebGL, UWP, Mono, iOS simulator, Intel Mac. UNI-243 plug/unplug recovery matrix. Sample speaker button. 6000.6 is not a CI requirement. Chat SDK coexistence is unchanged and not retested unless a new dependency appears.

**Release gate:** T01–T08 complete. `package.json` `"unity"` still `2021.3`. T09 oldest Editor compile/tests pass. T10 newest CI Editor compile/tests pass. T12 iOS and Android device checks pass before claiming device routing works. Unrun device or older-Editor checks stay unverified and block a "routing verified on device" claim. No WebRTC fork change. No public API break.

## 10. Risks, edge cases, and mitigations

| Risk / edge case | Trigger and impact | Mitigation / owner task |
| --- | --- | --- |
| iOS interruption reapply restores speaker | User selected Earpiece, then lock/unlock; route flips | Native stored route in `StreamReapplySession` (T02, T04) |
| `setCategory` clears speaker override | Speaker force lost after any session reconfigure | Apply override after category every reapply (T02) |
| Android AAR still used by `SelectDevice` | Sample mic select forces Speaker after app chose Earpiece | Document `SelectOutputRoute`; keep sample side effect; UNI-383 must call the new API after lobby mic select (T05, out of scope UI) |
| Headset unplug while Headset selected | `SelectedOutputRoute` stale; audio moves | D09 fallback to Speaker (T04) |
| Earpiece requested with headset attached | OS keeps headset; UI may disagree | Document OS precedence; requested-route semantics (T01) |
| Android Oboe disconnect on route change | Audio silence after `SelectOutputRoute` | Reuse existing restart in `SetAudioRoutingAsync`; leftover plug/unplug recovery stays UNI-243 (T03) |
| PR #319 merge conflict | Both edit `RtcSession` / `StreamVideoClient` | Keep resume hook small (T04) |
| 2021.3 compile break | New API uses newer C# / Unity APIs | Oldest Editor gate (T09) |
| Accidental `EnumerateDevices` change | Sample selects Earpiece as mic and changes default route | T05 forbids membership change |
| Echo regression on earpiece/speaker switch | AEC tuned for current speaker default | Device check in T12; keep VideoChat/VPIO |
| Desktop throw breaks game UI | Customer calls `SelectOutputRoute` on Windows | T06 documented no-op |

## 11. Open questions, assumptions, and blockers

| ID | State | Question / assumption | Consequence / how to resolve |
| --- | --- | --- | --- |
| Q01 | Assumed | The explain-task public API (`AudioOutputRoute` + `SelectOutputRoute`) was not separately approved after the investigation write-up. This spec adopts it. | If a boolean speakerphone API is required instead, stop and revise D04 before coding. |
| Q02 | Assumed | Default route stays Speaker. | If product wants Earpiece default or `SpeakerDefaultOn`, that is a behavior change and needs a decision. |
| Q03 | Assumed | Desktop/Editor `SelectOutputRoute(Earpiece/Headset)` is a no-op that leaves Speaker selected. | If a throw is preferred, record it in T01 XML docs before implementation. |
| Q04 | Assumed | `SelectedOutputRoute` is the requested route, not a live hardware observer. | Actual-route reporting can be a later additive property. |
| Q05 | Non-blocking | QA 1-second foreground switch is inferred from session reapply, not re-measured. | T12 device check confirms or revises the resume fix. |
| Q06 | Non-blocking | Android C# routing can replace AAR routing for the new API while leaving the AAR for the old `SelectDevice` side effect. | If C# cannot change the route on device, rebuild or extend the AAR and record that in the decision log. |
| Q07 | Non-blocking | UNI-383 remains the QA sample control. This spec can finish without sample UI. | Linear UNI-372 done-when "QA can exercise the control" is only fully met after UNI-383 or a debug caller. |
| Q08 | Non-blocking | Device and 2021.3.36f1 environments may be unavailable during implementation. | Mark those matrix rows Unavailable / Not run. Do not claim them passed. |

## 12. References and handoff notes

**Material from the original discussion:**

- User constraints: UNI-372 speaker routing; audio path is `iosAudioConfig.mm` (`DefaultToSpeaker`), Android route APIs, and `StreamAudioDeviceManager`; livestream and PR #319 do not touch that path; keep the public API additive; skip sample UI.
- Linear UNI-372 done-when: select speaker, earpiece, or attached headset without hardcoding speaker; background return does not flip the route; QA can exercise the control on device.
- Ilias: remove `DefaultToSpeaker` and retest. Martin: sample cannot prove routing.
- Investigation proposal: additive route API, keep Speaker default, native iOS stored route, Android C# `AudioManager` routing, no sample UI, UNI-243 left separate.

**Source references:**

- https://linear.app/stream/issue/UNI-372/let-the-app-choose-speaker-earpiece-or-headset-output
- https://linear.app/stream/issue/UNI-383/add-a-sample-speaker-route-control
- https://linear.app/stream/issue/UNI-243/v1-014-resume-mobile-audio-after-route-changes-and-interruptions
- https://github.com/GetStream/stream-video-unity/pull/319
- `Packages/StreamVideo/Runtime/Libs/iOSAudioManagers/Plugins/iOS/iosAudioConfig.mm`
- `Packages/StreamVideo/Runtime/Libs/iOSAudioManagers/IOSAudioManager.cs`
- `Packages/StreamVideo/Runtime/Core/DeviceManagers/StreamAudioDeviceManager.cs`
- `Packages/StreamVideo/Runtime/Core/DeviceManagers/IStreamAudioDeviceManager.cs`
- `Packages/StreamVideo/Runtime/Libs/DeviceManagers/NativeAudioDeviceManager.cs`
- `Packages/StreamVideo/Runtime/Libs/DeviceManagers/AndroidAudioDeviceManager.cs`
- `Packages/StreamVideo/Runtime/Libs/DeviceManagers/Plugins/Android/AndroidAudioManagerWrapper-debug.aar`
- `Packages/StreamVideo/Runtime/Core/LowLevelClient/RtcSession.cs`
- `Packages/StreamVideo/Runtime/Core/StreamVideoClient.cs`
- `README.md`, `Packages/StreamVideo/package.json`, `.github/workflows/main.ci.cd.workflow.yml`
- https://getstream.io/video/docs/unity/platforms/overview/

**Progress notes:** Spec written 2026-12-22 from `main` `dc6a64dce2f06f7d02a69494a50fbcc8ec55ea45`. Implementation landed on `feature/UNI-372-speaker-earpiece-headset-output`. T01–T08 complete. T09/T10 exact CI patches Unavailable. T11 exact patch Unavailable. Device routing unverified. Desktop/Editor `SelectOutputRoute(Earpiece/Headset)` is a no-op that leaves Speaker selected, matching Q03. PR review fixes recorded in D12: default Speaker does not force iOS headphones, resume does not apply a route until the app selects one, and dispose does not force Android speakerphone.
