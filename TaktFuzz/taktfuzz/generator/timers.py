"""Generator of fragment 12: cases of the world `timers` (Det[3] and two Timer instances with reactive methods). The
steps call the methods of Det, whose results do not depend on the time; the ticks drive the timers and watch the group."""
from ..ast import calls as C
from ..ast import reactive as X
from ..ast import refs as R
from ..ast import scalars as A
from ..ast import structs as S
from ..ast import worlds
from ..rules.calls import check_world
from .reactive import COUNTS, FLAGS, SPANS, ReactiveGen


class TimerGen(ReactiveGen):
    FRAGMENT = 12
    WORLD = worlds.TIMERS
    TICKS = 0.8
    RATE = 0.06

    def __init__(self, rng, **kw):
        super().__init__(rng, **kw)
        self.ann.update(check_world(self.WORLD, self.case))

    def world_name(self):
        return self.WORLD.name

    def make_fields(self):
        return super().make_fields() + list(self.WORLD.fields())

    def det(self, k=None):
        i = self.lit(self.r.randrange(3)) if k is None or self.r.random() < 0.5 else k
        return S.Index(self.id(), self.f("dets"), i)

    def invoke(self, recv, method, *args):
        return C.Call(self.id(), recv, method, args)

    def call(self, depth):
        """An integer call (a hook of the selectors)."""
        return self.invoke(self.det(), "Old", self.int_expr(depth))

    def any_det(self):
        return self.det(A.Binary(self.id(), "%", A.Binary(self.id(), "&", self.int_expr(1), self.lit(7)), self.lit(3)))

    # --- the group (A18)

    def aggregate(self):
        """(expression, bool) over the group"""
        r = self.r
        item = R.Elem(self.id(), "dets", "on", None) if r.random() < 0.5 else R.Elem(self.id(), "dets", "IsOn", ())
        op = r.choice(["any", "all", "none", "count", "sum"])
        if op == "sum":
            item = R.Elem(self.id(), "dets", "n", None)
        return R.Aggregate(self.id(), op, item, None), op in ("any", "all", "none")

    def watched(self):
        """A detector over an aggregated value."""
        n, is_bool = self.aggregate()
        if is_bool and self.r.random() < 0.7:
            return X.Sample(self.id(), self.r.choice(["rising", "falling"]), n)
        return X.Sample(self.id(), "changed", n)

    def group(self):
        r = self.r
        if r.random() < 0.5:
            return self.watched()
        n, is_bool = self.aggregate()
        if not is_bool:
            return A.Compare(self.id(), ">", X.Sample(self.id(), "prev", n), self.lit(1))
        return X.After(self.id(), n, self.interval()) if r.random() < 0.7 else n

    # --- ordinary code

    def bool_expr(self, depth):
        r = self.r
        if depth > 0 and r.random() < 0.1:
            k = r.random()
            if k < 0.4:
                n = self.watched()
            elif k < 0.7:
                n = self.invoke(self.any_det(), "Edge", self.bool_expr(depth - 1))
            else:
                n = self.invoke(self.any_det(), "Moved", self.int_expr(depth - 1))
            if self.ok(n):
                return n
        return super().bool_expr(depth)

    def int_expr(self, depth):
        if depth > 0 and self.r.random() < 0.05:
            n = self.invoke(self.det(), "Old", self.int_expr(depth - 1))
            if self.ok(n):
                return n
        return super().int_expr(depth)

    def stmt(self, depth):
        if self.r.random() < 0.15:
            return C.CallStmt(self.id(), self.invoke(self.any_det(), "Feed", self.bool_expr(1)))
        return super().stmt(depth)

    # --- the ticks

    def input(self, depth):
        if depth > 0 and self.r.random() < 0.08:
            r = self.r
            if r.random() < 0.5:
                return self.invoke(self.det(), "Edge", self.input(depth - 1))
            return self.invoke(self.f(r.choice(["t0", "t1"])), r.choice(["Late", "Tail"]), self.input(depth - 1))
        return super().input(depth)

    def tick_stmts(self, depth):
        r = self.r
        k = r.random()
        if k > 0.3:
            return super().tick_stmts(depth)
        t = self.f(r.choice(["t0", "t0", "t1"]))
        if k < 0.13:
            return [C.CallStmt(self.id(), self.invoke(t, "Run", self.input(1)))]
        if k < 0.18:
            return [C.CallStmt(self.id(), self.invoke(t, "Walk", self.input(1)))]
        if k < 0.22:
            return [A.Assign(self.id(), self.own(SPANS), self.invoke(t, "Held", self.input(1)))]
        if k < 0.26:
            return [A.Assign(self.id(), self.own(FLAGS), self.watched())]
        return [X.On(self.id(), self.watched(), (S.IncDec(self.id(), "++", False, self.own(COUNTS)),))]
