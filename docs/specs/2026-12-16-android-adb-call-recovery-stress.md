# Android ADB hook and call-recovery stress sequence

> **Status:** Ready with assumptions
> **Created/updated:** 2026-12-16
> **Repository / scope:** Stream Video for Unity (`Packages/StreamVideo`). No Chat SDK and no native WebRTC fork change.
> **Source snapshot:** Branch `bugfix/UNI-263-background-microphone`, commit `d1e9a0ae`, package `io.getstream.video` `0.11.0`. Inspected 2026-12-16. This branch is the background-microphone work. Implement the hook on a new branch after a Linear issue exists. Do not add it to `UNI-263`.
> **Deliverable:** A development-only command channel that lives outside the shipped package, a grep-stable probe line on Android and iOS, and three device-run modes (short, mid, long) that use that channel plus host `adb` radio and lifecycle commands. Short is the default bug hunt, about 5–10 minutes.
> **Intended reader:** A developer or AI agent who has **not** read the original discussion.

> **Handoff rule:** This spec is the authoritative record of the agreed scope, background, decisions, and completion criteria. Read it completely before editing code. Do not assume undocumented context. Record material changes to the plan and the reasons in the decision log. Check off a task only when its acceptance and verification conditions pass.

## 1. Outcome and definition of done

**Goal:** A development build of this repository's UI Toolkit sample, built with `STREAM_VIDEO_ADB_TEST_HOOK`, accepts a small set of commands from `adb` that mute and unmute the microphone and camera, leave the current call, and join that same call again. Both the Android and iOS builds emit `ADBTEST` log lines that say whether the Android participant is present and whether audio and video tracks are enabled. A later device run can then drive Android and judge recovery from those lines.

**User/customer impact:** None. The hook is in `Assets/DevTools/AdbTestHook`, which is not part of `Packages/StreamVideo`, so it is never in the package customers install. The UI Toolkit sample is unchanged.

**Definition of done:**

- `Packages/StreamVideo` has no diff. No new public SDK type, menu, manifest entry, Android library, changelog line, or scripting define reaches customer projects.
- With the define on in a development build, an Android player logs `ADBTEST event name=hook-ready commandFile=<path>` after startup, and a command written to that file over `adb shell` can set audio, set video, leave, join the last call id, and request a status line.
- An iOS player built the same way logs `hook-ready` and, once Android is in the call, a remote `ADBTEST` heartbeat that includes that user id, session id, and audio/video track flags.
- Section 9 defines three executable modes: short (about 5–10 minutes, stop at 12), mid (about 15–25 minutes, stop at 30), and long (about 35–50 minutes, stop at 60). Running a mode is not part of the hook implementation task. Short is the run that looks for a failure. Mid and long repeat the same checks; they are not required to find the first one.

## 2. Problem statement and full background

### Current behavior / problem

A call can lose the network, go to the background, mute tracks, and rejoin. A user reported a later state in which other participants stopped receiving tracks. Existing editor recovery tests cover fast reconnect and rejoin in a harness (`Packages/StreamVideo/Tests/Editor/RtcSessionRecoveryHarnessTests.cs`). They do not run two real devices, real radios, or a long random mix of those actions.

What the host can already do over USB, with no app change:

- Toggle Android airplane mode with `adb shell cmd connectivity airplane-mode enable` and `disable`. On devices where that command is missing, `adb shell svc wifi disable` / `enable` and `adb shell svc data disable` / `enable` drop both radios. USB `adb` stays up while the radios are off.
- Send the app to the background with `adb shell input keyevent KEYCODE_HOME`.
- Bring the existing task forward with `adb shell am start -a android.intent.action.MAIN -c android.intent.category.LAUNCHER -p <package>`. This repo does not set a custom `launchMode`. Unity's default player activity is `singleTask`, so that start resumes the running task while the process is alive. If Android has killed the process, the same command is a cold start.

What the host cannot do today:

- Call `AudioDeviceManager.SetEnabled` or `VideoDeviceManager.SetEnabled`. The sample only does that from the mic and camera buttons (`CallScreen` and `LobbyScreen`). UI Toolkit buttons are not Android view ids, so a coordinate tap is too brittle for a long run.
- Leave and rejoin without tapping the UI. `VideoChatApp.LeaveCall` and `VideoChatApp.JoinCallAsync` exist and are the right functions to call.

What iOS already logs, and what it does not:

- `RtcSession` always logs `Participant: {userId}({sessionId}) joined` and `left` at info.
- `Subscriber stream received, trackPrefix: …` is inside `#if STREAM_DEBUG_ENABLED` and does not include the user id (`RtcSession.OnSubscriberStreamAdded`).
- Track publish, unpublish, and mute are not written as a stable info line on the subscriber. `IStreamVideoCallParticipant` does expose `IsAudioEnabled`, `IsVideoEnabled`, `AudioTrack`, `VideoTrack`, `TrackAdded`, and `TrackIsEnabledChanged`.

Reconnect facts the sequence must respect:

- Returning online chooses fast reconnect when the offline time is within `FastReconnectDeadlineSeconds` from the SFU join response, otherwise rejoin (`RtcSession.OnNetworkAvailabilityChanged`). The editor harness uses 30 seconds only as a stand-in. The live deadline is whatever that join response contained. Do not hardcode 30.
- The observable distinction is the session id. Fast reconnect keeps it. Rejoin replaces it, and iOS logs left for the old session and joined for the new one.
- A full rejoin is refused after 10 attempts inside 120 seconds (`MaxRejoinAttemptsPerWindow`, `RejoinAttemptWindow`). The call is then left. `ReconnectTimeoutSeconds` of 0 or less, the default, retries until that cap or until the network returns.
- `CallRejoinMaxFastAttempts` is 3. Repeated fast attempts escalate.
- On mobile pause, video publishing is always suspended. Microphone publishing is suspended only when `IStreamAudioConfig.SuspendAudioOnBackground` is true. The default is false. `STREAM_VIDEO_BACKGROUND_AUDIO` is a separate opt-in: with it on, and suspend left false, the microphone keeps running, video stays paused, Android shows the ongoing call notification, and a socket that dies in the background reconnects when the player resumes. Health checks continue while Unity's player loop is paused. Without that define, the background audio assertion in this plan does not apply.

### Expected behavior

Android is the actor. iOS stays in the foreground on the same call and is the observer. After every scripted action, iOS `ADBTEST` lines must show the Android user with the audio and video flags that the action intended. Pass on the first matching line. The settle window is the deadline, not a sleep. Session id stays the same across a short radio cut and may change across a 45-second cut. Record which one happened. A same session after 45 seconds is still a pass when the tracks are back.

### How we arrived at this plan

The control surface was narrowed in this order:

1. Direct WebRTC control from `adb` does not exist.
2. Screen taps on the sample buttons are possible and were rejected for a long run because UI Toolkit has no view ids.
3. An exported manifest receiver inside the SDK was rejected. It would ship to customers and any app on the device could mute a call.
4. A dynamically registered broadcast receiver in the sample was implemented first and then replaced. `BroadcastReceiver` is a Java class, so it needed a sample Android library. Unity ignores define constraints on native plugins, so that library would have been in the Gradle build of every customer who imported the sample. The receiver also had to be exported with a token that is public in this repository.
5. A command file in the app's data directory, written with `adb shell` and read by a development-only `MonoBehaviour`, needs no Java and no exported component. It works while the process is alive, which is the only time track and join commands are meaningful. Airplane mode and Home stay as host `adb` commands.

The pass/fail signal was narrowed the same way. Participant joined/left proves membership, not that a track was received. The sample can already see track objects and enabled flags, so the probe belongs in the sample rather than a new SDK log.

### Why this matters for downstream Unity customers

The reported failure is "tracks were not received by the other participant" after enough recovery. This work adds a way to hunt that on real devices. The implementation must not change recovery behavior, public APIs, or the default sample.

## 3. Scope and non-goals

**In scope**

- Development-only hook and probe in `Assets/DevTools/AdbTestHook`, behind `STREAM_VIDEO_ADB_TEST_HOOK` in a development build or the Editor.
- Android commands: status, audio on/off, video on/off, leave, join last call, flip camera.
- iOS and Android `ADBTEST` heartbeats and event lines.
- Three device-run modes in section 9, one per session, after the user has installed both builds and preflight P1–P4 passes. Short is the default.
- Android build also has `STREAM_DEBUG_ENABLED` and `STREAM_VIDEO_BACKGROUND_AUDIO`. iOS build has `STREAM_DEBUG_ENABLED` and `STREAM_VIDEO_ADB_TEST_HOOK`. iOS stays in the foreground for the whole run.

**Out of scope**

- Changing reconnect, mute, or background-audio behavior.
- Driving the iPhone. No airplane mode, no track toggle, and no backgrounding on iOS.
- A public SDK API, editor menu, Android receiver or library, changelog entry, customer doc, or any change to the shipped sample.
- Proving decoded video frames or non-silent PCM. The public track interface exposes `IsEnabled` and `IsPausedByServer`, not a frame counter or audio energy requirement.
- Automated EditMode coverage of the hook. There is no device in CI for this.
- Implementing or running the sequence in the same change as the hook. The user makes the builds, then a later session confirms live logs and runs the sequence.

