# SPDX-License-Identifier: Apache-2.0
# Copyright (c) 2026 Jason Furr

"""Decide whether a failed ci.yml run failed only because its runners did, and re-run it once if so.

A job is a runner failure when the runner ended it while it was still setting up, before it built or tested anything of
the change: every step up to the one that ended it is a setup step (the job's own set-up, the checkout, the .NET SDK, a
locked restore, a pinned tool or workload install), and GitHub's annotations say the process was killed (exit code 137) or
the runner was lost. A test failure, a build failure, a timeout or a cancellation is never one, and neither is a runner
lost once a job had begun to build or test. A run is re-run only when every job that neither passed nor was skipped, ci-gate
apart, is a runner failure: GitHub's re-run of failed jobs also re-runs cancelled and timed-out ones, so a run holding one is
never re-run. Only a first attempt is re-run, only if it is still the run's latest attempt, and a pull request's run only if no
newer run of its branch exists, since a re-run joins the pull request's concurrency group and would cancel the newer head's run.
It re-runs the failed jobs and the jobs that need them (ci-gate among them), so nothing a test decided is retried.

Exit status: 0 when every job of the attempt that neither passed nor was skipped, ci-gate apart, is a runner failure (with
--rerun, re-run), 3 when not or when the run may not be re-run, 1 when GitHub could not be read. With --discover,
reconcile completed failed first attempts of ci.yml, leaving merge queue groups to the queue script. This mode
returns 0 after settling the candidates, including runs GitHub confirms are gone, or 1 if the list could not be read
or a candidate is still unresolved.
"""

import argparse
from datetime import datetime, timedelta, timezone
from io import BytesIO
import json
import os
from pathlib import Path
import re
import subprocess
import sys
from urllib.parse import quote
from zipfile import BadZipFile, ZipFile

# Steps that run before anything of the change is built or tested, by the name GitHub's jobs API gives them.
SETUP_STEPS = frozenset({
    "Set up job",
    "Require the runner's .NET 11 runtime",
    "Restore (locked)",
    "Install a secret service",
    "Install gitleaks for the scanner's tests",
    "Install the pinned workflow linter",
    "Install the iOS workload",
    "Install the Android workload",
    "Select Xcode",
})
SETUP_ACTIONS = ("Run actions/checkout@", "Run actions/setup-dotnet@", "Run actions/download-artifact@")
# GitHub's annotations when a runner's process is killed, or the runner is lost, shut down or never acquired.
RUNNER_ENDED = re.compile(r"exit code 137\b|lost communication with the server|received a shutdown signal"
                          r"|was not acquired by Runner|encountered an error while running your job", re.IGNORECASE)
# The aggregate check fails because the jobs it needs failed; it is re-run with them, never judged on its own.
GATE = "ci-gate"
SETTLED = ("success", "skipped")
NOT_RETRYABLE = 3
DISCOVERY_PAGE_SIZE = 100
DISCOVERY_SEARCH_LIMIT = 1000
DISCOVERY_WINDOW = timedelta(hours=2)
MAX_WORKFLOW_RUN_TIME = timedelta(days=35)
CHECKPOINT_ARTIFACT = "ci-runner-retry-checkpoint"
CHECKPOINT_LIMIT = 1_048_576


def is_setup(step):
    name = step.get("name") or ""
    return name in SETUP_STEPS or name.startswith(SETUP_ACTIONS)


def ending_step(steps):
    """The step the job ended in: the first that failed, was cancelled or timed out, else the first that never completed."""
    for step in steps:
        if step.get("conclusion") in ("failure", "cancelled", "timed_out"):
            return step
    return next((step for step in steps if step.get("status") != "completed"), None)


def runner_failure(job, annotations):
    """Why a failed job counts as a runner failure, or None when it does not."""
    steps = sorted(job.get("steps") or [], key=lambda step: step.get("number", 0))
    ended = ending_step(steps)
    if ended is None and steps:
        return None
    reached = steps[:steps.index(ended) + 1] if ended is not None else []
    if not all(is_setup(step) for step in reached):
        return None
    causes = [message for message in annotations if RUNNER_ENDED.search(message)]
    if not causes:
        return None
    where = f"in '{ended['name']}'" if ended is not None else "before its first step"
    return f"the runner ended it {where}: {causes[0]}"


