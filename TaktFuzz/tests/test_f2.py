"""Tests of fragment 2 (float, double, NaN, infinities): primitives, hand-computed cases, rejections, generator.

Run from TaktFuzz/:  python -m unittest discover -s tests
"""
import math
import random
import sys
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))

from taktfuzz.ast import reals as RA                                    # noqa: E402
from taktfuzz.ast import scalars as A                                   # noqa: E402
from taktfuzz.batch import generate                                     # noqa: E402
from taktfuzz.generator.cases import GENERATORS                         # noqa: E402
from taktfuzz.interpreter.scalars import Interpreter, TD, run_case      # noqa: E402
from taktfuzz.rules import scalars as R                                 # noqa: E402
from taktfuzz.semantics import reals as SR                              # noqa: E402

from taktfuzz.rules import reals as RR                                  # noqa: E402
import test_e1                                                          # noqa: E402
from test_e1 import Ids, case_of                          # noqa: E402


def run(fields, *stmts):
    c = case_of(fields, list(stmts))
    it = Interpreter(c, R.check_case(c), trace=True)
    it.run_step(0)
    return it


class Primitives(unittest.TestCase):
    """ch. 5, point 2: rounding to binary32 by struct and by the bit construction."""

    def test_f32(self):
        rng = random.Random(4)
        values = [0.1, 0.2, 0.3, 1e-40, -1e-45, 3.4028234663852886e38, 3.4028235677973366e38, 3.4028235e38 * 1.5,
                  16777217.0, -16777219.0, 1.0000000596046448, 1e30, 2.0 ** -149, 2.0 ** -150, 3 * 2.0 ** -151]
        values += [rng.uniform(-1e6, 1e6) for _ in range(5000)] + [rng.uniform(-1, 1) * 10 ** rng.randint(-45, 38)
                                                                   for _ in range(5000)]
        for v in values:
            self.assertEqual(SR.f32(v), SR.f32_bits(v), repr(v))

    def test_overflow_is_infinity(self):
        self.assertEqual(SR.f32(3.4028235677973366e38), math.inf)      # the midpoint rounds to even: infinity
        self.assertEqual(SR.f32(-1e39), -math.inf)
        self.assertEqual(SR.f32(3.4028235e38), 3.4028234663852886e38)


