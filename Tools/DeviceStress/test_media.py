import tempfile
import unittest
from pathlib import Path
from subprocess import CalledProcessError, TimeoutExpired
from types import SimpleNamespace
from unittest.mock import Mock, patch

from media import Window
from run import (
    Device, Stop, Stress, configure_ios_copy, copy_ios_container, ensure_joined, main,
    make_devices, new_call_id, reset_ios_copy_backend,
)


def snapshots(n):
    return [dict(sequence=n, session=local, remote=remote, epoch=1, state="Joined", paused=False,
                 publisher="Connected", subscriber="Connected", wantAudio=True, wantVideo=True,
                 audio=True, video=True, remoteAudio=True, remoteVideo=True, audioPaused=False,
                 videoPaused=False, subscribeAudio=1, subscribeVideo=1, streams=[
                     dict(key="low", kind="video", outbound=True, encoded=n, sent=n),
                     dict(key="high", kind="video", outbound=True, encoded=100, sent=100),
                     dict(key="receive", kind="video", outbound=False, decoded=n),
                     dict(key="mic", kind="audio", outbound=True, packets=n),
                     dict(key="speaker", kind="audio", outbound=False, bytes=n)])
            for local, remote in (("a", "b"), ("b", "a"))]


class ProgressTests(unittest.TestCase):
    def setUp(self):
        self.window = Window([[True, True], [True, True]])

    def test_one_moving_layer_and_both_audio_counter_types(self):
        self.assertFalse(self.window.observe(snapshots(1)))
        self.assertFalse(self.window.observe(snapshots(2)))
        self.assertFalse(self.window.observe(snapshots(2)))
        self.assertTrue(self.window.observe(snapshots(3)))

    def test_flags_do_not_mask_a_frozen_direction(self):
        for side in (0, 1):
            for index, name in ((0, "encoded"), (0, "sent"), (2, "decoded"), (3, "packets"), (4, "bytes")):
                window = Window(self.window.wanted, stimulated=True)
                for n in range(1, 7):
                    pair = snapshots(n)
                    pair[side]["streams"][index][name] = 5
                    self.assertFalse(window.observe(pair))
                self.assertEqual(window.verdict, "fail")

    def test_cannot_combine_encoded_and_sent_from_different_layers(self):
        for n in range(1, 5):
            pair = snapshots(n)
            pair[0]["streams"][0]["sent"] = 0
            pair[0]["streams"][1]["sent"] = n
            self.assertFalse(self.window.observe(pair))

    def test_missing_stats_are_not_zero_or_success(self):
        for n in range(1, 5):
            pair = snapshots(n)
            del pair[1]["streams"][2]["decoded"]
            self.assertFalse(self.window.observe(pair))
        self.assertEqual(self.window.verdict, "inconclusive")

    def test_audio_counter_reset_invalidates_previous_progress(self):
        for n, packets in enumerate((90, 91, 0, 1, 2), 1):
            pair = snapshots(n)
            pair[1]["streams"][3]["packets"] = packets
            self.assertEqual(self.window.observe(pair), n == 5)

    def test_pause_and_disconnected_peers_cannot_pass(self):
        for field, value in (("paused", True), ("videoPaused", True), ("subscriber", "Failed"),
                             ("publisher", "Connecting"), ("remote", "wrong"), ("subscribeVideo", -1)):
            for n in range(1, 5):
                pair = snapshots(n)
                pair[1][field] = value
                self.assertFalse(self.window.observe(pair))

    def test_mute_and_disabled_subscription_exempt_only_that_path(self):
        self.window.wanted[0][0] = False
        for n in range(1, 4):
            pair = snapshots(n)
            pair[0].update(wantAudio=False, audio=False, subscribeVideo=0)
            pair[1].update(remoteAudio=False)
            del pair[0]["streams"][2:4]
            pair[1]["streams"].pop()
            self.assertEqual(self.window.observe(pair), n == 3)

    def test_unsubscribed_receiver_does_not_exempt_active_publisher(self):
        for n in range(1, 5):
            pair = snapshots(n)
            pair[0]["subscribeVideo"] = 0
            pair[1]["streams"][0]["encoded"] = 0
            self.assertFalse(self.window.observe(pair))
        self.assertEqual(self.window.verdict, "fail")

    def test_dtx_allows_gaps_but_requires_two_increases(self):
        for n, packets in enumerate((0, 0, 0, 1, 1, 2), 1):
            pair = snapshots(n)
            pair[0]["streams"][3]["packets"] = packets
            self.assertEqual(self.window.observe(pair), n == 6)
            if n == 3:
                self.assertEqual(self.window.verdict, "inconclusive")

    def test_no_delta_across_peer_session_or_stream_changes(self):
        for change in ("epoch", "session", "stream"):
            window = Window(self.window.wanted)
            for n in range(1, 6):
                pair = snapshots(n)
                if n >= 3:
                    if change == "epoch":
                        pair[1]["epoch"] += 1
                    elif change == "session":
                        pair[0]["remote"] = pair[1]["session"] = "new"
                    else:
                        pair[0]["streams"][0]["key"] = "new"
                self.assertEqual(window.observe(pair), n == 5)


