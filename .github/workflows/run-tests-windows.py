# SPDX-License-Identifier: Apache-2.0
# Copyright (c) 2026 Jason Furr

"""Bound the Windows CI share and clean up each test process tree before waiting for output EOF."""

from contextlib import contextmanager, ExitStack
import ctypes
from ctypes import wintypes
import importlib.util
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import time
import uuid

import windows_test_watchdog as watchdog


SCRIPT = Path(__file__).resolve()
JOB_OBJECT_ASSIGN_PROCESS = 0x0001
JOB_OBJECT_QUERY = 0x0004
JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000
JOB_OBJECT_EXTENDED_LIMIT_INFORMATION = 9
PROCESS_QUERY_LIMITED_INFORMATION = 0x1000
SYNCHRONIZE = 0x100000
WAIT_TIMEOUT = 258
kernel = ctypes.WinDLL("kernel32", use_last_error=True)


class BasicLimits(ctypes.Structure):
    _fields_ = [
        ("process_time", ctypes.c_int64), ("job_time", ctypes.c_int64), ("flags", wintypes.DWORD),
        ("min_working_set", ctypes.c_size_t), ("max_working_set", ctypes.c_size_t),
        ("active_process_limit", wintypes.DWORD), ("affinity", ctypes.c_size_t),
        ("priority", wintypes.DWORD), ("scheduling", wintypes.DWORD),
    ]


class ExtendedLimits(ctypes.Structure):
    _fields_ = [
        ("basic", BasicLimits), ("io", ctypes.c_uint64 * 6),
        ("process_memory_limit", ctypes.c_size_t), ("job_memory_limit", ctypes.c_size_t),
        ("peak_process_memory", ctypes.c_size_t), ("peak_job_memory", ctypes.c_size_t),
    ]


def win32(name, result, *arguments):
    function = getattr(kernel, name)
    function.argtypes = arguments
    function.restype = result
    return function


create_job = win32("CreateJobObjectW", wintypes.HANDLE, ctypes.c_void_p, wintypes.LPCWSTR)
set_job_information = win32("SetInformationJobObject", wintypes.BOOL, wintypes.HANDLE, ctypes.c_int,
                            ctypes.c_void_p, wintypes.DWORD)
open_job = win32("OpenJobObjectW", wintypes.HANDLE, wintypes.DWORD, wintypes.BOOL, wintypes.LPCWSTR)
assign_job = win32("AssignProcessToJobObject", wintypes.BOOL, wintypes.HANDLE, wintypes.HANDLE)
terminate_job = win32("TerminateJobObject", wintypes.BOOL, wintypes.HANDLE, wintypes.UINT)
current_process = win32("GetCurrentProcess", wintypes.HANDLE)
close_handle = win32("CloseHandle", wintypes.BOOL, wintypes.HANDLE)
open_process = win32("OpenProcess", wintypes.HANDLE, wintypes.DWORD, wintypes.BOOL, wintypes.DWORD)
in_job = win32("IsProcessInJob", wintypes.BOOL, wintypes.HANDLE, wintypes.HANDLE, ctypes.POINTER(wintypes.BOOL))
wait_handle = win32("WaitForSingleObject", wintypes.DWORD, wintypes.HANDLE, wintypes.DWORD)
counter_ptr = ctypes.POINTER(ctypes.c_int64)
query_counter = win32("QueryPerformanceCounter", wintypes.BOOL, counter_ptr)
query_frequency = win32("QueryPerformanceFrequency", wintypes.BOOL, counter_ptr)
filetime_ptr = ctypes.POINTER(wintypes.FILETIME)
process_times = win32("GetProcessTimes", wintypes.BOOL, wintypes.HANDLE, filetime_ptr, filetime_ptr,
                      filetime_ptr, filetime_ptr)


def check(result):
    if not result:
        raise ctypes.WinError(ctypes.get_last_error())
    return result


def wrapper(mode, *arguments):
    return [sys.executable, str(SCRIPT), mode, *arguments]


def run_command(command):
    # Give the command the same output handles. This wait observes only its exit, so an orphan
    # holding those handles cannot block the job's cleanup in the controller.
    return subprocess.call(command, stdin=subprocess.DEVNULL, stdout=sys.stdout, stderr=sys.stderr)


@contextmanager
def test_job():
    name = f"Local\\Vericairn-CI-{uuid.uuid4()}"
    job = check(create_job(None, name))
    try:
        limits = ExtendedLimits()
        limits.basic.flags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
        check(set_job_information(job, JOB_OBJECT_EXTENDED_LIMIT_INFORMATION, ctypes.byref(limits), ctypes.sizeof(limits)))
        yield name, job
    finally:
        check(close_handle(job))


