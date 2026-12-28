"""Generator of fragment 5: cases of the world `nodes` (three Node instances and two handlers). Steps call the
methods of the instances as statements and inside expressions, and read their members."""
from ..ast import calls as C
from ..ast import scalars as A
from ..ast import structs as S
from ..ast import worlds
from ..rules.calls import check_world
from .reactive import ReactiveGen

INSTANCES = ("n0", "n1", "n2")
MEMBERS = ("id", "nb", "ns", "ni", "tr")         # integer members a step may read


class CallGen(ReactiveGen):
    FRAGMENT = 5
    WORLD = worlds.NODES

    def __init__(self, rng, **kw):
        super().__init__(rng, **kw)
        self.ann.update(check_world(self.WORLD, self.case))

    def world_name(self):
        return self.WORLD.name

    def make_fields(self):
        return super().make_fields() + list(self.WORLD.fields())

    def instance(self):
        return A.Field(self.id(), self.r.choice(INSTANCES))

    def narrow(self, t, depth):
        """An argument of a narrow parameter: an explicit conversion, a small constant or a field of the type."""
        if self.r.random() < 0.3:
            return A.Lit(self.id(), self.r.randint(0, 100))
        return A.Convert(self.id(), t, self.int_expr(depth))

    def call(self, depth):
        """An expression call of a method with a result."""
        r = self.r
        m = r.choice(["M1", "M1", "M2", "M3", "M4", "M8"])
        if m in ("M1", "M8"):
            args = (self.int_expr(depth),)
        elif m == "M2":
            args = (self.narrow("short", depth),) + ((self.int_expr(depth),) if r.random() < 0.4 else ())
        elif m == "M3":
            args = (self.narrow("byte", depth),)
        else:
            args = (self.struct_place(),)
        return C.Call(self.id(), self.instance(), m, args)

    def call_stmt(self, depth):
        r = self.r
        m = r.choice(["M1", "M2", "M2", "M3", "M4", "M6", "M7", "M7"])
        if m == "M6":
            return C.CallStmt(self.id(), C.Call(self.id(), self.instance(), "M6", (self.str_expr(depth),)))
        if m == "M7":
            args = (self.narrow("short", depth),) + ((self.int_expr(depth),) if r.random() < 0.4 else ())
            return C.CallStmt(self.id(), C.Call(self.id(), self.instance(), "M7", args))
        return C.CallStmt(self.id(), self.call(depth))

    # --- hooks of the base

    def int_leaf(self):
        if self.r.random() < 0.12:
            return S.Member(self.id(), self.instance(), self.r.choice(MEMBERS))
        return super().int_leaf()

    def int_expr(self, depth):
        if depth > 0 and self.r.random() < 0.08:
            n = self.call(depth - 1)
            if self.ok(n):
                return n
        return super().int_expr(depth)

    def stmt(self, depth):
        if self.r.random() < 0.2:
            return self.call_stmt(1)
        return super().stmt(depth)

