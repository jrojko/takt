"""Tests of bits, enums, ranges, bounds and priority (block 2): hand-computed cases, rejections, the printer and
the generator.

Run from TaktFuzz/:  python -m unittest discover -s tests
"""
import random
import sys
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))

from taktfuzz.ast import bits as B                                      # noqa: E402
from taktfuzz.ast import bounds as N                                    # noqa: E402
from taktfuzz.ast import priority                                       # noqa: E402
from taktfuzz.ast import reals as RL                                    # noqa: E402
from taktfuzz.ast import scalars as A                                   # noqa: E402
from taktfuzz.ast import strings as T                                   # noqa: E402
from taktfuzz.ast import structs as S                                   # noqa: E402
from taktfuzz.ast.types import parse                                    # noqa: E402
from taktfuzz.batch import Batch, generate                              # noqa: E402
from taktfuzz.interpreter.scalars import Discard, Interpreter           # noqa: E402
from taktfuzz.minimizer import core as MIN                              # noqa: E402
from taktfuzz.printer.scalars import Printer, init_text, number         # noqa: E402
from taktfuzz.rules import bits as RB                                   # noqa: E402
from taktfuzz.rules import bounds as RN                                 # noqa: E402
from taktfuzz.rules import scalars as R                                 # noqa: E402
from taktfuzz.semantics import bits as SB                               # noqa: E402
from taktfuzz.semantics import bounds as SN                             # noqa: E402

import test_e1                                                          # noqa: E402
import test_f9                                                          # noqa: E402

FIELDS = (("a", "int", 0), ("b", "int", 0), ("c", "int", 0), ("n", "int", 0), ("y", "byte", 0), ("sb", "sbyte", 0),
          ("sh", "short", 0), ("us", "ushort", 0), ("u", "uint", 0), ("w", "word", 0), ("w2", "word", 0),
          ("d", "dword", 0), ("k", "bool", 0), ("k2", "bool", 0), ("r", "float", "0.0"), ("g", "double", "0.0"),
          ("e", "EByte", 0), ("e2", "EByte", 3), ("ei", "EInt", 0), ("eu", "EUint", 0), ("fb", "FByte", 0),
          ("fs", "FShort", 0), ("fu", "FUshort", 0), ("s", "string[8]", ""), ("z", "short[4]", [5, -1, 7, 2]),
          ("t", "int[1..3]", [10, 20, 30]), ("m", "short[2, 3]", [1, 2, 3, 4, 5, 6]),
          ("q", "byte[-1..1, 0..1]", [1, 2, 3, 4, 5, 6]), ("l", "string[4][-2..0]", ["ab", "cd", ""]),
          ("bs", "byte[2]", [0, 255]), ("ws", "word[2]", [0x8001, 0]), ("es", "EByte[3]", [0, 3, 4]))


class Extra(test_f9.Flow):
    def case(self, *stmts, **init):
        fields = tuple(A.FieldDecl(n, t, init.get(n, v), special=t in ("float", "double")) for n, t, v in FIELDS)
        return A.Case(fields, (tuple(stmts),))

    def bit(self, base, i):
        return S.Index(self.ids(), self.x(base), self.x(i))

    def at(self, base, *i):
        if len(i) == 1:
            return S.Index(self.ids(), self.x(base), self.x(i[0]))
        return N.IndexN(self.ids(), self.x(base), tuple(self.x(k) for k in i))

    def rng(self, base, lo, hi):
        return B.BitRange(self.ids(), self.x(base), lo, hi)

    def en(self, text):
        t, _, m = text.partition(".")
        return B.EnumLit(self.ids(), t, m)

    def conv(self, t, v):
        return A.Convert(self.ids(), t, self.x(v))

    def inv(self, v):
        return A.BitNot(self.ids(), self.x(v))

    def chain(self, *parts):
        return N.Chain(self.ids(), tuple(parts[1::2]), tuple(self.x(p) for p in parts[::2]))

    def within(self, v, lo, hi):
        return N.InRange(self.ids(), self.x(v), self.x(lo), self.x(hi))

    def one_of(self, v, *items):
        return N.InList(self.ids(), self.x(v), tuple(self.x(i) for i in items))

    def among(self, v, array):
        return N.InArray(self.ids(), self.x(v), self.x(array))

    def sat(self, fn, x, y):
        return N.Saturate(self.ids(), "saturating" + fn, self.x(x), self.x(y))

    def fn(self, name, *args):
        return RL.MathFn(self.ids(), name, tuple(self.x(a) for a in args))

    def prop(self, base, which, dim=None):
        return N.ArrProp(self.ids(), self.x(base), which, dim)

    def of(self, t, which):
        return N.TypeConst(self.ids(), t, which)

    def flags(self, target, which, mask):
        return B.FlagsCall(self.ids(), self.x(target), which, self.x(mask))

    def has(self, v, which, mask):
        return B.HasFlag(self.ids(), which, self.x(v), self.x(mask))

    def text(self, v):
        return T.StrLit(self.ids(), v)

    def value(self, name, expr, **init):
        return self.values([name], self.set(name, expr), **init)[0]

    def discarded(self, *stmts, **init):
        with self.assertRaises(Discard):
            self.run_(*stmts, **init)


