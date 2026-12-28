"""Tests of fragment 3 (strings): formats, hand-computed cases from the reference manual, rejections, generator.

Run from TaktFuzz/:  python -m unittest discover -s tests
"""
import random
import sys
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))

from taktfuzz.ast import reals as RA                                    # noqa: E402
from taktfuzz.ast import scalars as A                                   # noqa: E402
from taktfuzz.ast import strings as T                                   # noqa: E402
from taktfuzz.batch import generate                                     # noqa: E402
from taktfuzz.interpreter.scalars import Interpreter, TD                # noqa: E402
from taktfuzz.printer.scalars import Printer                            # noqa: E402
from taktfuzz.rules import scalars as R                                 # noqa: E402
from taktfuzz.rules import strings as RS                                # noqa: E402
from taktfuzz.semantics import strings as SS                            # noqa: E402

import test_e1                                                          # noqa: E402
from test_e1 import Ids, case_of                                        # noqa: E402


def run(fields, *stmts):
    c = case_of(fields, list(stmts))
    it = Interpreter(c, R.check_case(c), trace=True)
    it.run_step(0)
    return it


class Formats(unittest.TestCase):
    """ch. 5, point 2: F by Decimal and by integer arithmetic on the exact fraction agree."""

    def test_fixed(self):
        rng = random.Random(5)
        values = [0.0, -0.0, 0.5, 1.5, 2.5, -2.5, 0.045, 1.005, 2.675, -0.4, -0.5, 4294967294.5, 4294967295.0,
                  0.1, 1e-10, 123.456, 999.9995]
        values += [rng.uniform(-1e6, 1e6) for _ in range(3000)]
        values += [rng.randint(0, 999) + rng.randint(0, 10 ** 6) / 10 ** 6 + 5e-7 for _ in range(2000)]
        for v in values:
            for d in range(10):
                self.assertEqual(SS.fixed(v, d), SS.fixed_ints(v, d), (v, d))

    def test_fixed_examples(self):
        self.assertEqual(SS.fixed(0.045, 2), "0.04")           # the binary value lies below the half (X06)
        self.assertEqual(SS.fixed(2.5, 0), "3")                # away from zero
        self.assertEqual(SS.fixed(-2.5, 0), "-3")
        self.assertEqual(SS.fixed(-0.4, 0), "0")               # no minus before zero
        self.assertEqual(SS.fixed(0.10000000149011612, 9), "0.100000001")   # float 0.1 shows its binary value
        self.assertEqual(SS.fixed(1.0, 3), "1.000")
        self.assertIsNone(SS.fixed(4294967295.0, 1))           # SCNV: defined by the target
        self.assertIsNone(SS.fixed(float("nan"), 1))
        self.assertEqual(SS.decimal(-7, 3), "-007")
        self.assertEqual(SS.decimal(1234, 2), "1234")


