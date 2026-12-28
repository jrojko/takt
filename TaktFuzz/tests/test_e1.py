"""Tests of stage E1: independence, provenance of rules, primitives, hand-computed cases, taint, determinism.

Run from TaktFuzz/:  python -m unittest discover -s tests
"""
import ast as pyast
import random
import re
import sys
import unittest
from pathlib import Path

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent
REPO = ROOT.parent
sys.path.insert(0, str(ROOT))

from taktfuzz.ast import scalars as A                                   # noqa: E402
from taktfuzz.ast.types import BY_NAME, INT_TYPES, INT, UINT, BYTE      # noqa: E402
from taktfuzz.batch import generate                                     # noqa: E402
from taktfuzz.interpreter.scalars import Interpreter, run_case          # noqa: E402
from taktfuzz.rules import scalars as R                                 # noqa: E402
from taktfuzz.semantics import scalars as S                             # noqa: E402
from taktfuzz.semantics import reals as SR                              # noqa: E402

INDEPENDENT = ["ast", "rules", "semantics", "interpreter", "generator", "printer", "coverage"]


class Ids:
    def __init__(self):
        self.n = 0

    def __call__(self):
        self.n += 1
        return self.n


def case_of(fields, *steps):
    return A.Case(tuple(A.FieldDecl(n, t, v) for n, t, v in fields), tuple(tuple(s) for s in steps))


def run1(case):
    ann = R.check_case(case)
    it = Interpreter(case, ann, trace=True)
    for k in range(len(case.steps)):
        it.run_step(k)
    return it


class Independence(unittest.TestCase):
    """ch. 4: the interpreter side imports only the standard library and taktfuzz itself."""

    def test_imports(self):
        stdlib = set(sys.stdlib_module_names)
        for part in INDEPENDENT:
            for f in (ROOT / "taktfuzz" / part).rglob("*.py"):
                tree = pyast.parse(f.read_text(encoding="utf-8"))
                for node in pyast.walk(tree):
                    if isinstance(node, pyast.Import):
                        names = [a.name for a in node.names]
                    elif isinstance(node, pyast.ImportFrom):
                        if node.level:
                            continue
                        names = [node.module]
                    else:
                        continue
                    for name in names:
                        top = name.split(".")[0]
                        self.assertTrue(top in stdlib or top == "taktfuzz", f"{f}: imports {name}")
                text = f.read_text(encoding="utf-8")
                self.assertNotIn("runners", text.replace("# ", ""), f"{f} refers to runners")
                for forbidden in ("Takt.Compiler", "Takt.Backend", "src/Takt", "src\\\\Takt"):
                    self.assertNotIn(forbidden, text, f"{f} refers to the compiler")


class Provenance(unittest.TestCase):
    """Every rule names a source that exists."""

    def resolve(self, source):
        path, _, anchor = source.partition("#")
        f = REPO / path
        self.assertTrue(f.exists(), source)
        text = f.read_text(encoding="utf-8")
        if anchor.startswith("D-"):
            self.assertRegex(text, rf"(?m)^##+ {re.escape(anchor)}\b", source)
        elif anchor:
            self.assertRegex(text, rf"(?m)^##+ {re.escape(anchor)}(?:[ .:,]|$)", source)

    def test_sources(self):
        for rules in (R.RULES, S.RULES):
            for rid, (source, statement) in rules.items():
                self.assertTrue(statement)
                self.resolve(source)


class Primitives(unittest.TestCase):
    """ch. 5, point 2: two implementations of the primitives agree."""

    def test_wrap(self):
        rng = random.Random(1)
        values = [0, 1, -1, 2**31, -2**31, 2**32, 2**32 - 1, 255, 256, -129, 65535, 65536]
        values += [rng.randint(-2**40, 2**40) for _ in range(5000)]
        for t in INT_TYPES:
            for v in values:
                self.assertEqual(S.wrap(v, t), S.wrap_bits(v, t), (v, t))
                self.assertTrue(t.fits(S.wrap(v, t)))

    def test_division(self):
        rng = random.Random(2)
        for _ in range(5000):
            a, b = rng.randint(-2**31, 2**31 - 1), rng.randint(-2**31, 2**31 - 1) or 1
            if a == -2**31 and b == -1:
                continue
            q, r = S.binary("/", a, b, INT), S.binary("%", a, b, INT)
            self.assertEqual(q * b + r, a)                          # truncated division identity
            self.assertTrue(abs(r) < abs(b) and (r == 0 or (r < 0) == (a < 0)))

    def test_parity_with_fuzz_typed(self):
        """The same primitives in typed_primitives.py (independent older model)."""
        import typed_primitives as F
        rng = random.Random(3)
        for _ in range(3000):
            a, b = rng.randint(-2**31, 2**32 - 1), rng.randint(-2**31, 2**32 - 1) or 3
            for t in (INT, UINT):
                x, y = S.conv(a, t), S.conv(b, t)
                if t == INT and x == -2**31 and y == -1:
                    continue
                for op in "+-*/%":
                    self.assertEqual(S.binary(op, x, y, t), F.arith(op, x, y, t.name), (op, x, y, t))
            for t in INT_TYPES:
                self.assertEqual(S.wrap(a, t), F.cast(a, t.name))


