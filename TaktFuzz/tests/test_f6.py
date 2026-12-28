"""Tests of fragment 6 (references, interfaces, foreach, aggregates, bulk calls): hand-computed cases of the world
`units`, rejections, printer, generator.

Run from TaktFuzz/:  python -m unittest discover -s tests
"""
import random
import sys
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))

from taktfuzz.ast import calls as C                                     # noqa: E402
from taktfuzz.ast import refs as R                                      # noqa: E402
from taktfuzz.ast import scalars as A                                   # noqa: E402
from taktfuzz.ast import structs as T                                   # noqa: E402
from taktfuzz.ast import worlds                                         # noqa: E402
from taktfuzz.batch import Batch                                        # noqa: E402
from taktfuzz.generator.refs import RefGen                              # noqa: E402
from taktfuzz.interpreter import values as V                            # noqa: E402
from taktfuzz.interpreter.scalars import Interpreter                    # noqa: E402
from taktfuzz.rules import refs as RR                                   # noqa: E402
from taktfuzz.rules import scalars as RS                                # noqa: E402
from taktfuzz.semantics import refs as SR                               # noqa: E402

import test_e1                                                          # noqa: E402
from test_e1 import Ids                                                 # noqa: E402

W = worlds.UNITS
FIELDS = W.fields() + (A.FieldDecl("v0", "int", 5), A.FieldDecl("v1", "short", -2))


def case(*steps):
    return A.Case(FIELDS, tuple(tuple(s) for s in steps), W.name)