def verdict(jobs, annotations):
    """(retry, lines): retry only when some job, the gate apart, neither passed nor was skipped, and every such job failed
    and is a runner failure. A cancelled or timed-out job, which a re-run of failed jobs would also take, refuses it."""
    unsettled = [job for job in jobs if job.get("name") != GATE and job.get("conclusion") not in SETTLED]
    lines, retry = [], bool(unsettled)
    for job in unsettled:
        if job.get("conclusion") == "failure":
            reason = runner_failure(job, annotations.get(job["id"], []))
            lines.append(f"{job.get('name')}: {reason}" if reason else f"{job.get('name')}: not a runner failure")
        else:
            reason = None
            lines.append(f"{job.get('name')}: ended {job.get('conclusion')}, which is never re-run")
        retry = retry and reason is not None
    if not unsettled:
        lines.append("No job failed apart from the gate.")
    return retry, lines


def still_current(repository, run, attempt):
    """None when the run may be re-run now, else why not: it must be complete, still at the judged attempt, and for a pull
    request the newest run of its branch."""
    body = gh(f"repos/{repository}/actions/runs/{run}")
    if body.get("status") != "completed" or body.get("run_attempt") != attempt:
        return f"run {run} is at attempt {body.get('run_attempt')} ({body.get('status')}), not the judged attempt {attempt}"
    if body.get("event") == "pull_request":
        branch = quote(str(body.get("head_branch") or ""), safe="")
        newest = gh(f"repos/{repository}/actions/workflows/{body['workflow_id']}/runs?event=pull_request&branch={branch}&per_page=1")
        latest = (newest.get("workflow_runs") or [{}])[0].get("id")
        if latest != run:
            return f"run {latest} is newer for branch {body.get('head_branch')}; re-running {run} would cancel it"
    return None


def gh(*args):
    result = subprocess.run(["gh", "api", *args], capture_output=True, text=True, encoding="utf-8", errors="replace")
    if result.returncode:
        raise RuntimeError(f"gh api {' '.join(args)} failed: {result.stderr.strip()}")
    return json.loads(result.stdout) if result.stdout.strip() else None


def read_jobs(repository, run, attempt):
    jobs, page = [], 1
    while True:
        body = gh(f"repos/{repository}/actions/runs/{run}/attempts/{attempt}/jobs?per_page=100&page={page}")
        batch = body.get("jobs") or []
        jobs.extend(batch)
        if len(batch) < 100:
            return jobs
        page += 1


def discovery_pages(repository, earliest, now):
    # Bound the scan by creation time, not status. A completion or re-run can
    # change status between page reads. New runs stay past the upper bound.
    # A run can spend up to 35 days queued or running before it completes.
    second = timedelta(seconds=1)
    earliest_creation = (earliest - MAX_WORKFLOW_RUN_TIME).replace(microsecond=0)
    ranges = [(earliest_creation, now.replace(microsecond=0))]
    route = f"repos/{repository}/actions/workflows/ci.yml/runs"
    while ranges:
        lower, upper = ranges.pop()
        created = quote(f"{lower.isoformat()}..{upper.isoformat()}", safe="")
        query = f"{route}?created={created}&per_page={DISCOVERY_PAGE_SIZE}"
        body = gh(f"{query}&page=1")
        expected = body["total_count"]
        if expected >= DISCOVERY_SEARCH_LIMIT:
            # GitHub caps a filtered search at 1,000 results. Keep both
            # bounds and divide the interval instead of paging a live list.
            if lower == upper:
                raise RuntimeError("the CI run listing reached its search limit in a single second")
            middle = (lower + (upper - lower) / 2).replace(microsecond=0)
            ranges.extend(((lower, middle), (middle + second, upper)))
            continue
        seen, count, page = set(), 0, 1
        while True:
            runs = body["workflow_runs"]
            identifiers = {run.get("id") for run in runs}
            if body["total_count"] != expected or seen.intersection(identifiers):
                raise RuntimeError("the CI run listing changed between pages")
            seen.update(identifiers)
            count += len(runs)
            yield runs
            if count == expected:
                break
            if len(runs) < DISCOVERY_PAGE_SIZE or count > expected:
                raise RuntimeError("the CI run listing ended before every page was read")
            page += 1
            body = gh(f"{query}&page={page}")