class Bits(Extra):
    def test_operators_keep_the_width(self):
        self.assertEqual(self.value("w", self.inv("w"), w=0x00FF), 0xFF00)
        self.assertEqual(self.value("w", self.bin("w", "<<", 4), w=0xF00F), 0x00F0)
        self.assertEqual(self.value("w", self.bin("w", ">>", 4), w=0xF00F), 0x0F00)
        self.assertEqual(self.value("w", self.bin("w", "<<", 16), w=0xF00F), 0)
        self.assertEqual(self.value("d", self.inv("d"), d=1), 0xFFFFFFFE)
        self.assertEqual(self.value("d", self.bin("d", "<<", 31), d=3), 0x80000000)
        self.assertEqual(self.value("d", self.bin("d", ">>", 31), d=0x80000000), 1)
        self.assertEqual(self.value("w", self.bin(self.bin("w", "<<", 8), ">>", 8), w=0x1234), 0x34)
        self.assertEqual(self.value("d", self.bin("d", "^", "w"), d=0xFFFF0000, w=0xFFFF), 0xFFFFFFFF)

    def test_widening(self):
        self.assertEqual(self.value("w", "y", y=200), 200)
        self.assertEqual(self.value("w", self.bin("w", "|", "us"), w=1, us=0x8000), 0x8001)
        self.assertEqual(self.value("d", "u", u=4000000000), 4000000000)
        self.assertEqual(self.value("d", self.inv("w"), w=0), 0xFFFF)
        # the operand of | is taken in the width of its own type
        self.assertEqual(self.value("w", self.bin("w", "|", self.bin("y", "+", 1)), y=255), 0)

    def test_constants_by_bits(self):
        self.assertEqual(self.value("w", self.bin("w", "&", -2), w=0xFFFF), 0xFFFE)
        self.assertEqual(self.value("w", self.bin("w", "|", 0x12345), w=0), 0x2345)
        self.assertEqual(self.value("d", self.bin("d", "^", -1), d=0x0F0F0F0F), 0xF0F0F0F0)
        self.assertEqual(self.value("d", self.bin("d", "&", 0xF0000000), d=0xFFFFFFFF), 0xF0000000)

    def test_conversions(self):
        self.assertEqual(self.value("a", self.conv("int", "w"), w=0xFFFF), 65535)
        self.assertEqual(self.value("sh", self.conv("short", "w"), w=0xFFFF), -1)
        self.assertEqual(self.value("a", self.conv("int", "d"), d=0xFFFFFFFF), -1)
        self.assertEqual(self.value("u", self.conv("uint", "d"), d=0xFFFFFFFF), 4294967295)
        self.assertEqual(self.value("w", self.conv("word", "a"), a=-1), 65535)
        self.assertEqual(self.value("w", self.conv("word", "d"), d=0x12345678), 0x5678)
        self.assertEqual(self.value("d", self.conv("dword", "sh"), sh=-1), 0xFFFFFFFF)

    def test_compare(self):
        self.assertEqual(self.value("k", self.cmp("w", "==", 0x8000), w=0x8000), 1)
        self.assertEqual(self.value("k", self.cmp("d", "==", "w"), d=0x18000, w=0x8000), 0)
        self.assertEqual(self.value("k", self.cmp("d", "!=", "u"), d=0xFFFFFFFF, u=4294967295), 0)
        self.assertEqual(self.value("k", self.cmp("w", "==", "y"), w=0x101, y=1), 0)

    def test_compound(self):
        self.assertEqual(self.values("w", self.add("w", 0xF0, "&"), w=0xABCD), [0xC0])
        self.assertEqual(self.values("w", self.add("w", 4, "<<"), w=0xABCD), [0xBCD0])
        self.assertEqual(self.values("d", self.add("d", "w", "|"), d=0x10000, w=0x8001), [0x18001])

    def test_read_bit(self):
        self.assertEqual(self.value("k", self.bit("y", 7), y=128), 1)
        self.assertEqual(self.value("k", self.bit("y", 0), y=128), 0)
        self.assertEqual(self.value("k", self.bit("w", "a"), w=0x8000, a=15), 1)
        self.assertEqual(self.value("k", self.bit("d", 31), d=0x80000000), 1)
        self.assertEqual(self.value("k", self.bit(self.at("bs", 1), "a"), a=3), 1)
        self.assertEqual(self.value("k", self.bit(self.bin("w", "^", "w2"), 8), w=0x100, w2=0x100), 0)
        self.discarded(self.set("k", self.bit("w", "a")), a=16)
        self.discarded(self.set("k", self.bit("d", "a")), a=-1)

    def test_write_bit(self):
        self.assertEqual(self.values("y", self.set(self.bit("y", 7), True), y=1), [129])
        self.assertEqual(self.values("w", self.set(self.bit("w", "a"), False), w=0xFFFF, a=8), [0xFEFF])
        self.assertEqual(self.values("d", self.set(self.bit("d", 31), "k"), k=1), [0x80000000])
        self.assertEqual(self.values("d", self.set(self.bit("d", 0), self.cmp("a", ">", 0)), d=1), [0])
        it = self.run_(self.set(self.bit(self.at("ws", "a"), "b"), True), a=1, b=2)
        self.assertEqual([v for v, _ in it.state["ws"].items], [0x8001, 4])

    def test_write_uses_the_register_after_the_right_side(self):
        # y = 0; y[a] = (y++ == 0): the right side makes y = 1, then bit 1 is set
        s = self.set(self.bit("y", self.inc("a")), self.cmp(self.inc("y"), "==", 0))
        self.assertEqual(self.values("ya", s, a=1), [3, 2])

    def test_read_range(self):
        self.assertEqual(self.value("u", self.rng("w", 4, 11), w=0xABCD), 0xBC)
        self.assertEqual(self.value("u", self.rng("y", 0, 7), y=200), 200)
        self.assertEqual(self.value("u", self.rng("d", 0, 31), d=0xFFFFFFFF), 0xFFFFFFFF)
        self.assertEqual(self.value("u", self.rng("d", 31, 31), d=0x80000000), 1)
        self.assertEqual(self.value("a", self.bin(self.conv("int", self.rng("w", 8, 15)), "-", 300), w=0xFF00), -45)

    def test_write_range(self):
        self.assertEqual(self.values("w", self.set(self.rng("w", 4, 7), 0), w=0xFFFF), [0xFF0F])
        self.assertEqual(self.values("w", self.set(self.rng("w", 4, 7), "a"), w=0xF00F, a=9), [0xF09F])
        self.assertEqual(self.values("d", self.set(self.rng("d", 0, 31), 0xDEADBEEF)), [0xDEADBEEF])
        self.assertEqual(self.values("d", self.set(self.rng("d", 16, 31), "w"), d=0x11112222, w=0xFFFF), [0xFFFF2222])
        self.assertEqual(self.values("y", self.set(self.rng("y", 7, 7), 1)), [128])
        self.discarded(self.set(self.rng("w", 4, 7), "a"), a=16)
        self.discarded(self.set(self.rng("w", 4, 7), "a"), a=-1)
        # the other bits are those after the right side
        s = self.set(self.rng("y", 4, 7), self.inc("y"))
        self.assertEqual(self.values("y", s, y=3), [0x34])

    def test_literals(self):
        for radix, text in (("x", "0x2A"), ("X", "0X2a"), ("b", "0b101010"), ("b_", "0b10_1010"), ("o", "0o52")):
            self.assertEqual(number(42, radix), text)
            self.assertEqual(self.value("a", A.Lit(self.ids(), 42, radix)), 42)
        self.assertEqual(self.value("u", A.Lit(self.ids(), 0xFFFFFFFF, "x_")), 4294967295)
        self.assertEqual(number(0xFFFF1, "x_"), "0xF_FFF1")


