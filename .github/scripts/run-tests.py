# SPDX-License-Identifier: Apache-2.0
# Copyright (c) 2026 Jason Furr

"""Run every test suite (or one checked share, or the documentation check), then retry each failed test once, reporting
every retry.

A failure that a retry clears is an intermittent failure until its cause is fixed: the run's summary and a warning name
it, so it is fixed rather than hidden. A test that fails twice fails the run. So does any failure that the xUnit reports do
not fully account for, such as a crashed test host or a run that stopped for another reason, and so do more failed tests
than an intermittent failure explains.

A share is one of a platform's balanced shares of every assembly's classes (shares.py); --platform takes the platform's
share count and reserve from the shard plan, and without it there are three, as the release runs. The documentation check
runs, assembly by assembly, the test classes that read the repository's documentation (docs_classes.py). --reports keeps
the first run's xUnit XML reports, whose test times shard-durations.py turns into the plan's measured seconds.
"""

import argparse
from collections import Counter, defaultdict, namedtuple
import os
import re
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path, PureWindowsPath
import xml.etree.ElementTree as ET

from docs_classes import documentation_classes
from shares import COUNT, checked_shares, discover, load_plan, platform_settings, test_assemblies

ANSI = re.compile(r"\x1b\[[0-9;]*[A-Za-z]")
TOTAL = re.compile(r"\s*(error|total|failed|succeeded|skipped): (\d+)")
# xUnit's own message, alone or as one line of a joined failure when the test also threw while its token was canceled.
TIMEOUT = re.compile(r"^(?:---- )?Test execution timed out after \d+ milliseconds$", re.MULTILINE)
TESTS_FAILED = 2  # The test platform's exit code when the tests ran and some failed.
LIMIT = 5
WHOLE_JOURNEY = "Vericairn.Cli.Tests.ExamplesJourneyTests.TierOneRunsEveryRegisteredJourney"
# One <test> of a report. The first three fields identify its case; `method` is what --filter-method takes.
Row = namedtuple("Row", "assembly framework name method result timed_out")


def run(command):
    """Run a command, echo its output as it arrives, and return its exit code with its lines, color codes removed."""
    process = subprocess.Popen(command, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, encoding="utf-8", errors="replace")
    lines = []
    for line in process.stdout:
        sys.stdout.write(line)
        sys.stdout.flush()
        lines.append(ANSI.sub("", line.rstrip("\r\n")))
    return process.wait(), lines


def shown(name):
    """A test's display name, without the escaping of quotes and backslashes that the reports add."""
    return re.sub(r'\\(["\\])', r"\1", name)


def read_results(folder, lines):
    """Read every row of a run's reports and count the errors beside them. None means that they do not account for the run.

    A host writes its report when it finishes, so one that crashes leaves none or a cut one. Each report's totals must equal
    its own rows, and together the platform's run summary, the one thing taken from the console. The summary counts an error
    as a failed test, and adds an error line for an assembly that failed without naming a test.

    A timed-out test whose token is canceled can still throw. xUnit then reports a cleanup error under its display name. Any
    other error, such as a fixture's, is no named test's own.
    """
    rows, errors = [], 0
    for path in Path(folder).rglob("*.xunit.xml"):
        try:
            assemblies = ET.parse(path).getroot()
        except ET.ParseError:
            return None
        for assembly in assemblies:
            own = [Row(assembly.get("name"), assembly.get("target-framework"), test.get("name"), f"{test.get('type')}.{test.get('method')}",
                       test.get("result"), TIMEOUT.search(test.findtext("failure/message", "")) is not None) for test in assembly.iter("test")]
            late = assembly.findall("errors/error")
            results = Counter(row.result for row in own)
            totals = {"total": len(own), "passed": results["Pass"], "failed": results["Fail"], "skipped": results["Skip"], "errors": len(late)}
            timed_out = {shown(row.name) for row in own if row.timed_out}
            if (any(assembly.get(name) != str(total) for name, total in totals.items())
                    or any(error.get("type") != "test-cleanup" or error.get("name") not in timed_out for error in late)):
                return None
            rows += own
            errors += len(late)
    starts = [index for index, line in enumerate(lines) if line.strip().startswith("Test run summary:")]
    if not starts or "Aborted" in lines[starts[-1]]:
        return None
    results = Counter(row.result for row in rows)
    if [match.groups() for line in lines[starts[-1]:] if (match := TOTAL.fullmatch(line))] != [
            ("total", str(len(rows) + errors)), ("failed", str(results["Fail"] + errors)),
            ("succeeded", str(results["Pass"])), ("skipped", str(results["Skip"]))]:
        return None
    return rows, errors


