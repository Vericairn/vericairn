# SPDX-License-Identifier: Apache-2.0
# Copyright (c) 2026 Jason Furr

"""Track the cases still running at the Windows CI deadline and keep bounded stack dumps."""

import html
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import time


TIMEOUT_EXIT = 124
WATCHDOG_FAILURE_EXIT = 125
TIME_LIMIT_SECONDS = 40 * 60
DUMP_BUDGET_SECONDS = 35
DUMP_DIRECTORY = Path("artifacts/test-reports/windows-hangs")
SYSTEM_ENV = (
    "SystemRoot", "SystemDrive", "WINDIR", "COMSPEC", "PATH", "PATHEXT", "TEMP", "TMP",
    "USERPROFILE", "APPDATA", "LOCALAPPDATA", "ProgramData", "ProgramFiles", "ProgramFiles(x86)",
    "ALLUSERSPROFILE", "HOMEDRIVE", "HOMEPATH", "HOME", "RUNNER_TRACKING_ID",
    "ProgramW6432", "PROCESSOR_ARCHITECTURE", "PROCESSOR_IDENTIFIER", "NUMBER_OF_PROCESSORS", "PSModulePath",
)
CREDENTIAL_NAME_PARTS = ("KEY", "TOKEN", "SECRET", "PASSWORD", "CREDENTIAL")
# These settings can embed authentication even when their names do not identify a credential.
# Keep Git's count and indexed keys and values together when excluding inherited runtime config.
AUTH_CONFIG_ENV = {"GIT_CONFIG_COUNT", "GIT_CONFIG_PARAMETERS", "VSS_NUGET_EXTERNAL_FEED_ENDPOINTS"}


def time_limit(override):
    if not override:
        return TIME_LIMIT_SECONDS
    seconds = int(override)
    if seconds <= 0:
        raise ValueError("The Windows CI time limit must be a positive number of seconds.")
    return min(seconds, TIME_LIMIT_SECONDS)


def deadlines(budget, launcher_age, now):
    stop = now + budget - launcher_age
    # Start diagnosis one minute early by default. Reserve time to stop and reap the job.
    return stop - min(60, budget / 3), stop - min(10, budget / 6), stop


def environment(names, marker):
    allowed = {name: os.environ[name] for name in names if name in os.environ}
    allowed["VERICAIRN_CI_DUMP_MARKER"] = marker
    return allowed


def share_environment(marker):
    # Use the hosted runner's settings for toolchain setup and tests. Diagnostics use SYSTEM_ENV.
    inherited = {}
    for name, value in os.environ.items():
        upper = name.upper()
        if (upper in AUTH_CONFIG_ENV
                or upper.startswith("GIT_CONFIG_VALUE_")
                or any(part in upper for part in CREDENTIAL_NAME_PARTS)):
            continue
        inherited[name] = value
    inherited["VERICAIRN_CI_DUMP_MARKER"] = marker
    return inherited


def diagnostics_environment(marker):
    allowed = environment(SYSTEM_ENV + ("GITHUB_STEP_SUMMARY",), marker)
    allowed["PYTHONIOENCODING"] = "utf-8:replace"
    return allowed


def active_tests(activity, now_ms):
    """Read the test host's complete activity records, leaving a concurrent final write alone."""
    started = {}
    with activity.open(encoding="utf-8", errors="replace") as events:
        for line in events:
            if not line.endswith("\n"):
                break
            event = json.loads(line)
            if event["event"] == "start":
                started[event["id"]] = event["name"], event["startedUnixMs"]
            elif event["event"] == "finish":
                started.pop(event["id"], None)
    return [(" ".join(name.split()), max(0, (now_ms - start_ms) // 1000))
            for name, start_ms in started.values()]


def report(hosts, summary):
    heading = "Windows test step reached its time limit"
    rows = []
    for pid, tests in hosts.items():
        for name, seconds in tests:
            minutes, seconds = divmod(seconds, 60)
            elapsed = f" (running for {minutes}m {seconds:02d}s, PID {pid})"
            print(f"  {name}{elapsed}", flush=True)
            rows.append(f"- <code>{html.escape(name)}</code>{elapsed}\n")
    if not rows:
        note = "No named test was still running when diagnostics started."
        print(note, flush=True)
        rows.append(f"{note}\n")
    if summary:
        try:
            with open(summary, "a", encoding="utf-8") as output:
                output.write(f"### {heading}\n\n")
                output.writelines(rows)
        except OSError as error:
            print(f"Could not write the Windows hang summary: {error}", flush=True)


def dump_hosts(hosts, marker, job_name, deadline):
    if not hosts:
        return
    DUMP_DIRECTORY.mkdir(parents=True, exist_ok=True)
    helper = Path(__file__).with_name("windows_test_dump.py")
    dump_environment = environment(SYSTEM_ENV, marker)
    dump_environment["VERICAIRN_CI_DUMP_JOB"] = job_name
    # The reports upload is recursive. A killed writer can leave raw partials behind, so
    # stage on the same volume outside that tree and move only a validated dump into it.
    with tempfile.TemporaryDirectory(prefix="windows-dump-", dir=DUMP_DIRECTORY.parent.parent) as staging:
        for index, pid in enumerate(hosts):
            remaining = deadline - time.monotonic()
            if remaining <= 0:
                print("The Windows test dump budget expired.", flush=True)
                break
            staged = Path(staging) / f"test-host-{pid}.dmp"
            try:
                dump = subprocess.run([sys.executable, "-B", str(helper), str(pid), str(staged)],
                                      env=dump_environment, stdin=subprocess.DEVNULL,
                                      stdout=subprocess.DEVNULL,
                                      timeout=remaining / (len(hosts) - index), check=False)
                if dump.returncode == 0:
                    staged.replace(DUMP_DIRECTORY / staged.name)
                    print(f"Kept an environment-checked stacks-only dump for test host PID {pid}.", flush=True)
                else:
                    print(f"No publishable dump for test host PID {pid} (exit {dump.returncode}).", flush=True)
            except subprocess.TimeoutExpired:
                print(f"Dump collection for test host PID {pid} timed out.", flush=True)


def wait_for_tests(process, seconds, collect):
    try:
        return process.wait(timeout=seconds)
    except subprocess.TimeoutExpired:
        print("::error::Windows test step reached its time limit.", flush=True)
        try:
            collect()
        except (OSError, ValueError, subprocess.TimeoutExpired) as error:
            print(f"Windows test hang diagnostics failed: {error}", flush=True)
        return TIMEOUT_EXIT
