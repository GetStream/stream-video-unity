#!/usr/bin/env python3
"""Drive two development players through a shared call and verify media recovery."""

import argparse
import contextlib
import io
import json
import math
import os
import re
import secrets
import shutil
import signal
import subprocess
import sys
import tempfile
import threading
import time
from pathlib import Path

from media import Window


class Stop(Exception):
    def __init__(self, reason, verdict="inconclusive"):
        super().__init__(reason)
        self.verdict = verdict


CALL_ID = re.compile(r"[A-Za-z0-9][A-Za-z0-9_-]{0,63}")
CALL_ALPHABET = "abcdefghjkmnpqrstuvwxyz23456789"
IOS_COPY_LOCK = threading.Lock()
IOS_EVENTS_LOG = "adbtest-events"
IOS_SESSION_LOG = "unity_session_logs_43534.txt"
IOS_COPY_TIMEOUT = 30
IOS_COPY_ATTEMPTS = 3
IOS_COPY_BUDGET = IOS_COPY_TIMEOUT + 2
DEVICECTL_TIMEOUT_MIN = 5
IOS_COPY_MIN_REMAINING = 0.5
IOS_COREDEVICE_FALLBACK_TIMEOUT = 10
IOS_AFC_RESERVE = 4.0
IOS_UDID = re.compile(r"^(?:[0-9A-Fa-f]{40}|[0-9A-Fa-f]{8}-[0-9A-Fa-f]{16})$")
IOS_COREDEVICE_ID = re.compile(
    r"^[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}$"
)
_ios_copy_udid = None
_ios_copy_prefer_afc = False


def run(*args):
    # Never echo subprocess output, identifiers or paths, even on failure.
    return subprocess.run(args, check=True, timeout=10, capture_output=True).stdout


def observer_is_android(args):
    return bool(getattr(args, "observer_android", None))


def new_call_id():
    return "s" + "".join(secrets.choice(CALL_ALPHABET) for _ in range(7))


def make_devices(args, directory):
    actor = Device(True, args, directory, serial=args.android, app_id=args.package, name="Android")
    if observer_is_android(args):
        package = getattr(args, "observer_package", None) or args.package
        observer = Device(True, args, directory, serial=args.observer_android, app_id=package,
                          name="Android B")
    else:
        observer = Device(False, args, directory, serial=args.ios, app_id=args.bundle, name="iOS")
    return [actor, observer]
def reset_ios_copy_backend():
    global _ios_copy_udid, _ios_copy_prefer_afc
    _ios_copy_udid = None
    _ios_copy_prefer_afc = False


def configure_ios_copy(device=None, udid=None):
    """Resolve the USB UDID used when CoreDevice file copies hang."""
    global _ios_copy_udid, _ios_copy_prefer_afc
    resolved = _resolve_ios_udid(device, udid)
    if resolved:
        _ios_copy_udid = resolved
    # Keep CoreDevice first. AFC is the fallback after a hang or CoreDevice error.
    _ios_copy_prefer_afc = False
    return _ios_copy_udid


def ensure_ios_copy_configured(device=None, udid=None):
    """Configure AFC fallback if it has not been initialized yet."""
    if _ios_copy_udid is None and (device or udid):
        configure_ios_copy(device, udid)
    return _ios_copy_udid


def _resolve_ios_udid(device, given=None):
    if given and IOS_UDID.fullmatch(str(given)):
        return str(given)
    if device and IOS_UDID.fullmatch(str(device)):
        return str(device)
    if device and IOS_COREDEVICE_ID.fullmatch(str(device)):
        try:
            proc = subprocess.run(
                ["xcrun", "devicectl", "--timeout", "5", "device", "info", "details",
                 "--device", str(device)],
                capture_output=True, text=True, timeout=7,
            )
            match = re.search(r"\budid:\s*([0-9A-Fa-f-]+)", proc.stdout or "", re.I)
            if match and IOS_UDID.fullmatch(match.group(1)):
                return match.group(1)
        except (OSError, subprocess.SubprocessError):
            pass
        try:
            listed = subprocess.run(
                ["idevice_id", "-l"], capture_output=True, text=True, timeout=5,
            )
            ids = [line.strip() for line in (listed.stdout or "").splitlines() if line.strip()]
            if len(ids) == 1 and IOS_UDID.fullmatch(ids[0]):
                return ids[0]
        except (OSError, subprocess.SubprocessError):
            pass
    return None