class Enums(Extra):
    def test_store_and_compare(self):
        self.assertEqual(self.value("e", self.en("EByte.Late")), 200)
        self.assertEqual(self.value("e", "e2"), 3)
        self.assertEqual(self.value("k", self.cmp("e", "<", self.en("EByte.Late")), e=4), 1)
        self.assertEqual(self.value("k", self.cmp("ei", "<", self.en("EInt.Normal")), ei=-1), 1)
        self.assertEqual(self.value("k", self.cmp("eu", ">", self.en("EUint.Zero")), eu=3000000000), 1)
        self.assertEqual(self.value("k", self.cmp("eu", "<", self.en("EUint.Bigger")), eu=3000000000), 1)

    def test_conversions(self):
        self.assertEqual(self.value("a", self.conv("int", "e"), e=200), 200)
        self.assertEqual(self.value("sb", self.conv("sbyte", "e"), e=200), -56)
        self.assertEqual(self.value("e", self.conv("EByte", "a"), a=261), 5)            # not a member
        self.assertEqual(self.value("a", self.conv("int", "eu"), eu=3000000000), 3000000000 - (1 << 32))
        self.assertEqual(self.value("fs", self.conv("FShort", "a"), a=0x18001), -32767)
        self.assertEqual(self.value("a", self.bin(self.conv("int", "e"), "+", 1), e=200), 201)

    def test_ternary_and_array(self):
        self.assertEqual(self.value("e", S.Ternary(self.ids(), self.x("k"), self.x("e2"), self.en("EByte.Late"))), 200)
        self.assertEqual(self.value("e", self.at("es", "a"), a=2), 4)

    def test_switch(self):
        arms = [("==", self.en("EByte.Off"), 1), ("==", self.en("EByte.Late"), 2), ("_", None, 3)]
        self.assertEqual(self.value("a", self.swx("e", *arms), e=200), 2)
        self.assertEqual(self.value("a", self.swx("ei", ("<", self.en("EInt.Normal"), 1), ("_", None, 3)), ei=-1), 1)
        s = self.switch("e", self.sec([self.en("EByte.Off"), self.en("EByte.Auto")], self.set("a", 1), self.brk()),
                        self.sec([None], self.set("a", 2), self.brk()))
        self.assertEqual(self.values("a", s, e=3), [1])
        s = self.switch("w", self.sec([0x8000], self.set("a", 1), self.brk()), self.sec([None], self.brk()))
        self.assertEqual(self.values("a", s, w=0x8000), [1])

    def test_flags(self):
        ab = lambda: self.bin(self.en("FByte.A"), "|", self.en("FByte.B"))              # noqa: E731
        self.assertEqual(self.value("fb", ab()), 3)
        self.assertEqual(self.value("fb", self.inv("fb"), fb=1), 254)
        self.assertEqual(self.value("fs", self.inv("fs"), fs=1), -2)
        self.assertEqual(self.value("fu", self.inv("fu"), fu=1), 65534)
        self.assertEqual(self.value("fb", self.bin("fb", "&", self.inv(self.en("FByte.A"))), fb=131), 130)
        self.assertEqual(self.values(["fb"], self.add("fb", self.en("FByte.D"), "^"), fb=129), [1])
        self.assertEqual(self.values(["fs"], self.add("fs", self.en("FShort.M"), "|"), fs=1), [-32767])

    def test_has(self):
        for fb, any_, all_ in ((0, 0, 0), (1, 1, 0), (131, 1, 1)):
            self.assertEqual(self.value("k", self.has("fb", "HasAny", self.en("FByte.All")), fb=fb), any_)
            self.assertEqual(self.value("k", self.has("fb", "HasAll", self.en("FByte.All")), fb=fb), all_)
        self.assertEqual(self.value("k", self.has("fb", "HasAny", self.en("FByte.None")), fb=1), 0)
        self.assertEqual(self.value("k", self.has("fb", "HasAll", self.en("FByte.None")), fb=1), 1)
        self.assertEqual(self.value("k", self.has("fs", "HasAny", self.en("FShort.M")), fs=-1), 1)

    def test_set_clear_toggle(self):
        self.assertEqual(self.values(["fb"], self.flags("fb", "Set", self.en("FByte.D")), fb=1), [129])
        self.assertEqual(self.values(["fb"], self.flags("fb", "Clear", self.en("FByte.All")), fb=255), [124])
        self.assertEqual(self.values(["fb"], self.flags("fb", "Toggle", self.en("FByte.All")), fb=1), [130])
        self.assertEqual(self.values(["fs"], self.flags("fs", "Toggle", self.en("FShort.X")), fs=1), [-32768])


