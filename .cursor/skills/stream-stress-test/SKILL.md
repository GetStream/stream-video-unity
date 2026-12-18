---
name: stream-stress-test
description: >-
  Run one Android/iOS call-recovery stress mode (short, mid, or full)
  from the ADB stress spec. Use when the user asks to run the stress
  test, stream-stress-test, or a short, mid, full, or long device pass.
disable-model-invocation: true
---

# Run one stress-test mode

Drive Android over `adb`. Watch iOS. Run exactly one mode, then stop.

The authoritative procedure is
`docs/specs/2026-12-16-android-adb-call-recovery-stress.md`.
Read sections 6 and 9 completely before the first `adb` command.
Section 9 is the run. Section 6 is how commands and `command-failed`
work. If this skill and the spec disagree, follow the spec.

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

## Before P1

- Do not edit product code, the hook, or the spec during the run.
- Do not start a Unity build. The user installs both development players
  first (`Tools/Stream/ADB Test` on the assembled branch, unless a merged
  PR moved that menu). If `hook-ready` is missing, stop. The define or
  the development build is wrong.
- Android is the only driven phone. iOS stays unlocked, in the
  foreground, for the whole run. Do not toggle iOS radios or send it
  to the background.
- Require one Android device in `adb devices -l`. If several are
  attached, ask which serial to use.
- Read the package name and the command-file directory from the device
  and from `hook-ready`. Do not guess them.
- `SuspendAudioOnBackground` stays false. The Android player is the one
  built with `STREAM_VIDEO_BACKGROUND_AUDIO`.

## Logs

Write under `Builds/AdbTest/logs/`. That directory is git-ignored.
Do not commit the logs.

- `<mode>-<utc>.log` — host log, in the spec's format. First line
  includes `mode=`, `radio=`, `cycle=20261216`, the Unity version, the
  Android application id, and `startedUtc`.
- Android: `adb logcat -v time` for the `Unity` tag.
- iOS: the device syslog, to its own file, started at the same time as
  logcat. If no syslog capture is available, stop and ask. Do not run
  without the iOS file.

Do not log tokens, API keys, or credentials. Grep both captures for
`ADBTEST`, and the Android file for `Going Offline` and
`Call state changed`.

## Execution rules

These are the rules that are easy to break. The step tables in section 9
still apply in full.

- Run P1–P9, including P8b, before S1 / M1. The clock starts at P4.
- Append command lines. Never truncate `adbtest-cmd` with `>` during a run.
- The settle window is a deadline. Pass on the first matching iOS
  `ADBTEST remote` line for the Android user. Do not sleep out the rest
  of a window that already passed.
- P4 chooses `radio=airplane` or `radio=svc` for the whole run.
- "Radio Ns" starts N only once Android logs `Going Offline` or the
  state is `Offline` or `Reconnecting`, except a paused phone, which is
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
