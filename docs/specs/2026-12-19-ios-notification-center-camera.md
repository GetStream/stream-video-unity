# Keep iOS camera video through Notification Center when the camera can continue

> **Status:** Complete — Class C (OS camera interruption confirmed on iOS 27.2.1; runtime pause-deferral unchanged; changelog & UNI-345 updated; tracked under [UNI-364](https://linear.app/stream/issue/UNI-364/clarify-ios-notification-center-camera-lifecycle-contract-and-verify))
> **Created/updated:** 2026-12-19
> **Repository / scope:** Stream Video for Unity (`Packages/StreamVideo`). No Chat SDK change. Native WebRTC fork change only if later evidence shows Unity `WebCamTexture` / capture cannot recover without it. Swift SDK comparison is evidence only; do not modify `stream-video-swift`.
> **Source snapshot:** Branch `throwaway/stress-test-20261219-2126`, commit `e3e23f4034aa2f089b913b3e228080c99379ea8a`, package `io.getstream.video` `0.11.0`. Inspected 2026-12-19. Device evidence came from an iPhone 12 on iOS 27.2.1 running a development player built with Unity `2021.3.26f1`. Swift comparison used sibling repo `stream-video-swift` on `develop` at `a7a926f50630f181fef2f1cb82c60a0be30c3173`.
> **Deliverable:** A recorded, evidence-backed account of the Notification Center video break, a device classification of lifecycle and camera availability, and either a bounded iOS publishing fix or a documented OS limitation. Public APIs stay unchanged.
> **Intended reader:** A developer or AI agent who has **not** read the original discussion.

> **Handoff rule:** This spec is the authoritative record of the agreed scope, background, decisions, and completion criteria. Read it completely before editing code. Do not assume undocumented context. Record material changes to the plan and the reasons in the decision log. Check off a task only when its acceptance and verification conditions pass.

## 1. Outcome and definition of done

**Goal:** Decide, from device evidence, whether fully opening iOS Notification Center during a Unity video call should keep publishing camera video. If the camera can still produce frames, keep publishing without a Unity pause, video mute, or camera restart. If iOS takes the camera away, keep the current suspend-and-recover contract and correct the changelog so it no longer claims Notification Center always keeps video.

**User/customer impact:** A customer in a Unity call who swipes down from the left edge to check notifications currently sees published video stop. Control Center, opened from the opposite top edge, no longer does this after UNI-345. The other participant sees the camera mute or freeze until Notification Center is dismissed. Recovery after dismiss already happens on the inspected device; the break is during the overlay.

**Definition of done:**

- Native lifecycle and camera-availability evidence for Control Center and Notification Center is recorded in this spec, with secrets and call identifiers omitted.
- The Notification Center path is classified as: keep publishing, or OS camera loss with recover-on-dismiss.
- If keep publishing is required, a physical iPhone call shows live remote video through a fully opened Notification Center, Control Center still works, and lock/Home still suspend video and recover.
- If OS camera loss is confirmed, changelog and UNI-345 wording no longer claim Notification Center always keeps video, and dismiss still restores video.
- No public API, package layout, Unity floor, or default `voip` background-mode change.
- Device logs that contain tokens, SDP, or credentials are never committed.

## 2. Problem statement and full background

### Current behavior / problem

UNI-345 / [PR #305](https://github.com/GetStream/stream-video-unity/pull/305) deferred Unity’s iOS player pause until `applicationDidEnterBackground` while a camera track is publishing. The intended result was live camera video through Control Center and Notification Center.

On 2026-12-19 a tester reported:

- Swiping from the top no longer breaks video transmission. On a Face ID iPhone this is the Control Center edge.
- Swiping down on the left side, which opens Notification Center, still breaks video transmission.

Confirmed from the live Unity session log on the iPhone 12, iOS 27.2.1, during an active joined call with camera publishing:

1. After join, local heartbeats continued and publisher encode stayed near 30 fps with `paused=0`.
2. Opening the overlay that the tester identified as Notification Center produced `ADBTEST event name=pause value=1` and `[Stream Video] [Mute] Sending Video muted=True`.
3. Unity’s player loop stopped for the overlay. One hold lasted about 8 seconds; the SFU health monitor later logged that it had not run for 8.7 seconds.
4. Dismissing the overlay produced `pause value=0` and `Sending Video muted=False`. Video recovered. The call did not stay broken.
5. The same session recorded four pause/mute pairs between 21:53:51 and 21:55:15 local time. No `paused=1` heartbeat was written during the holds, which is expected because `Update` does not run while Unity is paused.

The exported player used for that session contains the UNI-345 patch in `UnityAppController.mm`: pause is deferred on `applicationWillResignActive` while `StreamVideoHasCameraPublisher()` is true, and the deferred pause is applied in `applicationDidEnterBackground`.

Not captured in that session: native `applicationDidEnterBackground` / `sceneDidEnterBackground` lines, and `AVCaptureSession` interruption reasons. Those remain required evidence.

### Expected behavior

While the app remains able to capture camera frames:

- Control Center must keep publishing live video.
- Notification Center must keep publishing live video.
- The other participant must see moving video, not a mute or a frozen last frame.
- Focus-loss callbacks may still fire. `OnApplicationPause(true)` must not fire for a foreground overlay that does not take the camera.

When iOS actually backgrounds the app or interrupts camera access:

- Video publishing suspends.
- Audio may continue under the current background-audio contract.
- Returning to the foreground restores video.

Lock and Home must still suspend video. The opt-out define `STREAM_VIDEO_DISABLE_IOS_CAMERA_PAUSE_DEFERRAL` must still restore Unity’s original pause timing.

### How we arrived at this plan

1. Before UNI-345, Unity paused on `applicationWillResignActive`. That fires for Control Center, Notification Center, permission alerts, and real backgrounding. The pause stopped the player loop, and `StreamVideoClient.ApplyMobileApplicationPause(true)` suspended publisher video. `StreamVideoDeviceManager` then stopped `WebCamTexture` because `IsPublisherVideoPublished` became false.
2. UNI-345 kept focus delivery immediate and deferred Unity’s original pause until background entry, only while a camera publisher exists. Changelog text says Control Center or Notification Center keeps Unity running when the overlay leaves the app in the foreground, and that video can still stop if iOS backgrounds the app or interrupts camera access.
3. PR #305 reported a signed iPhone 12 / iOS 27.2.1 check in which the second client saw live motion through both Control Center and Notification Center. The 2026-12-19 tester report and session log contradict the Notification Center half of that claim. Possible explanations that were not yet distinguished: the earlier check did not fully open Notification Center; iOS 27 backgrounds only a fully opened Notification Center; or the later build/session differed.
4. An Apple Developer Forums report from September 2026 says that on iOS 27, fully opening Notification Center sends `didEnterBackground`, while Control Center still only resigns active. iOS 26 comparisons in that report did not background. This matches the tester’s Control Center versus left-edge split, but it was not confirmed with native logs on the Unity player.
5. Swift SDK comparison on 2026-12-19: Swift never special-cases either overlay. It ignores `willResignActive`, treats only `didEnterBackground` as background, and SFU-mutes video on background only when `AVCaptureSession.isMultitaskingCameraAccessSupported` is false. Capture is not stopped for that mute. The Swift demo declares `voip`; the Unity SDK adds `audio` and explicitly does not add `voip`.
6. JavaScript and Android SDKs were not inspected. The user stopped the comparison after Swift.

### Why this matters for downstream Unity customers

Customers ship this SDK inside existing Unity games and apps. Checking notifications during a call is a normal phone gesture. A video mute, frozen remote picture, or camera restart is visible to every other participant. The current changelog tells customers Notification Center is already safe. If iOS 27 backgrounds that overlay, the documented contract is wrong. Any fix must remain a guest in the customer’s Xcode project: no silent `voip` addition, no public API change, and no pause-timing change outside camera publishing except the already documented UNI-345 behavior.

## 3. Scope and non-goals

**In scope**

- iOS player camera publishing while a call is joined and the local camera is on.
- Control Center, Notification Center, lock, and Home as lifecycle stimuli.
- The existing UNI-345 pause-deferral patch, `StreamVideoHasCameraPublisher`, `OnApplicationPause` video suspend, and camera stop/restart on suspend.
- Changelog accuracy for this overlay behavior.
- Device classification on a physical iPhone. iOS 17+ is the documented player floor; the reported break is on iOS 27.2.1.
- Conditional runtime change only after T01–T04 classify the failure.

**Out of scope**

- Adding `voip` to `UIBackgroundModes` by default.
- Background camera publishing after Home or lock.
- Android, Windows, macOS, Editor Play Mode.
- JavaScript / Android SDK comparison unless a later session explicitly requests it.
- Changing public mute APIs, participant events, or SFU protocol.
- Editing `Packages/StreamVideo/Runtime/Libs/io.stream.unity.webrtc` in this repository first. If a native WebRTC change later proves necessary, land it in the WebRTC fork, then copy `Runtime/` over the vendored package. Do not replace that package’s `package.json`, README, changelog, license, or third-party notices. Do not copy Editor `.meta` files.

**Must preserve**

- Public and protected APIs, namespaces, assembly names, and serialized sample data.
- Current background contract: video publishing pauses while the app is backgrounded unless a later explicit product decision changes that. Camera video in the background is not a supported default.
- Background audio keep-alive, mute preservation, and resume recovery already documented in the unreleased changelog.
- `STREAM_VIDEO_DISABLE_IOS_CAMERA_PAUSE_DEFERRAL` opt-out.
- Lock/unlock video suspend and restore.
- **Unity Editor support floor and documented range:** minimum Unity **2021.3** (`Packages/StreamVideo/package.json` and root `README.md`). Documented/tested families: 2021.3, 2022.3, 2023.2 in CI, Unity 6 (`6000.0`, `6000.1`, `6000.2`; `6000.6` opens). Platform overview: https://getstream.io/video/docs/unity/platforms/overview/. Customers may be pinned to 2021.3. Do not raise the floor.

## 4. Decisions, rationale, and alternatives

| ID | Decision (confirmed/provisional) | Why / evidence | Alternatives rejected and why |
| --- | --- | --- | --- |
| D01 | Confirmed: Notification Center breaking video is not accepted as “already fixed.” | UNI-345 and the changelog include Notification Center. The 2026-12-19 session log shows pause + video mute. | Treating the remaining break as expected without evidence. |
| D02 | Confirmed: do not implement a keep-alive change until native lifecycle and camera-availability evidence exist. | Pause is confirmed. `didEnterBackground` and camera interruption are inferred, not logged. | Guessing the iOS 27 forum report is sufficient and changing pause policy immediately. |
| D03 | Provisional recommendation: adapt Swift’s split. Ignore inactive overlays. React to background only when capture cannot continue. | Swift `StreamAppStateAdapter` ignores `willResignActive`. `ApplicationLifecycleVideoMuteAdapter` mutes on background only without multitasking camera access. | Copying Swift demo `voip` into Unity. The Unity changelog explicitly does not add `voip`. |
| D04 | Confirmed: do not add `voip` by default as the Notification Center fix. | `Packages/StreamVideo/CHANGELOG.md` and `IosAudioBackgroundMode` add `audio` only. Apple ties iPhone multitasking camera access to `voip` plus an iOS 18+ link, or a special entitlement. | Using `voip` to keep the camera alive in background. That is a product/capability change, not this overlay bug. |
| D05 | Provisional: if camera frames continue under Notification Center, keep Unity running and do not suspend publisher video. | The current break is Unity pause plus `SetPublisherVideoSuspended(true)`, which stops `WebCamTexture`. | Only skipping the SFU mute while still pausing Unity. UNI-345 already established that a paused player cannot deliver frames. |
| D06 | Provisional: if iOS interrupts the camera, keep suspend-and-recover and fix the docs. | Apple prohibits camera use in background unless multitasking camera access applies. Publishing a dead camera is not useful. | Pretending video is live while the capture session is interrupted. |
| D07 | Confirmed: JavaScript and Android comparison is deferred. | User stopped after Swift. | Claiming cross-SDK consensus. |
| D08 | Confirmed: no public API change. | Overlay handling is lifecycle internals. | Adding a customer-facing “keep video in Notification Center” setting before evidence exists. |
| D09 | Confirmed (T04): **Class C — OS camera loss; keep existing OS-version-agnostic UNI-345 pause deferral unchanged and update changelog / UNI-345 wording.** | On iPhone 12 / iOS 27.2.1 (`isMultitaskingCameraAccessSupported = false`), iOS fires `AVCaptureSessionWasInterruptedNotification` (`reason = 1: VideoDeviceNotAvailableInBackground`) ~70 ms after `sceneWillResignActive` — while Unity is still unpaused (`unityPaused = 0`) and ~2.1 s before `sceneDidEnterBackground`. Withholding Unity pause and `WebCamTexture.Stop()` for 6 s after `applicationDidEnterBackground` (`delay_pause` probe) still left `AVCaptureSession` stopped and interrupted (`running = 0, interrupted = 1`) for the entire hold. Meanwhile Control Center stayed foreground-inactive with zero camera interruption (~30 fps continuous), and dismissing Notification Center or returning from Home cleanly restored ~30 fps video. Keeping the existing OS-version-agnostic pause deferral preserves live video on Control Center and on any iOS version where overlays remain foreground-inactive without camera interruption, while cleanly suspending/muting and recovering whenever iOS backgrounds the app and revokes the camera. | Skipping pause on `didEnterBackground` (camera is already interrupted by the OS, would risk Metal background GPU faults or frozen frames, and breaks Home/lock separation); adding `voip` by default (forbidden by D04); adding iOS-version-specific hacks (unsafe across iOS 17–27+). |

## 5. Repository context and existing implementation

**Relevant components and paths**

| Repository / file / symbol | Current role and behavior | Planned change / reason |
| --- | --- | --- |
| `Packages/StreamVideo/Editor/Ios/IosCameraPausePostprocessor.cs` | After an iOS export, patches `Classes/UnityAppController.mm`. While a camera publisher exists, defers Unity pause until `applicationDidEnterBackground`. | Discovery first. If T04 chooses keep-publishing, this patch is the likely place to stop treating Notification Center’s background callback as a full pause. Must still recognize Unity 2021.3 through Unity 6 trampolines. |
| `Packages/StreamVideo/Runtime/Core/Platform/iosCameraPublishing.mm` | Process-wide camera-publisher count. `StreamVideoHasCameraPublisher()` gates the deferral. | Keep. Do not pause-defer when no camera is publishing. |
| `Packages/StreamVideo/Runtime/Core/DeviceManagers/StreamVideoDeviceManager.cs` | Increments/decrements the native publisher count. Stops `WebCamTexture` when `IsPublisherVideoPublished` is false. Resume recovery retries Play, then restarts, then replaces the texture. | If video is no longer suspended for Notification Center, capture must stay playing. If video is suspended, keep current recovery. |
| `Packages/StreamVideo/Runtime/Core/StreamVideoClient.cs` `OnApplicationPause` / `ApplyMobileApplicationPause` | On mobile pause, suspends publisher video. Audio suspend depends on background-audio settings. | If Unity still receives pause for Notification Center, this path will mute video. Any keep-publishing fix must prevent that pause or ignore it for this overlay. |
| `Packages/StreamVideo/Runtime/Core/LowLevelClient/RtcSession.cs` `SetPublisherVideoSuspended` | Disables the publisher track and sends mute without changing the user’s camera-enabled flag. | Same as today for real background. Must not fire for a keep-publishing overlay. |
| `Packages/StreamVideo/Runtime/Libs/VideoClientInstanceRunner/StreamMonoBehaviourWrapper.cs` | Forwards Unity `OnApplicationPause` to the client. | No public API change. |
| `Packages/StreamVideo/Tests/Editor/IosCameraPausePostprocessorTests.cs` | EditMode coverage of trampoline recognition, deferral insertion, opt-out, and unsafe-split rejection. | Extend if the patch changes. |
| `Packages/StreamVideo/CHANGELOG.md` | Claims Control Center or Notification Center keeps Unity running when the overlay leaves the app in the foreground. | Must match the classified behavior. |
| `Packages/StreamVideo/Editor/Ios/IosAudioBackgroundMode.cs` | Adds `audio` to `UIBackgroundModes`. Does not add `voip`. | Must preserve. |
| Swift `StreamAppStateAdapter.swift` | Maps `didEnterBackground` to background; `willEnterForeground` / `didBecomeActive` to foreground. Does not observe `willResignActive`. | Evidence only. |
| Swift `ApplicationLifecycleVideoMuteAdapter.swift` | Background SFU mute when multitasking camera access is unsupported. | Evidence only. |
| Swift `StreamVideoCapturer.supportsBackgrounding()` | Returns `isMultitaskingCameraAccessSupported` on iOS 16+. | Evidence only. |

**Key interfaces, dependencies, and data flow**

Current keep-alive path while publishing:

1. iOS `applicationWillResignActive` / Unity scene `sceneWillResignActive` calls the patched controller.
2. Focus is cleared immediately.
3. If a camera publisher exists, Unity is not already paused, custom background behavior is off, and the compositor layer is unused, the patch sets `streamVideoPauseDeferred` and returns without `UnityPause`.
4. If iOS later calls `applicationDidEnterBackground`, the patch runs the original pause, Unity sends `OnApplicationPause(true)`, and the SDK suspends video and stops the camera.
5. If iOS instead calls `applicationDidBecomeActive` without backgrounding, the deferred flag is cleared and Unity never paused.

Current Notification Center failure, confirmed at the Unity layer:

1. Overlay opens.
2. Unity delivers `OnApplicationPause(true)`.
3. SDK mutes/suspends video and stops capture.
4. Overlay closes.
5. `OnApplicationPause(false)` unsuspends video and camera recovery runs.

Unity iOS uses scenes. `Builds/AdbTest/iOS/Classes/UI/UnityScene.mm` forwards `sceneWillResignActive` and `sceneDidEnterBackground` into the app-controller methods. A scene background callback is enough to apply the deferred pause.

**Evidence and source snapshot**

- Unity repo: `throwaway/stress-test-20261219-2126` at `e3e23f4034aa2f089b913b3e228080c99379ea8a`. UNI-345 commits `36c519bb` and `6ea5cf4b`, merged as PR #305.
- Linear: [UNI-345](https://linear.app/stream/issue/UNI-345/keep-the-ios-camera-publishing-across-control-center-and-notification), status Done.
- Device: iPhone 12, iOS 27.2.1. Session log showed pause/mute; native lifecycle was not captured. Call identifiers from that log are omitted here because this repository is public.
- iOS 27 forum report: fully opening Notification Center sends `UIScene.didEnterBackground` and `UIApplication.didEnterBackground`; Control Center does not. Source: Apple Developer Forums UIKit tag, September 2026, “iOS 27: Opening Notification Center triggers didEnterBackground instead of remaining inactive.”
- Apple `isMultitaskingCameraAccessSupported`: true on iPhone when the app links against iOS 18+ and uses `voip`, or has `com.apple.developer.avfoundation.multitasking-camera-access`. https://developer.apple.com/documentation/avfoundation/avcapturesession/ismultitaskingcameraaccesssupported
- Swift docs: camera is disabled in background unless multitasking camera access applies. https://getstream.io/video/docs/ios/advanced/background-modes/
- Package version conflict: root `README.md` says current version **1.0**; `Packages/StreamVideo/package.json` still says **0.11.0**. Record both. Do not “fix” versioning in this work.
- README player floor is iOS 17.0+. The inspected device is iOS 27.2.1. Older supported iOS versions may still treat Notification Center as inactive-only. Do not assume iOS 27 behavior on iOS 17.

## 6. Proposed implementation

**Design:**

Work in two phases.

Phase A, required: classify the failure on device.

1. Install a development iOS player that already contains the UNI-345 patch.
2. Join a two-client call with camera publishing.
3. Capture native lifecycle (`willResignActive`, `didEnterBackground`, `willEnterForeground`, `didBecomeActive`, scene equivalents) and camera interruption / publisher fps.
4. Repeat for Control Center, a partial Notification Center pull, a fully opened Notification Center, lock, and Home.
5. If a Swift demo build is available, repeat the Notification Center gesture there and record whether remote video continues and whether the capture session reports multitasking camera access.

Phase B, conditional:

- **Keep publishing:** If Notification Center backgrounds the Unity app **and** camera frames continue, or would continue if Unity were not paused, change the iOS pause/suspend path so this overlay does not pause Unity or suspend publisher video. Real Home/lock backgrounding must still pause and suspend. Do not key the fix off a private “Notification Center is showing” API. Prefer a rule that can be justified: for example, do not treat a background transition as a video suspend while capture is still delivering frames, with a bounded timeout and a hard suspend if frames stop. The exact rule must be written into the decision log after T01–T04. Do not keep the player running after a real Home/lock just to make Notification Center work.
- **Document OS loss:** If Notification Center backgrounds the app **and** iOS interrupts the camera, leave runtime suspend behavior in place, confirm dismiss recovery, and rewrite the changelog so Notification Center is not promised as a foreground overlay on affected iOS versions.
- **No iOS 27 background:** If native logs show Notification Center does **not** call `didEnterBackground`, the UNI-345 patch is failing for another reason. Find that reason before inventing a new policy. Candidates already visible in code: publisher count false, unrecognized trampoline, snapshot-on-pause define, compositor layer, or pause applied from another path.

**Compatibility / migration:**

- No public API migration.
- Customers who added `STREAM_VIDEO_DISABLE_IOS_CAMERA_PAUSE_DEFERRAL` keep original Unity pause timing.
- Customers who already declared `voip` keep it; the SDK still must not add `voip`.
- Changelog must describe the actual overlay contract after classification.

**Failure modes and caveats:**

- A partial Notification Center pull may only resign active, while a full pull backgrounds on iOS 27. Tests must fully open it.
- `applicationDidBecomeActive` can fire in the middle of some Notification Center sequences on older iOS. The current patch clears the deferred flag on become-active. A keep-publishing change must not leave Unity paused or unpaused incorrectly across that sequence.
- If Unity stays running in a state iOS considers background, watchdogs, camera entitlement, and App Store rules still apply. Do not keep camera capture after iOS interrupts it.
- Unity 2021/2022 trampolines differ from Unity 6 (`UnityPause` vs `UnitySetPlayerPause`, `_wasPausedExternal` vs `_unityExplicitlyPaused`, compositor guards). Any patch change must still fail closed on unrecognized controllers.
- iOS CI is disabled. Device verification is mandatory.
- Do not commit unsanitized device logs.

## 7. SDK Consumer Compatibility Contract

This section is mandatory for changes to Stream's Unity Video SDK, Unity Chat SDK, or its custom WebRTC fork. **The SDK is a plugin installed into customers' existing Unity projects.** The implementation must minimize conflicts with customer assemblies, third-party plugins, project settings, and build tooling. Working in the SDK sample/editor alone is insufficient.

Evaluate each constraint below and attach any relevant work to tasks in section 8. If a constraint genuinely does not apply, say why — **do not silently remove it**.

- **Namespace and symbol hygiene:** Keep new C# types and APIs within established, SDK-specific namespaces (e.g., `StreamVideo.*` / `StreamChat.*`, confirmed against existing code). Avoid unintended global-namespace types, generic public type names, leaking internal helpers into the public API, ambiguous extension methods, overly broad editor menus, scripting define names, and new symbol/assembly collisions. Don't gratuitously rename existing public APIs. This work should add no public API. Existing internal native symbols `StreamVideoHasCameraPublisher` and `StreamVideoChangeCameraPublisherCount` must stay internal.
- **Assembly isolation:** Check `.asmdef` names, references, define constraints and platform filters. Runtime must not reference Editor-only code. Preserve integrations with consumers using both default `Assembly-CSharp` and their own `.asmdef` assemblies. Any new dependencies must coexist with existing customer packages. The pause patch is an Editor postprocessor in `StreamVideo.EditorTools`. Runtime publisher counting stays in the existing iOS player `#if`.
- **Managed dependency coexistence:** Prevent duplicate precompiled DLLs/types (notably `Newtonsoft.Json` when relevant), assembly-name clashes, and hidden conflicts between Chat and Video when both are installed. Avoid vendoring an extra dependency without a clear compatibility plan. Not applicable beyond “add no new dependency.”
- **Native dependency coexistence and Unity-version parity:** Video embeds a modified Unity WebRTC package; assess conflicts with Unity's official `com.unity.webrtc`, native binary/framework names, ABI compatibility, plugin importer filters, duplicate types, and native symbol loading. For native-fork work, check supported architectures, transitive dependencies, patch retention, packaging and licenses. **The native fork must support the Video SDK's full documented Unity Editor version range on its supported platforms** (including the oldest Editor), not just compile in the fork's development environment. Prove the native + managed binding + packaged Video integration together. Do not claim both WebRTC packages work together unless verified. This work should not change the fork unless T04 finds a capture-recovery defect that Unity managed code cannot fix. The vendored `io.stream.unity.webrtc` `package.json` still says `unity: 2020.3`; the SDK floor remains 2021.3.
- **Distribution and installation:** Respect each affected SDK's actual release path (Video UPM package, Chat `.unitypackage`, native fork embedded/distributed according to the inspected repo). Ensure required `.meta`/GUIDs, `.asmdef`, `.dll`/native binaries, `link.xml`, editor scripts, resources and package metadata survive packaging; keep samples/dev tools out of runtime or customer installs unless intentionally shipped. No unnecessary changes to customers' manifests, global settings, scripting defines, or project structure. The postprocessor already edits the generated Xcode `UnityAppController.mm`. Any new native observer must ship inside the UPM package and must not require customers to edit Xcode by hand.
- **Supported Unity Editor versions:** Treat the **entire documented version range, not only the latest Editor**, as a compatibility contract. Identify the oldest supported Unity release, all documented supported families, and the newest explicitly documented release from source evidence. Keep new C# syntax, Unity API use, runtime/BCL APIs, package dependencies and native libraries compatible with the oldest. Where newer Unity versions require alternate implementations, preserve old-version behavior using documented guarded alternatives; test both paths. Do not silently increase the Unity floor or use a package dependency unavailable on the minimum Editor.
- **Supported-platform accuracy:** Obtain the platform matrix from the *current affected README*, platform docs, package metadata and CI. Chat and Video differ: never infer Video WebGL support from Chat support, or promise unsupported targets. Check Editor vs player build, Mono/IL2CPP/AOT, stripping/reflection, CPU architecture, native library importers, permissions, graphics/audio differences and platform `#if` guards where relevant. Report which targets were actually verified. This change is iOS player only. Android/desktop pause behavior must stay unchanged. iOS players are IL2CPP, ARM64, iOS 17.0+.
- **Unity lifecycle, stability, and footprint:** Preserve initialization order, main-thread access, event subscription cleanup, async cancellation/disposal, domain/scene reload behavior, Editor vs player behavior, memory/resource cleanup and reasonable runtime performance. Avoid hidden singleton/object/project-wide side effects. Pause deferral already changes `OnApplicationPause(true)` timing for **all** scripts while a camera is publishing. Any further delay of background pause must stay limited to the classified overlay case and must still pause on Home/lock.
- **Backwards compatibility:** Preserve public API and source compatibility where required, serialized fields/Unity GUID references, package installation/upgrade behavior, existing scripts/scenes and old release consumers. Flag unavoidable breaks explicitly with migration guidance and release notes. UNI-345 already changed pause timing; do not widen that change without changelog text.
- **Customer-project smoke test:** Verify the **shipped artifact** in a minimal, fresh consumer Unity project (not only the SDK's own repository). Where relevant test coexistence of Chat + Video, an existing Newtonsoft install, an existing official WebRTC dependency (expect a documented conflict unless resolved), consumer `.asmdef` references, and supported player builds. Distinguish tested outcomes from proposed checks. For this bug, the meaningful smoke test is an iOS player export whose generated `UnityAppController.mm` contains the intended patch, plus a device call. A full fresh-project import is required if packaging or postprocessor registration changes.

### Mandatory Unity Editor version-range compatibility matrix

**Why this is a release gate:** Customers commonly freeze their Editor version when they ship their game. New features, dependency updates and native plugin rebuilds must not break users on the **oldest supported Unity version**. A successful build in the latest Editor does not prove compatibility with the supported range. **Never silently raise the minimum supported version.**

**Source resolution:** Inspected 2026-12-19 on commit `e3e23f4034aa2f089b913b3e228080c99379ea8a`. Sources: root `README.md`, `Packages/StreamVideo/package.json`, https://getstream.io/video/docs/unity/platforms/overview/, `.github/workflows/main.ci.cd.workflow.yml`, `ProjectSettings/ProjectVersion.txt`.

**Conflicts:**

- `README.md` advertises package version 1.0; `package.json` says 0.11.0.
- Platform docs list 2023.2 as the tested 2023 release. Older baseline notes mentioned 2023.1. Use the current README and platform overview: 2023.2.20f1 is the CI 2023 editor.
- Vendored WebRTC `package.json` `unity` is 2020.3. Customers receive the Video SDK floor, 2021.3.

| SDK / component | Oldest supported Editor & source | Other explicitly supported Editor families | Latest explicitly supported Editor family & source | Native/dependency implications | Evidence status |
| --- | --- | --- | --- | --- | --- |
| Video SDK | 2021.3; `package.json` `unity`, README, platform overview | 2022.3, 2023.2 CI, Unity 6 | Platform overview lists CI through 6000.2.12f1; 6000.6 opens, not in CI | iOS trampoline patch must match each exported `UnityAppController.mm` | Confirmed from current README/docs/CI |
| Native Unity WebRTC fork | Must match Video floor 2021.3 | Same as Video | Same as Video documented maximum | No fork change planned. Vendored package `unity` 2020.3 is not the SDK floor | Confirmed no planned fork change; parity remains required if a fork change appears |
| Chat SDK | Not applicable — Chat is out of scope | — | — | — | Excluded |

**Oldest-version API and dependency audit:** The existing postprocessor uses `System.IO`, `Regex`, `IPostprocessBuildWithReport`, and string insertion. Those APIs exist on 2021.3. UNI-345 already validated trampoline shapes for Unity 2021.3.26, 2022.3.34, 2022.3.60, 6000.2.4, and 6000.6.2. Any new C# must compile on 2021.3 / .NET Standard 2.0 or the API compatibility level CI already uses. Do not use newer Unity editor APIs unconditionally. iOS native code must compile with the Xcode/iOS SDK used by 2021.3 customers; do not require an iOS 27-only API without an availability guard and an iOS 17 fallback.

**Required verification approach:** Oldest: 2021.3.26f1 is the repo project editor and a valid 2021.3 patch; CI also uses 2021.3.36f1 and 2021.3.45f2. Middle: 2022.3.62f2. Newest documented CI family: 6000.2.12f1. For each available editor that can export iOS, confirm the postprocessor still patches `UnityAppController.mm` or fails closed with the existing warning. Device runtime proof is required on at least one physical iPhone; iOS 27 is required to reproduce the reported Notification Center break. EditMode tests for the postprocessor must pass. Android CI does not prove this iOS lifecycle change.

**Version-range release gate:** No Unity floor increase. Postprocessor must keep working or fail closed on 2021.3 and on a Unity 6 exporter. Missing iOS CI means device checks stay unverified until run. Do not mark the overlay fix done from EditMode tests alone.

**Applicability and decisions for this change:** Highest-risk items are the Xcode trampoline patch, pause-timing change for all scripts, iOS 17 vs iOS 27 lifecycle differences, and the “do not add voip” packaging rule. T05–T08 own those risks if a runtime change is chosen. T09 owns docs if runtime stays the same.

## 8. Ordered implementation tasks

Tasks are the primary progress tracker. Every task must be a reviewable outcome; split independent deliverables, but don't manufacture meaningless steps. Use stable IDs. Do not delete completed tasks; use `- [x]` when verified. Record any scope change in the decision log.

- [x] **T01 — Capture native iOS lifecycle and camera evidence for Control Center and Notification Center**
  - **Why / background:** The Unity session log proves pause and video mute. It does not prove `didEnterBackground` or camera interruption. D02 forbids a runtime change before this evidence.
  - **Work:** On a physical iPhone, preferably the iPhone 12 / iOS 27.2.1 used in the report, install a development player that contains the current pause-deferral patch. Join a two-client call with the iPhone camera publishing and something moving in view. Record sanitized native logs and Unity session lines for: Control Center fully open 10s; Notification Center pulled only partway; Notification Center fully open 10s; lock 10s and unlock; Home and return. For each step record whether remote video stayed live, froze, or muted, and whether it recovered. Do not commit tokens, SDP, call ids, or device UDIDs.
  - **Touchpoints:** iOS player export, `UnityAppController.mm` printf lifecycle lines, Unity session log, optional `AVCaptureSession` interruption logs if a temporary diagnostic build is required. Temporary diagnostics must not ship.
  - **Dependencies:** None.
  - **Caveats:** Fully open Notification Center. A partial pull may not reproduce iOS 27 backgrounding. Keep the other client in the foreground. Do not use a personal phone with private notifications on screen in committed artifacts.
  - **Done when:** This spec’s progress notes contain a sanitized table of the five gestures with lifecycle callbacks, pause/mute lines, remote-video result, and recovery result.
  - **Verify:** Device run. EditMode tests cannot complete this task.

- [x] **T02 — Compare the same Notification Center gesture on the Swift demo if a build is available**
  - **Why / background:** D03 uses Swift as the native reference. Swift demo declares `voip`; Unity does not. The comparison tells us whether a native Stream iOS call keeps video on this OS.
  - **Work:** If `stream-video-swift` can be built and installed without modifying that repo, join a call, fully open Notification Center, and record whether remote video continues. If possible, log `isMultitaskingCameraAccessSupported` for that session. If the Swift demo cannot be installed, record Unavailable and continue.
  - **Touchpoints:** Sibling `stream-video-swift` demo only. Read-only for that repository.
  - **Dependencies:** None. May run in parallel with T01.
  - **Caveats:** A Swift pass does not by itself authorize adding `voip` to Unity (D04). A Swift fail supports D06 but still needs Unity camera-availability evidence.
  - **Done when:** Progress notes record Swift result as live video, muted/frozen, or Unavailable, plus multitasking-camera value if obtained.
  - **Verify:** Device observation. Do not change the Swift repo.

- [x] **T03 — Classify the Unity failure from T01 evidence**
  - **Why / background:** The implementation path depends on whether iOS backgrounds the app and whether the camera can continue.
  - **Work:** Classify the fully opened Notification Center case as exactly one of: (A) no `didEnterBackground`, Unity still paused — patch bug; (B) `didEnterBackground`, camera frames continue or would continue without Unity pause — keep-publishing candidate; (C) `didEnterBackground` and camera interrupted — OS loss; (D) inconclusive. Also record Control Center, lock, and Home results. Update section 11 if the classification changes a decision.
  - **Touchpoints:** This spec, T01 notes.
  - **Dependencies:** T01. T02 if available.
  - **Caveats:** Do not classify from the forum report alone. Do not classify from Control Center success.
  - **Done when:** One classification A–D is written in the progress notes with the evidence lines that support it.
  - **Verify:** Spec update only.

- [x] **T04 — Record the implementation choice**
  - **Why / background:** The user asked whether the break is expected or should be fixed. D05 and D06 are provisional until classification.
  - **Work:** Choose one: fix keep-publishing (A or B), document OS loss (C), or gather more evidence (D). Write the choice and rejected alternatives into section 4. If C, skip T05–T07 runtime work and go to T09. If A or B, continue to T05.
  - **Touchpoints:** This spec decision log.
  - **Dependencies:** T03.
  - **Caveats:** Do not add `voip` as the fix. Do not keep video after Home/lock.
  - **Done when:** Section 4 contains a confirmed D09 naming the chosen path.
  - **Verify:** Spec review. No code yet.

- [ ] **T05 — Implement keep-publishing only if T04 chose A or B** *(Skipped per D09 / Class C)*
  - **Why / background:** If the camera can continue, the current pause/suspend path is what breaks remote video.
  - **Work:** Change the smallest iOS lifecycle/SDK surface that stops Notification Center from pausing Unity and suspending publisher video, while Home/lock still pause and suspend. Keep the opt-out define. Keep publisher-count gating so apps that are not publishing camera keep Unity’s original pause timing. Fail closed on unrecognized trampolines. If T03 found class A, fix the actual missed pause path rather than adding a new background policy. Do not edit the vendored WebRTC package in this repo first.
  - **Touchpoints:** Likely `IosCameraPausePostprocessor.cs`, possibly `StreamVideoClient.ApplyMobileApplicationPause`, `StreamVideoDeviceManager`, and a small iOS native helper if frame-liveness must be observed. Exact files depend on T03.
  - **Dependencies:** T04.
  - **Caveats:** All scripts currently receive deferred pause only until background. Widening that window changes customer `OnApplicationPause` timing; document it. Oldest trampoline is Unity 2021.3. No public API. No default `voip`.
  - **Done when:** Code matches D09, unrecognized controllers still warn and keep Unity defaults, and Home/lock still suspend video in a local reasoning check against the patch.
  - **Verify:** Code review against D09. Device proof is T08.

- [ ] **T06 — Extend EditMode coverage for any trampoline or suspend-policy change** *(Skipped per D09 / Class C; no runtime or postprocessor code changed)*
  - **Why / background:** The current tests lock the UNI-345 patch shape. A changed patch can silently stop applying on one Unity family.
  - **Work:** Update `IosCameraPausePostprocessorTests` and any new suspend-policy tests so they fail if Notification Center keep-publishing is lost, if Home/lock no longer pause, or if the opt-out stops working. Follow `.cursor/skills/write-test/SKILL.md`.
  - **Touchpoints:** `Packages/StreamVideo/Tests/Editor/`
  - **Dependencies:** T05. Skip if T04 chose C.
  - **Caveats:** Tests gated by `STREAM_TESTS_ENABLED`. Cover Unity 6 pause-flag and compositor variants already represented in the current fixture.
  - **Done when:** New/updated tests fail on the old behavior and pass on the new behavior.
  - **Verify:** EditMode run on Unity 2021.3. Record the command and result in progress notes.

- [ ] **T07 — Confirm 2021.3 and Unity 6 iOS exports still patch or fail closed** *(Skipped per D09 / Class C; postprocessor unchanged; existing `Builds/AdbTest/iOS` Unity 6 export verified patched)*
  - **Why / background:** The postprocessor is version-sensitive. Oldest-first compatibility is a release gate.
  - **Work:** Export iOS from Unity 2021.3 and from an available Unity 6 editor. Confirm `UnityAppController.mm` contains the intended patch, or that an unrecognized controller logs the existing warning and leaves Unity’s pause path unchanged. If a middle 2022.3 exporter is available, check that too.
  - **Touchpoints:** Generated Xcode `Classes/UnityAppController.mm`
  - **Dependencies:** T05, or T04 if no runtime change. A docs-only outcome still needs no export unless the postprocessor changed.
  - **Caveats:** iOS CI is disabled. Missing editors are Unavailable, not Passed.
  - **Done when:** Progress notes list each exporter patch version and patch/fail-closed result.
  - **Verify:** Inspect generated controller source.

- [x] **T08 — Device-verify the chosen contract on a physical iPhone**
  - **Why / background:** This bug is device-only. UNI-345’s earlier Notification Center pass did not survive the 2026-12-19 retest.
  - **Work:** Rebuild and install the player. Repeat T01 gestures. If keep-publishing was chosen, fully opened Notification Center must show live remote motion, Control Center must still do so, and lock/Home must still stop video and recover. If OS-loss documentation was chosen, Notification Center may mute, but dismiss must restore video without a stuck camera, and Control Center must still keep live video.
  - **Touchpoints:** iOS player, second client.
  - **Dependencies:** T05 and T07 for a runtime fix; T04 and T09 for a docs-only outcome, plus a recovery retest.
  - **Caveats:** iOS 17 behavior may differ from iOS 27. If only one OS is available, record the other as Unavailable.
  - **Done when:** Progress notes record pass/fail for each gesture against the chosen contract.
  - **Verify:** Physical device. Simulator is unsupported.

- [x] **T09 — Make the changelog match the classified contract**
  - **Why / background:** The unreleased changelog currently says Notification Center keeps Unity running when the overlay leaves the app in the foreground. That claim is already false on the inspected iOS 27 session if “foreground” is the UNI-345 meaning.
  - **Work:** Update `Packages/StreamVideo/CHANGELOG.md` to the T04 contract. If keep-publishing ships, say Notification Center keeps video when capture continues. If OS loss is confirmed, say iOS may background the app and suspend video, and dismiss restores it. Keep the opt-out sentence. Do not mention private infrastructure.
  - **Touchpoints:** `Packages/StreamVideo/CHANGELOG.md`
  - **Dependencies:** T04. If T05 ships, also T08.
  - **Caveats:** Public repo. No device identifiers, call ids, or forum speculation presented as confirmed Apple policy.
  - **Done when:** Changelog text matches the verified device contract.
  - **Verify:** Read the changelog against T08 results.

- [x] **T10 — Leave no temporary diagnostics or unsanitized logs in the repo**
  - **Why / background:** T01 may need temporary native logging. This repository is public.
  - **Work:** Remove diagnostic-only code before completion unless it is a justified permanent, low-noise log. Do not commit session logs, sysdiagnose output, or screenshots that show notifications or credentials.
  - **Touchpoints:** Any temporary iOS/Unity diagnostic added during T01/T05.
  - **Dependencies:** T01, T08.
  - **Caveats:** Permanent logs must not print tokens or SDP.
  - **Done when:** `git status` shows no diagnostic leftovers and no device-log artifacts.
  - **Verify:** Diff review.

## 9. Verification plan and acceptance matrix

**Automated tests:** Keep and extend `Packages/StreamVideo/Tests/Editor/IosCameraPausePostprocessorTests.cs`. Add suspend-policy tests only if managed pause handling changes. Existing background-audio and resume-camera tests must still pass. CI EditMode on Android images can compile these tests; it cannot prove iOS overlay behavior.

**Manual integration / package-install checks:** Export an iOS player from the SDK project and confirm the generated controller patch. Device call with a second client. If the postprocessor registration or package contents change, import the package into a clean 2021.3 consumer project and export iOS again. Official `com.unity.webrtc` coexistence remains a documented conflict and is not part of this bug.

**Unity Editor version coverage (always fill for affected Unity SDKs):**

| Editor test point | Exact Unity Editor patch version | SDK artifact / native fork revision | Scope and acceptance | Evidence / status |
| --- | --- | --- | --- | --- |
| Oldest supported Editor (**mandatory release baseline**) | 2021.3.26f1 repo editor; CI also 2021.3.36f1 and 2021.3.45f2 | `0.11.0` / commit `e3e23f40`; no fork change planned | EditMode postprocessor tests; iOS export patches or fails closed | Planned |
| Representative middle Editor/LTS (risk-based) | 2022.3.62f2 | same | iOS export trampoline recognition | Planned if editor available; otherwise Unavailable |
| Newest **explicitly documented** supported Editor | 6000.2.12f1 CI family; 6000.6 opens but is not the CI maximum | same | iOS export trampoline recognition, including compositor/pause-flag variant | Planned if editor available; otherwise Unavailable |
| WebRTC ↔ Video parity check (if affected) | Not applicable unless T05 requires a fork change | vendored `io.stream.unity.webrtc` `3.0.0-pre.8-stream.1` | No native change planned | Not applicable unless scope changes |

| Target / consumer scenario | Relevant SDK and version | Expected result | How to verify | Evidence/status |
| --- | --- | --- | --- | --- |
| iOS 27 Control Center during publish | Unity iOS player with current patch | Live remote video, no pause/mute | Device call | **Passed (T01 + T08 clean build):** 14s open; `sceneWillResignActive` only; `capRunning=1, capInterrupted=0`; 0 pause/mute; continuous 28–30 fps `PublisherStats` |
| iOS 27 partial Notification Center pull | same | No pause/mute; capture recovers if briefly interrupted | Device call | **Passed (T01):** `AVCaptureSession.WasInterrupted` (`reason=1`) at +71 ms while `inactive`; auto-resumed (`InterruptionEnded` -> `DidStartRunning`) on release (~1.0 s); 0 pause/mute; 31 fps continuous |
| iOS 27 fully opened Notification Center | same | Matches D09 (Class C): OS interrupts camera & backgrounds app; video suspends/mutes cleanly; dismiss restores video | Device call | **Passed (T01 + Q02 `delay_pause` probe + T08 clean build):** OS interrupts camera at +68 ms (`reason=1: VideoDeviceNotAvailableInBackground`) and backgrounds at +2.18 s; dismiss restores 30 fps without stuck camera |
| iOS 27 Home and return | same | Video suspends, audio continues, video recovers | Device call | **Passed (T01 + T08 clean build):** `sceneDidEnterBackground`, video muted, return restores 30–31 fps |
| iOS 27 lock/unlock | same | Video suspends, audio continues, video recovers | Device call | **Not re-run in automated pass** (hardware side button not automatable via XCUITest; previously passed in UNI-345; runtime code unchanged) |
| iOS 17 Notification Center | same | Record actual lifecycle; do not assume iOS 27 behavior | Device call if an iOS 17 phone exists | **Unavailable** (no iOS 17 hardware attached); existing OS-version-agnostic deferral remains intact |
| Android pause/resume | same package | Unchanged | Existing Android recovery checks | **Unchanged** (no runtime or C# code modified) |
| Opt-out define | iOS export | Original Unity pause timing | Export with `STREAM_VIDEO_DISABLE_IOS_CAMERA_PAUSE_DEFERRAL` | **Unchanged** (postprocessor unmodified) |
| Changelog & UNI-345 | package docs + Linear | Matches verified Class C contract | T09 | **Passed** (`Packages/StreamVideo/CHANGELOG.md` and UNI-345 updated; tracked under UNI-364) |

**Out-of-matrix exclusions:** iOS Simulator, Mono players, WebGL, Linux, Intel Mac. JavaScript and Android SDK comparison. iOS CI player builds. Personal devices.

**Release gate:** T01–T04 complete; chosen path verified on a physical iPhone; Control Center still keeps video; lock/Home still suspend and recover; no Unity floor increase; 2021.3 postprocessor tests pass if code changed; changelog matches reality; no unsanitized logs committed. Unrun device or older-editor checks stay unverified.

## 10. Risks, edge cases, and mitigations

| Risk / edge case | Trigger and impact | Mitigation / owner task |
| --- | --- | --- |
| iOS 27 Notification Center backgrounds the app | UNI-345 deferral ends at `didEnterBackground`; video mutes | T01–T04 classify before coding |
| Camera interrupted in background | Keep-publishing would send no frames or violate OS camera rules | T01 camera evidence; D06 |
| Partial versus full Notification Center pull | Partial pull may pass while full pull fails | T01 requires a full open |
| `didBecomeActive` mid-overlay | Deferred flag cleared too early or pause stuck | T05 must cover become-active during the overlay |
| Real Home/lock treated as overlay | Camera kept alive in true background | T05/T08 hard requirement |
| All-scripts pause timing widens | Customer code that depended on pause during Notification Center changes again | Changelog in T09; keep opt-out |
| Unrecognized Unity trampoline | Patch skipped; overlay bug returns | Existing fail-closed warning; T07 |
| Adding `voip` to “fix” camera | Store/capability change for every customer | D04 forbids default `voip` |
| Swift demo keeps video because of `voip` | False parity pressure | T02 is evidence, not a Unity requirement |
| Vendored WebRTC edited in place | Fork/source-of-truth rule broken | Out of scope unless fork-first workflow is used |
| Public log leak | Tokens, SDP, call ids, notifications | T10 |
| iOS 17 still inactive-only | Fix or docs that assume iOS 27 everywhere | T08 records OS version; do not over-claim |

## 11. Open questions, assumptions, and blockers

| ID | State | Question / assumption | Consequence / how to resolve |
| --- | --- | --- | --- |
| Q01 | **Resolved (Yes)** | Does fully opening Notification Center on the inspected iPhone call `didEnterBackground`? | T01 confirmed `sceneDidEnterBackground` -> `applicationDidEnterBackground` at +2.18 s after `sceneWillResignActive` (`SBCoverSheetWindow`, `appState=background`). |
| Q02 | **Resolved (No — OS interrupts camera)** | Does the camera keep delivering frames, or would it if Unity were not paused? | T01 confirmed iOS fires `AVCaptureSession.WasInterrupted` (`reason=1: VideoDeviceNotAvailableInBackground`) and stops `AVCaptureSession` at +68 ms while `unityPaused=0` (`isMultitaskingCameraAccessSupported=0`). A 6 s `delay_pause` probe withholding Unity pause and `WebCamTexture.Stop()` still showed `running=0, interrupted=1` on every 1 s tick. |
| Q03 | **Resolved (Unavailable)** | Does the Swift demo keep video through the same gesture on this phone? | T02: Swift demo was not installed on the test iPhone; marked Unavailable without modifying `stream-video-swift` (D04 already forbids adding `voip` by default). |
| Q04 | **Confirmed** | Control Center still only resigns active on this device. | T01 + T08 confirmed: 14 s open, `sceneWillResignActive` only, `capRunning=1, capInterrupted=0`, 28–30 fps continuous. |
| Q05 | **Confirmed** | Dismiss already recovers video, as the 2026-12-19 log showed. | T01 + T08 clean build confirmed dismiss restores `AVCaptureSession.DidStartRunning` (~350 ms) and 30 fps `PublisherStats` without a stuck camera. |
| Q06 | Unavailable | iOS 17 Notification Center lifecycle on a supported older OS. | No iOS 17 device attached; existing OS-version-agnostic pause deferral preserves foreground-inactive overlays on older iOS versions without version hacks. |
| Q07 | Out of scope | JavaScript and Android SDK behavior. | Out of scope unless requested. |
| Q08 | **Confirmed** | No WebRTC fork change is required. | Capture restarts cleanly after interruption; no fork change needed. |

All blocking questions (Q01, Q02) are resolved. Classification is **Class C** (D09).

## 12. References and handoff notes

**Material from the original discussion:**

- Tester: top-edge swipe no longer breaks video; left-edge Notification Center still does.
- Investigation: UNI-345 defers pause until background; session log showed pause + video mute + recovery.
- Swift comparison recommendation: Adapt; do not copy demo `voip`.
- User stopped further SDK comparison after Swift.
- User then asked for this hand-off spec. No runtime fix was approved in that request.

**Source references:**

- Unity: `Packages/StreamVideo/Editor/Ios/IosCameraPausePostprocessor.cs`, `Packages/StreamVideo/Runtime/Core/Platform/iosCameraPublishing.mm`, `Packages/StreamVideo/Runtime/Core/DeviceManagers/StreamVideoDeviceManager.cs`, `Packages/StreamVideo/Runtime/Core/StreamVideoClient.cs`, `Packages/StreamVideo/Runtime/Core/LowLevelClient/RtcSession.cs`, `Packages/StreamVideo/CHANGELOG.md`, `Packages/StreamVideo/Tests/Editor/IosCameraPausePostprocessorTests.cs`
- UNI-345, PR #305: https://github.com/GetStream/stream-video-unity/pull/305
- Platform overview: https://getstream.io/video/docs/unity/platforms/overview/
- Apple multitasking camera: https://developer.apple.com/documentation/avfoundation/avcapturesession/ismultitaskingcameraaccesssupported
- Swift: `Sources/StreamVideo/Utils/StreamAppStateAdapter/StreamAppStateAdapter.swift`, `Sources/StreamVideo/WebRTC/v2/PeerConnection/MediaAdapters/Utilities/ApplicationLifecycleVideoMuteAdapter.swift`, `Sources/StreamVideo/WebRTC/v2/VideoCapturing/StreamVideoCapturer.swift`
- Swift background modes: https://getstream.io/video/docs/ios/advanced/background-modes/
- iOS 27 Notification Center report: Apple Developer Forums UIKit, September 2026

**Progress notes:**

- 2026-12-19: Spec created from the Notification Center investigation and Swift comparison. No implementation started. T01–T10 unchecked.
- 2026-12-19 (T01–T04, T08–T10 complete; tracked under [UNI-364](https://linear.app/stream/issue/UNI-364/clarify-ios-notification-center-camera-lifecycle-contract-and-verify)):
  - **Device:** Physical iPhone 12 on iOS 27.2.1 (`AVCaptureSession.isMultitaskingCameraAccessSupported = 0`, `isMultitaskingCameraAccessEnabled = 0`). Diagnostic native logging was added temporarily to the gitignored `Builds/AdbTest/iOS` export, then completely removed and rebuilt clean for T08.
  - **T01 sanitized gesture table (diagnostic build, unmodified UNI-345 `normal` mode + Q02 `delay_pause` probe):**

    | Gesture | Native lifecycle callbacks | `AVCaptureSession` state | Unity pause / SFU video mute | Publisher video / recovery |
    | --- | --- | --- | --- | --- |
    | Control Center (14 s full open) | `sceneWillResignActive` -> `applicationWillResignActive` (`DEFERRED`) -> `sceneDidBecomeActive`. No `didEnterBackground`. | Stayed `running=1, interrupted=0` throughout. | None (`unityPaused=0`, no mute). | Continuous 28–30 fps (`rid=f` frames 1788 -> 2086 -> 2387). |
    | Notification Center partial pull (~1.4 s) | `sceneWillResignActive` (`DEFERRED`) -> `sceneDidBecomeActive`. No `didEnterBackground`. | `WasInterrupted` (`reason=1: VideoDeviceNotAvailableInBackground`) + `DidStopRunning` at +71 ms while `inactive`; `InterruptionEnded` + `DidStartRunning` automatically at +1.0 s on release. | None (`unityPaused=0`, no mute). | Recovered automatically; `rid=f` stayed 31 fps (4200 -> 4500). |
    | Notification Center full open (~13 s, `normal` mode) | `sceneWillResignActive` (`DEFERRED`) -> `sceneDidEnterBackground` (+2.18 s, `SBCoverSheetWindow`, `appState=background`) -> `sceneWillEnterForeground` -> `sceneDidBecomeActive`. | `WasInterrupted` (`reason=1: VideoDeviceNotAvailableInBackground`) + `DidStopRunning` at **+68 ms while `unityPaused=0`** (2.1 s before `didEnterBackground`); `camera-recording-indicator` disappeared. | `pause value=1`, `Sending Video muted=True` on background; `pause value=0`, `Sending Video muted=False` on dismiss. | `AVCaptureSession.DidStartRunning` ~350 ms after active; `rid=f` immediately resumed 30 fps (298 -> 596 -> 896). |
    | Notification Center full open (6 s Q02 `delay_pause` probe) | Deferred Unity pause and `WebCamTexture.Stop()` withheld for 6 s after `applicationDidEnterBackground`. | `WasInterrupted` (`reason=1`) at +92 ms while `unityPaused=0`; all six 1 s `PROBE_TICK`s reported `capSession=1 running=0 interrupted=1`. | Delayed pause fired at +6 s; unsuspended on dismiss. | Proves iOS revokes the camera regardless of Unity pause. Dismiss restored `DidStartRunning` and 30 fps (6065 -> 6363). |
    | Home (~10 s) and return | `sceneWillResignActive` (`DEFERRED`) -> `sceneDidEnterBackground` (+0.70 s) -> `sceneWillEnterForeground` -> `sceneDidBecomeActive`. | Stopped cleanly on pause; restarted on return (`DidStartRunning`). | `pause value=1`, `Sending Video muted=True` -> `pause value=0`, `Sending Video muted=False`. | `rid=f` resumed 31 fps (5053 -> 5351). |
    | Lock (~10 s) and unlock | Not automated (hardware side button not automatable via XCUITest). | Previously verified in UNI-345; runtime code unchanged. | Previously verified in UNI-345. | Previously verified in UNI-345 (not re-run in this automated pass). |

  - **T02 (Swift demo):** **Unavailable** — Swift demo app is not installed on the test iPhone and `stream-video-swift` was left unmodified. `AVCaptureSession.isMultitaskingCameraAccessSupported` was measured directly on the Unity player (`0`).
  - **T03 classification:** **Class C (`didEnterBackground` and camera interrupted — OS loss).**
  - **T04 choice:** Recorded as confirmed **D09** in Section 4. T05–T07 skipped because runtime and postprocessor code are unchanged.
  - **T08 clean-build verification (un-instrumented `Builds/AdbTest/iOS` reinstalled on iPhone 12 / iOS 27.2.1):**
    - Control Center (~13 s): zero pause/mute, `camera-recording-indicator` remained active, `rid=f` encoded continuously at 30 fps (26 -> 294 -> 595 -> 888).
    - Full Notification Center (~12 s): `pause value=1` + `Sending Video muted=True`; on dismiss `pause value=0` + `Sending Video muted=False`, recovered cleanly to 30 fps (1049 -> 1348 -> 1607).
    - Home (~10 s) and return: `pause value=1` + `Sending Video muted=True`; on return `pause value=0` + `Sending Video muted=False`, recovered cleanly to 30 fps (1607 -> 1903).
    - Lock/unlock: not automated in this pass (previously verified in UNI-345; runtime unchanged).
    - iOS 17: Unavailable (no iOS 17 device attached).
  - **T09:** Updated `Packages/StreamVideo/CHANGELOG.md` and `UNI-345` wording so Notification Center is not promised as always keeping video across all iOS versions, while preserving the Control Center and opt-out documentation.
  - **T10:** Restored clean `Builds/AdbTest/iOS/Classes/UnityAppController.mm` and `UnityScene.mm`, reinstalled the clean build, uninstalled temporary XCUITest runner apps from the iPhone, and removed all temporary `/tmp` logs and device diagnostic files.
