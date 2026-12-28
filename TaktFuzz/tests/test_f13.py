"""Tests of fragment 13 (the world `banks`): initial values and references of instances in an array, hand-computed cases,
the printer, and the sizes, values and bindings the generator varies.

Run from TaktFuzz/:  python -m unittest discover -s tests
"""
import json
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
from taktfuzz.ast.types import parse                                    # noqa: E402
from taktfuzz.batch import Batch, differences, generate                 # noqa: E402
from taktfuzz.generator.banks import BankGen                            # noqa: E402
from taktfuzz.interpreter import values as V                            # noqa: E402
from taktfuzz.interpreter.scalars import Interpreter                    # noqa: E402
from taktfuzz.rules import scalars as RS                                # noqa: E402

from test_e1 import Ids                                                 # noqa: E402

W = worlds.BANKS


def case(*stmts):
    return A.Case(W.fields() + (A.FieldDecl("v0", "int", 0),), (tuple(stmts),), W.name)


def run(*stmts):
    c = case(*stmts)
    it = Interpreter(c, RS.check_case(c))
    it.run_step(0)
    return it


def val(it, *path):
    return V.read_state(it.state, path)[0]


class HandComputed(unittest.TestCase):
    def setUp(self):
        self.ids = Ids()

    def lit(self, v):
        return A.Lit(self.ids(), v)

    def at(self, name, k):
        return T.Index(self.ids(), A.Field(self.ids(), name), self.lit(k))

    def call(self, name, k, m, *args):
        return C.Call(self.ids(), self.at(name, k), m, tuple(self.lit(a) for a in args))

    def do(self, *a):
        return C.CallStmt(self.ids(), self.call(*a))

    def v0(self, x):
        return A.Assign(self.ids(), A.Field(self.ids(), "v0"), x)

    def test_an_initializer_overrides_the_defaults_of_the_type(self):
        it = run()
        members = ("id", "n", "lo", "u", "on", "m", "w", "gain")
        self.assertEqual([val(it, "slots", 2, m) for m in members], [2, 40, -5, 3000000000, 1, 3, 0x1234, 3])
        self.assertEqual([val(it, "slots", 5, m) for m in members], [0, 7, -5, 3000000000, 1, 3, 0x1234, -2])
        self.assertEqual([val(it, "slots", 5, "sp", m) for m in "ab"], [0, 9])
        self.assertEqual([[val(it, "cnts", k, m) for m in ("n", "v", "k", "nm")] for k in (0, 1)],
                         [[0, 5, 0, "ab"], [0, 0, 0, ""]])

    def test_every_element_has_its_own_reference(self):
        it = run(self.do("slots", 1, "Step", 2), self.do("cnts", 0, "Add", 4))
        self.assertEqual(val(it, "slots", 1, "n"), 46)                      # 40 + 2 * 3
        self.assertEqual([val(it, "wk", k) for k in range(3)], [5, 145, 200])       # 0 + 5, 100 + 46 - 1

    def test_elements_sharing_a_place(self):
        it = run(self.v0(self.call("slots", 4, "Take", 10)))                # slots[0] and slots[4]: sh[0]
        self.assertEqual((val(it, "v0"), val(it, "sh", 0), val(it, "slots", 0, "lim")), (411, 11, 11))

    def test_a_reference_to_a_member_of_another_instance(self):
        it = run(self.do("slots", 5, "Step", 1), A.Assign(self.ids(), T.Member(self.ids(), self.at("cnts", 1), "v"),
                                                          self.lit(8)), self.do("cnts", 1, "Add", 3))
        self.assertEqual(val(it, "slots", 5, "n"), 5)                       # 7 + 1 * -2
        self.assertEqual(val(it, "cnts", 1, "n"), 8)                        # 0 + 5 - 0, then + 3
        self.assertEqual(val(it, "slots", 0, "n"), 48)                      # 40 + 8

    def test_bulk_call_and_aggregate(self):
        total = R.Aggregate(self.ids(), "sum", R.Elem(self.ids(), "slots", "Low", ()), None)
        it = run(R.BulkCall(self.ids(), A.Field(self.ids(), "slots"), "Flip", ()), self.v0(total))
        self.assertEqual([val(it, "slots", k, "lo") for k in range(6)], [-5, -6, -7, -8, -9, -5])
        self.assertEqual([val(it, "slots", k, "sp", "a") for k in (0, 5)], [3, -2])
        self.assertEqual(val(it, "v0"), 5 * 40 + 7 - 40)

    def test_readonly_member(self):
        with self.assertRaises(RS.Reject) as e:
            RS.check_case(case(A.Assign(self.ids(), T.Member(self.ids(), self.at("slots", 0), "gain"), self.lit(1))))
        self.assertEqual((e.exception.code, e.exception.rule), ("TK3014", "R-RO-01"))

    def test_printer(self):
        text = Batch([case()], 1).program()
        for line in ("byte id;", "short lo = -5;", "uint u = 3000000000;", "bool on = true;", "EByte m = EByte.Auto;",
                     "readonly int gain = 3;", "ref int src;", "string[6] nm;",
                     "Cnt[2] c0_cnts = [{ v = 5, nm = \"ab\", p = &c0_wk[0] }, { p = &c0_slots[0].n }];",
                     "{ gain = -2, sp = { b = 9 }, src = &c0_cnts[1].n, lim = &c0_sh[0] }];"):
            self.assertIn(line, text)


