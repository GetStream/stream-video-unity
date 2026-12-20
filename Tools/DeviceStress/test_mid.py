import io
import signal
import tempfile
import unittest
from pathlib import Path
from subprocess import CalledProcessError, TimeoutExpired
from unittest.mock import patch

from run import main
from short_mode import ShortRun
from test_short import Clock, Phone, namespace


def steps_in(host):
    found = []
    for line in host.splitlines():
        if " step=" not in line or " verdict=" not in line:
            continue
        step = line.split(" step=", 1)[1].split(" ", 1)[0]
        found.append(step)
    return found


class MidRunTests(unittest.TestCase):
    def run_mode(self, mode, always_rejoin=False, media=None, cap=None, pause_delay=0):
        clock = Clock()
        phone = Phone(clock, always_rejoin=always_rejoin, pause_delay=pause_delay)
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        calls = []

        def default_media(step, want_audio, want_video, seconds):
            calls.append((step, want_audio, want_video, seconds))
            return 0

        runner = ShortRun(
            namespace(), directory.name, "6000.0.0f1",
            now=clock.now, sleep=clock.sleep, adb=phone.adb, copy_ios=phone.copy_ios,
            media=media or default_media, follow_logcat=False, seed_android=phone.seed,
            poll_interval=0, echo=False, mode=mode,
        )
        if cap is not None:
            runner.mode_cap_s = cap
        phone.run = runner
        code = runner.run()
        host = runner.host_path.read_text(encoding="utf-8")
        return code, phone, host, calls, runner

    def test_mid_runs_preflight_then_m1_through_m8(self):
        code, phone, host, calls, runner = self.run_mode("mid")
        self.assertEqual(code, 0, host[-2500:])
        self.assertTrue(host.startswith("mode=mid radio=airplane cycle=20261216 unity=6000.0.0f1 "))
        self.assertEqual(runner.mode_cap_s, 30 * 60)
        steps = steps_in(host)
        for required in (
            "P1", "P2", "P3", "P4", "P5", "P6", "P7", "P8", "P8b", "P9",
            "M1-3s-1", "M1-3s-2", "M1-3s-3", "M1-8s-1", "M1-8s-2",
            "M1-20s", "M1-20s-healthy", "M1-45s", "M1-45s-healthy",
            "M2-r1", "M2-r2", "M2-r3", "M2-r4", "M2-r5", "M2-r6", "M2-r7", "M2-r8",
            "M3-mute", "M3-mute-healthy", "M3-unmute", "M3-unmute-healthy",
            "M4-10s-1", "M4-10s-2", "M4-30s", "M4-30s-mute",
            "M5a", "M5b", "M5c", "M5d", "M5e",
            "M6a", "M6b", "M6c", "M7", "M8", "M8-final",
        ):
            self.assertIn(required, steps, required)
        self.assertNotIn("M3-90s", steps)
        self.assertNotIn("M4-60s", steps)
        self.assertNotIn("L4", steps)
        self.assertNotIn("L5", steps)
        self.assertLess(steps.index("P9"), steps.index("M1-3s-1"))
        self.assertLess(steps.index("M1-45s-healthy"), steps.index("M2-r1"))
        self.assertLess(steps.index("M7"), steps.index("M8"))
        self.assertIn("M7 cycles=8 flips=4", host)
        self.assertEqual(phone.commands.count("flip-camera"), 1 + 2 + 4)
        muted = [item for item in calls if item[1] == 0 or item[2] == 0]
        self.assertTrue(muted)
        self.assertTrue(any(item[0].startswith("M2-r2") or item[0] == "M2-r2" for item in calls))
        self.assertIn("later modes were not run", host)
        self.assertNotIn("secret-token", host)

    def test_full_and_long_share_the_long_step_list(self):
        code_full, _, host_full, _, runner_full = self.run_mode("full")
        code_long, _, host_long, _, runner_long = self.run_mode("long")
        self.assertEqual(code_full, 0, host_full[-2500:])
        self.assertEqual(code_long, 0, host_long[-2500:])
        self.assertTrue(host_full.startswith("mode=long "))
        self.assertTrue(host_long.startswith("mode=long "))
        self.assertEqual(runner_full.mode_cap_s, 60 * 60)
        self.assertEqual(runner_long.mode_cap_s, 60 * 60)
        self.assertEqual(steps_in(host_full), steps_in(host_long))
        steps = steps_in(host_full)
        self.assertIn("M3-90s", steps)
        self.assertIn("M3-90s-healthy", steps)
        self.assertIn("M4-60s", steps)
        self.assertIn("L4", steps)
        self.assertIn("L5", steps)
        self.assertIn("M7 cycles=20 flips=10", host_full)
        self.assertLess(steps.index("M3-unmute-healthy"), steps.index("M3-90s"))
        self.assertLess(steps.index("M4-30s-mute"), steps.index("M4-60s"))
        self.assertLess(steps.index("M8-final"), steps.index("L4"))
        self.assertLess(steps.index("L4"), steps.index("L5"))
        self.assertTrue(any(step.startswith("L5-1-") for step in steps))

    def test_long_skips_the_90s_cut_after_a_rejoin(self):
        code, _, host, _, _ = self.run_mode("long", always_rejoin=True)
        self.assertEqual(code, 0, host[-2500:])
        self.assertIn("skip M3-90s because a long cut already rejoined", host)
        self.assertNotIn("M3-90s", steps_in(host))
        self.assertIn("L4", steps_in(host))

    def test_mid_cap_finishes_the_open_settle_and_stops(self):
        code, phone, host, _, _ = self.run_mode("mid", cap=20)
        self.assertEqual(code, 0, host[-2000:])
        self.assertIn("mode-cap stop before", host)
        self.assertIn("mid run stopped at the 30 minute cap", host)
        self.assertIn("step=cap verdict=pass", host)
        self.assertIn("audio 1", phone.commands)
        self.assertIn("video 1", phone.commands)
        self.assertNotIn("M8-final", steps_in(host))

    def test_copy_session_log_times_out_and_kills_the_process_group(self):
        clock = Clock()
        phone = Phone(clock)
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        runner = ShortRun(
            namespace(), directory.name, "6000.0.0f1",
            now=clock.now, sleep=clock.sleep, adb=phone.adb, follow_logcat=False,
            poll_interval=0, echo=False, mode="mid",
        )
        self.addCleanup(runner.cleanup)

        class HungProc:
            pid = 4242
            args = ["xcrun"]
            returncode = None

            def communicate(self, timeout=None):
                self.timeout = timeout
                raise TimeoutExpired(self.args, timeout)

            def wait(self, timeout=None):
                del timeout
                return -9

        hung = HungProc()
        dest = directory.name + "/ios-poll.txt"
        with patch("run.subprocess.Popen", return_value=hung) as popen, \
                patch("run.os.killpg") as killpg, \
                patch("run.time.sleep"):
            with self.assertRaises(TimeoutExpired):
                runner.copy_session_log(dest)
        self.assertLessEqual(hung.timeout, 32)
        self.assertGreater(hung.timeout, 30)
        self.assertTrue(popen.call_args.kwargs.get("start_new_session"))
        self.assertIn("Documents/adbtest-events", popen.call_args.args[0])
        self.assertIn("--timeout", popen.call_args.args[0])
        self.assertEqual(popen.call_count, 3)
        self.assertEqual(killpg.call_count, 3)
        killpg.assert_called_with(4242, signal.SIGKILL)

    def test_missing_events_file_falls_back_to_the_session_log(self):
        clock = Clock()
        phone = Phone(clock)
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        runner = ShortRun(
            namespace(), directory.name, "6000.0.0f1",
            now=clock.now, sleep=clock.sleep, adb=phone.adb, follow_logcat=False,
            poll_interval=0, echo=False, mode="mid",
        )
        self.addCleanup(runner.cleanup)
        dest = Path(directory.name) / "ios-poll.txt"
        calls = []

        def fake_copy(device, bundle, source, dest_path, write=False, timeout=10, **kwargs):
            del device, bundle, write, timeout, kwargs
            calls.append(source)
            if source.endswith("adbtest-events"):
                raise CalledProcessError(1, ["copy"], "", "missing")
            Path(dest_path).write_text("[12/18/2026 4:00:01 PM] ADBTEST event name=hook-ready\n", encoding="utf-8")
            from subprocess import CompletedProcess
            return CompletedProcess(["copy"], 0, "", "")

        with patch("run.copy_ios_container", side_effect=fake_copy):
            runner.copy_session_log(dest)
            self.assertTrue(runner.poll_ios())
        self.assertEqual(
            calls,
            [
                "Documents/adbtest-events",
                "Documents/unity_session_logs_43534.txt",
                "Documents/unity_session_logs_43534.txt",
            ],
        )
        self.assertEqual(runner.ios_log_name, "unity_session_logs_43534.txt")
        self.assertTrue(any(item["fields"].get("name") == "hook-ready" for item in runner.logs.snapshot()))

    def test_m5d_radio_cut_is_eight_seconds_from_offline(self):
        code, phone, host, _, _ = self.run_mode("mid", pause_delay=3)
        self.assertEqual(code, 0, host[-2000:])
        cuts = []
        pending = None
        saw_home = False
        for when, kind in phone.radio_events:
            if kind == "off":
                pending = when
                saw_home = False
            elif kind == "home" and pending is not None:
                saw_home = True
            elif kind == "on" and pending is not None and saw_home:
                cuts.append(when - pending)
                pending = None
                saw_home = False
        self.assertGreaterEqual(len(cuts), 2, cuts)
        m5b, m5d = cuts[0], cuts[1]
        self.assertGreaterEqual(m5b, 11)
        self.assertGreaterEqual(m5d, 8)
        self.assertLess(m5d, 9)

    def test_media_gate_receives_mute_flags_for_intentional_m2_mutes(self):
        seen = []

        def media(step, want_audio, want_video, seconds):
            seen.append((step, want_audio, want_video))
            return 0

        code, _, host, _, _ = self.run_mode("mid", media=media)
        self.assertEqual(code, 0, host[-2000:])
        self.assertIn(("M2-r2", 0, 1), seen)
        self.assertIn(("M2-r3", 1, 0), seen)
        self.assertIn(("M2-r5", 0, 0), seen)

    def test_later_events_copy_error_does_not_replay_the_session_log(self):
        clock = Clock()
        phone = Phone(clock)
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        runner = ShortRun(
            namespace(), directory.name, "6000.0.0f1",
            now=clock.now, sleep=clock.sleep, adb=phone.adb, follow_logcat=False,
            poll_interval=0, echo=False, mode="mid",
        )
        self.addCleanup(runner.cleanup)
        runner.ios_seen = 12
        runner.ios_events_copied = True
        dest = Path(directory.name) / "ios-poll.txt"
        calls = []

        def fake_copy(device, bundle, source, dest_path, write=False, timeout=10, **kwargs):
            del device, bundle, dest_path, write, timeout, kwargs
            calls.append(source)
            raise CalledProcessError(1, ["copy"], "", "transient")

        with patch("run.copy_ios_container", side_effect=fake_copy):
            with self.assertRaises(CalledProcessError):
                runner.copy_session_log(dest)
        self.assertEqual(calls, ["Documents/adbtest-events"])
        self.assertEqual(runner.ios_log_name, "adbtest-events")
        self.assertEqual(runner.ios_seen, 12)

    def test_rewritten_events_file_is_reread_after_it_regrows(self):
        clock = Clock()
        phone = Phone(clock)
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        snapshots = [
            "[12/18/2026 4:00:01 PM] ADBTEST event name=hook-ready\n"
            "[12/18/2026 4:00:02 PM] ADBTEST remote user=android-user session=sessA audio=1 "
            "video=1 audioTrack=1 videoTrack=1 audioEnabled=1 videoEnabled=1 videoPausedByServer=0\n",
            "[12/18/2026 4:10:01 PM] ADBTEST event name=hook-ready\n"
            "[12/18/2026 4:10:02 PM] ADBTEST event name=participant-joined user=android-user session=sessB\n"
            "[12/18/2026 4:10:03 PM] ADBTEST remote user=android-user session=sessB audio=1 "
            "video=1 audioTrack=1 videoTrack=1 audioEnabled=1 videoEnabled=1 videoPausedByServer=0\n",
        ]
        index = [0]

        def copy_ios(dest):
            dest.write_text(snapshots[min(index[0], len(snapshots) - 1)], encoding="utf-8")
            index[0] += 1
            from subprocess import CompletedProcess
            return CompletedProcess(["copy"], 0, "", "")

        runner = ShortRun(
            namespace(), directory.name, "6000.0.0f1",
            now=clock.now, sleep=clock.sleep, adb=phone.adb, copy_ios=copy_ios,
            follow_logcat=False, poll_interval=0, echo=False, mode="mid",
        )
        self.addCleanup(runner.cleanup)
        self.assertTrue(runner.poll_ios())
        self.assertEqual(runner.logs.latest("ios", "remote")["fields"].get("session"), "sessA")
        self.assertTrue(runner.poll_ios())
        names = [item["fields"].get("name") for item in runner.logs.snapshot() if item["kind"] == "event"]
        self.assertIn("participant-joined", names)
        self.assertEqual(runner.logs.latest("ios", "remote")["fields"].get("session"), "sessB")

    def test_leave_wait_copy_outage_is_inconclusive(self):
        clock = Clock()
        phone = Phone(clock)
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        runner = ShortRun(
            namespace(), directory.name, "6000.0.0f1",
            now=clock.now, sleep=clock.sleep, adb=phone.adb, copy_ios=phone.copy_ios,
            follow_logcat=False, seed_android=phone.seed, poll_interval=0, echo=False, mode="mid",
        )
        self.addCleanup(runner.cleanup)
        phone.run = runner
        phone.seed()
        self.assertTrue(runner.poll_ios())
        runner.logs.lock_user()

        def failing_copy(dest):
            del dest
            raise CalledProcessError(7000, ["copy"], "", "CoreDeviceError 7000")

        runner.copy_ios_fn = failing_copy
        from short_mode import StopRun
        with self.assertRaises(StopRun) as raised:
            runner.run_p8()
        self.assertEqual(raised.exception.verdict, "inconclusive")
        self.assertIn("ios copy stayed down", raised.exception.detail)

    def seeded_runner(self, copy_ios=None, media=None):
        clock = Clock()
        phone = Phone(clock)
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        runner = ShortRun(
            namespace(), directory.name, "6000.0.0f1",
            now=clock.now, sleep=clock.sleep, adb=phone.adb, copy_ios=copy_ios or phone.copy_ios,
            media=media, follow_logcat=False, seed_android=phone.seed, poll_interval=0, echo=False,
            mode="mid",
        )
        self.addCleanup(runner.cleanup)
        phone.run = runner
        phone.seed()
        self.assertTrue(runner.poll_ios())
        runner.logs.lock_user()
        return clock, phone, runner

    def test_leave_command_failed_stays_fail_when_ios_copy_is_down(self):
        _, phone, runner = self.seeded_runner()
        phone.fail_commands.add("leave")

        def failing_copy(dest):
            del dest
            raise CalledProcessError(7000, ["copy"], "", "CoreDeviceError 7000")

        runner.copy_ios_fn = failing_copy
        from short_mode import StopRun
        with self.assertRaises(StopRun) as raised:
            runner.run_p8()
        self.assertEqual(raised.exception.verdict, "fail")
        self.assertIn("command-failed", raised.exception.detail)
        self.assertNotIn("ios copy stayed down", raised.exception.detail)

    def test_pause_sample_copy_outage_is_inconclusive(self):
        _, _, runner = self.seeded_runner()

        def failing_copy(dest):
            del dest
            raise CalledProcessError(7000, ["copy"], "", "CoreDeviceError 7000")

        runner.copy_ios_fn = failing_copy
        from short_mode import StopRun
        with self.assertRaises(StopRun) as raised:
            runner.run_p5()
        self.assertEqual(raised.exception.verdict, "inconclusive")
        self.assertIn("ios copy stayed down", raised.exception.detail)

    def test_settle_does_not_fail_on_stale_remote_when_copy_is_down(self):
        def media(step, want_audio, want_video, seconds):
            del step, want_audio, want_video, seconds
            return 2

        _, phone, runner = self.seeded_runner(media=media)
        runner.logs.add(
            "ios",
            phone.remote_line().replace("videoTrack=1", "videoTrack=0"),
            runner.now(),
        )

        def failing_copy(dest):
            del dest
            raise CalledProcessError(7000, ["copy"], "", "CoreDeviceError 7000")

        runner.copy_ios_fn = failing_copy
        from short_mode import StopRun
        with self.assertRaises(StopRun) as raised:
            runner.settle("S1", 1, 1, "track", runner.now(), runner.current_session(), runner.mark_remote())
        self.assertEqual(raised.exception.verdict, "inconclusive")
        self.assertIn("ios copy stayed down", raised.exception.detail)

    def test_short_events_head_does_not_look_like_a_rewrite_when_the_file_grows(self):
        clock = Clock()
        phone = Phone(clock)
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        snapshots = [
            "[12/18/2026 4:00:01 PM] ADBTEST event name=hook-ready\n",
            "[12/18/2026 4:00:01 PM] ADBTEST event name=hook-ready\n"
            "[12/18/2026 4:00:02 PM] ADBTEST remote user=android-user session=sessA audio=1 "
            "video=1 audioTrack=1 videoTrack=1 audioEnabled=1 videoEnabled=1 videoPausedByServer=0\n",
        ]
        index = [0]

        def copy_ios(dest):
            dest.write_text(snapshots[min(index[0], len(snapshots) - 1)], encoding="utf-8")
            index[0] += 1
            from subprocess import CompletedProcess
            return CompletedProcess(["copy"], 0, "", "")

        runner = ShortRun(
            namespace(), directory.name, "6000.0.0f1",
            now=clock.now, sleep=clock.sleep, adb=phone.adb, copy_ios=copy_ios,
            follow_logcat=False, poll_interval=0, echo=False, mode="mid",
        )
        self.addCleanup(runner.cleanup)
        self.assertTrue(runner.poll_ios())
        self.assertTrue(runner.poll_ios())
        names = [item["fields"].get("name") for item in runner.logs.snapshot() if item["kind"] == "event"]
        self.assertEqual(names.count("hook-ready"), 1)
        self.assertEqual(runner.logs.latest("ios", "remote")["fields"].get("session"), "sessA")
        self.assertFalse(any("truncated" in line for line in runner.preamble))

    def test_shrunk_events_file_with_matching_prefix_is_not_replayed(self):
        clock = Clock()
        phone = Phone(clock)
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        first = (
            "[12/18/2026 4:00:01 PM] ADBTEST event name=hook-ready\n"
            "[12/18/2026 4:00:02 PM] ADBTEST remote user=android-user session=sessA audio=1 "
            "video=1 audioTrack=1 videoTrack=1 audioEnabled=1 videoEnabled=1 videoPausedByServer=0\n"
            "[12/18/2026 4:00:03 PM] ADBTEST event name=participant-left user=android-user session=sessA\n"
        )
        shrunk = first[:80]
        grown = first + "[12/18/2026 4:00:04 PM] ADBTEST event name=participant-joined user=android-user session=sessA\n"
        snapshots = [first, shrunk, grown]
        index = [0]

        def copy_ios(dest):
            dest.write_text(snapshots[min(index[0], len(snapshots) - 1)], encoding="utf-8")
            index[0] += 1
            from subprocess import CompletedProcess
            return CompletedProcess(["copy"], 0, "", "")

        runner = ShortRun(
            namespace(), directory.name, "6000.0.0f1",
            now=clock.now, sleep=clock.sleep, adb=phone.adb, copy_ios=copy_ios,
            follow_logcat=False, poll_interval=0, echo=False, mode="mid",
        )
        self.addCleanup(runner.cleanup)
        self.assertTrue(runner.poll_ios())
        seen = runner.ios_seen
        self.assertGreater(seen, len(shrunk))
        self.assertTrue(runner.poll_ios())
        self.assertEqual(runner.ios_seen, seen)
        self.assertFalse(any("truncated" in line for line in runner.preamble))
        names = [item["fields"].get("name") for item in runner.logs.snapshot() if item["kind"] == "event"]
        self.assertEqual(names.count("hook-ready"), 1)
        self.assertTrue(runner.poll_ios())
        names = [item["fields"].get("name") for item in runner.logs.snapshot() if item["kind"] == "event"]
        self.assertEqual(names.count("hook-ready"), 1)
        self.assertEqual(names.count("participant-joined"), 1)

    def test_empty_events_file_reset_is_reread(self):
        clock = Clock()
        phone = Phone(clock)
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        snapshots = [
            "[12/18/2026 4:00:01 PM] ADBTEST event name=hook-ready\n"
            "[12/18/2026 4:00:02 PM] ADBTEST remote user=android-user session=sessA audio=1 "
            "video=1 audioTrack=1 videoTrack=1 audioEnabled=1 videoEnabled=1 videoPausedByServer=0\n",
            "",
            "[12/18/2026 4:10:01 PM] ADBTEST event name=hook-ready\n"
            "[12/18/2026 4:10:02 PM] ADBTEST remote user=android-user session=sessB audio=1 "
            "video=1 audioTrack=1 videoTrack=1 audioEnabled=1 videoEnabled=1 videoPausedByServer=0\n",
        ]
        index = [0]

        def copy_ios(dest):
            dest.write_text(snapshots[min(index[0], len(snapshots) - 1)], encoding="utf-8")
            index[0] += 1
            from subprocess import CompletedProcess
            return CompletedProcess(["copy"], 0, "", "")

        runner = ShortRun(
            namespace(), directory.name, "6000.0.0f1",
            now=clock.now, sleep=clock.sleep, adb=phone.adb, copy_ios=copy_ios,
            follow_logcat=False, poll_interval=0, echo=False, mode="mid",
        )
        self.addCleanup(runner.cleanup)
        self.assertTrue(runner.poll_ios())
        self.assertEqual(runner.logs.latest("ios", "remote")["fields"].get("session"), "sessA")
        self.assertTrue(runner.poll_ios())
        self.assertTrue(any("truncated" in line for line in runner.preamble))
        self.assertTrue(runner.poll_ios())
        self.assertEqual(runner.logs.latest("ios", "remote")["fields"].get("session"), "sessB")

    def test_track_settle_runs_the_gate_before_a_slow_ios_copy(self):
        clock, phone, runner = self.seeded_runner()
        seen = []

        def media(step, want_audio, want_video, seconds):
            del step, want_audio, want_video
            seen.append(seconds)
            return 0

        def slow_copy(dest):
            clock.sleep(32)
            return phone.copy_ios(dest)

        runner.media_fn = media
        marker = runner.mark_remote()
        runner.copy_ios_fn = slow_copy
        runner.settle("S8", 1, 1, "track", runner.now(), runner.current_session(), marker)
        self.assertTrue(seen)
        self.assertGreaterEqual(seen[0], 9)

    def test_rejoin_settle_keeps_the_android_window_after_the_gate(self):
        def media(step, want_audio, want_video, seconds):
            del step, want_audio, want_video, seconds
            return 0

        clock, phone, runner = self.seeded_runner(media=media)
        session_before = runner.current_session()
        marker = runner.mark_remote()
        t0 = runner.now()
        phone.state["session"] = "sessB"

        def copy_ios(dest):
            phone.push_local()
            remote = phone.remote_line().replace("videoTrack=1", "videoTrack=0")
            dest.write_text(
                "[12/18/2026 4:00:01 PM] ADBTEST event name=hook-ready\n" + remote + "\n",
                encoding="utf-8",
            )
            from subprocess import CompletedProcess
            return CompletedProcess(["copy"], 0, "", "")

        runner.copy_ios_fn = copy_ios
        from short_mode import StopRun
        start = clock.now()
        with self.assertRaises(StopRun) as raised:
            runner.settle("S-rejoin", 1, 1, "radio", t0, session_before, marker)
        self.assertEqual(raised.exception.verdict, "fail")
        self.assertIn("deadline", raised.exception.detail)
        self.assertNotIn("safety-timeout", raised.exception.detail)
        self.assertLess(clock.now() - start, 90)

    def test_failing_settle_gate_polls_ios_once(self):
        def media(step, want_audio, want_video, seconds):
            del step, want_audio, want_video, seconds
            return 1

        _, _, runner = self.seeded_runner(media=media)
        force_polls = []
        real_poll = runner.poll_ios

        def spy(force=False, budget=None):
            if force:
                force_polls.append((force, budget))
            return real_poll(force, budget=budget)

        runner.poll_ios = spy
        marker = runner.mark_remote()
        force_polls.clear()
        from short_mode import StopRun
        with self.assertRaises(StopRun) as raised:
            runner.settle("S1", 1, 1, "track", runner.now(), runner.current_session(), marker)
        self.assertEqual(raised.exception.verdict, "fail")
        self.assertEqual(len(force_polls), 1)

    def test_p3_copy_outage_with_stale_remote_is_inconclusive(self):
        clock = Clock()
        phone = Phone(clock)
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        seen_remote = {"ok": False}

        def copy_ios(dest):
            # Keep copies alive through join and P2. P3 is the first stale-remote check.
            if "status" in phone.commands:
                raise CalledProcessError(7000, ["copy"], "", "CoreDeviceError 7000")
            result = phone.copy_ios(dest)
            text = Path(dest).read_text(encoding="utf-8")
            Path(dest).write_text(text.replace("videoTrack=1", "videoTrack=0"), encoding="utf-8")
            if "ADBTEST remote" in text:
                seen_remote["ok"] = True
            return result

        runner = ShortRun(
            namespace(), directory.name, "6000.0.0f1",
            now=clock.now, sleep=clock.sleep, adb=phone.adb, copy_ios=copy_ios,
            media=lambda step, want_audio, want_video, seconds: 0,
            follow_logcat=False, seed_android=phone.seed, poll_interval=0, echo=False, mode="mid",
        )
        phone.run = runner
        code = runner.run()
        host = runner.host_path.read_text(encoding="utf-8")
        self.assertEqual(code, 2, host[-2000:])
        self.assertIn("P3", host)
        self.assertIn("ios copy stayed down", host)

    def test_empty_events_copy_does_not_fallback_on_a_later_error(self):
        clock = Clock()
        phone = Phone(clock)
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        runner = ShortRun(
            namespace(), directory.name, "6000.0.0f1",
            now=clock.now, sleep=clock.sleep, adb=phone.adb, follow_logcat=False,
            poll_interval=0, echo=False, mode="mid",
        )
        self.addCleanup(runner.cleanup)
        dest = Path(directory.name) / "ios-poll.txt"
        calls = []

        def fake_copy(device, bundle, source, dest_path, write=False, timeout=10, **kwargs):
            del device, bundle, write, timeout, kwargs
            calls.append(source)
            if len(calls) == 1:
                Path(dest_path).write_text("", encoding="utf-8")
                from subprocess import CompletedProcess
                return CompletedProcess(["copy"], 0, "", "")
            raise CalledProcessError(1, ["copy"], "", "transient")

        with patch("run.copy_ios_container", side_effect=fake_copy):
            self.assertTrue(runner.poll_ios())
            self.assertTrue(runner.ios_events_copied)
            self.assertFalse(runner.poll_ios())
        self.assertTrue(calls)
        self.assertTrue(all(source == "Documents/adbtest-events" for source in calls))
        self.assertEqual(runner.ios_log_name, "adbtest-events")
        self.assertNotIn("ios-log-fallback session log", runner.preamble)

    def test_wait_fresh_remote_keeps_a_hung_copy_inside_the_timeout(self):
        clock, _, runner = self.seeded_runner()
        marker = runner.mark_remote()
        budgets = []

        def hung_copy(name, dest, budget=None):
            del name, dest
            budgets.append(budget)
            clock.sleep(32 if budget is None else budget)
            raise TimeoutExpired(["devicectl"], budget or 32)

        runner.copy_ios_fn = None
        runner.copy_ios_file = hung_copy
        start = clock.now()
        remote = runner.wait_fresh_remote(marker, timeout=8)
        self.assertIsNone(remote)
        self.assertEqual(len(budgets), 1)
        self.assertTrue(all(budget is not None and budget <= 8 for budget in budgets))
        self.assertLess(clock.now() - start, 12)

    def test_mark_remote_and_finish_gate_pass_explicit_copy_budget(self):
        from run import IOS_COPY_BUDGET
        _, _, runner = self.seeded_runner()
        seen = []
        runner.poll_ios = lambda force=False, budget=None: seen.append((force, budget)) or True
        runner.mark_remote()
        runner.finish_gate("P6", "s1", 0, 1, 1)
        self.assertEqual(len(seen), 2)
        for force, budget in seen:
            self.assertTrue(force)
            self.assertEqual(budget, IOS_COPY_BUDGET)

    def test_mid_cap_leaves_both_players_when_leave_after_is_set(self):
        clock = Clock()
        phone = Phone(clock)
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        args = namespace()
        args.leave_after = True
        observer_cmds = []
        runner = ShortRun(
            args, directory.name, "6000.0.0f1",
            now=clock.now, sleep=clock.sleep, adb=phone.adb, copy_ios=phone.copy_ios,
            media=lambda *_: 0, follow_logcat=False, seed_android=phone.seed,
            poll_interval=0, echo=False, mode="mid",
        )
        runner.mode_cap_s = 20
        runner.observer_command = lambda *parts: observer_cmds.append(parts)
        phone.run = runner
        code = runner.run()
        host = runner.host_path.read_text(encoding="utf-8")
        self.assertEqual(code, 0, host[-2000:])
        self.assertIn("mid run stopped at the 30 minute cap", host)
        self.assertEqual(phone.commands[-1], "leave")
        self.assertEqual(observer_cmds, [("leave",)])
        self.assertIn("left the call on both players", host)

    def test_wait_until_trailing_poll_stays_inside_a_short_budget(self):
        clock, _, runner = self.seeded_runner()
        budgets = []

        def hung_copy(name, dest, budget=None):
            del name, dest
            budgets.append(budget)
            clock.sleep(32 if budget is None else budget)
            raise TimeoutExpired(["devicectl"], budget or 32)

        runner.copy_ios_fn = None
        runner.copy_ios_file = hung_copy
        start = clock.now()
        self.assertFalse(runner.wait_until(lambda: False, 8))
        self.assertTrue(budgets)
        self.assertTrue(all(budget is not None and budget <= 8 for budget in budgets))
        self.assertLess(clock.now() - start, 20)