class HandComputed(unittest.TestCase):
    def test_manual_examples(self):
        """3.5 and the table of the methods: text = "ABCDE"."""
        s = "ABCDE"
        self.assertEqual(SS.method("IndexOf", s, ["C"]), 2)
        self.assertEqual(SS.method("IndexOf", s, ["X"]), -1)
        self.assertEqual(SS.method("Substring", s, [1, 3]), "BCD")
        self.assertEqual(SS.method("Replace", s, [0, 2, "xy"]), "xyCDE")
        self.assertEqual(SS.method("Insert", SS.method("Left", s, [10]), [0, "ID:"]), "ID:ABCDE")

    def test_clamping(self):
        s = "ABCDE"
        self.assertEqual(SS.method("Left", s, [-3]), "")                # a negative run-time value is 0
        self.assertEqual(SS.method("Right", s, [99]), "ABCDE")          # count limited to Length
        self.assertEqual(SS.method("Right", s, [2]), "DE")
        self.assertEqual(SS.method("Insert", s, [99, "x"]), "ABCDEx")   # past the end appends
        self.assertEqual(SS.method("Replace", s, [99, 2, "x"]), "ABCDEx")
        self.assertEqual(SS.method("Substring", s, [99, 2]), "")
        self.assertEqual(SS.method("Remove", s, [99, 2]), "ABCDE")
        self.assertEqual(SS.method("Remove", s, [1, 99]), "A")          # count limited to the rest
        self.assertEqual(SS.method("Substring", s, [2, -1]), "")
        self.assertEqual(SS.method("Left", s, [4294967295]), "ABCDE")   # uint above int is a large value
        self.assertEqual(SS.method("IndexOf", "", [""]), 0)             # an empty searched text
        self.assertEqual([SS.method(m, "", [""]) for m in ("Contains", "StartsWith", "EndsWith")], [1, 1, 1])
        self.assertEqual(len(SS.method("Insert", "a" * 200, [0, "b" * 100])), 255)

    def test_statements(self):
        ids = Ids()
        f = lambda n: A.Field(ids(), n)                                     # noqa: E731
        lit = lambda v: T.StrLit(ids(), v)                                  # noqa: E731
        it = run([("s", "string[4]", "ab"), ("t", "string[8]", "xyz"), ("u", "string[8]", ""), ("w", "string[8]", ""),
                  ("n", "int", 0), ("i", "short", -2), ("k", "uint", 3), ("b", "bool", 0)],
                 A.Assign(ids(), f("u"), A.Binary(ids(), "+", f("t"), lit("12345"))),       # truncated to 8
                 A.Compound(ids(), f("s"), "+", f("s")),                                     # abab
                 A.Assign(ids(), f("w"), T.StrMethod(ids(), "Substring", f("t"), (f("i"), f("k")))),
                 A.Assign(ids(), f("n"), T.StrProp(ids(), "FreeSpace", f("s"))),
                 A.Assign(ids(), f("b"), A.Compare(ids(), "<", f("t"), f("u"))))
        st = {k: v[0] for k, v in it.state.items()}
        self.assertEqual(st["u"], "xyz12345")
        self.assertEqual(st["s"], "abab")
        self.assertEqual(st["w"], "xyz")                                  # start -2 -> 0, count 3
        self.assertEqual(st["n"], 0)
        self.assertEqual(st["b"], 1)                                      # "xyz" < "xyz12345"

    def test_interpolation(self):
        ids = Ids()
        f = lambda n: A.Field(ids(), n)                                     # noqa: E731
        hole = lambda pre, x, fmt="": T.Hole(ids(), pre, x, fmt)            # noqa: E731
        it = run([("u", "string[32]", ""), ("v", "string[32]", ""), ("x", "string[32]", ""), ("i", "int", -7),
                  ("k", "uint", 4294967295), ("b", "bool", 1), ("d", "double", "0.045"), ("q", "float", "float.NaN"),
                  ("s", "string[8]", "hi"), ("z", "short", 32767)],
                 A.Assign(ids(), f("u"), T.Interp(ids(), (hole("i=", f("i"), "D3"), hole(" k=", f("k")),
                                                          hole(" ", f("b")), hole(" ", f("s"))), "!")),
                 A.Assign(ids(), f("v"), T.Interp(ids(), (hole("<", f("d"), "F2"),), ">")),
                 A.Assign(ids(), f("x"), T.Interp(ids(), (hole("", f("q"), "F1"),), "")),
                 A.Assign(ids(), f("s"), T.Interp(ids(), (hole("", A.Binary(ids(), "+", f("z"), f("z"))),), "")))
        st = {k: v[0] for k, v in it.state.items()}
        self.assertEqual(st["u"], "i=-007 k=4294967295 true hi!")
        self.assertEqual(st["v"], "<0.04>")
        self.assertIs(st["x"], TD)
        self.assertEqual(st["s"], "65534")                                # the 32-bit intermediate of short + short

    def test_printer(self):
        ids = Ids()
        f = lambda n: A.Field(ids(), n)                                     # noqa: E731
        e = T.StrMethod(ids(), "Insert", A.Binary(ids(), "+", f("s"), T.StrLit(ids(), "a\"b")),
                        (A.Lit(ids(), 1), T.Interp(ids(), (T.Hole(ids(), "v=", f("d"), "F2"),), ">")))
        self.assertEqual(Printer().expr(e), '(s + "a\\"b").Insert(1, $"v={d:F2}>")')

    def test_rejections(self):
        ids = Ids()
        f = lambda n: A.Field(ids(), n)                                     # noqa: E731
        lit = lambda v: T.StrLit(ids(), v)                                  # noqa: E731
        fields = [("s", "string[8]", "ab"), ("i", "int", 0), ("d", "double", "0.0"), ("b", "bool", 0)]
        hole = lambda x, fmt="": T.Interp(ids(), (T.Hole(ids(), "", x, fmt),), "")   # noqa: E731
        cases = [(A.Assign(ids(), f("s"), T.StrMethod(ids(), "Left", f("s"), (A.Neg(ids(), A.Lit(ids(), 1)),))), "TK2071"),
                 (A.Assign(ids(), f("s"), A.Binary(ids(), "+", f("s"), f("i"))), "TK2002"),
                 (A.Assign(ids(), f("s"), A.Binary(ids(), "-", f("s"), f("s"))), "TK2002"),
                 (A.Compound(ids(), f("s"), "-", f("s")), "TK2002"),
                 (A.Compound(ids(), f("s"), "+", f("i")), "TK2002"),
                 (A.Assign(ids(), f("s"), f("i")), "TK2001"),
                 (A.Assign(ids(), f("i"), f("s")), "TK2001"),
                 (A.Assign(ids(), f("b"), A.Compare(ids(), "==", f("s"), f("i"))), "TK2002"),
                 (A.Assign(ids(), f("s"), hole(f("i"), "F2")), "TK2073"),
                 (A.Assign(ids(), f("s"), hole(f("d"), "D2")), "TK2073"),
                 (A.Assign(ids(), f("s"), hole(f("b"), "D2")), "TK2073"),
                 (A.Assign(ids(), f("s"), hole(f("d"))), "MODEL"),
                 (A.Assign(ids(), f("s"), T.StrMethod(ids(), "Insert", f("s"), (f("s"), f("s")))), "TK2001")]
        for stmt, code in cases:
            with self.assertRaises(R.Reject) as e:
                R.check_case(case_of(fields, [stmt]))
            self.assertEqual(e.exception.code, code, stmt)
        accepted = [A.Assign(ids(), f("s"), T.StrMethod(ids(), "Left", f("s"), (f("i"),))),
                    A.Assign(ids(), f("i"), T.StrProp(ids(), "Length", A.Binary(ids(), "+", f("s"), lit("x")))),
                    A.Assign(ids(), f("s"), hole(A.Convert(ids(), "float", f("i")), "F0")),
                    A.Assign(ids(), f("s"), hole(RA.RealLit(ids(), "2.5"), "F1"))]
        R.check_case(case_of(fields, accepted))

    def test_constants(self):
        ids = Ids()
        c = case_of([("s", "string[8]", "")], [])
        e = T.StrMethod(ids(), "Replace", T.StrLit(ids(), "ABCDE"), (A.Lit(ids(), 0), A.Lit(ids(), 2), T.StrLit(ids(), "xy")))
        self.assertEqual(R.check_expr(c, e, {}).const, "xyCDE")
        e = T.Interp(ids(), (T.Hole(ids(), "n=", A.Lit(ids(), 5), "D2"),), "")
        self.assertEqual(R.check_expr(c, e, {}).const, "n=05")
        e = T.Interp(ids(), (T.Hole(ids(), "", RA.RealLit(ids(), "2.5"), "F1"),), "")
        self.assertIsNone(R.check_expr(c, e, {}).const)              # reals are formatted at run time