**Must preserve**

- The UI Toolkit sample in `Samples~` and its copy in `Assets/Samples` stay byte-identical to `main`.
- SDK recovery limits, including the 10-rejoin / 120-second window. A mode must not treat an expected give-up as a product bug. Cuts of 20 seconds or longer are separated by 30 seconds of healthy `Joined` so the run does not trip that cap by accident. No mode tries to trip the cap. The editor harness already covers it.
- `SuspendAudioOnBackground` left at its default false on these builds.
- **Unity Editor support floor and documented range:** Oldest supported editor is Unity 2021.3 (`Packages/StreamVideo/package.json` `"unity": "2021.3"` and `README.md`). README CI names 2021.3.36f1, 2021.3.45f2, 2022.3.62f2, 2023.2.20f1, 6000.0.63f1, 6000.1.17f1, and 6000.2.12f1, and says Unity 6000.6 opens the project. Do not raise that floor. The website platform overview was not re-fetched for this spec.

## 4. Decisions, rationale, and alternatives

| ID | Decision (confirmed/provisional) | Why / evidence | Alternatives rejected and why |
| --- | --- | --- | --- |
| D01 | Confirmed, revised 2026-12-17. One new player define, `STREAM_VIDEO_ADB_TEST_HOOK`. No menu in the SDK. A development-only editor assembly, `StreamVideo.DevTools.AdbTestHook.Editor` in `Assets/DevTools/AdbTestHook/Editor`, adds `Tools/Stream/ADB Test/Build and Run Android development player` and `Build iOS development player and open Xcode`. | The user asked for a debug compiler flag so the SDK stays clean. `STREAM_DEBUG_ENABLED` and `STREAM_VIDEO_BACKGROUND_AUDIO` already mean other things. The build menu lives under `Assets/`, like the hook, so it never ships. It adds the build's defines and Development Build for that build only and restores the project's defines, so a forgotten checkbox cannot drop the hook. | Reusing `STREAM_DEBUG_ENABLED` would turn on RPC dumps and other debug logs and would still not register a receiver. A menu in `Packages/StreamVideo/Editor`, which would put a test switch next to the customer background-audio switch. A define toggle only, which still needs Development Build ticked by hand. |
| D02 | Superseded by D16. Code lived in `Packages/StreamVideo/Samples~/VideoChatUIToolkit`. | | |
| D03 | Superseded by D17. Register a broadcast receiver at runtime from C#. | | |
| D04 | Confirmed. Host `adb` keeps airplane mode, Home, and relaunch. The app hook does not duplicate them. | Those commands already work and do not depend on the Unity player. | Putting airplane mode inside the app would require a permission the sample should not hold. |
| D05 | Confirmed. Pass/fail uses `ADBTEST` lines from the sample, not the existing `Participant:` lines alone. | Joined/left does not say that audio or video was received. Subscriber-stream logs need `STREAM_DEBUG_ENABLED` and omit the user id. | Parsing only the current SDK logs. Adding a new SDK info log for this test. |
| D06 | Confirmed. Classify fast vs full rejoin by session id, not by assuming a 30-second deadline. | `FastReconnectDeadlineSeconds` is copied from the join response. The 30-second value exists only in the editor harness. | Hardcoding 20 seconds as "fast" and 50 seconds as "rejoin". A 20-second cut can be either, depending on the server value. |
| D07 | Confirmed. Android stress build sets `STREAM_VIDEO_BACKGROUND_AUDIO`. iOS is not backgrounded. | The user wants the Android microphone to survive background and to recover on return. That keep-alive path is the define. Video is still suspended while paused. This is current code in `StreamVideoClient.OnApplicationPause`. | Asserting background audio on a build without the define. Backgrounding iOS, which would pause the observer. |
| D08 | Confirmed, revised 2026-12-16. The long mix is the fixed cycle in section 9, written to the host log as `cycle=20261216`. It is not a random walk and not a seeded PRNG. | A failure has to be the same steps on the next run. A fixed cycle does not depend on which language generated the numbers. | Unseeded randomness. A seeded PRNG. The previous 40-minute soak. |
| D09 | Superseded by D17. A broadcast token, `stream-adb-test`. The command file needs no token. | | |
| D10 | Superseded by D16. The receiver compiled only on the Android player. The hook now compiles on every platform where its assembly's define constraints pass, and the command file works anywhere `persistentDataPath` is writable. | | |
| D11 | Confirmed. Local `state=` is parsed from the existing info line `Call state changed from: `{previous}` to: `{current}``. Until the first change after the probe starts, the value is `Unknown`. | `RtcSession.CallState` is internal. Adding a getter would be a runtime package change, which T04 forbids. The UI Toolkit sample already creates the client with `StreamLogLevel.All`, so the info line is emitted without `STREAM_DEBUG_ENABLED`. | A public or define-gated SDK property. |
| D12 | Superseded by D16. The hook was copied into both sample trees. Neither tree has it now. | | |
| D13 | Superseded by D17. The receiver was a sample Java class, `AdbTestReceiver`, in `AdbTestHook.androidlib`, because `AndroidJavaProxy` cannot extend `BroadcastReceiver`. The library's `defineConstraints` did not gate it: Unity applies define constraints to managed plugins only, so the library would have been in every Android build of a project that imported the sample. | | |
| D14 | Confirmed. Three modes replace the single A–I sequence. Short is the default. Pass when the iOS line matches; do not sleep out the rest of the settle window. | A–I was about two hours: five repeats of every short cut, three 50-second cuts, two 120-second cuts, the full matrix on both a 3-second and a 50-second cut, three backgrounds at each of 2, 10, 30, 60, and 180 seconds, a 40-minute soak, and a rejoin-cap phase. The extra repeats did not add a bug class. Short walks each mechanism once, including one 45-second cut, and usually finishes in 5–10 minutes. Mid repeats the short cuts and runs the track matrix once (about 15–25 minutes, stop at 30). Long adds a 60-second background, one 90-second cut only when every 45-second cut kept the session, a longer toggle burst, and 15 minutes of the fixed cycle (about 35–50 minutes, stop at 60). | Keeping A–I as the only run. Putting a 120-second cut or the rejoin cap into the short mode. Chaining all three modes in one sitting. |
| D15 | Confirmed, revised 2026-12-16. The hook writes the id of the last started call to PlayerPrefs (`stream.video.devtools.adbtest.lastCallId`) on `CallStarted` and reads it on startup. | A process death clears the in-memory id, so the recovery `join` logged `no-call-id` and the verdict table counts that as a failure. The run already says to relaunch and `join`. The id is now stored when the call starts rather than when a join starts, because the hook no longer sees inside `VideoChatApp.JoinCallAsync`. A first join that fails before the call starts leaves no id. | Rejoining through the UI after every process death. Clearing the stored id on leave, which would drop it if the process dies during a rejoin. |
| D16 | Confirmed. The hook lives in `Assets/DevTools/AdbTestHook` with its own assembly, `StreamVideo.DevTools.AdbTestHook`. Its define constraints are `STREAM_VIDEO_ADB_TEST_HOOK` and `UNITY_EDITOR \|\| DEVELOPMENT_BUILD`. It references `StreamVideo.Core` and the UI Toolkit sample assembly and is not auto-referenced. | Only `Packages/StreamVideo` ships, so nothing under `Assets/` reaches customers. Define constraints on an assembly definition are honored, unlike on native plugins. Requiring a development build means a release build cannot include the hook even with the define set. | Keeping the hook in `Samples~`, which ships 1,000 lines of test code to every customer who imports the sample. An `#if` in the sample, which still needs `VideoChatApp` edits. A private repository, which is unnecessary because the hook has no backend details. |
| D17 | Confirmed, revised 2026-12-17. Commands arrive through a file, `adbtest-cmd`, in `Application.persistentDataPath`. The host appends one line per command, `<id> <cmd> [0\|1]`. The hook reads the new bytes every 0.25 seconds on the main thread and applies every new complete line once, in order. The content present at startup is not applied. | No Java, no Android library, and no exported component. Any app could send commands to the exported receiver. Other apps cannot write to the app's external data directory on Android 11 and later. Whether `adb shell` can write there on the test phone is Q08. Appending keeps every command, like the broadcast queue did. A single replaced line kept only the last write: two commands inside one 0.25-second poll, or several during a background hold (M5c), lost all but the last, and a lost command reads as a mute bug. Ignoring the startup content keeps a stale command from replaying after a cold start. | The broadcast receiver from D03 and D13. A localhost socket, which needs `adb forward` and more code. Deleting the file after reading, which depends on the app being allowed to delete a file `adb` created. One replaced line, which drops commands. |
| D18 | Confirmed. The hook is a separate `MonoBehaviour` created by `RuntimeInitializeOnLoadMethod`. It finds `VideoChatApp` and uses only its public members (`Client`, `JoinCallAsync`, `LeaveCall`, `SwitchCamera`) and the client's `CallStarted` and `CallEnded` events. `join` while a call is up awaits `ActiveCall.LeaveAsync()` and then `JoinCallAsync`. A `join` while the previous `join` command is still running fails with `busy`. | The sample needs no edits. `LeaveAsync` returns a task, so the hook knows when the leave has finished. That replaces the 15-second `leave-timeout` wait and the `cancelled` handling, which existed only because `VideoChatApp.LeaveCall` is `async void`. `LeaveAsync` and the sample's `JoinCallAsync` log errors instead of throwing, so the hook checks the call it bound on `CallStarted` after each step and logs `leave-failed` or `not-joined`. `ActiveCall` cannot be used for that: a join that fails after the SDK set it leaves it set. | Hooks inside `VideoChatApp`. Polling `ActiveCall` after `LeaveCall`. |

