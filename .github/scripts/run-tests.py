# SPDX-License-Identifier: Apache-2.0
# Copyright (c) 2026 Jason Furr

"""Run every test suite (or one checked share, or the documentation check), then retry each failed test once, reporting
every retry.

A failure that a retry clears is an intermittent failure until its cause is fixed: the run's summary and a warning name
it, so it is fixed rather than hidden. A test that fails twice fails the run. So does any failure the run's summary does
not fully account for, such as a crashed test host or a run that stopped for another reason, and so do more failed tests
than an intermittent failure explains.

A share is one of a platform's balanced shares of every assembly's classes (shares.py); --platform takes the platform's
share count and reserve from the shard plan, and without it there are three, as the release runs. The documentation check
runs, assembly by assembly, the test classes that read the repository's documentation (docs_classes.py). --reports writes
each assembly's xUnit XML report, whose test times shard-durations.py turns into the plan's measured seconds.
"""

import argparse
from collections import Counter, defaultdict
import os
import re
import subprocess
import sys
from pathlib import Path

from docs_classes import documentation_classes
from shares import COUNT, checked_shares, discover, load_plan, platform_settings, test_assemblies

ANSI = re.compile(r"\x1b\[[0-9;]*[A-Za-z]")
ROW = re.compile(r"^(passed|failed \(canceled\)|failed|skipped) (.+)$")
TIMED = re.compile(r"(.+) \(\d+(?:ms|s|m|h|d)(?: \d+(?:ms|s|m|h|d))*\)(?:\n  .*)?", re.DOTALL)
SOURCE = re.compile(r"^  from .*[\\/]([^\\/]+)\.dll \([^()]*\)$")
CLEANUP = re.compile(r"^  (?:Xunit\.MicrosoftTestingPlatform\.XunitException: )?\[Test (\w+ )?Cleanup Failure\b")
METHOD = re.compile(r"^(Vericairn\.[\w.]+)(?:\(.*\))?$", re.DOTALL)
TIMEOUT = re.compile(r"\s+(?:Xunit\.MicrosoftTestingPlatform\.XunitException: )?(?:Test execution timed out after \d+ milliseconds"
                     r"|System\.AggregateException : .*\(Test execution timed out after \d+ milliseconds\).*)\s*")
RESULT = re.compile(r"^\s*\S.*[\\/]([^\\/]+)\.dll \([^)]*\) (.+)$")
ERRORS = re.compile(r"^failed with (\d+) error\(s\)(?: |$)")
TOTALS = re.compile(r"^\s*(total|succeeded|failed|skipped|error): (\d+)$")
ASSEMBLY = re.compile(r"^Vericairn\.\w+\.Tests$")
TESTS_FAILED = 2  # The test platform's exit code when the tests ran and some failed.
LIMIT = 5
WHOLE_JOURNEY = "Vericairn.Cli.Tests.ExamplesJourneyTests.TierOneRunsEveryRegisteredJourney"


def run(command):
    """Echo the usual progress and keep the detailed test results for the retry checks."""
    process = subprocess.Popen(command, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, encoding="utf-8", errors="replace")
    lines, start, held, passing = [], None, "", False
    for line in process.stdout:
        clean = ANSI.sub("", line.rstrip("\r\n"))
        lines.append(clean)
        # Keep passing result blocks out of the log while counting every row with a shared display name.
        if start is None:
            if passing and clean.startswith("  "):
                continue
            row = ROW.match(clean)
            passing = row is not None and row[1] == "passed"
            if row:
                start = len(lines) - 1
        elif SOURCE.match(clean):
            passing = passing and TIMED.fullmatch("\n".join(lines[start:-1])) is not None
            start = None
        elif ROW.match(clean):
            # Another result may have started, so nothing held back can stay hidden.
            passing = False
        held += line
        if not passing:
            sys.stdout.write(held)
            sys.stdout.flush()
        if not passing or start is None:
            held = ""
    sys.stdout.write(held)
    return process.wait(), lines


def result_rows(body):
    """Read each result's outcome, the names it can have, its assembly and its source line's index.

    A row runs from its outcome to the source line that the SDK prints for every result, so a name or a skip reason can
    have several lines. The test platform gives a skipped test no duration and a passed, failed or timed-out test one. So
    a duration ends any name but a skipped test's, whose own text can look like one. Nothing marks where a skipped test's
    name ends and its indented reason starts, so each reading counts as its name.

    xUnit reports an error in cleanup as one more failure, with no duration. A timed-out test that throws when its token is
    canceled can add one under its own name. One from a fixture's cleanup is no test's own and leaves the output unreadable.
    """
    rows, start = [], None
    for index, line in enumerate(body):
        if start is None:
            start = index if ROW.match(line) else None
            continue
        source = SOURCE.match(line)
        if source is None:
            continue
        outcome, name = ROW.match(body[start]).groups()
        text = "\n".join([name, *body[start + 1:index]])
        timed = TIMED.fullmatch(text)
        cleanup = CLEANUP.match(body[index + 1]) if outcome == "failed" and index + 1 < len(body) else None
        if outcome == "skipped":
            parts = text.split("\n  ")
            names = {"\n  ".join(parts[:count]) for count in range(1, len(parts) + 1)}
        elif cleanup and not cleanup[1]:
            outcome, names = "failed (cleanup)", {text}
        elif timed and not cleanup:
            names = {timed[1]}
        else:
            return None
        rows.append((outcome, names, source[1], index))
        start = None
    return rows if start is None else None


