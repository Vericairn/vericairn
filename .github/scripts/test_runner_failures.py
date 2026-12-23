# SPDX-License-Identifier: Apache-2.0
# Copyright (c) 2026 Jason Furr

from datetime import datetime, timedelta, timezone
import json
import os
from pathlib import Path
import runpy
import stat
import subprocess
import sys
import tempfile
import textwrap
import unittest

SCRIPT = Path(__file__).with_name("runner-failures.py")
rf = runpy.run_path(str(SCRIPT))
WORKFLOWS = Path(__file__).resolve().parents[1] / "workflows"

KILLED = "Process completed with exit code 137."
LOST = ("The hosted runner: GitHub Actions 1000014 lost communication with the server. Anything in your workflow that "
        "terminates the runner process, starves it for CPU/Memory, or blocks its network access can cause this error.")
SHUTDOWN = "The runner has received a shutdown signal. This can happen when the runner service is stopped."
TESTS_FAILED = "Process completed with exit code 2."


def step(number, name, conclusion="success", status="completed"):
    return {"number": number, "name": name, "status": status, "conclusion": conclusion}


def build_test(ended, conclusion="failure", status="completed"):
    """A build-test leg's steps as GitHub's jobs API names them, ending in the named step."""
    names = ["Set up job", "Run actions/checkout@3d3c42e5aac5ba805825da76410c181273ba90b1",
             "Run actions/setup-dotnet@0f4a354dd5547a28c70b7853dbd95d5b67886e73", "Restore (locked)", "Build",
             "Install a secret service", "Test, with a secret service", "Complete job"]
    steps = []
    for number, name in enumerate(names, 1):
        if name == ended:
            steps.append(step(number, name, conclusion, status))
            break
        steps.append(step(number, name))
    return steps


def job(identifier, name, steps, conclusion="failure"):
    return {"id": identifier, "name": name, "conclusion": conclusion, "steps": steps}