class ConstantPair(unittest.TestCase):
    def test_types_that_fit_each_other(self):
        """The wider type, the signed one of two equally wide, in both orders (R-CONV-08)."""
        ids = Ids()
        conv = lambda t, v: A.Convert(ids(), t, A.Lit(ids(), v))                   # noqa: E731
        for x, y, t in (("int", "uint", "int"), ("sbyte", "byte", "sbyte"), ("short", "ushort", "short"),
                        ("short", "uint", "uint"), ("sbyte", "uint", "uint"), ("sbyte", "ushort", "ushort"),
                        ("byte", "short", "short"), ("ushort", "int", "int")):
            for a, b in ((x, y), (y, x)):
                n = A.Binary(ids(), "+", conv(a, 1), conv(b, 2))
                c = case(A.Assign(ids(), A.Field(ids(), "v0"), A.Convert(ids(), "int", n)))
                self.assertEqual((RS.check_case(c)[n.nid].type.name, RS.check_case(c)[n.nid].const), (t, 3), (a, b))

    def test_the_result_must_fit_that_type(self):
        ids = Ids()
        for x, vx, op, y, vy, code in (("int", 713836800, "+", "uint", 1787011200, "TK2004"),
                                       ("ushort", 1, "+", "short", 32767, "TK2004"), ("short", 1, "-", "uint", 2, "TK2004"),
                                       ("int", 1, "-", "uint", 2, None), ("uint", 1, "-", "int", 2, None)):
            n = A.Binary(ids(), op, A.Convert(ids(), x, A.Lit(ids(), vx)), A.Convert(ids(), y, A.Lit(ids(), vy)))
            c = case(A.Assign(ids(), A.Field(ids(), "v0"), A.Convert(ids(), "int", n)))
            if code is None:
                self.assertEqual(RS.check_case(c)[n.nid].const, -1)
                continue
            with self.assertRaises(RS.Reject) as e:
                RS.check_case(c)
            self.assertEqual(e.exception.code, code)


class Generator(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.cases = [BankGen(random.Random(k)).make() for k in range(40)]

    def test_sizes_values_and_bindings(self):
        """One array is large; a member is common to all instances, common to some, different, or never given."""
        large, kinds, shared, inner = set(), set(), 0, 0
        for c in self.cases:
            sizes = [parse(c.field(n).type).n for n in ("slots", "cnts")]
            self.assertTrue(2 <= min(sizes) <= 4 and 6 <= max(sizes) <= 20, sizes)
            large.add(max(sizes))
            for name in ("slots", "cnts"):
                f = c.field(name)
                self.assertEqual(len(f.init), parse(f.type).n)
                if len(f.init) < 6:
                    continue
                for m, t, _ in W.components[parse(f.type).elem.name].members:
                    given = [str(x[m]) for x in f.init if m in x]
                    if worlds.bound(t):
                        self.assertEqual(len(given), len(f.init))
                        shared += len(set(given)) == 1
                        inner += any("." in x for x in given)
                    else:
                        kinds.add((len(given) == len(f.init), min(len(set(given)), 2)))
        self.assertGreaterEqual(len(large), 5)
        self.assertGreaterEqual(kinds, {(True, 1), (True, 2), (False, 0), (False, 2)})
        self.assertGreater(shared, 0)
        self.assertGreater(inner, 0)

    def test_every_method_is_called(self):
        calls = {n.method for c in self.cases for n in A.walk(c.code()) if isinstance(n, (C.Call, R.BulkCall))}
        self.assertEqual(calls & {"Step", "Take", "Flip", "Low", "Add", "Get"},
                         {"Step", "Take", "Flip", "Low", "Add", "Get"})

    def test_ordinary_batches_have_the_world(self):
        self.assertTrue(any(c.world == W.name for k in range(4) for c in generate(900 + k).cases))

    def test_json(self):
        b = Batch(self.cases[:4], 3)
        again = Batch.from_json(json.loads(json.dumps(b.to_json())))
        self.assertEqual(again.program(), b.program())
        self.assertEqual(differences(b.expected(), again.expected()), [])


if __name__ == "__main__":
    unittest.main()
