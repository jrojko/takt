"""Valid-mode generator of fragment 2: float and double fields, real literals, mixed arithmetic with explicit
conversions where no common type exists, division also by a run-time zero of either sign, NaN and the infinities
(constants and special fields), abs, sqrt, clamp, IsNaN/IsFinite/IsInfinity and comparisons with NaN.

Acceptance (generator policy, not semantics): an ordinary real field stays finite and within LIMIT; a special field
may hold NaN, an infinity or a value defined by the target (D-097, ch. 7.3), a finite value also within LIMIT.
"""
import math

from ..ast import reals as R
from ..ast import scalars as A
from ..ast.types import BOOL, DOUBLE, FLOAT, INT, INT_TYPES, REAL_TYPES, is_int, is_num, is_real, parse
from ..rules.scalars import implicit
from .scalars import CMP, ScalarGen, interesting

REAL_LITERALS = ["0.5", "1.25", "0.1", "2.75", "3.5", "0.3", "10.0", "1e3", "0.2", "1.1", "7.0", "0.125"]
LABELS = ["0.0", "0.1", "0.5", "1.5", "2.5", "3.5", "10.0", "100.0"]     # with the usual initial values
SPECIALS = ["NaN", "NaN", "PositiveInfinity", "NegativeInfinity"]
LIMIT = 1e7