def run_reported(command, selection, reports=None):
    """Run the selected tests with their reports in a new, empty folder, kept only inside `reports`; return the exit code and
    the results."""
    if reports:
        reports = Path(reports).resolve()
        reports.mkdir(parents=True, exist_ok=True)
    folder = tempfile.mkdtemp(prefix="run-", dir=reports)
    try:
        # xUnit names a report by user, machine and start time, so assemblies that start together each need a folder.
        code, lines = run([*command, "--results-directory", folder, "--results-directory-layout", "per-module",
                           "--", *selection, "--report-xunit-xml"])
        return code, read_results(folder, lines)
    finally:
        if not reports:
            shutil.rmtree(folder, ignore_errors=True)


def retry_problem(case, rows, code, retried):
    """Say why the retry does not clear a failed case, or return None when that case's one row passed."""
    matches = [row.result for row in retried or () if row[:3] == case[:3]]
    if sum(row[:3] == case[:3] for row in rows) > 1 or len(matches) > 1:
        return "was not cleared, because several rows share its display name"
    if retried is None:
        return f"was not cleared, because the retry exited with code {code} and its reports do not account for its results"
    if not matches:
        return "was missing from the retry's report"
    if matches != ["Pass"]:
        return "was skipped when retried" if matches == ["Skip"] else "failed again when retried"
    if code != (TESTS_FAILED if any(row.result == "Fail" for row in retried) else 0):
        return f"was not cleared, because the retry's exit code {code} contradicts its report"
    return None


def run_and_retry(command, selection, reports=None):
    """Run the tests, then retry each failed test's method once. Only a retry whose report shows that the case passed clears it."""
    code, results = run_reported(command, selection, reports)
    if code == 0:
        return 0
    rows, errors = results or ([], 0)
    failed = sorted(row for row in rows if row.result == "Fail")
    if code != TESTS_FAILED or not failed:
        print("Not retried: the test reports do not account for every failure by a named test.")
        return code
    if len(failed) + errors > LIMIT:
        print(f"Not retried: the run counts {len(failed) + errors} failures, more than an intermittent failure explains.")
        return code
    methods = defaultdict(list)
    for case in failed:
        methods[case.assembly, case.method].append(case)
    results = []
    for (assembly, method), cases in methods.items():
        if method == WHOLE_JOURNEY:
            # The test already did its one whole-journey retry using fresh state.
            results += [(case.name, case.timed_out, "failed again when retried") for case in cases]
            continue
        print(f"::group::Retrying {method} once")
        project = Path("tests") / PureWindowsPath(assembly).stem  # It reads either platform's separators.
        again, retry = run_reported(["dotnet", "test", "--project", str(project), "--no-build", "--configuration", "Release"],
                                    ["--filter-method", method])
        print("::endgroup::")
        retried = retry and retry[0]
        results += [(case.name, case.timed_out, retry_problem(case, rows, again, retried)) for case in cases]
        results += [(row.name, False, "failed only in the retry") for row in retried or ()
                    if row.result == "Fail" and row[:3] not in {case[:3] for case in cases}]
    lines = []
    for name, timed_out, problem in results:
        before = "timed out, then " if timed_out else ""
        if problem is None:
            first = "timed out" if timed_out else "failed"
            print(f"::warning title=Retried test::{shown(name)} {first} once and passed when retried; it stays listed until its cause is fixed.")
        else:
            title = "Failed twice" if problem == "failed again when retried" else "Retry did not clear failure"
            print(f"::error title={title}::{shown(name)} {before}{problem}.")
        lines.append(f"- `{shown(name)}`: {before}{problem or 'passed when retried; fix its cause'}\n")
    summary = os.environ.get("GITHUB_STEP_SUMMARY")
    if summary:
        with open(summary, "a", encoding="utf-8") as out:
            out.writelines(["### Tests retried once\n\n", *lines])
    return 1 if any(problem for _, _, problem in results) else 0


