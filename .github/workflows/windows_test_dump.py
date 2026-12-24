# SPDX-License-Identifier: Apache-2.0
# Copyright (c) 2026 Jason Furr

"""Capture and validate a filtered Windows test-host minidump before it can be uploaded."""

import argparse
import ntpath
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
    | 0x00004000  # MiniDumpWithoutAuxiliaryState asks the .NET runtime's helper for less memory; the rebuild drops the rest.
)
ALLOWED_HEADER_FLAGS = (
    DUMP_FLAGS
    | 0x00000010  # MiniDumpScanMemory marks references to modules already in the module list.
    | 0x00020000  # MiniDumpIgnoreInaccessibleMemory changes read-error handling without adding data.
    | 0x00200000  # MiniDumpWithAvxXStateContext keeps extended registers in each thread's context; DbgHelp sets it itself.
)
# The SDK's minidumpapiset.h uses four-byte packing. RVAs are file offsets.
THREAD_LIST, MODULE_LIST, MEMORY_LIST, SYSTEM_INFO, FUNCTION_TABLE, THREAD_NAMES = (3, 4, 5, 7, 13, 24)
REQUIRED_STREAMS = {THREAD_LIST, MEMORY_LIST, SYSTEM_INFO}
METADATA_STREAMS = {MODULE_LIST, FUNCTION_TABLE, THREAD_NAMES}
HEADER = struct.Struct("<4s5IQ")
DIRECTORY_ENTRY = struct.Struct("<III")
THREAD = struct.Struct("<IIIIQQIIII")
MEMORY_RANGE = struct.Struct("<QII")
MODULE = struct.Struct("<Q21I2Q")
SYSTEM = struct.Struct("<3H2B5I2H6I")
FUNCTION_HEADER = struct.Struct("<6I")
FUNCTION_DESCRIPTOR = struct.Struct("<3Q2I")
THREAD_NAME = struct.Struct("<IQ")
CODEVIEW_PDB70 = struct.Struct("<4s16sI")
CODEVIEW_PDB20 = struct.Struct("<4sIII")
DEBUG_MISC = struct.Struct("<IIB3x")
COUNT = struct.Struct("<I")
# By PROCESSOR_ARCHITECTURE_AMD64 and _ARM64: the bytes of winnt.h's CONTEXT and of one function table entry, RUNTIME_FUNCTION
# and IMAGE_ARM64_RUNTIME_FUNCTION_ENTRY.
RECORD_SIZES = {9: (1232, 12), 12: (912, 8)}
NATIVE_DESCRIPTOR_SIZE = 136  # ntdll's DYNAMIC_FUNCTION_TABLE on 64-bit Windows, as the hosted dumps also give it.
CONTEXT_FLAGS = struct.Struct("<48xI")
CONTEXT_AMD64_XSTATE = 0x00100040
CONTEXT_EX = struct.Struct("<iIiIiI")  # An offset from this record and a length for the whole, the CONTEXT and the XSTATE.


def region(data, offset, size):
    if offset < 0 or size > len(data) - offset:
        raise ValueError("Minidump data is out of bounds.")
    return data[offset:offset + size]


def records(stream, layout):
    count, = COUNT.unpack(region(stream, 0, COUNT.size))
    if len(stream) != COUNT.size + count * layout.size:
        raise ValueError("Minidump record table has an invalid size.")
    return layout.iter_unpack(stream[COUNT.size:])


def table(layout, rows):
    return COUNT.pack(len(rows)) + b"".join(layout.pack(*row) for row in rows)


def filename(name):
    basename = ntpath.basename(name)
    invalid = (b"", b".", b"..") if isinstance(name, bytes) else ("", ".", "..")
    colon = b":" if isinstance(name, bytes) else ":"
    if basename in invalid or colon in basename:
        raise ValueError("Minidump symbol file has an invalid name.")
    return basename


def utf16(contents):
    try:
        return contents.decode("utf-16-le")
    except UnicodeDecodeError:
        raise ValueError("Minidump UTF-16 string is invalid.") from None


def codeview(record):
    layout = {b"RSDS": CODEVIEW_PDB70, b"NB10": CODEVIEW_PDB20}.get(record[:4])
    if layout is None or len(record) <= layout.size:
        raise ValueError("Minidump CodeView record has an invalid layout.")
    fields = layout.unpack_from(record)
    if layout == CODEVIEW_PDB20 and fields[1] != 0:
        raise ValueError("Minidump CodeView record is not a standalone PDB reference.")
    name, terminator, padding = record[layout.size:].partition(b"\0")
    if not terminator or any(padding):
        raise ValueError("Minidump CodeView filename has an invalid terminator or padding.")
    return layout.pack(*fields) + filename(name) + b"\0"


