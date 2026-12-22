# SPDX-License-Identifier: Apache-2.0
# Copyright (c) 2026 Jason Furr

"""Track the cases still running at the Windows CI deadline and keep bounded stack dumps."""

import html
import json
import os
from pathlib import Path
import subprocess
import sys
import time


TIMEOUT_EXIT = 124
DUMP_BUDGET_SECONDS = 35
DUMP_DIRECTORY = Path("artifacts/test-hangs")
SYSTEM_ENV = (
    "SystemRoot", "SystemDrive", "WINDIR", "COMSPEC", "PATH", "PATHEXT", "TEMP", "TMP",
    "USERPROFILE", "APPDATA", "LOCALAPPDATA", "ProgramData", "ProgramFiles", "ProgramFiles(x86)",
    "ALLUSERSPROFILE", "HOMEDRIVE", "HOMEPATH", "HOME", "RUNNER_TRACKING_ID",
)
TEST_ENV = (
    "CI", "GITHUB_ACTIONS", "GITHUB_STEP_SUMMARY", "GITHUB_WORKSPACE", "RUNNER_TEMP", "RUNNER_OS",
    "DOTNET_ROOT", "DOTNET_ROOT_X64", "DOTNET_CLI_HOME", "DOTNET_MULTILEVEL_LOOKUP",
    "INCLUDE", "LIB", "LIBPATH", "VCToolsInstallDir", "VSINSTALLDIR", "WindowsSdkDir",
    "VERICAIRN_TEST_NATIVE_C_COMPILER",
)


def environment(names, marker):
    allowed = {name: os.environ[name] for name in names if name in os.environ}
    allowed["VERICAIRN_CI_DUMP_MARKER"] = marker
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
    print(f"::error::{heading}.", flush=True)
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
    for index, pid in enumerate(hosts):
        remaining = deadline - time.monotonic()
        if remaining <= 0:
            print("The Windows test dump budget expired.", flush=True)
            break
        result = DUMP_DIRECTORY / f"test-host-{pid}.dmp"
        try:
            dump = subprocess.run([sys.executable, "-B", str(helper), str(pid), str(result)],
                                  env=dump_environment, stdin=subprocess.DEVNULL,
                                  stdout=subprocess.DEVNULL,
                                  timeout=remaining / (len(hosts) - index), check=False)
            if dump.returncode == 0:
                print(f"Kept an environment-checked stacks-only dump for test host PID {pid}.", flush=True)
            else:
                print(f"No publishable dump for test host PID {pid} (exit {dump.returncode}).", flush=True)
        except subprocess.TimeoutExpired:
            print(f"Dump collection for test host PID {pid} timed out.", flush=True)


def wait_for_tests(process, seconds, collect):
    try:
        return process.wait(timeout=seconds)
    except subprocess.TimeoutExpired:
        try:
            collect()
        except (OSError, ValueError) as error:
            print(f"Windows test hang diagnostics failed: {error}", flush=True)
        return TIMEOUT_EXIT