class VerdictTests(unittest.TestCase):
    def test_exit_137_or_a_lost_runner_in_setup_is_a_runner_failure(self):
        for ended in ("Set up job", "Run actions/checkout@3d3c42e5aac5ba805825da76410c181273ba90b1",
                      "Run actions/setup-dotnet@0f4a354dd5547a28c70b7853dbd95d5b67886e73", "Restore (locked)"):
            for message in (KILLED, LOST, SHUTDOWN):
                with self.subTest(ended=ended, message=message[:30]):
                    retry, lines = rf["verdict"]([job(1, "build-test (windows-latest, 2)", build_test(ended))], {1: [message]})
                    self.assertTrue(retry, lines)
                    self.assertIn(f"in '{ended}'", lines[0])

    def test_a_runner_lost_before_any_step_is_a_runner_failure(self):
        retry, _ = rf["verdict"]([job(1, "remote-ios", [])], {1: ["The job was not acquired by Runner of type hosted even after multiple attempts"]})
        self.assertTrue(retry)

    def test_the_dotnet_11_runtime_check_distinguishes_a_lost_runner_from_a_missing_runtime(self):
        steps = [step(1, "Set up job"), step(2, "Require the runner's .NET 11 runtime", "failure")]
        jobs = [job(1, "dotnet-11", steps)]
        self.assertTrue(rf["verdict"](jobs, {1: [LOST]})[0])
        self.assertFalse(rf["verdict"](jobs, {1: ["The runner image must provide the Microsoft.NETCore.App 11 runtime."]})[0])

    def test_a_lost_runner_still_running_a_setup_step_is_a_runner_failure(self):
        steps = build_test("Restore (locked)", conclusion=None, status="in_progress")
        self.assertTrue(rf["verdict"]([job(1, "build-test (macos-latest, 1)", steps)], {1: [LOST]})[0])

    def test_nothing_after_setup_is_retried_whatever_ended_it(self):
        for ended in ("Build", "Install a secret service", "Test, with a secret service"):
            for message in (KILLED, LOST, TESTS_FAILED):
                with self.subTest(ended=ended, message=message[:30]):
                    retry, lines = rf["verdict"]([job(1, "build-test (ubuntu-latest, 1)", build_test(ended))], {1: [message]})
                    self.assertFalse(retry)
                    self.assertIn("not a runner failure", lines[0])

    def test_a_setup_step_that_failed_for_another_reason_is_not_retried(self):
        for message in ("Process completed with exit code 1.", "The action has timed out.", ""):
            with self.subTest(message=message):
                self.assertFalse(rf["verdict"]([job(1, "build-test (ubuntu-latest, 1)", build_test("Restore (locked)"))], {1: [message]})[0])

    def test_a_windows_test_step_stopped_by_the_watchdog_is_never_retried(self):
        import contextlib
        import io
        from unittest.mock import Mock

        watchdog = runpy.run_path(str(WORKFLOWS / "windows_test_watchdog.py"))
        process = Mock()
        process.wait.side_effect = subprocess.TimeoutExpired("test host", 1)
        with contextlib.redirect_stdout(io.StringIO()):
            exit_code = watchdog["wait_for_tests"](process, 1, Mock())

        windows_steps = [step(1, "Set up job"), step(2, "Build"),
                         step(3, "Test with the hosted Visual C++ toolchain", "failure")]
        jobs = [job(1, "build-test (windows-latest, 1)", windows_steps),
                job(2, "build-test (windows-latest, 2)", build_test("Restore (locked)"))]
        for code in (exit_code, watchdog["WATCHDOG_FAILURE_EXIT"]):
            with self.subTest(code=code):
                retry, lines = rf["verdict"](
                    jobs, {1: [f"Process completed with exit code {code}.", LOST], 2: [KILLED]})
                self.assertFalse(retry)
                self.assertIn("build-test (windows-latest, 1): not a runner failure", lines)

    def test_one_test_failure_beside_runner_failures_retries_nothing(self):
        jobs = [job(1, "build-test (windows-latest, 1)", build_test("Restore (locked)")),
                job(2, "build-test (windows-latest, 2)", build_test("Test, with a secret service"))]
        self.assertFalse(rf["verdict"](jobs, {1: [KILLED], 2: [TESTS_FAILED]})[0])

    def test_the_gate_and_jobs_that_passed_or_were_skipped_are_not_judged(self):
        jobs = [job(1, "build-test (windows-latest, 1)", build_test("Restore (locked)")),
                job(2, "ci-gate", [step(1, "Set up job"), step(2, "Require every job this event runs", "failure")]),
                job(3, "build-test (windows-latest, 2)", build_test("Complete job"), conclusion="success"),
                job(4, "package / package", [], conclusion="skipped")]
        retry, lines = rf["verdict"](jobs, {1: [KILLED]})
        self.assertTrue(retry)
        self.assertEqual(1, len(lines))

    def test_a_cancelled_or_timed_out_job_beside_a_runner_failure_refuses_the_retry(self):
        # A re-run of failed jobs would re-run it too, and a timeout or cancellation is never re-run.
        for conclusion in ("cancelled", "timed_out", "action_required", None):
            with self.subTest(conclusion=conclusion):
                jobs = [job(1, "build-test (macos-latest, 1)", build_test("Restore (locked)")),
                        job(5, "build-test (windows-latest, 3)", build_test("Test, with a secret service", conclusion="cancelled"), conclusion=conclusion)]
                retry, lines = rf["verdict"](jobs, {1: [KILLED], 5: [LOST]})
                self.assertFalse(retry)
                self.assertIn(f"build-test (windows-latest, 3): ended {conclusion}, which is never re-run", lines)

    def test_a_run_whose_only_failure_is_the_gate_is_not_retried(self):
        self.assertFalse(rf["verdict"]([job(2, "ci-gate", [])], {})[0])

    def test_every_named_setup_step_is_a_step_of_a_workflow(self):
        # A renamed step would silently stop being retried; each name the script trusts must still exist.
        names = set()
        for workflow in WORKFLOWS.glob("*.yml"):
            for line in workflow.read_text(encoding="utf-8").splitlines():
                stripped = line.strip()
                if stripped.startswith("- name: "):
                    names.add(stripped[len("- name: "):])
        self.assertEqual(set(), set(rf["SETUP_STEPS"]) - names - {"Set up job"})