def _afc_ready():
    return bool(_ios_copy_udid and shutil.which("afcclient"))


def copy_ios_container(device, bundle, source, dest, write=False, timeout=IOS_COPY_TIMEOUT,
                       attempts=IOS_COPY_ATTEMPTS, budget=None):
    """Copy one file to or from the iOS app container. Serialized, timed out, and retried."""
    global _ios_copy_prefer_afc
    last = None
    deadline = None if budget is None else time.monotonic() + max(0.0, float(budget))
    for attempt in range(1, max(1, attempts) + 1):
        attempt_timeout = timeout
        remaining = None
        if deadline is not None:
            remaining = deadline - time.monotonic()
            min_remaining = 0.1 if (_ios_copy_prefer_afc and _afc_ready()) else IOS_COPY_MIN_REMAINING
            if remaining < min_remaining:
                if last is not None:
                    raise last
                raise subprocess.TimeoutExpired(["devicectl"], timeout)
            attempt_timeout = min(timeout, remaining)
        afc_tried = False
        try:
            if _ios_copy_prefer_afc and _afc_ready():
                afc_tried = True
                try:
                    return _copy_ios_container_afc(
                        bundle, source, dest, write, attempt_timeout, deadline=deadline,
                    )
                except (subprocess.TimeoutExpired, subprocess.CalledProcessError) as afc_exc:
                    last = afc_exc
                except OSError as afc_exc:
                    last = subprocess.CalledProcessError(1, ["afcclient"], "", str(afc_exc))
            core_timeout = attempt_timeout
            core_deadline = deadline
            if _afc_ready() and not afc_tried:
                # Cap CoreDevice when AFC fallback is available so a hung CoreDevice
                # copy still leaves budget for AFC to run and take over.
                core_timeout = min(attempt_timeout, IOS_COREDEVICE_FALLBACK_TIMEOUT)
                if deadline is not None and remaining is not None:
                    if remaining > IOS_AFC_RESERVE + IOS_COPY_MIN_REMAINING:
                        core_budget = min(core_timeout, remaining - IOS_AFC_RESERVE)
                        core_deadline = min(deadline, time.monotonic() + core_budget)
                    elif remaining > 2.5:
                        core_budget = max(IOS_COPY_MIN_REMAINING, remaining - 2.0)
                        core_deadline = min(deadline, time.monotonic() + core_budget)
            return _copy_ios_container_once(
                device, bundle, source, dest, write, core_timeout, deadline=core_deadline,
            )
        except (subprocess.TimeoutExpired, subprocess.CalledProcessError) as exc:
            last = exc
            if _afc_ready() and not afc_tried:
                try:
                    result = _copy_ios_container_afc(
                        bundle, source, dest, write, attempt_timeout, deadline=deadline,
                    )
                    _ios_copy_prefer_afc = True
                    return result
                except (subprocess.TimeoutExpired, subprocess.CalledProcessError) as afc_exc:
                    last = afc_exc
                except OSError as afc_exc:
                    last = subprocess.CalledProcessError(1, ["afcclient"], "", str(afc_exc))
            if attempt >= attempts:
                raise last
            pause = min(4.0, 1.5 * attempt)
            if deadline is not None and time.monotonic() + pause >= deadline:
                raise last
            time.sleep(pause)
    raise last


