"""E4: known platform problems, minimization, metamorphic transformations, Invalid and Exploratory modes."""
import json
import sys
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT))

from taktfuzz import batch as B              # noqa: E402
from taktfuzz import known as K              # noqa: E402
from taktfuzz.ast import scalars as A        # noqa: E402
from taktfuzz.daemon import run as D         # noqa: E402
from taktfuzz.runners.mosaic import Outcome  # noqa: E402
from taktfuzz.store.db import Store          # noqa: E402


def min_div_case(op="/"):
    """b = a / -1 with a = int.MinValue; then b is overwritten, so no field keeps the value."""
    fields = (A.FieldDecl("a", "int", -2147483648), A.FieldDecl("b", "int", 0), A.FieldDecl("c", "bool", 0))
    s0 = (A.Assign(1, A.Field(2, "b"), A.Binary(3, op, A.Field(4, "a"), A.Neg(5, A.Lit(6, 1)))),
          A.Assign(7, A.Field(8, "b"), A.Lit(9, 5)))
    return A.Case(fields, (s0, (), ()))


class KnownPlatformProblem(unittest.TestCase):
    def test_min_div_minus_one_is_known(self):
        for op in ("/", "%"):
            self.assertEqual(K.issues_of(min_div_case(op)), ["TECO-DIV-MIN-DINT"])

    def test_ordinary_division_is_not(self):
        c = min_div_case()
        s0 = (A.Assign(1, A.Field(2, "b"), A.Binary(3, "/", A.Field(4, "a"), A.Lit(6, 2))),)
        self.assertEqual(K.issues_of(A.Case(c.fields, (s0, (), ()))), [])