class CliTests(unittest.TestCase):
    def test_mid_full_and_long_dispatch_to_the_spec_runner(self):
        for mode in ("mid", "full", "long"):
            args = ["run.py", "--mode", mode, "--android", "phone", "--package", "example",
                    "--ios", "observer", "--bundle", "example"]
            with patch("sys.argv", args), patch("short_mode.execute_spec", return_value=0) as spec, \
                    patch("short_mode.execute") as short, patch("run.Stress.execute") as execute:
                self.assertEqual(main(), 0)
            spec.assert_called_once()
            short.assert_not_called()
            execute.assert_not_called()
            self.assertEqual(spec.call_args.args[0].mode, mode)

    def test_mid_rejects_check_only_and_unknown_modes_fail(self):
        rejected = ["run.py", "--mode", "mid", "--android", "phone", "--package", "example",
                    "--ios", "observer", "--bundle", "example", "--check-only"]
        with patch("sys.argv", rejected), patch("sys.stderr", io.StringIO()), self.assertRaises(SystemExit):
            main()
        unknown = ["run.py", "--mode", "soak", "--android", "phone", "--package", "example",
                   "--ios", "observer", "--bundle", "example"]
        with patch("sys.argv", unknown), patch("sys.stderr", io.StringIO()), self.assertRaises(SystemExit):
            main()

    def test_short_mode_still_delegates_to_short(self):
        good = ["run.py", "--mode", "short", "--android", "phone", "--package", "example",
                "--ios", "observer", "--bundle", "example"]
        with patch("sys.argv", good), patch("short_mode.execute", return_value=0) as short, \
                patch("short_mode.execute_spec") as spec, patch("run.Stress.execute") as execute:
            self.assertEqual(main(), 0)
        short.assert_called_once()
        spec.assert_not_called()
        execute.assert_not_called()


if __name__ == "__main__":
    unittest.main()