def _copy_ios_container_once(device, bundle, source, dest, write, timeout, deadline=None):
    dest_path = Path(dest)
    if not write:
        dest_path.unlink(missing_ok=True)
        dest_path.parent.mkdir(parents=True, exist_ok=True)
    ctl_timeout = max(DEVICECTL_TIMEOUT_MIN, int(timeout))
    comm_timeout = ctl_timeout + 2
    wait_timeout = 3
    if deadline is not None:
        remaining = deadline - time.monotonic()
        if remaining < IOS_COPY_MIN_REMAINING:
            raise subprocess.TimeoutExpired(["devicectl"], timeout)
        ctl_timeout = max(DEVICECTL_TIMEOUT_MIN, min(ctl_timeout, int(remaining)))
        comm_timeout = min(comm_timeout, remaining)
        wait_timeout = min(wait_timeout, max(1.0, remaining))
    args = [
        "xcrun", "devicectl", "--timeout", str(ctl_timeout),
        "device", "copy", "to" if write else "from",
        "--device", device, "--domain-type", "appDataContainer",
        "--domain-identifier", bundle, "--source", str(source),
        "--destination", str(dest), "--quiet",
    ]
    with IOS_COPY_LOCK:
        proc = subprocess.Popen(
            args, stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True, start_new_session=True,
        )
        try:
            out, err = proc.communicate(timeout=comm_timeout)
        except subprocess.TimeoutExpired:
            os.killpg(proc.pid, signal.SIGKILL)
            proc.wait(timeout=wait_timeout)
            raise
    if proc.returncode != 0:
        raise subprocess.CalledProcessError(proc.returncode, args, out, err)
    return subprocess.CompletedProcess(args, proc.returncode, out, err)


def _copy_ios_container_afc(bundle, source, dest, write, timeout, deadline=None):
    dest_path = Path(dest)
    if not write:
        dest_path.unlink(missing_ok=True)
        dest_path.parent.mkdir(parents=True, exist_ok=True)
    ctl_timeout = max(1, int(timeout))
    comm_timeout = ctl_timeout + 2
    wait_timeout = 3
    if deadline is not None:
        remaining = deadline - time.monotonic()
        if remaining < 0.1:
            raise subprocess.TimeoutExpired(["afcclient"], timeout)
        ctl_timeout = max(1, min(ctl_timeout, int(remaining)))
        comm_timeout = min(comm_timeout, remaining)
        wait_timeout = min(wait_timeout, max(1.0, remaining))
    afc = shutil.which("afcclient")
    if not afc or not _ios_copy_udid:
        raise subprocess.CalledProcessError(1, ["afcclient"], "", "afcclient unavailable")
    if write:
        args = [afc, "-u", _ios_copy_udid, "--container", bundle, "put", str(source), str(dest)]
    else:
        args = [afc, "-u", _ios_copy_udid, "--container", bundle, "get", str(source), str(dest)]
    with IOS_COPY_LOCK:
        proc = subprocess.Popen(
            args, stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True, start_new_session=True,
        )
        try:
            out, err = proc.communicate(timeout=comm_timeout)
        except subprocess.TimeoutExpired:
            os.killpg(proc.pid, signal.SIGKILL)
            proc.wait(timeout=wait_timeout)
            raise
    if proc.returncode != 0:
        raise subprocess.CalledProcessError(proc.returncode, args, out, err)
    if not write and not dest_path.is_file():
        raise subprocess.CalledProcessError(1, args, out, err or "afcclient produced no file")
    return subprocess.CompletedProcess(args, proc.returncode, out, err)


