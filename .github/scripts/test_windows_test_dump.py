# SPDX-License-Identifier: Apache-2.0
# Copyright (c) 2026 Jason Furr

from contextlib import redirect_stderr
import importlib.util
import io
from pathlib import Path
import struct
import tempfile
import unittest
from unittest.mock import patch


SOURCE = Path(__file__).resolve().parents[1] / "workflows" / "windows_test_dump.py"
FLAGS = 0x00004488  # Filter stack memory and module paths, omit optional data and the runtime helper's memory.
MARKER = "inert-check-marker"
JOB = r"Local\Vericairn-CI-inert-job-name"
AMD64, ARM64 = 9, 12
CONTEXT = bytes(range(48)) + struct.pack("<I", 0x0010001F) + b"registers".ljust(1180, b"r")
# With the sizes of a hosted dump: 0x40 marks extended registers, whose CONTEXT_EX follows the 1232 bytes.
EXTENDED_CONTEXT = (CONTEXT[:48] + struct.pack("<I", 0x0010005F) + CONTEXT[52:] +
                    struct.pack("<iIiIiI", -1232, 1616, -1232, 1232, 48, 336) + b"extended registers".ljust(407, b"x"))


def system_info(csd=0, architecture=AMD64):
    return struct.pack("<3H2B5I2H6I", architecture, 6, 1, 4, 1, 10, 0, 42, 2, csd, 0, 0, 0, 1, 2, 3, 0, 0)


def dump_bytes(*, flags=FLAGS, extra_stream=None, memory_address=0x1000, memory_offset=0, stack=b"stack bytes", helper=(),
               context=CONTEXT, architecture=AMD64):
    """One x64 thread and a memory descriptor pointing at the same stack bytes, then optional helper ranges."""
    stream_count = 3 + (extra_stream is not None)
    system = system_info(architecture=architecture)
    thread_offset = 32 + 12 * stream_count + len(system)
    memory_offset_in_file = thread_offset + 52
    memory_size = 20 + 16 * len(helper)
    context_offset = memory_offset_in_file + memory_size
    stack_offset = context_offset + len(context)
    header = struct.pack("<4s5IQ", b"MDMP", 0xA793, stream_count, 32, 0, 0, flags)
    directory = struct.pack("<9I", 3, 52, thread_offset, 5, memory_size, memory_offset_in_file, 7, len(system), thread_offset - len(system))
    if extra_stream is not None:
        directory += struct.pack("<3I", extra_stream, 4, stack_offset + len(stack))
    thread = struct.pack("<5I2Q4I", 1, 42, 0, 0, 0, 0x9000, 0x1000, len(stack), stack_offset,
                         len(context), context_offset)
    memory = struct.pack("<IQ2I", 1 + len(helper), memory_address, len(stack), stack_offset + memory_offset)
    tail = stack + (bytes(4) if extra_stream is not None else b"")
    for index, contents in enumerate(helper):
        memory += struct.pack("<Q2I", 0x7000_0000 + 16 * index, len(contents), stack_offset + len(tail))
        tail += contents
    return header + directory + system + thread + memory + context + tail


def directory(data):
    count, offset = struct.unpack_from("<II", data, 8)
    return {kind: (size, rva) for kind, size, rva in
            struct.iter_unpack("<III", data[offset:offset + 12 * count])}


def payload(data, kind):
    size, rva = directory(data)[kind]
    return data[rva:rva + size]


def dump_string(text):
    contents = text.encode("utf-16-le")
    return struct.pack("<I", len(contents)) + contents + b"\0\0"


def read_string(data, rva):
    size, = struct.unpack_from("<I", data, rva)
    return data[rva:rva + 6 + size]


def metadata_strings(data):
    return [read_string(data, struct.unpack_from(fmt, payload(data, kind), offset)[0])
            for kind, offset, fmt in ((4, 24, "<I"), (7, 24, "<I"), (24, 8, "<Q"))]