def contain(command):
    with test_job() as (name, _):
        return run_command(wrapper("--join-job", name, *command))


def join(name, command):
    job = check(open_job(JOB_OBJECT_ASSIGN_PROCESS, False, name))
    try:
        check(assign_job(job, current_process()))
    finally:
        check(close_handle(job))
    # The helper joins before spawning anything. Only its outside controller keeps the job handle.
    return run_command(command)


def run_tests():
    # Keep the share, output parsing and retry decisions in the existing runner.
    source = SCRIPT.parent.parent / "scripts" / "run-tests.py"
    sys.path.insert(0, str(source.parent))
    spec = importlib.util.spec_from_file_location("run_tests", source)
    runner = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(runner)
    stream = runner.run
    runner.run = lambda command: stream(wrapper("--contain", *command))
    arguments = sys.argv[1:]
    if os.environ.get("VERICAIRN_CI_TEST_ACTIVITY") and arguments[:2] == ["--share", "1"]:
        os.environ["VERICAIRN_CI_HANG_CHECK"] = "1"
        return runner.run_and_retry([
            "dotnet", "test", "--project", "tests/Vericairn.Records.Tests", "--no-build",
            "--configuration", "Release", "--", "--filter-method",
            "Vericairn.Records.Tests.CiWindowsHangCheckTests.StaysRunningUntilTheCiWatchdogStopsTheHostAndItsChild",
        ])
    return runner.main()


def created_ns(process):
    created, exited, kernel_time, user_time = (wintypes.FILETIME() for _ in range(4))
    check(process_times(process, ctypes.byref(created), ctypes.byref(exited),
                        ctypes.byref(kernel_time), ctypes.byref(user_time)))
    # FILETIME counts 100 ns ticks since 1601. Use Unix nanoseconds to compare with the file.
    return ((created.dwHighDateTime << 32 | created.dwLowDateTime) - 116444736000000000) * 100


def diagnose(job_name, activity, deadline):
    job = check(open_job(JOB_OBJECT_QUERY, False, job_name))
    now_ms = time.time_ns() // 1_000_000
    hosts = {}
    with ExitStack() as handles:
        handles.callback(close_handle, job)
        for events in sorted(activity.glob("*.jsonl")):
            if not events.stem.isascii() or not events.stem.isdecimal():
                continue
            pid = int(events.stem)
            if not 0 < pid <= 0xFFFFFFFF:
                continue
            process = open_process(PROCESS_QUERY_LIMITED_INFORMATION | SYNCHRONIZE, False, pid)
            if not process:
                continue
            handles.callback(close_handle, process)
            member = wintypes.BOOL()
            if not in_job(process, job, ctypes.byref(member)) or not member.value:
                continue
            if wait_handle(process, 0) == WAIT_TIMEOUT:
                try:
                    # A completed host's PID might have since been reused by a different child.
                    if created_ns(process) <= events.stat().st_mtime_ns:
                        hosts[pid] = []
                        hosts[pid] = watchdog.active_tests(events, now_ms)
                except (OSError, ValueError, KeyError, TypeError):
                    print(f"Could not read activity for test host PID {pid}.", flush=True)
        watchdog.report(hosts, os.environ.get("GITHUB_STEP_SUMMARY"))
        watchdog.dump_hosts(hosts, os.environ["VERICAIRN_CI_DUMP_MARKER"], job_name, deadline)


def launcher_age():
    # Stopwatch.GetTimestamp in PowerShell and these Windows calls use the same monotonic counter.
    started = int(os.environ["VERICAIRN_CI_TEST_STARTED_TICKS"])
    counter, frequency = ctypes.c_int64(), ctypes.c_int64()
    check(query_frequency(ctypes.byref(frequency)))
    check(query_counter(ctypes.byref(counter)))
    if not 0 <= started <= counter.value:
        raise ValueError("The Windows CI launcher timestamp is invalid.")
    return (counter.value - started) / frequency.value


@contextmanager
def launch_job(command, environment, stop):
    with test_job() as (name, job):
        process = subprocess.Popen(wrapper("--join-job", name, *command), env=environment, stdin=subprocess.DEVNULL)
        try:
            yield name, process
        finally:
            # Stop the descendants even if another process briefly holds a query handle.
            check(terminate_job(job, watchdog.TIMEOUT_EXIT))
            # The bootstrap may still be outside the job if it never reached --join-job.
            if process.poll() is None:
                process.kill()
                process.wait(timeout=max(0, stop - time.monotonic()))


