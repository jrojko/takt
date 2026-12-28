"""Tests of E6: risk patterns and value classes of the interpreter, and targeting by observable coverage (ch. 8)."""
import sys
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))

from taktfuzz import batch as B                                         # noqa: E402
from taktfuzz.ast import scalars as A                                   # noqa: E402
from taktfuzz.ast import structs as St                                  # noqa: E402
from taktfuzz.ast import strings as T                                   # noqa: E402
from taktfuzz.coverage import patterns as P                             # noqa: E402
from taktfuzz.coverage.core import Coverage                             # noqa: E402
from taktfuzz.coverage.targets import Targeting, observable_features    # noqa: E402
from taktfuzz.interpreter.scalars import run_case                       # noqa: E402
from taktfuzz.rules import scalars as R                                 # noqa: E402

from test_e1 import Ids, case_of                                        # noqa: E402


def coverage(case):
    cov = Coverage()
    run_case(case, R.check_case(case), cov)
    return cov


class Patterns(unittest.TestCase):
    def test_self_append(self):
        ids = Ids()
        f = lambda n: A.Field(ids(), n)                                     # noqa: E731
        c = case_of([("s", "string[8]", "ab"), ("t", "string[5 tracked]", "abc"), ("u", "string[8]", "x")],
                    [A.Compound(ids(), f("s"), "+", f("s")), A.Compound(ids(), f("t"), "+", f("t")),
                     A.Compound(ids(), f("u"), "+", f("s"))])
        cov = coverage(c)
        self.assertEqual(cov.dynamic["Risk:self-append"], 1)               # s += s, not u += s
        self.assertEqual(cov.dynamic["Risk:self-append:tracked"], 1)
        self.assertGreater(cov.observable["Risk:self-append:tracked"], 0)

    def test_narrow_left_and_order(self):
        ids = Ids()
        f = lambda n: A.Field(ids(), n)                                     # noqa: E731
        inc = lambda: St.IncDec(ids(), "--", False, f("k"))                 # noqa: E731
        c = case_of([("b", "byte", 0), ("k", "int", 3), ("x", "int", 0), ("y", "int", 0)],
                    [A.Assign(ids(), f("x"), A.Binary(ids(), "|", A.Binary(ids(), "-", f("b"), A.Lit(ids(), 2)), inc())),
                     A.Assign(ids(), f("y"), A.Binary(ids(), "+", f("x"), inc())),
                     A.Assign(ids(), f("y"), A.Binary(ids(), "|", f("x"), f("k")))])
        cov = coverage(c)
        self.assertEqual(cov.dynamic["Risk:right-effects"], 2)
        self.assertEqual(cov.dynamic["Risk:narrow-left-before-effects"], 1)  # (b - 2) | k-- is byte | int (N-006)
        c = case_of([("s", "ushort", 7), ("k", "int", 3), ("x", "int", 0)],
                    [A.Assign(ids(), f("x"), A.Binary(ids(), "&", f("x"), inc())),
                     A.Assign(ids(), f("x"), A.Binary(ids(), "<<", f("s"), inc()))])
        self.assertEqual(coverage(c).dynamic["Risk:narrow-left-before-effects"], 1)

    def test_narrow_shift(self):
        ids = Ids()
        f = lambda n: A.Field(ids(), n)                                     # noqa: E731
        c = case_of([("a", "byte", 0), ("b", "byte", 1), ("x", "int", 0), ("y", "int", 0)],
                    [A.Assign(ids(), f("x"), A.Binary(ids(), ">>", A.Binary(ids(), "-", f("a"), f("b")), A.Lit(ids(), 1))),
                     A.Assign(ids(), f("y"), A.Binary(ids(), ">>", A.Binary(ids(), "-", f("b"), f("a")), A.Lit(ids(), 1)))])
        cov = coverage(c)
        self.assertEqual(cov.dynamic["Risk:narrow-shift-wide"], 1)          # -1 is 255 before the shift (D-098)
        it = run_case(c, R.check_case(c))[1]
        self.assertEqual((it.state["x"][0], it.state["y"][0]), (127, 0))

    def test_self_copy(self):
        ids = Ids()
        f = lambda n: A.Field(ids(), n)                                     # noqa: E731
        at = lambda i: St.Index(ids(), f("a"), A.Binary(ids(), "&", f(i), A.Lit(ids(), 1)))   # noqa: E731
        c = case_of([("a", "string[8][2]", ["aa", "lo"]), ("i", "int", 1), ("j", "int", 3), ("k", "int", 0)],
                    [A.Assign(ids(), at("i"), at("j")), A.Assign(ids(), at("i"), at("k"))])
        cov = coverage(c)
        self.assertEqual(cov.dynamic["Risk:self-copy"], 1)                 # 1 & 1 == 3 & 1, not 0 & 1
        it = run_case(c, R.check_case(c))[1]
        self.assertEqual(it.state["a"].items[1][0], "aa")

    def test_deep_string_operand(self):
        ids = Ids()
        f = lambda n: A.Field(ids(), n)                                     # noqa: E731
        length = lambda: T.StrProp(ids(), "Length", St.Index(ids(), f("a"), A.Binary(ids(), "&", f("i"), A.Lit(ids(), 1))))  # noqa: E731
        deep = A.Binary(ids(), "-", f("d"), A.Binary(ids(), "-", A.Binary(ids(), "-", f("d"), f("e")), length()))
        flat = A.Binary(ids(), "-", f("e"), length())
        c = case_of([("a", "string[8][2]", ["aa", "lo"]), ("i", "int", 1), ("d", "double", "2.5"), ("e", "double", "1.5"),
                     ("x", "double", "0.0")], [A.Assign(ids(), f("x"), deep), A.Assign(ids(), f("x"), flat)])
        self.assertEqual(coverage(c).dynamic["Risk:deep-string-operand"], 1)    # d (2) + d - e (2) wait; not e (2)

    def test_value_classes(self):
        ids = Ids()
        f = lambda n: A.Field(ids(), n)                                     # noqa: E731
        c = case_of([("a", "int", 4), ("u", "uint", 3000000000), ("b", "bool", 0), ("x", "uint", 0)],
                    [A.Assign(ids(), f("b"), A.Compare(ids(), "<", f("a"), A.Lit(ids(), 4))),
                     A.Assign(ids(), f("b"), A.Compare(ids(), "<", f("a"), A.Lit(ids(), 5))),
                     A.Assign(ids(), f("x"), A.Binary(ids(), "%", f("u"), A.Lit(ids(), 7)))])
        cov = coverage(c)
        self.assertEqual(cov.dynamic["Compare:<:int:eq"], 1)
        self.assertEqual(cov.dynamic["Binary:%:uint:high"], 1)

    def test_risk_weights(self):
        self.assertEqual(P.risk("Binary:+:int"), 1)
        self.assertEqual(P.risk("Compare:<:int:eq"), 2)
        self.assertEqual(P.risk("Risk:self-append:tracked"), 8)
        for name, (w, source, statement) in P.PATTERNS.items():
            self.assertGreater(w, 1)
            self.assertNotIn("validation", source)
            self.assertTrue(statement)