class Device:
    def __init__(self, android, args, directory, serial=None, app_id=None, name=None):
        self.android = android
        self.args = args
        self.directory = Path(directory)
        self.serial = serial or (getattr(args, "android", None) if android else getattr(args, "ios", None))
        self.app_id = app_id or (getattr(args, "package", None) if android else getattr(args, "bundle", None))
        self.name = name or ("Android" if android else "iOS")

    def adb(self, *args):
        return run("adb", "-s", self.serial, *args)

    def copy(self, name, write=False, budget=None):
        path = self.directory / name
        if not write:
            path.unlink(missing_ok=True)
        if budget is None:
            budget = IOS_COPY_BUDGET
        if self.android:
            remote = f"/sdcard/Android/data/{self.app_id}/files/{name}"
            if write:
                self.adb("push", path, remote)
            else:
                self.adb("pull", remote, path)
        else:
            remote = "Documents/" + name
            copy_ios_container(
                self.serial, self.app_id,
                path if write else remote, remote if write else path, write=write,
                budget=budget,
            )
        return path

    def read(self, budget=None):
        if budget is None:
            budget = IOS_COPY_BUDGET
        deadline = time.monotonic() + max(0.0, float(budget))
        for attempt in range(2):
            remaining = deadline - time.monotonic()
            if attempt > 0 and remaining < IOS_COPY_MIN_REMAINING:
                return None
            try:
                return json.loads(
                    self.copy("adbtest-media", budget=remaining).read_text(encoding="utf-8-sig")
                )
            except ValueError:
                # A snapshot can be mid-write. Retry once briefly before dropping the sample.
                if attempt == 0 and deadline - time.monotonic() > 0.1:
                    time.sleep(0.05)
                    continue
                return None
            except (subprocess.SubprocessError, OSError):
                # Never reuse a previous file on a failed copy.
                return None
        return None

    def wait(self, predicate, seconds, reason):
        end = time.monotonic() + seconds
        while time.monotonic() < end:
            sample = self.read(budget=end - time.monotonic())
            if sample and predicate(sample) and time.monotonic() <= end:
                return sample
            time.sleep(0.2)
        raise Stop(f"{self.name}: {reason}")

    def command(self, cmd):
        action = secrets.randbelow(2**31 - 1) + 1
        (self.directory / "adbtest-action").write_text(f"{action} {cmd}\n", encoding="ascii")
        self.copy("adbtest-action", write=True)
        wait = 45 if cmd == "leave" or cmd.startswith("join") else 12
        sample = self.wait(lambda s: s["action"] == action, wait, "no action acknowledgement")
        if sample["failed"]:
            raise Stop(f"{self.name}: {cmd} failed", "fail")

    def launch(self):
        if self.android:
            self.adb("shell", "am", "start", "-a", "android.intent.action.MAIN",
                     "-c", "android.intent.category.LAUNCHER", "-p", self.app_id)
        else:
            run("xcrun", "devicectl", "device", "process", "launch",
                "--device", self.serial, self.app_id)

    def snapshot_ready(self, seconds=20):
        end = time.monotonic() + seconds
        while time.monotonic() < end:
            sample = self.read()
            if sample:
                return sample
            time.sleep(0.4)
        return None

    def network(self, off):
        if self.android:
            self.adb("shell", "cmd", "connectivity", "airplane-mode", "enable" if off else "disable")
        elif self.args.ios_network:
            run(self.args.ios_network, "off" if off else "on")
        else:
            print("Operator: switch iOS network " + ("OFF" if off else "ON") + " now", flush=True)

    def cut(self, before, seconds, immediate=False):
        # Start the hold only after the SDK observed a new outage. Always request restoration.
        try:
            self.network(True)
            dropped = self.wait(lambda s: s["outages"] > before["outages"] and s["state"] == "Offline",
                                5 if immediate else 15, "no fresh offline transition")
            if immediate and not 0 <= dropped["joinedBeforeOutageMs"] <= 5000:
                raise Stop("missed the post-REJOIN overlap window")
            time.sleep(seconds)
            held = self.read()
            if not held or held["state"] != "Offline" or held["outages"] != dropped["outages"]:
                raise Stop("outage not sustained")
        finally:
            self.network(False)

    def overlap(self, before):
        self.cut(before, 45)
        # FAST/MIGRATE retain the session. Do not settle media before the second cut.
        joined = self.wait(lambda s: s["state"] == "Joined" and s["session"] and
                           s["session"] != before["session"], 60, "no REJOIN after long outage")
        self.cut(joined, 3, immediate=True)

    def background(self, before):
        try:
            if self.android:
                self.adb("shell", "input", "keyevent", "KEYCODE_HOME")
            else:
                print("Operator: background iOS now", flush=True)
            self.wait(lambda s: s["paused"] and s["pauses"] > before["pauses"], 15, "pause not observed")
            time.sleep(10)
            held = self.read()
            if not held or not held["paused"]:
                raise Stop("background hold not observed")
        finally:
            if self.android:
                self.adb("shell", "monkey", "-p", self.app_id, "-c", "android.intent.category.LAUNCHER", "1")
            else:
                print("Operator: foreground iOS now", flush=True)


