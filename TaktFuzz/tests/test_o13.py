"""Offline tests of the O13 optimization report in TaktFuzz: option parsing, project file, report reading, coverage of
rules per run (programs that used a rule, applications, rules with zero)."""
import json
import sys
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT))

from taktfuzz.daemon import run as D        # noqa: E402
from taktfuzz.daemon import tools           # noqa: E402
from taktfuzz.runners import mosaic as M    # noqa: E402
from taktfuzz.store.db import Store          # noqa: E402


class Options(unittest.TestCase):
    def test_parse(self):
        self.assertEqual(M.parse_optimizations(None), [])
        self.assertEqual(M.parse_optimizations("none"), [])
        self.assertEqual(M.parse_optimizations("all"), list(M.OPTIMIZATIONS))
        self.assertEqual(M.parse_optimizations("o12, O02"), ["O02", "O12"])
        with self.assertRaises(ValueError):
            M.parse_optimizations("O02,O13")

    def test_project_and_report(self):
        with tempfile.TemporaryDirectory() as tmp:
            out = Path(tmp)
            proj = json.loads(M.write_project(out / "batch.takt", out, "batch", ["O02", "O12"]).read_text("utf-8"))
            self.assertEqual(proj["sources"], ["batch.takt"])
            self.assertEqual(proj["optimizations"], ["O02", "O12"])
            self.assertIsNone(M.read_report(out))
            (out / M.REPORT).write_text(json.dumps({"schemaVersion": 1, "rules": [
                {"pass": "O02", "rule": "propagated-reads", "description": "", "count": 3},
                {"pass": "O12", "rule": "removed-jumps", "description": "", "count": 0}]}), encoding="utf-8")
            self.assertEqual(M.read_report(out), {"O02/propagated-reads": 3, "O12/removed-jumps": 0})


class Coverage(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        t = Path(self.tmp.name)
        self.saved = D.WORK, D.FINDINGS
        D.WORK, D.FINDINGS = t / "work", t / "findings"
        self.store = Store(t / "s.db")
        self.d = D.Daemon(2, takt=sys.executable, seed=5, cases=3, steps=2, log=lambda m: None, store=self.store,
                          optimizations=["O02", "O12"])
        self.d.inflight = {}

    def tearDown(self):
        D.WORK, D.FINDINGS = self.saved
        self.store.db.close()
        self.tmp.cleanup()

    def take(self):
        row = self.d.next_batch()
        self.store.start(row["id"], 0)
        return self.store.batch(row["id"])

    def test_rules_per_run(self):
        self.assertEqual(self.d.config["optimizations"], ["O02", "O12"])
        reports = [{"O02/propagated-reads": 2, "O12/removed-jumps": 0},
                   {"O02/propagated-reads": 0, "O12/removed-jumps": 0},
                   {"O02/propagated-reads": 5, "O12/removed-jumps": 0}]
        for rep in reports:
            row = self.take()
            o = M.Outcome("ok", values=json.loads(row["expected"]), optimization=rep)
            self.d.handle(row, o)
        row = self.take()                       # a retried build overwrites the report of the same batch
        self.d.handle(row, M.Outcome("infra", "sim", "down", optimization={"O02/propagated-reads": 7}))
        self.d.handle(self.store.batch(row["id"]), M.Outcome("ok", values=json.loads(row["expected"]),
                                                             optimization={"O02/propagated-reads": 1,
                                                                           "O12/removed-jumps": 0}))
        programs, rules = self.store.optimization_coverage(self.d.run_id)
        self.assertEqual(programs, 4)
        self.assertEqual(rules, {"O02/propagated-reads": [3, 8], "O12/removed-jumps": [0, 0]})
        lines = []
        tools.optimization_report(self.store, self.d.run_id, self.d.config, lines.append)
        text = "\n".join(lines)
        self.assertIn("passes O02,O12: 4 generated programs", text)
        self.assertIn("never applied: O12/removed-jumps", text)

    def test_store_from_before_o13_gets_the_column(self):
        path = Path(self.tmp.name) / "old.db"
        import sqlite3
        db = sqlite3.connect(str(path))
        db.executescript(D.Store.__init__.__globals__["SCHEMA"].replace(", optimization TEXT", ""))
        db.commit()
        db.close()
        s = Store(path)
        cols = {r["name"] for r in s.db.execute("PRAGMA table_info(batches)")}
        s.db.close()
        self.assertIn("optimization", cols)


if __name__ == "__main__":
    unittest.main()