class RealGen(ScalarGen):
    FRAGMENT = 2

    def make_fields(self):
        fields = super().make_fields()
        k = len(fields)
        r = self.r
        for t in (r.choice(REAL_TYPES), r.choice(REAL_TYPES), r.choice(REAL_TYPES)):
            fields.append(A.FieldDecl(f"v{k}", t.name, r.choice(["0.0", "1.5", "-0.1", "2.5", "0.1", "-3.75", "100.0"])))
            k += 1
        for t in (FLOAT, DOUBLE):
            init = f"{t.name}.{r.choice(SPECIALS)}" if r.random() < 0.8 else r.choice(["0.0", "-2.5"])
            fields.append(A.FieldDecl(f"v{k}", t.name, init, special=True))
            k += 1
        return fields

    def reals(self, special=None):
        return [f.name for f in self.fields if not f.mode and is_real(parse(f.type))
                and (special is None or f.special == special)]

    # --- real expressions

    def local_types(self):
        return super().local_types() + tuple(REAL_TYPES)

    def selector(self):
        """Also a real selector, with NaN and the infinities."""
        r = self.r
        if r.random() < 0.15:
            name = r.choice(self.reals(r.random() < 0.4))
            t = self.case.field_type(name)
            return A.Field(self.id(), name), t, lambda: r.choice(LABELS)
        return super().selector()

    def real_label(self, v):
        return R.RealLit(self.id(), v)

    def real_leaf(self):
        r = self.r
        n = self.local_leaf(is_real)
        if n is not None:
            return n
        c = r.random()
        if c < 0.55:
            return A.Field(self.id(), r.choice(self.reals(False)))
        if c < 0.8:
            return R.RealLit(self.id(), r.choice(REAL_LITERALS))
        if c < 0.92:
            return A.Field(self.id(), r.choice(self.reals(True)))
        return R.Special(self.id(), r.choice(["float", "double"]), r.choice(SPECIALS))

    def zero(self):
        """A run-time zero of either sign that the compiler does not fold."""
        name = self.r.choice(self.reals(False))
        z = A.Binary(self.id(), "-", A.Field(self.id(), name), A.Field(self.id(), name))
        return z if self.r.random() < 0.5 else A.Neg(self.id(), z)

    def pair(self, left, right):
        """Operands with a common type: convert the right one when the rules give none."""
        a, b = self.type_of(left), self.type_of(right)
        if a is None or b is None:
            return left, right
        if a.const is not None and b.const is not None:
            right = A.Convert(self.id(), self.r.choice(REAL_TYPES).name, self.real_operand(0, leaf=False))
            b = self.type_of(right)
        probe = A.Binary(self.id(), "+", left, right)
        if self.type_of(probe) is None:
            right = A.Convert(self.id(), a.type.name, right)
        return left, right

    def real_operand(self, depth, leaf=True):
        e = self.real_expr(depth) if (depth > 0 or not leaf) else self.real_leaf()
        a = self.type_of(e)
        if a is None:
            return A.Field(self.id(), self.r.choice(self.reals(False)))
        if not is_real(a.type):
            e = A.Convert(self.id(), self.r.choice(REAL_TYPES).name, e)
        return e

    def real_expr(self, depth):
        r = self.r
        if depth <= 0 or r.random() < 0.2:
            return self.real_leaf()
        if r.random() < 0.05:
            n = self.switch_expr(depth - 1, self.real_expr)
            if n is not None:
                return n
        for _ in range(12):
            c = r.random()
            if c < 0.45:
                op = r.choice("+-*/")
                left = self.real_operand(depth - 1)
                right = self.zero() if op == "/" and r.random() < 0.3 else \
                    (self.real_operand(depth - 1) if r.random() < 0.7 else self.int_expr(depth - 1))
                left, right = self.pair(left, right)
                n = A.Binary(self.id(), op, left, right)
            elif c < 0.55:
                n = A.Convert(self.id(), r.choice(REAL_TYPES).name, self.num_expr(depth - 1))
            elif c < 0.62:
                n = A.Neg(self.id(), self.real_operand(depth - 1, leaf=False))
            elif c < 0.8:
                n = R.MathFn(self.id(), r.choice(["abs", "sqrt"]), (self.real_operand(depth - 1),))
            else:
                n = self.clamp(depth - 1)
            if self.ok(n):
                return n
        return self.real_leaf()

    def clamp(self, depth):
        x = self.real_operand(depth)
        a = self.type_of(x)
        t = a.type if a is not None else DOUBLE
        bounds = []
        for _ in range(2):
            b = self.num_expr(depth) if self.r.random() < 0.7 else self.real_leaf()
            ab = self.type_of(b)
            if ab is None or not implicit(ab.type, ab.const, t):
                b = A.Convert(self.id(), t.name, b)
            bounds.append(b)
        lo, hi = bounds
        n = R.MathFn(self.id(), "clamp", (x, lo, hi))
        if not self.ok(n):
            n = R.MathFn(self.id(), "clamp", (x, hi, lo))           # reversed constant bounds: TK2069
        return n

    def num_expr(self, depth):
        return self.real_expr(depth) if self.r.random() < 0.5 else self.int_expr(depth)

    # --- hooks of the base

    def int_expr(self, depth):
        if depth > 0 and self.r.random() < 0.08:
            n = A.Convert(self.id(), self.r.choice(INT_TYPES).name, self.real_operand(depth - 1))
            if self.ok(n):
                return n
        return super().int_expr(depth)

    def compare(self, depth):
        r = self.r
        if r.random() < 0.5:
            return super().compare(depth)
        x = self.real_operand(depth - 1) if r.random() < 0.8 else self.int_expr(depth - 1)
        y = self.real_operand(depth - 1)
        if r.random() < 0.3:
            x, y = r.choice([(self.special_leaf(), y), (x, self.special_leaf()), (self.special_leaf(), self.special_leaf())])
        x, y = self.pair(x, y)
        return A.Compare(self.id(), r.choice(CMP), x, y)

    def special_leaf(self):
        if self.r.random() < 0.5:
            return A.Field(self.id(), self.r.choice(self.reals(True)))
        return R.Special(self.id(), self.r.choice(["float", "double"]), self.r.choice(SPECIALS))

    def bool_expr(self, depth):
        if depth > 0 and self.r.random() < 0.15:
            x = self.special_leaf() if self.r.random() < 0.4 else self.real_operand(depth - 1)
            if self.r.random() < 0.4:
                x, y = self.pair(x, self.real_operand(0))
                x = A.Binary(self.id(), self.r.choice("+-*"), x, y)
            n = R.RealProp(self.id(), self.r.choice(["IsNaN", "IsFinite", "IsInfinity"]), x)
            if self.ok(n):
                return n
        return super().bool_expr(depth)

    def value_for(self, tt, depth):
        if not is_real(tt) and self.r.random() < 0.85:
            return super().value_for(tt, depth)
        value = self.real_expr(depth) if self.r.random() < 0.85 else self.int_expr(depth)
        a = self.type_of(value)
        if a is not None and not implicit(a.type, a.const, tt):
            value = A.Convert(self.id(), tt.name, value)
        return value

    def target(self):
        if self.r.random() < 0.35:
            name = self.r.choice(self.reals(True) if self.r.random() < 0.3 else self.reals(False))
            return A.Field(self.id(), name), self.case.field_type(name)
        return super().target()

    def assign_stmt(self, k):
        place, tt = self.target()
        if is_real(tt):
            if k < 0.45:
                op = self.r.choice("+-*/")
                v = self.zero() if op == "/" and self.r.random() < 0.3 else self.num_expr(self.depth - 1)
                a = self.type_of(v)
                probe = A.Compound(self.id(), place, op, v)
                if a is None or self.type_of_stmt(probe) is None:
                    v = A.Convert(self.id(), tt.name, v)
                return A.Compound(self.id(), place, op, v)
            return A.Assign(self.id(), place, self.value_for(tt, self.depth))
        if tt == BOOL:
            return A.Assign(self.id(), place, self.bool_expr(self.depth))
        return super().assign_stmt(k)

    def type_of_stmt(self, s):
        from ..rules.scalars import Reject, check_stmt
        try:
            check_stmt(self.case, s, dict(self.ann), self.scopes)
            return True
        except Reject:
            return None

    def value_ok(self, v, t, f):
        if not is_real(t) or v is None or not isinstance(v, float):
            return super().value_ok(v, t, f)
        if math.isfinite(v):
            return abs(v) <= LIMIT
        return f.special