def thread_payloads(data):
    return [((address, data[stack:stack + size]), data[context:context + context_size])
            for _, _, _, _, _, address, size, stack, context_size, context
            in struct.iter_unpack("<IIIIQQIIII", payload(data, 3)[4:])]


def function_table(native_size=136, entry_size=12, count=1):
    """A table of one-entry descriptors whose native descriptors and entries have the given sizes."""
    descriptor = struct.pack("<3Q2I", 0x1000, 0x2000, 0x1000, 1, 4) + b"native".ljust(native_size, b"n") + b"e" * entry_size + b"pads"
    return struct.pack("<6I", 24, 32, native_size, entry_size, count, 0) + descriptor * count


def metadata_dump(*, function=None, module_name="example.dll", codeview_name=None, misc_name=None,
                  thread_names=True, counter_streams=(), **base_options):
    """Add documented streams and their records to a dump with one thread."""
    base = dump_bytes(**base_options)
    entries = directory(base)
    data = bytearray(base)

    def append(contents):
        offset = len(data)
        data.extend(contents)
        return offset

    def stream(kind, contents):
        entries[kind] = len(contents), append(contents)

    name = append(dump_string(module_name))
    codeview = b"RSDS" + bytes(range(16)) + struct.pack("<I", 3) + codeview_name + b"\0" if codeview_name else b""
    misc_string = misc_name.encode("utf-16-le") + b"\0\0" if misc_name else b""
    misc_string += bytes(-len(misc_string) % 4)
    misc = struct.pack("<IIB3s", 1, 12 + len(misc_string), 1, b"pad") + misc_string if misc_string else b""
    stream(4, struct.pack("<IQ4I13I4I2Q", 1, 0x10000, 4096, 0x1234, 42, name, *range(13),
                          len(codeview), append(codeview) if codeview else 0,
                          len(misc), append(misc) if misc else 0, 0, 0))
    csd = append(dump_string("Service Pack 1"))
    stream(7, system_info(csd, base_options.get("architecture", AMD64)))
    if function is not None:
        stream(13, function)
    if thread_names:
        stream(24, struct.pack("<IIQ", 1, 42, append(dump_string("Test thread"))))
    for kind in counter_streams:
        stream(kind, b"counter")
    offset = append(b"".join(struct.pack("<III", kind, size, rva) for kind, (size, rva) in entries.items()))
    struct.pack_into("<II", data, 8, len(entries), offset)
    return data


class WindowsTestDumpTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        spec = importlib.util.spec_from_file_location("windows_test_dump", SOURCE)
        cls.dump = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(cls.dump)

    def test_filtered_thread_stack_is_accepted(self):
        self.dump.validate_dump(dump_bytes(), MARKER)

    def test_the_function_table_of_compiled_code_is_accepted(self):
        for architecture, context, entry_size in ((AMD64, CONTEXT, 12), (ARM64, CONTEXT[:912], 8)):
            with self.subTest(architecture=architecture):
                function = function_table(entry_size=entry_size)
                kept = self.dump.build_stack_dump(bytes(metadata_dump(function=function, architecture=architecture, context=context)))
                self.dump.validate_dump(kept, MARKER)
                padding = -(24 + 32 + 136 + entry_size) % 8
                self.assertEqual(function[56:-4] + bytes(padding), payload(kept, 13)[56:])

    def test_refuses_a_function_table_whose_records_have_another_size(self):
        for architecture, context, native_size, entry_size in (
                (AMD64, CONTEXT, 136, 13), (AMD64, CONTEXT, 136, 11), (AMD64, CONTEXT, 136, 8), (AMD64, CONTEXT, 136, 0),
                (AMD64, CONTEXT, 137, 12), (AMD64, CONTEXT, 88, 12), (AMD64, CONTEXT, 0, 12),
                (ARM64, CONTEXT[:912], 136, 12), (ARM64, CONTEXT[:912], 136, 9), (ARM64, CONTEXT[:912], 144, 8)):
            for count in (0, 1):
                with self.subTest(architecture=architecture, native_size=native_size, entry_size=entry_size, count=count):
                    self.assert_refused(metadata_dump(function=function_table(native_size, entry_size, count),
                                                      architecture=architecture, context=context), "function table header has invalid sizes")

    def test_refuses_a_dump_without_a_recognized_architecture(self):
        for architecture in (0, 5, 6, 0xFFFF):  # x86, ARM, Itanium and unknown
            with self.subTest(architecture=architecture):
                self.assert_refused(dump_bytes(architecture=architecture), f"architecture {architecture} is not recognized")
        data = bytearray(dump_bytes())
        struct.pack_into("<I", data, 56, 24)  # Its directory entry names thread names instead.
        self.assert_refused(data, "missing a thread list, memory list or system information")

    def test_a_context_with_extended_registers_is_kept_whole(self):
        data = dump_bytes(context=EXTENDED_CONTEXT)
        kept = self.dump.build_stack_dump(data)
        self.dump.validate_dump(kept, MARKER)
        self.assertEqual(thread_payloads(data), thread_payloads(kept))

    def test_refuses_a_context_whose_size_its_architecture_does_not_give(self):
        def extended(*lengths, flags=0x0010005F):
            return EXTENDED_CONTEXT[:48] + struct.pack("<I", flags) + EXTENDED_CONTEXT[52:1232] + struct.pack("<iIiIiI", *lengths) + EXTENDED_CONTEXT[1256:]

        for reason, context, architecture in (
                ("one byte more", CONTEXT + b"x", AMD64), ("one byte less", CONTEXT[:-1], AMD64), ("an empty tail", CONTEXT + bytes(431), AMD64),
                ("past its registers", EXTENDED_CONTEXT + b"x" * 17, AMD64), ("before its registers end", EXTENDED_CONTEXT[:1615], AMD64),
                ("no flag for its registers", extended(-1232, 1616, -1232, 1232, 48, 336, flags=0x0010001F), AMD64),
                ("a longer whole", extended(-1232, 1617, -1232, 1232, 48, 336), AMD64),
                ("a shorter CONTEXT", extended(-1232, 1616, -1232, 1231, 48, 336), AMD64),
                ("registers inside CONTEXT_EX", extended(-1232, 1616, -1232, 1232, 8, 376), AMD64),
                ("an x64 context", CONTEXT, ARM64), ("an x64 context with extended registers", EXTENDED_CONTEXT, ARM64), ("an ARM64 context", CONTEXT[:912], AMD64)):
            with self.subTest(reason=reason):
                self.assert_refused(dump_bytes(context=context, architecture=architecture), r"thread context has an unrecognized size")

    def test_requests_no_memory_from_the_runtime_helper(self):
        self.assertEqual(FLAGS, self.dump.DUMP_FLAGS)
        self.assertTrue(self.dump.DUMP_FLAGS & 0x4000)

    def test_accepts_harmless_header_flags(self):
        for flags in (FLAGS | 0x10, FLAGS | 0x20000, FLAGS | 0x200000,
                      FLAGS & ~0x8, FLAGS & ~0x80, FLAGS & ~0x400, FLAGS & ~0x4000, 0):
            with self.subTest(flags=f"{flags:#010x}"):
                self.dump.validate_dump(dump_bytes(flags=flags), MARKER)

    def test_rejects_extra_memory_outside_the_thread_stack(self):
        with self.assertRaisesRegex(ValueError, "outside thread stacks"):
            self.dump.validate_dump(dump_bytes(memory_address=0x9000), MARKER)

    def test_rejects_a_stack_address_whose_bytes_point_elsewhere_in_the_file(self):
        with self.assertRaisesRegex(ValueError, "outside thread stacks"):
            self.dump.validate_dump(dump_bytes(memory_offset=-4), MARKER)

    def test_refuses_each_data_adding_or_unknown_flag_and_reports_it(self):
        harmless = FLAGS | 0x10 | 0x20000 | 0x200000
        for bit in range(64):
            refused = 1 << bit
            if harmless & refused:
                continue
            flags = FLAGS | refused
            with self.subTest(bit=bit), self.assertRaisesRegex(
                    ValueError, rf"header {flags:#010x}, requested {FLAGS:#010x}, disallowed {refused:#010x}"):
                self.dump.validate_dump(dump_bytes(flags=flags), MARKER)

    def test_harmless_header_does_not_override_content_checks(self):
        for reason, contents in (
                ("unexpected or duplicate stream", {"extra_stream": 9}),
                ("outside thread stacks", {"memory_address": 0x9000}),
                ("environment marker", {"stack": MARKER.encode("utf-16-le")})):
            with self.subTest(reason=reason), self.assertRaisesRegex(ValueError, reason):
                self.dump.validate_dump(dump_bytes(flags=0, **contents), MARKER)

    def test_rejects_full_memory_and_unexpected_streams(self):
        for stream in (3, 9, 0xFFFF):
            with self.subTest(stream=stream), self.assertRaisesRegex(
                    ValueError, rf"unexpected or duplicate stream \(type {stream}, 4 bytes\)"):
                self.dump.validate_dump(dump_bytes(extra_stream=stream), MARKER)

    def test_rejects_environment_marker_in_either_encoding(self):
        for encoding in ("utf-8", "utf-16-le"):
            with self.subTest(encoding=encoding), self.assertRaisesRegex(ValueError, "environment marker"):
                self.dump.validate_dump(dump_bytes(stack=MARKER.encode(encoding)), MARKER)

    def test_rejects_truncation(self):
        with self.assertRaisesRegex(ValueError, "bounds"):
            self.dump.validate_dump(dump_bytes()[:-1], MARKER)

    def test_keeps_the_stacks_and_drops_what_the_runtime_helper_added(self):
        added = (b"heap", b"more of the heap", MARKER.encode())
        data = dump_bytes(helper=added)
        with self.assertRaisesRegex(ValueError, "outside thread stacks"):
            self.dump.validate_dump(data, MARKER)
        kept = self.dump.build_stack_dump(data)
        self.dump.validate_dump(kept, MARKER)
        self.assertLess(len(kept), len(data))
        self.assertEqual(thread_payloads(data), thread_payloads(kept))
        for contents in added:
            self.assertNotIn(contents, kept)
        self.assertNotIn(struct.pack("<Q", 0x7000_0000), kept)

    def test_rebuilding_a_dump_of_stacks_alone_is_idempotent(self):
        kept = self.dump.build_stack_dump(dump_bytes())
        self.assertEqual(kept, self.dump.build_stack_dump(kept))

    def test_a_range_beside_a_stack_is_dropped_without_touching_the_stack(self):
        # The range starts inside the stack and runs past its end, in memory and in the file.
        data = bytearray(dump_bytes(helper=(b"next",)))
        descriptor = data.index(struct.pack("<QI", 0x7000_0000, 4))
        stack_offset = bytes(data).index(b"stack bytes")
        struct.pack_into("<Q2I", data, descriptor, 0x1006, 9, stack_offset + 6)
        kept = self.dump.build_stack_dump(bytes(data))
        self.dump.validate_dump(kept, MARKER)
        self.assertIn(b"stack bytes", kept)
        self.assertNotIn(b"next", kept)

    def test_capture_refuses_bad_flags_duplicate_kept_streams_and_marker(self):
        for reason, data in (
                ("environment marker", dump_bytes(stack=MARKER.encode(), helper=(b"heap",))),
                ("unexpected or duplicate stream", dump_bytes(extra_stream=5, helper=(b"heap",))),
                ("not allowed", dump_bytes(flags=FLAGS | 0x2, helper=(b"heap",)))):
            with self.subTest(reason=reason), self.assertRaisesRegex(ValueError, reason):
                self.dump.validate_dump(self.dump.build_stack_dump(data), MARKER)

    def test_refuses_a_dropped_range_outside_the_file(self):
        with self.assertRaisesRegex(ValueError, "bounds"):
            self.dump.build_stack_dump(dump_bytes(helper=(b"heap",))[:-1])

    def test_dump_requires_the_test_job_name(self):
        with tempfile.TemporaryDirectory() as folder:
            destination = Path(folder) / "test-host.dmp"
            with patch.object(self.dump, "write_dump", side_effect=lambda _, out, job: out.write(dump_bytes())) as write:
                with self.assertRaisesRegex(ValueError, "test job"):
                    self.dump.capture_dump(42, destination, MARKER, None)
                write.assert_not_called()
            self.assertEqual([], list(destination.parent.iterdir()))

    def test_only_a_validated_dump_reaches_the_artifact_path(self):
        with tempfile.TemporaryDirectory() as folder:
            destination = Path(folder) / "test-host.dmp"
            for data, valid in ((dump_bytes(stack=MARKER.encode()), False), (dump_bytes(), True)):
                with self.subTest(valid=valid), patch.object(self.dump, "write_dump", side_effect=lambda _, out, job: out.write(data)):
                    if valid:
                        self.dump.capture_dump(42, destination, MARKER, JOB)
                        self.assertEqual(self.dump.build_stack_dump(data), destination.read_bytes())
                    else:
                        with self.assertRaisesRegex(ValueError, "environment marker"):
                            self.dump.capture_dump(42, destination, MARKER, JOB)
                        self.assertEqual([], list(destination.parent.iterdir()))

    def test_the_artifact_holds_the_stacks_without_the_helper_memory(self):
        with tempfile.TemporaryDirectory() as folder:
            destination = Path(folder) / "test-host.dmp"
            data = dump_bytes(helper=(b"heap",))
            with patch.object(self.dump, "write_dump", side_effect=lambda _, out, job: out.write(data)):
                self.dump.capture_dump(42, destination, MARKER, JOB)
            self.assertEqual(self.dump.build_stack_dump(data), destination.read_bytes())
            self.assertNotIn(b"heap", destination.read_bytes())
            self.assertEqual([destination], list(destination.parent.iterdir()))

    def test_rebuild_drops_unreferenced_tail_after_a_removed_descriptor(self):
        data = dump_bytes(helper=(b"discarded heap",)) + b"unreferenced tail"
        kept = self.dump.build_stack_dump(data)
        self.dump.validate_dump(kept, MARKER)
        self.assertNotIn(b"unreferenced tail", kept)
        self.assertEqual(thread_payloads(data), thread_payloads(kept))
        self.assert_invalid_as_written(kept + b"unreferenced tail", "after")

    def test_refuses_function_table_header_cut_short_over_a_dropped_range(self):
        data = bytearray(dump_bytes(extra_stream=13, helper=(b"heap",)))
        _, offset = directory(data)[13]
        _, memory = directory(data)[5]
        struct.pack_into("<I", data, memory + 32, offset)
        with self.assertRaisesRegex(ValueError, "function table"):
            self.dump.build_stack_dump(bytes(data))
        self.assert_invalid_as_written(data, "function table")

    def test_keeps_stack_overlapping_original_memory_table(self):
        data = bytearray(dump_bytes(helper=(b"heap",)))
        _, threads = directory(data)[3]
        _, memory = directory(data)[5]
        struct.pack_into("<I", data, threads + 40, memory + 20)
        struct.pack_into("<I", data, memory + 16, memory + 20)
        kept = self.dump.build_stack_dump(bytes(data))
        self.dump.validate_dump(kept, MARKER)
        self.assertEqual(thread_payloads(data), thread_payloads(kept))

    def test_keeps_service_pack_string_inside_a_dropped_range(self):
        data = metadata_dump()
        size, memory = directory(data)[5]
        _, system = directory(data)[7]
        csd, = struct.unpack_from("<I", data, system + 24)
        old_csd = read_string(data, csd)
        offset = len(data)
        data.extend(struct.pack("<I", 2) + data[memory + 4:memory + size] +
                    struct.pack("<QII", 0x70000000, len(old_csd), csd))
        directory_rva, = struct.unpack_from("<I", data, 12)
        struct.pack_into("<II", data, directory_rva + 16, 36, offset)
        kept = self.dump.build_stack_dump(bytes(data))
        self.dump.validate_dump(kept, MARKER)
        self.assertEqual(metadata_strings(data), metadata_strings(kept))
        self.assertEqual(thread_payloads(data), thread_payloads(kept))

    def assert_refused(self, data, reason):
        """Neither rebuilt nor accepted as it is written."""
        with self.assertRaisesRegex(ValueError, reason):
            self.dump.build_stack_dump(bytes(data))
        self.assert_invalid_as_written(data, reason)

    def assert_invalid_as_written(self, data, reason):
        with self.assertRaisesRegex(ValueError, reason):
            self.dump.validate_dump(bytes(data), MARKER)

    def test_refuses_names_outside_the_file_and_odd_string_lengths(self):
        for invalid_rva in (True, False):
            data = metadata_dump()
            _, thread_names = directory(data)[24]
            if invalid_rva:
                struct.pack_into("<Q", data, thread_names + 8, len(data))
            else:
                name, = struct.unpack_from("<Q", data, thread_names + 8)
                struct.pack_into("<I", data, name, 3)
            reason = "bounds" if invalid_rva else "odd byte length"
            with self.subTest(invalid_rva=invalid_rva):
                with self.assertRaisesRegex(ValueError, reason):
                    self.dump.build_stack_dump(bytes(data))
                self.assert_invalid_as_written(data, reason)

    def test_refuses_overflowing_count_in_a_kept_stream(self):
        data = metadata_dump()
        _, modules = directory(data)[4]
        struct.pack_into("<I", data, modules, 0xFFFFFFFF)
        with self.assertRaisesRegex(ValueError, "table"):
            self.dump.build_stack_dump(bytes(data))
        self.assert_invalid_as_written(data, "table")

    def test_two_threads_sharing_a_stack_point_to_one_copy(self):
        data = bytearray(dump_bytes())
        thread = payload(data, 3)[4:]
        offset = len(data)
        context = CONTEXT[::-1]
        data.extend(context)
        second = bytearray(thread)
        struct.pack_into("<I", second, 0, 43)
        struct.pack_into("<II", second, 40, len(context), offset)
        struct.pack_into("<II", data, 36, 100, len(data))
        data.extend(struct.pack("<I", 2) + thread + second)
        descriptor = payload(data, 5)[4:]
        struct.pack_into("<II", data, 48, 36, len(data))
        data.extend(struct.pack("<I", 2) + descriptor * 2)
        kept = self.dump.build_stack_dump(bytes(data))
        self.dump.validate_dump(kept, MARKER)
        self.assertEqual(thread_payloads(data), thread_payloads(kept))
        self.assertEqual(1, kept.count(b"stack bytes"))
        self.assertEqual(20, len(payload(kept, 5)))

    def test_refuses_context_overlapping_a_stack(self):
        data = bytearray(dump_bytes())
        for kind, offset in ((3, 36), (5, 12)):  # The stack starts three bytes earlier, in the context.
            record = directory(data)[kind][1] + offset
            size, rva = struct.unpack_from("<2I", data, record)
            struct.pack_into("<2I", data, record, size + 3, rva - 3)
        for check in (lambda: self.dump.build_stack_dump(bytes(data)),
                      lambda: self.dump.validate_dump(bytes(data), MARKER)):
            with self.assertRaisesRegex(ValueError, "overlap"):
                check()

    def test_empty_function_table_and_module_without_codeview_are_kept(self):
        function = struct.pack("<6I", 24, 32, 0, 0, 0, 0)
        data = metadata_dump(function=function)
        _, module = directory(data)[4]
        _, system = directory(data)[7]
        struct.pack_into("<2Q", data, module + 96, 11, 22)
        struct.pack_into("<H", data, system + 30, 17)
        struct.pack_into("<2I", data, system + 48, 13, 14)
        kept = self.dump.build_stack_dump(bytes(data))
        self.dump.validate_dump(kept, MARKER)
        self.assertEqual(function, payload(kept, 13))
        self.assertEqual(thread_payloads(data), thread_payloads(kept))
        self.assertEqual(metadata_strings(data), metadata_strings(kept))
        self.assertEqual((0, 0), struct.unpack_from("<II", payload(kept, 4), 80))
        self.assertEqual(bytes(16), payload(kept, 4)[-16:])
        self.assertEqual(bytes(2), payload(kept, 7)[30:32])
        self.assertEqual(bytes(8), payload(kept, 7)[48:56])

    def test_rewrites_symbol_file_directories_and_zeroes_misc_padding(self):
        data = metadata_dump(module_name=r"D:\runner\example.dll", codeview_name=br"Z:\build\example.pdb",
                             misc_name=r"C:\runner\example.dbg")
        kept = self.dump.build_stack_dump(bytes(data))
        self.dump.validate_dump(kept, MARKER)
        module = payload(kept, 4)
        name, = struct.unpack_from("<I", module, 24)
        self.assertEqual(dump_string("example.dll"), read_string(kept, name))
        cv_size, cv, misc_size, misc = struct.unpack_from("<4I", module, 80)
        self.assertEqual(b"RSDS" + bytes(range(16)) + struct.pack("<I", 3) + b"example.pdb\0",
                         kept[cv:cv + cv_size])
        misc_name = "example.dbg".encode("utf-16-le") + b"\0\0"
        misc_name += bytes(-len(misc_name) % 4)
        self.assertEqual(struct.pack("<IIB3x", 1, 12 + len(misc_name), 1) + misc_name,
                         kept[misc:misc + misc_size])
        self.assertEqual(thread_payloads(data), thread_payloads(kept))
        self.assertEqual(metadata_strings(data)[1:], metadata_strings(kept)[1:])

    def test_drops_and_reports_each_counter_or_unknown_stream(self):
        data = metadata_dump(counter_streams=(15, 21, 22, 65535))
        log = io.StringIO()
        with redirect_stderr(log):
            kept = self.dump.build_stack_dump(bytes(data))
        self.dump.validate_dump(kept, MARKER)
        for kind in (15, 21, 22, 65535):
            self.assertNotIn(kind, directory(kept))
            self.assertIn(f"type {kind}, 7 bytes", log.getvalue())
        self.assertEqual(thread_payloads(data), thread_payloads(kept))
        self.assertEqual(metadata_strings(data), metadata_strings(kept))

    def test_validator_checks_gaps_trailing_bytes_and_directory_at_end(self):
        base = bytearray(dump_bytes())
        original_directory = base[32:68]
        del base[32:68]
        # Relocate the original directory to EOF and keep every other record adjacent.
        struct.pack_into("<I", base, 12, len(base))
        for rva in (88 + 40, 88 + 48, 88 + 52 + 16):
            struct.pack_into("<I", base, rva, struct.unpack_from("<I", base, rva)[0] - 36)
        for entry in (8, 20, 32):
            struct.pack_into("<I", original_directory, entry,
                             struct.unpack_from("<I", original_directory, entry)[0] - 36)
        self.dump.validate_dump(bytes(base + original_directory), MARKER)
        moved = self.dump.build_stack_dump(bytes(base + original_directory))
        self.assertEqual(thread_payloads(base + original_directory), thread_payloads(moved))
        with self.subTest("trailing bytes"):
            self.assert_invalid_as_written(base + original_directory + b"x", "after")
        struct.pack_into("<I", base, 12, len(base) + 8)
        with_gap = base + bytes(8) + original_directory
        with self.subTest("eight-byte gap"):
            self.assert_invalid_as_written(with_gap, "gap")
            self.assertEqual(moved, self.dump.build_stack_dump(bytes(with_gap)))


if __name__ == "__main__":
    unittest.main()