class HandComputed(unittest.TestCase):
    """Examples of the reference manual (3.2, 4.2, 7.5), values written by hand."""

    def test_narrow_intermediate(self):
        ids = Ids()
        a, b = (lambda: A.Field(ids(), "a")), (lambda: A.Field(ids(), "b"))
        # byte a = 255; byte b = 1: (a + b) == 0 is false, (byte)(a + b) == 0 is true
        c = case_of([("a", "byte", 255), ("b", "byte", 1), ("x", "bool", 0), ("y", "bool", 0)],
                    [A.Assign(ids(), A.Field(ids(), "x"), A.Compare(ids(), "==", A.Binary(ids(), "+", a(), b()), A.Lit(ids(), 0))),
                     A.Assign(ids(), A.Field(ids(), "y"), A.Compare(ids(), "==", A.Convert(ids(), "byte", A.Binary(ids(), "+", a(), b())), A.Lit(ids(), 0)))])
        it = run1(c)
        self.assertEqual((it.state["x"][0], it.state["y"][0]), (0, 1))

    def test_byte_minus(self):
        ids = Ids()
        a, b = (lambda: A.Field(ids(), "a")), (lambda: A.Field(ids(), "b"))
        # byte a = 1; byte b = 2: a - b is -1, (a - b) < 0, (a - b) / 2 == 0, stored to byte 255, to uint 4294967295
        c = case_of([("a", "byte", 1), ("b", "byte", 2), ("lt", "bool", 0), ("h", "int", 7), ("st", "byte", 0), ("u", "uint", 0)],
                    [A.Assign(ids(), A.Field(ids(), "lt"), A.Compare(ids(), "<", A.Binary(ids(), "-", a(), b()), A.Lit(ids(), 0))),
                     A.Assign(ids(), A.Field(ids(), "h"), A.Binary(ids(), "/", A.Binary(ids(), "-", a(), b()), A.Lit(ids(), 2))),
                     A.Assign(ids(), A.Field(ids(), "st"), A.Binary(ids(), "-", a(), b())),
                     A.Assign(ids(), A.Field(ids(), "u"), A.Binary(ids(), "-", a(), b()))])
        it = run1(c)
        self.assertEqual([it.state[n][0] for n in ("lt", "h", "st", "u")], [1, 0, 255, 4294967295])

    def test_division_examples(self):
        self.assertEqual(S.binary("/", -17, 5, INT), -3)
        self.assertEqual(S.binary("%", -17, 5, INT), -2)

    def test_conversions(self):
        self.assertEqual(S.wrap(300, BYTE), 44)                         # 4.2: 300 -> byte = 44
        self.assertEqual(S.wrap(-1, UINT), 4294967295)                  # 4.2: -1 -> uint
        self.assertEqual(S.bitnot(0x0F, BYTE), 0xF0)                    # 7.5: ~(byte)0x0F
        self.assertEqual(S.bitnot(5, INT), -6)                          # 7.5: ~(int)5
        self.assertEqual(S.binary(">>", 0xFFFFFFFF, 33, UINT), 0x7FFFFFFF)   # count modulo 32, zeros
        self.assertIs(S.binary("/", 100, 0, INT), S.TARGET_DEFINED)     # D-097
        self.assertIs(S.binary("%", 100, 0, UINT), S.TARGET_DEFINED)

    def test_rejections(self):
        ids = Ids()
        fields = [("i", "int", 0), ("u", "uint", 0), ("b", "byte", 0)]
        cases = [(A.Assign(ids(), A.Field(ids(), "b"), A.Field(ids(), "i")), "TK2001"),
                 (A.Assign(ids(), A.Field(ids(), "i"), A.Binary(ids(), "+", A.Field(ids(), "i"), A.Field(ids(), "u"))), "TK2002"),
                 (A.Assign(ids(), A.Field(ids(), "i"), A.Binary(ids(), "/", A.Field(ids(), "i"), A.Lit(ids(), 0))), "TK2022"),
                 (A.Assign(ids(), A.Field(ids(), "b"), A.Convert(ids(), "byte", A.Lit(ids(), 300))), "TK2004"),
                 (A.Assign(ids(), A.Field(ids(), "u"), A.Binary(ids(), "<<", A.Field(ids(), "u"), A.Lit(ids(), 32))), "TK2027"),
                 # 7.10: constant overflow is an error, not a wrap (found by bench seed 777004)
                 (A.Compound(ids(), A.Field(ids(), "i"), "+", A.Binary(ids(), "*", A.Lit(ids(), 100000), A.Neg(ids(), A.Lit(ids(), 32768)))), "TK2004"),
                 (A.Assign(ids(), A.Field(ids(), "i"), A.Binary(ids(), "-", A.Neg(ids(), A.Lit(ids(), 2)), A.Lit(ids(), 2147483647))), "TK2004")]
        for stmt, code in cases:
            with self.assertRaises(R.Reject) as e:
                R.check_case(case_of(fields, [stmt]))
            self.assertEqual(e.exception.code, code)

    def test_d098_typing(self):
        ids = Ids()
        f = lambda n: A.Field(ids(), n)                                         # noqa: E731
        fields = [("i", "int", 0), ("u", "uint", 0), ("b", "byte", 0), ("sb", "sbyte", 0), ("s", "short", 0),
                  ("us", "ushort", 0)]
        rejected = [(A.Assign(ids(), f("i"), A.Neg(ids(), f("u"))), "TK2003"),        # -uint
                    (A.Assign(ids(), f("b"), A.Neg(ids(), f("b"))), "TK2001"),         # -byte is int
                    (A.Assign(ids(), f("us"), A.Neg(ids(), f("us"))), "TK2001"),       # -ushort is int
                    (A.Assign(ids(), f("i"), A.Binary(ids(), "+", f("b"), f("sb"))), "TK2002"),
                    (A.Assign(ids(), f("i"), A.Binary(ids(), "&", f("s"), f("us"))), "TK2002"),
                    # long test run 7: a constant converted to a signed narrow type is not taken as uint
                    (A.Assign(ids(), f("u"), A.Binary(ids(), ">>", A.Convert(ids(), "sbyte", A.Neg(ids(), A.Lit(ids(), 0))), f("i"))), "TK2002"),
                    (A.Assign(ids(), f("u"), A.Binary(ids(), "<<", A.Convert(ids(), "short", A.Lit(ids(), 7)), f("i"))), "TK2002"),
                    (A.Assign(ids(), f("b"), A.Binary(ids(), "<<", A.Lit(ids(), 7), f("i"))), "TK2001")]
        for stmt, code in rejected:
            with self.assertRaises(R.Reject) as e:
                R.check_case(case_of(fields, [stmt]))
            self.assertEqual(e.exception.code, code)
        accepted = [A.Assign(ids(), f("sb"), A.Neg(ids(), f("sb"))), A.Assign(ids(), f("s"), A.Neg(ids(), f("s"))),
                    A.Assign(ids(), f("i"), A.Neg(ids(), f("b"))),
                    A.Assign(ids(), f("i"), A.Binary(ids(), "&", f("b"), f("i"))),       # GAP-BIT-SIGN: common type int
                    A.Assign(ids(), f("i"), A.Binary(ids(), "^", f("us"), f("i"))),
                    A.Assign(ids(), f("u"), A.Binary(ids(), ">>", A.Convert(ids(), "int", A.Lit(ids(), 7)), f("i"))),
                    A.Assign(ids(), f("b"), A.Binary(ids(), "<<", A.Convert(ids(), "byte", A.Lit(ids(), 7)), f("i"))),
                    A.Assign(ids(), f("b"), A.Binary(ids(), ">>", A.Binary(ids(), "-", f("b"), f("b")), A.Lit(ids(), 1)))]
        R.check_case(case_of(fields, accepted))

    def test_negated_constant_is_int(self):
        """D-098, 23. 12. 2026: the operand type of a negated constant does not matter, only the range of int."""
        ids = Ids()
        f = lambda n: A.Field(ids(), n)                                         # noqa: E731
        neg = lambda t, v: A.Neg(ids(), A.Convert(ids(), t, v))                 # noqa: E731
        lit = lambda v: A.Lit(ids(), v)                                         # noqa: E731
        exprs = [(neg("uint", lit(2)), -2),
                 (neg("uint", lit(2147483648)), -2147483648),
                 (neg("short", A.Neg(ids(), lit(32768))), 32768),
                 (neg("sbyte", A.Neg(ids(), lit(128))), 128),
                 (A.BitNot(ids(), neg("sbyte", A.Neg(ids(), lit(128)))), -129)]
        names = [f"r{k}" for k in range(len(exprs))]
        it = run1(case_of([(n, "int", 0) for n in names],
                          [A.Assign(ids(), f(n), e) for n, (e, _) in zip(names, exprs)]))
        self.assertEqual([it.state[n][0] for n in names], [v for _, v in exprs])
        for target, e in (("u", neg("uint", lit(2))), ("i", neg("uint", lit(2147483649))),
                          ("sb", neg("sbyte", A.Neg(ids(), lit(128))))):
            with self.assertRaises(R.Reject) as x:
                R.check_case(case_of([("u", "uint", 0), ("i", "int", 0), ("sb", "sbyte", 0)],
                                     [A.Assign(ids(), f(target), e)]))
            self.assertEqual(x.exception.code, "TK2004")

    def test_d098_bitwise_on_narrow_intermediate(self):
        # the values measured on F2 when D-098 was decided
        ids = Ids()
        f = lambda n: A.Field(ids(), n)                                         # noqa: E731
        bin_ = lambda op, x, y: A.Binary(ids(), op, x, y)                       # noqa: E731
        fields = [("b0", "byte", 0), ("b1", "byte", 1), ("b2", "byte", 200), ("sb0", "sbyte", 100),
                  ("us0", "ushort", 0), ("us1", "ushort", 1), ("s2", "short", -32768)]
        exprs = [(bin_(">>", bin_("-", f("b0"), f("b1")), A.Lit(ids(), 1)), 127),
                 (bin_("|", bin_("-", f("b0"), f("b1")), A.Lit(ids(), 0)), 255),
                 (bin_("&", bin_("-", f("b0"), f("b1")), A.Lit(ids(), 0xFF)), 255),
                 (bin_("<<", bin_("+", f("b1"), f("b2")), A.Lit(ids(), 1)), 146),
                 (A.BitNot(ids(), bin_("-", f("b0"), f("b1"))), 0),
                 (A.BitNot(ids(), bin_("+", f("b0"), f("b0"))), 255),
                 (bin_("^", bin_("+", f("sb0"), f("sb0")), A.Lit(ids(), 0)), -56),
                 (A.BitNot(ids(), bin_("+", f("sb0"), f("sb0"))), 55),
                 (bin_(">>", bin_("-", f("us0"), f("us1")), A.Lit(ids(), 1)), 32767),
                 (A.Neg(ids(), f("b1")), -1),
                 (A.Neg(ids(), f("s2")), 32768)]
        names = [f"r{k}" for k in range(len(exprs))]
        c = case_of(fields + [(n, "int", 0) for n in names],
                    [A.Assign(ids(), A.Field(ids(), n), e) for n, (e, _) in zip(names, exprs)])
        it = run1(c)
        self.assertEqual([it.state[n][0] for n in names], [v for _, v in exprs])