def detailed_results(lines):
    """Read the platform's result blocks and require the summary to account for them."""
    starts = [index for index, line in enumerate(lines) if line.strip().startswith("Test run summary:")]
    if not starts:
        return None
    start = starts[-1]
    if lines[start].strip().startswith("Test run summary: Aborted"):
        return None
    body, summary = lines[:start], lines[start + 1:]
    rows = result_rows(body)
    if rows is None:
        return None
    counts_reported = [(match[1], int(match[2])) for line in summary if (match := TOTALS.fullmatch(line))]
    totals = dict(counts_reported)
    counts = Counter(outcome for outcome, _, _, _ in rows)
    if (len(totals) != len(counts_reported) or totals.get("error", 0) or totals.get("total") != len(rows)
            or totals.get("failed") != len(rows) - counts["passed"] - counts["skipped"]
            or totals.get("succeeded") != counts["passed"] or totals.get("skipped") != counts["skipped"]):
        return None
    return body, summary, rows


def failures(code, lines):
    """Return each failed row and the number of rows sharing its name, after checking the assembly summary."""
    if code != TESTS_FAILED:
        return None
    detailed = detailed_results(lines)
    if detailed is None:
        return None
    body, summary, rows = detailed
    found, reported, timeouts, cleanups = [], Counter(), Counter(), Counter()
    for outcome, names, assembly, source_index in rows:
        if not outcome.startswith("failed"):
            continue
        [display] = names
        reported[assembly] += 1
        if outcome == "failed (cleanup)":
            cleanups[assembly, display] += 1
            continue
        method = METHOD.fullmatch(display)
        if method is None or not ASSEMBLY.match(assembly):
            return None
        # The SDK uses the same label for canceled and timed-out tests. The test's exception follows its source. When a
        # timed-out test's own cancellation arrives first, xUnit joins the two and the SDK prints an ordinary failure.
        timed_out = source_index + 1 < len(body) and TIMEOUT.fullmatch(body[source_index + 1]) is not None
        if outcome == "failed (canceled)" and not timed_out:
            return None
        timeouts[assembly, display] += timed_out
        found.append((assembly, method[1], display, timed_out))
    if cleanups - timeouts:
        # A test's own cleanup error belongs to its timeout. Beside anything else, it is a failure no named test explains.
        return None
    errors = Counter()
    assembly_results = [match for line in summary if (match := RESULT.match(line))]
    if not assembly_results:
        # The SDK prints a one-assembly result as it finishes, without repeating it in the summary.
        assembly_results = [match for line in body if (match := RESULT.match(line))]
        if len(assembly_results) != 1:
            return None
    for result in assembly_results:
        counted = ERRORS.match(result[2])
        if counted and ASSEMBLY.match(result[1]):
            errors[result[1]] += int(counted[1])
        elif not result[2].startswith("passed"):
            return None
    if not found or reported != errors:
        return None
    failed_names = {display for _, _, display, _ in found}
    instances = Counter()
    for outcome, names, assembly, _ in rows:
        if outcome != "failed (cleanup)":
            instances.update((assembly, display) for display in names & failed_names)
    return found, instances


def retry_problem(outcomes, display, expected):
    if outcomes is None:
        return "retry result unreadable"
    matches = outcomes.get(display, [])
    if len(set(matches)) > 1:
        return "conflicting outcomes in the retry output"
    if len(matches) < expected:
        return "missing from the retry output"
    if matches[0] == "skipped":
        return "skipped when retried"
    if matches[0] != "passed":
        return "failed again when retried"
    return None


