"""Valid-mode generator of fragment 3: string[N] fields, literals, +, +=, comparisons, the methods with positions
and counts of any integer type (also negative and past the end at run time), Length, IndexOf and the other
properties, and interpolation with plain holes, D1-D9 and F0-F9 (often on a value next to a half, R3-08).

Capacities stay at most 32, the width of the result array obsS, so every observed string is complete.

Two of three cases have one or two string[N tracked] (X30) with a small capacity, sometimes with an initializer
longer than N; the Truncated flag is observed as a bool column, read by `.Truncated`, and a tracked string is
appended to itself or to the other one (`t += t`, `t += u`).
"""
import math
from decimal import Decimal, ROUND_HALF_UP

from ..ast import reals as R
from ..ast import scalars as A
from ..ast import strings as T
from ..ast.types import REAL_TYPES, StrT, is_real, is_str, is_tracked
from .reals import RealGen

STRING_LITERALS = ["", "a", "Q7", "hello", "ABCDEFGHIJ", "xy z", "-", "Takt 2026", "aa", "lo"]
CAPACITIES = [4, 8, 12, 20, 32]
TRACKED_CAPACITIES = [4, 5, 8, 12]
METHODS = ["Left", "Right", "Substring", "Insert", "Remove", "Replace"]
TESTS = ["==", "!=", "<", ">=", "Contains", "StartsWith", "EndsWith"]