class Taint(unittest.TestCase):
    """ch. 8.1: observable coverage follows data and control dependence."""

    def test_control_dependence(self):
        ids = Ids()
        mul = A.Binary(ids(), "*", A.Field(ids(), "a"), A.Field(ids(), "b"))
        stmt = A.If(ids(), A.Compare(ids(), ">", mul, A.Lit(ids(), 0)), (A.Assign(ids(), A.Field(ids(), "x"), A.Lit(ids(), 1)),), ())
        c = case_of([("a", "int", 2), ("b", "int", 3), ("x", "int", 0)], [stmt])
        rows, it = run_case(c, R.check_case(c))
        self.assertEqual(rows, [[2, 3, 1]])
        self.assertGreater(it.cov.observable["Binary:*:int"], 0)

    def test_skipped_branch(self):
        ids = Ids()
        conv = A.Convert(ids(), "short", A.Binary(ids(), "*", A.Field(ids(), "a"), A.Field(ids(), "b")))
        stmt = A.If(ids(), A.Field(ids(), "c"), (A.Assign(ids(), A.Field(ids(), "r"), conv),), ())
        c = case_of([("a", "int", 2), ("b", "int", 3), ("c", "bool", 0), ("r", "short", 0)], [stmt])
        rows, it = run_case(c, R.check_case(c))
        self.assertEqual(it.cov.dynamic["Convert:int->short"], 0)          # not executed, so not observed
        self.assertEqual(it.cov.observable["Convert:int->short"], 0)
        self.assertGreater(it.cov.observable["Read:bool"], 0)              # the condition decided r

    def test_target_defined_not_compared(self):
        ids = Ids()
        div = A.Binary(ids(), "/", A.Field(ids(), "a"), A.Field(ids(), "z"))
        c = case_of([("a", "int", 7), ("z", "int", 0), ("q", "int", 0), ("k", "int", 1)],
                    [A.Assign(ids(), A.Field(ids(), "q"), div),
                     A.Compound(ids(), A.Field(ids(), "k"), "+", A.Lit(ids(), 1))])
        rows, it = run_case(c, R.check_case(c))
        self.assertEqual(rows, [[7, 0, None, 2]])


