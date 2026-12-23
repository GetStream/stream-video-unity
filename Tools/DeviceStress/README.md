# Two-phone media recovery check

To inject a local GoAway or drop the SFU socket on a development player, see
[sfu-migration-device-hook.md](sfu-migration-device-hook.md). Those commands are not part of
short, mid, or long.

Use dedicated USB-connected test phones, not personal devices. This run changes network
connectivity, switches cameras, mutes tracks, backgrounds apps and can play sound. Start
with airplane mode **off**. Keep both phones unlocked and disable auto-lock.

1. Build the UI Toolkit example for both phones with **Tools → Stream → ADB Test**.
   Use development builds with `STREAM_VIDEO_ADB_TEST_HOOK`.
2. Install and launch both players. Camera and microphone permission dialogs must
   already be accepted. The runner can join and leave the call.
3. On macOS with Python 3.9+ and `adb` on PATH, run one of:

```sh
# Android actor, iOS observer
python3 -B Tools/DeviceStress/run.py \
  --android <serial> --package <android-package> \
  --ios <device> --bundle <ios-bundle> --stimulus <speech-clip.wav>

# Android actor, second Android observer
python3 -B Tools/DeviceStress/run.py \
  --android <serial> --package <android-package> \
  --observer-android <serial-b> --stimulus <speech-clip.wav>
```

`--call-id <id>` leaves any current call and joins that id, creating it when needed.
`--join-only` does that join and exits. `--leave-only` leaves both players and exits.
`--leave-after` leaves both players after a successful run. Without `--call-id`, a run
keeps an existing joined call and otherwise creates a fresh one.

Place both microphones near the Mac speakers. The optional clip loops during checks at
reduced volume. Without it, silence/DTX with insufficient RTP progress is inconclusive.
Use only non-sensitive test audio. The host copies only the hook's `adbtest-media`
snapshot and `adbtest-action` command, never app logs.

Android uses airplane mode; if Wi-Fi stays connected, the outage is inconclusive.
For an iOS actor in the long media sequence, follow the terminal cues for Home, resume
and network changes. Prefer an isolated Wi-Fi link with cellular data off.
`--ios-network <executable>` can control that link instead: it must accept `off` and
`on` and return promptly. Keep USB and the other phone online. On interruption, verify
radios, foreground and tracks manually. Two Android phones can take those steps over
`adb` on both serials.

To check a single foreground step without sending commands or touching the radios,
add `--check-only --settle-seconds 20` to the command above. For intentional Android
mutes add `--muted audio`, `--muted video`, or both. The observer must publish both
tracks. Mid and long call this read-only mode for each foreground settle.

Short, mid, and long join both players when they are not already in a call, append
`adbtest-cmd` on Android, write `adbtest-action` on iOS when a join or leave is
required, cut the actor radio, apply the spec settle windows, write filtered logs
under `Builds/AdbTest/logs/`, and call the media check above for each foreground
settle. Android and iOS `ADBTEST` lines are read from the hook file `adbtest-events`
(`Android/data/<package>/files/` and iOS `Documents/`). That file still has
`hook-ready` after logcat wraps, and it keeps the 2-second `local` heartbeat if
the live `adb logcat` follow stalls. Android logcat is kept for `Going Offline`
and `Call state changed`. A second Android observer is read from its events file
when present, otherwise from that phone's `adb logcat`. Older iOS builds fall
back to `Documents/unity_session_logs_43534.txt` only if that events file cannot
be read at the start, because that phone's syslog does not carry Unity
`Debug.Log`. A later copy error stays on the current file. Each iOS copy passes
a `devicectl --timeout` of at least 5 seconds while capping wall-clock wait to
the remaining step budget, and retries a CoreDevice error while time remains in
that copy. If `devicectl device copy` hangs or returns a CoreDevice error, the
runner caps the CoreDevice wait when `afcclient` and the device UDID are
available so AFC house arrest still has budget to take over, and keeps using AFC
for later copies. If Android `hook-ready` is missing, the runner launches once,
then force-stops and launches again. Do not write a runner under
`Builds/AdbTest/logs/`. A lost iOS file copy that still fails after those retries
is inconclusive, not a track failure. Rebuild both players after a hook change
so `adbtest-events` exists.

```sh
python3 -B Tools/DeviceStress/run.py --mode short \
  --android <serial> --package <android-package> \
  --ios <device> --bundle <ios-bundle> --stimulus <speech-clip.wav>

python3 -B Tools/DeviceStress/run.py --mode mid \
  --android <serial> --package <android-package> \
  --ios <device> --bundle <ios-bundle> --stimulus <speech-clip.wav>

python3 -B Tools/DeviceStress/run.py --mode full \
  --android <serial> --package <android-package> \
  --ios <device> --bundle <ios-bundle> --stimulus <speech-clip.wav>
```

`--mode long` is the same command as `--mode full`. Short runs P1–P9 and S1–S8
and stops at 12 minutes. Mid runs P1–P9 and M1–M8 and stops at 30 minutes. Full
runs spec long: mid with the long substitutions, then L4 and L5, and stops at
60 minutes. Host logs use `mode=short`, `mode=mid`, or `mode=long`. For an
Android observer, replace `--ios` and `--bundle` with `--observer-android`.

It asks the actor Android to stay awake while USB is connected and restores the
previous setting. Exit `0` is a pass, including a cap that finished its open
settle. Exit `1` is a failure. Exit `2` is inconclusive.

Without `--mode`, the command checks normal join, two camera switches, mic and camera off/on, 3s and
45s outages, a 10s background hold, then ten 45s outages with a second 3s cut immediately
after a **new session reaches Joined**. It repeats with the observer as the affected device
when that observer can be driven, and checks both phones throughout a 15-minute soak.
`--repeats` and `--soak-minutes` allow shorter exploratory runs. The second outage must
register within 5s of the new join.

Every settle requires fresh, matching sessions and two progress intervals on both
devices. A disabled subscription exempts that receiver only; a pause never proves recovery.
Missing evidence cannot pass. Exit `0` means all checks passed, `1` a failure, `2`
an inconclusive run or invalid arguments. Stop and investigate the first non-pass.

Offline checks: `python3 -B -m unittest discover -s Tools/DeviceStress -v`.
