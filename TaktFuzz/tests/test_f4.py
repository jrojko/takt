"""Tests of fragment 4 (structs, arrays, ?:, ++ and --, multiple assignment): hand-computed cases from the
reference manual, rejections, printer, generator.

Run from TaktFuzz/:  python -m unittest discover -s tests
"""
import random
import sys
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))

from taktfuzz.ast import scalars as A                                   # noqa: E402
from taktfuzz.ast import structs as T                                   # noqa: E402
from taktfuzz.batch import Batch                                        # noqa: E402
from taktfuzz.generator.structs import StructGen                        # noqa: E402
from taktfuzz.interpreter import values as V                            # noqa: E402
from taktfuzz.interpreter.scalars import Interpreter                    # noqa: E402
from taktfuzz.printer.scalars import Printer, field_decl                # noqa: E402
from taktfuzz.rules import scalars as R                                 # noqa: E402
from taktfuzz.rules import structs as RS                                # noqa: E402
from taktfuzz.semantics import structs as SS                            # noqa: E402

import test_e1                                                          # noqa: E402
from test_e1 import Ids, case_of                                        # noqa: E402

FIELDS = [("p", "P", {"a": 7, "c": "0.5"}), ("q", "P", {}), ("pa", "P[2]", [{"a": 1}, {"a": 2, "b": -3}]),
          ("arr", "int[4]", [10, 20, 30, 40]), ("i", "int", 1), ("j", "int", 5), ("b", "byte", 255),
          ("s", "int", 0), ("f", "float", "1.5"), ("k", "bool", 0)]