class SequenceTests(unittest.TestCase):
    def test_check_only_uses_expected_mute_without_driving_devices(self):
        args = ["run.py", "--android", "phone", "--package", "example", "--ios", "observer",
                "--bundle", "example", "--check-only", "--muted", "audio", "--settle-seconds", "9"]
        with patch("sys.argv", args), patch.object(Stress, "execute") as execute, \
                patch.object(Stress, "settle", autospec=True) as settle:
            self.assertEqual(main(), 0)
        execute.assert_not_called()
        stress, step, seconds = settle.call_args.args
        self.assertEqual((step, seconds), ("media", 9))
        self.assertEqual(stress.wanted, [[False, True], [True, True]])

    def test_settle_discards_both_pre_action_snapshots(self):
        stress = Stress(SimpleNamespace(stimulus=None, android="phone", package="example",
                                        ios="observer", bundle="example", observer_android=None), ".")
        for i, device in enumerate(stress.devices):
            device.read = Mock(side_effect=[snapshots(n)[i] for n in range(4)])
        with patch("run.time.sleep"), patch("builtins.print"):
            stress.settle("test")
        self.assertEqual([s["sequence"] for s in stress.pair], [3, 3])

    def test_plan_reverses_roles_and_repeats_overlap(self):
        stress = Stress(SimpleNamespace(repeats=10, soak_minutes=15, android="phone", package="example",
                                        ios="observer", bundle="example", observer_android=None,
                                        call_id=None, leave_after=False), ".")
        stress.devices = [Mock(), Mock()]
        stress.step = Mock()
        stress.settle = Mock()
        with patch("run.ensure_joined"), patch("run.time.monotonic", side_effect=[0, 1, 901]), \
                patch("builtins.print"):
            stress.execute()
        for i in (0, 1):
            actions = [action for (index, action), _ in stress.step.call_args_list if index == i]
            self.assertEqual(actions, ["flip-camera", "flip-camera", "audio 0", "audio 1", "video 0",
                                       "video 1", "outage-3", "outage-45", "background"] + ["overlap"] * 10)
        stress.settle.assert_called_with("soak")

    def test_overlap_requires_new_joined_session_before_immediate_second_cut(self):
        device = Device(True, None, ".")
        device.cut = Mock()
        before = dict(state="Joined", session="one")
        joined = dict(state="Joined", session="two")
        device.read = Mock(side_effect=[before, dict(state="Joining", session="two"), joined])
        with patch("run.time.sleep"):
            device.overlap(before)
        self.assertEqual(device.read.call_count, 3)
        device.cut.assert_any_call(before, 45)
        device.cut.assert_called_with(joined, 3, immediate=True)

    def test_late_second_outage_is_inconclusive(self):
        device = Device(True, None, ".")
        device.network = Mock()
        device.wait = Mock(return_value={"joinedBeforeOutageMs": 5001})
        with self.assertRaises(Stop) as raised:
            device.cut({}, 3, immediate=True)
        self.assertEqual(raised.exception.verdict, "inconclusive")
        device.network.assert_called_with(False)

    def test_unconfirmed_outage_restores_network_without_passing(self):
        device = Device(True, None, ".")
        device.network = Mock()
        device.wait = Mock(side_effect=Stop("no outage"))
        with self.assertRaises(Stop):
            device.cut({}, 3)
        device.network.assert_called_with(False)

    def test_android_observer_uses_the_second_serial(self):
        args = SimpleNamespace(android="actor", package="example.app", observer_android="peer",
                               observer_package="example.app", ios=None, bundle=None)
        devices = make_devices(args, ".")
        self.assertEqual([device.serial for device in devices], ["actor", "peer"])
        self.assertTrue(all(device.android for device in devices))
        self.assertEqual(devices[1].name, "Android B")

    def test_ensure_joined_skips_when_both_players_are_already_in_a_call(self):
        devices = [Mock(), Mock()]
        for device in devices:
            device.snapshot_ready.return_value = {"state": "Joined", "remote": "peer"}
            device.read.return_value = {"state": "Joined", "remote": "peer"}
        self.assertIsNone(ensure_joined(devices))
        for device in devices:
            device.command.assert_not_called()

    def test_ensure_joined_creates_the_call_on_both_players(self):
        class Fake:
            def __init__(self):
                self.name = "player"
                self.sample = {"state": "Joined", "remote": "peer"}
                self.commands = []

            def snapshot_ready(self, seconds=20):
                del seconds
                return self.sample

            def read(self):
                return self.sample

            def command(self, cmd):
                self.commands.append(cmd)
                if cmd == "leave":
                    self.sample = {"state": "Left", "remote": ""}
                elif cmd.startswith("join"):
                    self.sample = {"state": "Joined", "remote": "peer"}

            def wait(self, predicate, seconds, reason):
                del seconds, reason
                if not predicate(self.sample):
                    raise Stop("wait failed")
                return self.sample

            def launch(self):
                raise AssertionError("launch should not run")

        devices = [Fake(), Fake()]
        self.assertEqual(ensure_joined(devices, "fresh1", force=True), "fresh1")
        for device in devices:
            self.assertEqual(device.commands, ["leave", "join fresh1 1"])

    def test_generated_call_id_is_short_and_safe(self):
        call_id = new_call_id()
        self.assertRegex(call_id, r"^s[a-z0-9]{7}$")

    def test_android_pair_cli_does_not_require_ios(self):
        args = ["run.py", "--android", "actor", "--package", "example",
                "--observer-android", "peer", "--check-only", "--settle-seconds", "9"]
        with patch("sys.argv", args), patch.object(Stress, "settle", autospec=True) as settle:
            self.assertEqual(main(), 0)
        stress = settle.call_args.args[0]
        self.assertEqual([device.serial for device in stress.devices], ["actor", "peer"])


