# Fix iOS Foreground Resume AVAudioSession Clobbering, 1.5s Post-Interruption Gap, and Verify iOS Quiet Outbound Audio Ramp-Up

> **Status:** Ready with assumptions (Bug 1 is root-caused from live iOS `audiomxd` syslog and C#/Obj-C++ source, with a prerequisite 5s non-YouTube confirmation in `T01`; Bug 2 has a confirmed symptom and narrowed suspects, requiring verification in `T02` before any WebRTC APM change)
> **Linear issue:** `UNI-448`
> **Created/updated:** 2026-12-29
> **Repository / scope:** Stream Video for Unity (`Packages/StreamVideo`) for Bug 1; conditionally Stream's modified Unity WebRTC fork (`io.stream.unity.webrtc`, vendored into `Packages/StreamVideo/Runtime/Libs/io.stream.unity.webrtc`) for Bug 2 only if `T02` confirms a native WebRTC APM (`AECM` / `AGC2` / `NS`) cause. Chat SDK is out of scope. Per workspace rules, never edit `Packages/StreamVideo/Runtime/Libs/io.stream.unity.webrtc` before landing and merging the matching change in the WebRTC fork.
> **Source snapshot:** Inspected 2026-12-29 on `stream-video-unity` branch `throwaway/stress-test-20261228-2257` at commit `173ee017` (note: this throwaway branch had uncommitted local stress-test edits; implementation must start from a clean branch with a Linear issue). Package `io.getstream.video` (`Packages/StreamVideo/package.json`) reports `"version": "0.11.0"` and `"unity": "2021.3"`. Project Editor (`ProjectSettings/ProjectVersion.txt`) is `6000.6.2f1`. Vendored `io.stream.unity.webrtc` (`Packages/StreamVideo/Runtime/Libs/io.stream.unity.webrtc/package.json`) reports `"version": "3.0.0-pre.8-stream.1"` and `"unity": "2020.3"`; WebRTC fork inspected on `main` at commit `23168bd`.
> **Deliverable:** (1) Returning to an active Stream Video call on iOS — whether from the Home screen or after an interrupting app such as YouTube — immediately restores `AVAudioSession` (`PlayAndRecord`, `VideoChat`/`VoiceChat`, `48 kHz`, `10 ms` I/O buffer, stored output route, and input gain) and restarts the duplex audio unit without a 1.5s dead-audio gap or lingering Unity FMOD `AmbientSound / 24 kHz / 43 ms` clobber. (2) Verified root-cause verdict (and, if caused by WebRTC APM, a targeted fix) for the foreground 3–5s quiet outbound iOS audio ramp-up.
> **Intended reader:** A developer or AI agent who has **not** read the original debugging session.

> **Handoff rule:** This spec is the authoritative record of the agreed scope, background, investigation evidence, decisions, and completion criteria. Read it completely before editing code. **Verify first (`T01` and `T02`) before implementing fixes.** Do not assume undocumented context. Record material changes to the plan and the reasons in the decision log. Check off a task only when its acceptance and verification conditions pass.

---

## 1. Outcome and definition of done

**Goal:**
1. **Bug 1 (iOS resume / interruption `AVAudioSession` clobber & 1.5s gap):** Ensure an active iOS call survives background → foreground transitions and external audio interruptions (e.g., YouTube) with zero permanent `AVAudioSession` degradation by Unity's built-in FMOD audio layer and without waiting 1.5s for the playout stall detector when iOS omits `AVAudioSessionInterruptionTypeEnded`.
2. **Bug 2 (iOS foreground 3–5s quiet outbound audio ramp-up):** Definitively separate whether the foreground quiet-then-loud ramp on iOS is caused by Apple's system `VoiceIsolation` mic mode, WebRTC `AGC2` (`gain_controller2`), WebRTC `AECM` (`mobile_mode = true`) running on top of VPIO HW AEC, or their interaction — and apply a targeted fix only after measurements confirm the culprit.

**User/customer impact:**
- Almost all Unity iOS projects ship with Unity's built-in audio enabled (`ProjectSettings/AudioManager.asset` has `m_DisableAudio: 0`). Today, every time an iOS user backgrounds the app and returns (or returns from YouTube / another media app), Unity's engine resets `AVAudioSession` to `AmbientSound / Default / 24 kHz / 43 ms` right before `OnApplicationPause(false)`. Depending on whether the native `miniaudio` duplex unit stopped during backgrounding, users experience either a **1.5-second silent/dead mic gap** on resume or **broken VPIO / severely degraded outbound audio** until they toggle mute off and on.
- Resolving Bug 2 (or documenting/mitigating `VoiceIsolation` / tuning APM if confirmed) prevents users from sounding muted or very quiet for the first 3–5 seconds when starting to speak after silence.

**Definition of done:**
- `T01` confirms Bug 1 on a real iOS device (both Home-screen resume without YouTube and YouTube interruption resume) with `idevicesyslog` evidence.
- `T02` produces quantitative evidence isolating Bug 2 (Control Center `VoiceIsolation` vs `Standard`, Android muted vs unmuted, and pre-APM vs post-APM audio level telemetry if reproducible).
- Bug 1 fix is implemented in `Packages/StreamVideo` (`iosAudioConfig.mm`, `IOSAudioManager.cs`, `StreamVideoClient.cs`, `StreamAudioDeviceManager.cs` / `RtcSession.cs` as needed) with unit/Editor regression tests in `ResumeAudioAfterPauseTests.cs` covering all new paths.
- Live iOS device verification confirms:
  - Returning from YouTube restores audible two-way audio immediately on foreground resume (no 1.5s dead gap) and leaves `AVAudioSession` at `PlayAndRecord`, `VideoChat`/`VoiceChat`, `48000 Hz`, `~10.0 ms` I/O buffer.
  - Returning from Home screen (no YouTube, `ma_device` never stopped) does **not** leave `AVAudioSession` stuck in Unity FMOD's `AmbientSound / Default / 24 kHz / 43 ms`.
  - Background audio while minimized (before any interrupting app plays) is preserved and not torn down unnecessarily.
  - If an interruption is still active while foregrounded (e.g., Siri / incoming phone call banner), `Update()` does **not** fight the system or prematurely steal audio before the interruption ends or the app returns from background.
- If `T02` confirms a native WebRTC APM bug, Bug 2 fix is landed and merged in the WebRTC fork first, rebuilt for affected targets, synced into `Packages/StreamVideo/Runtime/Libs/io.stream.unity.webrtc/Runtime/`, and validated on device.
- `io.getstream.video` compiles and passes CI across the full documented Unity Editor range (`2021.3` minimum through `6000.x`), with no silent floor increase.

---

## 2. Problem statement and full background

### Current behavior / problem

During live two-device stress testing (iPhone 12 running `io.getstream.unityVideoSDKDemo` on iOS + Samsung Galaxy A35 `SM_A356B` running `com.Stream.StreamChatVideoSDKDemo` on Android, both connected to the same Stream Video call in the same room), the following issues were reported and investigated:

#### Incident A — Post-YouTube quiet outbound iOS audio (`11:54–11:56` and `12:15`)
1. User backgrounded the iOS app (`pause=1`) and spoke → worked fine (background audio stayed active).
2. User opened YouTube, played a video, closed YouTube → iOS audio was suspended.
3. User returned to the iOS app (`pause=0`):
   - iOS → Android audio was **very quiet** on Android (user raised Android volume `7 → 10` at `11:55:41–42`, still quiet).
   - Muting **Android's mic** (`11:55:45`) immediately made iOS → Android audio **normal/loud** (user lowered Android volume `10 → 9` at `11:55:48`).
4. In a clean repeat test (`12:15`):
   - Talked into iOS for 5s (both unmuted) → **loud** on Android.
   - Muted Android mic, talked into iOS → **loud** on Android.
   - Opened YouTube on iOS, closed it, returned to foreground (`12:15:45 → 12:15:50`) → **quiet** on Android.
   - **Muted and unmuted iOS mic** (`12:15:57 → 12:15:58`) → **2–3 seconds after unmuting, audio was loud again on Android**.

#### Incident B — 1.5-second dead audio on every YouTube resume (`12:19` and `12:32`)
- When returning to the iOS app after YouTube closed, voice was dead for **~1.5 seconds**, then suddenly started working.

#### Incident C — Foreground 3–5s quiet ramp-up with NO backgrounding or YouTube (`12:04:49` and `12:26:35`)
1. At `12:04:49` (still in the same call 9 minutes after the `11:55` YouTube test, iOS in foreground): speaking into iOS sounded either absent or very quiet on Android until ~`12:04:49–12:04:53`, when it suddenly became very loud (user had tapped Android volume `+1` twice, then immediately tapped `-1` twice).
2. At `12:26:35` (7 minutes after the `12:19` test, **zero** user actions — no pause, no YouTube, no mute, no volume change): speaking into iOS was **quiet for ~5 seconds of continuous talking, and then self-fixed** to normal loudness.
3. After switching iOS Control Center **Mic Mode** from **Voice Isolation → Standard** (`12:30–12:32`), the quiet outbound audio did not reproduce during short follow-up tests, while the **1.5-second dead gap after returning from background** still reproduced cleanly.

### Expected behavior

- Returning to an active iOS call from background (Home screen or after closing an interrupting app like YouTube) immediately restores `AVAudioSession` (`PlayAndRecord`, `VideoChat`/`VoiceChat`, `48000 Hz`, `~10 ms` I/O buffer, stored output route, max input gain when settable) and restarts the duplex audio unit when an interruption occurred, without a 1.5s dead gap and without Unity FMOD leaving the session in `AmbientSound / Default / 24 kHz / 43 ms`.
- Speaking into iOS in the foreground after idle silence produces audible, intelligible audio on remote participants promptly rather than staying quiet for 3–5 seconds.

### How we arrived at this plan (full investigation & evidence)

#### Step 1 — Ruled out Android playback volume / HAL bug (`Confirmed`)
- Inspected Android `adb logcat`, `dumpsys audio`, and `dumpsys media.audio_flinger` across `11:54:25–12:06:10` and `12:24:00–12:28:00`:
  - `AudioStreamInternalPlay_Service: doSetVolume()` stayed completely steady at `0.112202` (`STREAM_MUSIC` index `9`, `-19 dB`) from `11:55:48` through `12:04:49`, with **zero** standby, stop, start, mute, or volume-drop events.
  - At `12:04:49`, the user's `+1` volume press (`index 9 → 10`) only changed gain from `0.112202` to `0.141254` (`+2 dB`), which cannot explain going from "not going through / very quiet" to "very loud".
  - **SFU `dominantSpeakerChanged` proved the drop was on iOS outbound RTP itself:**
    - From `11:56:22` to `12:04:53`, SFU kept `dominantSpeakerChanged` on the Android participant while the user spoke into iOS, switching to the iOS participant only at `12:04:53.145` (when iOS became loud).
    - At `12:26:35` (zero volume/UI/OS events on either phone), SFU switched `dominantSpeakerChanged` to iOS at `12:26:39.651` — right after ~5 seconds of talking — and back to Android at `12:26:49.225`.
  - *(Informational Android side-finding — not the cause of this bug:* Android's Oboe `AudioStreamBuilder` opened playback with `usage = 2 (USAGE_VOICE_COMMUNICATION)`, `contentType = 1 (SPEECH)`, `perfMode = 12 (LowLatency)`, `sharing = SH` while `AudioManager` was in `MODE_NORMAL`. AAudio routed the shared stream onto the pre-existing `AudioMmapOut_86` (`output 2149`, `USAGE_MEDIA` / `STREAM_MUSIC`), so hardware volume keys controlled `STREAM_MUSIC` rather than `STREAM_VOICE_CALL`.)

#### Step 2 — Compared what iOS mic mute/unmute did vs YouTube resume (`Confirmed`)
- In the `12:15` repro, muting and unmuting the iOS mic (`12:15:57 → 12:15:58`) fixed the quiet audio after YouTube.
- Tracing `RtcSession.UpdateAudioRecording()` (`RtcSession.cs:3260–3291`) and `MiniaudioDuplexDevice.cpp:622–695`:
  - `StopLocalAudioCapture()` sets `m_captureStarted = false`, clears `m_captureTarget`, and calls `ClearAudioBuffer()`, **without** closing `m_device`.
  - `StartLocalAudioCapture()` calls `OpenDevice()`, which sees `m_deviceInitialized == true` and **returns immediately without reopening `m_device`**.
  - **The only AVAudioSession / OS-level action executed on mic unmute is `EnsureIOSAudioSessionReadyForVPIO()` → `_StreamConfigureAudioSessionForWebRTC()` (`StreamReapplySession()` + `_StreamMaximizeInputGain()`).**
- That proved the post-YouTube broken state was caused by a **corrupted/unreapplied `AVAudioSession`**, not a permanently wedged `ma_device`!

#### Step 3 — Live 35-second `idevicesyslog` capture caught Unity FMOD clobbering `AVAudioSession` + missing `InterruptionEnded` (`Confirmed`)
- Captured 579,111 raw syslog lines from the live iPhone (`PID 14248`, `AVAudioSession 0x74667`) across two YouTube interruption/resume cycles (`12:19:19–12:19:54`):
  1. **Unity FMOD unconditionally clobbers `AVAudioSession` 95ms before `OnApplicationPause(false)`:**
     ```text
     12:19:37.627 audiomxd: Client 'StreamChatVideoS(14248)' set audioCategory to 'AmbientSound'
     12:19:37.666 AudioSession: Activated session 0x74667
     12:19:37.674 audiomxd: setting sampleRate = 24000.000, bufferDuration = 0.043
     12:19:37.704 audiomxd: 'StreamChatVideoS' with [AmbientSound/Default] [Mixable] starting playing
     12:19:37.706 AURemoteIO: Starting AURemoteIO(0x123e00040)::Start (period 0.085, 2048000)
     12:19:37.713 audiomxd: kAudioSessionProperty_AudioCategory = 'ambi'
     12:19:37.719 audiomxd: kAudioSessionProperty_Mode = 'dflt'
     12:19:37.745 audiomxd: CurrentOutputDeviceBufferSize = 2048
     12:19:37.757 UIKitCore: applicationDidBecomeActive
     12:19:37.761 UnityFramework: ADBTEST event name=pause value=0
     ```
     Unity FMOD also observed `AVAudioSessionInterruptionNotification (End Interruption)` at `12:19:23.474` and immediately set `AmbientSound / Default / 24000 Hz / 43 ms` at `12:19:23.475` (0.3ms later); `iosAudioConfig.mm`'s observer happened to run after it at `12:19:24.053`.
  2. **iOS frequently omits `AVAudioSessionInterruptionTypeEnded` when switching back from YouTube:**
     - Cycle 1 (`12:19:29.8` `pause=1`): `12:19:31.058` posted `Begin Interruption (Was suspended:0)` → `12:19:31.515` `[StreamVideo iOS Audio] Interruption began` → `12:19:37.761` `pause=0` — **no `Interruption ended` ever fired**.
     - Cycle 2 (`12:19:44.8` `pause=1`): `12:19:46.189` posted `Begin Interruption (Was suspended:0)` → `12:19:46.389` `[StreamVideo iOS Audio] Interruption began` → resumed — **again no `Interruption ended` ever fired**.
  3. **Why `12:19` worked (after 1.5s) while `11:55:27` and `12:15:50` stayed broken/quiet:**
     - At `pause=0`, `StreamVideoClient.ApplyMobileApplicationPause(false)` (`StreamVideoClient.cs:484–496`) computes `audioContinued = framesNow > _iosFramesAtPause`. Because frames had ticked in background during the ~1s *before* YouTube started playing, `audioContinued` is **falsely `true`**. Because iOS didn't post `InterruptionEnded`, `ConsumeIosAudioDeviceRestartRequest()` is **`false`**. Thus `RestartAudioDevicesAfterResume()` is **skipped**.
     - `_audioDeviceManager.ReapplySelectedOutputRoute()` (`StreamAudioDeviceManager.cs:315–343`) does **not** recover `AVAudioSession`: it returns early if no route was explicitly selected, and even when called, `_StreamSetOutputRoute()` (`iosAudioConfig.mm:511–535`) only calls `StreamApplyVideoChatCategory()` + `StreamApplyStoredOutputRoute()`, **never** calling `StreamActivateAudioSession()`, `StreamApplyPreferredIOParams()` (`48 kHz / 10 ms`), or `_StreamMaximizeInputGain()`.
     - In `12:19:37` and `12:19:51`, `ma_device` had been stopped by miniaudio's `ma_ios_notification_handler` (`miniaudio.h:35584`), so `1.5s` later (`AudioDeviceCheckSettleSeconds = 1.0f + AudioDeviceCheckSampleSeconds = 0.5f`), `UpdateAudioDeviceRecovery` logged:
       `[Stream Video] Audio device is not running after resume. Restart attempt 1 of 5.` (`12:19:39.199` and `12:19:52.916`)
       and called `RestartAudioDevicesAfterResume()` → `_StreamConfigureAudioSessionForWebRTC()` → restored `PlayAndRecord / VideoChat / 48000 Hz / 10.0 ms` → audio worked!
     - By contrast, in **both** broken cases (`11:55:27` and `12:15:50`), Unity's session log contained **neither** `"Audio device is not running after resume"` **nor** `"iOS audio session requested a capture and playback restart"`. Whenever `ma_device` keeps ticking across resume (or restarts before FMOD overwrites), `BeginAudioDeviceCheck` sees `framesPlayed > baseline` and exits cleanly, leaving `AVAudioSession` clobbered in `AmbientSound / Default / 24 kHz / 43 ms` until something else invokes `_StreamConfigureAudioSessionForWebRTC()`.

#### Step 4 — Investigated Bug 2 (foreground 3–5s quiet ramp-up, `Inferred — requires T02 verification`)
- In the `12:19:25.702` syslog capture, native WebRTC logged:
  ```text
  iOS capture: category=AVAudioSessionCategoryPlayAndRecord mode=AVAudioSessionModeVideoChat
  micMode=VoiceIsolation IOBuffer=10.0ms sampleRate=48000 input=MicrophoneBuiltIn output=Speaker
  inputGain=1.00 settable=0 VPIOBypass=0 (status=0)
  ```
- Inspecting `stream_com.unity.webrtc`'s `Plugin~/WebRTCPlugin/Context.cpp:52–84`:
  - iOS runs **both** Apple VPIO hardware AEC/NS/AGC (+ user's system `micMode=VoiceIsolation` when active) **and** WebRTC software APM:
    - `echo_canceller.enabled = true`, `echo_canceller.mobile_mode = true` (**AECM** — unlike AEC3, AECM has no transparent mode; `ContextTest.cpp:1691` explicitly notes: *"Transparency is an AEC3 feature, not a property of the mobile AECM profile."*).
    - `noise_suppression.enabled = true`, `level = kVeryHigh`.
    - `gain_controller2.adaptive_digital`: `headroom_db = 3.0`, `max_gain_db = 50.0`, `initial_gain_db = 30.0`, `max_gain_change_db_per_second = 6.0`, `max_output_noise_level_dbfs = -40.0`.
- Why this matches the 3–5s ramp-up (`Inferred`):
  1. **WebRTC `AGC2` ramp math:** If AGC2's adaptive gain drops during idle noise/impacts/echo (e.g., from `+30 dB` down to `0–5 dB`, or gets capped by `max_output_noise_level_dbfs = -40`), climbing `+25–30 dB` back up at `6 dB/s` takes literally **4–5 seconds of continuous speech**.
  2. **WebRTC `AECM` double-talk suppression:** When Android's mic is unmuted in the same room, Android captures room sound / the user's voice and feeds it into iOS's `ProcessReverseStream` (`MiniaudioDuplexDevice.cpp:1221–1236`). Without transparent mode, AECM suppresses near-end speech while `ProcessReverseStream` has energy — which explains why muting Android's mic immediately restored loud iOS audio at `11:55:45`.
  3. **Apple `micMode=VoiceIsolation`:** Apple's neural voice-isolation gate runs inside VPIO before WebRTC sees samples. Switching Control Center from `Voice Isolation → Standard` stopped reproduction during a brief test at `12:32`, but a longer idle test + pre/post-APM RMS logging (`T02`) is required before concluding whether `VoiceIsolation`, `AGC2`, or `AECM` is the dominant cause.

### Why this matters for downstream Unity customers

- Customers almost never disable Unity's built-in audio (`m_DisableAudio: 1`) because their apps/games play UI sounds, SFX, or music via Unity's `AudioSource`/FMOD. Any customer with Unity audio enabled will hit Unity FMOD's `AmbientSound / Default / 24 kHz / 43 ms` clobber on every iOS background → foreground resume.
- Users regularly switch apps mid-call (messages, browser, YouTube, Control Center) and lock/unlock their phones. A 1.5s dead-mic gap on every return or silently broken VPIO/AEC after returning degrades call quality and causes support escalations.

---

## 3. Scope and non-goals

**In scope**
- **Verification first (`T01`, `T02`):** Reproduce and verify Bug 1 (Home-screen non-YouTube resume + YouTube resume) and isolate Bug 2's exact stage (Apple VPIO/`VoiceIsolation` vs WebRTC `AGC2`/`AECM`/`NS`) before making code edits.
- **Bug 1 fix (`stream-video-unity`):**
  - Track `AVAudioSessionInterruptionTypeBegan` in `Packages/StreamVideo/Runtime/Libs/iOSAudioManagers/Plugins/iOS/iosAudioConfig.mm` and expose safe resume-time consumption in `IOSAudioManager.cs` so foreground resume restarts the duplex device immediately even when iOS omits `AVAudioSessionInterruptionTypeEnded`.
  - Detect and recover Unity FMOD's `AVAudioSession` clobber on iOS foreground resume (`StreamVideoClient.ApplyMobileApplicationPause(false)` + native session health check in `iosAudioConfig.mm`) even when `ma_device` did not stop.
  - Ensure `ReapplySelectedOutputRoute()` / `_StreamSetOutputRoute()` does not leave I/O buffer duration (`43 ms`) or sample rate (`24 kHz`) degraded if invoked after an FMOD clobber.
  - Add/update Editor unit tests in `Packages/StreamVideo/Tests/Editor/ResumeAudioAfterPauseTests.cs`.
- **Bug 2 fix (conditional — gated on `T02`):**
  - Only if `T02` proves the 3–5s quiet ramp occurs inside WebRTC APM (`AGC2` / `AECM` / `NS`) rather than Apple's `VoiceIsolation`, implement and test the fix in the WebRTC fork first, rebuild iOS native binaries, and vendor `Runtime/` back into `Packages/StreamVideo/Runtime/Libs/io.stream.unity.webrtc/Runtime/`.

**Out of scope**
- Disabling Unity's built-in FMOD audio in customer projects (`ProjectSettings/AudioManager.asset` belongs to the customer).
- Rewriting Android's `AudioMmapOut` / `MODE_NORMAL` / `USAGE_MEDIA` behavior observed on Galaxy A35 (separate topic; confirmed not the cause of Bug 1 or Bug 2).
- Rewriting `miniaudio`'s `ma_ios_notification_handler` (`miniaudio.h:35584`) unless `T01` shows a native-side bug beyond `iosAudioConfig.mm` + `StreamVideoClient.cs`.
- Public API breaking changes to `IStreamVideoClient`, `IStreamAudioDeviceManager`, or `AudioOutputRoute`.
- Chat SDK (`stream-chat-unity`).

**Must preserve**
- Existing public APIs, namespaces, assembly definitions, and serialized fields across `Packages/StreamVideo`.
- Background audio continuity (`CallBackgroundAudioSession` / `SuspendAudioOnBackground = false`): **do not** unnecessarily tear down a healthy, uninterrupted background call just because Unity pauses; only restart the duplex unit on resume when an interruption occurred, frames stopped advancing, or VPIO/session degradation requires reopening the unit.
- Foreground interruption safety: **do not** call `StreamReapplySession()` or restart the audio device during `Update()` while an external interruption (phone call, Siri, alarm) is still active in the foreground; only consume the "interrupted while backgrounded" flag on `OnApplicationPause(false)`.
- Existing Android resume behavior (`RestartAudioDevicesAfterResume(nativeAudioInUse, isIos: false)` capture-then-playback order and Android route restart timing).
- **Unity Editor support floor and documented range:** Minimum Unity Editor `2021.3` (`Packages/StreamVideo/package.json` `"unity": "2021.3"`), through `2022.3`, `2023.2`, and Unity 6 (`6000.0`, `6000.1`, `6000.2`, `6000.6` project opens). Do not silently raise the minimum or introduce post-2021.3 C#/Unity APIs.

---

## 4. Decisions, rationale, and alternatives

| ID | Decision (confirmed/provisional) | Why / evidence | Alternatives rejected and why |
| --- | --- | --- | --- |
| D01 | **Verify both bugs on device (`T01`, `T02`) before editing code** (Confirmed — explicit user instruction) | Bug 1's Home-screen non-YouTube path and Bug 2's exact cause (`VoiceIsolation` vs `AGC2` vs `AECM`) have not yet been directly measured with targeted diagnostics. | Jumping straight to retuning `Context.cpp` APM parameters risks regressing UNI-363 iOS quiet-speech/impact guards (`ContextTest.cpp:1034`) if the real culprit is Apple `VoiceIsolation` or FMOD clobbering. |
| D02 | **Track `InterruptionTypeBegan` separately from `s_streamAudioDeviceRestartRequested` and consume it only on `OnApplicationPause(false)`** (Provisional — confirm in `T01`/`T03`) | Syslog proved iOS posts `Interruption began` when YouTube starts and often never posts `Interruption ended` when switching back. Setting `s_streamAudioDeviceRestartRequested = YES` on `Began` would be unsafe because `Update()` could consume it during a foreground interruption (Siri / incoming call) and fight iOS. Consuming an "interrupted" flag strictly on `OnApplicationPause(false)` restarts immediately when returning from another app while remaining safe during foreground interruptions. | Setting `s_streamAudioDeviceRestartRequested = YES` directly inside `Began` (unsafe in foreground). Reducing `AudioDeviceCheckSettleSeconds` to 0s (races with iOS hardware/route settle and still leaves FMOD clobber unfixed when `ma_device` keeps ticking). |
| D03 | **Add an explicit iOS session health check on `OnApplicationPause(false)` (category, mode, sample rate, I/O buffer duration) and run `RestartAudioDevicesAfterResume()` when unhealthy** (Updated 2026-12-29) | Syslog proved Unity FMOD sets `AmbientSound / Default / 24 kHz / 43 ms` (`2048` frames) 95ms before `OnApplicationPause(false)`, disrupting hardware input/format while `ma_device` was initialized with `kAudioUnitProperty_MaximumFramesPerSlice = 512` at `48 kHz`. Reopening the VPIO duplex unit via `RestartAudioDevicesAfterResume()` when `!sessionReady` guarantees both buses and VPIO AEC come back cleanly with zero 1.5s gap even if `AmbientSound` stopped the audio unit, while leaving healthy uninterrupted sessions (`sessionReady == true`) completely untouched. Bluetooth HFP/LE routes bypass the `sampleRate >= 44.1 kHz` and `IOBufferDuration <= 20 ms` checks to prevent false-positive restarts on 8/16 kHz headsets. | Unconditionally tearing down and reopening `ma_device` on every `OnApplicationPause(false)` (breaks uninterrupted healthy background calls). Session-only reapply without reopening `ma_device` (risks a 1.5s gap if `AmbientSound` stopped the audio unit, or a dead/desynced VPIO capture bus while playout ticks). |
| D04 | **Keep Bug 2 strictly conditional on `T02` evidence, and land any WebRTC APM change in the WebRTC fork first** (Confirmed — workspace vendoring rule) | `Packages/StreamVideo/Runtime/Libs/io.stream.unity.webrtc` is a vendored copy. Any native C++ change must merge in the WebRTC fork first, rebuild binaries, and then copy `Runtime/`. | Editing the vendored WebRTC copy directly in `stream-video-unity` (prohibited by repo rule and produces an incomplete PR). |
| D05 | **Do not modify `ProjectSettings/AudioManager.asset` as the fix** (Confirmed) | Customers control their own Unity project's audio settings and commonly need Unity audio enabled (`m_DisableAudio: 0`). The SDK must coexist with Unity FMOD enabled. | Telling all customers to disable Unity audio globally (unacceptable for games/apps using Unity `AudioSource`). |

---

## 5. Repository context and existing implementation

### Relevant components and paths

| Repository / file / symbol | Current role and behavior | Planned change / reason |
| --- | --- | --- |
| `Packages/StreamVideo/Runtime/Libs/iOSAudioManagers/Plugins/iOS/iosAudioConfig.mm` | Owns iOS `AVAudioSession` (`PlayAndRecord` + `VideoChat`/`VoiceChat`, `48 kHz`, `10 ms` I/O buffer, output route, max input gain). Observes `InterruptionNotification`, `MediaServicesWereReset`, and `RouteChange`. Only sets `s_streamAudioDeviceRestartRequested = YES` on `Ended` or `AppWasSuspended`, ignoring non-suspended `Began`. `_StreamSetOutputRoute` omits `StreamApplyPreferredIOParams` and `_StreamMaximizeInputGain`. | Track interruption-began state (`s_streamAudioInterrupted` or similar), clear on `Ended`/reconfigure/deconfigure, expose resume-only consumption (`_StreamConsumeAudioInterruptionBegan()` or similar) and a session-health check (`_StreamIsAudioSessionHealthyForWebRTC()` checking category, mode, sample rate, and I/O buffer duration). Verify whether `_StreamSetOutputRoute` should also restore preferred IO params if drifted. |
| `Packages/StreamVideo/Runtime/Libs/iOSAudioManagers/IOSAudioManager.cs` | Internal P/Invoke wrapper (`StreamVideo.Libs.iOSAudioManagers`) exposing `ConfigureForWebRTC()`, `DeconfigureAudioSession()`, `IsHardwareNoiseCancellationActive`, `ConsumeAudioDeviceRestartRequest()`, output route helpers. | Expose internal wrappers for the new native checks from `iosAudioConfig.mm`, gated with `#if UNITY_IOS && !UNITY_EDITOR` and `PlatformNotSupportedException` matching existing methods. |
| `Packages/StreamVideo/Runtime/Core/StreamVideoClient.cs` (`ApplyMobileApplicationPause`, `UpdateAudioDeviceRecovery`, lines 365–505, 894–905) | Snapshots `_iosFramesAtPause` on pause; on resume checks `audioContinued = framesNow > _iosFramesAtPause`; calls `RestartAudioDevicesAfterResume()` only if `ConsumeIosAudioDeviceRestartRequest() \|\| !audioContinued`; otherwise waits `1.0s + 0.5s = 1.5s` in `BeginAudioDeviceCheck`. | On `OnApplicationPause(false)`: (1) consume interruption-began flag and restart immediately; (2) check iOS session health (catches Unity FMOD `AmbientSound / 24 kHz / 43 ms` clobber) and reapply `EnsureIOSAudioSessionReadyForVPIO()` (or full duplex restart if `T01` shows VPIO requires reopen after FMOD `AmbientSound` clobber). Add test seams matching `IosAudioDeviceRestartRequestedForTests`. |
| `Packages/StreamVideo/Runtime/Core/LowLevelClient/RtcSession.cs` (`RestartAudioDevicesAfterResume`, `EnsureIOSAudioSessionReadyForVPIO`, `UpdateAudioRecording`, lines 1705–1850, 3230–3435) | Runs iOS resume sequence (`StopCapture → StopPlayback → ConfigureIosSession → StartPlayback → StartCapture → ApplyPlaybackState`). `EnsureIOSAudioSessionReadyForVPIO` calls `ConfigureForWebRTC()` with 1 retry. | Expose internal helper (e.g., `EnsureIosAudioSessionConfiguredAfterResume()`) if `T01` confirms session-only reapply suffices for uninterrupted Home-screen resumes; otherwise reuse `RestartAudioDevicesAfterResume()`. Log clearly when resume triggers a restart or session reapply so device session logs aren't silent. |
| `Packages/StreamVideo/Runtime/Core/DeviceManagers/StreamAudioDeviceManager.cs` (`ReapplySelectedOutputRoute`, lines 315–345) | Reapplies explicitly selected output route on resume; returns early if `!_outputRouteExplicitlySelected && !_outputRouteAppliedToBackend`. | Verify interaction with `ApplyMobileApplicationPause(false)` so `ReapplySelectedOutputRoute()` does not clobber or race with `ConfigureForWebRTC()` / `48 kHz` / `10 ms` I/O params. |
| `Packages/StreamVideo/Tests/Editor/ResumeAudioAfterPauseTests.cs` | Existing Editor test suite covering `RestartAudioDevicesAfterResume`, `OnApplicationPause`, and `UpdateAudioDeviceRecovery` via test seams (`EnableMobilePauseForTests`, `IosAudioDeviceRestartRequestedForTests`). | Add regression tests for: interruption-began without ended on resume; foreground interruption-began NOT restarting during `Update()`; FMOD `AVAudioSession` clobber detected on resume while frames continue ticking; uninterrupted healthy session NOT unnecessarily torn down. |
| WebRTC fork: `Plugin~/WebRTCPlugin/Context.cpp:52–84`, `UnityAudioTrackSource.cpp:58–108`, `Common/MiniaudioDuplexDevice.cpp:20–49, 622–695, 1170–1248`, `Plugin~/miniaudio/miniaudio.h:35584` | Owns iOS single-VPIO duplex device (`ma_device_init_one_vpio_duplex__coreaudio`), `LogCaptureSession`, `ProcessStream` / `ProcessReverseStream`, and mobile APM config (`AECM mobile_mode=true`, `NS=kVeryHigh`, `AGC2: initial=30, max=50, rate=6 dB/s, max_noise=-40 dBFS`). | **Inspect/diagnose only in `T02` first.** Do not modify unless `T02` proves Bug 2 is inside WebRTC APM. |

### Key interfaces, dependencies, and data flow

Current iOS background → foreground flow (from live `audiomxd` syslog + source):
1. `OnApplicationPause(true)` (`StreamVideoClient.cs:450–481`): records `_iosFramesAtPause = WebRTC.GetAudioPlayoutStats(...)`. If `SuspendAudioOnBackground == false` and background audio is enabled, `ma_device` keeps running.
2. While backgrounded:
   - Frames continue advancing in `AudioMixer`, so `framesNow > _iosFramesAtPause` is already `true` within ~10 ms.
   - If YouTube starts playing, iOS posts `AVAudioSessionInterruptionNotification (Begin, Was suspended: 0)`.
   - `miniaudio`'s `ma_ios_notification_handler` (`miniaudio.h:35584`) calls `ma_device_stop(m_pDevice)`.
   - `iosAudioConfig.mm` logs `Interruption began (sessionConfigured=YES)` and does nothing else (because `type != Ended && !suspended`).
3. User closes YouTube and switches back to the Unity app:
   - iOS often does **not** post `InterruptionNotification (End)`.
   - **~95 ms before `OnApplicationPause(false)`**, Unity's engine (FMOD) executes:
     - `AVAudioSession.setCategory(AmbientSound)` (`mode = Default`)
     - `setActive(YES)`
     - `setPreferredSampleRate(24000)`, `setPreferredIOBufferDuration(0.043)` (`2048` frames)
     - Starts Unity's `AURemoteIO` (`24 kHz`, `period 0.085`).
   - `OnApplicationPause(false)` runs (`StreamVideoClient.cs:482–498`):
     - `audioContinued` is `true` (stale pre-YouTube progress).
     - `ConsumeIosAudioDeviceRestartRequest()` is `false` (no `Ended` notification).
     - `RestartAudioDevicesAfterResume()` is **skipped**.
     - `BeginAudioDeviceCheck()` schedules a baseline read at `t + 1.0s` and comparison at `t + 1.5s`.
   - At `t + 1.5s`:
     - If `ma_device` was stopped, `framesPlayed == baseline` → `RestartAudioDevicesAfterResume()` runs → `_StreamConfigureAudioSessionForWebRTC()` restores `PlayAndRecord / VideoChat / 48 kHz / 10 ms` → audio recovers after a **1.5s dead gap**.
     - If `ma_device` was *not* stopped (e.g., Home screen return, or interruption ended/raced with FMOD), `framesPlayed > baseline` → check passes silently → `AVAudioSession` remains stuck in Unity FMOD's `AmbientSound / Default / 24 kHz / 43 ms` until something else calls `_StreamConfigureAudioSessionForWebRTC()`.

### Evidence and source snapshot

- **iOS `idevicesyslog` capture (2026-12-29, `12:19:19–12:19:54`):** Confirmed Unity FMOD `AmbientSound / Default / 24 kHz / 43 ms / 2048 frames` at `12:19:23.475`, `12:19:37.627`, and `12:19:51.719`; confirmed missing `Interruption ended` at `12:19:37` and `12:19:52`; confirmed `Audio device is not running after resume. Restart attempt 1 of 5.` at `12:19:39.199` and `12:19:52.916`; confirmed `micMode=VoiceIsolation` and `VPIOBypass=0` at `12:19:25.702`.
- **iOS Unity session logs (`unity_session_logs_43534.txt`):** Confirmed neither `"Audio device is not running after resume"` nor `"iOS audio session requested a capture and playback restart"` appeared on the two quiet post-YouTube resumes (`11:55:27` and `12:15:50`); confirmed mic mute/unmute (`12:15:57 → 12:15:58`) restored audio; confirmed zero pause/mute/route/session events during the `12:26:35` 5-second quiet ramp-up (`dominantSpeakerChanged` flipped to iOS at `12:26:39.651`).
- **Android `logcat` / `dumpsys audio` / `dumpsys media.audio_flinger`:** Confirmed Android playback volume (`0.112202`, `STREAM_MUSIC` index 9) was completely stable during both incidents; ruled out Android playback volume glitch.
- **Unverified facts (covered by `T01` and `T02`):**
  - Whether a plain Home-screen background → foreground (no YouTube) leaves `ma_device` ticking under FMOD's `AmbientSound / 24 kHz / 43 ms` and audibly degrades outbound iOS voice.
  - Whether calling `StreamReapplySession()` alone (without reopening `ma_device`) fully restores VPIO quality and `10 ms` I/O buffer after FMOD overwrote `AVAudioSession`, or whether `ma_device` must also be reopened once FMOD switched the session out of `PlayAndRecord / VideoChat`.
  - Whether Bug 2 (3–5s quiet ramp in foreground) reproduces with Control Center Mic Mode = `Standard` after a long idle period (~5–10 minutes), and whether the attenuation occurs pre-APM (Apple VPIO / `VoiceIsolation`) or inside WebRTC APM (`AGC2` / `AECM` / `NS`).

---

## 6. Proposed implementation

### Design

#### Part A — Bug 1 Fix (iOS resume `AVAudioSession` clobber & post-interruption 1.5s gap)

1. **Track interruption-began state safely in `iosAudioConfig.mm`:**
   - Add `static BOOL s_streamAudioInterrupted = NO;`.
   - In the `AVAudioSessionInterruptionNotification` observer (`iosAudioConfig.mm:334–356`):
     - On `AVAudioSessionInterruptionTypeBegan` (when `s_streamSessionConfigured` is `YES` and `!suspended`): set `s_streamAudioInterrupted = YES;` — do **not** call `StreamReapplySession()` or set `s_streamAudioDeviceRestartRequested = YES` here (the interrupting app/call is actively using audio).
     - On `AVAudioSessionInterruptionTypeEnded` or `suspended`: clear `s_streamAudioInterrupted = NO;`, call `StreamReapplySession()`, and set `s_streamAudioDeviceRestartRequested = YES;` (existing behavior).
   - Clear `s_streamAudioInterrupted = NO;` inside `_StreamDeconfigureAudioSession()` and inside `_StreamConfigureAudioSessionForWebRTC()` (once reconfigured).
   - Expose `int _StreamConsumeAudioInterruptionPending()` (returns `1` once if `s_streamAudioInterrupted` was set and clears it). Call this **only** from `ApplyMobileApplicationPause(false)`, **never** from `UpdateAudioDeviceRecovery()` during `Update()`.

2. **Add an iOS session-health check in `iosAudioConfig.mm`:**
   - Expose `int _StreamIsAudioSessionReadyForWebRTC()` (or extend/add alongside `_StreamIsHardwareNoiseCancellationActive()`):
     - Checks:
       - `s_streamSessionConfigured == YES` (or only called when call has active native audio)
       - `[audioSession.category isEqualToString:AVAudioSessionCategoryPlayAndRecord]`
       - `[audioSession.mode isEqualToString:AVAudioSessionModeVideoChat] || [audioSession.mode isEqualToString:AVAudioSessionModeVoiceChat]`
       - `audioSession.IOBufferDuration <= kStreamPreferredIOBufferDuration * 2.0` (`<= 20 ms`, catches FMOD's `43 ms` / `2048`-frame buffer)
       - Sample rate sanity check (e.g., `audioSession.sampleRate >= 44100.0` or logging drift from `48000`, catches FMOD's `24000 Hz` — verify in `T01` what sample rate iOS reports on Bluetooth HFP `16 kHz`/`8 kHz` so Bluetooth headsets don't trigger false-positive restarts!).
       - **Important Bluetooth caveat:** Bluetooth HFP headsets legitimately run at `16000 Hz` or `8000 Hz`! Do **not** treat `sampleRate < 44100` as unhealthy when a Bluetooth HFP/headset route is active; check `category`, `mode`, and `IOBufferDuration` (or check `sampleRate` only for built-in speaker/receiver routes, or verify exact HFP `IOBufferDuration` values).

3. **Handle Unity FMOD clobber and missed `InterruptionEnded` in `StreamVideoClient.ApplyMobileApplicationPause(false)`:**
   - On resume (`!pauseStatus`):
     - Compute:
       - `restartRequested = ConsumeIosAudioDeviceRestartRequest()`
       - `interruptedWhileBackgrounded = ConsumeIosAudioInterruptionPending()` (iOS only, with test seam like `IosAudioDeviceRestartRequestedForTests`)
       - `sessionClobbered = IsIosAudioSessionClobbered()` (iOS only, when `rtcSession.HasActiveNativeAudio`, with test seam)
       - `audioContinued = ...` (existing check)
     - Decision matrix (confirm `sessionClobbered` branch in `T01`!):
       - If `restartRequested || interruptedWhileBackgrounded || !audioContinued`: call `rtcSession.RestartAudioDevicesAfterResume()` immediately (eliminates the 1.5s dead gap after YouTube!).
       - Else if `sessionClobbered`:
         - If `T01` shows `ConfigureForWebRTC()` alone fully restores `PlayAndRecord / VideoChat / 48 kHz / 10 ms` AND audible non-degraded VPIO audio on the running duplex unit → call `rtcSession.EnsureIosAudioSessionConfiguredAfterResume()` (zero-click recovery, preserves live audio!).
         - If `T01` shows the running VPIO unit stays degraded after FMOD switched `AVAudioSession` to `AmbientSound` → call `rtcSession.RestartAudioDevicesAfterResume()`.
     - Log a clear Info/Warning message in Unity logs indicating *why* resume restarted or reconfigured audio (so future device logs distinguish `restartRequested`, `interruptedWhileBackgrounded`, `sessionClobbered`, and `!audioContinued`).
     - Keep `BeginAudioDeviceCheck(Time.unscaledTime)` as a safety net for delayed stalls.

4. **Check `AVAudioSessionInterruptionNotification (Ended)` race with Unity FMOD:**
   - In the `12:19:23` syslog, Unity FMOD's `InterruptionEnded` observer ran 0.3 ms after iOS posted the notification, and `iosAudioConfig.mm` ran after FMOD only because Unity registered earlier. Because `OnApplicationPause(false)` / `UpdateAudioDeviceRecovery` also runs `RestartAudioDevicesAfterResume()` → `EnsureIOSAudioSessionReadyForVPIO()` *after* `InterruptionEnded` (on the next Unity frame), the main risk is if `UpdateAudioDeviceRecovery` ran before FMOD's resume hook. Checking `sessionClobbered` inside `ApplyMobileApplicationPause(false)` closes that window too.

5. **Fix `_StreamSetOutputRoute` (`iosAudioConfig.mm:511–535`) defensive gap:**
   - When `_StreamSetOutputRoute` reapplies `StreamApplyVideoChatCategory()` + `StreamApplyStoredOutputRoute()`, verify whether `IOBufferDuration` drifted (`> 20 ms`) and reapply `StreamApplyPreferredIOParams()` if needed, so route changes never leave the session at FMOD's `43 ms`.

#### Part B — Bug 2 Investigation & Conditional Fix (gated on `T02`)

- **Do not change WebRTC APM config blindly.** First run `T02`:
  1. Test on device with Control Center Mic Mode = `Standard` after ~5–10 minutes idle, both with Android mic unmuted and muted.
  2. If Bug 2 still reproduces on `Standard`, instrument `UnityAudioTrackSource::PushAudioData` (temporary diagnostic build or gated debug log) to print 1/sec:
     - Pre-APM input RMS dBFS (directly from Apple VPIO)
     - Post-APM output RMS dBFS (after HPF + AECM + NS + AGC2)
     - `AudioProcessing::GetStatistics()` (`voice_detected`, `output_rms_dbfs`, `echo_return_loss_enhancement`)
     - Reverse-stream RMS dBFS (from `MiniaudioDuplexDevice::onAudioData`)
  3. Branch based on measured facts:
     - **If Pre-APM RMS itself is quiet for 5s and ramps up:** the attenuation is inside Apple's VPIO / `VoiceIsolation` / iOS hardware input chain, not WebRTC APM.
     - **If Pre-APM RMS is normal and Post-APM RMS is quiet when Android is unmuted (and jumps immediately when Android mutes):** WebRTC **AECM (`mobile_mode = true`)** double-talk suppression on top of VPIO HW AEC is the culprit; evaluate disabling software AEC on iOS when VPIO HW AEC is active (`VPIOBypass == 0` and `IOBuffer <= 20 ms`), or switching to AEC3 transparent mode, while verifying zero echo regression on speakerphone.
     - **If Pre-APM RMS is normal and Post-APM RMS ramps at ~`6 dB/s` even with Android muted:** WebRTC **AGC2** (`max_gain_change_db_per_second`, `max_output_noise_level_dbfs`, or `headroom_db` / gain drop during idle) is the culprit; tune in `stream_com.unity.webrtc` with host regression tests in `ContextTest.cpp` (preserving `UNI-363` impact and quiet-speech assertions).

### Compatibility / migration

- **No breaking changes** to public C# APIs, namespaces, package dependencies, or serialized fields.
- New native functions in `iosAudioConfig.mm` are internal (`extern "C"`) and wrapped inside `internal static class IOSAudioManager` (`StreamVideo.Libs.iOSAudioManagers`).
- Existing customers upgrading `io.getstream.video` get the iOS resume fix automatically with zero project-setting changes (even with Unity FMOD audio enabled).

### Failure modes and caveats

- **Foreground interruption trap:** Never consume `s_streamAudioInterrupted` during `Update()`. If a phone call or Siri banner interrupts while the app is still in foreground (`pause=0`), `Update()` continues running; restarting immediately would fail or steal audio from Siri/Phone. Only consume `s_streamAudioInterrupted` inside `ApplyMobileApplicationPause(false)`.
- **Bluetooth HFP sample rate trap:** Do not mark `AVAudioSession` unhealthy solely because `sampleRate == 16000` or `8000` when routed to Bluetooth HFP (`AVAudioSessionPortBluetoothHFP`), or resume will unnecessarily restart audio on AirPods/BT headsets.
- **Main-thread blocking on iOS:** `AVAudioSession` calls (`setCategory`, `setActive`) logged Apple Performance Diagnostics warnings (`SessionCore.mm:631`, `AVAudioSession_iOS.mm:978`) when called repeatedly on the main thread, taking ~100–600 ms total during a full restart. Avoid calling `RestartAudioDevicesAfterResume()` twice in quick succession on the same resume (e.g., if `ApplyMobileApplicationPause(false)` already restarted, clear `s_streamAudioDeviceRestartRequested` and `s_streamAudioInterrupted` so the next `Update()` doesn't run a duplicate restart).
- **`MiniaudioDuplexDevice.cpp:646` capture-restart invariant:** Remember `StopLocalAudioCapture()` does not close `m_device`; only `StopAudioPlayback()` closes the shared iOS duplex unit. Any full duplex reopen must keep `RtcSession.cs:1728–1750`'s `attachAfterPlayback` order (`StopCapture → StopPlayback → ConfigureIosSession → StartPlayback → StartCapture → ApplyPlaybackState`).
- **Stale session log visibility:** Previously `ApplyMobileApplicationPause(false)` called `RestartAudioDevicesAfterResume()` silently without logging, making it impossible to tell from `unity_session_logs_43534.txt` whether resume restarted audio or skipped it. Add concise `_logs.Info` / `_logs.Warning` lines on each branch.

---

## 7. SDK Consumer Compatibility Contract

This section is mandatory for changes to Stream's Unity Video SDK and its custom WebRTC fork. **The SDK is a plugin installed into customers' existing Unity projects.**

- **Namespace and symbol hygiene:** Keep all C# changes inside existing `internal` types in `StreamVideo.Libs.iOSAudioManagers`, `StreamVideo.Core`, `StreamVideo.Core.LowLevelClient`, and `StreamVideo.Core.DeviceManagers`. Keep Objective-C++ symbols in `iosAudioConfig.mm` prefixed with `_Stream` (`extern "C"`) and `static` for file-local helpers to prevent symbol collisions with customer/third-party iOS native plugins. Owned by `T03`, `T04`.
- **Assembly isolation:** `IOSAudioManager.cs` lives in `StreamVideo.Libs.asmdef`; `StreamVideoClient.cs` / `RtcSession.cs` / `StreamAudioDeviceManager.cs` live in `StreamVideo.Core.asmdef`; tests live in `StreamVideo.Tests.asmdef` under `#if STREAM_TESTS_ENABLED`. No new `.asmdef` files or cross-boundary references are needed; runtime must not reference Editor assemblies. Owned by `T03`, `T04`, `T05`.
- **Managed dependency coexistence:** No new managed dependencies or DLLs. Existing `com.unity.nuget.newtonsoft-json` (`3.2.0`) and `Google.Protobuf` are untouched. Not affected beyond preserving existing manifests.
- **Native dependency coexistence and Unity-version parity:**
  - Bug 1 edits only `Packages/StreamVideo/Runtime/Libs/iOSAudioManagers/Plugins/iOS/iosAudioConfig.mm` (compiled directly by Xcode into `UnityFramework`, no prebuilt binary change, no conflict with `com.unity.webrtc`). Verify `iosAudioConfig.mm.meta` remains untouched and iOS-only.
  - Bug 2 (only if `T02` triggers `T08`): native C++ changes MUST land and merge in the WebRTC fork first, rebuild iOS framework/xcframework (and any affected host/mobile binaries), and copy only `Runtime/` (never overwriting SDK `package.json`, README, changelog, license, notices, or `Editor/*.meta`) while maintaining full Unity `2021.3`–`6000.x` parity. Owned by `T08`.
- **Distribution and installation:** Keep all runtime files inside `Packages/StreamVideo/Runtime/...`; keep this spec in `docs/specs/` (outside `Packages/StreamVideo` and `Assets/`). No new files requiring Unity `.meta` generation are expected for Bug 1 (edits only to existing files). Do not commit local stress-test edits from `throwaway/stress-test-20261228-2257`. Owned by `T03`–`T07`.
- **Supported Unity Editor versions:** Preserve full compatibility from **Unity 2021.3** through **Unity 6 (`6000.x`)**. All C# additions in `IOSAudioManager.cs` and `StreamVideoClient.cs` must use C# 8/9-compatible syntax supported by Unity 2021.3 (`STANDARD_2_x` and `NET_4_x`), and all Obj-C++ APIs in `iosAudioConfig.mm` (`AVAudioSession.category`, `mode`, `IOBufferDuration`, `sampleRate`, `AVAudioSessionInterruptionNotification`) are standard iOS 17+ (in fact iOS 7+) Foundation/AVFAudio APIs. Owned by `T03`, `T04`, `T06`.
- **Supported-platform accuracy:** Verified against `README.md` (lines 46–56) and `.github/workflows/main.ci.cd.workflow.yml` (lines 55–61): supported players are IL2CPP-only **Android ARM64 (min API 23, Compile SDK 33+)**, **iOS 17.0+ ARM64 device**, **Windows x64**, **macOS 12.0+ Apple Silicon**. Not targets: Linux, WebGL, UWP, Mono, iOS Simulator, Intel Mac. Guard all new iOS P/Invokes strictly with `#if UNITY_IOS && !UNITY_EDITOR` so Android/Windows/macOS/Editor builds compile cleanly and never link missing `_Stream*` symbols. Owned by `T03`, `T04`, `T06`.
- **Unity lifecycle, stability, and footprint:** Reset `s_streamAudioInterrupted` cleanly on `_StreamDeconfigureAudioSession()` (call end / client dispose) and on reconfigure so stale state never leaks across calls or scene reloads. Avoid duplicate main-thread `AVAudioSession` reconfigurations during a single resume. Owned by `T03`, `T04`, `T05`.
- **Backwards compatibility:** Zero public API changes, zero serialized field changes, zero upgrade migration steps. Existing `IOSAudioManager` behavior on non-iOS (`PlatformNotSupportedException`) and `StreamVideoClient` Editor test seams remain intact. Owned by `T04`, `T05`.
- **Customer-project smoke test:** Verify in a clean consumer Unity project (with default Unity audio enabled, `m_DisableAudio: 0`) built for iOS IL2CPP ARM64 on a physical iPhone (see `T07`). Owned by `T07`.

### Mandatory Unity Editor version-range compatibility matrix

**Source resolution (verified 2026-12-29):**
- `stream-video-unity/README.md` (commit `173ee017`, lines 46–56): *"The minimum editor is Unity 2021.3. CI tests Android IL2CPP on 2021.3.36f1, 2021.3.45f2, 2022.3.62f2, 2023.2.20f1, 6000.0.63f1, 6000.1.17f1, and 6000.2.12f1. Unity 6000.6 opens the project."*
- `Packages/StreamVideo/package.json` (`0.11.0`): `"unity": "2021.3"`.
- `.github/workflows/main.ci.cd.workflow.yml` (lines 55–61): matches the exact 7 Editor images listed in `README.md`.
- `ProjectSettings/ProjectVersion.txt`: `6000.6.2f1`.
- `Packages/StreamVideo/Runtime/Libs/io.stream.unity.webrtc/package.json` (`3.0.0-pre.8-stream.1`): `"unity": "2020.3"` (compatible with Video's `2021.3` floor).
- Note on `README.md` vs `ProjectVersion.txt`: `README.md` explicitly states *"CI tests Android IL2CPP on ... 6000.2.12f1. Unity 6000.6 opens the project."* No conflict; `2021.3` is the confirmed minimum floor.

| SDK / component | Oldest supported Editor & source | Other explicitly supported Editor families | Latest explicitly supported Editor family & source | Native/dependency implications | Evidence status |
| --- | --- | --- | --- | --- | --- |
| Stream Video SDK (`io.getstream.video` `0.11.0`) | `2021.3` (`2021.3.36f1` & `2021.3.45f2` in `README.md` + `package.json` + CI) | `2022.3` (`2022.3.62f2`), `2023.2` (`2023.2.20f1`), `6000.0` (`6000.0.63f1`), `6000.1` (`6000.1.17f1`), `6000.2` (`6000.2.12f1`) | `6000.2` in CI (`README.md` / workflow); `6000.6.2f1` project Editor (`ProjectVersion.txt`) | C# 9 max, `STANDARD_2_x` & `NET_4_x`, IL2CPP-only players, iOS 17.0+ Xcode compilation of `iosAudioConfig.mm` | Confirmed |
| Native Unity WebRTC fork (`io.stream.unity.webrtc` `3.0.0-pre.8-stream.1`, conditional on `T02`) | `2020.3` in vendored `package.json` (must match Video `2021.3` floor) | Must cover all Video-supported Editors (`2021.3`–`6000.x`) | Must match Video documented max (`6000.2` CI / `6000.6`) | Only touched if `T02` confirms Bug 2 is in native WebRTC APM; requires fork PR + native rebuild + Runtime sync | Confirmed |
| Stream Chat SDK | Not applicable — Chat SDK is out of scope | Not applicable | Not applicable | Not applicable | Excluded |

**Oldest-version API and dependency audit:**
- `IOSAudioManager.cs` / `StreamVideoClient.cs` / `RtcSession.cs`: Only standard `System`, `System.Runtime.InteropServices`, and existing SDK types; no Unity APIs introduced after `2021.3`, no C# 10+ syntax (no file-scoped namespaces, no `required` members, no primary constructors), no new UPM packages.
- `iosAudioConfig.mm`: Uses standard iOS `AVAudioSession` properties (`category`, `mode`, `IOBufferDuration`, `sampleRate`, `AVAudioSessionInterruptionNotification`) supported since well before iOS 17.0 (SDK minimum iOS version).
- **Risk:** Ensure `#if UNITY_IOS && !UNITY_EDITOR` guards wrap every new `[DllImport("__Internal")]` so IL2CPP builds on Android/Windows/macOS (including `2021.3.36f1` `STANDARD_2_x` and `2021.3.45f2` `NET_4_x`) never fail with unresolved externals. Owned by `T03`, `T04`, `T06`.

**Required verification approach:**
- **GitHub Actions CI (PR branch):** Run full EditMode/PlayMode test suite and the Android IL2CPP multi-Editor matrix (`2021.3.36f1` oldest floor, `2022.3.62f2` middle LTS, `6000.2.12f1` newest CI Editor) to verify zero cross-platform/version compilation regressions.
- **Physical iOS device build (Build Request — CI cannot run live iPhone audio hardware tests):** Build iOS IL2CPP ARM64 (with default Unity audio enabled, `m_DisableAudio: 0`) and run the verification scenarios in `T01`, `T02`, and `T07` on a physical iPhone 12+ (iOS 17+) paired with a second device (Android or second iPhone).

**Version-range release gate:**
- All CI checks green on oldest (`2021.3.36f1` / `2021.3.45f2`), middle (`2022.3.62f2`), and newest (`6000.2.12f1`) documented Editors.
- Physical iOS device Build Request passes all Bug 1 resume scenarios with `idevicesyslog` confirming `PlayAndRecord / VideoChat / 48000 Hz / 10.0 ms` after both Home-screen resume and YouTube resume.
- If `T08` modifies the WebRTC fork, WebRTC ↔ Video parity must also pass via Video's packaged `Runtime/` across the same CI matrix + physical iOS device.

**Applicability and decisions for this change:**
- Most critical contract items: `#if UNITY_IOS` guard discipline (`T03`/`T04`), Unity FMOD coexistence with `m_DisableAudio: 0` (`T01`/`T07`), Bluetooth HFP sample-rate coexistence (`T03`/`T07`), and WebRTC fork vendoring discipline if `T08` is triggered.

---

## 8. Ordered implementation tasks

### Phase 1 — Verify Before Fixing (mandatory prerequisites)

- [ ] **T01 — Verify Bug 1 on physical iOS device (Home-screen resume without YouTube + YouTube resume)**
  - **Why / background:** We already caught Unity FMOD setting `AmbientSound / Default / 24 kHz / 43 ms` during YouTube resumes (`12:19:37`, `12:19:51`), where `ma_device` happened to stop so the 1.5s stall check masked the permanent clobber. We have **not** yet directly captured `idevicesyslog` during a plain Home-screen background → foreground resume (no YouTube), nor confirmed whether `StreamReapplySession()` alone restores VPIO when `ma_device` is still running vs requiring a full duplex restart.
  - **Work:**
    1. Start a two-device call (iPhone + Android/second device) using the current iOS build (Unity audio enabled, `m_DisableAudio: 0`) with iOS Control Center Mic Mode set to `Standard`.
    2. Attach foreground `idevicesyslog` (do **not** background it across shell turns; run inside one bounded `timeout 35 idevicesyslog -u <udid>` command).
    3. **Scenario 1A (Home screen, NO YouTube):** Speak 3s (confirm loud) → swipe to Home screen for ~3s (speak in background if desired) → return to the app → speak 5s. Check:
       - Does `audiomxd` log `AmbientSound / Default / 24000 / 0.043` before `pause=0`?
       - Does `Audio device is not running after resume` fire? (Expected: **NO**, because `ma_device` never stopped.)
       - Is `AVAudioSession` left stuck in `AmbientSound / Default / 24 kHz / 43 ms`? Does outbound iOS voice degrade or break VPIO AEC?
       - Does muting/unmuting the iOS mic (`_StreamConfigureAudioSessionForWebRTC()`) restore `PlayAndRecord / VideoChat / 48 kHz / 10 ms` and normal voice *without* reopening `ma_device`?
    4. **Scenario 1B (YouTube interruption):** Open YouTube, play briefly, close YouTube, return to the app. Confirm whether `Interruption began` fires, `Interruption ended` is omitted, and audio is dead for ~1.5s until `Audio device is not running after resume. Restart attempt 1 of 5.`.
    5. Record the verified outcomes in Section 12 Progress notes and finalize `D03` (session-only reapply vs full duplex restart when `sessionClobbered && !interrupted`).
  - **Touchpoints:** Physical iPhone + second device; live `idevicesyslog` and Unity session log (`Documents/unity_session_logs_43534.txt`). No code edits.
  - **Dependencies:** D01.
  - **Caveats:** Do not leave `idevicesyslog` running in a background `nohup` shell command (sandboxed/managed shells terminate child processes when a turn ends). Run `timeout <N> idevicesyslog ...` in the foreground.
  - **Done when:** Both 1A and 1B are observed with timestamps from `audiomxd` and `StreamChatVideoSDK`, and `D03`'s exact recovery action (session reapply vs duplex reopen on FMOD clobber) is confirmed.
  - **Verify:** Filtered `idevicesyslog` excerpt attached to Section 12 Progress notes.

- [ ] **T02 — Verify Bug 2 root cause (foreground 3–5s quiet outbound iOS audio ramp-up)**
  - **Why / background:** Two foreground incidents (`12:04:49` and `12:26:35`) had zero pause/route/mute/volume events and showed ~4–5s of quiet outbound iOS speech before self-fixing (`dominantSpeakerChanged` flipped to iOS at `12:04:53` and `12:26:39`). Switching iOS Control Center Mic Mode from `Voice Isolation → Standard` stopped reproduction during a brief test, leaving three candidates: (a) Apple `VoiceIsolation` mic mode, (b) WebRTC `AGC2` (`6 dB/s` ramp after idle gain drop), or (c) WebRTC `AECM` (`mobile_mode = true`) double-talk suppression when Android mic is unmuted in the same room.
  - **Work:**
    1. **Test 2A (Mic Mode A/B after real idle window):** Keep a live two-device call idle for ~5–8 minutes in foreground with Mic Mode = `Standard` and Android mic unmuted; then speak into iOS. Repeat with Mic Mode = `Voice Isolation`. Note whether the 3–5s quiet ramp occurs under `Standard`, `Voice Isolation`, or both.
    2. **Test 2B (Android muted vs unmuted):** When the quiet state reproduces, mute Android's mic mid-sentence (or compare idle-then-talk with Android mic muted vs unmuted) to confirm whether `ProcessReverseStream` energy (AECM) triggers or sustains the suppression.
    3. **Test 2C (Only if Bug 2 reproduces on `Standard`):** Temporarily instrument `UnityAudioTrackSource::PushAudioData` + `MiniaudioDuplexDevice::onAudioData` (in a local diagnostic build from the WebRTC fork) to log 1/sec: pre-APM mic RMS dBFS, post-APM output RMS dBFS, `AudioProcessing::GetStatistics()` (`voice_detected`, `output_rms_dbfs`, `echo_return_loss_enhancement`), and reverse-stream RMS dBFS.
    4. Record a definitive verdict in Section 4 / Section 12:
       - If **Apple `VoiceIsolation` only**: document the finding, skip `T08`, and decide with the user whether any docs/UX guidance is desired.
       - If **WebRTC `AGC2` or `AECM`**: unlock `T08` with the measured pre/post-APM numbers.
  - **Touchpoints:** Physical iPhone + Android device; optionally temporary diagnostic logging in WebRTC fork (`Plugin~/WebRTCPlugin/UnityAudioTrackSource.cpp`, `Common/MiniaudioDuplexDevice.cpp`).
  - **Dependencies:** D01.
  - **Caveats:** Do not tune `Context.cpp` APM parameters without pre-APM vs post-APM proof; `UNI-363` (`ContextTest.cpp:1034`) already showed naive gain cuts lower normal speech.
  - **Done when:** Bug 2 is definitively attributed to either Apple `VoiceIsolation`/VPIO, WebRTC `AGC2`, WebRTC `AECM`, or marked non-reproducible on `Standard` after an extended idle window.
  - **Verify:** Logged timestamps + `dominantSpeakerChanged` (and pre/post-APM RMS if `Test 2C` ran) recorded in Section 12.

---

### Phase 2 — Implement Bug 1 Fix (`stream-video-unity`)

- [x] **T03 — Prepare clean Linear issue & bugfix branch, and update `iosAudioConfig.mm` + `IOSAudioManager.cs`**
  - **Why / background:** `iosAudioConfig.mm` currently ignores `AVAudioSessionInterruptionTypeBegan` (non-suspended) and provides no session-health check covering Unity FMOD's `AmbientSound / Default / 24 kHz / 43 ms` clobber.
  - **Work:**
    1. Check/create a Linear issue for Bug 1 and branch `bugfix/<issue-id>-ios-resume-audio-session` from clean `main` (never carry uncommitted edits from `throwaway/stress-test-20261228-2257`, and never discard uncommitted changes on the throwaway branch).
    2. In `Packages/StreamVideo/Runtime/Libs/iOSAudioManagers/Plugins/iOS/iosAudioConfig.mm`:
       - Add `static BOOL s_streamAudioInterrupted = NO;`.
       - In the `AVAudioSessionInterruptionNotification` observer:
         - When `type == AVAudioSessionInterruptionTypeBegan && !suspended && s_streamSessionConfigured`: set `s_streamAudioInterrupted = YES;` (do **not** reapply session or set `s_streamAudioDeviceRestartRequested` here).
         - When `(type == AVAudioSessionInterruptionTypeEnded || suspended) && s_streamSessionConfigured`: clear `s_streamAudioInterrupted = NO;`, reapply session, set `s_streamAudioDeviceRestartRequested = YES;`.
       - Clear `s_streamAudioInterrupted = NO;` in `_StreamConfigureAudioSessionForWebRTC()` and `_StreamDeconfigureAudioSession()`.
       - Add `extern "C" int _StreamConsumeAudioInterruptionPending()` returning `1` once if `s_streamAudioInterrupted` was `YES`, and resetting it to `NO`.
       - Add `extern "C" int _StreamIsAudioSessionReadyForWebRTC()` returning `1` iff:
         - `category` is `AVAudioSessionCategoryPlayAndRecord`,
         - `mode` is `AVAudioSessionModeVideoChat` or `AVAudioSessionModeVoiceChat`,
         - `IOBufferDuration <= kStreamPreferredIOBufferDuration * 2.0` (catches FMOD's `43 ms` / `2048` frames),
         - and (only when **not** routed to Bluetooth HFP / headset, or if `T01` confirms a safe threshold) `sampleRate >= 44100.0` (catches FMOD's `24 kHz` without false-positiving on Bluetooth HFP `16 kHz`/`8 kHz`).
       - In `_StreamSetOutputRoute(int route)`: if `IOBufferDuration > kStreamPreferredIOBufferDuration * 2.0`, also call `StreamApplyPreferredIOParams()` so route reapplication doesn't leave FMOD's `43 ms` buffer intact.
    3. In `Packages/StreamVideo/Runtime/Libs/iOSAudioManagers/IOSAudioManager.cs`:
       - Add `[DllImport("__Internal")]` declarations inside `#if UNITY_IOS && !UNITY_EDITOR` and internal methods `ConsumeAudioInterruptionPending()` and `IsAudioSessionReadyForWebRTC` (throwing `PlatformNotSupportedException` on non-iOS, matching existing conventions).
  - **Touchpoints:**
    - `Packages/StreamVideo/Runtime/Libs/iOSAudioManagers/Plugins/iOS/iosAudioConfig.mm`
    - `Packages/StreamVideo/Runtime/Libs/iOSAudioManagers/IOSAudioManager.cs`
  - **Dependencies:** T01, D02, D03.
  - **Caveats:**
    - Guard all `[DllImport("__Internal")]` with `#if UNITY_IOS && !UNITY_EDITOR`.
    - Do not trigger false-positive unhealthy checks on Bluetooth HFP headsets (`16 kHz` / `8 kHz` sample rates).
    - Do not modify `iosAudioConfig.mm.meta` or `IOSAudioManager.cs.meta`.
  - **Done when:** Native Objective-C++ and C# wrappers implement interruption-began tracking and session-health checking cleanly without breaking non-iOS compilation.
  - **Verify:** Static check of `#if UNITY_IOS && !UNITY_EDITOR` guards, symbol names, and C# 9 / Unity 2021.3 compatibility; followed by `T06` CI and `T07` iOS device build.

- [x] **T04 — Update `StreamVideoClient.ApplyMobileApplicationPause(false)` and `RtcSession` iOS resume handling**
  - **Why / background:** `ApplyMobileApplicationPause(false)` currently skips restart/reconfiguration whenever `framesNow > _iosFramesAtPause` and no `InterruptionEnded` arrived, causing both the 1.5s dead gap after YouTube and permanent FMOD `AmbientSound / 24 kHz / 43 ms` clobber when `ma_device` kept ticking.
  - **Work:**
    1. In `Packages/StreamVideo/Runtime/Core/StreamVideoClient.cs`:
       - Add internal test seams matching `IosAudioDeviceRestartRequestedForTests`: e.g. `IosAudioInterruptionPendingForTests` (`bool`) and `IosAudioSessionReadyForTests` (`bool?`), plus helper methods `ConsumeIosAudioInterruptionPending()` and `IsIosAudioSessionReadyForWebRTC()`.
       - In `ApplyMobileApplicationPause(false)`:
         - Read `restartRequested = ConsumeIosAudioDeviceRestartRequest()`, `interruptedWhileBackgrounded = ConsumeIosAudioInterruptionPending()`, and `sessionReady = IsIosAudioSessionReadyForWebRTC()`.
         - If `restartRequested || interruptedWhileBackgrounded || !audioContinued`:
           - Log an informative reason (e.g., `Restarting audio devices on resume (restartRequested=..., interrupted=..., audioContinued=...)`) and call `rtcSession.RestartAudioDevicesAfterResume()`.
         - Else if `rtcSession.HasActiveNativeAudio && !sessionReady`:
           - Apply the action confirmed by `T01` (`D03`): either `rtcSession.EnsureIosAudioSessionReadyAfterResume()` (reapplying `EnsureIOSAudioSessionReadyForVPIO` without tearing down a healthy `ma_device`) OR `rtcSession.RestartAudioDevicesAfterResume()` (if `T01` proved VPIO requires reopen after FMOD `AmbientSound`). Log the action clearly.
         - Keep `_audioDeviceManager.ReapplySelectedOutputRoute()` and `BeginAudioDeviceCheck(Time.unscaledTime)` afterward.
       - Ensure `UpdateAudioDeviceRecovery()` does **not** consume `ConsumeIosAudioInterruptionPending()` (that flag is resume-only per `D02`).
       - Ensure calling `RestartAudioDevicesAfterResume()` inside `ApplyMobileApplicationPause(false)` leaves `s_streamAudioDeviceRestartRequested` and `s_streamAudioInterrupted` cleared so the immediately following `Update()` frame does not trigger a duplicate restart.
    2. In `Packages/StreamVideo/Runtime/Core/LowLevelClient/RtcSession.cs`:
       - If `D03` selects session-only reapply on FMOD clobber, add `internal virtual void EnsureIosAudioSessionReadyAfterResume()` calling `EnsureIOSAudioSessionReadyForVPIO(nameof(EnsureIosAudioSessionReadyAfterResume))` (behind `#if UNITY_IOS && !UNITY_EDITOR` / `UseNativeAudioBindings`) so `ResumeAudioAfterPauseTests` can verify it.
  - **Touchpoints:**
    - `Packages/StreamVideo/Runtime/Core/StreamVideoClient.cs`
    - `Packages/StreamVideo/Runtime/Core/LowLevelClient/RtcSession.cs`
  - **Dependencies:** T01, T03, D02, D03.
  - **Caveats:**
    - Do not regress Android `OnApplicationPause(false)` behavior (`ConsumeIosAudioInterruptionPending()` and `!IsIosAudioSessionReadyForWebRTC()` must be no-ops on non-iOS).
    - Do not call `EnsureIOSAudioSessionReadyForVPIO` when there is no active call (`!rtcSession.HasActiveNativeAudio`), so backgrounding/resuming in a lobby doesn't hijack `AVAudioSession` before a call starts.
    - Keep `ApplyMobileApplicationPause(true)` and background audio continuity intact when `SuspendAudioOnBackground == false`.
  - **Done when:** Resume logic handles missed `InterruptionEnded`, FMOD session clobber, and healthy uninterrupted background calls with explicit logging and zero duplicate restarts.
  - **Verify:** `T05` Editor unit tests + `T06` CI + `T07` physical iOS device test.

- [ ] **T05 — Add Editor regression tests in `ResumeAudioAfterPauseTests.cs`**
  - **Why / background:** Lock down all new iOS resume/interruption branches and prevent regressions across future refactors without needing a device for logic validation.
  - **Work:**
    - Follow `.cursor/skills/write-test/SKILL.md` conventions (`#if STREAM_TESTS_ENABLED`, existing naming `When_<condition>_expect_<result>`).
    - Add tests to `Packages/StreamVideo/Tests/Editor/ResumeAudioAfterPauseTests.cs`:
      1. `When_ios_interruption_began_without_end_and_frames_advanced_before_interruption_expect_immediate_restart_on_resume` (verifies `audioContinued == true` no longer suppresses immediate restart when `IosAudioInterruptionPendingForTests == true`).
      2. `When_ios_interruption_began_while_foregrounded_expect_update_does_not_restart_before_end_or_resume` (verifies `UpdateAudioDeviceRecovery` does **not** consume the interruption-began flag).
      3. `When_ios_audio_session_is_clobbered_on_resume_while_frames_continue_expect_session_recovered` (verifies FMOD clobber recovery when `IosAudioSessionReadyForTests == false` and `audioContinued == true`).
      4. `When_ios_audio_session_is_clobbered_with_no_active_call_expect_no_reconfigure_or_restart` (verifies lobby resume does not touch `AVAudioSession`).
      5. `When_ios_background_audio_continues_healthy_without_interruption_expect_no_unnecessary_restart` (preserves existing non-disruptive resume guarantee).
      6. Verify duplicate restart does not happen on the `Update()` tick immediately after `OnApplicationPause(false)` consumed both flags.
  - **Touchpoints:** `Packages/StreamVideo/Tests/Editor/ResumeAudioAfterPauseTests.cs`.
  - **Dependencies:** T04.
  - **Caveats:** Must compile under `#if STREAM_TESTS_ENABLED` on Unity `2021.3` through `6000.x` (no C# 10+ syntax).
  - **Done when:** All new and existing tests in `ResumeAudioAfterPauseTests.cs` pass in CI.
  - **Verify:** GitHub Actions CI EditMode test run (`T06`).

---

### Phase 3 — Verification & Device Acceptance (Bug 1)

- [ ] **T06 — Validate via GitHub Actions CI across documented Unity Editor range (`2021.3`–`6000.x`)**
  - **Why / background:** Enforce oldest-first Unity compatibility (`2021.3.36f1` / `2021.3.45f2`) and cross-platform guard correctness (`#if UNITY_IOS`) without invoking local Unity builds.
  - **Work:**
    1. Push the `bugfix/<issue-id>-...` branch and open a draft/PR (only after local static checks on `.asmdef`, `#if UNITY_*` guards, C# 9 compatibility, and `DocsCodeSamples/` pass).
    2. Monitor GitHub Actions CI (`main.ci.cd.workflow.yml`): EditMode tests, PlayMode tests, and the multi-Editor Android IL2CPP build matrix (`2021.3.36f1`, `2021.3.45f2`, `2022.3.62f2`, `2023.2.20f1`, `6000.0.63f1`, `6000.1.17f1`, `6000.2.12f1`).
    3. Use `python3 ~/.cursor/scripts/ci-digest.py <pr-or-run-id>` on any failure and fix before proceeding.
  - **Touchpoints:** GitHub Actions CI on the PR branch.
  - **Dependencies:** T03, T04, T05.
  - **Caveats:** Per policy, do not merge without an approving human review; do not run local Unity CLI tests unless explicitly requested.
  - **Done when:** All required CI workflows are green across all 7 Editor matrix rows and all tests pass.
  - **Verify:** Green GitHub Actions run URL recorded in Section 12.

- [ ] **T07 — Physical iOS device Build Request & verification (with Unity FMOD enabled)**
  - **Why / background:** CI does not run physical iOS `AVAudioSession` / VPIO / YouTube interruption tests or clean consumer iOS builds.
  - **Work:**
    1. Issue a concise **Build Request** to the user (branch/commit, Unity version, iOS IL2CPP ARM64, `m_DisableAudio: 0` default Unity audio enabled, test steps).
    2. Verify on a physical iPhone (iOS 17+) in a two-device call with live `idevicesyslog` attached:
       - **Case 1 (Home screen → return, NO YouTube):** `AVAudioSession` is restored to `PlayAndRecord`, `VideoChat`, `48000 Hz`, `10.0 ms` I/O buffer immediately on `pause=0`; voice stays loud and clean; VPIO HW AEC remains active.
       - **Case 2 (YouTube play → close → return, with no `Interruption ended`):** `RestartAudioDevicesAfterResume()` runs immediately at `pause=0` (not 1.5s later); voice works right away; `Audio device is not running after resume` does **not** fire.
       - **Case 3 (Bluetooth headset / AirPods connected, if available):** Home-screen resume does **not** false-trigger restart due to `16 kHz`/`8 kHz` HFP sample rate; audio stays routed to headset.
       - **Case 4 (Foreground Siri / incoming interruption):** `Update()` does not prematurely restart or steal audio while interruption is active; resumes cleanly when interruption ends.
       - **Case 5 (Clean consumer project smoke test):** Package `io.getstream.video` imported via UPM in a fresh project with default Unity audio (`m_DisableAudio: 0`) compiles and builds for iOS IL2CPP ARM64.
  - **Touchpoints:** Physical iPhone + second device; `idevicesyslog` + Unity session logs.
  - **Dependencies:** T06.
  - **Caveats:** Verify both with iOS Control Center Mic Mode = `Standard` and `Voice Isolation` if applicable.
  - **Done when:** Cases 1, 2, 4, and 5 pass on physical device (and Case 3 if headset is available, else mark Case 3 explicitly `Unavailable` in Section 9).
  - **Verify:** `idevicesyslog` lines showing `Configured: category=AVAudioSessionCategoryPlayAndRecord mode=AVAudioSessionModeVideoChat sampleRate=48000 IOBuffer=10.0ms ... OK` immediately after `pause=0`, plus audible two-way voice confirmation.

---

### Phase 4 — Conditional Bug 2 Fix (ONLY if `T02` proves a WebRTC APM root cause)

- [ ] **T08 — [Conditional on `T02`] Fix WebRTC APM (`AGC2` / `AECM`) in the WebRTC fork, rebuild binaries, and vendor into `stream-video-unity`**
  - **Why / background:** Only execute if `T02` proves that Bug 2 (3–5s quiet outbound ramp-up or double-talk suppression) occurs *inside* WebRTC APM on `Standard` Mic Mode (pre-APM RMS normal, post-APM RMS suppressed/ramping).
  - **Work:**
    1. Create a Linear issue and branch in the WebRTC fork (`stream_com.unity.webrtc`).
    2. Implement the minimal fix indicated by `T02` in `Plugin~/WebRTCPlugin/Context.cpp` (and/or `UnityAudioTrackSource.cpp` / `MiniaudioDuplexDevice.cpp`).
    3. Add C++ host regression tests in `Plugin~/WebRTCPluginTest/ContextTest.cpp` covering the reproduced scenario while keeping all existing `UNI-361` and `UNI-363` tests (`IosQuietSpeechAndImpactsDuringSpeechPauses`, `DelayedSpeakerEchoWithChangingLatencyAndQuietDoubleTalk`, `NearEndSpeechKeepsItsLevelWhileTakingTurnsWithFarEnd`) green.
    4. Rebuild affected native plugin binaries in the WebRTC fork (using the `native-builder` subagent + quiet build wrapper per workspace rules).
    5. Land and merge the WebRTC fork PR (with required human approval).
    6. Copy the merged fork's `Runtime/` directory over `Packages/StreamVideo/Runtime/Libs/io.stream.unity.webrtc/Runtime/` (never replacing `package.json`, README, changelog, license, third-party notices, or `Editor/*.meta`), verify CI across `2021.3`–`6000.x`, and re-verify on physical iPhone + Android (echo check + 5–10 min idle-then-talk check).
  - **Touchpoints:**
    - WebRTC fork: `Plugin~/WebRTCPlugin/Context.cpp`, `Plugin~/WebRTCPluginTest/ContextTest.cpp`, rebuilt iOS (and any affected) native binaries.
    - `stream-video-unity`: `Packages/StreamVideo/Runtime/Libs/io.stream.unity.webrtc/Runtime/`.
  - **Dependencies:** T02 (strict gate — mark N/A with rationale if `T02` proves Bug 2 is Apple `VoiceIsolation`-only).
  - **Caveats:** Must not break speakerphone echo cancellation on iOS (verify both with `VPIOBypass=0` and worst-case loud far-end playback) or violate the vendored WebRTC fork workflow rule.
  - **Done when:** WebRTC fork PR is merged, vendored into `stream-video-unity`, CI passes across `2021.3`–`6000.x`, and physical device test confirms prompt normal-volume iOS outbound speech after extended idle silence with zero echo regression.
  - **Verify:** C++ `ContextTest` pass + GitHub Actions CI + physical two-device call verification.

---

## 9. Verification plan and acceptance matrix

**Automated tests:**
- `Packages/StreamVideo/Tests/Editor/ResumeAudioAfterPauseTests.cs`: existing tests + 6 new tests in `T05` covering missed `InterruptionEnded`, foreground interruption safety, FMOD `AVAudioSession` clobber recovery, no-active-call guard, healthy background continuity, and no duplicate restarts.
- Conditional (`T08` only): `Plugin~/WebRTCPluginTest/ContextTest.cpp` host C++ tests in the WebRTC fork.

**Manual integration / package-install checks:**
- Physical iOS 17+ device (iPhone 12+) paired with a second participant, with Unity's default audio enabled (`m_DisableAudio: 0`), verifying both Home-screen resume and YouTube interruption resume with live `idevicesyslog`.
- Fresh consumer Unity project importing `io.getstream.video` via UPM (default Unity audio enabled) built for iOS IL2CPP ARM64 (and oldest supported Unity Editor `2021.3` validated via CI).

**Unity Editor version coverage:**

| Editor test point | Exact Unity Editor patch version | SDK artifact / native fork revision | Scope and acceptance | Evidence / status |
| --- | --- | --- | --- | --- |
| Oldest supported Editor (**mandatory release baseline**) | `2021.3.36f1` (`STANDARD_2_x`) and `2021.3.45f2` (`NET_4_x`) | `io.getstream.video` (`0.11.0` + Bug 1 branch) | CI compile + Android IL2CPP build + EditMode tests; zero `#if UNITY_IOS` or C# syntax regressions | Planned (`T06`) |
| Representative middle Editor/LTS (risk-based) | `2022.3.62f2` (`NET_4_x`) and `2023.2.20f1` (`STANDARD_2_x`) | `io.getstream.video` | CI compile + Android IL2CPP build | Planned (`T06`) |
| Newest **explicitly documented** supported Editor | `6000.2.12f1` (CI newest) / `6000.6.2f1` (local project Editor for iOS device Build Request) | `io.getstream.video` | CI compile + tests (`6000.2.12f1`); physical iOS IL2CPP ARM64 device verification (`6000.6.2f1` or user's build Editor) | Planned (`T06`, `T07`) |
| WebRTC ↔ Video parity check (if `T08` triggered) | `2021.3.36f1`, `2022.3.62f2`, `6000.2.12f1` + physical iOS device | Merged WebRTC fork commit + vendored `Runtime/` | Native + managed bindings + iOS xcframework load + call audio quality across range | Conditional (`T08`) |

**Platform & consumer acceptance matrix:**

| Target / consumer scenario | Relevant SDK and version | Expected result | How to verify | Evidence/status |
| --- | --- | --- | --- | --- |
| iOS 17+ ARM64 IL2CPP — YouTube interruption → close → return (`InterruptionEnded` omitted) | `io.getstream.video` | Immediate restart at `pause=0`; no 1.5s dead gap; `AVAudioSession` at `PlayAndRecord / VideoChat / 48 kHz / 10 ms`; audible two-way voice | Physical iPhone + `idevicesyslog` (`T07`) | Planned |
| iOS 17+ ARM64 IL2CPP — Home screen → return (no YouTube, `m_DisableAudio: 0`) | `io.getstream.video` | Unity FMOD `AmbientSound / 24 kHz / 43 ms` clobber detected & immediately recovered at `pause=0`; outbound voice loud & VPIO active | Physical iPhone + `idevicesyslog` (`T01`, `T07`) | Planned |
| iOS 17+ ARM64 IL2CPP — Foreground Siri / incoming call interruption | `io.getstream.video` | `Update()` does not steal audio while interruption is active; resumes when interruption ends | Physical iPhone (`T07`) | Planned |
| iOS 17+ ARM64 IL2CPP — Bluetooth headset (HFP `16 kHz`/`8 kHz`) resume | `io.getstream.video` | No false-positive sample-rate restart; audio stays on headset | Physical iPhone + BT headset (`T07`) | Planned (or `Unavailable` if no headset on hand) |
| iOS 17+ ARM64 IL2CPP — Extended foreground idle (5–10 min) then talk (`Standard` vs `VoiceIsolation`) | `io.getstream.video` (+ WebRTC fork if `T08`) | Root cause of 3–5s quiet ramp confirmed (`T02`); fixed if in WebRTC APM (`T08`) | Physical two-device call + `dominantSpeakerChanged` / telemetry (`T02`, `T08`) | Planned |
| Android ARM64 IL2CPP (`2021.3`–`6000.2`) | `io.getstream.video` | Zero compilation or resume-order regressions | GitHub Actions CI + `ResumeAudioAfterPauseTests` (`T05`, `T06`) | Planned |
| Clean consumer Unity project (`m_DisableAudio: 0`) | `io.getstream.video` UPM package | Imports cleanly, builds iOS IL2CPP ARM64, survives background/foreground resume | Fresh consumer project Build Request (`T07`) | Planned |

**Out-of-matrix exclusions:**
- Linux, WebGL, UWP, Mono, iOS Simulator, Intel Mac — explicitly unsupported per `README.md`.
- Windows x64 / macOS Apple Silicon player builds — unaffected by `#if UNITY_IOS` paths, verified via Editor compilation/tests in CI rather than dedicated desktop player builds.

**Release gate:**
- `T01` and `T02` verification results documented.
- `T05` regression tests added and passing; `T06` CI green across `2021.3.36f1`–`6000.2.12f1` (no silent version-floor increase).
- `T07` physical iOS device verification passing for Cases 1, 2, 4, and 5 (with `idevicesyslog` confirming `AVAudioSession` recovery).
- If `T02` triggers `T08`, WebRTC fork PR merged with human approval, vendored into `stream-video-unity`, and verified end-to-end on CI + physical device.
- Human approving review on PR(s) before merge.

---

## 10. Risks, edge cases, and mitigations

| Risk / edge case | Trigger and impact | Mitigation / owner task |
| --- | --- | --- |
| Premature restart during active foreground interruption | Siri, alarm, or incoming phone call while app is in foreground (`pause=0`): `Update()` still ticks; consuming `InterruptionBegan` there would fight iOS. | Consume `s_streamAudioInterrupted` **only** inside `ApplyMobileApplicationPause(false)`, never in `UpdateAudioDeviceRecovery()` (`T03`, `T04`, `T05`). |
| False-positive session-unhealthy restart on Bluetooth HFP | AirPods / Bluetooth HFP negotiate `16000 Hz` or `8000 Hz`; checking `sampleRate >= 44100` unconditionally would restart audio on every resume. | Gate any sample-rate health check on non-headset routes (`!StreamIsHeadsetAttached()`) or rely primarily on `category`, `mode`, and `IOBufferDuration <= 20 ms` (`T03`, `T07`). |
| Session reapply alone insufficient after Unity FMOD `AmbientSound` | Switching `AVAudioSession` back to `PlayAndRecord / VideoChat / 10 ms` while `ma_device` is running might leave VPIO's AudioUnit render/capture converter stuck at `24 kHz` or `43 ms`. | Explicitly test this in `T01` Scenario 1A (`StreamReapplySession()` via mic mute/unmute vs full duplex restart) and implement the verified branch in `T04`. |
| Duplicate synchronous `AVAudioSession` reconfiguration on resume | Both `ApplyMobileApplicationPause(false)` and the next `Update()` frame restarting audio would add ~600 ms main-thread hitch. | Clear both `s_streamAudioDeviceRestartRequested` and `s_streamAudioInterrupted` when `ApplyMobileApplicationPause(false)` restarts/reconfigures (`T03`, `T04`, `T05`). |
| Retuning WebRTC APM without `T02` proof | Changing `AGC2` or disabling `AECM` prematurely could either fail to fix an Apple `VoiceIsolation` issue or reintroduce iOS speakerphone echo / break `UNI-363` impact guards. | Keep `T08` strictly gated behind `T02` measurements (`T02`, `T08`). |
| Dirty throwaway branch contamination | Working directly on `throwaway/stress-test-20261228-2257` could leak hardcoded stress-test credentials or `STREAM_VIDEO_ADB_TEST_HOOK` defines into a public PR. | Create a clean `bugfix/<issue-id>-...` branch from `main` in `T03`; never commit throwaway edits. |

---

## 11. Open questions, assumptions, and blockers

| ID | State | Question / assumption | Consequence / how to resolve |
| --- | --- | --- | --- |
| Q01 | **Blocking (for `T04` branch choice)** | When Unity FMOD clobbers `AVAudioSession` to `AmbientSound / Default / 24 kHz / 43 ms` on a plain Home-screen resume (no YouTube, `ma_device` never stopped), does calling `_StreamConfigureAudioSessionForWebRTC()` alone fully restore VPIO quality, or must `ma_device` also be closed and reopened (`RestartAudioDevicesAfterResume`)? | Resolved directly by `T01` Scenario 1A before writing `T04`. |
| Q02 | **Blocking (for whether `T08` runs)** | Does the foreground 3–5s quiet outbound iOS audio ramp-up reproduce after a 5–10 min idle period when iOS Control Center Mic Mode is `Standard` (not `Voice Isolation`), and if so, does attenuation happen pre-APM (Apple VPIO) or inside WebRTC APM (`AGC2` vs `AECM`)? | Resolved directly by `T02` before deciding whether to run `T08`. |
| Q03 | Non-blocking | On a Bluetooth HFP headset on iOS 17+, what `IOBufferDuration` does iOS report under `PlayAndRecord + VoiceChat` (`10 ms`, `16 ms`, or `20 ms`)? | Verify in `T07` Case 3 (or inspect iOS docs/device logs) to ensure `kStreamPreferredIOBufferDuration * 2.0` (`20 ms`) has no false positives on HFP. |
| Q04 | Non-blocking | Should the secondary Android finding (`AudioStreamBuilder` requesting `USAGE_VOICE_COMMUNICATION` + `Shared` + `LowLatency` while `AudioManager` is in `MODE_NORMAL`, reusing `AudioMmapOut_86` `STREAM_MUSIC`) be tracked as a separate issue? | Out of scope here; confirmed not the cause of Bug 1 or Bug 2. Flag for separate triage if desired. |

---

## 12. References and handoff notes

**Material from the original discussion (incorporated above):**
- All four live test runs from 2026-12-29 (`11:54–11:56` YouTube + Android mute recovery; `12:04:49` foreground quiet-then-loud + Android volume press; `12:15` clean YouTube + iOS mic mute/unmute recovery; `12:19` 35s `idevicesyslog` capture showing FMOD `AmbientSound / 24 kHz / 43 ms` and missing `InterruptionEnded`; `12:26:35` zero-action 5s foreground quiet ramp; `12:30–12:32` `VoiceIsolation → Standard` check + 1.5s resume dead gap).
- User instruction: *"Write a hand-off spec for these bugs that you identified with the whole analysis logic so that agent can verify first before fixing. So include your investigation and all necessary info on how to fix it."*

**Source references:**
- `stream-video-unity` (inspected at `173ee017`, `io.getstream.video` `0.11.0`):
  - `Packages/StreamVideo/Runtime/Libs/iOSAudioManagers/Plugins/iOS/iosAudioConfig.mm` (lines 1–615)
  - `Packages/StreamVideo/Runtime/Libs/iOSAudioManagers/IOSAudioManager.cs` (lines 1–185)
  - `Packages/StreamVideo/Runtime/Core/StreamVideoClient.cs` (`UpdateAudioDeviceRecovery` lines 367–448; `ApplyMobileApplicationPause` lines 450–500; `AudioDeviceCheckSettleSeconds` / `AudioDeviceCheckSampleSeconds` lines 904–905)
  - `Packages/StreamVideo/Runtime/Core/LowLevelClient/RtcSession.cs` (`RestartAudioDevicesAfterResume` lines 1705–1850; `UpdateAudioRecording` & `EnsureIOSAudioSessionReadyForVPIO` lines 3230–3435)
  - `Packages/StreamVideo/Runtime/Core/DeviceManagers/StreamAudioDeviceManager.cs` (`ReapplySelectedOutputRoute` lines 315–345)
  - `Packages/StreamVideo/Tests/Editor/ResumeAudioAfterPauseTests.cs`
  - `README.md` (lines 46–56), `Packages/StreamVideo/package.json`, `.github/workflows/main.ci.cd.workflow.yml` (lines 45–61), `ProjectSettings/ProjectVersion.txt`, `ProjectSettings/AudioManager.asset` (`m_DisableAudio: 0`)
- WebRTC fork (`stream_com.unity.webrtc`, inspected on `main` at `23168bd`):
  - `Plugin~/WebRTCPlugin/Context.cpp` (lines 40–100; commits `065a1e0` UNI-361, `ffa895c` & `3561bc6` UNI-363)
  - `Plugin~/WebRTCPlugin/UnityAudioTrackSource.cpp` (lines 58–108)
  - `Plugin~/WebRTCPlugin/Common/MiniaudioDuplexDevice.cpp` (lines 20–49, 440–695, 735–779, 1170–1248)
  - `Plugin~/miniaudio/miniaudio.h` (`ma_ios_notification_handler`, line 35584; `ma_device_init_one_vpio_duplex__coreaudio`, line 36267)
  - `Plugin~/WebRTCPluginTest/ContextTest.cpp` (`IosQuietSpeechAndImpactsDuringSpeechPauses` line 1034; `Aec3DoubleTalkWithoutEchoBecomesTransparent` line 1689)

**Progress notes:**
- `2026-12-29`: Spec authored after live iPhone 12 + Samsung Galaxy A35 debugging session. No runtime code modified. Next agent must start at **`T01`** and **`T02`** before editing code.
- `2026-12-29`: Implemented Bug 1 (`T03`, `T04`, and `T05` tests) on `bugfix/UNI-448-ios-resume-audio-session`:
  - `iosAudioConfig.mm` + `IOSAudioManager.cs`: added `s_streamAudioInterrupted` tracking on non-suspended `InterruptionBegan` (clearing `s_streamAudioDeviceRestartRequested` so an active interruption isn't preempted), resume-only `_StreamConsumeAudioInterruptionPending()`, Bluetooth-voice-aware `_StreamIsAudioSessionReadyForWebRTC()`, and drifted I/O param restoration in `_StreamSetOutputRoute()` / `_StreamResetOutputRoute()`.
  - `StreamVideoClient.cs`: updated `ApplyMobileApplicationPause(false)` to consume both restart and interruption-pending flags unconditionally, check `IsIosAudioSessionReadyForWebRTC()` when `HasActiveNativeAudio`, log the resume trigger, and restart audio devices immediately while leaving healthy sessions and lobby resumes untouched; kept `UpdateAudioDeviceRecovery()` strictly ignoring `InterruptionBegan`.
  - `ResumeAudioAfterPauseTests.cs`: added 7 Editor regression tests covering missed `InterruptionEnded`, foreground interruption safety, FMOD session clobber (mic on & mic muted), no-active-call guard, healthy background continuity, and single-restart flag consumption.
  - Remaining: `T06` CI verification, `T07` physical iOS device verification (and `T01`/`T02` device confirmation; `T08` remains gated on `T02` — no WebRTC fork changes made).