class Ranges(Extra):
    def test_chain(self):
        for a, b, c, want in ((1, 2, 3, 1), (1, 1, 3, 0), (1, 2, 2, 1), (3, 2, 9, 0)):
            self.assertEqual(self.value("k", self.chain("a", "<", "b", "<=", "c"), a=a, b=b, c=c), want)
        self.assertEqual(self.value("k", self.chain("a", "<", "b", ">", "c"), a=1, b=5, c=2), 1)
        self.assertEqual(self.value("k", self.chain(0, "<=", "y", "<", "r"), y=2, r="2.5"), 1)
        self.assertEqual(self.value("k", self.chain("e", "<", "e2", "<", self.en("EByte.Late")), e=0), 1)

    def test_chain_stops_and_evaluates_once(self):
        c = lambda: self.chain("a", "<", self.inc("b"), "<", self.inc("n"))             # noqa: E731
        self.assertEqual(self.values("kbn", self.set("k", c()), a=0, b=1, n=2), [1, 2, 3])
        self.assertEqual(self.values("kbn", self.set("k", c()), a=5, b=1, n=2), [0, 2, 2])

    def test_pairs_have_their_own_type(self):
        # short < byte in int, byte < uint in uint
        self.assertEqual(self.value("k", self.chain("sh", "<", "y", "<", "u"), sh=-1, y=5, u=4000000000), 1)

    def test_in_range(self):
        for a, want in ((1, 0), (2, 1), (5, 1), (6, 0)):
            self.assertEqual(self.value("k", self.within("a", 2, 5), a=a), want)
        self.assertEqual(self.value("k", self.within("a", "b", "c"), a=3, b=5, c=1), 0)
        self.assertEqual(self.value("k", self.within("r", self.real("0.5"), self.real("1.5")), r="1.5"), 1)
        self.assertEqual(self.value("k", self.within("r", self.real("0.5"), self.real("1.5")), r="float.NaN"), 0)
        self.assertEqual(self.value("k", self.within("e", self.en("EByte.Auto"), self.en("EByte.Late")), e=4), 1)
        self.assertEqual(self.value("k", self.within("u", 1, 0xFFFFFFFF), u=4294967295), 1)
        self.assertEqual(self.values("kabc", self.set("k", self.within(self.inc("a"), self.inc("b"), self.inc("c"))),
                                     a=9, b=1, c=2), [0, 10, 2, 3])

    def test_in_list(self):
        self.assertEqual(self.value("k", self.one_of("a", 1, 3, "b"), a=7, b=7), 1)
        self.assertEqual(self.value("k", self.one_of("a", 1, 3, "b"), a=2, b=7), 0)
        self.assertEqual(self.value("k", self.one_of("s", self.text("on"), self.text("off")), s="off"), 1)
        self.assertEqual(self.value("k", self.one_of("e", self.en("EByte.Off"), self.en("EByte.Late")), e=3), 0)
        self.assertEqual(self.value("k", self.one_of("w", 1, 0x8000), w=0x8000), 1)
        self.assertEqual(self.values("kabn", self.set("k", self.one_of(self.inc("a"), 0, self.inc("b"), self.inc("n"))),
                                     a=4, b=4, n=1), [1, 5, 5, 1])
        self.assertEqual(self.values("ka", self.set("k", self.one_of(self.inc("a"))), a=4, k=1), [0, 5])

    def test_in_array(self):
        self.assertEqual(self.value("k", self.among("a", "z"), a=-1), 1)
        self.assertEqual(self.value("k", self.among("a", "z"), a=3), 0)
        self.assertEqual(self.value("k", self.among("a", "t"), a=30), 1)
        self.assertEqual(self.value("k", self.among("y", "m"), y=6), 1)
        self.assertEqual(self.value("k", self.among("s", "l"), s="cd"), 1)
        self.assertEqual(self.value("k", self.among("e", "es"), e=200), 0)


