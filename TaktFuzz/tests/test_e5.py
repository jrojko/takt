"""Offline tests of E5 (mutants of the compiler): the catalog applies to HEAD, the split is fixed and balanced, edits
keep line endings, and the kill decisions of L1 and L4 (no compiler, no simulator)."""
import json
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT))

from taktfuzz import batch as B                 # noqa: E402
from taktfuzz.daemon import run as D            # noqa: E402
from taktfuzz.mutation import catalog as C      # noqa: E402
from taktfuzz.mutation import run as R          # noqa: E402
from taktfuzz.runners.mosaic import Outcome     # noqa: E402
from taktfuzz.store.db import Store             # noqa: E402


class Catalog(unittest.TestCase):
    def test_every_edit_applies_once_to_head(self):
        for m in C.MUTANTS:
            self.assertIn(m.set, ("H", "S"))
            self.assertTrue(m.edits, m.id)
            for rel, old, new in m.edits:
                text = subprocess.run(["git", "show", f"HEAD:TaktCompiler/{rel}"], cwd=ROOT, capture_output=True,
                                      check=True).stdout.decode("utf-8-sig").replace("\r\n", "\n")
                self.assertEqual(text.count(old), 1, f"{m.id} {rel}: {old[:60]}")
                self.assertNotEqual(old, new)

    def test_pending_fixes_are_not_in_head(self):
        for rel, old, new in C.PENDING:
            text = subprocess.run(["git", "show", f"HEAD:TaktCompiler/{rel}"], cwd=ROOT, capture_output=True,
                                  check=True).stdout.decode("utf-8-sig").replace("\r\n", "\n")
            self.assertEqual((text.count(old), text.count(new)), (1, 0), f"{rel}: {old[:60]}: fixed? empty PENDING")

    def test_ids_are_unique(self):
        self.assertEqual(len(C.BY_ID), len(C.MUTANTS))

    def test_manifest_is_fixed_and_balanced(self):
        man = R.load_manifest()["mutants"]
        for m in C.MUTANTS:
            self.assertIn(m.id, man, "a new mutant: run `python -m taktfuzz mutants build` and commit the manifest")
            self.assertEqual(man[m.id]["set"], m.set)
        for s in ("H", "S"):                    # an equivalent mutant is not measured; its replacement is tuning
            parts = [v["part"] for v in man.values() if v["set"] == s and not v.get("equivalent")]
            self.assertEqual(parts.count("validation"), round(len(parts) / 3))

    def test_split_depends_only_on_the_ids(self):
        ids = [f"X-{i}" for i in range(9)]
        self.assertEqual(R.split(ids), R.split(list(reversed(ids))))
        self.assertEqual(sum(v == "validation" for v in R.split(ids).values()), 3)


class Edits(unittest.TestCase):
    def test_line_endings_and_bom_are_kept(self):
        with tempfile.TemporaryDirectory() as t:
            p = Path(t) / "a.cs"
            p.write_bytes(b"\xef\xbb\xbfint a;\r\nint b;\r\nint c;\r\n")
            R.apply_edits(Path(t), [("a.cs", "int a;\nint b;", "int a;")])
            self.assertEqual(p.read_bytes(), b"\xef\xbb\xbfint a;\r\nint c;\r\n")

    def test_text_must_occur_once(self):
        with tempfile.TemporaryDirectory() as t:
            (Path(t) / "a.cs").write_text("x x\n", encoding="utf-8")
            with self.assertRaises(ValueError):
                R.apply_edits(Path(t), [("a.cs", "x", "y")])


class Kills(unittest.TestCase):
    def test_l1_difference(self):
        control = ({"0": ["TK2001"], "1": []}, [], None)
        self.assertIsNone(R.l1_difference(control, ({"0": ["TK2001"]}, [], None)))
        self.assertIn("case 1", R.l1_difference(control, ({"0": ["TK2001"], "1": ["TK2002"]}, [], None)))
        self.assertIn("crashed", R.l1_difference(control, ({}, [], "Unhandled exception")))

    def test_levels(self):
        b = B.generate(3, cases=4, steps=2)
        exp = b.expected()
        data = b.to_json()
        self.assertEqual(R.classify(Outcome("ok", "", "", values=list(exp)), exp, data)[:2], ("ok", None))
        self.assertEqual(R.classify(Outcome("takt_reject", "takt", "TK9001"), exp, data)[1], "L2")
        self.assertEqual(R.classify(Outcome("mosaicl", "mosaicl", "x"), exp, data)[1], "L3")
        self.assertEqual(R.classify(Outcome("not_run", "upload", "x"), exp, data)[1], "L4")
        i = next(k for k, e in enumerate(exp) if isinstance(e, int))
        bad = list(exp)
        bad[i] = exp[i] + 1
        case = b.locate(i)[0]
        self.assertEqual(R.classify(Outcome("ok", "", "", values=bad), exp, data)[:2], ("mismatch", "L4"))
        other = (case + 1) % 4
        meta = data | {"metamorphic": [[case, other, "T-COMMUTE@1", 1]]}
        self.assertEqual(R.classify(Outcome("ok", "", "", values=bad), exp, meta)[1], "meta")
        meta = data | {"metamorphic": [[other, case, "T-COMMUTE@1", 1]]}
        self.assertEqual(R.classify(Outcome("ok", "", "", values=bad), exp, meta)[1], "L4")


class MutantDaemonDecisions(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        t = Path(self.tmp.name)
        self.saved = D.WORK, D.FINDINGS, R.WORK
        D.WORK, D.FINDINGS, R.WORK = t / "work", t / "findings", t / "work"
        self.store = Store(t / "s.db")

    def tearDown(self):
        D.WORK, D.FINDINGS, R.WORK = self.saved
        self.store.db.close()
        self.tmp.cleanup()

    def daemon(self, control):
        d = R.MutantDaemon(2, takt=sys.executable, seed=5, cases=4, steps=2, log=lambda m: None, store=self.store,
                           control=control)
        d.inflight = {}
        return d

    def take(self, d):
        row = d.next_batch()
        self.store.start(row["id"], 0)
        return self.store.batch(row["id"])

    def test_first_failure_kills_and_stops(self):
        d = self.daemon({0: "ok", 1: "ok"})
        row = self.take(d)
        d.handle(row, Outcome("takt_reject", "takt", "TK9001 x"))
        self.assertEqual(d.kill["level"], "L2")
        self.assertTrue(d.stop.is_set())
        self.assertEqual(self.store.q("SELECT * FROM batches WHERE kind='bisect'"), [])
        self.assertFalse(D.FINDINGS.exists())

    def test_a_batch_the_control_failed_does_not_count(self):
        d = self.daemon({0: "takt_reject"})
        d.handle(self.take(d), Outcome("takt_reject", "takt", "TK9001 x"))
        self.assertIsNone(d.kill)

    def test_not_run_is_retried_first(self):
        d = self.daemon({0: "ok"})
        row = self.take(d)
        d.handle(row, Outcome("not_run", "upload", "x"))
        self.assertIsNone(d.kill)
        self.assertEqual(self.store.batch(row["id"])["state"], "queued")

    def test_passing_batch_drops_its_data(self):
        d = self.daemon({0: "ok"})
        row = self.take(d)
        exp = json.loads(row["expected"])
        d.handle(row, Outcome("ok", "", "", values=exp))
        self.assertIsNone(d.kill)
        self.assertIsNone(self.store.batch(row["id"])["data"])
