# SPDX-License-Identifier: Apache-2.0
# Copyright (c) 2026 Jason Furr

"""Capture and validate a filtered Windows test-host minidump before it can be uploaded."""

import argparse
import os
from pathlib import Path
import struct
import sys
import tempfile


# Microsoft MINIDUMP_TYPE. MiniDumpNormal (0) supplies the baseline stacks and metadata.
DUMP_FLAGS = (
    0x00000008    # MiniDumpFilterMemory removes stack data unnecessary for unwinding.
    | 0x00000080  # MiniDumpFilterModulePaths removes private details from module paths.
    | 0x00000400  # MiniDumpWithoutOptionalData omits nonessential memory regions.
    | 0x00004000  # MiniDumpWithoutAuxiliaryState asks the .NET runtime's helper for less memory; keep_stack_memory drops the rest.
)
ALLOWED_HEADER_FLAGS = (
    DUMP_FLAGS
    | 0x00000010  # MiniDumpScanMemory marks references to modules already in the module list.
    | 0x00020000  # MiniDumpIgnoreInaccessibleMemory changes read-error handling without adding data.
    | 0x00200000  # MiniDumpWithAvxXStateContext keeps extended registers in each thread's context; DbgHelp sets it itself.
)
THREAD_LIST = 3
MEMORY_LIST = 5
METADATA_STREAMS = {
    4,   # ModuleListStream
    7,   # SystemInfoStream
    13,  # FunctionTableStream (address ranges and unwind codes of compiled code, needed to walk its stacks)
    15,  # MiscInfoStream (process ID, times, and machine information)
    21,  # SystemMemoryInfoStream (system-wide counters)
    22,  # ProcessVmCountersStream (process memory counters)
    24,  # ThreadNamesStream
}
HEADER = struct.Struct("<4s5IQ")
DIRECTORY_ENTRY = struct.Struct("<III")
THREAD = struct.Struct("<IIIIQQIIII")
MEMORY_RANGE = struct.Struct("<QII")
COUNT = struct.Struct("<I")


def region(data, offset, size):
    if size and (offset < HEADER.size or offset + size > len(data)):
        raise ValueError("Minidump data is out of bounds.")
    return memoryview(data)[offset:offset + size]


def records(stream, layout):
    if len(stream) < COUNT.size:
        raise ValueError("Minidump record table is truncated.")
    count, = COUNT.unpack_from(stream)
    if len(stream) != COUNT.size + count * layout.size:
        raise ValueError("Minidump record table has an invalid size.")
    return layout.iter_unpack(stream[COUNT.size:])


def header(data):
    if len(data) < HEADER.size:
        raise ValueError("Minidump header is truncated.")
    signature, version, entries, directory, _, _, flags = HEADER.unpack_from(data)
    if signature != b"MDMP" or version & 0xFFFF != 0xA793:
        raise ValueError("Minidump header is invalid.")
    return directory, entries * DIRECTORY_ENTRY.size, flags


def belongs_to_a_stack(memory, stacks):
    address, size, offset = memory
    return any(start <= address and address + size <= start + length and offset == location + address - start
               for start, length, location in stacks)


def keep_stack_memory(data):
    """Drop each captured memory range outside the thread stacks and clear its bytes.

    The .NET runtime's dump helper adds thousands of small ranges that no dump type or callback turns off. Anything this
    does not recognize is left as it is, for validate_dump to refuse.
    """
    directory, directory_size, _ = header(data)
    entries = list(DIRECTORY_ENTRY.iter_unpack(region(data, directory, directory_size)))
    threads = [entry for entry in entries if entry[0] == THREAD_LIST]
    memories = [entry for entry in entries if entry[0] == MEMORY_LIST]
    if len(threads) != 1 or len(memories) != 1:
        return data
    _, threads_size, threads_offset = threads[0]
    _, memory_size, memory_offset = memories[0]
    used = [(0, HEADER.size), (directory, directory_size)] + [(offset, size) for _, size, offset in entries]
    stacks = []
    for _, _, _, _, _, address, size, offset, context_size, context_offset in records(
            region(data, threads_offset, threads_size), THREAD):
        stacks.append((address, size, offset))
        used += [(offset, size), (context_offset, context_size)]
    kept, dropped = [], []
    for memory in records(region(data, memory_offset, memory_size), MEMORY_RANGE):
        region(data, memory[2], memory[1])
        (kept if belongs_to_a_stack(memory, stacks) else dropped).append(memory)
    if not dropped:
        return data

    result = bytearray(data)
    for _, size, offset in dropped:
        result[offset:offset + size] = bytes(size)
    # A dropped range can share its bytes with something that stays.
    for offset, size in used:
        result[offset:offset + size] = data[offset:offset + size]
    table = COUNT.pack(len(kept)) + b"".join(MEMORY_RANGE.pack(*memory) for memory in kept)
    result[memory_offset:memory_offset + memory_size] = table.ljust(memory_size, b"\0")
    entry = directory + entries.index(memories[0]) * DIRECTORY_ENTRY.size
    result[entry:entry + DIRECTORY_ENTRY.size] = DIRECTORY_ENTRY.pack(MEMORY_LIST, len(table), memory_offset)
    return bytes(result)