# A stand-in gh: answers the jobs and annotations of one scenario and records a re-run.
FAKE = textwrap.dedent('''\
    #!/usr/bin/env python3
    import json, os, sys
    from datetime import datetime
    from pathlib import Path
    from urllib.parse import parse_qs, urlsplit
    from zipfile import ZipFile
    args = sys.argv[1:]
    state = os.environ["FAKE_STATE"]
    scenario = json.load(open(os.path.join(state, "scenario.json")))
    route = next(arg for arg in args if arg.startswith("repos/"))
    accepted = Path(state) / "accepted"
    if "--method" in args:
        if scenario.get("refuse_retry"):
            sys.stderr.write("HTTP 502"); sys.exit(1)
        with accepted.open("a") as retries:
            retries.write(route + "\\n")
        open(os.path.join(state, "reruns"), "a").write(route + "\\n"); sys.exit(0)
    if scenario.get("broken"):
        sys.stderr.write("HTTP 502"); sys.exit(1)
    if "/actions/artifacts?" in route:
        print(json.dumps({"artifacts": scenario.get("artifacts", [])})); sys.exit(0)
    if "/actions/artifacts/" in route:
        with (Path(state) / "downloaded").open("a") as downloads:
            downloads.write(route + "\\n")
        archive = Path(state) / "archive.zip"
        with ZipFile(archive, "w") as file:
            file.writestr("checkpoint.json", json.dumps(scenario["stored_checkpoint"]))
        sys.stdout.buffer.write(archive.read_bytes()); sys.exit(0)
    if route in scenario.get("artifact_runs", {}):
        print(json.dumps(scenario["artifact_runs"][route])); sys.exit(0)
    if "/jobs?" in route:
        open(os.path.join(state, "judged"), "a").write(route + "\\n")
        run = route.split("/runs/")[1].split("/")[0]
        status = scenario.get("jobs_errors", {}).get(run, 502 if scenario.get("broken_judgment") else None)
        if status:
            sys.stderr.write(f"gh: Could not read jobs (HTTP {status})"); sys.exit(1)
        print(json.dumps({"total_count": len(scenario["jobs"]), "jobs": scenario["jobs"]})); sys.exit(0)
    if "/check-runs/" in route:
        identifier = route.split("/check-runs/")[1].split("/")[0]
        print(json.dumps([{"message": message} for message in scenario["annotations"].get(identifier, [])])); sys.exit(0)
    if "/actions/workflows/" in route:
        open(os.path.join(state, "listed"), "a").write(route + "\\n")
        if "/workflows/ci.yml/" in route:
            query = parse_qs(urlsplit(route).query)
            per_page = int(query.get("per_page", [30])[0])
            page = int(query.get("page", [1])[0])
            offset = per_page * (page - 1)
            runs = scenario["discover"]
            created = query.get("created", [""])[0]
            if ".." in created and scenario.get("enforce_creation_bounds"):
                lower, upper = [datetime.fromisoformat(value) for value in created.split("..")]
                runs = [run for run in runs if lower <= datetime.fromisoformat(run["created_at"]).replace(microsecond=0) <= upper]
                runs = runs[:1000]
            if "status" in query:
                runs = runs[:1000]
                if page > 1 and scenario.get("leave_failure_list"):
                    runs = runs[1:]
            if page > 1 and (scenario.get("delete_from_listing") or
                             not created and scenario.get("enforce_creation_bounds")):
                runs = runs[1:]
            print(json.dumps({"total_count": len(runs), "workflow_runs": runs[offset:offset + per_page]})); sys.exit(0)
        if "/workflows/retry.yml/" in route:
            print(json.dumps({"workflow_runs": scenario.get("previous_polls", [])})); sys.exit(0)
        print(json.dumps({"workflow_runs": [{"id": scenario.get("newest", 42)}]})); sys.exit(0)
    if "--include" in args:
        with (Path(state) / "observed").open("a") as observations:
            observations.write(route + "\\n")
    status = scenario.get("run_errors", {}).get(route.rsplit("/", 1)[-1])
    if status:
        if "--include" in args:
            print(f"HTTP/2.0 {status}\\n")
        sys.stderr.write(f"gh: Could not read run (HTTP {status})"); sys.exit(1)
    if "--include" in args:
        print("HTTP/2.0 200 OK\\n")
    run = {"id": 42, "status": "completed", "run_attempt": 1, "event": "push", "head_branch": "main", "workflow_id": 7}
    run.update(scenario.get("run", {}))
    if accepted.exists() and route + "/rerun-failed-jobs" in accepted.read_text().splitlines():
        run["run_attempt"] = 2
    print(json.dumps(run))
    ''')


class ScriptTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.addCleanup(self.temporary.cleanup)
        self.root = Path(self.temporary.name)
        fake = self.root / "bin" / "gh"
        fake.parent.mkdir()
        fake.write_text(FAKE.replace("#!/usr/bin/env python3", "#!" + sys.executable, 1))
        fake.chmod(fake.stat().st_mode | stat.S_IXUSR)

    def run_script(self, scenario, *arguments, checkpoint=False, hosted=False):
        (self.root / "scenario.json").write_text(json.dumps(scenario))
        for name in ("reruns", "judged", "listed", "downloaded", "observed"):
            (self.root / name).unlink(missing_ok=True)
        selection = [] if "--discover" in arguments else ["--run", "42"]
        env = {name: os.environ[name] for name in ("HOME", "VERICAIRN_HOME", "TMPDIR", "VERICAIRN_TEST_MARKER")
               if name in os.environ}
        env.update(FAKE_STATE=str(self.root), PATH=str(self.root / "bin"))
        if checkpoint:
            env["RUNNER_FAILURES_CHECKPOINT"] = str(self.root / "checkpoint.json")
        if hosted:
            env["GITHUB_REF_NAME"] = "main"
        result = subprocess.run([sys.executable, str(SCRIPT), "--repository", "example/repo", *selection, *arguments],
                                env=env, capture_output=True, text=True)
        return result.returncode, result.stdout, self.trace("reruns")

    def trace(self, name):
        path = self.root / name
        return path.read_text().splitlines() if path.exists() else []

    def test_a_first_attempt_ended_only_by_runners_is_rerun_once(self):
        scenario = {"jobs": [job(7, "build-test (windows-latest, 3)", build_test("Restore (locked)"))], "annotations": {"7": [KILLED]}}
        code, out, reruns = self.run_script(scenario, "--rerun")
        self.assertEqual(0, code, out)
        self.assertEqual(["repos/example/repo/actions/runs/42/rerun-failed-jobs"], reruns)

    def test_a_test_failure_is_never_rerun(self):
        scenario = {"jobs": [job(7, "build-test (windows-latest, 3)", build_test("Test, with a secret service"))], "annotations": {"7": [KILLED]}}
        code, out, reruns = self.run_script(scenario, "--rerun")
        self.assertEqual((3, []), (code, reruns))
        self.assertIn("not a runner failure", out)

    def test_a_later_attempt_is_never_rerun(self):
        scenario = {"jobs": [job(7, "remote-ios", build_test("Restore (locked)"))], "annotations": {"7": [LOST]}}
        code, out, reruns = self.run_script(scenario, "--rerun", "--attempt", "2")
        self.assertEqual((3, []), (code, reruns))
        self.assertIn("already the re-run", out)

    def test_without_rerun_it_only_judges(self):
        scenario = {"jobs": [job(7, "remote-ios", build_test("Restore (locked)"))], "annotations": {"7": [LOST]}}
        self.assertEqual((0, []), (lambda c, _, r: (c, r))(*self.run_script(scenario)))

    def test_a_run_rerun_meanwhile_or_still_running_is_not_rerun_again(self):
        scenario = {"jobs": [job(7, "remote-ios", build_test("Restore (locked)"))], "annotations": {"7": [LOST]}}
        for run in ({"run_attempt": 2}, {"status": "in_progress"}):
            with self.subTest(run=run):
                code, out, reruns = self.run_script(dict(scenario, run=run), "--rerun")
                self.assertEqual((3, []), (code, reruns))
                self.assertIn("not the judged attempt 1", out)

    def test_an_older_pull_request_run_is_not_rerun_over_its_newer_head(self):
        scenario = {"jobs": [job(7, "build-test (ubuntu-latest, 2)", build_test("Restore (locked)"))], "annotations": {"7": [KILLED]},
                    "run": {"event": "pull_request", "head_branch": "work/fix 1"}}
        code, out, reruns = self.run_script(dict(scenario, newest=43), "--rerun")
        self.assertEqual((3, []), (code, reruns))
        self.assertIn("run 43 is newer for branch work/fix 1", out)
        self.assertEqual(["repos/example/repo/actions/workflows/7/runs?event=pull_request&branch=work%2Ffix%201&per_page=1"],
                         (self.root / "listed").read_text().splitlines())
        code, _, reruns = self.run_script(scenario, "--rerun")
        self.assertEqual((0, ["repos/example/repo/actions/runs/42/rerun-failed-jobs"]), (code, reruns))

    def test_an_unreadable_run_reruns_nothing(self):
        code, out, reruns = self.run_script({"broken": True}, "--rerun")
        self.assertEqual((1, []), (code, reruns))
        self.assertIn("Not re-run", out)


    def test_discovery_judges_only_recent_failed_first_attempts_of_ci(self):
        stamp = (datetime.now(timezone.utc) - timedelta(minutes=1)).isoformat()
        recent = {"status": "completed", "conclusion": "failure", "run_attempt": 1, "event": "push", "updated_at": stamp}
        old = (datetime.now(timezone.utc) - timedelta(hours=3)).isoformat()
        scenario = {"jobs": [job(7, "remote-ios", build_test("Restore (locked)"))], "annotations": {"7": [LOST]},
                    "discover": [
                        dict(recent, id=42), dict(recent, id=42), dict(recent, id=43, event="workflow_dispatch"),
                        dict(recent, id=44, run_attempt=2), dict(recent, id=45, event="merge_group"),
                        dict(recent, id=46, updated_at=old), dict(recent, id=47, status="in_progress"),
                        dict(recent, id=48, conclusion="success"), dict(recent, id="49"),
                    ]}
        code, out, reruns = self.run_script(scenario, "--discover", "--rerun")
        self.assertEqual(0, code, out)
        self.assertEqual([f"repos/example/repo/actions/runs/{run}/rerun-failed-jobs" for run in (42, 43)], reruns)
        self.assertEqual([f"repos/example/repo/actions/runs/{run}/attempts/1/jobs?per_page=100&page=1" for run in (42, 43)],
                         (self.root / "judged").read_text().splitlines())
        self.assertEqual(1, len(self.trace("listed")))

    @staticmethod
    def failed_run(identifier, *, age_minutes=1, **values):
        finished = datetime.now(timezone.utc) - timedelta(minutes=age_minutes)
        return {"id": identifier, "status": "completed", "conclusion": "failure", "run_attempt": 1,
                "event": "push", "created_at": (finished - timedelta(minutes=5)).isoformat(),
                "updated_at": finished.isoformat(), **values}

    def discover_retriable_runs(self, runs):
        scenario = {"discover": runs, "jobs": [job(7, "build-test", build_test("Restore (locked)"))],
                    "annotations": {"7": [LOST]}}
        return self.run_script(scenario, "--discover", "--rerun")

    def assert_discovery_retries_once(self, runs):
        code, out, reruns = self.discover_retriable_runs(runs)
        self.assertEqual((0, ["repos/example/repo/actions/runs/42/attempts/1/jobs?per_page=100&page=1"],
                          ["repos/example/repo/actions/runs/42/rerun-failed-jobs"]),
                         (code, self.trace("judged"), reruns), out)

    def test_discovery_retries_a_failure_behind_twenty_newer_failures(self):
        newer = [self.failed_run(identifier, event="merge_group") for identifier in range(100, 120)]
        self.assert_discovery_retries_once(newer + [self.failed_run(42, age_minutes=2)])

    def test_discovery_retries_a_failure_behind_a_full_page(self):
        older = (datetime.now(timezone.utc) - timedelta(days=2)).isoformat()
        # Creation order is not completion order: none of this first page's failures is recent.
        first_page = [self.failed_run(identifier, age_minutes=180) for identifier in range(100, 200)]
        self.assert_discovery_retries_once(first_page + [self.failed_run(42, created_at=older)])
        self.assertEqual(2, len(self.trace("listed")))

    def test_discovery_retries_a_failure_when_the_poll_is_thirty_one_minutes_late(self):
        self.assert_discovery_retries_once([self.failed_run(42, age_minutes=31)])

    def test_discovery_retries_a_failure_past_the_filtered_search_limit(self):
        first_thousand = [self.failed_run(identifier, age_minutes=identifier, event="merge_group")
                          for identifier in range(100, 1100)]
        scenario = {"discover": first_thousand + [self.failed_run(42, age_minutes=2)], "enforce_creation_bounds": True,
                    "jobs": [job(7, "build-test", build_test("Restore (locked)"))], "annotations": {"7": [LOST]}}
        code, out, reruns = self.run_script(scenario, "--discover", "--rerun")
        self.assertEqual((0, 1, 1), (code, len(self.trace("judged")), len(reruns)), out)
        self.assertTrue(all("created=" in route for route in self.trace("listed")))

    def test_discovery_reconciles_from_the_previous_poll_after_a_long_gap(self):
        previous = datetime.now(timezone.utc) - timedelta(minutes=130)
        (self.root / "checkpoint.json").write_text(json.dumps({"discovered_through": previous.isoformat(), "pending": []}))
        scenario = {"discover": [self.failed_run(42, age_minutes=121)],
                    "jobs": [job(7, "build-test", build_test("Restore (locked)"))], "annotations": {"7": [LOST]}}
        code, out, reruns = self.run_script(scenario, "--discover", "--rerun", checkpoint=True)
        self.assertEqual((0, 1, ["repos/example/repo/actions/runs/42/rerun-failed-jobs"]),
                         (code, len(self.trace("judged")), reruns), out)

    def test_discovery_does_not_skip_the_next_page_when_a_failure_leaves_the_list(self):
        newer = [self.failed_run(identifier, event="merge_group") for identifier in range(100, 200)]
        scenario = {"discover": newer + [self.failed_run(42, age_minutes=119)], "leave_failure_list": True,
                    "jobs": [job(7, "build-test", build_test("Restore (locked)"))], "annotations": {"7": [LOST]}}
        code, out, reruns = self.run_script(scenario, "--discover", "--rerun", checkpoint=True)
        self.assertEqual((0, 1, ["repos/example/repo/actions/runs/42/rerun-failed-jobs"]),
                         (code, len(self.trace("judged")), reruns), out)

    def test_discovery_preserves_unfinished_judgments_even_if_the_next_listing_omits_them(self):
        scenario = {"discover": [self.failed_run(42, age_minutes=119)],
                    "jobs": [job(7, "build-test", build_test("Restore (locked)"))], "annotations": {"7": [LOST]}}
        code, out, reruns = self.run_script(dict(scenario, broken_judgment=True), "--discover", "--rerun", checkpoint=True)
        self.assertEqual((1, 1, []), (code, len(self.trace("judged")), reruns), out)
        code, out, reruns = self.run_script(dict(scenario, discover=[]), "--discover", "--rerun", checkpoint=True)
        self.assertEqual((0, 1, ["repos/example/repo/actions/runs/42/rerun-failed-jobs"]),
                         (code, len(self.trace("judged")), reruns), out)
        code, out, reruns = self.run_script(dict(scenario, discover=[]), "--discover", "--rerun", checkpoint=True)
        self.assertEqual((0, [], []), (code, self.trace("judged"), reruns), out)

    def test_incomplete_pages_leave_the_previous_discovery_checkpoint(self):
        previous = datetime.now(timezone.utc) - timedelta(minutes=130)
        state = {"discovered_through": previous.isoformat(), "pending": []}
        checkpoint = self.root / "checkpoint.json"
        checkpoint.write_text(json.dumps(state))
        newer = [self.failed_run(identifier, event="merge_group") for identifier in range(100, 200)]
        scenario = {"discover": newer + [self.failed_run(42, age_minutes=121)], "delete_from_listing": True,
                    "jobs": [job(7, "build-test", build_test("Restore (locked)"))], "annotations": {"7": [LOST]}}
        code, out, reruns = self.run_script(scenario, "--discover", "--rerun", checkpoint=True)
        self.assertEqual((1, [], []), (code, self.trace("judged"), reruns), out)
        self.assertEqual(state, json.loads(checkpoint.read_text()))
        code, out, reruns = self.run_script(dict(scenario, delete_from_listing=False), "--discover", "--rerun", checkpoint=True)
        self.assertEqual((0, 1, 1), (code, len(self.trace("judged")), len(reruns)), out)

    def test_a_failed_retry_is_reconciled_after_restoring_the_hosted_checkpoint(self):
        previous = datetime.now(timezone.utc) - timedelta(minutes=130)
        scenario = {"discover": [self.failed_run(42, age_minutes=121)],
                    "jobs": [job(7, "build-test", build_test("Restore (locked)"))], "annotations": {"7": [LOST]},
                    "artifacts": [{"id": 98, "expired": False, "workflow_run": {"id": 100, "head_branch": "main"}},
                                  {"id": 97, "expired": False, "workflow_run": {"id": 99, "head_branch": "main"}}],
                    "artifact_runs": {
                        "repos/example/repo/actions/runs/100": {"event": "schedule", "head_branch": "main", "path": ".github/workflows/other.yml"},
                        "repos/example/repo/actions/runs/99": {"event": "schedule", "head_branch": "main", "path": ".github/workflows/retry.yml@main"}},
                    "stored_checkpoint": {"discovered_through": previous.isoformat(), "pending": []}}
        code, out, reruns = self.run_script(dict(scenario, refuse_retry=True), "--discover", "--rerun",
                                            checkpoint=True, hosted=True)
        self.assertEqual((1, 1, []), (code, len(self.trace("judged")), reruns), out)
        self.assertEqual(["repos/example/repo/actions/artifacts/97/zip"], self.trace("downloaded"))
        file = self.root / "checkpoint.json"
        state = json.loads(file.read_text())
        self.assertEqual([42], state["pending"])
        file.unlink()
        code, out, reruns = self.run_script(dict(scenario, discover=[], stored_checkpoint=state), "--discover", "--rerun",
                                            checkpoint=True, hosted=True)
        self.assertEqual((0, 1, 1), (code, len(self.trace("judged")), len(reruns)), out)
        self.assertEqual([], json.loads(file.read_text())["pending"])

    def test_a_deleted_pending_run_is_retired_after_restoring_the_hosted_checkpoint(self):
        scenario = {"discover": [self.failed_run(42)], "jobs_errors": {"42": 502},
                    "jobs": [job(7, "build-test", build_test("Restore (locked)"))], "annotations": {"7": [LOST]}}
        file = self.root / "checkpoint.json"
        first_code, first_output, first_reruns = self.run_script(scenario, "--discover", "--rerun",
                                                                checkpoint=True, hosted=True)
        first_state = json.loads(file.read_text())
        self.assertEqual([42], first_state["pending"])
        self.assertEqual([], first_reruns)
        file.unlink()

        artifact = {"artifacts": [{"id": 97, "expired": False, "workflow_run": {"id": 99, "head_branch": "main"}}],
                    "artifact_runs": {"repos/example/repo/actions/runs/99": {
                        "event": "schedule", "head_branch": "main", "path": ".github/workflows/retry.yml@main"}}}
        subsequent = dict(scenario, **artifact, jobs_errors={"42": 404}, run_errors={"42": 404})
        second_code, second_output, second_reruns = self.run_script(
            dict(subsequent, discover=[self.failed_run(43)], stored_checkpoint=first_state),
            "--discover", "--rerun", checkpoint=True, hosted=True)
        self.assertEqual(["repos/example/repo/actions/runs/43/rerun-failed-jobs"], second_reruns)
        self.assertEqual(["repos/example/repo/actions/artifacts/97/zip"], self.trace("downloaded"))
        second_observations = self.trace("observed")
        second_state = json.loads(file.read_text())
        file.unlink()

        third_code, third_output, third_reruns = self.run_script(
            dict(subsequent, discover=[], stored_checkpoint=second_state),
            "--discover", "--rerun", checkpoint=True, hosted=True)
        self.assertEqual(["repos/example/repo/actions/artifacts/97/zip"], self.trace("downloaded"))
        self.assertEqual((1, 0, 0), (first_code, second_code, third_code), first_output + second_output + third_output)
        self.assertEqual(["repos/example/repo/actions/runs/42"], second_observations)
        self.assertEqual([], second_state["pending"])
        self.assertEqual([], json.loads(file.read_text())["pending"])
        self.assertEqual(([], [], []), (self.trace("judged"), self.trace("observed"), third_reruns))
        self.assertEqual(second_reruns, self.trace("accepted"))

    def test_a_pending_run_is_kept_when_its_absence_cannot_be_confirmed(self):
        scenario = {"discover": [], "jobs_errors": {"42": 404},
                    "jobs": [job(7, "build-test", build_test("Restore (locked)"))], "annotations": {"7": [LOST]}}
        state = {"discovered_through": datetime.now(timezone.utc).isoformat(), "pending": [42]}
        file = self.root / "checkpoint.json"
        file.write_text(json.dumps(state))
        for run_errors in ({}, {"42": 502}):
            with self.subTest(run_errors=run_errors):
                code, out, reruns = self.run_script(dict(scenario, run_errors=run_errors), "--discover", "--rerun",
                                                    checkpoint=True)
                self.assertEqual((1, [], [42]), (code, reruns, json.loads(file.read_text())["pending"]), out)
        code, out, reruns = self.run_script(dict(scenario, jobs_errors={}), "--discover", "--rerun", checkpoint=True)
        self.assertEqual((0, ["repos/example/repo/actions/runs/42/rerun-failed-jobs"], []),
                         (code, reruns, json.loads(file.read_text())["pending"]), out)

    def test_a_missing_artifact_recovers_from_the_last_successful_scheduled_poll(self):
        previous = datetime.now(timezone.utc) - timedelta(minutes=130)
        scenario = {"discover": [self.failed_run(42, age_minutes=121)],
                    "jobs": [job(7, "build-test", build_test("Restore (locked)"))], "annotations": {"7": [LOST]},
                    "previous_polls": [{"run_started_at": previous.isoformat()}]}
        code, out, reruns = self.run_script(scenario, "--discover", "--rerun", checkpoint=True, hosted=True)
        self.assertEqual((0, 1, 1), (code, len(self.trace("judged")), len(reruns)), out)
        self.assertTrue(any("event=schedule&status=success&branch=main" in route for route in self.trace("listed")))

    def test_discovery_does_not_retry_again_when_the_list_still_reports_attempt_one(self):
        runs = [self.failed_run(42)]
        self.assert_discovery_retries_once(runs)
        code, out, reruns = self.discover_retriable_runs(runs)
        self.assertEqual((0, []), (code, reruns), out)
        self.assertIn("not the judged attempt 1", out)
        self.assertEqual(["repos/example/repo/actions/runs/42/rerun-failed-jobs"], self.trace("accepted"))

    def test_discovery_does_not_retry_a_failure_outside_setup(self):
        scenario = {"discover": [self.failed_run(42)], "jobs": [job(7, "build-test", build_test("Build"))],
                    "annotations": {"7": [LOST]}}
        code, out, reruns = self.run_script(scenario, "--discover", "--rerun")
        self.assertEqual((0, []), (code, reruns), out)
        self.assertEqual(["repos/example/repo/actions/runs/42/attempts/1/jobs?per_page=100&page=1"], self.trace("judged"))
        self.assertIn("not a runner failure", out)

    def test_discovery_keeps_the_verdict_and_newer_pull_request_check(self):
        stamp = (datetime.now(timezone.utc) - timedelta(minutes=1)).isoformat()
        discovered = {"id": 42, "status": "completed", "conclusion": "failure", "run_attempt": 1,
                      "event": "pull_request", "updated_at": stamp}
        scenario = {"annotations": {"7": [LOST]}, "discover": [discovered],
                    "run": {"event": "pull_request", "head_branch": "work/newer"}, "newest": 43}
        for ended, reason in (("Build", "not a runner failure"), ("Restore (locked)", "run 43 is newer")):
            with self.subTest(ended=ended):
                code, out, reruns = self.run_script(dict(scenario, jobs=[job(7, "build-test", build_test(ended))]),
                                                    "--discover", "--rerun")
                self.assertEqual((0, []), (code, reruns), out)
                self.assertIn(reason, out)

    def test_an_unreadable_discovery_reruns_nothing(self):
        code, out, reruns = self.run_script({"broken": True}, "--discover", "--rerun")
        self.assertEqual((1, []), (code, reruns))
        self.assertIn("Could not discover recent failed runs", out)


if __name__ == "__main__":
    unittest.main()
