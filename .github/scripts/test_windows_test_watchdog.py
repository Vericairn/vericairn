# SPDX-License-Identifier: Apache-2.0
# Copyright (c) 2026 Jason Furr

import io
import os
from pathlib import Path
import runpy
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import Mock, patch


WATCHDOG = Path(__file__).resolve().parents[1] / "workflows" / "windows_test_watchdog.py"


class WatchdogTests(unittest.TestCase):
    def setUp(self):
        self.watchdog = runpy.run_path(str(WATCHDOG))

    def test_the_default_limit_is_40_minutes_and_an_override_can_only_shorten_it(self):
        limit = self.watchdog["time_limit"]
        for override, expected in ((None, 2400), ("90", 90), ("2400", 2400), ("3600", 2400)):
            with self.subTest(override=override):
                self.assertEqual(expected, limit(override))
        for override in ("0", "-30", "invalid"):
            with self.subTest(override=override), self.assertRaises(ValueError):
                limit(override)

    def test_the_deadline_counts_launcher_start_and_reserves_diagnostics_and_cleanup(self):
        schedule = self.watchdog["deadlines"]
        # The launcher has already run for 12 seconds when the controller starts.
        self.assertEqual((3340, 3390, 3400), schedule(2400, 12, 1012))
        self.assertEqual((1060, 1080, 1090), schedule(90, 12, 1012))
        self.assertEqual((1060, 1080, 1090), schedule(90, 120, 1120))

    def test_diagnostics_preserve_unicode_names_in_redirected_output(self):
        environment = self.watchdog["diagnostics_environment"]("inert")
        # Exercise redirected output even when Python would otherwise select ASCII.
        environment.update(LC_ALL="C", PYTHONCOERCECLOCALE="0", PYTHONUTF8="0")
        command = (
            "import runpy, sys; "
            "report = runpy.run_path(sys.argv[1])['report']; "
            r"report({123: [('Case(\u6771\u4eac)', 63)]}, None)"
        )
        self.assertTrue(command.isascii(), "Python -c source must survive an ASCII locale")
        result = subprocess.run([sys.executable, "-c", command, str(WATCHDOG)],
                                env=environment, capture_output=True, check=False)
        self.assertEqual(0, result.returncode, result.stderr.decode("utf-8", errors="replace"))
        self.assertIn("Case(東京) (running for 1m 03s, PID 123)", result.stdout.decode("utf-8"))

    def test_the_share_keeps_os_and_unlisted_settings_and_excludes_credentials(self):
        marker = "inert-dump-marker"
        runner = dict.fromkeys((
            "ACTIONS_RUNTIME_TOKEN", "Example_Token", "EXAMPLE_API_KEY", "EXAMPLE_SECRET", "EXAMPLE_PASSWORD",
            "EXAMPLE_CREDENTIAL", "GIT_CONFIG_COUNT", "GIT_CONFIG_KEY_0", "GIT_CONFIG_VALUE_0",
            "GIT_CONFIG_PARAMETERS", "VSS_NUGET_EXTERNAL_FEED_ENDPOINTS",
        ), "inert")
        runner.update(OS="Windows_NT", FUTURE_RUNNER_SETTING="inert", AVALONIA_TELEMETRY_OPTOUT="inert",
                      GIT_TERMINAL_PROMPT="inert", DOTNET_ROLL_FORWARD="inert")
        with patch.dict(os.environ, runner, clear=True):
            child = self.watchdog["share_environment"](marker)
            diagnostics = self.watchdog["diagnostics_environment"](marker)
        self.assertEqual({
            "OS", "FUTURE_RUNNER_SETTING", "AVALONIA_TELEMETRY_OPTOUT", "GIT_TERMINAL_PROMPT",
            "DOTNET_ROLL_FORWARD", "VERICAIRN_CI_DUMP_MARKER",
        }, child.keys())
        self.assertEqual(marker, child["VERICAIRN_CI_DUMP_MARKER"])
        self.assertEqual({"VERICAIRN_CI_DUMP_MARKER", "PYTHONIOENCODING"}, diagnostics.keys())

    def test_a_timed_out_diagnostics_worker_still_fails_the_share(self):
        child = Mock()
        child.wait.side_effect = subprocess.TimeoutExpired("test host", 10)
        collect = Mock(side_effect=subprocess.TimeoutExpired("diagnostics", 5))
        with patch("sys.stdout", new_callable=io.StringIO) as log:
            self.assertEqual(124, self.watchdog["wait_for_tests"](child, 10, collect))
        self.assertIn("diagnostics", log.getvalue())
        collect.assert_called_once_with()

    def test_activity_keeps_parallel_cases_and_ignores_a_partial_line(self):
        with tempfile.TemporaryDirectory() as directory:
            activity = Path(directory) / "321.jsonl"
            activity.write_text(
                '{"event":"start","id":"a","name":"Completed","startedUnixMs":1000}\n'
                '{"event":"start","id":"b","name":"Case(value: True)","startedUnixMs":2000}\n'
                '{"event":"start","id":"c","name":"Case(value: False)","startedUnixMs":3000}\n'
                '{"event":"finish","id":"a"}\n'
                '{"event":"finish","id":"b"}',
                encoding="utf-8",
            )
            self.assertEqual([("Case(value: True)", 3), ("Case(value: False)", 2)],
                             self.watchdog["active_tests"](activity, 5000))
            activity.write_text("", encoding="utf-8")
            self.assertEqual([], self.watchdog["active_tests"](activity, 5000))

    def test_the_log_and_summary_name_each_active_case_with_its_duration(self):
        with tempfile.TemporaryDirectory() as directory:
            summary = Path(directory) / "summary"
            with patch("sys.stdout", new_callable=io.StringIO) as log:
                self.watchdog["report"]({123: [("One <work>", 63), ("Two", 204)]}, summary)
            self.assertIn("One <work> (running for 1m 03s, PID 123)", log.getvalue())
            self.assertIn("Two (running for 3m 24s, PID 123)", log.getvalue())
            self.assertIn("<code>One &lt;work&gt;</code> (running for 1m 03s, PID 123)", summary.read_text())
            self.assertIn("<code>Two</code> (running for 3m 24s, PID 123)", summary.read_text())

    def test_timeout_collects_diagnostics_once_then_fails_even_without_a_dump(self):
        child = Mock()
        child.wait.side_effect = subprocess.TimeoutExpired("test host", 10)
        collect = Mock(side_effect=OSError("dump failed"))
        with patch("sys.stdout", new_callable=io.StringIO) as log:
            self.assertEqual(124, self.watchdog["wait_for_tests"](child, 10, collect))
        self.assertIn("dump failed", log.getvalue())
        child.wait.assert_called_once_with(timeout=10)
        collect.assert_called_once_with()

    def test_only_validated_dumps_reach_the_reports_tree_and_the_shard_reader_ignores_them(self):
        measure = runpy.run_path(str(WATCHDOG.parent.parent / "scripts" / "shard-durations.py"))["measure"]
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            reports = root / "artifacts" / "test-reports"
            reports.mkdir(parents=True)
            (reports / "example.xml").write_text(
                '<assemblies><assembly name="Example.Tests.dll">'
                '<test type="Example.Tests.One" time="1.25" /></assembly></assemblies>',
                encoding="utf-8",
            )
            before = measure([reports])
            cwd = Path.cwd()
            os.chdir(root)
            try:
                def capture(command, **_):
                    staged = Path(command[-1]).resolve()
                    self.assertFalse(staged.is_relative_to(reports))
                    if command[-2] == "322":
                        staged.with_suffix(".partial").write_bytes(b"unvalidated")
                        raise subprocess.TimeoutExpired(command, 1)
                    staged.write_bytes(b"validated minidump")
                    return subprocess.CompletedProcess(command, 0)

                with patch("subprocess.run", side_effect=capture), patch("time.monotonic", return_value=0):
                    self.watchdog["dump_hosts"]({321: [], 322: []}, "inert", "test-job", 10)
                dump = reports / "windows-hangs" / "test-host-321.dmp"
                self.assertEqual(b"validated minidump", dump.read_bytes())
                self.assertEqual({reports / "example.xml", dump}, {p for p in reports.rglob("*") if p.is_file()})
                self.assertEqual({"Example.Tests": {"Example.Tests.One": 1.25}}, before)
                self.assertEqual(before, measure([reports]))
            finally:
                os.chdir(cwd)

    def test_normal_completion_preserves_the_status_without_diagnostics(self):
        child = Mock()
        child.wait.return_value = 2
        collect = Mock()
        self.assertEqual(2, self.watchdog["wait_for_tests"](child, 10, collect))
        collect.assert_not_called()


if __name__ == "__main__":
    unittest.main()
