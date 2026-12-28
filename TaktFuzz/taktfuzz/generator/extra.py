"""Valid-mode generator of block 2: word and dword, single bits and bit ranges, enums and [Flags], chained
comparison, `in`, arrays with explicit bounds and more dimensions, saturated arithmetic and the constants of types.

It stands between fragments 1-4 and the worlds, so every world case has these constructs too. A case gets only some of
the field groups, to keep the snapshots short.
"""
from dataclasses import replace

from ..ast import bits as B
from ..ast import bounds as N
from ..ast import reals as RL
from ..ast import refs as R
from ..ast import scalars as A
from ..ast import structs as S
from ..ast.types import (BOOL, BYTE, DOUBLE, DWORD, ENUMS, FLOAT, INT_TYPES, WORD, ArrT, is_bits, is_enum, is_flags,
                         is_int, is_num, is_real, is_scalar, is_str, parse)
from ..rules.scalars import WIDEN, implicit
from .structs import StructGen

GROUPS = ("bits", "enums", "flags", "vector", "matrix")
PLAIN = [t for t in ENUMS.values() if not t.flags]
FLAGS = [t for t in ENUMS.values() if t.flags]
VECTORS = ["int[1..3]", "short[-2..1]", "byte[1..2]", "string[8][-1..1]", "float[1..2]", "uint[5..7]", "bool[1..3]"]
MATRICES = ["int[2, 3]", "short[1..2, 2]", "byte[-1..1, 0..1]", "string[8][2, 1..2]", "int[2, 2, 2]", "word[2, 2]",
            "EByte[1..2, 2]"]
RADIX = ["x", "x", "x", "x_", "X", "b", "b_", "o"]
RELATIONS = ["<", "<=", ">", ">="]


