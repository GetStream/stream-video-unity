import datetime
import io
import re
import tempfile
import threading
import time
import unittest
from subprocess import CompletedProcess
from types import SimpleNamespace
from unittest.mock import patch

from short_mode import LogBuffer, ShortRun, StopRun, flags_ok, pause_samples
from run import Stop, main


HOOK_COMMANDS = [
    "status",
    "audio 0", "audio 1",
    "video 0", "video 1",
    "leave", "join",
    "join",
    "flip-camera",
    "audio 0", "video 0", "audio 1", "video 1",
    "audio 0", "video 0", "audio 1", "video 1",
]


class Clock:
    def __init__(self):
        self.t = 10000.0

    def now(self):
        return self.t

    def sleep(self, seconds):
        self.t += float(seconds)


def namespace():
    return SimpleNamespace(
        android="phone", ios="tablet", package="example.app", bundle="example.app",
        observer_android=None, observer_package=None,
        stimulus=None, ios_udid=None, ios_log="adbtest-events", unity=None,
        check_only=False, muted=[], settle_seconds=60, repeats=10, soak_minutes=15,
        ios_network=None, log_dir=None, call_id=None, leave_after=False,
        join_only=False, leave_only=False,
    )


class Phone:
    """Scripted Android and iOS probes. Joined is delayed until the radio has been back for 1s."""

    def __init__(self, clock, fail_first_airplane=False, always_rejoin=False, pause_delay=0):
        self.clock = clock
        self.fail_first_airplane = fail_first_airplane
        self.always_rejoin = always_rejoin
        self.pause_delay = pause_delay
        self.pause_at = None
        self.session_n = 0
        self.radio_events = []
        self.run = None
        self.shells = []
        self.commands = []
        self.airplane_enables = 0
        self.blob = ["[12/18/2026 4:00:00 PM] secret-token=do-not-keep\n",
                     "[12/18/2026 4:00:01 PM] ADBTEST event name=hook-ready\n"]
        self.state = {
            "audio": "1", "video": "1", "audio_wanted": "1", "video_wanted": "1",
            "paused": False, "offline": False, "session": "sessA", "join_at": None,
        }
        self.last_pause_emit = None
        self.fail_commands = set()
        self.base = datetime.datetime(2026, 12, 18, 16, 0, 0)

    def stamp(self, when=None):
        moment_t = self.clock.now() if when is None else when
        elapsed = max(0, int(moment_t - 10000.0))
        moment = self.base + datetime.timedelta(seconds=elapsed)
        hour = moment.hour
        ap = "AM" if hour < 12 else "PM"
        h12 = hour % 12 or 12
        return "[%d/%d/%d %d:%02d:%02d %s]" % (
            moment.month, moment.day, moment.year, h12, moment.minute, moment.second, ap)

    def add_ios(self, text):
        self.blob.append(text if text.endswith("\n") else text + "\n")

    def local_line(self):
        paused = "1" if self.state["paused"] else "0"
        call_state = "Offline" if self.state["offline"] else "Joined"
        return (
            "ADBTEST local call=c state=%s session=%s audioWanted=%s videoWanted=%s "
            "audio=%s video=%s paused=%s"
            % (call_state, self.state["session"], self.state["audio_wanted"], self.state["video_wanted"],
               self.state["audio"], self.state["video"], paused)
        )

    def remote_line(self, when=None):
        audio = "1" if self.state["paused"] else self.state["audio"]
        video = "0" if self.state["paused"] else self.state["video"]
        return (
            "%s ADBTEST remote user=android-user session=%s audio=%s video=%s "
            "audioTrack=1 videoTrack=1 audioEnabled=1 videoEnabled=1 videoPausedByServer=0"
            % (self.stamp(when), self.state["session"], audio, video)
        )

    def push_local(self):
        self.run.logs.add("android", self.local_line(), self.clock.now())

    def flush_pause(self):
        if self.pause_at is not None and self.clock.now() >= self.pause_at:
            self.pause_at = None
            self.state["paused"] = True
            self.run.logs.add("android", "ADBTEST event name=pause value=1", self.clock.now())

    def flush_joined(self):
        self.flush_pause()
        join_at = self.state["join_at"]
        if join_at is not None and self.clock.now() >= join_at:
            self.state["offline"] = False
            self.state["join_at"] = None
            if self.always_rejoin:
                old = self.state["session"]
                self.session_n += 1
                self.state["session"] = "sessR%d" % self.session_n
                self.add_ios("%s ADBTEST event name=participant-left user=android-user session=%s"
                             % (self.stamp(), old))
                self.add_ios("%s ADBTEST event name=participant-joined user=android-user session=%s"
                             % (self.stamp(), self.state["session"]))

    def go_offline(self):
        self.state["offline"] = True
        self.state["join_at"] = None
        self.run.logs.add("android", "Going Offline", self.clock.now())
        self.push_local()

    def schedule_online(self):
        self.state["join_at"] = self.clock.now() + 1

    def adb(self, *args, timeout=25):
        del timeout
        if args and args[0] == "shell":
            cmd = args[1]
            self.shells.append(cmd)
            if cmd.startswith("settings get"):
                return CompletedProcess(args, 0, "0\n", "")
            if "airplane-mode enable" in cmd:
                self.airplane_enables += 1
                self.radio_events.append((self.clock.now(), "off"))
                if not (self.fail_first_airplane and self.airplane_enables == 1):
                    self.go_offline()
                return CompletedProcess(args, 0, "", "")
            if re.search(r"\bsvc (wifi|data) disable\b", cmd):
                self.go_offline()
                return CompletedProcess(args, 0, "", "")
            if "airplane-mode disable" in cmd or re.search(r"\bsvc (wifi|data) enable\b", cmd):
                self.radio_events.append((self.clock.now(), "on"))
                self.schedule_online()
                return CompletedProcess(args, 0, "", "")
            if "KEYCODE_HOME" in cmd:
                self.radio_events.append((self.clock.now(), "home"))
                if self.pause_delay:
                    self.pause_at = self.clock.now() + self.pause_delay
                else:
                    self.state["paused"] = True
                    self.run.logs.add("android", "ADBTEST event name=pause value=1", self.clock.now())
                return CompletedProcess(args, 0, "", "")
            if "am start" in cmd:
                self.state["paused"] = False
                self.run.logs.add("android", "ADBTEST event name=pause value=0", self.clock.now())
                self.push_local()
                return CompletedProcess(args, 0, "", "")
            if "printf" in cmd and "adbtest-cmd" in cmd:
                match = re.search(r"'[0-9]+-[0-9]+ ([^']+)'", cmd)
                command = match.group(1)
                self.commands.append(command)
                parts = command.split()
                if parts[0] in ("audio", "video"):
                    self.state[parts[0]] = parts[1]
                    self.state[parts[0] + "_wanted"] = parts[1]
                if parts[0] in self.fail_commands:
                    self.run.logs.add(
                        "android",
                        "ADBTEST event name=command-failed cmd=%s error=not-joined" % parts[0],
                        self.clock.now(),
                    )
                    return CompletedProcess(args, 0, "", "")
                if parts[0] == "leave":
                    self.add_ios("%s ADBTEST event name=participant-left user=android-user session=%s"
                                 % (self.stamp(), self.state["session"]))
                if parts[0] == "join":
                    self.add_ios("%s ADBTEST event name=participant-joined user=android-user session=%s"
                                 % (self.stamp(), self.state["session"]))
                enabled = parts[1] if len(parts) > 1 else "na"
                self.run.logs.add(
                    "android",
                    "ADBTEST event name=command cmd=%s enabled=%s" % (parts[0], enabled),
                    self.clock.now(),
                )
                self.push_local()
                return CompletedProcess(args, 0, "", "")
            if cmd.startswith("pidof"):
                return CompletedProcess(args, 0, "123\n", "")
            if "adbtest-events" in cmd:
                return CompletedProcess(
                    args, 0,
                    self.stamp() + " ADBTEST event name=hook-ready\n" + self.local_line() + "\n",
                    "",
                )
            if "force-stop" in cmd:
                return CompletedProcess(args, 0, "", "")
            return CompletedProcess(args, 0, "", "")
        if args and args[0] == "logcat" and "-d" in args:
            return CompletedProcess(
                args, 0,
                "secret-token=do-not-keep\n12-18 16:00:00.000 I/Unity: ADBTEST event name=hook-ready\n",
                "",
            )
        return CompletedProcess(args, 0, "", "")

    def copy_ios(self, dest):
        self.flush_pause()
        self.flush_joined()
        self.push_local()
        now = self.clock.now()
        if self.state["paused"]:
            if self.last_pause_emit is None:
                self.last_pause_emit = now
                self.add_ios(self.remote_line(now))
            while self.last_pause_emit + 2 <= now:
                self.last_pause_emit += 2
                self.add_ios(self.remote_line(self.last_pause_emit))
        else:
            self.last_pause_emit = None
            self.add_ios(self.remote_line(now))
        dest.write_text("".join(self.blob), encoding="utf-8")
        return CompletedProcess(["copy"], 0, "", "")

    def seed(self):
        self.push_local()


