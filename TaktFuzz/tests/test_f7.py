"""Tests of fragment 7 (out parameters, arrays of instances, handlers of a whole array): hand-computed cases of the
world `cells`, rejections, printer, generator.

Run from TaktFuzz/:  python -m unittest discover -s tests
"""
import random
import sys
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))

from taktfuzz.ast import calls as C                                     # noqa: E402
from taktfuzz.ast import cells as K                                     # noqa: E402
from taktfuzz.ast import refs as R                                      # noqa: E402
from taktfuzz.ast import scalars as A                                   # noqa: E402
from taktfuzz.ast import structs as T                                   # noqa: E402
from taktfuzz.ast import worlds                                         # noqa: E402
from taktfuzz.batch import Batch                                        # noqa: E402
from taktfuzz.generator.cells import CellGen                            # noqa: E402
from taktfuzz.interpreter import values as V                            # noqa: E402
from taktfuzz.interpreter.scalars import Interpreter                    # noqa: E402
from taktfuzz.rules import cells as RK                                  # noqa: E402
from taktfuzz.rules import scalars as RS                                # noqa: E402
from taktfuzz.semantics import cells as SK                              # noqa: E402

import test_e1                                                          # noqa: E402
from test_e1 import Ids                                                 # noqa: E402

W = worlds.CELLS
FIELDS = W.fields() + (A.FieldDecl("v0", "int", 5), A.FieldDecl("v1", "short", -2), A.FieldDecl("v2", "int", 0))


def case(*steps):
    return A.Case(FIELDS, tuple(tuple(s) for s in steps), W.name)


def run(*stmts):
    c = case(list(stmts))
    it = Interpreter(c, RS.check_case(c), trace=True)
    it.run_step(0)
    return it


def val(it, *path):
    return V.read_state(it.state, path)[0]


def cells(it, member):
    return [val(it, "cells", k, member) for k in range(4)]


