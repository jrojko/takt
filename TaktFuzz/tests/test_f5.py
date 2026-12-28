"""Tests of fragment 5 (instances, calls, return, emit): hand-computed cases of the world `nodes`, rejections, printer,
generator.

Run from TaktFuzz/:  python -m unittest discover -s tests
"""
import random
import sys
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))

from taktfuzz.ast import calls as C                                     # noqa: E402
from taktfuzz.ast import scalars as A                                   # noqa: E402
from taktfuzz.ast import worlds                                         # noqa: E402
from taktfuzz.batch import Batch                                        # noqa: E402
from taktfuzz.generator.calls import CallGen                            # noqa: E402
from taktfuzz.interpreter import values as V                            # noqa: E402
from taktfuzz.interpreter.scalars import Interpreter                    # noqa: E402
from taktfuzz.printer.scalars import Printer                            # noqa: E402
from taktfuzz.rules import calls as RC                                  # noqa: E402
from taktfuzz.rules import scalars as R                                 # noqa: E402
from taktfuzz.semantics import calls as SC                              # noqa: E402

import test_e1                                                          # noqa: E402
from test_e1 import Ids                                                 # noqa: E402

W = worlds.NODES
FIELDS = W.fields() + (A.FieldDecl("v0", "int", 5), A.FieldDecl("v1", "short", -2), A.FieldDecl("v2", "P", {"a": 3}),
                       A.FieldDecl("v3", "string[8]", "ab"), A.FieldDecl("v4", "byte", 1))


def case(*steps):
    return A.Case(FIELDS, tuple(tuple(s) for s in steps), W.name)


def run(*stmts):
    c = case(list(stmts))
    it = Interpreter(c, R.check_case(c), trace=True)
    it.run_step(0)
    return it


def val(it, *path):
    return V.read_state(it.state, path)[0]