class HandComputed(unittest.TestCase):
    """Examples of the reference manual and D-053, D-062, D-097; values written by hand."""

    def test_float_rounds_after_every_operation(self):
        ids = Ids()
        f = lambda n: A.Field(ids(), n)                                     # noqa: E731
        # float a = 0.1, b = 0.2: a + b is the binary32 sum 0.30000001192092896, not the double 0.30000000000000004
        it = run([("a", "float", "0.1"), ("b", "float", "0.2"), ("s", "float", "0.0"), ("d", "double", "0.0")],
                 A.Assign(ids(), f("s"), A.Binary(ids(), "+", f("a"), f("b"))),
                 A.Assign(ids(), f("d"), A.Binary(ids(), "+", f("a"), f("b"))))
        self.assertEqual(it.state["s"][0], 0.30000001192092896)
        self.assertEqual(it.state["d"][0], 0.30000001192092896)       # the float sum, widened afterwards

    def test_literal_used_as_double(self):
        ids = Ids()
        f = lambda n: A.Field(ids(), n)                                     # noqa: E731
        # D-053: double d = 0.1 is the double 0.1; float f = 0.1 is the REAL 0.1 = 0.10000000149011612
        it = run([("d", "double", "0.0"), ("e", "double", "0.0"), ("g", "float", "0.0"), ("h", "double", "1.0")],
                 A.Assign(ids(), f("d"), RA.RealLit(ids(), "0.1")),
                 A.Assign(ids(), f("e"), A.Binary(ids(), "+", f("h"), RA.RealLit(ids(), "0.1"))),
                 A.Assign(ids(), f("g"), RA.RealLit(ids(), "0.1")))
        self.assertEqual(it.state["d"][0], 0.1)
        self.assertEqual(it.state["e"][0], 1.1)
        self.assertEqual(it.state["g"][0], 0.10000000149011612)

    def test_real_to_integer(self):
        ids = Ids()
        f = lambda n: A.Field(ids(), n)                                     # noqa: E731
        conv = lambda t, n: A.Convert(ids(), t, f(n))                       # noqa: E731
        # 4.2: (int)2.7 = 2, (int)-2.7 = -2, 300.75 to byte = 44; outside DINT not defined (TD)
        it = run([("p", "double", "2.7"), ("m", "double", "-2.7"), ("x", "float", "300.75"), ("big", "double", "3e9"),
                  ("n", "float", "float.NaN"), ("a", "int", 0), ("b", "int", 0), ("c", "byte", 0), ("d", "int", 0),
                  ("e", "uint", 0), ("g", "int", 0)],
                 A.Assign(ids(), f("a"), conv("int", "p")), A.Assign(ids(), f("b"), conv("int", "m")),
                 A.Assign(ids(), f("c"), conv("byte", "x")), A.Assign(ids(), f("d"), conv("int", "big")),
                 A.Assign(ids(), f("e"), conv("uint", "big")), A.Assign(ids(), f("g"), conv("int", "n")))
        self.assertEqual([it.state[k][0] for k in "abc"], [2, -2, 44])
        self.assertIs(it.state["d"][0], TD)
        self.assertEqual(it.state["e"][0], 3000000000)
        self.assertIs(it.state["g"][0], TD)

    def test_division_by_zero_is_target_defined(self):
        ids = Ids()
        f = lambda n: A.Field(ids(), n)                                     # noqa: E731
        zero = A.Binary(ids(), "-", f("z"), f("z"))
        it = run([("z", "float", "1.5"), ("x", "double", "2.0"), ("q", "double", "0.0"), ("k", "double", "0.0")],
                 A.Assign(ids(), f("q"), A.Binary(ids(), "/", f("x"), zero)),
                 A.Assign(ids(), f("k"), A.Binary(ids(), "/", f("x"), RA.RealLit(ids(), "4.0"))))
        self.assertIs(it.state["q"][0], TD)                                 # D-097 addendum
        self.assertEqual(it.state["k"][0], 0.5)

    def test_nan_comparisons_ieee(self):
        ids = Ids()
        f = lambda n: A.Field(ids(), n)                                     # noqa: E731
        ops = ["==", "!=", "<", "<=", ">", ">="]
        it = run([("n", "float", "float.NaN"), ("d", "double", "1.0")] + [(f"r{k}", "bool", 0) for k in range(6)],
                 *[A.Assign(ids(), f(f"r{k}"), A.Compare(ids(), op, f("n"), f("d"))) for k, op in enumerate(ops)])
        self.assertEqual([it.state[f"r{k}"][0] for k in range(6)], [0, 1, 0, 0, 0, 0])   # 7.3: only != is true

    def test_functions_and_properties(self):
        ids = Ids()
        f = lambda n: A.Field(ids(), n)                                     # noqa: E731
        fn = lambda name, *a: RA.MathFn(ids(), name, a)                     # noqa: E731
        it = run([("m", "float", "-4.0"), ("n", "double", "double.NaN"), ("i", "double", "double.PositiveInfinity"),
                  ("s1", "float", "0.0"), ("s2", "float", "0.0"), ("c1", "double", "0.0"), ("c2", "double", "0.0"),
                  ("c3", "double", "0.0"), ("one", "double", "1.0"), ("p1", "bool", 0), ("p2", "bool", 0), ("p3", "bool", 0)],
                 A.Assign(ids(), f("s1"), fn("sqrt", f("m"))),                          # sqrt of a negative: NaN
                 A.Assign(ids(), f("s2"), fn("abs", f("m"))),
                 A.Assign(ids(), f("c1"), fn("clamp", f("i"), RA.RealLit(ids(), "0.5"), RA.RealLit(ids(), "2.5"))),
                 A.Assign(ids(), f("c2"), fn("clamp", f("n"), f("m"), RA.RealLit(ids(), "2.5"))),   # NaN value
                 A.Assign(ids(), f("c3"), fn("clamp", f("one"), f("i"), f("m"))),  # reversed: hi
                 A.Assign(ids(), f("p1"), RA.RealProp(ids(), "IsNaN", f("n"))),
                 A.Assign(ids(), f("p2"), RA.RealProp(ids(), "IsFinite", f("i"))),
                 A.Assign(ids(), f("p3"), RA.RealProp(ids(), "IsInfinity", f("i"))))
        self.assertTrue(math.isnan(it.state["s1"][0]))
        self.assertEqual(it.state["s2"][0], 4.0)
        self.assertEqual(it.state["c1"][0], 2.5)
        self.assertTrue(math.isnan(it.state["c2"][0]))
        self.assertEqual(it.state["c3"][0], -4.0)
        self.assertEqual([it.state[k][0] for k in ("p1", "p2", "p3")], [1, 0, 1])

    def test_infinity_arithmetic(self):
        ids = Ids()
        f = lambda n: A.Field(ids(), n)                                     # noqa: E731
        it = run([("i", "double", "double.PositiveInfinity"), ("a", "double", "0.0"), ("b", "double", "0.0"),
                  ("z", "double", "0.0"), ("h", "float", "3e38"), ("o", "float", "0.0")],
                 A.Assign(ids(), f("a"), A.Binary(ids(), "-", f("i"), f("i"))),           # inf - inf: NaN
                 A.Assign(ids(), f("b"), A.Binary(ids(), "*", f("i"), f("z"))),           # inf * 0: NaN
                 A.Assign(ids(), f("o"), A.Binary(ids(), "+", f("h"), f("h"))))           # float overflow: inf
        self.assertTrue(math.isnan(it.state["a"][0]) and math.isnan(it.state["b"][0]))
        self.assertEqual(it.state["o"][0], math.inf)

    def test_rejections(self):
        ids = Ids()
        f = lambda n: A.Field(ids(), n)                                     # noqa: E731
        fields = [("i", "int", 0), ("fl", "float", "0.0"), ("d", "double", "0.0"), ("b", "byte", 0)]
        cases = [(A.Assign(ids(), f("d"), A.Binary(ids(), "+", f("i"), f("fl"))), "TK2002"),      # no common type
                 (A.Compound(ids(), f("fl"), "+", f("d")), "TK2001"),                             # f += d
                 (A.Compound(ids(), f("b"), "+", f("fl")), "TK2001"),                             # no real to int
                 (A.Assign(ids(), f("fl"), A.Binary(ids(), "%", f("fl"), f("fl"))), "TK2002"),
                 (A.Assign(ids(), f("fl"), f("i")), "TK2001"),                                    # int -> float
                 (A.Assign(ids(), f("fl"), A.Lit(ids(), 16777217)), "TK2001"),                    # not exact in REAL
                 (A.Assign(ids(), f("b"), A.Convert(ids(), "byte", RA.RealLit(ids(), "300.75"))), "TK2004"),
                 (A.Assign(ids(), f("d"), RA.MathFn(ids(), "clamp", (f("d"), RA.RealLit(ids(), "2.5"),
                                                                      RA.RealLit(ids(), "0.5")))), "TK2069")]
        for stmt, code in cases:
            with self.assertRaises(R.Reject) as e:
                R.check_case(case_of(fields, [stmt]))
            self.assertEqual(e.exception.code, code, stmt)
        accepted = [A.Assign(ids(), f("fl"), A.Lit(ids(), 16777216)), A.Assign(ids(), f("d"), f("i")),
                    A.Assign(ids(), f("fl"), A.Binary(ids(), "*", f("b"), f("fl"))),
                    A.Compound(ids(), f("d"), "+", f("fl")),
                    A.Assign(ids(), f("i"), A.Convert(ids(), "int", RA.RealLit(ids(), "2.75")))]
        R.check_case(case_of(fields, accepted))