class IosCopyRetryTests(unittest.TestCase):
    def test_copy_retries_timeout_then_succeeds(self):
        dest = Path(tempfile.mkdtemp()) / "adbtest-events"
        calls = []

        def once(device, bundle, source, dest_path, write, timeout, deadline=None):
            del device, bundle, source, write, deadline
            calls.append(timeout)
            if len(calls) < 3:
                raise TimeoutExpired(["devicectl"], timeout)
            Path(dest_path).write_text("ok\n", encoding="utf-8")
            from subprocess import CompletedProcess
            return CompletedProcess(["devicectl"], 0, "", "")

        with patch("run._copy_ios_container_once", side_effect=once), patch("run.time.sleep") as slept:
            result = copy_ios_container("phone", "bundle", "Documents/adbtest-events", dest)
        self.assertEqual(result.returncode, 0)
        self.assertEqual(calls, [30, 30, 30])
        self.assertEqual(dest.read_text(encoding="utf-8"), "ok\n")
        self.assertEqual(slept.call_count, 2)

    def test_copy_retries_coredevice_error_then_succeeds(self):
        dest = Path(tempfile.mkdtemp()) / "adbtest-media"
        calls = []

        def once(device, bundle, source, dest_path, write, timeout, deadline=None):
            del device, bundle, source, dest_path, write, timeout, deadline
            calls.append(1)
            if len(calls) == 1:
                raise CalledProcessError(7000, ["devicectl"], "", "CoreDeviceError 7000")
            from subprocess import CompletedProcess
            return CompletedProcess(["devicectl"], 0, "", "")

        with patch("run._copy_ios_container_once", side_effect=once), patch("run.time.sleep"):
            result = copy_ios_container("phone", "bundle", "Documents/adbtest-media", dest)
        self.assertEqual(result.returncode, 0)
        self.assertEqual(len(calls), 2)

    def test_copy_gives_up_after_three_timeouts(self):
        dest = Path(tempfile.mkdtemp()) / "adbtest-events"

        def once(device, bundle, source, dest_path, write, timeout, deadline=None):
            del device, bundle, source, dest_path, write, deadline
            raise TimeoutExpired(["devicectl"], timeout)

        with patch("run._copy_ios_container_once", side_effect=once), patch("run.time.sleep"):
            with self.assertRaises(TimeoutExpired):
                copy_ios_container("phone", "bundle", "Documents/adbtest-events", dest)

    def test_copy_budget_stops_timeout_retries(self):
        dest = Path(tempfile.mkdtemp()) / "adbtest-events"
        clock = {"t": 100.0}
        calls = []

        def monotonic():
            return clock["t"]

        def once(device, bundle, source, dest_path, write, timeout, deadline=None):
            del device, bundle, source, dest_path, write, deadline
            calls.append(timeout)
            clock["t"] += timeout + 2
            raise TimeoutExpired(["devicectl"], timeout)

        with patch("run._copy_ios_container_once", side_effect=once), \
                patch("run.time.monotonic", side_effect=monotonic), \
                patch("run.time.sleep"):
            with self.assertRaises(TimeoutExpired):
                copy_ios_container(
                    "phone", "bundle", "Documents/adbtest-events", dest, budget=32,
                )
        self.assertEqual(len(calls), 1)
        self.assertLessEqual(calls[0], 30)

    def test_copy_budget_caps_a_hung_communicate(self):
        dest = Path(tempfile.mkdtemp()) / "adbtest-events"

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
        with patch("run.subprocess.Popen", return_value=hung), \
                patch("run.os.killpg"), \
                patch("run.time.sleep"):
            with self.assertRaises(TimeoutExpired):
                copy_ios_container(
                    "phone", "bundle", "Documents/adbtest-events", dest, budget=8,
                )
        self.assertLessEqual(hung.timeout, 8)

    def test_devicectl_timeout_is_never_below_five(self):
        dest = Path(tempfile.mkdtemp()) / "adbtest-events"
        seen = []

        class OkProc:
            pid = 7
            args = ["xcrun"]
            returncode = 0

            def communicate(self, timeout=None):
                del timeout
                dest.write_text("ok\n", encoding="utf-8")
                return "", ""

        def popen(args, **kwargs):
            del kwargs
            seen.append(args)
            return OkProc()

        with patch("run.subprocess.Popen", side_effect=popen):
            copy_ios_container("phone", "bundle", "Documents/adbtest-events", dest, timeout=1)
        self.assertTrue(seen)
        timeout_at = seen[0].index("--timeout")
        self.assertGreaterEqual(int(seen[0][timeout_at + 1]), 5)

    def test_short_copy_budget_skips_under_half_second_and_caps_under_five(self):
        dest = Path(tempfile.mkdtemp()) / "adbtest-events"
        with patch("run.subprocess.Popen") as popen, patch("run._afc_ready", return_value=False):
            with self.assertRaises(TimeoutExpired):
                copy_ios_container(
                    "phone", "bundle", "Documents/adbtest-events", dest, budget=0.4,
                )
        popen.assert_not_called()

        seen = []

        class OkProc:
            pid = 9
            args = ["xcrun"]
            returncode = 0

            def communicate(self, timeout=None):
                self.timeout = timeout
                dest.write_text("ok\n", encoding="utf-8")
                return "", ""

        proc = OkProc()

        def popen_ok(args, **kwargs):
            del kwargs
            seen.append(args)
            return proc

        with patch("run.subprocess.Popen", side_effect=popen_ok), \
                patch("run._afc_ready", return_value=False):
            result = copy_ios_container(
                "phone", "bundle", "Documents/adbtest-events", dest, budget=4,
            )
        self.assertEqual(result.returncode, 0)
        timeout_at = seen[0].index("--timeout")
        self.assertEqual(int(seen[0][timeout_at + 1]), 5)
        self.assertLessEqual(proc.timeout, 4.0)

    def test_configure_ios_copy_does_not_prefer_afc(self):
        configure_ios_copy(udid="00008101-001931880801401E")
        import run
        self.assertFalse(run._ios_copy_prefer_afc)

    def tearDown(self):
        reset_ios_copy_backend()

    def test_copy_reserves_budget_for_afc_fallback_when_coredevice_hangs(self):
        dest = Path(tempfile.mkdtemp()) / "adbtest-events"
        configure_ios_copy(udid="00008101-001931880801401E")
        import run
        import time as real_time
        run._ios_copy_prefer_afc = False
        now = [100.0]
        seen_core = []
        seen_afc = []

        def fake_monotonic():
            return now[0]

        def once(device, bundle, source, dest_path, write, timeout, deadline=None):
            del device, bundle, source, dest_path, write
            seen_core.append((timeout, deadline))
            # Simulate CoreDevice hanging until its capped deadline expires.
            if deadline is not None:
                now[0] = deadline
            raise TimeoutExpired(["devicectl"], timeout)

        def afc(bundle, source, dest_path, write, timeout, deadline=None):
            del bundle, source, write, timeout
            seen_afc.append(deadline - now[0] if deadline is not None else None)
            Path(dest_path).write_text("from-afc\n", encoding="utf-8")
            from subprocess import CompletedProcess
            return CompletedProcess(["afcclient"], 0, "", "")

        with patch("run.time.monotonic", side_effect=fake_monotonic), \
                patch("run._copy_ios_container_once", side_effect=once), \
                patch("run._copy_ios_container_afc", side_effect=afc), \
                patch("run._afc_ready", return_value=True), \
                patch("run.time.sleep"):
            result = copy_ios_container(
                "phone", "bundle", "Documents/adbtest-events", dest, budget=32,
            )
        self.assertEqual(result.returncode, 0)
        self.assertLessEqual(seen_core[0][0], 10)
        self.assertGreaterEqual(seen_afc[0], 4.0)
        self.assertTrue(run._ios_copy_prefer_afc)
        del real_time

    def test_settle_preserves_window_reason_when_deadline_hits_during_final_read(self):
        args = SimpleNamespace(android="a", package="p", ios="i", bundle="b", stimulus=None)
        stress = Stress(args, ".")
        frozen = snapshots(2)
        for sample in frozen:
            sample["audio"] = False
            sample["streams"] = [s for s in sample["streams"] if s["kind"] != "audio"]
        baseline = snapshots(1)
        now = [0.0]

        def fake_monotonic():
            return now[0]

        reads = iter([
            (baseline[0], baseline[1], 0.5),
            (frozen[0], frozen[1], 1.5),
            (None, None, 10.2),
        ])
        current = [None]

        def read_device(index):
            def _read(budget=None):
                del budget
                if index == 0:
                    current[0] = next(reads)
                    now[0] = current[0][2]
                return current[0][index]
            return _read

        for i, device in enumerate(stress.devices):
            device.read = read_device(i)

        with patch("run.time.monotonic", side_effect=fake_monotonic), patch("run.time.sleep"):
            with self.assertRaises(Stop) as ctx:
                stress.settle("P6", seconds=10)
        self.assertNotIn("device snapshot unavailable", str(ctx.exception))
        self.assertEqual(ctx.exception.verdict, "fail")

    def test_device_read_retries_once_on_mid_write_json_error(self):
        directory = Path(tempfile.mkdtemp())
        args = SimpleNamespace(android="a", package="p", ios="i", bundle="b")
        device = Device(False, args, directory)
        calls = [0]

        def fake_copy(name, write=False, budget=None):
            del write, budget
            calls[0] += 1
            path = directory / name
            if calls[0] == 1:
                path.write_text('{"sequence": 1', encoding="utf-8")
            else:
                path.write_text('{"sequence": 2}', encoding="utf-8")
            return path

        device.copy = fake_copy
        with patch("run.time.sleep"):
            sample = device.read(budget=5)
        self.assertEqual(sample, {"sequence": 2})
        self.assertEqual(calls[0], 2)

    def test_running_script_as_main_shares_ios_copy_state_with_short_mode(self):
        import runpy
        import sys
        udid = "00008101-001931880801401E"
        seen = {}
        saved_run = sys.modules.pop("run", None)
        saved_short = sys.modules.pop("short_mode", None)
        saved_argv = sys.argv[:]

        def fake_execute_spec(args):
            del args
            import run as imported_run
            seen["udid"] = imported_run._ios_copy_udid
            seen["module_name"] = imported_run.__name__
            return 0

        try:
            sys.argv = [
                "Tools/DeviceStress/run.py", "--mode", "mid",
                "--android", "serial", "--package", "example.app",
                "--ios", "8AE773B4-0848-5DA1-9CFD-4B3B3E5CCA91", "--bundle", "example.ios",
                "--ios-udid", udid,
            ]
            with patch("short_mode.execute_spec", side_effect=fake_execute_spec):
                with self.assertRaises(SystemExit) as ctx:
                    runpy.run_path("Tools/DeviceStress/run.py", run_name="__main__")
            self.assertEqual(ctx.exception.code, 0)
            self.assertEqual(seen["udid"], udid)
            self.assertEqual(seen["module_name"], "__main__")
        finally:
            sys.argv = saved_argv
            if saved_run is not None:
                sys.modules["run"] = saved_run
            else:
                sys.modules.pop("run", None)
            if saved_short is not None:
                sys.modules["short_mode"] = saved_short
            else:
                sys.modules.pop("short_mode", None)

    def test_copy_falls_back_to_afc_after_coredevice_timeout(self):
        dest = Path(tempfile.mkdtemp()) / "adbtest-events"
        configure_ios_copy(udid="00008101-001931880801401E")
        import run
        run._ios_copy_prefer_afc = False

        def once(device, bundle, source, dest_path, write, timeout, deadline=None):
            del device, bundle, source, dest_path, write, deadline
            raise TimeoutExpired(["devicectl"], timeout)

        def afc(bundle, source, dest_path, write, timeout, deadline=None):
            del bundle, source, write, timeout, deadline
            Path(dest_path).write_text("from-afc\n", encoding="utf-8")
            from subprocess import CompletedProcess
            return CompletedProcess(["afcclient"], 0, "", "")

        with patch("run._copy_ios_container_once", side_effect=once), \
                patch("run._copy_ios_container_afc", side_effect=afc), \
                patch("run._afc_ready", return_value=True), \
                patch("run.time.sleep"):
            result = copy_ios_container("phone", "bundle", "Documents/adbtest-events", dest)
        self.assertEqual(result.returncode, 0)
        self.assertEqual(dest.read_text(encoding="utf-8"), "from-afc\n")
        self.assertTrue(run._ios_copy_prefer_afc)

    def test_later_copies_prefer_afc_after_fallback(self):
        dest = Path(tempfile.mkdtemp()) / "adbtest-media"
        configure_ios_copy(udid="00008101-001931880801401E")
        import run
        run._ios_copy_prefer_afc = True
        core = []

        def once(*args, **kwargs):
            core.append(1)
            raise TimeoutExpired(["devicectl"], 30)

        def afc(bundle, source, dest_path, write, timeout, deadline=None):
            del bundle, source, write, timeout, deadline
            Path(dest_path).write_text("{}", encoding="utf-8")
            from subprocess import CompletedProcess
            return CompletedProcess(["afcclient"], 0, "", "")

        with patch("run._copy_ios_container_once", side_effect=once), \
                patch("run._copy_ios_container_afc", side_effect=afc), \
                patch("run._afc_ready", return_value=True):
            result = copy_ios_container("phone", "bundle", "Documents/adbtest-media", dest)
        self.assertEqual(result.returncode, 0)
        self.assertEqual(core, [])
        self.assertEqual(dest.read_text(encoding="utf-8"), "{}")

    def test_afc_reserve_keeps_coredevice_budget_monotonic_and_at_least_five(self):
        dest = Path(tempfile.mkdtemp()) / "adbtest-events"
        configure_ios_copy(udid="00008101-001931880801401E")
        import run
        from subprocess import CompletedProcess

        observed = []
        for budget in (2.49, 2.51, 4.49, 4.51, 5.0, 7.0, 9.0, 12.0, 32.0):
            run._ios_copy_prefer_afc = False
            now = [100.0]
            seen = []

            def once(device, bundle, source, dest_path, write, timeout, deadline=None):
                del device, bundle, source, dest_path, write, timeout
                seen.append(deadline - now[0])
                return CompletedProcess(["devicectl"], 0, "", "")

            with patch("run.time.monotonic", side_effect=lambda: now[0]), \
                    patch("run._copy_ios_container_once", side_effect=once), \
                    patch("run._afc_ready", return_value=True):
                copy_ios_container("phone", "bundle", "Documents/adbtest-events", dest, budget=budget)
            core_budget = seen[0]
            self.assertGreaterEqual(core_budget, min(5.0, budget) - 1e-6)
            if budget >= 9.0:
                self.assertGreaterEqual(budget - core_budget, 4.0 - 1e-6)
            observed.append(core_budget)

        self.assertEqual(observed, sorted(observed))

    def test_settle_preserves_window_reason_when_final_read_falls_below_copy_floor(self):
        args = SimpleNamespace(android="a", package="p", ios="i", bundle="b", stimulus=None)
        stress = Stress(args, ".")
        frozen = snapshots(2)
        for sample in frozen:
            sample["audio"] = False
            sample["streams"] = [s for s in sample["streams"] if s["kind"] != "audio"]
        baseline = snapshots(1)
        now = [0.0]

        reads = iter([
            (baseline[0], baseline[1], 0.5),
            (frozen[0], frozen[1], 1.5),
            (frozen[0], None, 9.65),
        ])
        current = [None]

        def read_device(index):
            def _read(budget=None):
                del budget
                if index == 0:
                    current[0] = next(reads)
                    now[0] = current[0][2]
                return current[0][index]
            return _read

        for i, device in enumerate(stress.devices):
            device.read = read_device(i)

        with patch("run.time.monotonic", side_effect=lambda: now[0]), patch("run.time.sleep"):
            with self.assertRaises(Stop) as ctx:
                stress.settle("P6", seconds=10)
        self.assertNotIn("device snapshot unavailable", str(ctx.exception))
        self.assertEqual(ctx.exception.verdict, "fail")

    def test_resolve_ios_udid_handles_case_and_colon_spacing(self):
        from subprocess import CompletedProcess
        import run

        fake_proc = CompletedProcess(["xcrun"], 0, "  UDID : 00008101-001931880801401E\n", "")
        with patch("run.subprocess.run", return_value=fake_proc):
            resolved = run._resolve_ios_udid("8AE773B4-0848-5DA1-9CFD-4B3B3E5CCA91")
        self.assertEqual(resolved, "00008101-001931880801401E")


if __name__ == "__main__":
    unittest.main()
