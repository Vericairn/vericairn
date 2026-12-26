# SPDX-License-Identifier: Apache-2.0
# Copyright (c) 2026 Jason Furr

import hashlib
import json
import subprocess
import sys
import tempfile
import tomllib
import unittest
from pathlib import Path

SCRIPT = Path(__file__).with_name("derive-scan-rules.py")
SHIPPED = Path(__file__).parents[2] / "src/Vericairn.Adapters.Git/gitleaks.toml"
# FIX-277: how gitleaks writes its allowance for three words, and how Vericairn does.
WIDE = "(?i)^true|false|null$"
WORDS = "(?i)^(?:true|false|null)$"
# The expressions that hold for a whole value in Vericairn's form, by their place in their list.
WHOLE = {"curl-auth-user": (2, 4), "vault-service-token": (0,)}


def expressions(values):
    return "[" + ", ".join(f"'''{value}'''" for value in values) + "]"


def defaults(shipped, words=WIDE):
    """The parts of gitleaks' default rules that the script reads, made from the shipped file: five rules with allowances of their own."""
    own = {}
    for allowance in shipped["allowlists"]:
        own.setdefault("".join(allowance.get("targetRules", [])), []).append(allowance)
    for rule, places in WHOLE.items():
        own[rule] = [{**own[rule][0], "regexes": [value.removeprefix("^").removesuffix("$") if place in places else value
                                                  for place, value in enumerate(own[rule][0]["regexes"])]}]
    generic, (curl,), kubernetes, (nuget,), (vault,) = (own[rule] for rule in (
        "generic-api-key", "curl-auth-user", "kubernetes-secret-yaml", "nuget-config-password", "vault-service-token"))
    first = [words if value == WORDS else value for value in shipped["allowlists"][0]["regexes"]]
    lists = {
        "generic-api-key": [*generic, {"paths": ["go"]}],
        "curl-auth-user": [{"regexes": ["[^:]+:(?:change)", *curl["regexes"]]}],
        "kubernetes-secret-yaml": kubernetes,
        "nuget-config-password": [{"regexes": ["33f", "^hal", *nuget["regexes"]]}],
        "vault-service-token": [vault],
    }
    text = f'title = "defaults"\n\n[allowlist]\nregexes = {expressions(first)}\npaths = {expressions(["lock"])}\n'
    for rule, allowances in lists.items():
        text += f"\n[[rules]]\nid = \"{rule}\"\nregex = '''fixture'''\n"
        for allowance in allowances:
            text += "[[rules.allowlists]]\n"
            for name in ("regexes", "paths"):
                if name in allowance:
                    text += f"{name} = {expressions(allowance[name])}\n"
            if "regexTarget" in allowance:
                text += f'regexTarget = "{allowance["regexTarget"]}"\n'
            if "stopwords" in allowance:
                text += f"stopwords = {json.dumps(allowance['stopwords'])}\n"
    return text


class DeriveScanRulesTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.source = Path(folder.name, "defaults.toml")
        self.target = Path(folder.name, "derived.toml")
        self.shipped = tomllib.loads(SHIPPED.read_text(encoding="utf-8"))

    def derive(self, text):
        self.source.write_text(text, encoding="utf-8", newline="\n")
        return subprocess.run([sys.executable, "-I", str(SCRIPT), str(self.source), "0.0.0", "0" * 40, str(self.target)],
                              capture_output=True, text=True, check=False)

    def test_the_next_derivation_keeps_the_shipped_allowances(self):
        text = defaults(self.shipped)
        result = self.derive(text)
        self.assertEqual(0, result.returncode, result.stderr)
        derived = self.target.read_text(encoding="utf-8")
        self.assertEqual(self.shipped["allowlists"], tomllib.loads(derived)["allowlists"])
        self.assertIn(hashlib.sha256(text.encode()).hexdigest(), derived)
        self.assertNotIn(WIDE, derived)

    def test_a_changed_default_for_the_three_words_stops_the_derivation(self):
        self.assertNotEqual(0, self.derive(defaults(self.shipped, "(?i)true|false")).returncode)
        self.assertFalse(self.target.exists())


if __name__ == "__main__":
    unittest.main()