class SequenceTests(unittest.TestCase):
    def run_mode(self, fail_first_airplane=False, media_rc=0):
        clock = Clock()
        phone = Phone(clock, fail_first_airplane=fail_first_airplane)
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)

        def media(step, want_audio, want_video, seconds):
            del step, want_audio, want_video, seconds
            return media_rc

        runner = ShortRun(
            namespace(), directory.name, "6000.0.0f1",
            now=clock.now, sleep=clock.sleep, adb=phone.adb, copy_ios=phone.copy_ios,
            media=media, follow_logcat=False, seed_android=phone.seed, poll_interval=0, echo=False,
        )
        phone.run = runner
        code = runner.run()
        host = runner.host_path.read_text(encoding="utf-8")
        android = runner.android_path.read_text(encoding="utf-8")
        ios = runner.ios_path.read_text(encoding="utf-8")
        return code, phone, host, android, ios

    def test_short_mode_appends_the_spec_commands_and_filters_logs(self):
        code, phone, host, android, ios = self.run_mode()
        self.assertEqual(code, 0, host[-2500:])
        self.assertEqual(phone.commands, HOOK_COMMANDS)
        self.assertEqual(phone.airplane_enables, 8)
        self.assertTrue(host.startswith("mode=short radio=airplane cycle=20261216 unity=6000.0.0f1 "))
        self.assertIn("package=example.app", host.splitlines()[0])
        self.assertIn("later modes were not run", host)
        self.assertNotIn("secret-token", host)
        self.assertNotIn("secret-token", android)
        self.assertNotIn("secret-token", ios)
        self.assertIn("ADBTEST event name=hook-ready", android)
        self.assertIn("ADBTEST", ios)
        for cmd in phone.shells:
            if "adbtest-cmd" in cmd:
                self.assertIn(">>", cmd)
                self.assertNotIn(">", cmd.replace(">>", ""))

    def test_airplane_miss_switches_the_run_to_svc(self):
        code, phone, host, _, _ = self.run_mode(fail_first_airplane=True)
        self.assertEqual(code, 0, host[-2500:])
        self.assertEqual(phone.airplane_enables, 1)
        self.assertIn("radio=svc", host.splitlines()[0])
        self.assertEqual(phone.commands, HOOK_COMMANDS)

    def test_media_failure_stops_before_the_radio_steps(self):
        code, phone, host, _, _ = self.run_mode(media_rc=1)
        self.assertEqual(code, 1, host[-1500:])
        self.assertEqual(phone.commands, ["status"])
        self.assertEqual(phone.airplane_enables, 0)
        self.assertIn("verdict=fail", host)

    def test_inconclusive_media_is_exit_2(self):
        code, phone, host, _, _ = self.run_mode(media_rc=2)
        self.assertEqual(code, 2, host[-1500:])
        self.assertEqual(phone.commands, ["status"])
        self.assertIn("verdict=inconclusive", host)

    def test_gate_calls_the_shared_media_check(self):
        clock = Clock()
        phone = Phone(clock)
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        runner = ShortRun(
            namespace(), directory.name, "6000.0.0f1",
            now=clock.now, sleep=clock.sleep, adb=phone.adb, follow_logcat=False, poll_interval=0,
            echo=False,
        )
        phone.run = runner
        with patch("run.run_media_check", return_value=(0, "checking media\npass media")) as check:
            self.assertEqual(runner.gate("S2mute", 0, 0, 12), 0)
        self.assertEqual(check.call_args.args[1], ["audio", "video"])
        self.assertEqual(check.call_args.args[2], 12)
        runner.cleanup()

    def test_poll_ios_waits_for_newline_before_consuming_partial_line(self):
        clock = Clock()
        phone = Phone(clock)
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        snapshots = [
            "[12/18/2026 4:00:01 PM] ADBTEST event name=hook",
            "[12/18/2026 4:00:01 PM] ADBTEST event name=hook-ready\n"
            "[12/18/2026 4:00:04 PM] ADBTEST remote user=android-user session=sessA audio=1",
            "[12/18/2026 4:00:01 PM] ADBTEST event name=hook-ready\n"
            "[12/18/2026 4:00:04 PM] ADBTEST remote user=android-user session=sessA audio=1 "
            "video=1 audioTrack=1 videoTrack=1 audioEnabled=1 videoEnabled=1 videoPausedByServer=0\n",
        ]
        index = [0]

        def copy_ios(dest):
            dest.write_text(snapshots[index[0]], encoding="utf-8")
            index[0] += 1
            return CompletedProcess(["copy"], 0, "", "")

        runner = ShortRun(
            namespace(), directory.name, "6000.0.0f1",
            now=clock.now, sleep=clock.sleep, adb=phone.adb, copy_ios=copy_ios,
            follow_logcat=False, poll_interval=0, echo=False,
        )
        self.addCleanup(runner.cleanup)
        self.assertTrue(runner.poll_ios())
        self.assertEqual(runner.ios_seen, 0)
        self.assertEqual(runner.logs.snapshot(), [])

        self.assertTrue(runner.poll_ios())
        items = runner.logs.snapshot()
        self.assertEqual(len(items), 1)
        self.assertEqual(items[0]["fields"].get("name"), "hook-ready")
        self.assertIsNone(runner.logs.latest("ios", "remote"))

        self.assertTrue(runner.poll_ios())
        items = runner.logs.snapshot()
        self.assertEqual(len(items), 2)
        remote = runner.logs.latest("ios", "remote")
        self.assertTrue(flags_ok(remote, 1, 1))

    def test_stop_captures_joins_readers_before_closing_log_files(self):
        clock = Clock()
        phone = Phone(clock)
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        args = namespace()
        args.ios_udid = "ios-udid"

        class BufferedStream:
            def __init__(self, final_line):
                self.final_line = final_line
                self.stopped = threading.Event()
                self.closed = False

            def __iter__(self):
                self.stopped.wait(timeout=2)
                # Simulate a line still buffered in the pipe when terminate() returns.
                time.sleep(0.05)
                yield self.final_line

            def close(self):
                self.closed = True

        class FakeProc:
            def __init__(self, final_line):
                self.stdout = BufferedStream(final_line)
                self._rc = None

            def poll(self):
                return self._rc

            def terminate(self):
                self._rc = -15
                self.stdout.stopped.set()

            def wait(self, timeout=None):
                del timeout
                return self._rc

            def kill(self):
                self._rc = -9
                self.stdout.stopped.set()

        android_proc = FakeProc("12-18 16:00:05.000 I/Unity: ADBTEST local call=c state=Joined session=s1\n")
        syslog_proc = FakeProc("StreamChatVideoSDK: ADBTEST event name=syslog-tail\n")
        procs = [android_proc, syslog_proc]
        runner = ShortRun(
            args, directory.name, "6000.0.0f1",
            now=clock.now, sleep=clock.sleep, adb=phone.adb, follow_logcat=True,
            poll_interval=0, echo=False,
        )
        runner.adb_bin = "adb"
        exceptions = []
        previous_hook = threading.excepthook
        threading.excepthook = exceptions.append
        try:
            with patch("short_mode.subprocess.Popen", side_effect=procs), \
                    patch("short_mode.shutil.which", return_value="/usr/bin/idevicesyslog"):
                runner.start_android()
                runner.start_syslog()
            threads = list(runner.reader_threads)
            self.assertEqual(len(threads), 2)
            runner.cleanup()
        finally:
            threading.excepthook = previous_hook

        self.assertEqual(exceptions, [])
        for thread in threads:
            self.assertFalse(thread.is_alive())
        self.assertTrue(android_proc.stdout.closed)
        self.assertTrue(syslog_proc.stdout.closed)
        self.assertIn("ADBTEST local call=c state=Joined session=s1",
                      runner.android_path.read_text(encoding="utf-8"))
        self.assertIn("ADBTEST event name=syslog-tail",
                      runner.syslog_path.read_text(encoding="utf-8"))

    def make_runner(self, args=None, adb=None, copy_ios=None):
        clock = Clock()
        phone = Phone(clock)
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        runner = ShortRun(
            args or namespace(), directory.name, "6000.0.0f1",
            now=clock.now, sleep=clock.sleep, adb=adb or phone.adb,
            copy_ios=copy_ios or phone.copy_ios, follow_logcat=False,
            seed_android=phone.seed, poll_interval=0, echo=False,
        )
        phone.run = runner
        self.addCleanup(runner.cleanup)
        return clock, phone, runner

    def test_forced_rejoin_ignores_stale_pre_leave_joined_lines(self):
        args = namespace()
        args.call_id = "fresh1"
        clock, phone, runner = self.make_runner(args=args)
        runner.logs.add("android", phone.local_line(), clock.now())
        runner.logs.add(
            "ios",
            "[12/18/2026 4:00:03 PM] ADBTEST remote user=android-user session=sessA audio=1 "
            "video=1 audioTrack=1 videoTrack=1 audioEnabled=1 videoEnabled=1 videoPausedByServer=0",
            clock.now(),
        )
        runner.logs.user = "android-user"
        runner.observer_command = lambda *parts: None
        polls = {"n": 0}

        def copy_ios(dest):
            polls["n"] += 1
            if polls["n"] >= 4:
                phone.state["session"] = "sessB"
            phone.add_ios(phone.remote_line())
            dest.write_text("".join(phone.blob), encoding="utf-8")
            if polls["n"] >= 4:
                runner.logs.add("android", phone.local_line(), clock.now())
            return CompletedProcess(["copy"], 0, "", "")

        runner.copy_ios_fn = copy_ios
        runner.ensure_joined()
        self.assertGreaterEqual(polls["n"], 4)
        self.assertEqual(runner.logs.local()["fields"].get("session"), "sessB")
        self.assertIn("leave", phone.commands)
        self.assertTrue(any(command.startswith("join fresh1") for command in phone.commands))

    def test_already_joined_requires_a_live_heartbeat(self):
        clock, phone, runner = self.make_runner()
        stale = clock.now() - 30
        runner.logs.add("android", phone.local_line(), stale)
        runner.logs.add(
            "ios",
            "[12/18/2026 4:00:03 PM] ADBTEST remote user=android-user session=sessA audio=1 "
            "video=1 audioTrack=1 videoTrack=1 audioEnabled=1 videoEnabled=1 videoPausedByServer=0",
            stale,
        )
        runner.logs.user = "android-user"
        runner.observer_command = lambda *parts: None
        live = {"on": False}
        original_adb = phone.adb

        def adb(*args, timeout=25):
            result = original_adb(*args, timeout=timeout)
            if args and args[0] == "shell" and "printf" in str(args[1]) and " join " in str(args[1]):
                live["on"] = True
                phone.state["session"] = "sessB"
            return result

        def copy_ios(dest):
            if live["on"]:
                phone.add_ios(phone.remote_line())
                runner.logs.add("android", phone.local_line(), clock.now())
            dest.write_text("".join(phone.blob), encoding="utf-8")
            return CompletedProcess(["copy"], 0, "", "")

        runner.adb_fn = adb
        runner.copy_ios_fn = copy_ios
        runner.ensure_joined()
        self.assertTrue(any(command.startswith("join ") for command in phone.commands))

    def test_ios_observer_command_timeout_becomes_stop_run(self):
        _, _, runner = self.make_runner()
        with patch("run.Device.command", side_effect=Stop("iOS: no action acknowledgement")):
            with self.assertRaises(StopRun) as raised:
                runner.observer_command("leave")
        self.assertEqual(raised.exception.verdict, "inconclusive")
        self.assertIn("no action acknowledgement", raised.exception.detail)