class StringGen(RealGen):
    FRAGMENT = 3

    def make_fields(self):
        fields = super().make_fields()
        k = len(fields)
        for _ in range(3):
            cap = self.r.choice(CAPACITIES)
            init = self.r.choice([s for s in STRING_LITERALS if len(s) <= cap])
            fields.append(A.FieldDecl(f"v{k}", f"string[{cap}]", init))
            k += 1
        for _ in range(self.r.choice((0, 0, 1, 1, 1, 2))):
            cap = self.r.choice(TRACKED_CAPACITIES)
            init = self.r.choice(STRING_LITERALS if self.r.random() < 0.3 else
                                 [s for s in STRING_LITERALS if len(s) <= cap])
            fields.append(A.FieldDecl(f"v{k}", f"string[{cap} tracked]", init))
            k += 1
        return fields

    def tracked(self):
        return self.names(is_tracked)

    def strs(self):
        return self.names(is_str)

    # --- string expressions

    def local_types(self):
        return super().local_types() + (StrT(8), StrT(20))

    def str_leaf(self):
        n = self.local_leaf(is_str)
        if n is not None:
            return n
        if self.r.random() < 0.55:
            return A.Field(self.id(), self.r.choice(self.strs()))
        return T.StrLit(self.id(), self.r.choice(STRING_LITERALS))

    def pos_arg(self, depth):
        """A position or count: an integer of any type; a negative constant is TK2071, so it is made positive."""
        r = self.r
        if r.random() < 0.4:
            return A.Lit(self.id(), r.randint(0, 12))
        e = self.int_expr(depth)
        a = self.type_of(e)
        if a is None:
            return A.Lit(self.id(), r.randint(0, 12))
        if a.const is not None and a.const < 0:
            return A.Lit(self.id(), -a.const if a.const >= -2147483647 else 1)
        return e

    def str_expr(self, depth):
        r = self.r
        if depth <= 0 or r.random() < 0.25:
            return self.str_leaf()
        if r.random() < 0.05:
            n = self.switch_expr(depth - 1, self.str_expr)
            if n is not None:
                return n
        for _ in range(12):
            c = r.random()
            if c < 0.2:
                n = A.Binary(self.id(), "+", self.str_expr(depth - 1), self.str_expr(depth - 1))
            elif c < 0.35:
                n = self.fixed_interp(depth)
            elif c < 0.5:
                n = self.interp(depth)
            else:
                n = self.method(depth)
            if self.ok(n):
                return n
        return self.str_leaf()

    def method(self, depth):
        r = self.r
        m = r.choice(METHODS)
        s = self.str_expr(depth - 1)
        if m in ("Left", "Right"):
            args = (self.pos_arg(depth - 1),)
        elif m == "Insert":
            args = (self.pos_arg(depth - 1), self.str_expr(depth - 1))
        elif m == "Replace":
            args = (self.pos_arg(depth - 1), self.pos_arg(depth - 1), self.str_expr(depth - 1))
        else:
            args = (self.pos_arg(depth - 1), self.pos_arg(depth - 1))
        return T.StrMethod(self.id(), m, s, args)

    def interp(self, depth):
        """Plain holes of strings, bool and integers, and D1-D9."""
        r = self.r
        holes = []
        for _ in range(r.randint(1, 3)):
            pre = r.choice(["", "<", "v=", " ", "x"])
            k = r.random()
            if k < 0.5:
                x = self.int_expr(depth - 1)
                fmt = r.choice(["", "", f"D{r.randint(1, 9)}"])
            elif k < 0.75:
                x, fmt = self.str_expr(depth - 1), ""
            else:
                x, fmt = self.bool_expr(depth - 1), ""
            holes.append(T.Hole(self.id(), pre, x, fmt))
        return T.Interp(self.id(), tuple(holes), r.choice(["", ">", "!", "|"]))

    def fixed_interp(self, depth):
        """F0-F9 of a real, often a decimal next to a half that the binary value does not reach (R3-08)."""
        r = self.r
        digits = r.randint(0, 9)
        if r.random() < 0.4:
            x = R.RealLit(self.id(), self.near_half(digits))
            x = A.Convert(self.id(), "double", x)
            if r.random() < 0.5:
                x, y = self.pair(x, self.real_operand(0))
                x = A.Binary(self.id(), r.choice("+-"), x, y)
        else:
            x = self.real_operand(depth - 1)
        a = self.type_of(x)
        if a is not None and not is_real(a.type):
            x = A.Convert(self.id(), r.choice(REAL_TYPES).name, x)
        pre, post = r.choice(["", "<", "v="]), r.choice(["", ">", "|"])
        return T.Interp(self.id(), (T.Hole(self.id(), pre, x, f"F{digits}"),), post)

    def near_half(self, digits):
        r = self.r
        source = "0.5"
        for _ in range(400):
            frac = f"{r.randint(0, 10 ** digits - 1):0{digits}d}" if digits else ""
            source = f"{r.randint(0, 999)}.{frac}5"
            v = float(source)
            whole = math.floor(v)
            naive = whole * 10 ** digits + math.floor((v - whole) * 10 ** digits + 0.5)
            exact = int(Decimal(v).quantize(Decimal(1).scaleb(-digits), rounding=ROUND_HALF_UP) * 10 ** digits)
            if naive != exact or r.random() < 0.2:
                break
        return source

    def string_number(self, depth):
        r = self.r
        k = r.random()
        if k < 0.4:
            return T.StrProp(self.id(), "Length", self.str_expr(depth - 1))
        if k < 0.55:
            return T.StrProp(self.id(), r.choice(["Capacity", "FreeSpace"]), A.Field(self.id(), r.choice(self.strs())))
        return T.StrMethod(self.id(), "IndexOf", self.str_expr(depth - 1), (self.str_expr(depth - 1),))

    def string_test(self, depth):
        r = self.r
        if self.tracked() and r.random() < 0.25:
            return T.StrProp(self.id(), "Truncated", A.Field(self.id(), r.choice(self.tracked())))
        if r.random() < 0.2:
            if r.random() < 0.5:
                return T.StrProp(self.id(), "IsEmpty", self.str_expr(depth - 1))
            return T.StrProp(self.id(), "IsFull", A.Field(self.id(), r.choice(self.strs())))
        op = r.choice(TESTS)
        a, b = self.str_expr(depth - 1), self.str_expr(depth - 1)
        if op in ("Contains", "StartsWith", "EndsWith"):
            return T.StrMethod(self.id(), op, a, (b,))
        if isinstance(a, T.StrLit) and isinstance(b, T.StrLit):
            a = A.Field(self.id(), r.choice(self.strs()))
        return A.Compare(self.id(), op, a, b)

    # --- hooks of the base

    def int_expr(self, depth):
        if depth > 0 and self.r.random() < 0.1:
            n = self.string_number(depth)
            if self.ok(n):
                return n
        return super().int_expr(depth)

    def bool_expr(self, depth):
        if depth > 0 and self.r.random() < 0.15:
            n = self.string_test(depth)
            if self.ok(n):
                return n
        return super().bool_expr(depth)

    def value_for(self, tt, depth):
        if is_str(tt):
            return self.str_expr(depth)
        return super().value_for(tt, depth)

    def assign_stmt(self, k):
        if self.r.random() < 0.25:
            names = self.strs()
            if self.tracked() and self.r.random() < 0.4:
                names = self.tracked()
            name = self.r.choice(names)
            place = A.Field(self.id(), name)
            if k < 0.4 and self.r.random() < 0.3:
                source = self.r.choice(self.tracked()) if name in self.tracked() else name
                return A.Compound(self.id(), place, "+", A.Field(self.id(), source))    # t += t, t += u
            if k < 0.4:
                return A.Compound(self.id(), place, "+", self.str_expr(self.depth - 1))
            return A.Assign(self.id(), place, self.str_expr(self.depth))
        return super().assign_stmt(k)