def debug_misc(record):
    kind, length, wide = DEBUG_MISC.unpack(region(record, 0, DEBUG_MISC.size))
    if kind != 1 or length != len(record) or length % 4 or wide not in (0, 1):
        raise ValueError("Minidump miscellaneous debug record has an invalid layout.")
    contents = record[DEBUG_MISC.size:]
    if wide:
        name, terminator, padding = utf16(contents).partition("\0")
        terminated = (filename(name) + "\0").encode("utf-16-le")
        padding_size = 2 * len(padding)
        padding_is_zero = not padding.strip("\0")
    else:
        name, terminator, padding = contents.partition(b"\0")
        terminated = filename(name) + b"\0"
        padding_size = len(padding)
        padding_is_zero = not any(padding)
    if not terminator or padding_size >= 4 or not padding_is_zero:
        raise ValueError("Minidump miscellaneous debug filename has invalid padding or terminator.")
    terminated += bytes(-len(terminated) % 4)
    return DEBUG_MISC.pack(kind, DEBUG_MISC.size + len(terminated), wide) + terminated


def thread_context(record, size):
    """Check a context's size: its architecture's, or on x64 the one that its extended registers' own lengths give."""
    if len(record) == size:
        return record
    if size == 1232 and len(record) >= size + CONTEXT_EX.size:
        flags, = CONTEXT_FLAGS.unpack_from(record)
        whole, length, legacy, legacy_length, state, state_length = CONTEXT_EX.unpack_from(record, size)
        # The buffer has up to 63 more bytes, because the extended registers start at a multiple of 64.
        if (flags & CONTEXT_AMD64_XSTATE == CONTEXT_AMD64_XSTATE and (whole, legacy, legacy_length) == (-size, -size, size) and
                state >= CONTEXT_EX.size and length == size + state + state_length and length <= len(record) < length + 64):
            return record
    raise ValueError(f"Minidump thread context has an unrecognized size ({len(record)} bytes).")