def validate_dump(data, marker):
    """Require a filtered minidump whose only captured memory ranges belong to thread stacks."""
    directory, directory_size, flags = header(data)
    # DbgHelp need not echo the requested filters. Validate the contents even when no bits are set.
    disallowed = flags & ~ALLOWED_HEADER_FLAGS
    if disallowed:
        raise ValueError(
            f"Minidump flags are not allowed (header {flags:#010x}, requested {DUMP_FLAGS:#010x}, "
            f"disallowed {disallowed:#010x})."
        )
    streams = {}
    refused = []
    for kind, size, offset in DIRECTORY_ENTRY.iter_unpack(region(data, directory, directory_size)):
        if kind == 0 and size == 0:  # DbgHelp may pad its directory with unused entries.
            continue
        if kind in streams or kind not in {THREAD_LIST, MEMORY_LIST} | METADATA_STREAMS:
            refused.append(f"type {kind}, {size} bytes")
            continue
        streams[kind] = region(data, offset, size)
    if refused:
        raise ValueError(f"Minidump contains an unexpected or duplicate stream ({'; '.join(refused)}).")
    if not {THREAD_LIST, MEMORY_LIST} <= streams.keys():
        raise ValueError("Minidump is missing a thread list or memory list stream.")

    stacks = []
    has_context = False
    for _, _, _, _, _, address, size, offset, context_size, context_offset in records(streams[THREAD_LIST], THREAD):
        region(data, context_offset, context_size)
        if size:
            region(data, offset, size)
            stacks.append((address, size, offset))
            has_context = has_context or context_size > 0
    if not has_context:
        raise ValueError("Minidump contains no thread stack with register context.")
    for memory in records(streams[MEMORY_LIST], MEMORY_RANGE):
        region(data, memory[2], memory[1])
        if not belongs_to_a_stack(memory, stacks):
            raise ValueError("Minidump contains memory outside thread stacks.")

    if not marker or any(marker.encode(encoding) in data for encoding in ("utf-8", "utf-16-le")):
        raise ValueError("Minidump environment marker is missing from the check or present in the dump.")


def describe_dump(data, marker):
    """Hang check only, never merged: print the dump's shape (types, sizes and counts), and no address, name or content."""
    def say(text):
        print(f"ci-22 dump shape: {text}", file=sys.stderr, flush=True)

    try:
        _, _, entries, directory, _, _, flags = HEADER.unpack_from(data)
        say(f"{len(data)} bytes, flags {flags:#010x}, {entries} streams")
        table = list(DIRECTORY_ENTRY.iter_unpack(data[directory:directory + entries * DIRECTORY_ENTRY.size]))
        allowed = {THREAD_LIST, MEMORY_LIST} | METADATA_STREAMS
        for kind, size, _ in table:
            say(f"stream type {kind}, {size} bytes{'' if kind in allowed or kind == size == 0 else ', NOT ALLOWED'}")
        parts = {kind: data[offset:offset + size] for kind, size, offset in table}
        threads = list(THREAD.iter_unpack(parts[THREAD_LIST][COUNT.size:]))
        stacks = [(row[5], row[6], row[7]) for row in threads if row[6]]
        say(f"{len(threads)} threads, {len(stacks)} with a stack, context sizes {sorted({row[8] for row in threads})}")
        ranges = list(MEMORY_RANGE.iter_unpack(parts[MEMORY_LIST][COUNT.size:]))
        outside = [size for address, size, offset in ranges
                   if not any(start <= address and address + size <= start + length and offset == location + address - start
                              for start, length, location in stacks)]
        say(f"{len(ranges)} memory ranges, {len(outside)} outside thread stacks, their sizes {sorted(outside)[:40]}")
        say(f"environment marker present: {any(marker.encode(e) in data for e in ('utf-8', 'utf-16-le'))}")
    except (KeyError, struct.error) as error:
        say(f"could not be read further: {type(error).__name__}")


