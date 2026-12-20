#!/usr/bin/env python3
"""Spec short, mid, and long from docs/specs/2026-12-16-android-adb-call-recovery-stress.md.

Android is driven with adb. The observer is iOS or a second Android. Unity
Debug.Log on the test iPhone is not in idevicesyslog, so iOS ADBTEST lines come
from the hook events file `Documents/adbtest-events`. Older builds fall back to
the Unity session log. Android ADBTEST lines come from the same hook file under
the app's external files directory, so a wrapped or stalled `adb logcat` follow
cannot hide `hook-ready` or an Offline heartbeat. Logcat is kept for
`Going Offline` and `Call state changed`. A second Android observer is read from
its events file when present, otherwise from its own logcat. The syslog capture
is optional and filtered the same way.

Foreground settles call the media check in run.py. This module does not start
a second copy of the long media sequence.
"""

import datetime
import re
import shutil
import subprocess
import threading
import time
from pathlib import Path

MODE_CAP_S = 12 * 60
MODE_CAPS = {"short": 12 * 60, "mid": 30 * 60, "long": 60 * 60}
CYCLE = "20261216"
LONG_MIX_S = 15 * 60
LONG_MIX_MIN_REMAINING_S = 2 * 60


class StopRun(Exception):
    def __init__(self, verdict, detail):
        super().__init__(detail)
        self.verdict = verdict
        self.detail = detail


def utc_now():
    return datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


def read_unity(root):
    path = Path(root) / "ProjectSettings" / "ProjectVersion.txt"
    try:
        text = path.read_text(encoding="utf-8", errors="replace")
    except OSError:
        return "unknown"
    match = re.search(r"^m_EditorVersion:\s*(\S+)", text, re.M)
    return match.group(1) if match else "unknown"


def find_adb():
    found = shutil.which("adb")
    if found:
        return found
    fallback = Path.home() / "Library/Android/sdk/platform-tools/adb"
    if fallback.is_file():
        return str(fallback)
    return None


def parse_ios_stamp(line):
    match = re.search(r"\[(\d+)/(\d+)/(\d+) (\d+):(\d+):(\d+) (AM|PM)\]", line)
    if not match:
        return None
    month, day, year, hour, minute, second, ap = match.groups()
    hour = int(hour)
    if ap == "PM" and hour != 12:
        hour += 12
    if ap == "AM" and hour == 12:
        hour = 0
    return datetime.datetime(int(year), int(month), int(day), hour, int(minute), int(second))


def fields_of(payload):
    fields = {}
    for tok in payload.split():
        if "=" in tok:
            key, value = tok.split("=", 1)
            fields[key] = value
    return fields


def classify(raw):
    interesting = "ADBTEST" in raw or "Going Offline" in raw or "Call state changed" in raw
    if not interesting:
        return None
    payload = raw[raw.index("ADBTEST"):] if "ADBTEST" in raw else raw
    fields = fields_of(payload)
    if payload.startswith("ADBTEST local"):
        kind = "local"
    elif payload.startswith("ADBTEST remote"):
        kind = "remote"
    elif payload.startswith("ADBTEST event"):
        kind = "event"
    elif "Going Offline" in raw:
        kind = "offline"
    elif "Call state changed" in raw:
        kind = "state"
        match = re.search(r"to: `([^`]+)`", raw)
        if match:
            fields["to"] = match.group(1)
    else:
        kind = "other"
    stored = payload if "ADBTEST" in raw else raw
    return kind, fields, stored.replace("\n", " ")


def flags_ok(remote, want_audio, want_video):
    if remote is None:
        return False
    fields = remote["fields"]
    if fields.get("audio") != str(want_audio) or fields.get("video") != str(want_video):
        return False
    if want_audio == 1 and (fields.get("audioTrack") != "1" or fields.get("audioEnabled") != "1"):
        return False
    if want_video == 1 and (
        fields.get("videoTrack") != "1"
        or fields.get("videoEnabled") != "1"
        or fields.get("videoPausedByServer") != "0"
    ):
        return False
    return True


def fresher(remote, marker):
    if remote is None:
        return False
    if marker is None:
        return True
    return remote.get("seq", 0) > marker.get("seq", 0)


def hard_fail_reason(remote, want_audio, want_video):
    if not remote:
        return None
    fields = remote["fields"]
    if want_audio == 1 and (
        fields.get("audio") == "0" or fields.get("audioTrack") == "0" or fields.get("audioEnabled") == "0"
    ):
        return "audio missing while wanted"
    if want_video == 1 and (
        fields.get("videoTrack") == "0"
        or fields.get("videoEnabled") == "0"
        or fields.get("videoPausedByServer") == "1"
    ):
        return "video missing or server-paused while wanted"
    return None


def pause_samples(items, user, marker):
    samples = []
    for item in items:
        if item["source"] != "ios" or item["kind"] != "remote":
            continue
        if item["fields"].get("user") != user:
            continue
        if not fresher(item, marker):
            continue
        if item["fields"].get("audio") == "0":
            return "audio-dropped"
        if item["fields"].get("audio") == "1" and item["fields"].get("video") == "0":
            samples.append(item)
    for i, left in enumerate(samples):
        for right in samples[i + 1:]:
            a, b = left["stamp"], right["stamp"]
            if a and b and (b - a).total_seconds() >= 2:
                return "ok"
    return "missing"


def media_summary(text):
    kept = []
    for raw in (text or "").splitlines():
        line = " ".join(raw.split())
        lower = line.lower()
        if line and any(token in lower for token in ("pass", "fail", "inconclusive", "checking")):
            kept.append(line[:240])
    return " | ".join(kept)


class LogBuffer:
    def __init__(self, android_file, ios_file):
        self.lock = threading.Lock()
        self.items = []
        self.user = None
        self.seq = 0
        self.android_file = android_file
        self.ios_file = ios_file
        self.proc = None
        self.syslog = None

    def add(self, source, raw, host_t):
        parsed = classify(raw)
        if parsed is None:
            return None
        kind, fields, stored = parsed
        stamp = parse_ios_stamp(raw) if source == "ios" else None
        seq = 0
        with self.lock:
            if source == "ios":
                self.seq += 1
                seq = self.seq
            item = {
                "source": source,
                "t": host_t,
                "stamp": stamp,
                "seq": seq,
                "raw": stored,
                "fields": fields,
                "kind": kind,
            }
            self.items.append(item)
            if source == "android":
                if not self.android_file.closed:
                    self.android_file.write(stored + "\n")
            elif "ADBTEST" in raw:
                if not self.ios_file.closed:
                    self.ios_file.write(stored + "\n")
        return item

    def since(self, t0, source=None, kind=None):
        with self.lock:
            out = []
            for item in self.items:
                if item["t"] < t0:
                    continue
                if source and item["source"] != source:
                    continue
                if kind and item["kind"] != kind:
                    continue
                out.append(item)
            return out

    def latest(self, source, kind, user=None):
        with self.lock:
            for item in reversed(self.items):
                if item["source"] != source or item["kind"] != kind:
                    continue
                if user and item["fields"].get("user") != user:
                    continue
                return item
            return None

    def lock_user(self):
        local = self.latest("android", "local")
        session = local["fields"].get("session") if local else None
        if not session:
            return self.user
        with self.lock:
            for item in reversed(self.items):
                if item["source"] == "ios" and item["kind"] == "remote":
                    if item["fields"].get("session") == session:
                        self.user = item["fields"].get("user")
                        return self.user
        return self.user

    def remote(self):
        if not self.user:
            self.lock_user()
        if not self.user:
            return None
        return self.latest("ios", "remote", user=self.user)

    def local(self):
        return self.latest("android", "local")

    def offline_since(self, t0):
        for item in self.since(t0, "android"):
            if item["kind"] == "offline":
                return True
            if item["kind"] == "state" and item["fields"].get("to") in ("Offline", "Reconnecting"):
                return True
            if item["kind"] == "local" and item["fields"].get("state") in ("Offline", "Reconnecting"):
                return True
        return False

    def command_failed(self, t0):
        for item in self.since(t0, "android", "event"):
            if item["fields"].get("name") == "command-failed":
                return item
        return None

    def event_since(self, t0, name, user=None):
        found = []
        for item in self.since(t0, "ios", "event"):
            if item["fields"].get("name") != name:
                continue
            if user and item["fields"].get("user") != user:
                continue
            found.append(item)
        return found

    def sessions_since(self, t0):
        ids = []
        for item in self.since(t0):
            sid = item["fields"].get("session")
            if not sid:
                continue
            take = False
            if item["kind"] == "local" and item["source"] == "android":
                take = True
            elif item["source"] == "ios" and item["fields"].get("user") == self.user:
                if item["kind"] in ("remote", "event"):
                    take = True
            if take and sid not in ids:
                ids.append(sid)
        return ids

    def snapshot(self):
        with self.lock:
            return list(self.items)


