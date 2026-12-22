# SPDX-License-Identifier: Apache-2.0
# Copyright (c) 2026 Jason Furr

"""Run each Windows test command in a job that cleans up before the test runner waits for output EOF."""

import ctypes
from ctypes import wintypes
import importlib.util
import os
from pathlib import Path
import subprocess
import sys
import uuid


SCRIPT = Path(__file__).resolve()
JOB_OBJECT_ASSIGN_PROCESS = 0x0001
JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000
JOB_OBJECT_EXTENDED_LIMIT_INFORMATION = 9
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
current_process = win32("GetCurrentProcess", wintypes.HANDLE)
close_handle = win32("CloseHandle", wintypes.BOOL, wintypes.HANDLE)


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


def contain(command):
    name = f"Local\\Vericairn-CI-{uuid.uuid4()}"
    job = check(create_job(None, name))
    try:
        limits = ExtendedLimits()
        limits.basic.flags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
        check(set_job_information(job, JOB_OBJECT_EXTENDED_LIMIT_INFORMATION, ctypes.byref(limits), ctypes.sizeof(limits)))
        return run_command(wrapper("--join-job", name, *command))
    finally:
        check(close_handle(job))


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
    return runner.main()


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
    if arguments == ["--probe"]:
        sys.exit(probe())
    sys.exit(run_tests())
