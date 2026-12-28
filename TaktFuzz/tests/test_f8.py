"""Tests of fragment 8 (configured instances for the optional passes O05, O07, O08, O09 and O11): hand-computed cases of the
world `lamps`, the eager & and | of bools, computed bindings of an input port, locals of a method, rejections,
printer, generator.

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
from taktfuzz.ast import structs as T                                   # noqa: E402
from taktfuzz.ast import worlds                                         # noqa: E402
from taktfuzz.batch import Batch                                        # noqa: E402
from taktfuzz.generator.lamps import LampGen                            # noqa: E402
from taktfuzz.interpreter import values as V                            # noqa: E402
from taktfuzz.interpreter.scalars import Interpreter                    # noqa: E402
from taktfuzz.printer.scalars import Printer                            # noqa: E402
from taktfuzz.rules import lamps as RL                                  # noqa: E402
from taktfuzz.rules import scalars as RS                                # noqa: E402
from taktfuzz.semantics import lamps as SL                              # noqa: E402

import test_e1                                                          # noqa: E402
from test_e1 import Ids                                                 # noqa: E402

W = worlds.LAMPS
FIELDS = W.fields() + (A.FieldDecl("v0", "int", 5), A.FieldDecl("v2", "int", 0), A.FieldDecl("k", "bool", 0))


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

    def mem(self, base, name):
        return T.Member(self.ids(), base, name)

    def call(self, recv, m, *args):
        return C.Call(self.ids(), self.f(recv), m, tuple(args))

    def do(self, recv, m, *args):
        return C.CallStmt(self.ids(), self.call(recv, m, *args))

    def set(self, target, value):
        return A.Assign(self.ids(), target, value)

    def test_readonly_configuration_chooses_the_branch(self):
        it = run(self.do("l0", "Run"), self.do("l1", "Run"))
        self.assertEqual([val(it, "l0", m) for m in ("n", "acc", "on", "tr")], [5, 0, 0, 12])
        self.assertEqual([val(it, "l1", m) for m in ("n", "acc", "on", "tr")], [0, 2, 1, 11])

    def test_setter_called_by_the_instance(self):
        it = run(self.do("l1", "Tune"), self.do("l0", "Tune"))
        self.assertEqual((val(it, "l1", "n"), val(it, "l1", "acc")), (-2, -1))     # mode 2: acc * 2, then Set
        self.assertEqual((val(it, "l0", "n"), val(it, "l0", "acc")), (5, -1))

    def test_port_written_from_the_program_is_the_bound_field(self):
        it = run(self.set(self.mem(self.f("l2"), "src"), self.lit(9)), self.do("l0", "Run"))
        self.assertEqual((val(it, "s0"), val(it, "l0", "n")), (9, 9))             # l0 and l2 share s0

    def test_bit_accesses_through_the_struct_port(self):
        it = run(self.do("l2", "Mark"))
        self.assertEqual([val(it, "qa", 1, m) for m in ("n", "a", "b", "c")], [5, 1, 0, 0])
        self.assertEqual([val(it, "qa", 0, m) for m in ("n", "a", "b", "c")], [0, 0, 0, 0])

    def test_input_port_reads_a_constant_or_the_field(self):
        it = run(self.set(self.mem(self.f("l0"), "on"), A.BoolLit(self.ids(), True)), self.do("l0", "Gate"),
                 self.set(self.mem(self.f("l1"), "n"), self.lit(7)), self.do("l1", "Gate"),
                 self.set(self.f("b0"), A.BoolLit(self.ids(), False)), self.do("l1", "Gate"))
        self.assertEqual((val(it, "l0", "on"), val(it, "l0", "acc")), (0, 1))       # en = false
        self.assertEqual(val(it, "l1", "acc"), 8)                                   # en = b0: true, then false

    def test_computed_bindings_read_the_fields_at_every_read(self):
        it = run(self.do("l0", "Pulse"), self.do("l1", "Pulse"),
                 self.set(self.f("b1"), A.BoolLit(self.ids(), True)), self.do("l1", "Pulse"), self.do("l2", "Pulse"))
        self.assertEqual((val(it, "l0", "n"), val(it, "l0", "acc")), (1, 0))       # b0 | b1
        self.assertEqual((val(it, "l1", "n"), val(it, "l1", "acc")), (1, -1))      # b0 & b1: false, then true
        self.assertEqual((val(it, "l2", "n"), val(it, "l2", "acc")), (1, 0))

    def test_locals_with_repeated_subexpressions(self):
        it = run(self.set(self.f("v2"), self.call("l0", "Mix", self.lit(6), self.lit(3))))
        # a = 6, c = 3: s = 81, d = 9 - 5 = 4, h = !on & !on
        self.assertEqual([val(it, "l0", m) for m in ("n", "acc", "on")], [85, 2, 1])
        self.assertEqual(val(it, "v2"), 77)

    def test_getters_in_an_expression(self):
        add = A.Binary(self.ids(), "+", self.call("l0", "Scale", self.lit(4)), self.call("l1", "Peek"))
        it = run(self.do("l1", "Run"), self.set(self.f("v2"), add))
        self.assertEqual(val(it, "v2"), 6)                                          # 0 * 3 + 4, 2 - 0

    def test_eager_and_runs_both_sides(self):
        inc = T.IncDec(self.ids(), "++", False, self.f("v0"))
        right = A.Compare(self.ids(), ">", inc, self.lit(0))
        for op, v0 in (("&", 6), ("&&", 5), ("|", 6)):
            it = run(self.set(self.f("k"), A.Logic(self.ids(), op, self.f("k"), right)))
            self.assertEqual(val(it, "v0"), v0, op)
            self.assertEqual(val(it, "k"), int(op == "|"), op)

    def test_constant_eager_and(self):
        x = A.Logic(self.ids(), "&", A.BoolLit(self.ids(), True), A.BoolLit(self.ids(), False))
        c = case([self.set(self.f("k"), x)])
        self.assertEqual(RS.check_case(c)[x.nid].const, 0)

    def test_rejections(self):
        cases = [self.set(self.mem(self.f("l0"), "auto"), A.BoolLit(self.ids(), True)),
                 self.set(self.mem(self.f("l1"), "en"), A.BoolLit(self.ids(), True)),
                 A.Compound(self.ids(), self.mem(self.f("l2"), "mode"), "+", self.lit(1))]
        for stmt in cases:
            with self.assertRaises(RS.Reject) as e:
                RS.check_case(case([stmt]))
            self.assertEqual((e.exception.code, e.exception.rule), ("TK3014", "R-RO-01"), stmt)

    def test_printer(self):
        text = Batch([case([self.do("l2", "Mark")])], 1).program()
        for line in ("struct Q", "readonly bool auto = false;", "readonly int mode = 0;", "in bool en;",
                     "Lamp c0_l0 = { id = 0, src = &c0_s0, q = &c0_q0, en = false, lv = c0_b0 | c0_b1 };",
                     "Lamp c0_l1 = { id = 1, auto = true, mode = 2, src = &c0_s1, q = &c0_q1, en = c0_b0, "
                     "lv = c0_b0 & c0_b1 };",
                     "Lamp c0_l2 = { id = 2, src = &c0_s0, q = &c0_qa[1], en = false, lv = c0_b0 | c0_b1 };",
                     "on = on & en;", "c0_l2.Mark();",
                     "int s = ((a + c) * (a + c));", "bool h = (g & (!on));"):
            self.assertIn(line, text)
        self.assertEqual(Printer().expr(A.Logic(1, "|", self.f("k"), self.f("k"))), "(k | k)")


class Sources(test_e1.Provenance):
    def test_sources(self):
        for rules in (RL.RULES, SL.RULES):
            for rid, (source, statement) in rules.items():
                self.assertTrue(statement)
                self.resolve(source)


class Generator(unittest.TestCase):
    def batches(self, n, cases=10):
        for seed in range(n):
            rng = random.Random(seed)
            yield Batch([LampGen(rng).make() for _ in range(cases)], 3)

    def test_semantic_rules_used(self):
        used = set()
        for batch in self.batches(5):
            for c in batch.cases:
                it = Interpreter(c, RS.check_case(c), trace=True)
                for k in range(len(c.steps)):
                    it.run_step(k)
                used |= {r for _, r in it.trace}
        missing = set(SL.RULES) - used
        self.assertFalse(missing, missing)

    def test_generated_cases(self):
        for batch in self.batches(5):
            for k, e in enumerate(batch.expected()[:batch.size]):
                if e is None:
                    i, _, col = batch.locate(k)
                    self.assertTrue(batch.cases[i].field(col).special, col)

    def test_shapes_for_the_passes(self):
        """The steps call every method the program may call, the getters, and write the port."""
        calls, ports, eager = set(), 0, 0
        for batch in self.batches(5):
            for c in batch.cases:
                for n in A.walk(c.steps):
                    if isinstance(n, C.Call):
                        calls.add(n.method)
                    if isinstance(n, (A.Assign, A.Compound)) and isinstance(n.target, T.Member) \
                            and n.target.name == "src":
                        ports += 1
                    if isinstance(n, A.Logic) and n.op in ("&", "|"):
                        eager += 1
        self.assertEqual(calls, {"Run", "Tune", "Mark", "Gate", "Pulse", "Scale", "Mix", "Peek",
                                 "Seek", "Pick", "Drain"})
        self.assertGreater(ports, 0)
        self.assertGreater(eager, 0)


if __name__ == "__main__":
    unittest.main()
