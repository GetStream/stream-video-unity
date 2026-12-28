---
name: stream-stress-test
description: >-
  Run one Android/iOS call-recovery stress mode. Short, mid, and full are
  committed commands: `python3 -B Tools/DeviceStress/run.py --mode short|mid|full`.
  `min` is an alias of short. Use when the user asks to run the stress test,
  stream-stress-test, min, or a short, mid, full, or long device pass.
disable-model-invocation: true
---

# Run one stress-test mode

Drive the actor Android over `adb`. Watch iOS or a second Android. Run exactly
one mode, then stop. The Python runner is the only verdict source.

Do not write a runner. Do not append `adbtest-cmd`. Do not edit product code,
the hook, or the spec. Do not start a Unity build. Do not read
`Tools/DeviceStress/README.md` during the run. Python 3.9+, `adb`, and for iOS
`xcrun devicectl` are required.

## 1. Mode

Pick exactly one mode. If the user gave no tag, ask and do not touch a device.

| Tag | Command | Cap |
| --- | --- | --- |
| `min`, `short` | `--mode short` | 12 minutes |
| `mid` | `--mode mid` | 30 minutes |
| `full`, `long` | `--mode full` | 60 minutes |

`min` is only an alias of the current short mode. The CLI has no `--mode min`.
One mode per session. Do not continue a passing short into mid or full. Do not
start mid to confirm a failure short already showed.

## 2. Flags

Keep the existing command shapes. `--android` and `--package` are required.
An iOS observer needs `--ios` and `--bundle`. An Android observer needs
`--observer-android`. Always pass `--stimulus`. Do not invent gitignored
defaults. Do not guess serials, package, bundle, or stimulus from a previous
run. Do not append `--check-only` or other media-sequence flags.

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

Use `--mode mid` or `--mode full` for those modes. If several Androids are
attached, `--android` is required. If the user did not give serials, package,
bundle, or stimulus path, list attached devices and ask.

## 3. Cheap operator preflight

Confirm with as few commands as needed. If any item is missing, stop and tell
the user. Do not start the command.

- Actor Android is in `adb devices -l`
- Observer is attached
- Both phones are unlocked
- Mic and camera permission dialogs are already accepted
- Observer stays in the foreground
- Airplane mode starts off
- `--stimulus` path exists

Do **not** pull `adbtest-events`. Do **not** grep logcat for `hook-ready`.
Do **not** inspect hook files. The runner launches, relaunches, falls back to
logcat, and stops if the hook is still missing.

Android is the only driven phone. Do not toggle iOS radios.

## 4. Run

Start exactly that command. Keep live stdout out of the conversation by
redirecting it to a gitignored file under `Builds/AdbTest/logs/`. Keep stderr
visible. Redirecting stdout must not hide the process exit code. Wait until
the process exits. Use a timeout longer than the mode cap plus a few minutes
for join and cleanup: short 16 minutes, mid 36, full 66.

Do not set `--log-dir` unless needed to find the log. Default
`Builds/AdbTest/logs/` is already gitignored. Do not commit logs.

If the command dies before a host log exists, report stderr and the exit code.
Argparse errors and `inconclusive: adb not found` happen before a host log.

## 5. Digest

After exit, locate this run's host log: the directory created by this command,
matching the mode prefix (`short-`, `mid-`, or `long-`; full and long write
`mode=long` and prefix `long-`) whose header `startedUtc` is at or after
command start. If that is ambiguous, stop and report the candidate paths. Do
not guess a verdict.

Extract only these fields. Do not ingest the live stdout stream or the full
host log on a pass. Do not treat a missing digest field as a pass.

- Process exit code
- Host-log path and sibling captures `android-adbtest.log`, `ios-adbtest.log`
  (observer capture, including a second Android), `media-verdicts.log`
- First-line `mode=` and `radio=`
- Every `step=... verdict=... strategy=...` row, or at least each radio-cut
  `strategy=fast|rejoin`
- `STOPPED verdict=...` when present
- Final `counts pass=... fail=... inconclusive=... process-died=...`
- `later modes were not run`
- On fail or inconclusive: the failing step, the `detail` / `STOPPED` row, and
  the last Android `local` and observer `remote` flags from that row

The full host log and captures stay on disk.

## 6. Report and stop

Map exit `0` to pass, including a cap that finished the open settle. Exit `1`
is fail. Exit `2` is inconclusive, never a pass. Never continue into another
mode. On pass, do not open the capture logs. On fail or inconclusive, the
digest is enough for the first report; open captures only if the user asks
for diagnosis.