class Bounds(Extra):
    def items(self, name, *stmts, **init):
        return [v for v, _ in self.run_(*stmts, **init).state[name].items]

    def test_bounds(self):
        self.assertEqual(self.value("a", self.at("t", 1)), 10)
        self.assertEqual(self.value("a", self.at("t", "b"), b=3), 30)
        self.assertEqual(self.items("t", self.set(self.at("t", "b"), 7), b=2), [10, 7, 30])
        self.discarded(self.set("a", self.at("t", "b")), b=0)
        self.discarded(self.set("a", self.at("t", "b")), b=4)

    def test_dimensions(self):
        self.assertEqual(self.value("a", self.at("m", 1, 0)), 4)
        self.assertEqual(self.value("a", self.at("m", "b", "c"), b=0, c=2), 3)
        self.assertEqual(self.value("a", self.at("q", "b", "c"), b=-1, c=1), 2)
        self.assertEqual(self.items("q", self.set(self.at("q", "b", 0), 9), b=1), [1, 2, 3, 4, 9, 6])
        self.assertEqual(self.items("m", self.add(self.at("m", 0, self.inc("b")), 10), b=1), [1, 12, 3, 4, 5, 6])
        self.assertEqual(self.items("m", self.inc(self.at("m", 1, 2))), [1, 2, 3, 4, 5, 7])
        self.discarded(self.set("a", self.at("m", "b", "c")), b=0, c=3)     # inside the storage, outside the dimension
        self.assertEqual(self.values("s", self.set("s", self.at("l", "b")), b=-1), ["cd"])

    def test_properties(self):
        for base, which, dim, want in (("z", "Length", None, 4), ("t", "Length", None, 3), ("m", "Length", None, 6),
                                       ("z", "Rank", None, 1), ("q", "Rank", None, 2), ("t", "LowerBound", None, 1),
                                       ("t", "UpperBound", None, 3), ("z", "UpperBound", None, 3),
                                       ("m", "GetLength", 1, 3), ("q", "GetLength", 0, 3), ("q", "GetLowerBound", 0, -1),
                                       ("q", "GetUpperBound", 0, 1), ("q", "GetLowerBound", 1, 0),
                                       ("l", "LowerBound", None, -2)):
            self.assertEqual(self.value("a", self.prop(base, which, dim)), want, (base, which, dim))

    def test_loop_over_bounds(self):
        loop = self.loop([self.local("i", "int", self.prop("t", "LowerBound"))],
                         self.cmp("i", "<=", self.prop("t", "UpperBound")), [self.inc("i")],
                         self.add("a", self.at("t", "i")))
        self.assertEqual(self.values("a", loop), [60])


