# SPDX-License-Identifier: Apache-2.0
# Copyright (c) 2026 Jason Furr

import hashlib
import importlib.util
import io
from pathlib import Path
import shutil
import subprocess
import tarfile
import tempfile
import unittest
from unittest.mock import patch


ROOT = Path(__file__).resolve().parents[2]
SPEC = importlib.util.spec_from_file_location("examples_smoke", ROOT / "tools/examples/smoke.py")
SMOKE = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(SMOKE)


class ProcessJourneyTests(unittest.TestCase):
    def test_smoke_reports_when_packaging_left_only_the_reporting_margin(self):
        report = {}
        with patch.object(SMOKE, "offline_inputs") as offline:
            with self.assertRaisesRegex(SMOKE.SmokeFailure, "no time left to start the archive smoke"):
                SMOKE.smoke(Path("dist"), "0.9.5", "osx-arm64", "a" * 40, report, step_seconds=SMOKE.REPORT_MARGIN_SECONDS)
            offline.assert_not_called()
        self.assertEqual("osx-arm64", report["platform"])

    def test_budget_scales_with_the_steps_in_each_process_variant(self):
        entry = {"legs": ["tier2"], "journey": "test.json", "variants": ["agents", "people"]}
        journey = {"steps": [
            {},
            {"driver": "in-process"},
            {"variant": "agents"},
            {"variant": "people"},
            {"driver": "process", "variant": "agents", "endsVariant": True},
            {},
        ]}
        with patch.object(SMOKE, "read_json", return_value=journey):
            agents = SMOKE.journey_seconds([dict(entry, variants=["agents"])])
            both = SMOKE.journey_seconds([entry, {"legs": ["tier1"]}])
        self.assertEqual(SMOKE.PROCESS_START_SECONDS + 3 * SMOKE.PROCESS_STEP_SECONDS, agents)
        self.assertEqual(agents + 3 * SMOKE.PROCESS_STEP_SECONDS, both)

    def test_the_scaled_budget_fits_within_the_remaining_step_time(self):
        with tempfile.TemporaryDirectory(prefix="vericairn-journey-budget-") as directory:
            scratch = Path(directory)
            SMOKE.write_json(scratch / "journeys.json", [{"result": "passed"}])
            finished = subprocess.CompletedProcess([], 0, stdout="", stderr="")
            with (patch.object(SMOKE, "execute", return_value=finished) as execute,
                  patch.object(SMOKE.time, "monotonic", return_value=130.0)):
                for planned, expected in ((60, 60), (600, 140)):
                    with self.subTest(planned=planned):
                        SMOKE.journey_leg(scratch / "candidate", scratch, {}, [{"legs": ["tier2"]}], {}, 100.0,
                                          step_seconds=180, planned_seconds=planned)
                        self.assertEqual(expected, execute.call_args.kwargs["timeout"])

    def test_timeout_reports_the_last_started_step(self):
        with tempfile.TemporaryDirectory(prefix="vericairn-journey-budget-") as directory:
            scratch = Path(directory)
            progress = {"example": "E1", "variant": "people", "attempt": 2, "step": "activate-release"}
            SMOKE.write_json(scratch / "journeys.json.progress", progress)
            report = {}
            expired = subprocess.TimeoutExpired(["dotnet"], 170)
            with (patch.object(SMOKE, "execute", side_effect=expired),
                  patch.object(SMOKE.time, "monotonic", return_value=100.0)):
                with self.assertRaisesRegex(SMOKE.SmokeFailure, "E1 people attempt 2 at step 'activate-release'"):
                    SMOKE.journey_leg(scratch / "candidate", scratch, {}, [{"legs": ["tier2"]}], report, 100.0)
            self.assertEqual(progress, report["journeyProgress"])


class PredecessorReleaseTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory(prefix="vericairn-upgrade-inputs-")
        self.addCleanup(directory.cleanup)
        self.scratch = Path(directory.name)
        self.version = "0.9.4"
        self.rid = "osx-arm64"
        self.commit = "a" * 40
        self.archive = SMOKE.archive_name(self.version, self.rid)
        self.published = self.scratch / "published"
        self.previous_pin = {
            "version": self.version, "commit": self.commit,
            "archiveDigests": {self.rid: "sha256:" + self.release(self.published, b"published fixture")},
        }
        self.selected = [{"legs": ["tier2"], "previousReleases": [self.previous_pin]}]
        self.candidate_inputs = self.scratch / "candidate-inputs"

    def release(self, dist, contents):
        dist.mkdir()
        archive = dist / self.archive
        with tarfile.open(archive, "w:gz") as package:
            member = tarfile.TarInfo("bin/vericairn")
            member.size = len(contents)
            package.addfile(member, io.BytesIO(contents))
        digest = hashlib.sha256(archive.read_bytes()).hexdigest()
        (dist / "SHA256SUMS").write_text(f"{digest}  {self.archive}\n", encoding="utf-8")
        return digest

    def test_mutually_consistent_replacement_assets_are_refused(self):
        replacement = self.scratch / "replacement"
        self.release(replacement, b"replacement fixture")
        for source in ("download", "offline"):
            with self.subTest(source=source):
                scratch = self.scratch / source
                scratch.mkdir()
                environment = {}

                def download(version, name, destination, limit):
                    self.assertEqual(self.version, version)
                    shutil.copyfile(replacement / name, destination)

                with patch.object(SMOKE, "download_release_asset", side_effect=download):
                    with self.assertRaisesRegex(SMOKE.SmokeFailure, "differs from the pinned release digest"):
                        SMOKE.journey_upgrade_inputs(
                            scratch, environment, self.selected, "0.9.5", self.rid, self.candidate_inputs,
                            replacement if source == "offline" else None,
                        )

                self.assertEqual({}, environment)
                self.assertFalse((scratch / "previous").exists())
                self.assertFalse((scratch / "previous-inputs/tag.json").exists())
                self.assertFalse((scratch / "previous-inputs/release.json").exists())

    def test_recorded_archive_can_be_staged(self):
        environment = {}
        SMOKE.journey_upgrade_inputs(
            self.scratch, environment, self.selected, "0.9.5", self.rid, self.candidate_inputs, self.published,
        )

        previous_cli = Path(environment["VERICAIRN_EXAMPLES_PREVIOUS_BINARY"])
        previous_inputs = Path(environment["VERICAIRN_EXAMPLES_PREVIOUS_INPUTS"])
        self.assertEqual(b"published fixture", previous_cli.read_bytes())
        self.assertEqual(self.commit, SMOKE.read_json(previous_inputs / "tag.json")["object"]["sha"])
        self.assertEqual(self.commit, SMOKE.read_json(previous_inputs / "release.json")["target_commitish"])


if __name__ == "__main__":
    unittest.main()
