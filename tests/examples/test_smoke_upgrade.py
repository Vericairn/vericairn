# SPDX-License-Identifier: Apache-2.0
# Copyright (c) 2026 Jason Furr

import hashlib
import importlib.util
import io
from pathlib import Path
import shutil
import tarfile
import tempfile
import unittest
from unittest.mock import patch


ROOT = Path(__file__).resolve().parents[2]
SPEC = importlib.util.spec_from_file_location("examples_smoke", ROOT / "tools/examples/smoke.py")
SMOKE = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(SMOKE)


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