def documentation_selection(root):
    """{assembly: classes} of the documentation check, each assembly's filter checked against discovery."""
    assemblies = {assembly.stem: assembly for assembly in test_assemblies(root)}
    selected = documentation_classes(root, {name: discover(assembly) for name, assembly in assemblies.items()})
    for name, classes in selected.items():
        if discover(assemblies[name], classes) != set(classes):
            raise ValueError(f"{name}: the documentation check's class filter disagrees with discovery.")
        print(f"{name}: {len(classes)} classes read the documentation")
    return selected


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--share", type=int, help="Run one share of every assembly's classes (from 1).")
    parser.add_argument("--platform", help="Take the share count and reserve for this runner label from the shard plan.")
    parser.add_argument("--check-shares", action="store_true", help="Check discovery and every share's filter without running tests.")
    parser.add_argument("--docs", action="store_true", help="Run only the test classes that read the repository's documentation.")
    parser.add_argument("--linux-noexec", action="store_true", help="Run the three Linux kept-hook noexec cases.")
    parser.add_argument("--git-pre-push-events", action="store_true", help="Require the seven persisted pre-push event cases to pass.")
    parser.add_argument("--reports", help="Write each assembly's xUnit XML report into this directory.")
    args = parser.parse_args()
    if args.git_pre_push_events and (args.linux_noexec or args.docs or args.share is not None or args.check_shares or args.platform is not None):
        parser.error("--git-pre-push-events runs its own selection.")
    if args.linux_noexec and (args.docs or args.share is not None or args.check_shares or args.platform is not None):
        parser.error("--linux-noexec runs its own selection.")
    if args.docs and (args.share is not None or args.check_shares):
        parser.error("--docs runs its own selection, not a share.")
    if args.platform is not None and args.share is None and not args.check_shares:
        parser.error("--platform chooses a share plan; give --share or --check-shares.")
    # Test output can hold any character; a Windows runner's default code page cannot encode them all.
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    root = Path.cwd()
    count = COUNT
    if args.platform is not None:
        try:
            count, _ = platform_settings(load_plan(root), args.platform)
        except (OSError, ValueError) as error:
            print(f"Test share guard failed: {error}")
            return 1
    if args.share is not None and not 1 <= args.share <= count:
        parser.error(f"--share must be from 1 to {count}.")
    command = ["dotnet", "test", "--no-build", "--configuration", "Release"]
    if args.linux_noexec:
        if not sys.platform.startswith("linux") or not os.environ.get("VERICAIRN_TEST_NOEXEC_EXECUTABLE_ROOT"):
            parser.error("--linux-noexec needs the hosted Linux mount fixture.")
        method = "Vericairn.Runtime.Tests.GitPushGuardHookTests.LinuxKeptHooksRunWithANoExecTemporaryRoot"
        return run_and_retry(command + ["--project", str(Path("tests") / "Vericairn.Runtime.Tests")], ["--filter-method", method], args.reports)
    if args.git_pre_push_events:
        guard = "Vericairn.Runtime.Tests.GitPushGuardHookTests"
        workspace = "Vericairn.Runtime.Tests.WorkspaceGuardTests"
        methods = [
            f"{guard}.PersistedPrePushDisablementPreventsEnrollingAClone",
            f"{guard}.DoctorHonorsPrePushEventIncludesAndLaterEnablement",
            f"{guard}.CheckedHandoffUsesTheLinkedWorktreesPrePushEventSetting",
            f"{workspace}.DisabledPrePushEventInvalidatesWorkspaceCoverage",
        ]
        options = ["--report-xunit-xml", "--results-directory", str(Path(args.reports).resolve())] if args.reports else []
        # An unsupported Git must fail the qualification. The ordinary retry drops these strict flags.
        code, _ = run(command + ["--project", str(Path("tests") / "Vericairn.Runtime.Tests"), "--",
                                 "--filter-method", *methods, "--minimum-expected-tests", "7", "--fail-skips", "on", *options])
        return code
    if args.docs:
        try:
            selected = documentation_selection(root)
        except (OSError, ValueError) as error:
            print(f"Documentation check guard failed: {error}")
            return 1
        codes = [run_and_retry(command + ["--project", str(Path("tests") / name)], ["--filter-class", *classes], args.reports)
                 for name, classes in selected.items()]
        return next((code for code in codes if code), 0)
    selection = []
    if args.share is not None or args.check_shares:
        try:
            shares = checked_shares(root, args.platform)
        except (OSError, ValueError) as error:
            print(f"Test share guard failed: {error}")
            return 1
        if args.check_shares:
            return 0
        selection = ["--filter-class", *shares[args.share - 1]]
        print(f"Running share {args.share} of {count}.", flush=True)
    return run_and_retry(command, selection, args.reports)


if __name__ == "__main__":
    sys.exit(main())