## 5. Repository context and existing implementation

**Relevant components and paths**

| Repository / file / symbol | Current role and behavior | Planned change / reason |
| --- | --- | --- |
| `Packages/StreamVideo/Samples~/VideoChatUIToolkit/Scripts/VideoChatApp.cs` | MonoBehaviour. `Client`, `JoinCallAsync(callId, create)`, `LeaveCall`, `SwitchCamera`, all public. Owns the client. | No edit. The hook finds it and calls the public members. |
| `CallScreen` / `LobbyScreen` | Buttons call `AudioDeviceManager.SetEnabled` and `VideoDeviceManager.SetEnabled`. | Hook calls the same methods. Buttons stay. |
| `StreamVideo.ExampleProject.UIToolkit.asmdef` | References `StreamVideo.Core` and `StreamVideo.Libs`. No define constraints. | No edit. The hook's assembly references it by name. |
| `Assets/DevTools/AdbTestHook/` | New. `AdbTestHook.cs` and `StreamVideo.DevTools.AdbTestHook.asmdef`. | The whole hook. Not part of the package. |
| `RtcSession` participant and subscriber logs | Info join/leave always. Subscriber stream warning only under `STREAM_DEBUG_ENABLED`. | No edit. Keep building the iOS player with `STREAM_DEBUG_ENABLED` so those lines remain available as secondary evidence. |
| `RtcSession.OnNetworkAvailabilityChanged` | Fast vs rejoin from offline duration vs the SFU deadline. | No edit. |
| `MaxRejoinAttemptsPerWindow` / `RejoinAttemptWindow` | 10 rejoins per 120 seconds, then the call is left. | No edit. The sequence accounts for it. |
| `StreamVideoClient.OnApplicationPause` | Pauses video always. Pauses audio only when `SuspendAudioOnBackground` is true. | No edit. Builds leave that flag false. |
| `BackgroundAudioDefineMenu` | Customer menu for `STREAM_VIDEO_BACKGROUND_AUDIO`. | No edit and no similar menu for the test define. |

**Key interfaces, dependencies, and data flow:**

1. After the first scene loads, the hook creates its own `GameObject`, reads the stored call id and the current command file, and looks for `VideoChatApp` once a second. When it finds the app with a client, it subscribes to `CallStarted` and `CallEnded` and logs `hook-ready` with the command file path.
2. The user joins a call manually once. `CallStarted` replaces the stored id.
3. `Update` reads the bytes appended to the command file since the last read, every 0.25 seconds on the main thread. Each new complete line is parsed and applied in order.
4. Commands call `SetEnabled`, `ActiveCall.LeaveAsync` (or `LeaveCall` while still joining), `ActiveCall.LeaveAsync` followed by `JoinCallAsync(lastId, create: false)`, or `SwitchCamera`.
5. The probe, on both players, writes `ADBTEST` lines through `Debug.Log` so they appear in `adb logcat` (`Unity`) and in the iOS device syslog.

**Evidence and source snapshot:** Commit `d1e9a0ae`. Package version `0.11.0`. Unity floor from `package.json` and `README.md`. Recovery constants from `RtcSession`. Pause behavior from `StreamVideoClient.OnApplicationPause` and the changelog entry for `STREAM_VIDEO_BACKGROUND_AUDIO`.

## 6. Proposed implementation

**Design:**

`Assets/DevTools/AdbTestHook/AdbTestHook.cs`, an internal `MonoBehaviour` in namespace `StreamVideo.DevTools`, in assembly `StreamVideo.DevTools.AdbTestHook` (D16). The file has no `#if`; the assembly's define constraints decide whether it compiles. It creates itself with `RuntimeInitializeOnLoadMethod(AfterSceneLoad)` and finds `VideoChatApp` (D18).

Command file (D17):

- Path: `Path.Combine(Application.persistentDataPath, "adbtest-cmd")`, logged in `hook-ready`. On Android this is usually `/storage/emulated/0/Android/data/<package>/files/adbtest-cmd`. Use the logged path.
- Content: one line per command, each ending in a newline, `<id> <cmd> [0|1]`. `<id>` is any token without spaces; the helper in section 9 uses it to match host log rows. `<cmd>` is `status`, `audio`, `video`, `leave`, `join`, or `flip-camera`. `0|1` is required for `audio` and `video`.
- The host only appends. Every new line is applied once, in order, so the same command can be sent twice and several commands can be sent back to back.
- A last line without its newline is treated as a partial write and read again on the next poll. A complete line that does not parse, or is longer than 128 characters, logs `command-failed cmd=file error=bad-format` once and is skipped.
- After a `leave` with a call up, later lines wait until the leave has finished, so a following `join` does not race it. Other commands, including a `leave` during a `join`, apply at once.
- Deleting or truncating the file starts over from its beginning. Do that only between runs.

Log lines, one physical line, prefix `ADBTEST` so `grep` is enough:

- `ADBTEST event name=hook-ready commandFile=<path>` once, when the hook has found `VideoChatApp` and its client. Commands work from then on.
- `ADBTEST event name=command cmd=<cmd> enabled=<0|1|na>` when a command is accepted.
- `ADBTEST event name=command-failed cmd=<cmd> error=<message>` when it fails.
- `ADBTEST event name=pause value=<0|1>` from `OnApplicationPause`.
- `ADBTEST event name=participant-joined user=<id> session=<id>` and `participant-left`, `track-added`, `track-enabled` for remote participants. `track-enabled` includes `kind=audio|video` and `enabled=0|1`.
- Heartbeat every 2 seconds while a call is active, on every player:
  - `ADBTEST local call=<id> state=<CallingState> session=<id> audioWanted=<0|1> videoWanted=<0|1> audio=<0|1> video=<0|1> paused=<0|1>`
  - One line per remote participant: `ADBTEST remote user=<id> session=<id> audio=<0|1> video=<0|1> audioTrack=<0|1> videoTrack=<0|1> audioEnabled=<0|1> videoEnabled=<0|1> videoPausedByServer=<0|1>`
- `status` logs the command line, then one `local` line and the `remote` lines.

The run judges Android from its `local` lines and iOS from its `remote` lines for the Android user. The other two kinds are extra evidence and are not part of a verdict.

`audio` / `video` on the local line are the local participant `IsAudioEnabled` / `IsVideoEnabled`. `audioWanted` / `videoWanted` are the device-manager flags the hook and the buttons set. On the remote line, `audio` / `video` are `IsAudioEnabled` / `IsVideoEnabled`, `audioTrack` / `videoTrack` are whether the track object exists, and `audioEnabled` / `videoEnabled` are `IStreamTrack.IsEnabled`.

Remote lines and events skip only the local session (`IsLocalParticipant`), not the local user id. The same user joined from another device is a remote participant.

`state` is the calling-state name from the SDK's existing info line `Call state changed from: `{previous}` to: `{current}``. See D11. It is `Unknown` until that line has been seen.

`CallStarted` stores the call id in memory and in PlayerPrefs (`stream.video.devtools.adbtest.lastCallId`), and startup reads it back, so a cold start can `join` the same call (D15). `leave` with a call up awaits `ActiveCall.LeaveAsync()`, so the queue knows when it ends; `VideoChatApp.OnCallEnded` resets the UI. A call still active after that logs `command-failed cmd=leave error=leave-failed`. `leave` with no active call calls `VideoChatApp.LeaveCall`, which cancels a join still in flight. A `join` command with no stored id logs `command-failed ... error=no-call-id` and does not create a new call. A `join` while a call is up awaits `ActiveCall.LeaveAsync()`, then calls `JoinCallAsync(lastId, create: false)`. `LeaveAsync` and the sample's `JoinCallAsync` log their errors instead of throwing, so the hook checks after each step for the call it bound on `CallStarted`, which `CallEnded` clears. It does not check `ActiveCall`, which stays set after a failed join. A call still active after the leave logs `command-failed cmd=join error=leave-failed` and does not join. No active call with the stored id after the join logs `command-failed cmd=join error=not-joined`. A UI join still in flight can make the join fail that way. A `leave` command sent while a `join` command is running cancels it without `command-failed`. A `join` while the previous `join` command is still running logs `command-failed cmd=join error=busy`.