def timestamp(value):
    result = datetime.fromisoformat(value.replace("Z", "+00:00"))
    if result.tzinfo is None:
        raise ValueError("a timestamp must include its time zone")
    return result


def recent_failures(repository, earliest, now):
    """Take each failed first attempt completed in the discovery window."""
    selected = set()
    for runs in discovery_pages(repository, earliest, now):
        # Creation order is not completion order. Read every page.
        for run in runs:
            identifier = run.get("id")
            if type(identifier) is not int or identifier <= 0 or run.get("event") == "merge_group":
                continue
            if run.get("status") != "completed" or run.get("conclusion") != "failure" or run.get("run_attempt") != 1:
                continue
            if earliest <= timestamp(run["updated_at"]) <= now:
                selected.add(identifier)
    return selected


def restore_checkpoint(repository, branch):
    # Other workflows can upload artifacts with the same name. Trust only
    # artifacts from the scheduled retry workflow on this default branch.
    artifact_route = f"repos/{repository}/actions/artifacts"
    page = 1
    while True:
        artifacts = gh(f"{artifact_route}?name={CHECKPOINT_ARTIFACT}&per_page=100&page={page}")["artifacts"]
        for artifact in artifacts:
            source = artifact.get("workflow_run")
            if artifact["expired"] or not source or source.get("head_branch") != branch:
                continue
            run = gh(f"repos/{repository}/actions/runs/{int(source['id'])}")
            if (run.get("event") != "schedule" or run.get("head_branch") != branch
                    or run["path"].split("@", 1)[0] != ".github/workflows/retry.yml"):
                continue
            archive = subprocess.run(["gh", "api", f"{artifact_route}/{int(artifact['id'])}/zip"],
                                     check=True, capture_output=True)
            if len(archive.stdout) > CHECKPOINT_LIMIT:
                raise ValueError("the retry checkpoint archive is too large")
            with ZipFile(BytesIO(archive.stdout)) as files:
                entry = files.getinfo("checkpoint.json")
                if entry.file_size > CHECKPOINT_LIMIT:
                    raise ValueError("the retry checkpoint is too large")
                return json.loads(files.read(entry))
        if len(artifacts) < 100:
            break
        page += 1

    # Artifact retention can be shorter than the gap between polls. A
    # successful workflow discovered and settled its candidates; its start
    # bounds that discovery conservatively, even after the artifact expires.
    runs = gh(f"repos/{repository}/actions/workflows/retry.yml/runs?event=schedule&status=success"
              f"&branch={quote(branch, safe='')}&per_page=1")["workflow_runs"]
    return {"discovered_through": runs[0]["run_started_at"], "pending": []} if runs else None


def save_checkpoint(file, through, pending):
    file.parent.mkdir(parents=True, exist_ok=True)
    temporary = file.with_suffix(".tmp")
    temporary.write_text(json.dumps({"discovered_through": through.isoformat(), "pending": sorted(pending)}),
                         encoding="utf-8")
    temporary.replace(file)


def run_is_missing(repository, run):
    # A missing attempt or job does not establish that the run itself is gone.
    # Read the status from the response line, independent of the error body.
    result = subprocess.run(["gh", "api", "--include", f"repos/{repository}/actions/runs/{run}"],
                            capture_output=True, text=True, encoding="utf-8", errors="replace")
    return result.returncode != 0 and re.match(r"HTTP/\d+(?:\.\d+)? 404(?:[ \r\n]|$)", result.stdout) is not None