class RuleTests(unittest.TestCase):
    def make_runner(self, args=None, adb=None, copy_ios=None):
        clock = Clock()
        phone = Phone(clock)
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        runner = ShortRun(
            args or namespace(), directory.name, "6000.0.0f1",
            now=clock.now, sleep=clock.sleep, adb=adb or phone.adb,
            copy_ios=copy_ios or phone.copy_ios, follow_logcat=False,
            seed_android=phone.seed, poll_interval=0, echo=False,
        )
        phone.run = runner
        self.addCleanup(runner.cleanup)
        return clock, phone, runner

    def test_flags_and_pause_samples(self):
        remote = {"fields": {"audio": "1", "video": "1", "audioTrack": "1", "videoTrack": "1",
                             "audioEnabled": "1", "videoEnabled": "1", "videoPausedByServer": "0"}}
        self.assertTrue(flags_ok(remote, 1, 1))
        remote["fields"]["videoTrack"] = "0"
        self.assertFalse(flags_ok(remote, 1, 1))
        self.assertTrue(flags_ok({"fields": {"audio": "0", "video": "0"}}, 0, 0))
        base = datetime.datetime(2026, 12, 18, 16, 0, 0)
        items = []
        for index, video in enumerate(("0", "0", "1")):
            items.append({
                "source": "ios", "kind": "remote", "seq": index + 1,
                "stamp": base + datetime.timedelta(seconds=3 * index),
                "fields": {"user": "android-user", "audio": "1", "video": video},
            })
        marker = {"seq": 0}
        self.assertEqual(pause_samples(items, "android-user", marker), "ok")
        items[0]["fields"]["audio"] = "0"
        self.assertEqual(pause_samples(items, "android-user", marker), "audio-dropped")

    def test_log_buffer_drops_unrelated_lines(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        android = open(directory.name + "/android.log", "w", buffering=1)
        ios = open(directory.name + "/ios.log", "w", buffering=1)
        self.addCleanup(android.close)
        self.addCleanup(ios.close)
        logs = LogBuffer(android, ios)
        self.assertIsNone(logs.add("android", "Unity: secret-token=abc", 1))
        logs.add("android", "ADBTEST local call=c state=Joined session=a audio=1", 1)
        logs.add("ios", "secret-token=abc", 1)
        logs.add("ios", "[12/18/2026 4:00:03 PM] ADBTEST remote user=u session=a audio=1 video=1", 2)
        android.flush()
        ios.flush()
        with open(directory.name + "/android.log", encoding="utf-8") as android_log, \
                open(directory.name + "/ios.log", encoding="utf-8") as ios_log:
            android_text = android_log.read()
            ios_text = ios_log.read()
        self.assertNotIn("secret-token", android_text)
        self.assertNotIn("secret-token", ios_text)
        self.assertIn("ADBTEST local", android_text)
        self.assertIn("ADBTEST remote", ios_text)

    def test_android_hook_ready_survives_a_wrapped_logcat(self):
        clock, phone, runner = self.make_runner()
        runner.follow_logcat = True

        def adb(*args, timeout=25):
            del timeout
            if args and args[0] == "shell" and "adbtest-events" in args[1]:
                return CompletedProcess(
                    args, 0, "[12/18/2026 4:00:01 PM] ADBTEST event name=hook-ready\n", "",
                )
            if args and args[0] == "logcat" and "-d" in args:
                return CompletedProcess(args, 0, "12-18 16:10:00.000 I/Unity: ADBTEST local call=c\n", "")
            return phone.adb(*args)

        runner.adb_fn = adb
        line = runner.android_hook_line()
        self.assertIn("hook-ready", line)
        self.assertTrue(any(item["fields"].get("name") == "hook-ready" for item in runner.logs.snapshot()))

    def test_poll_android_reads_offline_from_the_events_file(self):
        clock, phone, runner = self.make_runner()
        runner.follow_logcat = True
        blob = [
            "[12/18/2026 4:00:01 PM] ADBTEST event name=hook-ready\n",
            "[12/18/2026 4:00:23 PM] ADBTEST local call=c state=Offline session=sessA "
            "audioWanted=0 videoWanted=1 audio=0 video=1 paused=0\n",
        ]

        def adb(*args, timeout=25):
            del timeout
            if args and args[0] == "shell" and "adbtest-events" in args[1]:
                return CompletedProcess(args, 0, "".join(blob), "")
            return phone.adb(*args)

        runner.adb_fn = adb
        t0 = clock.now()
        self.assertTrue(runner.poll_android())
        self.assertTrue(runner.logs.offline_since(t0))
        self.assertEqual(runner.logs.local()["fields"].get("state"), "Offline")

    def test_short_ios_poll_skips_under_half_second_and_polls_under_five(self):
        _, _, runner = self.make_runner()
        copied = []

        def copy_ios(dest):
            copied.append(dest)
            dest.write_text("", encoding="utf-8")
            return CompletedProcess(["copy"], 0, "", "")

        runner.copy_ios_fn = copy_ios
        self.assertTrue(runner.poll_ios(force=True, budget=0.4))
        self.assertEqual(copied, [])
        self.assertTrue(runner.poll_ios(force=True, budget=4))
        self.assertEqual(len(copied), 1)
        self.assertEqual(runner.copy_failures, 0)

    def test_budget_truncated_ios_poll_timeout_does_not_increment_copy_failures(self):
        from subprocess import TimeoutExpired
        clock, _, runner = self.make_runner()

        def timeout_copy(dest):
            del dest
            raise TimeoutExpired(["devicectl"], 5)

        runner.copy_ios_fn = timeout_copy
        t0 = clock.now()
        self.assertFalse(runner.poll_ios(force=True, budget=3.0))
        self.assertEqual(runner.copy_failures, 0)
        self.assertEqual(clock.now(), t0)

        self.assertFalse(runner.poll_ios(force=True, budget=5.0))
        self.assertEqual(runner.copy_failures, 1)
        self.assertEqual(clock.now(), t0 + 1.0)

    def test_empty_android_events_does_not_mute_logcat_and_error_clears_flag(self):
        _, phone, runner = self.make_runner()
        runner.follow_logcat = True
        responses = iter([
            CompletedProcess(["adb"], 0, "", ""),
            CompletedProcess(["adb"], 0, "ADBTEST event name=hook-ready\n", ""),
            CompletedProcess(["adb"], 1, "", "No such file"),
        ])

        def adb(*args, timeout=25):
            del timeout
            if args and args[0] == "shell" and "adbtest-events" in args[1]:
                return next(responses)
            return phone.adb(*args)

        runner.adb_fn = adb
        self.assertTrue(runner.poll_android())
        self.assertFalse(runner.android_events_ok)
        runner._read_android(io.StringIO("12-18 16:00:01.000 I/Unity: ADBTEST local call=c state=Joined session=s1\n"))
        self.assertIsNotNone(runner.logs.local())

        self.assertTrue(runner.poll_android())
        self.assertTrue(runner.android_events_ok)

        self.assertFalse(runner.poll_android())
        self.assertFalse(runner.android_events_ok)

    def test_fail_if_command_failed_polls_android_before_checking(self):
        from short_mode import StopRun
        clock, phone, runner = self.make_runner()
        runner.follow_logcat = True
        runner.android_events_ok = True
        t0 = clock.now()

        def adb(*args, timeout=25):
            del timeout
            if args and args[0] == "shell" and "adbtest-events" in args[1]:
                return CompletedProcess(
                    args, 0,
                    "ADBTEST event name=command-failed cmd=audio error=not-joined\n",
                    "",
                )
            return phone.adb(*args)

        runner.adb_fn = adb
        with self.assertRaises(StopRun) as raised:
            runner.fail_if_command_failed("M7", "sessA", t0)
        self.assertEqual(raised.exception.verdict, "fail")
        self.assertIn("command-failed", raised.exception.detail)

    def test_launch_players_timeout_does_not_abort_hook_recovery(self):
        from subprocess import TimeoutExpired
        clock = Clock()
        phone = Phone(clock)
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)

        def adb(*args, timeout=25):
            del timeout
            if args and args[0] == "shell" and "adbtest-events" in args[1]:
                return CompletedProcess(args, 0, "", "")
            if args and args[0] == "shell" and "force-stop" in args[1]:
                phone.shells.append(args[1])
                return CompletedProcess(args, 0, "", "")
            if args and args[0] == "logcat":
                return CompletedProcess(args, 0, "", "")
            return phone.adb(*args)

        runner = ShortRun(
            namespace(), directory.name, "6000.0.0f1",
            now=clock.now, sleep=clock.sleep, adb=adb, copy_ios=phone.copy_ios,
            follow_logcat=False, seed_android=phone.seed, poll_interval=0, echo=False,
        )
        phone.run = runner
        with patch("short_mode.subprocess.run", side_effect=TimeoutExpired(["xcrun"], 20)):
            self.assertEqual(runner.run(), 1)
        host = runner.host_path.read_text(encoding="utf-8")
        self.assertIn("ios launch failed: TimeoutExpired", host)
        self.assertIn("STOPPED verdict=fail android hook-ready missing", host)
        self.assertTrue(any("force-stop" in cmd for cmd in phone.shells))

    def test_finish_gate_polls_android_events(self):
        _, _, runner = self.make_runner()
        calls = []
        runner.poll_android = lambda: calls.append("android") or True
        runner.poll_ios = lambda force=False, budget=None: calls.append(("ios", force)) or True
        runner.finish_gate("P6", "s1", 0, 1, 1)
        self.assertEqual(calls, ["android", ("ios", True)])

    def test_missing_android_hook_force_stops_then_fails(self):
        clock = Clock()
        phone = Phone(clock)
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)

        def adb(*args, timeout=25):
            del timeout
            if args and args[0] == "shell" and "adbtest-events" in args[1]:
                return CompletedProcess(args, 0, "", "")
            if args and args[0] == "shell" and "force-stop" in args[1]:
                phone.shells.append(args[1])
                return CompletedProcess(args, 0, "", "")
            if args and args[0] == "logcat":
                return CompletedProcess(args, 0, "", "")
            return phone.adb(*args)

        runner = ShortRun(
            namespace(), directory.name, "6000.0.0f1",
            now=clock.now, sleep=clock.sleep, adb=adb, copy_ios=phone.copy_ios,
            follow_logcat=False, seed_android=phone.seed, poll_interval=0, echo=False,
        )
        phone.run = runner
        with patch("short_mode.subprocess.run", return_value=CompletedProcess(["xcrun"], 0, "", "")):
            self.assertEqual(runner.run(), 1)
        host = runner.host_path.read_text(encoding="utf-8")
        self.assertIn("android hook-ready missing", host)
        self.assertTrue(any("force-stop" in cmd for cmd in phone.shells))


