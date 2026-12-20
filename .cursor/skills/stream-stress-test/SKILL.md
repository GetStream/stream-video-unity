---
name: stream-stress-test
description: >-
  Run one Android/iOS call-recovery stress mode. Short, mid, and full are
  committed commands: `python3 -B Tools/DeviceStress/run.py --mode short|mid|full`.
  Use when the user asks to run the stress test, stream-stress-test, or a
  short, mid, full, or long device pass.
disable-model-invocation: true
---

# Run one stress-test mode

Drive the actor Android over `adb`. Watch iOS or a second Android. Run exactly
one mode, then stop.

Each mode is one committed command. Do not write a runner, do not copy it
under `Builds/AdbTest/logs/`, and do not re-read the spec to reconstruct the
steps. The two-device media gate below is already inside the command.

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

## Start the command

Confirm the devices and the hook, then start the command for that one mode.
Do not append to `adbtest-cmd` yourself during the run.

- Actor Android in `adb devices -l`. If several Androids are attached, pass
  `--android` and, for an Android observer, `--observer-android`.
- Both players are development builds with the hook. If `hook-ready` is
  missing, the command launches the apps once, then force-stops and launches
  again. If it is still missing, stop.
- Android `adbtest-events` under the app files directory already contains
  `ADBTEST event name=hook-ready`. `adb logcat -d -s Unity:V` is only a
  fallback after that file wraps or is missing. For an iOS observer,
  `Documents/adbtest-events` does too. Older builds may only have that line
  in `Documents/unity_session_logs_43534.txt`.
- Both phones are unlocked. Mic and camera permission dialogs are already
  accepted. The observer stays in the foreground. Airplane mode starts off.
- If the phones are not already in a call, the command joins a fresh call.
  `--call-id` forces leave and join of that id. `--leave-after` leaves both
  players at the end. `--join-only` and `--leave-only` are available without
  a spec `--mode`.
- Python 3.9+ and `adb`. iOS also needs `xcrun devicectl`. See
  `Tools/DeviceStress/README.md`.
- Do not edit product code, the hook, or the spec during the run. Do not
  start a Unity build.
- Android is the only driven phone. Do not toggle iOS radios or send iOS
  to the background.
- `SuspendAudioOnBackground` stays false. The Android player is the one
  built with `STREAM_VIDEO_BACKGROUND_AUDIO`.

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

```sh
python3 -B Tools/DeviceStress/run.py --mode mid \
  --android <serial> --package <package> \
  --ios <devicectl-id> --bundle <bundle> \
  --stimulus <speech-clip>
```

```sh
python3 -B Tools/DeviceStress/run.py --mode full \
  --android <serial> --package <package> \
  --ios <devicectl-id> --bundle <bundle> \
  --stimulus <speech-clip>
```

`--mode long` is the same as `--mode full`. `--ios-udid` is optional. Unity
`Debug.Log` is not in `idevicesyslog` on the test iPhone; the command reads
`Documents/adbtest-events`, and falls back to the Unity session log only if
that events file cannot be read at the start. Each iOS copy uses a
30-second timeout, never below the 5-second `devicectl` minimum, and
retries a CoreDevice error while time remains.
A later copy error is inconclusive, not a track failure. The command
runs P1–P9 and the mode steps, chooses airplane or svc, reuses the media
check, and writes filtered logs under `Builds/AdbTest/logs/`. When it
exits, report from that host log and stop.

Exit 0 passed, including a cap that finished the open settle. Exit 1 failed.
Exit 2 is inconclusive.

## Logs

The command writes under `Builds/AdbTest/logs/`. That directory is git-ignored.
Do not commit the logs.

- `<mode>-<utc>.log` — host log. First line includes `mode=`, `radio=`,
  `cycle=20261216`, the Unity version, the Android application id, and
  `startedUtc`. Full and long write `mode=long`.
- Captures keep `ADBTEST` lines and sanitized media verdicts. Do not save
  raw logs, SDP, tokens, API keys or credentials.

## Two-device media gate

The command calls this check itself at every foreground in-call settle.
Do not run the separate full sequence in the Python tool during a mode.
`--check-only` remains available for a single read-only check.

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
or missing counters is inconclusive. Stop on either.

## Report

When the mode stops, report:

- Mode, radio command, host-log path, and both capture paths.
- Pass, fail, inconclusive, and process-died counts.
- The failing step, its host-log row, and the last Android `local` and
  iOS `remote` lines, when it failed.
- Session strategy (`fast` or `rejoin`) for each radio cut.
- That later modes were not run.
