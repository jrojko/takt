"""The register of language constructs (coverage/constructs.py) against the catalog and the generator.

Run from TaktFuzz/:  python -m unittest discover -s tests
"""
import re
import sys
import unittest
from fnmatch import fnmatchcase
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))

from taktfuzz.batch import generate                                     # noqa: E402
from taktfuzz.coverage import constructs as C                           # noqa: E402
from taktfuzz.coverage.core import Coverage                             # noqa: E402
from taktfuzz.interpreter.scalars import run_case                       # noqa: E402
from taktfuzz.rules.scalars import check_case                           # noqa: E402

CATALOG = ROOT.parent / "TaktCompiler" / "docs" / "language-constructs" / "README.md"
ROW = re.compile(r"^\| \[([A-Z]\d\d)\]\([^)]*\) \|.*\| (Implemented|Partial|Verified|Deferred|Rejected|Proposal) \|")


def catalog():
    """{id: status} of the summary table of the catalog."""
    out = {}
    for line in CATALOG.read_text(encoding="utf-8").splitlines():
        m = ROW.match(line)
        if m:
            out[m[1]] = m[2]
    return out


class Register(unittest.TestCase):
    def test_every_item_of_the_catalog_is_registered(self):
        rows = catalog()
        links = set(re.findall(r"(?m)^\| \[([A-Z]\d\d)\]", CATALOG.read_text(encoding="utf-8")))
        self.assertEqual(links, set(rows), "a row of the catalog whose status the test does not know")
        self.assertGreater(len(rows), 200)
        self.assertEqual(set(rows) - set(C.ITEMS), set(), "in the catalog, not in the register")
        self.assertEqual(set(C.ITEMS) - set(rows), set(), "in the register, not in the catalog")

    def test_deferred_items_are_out_of_scope(self):
        for cid, status in catalog().items():
            if status in ("Deferred", "Rejected", "Proposal"):
                self.assertEqual(C.ITEMS[cid].scope, C.OUT, cid)

    def test_items_are_consistent(self):
        for cid, i in C.ITEMS.items():
            self.assertIn(i.scope, (C.RUNTIME, C.STATIC, C.OUT))
            if i.scope == C.OUT:
                self.assertTrue(i.note, f"{cid}: out of scope without a reason")
            else:
                self.assertTrue(i.features or i.block, f"{cid}: neither features nor a block")
                self.assertTrue(i.block is None or i.block in C.BLOCKS, cid)
            if C.state(i) == C.PARTIAL:
                self.assertTrue(i.note, f"{cid}: covered in part, but the note does not say what is missing")

    def test_counts(self):
        counts = {"If:then": 3, "If:else": 1, "Binary:*:int": 5, "Binary:+:int": 2}
        self.assertEqual(C.observed(C.ITEMS["S02"], counts), 1)
        self.assertEqual(C.matching("Binary:[*]:*", counts), 5)         # the operator *, not a wildcard
        self.assertIn("V06", C.summary(counts)[1])


class Generated(unittest.TestCase):
    def test_every_feature_pattern_is_observed(self):
        """What the register calls covered, the generator writes and a compared snapshot depends on it. The probes and the
        dressing of the constructs decided during compilation have their own guard (test_f16.Register)."""
        patterns = {p for i in C.ITEMS.values() for p in i.features if not p.startswith(("Static:", "Dress:"))}
        for seed in range(150):                                 # it ends with the last one found, usually before 60
            cov = Coverage()
            for case in generate(9000 + seed, cases=20).cases:
                run_case(case, check_case(case), cov)
            patterns = {p for p in patterns if not any(fnmatchcase(f, p) for f in cov.observable)}
            if not patterns:
                break
        self.assertEqual(patterns, set())


if __name__ == "__main__":
    unittest.main()
