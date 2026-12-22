# SPDX-License-Identifier: Apache-2.0
# Copyright (c) 2026 Jason Furr

import io
from pathlib import Path
import runpy
import subprocess
import tempfile
import unittest
from unittest.mock import Mock, patch


WATCHDOG = Path(__file__).resolve().parents[1] / "workflows" / "windows_test_watchdog.py"


class WatchdogTests(unittest.TestCase):
    def setUp(self):
        self.watchdog = runpy.run_path(str(WATCHDOG))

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

    def test_normal_completion_preserves_the_status_without_diagnostics(self):
        child = Mock()
        child.wait.return_value = 2
        collect = Mock()
        self.assertEqual(2, self.watchdog["wait_for_tests"](child, 10, collect))
        collect.assert_not_called()


if __name__ == "__main__":
    unittest.main()
