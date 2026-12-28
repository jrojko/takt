"""Valid-mode generator of fragment 4: struct fields P p0, p1 and P[2] pa, arrays short[4] and one more array of a
random element type, members and elements as operands and targets (indices masked into the bounds), struct
copies, ?:, ++ and -- as statements and inside expressions, and multiple assignment."""
from ..ast import scalars as A
from ..ast import structs as S
from ..ast import strings as T
from ..ast.types import BOOL, BYTE, FLOAT, INT, SHORT, ArrT, StrT, StructT, is_int, is_num, is_real, is_str, parse
from ..ast.world import struct_fields
from ..rules.scalars import implicit
from .strings import STRING_LITERALS, StringGen
from .scalars import interesting

P = StructT("P")
EXTRA = [INT, BYTE, FLOAT, StrT(8)]


class StructGen(StringGen):
    FRAGMENT = 4

    def make_fields(self):
        fields = super().make_fields()
        r = self.r
        k = len(fields)

        def struct_init(full=False):
            init = {}
            for m, ft, _ in struct_fields(P):
                if full or r.random() < 0.5:
                    init[m] = self.const_for(ft)
            return init

        fields.append(A.FieldDecl(f"v{k}", "P", struct_init()))
        fields.append(A.FieldDecl(f"v{k + 1}", "P", struct_init()))
        fields.append(A.FieldDecl(f"v{k + 2}", "P[2]", [struct_init(True), struct_init(True)]))
        fields.append(A.FieldDecl(f"v{k + 3}", "short[4]", [self.const_for(SHORT) for _ in range(4)]))
        elem, n = r.choice(EXTRA), r.choice([2, 4])
        fields.append(A.FieldDecl(f"v{k + 4}", f"{elem.name}[{n}]", [self.const_for(elem) for _ in range(n)]))
        return fields

    def const_for(self, t):
        if is_int(t):
            return interesting(self.r, t)
        if is_real(t):
            return self.r.choice(["0.0", "1.5", "-0.1", "2.5", "100.0"])
        if is_str(t):
            return self.r.choice([s for s in STRING_LITERALS if len(s) <= t.cap])
        return 0

    # --- places of the composite fields

    def composite(self, pred):
        return [f.name for f in self.fields if not f.mode and pred(parse(f.type))]

    def index(self, n):
        mask = n - 1
        i = self.local_leaf(is_int, 0.4)        # a loop counter as it is; outside the bounds the case is discarded
        if i is not None:
            return i
        i = self.int_expr(1)
        return A.Binary(self.id(), "&", i, A.Lit(self.id(), mask))

    def struct_place(self):
        if self.r.random() < 0.6:
            return A.Field(self.id(), self.r.choice(self.composite(lambda t: t == P)))
        name = self.composite(lambda t: isinstance(t, ArrT) and t.elem == P)[0]
        return S.Index(self.id(), A.Field(self.id(), name), self.index(2))

    def scalar_places(self, pred):
        """[(builder, type)] of member and element places whose type satisfies pred."""
        out = []
        for m, ft, _ in struct_fields(P):
            if pred(ft):
                out.append((lambda m=m: S.Member(self.id(), self.struct_place(), m), ft))
        for f in self.fields:
            t = parse(f.type)
            if not f.mode and isinstance(t, ArrT) and t.bounds is None and t.elem != P and pred(t.elem):
                out.append((lambda name=f.name, n=t.n: S.Index(self.id(), A.Field(self.id(), name), self.index(n)),
                            t.elem))
        return out

    def place_of(self, pred):
        places = self.scalar_places(pred)
        if not places:
            return None, None
        build, t = self.r.choice(places)
        return build(), t

    # --- hooks of the base

    def int_leaf(self):
        if self.r.random() < 0.25:
            p, _ = self.place_of(is_int)
            if p is not None:
                return p
        return super().int_leaf()

    def real_leaf(self):
        if self.r.random() < 0.15:
            p, _ = self.place_of(is_real)
            if p is not None:
                return p
        return super().real_leaf()

    def str_leaf(self):
        if self.r.random() < 0.15:
            p, _ = self.place_of(is_str)
            if p is not None:
                return p
        return super().str_leaf()

    def int_expr(self, depth):
        k = self.r.random()
        if depth > 0 and k < 0.06:
            n = S.Ternary(self.id(), self.bool_expr(depth - 1), self.int_expr(depth - 1), self.int_expr(depth - 1))
            if self.ok(n):
                return n
        elif depth > 0 and k < 0.1:
            n = self.incdec(is_int)
            if n is not None and self.ok(n):
                return n
        return super().int_expr(depth)

    def str_expr(self, depth):
        if depth > 0 and self.r.random() < 0.05:
            n = S.Ternary(self.id(), self.bool_expr(depth - 1), self.str_expr(depth - 1), self.str_expr(depth - 1))
            if self.ok(n):
                return n
        return super().str_expr(depth)

    def incdec(self, pred):
        if self.r.random() < 0.5:
            p, _ = self.place_of(pred)
        else:
            names = self.names(pred)
            p = A.Field(self.id(), self.r.choice(names)) if names else None
        if p is None:
            return None
        return S.IncDec(self.id(), self.r.choice(["++", "--"]), self.r.random() < 0.5, p)

    def target(self):
        if self.r.random() < 0.35:
            p, t = self.place_of(lambda t: is_num(t) or is_str(t))
            if p is not None:
                return p, t
        for _ in range(20):
            p, t = super().target()
            if is_num(t) or is_str(t) or t == BOOL:
                return p, t
        return p, t

    def stmt(self, depth):
        k = self.r.random()
        if k < 0.06:
            dst, src = self.struct_place(), self.struct_place()
            return A.Assign(self.id(), dst, src)
        if k < 0.12:
            n = self.incdec(is_num)
            if n is not None:
                return n
        if k < 0.18:
            return self.tuple_assign()
        if k < 0.2:
            n = self.string_copy()
            if n is not None:
                return n
        return super().stmt(depth)

    def real_expr(self, depth):
        if depth > 0 and self.r.random() < 0.04:
            n = self.deep_string()
            if n is not None and self.ok(n):
                return n
        return super().real_expr(depth)

    def deep_string(self):
        """Template of the risk pattern deep-string-operand (H-N-005): a - ((b - c) - s[(x ^ y) & m].Length) with
        real operands, so that the element address is computed above several waiting levels."""
        r = self.r
        arrays = self.composite(lambda t: isinstance(t, ArrT) and t.bounds is None and is_str(t.elem))
        if not arrays:
            return None
        name = r.choice(arrays)
        mask = parse(next(f.type for f in self.fields if f.name == name)).n - 1
        idx = A.Binary(self.id(), "&", A.Binary(self.id(), "^", self.int_expr(1), self.int_expr(1)), A.Lit(self.id(), mask))
        s = T.StrProp(self.id(), "Length", S.Index(self.id(), A.Field(self.id(), name), idx))
        b, c = self.pair(self.real_operand(0), self.real_operand(0))
        inner, s = self.pair(A.Binary(self.id(), "-", b, c), s)
        a, x = self.pair(self.real_operand(0), A.Binary(self.id(), "-", inner, s))
        return A.Binary(self.id(), r.choice("-*/"), a, x)

    def string_copy(self):
        """Template of the risk pattern self-copy (H-N-004): a[x & m] = a[y & m] of a string array, half the time with
        the same index field on both sides (equal at run time, not constant)."""
        arrays = self.composite(lambda t: isinstance(t, ArrT) and t.bounds is None and is_str(t.elem))
        ints = self.names(is_int)
        if not arrays or not ints:
            return None
        name = self.r.choice(arrays)
        mask = parse(next(f.type for f in self.fields if f.name == name)).n - 1
        i = self.r.choice(ints)
        j = i if self.r.random() < 0.5 else self.r.choice(ints)
        at = lambda f: S.Index(self.id(), A.Field(self.id(), name),                      # noqa: E731
                               A.Binary(self.id(), "&", A.Field(self.id(), f), A.Lit(self.id(), mask)))
        n = A.Assign(self.id(), at(i), at(j))
        return n

    def tuple_assign(self):
        targets, values = [], []
        for _ in range(self.r.randint(2, 3)):
            if self.r.random() < 0.15:
                p, t = self.struct_place(), P
                v = self.struct_place()
            else:
                p, t = self.target()
                v = self.bool_expr(self.depth - 1) if t == BOOL else self.value_for(t, self.depth - 1)
                a = self.type_of(v)
                if a is not None and is_num(t) and not implicit(a.type, a.const, t):
                    v = A.Convert(self.id(), t.name, v)
            targets.append(p)
            values.append(v)
        return S.TupleAssign(self.id(), tuple(targets), tuple(values))
