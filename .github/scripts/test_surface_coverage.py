# SPDX-License-Identifier: Apache-2.0
# Copyright (c) 2026 Jason Furr

import contextlib
import io
import json
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "tools"))
import surface_coverage as coverage


OPERATION = "GET /v1/status"
CAPABILITY = "Estate status"
SOURCE = "GET /v1/health"
SOURCE_CAPABILITY = "Runtime status"
SURFACES = ("cli", "api", "sdk", "mcp", "workbench", "remote", "web")
WORK_ORDERS = ["DESIGN-72", "DESIGN-73"]


class CoverageTests(unittest.TestCase):
    def setUp(self):
        row = dict.fromkeys(SURFACES, "built")
        row.update(web="planned:DESIGN-73", mcp="planned:DESIGN-72", remote="handoff:local")
        self.declaration = {
            "operations": {OPERATION: row.copy(), SOURCE: row.copy()},
            "capabilities": {
                CAPABILITY: {"operations": [OPERATION], "cliCommands": ["status"], "mcpTools": ["estate_status"], "surfaces": row.copy()},
                SOURCE_CAPABILITY: {"operations": [SOURCE], "cliCommands": ["runtime"], "surfaces": row.copy()},
            },
            "handoffs": {"local": {"kind": "security-boundary", "reason": "Inspect on the runtime's own machine."}},
        }
        self.build = {"version": "0.9.7", "commit": "a" * 40,
                      "operations": [OPERATION, SOURCE], "cliCommands": ["status", "runtime"], "mcpTools": ["estate_status"]}

    def report(self):
        return coverage.inventory(self.declaration, WORK_ORDERS, self.build)

    def test_inventory_preserves_all_surfaces_and_provenance(self):
        report = self.report()
        self.assertEqual(report["format"], "vericairn.surface-coverage/1")
        self.assertEqual(report["version"], self.build["version"])
        self.assertEqual(report["commit"], self.build["commit"])
        self.assertEqual(report["surfaces"], SURFACES)
        for row in (report["operations"][OPERATION], report["capabilities"][CAPABILITY]["surfaces"]):
            self.assertEqual(set(row), set(SURFACES))
            self.assertEqual(row["api"], {"status": "built"})
            self.assertEqual(row["remote"], {"status": "handed-off", "handoff": "local"})
            self.assertEqual(row["web"], {"status": "planned", "workOrder": "DESIGN-73"})
        self.assertEqual(report["handoffs"], self.declaration["handoffs"])
        self.assertEqual(report["capabilities"][CAPABILITY]["cliCommands"], ["status"])
        self.assertEqual(report["capabilities"][CAPABILITY]["mcpTools"], ["estate_status"])

    def test_design_72_receives_only_unbuilt_parity_cells(self):
        report = self.report()
        self.assertEqual(report["gapsForDesign72"], [
            {"kind": "operation", "name": SOURCE, "surface": "mcp", "workOrder": "DESIGN-72"},
            {"kind": "operation", "name": OPERATION, "surface": "mcp", "workOrder": "DESIGN-72"},
            {"kind": "capability", "name": CAPABILITY, "surface": "mcp", "workOrder": "DESIGN-72"},
            {"kind": "capability", "name": SOURCE_CAPABILITY, "surface": "mcp", "workOrder": "DESIGN-72"},
        ])

    def test_missing_or_renamed_build_operation_fails(self):
        self.build["operations"] = ["GET /v1/new", SOURCE]
        with self.assertRaisesRegex(ValueError, r"API operation coverage: missing .*GET /v1/new.*unexpected .*GET /v1/status"):
            self.report()

    def test_new_nested_cli_command_without_capability_fails(self):
        self.build["cliCommands"].append("runtime new-locally")
        with self.assertRaisesRegex(ValueError, "Capability coverage for CLI commands: missing .*runtime new-locally"):
            self.report()

    def test_new_mcp_tool_without_capability_fails(self):
        self.build["mcpTools"].append("new_tool")
        with self.assertRaisesRegex(ValueError, "Capability coverage for MCP tools: missing .*new_tool"):
            self.report()

    def test_operation_without_capability_fails(self):
        self.declaration["capabilities"][CAPABILITY]["operations"].clear()
        with self.assertRaisesRegex(ValueError, "Capability operation membership: missing .*GET /v1/status"):
            self.report()

    def test_missing_operation_surface_fails(self):
        del self.declaration["operations"][OPERATION]["remote"]
        with self.assertRaisesRegex(ValueError, "GET /v1/status: missing .*remote"):
            self.report()

    def test_missing_capability_surface_fails_even_without_build_inputs(self):
        del self.declaration["capabilities"][CAPABILITY]["surfaces"]["web"]
        with self.assertRaisesRegex(ValueError, "Estate status: missing .*web"):
            coverage.inventory(self.declaration, WORK_ORDERS)

    def test_invented_surface_fails(self):
        self.declaration["operations"][OPERATION]["desktop"] = "built"
        with self.assertRaisesRegex(ValueError, "GET /v1/status: .*unexpected .*desktop"):
            self.report()

    def test_unknown_work_order_fails_on_operations_and_capabilities(self):
        for row in (self.declaration["operations"][OPERATION], self.declaration["capabilities"][CAPABILITY]["surfaces"]):
            with self.subTest(row=row), patch.dict(row, mcp="planned:DESIGN-99999"):
                with self.assertRaisesRegex(ValueError, "mcp: invalid assessment or unknown reference 'planned:DESIGN-99999'"):
                    self.report()

    def test_handoff_needs_a_named_reason(self):
        self.declaration["operations"][OPERATION]["remote"] = "handoff:unknown"
        with self.assertRaisesRegex(ValueError, "remote: invalid assessment or unknown reference 'handoff:unknown'"):
            self.report()

    def test_handoff_kind_and_explanation_are_required(self):
        handoff = self.declaration["handoffs"]["local"]
        for changed in ({"kind": "small-screen"}, {"reason": " "}):
            with self.subTest(changed=changed), patch.dict(handoff, changed):
                with self.assertRaisesRegex(ValueError, "Handoff local: expected a named security boundary or material and a reason"):
                    self.report()

    def test_local_capability_can_have_no_api_operation(self):
        self.declaration["capabilities"]["Local update check"] = {
            "operations": [],
            "cliCommands": ["updates"],
            "surfaces": self.declaration["capabilities"][CAPABILITY]["surfaces"],
        }
        self.build["cliCommands"].append("updates")
        self.assertEqual(self.report()["capabilities"]["Local update check"]["operations"], [])

    def test_verifies_work_order_keys_against_work_order_records(self):
        with tempfile.TemporaryDirectory() as temporary:
            estate = Path(temporary)
            records = estate / "records" / "work-order" / "2026-11"
            records.mkdir(parents=True)
            (records / "example.json").write_text(
                json.dumps({"type": "work-order", "body": {"key": "DESIGN-72"}}), encoding="utf-8")
            (records / "other-type.json").write_text(
                json.dumps({"type": "decision", "body": {"key": "DESIGN-73"}}), encoding="utf-8")
            coverage.verify_work_orders(estate, ["DESIGN-72"])
            with self.assertRaisesRegex(ValueError, "Work orders missing from the estate: .*DESIGN-73"):
                coverage.verify_work_orders(estate, WORK_ORDERS)

    def test_duplicate_json_property_is_rejected(self):
        with tempfile.TemporaryDirectory() as temporary:
            path = Path(temporary) / "input.json"
            path.write_text('{"cli":"built","cli":"planned:DESIGN-72"}', encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "Duplicate JSON property: cli"):
                coverage.read_json(path)

    def test_cli_writes_inventory_only_after_gating(self):
        with tempfile.TemporaryDirectory() as temporary:
            folder = Path(temporary)
            inputs = folder / "inputs.json"
            output = folder / "inventory.json"
            for file, value in (("surface-coverage.json", self.declaration), ("surface-coverage-work-orders.json", WORK_ORDERS)):
                (folder / file).write_text(json.dumps(value), encoding="utf-8")
            argv = ["surface_coverage.py", "--inputs", str(inputs), "--output", str(output)]
            with patch.object(coverage, "HERE", folder), patch.object(sys, "argv", argv):
                inputs.write_text("null", encoding="utf-8")
                with contextlib.redirect_stderr(io.StringIO()) as error:
                    self.assertEqual(coverage.main(), 1)
                self.assertIn("Build inputs: expected an object", error.getvalue())
                self.assertFalse(output.exists())

                inputs.write_text(json.dumps(self.build), encoding="utf-8")
                with contextlib.redirect_stdout(io.StringIO()) as summary:
                    self.assertEqual(coverage.main(), 0)
                self.assertIn("2 operations, 2 capabilities, 4 planned cells", summary.getvalue())
                self.assertEqual(json.loads(output.read_text(encoding="utf-8"))["commit"], self.build["commit"])


if __name__ == "__main__":
    unittest.main()