class Determinism(unittest.TestCase):
    def test_seed_and_json(self):
        a, b = generate(11, cases=5), generate(11, cases=5)
        self.assertEqual(a.program(), b.program())
        same = lambda x, y: len(x) == len(y) and all(SR.same(p, q) for p, q in zip(x, y))   # noqa: E731
        self.assertTrue(same(a.expected(), b.expected()))
        from taktfuzz.batch import Batch
        c = Batch.from_json(a.to_json())
        self.assertEqual(c.program(), a.program())
        self.assertTrue(same(c.expected(), a.expected()))

    def test_generated_cases_check(self):
        for seed in range(20):
            batch = generate(seed, cases=10, fragment=1)
            for case in batch.cases:
                R.check_case(case)                                         # Valid mode: rules accept
            self.assertNotIn(None, batch.expected())                       # fragment 1: no target-defined

    def test_eager_logic_generated(self):
        """ScalarGen writes the eager & and | of two bools besides && and ||."""
        ops = set()
        for seed in range(10):
            for case in generate(seed, cases=10, fragment=1).cases:
                ops |= {n.op for n in A.walk(case.steps) if isinstance(n, A.Logic)}
        self.assertEqual(ops, {"&&", "||", "&", "|"})

    def test_eager_logic_runs_both_sides(self):
        ids = Ids()
        f = lambda name: A.Field(ids(), name)                              # noqa: E731
        fields = (A.FieldDecl("k", "bool", 0), A.FieldDecl("v", "int", 1))
        bump = A.Compare(ids(), ">", A.Binary(ids(), "+", f("v"), A.Lit(ids(), 1)), A.Lit(ids(), 0))
        for op, expected in (("&", 0), ("|", 1), ("&&", 0), ("||", 1)):
            case = A.Case(fields, ((A.Assign(ids(), f("k"), A.Logic(ids(), op, f("k"), bump)),),), "")
            it = Interpreter(case, R.check_case(case), trace=True)
            it.run_step(0)
            self.assertEqual(it.state["k"][0], expected, op)
            right = {nid for nid, _ in it.trace if nid == bump.nid}
            self.assertEqual(bool(right), op != "&&", op)               # && skips the right side, & runs it


class Reachability(unittest.TestCase):
    """Rules of semantics used by the hand-computed tests or by a short generation."""

    def test_semantic_rules_used(self):
        used = set()
        for seed in range(30):
            for case in generate(seed, cases=10).cases:
                it = Interpreter(case, R.check_case(case), trace=True)
                for k in range(len(case.steps)):
                    it.run_step(k)
                used |= {r for _, r in it.trace}
        missing = set(S.RULES) - used - {"S-DIV-0", "S-DIV-OVF", "S-ORD-01", "S-CMP-01", "S-LOG-01", "S-INT-01", "S-CONST-01"}
        self.assertFalse(missing, missing)


if __name__ == "__main__":
    unittest.main()
