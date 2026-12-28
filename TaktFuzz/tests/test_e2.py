"""Offline tests of the daemon decisions (no simulator): confirmation of differences, bisection, infrastructure
retries and pause, findings with replay bundles, recovery after a restart."""
import json
import sys
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT))

from taktfuzz.daemon import run as D        # noqa: E402
from taktfuzz.runners.mosaic import Outcome  # noqa: E402
from taktfuzz.store.db import Store          # noqa: E402


class DaemonDecisions(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        t = Path(self.tmp.name)
        self.saved = D.WORK, D.FINDINGS
        D.WORK, D.FINDINGS = t / "work", t / "findings"
        self.store = Store(t / "s.db")
        self.d = D.Daemon(2, takt=sys.executable, seed=5, cases=4, steps=2, log=lambda m: None, store=self.store)
        self.d.inflight = {}

    def tearDown(self):
        D.WORK, D.FINDINGS = self.saved
        self.store.db.close()
        self.tmp.cleanup()

    def take(self, kind="gen"):
        row = self.d.next_batch() if kind == "gen" else self.store.next_queued(self.d.run_id, [kind])
        self.store.start(row["id"], 0)
        return self.store.batch(row["id"])

    def queued(self, kind):
        return self.store.q("SELECT * FROM batches WHERE state='queued' AND kind=?", kind)

    def test_mismatch_is_confirmed_alone(self):
        row = self.take()
        expected = json.loads(row["expected"])
        got = list(expected)
        got[0] += 1                                          # case 0 differs
        self.d.handle(row, Outcome("ok", values=got))
        confirm = self.queued("confirm")
        self.assertEqual(len(confirm), 1)
        self.assertTrue((D.FINDINGS / f"{self.d.run_id}-{row['id']}-mismatch-batch" / "batch.takt").exists())
        c = self.take("confirm")
        exp = json.loads(c["expected"])
        self.d.handle(c, Outcome("ok", values=[exp[0] + 1] + exp[1:]))
        f = self.store.q("SELECT * FROM findings")
        self.assertEqual([r["kind"] for r in f], ["mismatch"])
        bundle = Path(f[0]["dir"])
        meta = json.loads((bundle / "finding.json").read_text(encoding="utf-8"))
        for name in ("batch.takt", "batch.json", "expected.json", "observed.json"):
            self.assertTrue((bundle / name).exists(), name)
        self.assertEqual(meta["origin"][0], row["id"])
        self.assertEqual(sum(r[2] for r in meta["layout"]["reads"]), len(exp))
        self.assertTrue(meta["takt_sha256"])

    def test_confirm_without_difference_is_interaction(self):
        row = self.take()
        expected = json.loads(row["expected"])
        self.d.handle(row, Outcome("ok", values=[expected[0] + 1] + expected[1:]))
        c = self.take("confirm")
        self.d.handle(c, Outcome("ok", values=json.loads(c["expected"])))
        self.assertEqual([r["kind"] for r in self.store.q("SELECT kind FROM findings")], ["interaction"])

    def test_failure_is_bisected_to_one_case(self):
        row = self.take()
        self.d.handle(row, Outcome("takt_crash", "takt", "boom"))
        parts = self.queued("bisect")
        self.assertEqual([p["cases"] for p in parts], [2, 2])
        p = self.take("bisect")
        self.d.handle(p, Outcome("takt_crash", "takt", "boom"))
        q = self.take("bisect")                               # the other half of the first split passes
        self.d.handle(q, Outcome("ok", values=json.loads(q["expected"])))
        one = self.take("bisect")
        self.assertEqual(one["cases"], 1)
        self.d.handle(one, Outcome("takt_crash", "takt", "boom"))
        self.assertEqual([r["kind"] for r in self.store.q("SELECT kind FROM findings")], ["takt_crash"])

    def test_infrastructure_retry_then_pause(self):
        for bid in [self.d.generate() for _ in range(3)]:      # three different batches
            self.store.start(bid, 0)
            self.d.handle(self.store.batch(bid), Outcome("infra", "sim_start", "no answer"))
        self.assertEqual(len(self.queued("gen")), 3)          # each requeued once
        self.assertTrue(self.d.paused)
        if D.calibration_sets():
            self.assertEqual(len(self.queued("calib")), 1)
            self.assertEqual(self.d.next_batch()["kind"], "calib")

    def test_same_batch_failing_is_bisected(self):
        bid = self.d.generate()
        for _ in range(D.INFRA_RETRIES + 1):
            self.store.start(bid, 0)
            self.d.handle(self.store.batch(bid), Outcome("infra", "upload", "fails"))
        self.assertEqual(self.store.batch(bid)["state"], "failed")
        self.assertEqual(len(self.queued("bisect")), 2)
        self.assertFalse(self.d.paused)                       # one batch, not the infrastructure

    def test_restart_requeues_running(self):
        row = self.take()
        d2 = D.Daemon(2, run_id=self.d.run_id, log=lambda m: None, store=self.store)
        self.assertEqual(self.store.batch(row["id"])["state"], "queued")
        self.assertEqual(d2.config["cases"], 4)


if __name__ == "__main__":
    unittest.main()