class Tracked(unittest.TestCase):
    """string[N tracked] (X30), computed by hand from the specification."""

    def test_x30_example(self):
        ids = Ids()
        f = lambda n: A.Field(ids(), n)                                     # noqa: E731
        lit = lambda v: T.StrLit(ids(), v)                                  # noqa: E731
        c = case_of([("a", "string[5 tracked]", ""), ("b", "string[20 tracked]", ""), ("x", "bool", 0),
                     ("y", "bool", 0), ("z", "bool", 0)],
                    [A.Assign(ids(), f("a"), lit("123456789")),             # "12345", Truncated
                     A.Assign(ids(), f("b"), f("a")),                       # "12345", Truncated
                     A.Compound(ids(), f("b"), "+", lit("ABC")),            # "12345ABC", Truncated
                     A.Assign(ids(), f("x"), T.StrProp(ids(), "Truncated", f("b")))],
                    [A.Assign(ids(), f("b"), lit("Hello")),                 # Truncated == false
                     A.Assign(ids(), f("y"), T.StrProp(ids(), "Truncated", f("b"))),
                     A.Assign(ids(), f("z"), T.StrProp(ids(), "Truncated", f("a")))])
        it = Interpreter(c, R.check_case(c))
        it.run_step(0)
        self.assertEqual((it.state["a"][0], SS.lost(it.state["a"][0])), ("12345", True))
        self.assertEqual((it.state["b"][0], SS.lost(it.state["b"][0])), ("12345ABC", True))
        self.assertEqual(it.state["x"][0], 1)
        it.run_step(1)
        self.assertEqual((it.state["b"][0], SS.lost(it.state["b"][0])), ("Hello", False))
        self.assertEqual((it.state["y"][0], it.state["z"][0]), (0, 1))

    def test_self_append_and_propagation(self):
        ids = Ids()
        f = lambda n: A.Field(ids(), n)                                     # noqa: E731
        lit = lambda v: T.StrLit(ids(), v)                                  # noqa: E731
        it = run([("s", "string[5 tracked]", "abc"), ("t", "string[8 tracked]", "abc"), ("p", "string[8]", ""),
                  ("u", "string[8 tracked]", ""), ("v", "string[8 tracked]", ""), ("w", "string[12 tracked]", ""),
                  ("e", "string[4 tracked]", "hello"), ("q", "string[8 tracked]", ""),
                  ("r", "string[8 tracked]", "")],
                 A.Compound(ids(), f("s"), "+", f("s")),                    # "abcab": cut by the append
                 A.Compound(ids(), f("t"), "+", f("t")),                    # "abcabc": exactly fits, no loss
                 A.Assign(ids(), f("p"), f("s")),                           # a plain copy drops the flag
                 A.Assign(ids(), f("u"), f("p")),
                 A.Assign(ids(), f("v"), T.StrMethod(ids(), "Left", f("s"), (A.Lit(ids(), 2),))),   # carries
                 A.Assign(ids(), f("w"), T.Interp(ids(), (T.Hole(ids(), "<", f("s")),), ">")),      # carries
                 A.Assign(ids(), f("q"), T.StrMethod(ids(), "Insert", lit("xy"), (A.Lit(ids(), 1), f("e")))),
                 A.Assign(ids(), f("r"), A.Binary(ids(), "+", lit("x"), f("t"))))
        st = {k: (v[0], SS.lost(v[0])) for k, v in it.state.items()}
        self.assertEqual(st["s"], ("abcab", True))
        self.assertEqual(st["t"], ("abcabc", False))                      # exact fill is no loss (X30)
        self.assertEqual(st["p"], ("abcab", False))
        self.assertEqual(st["u"], ("abcab", False))
        self.assertEqual(st["v"], ("ab", True))                           # Left carries the receiver's flag
        self.assertEqual(st["w"], ("<abcab>", True))
        self.assertEqual(st["e"], ("hell", True))                         # a long initializer is a loss
        self.assertEqual(st["q"], ("xhelly", True))                       # Insert carries the inserted text's flag
        self.assertEqual(st["r"], ("xabcabc", False))
        self.assertEqual(SS.lost(SS.join("a" * 200, "b" * 100)), True)    # the cut of + at 255 bytes
        self.assertTrue(SS.method_loss("Replace", "a" * 250, [0, 1, "b" * 10]))
        self.assertFalse(SS.method_loss("Replace", "a" * 250, [0, 10, "b" * 10]))

    def test_types_printer_rules(self):
        from taktfuzz.ast.types import StrT, parse
        self.assertEqual(parse("string[8 tracked]"), StrT(8, True))
        self.assertNotEqual(parse("string[8 tracked]"), parse("string[8]"))
        self.assertEqual(parse("string[5 tracked][2]").elem, StrT(5, True))
        ids = Ids()
        c = case_of([("s", "string[8 tracked]", "ab"), ("p", "string[8]", ""), ("b", "bool", 0)],
                    [A.Assign(ids(), A.Field(ids(), "b"), T.StrProp(ids(), "Truncated", A.Field(ids(), "s")))])
        R.check_case(c)
        from taktfuzz.printer import scalars as P
        self.assertIn("string[8 tracked] s", "\n".join(P.case_type(c, "Case0")))
        bad = case_of([("p", "string[8]", ""), ("b", "bool", 0)],
                      [A.Assign(ids(), A.Field(ids(), "b"), T.StrProp(ids(), "Truncated", A.Field(ids(), "p")))])
        with self.assertRaises(R.Reject):
            R.check_case(bad)

    def test_flag_is_observed(self):
        from taktfuzz.interpreter.scalars import observe, run_case
        ids = Ids()
        c = case_of([("s", "string[4 tracked]", "")], [A.Assign(ids(), A.Field(ids(), "s"), T.StrLit(ids(), "hello"))])
        self.assertEqual([p for p, _ in observe(c)], [("s",), ("s", "Truncated")])
        rows, _ = run_case(c, R.check_case(c))
        self.assertEqual(rows, [["hell", 1]])

    def test_generated(self):
        text = generate(3, cases=20).program()
        for token in (" tracked]", ".Truncated"):
            self.assertIn(token, text)
        self.assertRegex(text, r"(\w+) \+= \1;")


class Sources(test_e1.Provenance):
    def test_sources(self):
        for rules in (RS.RULES, SS.RULES):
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
        missing = set(SS.RULES) - used
        self.assertFalse(missing, missing)

    def test_generated_cases(self):
        for seed in range(15):
            batch = generate(seed, cases=10)
            expected = batch.expected()
            for k, e in enumerate(expected[:batch.size]):
                if e is None:
                    i, _, col = batch.locate(k)
                    self.assertTrue(batch.cases[i].field(col).special, col)

    def test_strings_present(self):
        text = generate(3, cases=20).program()
        for token in ("string[", "$\"", ":F", ".Substring(", ".Length", "+="):
            self.assertIn(token, text)


if __name__ == "__main__":
    unittest.main()
