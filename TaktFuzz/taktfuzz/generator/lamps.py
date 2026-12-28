"""Generator of fragment 8: cases of the world `lamps` (three configured Lamp instances). Steps call the methods of
the instances, call the small getters inside expressions, read the members, and read and write the scalar `ref`
port `src` from the program: the shapes O05, O07, O08, O09 and O11 rewrite when the optional passes are on."""
from ..ast import calls as C
from ..ast import scalars as A
from ..ast import structs as S
from ..ast import worlds
from ..ast.types import BOOL, INT
from ..rules.calls import check_world
from .reactive import ReactiveGen

INSTANCES = ("l0", "l1", "l2")
INT_MEMBERS = ("n", "acc", "tr", "src", "mode", "id")      # integer members a step may read
BOOL_MEMBERS = ("on", "auto")
WRITABLE = (("src", INT), ("n", INT), ("acc", INT), ("on", BOOL))
VOIDS = ("Run", "Run", "Tune", "Mark", "Gate", "Pulse", "Drain")


class LampGen(ReactiveGen):
    FRAGMENT = 8
    WORLD = worlds.LAMPS

    def __init__(self, rng, **kw):
        super().__init__(rng, **kw)
        self.ann.update(check_world(self.WORLD, self.case))

    def world_name(self):
        return self.WORLD.name

    def make_fields(self):
        return super().make_fields() + list(self.WORLD.fields())

    def instance(self):
        return A.Field(self.id(), self.r.choice(INSTANCES))

    def member(self, names):
        return S.Member(self.id(), self.instance(), self.r.choice(names))

    def call(self, depth):
        k = self.r.random()
        if k < 0.3:
            return C.Call(self.id(), self.instance(), "Scale", (self.int_expr(depth),))
        if k < 0.5:
            return C.Call(self.id(), self.instance(), "Seek", (self.int_expr(depth),))
        if k < 0.75:
            return C.Call(self.id(), self.instance(), "Mix", (self.int_expr(depth), self.int_expr(depth)))
        return C.Call(self.id(), self.instance(), "Peek", ())

    def member_stmt(self):
        name, t = self.r.choice(WRITABLE)
        place = S.Member(self.id(), self.instance(), name)
        if t == BOOL:
            return A.Assign(self.id(), place, self.bool_expr(1))
        if self.r.random() < 0.4:
            return A.Compound(self.id(), place, self.r.choice(["+", "-", "&", "|"]), self.int_expr(1))
        return A.Assign(self.id(), place, self.int_expr(1))

    # --- hooks of the base

    def int_leaf(self):
        if self.r.random() < 0.15:
            return self.member(INT_MEMBERS)
        return super().int_leaf()

    def bool_leaf(self):
        if self.r.random() < 0.15:
            return self.member(BOOL_MEMBERS)
        return super().bool_leaf()

    def int_expr(self, depth):
        if depth > 0 and self.r.random() < 0.1:
            n = self.call(depth - 1)
            if self.ok(n):
                return n
        return super().int_expr(depth)

    def stmt(self, depth):
        k = self.r.random()
        if k < 0.25:
            return C.CallStmt(self.id(), C.Call(self.id(), self.instance(), self.r.choice(VOIDS), ()))
        if k < 0.29:
            return C.CallStmt(self.id(), C.Call(self.id(), self.instance(), "Pick",
                                                (A.Binary(self.id(), "&", self.int_expr(1), A.Lit(self.id(), 3)),)))
        if k < 0.35:
            return self.member_stmt()
        return super().stmt(depth)
