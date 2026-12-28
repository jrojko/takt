"""Generator of fragment 7: cases of the world `cells` (Cell[4] with out parameters, an event and two handlers of the
whole array). Steps call Set and TryTake with out places or out declarations, call in bulk, walk the cells with
foreach and project them with aggregates whose calls emit."""
from ..ast import calls as C
from ..ast import cells as K
from ..ast import refs as R
from ..ast import scalars as A
from ..ast import structs as S
from ..ast import worlds
from ..ast.types import INT, SHORT, is_int, parse
from ..rules.calls import check_world
from .reactive import ReactiveGen


class CellGen(ReactiveGen):
    FRAGMENT = 7
    WORLD = worlds.CELLS

    def __init__(self, rng, **kw):
        super().__init__(rng, **kw)
        self.ann.update(check_world(self.WORLD, self.case))
        self.locals = 0

    def world_name(self):
        return self.WORLD.name

    def make_fields(self):
        return super().make_fields() + list(self.WORLD.fields())

    def cell(self):
        r = self.r.random()
        if r < 0.5:
            i = self.lit(self.r.randint(0, 3))
        else:
            i = A.Binary(self.id(), "&", self.int_expr(1), self.lit(3))
        return S.Index(self.id(), self.f("cells"), i)

    def effect_arg(self, depth=1):
        """An int argument whose value may depend on order: v++ of a field or a cell the call itself changes."""
        r = self.r.random()
        if r < 0.3:
            names = self.names(lambda t: t == INT)
            if names:
                return S.IncDec(self.id(), "++", False, self.f(self.r.choice(names)))
        if r < 0.5:
            return S.Member(self.id(), self.cell(), "v")
        return self.int_expr(depth)

    def out_place(self, t):
        """A writable place of exactly the type t: a field, a member of a struct, or a member of a cell."""
        r = self.r.random()
        if r < 0.35:
            return S.Member(self.id(), self.cell(), "v" if t == INT else "w")
        if r < 0.6:
            p, pt = self.place_of(lambda x: x == t)
            if p is not None:
                return p
        names = self.names(lambda x: x == t)
        if names:
            return self.f(self.r.choice(names))
        return S.Member(self.id(), self.cell(), "v" if t == INT else "w")

    # --- expressions

    def elem_leaf(self, depth):
        r = self.r.random()
        if r < 0.35:
            return R.Elem(self.id(), "cells", "v", None)
        if r < 0.6:
            return R.Elem(self.id(), "cells", "w", None)
        return R.Elem(self.id(), "cells", "Bump", (self.int_expr(depth),))

    def aggregate(self, depth):
        r = self.r
        op = r.choice(["sum", "min", "max", "avg", "count"])
        if op == "count":
            proj = A.Compare(self.id(), r.choice(["<", ">", "==", "!="]), self.elem_leaf(depth), self.int_expr(depth))
            return R.Aggregate(self.id(), op, proj, None)
        c = r.random()
        if c < 0.3:
            proj = self.elem_leaf(depth)
        elif c < 0.5:
            proj = A.Binary(self.id(), "*", self.elem_leaf(depth), self.lit(r.randint(100, 3000)))
        else:
            proj = A.Binary(self.id(), r.choice("+-*"), self.elem_leaf(depth), self.int_expr(depth))
        empty = self.int_expr(depth) if op != "sum" and r.random() < 0.3 else None
        n = R.Aggregate(self.id(), op, proj, empty)
        a = self.type_of(n)
        if a is not None and not is_int(a.type):
            return A.Convert(self.id(), "int", n)
        return n

    def int_leaf(self):
        if self.r.random() < 0.1:
            return S.Member(self.id(), self.cell(), self.r.choice(["v", "w"]))
        return super().int_leaf()

    def call(self, depth):
        return C.Call(self.id(), self.cell(), "Bump", (self.effect_arg(depth),))

    def int_expr(self, depth):
        k = self.r.random()
        if depth > 0 and k < 0.06:
            n = self.call(depth - 1)
            if self.ok(n):
                return n
        elif depth > 0 and k < 0.1:
            n = self.aggregate(depth - 1)
            if self.ok(n):
                return n
        return super().int_expr(depth)

    def bool_expr(self, depth):
        if depth > 0 and self.r.random() < 0.06:
            proj = A.Compare(self.id(), self.r.choice([">", "<"]), self.elem_leaf(depth - 1), self.int_expr(depth - 1))
            n = R.Aggregate(self.id(), self.r.choice(["any", "all", "none"]), proj, None)
            if self.ok(n):
                return n
        return super().bool_expr(depth)

    # --- statements

    def use(self, name, t):
        """target = name op expression."""
        p, tt = self.target()
        x = A.Binary(self.id(), self.r.choice("+-*"), self.f(name), self.int_expr(1))
        if is_int(tt):
            return A.Assign(self.id(), p, A.Convert(self.id(), tt.name, x))
        return A.Compound(self.id(), S.Member(self.id(), self.cell(), "v"), "+", x)

    def with_local(self, name, t, first):
        """first, then statements that see the local `name` of type t."""
        self.scopes.append({name: (t, "")})
        try:
            body = [first, self.use(name, t)]
            if self.r.random() < 0.4:
                body.append(self.stmt(0))
            return tuple(body)
        finally:
            self.scopes.pop()

    def cell_stmt(self):
        r = self.r
        c = r.random()
        self.locals += 1
        name = f"o{self.locals}"
        if c < 0.3:
            return C.CallStmt(self.id(), C.Call(self.id(), self.cell(), "Set",
                                                (self.effect_arg(2), K.OutArg(self.id(), self.out_place(INT)))))
        if c < 0.45:
            call = C.CallStmt(self.id(), C.Call(self.id(), self.cell(), "Set",
                                                (self.int_expr(2), K.OutArg(self.id(), None, "int", name))))
            return K.Block(self.id(), self.with_local(name, INT, call))
        if c < 0.6:
            cond = C.Call(self.id(), self.cell(), "TryTake", (self.effect_arg(2), K.OutArg(self.id(), None, "short",
                                                                                            name)))
            self.scopes.append({name: (SHORT, "")})
            try:
                then = (self.use(name, SHORT),)
                els = (self.use(name, SHORT),) if r.random() < 0.5 else ()
            finally:
                self.scopes.pop()
            return K.Block(self.id(), (A.If(self.id(), cond, then, els),))
        if c < 0.72:
            cond = C.Call(self.id(), self.cell(), "TryTake", (self.effect_arg(2),
                                                              K.OutArg(self.id(), self.out_place(SHORT))))
            return A.If(self.id(), cond, (self.stmt(0),), ())
        if c < 0.85:
            return R.BulkCall(self.id(), self.f("cells"), "Shift", (self.effect_arg(2),))
        body = [C.CallStmt(self.id(), C.Call(self.id(), self.f(name), "Shift", (self.int_expr(2),)))]
        self.scopes.append({name: (parse("Cell"), "ref")})
        try:
            if r.random() < 0.5:
                body.append(self.stmt(0))
        finally:
            self.scopes.pop()
        return R.Foreach(self.id(), name, "Cell", False, self.f("cells"), tuple(body))

    def stmt(self, depth):
        if self.free() and self.r.random() < 0.22:
            return self.cell_stmt()
        return super().stmt(depth)