def run(*stmts, fields=FIELDS):
    c = case_of(fields, list(stmts))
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

    def at(self, name, k):
        return T.Index(self.ids(), self.f(name), A.Lit(self.ids(), k))

    def m(self, base, name):
        return T.Member(self.ids(), base, name)

    def test_initializers(self):
        it = run()
        self.assertEqual([val(it, "p", x) for x in "abc"], [7, 0, 0.5])      # 3.7: only named members change
        self.assertEqual([val(it, "pa", 1, x) for x in "ab"], [2, -3])
        self.assertEqual(val(it, "arr", 2), 30)

    def test_struct_copy_is_a_value(self):
        it = run(A.Assign(self.ids(), self.f("q"), self.f("p")),               # q = p copies (3.7)
                 A.Assign(self.ids(), self.m(self.f("p"), "a"), A.Lit(self.ids(), 99)),
                 A.Assign(self.ids(), self.at("pa", 0), self.f("q")))
        self.assertEqual(val(it, "q", "a"), 7)
        self.assertEqual(val(it, "p", "a"), 99)
        self.assertEqual(val(it, "pa", 0, "c"), 0.5)

    def test_address_before_value(self):
        # 7.8: in a[i] = i++ the element is chosen by the original i
        it = run(A.Assign(self.ids(), T.Index(self.ids(), self.f("arr"), self.f("i")),
                          T.IncDec(self.ids(), "++", False, self.f("i"))))
        self.assertEqual(val(it, "arr", 1), 1)
        self.assertEqual(val(it, "i"), 2)

    def test_incdec(self):
        it = run(T.IncDec(self.ids(), "++", False, self.f("b")),                # byte 255 + 1 stores 0
                 A.Assign(self.ids(), self.f("s"), T.IncDec(self.ids(), "--", True, self.f("j"))),
                 A.Assign(self.ids(), self.f("i"), T.IncDec(self.ids(), "++", False, self.at("arr", 3))),
                 T.IncDec(self.ids(), "++", True, self.f("f")))
        self.assertEqual(val(it, "b"), 0)
        self.assertEqual((val(it, "s"), val(it, "j")), (4, 4))                  # prefix: the new value
        self.assertEqual((val(it, "i"), val(it, "arr", 3)), (40, 41))           # postfix: the original one
        self.assertEqual(val(it, "f"), 2.5)

    def test_ternary_runs_one_branch(self):
        it = run(A.Assign(self.ids(), self.f("s"),
                          T.Ternary(self.ids(), self.f("k"), T.IncDec(self.ids(), "++", False, self.f("i")),
                                    A.Binary(self.ids(), "+", self.f("j"), self.f("j")))))
        self.assertEqual((val(it, "s"), val(it, "i")), (10, 1))                 # i++ did not run (D-055)

    def test_tuple_assignment(self):
        # 7.9: (a, b) = (b, a) swaps; addresses first, then the values, then the stores in order
        it = run(T.TupleAssign(self.ids(), (self.f("i"), self.f("j")), (self.f("j"), self.f("i"))),
                 T.TupleAssign(self.ids(), (T.Index(self.ids(), self.f("arr"), self.f("j")), self.f("j")),
                               (A.Lit(self.ids(), 7), A.Lit(self.ids(), 0))))
        self.assertEqual(val(it, "i"), 5)
        self.assertEqual(val(it, "j"), 0)
        self.assertEqual(val(it, "arr", 1), 7)                                  # the element of the original j
        self.assertEqual(val(it, "arr", 0), 10)

    def test_tuple_struct_values_are_copied_first(self):
        # 7.9: struct values go through temporaries, so q gets p from before p.a is written
        it = run(T.TupleAssign(self.ids(), (self.m(self.f("p"), "a"), self.f("q")),
                               (A.Lit(self.ids(), 1), self.f("p"))))
        self.assertEqual((val(it, "p", "a"), val(it, "q", "a")), (1, 7))

    def test_tuple_member_address_survives_struct_store(self):
        # the address of q.c is fixed before q is overwritten; then q.c is written into the new q (13-14485)
        it = run(T.TupleAssign(self.ids(), (self.f("q"), self.m(self.f("q"), "c")),
                               (self.f("p"), self.f("f"))))
        self.assertEqual((val(it, "q", "a"), val(it, "q", "c")), (7, 1.5))

    def test_rejections(self):
        ids, f = self.ids, self.f
        cases = [(A.Assign(ids(), f("arr"), f("arr")), "TK2008"),
                 (A.Assign(ids(), f("k"), A.Compare(ids(), "==", f("p"), f("q"))), "TK2002"),
                 (A.Assign(ids(), f("q"), T.Ternary(ids(), f("k"), f("p"), f("q"))), "TK2032"),
                 (A.Assign(ids(), f("s"), self.at("arr", 4)), "TK2018"),
                 (A.Assign(ids(), f("s"), self.m(f("p"), "z")), "TK1007"),
                 (T.TupleAssign(ids(), (f("i"), f("i")), (f("j"), f("j"))), "TK2087"),
                 (T.TupleAssign(ids(), (f("i"),), (f("j"),)), "TK2085"),
                 (T.TupleAssign(ids(), (f("b"), f("i")), (f("i"), f("j"))), "TK2001"),
                 (T.IncDec(ids(), "++", True, f("k")), "TK2003"),        # unary operator (diagnostics.md)
                 (A.Assign(ids(), f("b"), T.Ternary(ids(), f("k"), f("i"), f("j"))), "TK2001"),
                 (A.Assign(ids(), f("s"), T.Ternary(ids(), f("k"), A.Lit(ids(), 1), A.Lit(ids(), 2))), "MODEL")]
        for stmt, code in cases:
            with self.assertRaises(R.Reject) as e:
                R.check_case(case_of(FIELDS, [stmt]))
            self.assertEqual(e.exception.code, code, stmt)

    def test_duplicate_targets_compare_constant_indices_by_value(self):
        """Finding 165-18637: arr[(-1) & 1] and arr[3 & 1] are the same element for the compiler (TK2087)."""
        ids, f = self.ids, self.f
        lit = lambda v: A.Lit(ids(), v)                                  # noqa: E731
        at = lambda name, index: T.Index(ids(), f(name), index)          # noqa: E731
        masked = lambda e: A.Binary(ids(), "&", e, lit(1))               # noqa: E731
        same = [(at("arr", masked(A.Neg(ids(), lit(1)))), at("arr", masked(lit(3)))),
                (self.m(at("pa", A.Binary(ids(), "+", lit(0), lit(1))), "a"), self.m(at("pa", lit(1)), "a")),
                (at("arr", A.Binary(ids(), "&", f("i"), lit(3))), at("arr", A.Binary(ids(), "&", f("i"), lit(3))))]
        for x, y in same:
            with self.assertRaises(R.Reject) as e:
                R.check_case(case_of(FIELDS, [T.TupleAssign(ids(), (x, y), (f("s"), f("s")))]))
            self.assertEqual(e.exception.code, "TK2087")
        different = [(at("arr", lit(1)), at("arr", lit(2))),
                     (at("arr", A.Binary(ids(), "&", f("i"), lit(3))), at("arr", A.Binary(ids(), "&", f("j"), lit(3)))),
                     (self.m(at("pa", lit(1)), "a"), self.m(at("pa", lit(1)), "b"))]
        for x, y in different:
            R.check_case(case_of(FIELDS, [T.TupleAssign(ids(), (x, y), (lit(1), lit(2)))]))

    def test_printer(self):
        e = T.Ternary(self.ids(), self.f("k"), T.IncDec(self.ids(), "++", False, self.m(self.at("pa", 1), "a")),
                      T.Index(self.ids(), self.f("arr"), A.Binary(self.ids(), "&", self.f("i"), A.Lit(self.ids(), 3))))
        self.assertEqual(Printer().expr(e), "(k ? (pa[1].a++) : arr[i & 3])")    # redundant parentheses are partly left out
        s = T.TupleAssign(self.ids(), (self.f("i"), self.f("j")), (self.f("j"), self.f("i")))
        self.assertEqual(Printer().stmt(s, ""), ["(i, j) = (j, i);"])
        c = case_of(FIELDS, [])
        self.assertEqual(field_decl(c.fields[0]), "P p = { a = 7, c = 0.5 };")
        self.assertEqual(field_decl(c.fields[2]), "P[2] pa = [{ a = 1 }, { a = 2, b = -3 }];")


class Sources(test_e1.Provenance):
    def test_sources(self):
        for rules in (RS.RULES, SS.RULES):
            for rid, (source, statement) in rules.items():
                self.assertTrue(statement)
                self.resolve(source)


class Generator(unittest.TestCase):
    def batches(self, n, cases=10):
        for seed in range(n):
            rng = random.Random(seed)
            yield Batch([StructGen(rng).make() for _ in range(cases)], 3)

    def test_semantic_rules_used(self):
        used = set()
        for batch in self.batches(20):
            for case in batch.cases:
                it = Interpreter(case, R.check_case(case), trace=True)
                for k in range(len(case.steps)):
                    it.run_step(k)
                used |= {r for _, r in it.trace}
        missing = set(SS.RULES) - used
        self.assertFalse(missing, missing)

    def test_generated_cases(self):
        for batch in self.batches(10):
            for k, e in enumerate(batch.expected()[:batch.size]):
                if e is None:
                    i, _, col = batch.locate(k)
                    self.assertTrue(batch.cases[i].field(col).special, col)

    def test_constructs_present(self):
        text = next(self.batches(1, 20)).program()
        for token in ("struct P", "P[2]", "short[4]", " ? ", "++", ") = (", "].a"):
            self.assertIn(token, text)


if __name__ == "__main__":
    unittest.main()