class Saturated(Extra):
    def test_add_sub(self):
        self.assertEqual(self.value("y", self.sat("Add", "y", 10), y=250), 255)
        self.assertEqual(self.value("y", self.sat("Sub", "y", 10), y=5), 0)
        self.assertEqual(self.value("y", self.sat("Add", "y", 5), y=250), 255)
        self.assertEqual(self.value("sb", self.sat("Sub", "sb", 100), sb=-100), -128)
        self.assertEqual(self.value("a", self.sat("Add", "a", "b"), a=2147483647, b=1), 2147483647)
        self.assertEqual(self.value("a", self.sat("Sub", "a", "b"), a=-2, b=2147483647), -2147483648)
        self.assertEqual(self.value("a", self.sat("Sub", "a", "b"), a=0, b=-2147483648), 2147483647)
        self.assertEqual(self.value("u", self.sat("Add", "u", "y"), u=4294967290, y=5), 4294967295)
        self.assertEqual(self.value("u", self.sat("Sub", "u", "y"), u=4, y=5), 0)
        self.assertEqual(self.value("sh", self.sat("Add", "sh", "y"), sh=-5, y=2), -3)

    def test_clamp_and_abs(self):
        self.assertEqual(self.value("a", self.fn("clamp", "a", 0, 10), a=-5), 0)
        self.assertEqual(self.value("a", self.fn("clamp", "a", "b", "c"), a=5, b=9, c=1), 1)
        self.assertEqual(self.value("u", self.fn("clamp", "u", 1, 3000000000), u=4000000000), 3000000000)
        self.assertEqual(self.value("y", self.fn("clamp", "y", 10, 20), y=15), 15)
        self.assertEqual(self.value("a", self.fn("abs", "a"), a=-7), 7)
        self.assertEqual(self.value("a", self.fn("abs", "sh"), sh=-32768), 32768)
        self.assertEqual(self.value("a", self.fn("abs", "a"), a=-2147483648), -2147483648)

    def test_type_constants(self):
        for t, lo, hi, bits in (("sbyte", -128, 127, 8), ("byte", 0, 255, 8), ("short", -32768, 32767, 16),
                                ("int", -2147483648, 2147483647, 32)):
            self.assertEqual(self.value("a", self.of(t, "MinValue")), lo)
            self.assertEqual(self.value("a", self.of(t, "MaxValue")), hi)
            self.assertEqual(self.value("a", self.of(t, "BitCount")), bits)
        self.assertEqual(self.value("u", self.of("uint", "MaxValue")), 4294967295)
        self.assertEqual(self.value("w", self.of("word", "MaxValue")), 65535)
        self.assertEqual(self.value("a", self.of("dword", "BitCount")), 32)
        self.assertEqual(self.value("r", self.of("float", "MaxValue")), 3.4028234663852886e38)
        self.assertEqual(self.value("g", self.of("double", "MinValue")), -1.7976931348623157e308)