class MathConstants(unittest.TestCase):
    def test_non_finite_math_is_not_a_constant(self):
        # D-072 (R-RMATH-03): abs(float.NaN), sqrt(PositiveInfinity) and sqrt(-4.0) are computed at run time, so their
        # conversion to an integer is a run-time conversion (target-defined value), not TK2004
        ids = Ids()
        f = lambda n: A.Field(ids(), n)                                     # noqa: E731
        sp = lambda w: RA.Special(ids(), "float", w)                        # noqa: E731
        fn = lambda name, *a: RA.MathFn(ids(), name, a)                     # noqa: E731
        fields = [("s", "short", 0), ("b", "byte", 0)]
        for arg in (fn("abs", sp("NaN")), fn("abs", sp("NegativeInfinity")), fn("sqrt", sp("PositiveInfinity")),
                    fn("sqrt", RA.RealLit(ids(), "-4.0"))):
            c = case_of(fields, [A.Assign(ids(), f("s"), A.Convert(ids(), "short", arg))])
            R.check_case(c)
            it = Interpreter(c, R.check_case(c))
            it.run_step(0)
            self.assertIs(it.state["s"][0], TD)
        # a finite result still folds: (short)(abs(-100000.0)) is TK2004, (byte)(sqrt(4.0)) is the constant 2
        with self.assertRaises(R.Reject) as e:
            R.check_case(case_of(fields, [A.Assign(ids(), f("s"), A.Convert(ids(), "short",
                                                                              fn("abs", RA.RealLit(ids(), "-100000.0"))))]))
        self.assertEqual(e.exception.code, "TK2004")
        R.check_case(case_of(fields, [A.Assign(ids(), f("b"), A.Convert(ids(), "byte", fn("sqrt", RA.RealLit(ids(), "4.0"))))]))


class Sources(test_e1.Provenance):
    def test_sources(self):
        for rules in (RR.RULES, SR.RULES):
            for rid, (source, statement) in rules.items():
                self.assertTrue(statement)
                self.resolve(source)


class Generator(unittest.TestCase):
    def test_semantic_rules_used(self):
        used = set()
        for seed in range(30):
            for case in generate(seed, cases=10).cases:
                it = Interpreter(case, R.check_case(case), trace=True)
                for k in range(len(case.steps)):
                    it.run_step(k)
                used |= {r for _, r in it.trace}
        missing = set(SR.RULES) - used
        self.assertFalse(missing, missing)

    def test_generated_cases(self):
        for seed in range(15):
            batch = generate(seed, cases=10)
            for case in batch.cases:
                R.check_case(case)
            expected = batch.expected()
            for k, e in enumerate(expected[:batch.size]):
                if e is None:                                   # only special reals may be defined by the target
                    i, _, col = batch.locate(k)
                    self.assertTrue(batch.cases[i].field(col).special, col)

    def test_reals_present(self):
        batch = generate(3, cases=20)
        self.assertGreater(batch.count["F"] + batch.count["D"], 0)
        text = batch.program()
        for token in ("float", "double", "NaN", "Infinity", "clamp(", "sqrt(", ".Is"):
            self.assertIn(token, text)

    def test_fragment_one_generator_unchanged_shape(self):
        rng = random.Random(1)
        case = GENERATORS[1](rng).make()
        self.assertFalse(any(f.type in ("float", "double") for f in case.fields))


if __name__ == "__main__":
    unittest.main()
