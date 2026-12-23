# SPDX-License-Identifier: Apache-2.0
# Copyright (c) 2026 Jason Furr

import copy
import json
import os
from pathlib import Path
import stat
import subprocess
import sys
import tempfile
import textwrap
import unittest
from xml.sax.saxutils import quoteattr

SCRIPT = Path(__file__).with_name("run-tests.py")
# Runs of a scratch project with two test assemblies, by the pinned SDK's own dotnet test and through this runner: a first
# run, then each retry. Each keeps its exit code, its console summary and its reports, without the ids, dates, stack traces,
# machine and user that no reader here needs. The project's folder is /work. "windows-timeout" is the failed row and the
# summary of run 51123572937, build-test (windows-latest, 1).
RUNS = json.loads(Path(__file__).with_suffix(".json").read_text(encoding="utf-8"))
ALPHA, BETA = "Vericairn.Alpha.Tests", "Vericairn.Beta.Tests"
FAILS_TWICE = f"{ALPHA}.SampleTests.FailsTwice"
TIMED_OUT_TEST = "Vericairn.Daemon.Tests.ChangesApiTests.RemoteApiWithholdsCheckoutDetailsFromResponsesAndReceipts"
TIMED_OUT_CASE = TIMED_OUT_TEST + "(overListener: True)"
CLEAN = {"exit": 0, "summary": [], "reports": {}}
CLEARED, FAILED_AGAIN = "passed when retried; fix its cause", "failed again when retried"

# A stand-in dotnet: it lists tests, or replays the next run. A run must get a results folder that is empty and its own.
FAKE = textwrap.dedent('''\
    #!/usr/bin/env python3
    import json, os, sys
    state, args = os.environ["FAKE_STATE"], sys.argv[1:]
    if "--list-tests" in args:
        discovery = os.environ.get("FAKE_DISCOVERY")
        if discovery == "failed": sys.exit(1)
        names = ["Vericairn.Cli.Tests.Class" + str(i) for i in range(30)]
        if "--filter-class" in args and discovery != "ignored-filter":
            names = [name for name in names if name in args[args.index("--filter-class") + 1:]]
        print(json.dumps({"schemaVersion": 1, "tests": [{"type": {
            "assemblyFullName": "Vericairn.Cli.Tests, Version=1.0.0.0",
            "namespace": "Vericairn.Cli.Tests", "typeName": name.rsplit(".", 1)[1]}} for name in names]}))
        sys.exit(0)
    with open(os.path.join(state, "commands"), "a+") as commands:
        commands.seek(0)
        number = len(commands.readlines())
        commands.write(json.dumps(args) + "\\n")
    with open(os.path.join(state, "runs.json"), encoding="utf-8") as runs: run = json.load(runs)[number]
    if run["reports"]:
        folder = args[args.index("--results-directory") + 1]
        assert os.listdir(folder) == [], folder
    for name, text in run["reports"].items():
        os.makedirs(os.path.join(folder, name))
        with open(os.path.join(folder, name, "user_machine_2026-12-22_17_44_27.123456.xunit.xml"), "w", encoding="utf-8") as report:
            report.write("".join(text))
    sys.stdout.buffer.write("".join(line + "\\n" for line in run["summary"]).encode("utf-8"))
    sys.exit(run["exit"])
    ''')


def recorded(name):
    return copy.deepcopy(RUNS[name])


def edited(run, old, new, assembly=ALPHA):
    """The run with text of one assembly's report replaced. The text must be there."""
    [name] = [name for name in run["reports"] if name.startswith(assembly)]
    text = "".join(run["reports"][name])
    if old not in text:
        raise ValueError(f"The report does not hold {old}.")
    return {**run, "reports": {**run["reports"], name: text.replace(old, new)}}


def summarized(run, old, new):
    text = "\n".join(run["summary"])
    if old not in text:
        raise ValueError(f"The summary does not hold {old}.")
    return {**run, "summary": text.replace(old, new).split("\n")}


