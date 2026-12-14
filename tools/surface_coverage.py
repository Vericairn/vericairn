# SPDX-License-Identifier: Apache-2.0
# Copyright (c) 2026 Jason Furr

"""Check surface coverage declarations and generate the release inventory."""

import argparse
import json
from pathlib import Path
import re
import sys


SURFACES = ("cli", "api", "sdk", "mcp", "workbench", "remote", "web")
PARITY_SURFACES = ("cli", "mcp", "workbench", "remote")
HANDOFF_KINDS = ("security-boundary", "material")
CAPABILITY_SOURCES = {"cliCommands": "CLI commands", "mcpTools": "MCP tools"}
WORK_ORDER_KEY = re.compile(r"[A-Z][A-Z0-9]*-[0-9]+")
PUBLISHED_WORK_ORDER = re.compile(rf"^- \*\*({WORK_ORDER_KEY.pattern})\*\* \([^)\r\n]+\): [^\r\n]+ \(work order [^\s)]+\)",
                                  re.MULTILINE)
HERE = Path(__file__).resolve().parent


def unique_object(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise ValueError(f"Duplicate JSON property: {key}")
        result[key] = value
    return result


def read_json(path):
    try:
        return json.loads(path.read_text(encoding="utf-8"), object_pairs_hook=unique_object)
    except (OSError, ValueError) as error:
        raise ValueError(f"{path.name}: {error}") from error


def check_keys(value, label, required, optional=()):
    if not isinstance(value, dict):
        raise ValueError(f"{label}: expected an object")
    missing = sorted(set(required) - value.keys())
    extra = sorted(value.keys() - set(required) - set(optional))
    if missing or extra:
        raise ValueError(f"{label}: missing {missing}, unexpected {extra}")


def names(value, label):
    if not isinstance(value, list) or any(not isinstance(item, str) or not item.strip() for item in value):
        raise ValueError(f"{label}: expected a list of nonempty names")
    if len(value) != len(set(value)):
        raise ValueError(f"{label}: duplicate name")
    return sorted(value)


def match(actual, expected, label):
    missing = sorted(set(expected) - set(actual))
    stale = sorted(set(actual) - set(expected))
    if missing or stale:
        raise ValueError(f"{label}: missing {missing}, unexpected {stale}")


def assess(row, label, handoffs, work_orders, *, partial=False):
    check_keys(row, label, () if partial else SURFACES, SURFACES if partial else ())
    result = {}
    for surface in SURFACES:
        if surface not in row:
            continue
        entry = row[surface]
        if entry == "built":
            result[surface] = {"status": "built"}
            continue
        status, _, reference = entry.partition(":") if isinstance(entry, str) else ("", "", "")
        if status == "planned" and reference in work_orders:
            result[surface] = {"status": "planned", "workOrder": reference}
        elif status == "handoff" and reference in handoffs:
            result[surface] = {"status": "handed-off", "handoff": reference}
        else:
            raise ValueError(f"{label} / {surface}: invalid assessment or unknown reference {entry!r}")
    return result


def verify_published_work_orders(releases, work_orders):
    index = read_json(releases / "frozen-sha256.json")
    check_keys(index, "Frozen documentation index", ("format", "sets"))
    frozen = index["sets"]
    if index["format"] != "vericairn.frozen-docs/1" or not isinstance(frozen, dict):
        raise ValueError("Frozen documentation index: expected frozen release sets")
    keys = set()
    for version, files in sorted(frozen.items()):
        if isinstance(files, dict) and "release-notes.md" in files and re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+", version):
            notes = releases / version / "release-notes.md"
            keys.update(PUBLISHED_WORK_ORDER.findall(notes.read_text(encoding="utf-8")))
    missing = sorted(set(work_orders) - keys)
    if missing:
        raise ValueError(f"Work orders missing from frozen release notes: {missing}")


def verify_work_orders(estate, work_orders):
    records = estate / "records" / "work-order"
    if not records.is_dir():
        raise ValueError("The estate checkout has no records/work-order directory")
    keys = set()
    for path in sorted(records.rglob("*.json")):
        record = read_json(path)
        if isinstance(record, dict) and record.get("type") == "work-order" and isinstance(record.get("body"), dict):
            key = record["body"].get("key")
            if isinstance(key, str):
                keys.add(key)
    missing = sorted(set(work_orders) - keys)
    if missing:
        raise ValueError(f"Work orders missing from the estate: {missing}")


def operation_alternatives(value, label, members, operations):
    check_keys(value, label, (), SURFACES)
    alternatives = {}
    for surface, replacements in value.items():
        location = f"{label} / {surface}"
        check_keys(replacements, location, (), members)
        alternatives[surface] = {}
        for member, replacement in replacements.items():
            replacement = names(replacement, f"{location} alternatives for {member}")
            if not replacement or member in replacement:
                raise ValueError(f"{location}: {member} needs distinct alternative operations")
            unknown = sorted(set(replacement) - operations.keys())
            if unknown:
                raise ValueError(f"{location}: unknown operation in alternatives for {member}: {unknown}")
            alternatives[surface][member] = replacement
    return alternatives


def assessment_text(entry):
    if entry["status"] == "planned":
        return f"planned:{entry['workOrder']}"
    if entry["status"] == "handed-off":
        return f"handoff:{entry['handoff']}"
    return "built"


def check_capability_surfaces(name, capability, operations):
    for surface, assessment in capability["surfaces"].items():
        alternatives = capability.get("operationAlternatives", {}).get(surface, {})
        evidence = []
        for member in capability["operations"]:
            direct = operations[member][surface]
            if direct["status"] == "planned" and member in alternatives:
                evidence.extend(operations[op][surface] for op in alternatives[member])
            else:
                evidence.append(direct)
        evidence.extend(stage[surface] for stage in capability.get("additionalStages", {}).values() if surface in stage)
        if ((surface == "cli" and capability["cliCommands"]) or (surface == "mcp" and capability["mcpTools"])):
            evidence.append({"status": "built"})
        if not evidence:
            continue

        # A missing stage is a parity gap even if other stages are built or deliberately handed off.
        for status in ("planned", "handed-off", "built"):
            expected = [entry for entry in evidence if entry["status"] == status]
            if expected:
                break
        if assessment not in expected:
            choices = ", ".join(sorted({assessment_text(entry) for entry in expected}))
            raise ValueError(f"{name} / {surface}: expected {choices} from its operations and members, "
                             f"found {assessment_text(assessment)}")


def inventory(declaration, work_orders, build=None):
    work_orders = names(work_orders, "Work-order index")
    if any(WORK_ORDER_KEY.fullmatch(key) is None for key in work_orders):
        raise ValueError("Work-order index: invalid key")
    check_keys(declaration, "Coverage declaration", ("operations", "capabilities", "handoffs"))
    for label, entries in declaration.items():
        if not isinstance(entries, dict) or any(not name.strip() for name in entries):
            raise ValueError(f"{label}: expected named entries")
    handoffs = declaration["handoffs"]
    for key, handoff in handoffs.items():
        check_keys(handoff, f"Handoff {key}", ("kind", "reason"))
        if (handoff["kind"] not in HANDOFF_KINDS
                or not isinstance(handoff["reason"], str) or not handoff["reason"].strip()):
            raise ValueError(f"Handoff {key}: expected a named security boundary or material and a reason")

    operations = {
        operation: assess(row, operation, handoffs, work_orders)
        for operation, row in declaration["operations"].items()
    }
    capabilities = {}
    for name, capability in declaration["capabilities"].items():
        check_keys(capability, name, ("operations", "surfaces"), (*CAPABILITY_SOURCES, "additionalStages", "operationAlternatives"))
        entry = {
            "operations": names(capability["operations"], f"{name} operations"),
            "surfaces": assess(capability["surfaces"], name, handoffs, work_orders),
        }
        for field, label in CAPABILITY_SOURCES.items():
            entry[field] = names(capability.get(field, []), f"{name} {label}")
        if "operationAlternatives" in capability:
            entry["operationAlternatives"] = operation_alternatives(
                capability["operationAlternatives"], name, entry["operations"], operations)
        if "additionalStages" in capability:
            stages = capability["additionalStages"]
            if not isinstance(stages, dict) or any(not stage.strip() or not row for stage, row in stages.items()):
                raise ValueError(f"{name}: expected named additional stages with surface assessments")
            entry["additionalStages"] = {
                stage: assess(row, f"{name} / {stage}", handoffs, work_orders, partial=True)
                for stage, row in stages.items()
            }
        capabilities[name] = entry

    if not operations or not capabilities:
        raise ValueError("Coverage declaration: expected API operations and capabilities")
    match({op for capability in capabilities.values() for op in capability["operations"]}, operations,
          "Capability operation membership")
    for name, capability in capabilities.items():
        check_capability_surfaces(name, capability, operations)
    membership = {
        field: names([item for capability in capabilities.values() for item in capability[field]],
                     f"Capability membership for {label}")
        for field, label in CAPABILITY_SOURCES.items()
    }

    used_work_orders = set()
    used_handoffs = set()
    gaps = []
    capability_rows = {name: capability["surfaces"] for name, capability in capabilities.items()}
    stage_rows = {(name, stage): row for name, capability in capabilities.items()
                  for stage, row in capability.get("additionalStages", {}).items()}
    for kind, rows in (("operation", operations), ("capability", capability_rows), ("stage", stage_rows)):
        for name in sorted(rows):
            for surface, entry in rows[name].items():
                if entry["status"] == "planned":
                    used_work_orders.add(entry["workOrder"])
                    if kind != "stage" and surface in PARITY_SURFACES:
                        gaps.append({"kind": kind, "name": name, "surface": surface, "workOrder": entry["workOrder"]})
                if entry["status"] == "handed-off":
                    used_handoffs.add(entry["handoff"])
    match(work_orders, used_work_orders, "Work-order index")
    match(handoffs, used_handoffs, "Handoff definitions")

    if build is None:
        return None
    check_keys(build, "Build inputs", ("version", "commit", "operations", *CAPABILITY_SOURCES))
    for field in ("version", "commit"):
        if not isinstance(build[field], str) or not build[field].strip():
            raise ValueError(f"Build inputs: missing {field}")
    match(operations, names(build["operations"], "Build API operations"), "API operation coverage")
    for field, label in CAPABILITY_SOURCES.items():
        match(membership[field], names(build[field], f"Build {label}"), f"Capability coverage for {label}")
    return {
        "format": "vericairn.surface-coverage/1",
        "version": build["version"],
        "commit": build["commit"],
        "surfaces": SURFACES,
        "operations": operations,
        "capabilities": capabilities,
        "handoffs": handoffs,
        "gapsForDesign72": gaps,
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group(required=True)
    mode.add_argument("--inputs", type=Path, help="JSON from the build's DocsTool surface-coverage-inputs command")
    mode.add_argument("--declarations-only", action="store_true", help="Check declaration consistency without a build")
    parser.add_argument("--output", type=Path, help="Write the complete inventory after validation")
    parser.add_argument("--estate", type=Path, help="Also verify index keys against an estate checkout")
    args = parser.parse_args()
    if args.output and args.declarations_only:
        parser.error("--output requires --inputs")
    try:
        declaration = read_json(HERE / "surface-coverage.json")
        work_orders = read_json(HERE / "surface-coverage-work-orders.json")
        build = read_json(args.inputs) if args.inputs else None
        if args.inputs and not isinstance(build, dict):
            raise ValueError("Build inputs: expected an object")
        report = inventory(declaration, work_orders, build)
        verify_published_work_orders(HERE.parent / "docs" / "releases", work_orders)
        if args.estate:
            verify_work_orders(args.estate, work_orders)
        if args.output:
            args.output.write_bytes((json.dumps(report, indent=2, sort_keys=True) + "\n").encode("utf-8"))
    except (OSError, ValueError) as error:
        print(f"Surface coverage: {error}", file=sys.stderr)
        return 1
    if report:
        print(f"Surface coverage: {len(report['operations'])} operations, {len(report['capabilities'])} capabilities, "
              f"{len(report['gapsForDesign72'])} planned cells for DESIGN-72.")
    else:
        print("Surface coverage declarations checked.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