def both_joined(devices):
    pair = [device.read() for device in devices]
    return all(sample and sample.get("state") == "Joined" and sample.get("remote") for sample in pair)


def leave_both(devices):
    for device in devices:
        sample = device.snapshot_ready(8)
        if sample and sample.get("state") not in (None, "Left", "Idle"):
            device.command("leave")
            device.wait(lambda s: s.get("state") in ("Left", "Idle", "Unknown") or not s.get("remote"),
                        20, "leave did not finish")


def ensure_joined(devices, call_id=None, force=False):
    for device in devices:
        if device.snapshot_ready(4) is None:
            device.launch()
        if device.snapshot_ready(20) is None:
            raise Stop(f"{device.name}: hook snapshot missing")
    if not force and not call_id and both_joined(devices):
        return None
    call_id = call_id or new_call_id()
    if not CALL_ID.fullmatch(call_id):
        raise Stop("invalid call id", "fail")
    leave_both(devices)
    for device in devices:
        device.command(f"join {call_id} 1")
        device.wait(lambda s: s.get("state") == "Joined", 45, "join did not finish")
    end = time.monotonic() + 30
    while time.monotonic() < end:
        if both_joined(devices):
            return call_id
        time.sleep(0.4)
    raise Stop("players did not both join the call", "fail")


