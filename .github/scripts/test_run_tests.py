# SPDX-License-Identifier: Apache-2.0
# Copyright (c) 2026 Jason Furr

import json
import os
from pathlib import Path
import stat
import subprocess
import sys
import tempfile
import textwrap
import unittest

SCRIPT = Path(__file__).with_name("run-tests.py")
TIMED_OUT_TEST = "Vericairn.Daemon.Tests.ChangesApiTests.RemoteApiWithholdsCheckoutDetailsFromResponsesAndReceipts"
TIMED_OUT_CASE = TIMED_OUT_TEST + "(overListener: True)"
THEORY = "Vericairn.Cli.Tests.SdkTests.Preserves"

# Run 51123572937, build-test (windows-latest, 1). The platform repeats the assembly result in its summary.
WINDOWS_TIMEOUT = textwrap.dedent(r"""
    failed (canceled) Vericairn.Daemon.Tests.ChangesApiTests.RemoteApiWithholdsCheckoutDetailsFromResponsesAndReceipts(overListener: True) (2m 00s 016ms)
      from D:\a\vericairn\vericairn\artifacts\bin\Vericairn.Daemon.Tests\release\Vericairn.Daemon.Tests.dll (net10.0|x64)
      Xunit.MicrosoftTestingPlatform.XunitException: Test execution timed out after 120000 milliseconds
        --- End of stack trace from previous location ---
    D:\a\vericairn\vericairn\artifacts\bin\Vericairn.Daemon.Tests\release\Vericairn.Daemon.Tests.dll (net10.0|x64) failed with 1 error(s) (5m 46s 037ms)
      total: 2113
      failed: 1
    """).strip("\n")