class Infrastructure(unittest.TestCase):
    def test_mosaicl_without_a_window_is_infra(self):
        from taktfuzz.runners import mosaic as M
        head = "MosaicL: Mosaic command line compiler, Copyright (c) 2023-2026 mxSOFT & Teco a.s.\n"
        self.assertEqual(M.mosaicl_failure(1, head + "Hidden window creation failed\n").kind, "infra")
        self.assertEqual(M.mosaicl_failure(1, head + "BATCH.MOS(12): Error: unknown\n").kind, "mosaicl")


class Targets(unittest.TestCase):
    def test_greedy_prefers_rare_and_risky(self):
        ids = Ids()
        f = lambda n: A.Field(ids(), n)                                     # noqa: E731
        plain = case_of([("x", "int", 1)], [A.Assign(ids(), f("x"), A.Binary(ids(), "+", f("x"), A.Lit(ids(), 1)))])
        risky = case_of([("t", "string[4 tracked]", "ab")], [A.Compound(ids(), f("t"), "+", f("t"))])
        tg = Targeting(2)
        self.assertEqual(tg.select([plain, risky], 1), [risky])
        self.assertGreater(tg.seen["Risk:self-append:tracked"], 0)
        before = tg.gain(observable_features(risky))
        tg.select([risky], 1)
        self.assertLess(tg.gain(observable_features(risky)), before)      # seen more often: worth less

    def test_same_seed_same_batches(self):
        a, b = Targeting(2), Targeting(2)
        for i in range(2):
            x = B.generate(B.batch_seed(5, i), cases=6, targeting=a)
            y = B.generate(B.batch_seed(5, i), cases=6, targeting=b)
            self.assertEqual(x.program(), y.program())
        c = Targeting.from_json(a.to_json())
        self.assertEqual(c.seen, a.seen)
        self.assertEqual(len(x.cases), 6)

    def test_no_targeting_is_the_plain_generator(self):
        self.assertEqual(B.generate(9, cases=4, targeting=Targeting(1)).program(), B.generate(9, cases=4).program())


if __name__ == "__main__":
    unittest.main()