def run_and_retry(command):
    """Run the tests and retry each eligible method once, checking every failed case."""
    # Detailed output preserves the full display names. xUnit XML adds escaping to names with quotes.
    detail = ["--output", "Detailed"]
    code, lines = run([*command[:2], *detail, *command[2:]])
    if code == 0:
        return 0
    accounted = failures(code, lines)
    if accounted is None:
        print("Not retried: the output does not account for every failure by a named test.")
        return code
    failed, instances = accounted
    if len(failed) > LIMIT:
        print(f"Not retried: {len(failed)} tests failed, more than an intermittent failure explains.")
        return code
    methods = defaultdict(dict)
    for assembly, test, display, timed_out in sorted(failed):
        cases = methods[assembly, test]
        cases[display] = timed_out or cases.get(display, False)
    results, retry_errors = [], []
    for (assembly, test), cases in methods.items():
        if test == WHOLE_JOURNEY:
            # The test already did its one whole-journey retry using fresh state.
            results.extend((display, timed_out, "failed again when retried") for display, timed_out in cases.items())
            continue
        print(f"::group::Retrying {test} once")
        again, output = run(["dotnet", "test", "--project", str(Path("tests") / assembly), "--no-build",
                             "--configuration", "Release", *detail, "--", "--filter-method", test])
        print("::endgroup::")
        detailed = detailed_results(output) if again in (0, TESTS_FAILED) else None
        outcomes = None
        if detailed is not None:
            _, _, rows = detailed
            if all(source == assembly for _, _, source, _ in rows):
                outcomes = defaultdict(list)
                for outcome, names, _, _ in rows:
                    for display in names:
                        outcomes[display].append(outcome.partition(" ")[0])
        retry_rows = []
        for display, timed_out in cases.items():
            problem = retry_problem(outcomes, display, instances[assembly, display])
            retry_rows.append((display, timed_out, problem))
        results.extend(retry_rows)
        if again and all(problem is None for _, _, problem in retry_rows):
            retry_errors.append(f"{test}: retry process exited with code {again}")
    results = [(display.replace("\n", "\\n"), timed_out, problem) for display, timed_out, problem in results]
    for test, timed_out, problem in results:
        if problem is None:
            first_result = "timed out once" if timed_out else "failed once"
            print(f"::warning title=Retried test::{test} {first_result} and passed when retried; it stays listed until its cause is fixed.")
        else:
            timeout_note = "timed out, then " if timed_out else ""
            title = "Failed twice" if problem == "failed again when retried" else "Retry did not clear failure"
            print(f"::error title={title}::{test} {timeout_note}{problem}.")
    for error in retry_errors:
        print(f"::error::{error}.")
    summary = os.environ.get("GITHUB_STEP_SUMMARY")
    if summary:
        with open(summary, "a", encoding="utf-8") as out:
            out.write("### Tests retried once\n\n")
            for test, timed_out, problem in results:
                timeout_note = "timed out, then " if timed_out else ""
                retry_result = problem or "passed when retried; fix its cause"
                out.write(f"- `{test}`: {timeout_note}{retry_result}\n")
            for error in retry_errors:
                out.write(f"- {error}\n")
    return 1 if retry_errors or any(problem for _, _, problem in results) else 0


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
    options = []
    if args.reports:
        options = ["--report-xunit-xml", "--results-directory", str(Path(args.reports).resolve())]
    command = ["dotnet", "test", "--no-build", "--configuration", "Release"]
    if args.linux_noexec:
        if not sys.platform.startswith("linux") or not os.environ.get("VERICAIRN_TEST_NOEXEC_EXECUTABLE_ROOT"):
            parser.error("--linux-noexec needs the hosted Linux mount fixture.")
        method = "Vericairn.Runtime.Tests.GitPushGuardHookTests.LinuxKeptHooksRunWithANoExecTemporaryRoot"
        return run_and_retry(command + ["--project", str(Path("tests") / "Vericairn.Runtime.Tests"), "--",
                                        "--filter-method", method, *options])
    if args.git_pre_push_events:
        guard = "Vericairn.Runtime.Tests.GitPushGuardHookTests"
        workspace = "Vericairn.Runtime.Tests.WorkspaceGuardTests"
        methods = [
            f"{guard}.PersistedPrePushDisablementPreventsEnrollingAClone",
            f"{guard}.DoctorHonorsPrePushEventIncludesAndLaterEnablement",
            f"{guard}.CheckedHandoffUsesTheLinkedWorktreesPrePushEventSetting",
            f"{workspace}.DisabledPrePushEventInvalidatesWorkspaceCoverage",
        ]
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
        codes = [run_and_retry(command + ["--project", str(Path("tests") / name), "--", "--filter-class", *classes, *options])
                 for name, classes in selected.items()]
        return next((code for code in codes if code), 0)
    if args.share is not None or args.check_shares:
        try:
            shares = checked_shares(root, args.platform)
        except (OSError, ValueError) as error:
            print(f"Test share guard failed: {error}")
            return 1
        if args.check_shares:
            return 0
        command += ["--", "--filter-class", *shares[args.share - 1], *options]
        print(f"Running share {args.share} of {count}.", flush=True)
    elif options:
        command += ["--", *options]
    return run_and_retry(command)


if __name__ == "__main__":
    sys.exit(main())