class Rules(Extra):
    def test_bits(self):
        for e in (self.bin("w", "+", 1), self.bin("w", "&", "a"), self.bin("w", "|", "sh"), self.bin("w", "^", "u"),
                  self.bin(1, "<<", "w")):
            self.rejected("TK2002", self.set("w", e))
        self.rejected("TK2002", self.set("k", self.cmp("w", "<", 5)))
        self.rejected("TK2003", self.set("w", A.Neg(self.ids(), self.x("w"))))
        self.rejected("TK2001", self.set("w", "a"))
        self.rejected("TK2001", self.set("w", "d"))
        self.rejected("TK2001", self.set("a", "w"))
        self.rejected("TK2004", self.set("w", 65536))
        self.rejected("TK2027", self.set("w", self.bin("w", "<<", 32)))
        self.rejected("TK2054", self.set("u", self.rng("a", 0, 3)))
        self.rejected("TK2056", self.set("u", self.rng("y", 0, 8)))
        self.rejected("TK2056", self.set("u", self.rng("w", 5, 4)))
        self.rejected("TK2056", self.set("k", self.bit("w", 16)))
        self.rejected("TK2057", self.set(self.rng("w", 0, 3), 16))
        self.rejected("TK2057", self.set(self.rng("w", 0, 3), "k"))
        self.rejected("TK2001", self.set(self.bit("w", 1), 1))
        self.rejected("TK2017", self.set("k", self.bit("a", 1)))

    def test_enums(self):
        self.rejected("TK2001", self.set("e", 1))
        self.rejected("TK2001", self.set("a", "e"))
        self.rejected("TK2001", self.set("e", "ei"))
        self.rejected("TK2002", self.set("k", self.cmp("e", "==", 1)))
        self.rejected("TK2002", self.set("k", self.cmp("e", "==", "ei")))
        self.rejected("TK2002", self.set("a", self.bin("e", "+", 1)))
        self.rejected("TK2002", self.set("e", self.bin("e", "|", "e2")))
        self.rejected("TK2023", self.set("e", self.conv("EByte", "ei")))
        self.rejected("TK2020", self.set("a", self.at("z", "e")))

    def test_ranges(self):
        self.rejected("TK2002", self.set("k", self.chain("a", "<", "k2", "<", "b")))
        self.rejected("TK2052", self.set("k", self.within("a", 5, 2)))
        self.rejected("TK2051", self.set("k", self.within("k2", 0, 1)))
        self.rejected("TK2064", self.set("k", self.among("a", "b")))
        self.rejected("TK2002", self.set("k", self.one_of("a", self.text("x"))))

    def test_bounds(self):
        self.rejected("TK2018", self.set("a", self.at("t", 0)))
        self.rejected("TK2018", self.set("a", self.at("m", 0, 3)))
        self.rejected("TK2031", self.set("a", self.at("m", 0)))
        self.rejected("TK2031", self.set("a", self.at("t", 1, 1)))
        self.rejected("TK2020", self.set("a", self.at("m", 0, "k")))
        self.rejected("TK2070", self.set("a", self.prop("m", "GetLength", 2)))

    def test_functions(self):
        self.rejected("TK2067", self.set("a", self.sat("Add", "k", 1)))
        self.rejected("TK2067", self.set("r", self.sat("Add", "r", self.real("1.0"))))
        self.rejected("TK2001", self.set("y", self.sat("Add", "y", "a")))
        self.rejected("TK2004", self.set("y", self.sat("Add", "y", 256)))
        self.rejected("TK2067", self.set("a", self.fn("abs", "u")))
        self.rejected("TK2069", self.set("a", self.fn("clamp", "a", 5, 2)))


class Priority(Extra):
    """The interpreter works on the tree, so a wrong table shows as a difference on the target."""

    def bare(self, node):
        """The node with an id for which redundant parentheses are left out."""
        from taktfuzz.ast.rewrite import map_nodes
        k = [1]

        def fix(n):
            k[0] += 3
            return type(n)(**{**{f: getattr(n, f) for f in n.__dataclass_fields__}, "nid": k[0]})
        return map_nodes(node, fix)

    def text_of(self, node):
        return Printer().whole(self.bare(node))

    def test_text(self):
        b = self.bin
        for node, text in (
                (b(b("a", "-", "b"), "-", "c"), "a - b - c"),
                (b("a", "-", b("b", "-", "c")), "a - (b - c)"),
                (b("a", "+", b("b", "*", "c")), "a + b * c"),
                (b(b("a", "+", "b"), "*", "c"), "(a + b) * c"),
                (b(b("a", "&", "b"), "|", b("b", "^", "c")), "a & b | b ^ c"),
                (b("a", "&", b("b", "|", "c")), "a & (b | c)"),
                (b(b("u", "<<", 2), "+", 1), "(u << 2) + 1"),
                (b("u", "<<", b("a", "+", 1)), "u << a + 1"),
                (self.cmp(b("a", "&", 3), "==", 1), "(a & 3) == 1"),
                (self.conv("byte", A.Neg(1, self.x("a"))), "(byte)-a"),
                (self.conv("EByte", A.Neg(1, self.x("a"))), "(EByte)(-a)"),
                (self.conv("byte", b("a", "+", 1)), "(byte)(a + 1)"),
                (A.Neg(1, A.Neg(1, self.x("a"))), "-(-a)"),
                (self.within("a", b("b", "-", 1), b("b", "+", 1)), "a in b - 1..b + 1"),
                (S.Ternary(1, self.x("k"), self.x("a"), S.Ternary(1, self.x("k2"), self.x("b"), self.x("c"))),
                 "k ? a : k2 ? b : c")):
            self.assertEqual(self.text_of(node), text)

    def test_values(self):
        b = self.bin
        for node, want in (
                (b(b("a", "-", "b"), "-", "c"), 2), (b(b("a", "/", "b"), "*", "c"), 10),
                (b("a", "-", b("b", "%", "c")), 12), (b(b("a", "&", "b"), "|", b("b", "^", "c")), 7),
                (b(b("a", "|", "b"), "^", "c"), 10), (b(self.inv("a"), "+", A.Neg(1, self.x("b"))), -20),
                (S.Ternary(1, self.cmp("a", "<", "b"), self.x("a"),
                           S.Ternary(1, self.cmp("b", "<", "c"), self.x("b"), self.x("c"))), 5)):
            self.assertEqual(self.values("n", A.Assign(1000, self.x("n"), self.bare(node)), a=13, b=6, c=5), [want])
        e = A.Logic(1, "||", self.x("k2"), A.Logic(1, "&&", self.cmp("a", "<", "b"), self.cmp("b", "!=", "c")))
        self.assertEqual(self.values("k", A.Assign(1000, self.x("k"), self.bare(e)), a=3, b=6, c=5), [1])


