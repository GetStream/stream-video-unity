---
name: stream-stress-test
description: >-
  Run one Android/iOS call-recovery stress mode. Short is
  `python3 -B Tools/DeviceStress/run.py --mode short`. Mid and full follow
  the ADB stress spec. Use when the user asks to run the stress test,
  stream-stress-test, or a short, mid, full, or long device pass.
disable-model-invocation: true
---

# Run one stress-test mode

Drive the actor Android over `adb`. Watch iOS or a second Android. Run exactly
one mode, then stop.

Short mode is one committed command. Do not write a runner, do not copy it
under `Builds/AdbTest/logs/`, and do not re-read the spec to reconstruct the
steps. Mid and full still follow
`docs/specs/2026-12-16-android-adb-call-recovery-stress.md` sections 6 and 9.
Section 9 is that run. Section 6 is how commands and `command-failed` work.
The two-device media gate below supersedes track-only success criteria.

## Mode

The user passes one tag. If they did not, ask and do not touch a device.

| Tag | Spec mode | Cap |
| --- | --- | --- |
| `short` | Mode short | Stop at 12 minutes. Usually 5–10. |
| `mid` | Mode mid | Stop at 30 minutes. Usually 15–25. |
| `full` | Mode long | Stop at 60 minutes. Usually 35–50. |
| `long` | Alias of `full` | Same as `full`. |

`full` is the spec's long mode: run mid with the long substitutions,
then L4 and L5. Do not invent a fourth sequence.

One mode per session. Do not continue a passing short run into mid or
full. Do not start mid to confirm a failure short already showed.

## Short

Confirm the devices and the hook, then start the command. Do not append to
`adbtest-cmd` yourself during the run.

- Actor Android in `adb devices -l`. If several Androids are attached, pass
  `--android` and, for an Android observer, `--observer-android`.
- Both players are development builds with the hook. If `hook-ready` is
  missing, the command launches the apps once. If it is still missing, stop.
- Both phones are unlocked. Mic and camera permission dialogs are already
  accepted. The observer stays in the foreground. Airplane mode starts off.
- If the phones are not already in a call, the command joins a fresh call.
  `--call-id` forces leave and join of that id. `--leave-after` leaves both
  players at the end. `--join-only` and `--leave-only` are available without
  `--mode short`.
- Python 3.9+ and `adb`. iOS also needs `xcrun devicectl`. See
  `Tools/DeviceStress/README.md`.
- Do not edit product code, the hook, or the spec during the run. Do not
  start a Unity build.

```sh
python3 -B Tools/DeviceStress/run.py --mode short \
  --android <serial> --package <package> \
  --ios <devicectl-id> --bundle <bundle> \
  --stimulus <speech-clip>
```

```sh
python3 -B Tools/DeviceStress/run.py --mode short \
  --android <actor-serial> --package <package> \
  --observer-android <observer-serial> \
  --stimulus <speech-clip>
```

`--ios-udid` is optional. Unity `Debug.Log` is not in `idevicesyslog` on the
test iPhone; the command reads the Unity session log. The command runs
P1–P9 and S1–S8, chooses airplane or svc, reuses the media check, and writes
filtered logs under `Builds/AdbTest/logs/`. When it exits, report from that
host log and stop.

Exit 0 passed, including a cap that finished the open settle. Exit 1 failed.
Exit 2 is inconclusive.

## Before P1 (mid and full)

- Do not edit product code, the hook, or the spec during the run.
- Do not start a Unity build. The user installs both development players
  first (`Tools/Stream/ADB Test` on the assembled branch, unless a merged
  PR moved that menu). If `hook-ready` is missing, stop. The define or
  the development build is wrong.
- The actor Android is the driven phone for radio cuts. The observer
  stays unlocked and in the foreground. Do not toggle iOS radios or
  send iOS to the background during mid or full.
- Pass `--android` and either `--ios`/`--bundle` or `--observer-android`.
- Resolve the app identifiers from the connected devices. The Android
  command file is `/sdcard/Android/data/<package>/files/adbtest-cmd`.
  iOS join and leave use `Documents/adbtest-action`.
- Require Python 3.9+. An iOS observer also needs `xcrun devicectl`
  access to the development app container. See `Tools/DeviceStress/README.md`.
- `SuspendAudioOnBackground` stays false. The Android player is the one
  built with `STREAM_VIDEO_BACKGROUND_AUDIO`.

## Logs (mid and full)

Write under `Builds/AdbTest/logs/`. That directory is git-ignored.
Do not commit the logs.

- `<mode>-<utc>.log` — host log, in the spec's format. First line
  includes `mode=`, `radio=`, `cycle=20261216`, the Unity version, the
  Android application id, and `startedUtc`.
- Filter both Android logcat and iOS syslog **before** writing captures.
  Keep only `ADBTEST` events and the media check's sanitized verdicts.
  Do not save raw logs, SDP, tokens, API keys or credentials. Identifiers
  in `ADBTEST` are aliases. Use the local session alias to match the remote.

## Two-device media gate

Short mode calls this check itself. For mid and full, start it at the
beginning of every foreground in-call settle, using the remaining deadline.
Do not run the separate full sequence in the Python tool. Append `--muted audio` and/or `--muted video`
for intentional Android mutes, and `--stimulus <speech.wav>` if needed for DTX.

```sh
python3 -B Tools/DeviceStress/run.py --check-only --android <serial> --package <package> \
  --ios <device> --bundle <bundle> --settle-seconds <remaining>
```

For an Android observer, replace `--ios` and `--bundle` with `--observer-android <serial>`.

```sh
python3 -B Tools/DeviceStress/run.py --check-only --android <serial> --package <package> \
  --observer-android <observer-serial> --settle-seconds <remaining>
```

Require exit 0 **and** the expected track flags. Exit 1 is failure; exit 2
or missing counters is inconclusive. Stop on either. During an intentional
pause, leave or outage check the expected transition only. Require the
media gate on return. For S7/M8, start the second cut on the new Joined
session without waiting for media; gate after the final recovery.

## Execution rules

Short mode follows these inside the command. For mid and full, the step
tables in section 9 still apply in full.

- Run P1–P9, including P8b, before S1 / M1. The clock starts at P4.
- Append command lines. Never truncate `adbtest-cmd` with `>` during a run.
- A matching iOS `ADBTEST remote` line alone is never proof of delivery.
- P4 chooses `radio=airplane` or `radio=svc` for the whole run.
- "Radio Ns" starts N only once the Android state is `Offline` or
  `Reconnecting`, except a paused phone, which is
  judged from the iOS line.
- Do not start the next step while a settle deadline is open, except
  the one overlapping cut (S7, M8).
- After every cut of 20 seconds or longer, stay healthy `Joined` for
  30 seconds before the next long cut.
- Stop on the first hard failure. Keep both captures.
- Process death is not a track failure. Relaunch, wait for `hook-ready`,
  `join` the stored call id, and continue. The first `not-joined` right
  after that cold start is not a failure. Send `join` once more.
- A missing radio drop is `inconclusive`, not a pass.
- `video=0` while Android `pause=1` is expected. `audio=0` in that
  state, with audio wanted on, is a failure on these builds.
- At the mode cap, finish the open settle, write its verdict, and stop.
  Do not start another step to fill the cap.

## Report

When the mode stops, report:

- Mode, radio command, host-log path, and both capture paths.
- Pass, fail, inconclusive, and process-died counts.
- The failing step, its host-log row, and the last Android `local` and
  iOS `remote` lines, when it failed.
- Session strategy (`fast` or `rejoin`) for each radio cut.
- That later modes were not run.