def unaccounted(run):
    """(what is wrong, the run) for each way in which a run's reports fail to account for it. The run has one test."""
    [(name, lines)] = run["reports"].items()
    report, passed = "".join(lines), int(run["exit"] == 0)
    yield "no report", {**run, "reports": {}}
    for length in (0, 100, report.index("<test ") + 20, len(report) - len("</collection></assembly></assemblies>"), len(report) - 1):
        yield f"cut at {length}", {**run, "reports": {name: report[:length]}}
    yield "a row is lost", {**run, "reports": {name: report[:report.index("<collection>")] + "</assembly></assemblies>"}}
    for total in ("total", "passed", "failed", "skipped", "errors"):
        count = 0 if total in ("skipped", "errors") else 1 if total == "total" else passed if total == "passed" else 1 - passed
        yield f"another {total} in the report", edited(run, f' {total}="{count}"', f' {total}="{count + 1}"')
    for total, count in (("total", 1), ("failed", 1 - passed), ("succeeded", passed), ("skipped", 0)):
        yield f"another {total} in the summary", summarized(run, f"  {total}: {count}", f"  {total}: {count + 1}")
        yield f"no {total} in the summary", summarized(run, f"  {total}: {count}", "")
    yield "no summary", {**run, "summary": []}
    yield "a summary cut short", {**run, "summary": run["summary"][:2]}
    yield "an aborted run", {**run, "summary": ["Test run summary: Aborted", *run["summary"][1:]]}
    yield "an assembly's error", summarized(run, "  total:", "  error: 1\n  total:")
    row = run["reports"][name][3].split('"')[1]
    for kind, test in (("test-cleanup", row), ("test-cleanup", f"{ALPHA}.SampleTests.Another"), ("test-class-cleanup", row), ("assembly-cleanup", ALPHA)):
        error = f'<errors><error type="{kind}" name={quoteattr(test)}><failure><message>Late.</message></failure></error></errors><collection>'
        late = edited(edited(run, ' errors="0"', ' errors="1"'), "<collection>", error)
        late = summarized(summarized(late, "  total: 1", "  total: 2"), f"  failed: {1 - passed}", f"  failed: {2 - passed}")
        yield f"a {kind} error of {test}", late


class RetryRunnerTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.addCleanup(self.temporary.cleanup)
        self.root = Path(self.temporary.name).resolve()
        fake = self.root / "bin" / "dotnet"
        fake.parent.mkdir()
        fake.write_text(FAKE)
        fake.chmod(fake.stat().st_mode | stat.S_IXUSR)
        (self.root / "temp").mkdir()

    def run_tests(self, runs, *arguments, **extra):
        """Replay these runs through the runner. Return its exit code, its output, dotnet's commands and the job's summary."""
        commands, summary = self.root / "commands", self.root / "summary.md"
        commands.unlink(missing_ok=True)
        summary.unlink(missing_ok=True)
        (self.root / "runs.json").write_text(json.dumps(runs), encoding="utf-8")
        env = dict(os.environ, FAKE_STATE=str(self.root), GITHUB_STEP_SUMMARY=str(summary), TMPDIR=str(self.root / "temp"),
                   PATH=str(self.root / "bin") + os.pathsep + os.environ["PATH"], **extra)
        result = subprocess.run([sys.executable, str(SCRIPT), *arguments], cwd=self.root, env=env, capture_output=True, text=True,
                                encoding="utf-8")
        self.assertNotIn("Traceback", result.stderr)
        self.assertEqual([], list((self.root / "temp").iterdir()), "A results folder was left behind.")
        lines = [json.loads(line) for line in commands.read_text().splitlines()] if commands.exists() else []
        return result.returncode, result.stdout, lines, summary.read_text(encoding="utf-8") if summary.exists() else ""

    def assert_retried(self, methods, commands):
        """The first run is followed by exactly one retry of each {method: assembly}."""
        self.assertCountEqual([["test", "--project", os.path.join("tests", assembly), "--no-build", "--configuration", "Release",
                                "--results-directory-layout", "per-module", "--", "--filter-method", method, "--report-xunit-xml"]
                               for method, assembly in methods.items()],
                              [[*command[:6], *command[8:]] for command in commands[1:]])
        folders = [command[command.index("--results-directory") + 1] for command in commands]
        self.assertEqual(len(folders), len(set(folders)))

    def assert_not_retried(self, run, message="Not retried: the test reports do not account for every failure by a named test."):
        code, out, commands, summary = self.run_tests([run])
        self.assertEqual((run["exit"], 1, ""), (code, len(commands), summary), out)
        self.assertIn(message, out)

    def assert_kept(self, runs, name, problem):
        """One retry left this case's failure in place, and the messages say why."""
        code, out, commands, summary = self.run_tests(runs)
        self.assertEqual((1, 2), (code, len(commands)), out)
        self.assertIn(f"::error title={'Failed twice' if FAILED_AGAIN in problem else 'Retry did not clear failure'}::{name} {problem}.\n", out)
        self.assertIn(f"- `{name}`: {problem}\n", summary)

    def test_a_clean_run_passes_without_retrying(self):
        code, _, commands, summary = self.run_tests([CLEAN])
        self.assertEqual((0, 1, ""), (code, len(commands), summary))

    def test_a_failure_in_each_of_two_assemblies_is_cleared_by_its_own_retry(self):
        # A third row skips, with a reason of several lines whose first looks like the console's source line.
        code, out, commands, summary = self.run_tests(recorded("mixed"))
        self.assertEqual(0, code, out)
        self.assert_retried({f"{ALPHA}.SampleTests.Mixed": ALPHA, f"{BETA}.OtherTests.FailsOnce": BETA}, commands)
        for name in (rf'{ALPHA}.SampleTests.Mixed(row: "a \"quoted\" \\ name (12ms)")', f"{BETA}.OtherTests.FailsOnce"):
            self.assertIn(f"::warning title=Retried test::{name} failed once and passed when retried", out)
            self.assertIn(f"- `{name}`: {CLEARED}\n", summary)
        self.assertEqual(2, summary.count("\n- "))

    def test_a_timed_out_test_is_retried_like_any_other_and_named_as_timed_out(self):
        # The token of a test that times out is canceled. What the test then throws is reported as a cleanup error of its
        # own ("canceled", and "six" below), or joined to the timeout.
        tests = f"{ALPHA}.TimeoutTests."
        for name, method, case, rows in (("timeout", "IgnoresItsToken", "IgnoresItsToken", 1), ("five", "FiveTimeOut", "FiveTimeOut(number: 4)", 5),
                                         ("canceled", "WaitsOnItsToken", r'WaitsOnItsToken(row: "one \"row\"")', 1),
                                         ("joined", "ThrowsInsideTheCancellation", "ThrowsInsideTheCancellation", 1)):
            with self.subTest(name=name):
                code, out, commands, summary = self.run_tests(recorded(name))
                self.assertEqual(0, code, out)
                self.assert_retried({tests + method: ALPHA, **({f"{BETA}.OtherTests.FailsOnce": BETA} if name == "timeout" else {})}, commands)
                self.assertIn(f"::warning title=Retried test::{tests + case} timed out once and passed when retried", out)
                self.assertIn(f"- `{tests + case}`: timed out, then {CLEARED}\n", summary)
                self.assertEqual(rows, summary.count("timed out, then"))

    def test_the_hosted_windows_timeout_is_retried_once(self):
        def hosted(again):
            """The run with its other 2,112 rows made up to each assembly's real counts, and its test's retry."""
            [first] = recorded("windows-timeout")
            [(name, lines)] = first["reports"].items()
            timeout = "".join(lines[3:6])
            for assembly, passed, skipped in (("Runtime", 1058, 21), ("Cli", 183, 1), ("Records", 562, 7), ("Remote", 60, 0), ("Workbench", 28, 0),
                                              ("Daemon", 191, 1)):
                failed, assembly = int(assembly == "Daemon"), f"Vericairn.{assembly}.Tests"
                head = "".join(lines[:3]).replace("Vericairn.Daemon.Tests", assembly).replace(' failed="1"', f' failed="{failed}"').replace(
                    ' passed="191"', f' passed="{passed}"').replace(' skipped="1"', f' skipped="{skipped}"').replace(
                    ' total="193"', f' total="{passed + skipped + failed}"')
                rows = [f'<test name="{assembly}.SampleTests.Case{number}" result="{"Pass" if number < passed else "Skip"}" time="0" '
                        f'type="{assembly}.SampleTests" method="Case{number}" />' for number in range(passed + skipped)]
                first["reports"][f"{assembly}/net10.0_x64"] = [head, *rows, timeout * failed, lines[-1]]
            [retry] = recorded("windows-timeout")
            retry = summarized(summarized(edited(edited(retry, ' passed="191" skipped="1"', ' passed="0" skipped="0"', "Vericairn.Daemon"),
                                                 ' total="193"', ' total="1"', "Vericairn.Daemon"),
                                          "succeeded: 2082\n  skipped: 30", "succeeded: 0\n  skipped: 0"), "total: 2113", "total: 1")
            if again:
                return [first, retry]
            retry = edited(edited(retry, 'result="Fail"', 'result="Pass"', "Vericairn.Daemon"),
                           ' failed="1" not-run="0" passed="0"', ' failed="0" not-run="0" passed="1"', "Vericairn.Daemon")
            return [first, {**summarized(retry, "failed: 1\n\x1b[m  succeeded: 0", "failed: 0\n  succeeded: 1"), "exit": 0}]

        for again in (False, True):
            with self.subTest(again=again):
                code, out, commands, summary = self.run_tests(hosted(again))
                self.assertEqual(int(again), code, out)
                self.assert_retried({TIMED_OUT_TEST: "Vericairn.Daemon.Tests"}, commands)
                self.assertIn(f"::error title=Failed twice::{TIMED_OUT_CASE} timed out, then {FAILED_AGAIN}." if again
                              else f"::warning title=Retried test::{TIMED_OUT_CASE} timed out once and passed when retried", out)
                self.assertEqual(f"### Tests retried once\n\n- `{TIMED_OUT_CASE}`: timed out, then {FAILED_AGAIN if again else CLEARED}\n", summary)

    def test_a_test_that_fails_or_times_out_twice_fails_the_run(self):
        self.assert_kept(recorded("twice"), FAILS_TWICE, FAILED_AGAIN)
        self.assert_kept(recorded("canceled-twice"), rf'{ALPHA}.TimeoutTests.WaitsOnItsToken(row: "one \"row\"")', f"timed out, then {FAILED_AGAIN}")

    def test_a_journey_that_already_retried_still_fails_without_a_third_run(self):
        journey = "Vericairn.Cli.Tests.ExamplesJourneyTests.TierOneRunsEveryRegisteredJourney"
        first = edited(edited(recorded("twice")[0], ALPHA + ".SampleTests", journey.rsplit(".", 1)[0]), "FailsTwice", journey.rsplit(".", 1)[1])
        code, out, commands, summary = self.run_tests([first])
        self.assertEqual((1, 1), (code, len(commands)), out)
        self.assertIn(f"- `{journey}`: {FAILED_AGAIN}\n", summary)

    def test_more_failures_than_an_intermittent_failure_explains_are_not_retried(self):
        # "six" is five timeouts and the first one's cancellation, which the platform counts as a sixth failure.
        for name in ("many", "six"):
            with self.subTest(name=name):
                self.assert_not_retried(recorded(name)[0], "Not retried: the run counts 6 failures")

    def test_a_first_run_that_its_reports_do_not_account_for_is_not_retried(self):
        # A fixture that threw, a host that crashed, one that exited before its report, and one that also ran no test.
        for name in ("fixture", "crash", "exit", "nameless"):
            with self.subTest(name=name):
                self.assert_not_retried(recorded(name)[0])
        first = recorded("twice")[0]
        for reason, run in unaccounted(first):
            with self.subTest(reason=reason):
                self.assert_not_retried(run)
        for code in (1, 3, 7, 134):
            with self.subTest(code=code):
                self.assert_not_retried({**first, "exit": code})
        self.assert_not_retried({**recorded("mixed")[1], "exit": 2})
        self.assert_not_retried({**first, "reports": {**first["reports"], f"{BETA}/net10.0_arm64": "<assemblies"}})
        self.assert_not_retried(edited(recorded("canceled")[0], "test-cleanup", "test-case-cleanup"))

    def test_a_retry_that_its_reports_do_not_account_for_clears_nothing(self):
        problem = "was not cleared, because the retry exited with code {} and its reports do not account for its results"
        self.assert_kept(recorded("crash-retry"), f"{ALPHA}.CrashTests.CrashesWhenRetried", problem.format(134))
        first, passed = recorded("joined")
        for reason, run in unaccounted(passed):
            with self.subTest(reason=reason):
                self.assert_kept([first, run], f"{ALPHA}.TimeoutTests.ThrowsInsideTheCancellation", "timed out, then " + problem.format(0))

    def test_a_retry_whose_exit_code_contradicts_its_report_clears_nothing(self):
        first, passed = recorded("joined")
        for code in (1, 2, 134):
            with self.subTest(code=code):
                self.assert_kept([first, {**passed, "exit": code}], f"{ALPHA}.TimeoutTests.ThrowsInsideTheCancellation",
                                 f"timed out, then was not cleared, because the retry's exit code {code} contradicts its report")
        first, sibling = recorded("sibling")
        self.assert_kept([first, {**sibling, "exit": 0}], f"{ALPHA}.SampleTests.SiblingFailsLater(number: 1)",
                         "was not cleared, because the retry's exit code 0 contradicts its report")

    def test_only_the_failed_case_itself_can_clear_its_failure(self):
        self.assert_kept(recorded("gone"), f'{ALPHA}.SampleTests.LosesItsRow(row: "gone")', "was missing from the retry's report")
        self.assert_kept(recorded("skipped"), f'{ALPHA}.SampleTests.SkipsWhenRetried(shell: "sh")', "was skipped when retried")
        first, passed = recorded("joined")
        for old, new in (("/work/artifacts", "/elsewhere/artifacts"), ("v10.0", "v9.0")):
            with self.subTest(new=new):
                self.assert_kept([first, edited(passed, old, new)], f"{ALPHA}.TimeoutTests.ThrowsInsideTheCancellation",
                                 "timed out, then was missing from the retry's report")

    def test_a_shared_display_name_keeps_the_failure(self):
        # xUnit shortens long arguments, so two rows can show one name.
        name = f'{ALPHA}.SampleTests.SharesItsName(text: "This text is long enough that the display name cut"···)'
        problem = "was not cleared, because several rows share its display name"
        first, again = recorded("shared")
        self.assert_kept([first, again], name, problem)
        passing = edited(first, "···)\" result=\"Pass\"", "···, another)\" result=\"Pass\"")
        self.assert_kept([passing, again], name, problem)
        self.assert_kept([first, edited(again, "···)\" result=\"Pass\" time=\"0.004\"", "···, another)\" result=\"Pass\" time=\"0.004\"")], name, problem)

    def test_a_row_that_fails_only_in_the_retry_fails_the_run(self):
        code, out, _, summary = self.run_tests(recorded("sibling"))
        self.assertEqual(1, code, out)
        self.assertIn(f"- `{ALPHA}.SampleTests.SiblingFailsLater(number: 1)`: {CLEARED}\n", summary)
        self.assertIn(f"- `{ALPHA}.SampleTests.SiblingFailsLater(number: 2)`: failed only in the retry\n", summary)

    def test_the_first_runs_reports_are_kept_alone_where_asked(self):
        reports = self.root / "artifacts" / "test-reports"
        (reports / "run-old").mkdir(parents=True)
        (reports / "run-old" / "old.xunit.xml").write_text("".join(recorded("crash")[0]["reports"][f"{ALPHA}/net10.0_arm64"]))
        runs = recorded("mixed")
        code, out, _, _ = self.run_tests(runs, "--reports", "artifacts/test-reports")
        self.assertEqual(0, code, out)
        kept = {path.parent.relative_to(path.parents[2]).as_posix(): path.read_text(encoding="utf-8")
                for path in reports.rglob("user_machine_*.xunit.xml")}
        self.assertEqual({name: "".join(text) for name, text in runs[0]["reports"].items()}, kept)
        plan = self.root / "plan.json"
        plan.write_text("{}")
        (reports / "run-old" / "old.xunit.xml").unlink()
        subprocess.run([sys.executable, str(SCRIPT.with_name("shard-durations.py")), str(reports), "--plan", str(plan)], check=True, capture_output=True)
        self.assertEqual([ALPHA, BETA], list(json.loads(plan.read_text())["classes"]))

    def test_output_the_console_code_page_cannot_encode_is_echoed_as_utf8(self):
        # A Windows runner's console code page, imitated on any platform.
        line = "skipped Vericairn.Records.Tests.TextTests.Keeps(text: \"Café\") ✓"
        code, out, _, _ = self.run_tests([{**CLEAN, "summary": [line]}], PYTHONIOENCODING="cp1252")
        self.assertEqual(0, code)
        self.assertIn(line, out)

    def prepare_share_project(self):
        project = self.root / "tests" / "Vericairn.Cli.Tests" / "Vericairn.Cli.Tests.csproj"
        project.parent.mkdir(parents=True)
        project.write_text("<Project><PropertyGroup><IsTestProject>true</IsTestProject></PropertyGroup></Project>")
        (self.root / "Vericairn.slnx").write_text(
            '<Solution><Project Path="tests/Vericairn.Cli.Tests/Vericairn.Cli.Tests.csproj" /></Solution>')
        assembly = self.root / "artifacts" / "bin" / "Vericairn.Cli.Tests" / "release" / "Vericairn.Cli.Tests.dll"
        assembly.parent.mkdir(parents=True)
        assembly.touch()

    def selected(self, command, *project):
        """The classes that a first run of the tests selects."""
        self.assertEqual(["test", "--no-build", "--configuration", "Release", *project, "--results-directory"], command[:5 + len(project)])
        rest = command[6 + len(project):]
        self.assertEqual(["--results-directory-layout", "per-module", "--", "--filter-class"], rest[:4])
        self.assertEqual("--report-xunit-xml", rest[-1])
        return rest[4:-1]

    def test_every_share_runs_its_classes_once_and_retries_its_failure(self):
        self.prepare_share_project()
        selected = []
        for share in (1, 2, 3):
            for name, expected in (("joined", 0), ("twice", 1)):
                with self.subTest(share=share, name=name):
                    code, out, commands, summary = self.run_tests(recorded(name), "--share", str(share))
                    self.assertEqual((expected, 2), (code, len(commands)), out)
                    self.assertIn(FAILED_AGAIN if expected else CLEARED, summary)
                    classes = self.selected(commands[0])
                    self.assertTrue(classes)
            selected.extend(classes)
        self.assertCountEqual(["Vericairn.Cli.Tests.Class" + str(i) for i in range(30)], selected)

    def test_a_bad_guard_stops_before_any_test_or_retry_runs(self):
        self.prepare_share_project()
        for discovery in ("failed", "ignored-filter"):
            with self.subTest(discovery=discovery):
                code, out, commands, summary = self.run_tests([], "--share", "1", FAKE_DISCOVERY=discovery)
                self.assertEqual((1, [], ""), (code, commands, summary))
                self.assertIn("Test share guard failed:", out)

    def test_checking_shares_does_not_execute_tests(self):
        self.prepare_share_project()
        code, out, commands, summary = self.run_tests([], "--check-shares")
        self.assertEqual((0, [], ""), (code, commands, summary), out)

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
                code, out, [command], _ = self.run_tests([CLEAN], "--share", str(share), "--platform", "windows-latest")
                self.assertEqual(0, code, out)
                self.assertIn(f"Running share {share} of 6.", out)
                selected.extend(self.selected(command))
        self.assertCountEqual(["Vericairn.Cli.Tests.Class" + str(i) for i in range(30)], selected)

    def test_a_share_beyond_the_platforms_count_or_an_unknown_platform_runs_nothing(self):
        self.prepare_share_project()
        self.write_plan()
        code, _, commands, _ = self.run_tests([], "--share", "7", "--platform", "windows-latest")
        self.assertEqual((2, []), (code, commands))
        code, out, commands, _ = self.run_tests([], "--share", "1", "--platform", "macos-latest")
        self.assertEqual((1, []), (code, commands))
        self.assertIn("Test share guard failed: The shard plan names no platform 'macos-latest'.", out)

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
        code, out, [command], _ = self.run_tests([CLEAN], "--docs")
        self.assertEqual(0, code, out)
        self.assertIn("Vericairn.Cli.Tests: 2 classes read the documentation", out)
        self.assertEqual(["Vericairn.Cli.Tests.Class3", "Vericairn.Cli.Tests.Class7"],
                         self.selected(command, "--project", os.path.join("tests", "Vericairn.Cli.Tests")))

    def test_a_documentation_check_that_would_select_nothing_runs_nothing(self):
        self.prepare_share_project()
        code, out, commands, _ = self.run_tests([], "--docs")
        self.assertEqual((1, []), (code, commands))
        self.assertIn("Documentation check guard failed: No test class reads the repository's documentation", out)
        self.assertEqual(2, self.run_tests([], "--docs", "--share", "1")[0])

    def test_an_invalid_share_cannot_run_unfiltered_tests(self):
        for share in ("0", "4"):
            with self.subTest(share=share):
                code, _, commands, _ = self.run_tests([], "--share", share)
                self.assertEqual((2, []), (code, commands))

    def test_the_pre_push_event_cases_run_once_under_their_strict_flags(self):
        failing = {**CLEAN, "exit": 2}
        for options in ([], ["--report-xunit-xml", "--results-directory", str(self.root / "kept")]):
            with self.subTest(options=options):
                code, _, [command], _ = self.run_tests([failing], "--git-pre-push-events", *(["--reports", "kept"] if options else []))
                self.assertEqual(2, code)
                self.assertEqual(["--minimum-expected-tests", "7", "--fail-skips", "on", *options], command[command.index("--minimum-expected-tests"):])


if __name__ == "__main__":
    unittest.main()