class ExtraGen(StructGen):
    FRAGMENT = 9

    # --- fields

    def make_fields(self):
        fields = super().make_fields()
        r = self.r
        types = []
        for g in r.sample(GROUPS, r.choice([2, 3, 3, 4])):
            if g == "bits":
                types += ["word", "dword"] + (["word[2]"] if r.random() < 0.4 else ["word"])
            elif g == "enums":
                e = r.choice(PLAIN).name
                types += [e, e] + ([f"{e}[2]"] if r.random() < 0.3 else [])
            elif g == "flags":
                types += [r.choice(FLAGS).name] * 2
            else:
                types.append(r.choice(VECTORS if g == "vector" else MATRICES))
        for t in types:
            t = parse(t)
            init = [self.const_for(t.elem) for _ in range(t.n)] if isinstance(t, ArrT) else self.const_for(t)
            fields.append(A.FieldDecl(f"v{len(fields)}", t.name, init))
        return fields

    def const_for(self, t):
        r = self.r
        if is_bits(t):
            return r.choice([0, 1, t.hi, t.hi // 2 + 1, r.randint(0, t.hi), r.randint(0, t.hi)])
        if is_enum(t):
            return r.choice(t.members)[1]
        return r.randint(0, 1) if t == BOOL else super().const_for(t)

    def bounded(self, pred):
        return self.composite(lambda t: isinstance(t, ArrT) and t.bounds is not None and pred(t.elem))

    def within(self, lo, hi):
        """An index inside lo..hi: a constant, a masked expression, rarely a loop counter or a side effect."""
        r = self.r
        n = hi - lo + 1
        i = self.local_leaf(is_int, 0.25)
        if i is not None:
            return i
        if r.random() < 0.3:
            return self.lit(r.randint(lo, hi))
        mask = 3 if n >= 4 else 1
        i = A.Binary(self.id(), "&", self.int_expr(1), self.lit(mask))
        if n == 3 and r.random() < 0.6:
            i = A.Binary(self.id(), "%", A.Binary(self.id(), "&", self.int_expr(1), self.lit(7)), self.lit(3))
        if lo == 0:
            return i
        return A.Binary(self.id(), "+" if lo > 0 else "-", i, self.lit(abs(lo)))

    def element(self, name):
        t = self.case.field_type(name)
        ks = tuple(self.within(lo, hi) for lo, hi in t.dims)
        return S.Index(self.id(), self.f(name), ks[0]) if len(ks) == 1 else N.IndexN(self.id(), self.f(name), ks)

    def element_of(self, pred):
        names = self.bounded(pred)
        return self.element(self.r.choice(names)) if names else None

    # --- words, enums

    def leaf_of(self, t):
        """A place of the type t (a word, dword or enum), or None."""
        r = self.r
        n = self.local_leaf(lambda x: x == t)
        if n is not None:
            return n
        if r.random() < 0.3:
            n = self.element_of(lambda x: x == t)
            if n is not None:
                return n
        names = self.names(lambda x: x == t)
        arrays = self.composite(lambda x: isinstance(x, ArrT) and x.bounds is None and x.elem == t)
        if arrays and r.random() < 0.3:
            return S.Index(self.id(), self.f(r.choice(arrays)), self.index(2))
        return self.f(r.choice(names)) if names else None

    def constant(self, v):
        return A.Lit(self.id(), v, self.r.choice(RADIX + [""] * 3))

    def bits_leaf(self, t):
        r = self.r
        k = r.random()
        if k < 0.5:
            n = self.leaf_of(t)
            if n is not None:
                return n
        if k < 0.7:                                         # a narrower type that widens
            names = self.names(lambda x: t.name in WIDEN.get(x.name, ()))
            if names:
                return self.f(r.choice(names))
        if k < 0.85:
            return self.constant(r.choice([1, 0x80, 0xFF, 0x8000, t.hi, r.randint(0, t.hi)]))
        if k < 0.88:
            return N.TypeConst(self.id(), t.name, "MaxValue")
        return A.Convert(self.id(), t.name, self.int_expr(1))

    def bits_expr(self, t, depth):
        """An expression of type t (word or dword) or one that widens to it."""
        r = self.r
        if depth <= 0 or r.random() < 0.3:
            return self.bits_leaf(t)
        for _ in range(8):
            k = r.random()
            if k < 0.5:
                pair = [self.bits_expr(t, depth - 1), self.bits_expr(t, depth - 1)]
                if r.random() < 0.25:                       # a constant taken by its bits
                    pair[1] = self.lit(r.choice([-1, -2, 0x12345, 65535, 0xF0F0F0F0]))
                r.shuffle(pair)
                n = A.Binary(self.id(), r.choice("&|^"), *pair)
            elif k < 0.72:
                count = self.lit(r.randint(0, 31)) if r.random() < 0.6 else \
                    A.Binary(self.id(), "&", self.int_expr(1), self.lit(15))
                n = A.Binary(self.id(), r.choice(["<<", ">>"]), self.bits_expr(t, depth - 1), count)
            elif k < 0.88:
                n = A.BitNot(self.id(), self.bits_expr(t, depth - 1))
            elif k < 0.95:
                n = S.Ternary(self.id(), self.bool_expr(depth - 1), self.as_type(t, self.bits_expr(t, depth - 1)),
                              self.as_type(t, self.bits_expr(t, depth - 1)))
            else:
                n = self.switch_expr(depth - 1, lambda d: self.as_type(t, self.bits_expr(t, d)))
            if n is not None and self.ok(n):
                return n
        return self.bits_leaf(t)

    def as_type(self, t, n):
        a = self.type_of(n)
        return n if a is None or a.type == t else A.Convert(self.id(), t.name, n)

    def enum_expr(self, t, depth):
        r = self.r
        k = r.random()
        if depth > 0 and t.flags and k < 0.45:
            n = A.BitNot(self.id(), self.enum_expr(t, depth - 1)) if k < 0.12 else \
                A.Binary(self.id(), r.choice("&|^"), self.enum_expr(t, depth - 1), self.enum_expr(t, depth - 1))
            if self.ok(n):
                return n
        elif depth > 0 and k < 0.55:
            n = S.Ternary(self.id(), self.bool_expr(depth - 1), self.enum_expr(t, depth - 1),
                          self.enum_expr(t, depth - 1))
            if self.ok(n):
                return n
        elif depth > 0 and k < 0.6:
            n = self.switch_expr(depth - 1, lambda d: self.enum_expr(t, d))
            if n is not None:
                return n
        elif depth > 0 and k < 0.68:
            n = A.Convert(self.id(), t.name, self.int_expr(1))
            if self.ok(n):
                return n
        n = self.leaf_of(t) if k < 0.85 else None
        return n if n is not None else B.EnumLit(self.id(), t.name, r.choice(t.members)[0])

    def own_types(self, pred):
        """The word and enum types of the fields of the case."""
        out = {t for t in (self.case.field_type(n) for n in self.names(pred))}
        return sorted(out, key=lambda t: t.name)

    # --- bits of a register

    def register(self):
        """(place of a byte, word or dword, its type)"""
        r = self.r
        types = [t for t in (BYTE, WORD, DWORD)
                 if self.names(lambda x, t=t: x == t) or self.bounded(lambda x, t=t: x == t)]
        if not types:
            return None, None
        t = r.choice(types)
        n = self.leaf_of(t)
        return (n, t) if n is not None else (self.element_of(lambda x: x == t), t)

    def bit_index(self, t):
        r = self.r
        if r.random() < 0.5:
            return self.lit(r.choice([0, t.bits - 1, r.randrange(t.bits), r.randrange(t.bits)]))
        i = self.local_leaf(is_int, 0.4)
        return i if i is not None else A.Binary(self.id(), "&", self.int_expr(1), self.lit(t.bits - 1))

    def changing(self, name):
        """name++, --name, ...: read after an earlier operand that is the same variable."""
        return S.IncDec(self.id(), self.r.choice(["++", "--"]), self.r.random() < 0.5, self.f(name))

    def shift_chain(self):
        """x << a >> b: operators of one level, which only their associativity groups."""
        r = self.r
        names = self.names(lambda t: t.name in ("uint", "ushort", "byte"))
        if not names:
            return None
        n = self.f(r.choice(names))
        for _ in range(r.choice([2, 2, 3])):
            count = self.lit(r.randint(1, 9)) if r.random() < 0.6 else \
                A.Binary(self.id(), "&", self.int_expr(0), self.lit(7))
            n = A.Binary(self.id(), r.choice(["<<", ">>"]), n, count)
        return n

    def range_of(self, t):
        r = self.r
        lo = r.randrange(t.bits)
        lo, hi = r.choice([(0, t.bits - 1), (lo, r.randint(lo, t.bits - 1)), (lo, r.randint(lo, t.bits - 1)), (lo, lo),
                           (t.bits // 2, t.bits - 1)])
        return lo, hi

    def bit_store(self):
        """r[i] = b; and r[lo..hi] = v; sometimes the right side changes the register itself."""
        r = self.r
        p, t = self.register()
        if p is None:
            return None
        again = isinstance(p, A.Field) and t == BYTE and r.random() < 0.15
        if r.random() < 0.5:
            v = self.bool_expr(2)
            if again:
                v = A.Compare(self.id(), r.choice(["==", "<", "!="]),
                              S.IncDec(self.id(), r.choice(["++", "--"]), r.random() < 0.5, self.f(p.name)),
                              self.int_leaf())
            return A.Assign(self.id(), S.Index(self.id(), p, self.bit_index(t)), v)
        lo, hi = self.range_of(t)
        w = hi - lo + 1
        k = r.random()
        if again:
            v = A.Binary(self.id(), "&", S.IncDec(self.id(), "++", r.random() < 0.5, self.f(p.name)),
                         self.lit((1 << w) - 1))
        elif k < 0.3:
            v = self.constant(r.choice([0, 1, (1 << w) - 1, r.randrange(1 << w)]))
        elif k < 0.45 and w == 32:
            v = self.int_expr(1) if r.random() < 0.5 else self.bits_expr(DWORD, 1)
        elif k < 0.6 and self.names(is_bits):
            v = A.Binary(self.id(), "&", self.leaf_of(self.own_types(is_bits)[0]), self.constant((1 << w) - 1))
        else:
            v = A.Binary(self.id(), "&", self.int_expr(2), self.constant((1 << w) - 1))
        return A.Assign(self.id(), B.BitRange(self.id(), p, lo, hi), v)

    # --- hooks of the base: integers and bools

    def int_leaf(self):
        r = self.r
        if r.random() < 0.12:
            n = self.element_of(is_int)
            if n is not None:
                return n
        n = super().int_leaf()
        if isinstance(n, A.Lit) and r.random() < 0.2:
            return replace(n, radix=r.choice(RADIX))
        return n

    def real_leaf(self):
        n = self.element_of(is_real) if self.r.random() < 0.1 else None
        return n if n is not None else super().real_leaf()

    def str_leaf(self):
        n = self.element_of(is_str) if self.r.random() < 0.15 else None
        return n if n is not None else super().str_leaf()

    def bool_leaf(self):
        n = self.element_of(lambda t: t == BOOL) if self.r.random() < 0.15 else None
        return n if n is not None else super().bool_leaf()

    def argument(self, t, depth):
        """An integer expression that converts to t implicitly."""
        n = self.int_expr(depth)
        a = self.type_of(n)
        return n if a is None or implicit(a.type, a.const, t) else A.Convert(self.id(), t.name, n)

    def new_int(self, depth):
        r = self.r
        if r.random() < 0.08:
            return self.shift_chain()
        k = r.random()
        if k < 0.3:
            x = self.int_expr(depth - 1)
            a = self.type_of(x)
            if a is None:
                return None
            y = self.argument(a.type, depth - 1)
            return N.Saturate(self.id(), r.choice(["saturatingAdd", "saturatingSub"]), x, y)
        if k < 0.45:
            x = self.int_expr(depth - 1)
            a = self.type_of(x)
            if a is None:
                return None
            names = self.names(is_int)
            if names and r.random() < 0.25:                 # a later argument changes the first one
                x = self.f(r.choice(names))
                t = self.type_of(x).type
                bounds = [self.changing(x.name), self.lit(r.choice([t.hi, t.hi // 2, 100]))]
                if r.random() < 0.5:
                    bounds = [self.lit(r.choice([t.lo, 0, 1])), bounds[0]]
                bounds = tuple(bounds)
            elif r.random() < 0.5:
                lo, hi = sorted(r.choice([0, 1, 10, 100, a.type.hi, a.type.lo, a.type.hi // 2]) for _ in range(2))
                bounds = (self.lit(lo), self.lit(hi))
            else:
                bounds = (self.argument(a.type, 0), self.argument(a.type, 0))
            return RL.MathFn(self.id(), "clamp", (x,) + bounds)
        if k < 0.55:
            return RL.MathFn(self.id(), "abs", (self.int_expr(depth - 1),))
        if k < 0.7:
            p, t = self.register()
            return None if p is None else B.BitRange(self.id(), p, *self.range_of(t))
        if k < 0.85:
            types = self.own_types(lambda t: is_bits(t) or is_enum(t))
            if not types:
                return None
            t = r.choice(types)
            v = self.bits_expr(t, depth - 1) if is_bits(t) else self.enum_expr(t, depth - 1)
            return A.Convert(self.id(), r.choice(INT_TYPES).name, v)
        if k < 0.93:
            t = r.choice(INT_TYPES + (WORD, DWORD))
            which = "BitCount" if is_bits(t) else r.choice(["MinValue", "MaxValue", "BitCount"])
            return N.TypeConst(self.id(), t.name, which)
        name = r.choice(self.composite(lambda t: isinstance(t, ArrT)))
        dims = self.case.field_type(name).dims
        which = r.choice(["Length", "Rank", "LowerBound", "UpperBound", "GetLength", "GetLowerBound", "GetUpperBound"])
        return N.ArrProp(self.id(), self.f(name), which, r.randrange(len(dims)) if which.startswith("Get") else None)

    def int_expr(self, depth):
        if depth > 0 and self.r.random() < 0.13:
            n = self.new_int(depth)
            if n is not None and self.ok(n):
                return n
        return super().int_expr(depth)

    def compared(self, depth):
        """(function giving operands of one kind, ordered)"""
        r = self.r
        k = r.random()
        types = self.own_types(lambda t: is_bits(t) or is_enum(t))
        if types and k < 0.35:
            t = r.choice(types)
            return (lambda: self.bits_expr(t, depth), False) if is_bits(t) else (lambda: self.enum_expr(t, depth), True)
        if k < 0.5:                                         # of one type, so that the three of `in` always meet
            t = r.choice([FLOAT, DOUBLE])
            return lambda: self.as_type(t, self.real_operand(depth)), True
        if k < 0.57:
            return lambda: self.str_expr(depth), False
        return lambda: self.int_expr(depth), True

    def new_bool(self, depth):
        r = self.r
        k = r.random()
        make, ordered = self.compared(depth - 1)
        if k < 0.15:
            p, t = self.register()
            if p is None:
                return None
            if is_bits(t) and r.random() < 0.3:
                p = self.bits_expr(t, 1)
            if isinstance(p, A.Field) and t == BYTE and r.random() < 0.3:       # the index changes the register
                return S.Index(self.id(), p, A.Binary(self.id(), "&", self.changing(p.name), self.lit(t.bits - 1)))
            return S.Index(self.id(), p, self.bit_index(t))
        if k < 0.28 and self.own_types(is_flags):
            t = r.choice(self.own_types(is_flags))
            return B.HasFlag(self.id(), r.choice(["HasAny", "HasAll"]), self.enum_expr(t, depth - 1),
                             self.enum_expr(t, depth - 1))
        if k < 0.42:
            return A.Compare(self.id(), r.choice(["==", "!="] + (RELATIONS if ordered else [])), make(), make())
        if k < 0.6 and ordered:
            m = r.choice([2, 2, 3])
            up = r.random() < 0.85
            ops = tuple(r.choice(RELATIONS[:2] if up else RELATIONS) for _ in range(m))
            return N.Chain(self.id(), ops, tuple(make() for _ in range(m + 1)))
        if k < 0.75 and ordered:
            lo, hi = make(), make()
            if r.random() < 0.4:
                a, b = sorted(r.choice([-5, 0, 1, 7, 100, 1000, 65536]) for _ in range(2))
                make, lo, hi = (lambda: self.int_expr(depth - 1)), self.lit(a), self.lit(b)
            return N.InRange(self.id(), make(), lo, hi)
        if k < 0.9:
            items = [make() for _ in range(r.choice([0, 1, 2, 3, 3]))]
            x = make()
            if items and r.random() < 0.4 and isinstance(x, A.Field):
                items.insert(r.randint(0, len(items)), self.f(x.name))
            return N.InList(self.id(), x, tuple(items))
        name = r.choice(self.composite(lambda t: isinstance(t, ArrT) and is_scalar(t.elem)))
        return N.InArray(self.id(), self.of_type(self.case.field_type(name).elem, depth - 1), self.f(name))

    def of_type(self, t, depth):
        if is_enum(t):
            return self.enum_expr(t, depth)
        if is_bits(t):
            return self.bits_expr(t, depth)
        if is_str(t):
            return self.str_expr(depth)
        if t == BOOL:
            return self.bool_expr(depth)
        return self.real_operand(depth) if is_real(t) else self.int_expr(depth)

    def bool_expr(self, depth):
        if depth > 0 and self.r.random() < 0.33:
            n = self.new_bool(depth)
            if n is not None and self.ok(n):
                return n
        return super().bool_expr(depth)

    def local_types(self):
        return super().local_types() + tuple(self.own_types(lambda t: is_bits(t) or is_enum(t)))

    def value_for(self, tt, depth):
        if is_enum(tt):
            return self.enum_expr(tt, depth)
        if is_bits(tt):
            n = self.bits_expr(tt, depth)
            a = self.type_of(n)
            return n if a is None or implicit(a.type, a.const, tt) else A.Convert(self.id(), tt.name, n)
        return super().value_for(tt, depth)

    # --- switch

    def selector(self):
        r = self.r
        types = self.own_types(lambda t: is_bits(t) or is_enum(t))
        if types and r.random() < 0.3:
            t = r.choice(types)
            if is_enum(t):
                return self.enum_expr(t, 1), t, lambda: r.choice(t.members)[1]
            name = r.choice(self.names(lambda x: x == t))
            init = self.case.field(name).init
            return self.f(name), t, lambda: r.choice([init, 0, 1, t.hi, r.randint(0, t.hi)])
        return super().selector()

    def label(self, v, t):
        if is_enum(t):
            name = next((m for m, x in t.members if x == v), None)
            return B.EnumLit(self.id(), t.name, name) if name else A.Convert(self.id(), t.name, self.lit(v))
        return self.constant(v) if is_bits(t) else super().label(v, t)

    # --- statements

    def new_stmt(self):
        r = self.r
        k = r.random()
        if k < 0.35:
            return self.bit_store()
        types = self.own_types(lambda t: is_bits(t) or is_enum(t))
        if k < 0.75 and types:
            t = r.choice(types)
            p = self.leaf_of(t)
            if is_bits(t) and r.random() < 0.4:
                op = r.choice(["&", "|", "^", "<<", ">>"])
                return A.Compound(self.id(), p, op, self.bits_expr(t, 2) if op in "&|^" else
                                  A.Binary(self.id(), "&", self.int_expr(1), self.lit(15)))
            if is_flags(t) and r.random() < 0.6:
                if r.random() < 0.5:
                    return A.Compound(self.id(), p, r.choice("&|^"), self.enum_expr(t, 2))
                return B.FlagsCall(self.id(), p, r.choice(["Set", "Clear", "Toggle"]), self.enum_expr(t, 2))
            return A.Assign(self.id(), p, self.value_for(t, self.depth))
        names = self.bounded(is_scalar)
        if not names:
            return None
        p = self.element(r.choice(names))
        a = self.type_of(p)
        if a is None:
            return None
        t = a.type
        if is_num(t) and r.random() < 0.4:
            if r.random() < 0.5:
                return S.IncDec(self.id(), r.choice(["++", "--"]), r.random() < 0.5, p)
            return A.Compound(self.id(), p, r.choice("+-*"), self.int_expr(1) if is_int(t) else self.real_operand(0))
        return A.Assign(self.id(), p, self.bool_expr(self.depth) if t == BOOL else self.value_for(t, self.depth))

    def walk_elements(self, depth):
        """foreach (T x in a) over an array of scalars, by rows; the first statement reads the element."""
        name = self.r.choice(self.composite(lambda t: isinstance(t, ArrT) and is_scalar(t.elem)))
        t = self.case.field_type(name).elem
        targets = self.names(lambda x: x == t)
        x = self.new_local()
        self.scopes.append({x: (t, "ro")})
        try:
            if targets and self.r.random() < 0.6:
                p = self.f(self.r.choice(targets))
                first = A.Compound(self.id(), p, "+", self.f(x)) if is_int(t) else A.Assign(self.id(), p, self.f(x))
            else:
                bools = self.names(lambda x: x == BOOL)
                first = A.If(self.id(), A.Compare(self.id(), "==", self.f(x), self.of_type(t, 0)),
                             (A.Assign(self.id(), self.f(self.r.choice(bools)), self.bool_expr(1)),), ())
            return R.Foreach(self.id(), x, t.name, False, self.f(name), (first,) + self.body(depth, "loop", (0, 1)))
        finally:
            self.scopes.pop()

    def stmt(self, depth):
        if depth > 0 and self.r.random() < 0.02:
            return self.walk_elements(depth)
        if self.r.random() < 0.22:
            s = self.new_stmt()
            if s is not None:
                return s
        return super().stmt(depth)
