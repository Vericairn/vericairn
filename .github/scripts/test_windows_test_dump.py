# SPDX-License-Identifier: Apache-2.0
# Copyright (c) 2026 Jason Furr

import importlib.util
from pathlib import Path
import struct
import tempfile
import unittest
from unittest.mock import patch


SOURCE = Path(__file__).resolve().parents[1] / "workflows" / "windows_test_dump.py"
FLAGS = 0x00004488  # Filter stack memory and module paths, omit optional data and the runtime helper's memory.
MARKER = "inert-check-marker"
JOB = r"Local\Vericairn-CI-inert-job-name"


def dump_bytes(*, flags=FLAGS, extra_stream=None, memory_address=0x1000, memory_offset=0, stack=b"stack bytes", helper=()):
    """One x64 thread and two memory descriptors pointing at the same stack bytes, then the ranges a runtime helper adds."""
    stream_count = 2 + (extra_stream is not None)
    thread_offset = 32 + 12 * stream_count
    memory_offset_in_file = thread_offset + 52
    memory_size = 20 + 16 * len(helper)
    context_offset = memory_offset_in_file + memory_size
    context = b"register context"
    stack_offset = context_offset + len(context)
    header = struct.pack("<4s5IQ", b"MDMP", 0xA793, stream_count, 32, 0, 0, flags)
    directory = struct.pack("<6I", 3, 52, thread_offset, 5, memory_size, memory_offset_in_file)
    if extra_stream is not None:
        directory += struct.pack("<3I", extra_stream, 4, stack_offset + len(stack))
    thread = struct.pack("<5I2Q4I", 1, 42, 0, 0, 0, 0x9000, 0x1000, len(stack), stack_offset,
                         len(context), context_offset)
    memory = struct.pack("<IQ2I", 1 + len(helper), memory_address, len(stack), stack_offset + memory_offset)
    tail = stack + (bytes(4) if extra_stream is not None else b"")
    for index, contents in enumerate(helper):
        memory += struct.pack("<Q2I", 0x7000_0000 + 16 * index, len(contents), stack_offset + len(tail))
        tail += contents
    return header + directory + thread + memory + context + tail


class WindowsTestDumpTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        spec = importlib.util.spec_from_file_location("windows_test_dump", SOURCE)
        cls.dump = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(cls.dump)

    def test_filtered_thread_stack_is_accepted(self):
        self.dump.validate_dump(dump_bytes(), MARKER)

    def test_the_function_table_of_compiled_code_is_accepted(self):
        self.dump.validate_dump(dump_bytes(extra_stream=13), MARKER)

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

    def test_keeps_the_stacks_and_clears_what_the_runtime_helper_added(self):
        added = (b"heap", b"more of the heap", MARKER.encode())
        for stream in (None, 13):
            with self.subTest(stream=stream):
                data = dump_bytes(helper=added, extra_stream=stream)
                with self.assertRaisesRegex(ValueError, "outside thread stacks"):
                    self.dump.validate_dump(data, MARKER)
                kept = self.dump.keep_stack_memory(data)
                self.dump.validate_dump(kept, MARKER)
                self.assertEqual(len(data), len(kept))
                self.assertIn(b"stack bytes", kept)
                self.assertIn(b"register context", kept)
                for contents in added:
                    self.assertNotIn(contents, kept)
                self.assertNotIn(struct.pack("<Q", 0x7000_0000), kept)

    def test_a_dump_of_stacks_alone_is_unchanged(self):
        data = dump_bytes(extra_stream=13)
        self.assertEqual(data, self.dump.keep_stack_memory(data))

    def test_a_range_beside_a_stack_is_dropped_without_touching_the_stack(self):
        # The range starts inside the stack and runs past its end, in memory and in the file.
        data = bytearray(dump_bytes(helper=(b"next",)))
        descriptor = data.index(struct.pack("<QI", 0x7000_0000, 4))
        stack_offset = bytes(data).index(b"stack bytes")
        struct.pack_into("<Q2I", data, descriptor, 0x1006, 9, stack_offset + 6)
        kept = self.dump.keep_stack_memory(bytes(data))
        self.dump.validate_dump(kept, MARKER)
        self.assertIn(b"stack bytes", kept)
        self.assertNotIn(b"next", kept)

    def test_what_it_does_not_recognize_stays_for_the_validator_to_refuse(self):
        for reason, data in (
                ("environment marker", dump_bytes(stack=MARKER.encode(), helper=(b"heap",))),
                ("unexpected or duplicate stream", dump_bytes(extra_stream=9, helper=(b"heap",))),
                ("unexpected or duplicate stream", dump_bytes(extra_stream=5, helper=(b"heap",))),
                ("not allowed", dump_bytes(flags=FLAGS | 0x2, helper=(b"heap",)))):
            with self.subTest(reason=reason), self.assertRaisesRegex(ValueError, reason):
                self.dump.validate_dump(self.dump.keep_stack_memory(data), MARKER)

    def test_refuses_a_dropped_range_outside_the_file(self):
        with self.assertRaisesRegex(ValueError, "bounds"):
            self.dump.keep_stack_memory(dump_bytes(helper=(b"heap",))[:-1])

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
                        self.assertEqual(data, destination.read_bytes())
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
            self.assertEqual(self.dump.keep_stack_memory(data), destination.read_bytes())
            self.assertNotIn(b"heap", destination.read_bytes())
            self.assertEqual([destination], list(destination.parent.iterdir()))


if __name__ == "__main__":
    unittest.main()