**Compatibility / migration:** No public API, no serialized field, no package version bump, no changelog, no change under `Packages/StreamVideo`.

**Failure modes and caveats:**

- `JoinCallAsync` in the sample catches join errors itself and shows the lobby with an error. The exception does not reach the hook. The hook reports the outcome as `not-joined`, and the sample's logged exception gives the cause.
- A command written while the process is dead is not applied: the hook ignores the content it finds at startup. After every foreground, the runner waits for an `ADBTEST local` line. If none arrives, the process was killed. Record that, cold-start, wait until `hook-ready` is in the log, then `join` the stored id. If that join logs `command-failed cmd=join error=not-joined` because the player has not finished connecting, send `join` once more. Do not count that first `not-joined` as a failure.
- While Android is paused, `Update` does not run, so commands written during a background hold are applied only after resume, all of them and in order. M5c relies on this, as it did with the broadcast queue.
- Airplane mode for a fraction of a second may return before the radio actually drops. The iteration counts only if Android logs `Going Offline` or the call state becomes `Offline` or `Reconnecting`. Otherwise mark it `inconclusive`, not pass.
- `cmd connectivity airplane-mode` varies by OEM. Preflight tries it once. If the radios stay up, the runner switches to `svc wifi` and `svc data` for the rest of the run and writes that choice into the host log.
- iOS auto-lock can pause the observer. The phone must stay unlocked with auto-lock disabled for the run.
- Muted or backgrounded video is expected to show `video=0` on iOS. That is a pass for those steps, not a lost track. A lost track is `videoTrack=0` or `audioTrack=0` after the settle window when the Android wanted flag is 1 and the app is in the foreground and `Joined`.
- `IsPausedByServer=1` is recorded and is not by itself a sample bug. If it stays 1 after the network has been healthy for the settle window and Android is publishing, count it as a failure.
- Quiet rooms will not move `AudioLevel`. Do not require it.
- Overlapping reconnect is one step on purpose (short S7, mid M8). The runner must not send the next radio cut until the previous settle window has finished, except that step. The long mix does not overlap cuts.

## 7. SDK Consumer Compatibility Contract

This section is mandatory for changes to Stream's Unity Video SDK, Unity Chat SDK, or its custom WebRTC fork. **The SDK is a plugin installed into customers' existing Unity projects.** The implementation must minimize conflicts with customer assemblies, third-party plugins, project settings, and build tooling. Working in the SDK sample/editor alone is insufficient.

- **Namespace and symbol hygiene:** The hook is internal, in `StreamVideo.DevTools`. The define name is `STREAM_VIDEO_ADB_TEST_HOOK`. No public type on `StreamVideo.Core`. No editor menu. No global namespace.
- **Assembly isolation:** A separate assembly, `StreamVideo.DevTools.AdbTestHook`, under `Assets/`, not auto-referenced, with define constraints (D16). No edit to the sample assembly. The runtime package and the sample do not reference it.
- **Managed dependency coexistence:** No new package and no new precompiled DLL.
- **Native dependency coexistence and Unity-version parity:** No native, Java, or WebRTC change. No Android library. Do not take this as permission to touch `Packages/StreamVideo/Runtime/Libs/io.stream.unity.webrtc`.
- **Distribution and installation:** Nothing under `Assets/` is in the UPM package, and no CI step exports `Assets/`. Customers never receive the hook. Do not change customer scripting defines from an editor script.
- **Supported Unity Editor versions:** `File`, `PlayerPrefs`, `RuntimeInitializeOnLoadMethod`, and `FindObjectOfType` exist on Unity 2021.3. Unity 2023.1 and later use `FindFirstObjectByType`, behind `UNITY_2023_1_OR_NEWER`. C# 9. No `package.json` floor change.
- **Supported-platform accuracy:** The hook compiles wherever its define constraints pass. Only Android has a host channel (`adb`) that can write the command file. On iOS the hook is the probe only. No WebGL, Linux, or iOS simulator claim.
- **Unity lifecycle, stability, and footprint:** File reads, `SetEnabled`, join, and leave run on the Unity main thread. The command file is read at most four times a second and is capped at 128 characters. The log callback only stores the call-state string. Heartbeats stop when there is no active call.
- **Backwards compatibility:** The shipped sample is unchanged.
- **Customer-project smoke test:** Not applicable. No file under `Packages/StreamVideo` changed.

### Mandatory Unity Editor version-range compatibility matrix

**Why this is a release gate:** Customers commonly freeze their Editor version when they ship their game. New features, dependency updates and native plugin rebuilds must not break users on the **oldest supported Unity version**. A successful build in the latest Editor does not prove compatibility with the supported range. **Never silently raise the minimum supported version.**

**Source resolution:** `README.md` and `Packages/StreamVideo/package.json` at commit `d1e9a0ae`, read 2026-12-16. The linked platform overview page was not opened.

| SDK / component | Oldest supported Editor & source | Other explicitly supported Editor families | Latest explicitly supported Editor family & source | Native/dependency implications | Evidence status |
| --- | --- | --- | --- | --- | --- |
| Chat SDK | Not in scope | Not in scope | Not in scope | None | Not applicable |
| Video SDK | Unity 2021.3. `package.json` `unity` field and `README.md` "The minimum editor is Unity 2021.3." | README CI: 2021.3.36f1, 2021.3.45f2, 2022.3.62f2, 2023.2.20f1, 6000.0.63f1, 6000.1.17f1, 6000.2.12f1 | README: Unity 6000.6 opens the project. CI's newest named editor is 6000.2.12f1. | No new dependency. Android Java calls only. | Confirmed from repo files. Website not re-fetched. |
| Native Unity WebRTC fork | Not modified. Must stay on the Video range. | Unchanged | Unchanged | No binary change | Not applicable for this change |

**Oldest-version API and dependency audit:** No Unity 2022+ API without a version branch. The only branch is `FindFirstObjectByType` on 2023.1 and later. No reflection, so nothing for IL2CPP stripping to remove.