def run(*stmts):
    c = case(list(stmts))
    it = Interpreter(c, RS.check_case(c), trace=True)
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

    def at(self, name, k):
        return T.Index(self.ids(), self.f(name), self.lit(k))

    def mem(self, base, name):
        return T.Member(self.ids(), base, name)

    def call(self, recv, m, *args):
        return C.Call(self.ids(), recv, m, tuple(args))

    def do(self, recv, m, *args):
        return C.CallStmt(self.ids(), self.call(recv, m, *args))

    def agg(self, op, proj, empty=None):
        return R.Aggregate(self.ids(), op, proj, empty)

    def elem(self, source, member, args=None):
        return R.Elem(self.ids(), source, member, args)

    def test_an_aggregate_inside_an_argument_runs_once(self):
        """avg(dv.Peek(count(dv.Peek(--v0) < 100))): the arguments of the inner one are evaluated once."""
        dec = T.IncDec(self.ids(), "--", True, self.f("v0"))
        inner = self.agg("count", A.Compare(self.ids(), "<", self.elem("dv", "Peek", (dec,)), self.lit(100)))
        it = run(A.Assign(self.ids(), self.f("tr"), self.agg("sum", self.elem("dv", "Peek", (inner,)))))
        self.assertEqual(val(it, "v0"), 4)
        self.assertEqual(val(it, "tr"), (5 + 2) + (0 - 2))              # acc.v + 2, u1.ni - 2

    def set(self, target, value):
        return A.Assign(self.ids(), target, value)

    def test_ref_parameter_writes_the_callers_struct(self):
        it = run(self.do(self.f("u1"), "M5", R.RefArg(self.ids(), self.f("p0"))))
        self.assertEqual((val(it, "p0", "a"), val(it, "p0", "b")), (4, 5))
        self.assertEqual(val(it, "tr"), 51)

    def test_writes_through_reference_members(self):
        it = run(self.do(self.f("u1"), "M7", self.lit(4)), self.do(self.f("u2"), "M7", self.lit(3)))
        self.assertEqual(val(it, "arr", 1), 0)                  # u1.rs -> arr[1]: -2 * 2 + 4
        self.assertEqual(val(it, "pa", 1, "a"), -7)             # u1.rp -> pa[1]
        self.assertEqual(val(it, "s0"), 21)                     # u2.rs -> s0: 9 * 2 + 3
        self.assertEqual(val(it, "u0", "sp", "a"), 21)          # u2.rp -> u0.sp
        self.assertEqual(val(it, "tr"), 6667)                   # one trace shared through `ref int tr`

    def test_bulk_call_on_shared_instances(self):
        it = run(R.BulkCall(self.ids(), self.f("vals"), "Add", (self.lit(1),)))
        self.assertEqual((val(it, "u0", "ni"), val(it, "acc", "v"), val(it, "u2", "ni")), (4, 11, -4))
        self.assertEqual(val(it, "tr"), 75857775)

    def test_arguments_once_also_for_an_empty_array(self):
        inc = lambda: T.IncDec(self.ids(), "++", False, self.f("v0"))   # noqa: E731
        it = run(R.BulkCall(self.ids(), self.f("nil"), "Add", (inc(),)),
                 R.BulkCall(self.ids(), self.f("dv"), "Add", (inc(),)))
        self.assertEqual(val(it, "v0"), 7)
        self.assertEqual(val(it, "acc", "v"), 16)               # 5 * 2 + 6

    def test_aggregates(self):
        it = run(self.set(self.f("v0"), self.agg("sum", A.Binary(self.ids(), "*", self.elem("pa", "b"),
                                                                    self.lit(1000)))),
                 self.set(self.mem(self.f("p0"), "a"), self.agg("max", self.elem("vals", "Peek", (self.lit(5),)))),
                 self.set(self.f("v1"), A.Convert(self.ids(), "short",
                                                  self.agg("min", self.elem("nil", "Get", ()), self.f("v1")))),
                 self.set(self.mem(self.f("p0"), "c"),
                          A.Convert(self.ids(), "float", self.agg("avg", self.elem("pa", "a")))))
        self.assertEqual(val(it, "v0"), 2000)
        self.assertEqual(val(it, "p0", "a"), 10)                # acc.Peek(5) = 10 is the largest
        self.assertEqual(val(it, "v1"), -2)                     # empty: only for an empty array
        self.assertEqual(val(it, "p0", "c"), -3.0)
        self.assertEqual(val(it, "tr"), 0)                      # Peek does not log, nil has no element

    def test_count_walks_all_and_any_stops(self):
        gt = lambda k: A.Compare(self.ids(), ">", self.elem("vals", "Get", ()), self.lit(k))  # noqa: E731
        it = run(self.set(self.f("v0"), self.agg("count", gt(0))))
        self.assertEqual((val(it, "v0"), val(it, "tr")), (3, 70807270))
        it = run(A.If(self.ids(), self.agg("any", gt(3)), (self.set(self.f("v0"), self.lit(1)),), ()))
        self.assertEqual((val(it, "v0"), val(it, "tr")), (1, 7080))

    def test_foreach_copies_an_element_when_reached(self):
        body = (self.set(self.mem(self.at("pa", 1), "a"), A.Binary(self.ids(), "+", self.mem(self.f("q"), "a"),
                                                                    self.lit(100))),
                self.set(self.f("v0"), self.mem(self.f("q"), "a")))
        it = run(R.Foreach(self.ids(), "q", "P", False, self.f("pa"), body))
        self.assertEqual((val(it, "pa", 1, "a"), val(it, "v0")), (201, 101))

    def test_local_references(self):
        it = run(R.RefLocal(self.ids(), "r", "short", R.AddrOf(self.ids(), self.at("arr", 2)),
                            (A.Compound(self.ids(), self.f("r"), "*", self.lit(3)),)),
                 R.RefLocal(self.ids(), "z", "IVal", self.at("vals", 3),
                            (self.do(self.f("z"), "Add", self.lit(10)),)))
        self.assertEqual(val(it, "arr", 2), 21)
        self.assertEqual(val(it, "u0", "ni"), 12)               # vals[3] is u0

    def test_rejections(self):
        ids, f = self.ids, self.f
        cases = [
            (R.Foreach(ids(), "q", "P", False, f("pa"), (self.set(self.mem(f("q"), "a"), self.lit(1)),)), "TK3002"),
            (R.Foreach(ids(), "q", "P", True, f("pa"), ()), "TK2019"),
            (self.set(f("v0"), A.Convert(ids(), "int", self.agg("avg", self.elem("dv", "Get", ())))), "TK2047"),
            (self.set(f("v0"), self.elem("pa", "a")), "MODEL"),
            (self.do(f("u0"), "M5", f("p0")), "TK4007"),
            (self.do(f("u0"), "M5", R.RefArg(ids(), f("s0"))), "TK2001"),
            (R.RefLocal(ids(), "r", "int", R.AddrOf(ids(), f("s0")), ()), "TK3004"),   # ref. 5.3, diagnostics.md
            (R.BulkCall(ids(), f("vals"), "Get", ()), "TK2046"),
        ]
        for stmt, code in cases:
            with self.assertRaises(RS.Reject) as e:
                RS.check_case(case([stmt]))
            self.assertEqual(e.exception.code, code, stmt)

    def test_printer(self):
        text = Batch([case([R.BulkCall(self.ids(), self.f("dv"), "Add", (self.lit(1),))])], 1).program()
        for line in ("interface IVal", "type Unit : IVal", "ref Unit peer;", "void M5(ref P q)",
                     "Unit c0_u0 = { id = 0, ni = 2, tr = &c0_tr, peer = c0_u1, rs = &c0_arr[1], rp = &c0_p0 };",
                     "ref IVal[4] c0_vals = [&c0_u0, &c0_acc, &c0_u2, &c0_u0];", "ref IVal[] c0_nil = [];",
                     "c0_dv.Add(1);"):
            self.assertIn(line, text)


class Sources(test_e1.Provenance):
    def test_sources(self):
        for rules in (RR.RULES, SR.RULES):
            for rid, (source, statement) in rules.items():
                self.assertTrue(statement)
                self.resolve(source)


class Generator(unittest.TestCase):
    def batches(self, n, cases=10):
        for seed in range(n):
            rng = random.Random(seed)
            yield Batch([RefGen(rng).make() for _ in range(cases)], 3)

    def test_semantic_rules_used(self):
        used = set()
        for batch in self.batches(10):
            for c in batch.cases:
                it = Interpreter(c, RS.check_case(c), trace=True)
                for k in range(len(c.steps)):
                    it.run_step(k)
                used |= {r for _, r in it.trace}
        missing = set(SR.RULES) - used
        self.assertFalse(missing, missing)

    def test_generated_cases(self):
        for batch in self.batches(5):
            for k, e in enumerate(batch.expected()[:batch.size]):
                if e is None:
                    i, _, col = batch.locate(k)
                    self.assertTrue(batch.cases[i].field(col).special, col)


if __name__ == "__main__":
    unittest.main()
