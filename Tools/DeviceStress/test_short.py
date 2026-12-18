import datetime
import io
import re
import tempfile
import unittest
from subprocess import CompletedProcess
from types import SimpleNamespace
from unittest.mock import patch

from short_mode import LogBuffer, ShortRun, flags_ok, pause_samples
from run import main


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
        stimulus=None, ios_udid=None, ios_log="unity_session_logs_43534.txt", unity=None,
        check_only=False, muted=[], settle_seconds=60, repeats=10, soak_minutes=15,
        ios_network=None, log_dir=None,
    )


class Phone:
    """Scripted Android and iOS probes. Joined is delayed until the radio has been back for 1s."""

    def __init__(self, clock, fail_first_airplane=False):
        self.clock = clock
        self.fail_first_airplane = fail_first_airplane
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
        self.stamp_at = 0
        self.base = datetime.datetime(2026, 12, 18, 16, 0, 0)

    def stamp(self):
        self.stamp_at += 3
        moment = self.base + datetime.timedelta(seconds=self.stamp_at)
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

    def remote_line(self):
        audio = "1" if self.state["paused"] else self.state["audio"]
        video = "0" if self.state["paused"] else self.state["video"]
        return (
            "%s ADBTEST remote user=android-user session=%s audio=%s video=%s "
            "audioTrack=1 videoTrack=1 audioEnabled=1 videoEnabled=1 videoPausedByServer=0"
            % (self.stamp(), self.state["session"], audio, video)
        )

    def push_local(self):
        self.run.logs.add("android", self.local_line(), self.clock.now())

    def flush_joined(self):
        join_at = self.state["join_at"]
        if join_at is not None and self.clock.now() >= join_at:
            self.state["offline"] = False
            self.state["join_at"] = None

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
                if not (self.fail_first_airplane and self.airplane_enables == 1):
                    self.go_offline()
                return CompletedProcess(args, 0, "", "")
            if re.search(r"\bsvc (wifi|data) disable\b", cmd):
                self.go_offline()
                return CompletedProcess(args, 0, "", "")
            if "airplane-mode disable" in cmd or re.search(r"\bsvc (wifi|data) enable\b", cmd):
                self.schedule_online()
                return CompletedProcess(args, 0, "", "")
            if "KEYCODE_HOME" in cmd:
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
            return CompletedProcess(args, 0, "", "")
        if args and args[0] == "logcat" and "-d" in args:
            return CompletedProcess(
                args, 0,
                "secret-token=do-not-keep\n12-18 16:00:00.000 I/Unity: ADBTEST event name=hook-ready\n",
                "",
            )
        return CompletedProcess(args, 0, "", "")

    def copy_ios(self, dest):
        self.flush_joined()
        self.push_local()
        self.add_ios(self.remote_line())
        if self.state["paused"]:
            self.add_ios(self.remote_line())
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


class RuleTests(unittest.TestCase):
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


if __name__ == "__main__":
    unittest.main()