**Required verification approach:** The hook has no Editor-version-sensitive API. Compile the sample on the editor that produces the device builds (the user's installed editor, record the exact version). Do not require a six-editor matrix for this sample file. Do not raise the package floor. Oldest-editor compile of the sample is **Planned** only if that editor is the one used for the device build; otherwise mark it Unavailable and do not claim it passed.

**Version-range release gate:** No `package.json` change. Sample still compiles with the define unset. No native rebuild. A failure to compile the sample on the editor used for the Android and iOS players blocks the device run.

**Applicability and decisions for this change:** D16 keeps the change out of the package. T01 owns the compile checks.

## 8. Ordered implementation tasks

- [ ] **T01 — Add the `ADBTEST` probe as a development-only `MonoBehaviour`**
  - **Why / background:** iOS info logs show join and leave, not whether audio and video tracks exist. The stress run needs one stable line. D05, D16, D18.
  - **Work:** In `Assets/DevTools/AdbTestHook`, with its own assembly and define constraints, create the hook after the first scene loads, find `VideoChatApp`, log `hook-ready`, remote join/leave/track events, pause events, and a 2-second heartbeat in the format in section 6. Subscribe on `CallStarted` and unsubscribe on `CallEnded` and destroy. While Android is paused, `Update` does not run; the pause event plus the iOS remote heartbeat are the record for that interval. Do not start a background thread to log.
  - **Touchpoints:** `Assets/DevTools/AdbTestHook/AdbTestHook.cs`, `StreamVideo.DevTools.AdbTestHook.asmdef`.
  - **Dependencies:** None.
  - **Caveats:** Do not log API keys or credentials. Do not add SDK logs. Do not edit the sample. Keep `SuspendAudioOnBackground` unchanged.
  - **Done when:** The SDK and sample compile with the hook on Unity 2021.3 and Unity 6 references, for an Android development player, an iOS development player, and the Editor. Without the define, the assembly is not built. On device, both players log `hook-ready`, and a joined remote participant produces `ADBTEST remote` lines.
  - **Verify:** Compile checks done 2026-12-16 (progress notes). The asmdef define constraints are evaluated only by Unity; confirm in the Editor that the assembly appears with the define and disappears without it. Device check waits for the user's builds (section 9 preflight).

- [ ] **T02 — Read commands from the command file**
  - **Why / background:** Track and membership commands have to reach the running player without screen taps and without a shipped component. D17.
  - **Work:** Read the bytes appended to `adbtest-cmd` in `persistentDataPath` every 0.25 seconds on the main thread. Ignore the content present at startup. Apply each new line once, in order, only when it ends in a newline. Hold later lines while a `leave` is in flight. Parse `<id> <cmd> [0|1]`. Log `bad-format` once per complete line that does not parse. Log a read error once until a read succeeds again. Start over when the file shrinks or is deleted.
  - **Touchpoints:** Same file.
  - **Dependencies:** T01.
  - **Caveats:** Unity 2021.3 is the floor; do not use a newer C# or Unity API without a version branch. No Java, no Android library, no manifest change.
  - **Done when:** Writing `<id> status` over `adb shell` (section 9 command form) prints `ADBTEST event name=command cmd=status` and a fresh `ADBTEST local` while the app process is running. `adbtest audio 0; adbtest video 0` sent back to back logs both commands, in that order.
  - **Verify:** Device preflight P2 after the user installs the build. That also answers Q08.

- [ ] **T03 — Apply audio, video, leave, join, and flip-camera on the main thread**
  - **Why / background:** These are the actions the stress sequence cannot do from `adb` alone. They must call the same sample methods as the buttons.
  - **Work:** `audio` and `video` call `SetEnabled` with the `0|1` argument. A missing argument logs `missing-enabled`. `leave` calls `VideoChatApp.LeaveCall`. `join` awaits `ActiveCall.LeaveAsync()` when a call is up, then `JoinCallAsync` with the stored call id and `create: false`. `flip-camera` calls `SwitchCamera`. `status` logs the local and remote lines at once. Log `command` before the call and `command-failed` on exception, or when `join` ends without the stored call active. Store the call id on `CallStarted`, in PlayerPrefs as well, so it survives process death.
  - **Touchpoints:** `VideoChatApp.JoinCallAsync`, `LeaveCall`, `SwitchCamera`, `Client.ActiveCall`, device managers. All public. No edit to them.
  - **Dependencies:** T02.
  - **Caveats:** Do not add a second join path. A `join` while the previous `join` command is running logs `busy`. A UI join in flight can make the `join` command fail with `not-joined`.
  - **Done when:** From a joined call, the four mutating commands change the matching `ADBTEST local` fields, and iOS `ADBTEST remote` follows audio and video within the settle window in section 9. Leave produces `participant-left` on iOS. Join produces `participant-joined` and, when the wanted flags are 1, both tracks. A `join` sent while that call is still up leaves first and then joins the stored id (P8b).
  - **Verify:** Section 9 preflight, steps P6–P9, including P8b.

- [x] **T04 — Keep the hook out of the customer surface**
  - **Why / background:** D01, D16, and the user requirement that this not pollute the SDK.
  - **Work:** Confirm that nothing under `Packages/StreamVideo` changed: no sample edit, no Android library, no changelog, no menu, no runtime type. Set the define only in the Player Settings of the builds used for this test, not from an editor script.
  - **Touchpoints:** `Packages/StreamVideo`.
  - **Dependencies:** T01, T02, T03.
  - **Caveats:** `STREAM_VIDEO_BACKGROUND_AUDIO` stays a separate manual define for the Android test build. Do not toggle it from this work.
  - **Done when:** `git diff origin/main...HEAD -- Packages/StreamVideo Assets/Samples` is empty.
  - **Verify:** That diff, 2026-12-16: empty.

## 9. Verification plan and acceptance matrix

**Automated tests:** None. The behavior is a command file on a device and a real call.

**Manual integration / package-install checks:** The user produces two player builds of the UI Toolkit sample from this repository, with **Development Build** ticked. Without it the hook's assembly is not compiled. The agent does not start a mode until preflight P1–P3 pass.

Build them from `Tools > Stream Builder Tools`, with the `[ADB]` prefix (D01). The items are `[ADB] Build iOS development player and open Xcode`, `[ADB] Build and Run for iOS`, `[ADB] Build and Run for Android`, and `[ADB] Build and Run for iOS & Android`. Each item asks for the devices, the platform switch, and signing before it starts, then builds only `VideoChatUIToolkit.unity` with Development Build and the defines below, and restores the project's defines and any Android setting it changed.

- Android writes `Builds/AdbTest/Android/stream-video-adbtest.apk` as an APK, even when Build Settings are set to an app bundle or an exported project, then installs and launches it with `adb` on the device confirmed up front. The install replaces the app and keeps its data, so the stored call id survives.
- iOS writes an Xcode project to `Builds/AdbTest/iOS`. The local builder sets bundle id `io.getstream.unityVideoSDKDemo` and automatic signing before that export. The team id is not stored in this repository. Build and Run then runs `xcodebuild` for scheme `Unity-iPhone` and installs and launches with `devicectl`. The built bundle is the Unity product name, not `Unity-iPhone.app`. Unity's own Build and Run is not used. If that install cannot put the app on the phone, the exported Xcode project is opened. The open-Xcode item leaves the project closed until Xcode opens it. The `ITSAppUsesNonExemptEncryption` plist key is not added; it only matters for App Store uploads. The combined item builds and runs iOS, then switches to Android and builds and runs Android, with no further questions.

`Builds/AdbTest/` is git-ignored. Building by hand with the same defines and Development Build gives the same player.

Build defines:

| Player | Scripting defines |
| --- | --- |
| Android, development build | `STREAM_VIDEO_ADB_TEST_HOOK`, `STREAM_DEBUG_ENABLED`, `STREAM_VIDEO_BACKGROUND_AUDIO` |
| iOS, development build | `STREAM_VIDEO_ADB_TEST_HOOK`, `STREAM_DEBUG_ENABLED` |

`SuspendAudioOnBackground` stays false. Both clients join one call. iOS stays unlocked and in the foreground. Android USB debugging stays authorized.

### Preflight (must pass before the chosen mode)

Choose `short`, `mid`, or `long` before P1. Write `mode=` in the host log. Run that one mode, then stop. Short is the default when the goal is to find a failure. Do not append mid or long onto a short run in the same session. Start the clock at P4, after both clients are already in the call.

| Step | Action | Pass |
| --- | --- | --- |
| P1 | Stream iOS syslog and Android `adb logcat -v time` (`Unity` tag) to files at the same time. | Both streams move while the apps are in the foreground. |
| P2 | Confirm `hook-ready` on both. Set `D` to the directory of the Android `commandFile` path. Send `status`. | `hook-ready` on both, then `command cmd=status` and an `ADBTEST local` line on Android. If `hook-ready` is missing, the define or the development build is wrong. If `status` does not appear, `adb shell` cannot write the file on this phone (Q08). Stop either way. |
| P3 | User joins both clients to the same call with mic and camera on. | iOS `ADBTEST remote` shows the Android user id with `audio=1`, `video=1`, `audioTrack=1`, `videoTrack=1`. |
| P4 | `adb shell cmd connectivity airplane-mode enable`, wait until Android shows offline or reconnecting, then `disable`. Wait at most 15 seconds for the drop. If the command fails or the radio never drops, switch the whole run to `svc wifi` and `svc data`. | Radios drop and return, USB `adb` still accepts `status`, and iOS returns to `audio=1 video=1` with the same session id or with a new session id after left/joined. Record which, and record `radio=airplane` or `radio=svc`. |
| P5 | `input keyevent KEYCODE_HOME` for 5 seconds, then launcher `am start`. | `pause value=1` then `pause value=0`. During pause, iOS `audio=1` and `video=0`. After resume, both return to 1 on the same or a new session. |
| P6 | Send `audio 0`, then `audio 1`. | iOS `audio` follows both values. `video` stays 1. |
| P7 | Send `video 0`, then `video 1`. | iOS `video` and `videoTrack` follow. After re-enable, `videoTrack=1` and `videoEnabled=1`. |
| P8 | Send `leave`, then `join`. | iOS sees left, then joined, then both tracks because wanted flags stay 1. |
| P8b | Send `join` while the call is still up. | The hook leaves, then joins the stored id. iOS sees left, then joined, then both tracks 1. No `command-failed`. |
| P9 | Send `flip-camera`. | Command does not fail. Tracks still 1 after 10 seconds. |

Command form. `D` is the directory from the `hook-ready` line. Each call appends one line. The hook applies every line once, in order, so commands can be sent back to back and while Android is backgrounded. Never replace the file with `>` during a run.

```sh
D=/storage/emulated/0/Android/data/<package>/files
N=0
adbtest() { N=$((N+1)); adb shell "echo '$(date +%s)-$N $*' >> $D/adbtest-cmd"; }

adbtest status
adbtest audio 0
adbtest video 1
adbtest leave
adbtest join
adbtest flip-camera
```

Foreground:

```text
adb shell input keyevent KEYCODE_HOME
adb shell am start -a android.intent.action.MAIN -c android.intent.category.LAUNCHER -p <package>
```

The package name is the application id of that Android build. Read it from the build or from `adb shell pm path` / `dumpsys`. Do not guess it.

### Settle windows

The window is a deadline. Poll the iOS `ADBTEST remote` line for the Android user. The heartbeat is every 2 seconds. Pass on the first line that has the intended flags. Do not sleep out the rest of a window that already passed. Fail only when the deadline passes with no match.

| Situation | iOS must match the intended flags within |
| --- | --- |
| Foreground, session id unchanged (fast) | 15 seconds after Android is back online and `state=Joined` |
| Session id changed, or iOS saw `participant-left` | 45 seconds after `participant-joined` |
| Back from background, no radio cut | 20 seconds after `pause value=0` and `state=Joined` |
| Track command while already `Joined` and online | 10 seconds |

Intended flags are the last `audio` and `video` commands, except video is expected `0` while `pause=1`. Audio is expected to stay at the wanted value while paused.

A step fails when the deadline passes and the remote line is missing, the track object is missing while wanted is 1 and the app is foreground and joined, `IsEnabled` is 0 in that same case, or `videoPausedByServer` is still 1. A foreground step is inconclusive when the radio never dropped. A cut while Android is paused is judged from the iOS line. A process death is recorded separately and is recovered with launcher start, then `join` of the stored call id after `hook-ready`, before the next step.

### How to read the two logs

Capture from P1 until the mode stops. Android: `adb logcat -v time` for the `Unity` tag, saved to a file. iOS: the device syslog, saved to a file. Grep both for `ADBTEST`. Also grep the Android file for `Going Offline` and `Call state changed`.

Write one host log. First line:

```text
mode=<short|mid|long> radio=<airplane|svc> cycle=20261216 unity=<editor version> package=<android application id> startedUtc=<utc>
```

`cycle=20261216` names the long-mix loop below. It is not a random seed. One row per step, written when the step ends:

```text
utc=<utc> step=<id> verdict=<pass|fail|inconclusive|process-died> sessionBefore=<id> sessionAfter=<id> strategy=<fast|rejoin|na> android=<last ADBTEST local> ios=<last ADBTEST remote for the Android user>
```

Align a step by the host UTC of the command, not by assuming the two phone clocks match. On a failure, keep both captures and stop. Do not log tokens, API keys, or credentials.

| What the lines show after the deadline | Verdict |
| --- | --- |
| iOS remote line has the intended `audio` and `video`, and `audioTrack` / `videoTrack` are 1 wherever the wanted flag is 1 | Pass. Do this as soon as the line appears. |
| No iOS remote line for the Android user, while Android `state=Joined` | Fail. iOS no longer sees Android. |
| `audioTrack=0` or `videoTrack=0` while that wanted flag is 1, Android is foreground, and `state=Joined` | Fail. This is the reported bug: the other participant stopped receiving the track. |
| Track object is 1 but `audioEnabled=0` or `videoEnabled=0` while wanted is 1, foreground, `Joined` | Fail. The track arrived and is not enabled. |
| `videoPausedByServer=1` after the network has been healthy for the whole window and Android is publishing | Fail. |
| `video=0` while Android `pause=1` | Expected. Video suspends in background. Not a failure. |
| `audio=0` while Android `pause=1` and `audioWanted=1` | Fail on these builds. `STREAM_VIDEO_BACKGROUND_AUDIO` is on and suspend-on-background is false, so audio should keep going. |
| Session id changed on a 1–8 second cut | Not a failure when both tracks match the intent. Record `strategy=rejoin`. |
| Session id unchanged on a 45-second or 90-second cut | Not a failure when both tracks match. Record `strategy=fast`. |
| No `Going Offline` and state never `Offline` or `Reconnecting` within 15 seconds of radio off, unless Android is paused | Inconclusive. Restore the radios. Do not call it a pass. Judge a paused cut from the iOS line. |
| No `ADBTEST local` after foreground | `process-died`. Launcher start, wait for `hook-ready`, `join` the stored id, then continue. Not a track bug. |
| `ADBTEST event name=command-failed` | Fail, except the first `not-joined` from a `join` right after a cold start (section 6). |

`strategy=fast` means the session id survived the cut. `strategy=rejoin` means iOS saw `participant-left` for the old session and `participant-joined` for a new one, and the new session has the intended tracks.

### Shared run rules

- Radio off and on use the command P4 chose. "Radio Ns" means: radio off, start the N seconds when Android logs `Going Offline` or the state is `Offline` or `Reconnecting`, then radio on. If that has not happened 15 seconds after the off command, the step is inconclusive, unless Android is paused. A paused player often stops logging. Time a backgrounded cut from the radio-off command and judge it from the iOS line.
- Do not start the next step while a settle deadline is still open, except S7 and M8.
- Before another cut of 20 seconds or longer, stay healthy `Joined` for 30 seconds. That keeps the run off `MaxRejoinAttemptsPerWindow` (10 rejoins inside 120 seconds). Short has only one cut that long, so it does not add that gap.
- While Android is paused, `Update` does not run. A missing `Going Offline` line in that state is not evidence that the radio stayed up.
- Stop on the first hard failure. Later steps would not start from a known-good call. Process death is recovered, not stopped.
- Each mode has its own cap. A long run does not stop at the short or mid cap.
- The clock starts at P4. When the mode cap is reached, finish the open settle, write its verdict, and stop. If that verdict is pass and the call is up, force both tracks on, foreground, and online, and require one matching iOS line. A failed open step stays a failure. Do not start another step to fill the cap.
- Every mode runs P1–P9 first, including P8b. P5–P9 are the control check (background, mute, leave, join while already up, flip). Later steps repeat those mechanisms under radio loss. Do not skip them.

### Mode short

Usually 5–10 minutes. Stop at 12. This is the default. It walks each mechanism once. The 45-second radio-off in S6 is most of the time. Do not shorten it. If S6 records `strategy=fast`, a later long run adds one 90-second cut. Do not add that cut here.

Run it with `python3 -B Tools/DeviceStress/run.py --mode short`. That command performs this mode, including the media check for each foreground settle. Do not reimplement the steps in a new script.

| Step | Action | iOS pass |
| --- | --- | --- |
| S0 | P1–P9 | As written in preflight. |
| S1 | Radio 3s. Tracks stay 1,1. | Both 1, both track objects. Record session ids and strategy. |
| S2 | Radio 3s. While offline set audio 0 and video 0. | Both 0, participant still present or rejoined. Then set both 1 and wait until both tracks are 1. |
| S3 | Set both 0 and wait until iOS matches. Radio 3s. While offline set both 1. | Both 1, both track objects. |
| S4 | Home 10s. Wanted flags stay 1,1. | Two samples during pause, at least 2 seconds apart: `audio=1`, `video=0`. After resume, both 1 and both track objects. |
| S5 | Home, wait 2s, radio 8s, radio on, wait 2s, foreground. | Both 1, both track objects. |
| S6 | Radio 45s. Tracks stay 1,1. | Both 1, both track objects. `strategy=fast` or `strategy=rejoin` are both a pass. |
| S7 | Radio 3s, radio on, and on the next Android offline or reconnecting send another radio 3s without waiting for `Joined`. Then one settle. | Both 1, both track objects. Record how many session ids appeared. |
| S8 | Foreground, online, both wanted 1. | One matching remote line. End. |

Short does not repeat cuts, run the full matrix, hold background past 10 seconds, burst toggles, or soak. Those are mid and long. A passing short run means every mechanism recovered once. It does not mean a rare timing fault is absent.

### Mode mid

Usually 15–25 minutes. Stop at 30. Run P1–P9, then M1–M8 in order. This is the repeat pass: the same mechanisms as short, several times, plus the track matrix once.

**M1 — radio cuts, tracks left on.** 3s × 3, then 8s × 2, then 20s × 1, then 45s × 1. After each, settle and record session and strategy. A session change on a short cut is still a pass when both tracks return. After the 20s cut and after the 45s cut, stay healthy `Joined` for 30 seconds.

**M2 — track matrix, 3-second cut only.** For each row: set the before flags, wait until iOS matches, radio 3s, apply the offline change if the row has one, radio on, settle.

| Before cut | While offline | Expected on iOS after settle |
| --- | --- | --- |
| audio 1, video 1 | unchanged | both 1 |
| audio 0, video 1 | unchanged | audio 0, video 1 |
| audio 1, video 0 | unchanged | audio 1, video 0 |
| audio 0, video 0 | unchanged | both 0, participant still present or rejoined |
| audio 1, video 1 | set audio 0, video 0 | both 0 |
| audio 0, video 0 | set audio 1, video 1 | both 1, both track objects present |
| audio 1, video 0 | set video 1 while offline | both 1 |
| audio 0, video 1 | set audio 1 while offline | both 1 |

Rows that change flags while offline are the case that has to survive a rejoin without undoing or losing the mute. On a 3-second cut the session will often stay the same. M3 runs the all-mute and all-unmute rows again on a 45-second cut. Single-track changes while offline stay on this 3-second matrix only.

**M3 — mute across a rejoin-length cut.** Two rows, 45 seconds each, then 30 seconds healthy `Joined` after each.

| Before cut | While offline | Expected on iOS after settle |
| --- | --- | --- |
| audio 1, video 1 | set audio 0, video 0 | both 0 |
| audio 0, video 0 | set audio 1, video 1 | both 1, both track objects |

**M4 — background, no radio.** Wanted 1,1 unless the row says otherwise. During a wanted-1 pause, two iOS samples at least 2 seconds apart: `audio=1`, `video=0`. After resume, both 1 and both track objects.

| Hold | Wanted during the hold | After resume |
| --- | --- | --- |
| 10s, twice | audio 1, video 1 | both 1 |
| 30s, once | audio 1, video 1 | both 1 |
| 30s, once | audio 0, video 1 | audio stays 0, video returns to 1 |

**M5 — background combined with radio or mute.** Once each.

| Step | Action | iOS pass |
| --- | --- | --- |
| M5a | Home 5s, radio 8s, radio on, foreground. | Both 1, both track objects. `video=0` during the pause is expected. |
| M5b | Radio off, Home, hold 8s still backgrounded, radio on while backgrounded, foreground. | Both 1 after resume, both track objects. |
| M5c | Home, set both 0, hold 5s, foreground, set both 1. | After foreground both 0, then both 1 with both track objects. |
| M5d | Radio 8s, Home during the cut, radio on, foreground. | Both 1, both track objects. |
| M5e | Flip, radio 3s, settle, flip again. | Both track objects 1. No `command-failed`. |

**M6 — leave and join under a fault.** P8 already covered a clean leave and join. P8b covered `join` while already joined. Do not repeat either.

| Step | Action | iOS pass |
| --- | --- | --- |
| M6a | Radio off, `leave` while offline, radio on, `join`. | `participant-left`, then `participant-joined`, then both tracks 1. |
| M6b | Set both 0, `leave`, `join`. | Joined with both 0. Then set both 1 and both track objects appear. |
| M6c | Set video 0, radio 8s, after `Joined` set video 1. | `video=1` and `videoTrack=1`. |

**M7 — short burst, no radio.** 8 cycles of audio off, audio on, video off, video on, with 1 second between commands. Then 4 camera flips, 1 second apart. Finish with both tracks 1. Fail if any `command-failed` appears or the final iOS flags are not both 1 with both track objects.

**M8 — one overlapping cut.** Same as S7. Record how many session ids appeared. Then S8's final line: foreground, online, both wanted 1, one matching remote line.

### Mode long

Usually 35–50 minutes. Stop at 60. Ignore mid's 30-minute cap. Run mid with the substitutions below, then the mix. The mix repeats mechanisms mid already ran. It is not a new bug class.

Substitutions while running mid:

- M7 is 20 toggle cycles and 10 flips, instead of 8 and 4.
- After M3, if every cut of 20 seconds or longer so far recorded `strategy=fast`, add one radio 90s with tracks left on, then 30 seconds healthy `Joined`. Pass is both tracks back. Record strategy. If any earlier long cut already recorded `strategy=rejoin`, skip the 90-second cut.
- After M4, add one Home of 60 seconds with wanted audio 1 and video 1. Same pause and resume checks as the 30-second M4 row.

After M8:

**L4 — camera across leave.** Flip, `leave`, `join`. Pass when `videoTrack=1` and there is no `command-failed`.

**L5 — fixed mix, 15 minutes.** `cycle=20261216`. Repeat the loop until starting another loop would pass the 15-minute mix cap or the 60-minute mode cap. A loop takes about 2 minutes when recovery is quick. Do not start a loop unless at least 2 minutes remain. Do not overlap cuts inside the loop. Then force both tracks on, foreground, and online, and require one matching iOS line.

| Loop step | Action | iOS pass |
| --- | --- | --- |
| 1 | Set audio 1 and video 1 if they are not already. | Both 1, both track objects. |
| 2 | Radio 1s. | Both 1, both track objects. |
| 3 | Radio 3s. | Both 1, both track objects. |
| 4 | Radio 8s. | Both 1, both track objects. |
| 5 | Home 5s, foreground. | During pause `audio=1` `video=0`. After resume both 1, both track objects. |
| 6 | Home 10s, foreground. | Same as step 5. |
| 7 | Audio 0, settle, audio 1, settle. | Follows both values. Video stays 1. |
| 8 | Video 0, settle, video 1, settle. | Follows both values, and `videoTrack=1` after re-enable. |
| 9 | Flip camera. | No `command-failed`. Both track objects stay 1. |
| 10 | `leave`, `join`. | Left, then joined, both tracks 1. |
| 11 | Radio 3s, set both 0 while offline, settle, set both 1, settle. | Both 0 after the cut, then both 1 with both track objects. |

### Removed from the default runs

| Old step | Why it is gone |
| --- | --- |
| 0.3s flaps, five times | Often inconclusive. A 3-second cut is the short-loss check in short and mid. The long mix still has one 1-second cut. |
| Phase F row 2: `leave`, radio off for 5 seconds, `join` | The participant has already left, so the cut does not test track recovery. M6a leaves while the radio is off, then joins. |
| 120s cuts, twice | One 45s cut covers a deadline near the harness stand-in of 30s. Long adds a single 90s cut only when 45s did not change the session. |
| Full matrix on a 50-second cut | The 3-second matrix keeps every row. Single-track changes stay on that 3-second matrix. The 45-second cut repeats only both-mute and both-unmute. Phase F's video-off 50-second cut is an 8-second cut in M6c. |
| Background 180s, three times, and 2s backgrounds | 10s, 30s, and one 60s cover pause and resume. The 2s case is preflight's 5s Home. |
| 40-minute random soak | The 15-minute fixed loop repeats every mechanism without idle gaps. |
| Phase I, trip `MaxRejoinAttemptsPerWindow` on device | The editor harness owns that cap. Tripping it on device spends the run on an expected leave and can be mistaken for the lost-track bug. |

A passing long run is the thorough device check. It is still one session, not three. A failure in short is enough to stop and debug. Do not start mid to "confirm" a failure short already showed.

**Unity Editor version coverage:**

| Editor test point | Exact Unity Editor patch version | SDK artifact / native fork revision | Scope and acceptance | Evidence / status |
| --- | --- | --- | --- | --- |
| Oldest supported Editor | 2021.3.x, exact patch not yet the device-build editor | `0.11.0` at `d1e9a0ae` plus this hook | Sample compiles with the define off. No native rebuild. | Unavailable until the build editor is known. Not a reason to change the package floor. |
| Representative middle Editor/LTS | Not required for this sample-only Java hook | Same | No API that differs across 2022 or 2023 | Not needed. The device-build editor is the one that must compile the sample. |
| Newest explicitly documented supported Editor | README names 6000.6 as able to open the project. CI newest listed is 6000.2.12f1 | Same | Compile the sample if that is the user's editor | Planned only when that is the build editor. |
| WebRTC ↔ Video parity check | Not applicable | No native change | No new binary | Not applicable |

| Target / consumer scenario | Relevant SDK and version | Expected result | How to verify | Evidence/status |
| --- | --- | --- | --- | --- |
| Android player, define on, USB | Video 0.11.0 sample | Hook commands and local heartbeat | Preflight P2–P9 | Not run |
| iOS player, define on, USB, foreground | Video 0.11.0 sample | Remote heartbeat matches Android | Preflight P3 and the selected mode | Not run |
| Build without the define, or a release build | Same | Hook assembly not compiled, current UI | Unity Editor: the assembly is absent from the compiled assemblies | Not run |
| Customer project that does not import the sample | Same | No change | Diff does not touch Runtime or Editor (T04) | Not run |
| iOS airplane, iOS background, pixel taps | Not in this plan | Not used | Excluded | Excluded |

**Out-of-matrix exclusions:** iOS as the driven device. Editor PlayMode as a stand-in for radios. Linux, WebGL, Standalone, iOS simulator. A second Android device. Audio level and decoded frame counts.

**Release gate:** T01–T04 done, runtime and Editor diffs empty, and the user's editor compiles the sample with the define off and on. A device mode is a later run. Completing the hook does not mean a mode passed. Modes stay Not run until the builds exist and preflight passes. The first device check is short. Mid and long are not required to close the hook.

## 10. Risks, edge cases, and mitigations

| Risk / edge case | Trigger and impact | Mitigation / owner task |
| --- | --- | --- |
| Radio-off command never drops the socket | A short cut is marked pass when the call never left | Inconclusive unless Android went offline within 15 seconds. Shared run rules. |
| 10 rejoins inside 120 seconds | SDK leaves the call on purpose, and the log looks like a lost track | 30 seconds of healthy `Joined` after every cut of 20 seconds or longer. No mode tries to trip the cap. If Android leaves because of the cap anyway, record `rejoin-cap`, send `join`, and continue only when both tracks return. |
| Process killed in background | Commands written meanwhile are ignored at startup, and the call is gone | `ADBTEST local` absence after foreground. Relaunch, wait for `hook-ready`, then `join` the stored id. Count `process-died`, not a track bug. |
| OEM airplane command differs | Every radio step is inconclusive | Preflight P4 chooses `svc` for the rest of the run. |
| iOS locks | Observer pauses and the log goes quiet | Auto-lock off before P1. If the remote heartbeat stops while Android is healthy, stop and fix the phone. Do not count those minutes. |
| Mute during rejoin restores the wrong track state | The bug class the user described | Short S2 and S3. Mid M2 and M3. Long mix step 11. |
| Video looks failed during background | Video suspend on pause is current behavior | Expect `video=0` only while `pause=1`. |
| Server pauses video | `videoPausedByServer=1` after the network is back | Fail that iteration, keep the line in the log. |
| Commands sent back to back, or during a background hold | All but the last are lost, and a lost mute reads as a recovery bug | The host appends. The hook applies every new line in order and only once it ends in a newline. T02. |
| `adb shell` cannot write the app's data directory | No command reaches the app | P2 sends `status` before anything else and stops the run if it does not appear. Q08. |
| `join` with a forgotten call id | Creates the wrong call or none | Store the id when the call starts, including across process death (D15). Refuse `join` when nothing has been stored. T03. |

## 11. Open questions, assumptions, and blockers

| ID | State | Question / assumption | Consequence / how to resolve |
| --- | --- | --- | --- |
| Q01 | Assumed | The SFU fast-reconnect deadline is unknown until the first live cut. Session id is the classifier. A 45-second cut is the rejoin check. A 90-second cut is added in long mode only when every 45-second cut kept the session. | Record `strategy=fast` or `strategy=rejoin`. If a 90-second cut also keeps the session, stop lengthening the cut. No code change. |
| Q02 | Assumed | `cmd connectivity airplane-mode` may be missing on this phone. | P4 falls back to `svc wifi` and `svc data`. |
| Q03 | Non-blocking | Android application id and iOS device id are known only after the user builds. | Read them during preflight. Do not hardcode. |
| Q04 | Assumed | The UI Toolkit sample is the build, not `Samples~/VideoChat`. | The hook is added only there because that sample has the device-manager buttons and `VideoChatApp`. |
| Q05 | Non-blocking | Exact Unity patch for the device build is not recorded yet. | Write it into the host log at preflight. Do not bump `package.json`. |
| Q06 | Resolved | The hook is on `feature/UNI-325-android-adb-test-hook`, not on UNI-263. | Do not move this spec onto the throwaway device-test branch as its own PR. |
| Q07 | Assumed | One pass of each mechanism finds the lost-track failure. Repeating for two hours does not add a class of failure that short and mid miss, apart from a rare timing fault, which is what the long mix is for. | If a bug appears only after many minutes, that shows up in the long mix. Do not put that wait back into short. |

| Q08 | Unverified | `adb shell` can create and append to a file in `/storage/emulated/0/Android/data/<package>/files` on the test phone, and the app can read it. This is expected for the shell user, including on Android 11 and later, but it has not been tried on this phone. | P2. If it fails, try `adb push` of the file to the same path. If that also fails, stop and revisit D17. |

None of these block writing the hook. The device sequence stays blocked until the user installs the builds and P1–P3 pass.

## 12. References and handoff notes

**Material from the original discussion:**

- Android is the only driven device. iOS is observed over USB logs.
- Airplane mode over USB is feasible on Android because `adb` stays connected. It is not feasible on a stock iPhone.
- The user wants cuts of a fraction of a second, a few seconds, 20, 50, and 120, mixed with track on/off, background and foreground, leave/rejoin, and many repeats, to hunt a state where remote participants stop receiving tracks. D14 keeps a few-second cut, one 45-second cut, and the long mix's 1-second cut. It drops fraction-of-a-second flaps, 120-second cuts, and the repeats that made one pass about two hours. Short is one pass of each remaining mechanism. Mid repeats them. Long is the long repetition. A device rejoin-cap phase is not in any mode.
- Background audio must still be present on iOS while Android is backgrounded, and both tracks must recover when Android returns.
- The hook must sit behind its own debug define and must not pollute the SDK.
- The user makes the iOS and Android builds. A later session confirms live logs and control, then runs one mode. This spec does not authorize that run by itself. Short is the mode to run when looking for a failure.

**Source references:**

- `Packages/StreamVideo/package.json` version `0.11.0`, Unity `2021.3`
- `README.md` editor floor and CI editor list
- `Packages/StreamVideo/Runtime/Core/StreamVideoClient.cs` `OnApplicationPause`
- `Packages/StreamVideo/Runtime/Core/LowLevelClient/RtcSession.cs` `OnNetworkAvailabilityChanged`, `OnSubscriberStreamAdded`, `MaxRejoinAttemptsPerWindow`, `RejoinAttemptWindow`, `CallRejoinMaxFastAttempts`
- `Packages/StreamVideo/Runtime/Core/Configs/IStreamClientConfig.cs` reconnect timeout documentation
- `Packages/StreamVideo/Runtime/Core/StatefulModels/IStreamVideoCallParticipant.cs`
- `Packages/StreamVideo/Samples~/VideoChatUIToolkit/Scripts/VideoChatApp.cs`, `CallScreen.cs`, `LobbyScreen.cs`
- `Packages/StreamVideo/Tests/Editor/RtcSessionRecoveryHarness.cs` `FastReconnectDeadlineSeconds` default 30, test-only
- Changelog entry for `STREAM_VIDEO_BACKGROUND_AUDIO` in `CHANGELOG.md`

**Progress notes:** 2026-12-16. Spec written. Hook implemented on `feature/UNI-325-android-adb-test-hook` (UNI-325), based on main after the background-microphone work had merged. `csc` with language version 9 compiled the UI Toolkit sample four ways against Unity 6000.6.2f1 references: define off, Android player with the hook define, iOS player with the hook define, and the Editor with the hook define (including Android selected as the build target). The define-off assembly has no `ADBTEST` strings. The Android player assembly has the receiver and the local line. The iOS and Editor assemblies have the remote line and not the receiver. T01–T03 stay open because the device preflight has not been run. T04's diff check passed: no Runtime, Editor, changelog, or manifest change.

2026-12-16, device. The Android player logged `probe-ready` and `command-failed cmd=register` with `BroadcastReceiver is not an interface`. D13 replaces the proxy-as-receiver. `AdbTestReceiver` is the object passed to `registerReceiver`. Preflight still has not been run on a build that contains that class.

2026-12-16, modes. Replaced phases A–I with short, mid, and long. The old pass was about two hours. Short is the default and usually finishes in 5–10 minutes. Settle windows are deadlines: pass on the first matching iOS line. D14.

2026-12-16, review. The Android hook stores the last started call id in PlayerPrefs so process-death recovery can `join`. P8b sends `join` while the call is up. The removals table names the dropped 5-second leave cut, and it no longer treats a 1-second cut or a 45-second single-track row as part of short or mid. A paused radio cut is judged from the iOS line.

2026-12-16, moved out of the sample. Review found that `AdbTestHook.androidlib` was not gated: Unity ignores define constraints on native plugins, so every customer who imported the UI Toolkit sample would have had the library in their Gradle build. The hook moved to `Assets/DevTools/AdbTestHook` with its own assembly, which needs the define and a development build or the Editor (D16). The broadcast receiver, Java class, and token were replaced by a command file (D17). The hook is now a separate `MonoBehaviour` that uses only `VideoChatApp`'s public members, and `join` awaits `LeaveAsync` instead of waiting out `leave-timeout` (D18). `Packages/StreamVideo` and `Assets/Samples` have no diff against `main`. Unity 6000.2.4f1's `csc` with language version 9 compiled the SDK runtime, the UI Toolkit sample, and the hook as one assembly against Unity 2021.3.21f1 references, for an Android development player, an iOS development player, and the Editor, with no errors or warnings from the hook. It compiled the same way against 6000.2.4f1 references with `UNITY_2023_1_OR_NEWER`. Not verified: Unity's evaluation of the asmdef define constraints, and the device steps. CI builds without the define, so CI does not compile the hook.

2026-12-17, review. `join` checks `ActiveCall` after the leave and after the join, and logs `leave-failed` or `not-joined`, because neither step throws on failure. A `leave` command during a `join` command cancels it quietly. Remote lines filter on `IsLocalParticipant` instead of the user id, so the same user on two devices is still reported. The branch includes `main`'s UNI-327 fix, so the local `video` field reports the publisher camera instead of always 0.

2026-12-17, command queue. The single replaced line kept only the last command. Two commands inside one 0.25-second poll, such as S2's `audio 0` and `video 0`, or several during a background hold, such as M5c, lost all but the last, and the broadcast queue had not. The host now appends and the hook applies every new line in order (D17). `leave` with a call up awaits `LeaveAsync` itself and holds later lines until it ends, so `leave` then `join` sent back to back do not race.

2026-12-17, build menu. `Tools/Stream/ADB Test` builds the Android and iOS development players with the right defines (D01). The editor assembly is under `Assets/DevTools`, so it does not ship. It compiled with Unity 6000.2.4f1's `csc` against Unity 2021.3.21f1 and 6000.6.2f1 editor references with no errors or warnings. Not verified: a build from the menu in the Editor.

2026-12-17, build menu follow-up. Android is Build and Run: an APK, installed and launched on the Run Device. iOS forces automatic signing for the build when Player Settings have a team ID, then opens the project in Xcode. Compiled again against 2021.3.21f1 and 6000.6.2f1 editor references with no errors or warnings. Not verified in the Editor or on a device.

2026-12-17, failed join. After a leave, a join that fails after `RtcSession` set `ActiveCall` restores the `Left` state but leaves `ActiveCall` set. The hook read outcomes from `ActiveCall`, so that join logged nothing, and every later `join` or `leave` logged `leave-failed` until the app restarted. The hook now reads outcomes from the call it bound on `CallStarted`. It still leaves `ActiveCall` first, which does nothing for a stale call and cancels a UI join in flight. The stale `ActiveCall` is an SDK behavior and is not changed here.