class HandComputed(unittest.TestCase):
    def setUp(self):
        self.ids = Ids()

    def f(self, name):
        return A.Field(self.ids(), name)

    def lit(self, v):
        return A.Lit(self.ids(), v)

    def cell(self, k):
        return T.Index(self.ids(), self.f("cells"), self.lit(k))

    def mem(self, base, name):
        return T.Member(self.ids(), base, name)

    def call(self, recv, m, *args):
        return C.Call(self.ids(), recv, m, tuple(args))

    def do(self, recv, m, *args):
        return C.CallStmt(self.ids(), self.call(recv, m, *args))

    def out(self, place=None, t="", name=""):
        return K.OutArg(self.ids(), place, t, name)

    def inc(self):
        return T.IncDec(self.ids(), "++", False, self.f("v0"))

    def test_out_writes_the_place_before_the_method_continues(self):
        # old = v writes cells[0].v itself, then v = x; the event sees the final value
        it = run(self.do(self.cell(0), "Set", self.lit(9), self.out(self.mem(self.cell(0), "v"))))
        self.assertEqual(val(it, "cells", 0, "v"), 9)
        self.assertEqual((val(it, "trc"), val(it, "hsum")), (4049, 9))

    def test_out_to_a_field_and_an_effect_argument(self):
        it = run(self.do(self.cell(1), "Set", self.inc(), self.out(self.f("v2"))))
        self.assertEqual((val(it, "v0"), val(it, "v2"), val(it, "cells", 1, "v")), (6, 2, 5))
        self.assertEqual((val(it, "trc"), val(it, "hsum")), (4149, 6))

    def test_out_declaration_in_an_if_condition(self):
        cond = self.call(self.cell(3), "TryTake", self.lit(1), self.out(None, "short", "o"))
        it = run(K.Block(self.ids(), (A.If(self.ids(), cond, (A.Assign(self.ids(), self.f("v1"), self.f("o")),),
                                          ()),)))
        self.assertEqual((val(it, "v1"), val(it, "cells", 3, "v")), (3, 1))

    def test_try_take_false_writes_w(self):
        cond = self.call(self.cell(3), "TryTake", self.lit(100), self.out(self.f("v1")))
        it = run(A.If(self.ids(), cond, (A.Assign(self.ids(), self.f("v0"), self.lit(0)),), ()))
        self.assertEqual((val(it, "v1"), val(it, "v0")), (-7, 5))

    def test_bulk_call_and_both_handlers(self):
        it = run(R.BulkCall(self.ids(), self.f("cells"), "Shift", (self.inc(),)))
        self.assertEqual(cells(it, "v"), [7, 9, 11, 13])
        self.assertEqual(val(it, "v0"), 6)                      # the argument once
        self.assertEqual((val(it, "trc"), val(it, "hsum")), (11151245, 334))   # trc * 100 wraps in int

    def test_foreach_over_instances_aliases_them(self):
        it = run(R.Foreach(self.ids(), "c", "Cell", False, self.f("cells"), (self.do(self.f("c"), "Shift",
                                                                                     self.lit(-1)),)))
        self.assertEqual(cells(it, "v"), [1, 3, 5, 7])

    def test_aggregate_calls_emit(self):
        agg = R.Aggregate(self.ids(), "sum", R.Elem(self.ids(), "cells", "Bump", (self.inc(),)), None)
        it = run(A.Assign(self.ids(), self.f("v2"), agg))
        self.assertEqual((val(it, "v2"), val(it, "v0")), (30, 6))
        self.assertEqual(cells(it, "w"), [5, -5, -5, -12])
        self.assertEqual(val(it, "trc"), 11151245)

    def test_rejections(self):
        ids, f = self.ids, self.f
        cases = [(self.do(self.cell(0), "Set", self.lit(1), f("v2")), "TK4007"),
                 (self.do(self.cell(0), "Set", self.lit(1), self.out(f("v1"))), "TK2001"),
                 (self.do(self.cell(0), "Set", self.lit(1), self.out(None, "short", "o")), "TK2001"),
                 (R.Foreach(ids(), "c", "Cell", True, f("cells"), ()), "TK2019"),
                 (R.BulkCall(ids(), f("cells"), "Bump", (self.lit(1),)), "TK2046")]
        for stmt, code in cases:
            with self.assertRaises(RS.Reject) as e:
                RS.check_case(case([stmt]))
            self.assertEqual(e.exception.code, code, stmt)

    def test_printer(self):
        text = Batch([case([self.do(self.cell(2), "Set", self.lit(30), self.out(None, "int", "o"))])], 1).program()
        for line in ("void Set(int x, out int old)", "on c0_cells[int i].Changed(int x)", "on c0_cells.Changed(int x)",
                     "Cell[4] c0_cells = [{ v = 1, w = 10 }, { v = 2 }, { v = 3 }, { v = 4, w = -7 }];",
                     "c0_cells[2].Set(30, out int o);"):
            self.assertIn(line, text)


class Sources(test_e1.Provenance):
    def test_sources(self):
        for rules in (RK.RULES, SK.RULES):
            for rid, (source, statement) in rules.items():
                self.assertTrue(statement)
                self.resolve(source)


class Generator(unittest.TestCase):
    def batches(self, n, cases=10):
        for seed in range(n):
            rng = random.Random(seed)
            yield Batch([CellGen(rng).make() for _ in range(cases)], 3)

    def test_semantic_rules_used(self):
        used = set()
        for batch in self.batches(10):
            for c in batch.cases:
                it = Interpreter(c, RS.check_case(c), trace=True)
                for k in range(len(c.steps)):
                    it.run_step(k)
                used |= {r for _, r in it.trace}
        missing = set(SK.RULES) - used
        self.assertFalse(missing, missing)

    def test_generated_cases(self):
        for batch in self.batches(5):
            for k, e in enumerate(batch.expected()[:batch.size]):
                if e is None:
                    i, _, col = batch.locate(k)
                    self.assertTrue(batch.cases[i].field(col).special, col)


if __name__ == "__main__":
    unittest.main()