class HandComputed(unittest.TestCase):
    def setUp(self):
        self.ids = Ids()

    def f(self, name):
        return A.Field(self.ids(), name)

    def lit(self, v):
        return A.Lit(self.ids(), v)

    def call(self, inst, m, *args):
        return C.Call(self.ids(), self.f(inst), m, tuple(args))

    def do(self, inst, m, *args):
        return C.CallStmt(self.ids(), self.call(inst, m, *args))

    def test_handlers_run_before_the_method_continues(self):
        # n0.M2(-2): ns = 14, emit -> n1.M2(14, 3): ns = -42, emit -> n2.M2(-41): ns = 287 (no handler of n2)
        it = run(self.do("n0", "M2", self.f("v1")))
        self.assertEqual([val(it, n, "ns") for n in ("n0", "n1", "n2")], [14, -42, 287])
        self.assertEqual([val(it, n, "tr") for n in ("n0", "n1", "n2")], [20, 21, 22])

    def test_result_and_own_call(self):
        # n1.M1(5): ni = 5, result 5 * 2 + M3(5), M3: nb = 5, result (byte)(5 - 1) = 4
        it = run(A.Assign(self.ids(), self.f("v0"), self.call("n1", "M1", self.f("v0"))))
        self.assertEqual(val(it, "v0"), 14)
        self.assertEqual(val(it, "n1", "tr"), 1131)

    def test_peer_calls_run_the_event_cascade_inside(self):
        # n2.M8(1): ni = 1; n0.M2(2): ns = -14, handlers: n1.M2(-14, 3): ns = 42, n2.M2(43): ns = -301; n0.M2
        # gives -5; n0.M3(1) gives 1; M8 gives 1 * 2 - 5 + 1
        it = run(A.Assign(self.ids(), self.f("v0"), self.call("n2", "M8", self.lit(1))))
        self.assertEqual(val(it, "v0"), -2)
        self.assertEqual([val(it, n, "ns") for n in ("n0", "n1", "n2")], [-14, 42, -301])
        self.assertEqual([val(it, n, "tr") for n in ("n0", "n1", "n2")], [2030, 21, 8222])

    def test_struct_argument_is_a_copy(self):
        it = run(A.Assign(self.ids(), self.f("v0"), self.call("n1", "M4", self.f("v2"))))
        self.assertEqual(val(it, "v2", "a"), 3)                                 # the caller's struct is unchanged
        self.assertEqual((val(it, "n1", "sp", "a"), val(it, "n1", "sp", "c")), (5, 1.0))
        self.assertEqual(val(it, "v0"), 5)

    def test_default_after_a_written_parameter_and_an_early_return(self):
        it = run(self.do("n2", "M7", self.lit(200)), self.do("n2", "M7", self.lit(5)))
        self.assertEqual(val(it, "n2", "ni"), 207 - 12)

    def test_arguments_left_to_right_before_the_body(self):
        # M2(n0.M1(1), n0.M3(2)): M1 runs first (tr 10, 30), then M3 (30), then the body of M2 (20)
        it = run(self.do("n0", "M2", A.Convert(self.ids(), "short", self.call("n0", "M1", self.lit(1))),
                         self.call("n0", "M3", self.lit(2))))
        self.assertEqual(val(it, "n0", "tr"), 10303020)

    def test_string_argument_is_truncated_to_the_parameter(self):
        it = run(self.do("n0", "M6", A.Binary(self.ids(), "+", self.f("v3"), self.f("v3"))))
        self.assertEqual(val(it, "n0", "nt"), "abab")

    def test_rejections(self):
        ids, f = self.ids, self.f
        cases = [(A.Assign(ids(), f("v0"), self.call("n0", "M7", self.lit(1))), "MODEL"),         # void result
                 (self.do("n0", "M1"), "TK4006"),
                 (self.do("n0", "M3", self.lit(1), self.lit(2)), "TK4006"),
                 (self.do("n0", "M9"), "TK1007"),
                 (self.do("n0", "M3", self.f("v0")), "TK2001"),
                 (self.do("n0", "M4", self.f("v0")), "TK2001"),
                 (A.Assign(ids(), f("n0"), f("n1")), "TK2014"),
                 (C.Emit(ids(), "Ev", (self.lit(1),)), "TK2050"),
                 (C.Return(ids(), self.lit(1)), "TK4002")]          # a step is a void method
        for stmt, code in cases:
            with self.assertRaises(R.Reject) as e:
                R.check_case(case([stmt]))
            self.assertEqual(e.exception.code, code, stmt)

    def test_printer(self):
        p = Printer(["n0", "v0"], "c1_")
        self.assertEqual(p.expr(self.call("n0", "M2", self.f("v0"), self.lit(3))), "c1_n0.M2(c1_v0, 3)")
        lines = Batch([case([self.do("n0", "M7", self.lit(1))])], 1).program()
        for text in ("void M7(short x, int w = 7)", "emit Ev(ns);", "on c0_n0.Ev(short v)", "c0_n1.M2(v, 3);",
                     "Node c0_n0 = { id = 0, peer = c0_n1 };", "return;"):
            self.assertIn(text, lines)


class Sources(test_e1.Provenance):
    def test_sources(self):
        for rules in (RC.RULES, SC.RULES):
            for rid, (source, statement) in rules.items():
                self.assertTrue(statement)
                self.resolve(source)


class Generator(unittest.TestCase):
    def batches(self, n, cases=10):
        for seed in range(n):
            rng = random.Random(seed)
            yield Batch([CallGen(rng).make() for _ in range(cases)], 3)

    def test_semantic_rules_used(self):
        used = set()
        for batch in self.batches(10):
            for c in batch.cases:
                it = Interpreter(c, R.check_case(c), trace=True)
                for k in range(len(c.steps)):
                    it.run_step(k)
                used |= {r for _, r in it.trace}
        missing = set(SC.RULES) - used
        self.assertFalse(missing, missing)

    def test_generated_cases(self):
        for batch in self.batches(5):
            for k, e in enumerate(batch.expected()[:batch.size]):
                if e is None:
                    i, _, col = batch.locate(k)
                    self.assertTrue(batch.cases[i].field(col).special, col)


if __name__ == "__main__":
    unittest.main()