def function_table(stream, documented_entry_size):
    if len(stream) < FUNCTION_HEADER.size:
        raise ValueError("Minidump function table header is truncated.")
    header_size, descriptor_size, native_size, entry_size, count, pad = FUNCTION_HEADER.unpack_from(stream)
    if (header_size != FUNCTION_HEADER.size or descriptor_size != FUNCTION_DESCRIPTOR.size or
            (count or native_size or entry_size) and
            (native_size, entry_size) != (NATIVE_DESCRIPTOR_SIZE, documented_entry_size) or
            pad >= 8 or header_size + pad > len(stream) or
            count > (len(stream) - header_size - pad) // (descriptor_size + native_size)):
        raise ValueError("Minidump function table header has invalid sizes or count.")

    # Lay out the tables at eight-byte boundaries in the new file.
    result = bytearray(FUNCTION_HEADER.pack(header_size, descriptor_size, native_size, entry_size, count, 0))
    offset = header_size + pad
    for _ in range(count):
        minimum, maximum, base, entry_count, padding = FUNCTION_DESCRIPTOR.unpack(
            region(stream, offset, descriptor_size))
        offset += descriptor_size
        length = native_size + entry_count * entry_size
        if minimum > maximum or padding >= 8 or length + padding > len(stream) - offset:
            raise ValueError("Minidump function table descriptor has invalid addresses, size or padding.")
        aligned = -(len(result) + descriptor_size + length) % 8
        result += FUNCTION_DESCRIPTOR.pack(minimum, maximum, base, entry_count, aligned)
        result += region(stream, offset, length) + bytes(aligned)
        offset += length + padding
    # DbgHelp can leave a zero-filled reservation at the end of this source stream.
    if any(stream[offset:]):
        raise ValueError("Minidump function table has unexpected data after its descriptors.")
    return result


def check_regions(data, regions, *, coverage):
    end = 0
    for start, stop in sorted(regions):
        if start < end:
            raise ValueError("Minidump data regions overlap.")
        if coverage and (start - end >= 8 or any(data[end:start])):
            raise ValueError("Minidump has an unaccounted gap between data regions.")
        end = stop
    if coverage and end != len(data):
        raise ValueError("Minidump has unaccounted data after its last region.")


class DumpReader:
    def __init__(self, data, *, rebuild):
        self.data = data
        self.rebuild = rebuild
        self.regions = [(0, HEADER.size)]
        self.entries = {}
        self.streams = {}
        signature, version, count, directory, checksum, timestamp, flags = HEADER.unpack(
            region(data, 0, HEADER.size))
        if signature != b"MDMP" or version & 0xFFFF != 0xA793 or (checksum and not rebuild):
            raise ValueError("Minidump header is invalid.")
        # DbgHelp need not echo the requested filters. Validate the contents even when no bits are set.
        disallowed = flags & ~ALLOWED_HEADER_FLAGS
        if disallowed:
            raise ValueError(
                f"Minidump flags are not allowed (header {flags:#010x}, requested {DUMP_FLAGS:#010x}, "
                f"disallowed {disallowed:#010x})."
            )

        for kind, size, offset in DIRECTORY_ENTRY.iter_unpack(
                self.read(directory, count * DIRECTORY_ENTRY.size)):
            if rebuild and kind not in REQUIRED_STREAMS | METADATA_STREAMS:
                print(f"Dropped minidump stream type {kind}, {size} bytes.", file=sys.stderr, flush=True)
                continue
            if kind in self.entries or kind not in REQUIRED_STREAMS | METADATA_STREAMS:
                raise ValueError(f"Minidump contains an unexpected or duplicate stream (type {kind}, {size} bytes).")
            self.entries[kind] = offset
            self.streams[kind] = self.read(offset, size)
        if not REQUIRED_STREAMS <= self.streams.keys():
            raise ValueError("Minidump is missing a thread list, memory list or system information stream.")
        directory_end = HEADER.size + len(self.streams) * DIRECTORY_ENTRY.size
        self.output = bytearray(directory_end) if rebuild else None
        self.output_entries = []
        self.header = HEADER.pack(signature, version, len(self.streams), HEADER.size, 0, timestamp, flags)

    def read(self, offset, size, *, thread_memory=False):
        if offset < HEADER.size:
            raise ValueError("Minidump RVA is out of bounds.")
        contents = region(self.data, offset, size)
        if not self.rebuild or thread_memory:
            self.regions.append((offset, offset + size))
        return contents

    def keep(self, offset, original, contents):
        if not self.rebuild:
            if original != contents:
                raise ValueError("Minidump has unnormalized stream fields, paths or padding.")
            return offset
        self.output += bytes(-len(self.output) % 8)
        rva = len(self.output)
        if rva + len(contents) > 0xFFFFFFFF:
            raise ValueError("Minidump output exceeds the 32-bit RVA limit.")
        self.output += contents
        return rva

    def stream(self, kind, contents):
        offset = self.keep(self.entries[kind], self.streams[kind], contents)
        if self.rebuild:
            self.output_entries.append(DIRECTORY_ENTRY.pack(kind, len(contents), offset))

    def string(self, offset, *, symbol=False):
        length, = COUNT.unpack(region(self.data, offset, COUNT.size))
        if length % 2:
            raise ValueError("Minidump string has an odd byte length.")
        original = self.read(offset, COUNT.size + length + 2)
        contents = utf16(original[COUNT.size:-2])
        if original[-2:] != b"\0\0" or "\0" in contents:
            raise ValueError("Minidump string has an invalid terminator.")
        encoded = (filename(contents) if symbol else contents).encode("utf-16-le")
        return self.keep(offset, original, COUNT.pack(len(encoded)) + encoded + b"\0\0")

    def blob(self, size, offset, *, transform=None, thread_memory=False):
        if not size:
            if offset and not self.rebuild:
                raise ValueError("Minidump empty record has a nonzero RVA.")
            return 0, 0
        original = self.read(offset, size, thread_memory=thread_memory)
        contents = transform(original) if transform else original
        return len(contents), self.keep(offset, original, contents)

    def finish(self):
        check_regions(self.data, self.regions, coverage=not self.rebuild)
        if self.rebuild:
            self.output[:HEADER.size] = self.header
            self.output[HEADER.size:HEADER.size + len(self.output_entries) * DIRECTORY_ENTRY.size] = (
                b"".join(self.output_entries))
            return bytes(self.output)


def read_threads(reader, documented_context_size):
    threads = []
    stacks = {}
    has_context = False
    for row in records(reader.streams[THREAD_LIST], THREAD):
        address, size, offset, context_size, context = row[5:]
        if address + size > 1 << 64:
            raise ValueError("Minidump stack is out of bounds in memory.")
        stack = address, size, offset
        if size and stack not in stacks:
            stacks[stack] = (address, *reader.blob(size, offset, thread_memory=True))
        location = stacks[stack][2] if size else reader.blob(size, offset)[1]
        context_size, context = reader.blob(context_size, context, thread_memory=True,
                                            transform=lambda record: thread_context(record, documented_context_size))
        has_context |= bool(size and context_size)
        threads.append((*row[:7], location, context_size, context))
    if not has_context:
        raise ValueError("Minidump contains no thread stack with register context.")

    # The source memory table may contain ranges beyond the stacks. Check its layout and references.
    memory = list(records(reader.streams[MEMORY_LIST], MEMORY_RANGE))
    for address, size, offset in memory:
        if size and (offset < HEADER.size or size > len(reader.data) - offset or address + size > 1 << 64):
            raise ValueError("Minidump memory range is out of bounds.")
    if reader.rebuild:
        memory = list(stacks.values())
    elif len(memory) != len(stacks) or set(memory) != stacks.keys():
        raise ValueError("Minidump memory list does not name exactly the stacks and may name memory outside thread stacks.")
    reader.stream(THREAD_LIST, table(THREAD, threads))
    reader.stream(MEMORY_LIST, table(MEMORY_RANGE, memory))


def read_metadata(reader):
    if MODULE_LIST in reader.streams:
        modules = []
        for row in records(reader.streams[MODULE_LIST], MODULE):
            name = reader.string(row[4], symbol=True)
            cv = reader.blob(*row[18:20], transform=codeview)
            misc = reader.blob(*row[20:22], transform=debug_misc)
            modules.append((*row[:4], name, *row[5:18], *cv, *misc, 0, 0))
        reader.stream(MODULE_LIST, table(MODULE, modules))
    stream = reader.streams[SYSTEM_INFO]
    if len(stream) != SYSTEM.size:
        raise ValueError("Minidump system information has an invalid size.")
    fields = list(SYSTEM.unpack(stream))
    if fields[0] not in RECORD_SIZES:
        raise ValueError(f"Minidump processor architecture {fields[0]} is not recognized.")
    context_size, entry_size = RECORD_SIZES[fields[0]]
    if fields[9]:
        fields[9] = reader.string(fields[9])
    fields[11] = 0  # Reserved2
    fields[-2:] = (0, 0)  # OtherCpuInfo uses only the two 64-bit feature values in the CPU union.
    reader.stream(SYSTEM_INFO, SYSTEM.pack(*fields))
    if FUNCTION_TABLE in reader.streams:
        reader.stream(FUNCTION_TABLE, function_table(reader.streams[FUNCTION_TABLE], entry_size))
    if THREAD_NAMES in reader.streams:
        names = [(thread_id, reader.string(offset))
                 for thread_id, offset in records(reader.streams[THREAD_NAMES], THREAD_NAME)]
        reader.stream(THREAD_NAMES, table(THREAD_NAME, names))
    return context_size


def build_stack_dump(data):
    """Build a fresh minidump from the thread stacks, contexts and recognized metadata."""
    source = DumpReader(bytes(data), rebuild=True)
    read_threads(source, read_metadata(source))
    return source.finish()


def validate_dump(data, marker):
    """Read the finished minidump and account for every byte and captured memory range."""
    reader = DumpReader(data, rebuild=False)
    read_threads(reader, read_metadata(reader))
    reader.finish()
    if not marker or any(marker.encode(encoding) in data for encoding in ("utf-8", "utf-16-le")):
        raise ValueError("Minidump environment marker is missing from the check or present in the dump.")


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
    # The watchdog promotes only a successfully completed .dmp from its staging folder.
    if not marker:
        raise ValueError("Minidump validation needs an environment marker.")
    if not job_name:
        raise ValueError("Minidump capture needs the Windows test job name.")
    with tempfile.NamedTemporaryFile(dir=destination.parent, suffix=".partial", delete=False) as stream:
        partial = Path(stream.name)
        try:
            write_dump(pid, stream, job_name)
            stream.close()
            data = build_stack_dump(partial.read_bytes())
            validate_dump(data, marker)
            destination.write_bytes(data)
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