def discover(repository, now, rerun, file=None, branch=None):
    previous, pending = now, set()
    try:
        if file:
            state = None
            if branch:
                state = restore_checkpoint(repository, branch)
            elif file.exists():
                state = json.loads(file.read_text(encoding="utf-8"))
            if state is not None:
                previous = min(timestamp(state["discovered_through"]), now)
                if not isinstance(state["pending"], list) or any(type(run) is not int or run <= 0 for run in state["pending"]):
                    raise ValueError("invalid pending CI run IDs")
                pending = set(state["pending"])
            # A failed listing preserves the current checkpoint, including a
            # starting point for recovering after a delayed first poll.
            save_checkpoint(file, previous, pending)
        recent = recent_failures(repository, previous - DISCOVERY_WINDOW, now)
        pending.update(recent)
        if file:
            save_checkpoint(file, now, pending)
    except (RuntimeError, KeyError, AttributeError, TypeError, ValueError, OSError, BadZipFile,
            subprocess.CalledProcessError) as error:
        print(f"Could not discover recent failed runs: {error}")
        return 1

    for run in sorted(pending):
        print(f"Checking ci.yml run {run}.")
        if judge(repository, run, 1, rerun) != 1:
            pending.remove(run)
        elif run not in recent and run_is_missing(repository, run):
            print(f"Run {run} is gone and no longer pending.")
            pending.remove(run)
    if file:
        save_checkpoint(file, now, pending)
    return 1 if pending else 0

def judge(repository, run, attempt, rerun):
    try:
        jobs = read_jobs(repository, run, attempt)
        annotations = {job["id"]: [item.get("message") or "" for item in gh(f"repos/{repository}/check-runs/{job['id']}/annotations") or []]
                       for job in jobs if job.get("conclusion") == "failure" and job.get("name") != GATE}
    except (RuntimeError, KeyError, TypeError, ValueError) as error:
        print(f"Not re-run: {error}")
        return 1
    retry, lines = verdict(jobs, annotations)
    for line in lines:
        print(line)
    if not retry:
        print("Not re-run: a job that did not pass is not a runner failure.")
        return NOT_RETRYABLE
    if attempt != 1:
        print(f"Not re-run: attempt {attempt} is already the re-run.")
        return NOT_RETRYABLE
    if rerun:
        try:
            refused = still_current(repository, run, attempt)
        except (RuntimeError, KeyError, TypeError, ValueError, IndexError) as error:
            print(f"Not re-run: {error}")
            return 1
        if refused:
            print(f"Not re-run: {refused}.")
            return NOT_RETRYABLE
        try:
            subprocess.run(["gh", "api", "--method", "POST", f"repos/{repository}/actions/runs/{run}/rerun-failed-jobs"],
                           check=True, capture_output=True, text=True)
        except subprocess.CalledProcessError as error:
            print(f"The re-run was refused: {error.stderr.strip()}")
            return 1
        print(f"Re-ran the failed jobs of run {run} once.")
    else:
        print("Every job that neither passed nor was skipped, ci-gate apart, is a runner failure.")
    return 0


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--repository", required=True, help="owner/name")
    selection = parser.add_mutually_exclusive_group(required=True)
    selection.add_argument("--run", type=int, help="The ci.yml run's id.")
    selection.add_argument("--discover", action="store_true", help="Check recent failed first attempts of ci.yml.")
    parser.add_argument("--attempt", type=int, default=1, help="The attempt to judge; only a first attempt is ever re-run.")
    parser.add_argument("--rerun", action="store_true", help="Re-run the failed jobs when every job that did not pass is a runner failure.")
    args = parser.parse_args()
    if not args.discover:
        return judge(args.repository, args.run, args.attempt, args.rerun)

    checkpoint = os.environ.get("RUNNER_FAILURES_CHECKPOINT")
    return discover(args.repository, datetime.now(timezone.utc), args.rerun,
                    Path(checkpoint) if checkpoint else None, os.environ.get("GITHUB_REF_NAME"))


if __name__ == "__main__":
    sys.exit(main())