class KnownInDaemon(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        t = Path(self.tmp.name)
        self.saved = D.WORK, D.FINDINGS, B.generate
        D.WORK, D.FINDINGS = t / "work", t / "findings"
        orig = B.generate

        def generate(seed, cases=40, steps=3, **kw):           # one known case among ordinary ones
            b = orig(seed, cases=cases, steps=steps, **kw)
            return B.Batch(b.cases[:1] + (min_div_case(),) + b.cases[1:], steps)
        B.generate = generate
        self.store = Store(t / "s.db")
        self.d = D.Daemon(2, takt=sys.executable, seed=5, cases=3, steps=3, log=lambda m: None, store=self.store)
        self.d.inflight = {}

    def tearDown(self):
        D.WORK, D.FINDINGS, B.generate = self.saved
        self.store.db.close()
        self.tmp.cleanup()

    def known_row(self):
        gen = self.store.batch(self.d.generate())
        self.assertEqual(gen["cases"], 3)                       # the known case left the batch
        row = self.store.next_queued(self.d.run_id, ["known"])
        self.assertEqual(json.loads(row["data"])["known"], ["TECO-DIV-MIN-DINT"])
        self.store.start(row["id"], 0)
        return self.store.batch(row["id"])

    def test_not_run_is_recorded_as_known(self):
        row = self.known_row()
        self.d.handle(row, Outcome("not_run", "run", "simulator gone"))
        self.assertEqual(self.store.batch(row["id"])["outcome"], "known")
        self.assertEqual(self.store.q("SELECT * FROM findings"), [])
        self.assertEqual(self.store.q("SELECT * FROM batches WHERE kind IN ('bisect', 'confirm') OR (kind='known' AND state='queued')"), [])
        k = self.store.q("SELECT issue, outcome FROM known")
        self.assertEqual([(r["issue"], r["outcome"]) for r in k], [("TECO-DIV-MIN-DINT", "not_run")])

    def test_running_after_all_is_reported(self):
        row = self.known_row()
        self.d.handle(row, Outcome("ok", values=json.loads(row["expected"])))
        self.assertEqual([r["kind"] for r in self.store.q("SELECT kind FROM findings")], ["known_changed"])

    def test_compiler_failure_stays_a_finding(self):
        row = self.known_row()
        self.d.handle(row, Outcome("takt_crash", "takt", "boom"))
        self.assertEqual([r["kind"] for r in self.store.q("SELECT kind FROM findings")], ["takt_crash"])


class Minimizer(unittest.TestCase):
    """Greedy reduction with an offline oracle: the 'finding' is any division by a field."""

    @staticmethod
    def has_division(case):
        return any(isinstance(n, A.Binary) and n.op in ("/", "%") and isinstance(n.right, A.Field)
                   for n in A.walk(case.steps))

    def test_shrinks_to_the_division(self):
        from taktfuzz.minimizer import core
        rng_seed = next(s for s in range(100, 400) if self.has_division(B.generate(s, cases=1, steps=2, fragment=1, stmts=(2, 3)).cases[0]))
        case = B.generate(rng_seed, cases=1, steps=2, fragment=1, stmts=(2, 3)).cases[0]
        small, stats = core.minimize(case, lambda cs: [self.has_division(c) for c in cs], log=lambda m: None)
        self.assertTrue(self.has_division(small))
        self.assertTrue(core.valid(small))
        self.assertLess(stats["size_after"], stats["size_before"])
        self.assertEqual(core.statements(small), 1)
        # a single statement whose value is just the division or a conversion of it
        self.assertLessEqual(sum(1 for _ in A.walk(small.steps)), 6)

    def test_reductions_are_valid_and_smaller(self):
        from taktfuzz.minimizer import core
        for seed in range(3):
            case = B.generate(seed, cases=1, fragment=4).cases[0]
            for c in core.reductions(case)[:30]:
                self.assertTrue(core.valid(c))
                self.assertLess(core.size(c), core.size(case))
                self.assertEqual(len(c.steps), len(case.steps))

    def test_works_from_the_stored_bundle_only(self):
        """batch.json of a bundle is enough: no seed, no generator."""
        from taktfuzz.minimizer import run as R
        with tempfile.TemporaryDirectory() as t:
            d = Path(t)
            b = B.generate(7, cases=2)
            (d / "batch.json").write_text(json.dumps(b.to_json()), encoding="utf-8")
            exp = b.expected()
            obs = list(exp)
            i = next(k for k, v in enumerate(exp) if v is not None and b.locate(k)[0] == 1)
            obs[i] = "x"
            (d / "expected.json").write_text(json.dumps(exp), encoding="utf-8")
            (d / "observed.json").write_text(json.dumps(obs), encoding="utf-8")
            (d / "finding.json").write_text(json.dumps({"kind": "mismatch-batch", "seed": None}), encoding="utf-8")
            meta, data, e, o = R.load(d)
            self.assertIs(type(R.first_case(meta, data, e, o)), A.Case)
            self.assertEqual(A.to_json(R.first_case(meta, data, e, o)), A.to_json(b.cases[1]))


class Transformations(unittest.TestCase):
    """ch. 5.1: every transformation has a source, positive and negative cases; positive keep the snapshots,
    negative are outside the precondition and a forced application changes them."""

    def setUp(self):
        from taktfuzz.transformations import core as T, examples  # noqa: F401
        self.T = T

    def test_every_transformation_is_described(self):
        for t in self.T.ALL:
            self.assertTrue(t.SOURCE and t.PRESERVES, t.ID)
            self.assertTrue(t.positive and t.negative, t.ID)

    def run_example(self, t, ex):
        from taktfuzz.rules.scalars import check_case
        case, site, extra = ex
        ann = check_case(case)
        s = site(case)
        return case, ann, s, extra

    def test_positive(self):
        for t in self.T.ALL:
            for ex in t.positive:
                case, ann, s, extra = self.run_example(t, ex)
                self.assertTrue(t.applies(case, ann, s, **extra), t.ID)
                v = t.apply(case, ann, s, **extra)
                self.assertIsNotNone(self.T.observations(v), t.ID)
                self.assertTrue(self.T.same_observations(case, v), t.ID)

    def test_negative(self):
        for t in self.T.ALL:
            for ex in t.negative:
                case, ann, s, extra = self.run_example(t, ex)
                self.assertFalse(t.applies(case, ann, s, **extra), t.ID)
                v = t.apply(case, ann, s, **extra)
                self.assertFalse(self.T.same_observations(case, v), t.ID)

    def test_generated_cases_keep_their_snapshots(self):
        import random
        rng = random.Random(4)
        used = set()
        for seed in range(6):
            for c in B.generate(seed, cases=3).cases + B.generate(seed, cases=2, fragment=4).cases:
                for t in self.T.ALL:
                    v, k = t.transform(c, rng, times=2)
                    if k:
                        used.add(t.ID)
                        self.assertTrue(self.T.same_observations(c, v), t.ID)
                        B.Batch([v], 3).program()
        self.assertGreaterEqual(used, {"T-COMMUTE", "T-TERN-IF", "T-CONST-FIELD", "T-RENAME"})


def one(value, target="b", extra=()):
    """Case with fields a: int, b: int, c: bool, d: double, u: uint and the statement target = value."""
    fields = (A.FieldDecl("a", "int", 3), A.FieldDecl("b", "int", 0), A.FieldDecl("c", "bool", 0),
              A.FieldDecl("d", "double", 0), A.FieldDecl("u", "uint", 0))
    t = A.Field(90, target) if isinstance(target, str) else target
    return A.Case(fields, ((A.Assign(91, t, value),) + tuple(extra), (), ()))


class ModelFixes(unittest.TestCase):
    """Rules corrected after Invalid and Exploratory on L1 (the code takt gives, backed by docs/diagnostics.md)."""

    def verdict(self, case):
        from taktfuzz.generator.invalid import model_verdict
        return model_verdict(case)

    def test_codes(self):
        F, L = A.Field, A.Lit
        cases = [
            (one(A.Not(1, F(2, "a")), "c"), "TK2003"),                                  # ! on int
            (one(A.Neg(1, F(2, "c"))), "TK2003"),                                       # - on bool
            (one(A.BitNot(1, F(2, "d"))), "TK2003"),                                    # ~ on double
            (one(A.Logic(1, "&&", F(2, "a"), F(3, "c")), "c"), "TK2002"),               # && on int
            (one(L(1, 5), L(2, 7)), "TK3015"),                                          # target is not a place
            (one(A.Neg(1, A.Neg(2, L(3, 2147483648)))), "TK2004"),                      # -(-2147483648)
            (one(A.Binary(1, "<<", L(2, 5), L(3, 40)), "u"), "TK2027"),                 # 5 << 40
            (one(A.Convert(1, "sbyte", L(2, 300))), "TK2004"),                          # constant out of range
        ]
        for case, code in cases:
            v = self.verdict(case)
            self.assertIsNotNone(v)
            self.assertEqual(v[0], code, v)

    def test_min_value_literal_is_valid(self):
        self.assertIsNone(self.verdict(one(A.Neg(1, A.Lit(2, 2147483648)))))

    def test_decided_gaps(self):
        """17. 12. 2026: constant NaN to an integer is TK2004 (formerly GAP-RCONV-NAN); a real division by a constant
        zero is accepted (formerly GAP-RDIV-CONST0) and its value is defined by the target, like at run time."""
        from taktfuzz.ast import reals as AR
        from taktfuzz.transformations.core import observations
        for which in ("NaN", "PositiveInfinity"):
            v = self.verdict(one(A.Convert(1, "int", AR.Special(2, "double", which))))
            self.assertEqual(v, ("TK2004", "R-CONV-04"))
        c = one(A.Binary(1, "/", A.Field(2, "d"), A.Lit(3, 0)), "d")
        self.assertIsNone(self.verdict(c))
        self.assertTrue(all(row[3] is None for row in observations(c)))       # d: defined by the target

    def test_compound_shift_on_real_rejects(self):
        c = one(A.Lit(1, 0), extra=(A.Compound(5, A.Field(6, "d"), "<<", A.Field(7, "a")),))
        self.assertEqual(self.verdict(c)[0], "TK2002")


class L1Classes(unittest.TestCase):
    def test_classify(self):
        from taktfuzz.l1 import classify
        self.assertEqual(classify(None, []), "agree_accept")
        self.assertEqual(classify(None, ["TK2001"]), "model_accepts")
        self.assertEqual(classify(("TK2001", "R-CONV-01"), []), "takt_accepts")
        self.assertEqual(classify(("TK2001", "R-CONV-01"), ["TK2001", "TK2004"]), "agree")
        self.assertEqual(classify(("TK2001", "R-CONV-01"), ["TK2004"]), "code_differs")
        self.assertEqual(classify(("MODEL", "R-CONV-07"), ["TK2004"]), "uncovered_reject")
        self.assertEqual(classify(("MODEL", "MODEL-KeyError"), []), "uncovered_accept")
        self.assertEqual(classify(None, ["TK0001"]), "syntax")

    def test_case_lines_cover_every_case(self):
        from taktfuzz.l1 import case_lines
        b = B.generate(7, cases=4)
        where = case_lines(b.program())
        self.assertEqual(set(where.values()), {0, 1, 2, 3})
        w = B.generate(8, cases=3, fragment=7)
        self.assertTrue(set(case_lines(w.program()).values()) <= {0, 1, 2})

    def test_check_all_rechecks_without_syntax_cases(self):
        """A syntax error stops the parser for the whole file: its case keeps TK0001, the rest are checked again."""
        from taktfuzz import l1
        cases = B.generate(9, cases=3).cases
        calls = []

        def fake(takt, text, task):
            n = len(set(l1.case_lines(text).values()))
            calls.append(n)
            return ({0: ["TK0001"]}, [], None) if n == 3 else ({0: ["TK2003"]}, [], None)

        real = l1.check
        l1.check = fake
        try:
            per, stray, crash = l1.check_all("takt", cases)
        finally:
            l1.check = real
        self.assertEqual(calls, [3, 2])
        self.assertEqual(per, {0: ["TK0001"], 1: ["TK2003"]})
        self.assertIsNone(crash)


class InvalidAndExploratory(unittest.TestCase):
    def test_invalid_cases_break_a_specified_rule(self):
        from taktfuzz.generator.invalid import expected_reject, make_invalid, model_verdict, printable
        out = make_invalid(3, cases=12, steps=2, per_rule=3)
        self.assertGreaterEqual(len(out), 8)
        rules = {}
        for case, info in out:
            self.assertTrue(expected_reject(info["verdict"]))
            self.assertEqual(model_verdict(case), info["verdict"])
            self.assertTrue(printable(case))
            rules[info["verdict"][1]] = rules.get(info["verdict"][1], 0) + 1
        self.assertLessEqual(max(rules.values()), 3)

    def test_places_get_only_leaves(self):
        from taktfuzz.generator.invalid import place_ids
        c = one(A.Lit(1, 4))
        self.assertIn(id(c.steps[0][0].target), place_ids(c.steps))
        self.assertNotIn(id(c.steps[0][0].value), place_ids(c.steps))

    def test_argument_markers_get_only_leaves(self):
        # an out argument wrapped in `!` printed as `!out x`, a syntax error instead of TK4007
        import re
        from taktfuzz.generator.invalid import make_invalid, place_ids
        from taktfuzz import batch as B
        from taktfuzz.ast import cells as AC, refs as AR
        wrapped = re.compile(r"[!~-]\s*\(?(out|ref) |\)\((out|ref) ")
        seen = 0
        for seed in [B.batch_seed(2604, 16)] + list(range(4)):
            for case, _ in make_invalid(seed, cases=40):
                marks = [n for n in A.walk(case.steps) if isinstance(n, (AC.OutArg, AR.RefArg, AR.AddrOf))]
                seen += len(marks)
                self.assertTrue(all(id(n) in place_ids(case.steps) for n in marks))
                self.assertIsNone(wrapped.search(B.Batch([case], len(case.steps)).program()))
        self.assertGreater(seen, 0)

    def test_exploratory_records_the_model_verdict(self):
        from taktfuzz.generator.explore import make_exploratory
        from taktfuzz.generator.invalid import model_verdict
        out = make_exploratory(5, cases=10, steps=2)
        self.assertEqual(len(out), 10)
        for case, info in out:
            self.assertEqual(model_verdict(case), info["verdict"])
            if info["verdict"] is not None:
                self.assertFalse(info["runs"])


if __name__ == "__main__":
    unittest.main()