# A stand-in dotnet: the first run prints the scenario's output and exit code; a retry (--filter-method) records its
# filter and prints its detailed results if requested. Output imitates the test platform's lines, color codes included:
# each failed test, each assembly's result as it finishes, and a summary that repeats every assembly's result.
FAKE = textwrap.dedent('''\
    #!/usr/bin/env python3
    import json, os, sys
    scenario, state = os.environ["FAKE_SCENARIO"], os.environ["FAKE_STATE"]
    args = sys.argv[1:]
    def row(outcome, name, assembly="Vericairn.Cli.Tests", duration="(12ms)"):
        print("\\x1b[31m" + outcome + " " + name + " " + duration + "\\x1b[m")
        print("  from /work/artifacts/bin/" + assembly + "/release/" + assembly + ".dll (net10.0|x64)")
    def failed(name, assembly="Vericairn.Cli.Tests"):
        row("failed", name, assembly)
    def result(outcome, assembly="Vericairn.Cli.Tests"):
        return "/work/artifacts/bin/" + assembly + "/release/" + assembly + ".dll (net10.0|x64) " + outcome
    def finish(results, failures, code=2, successes=0):
        for line in results: print(line)
        print(""); print("Test run summary: Failed!")
        if scenario != "single-assembly":
            for line in results: print("  " + line)
        print(""); print("  total: " + str(failures + successes)); print("  failed: " + str(failures))
        print("  succeeded: " + str(successes)); print("  skipped: 0")
        print("Test run completed with non-success exit code: " + str(code)); sys.exit(code)
    def timeout_run():
        failure, source, reason, stack, assembly, total, count = WINDOWS_TIMEOUT.splitlines()
        if scenario == "canceled-test":
            reason = "  Xunit.MicrosoftTestingPlatform.XunitException: The operation was canceled."
        if "--output" in args:
            for _ in range(2112):
                print("passed Vericairn.Daemon.Tests.SampleTests.PreviousCase (0ms)")
        print(failure, source, reason, stack, assembly, sep="\\n")
        ordinary = result("failed with 1 error(s) (1m 2s)")
        if scenario == "timeout-mixed":
            failed("Vericairn.Cli.Tests.SoftwareJourneyTests.J04_Route")
            print(ordinary)
            count = "  failed: 2"
        print("\\nTest run summary: Failed!")
        print("  " + assembly)
        if scenario == "timeout-mixed":
            print("  " + ordinary)
            if "--output" in args:
                total = "  total: 2114"
        print(total, count, sep="\\n")
        print("  succeeded: 2112"); print("  skipped: 0")
        sys.exit(3 if scenario == "timeout-aborted" else 2)
    def rows():
        if scenario.startswith("cap-"):
            _, timing, count, layout = scenario.split("-")
            methods = [THEORY, THEORY + "Other"] if layout == "split" else [THEORY]
            return [(methods[i % len(methods)], f'(value: {i})', timing) for i in range(int(count))]
        _, timing, outcome = scenario.split("-")
        matching = (THEORY, '(text: "a (12ms) & é")', timing)
        return [matching, matching] if outcome.startswith("duplicates") else [matching]
    def retry_run(test):
        if scenario.startswith(("cap-", "rows-")):
            results = [(method + suffix, "passed") for method, suffix, _ in rows() if method == test]
            if scenario.startswith("rows-"):
                outcome = scenario.split("-")[-1]
                sibling = test + '(text: "sibling")'
                if outcome == "absent":
                    results = [(sibling, "passed")]
                elif outcome == "skipped":
                    results = [(results[0][0], "skipped"), (sibling, "passed")]
                elif outcome == "duplicatesmixed":
                    results[1] = (results[1][0], "skipped")
                elif outcome == "duplicatesmissing":
                    results.pop()
                elif outcome == "unknown":
                    results[0] = (results[0][0], "unknown")
                elif outcome == "siblingfailed":
                    results.append((sibling, "failed"))
        elif test == __TIMED_OUT_TEST__:
            results = [(__TIMED_OUT_CASE__, "failed (canceled)" if scenario == "timeout-persistent" else "passed")]
        elif scenario == "theory":
            results = [(test + suffix, "passed") for suffix in ('(kind: "json")', '(kind: "io")')]
        else:
            results = [(test, "failed" if scenario in ("persistent", "share-persistent") else "passed")]
        failed_count = sum(outcome.startswith("failed") for _, outcome in results)
        skipped_count = sum(outcome == "skipped" for _, outcome in results)
        if "--output" in args:
            assert args.index("--output") < args.index("--")
            assert args[args.index("--output") + 1] == "Detailed"
            assembly = os.path.basename(args[args.index("--project") + 1])
            if scenario.endswith("-wrongsource"):
                assembly = "Vericairn.Records.Tests"
            for name, outcome in results:
                row(outcome, name, assembly, "(incomplete" if scenario.endswith("-malformed") else "(0ms)")
            if not scenario.endswith("-noreport"):
                print("Test run summary: " + ("Failed!" if failed_count else "Passed!"))
                print(f"  total: {len(results)}")
                print(f"  failed: {failed_count}")
                print(f"  succeeded: {len(results) - failed_count - skipped_count}")
                print(f"  skipped: {skipped_count}")
        return 2 if failed_count else 0
    THEORY = __THEORY__
    WINDOWS_TIMEOUT = __WINDOWS_TIMEOUT__
    passed = result("passed (5s 1ms)", "Vericairn.Records.Tests")
    if "--list-tests" in args:
        if scenario == "discovery-failed": sys.exit(1)
        names = ["Vericairn.Cli.Tests.Class" + str(i) for i in range(30)]
        if "--filter-class" in args and scenario != "ignored-filter":
            names = [name for name in names if name in args[args.index("--filter-class") + 1:]]
        print(json.dumps({"schemaVersion": 1, "tests": [{"type": {
            "assemblyFullName": "Vericairn.Cli.Tests, Version=1.0.0.0",
            "namespace": "Vericairn.Cli.Tests", "typeName": name.rsplit(".", 1)[1]}} for name in names]}))
        sys.exit(0)
    if "--filter-method" in args:
        test = args[args.index("--filter-method") + 1]
        with open(os.path.join(state, "retries"), "a") as out:
            out.write(test + " " + args[args.index("--project") + 1] + "\\n")
        if scenario == "timeout-persistent" and "--output" not in args: timeout_run()
        sys.exit(retry_run(test))
    with open(os.path.join(state, "commands"), "a") as out:
        out.write(json.dumps(args) + "\\n")
    if scenario in ("share-flaky", "share-persistent"):
        failed(args[args.index("--filter-class") + 1] + ".Case")
        finish([result("failed with 1 error(s) (1m 2s)")], 1)
    if scenario == "pass":
        sys.exit(0)
    if scenario == "unicode":
        sys.stdout.buffer.write("skipped Vericairn.Records.Tests.TextTests.Keeps(text: \\"Cafe\\u0301\\") \\u2713\\n".encode("utf-8")); sys.exit(0)
    if scenario in ("flaky", "persistent", "single-assembly"):
        failed("Vericairn.Cli.Tests.SoftwareJourneyTests.J04_Route")
        failed_assembly = result("failed with 1 error(s) (1m 2s)")
        finish([failed_assembly] if scenario == "single-assembly" else [failed_assembly, passed], 1)
    if scenario in ("timeout-flaky", "timeout-persistent", "timeout-mixed", "canceled-test", "timeout-aborted"):
        timeout_run()
    if scenario == "whole-journey-failed":
        failed("Vericairn.Cli.Tests.ExamplesJourneyTests.TierOneRunsEveryRegisteredJourney")
        finish([result("failed with 1 error(s) (1m 2s)")], 1)
    if scenario == "crash":
        failed("Vericairn.Cli.Tests.SoftwareJourneyTests.J04_Route"); finish([result("failed with 2 error(s) (1m 2s)"), passed], 2)
    if scenario == "unfinished":
        failed("Vericairn.Cli.Tests.SoftwareJourneyTests.J04_Route")
        finish([result("failed with 1 error(s) (1m 2s)"), result("crashed (3s)", "Vericairn.Runtime.Tests")], 1)
    if scenario == "aborted":
        failed("Vericairn.Cli.Tests.SoftwareJourneyTests.J04_Route"); finish([result("failed with 1 error(s) (1m 2s)")], 1, code=3)
    if scenario == "uncounted":
        failed("Vericairn.Cli.Tests.SoftwareJourneyTests.J04_Route"); finish([result("failed with 1 error(s) (1m 2s)"), passed], 2)
    if scenario == "many":
        for i in range(6): failed("Vericairn.Cli.Tests.ManyTests.Case" + str(i))
        finish([result("failed with 6 error(s) (1m 2s)")], 6)
    if scenario == "theory":
        failed('Vericairn.Runtime.Tests.SdkTests.Preserves(kind: "json")', "Vericairn.Runtime.Tests")
        failed('Vericairn.Runtime.Tests.SdkTests.Preserves(kind: "io")', "Vericairn.Runtime.Tests")
        finish([result("failed with 2 error(s) (1m 2s)", "Vericairn.Runtime.Tests"), passed], 2)
    if scenario.startswith(("cap-", "rows-")):
        cases = rows()
        for method, suffix, timing in cases:
            failed(("(canceled) " if timing == "timeout" else "") + method + suffix)
            if timing == "timeout":
                print("  Xunit.MicrosoftTestingPlatform.XunitException: Test execution timed out after 120000 milliseconds")
        passing_twin = scenario.endswith("-passingtwin")
        if passing_twin and "--output" in args:
            row("passed", cases[0][0] + cases[0][1])
        finish([result(f"failed with {len(cases)} error(s) (1m 2s)")], len(cases), successes=int(passing_twin))
    print("error: the build output is missing"); sys.exit(1)
''').replace("__WINDOWS_TIMEOUT__", repr(WINDOWS_TIMEOUT)).replace("__THEORY__", repr(THEORY)).replace(
    "__TIMED_OUT_TEST__", repr(TIMED_OUT_TEST)).replace("__TIMED_OUT_CASE__", repr(TIMED_OUT_CASE))


class RetryRunnerTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.addCleanup(self.temporary.cleanup)
        self.root = Path(self.temporary.name)
        fake = self.root / "bin" / "dotnet"
        fake.parent.mkdir()
        fake.write_text(FAKE)
        fake.chmod(fake.stat().st_mode | stat.S_IXUSR)
        self.summary = self.root / "summary.md"

    def run_scenario(self, scenario, *arguments, **extra):
        for path in (self.root / "retries", self.root / "commands", self.summary):
            if path.exists():
                path.unlink()
        env = dict(os.environ, FAKE_SCENARIO=scenario, FAKE_STATE=str(self.root), GITHUB_STEP_SUMMARY=str(self.summary),
                   PATH=str(self.root / "bin") + os.pathsep + os.environ["PATH"], **extra)
        result = subprocess.run([sys.executable, str(SCRIPT), *arguments], cwd=self.root, env=env, capture_output=True, text=True,
                                encoding="utf-8")
        retries = (self.root / "retries").read_text().splitlines() if (self.root / "retries").exists() else []
        summary = self.summary.read_text() if self.summary.exists() else ""
        return result.returncode, result.stdout, retries, summary

    def prepare_share_project(self):
        project = self.root / "tests" / "Vericairn.Cli.Tests" / "Vericairn.Cli.Tests.csproj"
        project.parent.mkdir(parents=True)
        project.write_text("<Project><PropertyGroup><IsTestProject>true</IsTestProject></PropertyGroup></Project>")
        (self.root / "Vericairn.slnx").write_text(
            '<Solution><Project Path="tests/Vericairn.Cli.Tests/Vericairn.Cli.Tests.csproj" /></Solution>')
        assembly = self.root / "artifacts" / "bin" / "Vericairn.Cli.Tests" / "release" / "Vericairn.Cli.Tests.dll"
        assembly.parent.mkdir(parents=True)
        assembly.touch()

    def test_a_journey_that_already_retried_still_fails_without_a_third_run(self):
        code, output, retries, summary = self.run_scenario("whole-journey-failed")
        self.assertEqual(1, code, output)
        self.assertEqual([], retries)
        self.assertIn("failed again", summary)

    def test_every_share_runs_its_classes_once_and_reports_its_retry(self):
        self.prepare_share_project()
        selected = []
        for share in (1, 2, 3):
            with self.subTest(share=share):
                code, out, retries, summary = self.run_scenario("share-flaky", "--share", str(share))
                self.assertEqual(0, code, out)
                [command] = [json.loads(line) for line in (self.root / "commands").read_text().splitlines()]
                self.assertEqual(["test", "--output", "Detailed", "--no-build", "--configuration", "Release", "--", "--filter-class"], command[:8])
                classes = command[8:]
                self.assertTrue(classes)
                selected.extend(classes)
                self.assertEqual([classes[0] + ".Case " + os.path.join("tests", "Vericairn.Cli.Tests")], retries)
                self.assertIn("::warning title=Retried test::", out)
                self.assertIn("passed when retried; fix its cause", summary)
        self.assertCountEqual(["Vericairn.Cli.Tests.Class" + str(i) for i in range(30)], selected)

    def test_a_persistent_failure_still_fails_each_share(self):
        self.prepare_share_project()
        for share in (1, 2, 3):
            with self.subTest(share=share):
                code, out, retries, summary = self.run_scenario("share-persistent", "--share", str(share))
                self.assertEqual(1, code, out)
                self.assertEqual(1, len(retries))
                self.assertIn("::error title=Failed twice::", out)
                self.assertIn("failed again", summary)

    def test_a_bad_guard_stops_before_any_test_or_retry_runs(self):
        self.prepare_share_project()
        for scenario in ("discovery-failed", "ignored-filter"):
            with self.subTest(scenario=scenario):
                code, out, retries, summary = self.run_scenario(scenario, "--share", "1")
                self.assertEqual(1, code)
                self.assertIn("Test share guard failed:", out)
                self.assertEqual(([], ""), (retries, summary))
                self.assertFalse((self.root / "commands").exists())

    def test_checking_shares_does_not_execute_tests(self):
        self.prepare_share_project()
        code, out, retries, summary = self.run_scenario("pass", "--check-shares")
        self.assertEqual(0, code, out)
        self.assertEqual(([], ""), (retries, summary))
        self.assertFalse((self.root / "commands").exists())

    def write_plan(self, count=6, reserve=0.1):
        measured = {f"Vericairn.Cli.Tests.Class{index}": float(index + 1) for index in range(30)}
        plan = {"platforms": {"windows-latest": {"shares": count, "reserve": reserve}}, "classes": {"Vericairn.Cli.Tests": measured}}
        (self.root / ".github").mkdir(exist_ok=True)
        (self.root / ".github" / "test-shards.json").write_text(json.dumps(plan))

    def test_a_platforms_shares_come_from_the_plan_and_together_run_every_class_once(self):
        self.prepare_share_project()
        self.write_plan()
        selected = []
        for share in range(1, 7):
            with self.subTest(share=share):
                code, out, _, _ = self.run_scenario("pass", "--share", str(share), "--platform", "windows-latest")
                self.assertEqual(0, code, out)
                self.assertIn(f"Running share {share} of 6.", out)
                [command] = [json.loads(line) for line in (self.root / "commands").read_text().splitlines()]
                (self.root / "commands").unlink()
                selected.extend(command[8:])
        self.assertCountEqual(["Vericairn.Cli.Tests.Class" + str(i) for i in range(30)], selected)

    def test_a_share_beyond_the_platforms_count_or_an_unknown_platform_runs_nothing(self):
        self.prepare_share_project()
        self.write_plan()
        code, _, _, _ = self.run_scenario("pass", "--share", "7", "--platform", "windows-latest")
        self.assertEqual(2, code)
        code, out, _, _ = self.run_scenario("pass", "--share", "1", "--platform", "macos-latest")
        self.assertEqual(1, code)
        self.assertIn("Test share guard failed: The shard plan names no platform 'macos-latest'.", out)
        self.assertFalse((self.root / "commands").exists())

    def test_reports_are_written_where_asked(self):
        self.prepare_share_project()
        code, out, _, _ = self.run_scenario("pass", "--share", "2", "--reports", "artifacts/test-reports")
        self.assertEqual(0, code, out)
        [command] = [json.loads(line) for line in (self.root / "commands").read_text().splitlines()]
        reports = str((self.root / "artifacts" / "test-reports").resolve())
        self.assertEqual(["--report-xunit-xml", "--results-directory", reports], command[-3:])

    def test_the_documentation_check_runs_only_the_classes_that_read_the_documentation(self):
        self.prepare_share_project()
        sources = self.root / "tests" / "Vericairn.Cli.Tests"
        (sources / "GuideTests.cs").write_text(textwrap.dedent('''\
            namespace Vericairn.Cli.Tests;

            public class Class3
            {
                private static string Guide(string root) => File.ReadAllText(Path.Combine(root, "docs", "cli.md"));
                private static bool IsRoot(string root) => File.Exists(Path.Combine(root, "Vericairn.slnx"));
            }

            internal sealed class Class7 { private const string Readme = "README.md"; }
            '''))
        (sources / "EstateTests.cs").write_text('namespace Vericairn.Cli.Tests;\npublic class Class5 { string p = "docs"; }\n')
        code, out, retries, _ = self.run_scenario("pass", "--docs")
        self.assertEqual(0, code, out)
        self.assertIn("Vericairn.Cli.Tests: 2 classes read the documentation", out)
        [command] = [json.loads(line) for line in (self.root / "commands").read_text().splitlines()]
        self.assertEqual(["test", "--output", "Detailed", "--no-build", "--configuration", "Release", "--project", os.path.join("tests", "Vericairn.Cli.Tests"),
                          "--", "--filter-class", "Vericairn.Cli.Tests.Class3", "Vericairn.Cli.Tests.Class7"], command)
        self.assertEqual([], retries)

    def test_a_documentation_check_that_would_select_nothing_runs_nothing(self):
        self.prepare_share_project()
        code, out, _, _ = self.run_scenario("pass", "--docs")
        self.assertEqual(1, code)
        self.assertIn("Documentation check guard failed: No test class reads the repository's documentation", out)
        self.assertFalse((self.root / "commands").exists())
        self.assertEqual(2, self.run_scenario("pass", "--docs", "--share", "1")[0])

    def test_an_invalid_share_cannot_run_unfiltered_tests(self):
        for share in ("0", "4"):
            with self.subTest(share=share):
                code, _, retries, _ = self.run_scenario("pass", "--share", share)
                self.assertEqual(2, code)
                self.assertEqual([], retries)
                self.assertFalse((self.root / "commands").exists())

    def test_a_clean_run_passes_without_retrying(self):
        code, _, retries, summary = self.run_scenario("pass")
        self.assertEqual((0, [], ""), (code, retries, summary))

    def test_a_failure_cleared_by_one_retry_passes_and_is_reported(self):
        code, out, retries, summary = self.run_scenario("flaky")
        self.assertEqual(0, code)
        self.assertEqual(["Vericairn.Cli.Tests.SoftwareJourneyTests.J04_Route " + os.path.join("tests", "Vericairn.Cli.Tests")], retries)
        self.assertIn("::warning title=Retried test::Vericairn.Cli.Tests.SoftwareJourneyTests.J04_Route", out)
        self.assertIn("`Vericairn.Cli.Tests.SoftwareJourneyTests.J04_Route`: passed when retried; fix its cause", summary)

    def test_a_test_that_fails_twice_fails_the_run(self):
        code, out, retries, summary = self.run_scenario("persistent")
        self.assertEqual(1, code)
        self.assertEqual(1, len(retries))
        self.assertIn("::error title=Failed twice::", out)
        self.assertIn("failed again", summary)

    def test_a_timed_out_test_that_passes_on_its_only_retry_is_reported(self):
        code, out, retries, summary = self.run_scenario("timeout-flaky")
        self.assertEqual(0, code, out)
        self.assertEqual([TIMED_OUT_TEST + " " + os.path.join("tests", "Vericairn.Daemon.Tests")], retries)
        self.assertIn(f"::warning title=Retried test::{TIMED_OUT_CASE} timed out", out)
        self.assertIn(f"`{TIMED_OUT_CASE}`: timed out", summary)
        self.assertIn("passed when retried", summary)

    def test_a_test_that_times_out_again_fails_the_run_without_a_second_retry(self):
        code, out, retries, summary = self.run_scenario("timeout-persistent")
        self.assertEqual(1, code, out)
        self.assertEqual([TIMED_OUT_TEST + " " + os.path.join("tests", "Vericairn.Daemon.Tests")], retries)
        self.assertIn(f"::error title=Failed twice::{TIMED_OUT_CASE} timed out", out)
        self.assertIn(f"`{TIMED_OUT_CASE}`: timed out", summary)
        self.assertIn("failed again", summary)

    def test_a_timeout_and_an_ordinary_failure_each_get_their_own_retry(self):
        ordinary = "Vericairn.Cli.Tests.SoftwareJourneyTests.J04_Route"
        code, out, retries, summary = self.run_scenario("timeout-mixed")
        self.assertEqual(0, code, out)
        self.assertEqual([ordinary + " " + os.path.join("tests", "Vericairn.Cli.Tests"),
                          TIMED_OUT_TEST + " " + os.path.join("tests", "Vericairn.Daemon.Tests")], retries)
        self.assertIn(f"`{ordinary}`: passed when retried", summary)
        self.assertIn(f"`{TIMED_OUT_CASE}`: timed out", summary)

    def test_a_canceled_test_without_the_timeout_diagnostic_is_not_retried(self):
        code, out, retries, summary = self.run_scenario("canceled-test")
        self.assertEqual((2, [], ""), (code, retries, summary))
        self.assertIn("Not retried", out)

    def test_an_aborted_session_is_not_retried_even_if_it_reports_a_timeout(self):
        code, out, retries, summary = self.run_scenario("timeout-aborted")
        self.assertEqual((3, [], ""), (code, retries, summary))
        self.assertIn("Not retried", out)

    def test_errors_the_named_failures_do_not_account_for_are_not_retried(self):
        code, out, retries, summary = self.run_scenario("crash")
        self.assertEqual((2, [], ""), (code, retries, summary))
        self.assertIn("Not retried", out)

    def test_an_assembly_that_did_not_finish_is_not_retried(self):
        code, out, retries, summary = self.run_scenario("unfinished")
        self.assertEqual((2, [], ""), (code, retries, summary))
        self.assertIn("Not retried", out)

    def test_a_run_that_ended_for_another_reason_is_not_retried(self):
        code, out, retries, summary = self.run_scenario("aborted")
        self.assertEqual((3, [], ""), (code, retries, summary))
        self.assertIn("Not retried", out)

    def test_a_failed_total_beyond_the_named_failures_is_not_retried(self):
        code, out, retries, summary = self.run_scenario("uncounted")
        self.assertEqual((2, [], ""), (code, retries, summary))
        self.assertIn("Not retried", out)

    def test_more_failures_than_an_intermittent_failure_explains_are_not_retried(self):
        code, out, retries, _ = self.run_scenario("many")
        self.assertEqual((2, []), (code, retries))
        self.assertIn("6 tests failed", out)

    def test_a_theory_with_several_failed_rows_is_retried_once_by_its_method(self):
        code, _, retries, _ = self.run_scenario("theory")
        self.assertEqual(0, code)
        self.assertEqual(["Vericairn.Runtime.Tests.SdkTests.Preserves " + os.path.join("tests", "Vericairn.Runtime.Tests")], retries)

    def test_the_retry_cap_counts_rows_before_grouping_methods(self):
        for timing in ("timeout", "ordinary"):
            for count in (5, 6):
                for layout in ("one", "split"):
                    with self.subTest(timing=timing, count=count, layout=layout):
                        code, out, retries, summary = self.run_scenario(f"cap-{timing}-{count}-{layout}")
                        if count == 6:
                            self.assertEqual((2, [], ""), (code, retries, summary))
                            self.assertIn("6 tests failed", out)
                        else:
                            self.assertEqual(0, code, out)
                            self.assertEqual(1 if layout == "one" else 2, len(retries))
                            self.assertEqual(5, summary.count("passed when retried"))

    def test_a_passing_sibling_cannot_clear_a_skipped_or_missing_case(self):
        for timing in ("timeout", "ordinary"):
            for outcome, message in (("skipped", "skipped"), ("absent", "missing from the retry output")):
                with self.subTest(timing=timing, outcome=outcome):
                    code, out, retries, summary = self.run_scenario(f"rows-{timing}-{outcome}")
                    self.assertEqual(1, code, out)
                    self.assertEqual(1, len(retries))
                    self.assertIn(THEORY + '(text: "a (12ms) & é")', summary)
                    self.assertIn(message, summary)
                    if timing == "timeout":
                        self.assertIn("timed out", summary)

    def test_every_retry_row_with_the_same_display_name_must_pass(self):
        for outcome, message in (("duplicatespass", "passed when retried"), ("duplicatesmixed", "conflicting outcomes"),
                                 ("duplicatesmissing", "missing from the retry output")):
            with self.subTest(outcome=outcome):
                code, out, retries, summary = self.run_scenario(f"rows-ordinary-{outcome}")
                self.assertEqual(0 if outcome == "duplicatespass" else 1, code, out)
                self.assertEqual(1, len(retries))
                self.assertIn(message, summary)

    def test_an_originally_passing_twin_cannot_stand_in_for_an_absent_failed_row(self):
        code, out, retries, summary = self.run_scenario("rows-ordinary-passingtwin")
        self.assertEqual(1, code, out)
        self.assertEqual(1, len(retries))
        self.assertIn("missing from the retry output", summary)

    def test_an_unreadable_retry_result_cannot_clear_a_failure(self):
        for outcome in ("noreport", "malformed", "unknown", "wrongsource"):
            with self.subTest(outcome=outcome):
                code, out, retries, summary = self.run_scenario(f"rows-ordinary-{outcome}")
                self.assertEqual(1, code, out)
                self.assertEqual(1, len(retries))
                self.assertIn("unreadable", summary)

    def test_a_retry_with_a_new_sibling_failure_still_fails_the_run(self):
        code, out, retries, summary = self.run_scenario("rows-ordinary-siblingfailed")
        self.assertEqual(1, code, out)
        self.assertEqual(1, len(retries))
        self.assertIn(THEORY + '(text: "a (12ms) & é")', summary)
        self.assertIn("passed when retried", summary)
        self.assertIn("retry process exited with code 2", summary)

    def test_the_single_assembly_result_can_precede_the_summary(self):
        code, out, retries, summary = self.run_scenario("single-assembly")
        self.assertEqual(0, code, out)
        self.assertEqual(1, len(retries))
        self.assertIn("passed when retried", summary)

    def test_output_the_console_code_page_cannot_encode_is_echoed_as_utf8(self):
        # A Windows runner's console code page, imitated on any platform.
        code, out, _, _ = self.run_scenario("unicode", PYTHONIOENCODING="cp1252")
        self.assertEqual(0, code)
        self.assertIn("Cafe\u0301\") \u2713", out)

    def test_a_failure_that_names_no_test_is_not_retried(self):
        code, out, retries, _ = self.run_scenario("unnamed")
        self.assertEqual((1, []), (code, retries))
        self.assertIn("Not retried", out)


if __name__ == "__main__":
    unittest.main()