class Printing(Extra):
    def test_declarations(self):
        self.assertEqual(init_text("short[2, 3]", [1, 2, 3, 4, 5, 6]), "[[1, 2, 3], [4, 5, 6]]")
        self.assertEqual(init_text("EByte", 3), "EByte.Auto")
        self.assertEqual(init_text("EByte", 5), "(EByte)(5)")
        self.assertEqual(init_text("word", 255), "0xFF")
        t = parse("byte[-1..1, 0..1]")
        self.assertEqual((t.n, t.bounds, t.name), (6, ((-1, 1), (0, 1)), "byte[-1..1, 2]"))

    def test_program(self):
        text = Batch([self.case(self.set("a", self.at("m", 1, 2)))], 1).program()
        for line in ("enum EByte : byte", "    Off, Auto = 3, Manual, Late = 200", "enum EInt", "[Flags]",
                     "= c0.q[-1, 0];"):
            self.assertIn(line, text)
        self.assertEqual(priority.level(self.x("a")), priority.PRIMARY)


class Findings(Extra):
    """Hand cases of the compiler findings of block 2 (DESIGN.md, chapter 15)."""
    def test_n008_earlier_index_before_later_effects(self):
        self.assertEqual(self.values("ab", self.set("a", self.at("m", "b", self.inc("b", prefix=True))), b=0), [2, 1])
        self.assertEqual(self.values("a", self.set(self.at("m", "b", self.inc("b", prefix=True)), 9), self.set("a", self.at("m", 0, 1)),
                                     b=0), [9])

    def test_n009_computed_strings_in_a_list(self):
        self.assertEqual(self.value("k", self.one_of("s", self.bin("s", "+", self.text("a"))), s="on"), 0)
        self.assertEqual(self.value("k", self.one_of(self.bin("s", "+", self.text("n")), self.text("on"))), 0)
        self.assertEqual(self.value("k", self.one_of(self.bin("s", "+", self.text("n")), self.text("on")), s="o"), 1)

    def test_n010_target_is_the_index_of_the_source(self):
        at = lambda: S.Index(self.ids(), self.x("l"), self.bin(
            T.StrProp(self.ids(), "Length", self.x("s")), "-", 2))      # noqa: E731
        self.assertEqual(self.value("s", at(), s="x"), "cd")
        self.assertEqual(self.value("s", at(), s=""), "ab")


class Sources(test_e1.Provenance):
    def test_sources(self):
        for rules in (RB.RULES, RN.RULES, SB.RULES, SN.RULES):
            for rid, (source, statement) in rules.items():
                self.assertTrue(statement)
                self.resolve(source)


class Generator(unittest.TestCase):
    def test_semantic_rules_used(self):
        used = set()
        for seed in range(6):
            for c in generate(seed, cases=20).cases:
                it = Interpreter(c, R.check_case(c), trace=True)
                for k in range(len(c.steps)):
                    it.run_step(k)
                used |= {r for _, r in it.trace}
        self.assertEqual((set(SB.RULES) | set(SN.RULES)) - used, set())

    def test_json(self):
        for c in generate(78, cases=12).cases:
            again = A.from_json(A.to_json(c))
            self.assertEqual(Printer().block(again.steps[0], ""), Printer().block(c.steps[0], ""))


class Minimizer(Extra):
    def small(self, needle, *stmts, **init):
        case, _ = MIN.minimize(self.case(*stmts, **init), lambda cs: [needle in MIN.program(x) for x in cs],
                               log=lambda *_: None)
        return [type(n).__name__ for n in A.walk(case.steps)]

    def test_shrinks_to_the_construct(self):
        noise = self.set("b", self.bin("a", "+", 3))
        self.assertEqual(self.small(" in [", noise, self.set("k", self.one_of(self.bin("a", "+", "b"), 1, "c"))).count(
            "InList"), 1)
        kinds = self.small("saturatingAdd", noise, self.set("y", self.sat("Add", "y", self.at("bs", "a"))))
        self.assertEqual((kinds.count("Saturate"), kinds.count("Index"), kinds.count("Assign")), (1, 0, 1))


if __name__ == "__main__":
    unittest.main()