class ShortRun:
    def __init__(self, args, directory, unity, now=None, sleep=None, adb=None, copy_ios=None,
                 media=None, follow_logcat=True, seed_android=None, poll_interval=2.0, echo=True,
                 mode="short"):
        self.args = args
        self.directory = Path(directory)
        self.unity = unity
        self.mode = "long" if mode in ("full", "long") else mode
        if self.mode not in MODE_CAPS:
            raise ValueError("unknown spec mode")
        self.mode_cap_s = MODE_CAPS[self.mode]
        self.long_cut_strategies = []
        self.now = now or time.time
        self.sleep = sleep or time.sleep
        self.adb_fn = adb
        self.copy_ios_fn = copy_ios
        self.media_fn = media
        self.follow_logcat = follow_logcat
        self.seed_android = seed_android or (lambda: None)
        self.poll_interval = poll_interval
        self.echo = echo
        self.android = args.android
        self.package = args.package
        self.observer_android = getattr(args, "observer_android", None)
        self.observer_package = getattr(args, "observer_package", None) or args.package
        self.command_file = "/storage/emulated/0/Android/data/%s/files/adbtest-cmd" % args.package
        self.observer_command_file = (
            "/storage/emulated/0/Android/data/%s/files/adbtest-cmd" % self.observer_package
            if self.observer_android else None
        )
        self.adb_bin = None if adb else find_adb()
        self.directory.mkdir(parents=True, exist_ok=True)
        stamp = datetime.datetime.now(datetime.timezone.utc).strftime("%Y%m%dT%H%M%SZ")
        self.host_path = self.directory / (self.mode + "-" + stamp + ".log")
        self.android_path = self.directory / "android-adbtest.log"
        self.ios_path = self.directory / "ios-adbtest.log"
        self.syslog_path = self.directory / "ios-syslog.log"
        self.media_path = self.directory / "media-verdicts.log"
        self.host_f = open(self.host_path, "a", buffering=1)
        self.android_f = open(self.android_path, "a", buffering=1)
        self.ios_f = open(self.ios_path, "a", buffering=1)
        self.syslog_f = open(self.syslog_path, "a", buffering=1)
        self.media_f = open(self.media_path, "a", buffering=1)
        self.logs = LogBuffer(self.android_f, self.ios_f)
        self.counts = {"pass": 0, "fail": 0, "inconclusive": 0, "process-died": 0}
        self.header_written = False
        self.preamble = []
        self.started = utc_now()
        self.radio = "pending"
        self.clock = None
        self.stay = None
        self.command_n = 0
        self.ios_seen = 0
        self.ios_poll_at = 0
        self.copy_failures = 0
        self._cleaned = False
        self.android_seen = 0
        self.android_text = ""
        self.android_events_ok = False
        self.android_events_path = (
            "/storage/emulated/0/Android/data/%s/files/adbtest-events" % args.package
        )
        self.ios_log_name = getattr(args, "ios_log", None) or "adbtest-events"
        self.ios_log_fallback_done = self.ios_log_name != "adbtest-events"
        self.ios_events_copied = False
        self.copy_lock = threading.Lock()
        self.syslog_lock = threading.Lock()
        self.reader_threads = []
        self.file_head = ""
        self.ios_text = ""

    def log(self, msg):
        line = utc_now() + " " + msg
        if self.echo:
            print(line, flush=True)
        if not self.header_written:
            self.preamble.append(line)
            return
        self.host_f.write(line + "\n")

    def emit_header(self):
        if self.header_written:
            return
        self.header_written = True
        self.host_f.write(
            "mode=%s radio=%s cycle=%s unity=%s package=%s startedUtc=%s\n"
            % (self.mode, self.radio, CYCLE, self.unity, self.package, self.started)
        )
        for line in self.preamble:
            self.host_f.write(line + "\n")
        self.preamble.clear()

    def adb(self, *args, timeout=25):
        return self.adb_on(self.android, *args, timeout=timeout)

    def adb_on(self, serial, *args, timeout=25):
        if self.adb_fn and serial == self.android:
            return self.adb_fn(*args, timeout=timeout)
        if not self.adb_bin:
            raise StopRun("inconclusive", "adb not found")
        try:
            return subprocess.run(
                [self.adb_bin, "-s", serial, *args],
                capture_output=True, text=True, timeout=timeout,
            )
        except subprocess.TimeoutExpired:
            raise StopRun("inconclusive", "adb timed out")

    def adb_shell(self, cmd, timeout=25):
        return self.adb("shell", cmd, timeout=timeout)

    def adbtest(self, *parts):
        if any(not re.fullmatch(r"[A-Za-z0-9_-]+", part) for part in parts):
            raise StopRun("fail", "refusing unsafe command")
        self.command_n += 1
        token = "%d-%d" % (int(self.now()), self.command_n)
        payload = " ".join((token, *parts))
        # Append one complete line. Never truncate the command file during a run.
        script = "printf '%%s\\n' '%s' >> %s" % (payload, self.command_file)
        result = self.adb_shell(script)
        err = (result.stderr or "").strip().replace("\n", " ")[:180]
        self.log("cmd %s rc=%s %s" % (payload, result.returncode, err))
        if result.returncode != 0:
            raise StopRun("fail", "adb-shell-write-failed")
        return token

    def radio_set(self, off):
        if self.radio in ("airplane", "pending"):
            arg = "enable" if off else "disable"
            result = self.adb_shell("cmd connectivity airplane-mode %s" % arg)
            text = ((result.stdout or "") + " " + (result.stderr or "")).strip().replace("\n", " ")[:180]
            self.log("radio airplane %s rc=%s %s" % (arg, result.returncode, text))
            return result.returncode == 0
        action = "disable" if off else "enable"
        wifi = self.adb_shell("svc wifi %s" % action)
        data = self.adb_shell("svc data %s" % action)
        self.log(
            "radio svc %s wifi=%s data=%s" % (action, wifi.returncode, data.returncode)
        )
        return wifi.returncode == 0 and data.returncode == 0

    def radio_on(self):
        if self.radio == "pending":
            self.adb_shell("cmd connectivity airplane-mode disable")
            self.adb_shell("svc wifi enable")
            self.adb_shell("svc data enable")
            return
        self.radio_set(False)

    def current_session(self):
        local = self.logs.local()
        if local:
            return local["fields"].get("session", "")
        return ""

    def copy_detail(self, text):
        detail = ((text or "").strip().replace("\n", " "))
        return "file=%s dest=ios-poll.txt %s" % (self.ios_log_name, detail[:140])

    def android_hook_line(self):
        events = self.read_android_events()
        if events:
            self.ingest_android_events(events)
            for line in events.splitlines():
                if "ADBTEST event name=hook-ready" in line or "ADBTEST local " in line:
                    return line
        prior = self.adb("logcat", "-d", "-v", "time", "-s", "Unity:V", timeout=20)
        for line in (prior.stdout or "").splitlines():
            if "ADBTEST event name=hook-ready" in line or "ADBTEST local " in line:
                return line
        return ""

    def read_android_events(self):
        try:
            result = self.adb("shell", "cat %s" % self.android_events_path, timeout=10)
        except StopRun:
            raise
        except (subprocess.TimeoutExpired, OSError):
            return None
        if result.returncode != 0:
            return None
        return result.stdout or ""

    def ingest_android_events(self, data):
        end = data.rfind("\n") + 1
        complete = data[:end]
        if self.android_text:
            if complete == self.android_text or (self.android_text.startswith(complete) and complete):
                self.android_events_ok = True
                return True
            if not complete.startswith(self.android_text):
                self.log("android events file truncated; reading from the start")
                self.android_seen = 0
                self.android_text = ""
                self.android_events_ok = False
        if end <= self.android_seen:
            return True
        chunk = data[self.android_seen:end]
        self.android_seen = end
        self.android_text = complete
        self.android_events_ok = True
        host_t = self.now()
        for line in chunk.splitlines():
            self.logs.add("android", line, host_t)
        return True

    def poll_android(self):
        if not self.follow_logcat:
            self.seed_android()
            return True
        data = self.read_android_events()
        if data is None:
            self.android_events_ok = False
            return False
        return self.ingest_android_events(data)

    def poll_ios(self, force=False, budget=None):
        now = self.now()
        interval = self.poll_interval
        if self.copy_failures:
            interval = max(interval, min(8.0, 2.0 * self.copy_failures))
        if not force and now - self.ios_poll_at < interval:
            return True
        # Skip only when almost no budget remains; shorter waits (such as the 5s
        # post-gate grace loop) still pass `--timeout 5` to devicectl while
        # capping wall-clock time to `budget`.
        if budget is not None and budget < 0.5:
            return True
        if not self.copy_lock.acquire(blocking=False):
            return False
        self.ios_poll_at = now
        dest = self.directory / "ios-poll.txt"
        try:
            try:
                result = self.copy_session_log(dest, budget=budget)
            except subprocess.TimeoutExpired:
                from run import DEVICECTL_TIMEOUT_MIN
                if budget is not None and budget < DEVICECTL_TIMEOUT_MIN:
                    return False
                self.copy_failures += 1
                self.log("ios-copy-timeout " + self.copy_detail(""))
                self.sleep(1)
                return False
            except subprocess.CalledProcessError as exc:
                self.copy_failures += 1
                self.log("ios-copy-failed " + self.copy_detail(exc.stderr or exc.stdout or ""))
                self.sleep(1)
                return False
            if result.returncode != 0:
                self.copy_failures += 1
                self.log("ios-copy-failed " + self.copy_detail(result.stderr or result.stdout or ""))
                self.sleep(1)
                return False
            try:
                data = dest.read_text(encoding="utf-8", errors="replace")
            except OSError:
                self.log("ios-read-failed")
                return False
            self.copy_failures = 0
            end = data.rfind("\n") + 1
            complete = data[:end]
            if self.ios_text:
                if complete == self.ios_text or (self.ios_text.startswith(complete) and complete):
                    # Same snapshot, or a shorter prefix of what was already
                    # ingested. A truncated copy must not replay old lines as fresh.
                    return True
                if not complete.startswith(self.ios_text):
                    self.log("ios events file truncated; reading from the start")
                    self.ios_seen = 0
                    self.file_head = ""
                    self.ios_text = ""
            if end <= self.ios_seen:
                return True
            if not self.file_head:
                self.file_head = data[:80]
            chunk = data[self.ios_seen:end]
            self.ios_seen = end
            self.ios_text = complete
            host_t = self.now()
            for line in chunk.splitlines():
                self.logs.add("ios", line, host_t)
            return True
        finally:
            try:
                dest.unlink()
            except OSError:
                pass
            self.copy_lock.release()

    def copy_ios_file(self, name, dest, budget=None):
        from run import IOS_COPY_BUDGET, copy_ios_container
        if budget is None:
            budget = IOS_COPY_BUDGET
        else:
            budget = min(float(budget), IOS_COPY_BUDGET)
        return copy_ios_container(
            self.args.ios, self.args.bundle, "Documents/" + name, dest,
            budget=budget,
        )

    def copy_session_log(self, dest, budget=None):
        if self.observer_android:
            events_path = (
                "/storage/emulated/0/Android/data/%s/files/adbtest-events" % self.observer_package
            )
            result = self.adb_on(
                self.observer_android, "shell", "cat %s" % events_path, timeout=10
            )
            data = result.stdout or ""
            if result.returncode == 0 and "ADBTEST" in data:
                dest.write_text(data, encoding="utf-8")
                return result
            result = self.adb_on(
                self.observer_android, "logcat", "-d", "-v", "time", "-s", "Unity:V", timeout=20
            )
            dest.write_text(result.stdout or "", encoding="utf-8")
            return result
        if self.copy_ios_fn:
            return self.copy_ios_fn(dest)
        from run import IOS_SESSION_LOG
        try:
            result = self.copy_ios_file(self.ios_log_name, dest, budget=budget)
        except subprocess.CalledProcessError:
            # Fall back only before the events file has been copied once. An
            # empty successful read still counts, so a later copy error must
            # not replay the Unity session log as fresh ADBTEST lines.
            if (
                self.ios_events_copied
                or self.ios_log_fallback_done
                or self.ios_log_name == IOS_SESSION_LOG
            ):
                raise
            self.ios_log_fallback_done = True
            result = self.copy_ios_file(IOS_SESSION_LOG, dest, budget=budget)
            self.ios_log_name = IOS_SESSION_LOG
            self.ios_seen = 0
            self.file_head = ""
            self.ios_text = ""
            self.log("ios-log-fallback session log")
            return result
        if self.ios_log_name != IOS_SESSION_LOG:
            self.ios_events_copied = True
        return result

    def wait_until(self, pred, timeout, poll=0.4):
        end = self.now() + timeout
        while self.now() < end:
            self.poll_android()
            if pred():
                return True
            self.poll_ios(budget=end - self.now())
            if pred():
                return True
            self.sleep(poll)
        self.poll_android()
        self.poll_ios(budget=5)
        return bool(pred())

    def hold(self, seconds):
        end = self.now() + seconds
        while self.now() < end:
            self.poll_android()
            self.poll_ios(budget=end - self.now())
            self.sleep(0.4)

    def mark_remote(self):
        from run import IOS_COPY_BUDGET
        self.poll_ios(force=True, budget=IOS_COPY_BUDGET)
        return self.logs.remote()

    def wait_fresh_remote(self, marker, timeout=8):
        end = self.now() + timeout
        while self.now() < end:
            self.poll_ios(force=True, budget=end - self.now())
            remote = self.logs.remote()
            if fresher(remote, marker):
                return remote
            self.sleep(0.4)
        if not self.copy_failures:
            self.poll_ios(force=True, budget=5)
        remote = self.logs.remote()
        return remote if fresher(remote, marker) else None

    def fail_or_copy_down(self, step, session_before, detail):
        if self.copy_failures:
            self.inconclusive(step, session_before, "ios copy stayed down")
        self.fail(step, session_before, detail)

    def fail_if_command_failed(self, step, session_before, t0):
        self.poll_android()
        failed = self.logs.command_failed(t0)
        if failed:
            self.fail(step, session_before, failed["raw"])
        return failed

    def finish_gate(self, step, session_before, rc, want_audio, want_video):
        from run import IOS_COPY_BUDGET
        self.poll_android()
        self.poll_ios(force=True, budget=IOS_COPY_BUDGET)
        if rc == 0:
            return
        if rc == 1:
            reason = hard_fail_reason(self.logs.remote(), want_audio, want_video)
            self.fail(step, session_before, reason or "media gate failed")
        if self.copy_failures:
            self.inconclusive(step, session_before, "ios copy stayed down")
        reason = hard_fail_reason(self.logs.remote(), want_audio, want_video)
        if reason:
            self.fail(step, session_before, reason)
        self.inconclusive(step, session_before, "media gate inconclusive rc=%s" % rc)

    def verdict_row(self, step, verdict, session_before, strategy, detail=""):
        self.counts[verdict] = self.counts.get(verdict, 0) + 1
        local = self.logs.local()
        remote = self.logs.remote()
        local_session = local["fields"].get("session", "") if local else ""
        remote_session = remote["fields"].get("session", "") if remote else ""
        if local_session and (self.copy_failures or (remote_session and remote_session != local_session)):
            session_after = local_session
        elif remote_session:
            session_after = remote_session
        else:
            session_after = local_session
        android = local["raw"] if local else ""
        ios = remote["raw"] if remote else ""
        self.log(
            "utc=%s step=%s verdict=%s sessionBefore=%s sessionAfter=%s strategy=%s android=%s ios=%s"
            % (utc_now(), step, verdict, session_before, session_after, strategy, android, ios)
        )
        if detail:
            self.log("detail step=%s %s" % (step, detail))

    def fail(self, step, session_before, detail):
        self.verdict_row(step, "fail", session_before, "na", detail)
        raise StopRun("fail", "%s %s" % (step, detail))

    def inconclusive(self, step, session_before, detail):
        self.radio_on()
        self.verdict_row(step, "inconclusive", session_before, "na", detail)
        raise StopRun("inconclusive", "%s %s" % (step, detail))

    def cap_hit(self):
        return self.clock is not None and (self.now() - self.clock) >= self.mode_cap_s

    def ensure_time(self, step):
        if self.cap_hit():
            self.log("mode-cap stop before %s" % step)
            raise StopRun("cap", "mode cap reached before %s" % step)

    def gate(self, step, want_audio, want_video, seconds):
        seconds = max(1.0, float(seconds))
        self.log("media-start step=%s seconds=%.1f want=%d,%d" % (step, seconds, want_audio, want_video))
        try:
            if self.media_fn:
                rc = self.media_fn(step, want_audio, want_video, seconds)
                summary = "injected"
            else:
                from run import run_media_check
                muted = []
                if want_audio == 0:
                    muted.append("audio")
                if want_video == 0:
                    muted.append("video")
                rc, text = run_media_check(self.args, muted, seconds)
                summary = media_summary(text) or "no verdict text"
        except subprocess.TimeoutExpired:
            rc = 2
            summary = "inconclusive timeout"
        line = "media-verdict step=%s rc=%s %s" % (step, rc, summary)
        self.log(line)
        self.media_f.write(utc_now() + " " + line + "\n")
        return rc

    def settle(self, step, want_audio, want_video, kind, t0, session_before, marker):
        end_safety = self.now() + 120
        joined_same_at = None
        media_rc = None
        pending_deadline = None

        def settle_window():
            nonlocal joined_same_at
            local = self.logs.local()
            left = self.logs.event_since(t0, "participant-left", self.logs.user)
            joined = self.logs.event_since(t0, "participant-joined", self.logs.user)
            session_now = local["fields"].get("session", "") if local else ""
            changed = bool(session_now and session_before and session_now != session_before) or bool(left)
            if kind == "track":
                return t0 + 10, local, changed
            if changed:
                if joined:
                    return joined[0]["t"] + 45, local, changed
                if (
                    local
                    and local["fields"].get("state") == "Joined"
                    and session_now
                    and session_now != session_before
                ):
                    # Android already rejoined. Start the window even if the
                    # iOS events copy is down so the media gate still runs.
                    return local["t"] + 45, local, changed
                return None, local, changed
            if (
                local
                and local["fields"].get("state") == "Joined"
                and local["fields"].get("paused", "0") == "0"
                and local["t"] >= t0
            ):
                if joined_same_at is None:
                    joined_same_at = local["t"]
            if joined_same_at is None:
                return None, local, changed
            extra = 20 if kind == "background" else 15
            return joined_same_at + extra, local, changed

        while self.now() < end_safety:
            # Compute the settle window from Android state before another iOS
            # events copy. A hung copy must not eat the remaining gate time.
            self.poll_android()
            failed = self.logs.command_failed(t0)
            if failed and not (failed["fields"].get("error") == "not-joined" and "cold" in step):
                self.fail(step, session_before, "command-failed " + failed["raw"])
            deadline = pending_deadline
            local = self.logs.local()
            remote = self.logs.remote()
            changed = False
            if deadline is None:
                deadline, local, changed = settle_window()
                pending_deadline = deadline
            else:
                _, local, changed = settle_window()
            now = self.now()
            if deadline is None or media_rc is not None:
                self.poll_ios(budget=end_safety - self.now())
                settled, local, changed = settle_window()
                if pending_deadline is None:
                    deadline = pending_deadline = settled
                remote = self.logs.remote()
                now = self.now()
            if deadline is not None and media_rc is None:
                remaining = deadline - self.now()
                if remaining < 1:
                    media_rc = 2
                    self.log("media-verdict step=%s rc=2 window already closed" % step)
                else:
                    media_rc = self.gate(step, want_audio, want_video, remaining)
                self.finish_gate(step, session_before, media_rc, want_audio, want_video)
                now = self.now()
                local = self.logs.local()
                remote = self.logs.remote()
            match = flags_ok(remote, want_audio, want_video) and fresher(remote, marker)
            if deadline and now > deadline and media_rc == 0 and not match:
                grace = self.now() + 5
                while self.now() < grace:
                    self.poll_android()
                    self.poll_ios(budget=grace - self.now())
                    remote = self.logs.remote()
                    local = self.logs.local()
                    match = flags_ok(remote, want_audio, want_video) and fresher(remote, marker)
                    if match:
                        break
                    self.sleep(0.4)
                now = self.now()
            if match and (kind == "track" or (local and local["fields"].get("state") == "Joined")):
                if kind == "background" and local and local["fields"].get("paused") != "0":
                    pass
                else:
                    if changed:
                        strategy = "rejoin"
                    elif kind == "radio":
                        strategy = "fast"
                    else:
                        strategy = "na"
                    self.verdict_row(step, "pass", session_before, strategy)
                    return strategy
            if deadline and now > deadline and self.copy_failures == 0:
                why = "deadline"
                if remote:
                    why += " last=" + remote["raw"]
                else:
                    why += " no-ios-remote"
                if local:
                    why += " localState=" + local["fields"].get("state", "")
                self.fail(step, session_before, why)
            if deadline and now > deadline + 40:
                if self.copy_failures:
                    self.inconclusive(step, session_before, "ios copy stayed down")
                why = "deadline"
                if remote:
                    why += " last=" + remote["raw"]
                else:
                    why += " no-ios-remote"
                if local:
                    why += " localState=" + local["fields"].get("state", "")
                self.fail(step, session_before, why)
            self.sleep(0.3)
        if self.copy_failures:
            self.inconclusive(step, session_before, "ios copy stayed down")
        self.fail(step, session_before, "safety-timeout")

    def radio_cut(self, seconds, paused=False):
        t0 = self.now()
        if not self.radio_set(True):
            self.radio_set(False)
            return "inconclusive"
        if paused:
            self.hold(seconds)
            self.radio_set(False)
            return "ok"
        if not self.wait_until(lambda: self.logs.offline_since(t0), 15):
            self.radio_set(False)
            return "inconclusive"
        self.hold(seconds)
        self.radio_set(False)
        return "ok"

    def launcher_component(self):
        result = self.adb_shell(
            "cmd package resolve-activity --brief -a android.intent.action.MAIN "
            "-c android.intent.category.LAUNCHER %s" % self.package
        )
        for line in reversed((result.stdout or "").splitlines()):
            line = line.strip()
            if re.fullmatch(r"[A-Za-z0-9_.]+/[A-Za-z0-9_.$]+", line):
                return line
        return ""

    def pid_alive(self):
        result = self.adb_shell("pidof %s" % self.package)
        return bool((result.stdout or "").strip())

    def foreground(self):
        self.adb_shell("input keyevent KEYCODE_WAKEUP")
        result = self.adb_shell(
            "am start -a android.intent.action.MAIN -c android.intent.category.LAUNCHER -p %s" % self.package
        )
        text = ((result.stdout or "") + " " + (result.stderr or "")).strip().replace("\n", " ")[:220]
        self.log("foreground rc=%s %s" % (result.returncode, text))
        if result.returncode == 0 and "unable to resolve" not in text:
            return
        comp = self.launcher_component()
        if not comp:
            raise StopRun("fail", "launcher activity did not resolve")
        result2 = self.adb_shell("am start -n %s" % comp)
        text2 = ((result2.stdout or "") + (result2.stderr or "")).strip().replace("\n", " ")[:220]
        self.log("foreground-component rc=%s %s" % (result2.returncode, text2))

    def home(self):
        result = self.adb_shell("input keyevent KEYCODE_HOME")
        self.log("home rc=%s" % result.returncode)

    def recover_if_dead(self, step, session_before):
        t0 = self.now()

        def got_local():
            return any(True for _ in self.logs.since(t0, "android", "local"))

        if self.wait_until(got_local, 12):
            return False
        if self.pid_alive():
            self.log("pid alive after foreground with no local line; retry step=%s" % step)
            self.foreground()
            if self.wait_until(got_local, 12):
                return False
        self.log("process-died step=%s" % step)
        self.verdict_row(step, "process-died", session_before, "na", "no local line after foreground")
        self.foreground()
        t1 = self.now()

        def ready():
            for item in self.logs.since(t1, "android", "event"):
                if item["fields"].get("name") == "hook-ready":
                    return True
            return False

        if not self.wait_until(ready, 45):
            raise StopRun("fail", "%s no hook-ready after relaunch" % step)
        t_join = self.now()
        self.adbtest("join")
        end = self.now() + 25

        def joined():
            local = self.logs.local()
            return local and local["t"] >= t_join and local["fields"].get("state") == "Joined"

        failed = None
        while self.now() < end:
            self.poll_android()
            self.poll_ios(budget=end - self.now())
            failed = self.logs.command_failed(t_join)
            if joined():
                failed = None
                break
            if failed and "not-joined" in failed["raw"]:
                break
            self.sleep(0.4)
        failed = self.logs.command_failed(t_join)
        if not joined():
            if failed and "not-joined" in failed["raw"]:
                self.log("retry join after cold-start not-joined")
                t_join = self.now()
                self.adbtest("join")
                if not self.wait_until(joined, 30):
                    raise StopRun("fail", "%s rejoin after process death failed" % step)
            else:
                raise StopRun("fail", "%s rejoin after process death failed" % step)
        t_tracks = self.now()
        marker = self.mark_remote()
        self.adbtest("audio", "1")
        self.adbtest("video", "1")
        self.settle(step + "-recover", 1, 1, "track", t_tracks, self.current_session(), marker)
        return True

    def run_p5(self):
        self.ensure_time("P5")
        session_before = self.current_session()
        self.home()
        t_home = self.now()

        def paused():
            for item in self.logs.since(t_home, "android", "event"):
                if item["fields"].get("name") == "pause" and item["fields"].get("value") == "1":
                    return True
            return False

        if not self.wait_until(paused, 10):
            self.foreground()
            self.fail("P5", session_before, "no pause value=1")
        marker = self.mark_remote()
        self.sleep(5)
        self.poll_android()
        self.poll_ios()

        def paused_sample():
            remote = self.logs.remote()
            return (
                remote
                and fresher(remote, marker)
                and remote["fields"].get("audio") == "1"
                and remote["fields"].get("video") == "0"
            )

        saw = paused_sample()
        bad_audio = False
        remote = self.logs.remote()
        if remote and fresher(remote, marker) and remote["fields"].get("audio") == "0":
            bad_audio = True
        self.foreground()
        t_fg = self.now()
        if self.recover_if_dead("P5", session_before):
            return
        if bad_audio:
            self.fail("P5", session_before, "audio=0 while paused with audio wanted")
        if not saw:
            self.wait_until(lambda: False, 1)
            saw = paused_sample()
        if not saw:
            self.fail_or_copy_down("P5", session_before, "no ios audio=1 video=0 during pause")
        self.settle("P5", 1, 1, "background", t_fg, session_before, marker)

    def run_track_pair(self, step, which):
        self.ensure_time(step)
        session_before = self.current_session()
        marker = self.mark_remote()
        t0 = self.now()
        self.adbtest(which, "0")
        if which == "audio":
            self.settle(step + "off", 0, 1, "track", t0, session_before, marker)
        else:
            self.settle(step + "off", 1, 0, "track", t0, session_before, marker)
        marker = self.mark_remote()
        t1 = self.now()
        self.adbtest(which, "1")
        self.settle(step, 1, 1, "track", t1, session_before, marker)

    def run_p8(self):
        self.ensure_time("P8")
        session_before = self.current_session()
        t0 = self.now()
        self.adbtest("leave")
        if not self.wait_until(lambda: len(self.logs.event_since(t0, "participant-left", self.logs.user)) > 0, 30):
            self.fail_if_command_failed("P8", session_before, t0)
            self.fail_or_copy_down("P8", session_before, "no participant-left")
        self.fail_if_command_failed("P8", session_before, t0)
        marker = self.mark_remote()
        t1 = self.now()
        self.adbtest("join")
        self.settle("P8", 1, 1, "radio", t1, session_before, marker)

    def run_p8b(self):
        self.ensure_time("P8b")
        session_before = self.current_session()
        marker = self.mark_remote()
        t0 = self.now()
        self.adbtest("join")
        self.settle("P8b", 1, 1, "radio", t0, session_before, marker)

    def run_p9(self):
        self.ensure_time("P9")
        session_before = self.current_session()
        marker = self.mark_remote()
        t0 = self.now()
        self.adbtest("flip-camera")

        def accepted():
            for item in self.logs.since(t0, "android", "event"):
                if item["fields"].get("name") == "command" and item["fields"].get("cmd") == "flip-camera":
                    return True
            return False

        if not self.wait_until(accepted, 8):
            self.fail("P9", session_before, "flip command not accepted")
        self.fail_if_command_failed("P9", session_before, t0)
        rc = self.gate("P9", 1, 1, 10)
        self.finish_gate("P9", session_before, rc, 1, 1)
        self.hold(10)
        self.fail_if_command_failed("P9", session_before, t0)
        remote = self.wait_fresh_remote(marker)
        if not flags_ok(remote, 1, 1):
            self.fail_or_copy_down(
                "P9", session_before, "tracks not 1 after 10s " + (remote["raw"] if remote else "no-remote")
            )
        self.verdict_row("P9", "pass", session_before, "na")

    def run_s1(self):
        self.ensure_time("S1")
        session_before = self.current_session()
        result = self.radio_cut(3)
        t_on = self.now()
        if result != "ok":
            self.inconclusive("S1", session_before, "radio never dropped")
        marker = self.mark_remote()
        self.settle("S1", 1, 1, "radio", t_on, session_before, marker)

    def run_s2(self):
        self.ensure_time("S2")
        session_before = self.current_session()
        t_off = self.now()
        if not self.radio_set(True):
            self.inconclusive("S2", session_before, "radio command failed")
        if not self.wait_until(lambda: self.logs.offline_since(t_off), 15):
            self.inconclusive("S2", session_before, "radio never dropped")
        offline_at = self.now()
        self.adbtest("audio", "0")
        self.adbtest("video", "0")
        while self.now() < offline_at + 3:
            self.poll_android()
            self.poll_ios(budget=offline_at + 3 - self.now())
            self.sleep(0.4)
        self.radio_set(False)
        t_on = self.now()
        marker = self.mark_remote()
        self.settle("S2mute", 0, 0, "radio", t_on, session_before, marker)
        marker = self.mark_remote()
        t1 = self.now()
        self.adbtest("audio", "1")
        self.adbtest("video", "1")
        self.settle("S2", 1, 1, "track", t1, self.current_session(), marker)

    def run_s3(self):
        self.ensure_time("S3")
        session_before = self.current_session()
        marker = self.mark_remote()
        t0 = self.now()
        self.adbtest("audio", "0")
        self.adbtest("video", "0")
        self.settle("S3pre", 0, 0, "track", t0, session_before, marker)
        t_off = self.now()
        if not self.radio_set(True):
            self.inconclusive("S3", session_before, "radio command failed")
        if not self.wait_until(lambda: self.logs.offline_since(t_off), 15):
            self.inconclusive("S3", session_before, "radio never dropped")
        offline_at = self.now()
        self.adbtest("audio", "1")
        self.adbtest("video", "1")
        while self.now() < offline_at + 3:
            self.poll_android()
            self.poll_ios(budget=offline_at + 3 - self.now())
            self.sleep(0.4)
        self.radio_set(False)
        t_on = self.now()
        marker = self.mark_remote()
        self.settle("S3", 1, 1, "radio", t_on, session_before, marker)

    def run_s4(self):
        self.ensure_time("S4")
        session_before = self.current_session()
        self.home()
        t_home = self.now()

        def paused():
            for item in self.logs.since(t_home, "android", "event"):
                if item["fields"].get("name") == "pause" and item["fields"].get("value") == "1":
                    return True
            return False

        if not self.wait_until(paused, 10):
            self.foreground()
            self.fail("S4", session_before, "no pause value=1")
        marker = self.mark_remote()
        self.sleep(10)
        self.poll_android()
        self.poll_ios()
        self.foreground()
        t_fg = self.now()
        if self.recover_if_dead("S4", session_before):
            return
        samples = pause_samples(self.logs.snapshot(), self.logs.user, marker)
        if samples == "audio-dropped":
            self.fail("S4", session_before, "audio=0 while paused with audio wanted")
        if samples != "ok":
            self.fail_or_copy_down(
                "S4", session_before, "did not get two ios audio=1 video=0 samples 2s apart during pause"
            )
        self.settle("S4", 1, 1, "background", t_fg, session_before, marker)

    def run_s5(self):
        self.ensure_time("S5")
        session_before = self.current_session()
        self.home()
        self.sleep(2)
        result = self.radio_cut(8, paused=True)
        self.sleep(2)
        self.foreground()
        t_fg = self.now()
        if self.recover_if_dead("S5", session_before):
            return
        if result != "ok":
            self.inconclusive("S5", session_before, "radio command failed")
        self.settle("S5", 1, 1, "background", t_fg, session_before, self.mark_remote())

    def run_s6(self):
        self.ensure_time("S6")
        session_before = self.current_session()
        self.log("S6 radio 45s starting")
        result = self.radio_cut(45)
        t_on = self.now()
        if result != "ok":
            self.inconclusive("S6", session_before, "radio never dropped")
        marker = self.mark_remote()
        self.settle("S6", 1, 1, "radio", t_on, session_before, marker)

    def run_s7(self):
        self.ensure_time("S7")
        session_before = self.current_session()
        t0 = self.now()
        if not self.radio_set(True):
            self.inconclusive("S7", session_before, "radio command failed")
        if not self.wait_until(lambda: self.logs.offline_since(t0), 15):
            self.inconclusive("S7", session_before, "radio never dropped")
        self.hold(3)
        self.radio_set(False)
        self.poll_android()
        self.poll_ios()
        local = self.logs.local()
        state = local["fields"].get("state") if local else ""
        overlap = state in ("Offline", "Reconnecting", "Unknown", "")
        if overlap:
            t2 = self.now()
            self.radio_set(True)
            if not self.logs.offline_since(t2):
                self.wait_until(lambda: self.logs.offline_since(t2), 2)
            self.hold(3)
            self.radio_set(False)
        t_on = self.now()
        sessions = self.logs.sessions_since(t0)
        self.log("S7 overlap=%d sessions=%s" % (1 if overlap else 0, ",".join(sessions)))
        marker = self.mark_remote()
        self.settle("S7", 1, 1, "radio", t_on, session_before, marker)

    def run_s8(self):
        self.ensure_time("S8")
        self.radio_on()
        self.foreground()
        t0 = self.now()
        if self.recover_if_dead("S8", self.current_session()):
            return
        session_before = self.current_session()
        local = self.logs.local()
        marker = self.mark_remote()
        if not local or local["fields"].get("audioWanted") != "1" or local["fields"].get("videoWanted") != "1":
            self.adbtest("audio", "1")
            self.adbtest("video", "1")
        self.settle("S8", 1, 1, "track", t0, session_before, marker)

    def wait_paused(self, step, session_before, t_home):
        def paused():
            for item in self.logs.since(t_home, "android", "event"):
                if item["fields"].get("name") == "pause" and item["fields"].get("value") == "1":
                    return True
            return False

        if not self.wait_until(paused, 10):
            self.foreground()
            self.fail(step, session_before, "no pause value=1")

    def set_tracks(self, step, want_audio, want_video):
        session_before = self.current_session()
        marker = self.mark_remote()
        t0 = self.now()
        self.adbtest("audio", str(want_audio))
        self.adbtest("video", str(want_video))
        self.settle(step, want_audio, want_video, "track", t0, session_before, marker)

    def radio_cut_offline(self, step, seconds, offline_cmds):
        session_before = self.current_session()
        t_off = self.now()
        if not self.radio_set(True):
            self.inconclusive(step, session_before, "radio command failed")
        if not self.wait_until(lambda: self.logs.offline_since(t_off), 15):
            self.inconclusive(step, session_before, "radio never dropped")
        offline_at = self.now()
        for kind, value in offline_cmds:
            self.adbtest(kind, str(value))
        while self.now() < offline_at + seconds:
            self.poll_android()
            self.poll_ios(budget=offline_at + seconds - self.now())
            self.sleep(0.4)
        self.radio_set(False)
        return self.now()

    def healthy_hold(self, after_step, want_audio, want_video):
        step = after_step + "-healthy"
        self.ensure_time(step)
        session_before = self.current_session()
        self.log("healthy Joined 30s after %s want=%d,%d" % (after_step, want_audio, want_video))
        self.hold(30)
        self.poll_ios()
        local = self.logs.local()
        if not local or local["fields"].get("state") != "Joined" or local["fields"].get("paused", "0") != "0":
            self.fail(step, session_before, "not healthy Joined")
        marker = self.mark_remote()
        rc = self.gate(step, want_audio, want_video, 30)
        self.finish_gate(step, session_before, rc, want_audio, want_video)
        remote = self.wait_fresh_remote(marker)
        if not flags_ok(remote, want_audio, want_video):
            self.fail_or_copy_down(
                step, session_before, "flags not healthy " + (remote["raw"] if remote else "no-remote")
            )
        self.verdict_row(step, "pass", session_before, "na")

    def record_long_cut(self, seconds, strategy):
        if seconds >= 20 and strategy in ("fast", "rejoin"):
            self.long_cut_strategies.append(strategy)

    def run_radio_tracks_on(self, step, seconds):
        self.ensure_time(step)
        session_before = self.current_session()
        self.log("%s radio %ss" % (step, seconds))
        result = self.radio_cut(seconds)
        t_on = self.now()
        if result != "ok":
            self.inconclusive(step, session_before, "radio never dropped")
        marker = self.mark_remote()
        strategy = self.settle(step, 1, 1, "radio", t_on, session_before, marker)
        self.record_long_cut(seconds, strategy)
        if seconds >= 20:
            self.healthy_hold(step, 1, 1)
        return strategy

    def run_m1(self):
        for step, seconds in (
            ("M1-3s-1", 3), ("M1-3s-2", 3), ("M1-3s-3", 3),
            ("M1-8s-1", 8), ("M1-8s-2", 8),
            ("M1-20s", 20), ("M1-45s", 45),
        ):
            self.run_radio_tracks_on(step, seconds)

    def run_m2_row(self, step, before_audio, before_video, offline_cmds, expect_audio, expect_video):
        self.ensure_time(step)
        self.set_tracks(step + "-pre", before_audio, before_video)
        session_before = self.current_session()
        t_on = self.radio_cut_offline(step, 3, offline_cmds)
        marker = self.mark_remote()
        self.settle(step, expect_audio, expect_video, "radio", t_on, session_before, marker)
        if expect_audio == 0 and expect_video == 0:
            remote = self.logs.remote()
            if not remote:
                self.fail_or_copy_down(step, session_before, "participant missing after both tracks off")

    def run_m2(self):
        rows = (
            ("M2-r1", 1, 1, (), 1, 1),
            ("M2-r2", 0, 1, (), 0, 1),
            ("M2-r3", 1, 0, (), 1, 0),
            ("M2-r4", 0, 0, (), 0, 0),
            ("M2-r5", 1, 1, (("audio", 0), ("video", 0)), 0, 0),
            ("M2-r6", 0, 0, (("audio", 1), ("video", 1)), 1, 1),
            ("M2-r7", 1, 0, (("video", 1),), 1, 1),
            ("M2-r8", 0, 1, (("audio", 1),), 1, 1),
        )
        for row in rows:
            self.run_m2_row(*row)

    def run_m3_row(self, step, before_audio, before_video, offline_cmds, expect_audio, expect_video):
        self.ensure_time(step)
        self.set_tracks(step + "-pre", before_audio, before_video)
        session_before = self.current_session()
        t_on = self.radio_cut_offline(step, 45, offline_cmds)
        marker = self.mark_remote()
        strategy = self.settle(step, expect_audio, expect_video, "radio", t_on, session_before, marker)
        self.record_long_cut(45, strategy)
        self.healthy_hold(step, expect_audio, expect_video)

    def run_m3(self):
        self.run_m3_row("M3-mute", 1, 1, (("audio", 0), ("video", 0)), 0, 0)
        self.run_m3_row("M3-unmute", 0, 0, (("audio", 1), ("video", 1)), 1, 1)

    def run_optional_90s(self):
        self.ensure_time("M3-90s")
        if any(strategy == "rejoin" for strategy in self.long_cut_strategies):
            self.log("skip M3-90s because a long cut already rejoined")
            return
        self.run_radio_tracks_on("M3-90s", 90)

    def run_background_row(self, step, seconds, want_audio, want_video):
        self.ensure_time(step)
        local = self.logs.local()
        if (
            not local
            or local["fields"].get("audioWanted") != str(want_audio)
            or local["fields"].get("videoWanted") != str(want_video)
        ):
            self.set_tracks(step + "-want", want_audio, want_video)
        session_before = self.current_session()
        self.home()
        t_home = self.now()
        self.wait_paused(step, session_before, t_home)
        marker = self.mark_remote()
        self.hold(seconds)
        self.poll_android()
        self.poll_ios()
        remote = self.logs.remote()
        bad_audio = bool(
            want_audio == 1 and remote and fresher(remote, marker) and remote["fields"].get("audio") == "0"
        )
        self.foreground()
        t_fg = self.now()
        if self.recover_if_dead(step, session_before):
            return
        if bad_audio:
            self.fail(step, session_before, "audio=0 while paused with audio wanted")
        if want_audio == 1 and want_video == 1:
            samples = pause_samples(self.logs.snapshot(), self.logs.user, marker)
            if samples == "audio-dropped":
                self.fail(step, session_before, "audio=0 while paused with audio wanted")
            if samples != "ok":
                self.fail_or_copy_down(
                    step, session_before, "did not get two ios audio=1 video=0 samples 2s apart during pause"
                )
        elif remote and fresher(remote, marker) and remote["fields"].get("video") != "0":
            self.fail(step, session_before, "video not suspended during pause")
        self.settle(step, want_audio, want_video, "background", t_fg, session_before, marker)

    def run_m4(self):
        self.run_background_row("M4-10s-1", 10, 1, 1)
        self.run_background_row("M4-10s-2", 10, 1, 1)
        self.run_background_row("M4-30s", 30, 1, 1)
        self.run_background_row("M4-30s-mute", 30, 0, 1)
        self.set_tracks("M4-restore", 1, 1)

    def run_m5a(self):
        self.ensure_time("M5a")
        session_before = self.current_session()
        self.home()
        t_home = self.now()
        self.wait_paused("M5a", session_before, t_home)
        self.hold(5)
        result = self.radio_cut(8, paused=True)
        self.foreground()
        t_fg = self.now()
        if self.recover_if_dead("M5a", session_before):
            return
        if result != "ok":
            self.inconclusive("M5a", session_before, "radio command failed")
        self.settle("M5a", 1, 1, "background", t_fg, session_before, self.mark_remote())

    def run_m5b(self):
        self.ensure_time("M5b")
        session_before = self.current_session()
        if not self.radio_set(True):
            self.inconclusive("M5b", session_before, "radio command failed")
        self.home()
        t_home = self.now()
        self.wait_paused("M5b", session_before, t_home)
        self.hold(8)
        self.radio_set(False)
        self.foreground()
        t_fg = self.now()
        if self.recover_if_dead("M5b", session_before):
            return
        self.settle("M5b", 1, 1, "background", t_fg, session_before, self.mark_remote())

    def run_m5c(self):
        self.ensure_time("M5c")
        session_before = self.current_session()
        self.home()
        t_home = self.now()
        self.wait_paused("M5c", session_before, t_home)
        self.adbtest("audio", "0")
        self.adbtest("video", "0")
        self.hold(5)
        self.foreground()
        t_fg = self.now()
        if self.recover_if_dead("M5c", session_before):
            return
        marker = self.mark_remote()
        self.settle("M5c-mute", 0, 0, "background", t_fg, session_before, marker)
        self.set_tracks("M5c", 1, 1)

    def run_m5d(self):
        self.ensure_time("M5d")
        session_before = self.current_session()
        t_off = self.now()
        if not self.radio_set(True):
            self.inconclusive("M5d", session_before, "radio command failed")
        if not self.wait_until(lambda: self.logs.offline_since(t_off), 15):
            self.radio_set(False)
            self.inconclusive("M5d", session_before, "radio never dropped")
        cut_started = self.now()
        self.home()
        t_home = self.now()
        self.wait_paused("M5d", session_before, t_home)
        remaining = 8 - (self.now() - cut_started)
        if remaining > 0:
            self.hold(remaining)
        self.radio_set(False)
        self.foreground()
        t_fg = self.now()
        if self.recover_if_dead("M5d", session_before):
            return
        self.settle("M5d", 1, 1, "background", t_fg, session_before, self.mark_remote())

    def run_flip(self, step):
        session_before = self.current_session()
        t0 = self.now()
        self.adbtest("flip-camera")

        def accepted():
            for item in self.logs.since(t0, "android", "event"):
                if item["fields"].get("name") == "command" and item["fields"].get("cmd") == "flip-camera":
                    return True
            return False

        if not self.wait_until(accepted, 8):
            self.fail(step, session_before, "flip command not accepted")
        self.fail_if_command_failed(step, session_before, t0)
        return t0

    def run_m5e(self):
        self.ensure_time("M5e")
        self.run_flip("M5e")
        session_before = self.current_session()
        result = self.radio_cut(3)
        t_on = self.now()
        if result != "ok":
            self.inconclusive("M5e", session_before, "radio never dropped")
        marker = self.mark_remote()
        self.settle("M5e-cut", 1, 1, "radio", t_on, session_before, marker)
        marker = self.mark_remote()
        t_flip = self.run_flip("M5e")
        rc = self.gate("M5e", 1, 1, 10)
        self.finish_gate("M5e", session_before, rc, 1, 1)
        self.fail_if_command_failed("M5e", session_before, t_flip)
        remote = self.wait_fresh_remote(marker)
        if not flags_ok(remote, 1, 1):
            self.fail_or_copy_down(
                "M5e", session_before, "tracks not 1 after flip " + (remote["raw"] if remote else "no-remote")
            )
        self.verdict_row("M5e", "pass", session_before, "na")

    def run_m5(self):
        self.run_m5a()
        self.run_m5b()
        self.run_m5c()
        self.run_m5d()
        self.run_m5e()

    def run_m6a(self):
        self.ensure_time("M6a")
        session_before = self.current_session()
        t_off = self.now()
        if not self.radio_set(True):
            self.inconclusive("M6a", session_before, "radio command failed")
        if not self.wait_until(lambda: self.logs.offline_since(t_off), 15):
            self.inconclusive("M6a", session_before, "radio never dropped")
        t_leave = self.now()
        self.adbtest("leave")
        self.radio_set(False)
        if not self.wait_until(lambda: len(self.logs.event_since(t_leave, "participant-left", self.logs.user)) > 0, 30):
            self.fail_if_command_failed("M6a", session_before, t_leave)
            self.fail_or_copy_down("M6a", session_before, "no participant-left")
        marker = self.mark_remote()
        t_join = self.now()
        self.adbtest("join")
        self.settle("M6a", 1, 1, "radio", t_join, session_before, marker)
        if not self.logs.event_since(t_join, "participant-joined", self.logs.user):
            self.fail_if_command_failed("M6a", session_before, t_join)
            self.fail_or_copy_down("M6a", session_before, "no participant-joined")

    def run_m6b(self):
        self.ensure_time("M6b")
        self.set_tracks("M6b-pre", 0, 0)
        session_before = self.current_session()
        t0 = self.now()
        self.adbtest("leave")
        if not self.wait_until(lambda: len(self.logs.event_since(t0, "participant-left", self.logs.user)) > 0, 30):
            self.fail_if_command_failed("M6b", session_before, t0)
            self.fail_or_copy_down("M6b", session_before, "no participant-left")
        marker = self.mark_remote()
        t1 = self.now()
        self.adbtest("join")
        self.settle("M6b-join", 0, 0, "radio", t1, session_before, marker)
        self.set_tracks("M6b", 1, 1)

    def run_m6c(self):
        self.ensure_time("M6c")
        self.set_tracks("M6c-pre", 1, 0)
        session_before = self.current_session()
        result = self.radio_cut(8)
        t_on = self.now()
        if result != "ok":
            self.inconclusive("M6c", session_before, "radio never dropped")
        marker = self.mark_remote()
        self.settle("M6c-cut", 1, 0, "radio", t_on, session_before, marker)
        self.set_tracks("M6c", 1, 1)
        remote = self.logs.remote()
        if not remote or remote["fields"].get("video") != "1" or remote["fields"].get("videoTrack") != "1":
            self.fail_or_copy_down("M6c", session_before, "videoTrack not 1 " + (remote["raw"] if remote else "no-remote"))

    def run_m6(self):
        self.run_m6a()
        self.run_m6b()
        self.run_m6c()

    def run_m7(self, cycles, flips):
        self.ensure_time("M7")
        session_before = self.current_session()
        t0 = self.now()
        self.log("M7 cycles=%d flips=%d" % (cycles, flips))
        for _ in range(cycles):
            for command in (("audio", "0"), ("audio", "1"), ("video", "0"), ("video", "1")):
                self.adbtest(*command)
                self.sleep(1)
        for _ in range(flips):
            self.adbtest("flip-camera")
            self.sleep(1)
        self.adbtest("audio", "1")
        self.adbtest("video", "1")
        self.fail_if_command_failed("M7", session_before, t0)
        marker = self.mark_remote()
        self.settle("M7", 1, 1, "track", self.now(), session_before, marker)

    def run_overlap(self, step):
        self.ensure_time(step)
        session_before = self.current_session()
        t0 = self.now()
        if not self.radio_set(True):
            self.inconclusive(step, session_before, "radio command failed")
        if not self.wait_until(lambda: self.logs.offline_since(t0), 15):
            self.inconclusive(step, session_before, "radio never dropped")
        self.hold(3)
        self.radio_set(False)
        self.poll_android()
        self.poll_ios()
        local = self.logs.local()
        state = local["fields"].get("state") if local else ""
        overlap = state in ("Offline", "Reconnecting", "Unknown", "")
        if overlap:
            t2 = self.now()
            self.radio_set(True)
            if not self.logs.offline_since(t2):
                self.wait_until(lambda: self.logs.offline_since(t2), 2)
            self.hold(3)
            self.radio_set(False)
        t_on = self.now()
        sessions = self.logs.sessions_since(t0)
        self.log("%s overlap=%d sessions=%s" % (step, 1 if overlap else 0, ",".join(sessions)))
        marker = self.mark_remote()
        self.settle(step, 1, 1, "radio", t_on, session_before, marker)

    def run_final_line(self, step):
        self.ensure_time(step)
        self.radio_on()
        self.foreground()
        t0 = self.now()
        if self.recover_if_dead(step, self.current_session()):
            return
        session_before = self.current_session()
        local = self.logs.local()
        marker = self.mark_remote()
        if not local or local["fields"].get("audioWanted") != "1" or local["fields"].get("videoWanted") != "1":
            self.adbtest("audio", "1")
            self.adbtest("video", "1")
        self.settle(step, 1, 1, "track", t0, session_before, marker)

    def run_m8(self):
        self.run_overlap("M8")
        self.run_final_line("M8-final")

    def run_mid_body(self):
        self.run_m1()
        self.run_m2()
        self.run_m3()
        if self.mode == "long":
            self.run_optional_90s()
        self.run_m4()
        if self.mode == "long":
            self.run_background_row("M4-60s", 60, 1, 1)
        self.run_m5()
        self.run_m6()
        if self.mode == "long":
            self.run_m7(20, 10)
        else:
            self.run_m7(8, 4)
        self.run_m8()

    def run_l4(self):
        self.ensure_time("L4")
        session_before = self.current_session()
        t0 = self.run_flip("L4")
        self.adbtest("leave")
        if not self.wait_until(lambda: len(self.logs.event_since(t0, "participant-left", self.logs.user)) > 0, 30):
            self.fail_if_command_failed("L4", session_before, t0)
            self.fail_or_copy_down("L4", session_before, "no participant-left")
        marker = self.mark_remote()
        self.adbtest("join")
        if not self.wait_until(lambda: len(self.logs.event_since(t0, "participant-joined", self.logs.user)) > 0, 45):
            self.fail_if_command_failed("L4", session_before, t0)
            self.fail_or_copy_down("L4", session_before, "no participant-joined")
        self.fail_if_command_failed("L4", session_before, t0)
        rc = self.gate("L4", 1, 1, 45)
        self.finish_gate("L4", session_before, rc, 1, 1)
        remote = self.wait_fresh_remote(marker)
        if not remote or remote["fields"].get("videoTrack") != "1":
            self.fail_or_copy_down("L4", session_before, "videoTrack not 1 " + (remote["raw"] if remote else "no-remote"))
        self.verdict_row("L4", "pass", session_before, "na")

    def run_l5_loop(self, index):
        prefix = "L5-%d" % index
        local = self.logs.local()
        if not local or local["fields"].get("audioWanted") != "1" or local["fields"].get("videoWanted") != "1":
            self.set_tracks(prefix + "-1", 1, 1)
        else:
            session_before = self.current_session()
            marker = self.mark_remote()
            self.settle(prefix + "-1", 1, 1, "track", self.now(), session_before, marker)
        self.run_radio_tracks_on(prefix + "-2", 1)
        self.run_radio_tracks_on(prefix + "-3", 3)
        self.run_radio_tracks_on(prefix + "-4", 8)
        self.run_background_row(prefix + "-5", 5, 1, 1)
        self.run_background_row(prefix + "-6", 10, 1, 1)
        self.run_track_pair(prefix + "-7", "audio")
        self.run_track_pair(prefix + "-8", "video")
        session_before = self.current_session()
        marker = self.mark_remote()
        t_flip = self.run_flip(prefix + "-9")
        remote = self.wait_fresh_remote(marker)
        self.fail_if_command_failed(prefix + "-9", session_before, t_flip)
        if not flags_ok(remote, 1, 1):
            self.fail_or_copy_down(prefix + "-9", session_before, "tracks not 1 after flip")
        self.verdict_row(prefix + "-9", "pass", session_before, "na")
        session_before = self.current_session()
        t_leave = self.now()
        self.adbtest("leave")
        if not self.wait_until(lambda: len(self.logs.event_since(t_leave, "participant-left", self.logs.user)) > 0, 30):
            self.fail_if_command_failed(prefix + "-10", session_before, t_leave)
            self.fail_or_copy_down(prefix + "-10", session_before, "no participant-left")
        marker = self.mark_remote()
        t_join = self.now()
        self.adbtest("join")
        self.settle(prefix + "-10", 1, 1, "radio", t_join, session_before, marker)
        session_before = self.current_session()
        t_on = self.radio_cut_offline(prefix + "-11", 3, (("audio", 0), ("video", 0)))
        marker = self.mark_remote()
        self.settle(prefix + "-11-mute", 0, 0, "radio", t_on, session_before, marker)
        self.set_tracks(prefix + "-11", 1, 1)

    def run_l5(self):
        self.ensure_time("L5")
        mix_started = self.now()
        loop = 0
        while True:
            mix_left = LONG_MIX_S - (self.now() - mix_started)
            mode_left = self.mode_cap_s - (self.now() - self.clock)
            if mix_left < LONG_MIX_MIN_REMAINING_S or mode_left < LONG_MIX_MIN_REMAINING_S:
                self.log("L5 stop loops mix_left=%.1f mode_left=%.1f" % (mix_left, mode_left))
                break
            if self.cap_hit():
                self.log("mode-cap stop before L5-loop")
                raise StopRun("cap", "mode cap reached before L5-loop")
            loop += 1
            self.log("L5 loop %d" % loop)
            self.run_l5_loop(loop)
        self.run_final_line("L5")

    def finish_cap(self):
        self.log("mode cap: finish open work, force tracks on, one matching ios line")
        self.radio_on()
        self.foreground()
        if self.recover_if_dead("cap", self.current_session()):
            return
        session_before = self.current_session()
        marker = self.mark_remote()
        t0 = self.now()
        self.adbtest("audio", "1")
        self.adbtest("video", "1")
        self.settle("cap", 1, 1, "track", t0, session_before, marker)

    def choose_radio(self):
        session_before = self.current_session()
        self.clock = self.now()
        self.started = utc_now()
        self.radio = "airplane"
        t_off = self.now()
        ok_cmd = self.radio_set(True)
        dropped = ok_cmd and self.wait_until(lambda: self.logs.offline_since(t_off), 15)
        if not dropped:
            self.radio_set(False)
            self.log("P4 airplane did not drop the radio; switching the run to svc")
            self.radio = "svc"
            self.sleep(2)
            t_off = self.now()
            ok_cmd = self.radio_set(True)
            dropped = ok_cmd and self.wait_until(lambda: self.logs.offline_since(t_off), 15)
            if not dropped:
                self.radio_set(False)
                self.emit_header()
                self.inconclusive("P4", session_before, "neither airplane nor svc dropped the radio")
        self.sleep(1)
        self.radio_set(False)
        self.emit_header()
        self.log("radio=%s" % self.radio)
        t_on = self.now()
        marker = self.mark_remote()
        self.settle("P4", 1, 1, "radio", t_on, session_before, marker)

    def start_android(self):
        if not self.follow_logcat:
            self.seed_android()
            return
        self.logs.proc = subprocess.Popen(
            [self.adb_bin, "-s", self.android, "logcat", "-v", "time", "-T", "1", "Unity:V", "*:S"],
            stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, bufsize=1,
        )
        thread = threading.Thread(target=self._read_android, args=(self.logs.proc.stdout,), daemon=True)
        self.reader_threads.append(thread)
        thread.start()

    def _read_android(self, stream):
        try:
            for line in stream:
                raw = line.rstrip("\n")
                if self.android_events_ok and "ADBTEST" in raw:
                    if "Going Offline" not in raw and "Call state changed" not in raw:
                        continue
                self.logs.add("android", raw, self.now())
        finally:
            try:
                stream.close()
            except OSError:
                pass

    def observer_command(self, *parts):
        if any(not re.fullmatch(r"[A-Za-z0-9_-]+", part) for part in parts):
            raise StopRun("fail", "refusing unsafe command")
        if self.observer_android:
            self.command_n += 1
            token = "%d-%d" % (int(self.now()), self.command_n)
            payload = " ".join((token, *parts))
            script = "printf '%%s\\n' '%s' >> %s" % (payload, self.observer_command_file)
            result = self.adb_on(self.observer_android, "shell", script)
            if result.returncode != 0:
                raise StopRun("fail", "observer adb-shell-write-failed")
            self.log("observer-cmd %s rc=%s" % (payload, result.returncode))
            return token
        from run import Device, Stop
        directory = self.directory / "observer-action"
        directory.mkdir(exist_ok=True)
        try:
            Device(False, self.args, directory).command(" ".join(parts))
        except Stop as stop:
            verdict = stop.verdict if stop.verdict in ("fail", "inconclusive") else "fail"
            raise StopRun(verdict, str(stop)) from stop
        return None

    def launch_players(self):
        self.adb_shell(
            "am start -a android.intent.action.MAIN -c android.intent.category.LAUNCHER -p %s" % self.package
        )
        if self.observer_android:
            self.adb_on(
                self.observer_android, "shell",
                "am start -a android.intent.action.MAIN -c android.intent.category.LAUNCHER -p %s"
                % self.observer_package,
            )
            return
        try:
            result = subprocess.run(
                ["xcrun", "devicectl", "device", "process", "launch",
                 "--device", self.args.ios, self.args.bundle],
                capture_output=True, text=True, timeout=20,
            )
        except (OSError, subprocess.SubprocessError) as exc:
            self.log("ios launch failed: %s" % type(exc).__name__)
            return
        if result.returncode != 0:
            detail = (result.stderr or result.stdout or "").strip().replace("\n", " ")
            self.log("ios launch rc=%s %s" % (result.returncode, detail[:140]))

    def joined_pair(self, since=None, previous_session=None, fresh_remote=False):
        self.poll_ios()
        self.logs.lock_user()
        local = self.logs.local()
        remote = self.logs.remote()
        if not local or local["fields"].get("state") != "Joined" or not remote:
            return False
        if since is not None and local["t"] < since:
            return False
        if fresh_remote and since is not None and remote["t"] < since:
            return False
        session = local["fields"].get("session")
        if not session or remote["fields"].get("session") != session:
            return False
        if previous_session and session == previous_session:
            return False
        return True

    def ensure_joined(self):
        from run import CALL_ID, new_call_id
        call_id = getattr(self.args, "call_id", None)
        # Heartbeats stop after leave, so a leftover Joined line is not proof the call is live.
        wait_started = self.now()
        if not call_id:
            self.wait_until(lambda: self.joined_pair(since=wait_started, fresh_remote=True), 8)
        local = self.logs.local()
        if self.joined_pair(since=wait_started, fresh_remote=True) and not call_id:
            self.log("players already joined")
            return
        call_id = call_id or new_call_id()
        if not CALL_ID.fullmatch(call_id):
            raise StopRun("fail", "invalid call id")
        self.log("joining call")
        previous_session = None
        started = self.now()
        if local and local["fields"].get("state") == "Joined":
            previous_session = local["fields"].get("session")
            self.adbtest("leave")
        self.observer_command("leave")
        self.sleep(1)
        self.adbtest("join", call_id, "1")
        self.observer_command("join", call_id, "1")

        if not self.wait_until(
            lambda: self.joined_pair(
                since=started, previous_session=previous_session, fresh_remote=True
            ),
            45,
        ):
            raise StopRun("fail", "players did not join the call")
        self.log("players joined")

    def start_syslog(self):
        if self.observer_android:
            return
        udid = getattr(self.args, "ios_udid", None)
        if not udid:
            return
        binary = shutil.which("idevicesyslog")
        if not binary:
            self.log("ios syslog skipped; events file is the ADBTEST source")
            return
        self.logs.syslog = subprocess.Popen(
            [binary, "-u", udid, "--no-colors", "-p", "StreamChatVideoSDK"],
            stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, text=True, bufsize=1,
        )
        thread = threading.Thread(target=self._read_syslog, args=(self.logs.syslog.stdout,), daemon=True)
        self.reader_threads.append(thread)
        thread.start()

    def _read_syslog(self, stream):
        try:
            for line in stream:
                if "ADBTEST" not in line:
                    continue
                with self.syslog_lock:
                    if self.syslog_f.closed:
                        break
                    self.syslog_f.write(line if line.endswith("\n") else line + "\n")
        finally:
            try:
                stream.close()
            except OSError:
                pass

    def stop_captures(self):
        for proc in (self.logs.proc, self.logs.syslog):
            if proc and proc.poll() is None:
                proc.terminate()
                try:
                    proc.wait(timeout=3)
                except subprocess.TimeoutExpired:
                    proc.kill()
                    try:
                        proc.wait(timeout=2)
                    except subprocess.TimeoutExpired:
                        pass
        for thread in self.reader_threads:
            thread.join(timeout=2)
        self.reader_threads.clear()

    def execute_steps(self):
        self.log("output=%s" % self.directory)
        self.log("commandFile=%s" % self.command_file)
        stay = self.adb_shell("settings get global stay_on_while_plugged_in")
        self.stay = (stay.stdout or "").strip()
        self.adb_shell("svc power stayon usb")
        if re.fullmatch(r"[0-9]+|null", self.stay or ""):
            self.log("stay_on_while_plugged_in was %s; set usb" % self.stay)
        else:
            self.stay = None
            self.log("stay_on_while_plugged_in left unchanged")
        self.radio_on()
        ready = self.android_hook_line()
        if not ready:
            self.launch_players()
            self.sleep(3)
            ready = self.android_hook_line()
        if not ready:
            self.force_stop_android()
            self.launch_players()
            self.sleep(3)
            ready = self.android_hook_line()
        if not ready:
            self.launch_players()
            self.sleep(3)
            prior = self.adb("logcat", "-d", "-v", "time", "-s", "Unity:V", timeout=20)
            for line in (prior.stdout or "").splitlines():
                if "ADBTEST event name=hook-ready" in line:
                    ready = line
        if not ready:
            raise StopRun("fail", "android hook-ready missing")
        self.logs.add("android", ready, self.now())
        self.poll_android()
        self.log("android hook-ready confirmed")
        self.start_syslog()
        self.start_android()
        self.sleep(1)
        if not self.poll_ios():
            if self.observer_android:
                raise StopRun("fail", "P1 observer log copy failed")
            raise StopRun("inconclusive", "P1 ios events copy failed")
        ios_ready = False
        end_ready = self.now() + 15
        while self.now() < end_ready:
            self.poll_ios(budget=end_ready - self.now())
            for item in self.logs.snapshot():
                if item["source"] == "ios" and item["fields"].get("name") == "hook-ready":
                    ios_ready = True
            if ios_ready:
                break
            self.sleep(0.5)
        if not ios_ready:
            if self.copy_failures and not self.observer_android:
                raise StopRun("inconclusive", "P1 ios events copy failed")
            raise StopRun("fail", "observer hook-ready missing")
        self.log("observer hook-ready confirmed")
        self.ensure_joined()
        end = self.now() + 15
        while self.now() < end:
            self.poll_android()
            self.poll_ios(budget=end - self.now())
            self.logs.lock_user()
            if self.logs.local() and self.logs.remote():
                break
            self.sleep(0.5)
        local = self.logs.local()
        remote = self.logs.remote()
        if not local or not remote:
            if self.copy_failures and not self.observer_android:
                raise StopRun("inconclusive", "P1 ios events copy failed")
            raise StopRun("fail", "P1 streams did not show a local line and an observer remote line")
        logcat_alive = (not self.follow_logcat) or (
            self.logs.proc is not None and self.logs.proc.poll() is None
        )
        if not logcat_alive and not self.android_events_ok:
            raise StopRun("fail", "P1 android logcat exited")
        self.log("P1 android logcat and observer log are moving")
        self.verdict_row("P1", "pass", self.current_session(), "na", "streams live")

        t_status = self.now()
        self.adbtest("status")

        def status_ok():
            for item in self.logs.since(t_status, "android", "event"):
                if item["fields"].get("name") == "command" and item["fields"].get("cmd") == "status":
                    return True
            return False

        if not self.wait_until(status_ok, 8):
            raise StopRun("fail", "P2 status command did not arrive")
        if not self.wait_until(lambda: any(item["kind"] == "local" for item in self.logs.since(t_status, "android")), 6):
            raise StopRun("fail", "P2 no local line after status")
        self.verdict_row("P2", "pass", self.current_session(), "na")

        self.poll_ios(force=True)
        remote = self.logs.remote()
        if not flags_ok(remote, 1, 1):
            self.fail_or_copy_down("P3", self.current_session(), "ios remote is not audio=1 video=1 with both tracks")
        self.log("P3 ios remote has audio=1 video=1 and both tracks")
        rc = self.gate("P3", 1, 1, 20)
        self.finish_gate("P3", self.current_session(), rc, 1, 1)
        remote = self.logs.remote()
        if not flags_ok(remote, 1, 1):
            self.fail_or_copy_down("P3", self.current_session(), "ios remote is not audio=1 video=1 with both tracks")
        self.verdict_row("P3", "pass", self.current_session(), "na")

        self.choose_radio()
        for fn in (
            self.run_p5,
            lambda: self.run_track_pair("P6", "audio"),
            lambda: self.run_track_pair("P7", "video"),
            self.run_p8,
            self.run_p8b,
            self.run_p9,
        ):
            fn()
        if self.mode == "short":
            for fn in (
                self.run_s1,
                self.run_s2,
                self.run_s3,
                self.run_s4,
                self.run_s5,
                self.run_s6,
                self.run_s7,
                self.run_s8,
            ):
                fn()
            self.log("short run finished")
        else:
            self.run_mid_body()
            if self.mode == "long":
                self.run_l4()
                self.run_l5()
            self.log("%s run finished" % self.mode)
        self.leave_after_run()
        self.log(
            "counts pass=%d fail=%d inconclusive=%d process-died=%d"
            % (self.counts["pass"], self.counts["fail"], self.counts["inconclusive"], self.counts["process-died"])
        )

    def leave_after_run(self):
        if getattr(self.args, "leave_after", False):
            self.adbtest("leave")
            self.observer_command("leave")
            self.log("left the call on both players")

    def force_stop_android(self):
        self.adb_shell("am force-stop %s" % self.package)

    def cleanup(self):
        if self._cleaned:
            return
        self._cleaned = True
        try:
            self.radio_on()
        except Exception:
            self.log("cleanup radio_on failed")
        try:
            self.foreground()
        except Exception:
            self.log("cleanup foreground failed")
        if self.stay is not None:
            try:
                self.adb_shell("settings put global stay_on_while_plugged_in %s" % self.stay)
                self.log("restored stay_on_while_plugged_in %s" % self.stay)
            except Exception:
                self.log("cleanup stay_on restore failed")
        self.stop_captures()
        if not self.header_written:
            self.emit_header()
        self.log("later modes were not run")
        self.log(
            "counts pass=%d fail=%d inconclusive=%d process-died=%d"
            % (
                self.counts.get("pass", 0),
                self.counts.get("fail", 0),
                self.counts.get("inconclusive", 0),
                self.counts.get("process-died", 0),
            )
        )
        with self.logs.lock:
            for handle in (self.android_f, self.ios_f):
                try:
                    handle.close()
                except OSError:
                    pass
        with self.syslog_lock:
            try:
                self.syslog_f.close()
            except OSError:
                pass
        for handle in (self.host_f, self.media_f):
            try:
                handle.close()
            except OSError:
                pass

    def run(self):
        code = 0
        try:
            try:
                self.execute_steps()
            except StopRun as exc:
                if exc.verdict == "cap":
                    try:
                        self.finish_cap()
                        self.leave_after_run()
                    except StopRun as later:
                        exc = later
                    else:
                        self.log("%s run stopped at the %d minute cap"
                                 % (self.mode, MODE_CAPS[self.mode] // 60))
                        self.log("STOPPED verdict=cap %s" % exc.detail)
                        return 0
                self.log("STOPPED verdict=%s %s" % (exc.verdict, exc.detail))
                code = {"fail": 1, "inconclusive": 2}.get(exc.verdict, 1)
                return code
            return 0
        finally:
            self.cleanup()


def execute(args):
    root = Path(__file__).resolve().parents[2]
    log_root = Path(args.log_dir) if getattr(args, "log_dir", None) else root / "Builds" / "AdbTest" / "logs"
    stamp = datetime.datetime.now(datetime.timezone.utc).strftime("%Y%m%dT%H%M%SZ")
    directory = log_root / ("short-" + stamp)
    unity = args.unity or read_unity(root)
    if not find_adb():
        print("inconclusive: adb not found", flush=True)
        return 2
    if getattr(args, "observer_android", None) and args.observer_android == args.android:
        print("inconclusive: observer Android serial must differ from --android", flush=True)
        return 2
    if getattr(args, "ios", None):
        from run import ensure_ios_copy_configured
        ensure_ios_copy_configured(args.ios, getattr(args, "ios_udid", None))
    runner = ShortRun(args, directory, unity)
    return runner.run()


def spec_log_mode(cli_mode):
    if cli_mode in ("full", "long"):
        return "long"
    return cli_mode


def execute_spec(args):
    mode = spec_log_mode(getattr(args, "mode", None))
    if mode not in ("mid", "long"):
        print("inconclusive: execute_spec requires --mode mid, full, or long", flush=True)
        return 2
    root = Path(__file__).resolve().parents[2]
    log_root = Path(args.log_dir) if getattr(args, "log_dir", None) else root / "Builds" / "AdbTest" / "logs"
    stamp = datetime.datetime.now(datetime.timezone.utc).strftime("%Y%m%dT%H%M%SZ")
    directory = log_root / (mode + "-" + stamp)
    unity = args.unity or read_unity(root)
    if not find_adb():
        print("inconclusive: adb not found", flush=True)
        return 2
    if getattr(args, "observer_android", None) and args.observer_android == args.android:
        print("inconclusive: observer Android serial must differ from --android", flush=True)
        return 2
    if getattr(args, "ios", None):
        from run import ensure_ios_copy_configured
        ensure_ios_copy_configured(args.ios, getattr(args, "ios_udid", None))
    runner = ShortRun(args, directory, unity, mode=mode)
    return runner.run()