def write_dump(pid, stream, job_name):
    # Load this only in the Windows diagnostic worker. The validator also runs in the cross-platform script tests.
    import ctypes
    from ctypes import wintypes
    import msvcrt

    system32_only = 0x800  # LOAD_LIBRARY_SEARCH_SYSTEM32
    kernel = ctypes.WinDLL("kernel32.dll", use_last_error=True, winmode=system32_only)
    dbghelp = ctypes.WinDLL("dbghelp.dll", use_last_error=True, winmode=system32_only)

    class CallbackInputHeader(ctypes.Structure):
        # minidumpapiset.h uses four-byte packing, including when HANDLE is eight bytes.
        _pack_ = 4
        _fields_ = [("process_id", wintypes.DWORD), ("process", wintypes.HANDLE), ("kind", wintypes.ULONG)]

    callback_type = ctypes.WINFUNCTYPE(
        wintypes.BOOL, ctypes.c_void_p, ctypes.POINTER(CallbackInputHeader), ctypes.POINTER(wintypes.ULONG))

    @callback_type
    def filter_memory(_, arguments, result):
        kind = arguments.contents.kind
        if kind in (1, 2):  # ThreadCallback and ThreadExCallback
            # Basic thread metadata, the filtered stack, and register context are needed to unwind the stack.
            # Clear the instruction window and other optional thread memory.
            result[0] &= 0x0001 | 0x0002 | 0x0004
        # Decline extra memory, a kernel dump, memory exclusions, and skipping read failures, respectively.
        return kind not in (5, 7, 9, 14)

    class CallbackInfo(ctypes.Structure):
        _pack_ = 4
        _fields_ = [("function", callback_type), ("parameter", ctypes.c_void_p)]

    open_process = kernel.OpenProcess
    open_process.argtypes = (wintypes.DWORD, wintypes.BOOL, wintypes.DWORD)
    open_process.restype = wintypes.HANDLE
    close_handle = kernel.CloseHandle
    close_handle.argtypes = (wintypes.HANDLE,)
    close_handle.restype = wintypes.BOOL
    open_job = kernel.OpenJobObjectW
    open_job.argtypes = (wintypes.DWORD, wintypes.BOOL, wintypes.LPCWSTR)
    open_job.restype = wintypes.HANDLE
    is_process_in_job = kernel.IsProcessInJob
    is_process_in_job.argtypes = (wintypes.HANDLE, wintypes.HANDLE, ctypes.POINTER(wintypes.BOOL))
    is_process_in_job.restype = wintypes.BOOL
    minidump = dbghelp.MiniDumpWriteDump
    minidump.argtypes = (wintypes.HANDLE, wintypes.DWORD, wintypes.HANDLE, wintypes.DWORD,
                         ctypes.c_void_p, ctypes.c_void_p, ctypes.POINTER(CallbackInfo))
    minidump.restype = wintypes.BOOL

    process = open_process(0x0400 | 0x0010, False, pid)  # PROCESS_QUERY_INFORMATION | PROCESS_VM_READ
    if not process:
        raise ctypes.WinError(ctypes.get_last_error())
    try:
        job = open_job(0x0004, False, job_name)  # JOB_OBJECT_QUERY
        if not job:
            raise ctypes.WinError(ctypes.get_last_error())
        try:
            belongs = wintypes.BOOL()
            if not is_process_in_job(process, job, ctypes.byref(belongs)):
                raise ctypes.WinError(ctypes.get_last_error())
            if not belongs.value:
                raise ValueError("Dump target is outside the Windows test job.")
        finally:
            # Keep the controller as the only job handle owner while collecting the dump.
            close_handle(job)
        callback = CallbackInfo(filter_memory, None)
        if not minidump(process, pid, msvcrt.get_osfhandle(stream.fileno()), DUMP_FLAGS, None, None, ctypes.byref(callback)):
            raise ctypes.WinError(ctypes.get_last_error())
    finally:
        close_handle(process)


def capture_dump(pid, destination, marker, job_name):
    # Only the final .dmp is uploaded. A worker killed during capture can leave only an unpublishable .partial file.
    if not marker:
        raise ValueError("Minidump validation needs an environment marker.")
    if not job_name:
        raise ValueError("Minidump capture needs the Windows test job name.")
    with tempfile.NamedTemporaryFile(dir=destination.parent, suffix=".partial", delete=False) as stream:
        partial = Path(stream.name)
        try:
            write_dump(pid, stream, job_name)
            stream.close()
            raw = partial.read_bytes()
            describe_dump(raw, marker)
            data = keep_stack_memory(raw)
            describe_dump(data, marker)
            validate_dump(data, marker)
            partial.write_bytes(data)
            partial.replace(destination)
        finally:
            stream.close()
            partial.unlink(missing_ok=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("pid", type=int)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    try:
        capture_dump(args.pid, args.output, os.environ.get("VERICAIRN_CI_DUMP_MARKER"),
                     os.environ.get("VERICAIRN_CI_DUMP_JOB"))
    except (OSError, ValueError) as error:
        print(f"Windows test stack dump failed: {error}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