class CliTests(unittest.TestCase):
    def test_short_mode_delegates_and_rejects_the_check_only_flags(self):
        good = ["run.py", "--mode", "short", "--android", "phone", "--package", "example",
                "--ios", "observer", "--bundle", "example"]
        with patch("sys.argv", good), patch("short_mode.execute", return_value=0) as short, \
                patch("run.Stress.execute") as execute:
            self.assertEqual(main(), 0)
        short.assert_called_once()
        execute.assert_not_called()

        rejected = good + ["--check-only"]
        with patch("sys.argv", rejected), patch("sys.stderr", io.StringIO()), self.assertRaises(SystemExit):
            main()

    def test_short_mode_accepts_a_second_android_observer(self):
        args = ["run.py", "--mode", "short", "--android", "actor", "--package", "example",
                "--observer-android", "peer", "--call-id", "fresh1"]
        with patch("sys.argv", args), patch("short_mode.execute", return_value=0) as short:
            self.assertEqual(main(), 0)
        parsed = short.call_args.args[0]
        self.assertEqual(parsed.observer_android, "peer")
        self.assertEqual(parsed.call_id, "fresh1")
        self.assertIsNone(parsed.ios)

    def test_join_only_prints_the_call_id(self):
        args = ["run.py", "--android", "actor", "--package", "example",
                "--ios", "observer", "--bundle", "example", "--join-only"]
        with patch("sys.argv", args), patch("run.ensure_joined", return_value="sabc1234"), \
                patch("builtins.print") as printed:
            self.assertEqual(main(), 0)
        printed.assert_any_call("sabc1234", flush=True)


if __name__ == "__main__":
    unittest.main()