class Stress:
    def __init__(self, args, directory):
        self.args = args
        self.devices = make_devices(args, directory)
        self.wanted = [[True, True], [True, True]]
        self.pair = None

    def settle(self, step, seconds=60):
        print(f"checking {step}", flush=True)
        window = Window(self.wanted, bool(self.args.stimulus))
        end = time.monotonic() + seconds
        sound = None
        baseline = None
        try:
            while True:
                remaining = end - time.monotonic()
                if remaining < IOS_COPY_MIN_REMAINING:
                    break
                if self.args.stimulus and (sound is None or sound.poll() is not None):
                    if sound and sound.returncode:
                        raise Stop("stimulus playback failed")
                    sound = subprocess.Popen(["afplay", "-v", "0.3", self.args.stimulus],
                                             stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
                started = time.monotonic()
                pair = [device.read(budget=end - time.monotonic()) for device in self.devices]
                now = time.monotonic()
                if all(pair) and now <= end:
                    # Either file may predate the action. Require both to refresh before sampling.
                    if baseline is None:
                        baseline = [s["sequence"] for s in pair]
                    elif all(s["sequence"] > n for s, n in zip(pair, baseline)) and window.observe(pair):
                        self.pair = pair
                        print(f"pass {step}: {window.reason}", flush=True)
                        return
                elif now >= end and baseline is not None:
                    # Deadline elapsed during the final read; keep the real Window verdict/reason.
                    break
                else:
                    window.reset("device snapshot unavailable")
                pause = min(0.5, max(0.0, 0.5 - (now - started)))
                if pause > 0:
                    time.sleep(pause)
            raise Stop(window.reason, window.verdict)
        finally:
            if sound and sound.poll() is None:
                sound.terminate()
                sound.wait()

    def step(self, i, action):
        device = self.devices[i]
        before = self.pair[i]
        print(f"start {device.name} {action}", flush=True)
        if action == "background":
            device.background(before)
        elif action == "overlap":
            device.overlap(before)
        elif action.startswith("outage-"):
            device.cut(before, int(action.split("-")[1]))
        else:
            device.command(action)
            if action != "flip-camera":
                kind, enabled = action.split()
                self.wanted[i][int(kind == "video")] = enabled == "1"
        self.settle(f"{device.name} {action}")

    def execute(self):
        ensure_joined(self.devices, getattr(self.args, "call_id", None),
                      force=bool(getattr(self.args, "call_id", None)))
        for device in self.devices:
            device.command("status")
        self.settle("normal join")
        for i in (0, 1):
            for action in ("flip-camera", "flip-camera", "audio 0", "audio 1", "video 0",
                           "video 1", "outage-3", "outage-45", "background"):
                self.step(i, action)
            for n in range(self.args.repeats):
                print(f"overlap {n + 1}/{self.args.repeats}", flush=True)
                self.step(i, "overlap")
        end = time.monotonic() + 60 * self.args.soak_minutes
        while time.monotonic() < end:
            self.settle("soak")
        if getattr(self.args, "leave_after", False):
            leave_both(self.devices)


def run_media_check(args, muted, seconds):
    """Read both probes until the media window passes. Returns (exit code, verdict text)."""
    probe = argparse.Namespace(**vars(args))
    probe.check_only = True
    probe.muted = list(muted)
    probe.settle_seconds = float(seconds)
    buffer = io.StringIO()
    try:
        with tempfile.TemporaryDirectory() as directory, \
                contextlib.redirect_stdout(buffer), contextlib.redirect_stderr(buffer):
            stress = Stress(probe, directory)
            stress.wanted[0] = [kind not in probe.muted for kind in ("audio", "video")]
            stress.settle("media", probe.settle_seconds)
        return 0, buffer.getvalue()
    except Stop as stop:
        return (1 if stop.verdict == "fail" else 2), buffer.getvalue() + f"\n{stop.verdict}: {stop}\n"
    except (OSError, subprocess.SubprocessError, ValueError, KeyError, TypeError):
        return 2, buffer.getvalue() + "\ninconclusive: device transport, stimulus or sample format error\n"


def validate_pairing(parser, args):
    if not re.fullmatch(r"[A-Za-z0-9_.]+", args.package):
        parser.error("invalid Android package")
    if args.observer_android:
        if args.ios or args.bundle:
            parser.error("use either --ios/--bundle or --observer-android")
        if args.observer_android == args.android:
            parser.error("observer Android serial must differ from --android")
        package = args.observer_package or args.package
        if not re.fullmatch(r"[A-Za-z0-9_.]+", package):
            parser.error("invalid observer Android package")
        args.observer_package = package
        args.ios = None
        args.bundle = None
    else:
        if not args.ios or not args.bundle:
            parser.error("iOS observer requires --ios and --bundle")
        if not re.fullmatch(r"[A-Za-z0-9_.-]+", args.bundle):
            parser.error("invalid iOS bundle ID")
    if args.call_id and not CALL_ID.fullmatch(args.call_id):
        parser.error("invalid call id")
    if args.join_only and args.leave_only:
        parser.error("use only one of --join-only or --leave-only")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--android", required=True, help="USB adb serial of the driven Android player")
    parser.add_argument("--package", required=True, help="Android package")
    parser.add_argument("--ios", help="devicectl device for an iOS observer")
    parser.add_argument("--bundle", help="iOS bundle ID")
    parser.add_argument("--observer-android", help="USB adb serial of a second Android observer")
    parser.add_argument("--observer-package", help="package on the observer Android; default is --package")
    parser.add_argument("--ios-network", help="optional executable controlling the iPhone link; takes off/on")
    parser.add_argument("--stimulus", help="speech clip to loop on nearby Mac speakers during checks")
    parser.add_argument("--check-only", action="store_true", help="read both probes without driving either phone")
    parser.add_argument("--muted", choices=("audio", "video"), action="append", default=[],
                        help="expected Android mute during --check-only; repeat for both")
    parser.add_argument("--settle-seconds", type=float, default=60, help="remaining check-only deadline")
    parser.add_argument("--repeats", type=int, default=10)
    parser.add_argument("--soak-minutes", type=float, default=15)
    parser.add_argument("--mode", choices=("short", "mid", "full", "long"),
                        help="run spec short, mid, or long (full) instead of the media sequence")
    parser.add_argument("--unity", help="editor version recorded in the short-mode host log")
    parser.add_argument("--ios-udid", help="optional idevicesyslog udid; ADBTEST is read from the hook events file")
    parser.add_argument("--log-dir", help="directory for short-mode logs; default Builds/AdbTest/logs")
    parser.add_argument("--ios-log", default=IOS_EVENTS_LOG,
                        help="iOS Documents file with ADBTEST lines; falls back to the Unity session log")
    parser.add_argument("--call-id", help="join this call id, creating it when needed")
    parser.add_argument("--join-only", action="store_true", help="launch, join both players, then exit")
    parser.add_argument("--leave-only", action="store_true", help="leave the current call on both players, then exit")
    parser.add_argument("--leave-after", action="store_true", help="leave both players after a successful run")
    args = parser.parse_args()
    validate_pairing(parser, args)
    if args.ios and not observer_is_android(args):
        configure_ios_copy(args.ios, getattr(args, "ios_udid", None))
    spec_modes = ("short", "mid", "full", "long")
    if args.mode in spec_modes:
        if args.check_only or args.muted or args.ios_network or args.settle_seconds != 60 \
                or args.repeats != 10 or args.soak_minutes != 15 or args.join_only or args.leave_only:
            parser.error("--mode %s only accepts the device ids, --stimulus, --unity, --ios-udid, --log-dir, --ios-log, --call-id and --leave-after"
                         % args.mode)
        if args.ios and not re.fullmatch(r"[A-Za-z0-9_.-]+", args.ios_log):
            parser.error("invalid iOS log name")
        if args.unity and not re.fullmatch(r"[A-Za-z0-9._+-]+", args.unity):
            parser.error("invalid Unity version")
        if args.observer_android and (args.ios_udid or args.ios_network):
            parser.error("iOS log options need an iOS observer")
    if args.repeats < 1 or not math.isfinite(args.soak_minutes) or args.soak_minutes <= 0:
        parser.error("positive repeats and soak duration required")
    if not math.isfinite(args.settle_seconds) or args.settle_seconds <= 0:
        parser.error("positive settle window required")
    if args.mode not in spec_modes and not args.check_only and (args.muted or args.settle_seconds != 60):
        parser.error("--muted and --settle-seconds require --check-only")
    if args.observer_android and args.ios_network:
        parser.error("--ios-network needs an iOS observer")
    if args.mode == "short":
        sys.modules.setdefault("run", sys.modules[__name__])
        from short_mode import execute
        try:
            return execute(args)
        except (OSError, subprocess.SubprocessError, ValueError, KeyError, TypeError):
            print("inconclusive: device transport, stimulus or sample format error", file=sys.stderr)
            return 2
    if args.mode in ("mid", "full", "long"):
        sys.modules.setdefault("run", sys.modules[__name__])
        from short_mode import execute_spec
        try:
            return execute_spec(args)
        except (OSError, subprocess.SubprocessError, ValueError, KeyError, TypeError):
            print("inconclusive: device transport, stimulus or sample format error", file=sys.stderr)
            return 2
    try:
        with tempfile.TemporaryDirectory() as directory:
            stress = Stress(args, directory)
            if args.leave_only:
                leave_both(stress.devices)
            elif args.join_only:
                print(ensure_joined(stress.devices, args.call_id, force=True), flush=True)
            elif args.check_only:
                stress.wanted[0] = [kind not in args.muted for kind in ("audio", "video")]
                stress.settle("media", args.settle_seconds)
            else:
                stress.execute()
    except Stop as stop:
        print(f"{stop.verdict}: {stop}", file=sys.stderr)
        return 1 if stop.verdict == "fail" else 2
    except (OSError, subprocess.SubprocessError, ValueError, KeyError, TypeError):
        print("inconclusive: device transport, stimulus or sample format error", file=sys.stderr)
        return 2
    return 0


if __name__ == "__main__":
    # Register this script as `run` so `short_mode` imports share iOS copy state and lock.
    sys.modules.setdefault("run", sys.modules[__name__])
    sys.exit(main())