def collect_diagnostics(test_job_name, activity, marker, diagnostic_stop):
    deadline = min(diagnostic_stop, time.monotonic() + watchdog.DUMP_BUDGET_SECONDS)
    if deadline <= time.monotonic():
        raise ValueError("The Windows test diagnostic budget expired before collection started.")
    environment = watchdog.diagnostics_environment(marker)
    command = wrapper("--diagnose", test_job_name, str(activity), str(deadline))
    with launch_job(command, environment, diagnostic_stop) as (_, collector):
        if collector.wait(timeout=max(0, deadline - time.monotonic())) != 0:
            raise ValueError("The Windows test diagnostic worker failed.")


def run_with_watchdog(arguments):
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    budget = watchdog.time_limit(os.environ.get("VERICAIRN_CI_TEST_TIMEOUT_SECONDS"))
    now = time.monotonic()
    diagnose_at, diagnostic_stop, stop = watchdog.deadlines(budget, launcher_age(), now)
    if diagnose_at <= time.monotonic():
        print("::error::Windows test launcher reached its time limit before starting the share.", flush=True)
        return watchdog.TIMEOUT_EXIT
    marker = f"ci-dump-{uuid.uuid4()}"
    # RUNNER_TEMP is cleaned by the runner. The watchdog does no directory cleanup at the deadline.
    activity = tempfile.mkdtemp(prefix="vericairn-test-activity-", dir=os.environ["RUNNER_TEMP"])
    environment = watchdog.environment(watchdog.SYSTEM_ENV + watchdog.TEST_ENV, marker)
    environment["VERICAIRN_CI_TEST_ACTIVITY"] = activity
    environment["xUnit__synchronousReporting"] = "1"
    setup = ["pwsh.exe", "-NoProfile", "-NonInteractive", "-File", str(SCRIPT.with_name("run-windows-share.ps1"))]
    # The outer job covers toolchain setup, discovery, tests and retries. Per-command jobs
    # still close their own descendants before the existing test runner waits for output EOF.
    with launch_job([*setup, *arguments], environment, stop) as (name, process):
        return watchdog.wait_for_tests(
            process, max(0, diagnose_at - time.monotonic()),
            lambda: collect_diagnostics(name, activity, marker, diagnostic_stop),
        )


def probe():
    # A grandchild keeps the stdout pipe open after the test command exits. Its own sleep
    # exceeds the time allowed to reach EOF, so normal exit cannot make this check pass.
    host = """
import subprocess
import sys

subprocess.Popen([sys.executable, "-c", "import time; time.sleep(25)"],
                 stdin=subprocess.DEVNULL, stdout=sys.stdout, stderr=sys.stderr)
print("Test host exited", flush=True)
sys.exit(37)
"""
    allowed = ("SystemRoot", "WINDIR", "PATH", "TEMP", "TMP")
    environment = {name: os.environ[name] for name in allowed if name in os.environ}
    environment["VERICAIRN_CI_PROBE"] = "1"
    result = subprocess.run(wrapper("--contain", sys.executable, "-c", host), env=environment,
                            stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, timeout=12)
    if result.returncode != 37 or result.stdout.strip() != "Test host exited":
        raise RuntimeError(f"Windows test cleanup probe returned exit code {result.returncode} or unexpected output.")
    print("Windows test cleanup closed the orphan's output and preserved the test host's exit code.")
    return 0


if __name__ == "__main__":
    arguments = sys.argv[1:]
    if arguments[:1] == ["--contain"]:
        sys.exit(contain(arguments[1:]))
    if arguments[:1] == ["--join-job"]:
        sys.exit(join(arguments[1], arguments[2:]))
    if arguments[:1] == ["--run-tests"]:
        sys.argv[1:] = arguments[1:]
        sys.exit(run_tests())
    if arguments == ["--probe"]:
        sys.exit(probe())
    if arguments[:1] == ["--diagnose"]:
        sys.exit(diagnose(arguments[1], Path(arguments[2]), float(arguments[3])))
    try:
        sys.exit(run_with_watchdog(arguments))
    except (OSError, ValueError, KeyError, subprocess.SubprocessError) as error:
        print(f"::error::Windows test watchdog failed: {error}", flush=True)
        sys.exit(watchdog.WATCHDOG_FAILURE_EXIT)
