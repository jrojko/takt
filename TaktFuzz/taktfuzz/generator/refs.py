"""Generator of fragment 6: cases of the world `units` (Unit and Acc implementing IVal, references between them,
arrays of IVal references). Steps call through references and interfaces, declare local references, walk arrays with
foreach, project them with aggregates and call methods in bulk."""
from ..ast import calls as C
from ..ast import reals as RL
from ..ast import refs as R
from ..ast import scalars as A
from ..ast import structs as S
from ..ast import worlds
from ..ast.types import is_int, is_real, is_str, parse
from ..rules.calls import check_world
from .reactive import ReactiveGen

UNITS = ("u0", "u1", "u2")
SOURCES = ("pa", "pa", "vals", "vals", "dv", "nil")
DERIVED = ("dv", "nil")


class RefGen(ReactiveGen):
    FRAGMENT = 6
    WORLD = worlds.UNITS

    def __init__(self, rng, **kw):
        super().__init__(rng, **kw)
        self.ann.update(check_world(self.WORLD, self.case))
        self.locals = 0

    def world_name(self):
        return self.WORLD.name

    def make_fields(self):
        return super().make_fields() + list(self.WORLD.fields())

    # --- places of the world

    def masked(self, n):
        return A.Binary(self.id(), "&", self.int_expr(1), self.lit(n - 1))

    def unit(self):
        return self.f(self.r.choice(UNITS))

    def ival(self):
        """A place of type IVal or of an implementing instance."""
        c = self.r.random()
        if c < 0.6:
            return S.Index(self.id(), self.f("vals"), self.masked(4))
        return self.f("acc") if c < 0.8 else self.unit()

    def world_struct(self):
        c = self.r.random()
        if c < 0.3:
            return self.f("p0")
        if c < 0.6:
            return S.Index(self.id(), self.f("pa"), self.masked(2))
        return S.Member(self.id(), self.unit(), "sp")

    def scalar_target(self, kind):
        """A place of the world of type short, int or float."""
        r = self.r
        if kind == "short":
            return r.choice([lambda: S.Index(self.id(), self.f("arr"), self.masked(4)), lambda: self.f("s0"),
                             lambda: S.Member(self.id(), self.world_struct(), "b"),
                             lambda: S.Member(self.id(), self.unit(), "ns")])()
        if kind == "int":
            return r.choice([lambda: S.Member(self.id(), self.world_struct(), "a"),
                             lambda: S.Member(self.id(), self.f("acc"), "v"),
                             lambda: S.Member(self.id(), self.unit(), "ni"), lambda: self.f("tr")])()
        return S.Member(self.id(), self.world_struct(), "c")

    # --- expressions

    def int_arg(self, depth):
        return self.int_expr(max(0, depth))

    def call(self, depth):
        r = self.r
        c = r.random()
        if c < 0.25:
            return C.Call(self.id(), self.unit(), "M1", (self.int_arg(depth),))
        if c < 0.35:
            return C.Call(self.id(), self.unit(), "M3", (A.Convert(self.id(), "byte", self.int_arg(depth)),))
        if c < 0.7:
            return C.Call(self.id(), self.ival(), "Get", ())
        return C.Call(self.id(), self.ival(), "Peek", (self.int_arg(depth),))

    def elem_leaf(self, source, depth):
        r = self.r
        if source == "pa":
            return R.Elem(self.id(), source, r.choice(["a", "b", "b", "c"]), None)
        if r.random() < 0.6:
            return R.Elem(self.id(), source, "Get", ())
        return R.Elem(self.id(), source, "Peek", (self.int_arg(depth),))

    def projection(self, source, depth, numeric):
        r = self.r
        c = r.random()
        if numeric:
            if c < 0.2:
                return A.Binary(self.id(), "*", self.elem_leaf(source, depth), self.lit(r.randint(100, 3000)))
            if c < 0.35:
                return self.elem_leaf(source, depth)
            if c < 0.7:
                return A.Binary(self.id(), r.choice("+-*"), self.elem_leaf(source, depth), self.int_expr(depth))
            return A.Binary(self.id(), r.choice("+-*"), self.int_expr(depth), self.elem_leaf(source, depth))
        x = A.Compare(self.id(), r.choice(["<", "<=", ">", ">=", "==", "!="]), self.elem_leaf(source, depth),
                      self.int_expr(depth))
        if r.random() < 0.3:
            x = A.Logic(self.id(), r.choice(["&&", "||"]), x, self.bool_expr(1))
        return x

    def aggregate(self, depth):
        r = self.r
        source = r.choice(SOURCES)
        op = r.choice(["sum", "min", "min", "max", "max", "avg", "count"])
        if op == "count":
            return R.Aggregate(self.id(), op, self.projection(source, depth, False), None)
        proj = self.projection(source, depth, True)
        empty = None
        if op != "sum" and (source in DERIVED or r.random() < 0.3):
            empty = self.int_expr(depth)
        n = R.Aggregate(self.id(), op, proj, empty)
        a = self.type_of(n)
        if a is not None and not is_int(a.type):
            return A.Convert(self.id(), "int", n)
        return n

    def int_leaf(self):
        r = self.r.random()
        if r < 0.08:
            return S.Member(self.id(), self.unit(), self.r.choice(["id", "nb", "ns", "ni"]))
        if r < 0.12:
            return S.Member(self.id(), self.f("acc"), "v")
        return super().int_leaf()

    def int_expr(self, depth):
        k = self.r.random()
        if depth > 0 and k < 0.07:
            n = self.call(depth - 1)
            if self.ok(n):
                return n
        elif depth > 0 and k < 0.12:
            n = self.aggregate(depth - 1)
            if self.ok(n):
                return n
        return super().int_expr(depth)

    def bool_expr(self, depth):
        if depth > 0 and self.r.random() < 0.08:
            n = R.Aggregate(self.id(), self.r.choice(["any", "all", "none"]),
                            self.projection(self.r.choice(SOURCES), depth - 1, False), None)
            if self.ok(n):
                return n
        return super().bool_expr(depth)

    # --- statements

    def scoped(self, name, t, mode, first, loop=False):
        """A body that uses the local `name` first, sometimes followed by another statement."""
        self.scopes.append({name: (t, mode)})
        try:
            body = [first()]
            if loop and self.r.random() < 0.3:
                self.jumps.append("loop")
                try:
                    body.insert(self.r.randint(0, 1), self.jump_stmt())
                finally:
                    self.jumps.pop()
            if self.r.random() < 0.4:
                body.append(self.stmt(0))
            return tuple(body)
        finally:
            self.scopes.pop()

    def store_to(self, place, t):
        if is_str(t):
            return A.Compound(self.id(), place, "+", self.str_expr(1))
        if is_int(t) and self.r.random() < 0.4:
            return A.Compound(self.id(), place, self.r.choice(["+", "-", "*"]), self.int_expr(1))
        return A.Assign(self.id(), place, self.value_for(t, 2) if not is_real(t) else self.real_value(t))

    def real_value(self, t):
        x = A.Binary(self.id(), self.r.choice("+-*"), self.int_expr(1), self.lit(self.r.randint(1, 9)))
        return A.Convert(self.id(), t.name, x)

    def ref_local(self):
        r = self.r
        self.locals += 1
        name = f"q{self.locals}"
        kind = r.choice(["short", "int", "float", "P", "string", "IVal"])
        if kind == "IVal":
            target = S.Index(self.id(), self.f("vals"), self.masked(4)) if r.random() < 0.7 else \
                R.AddrOf(self.id(), self.f("acc"))
            t = parse("IVal")

            def first():
                p, tt = self.target()
                if r.random() < 0.4 and is_int(tt):
                    return A.Assign(self.id(), p, A.Convert(self.id(), tt.name,
                                                            C.Call(self.id(), self.f(name), "Get", ())))
                return C.CallStmt(self.id(), C.Call(self.id(), self.f(name), "Add", (self.int_expr(1),)))
            return R.RefLocal(self.id(), name, "IVal", target, self.scoped(name, t, "ref", first))
        if kind == "P":
            place = self.world_struct()
            t = parse("P")
            member = r.choice(["a", "b", "c"])

            def first():
                return self.store_to(S.Member(self.id(), self.f(name), member), parse({"a": "int", "b": "short",
                                                                                          "c": "float"}[member]))
            return R.RefLocal(self.id(), name, "P", R.AddrOf(self.id(), place), self.scoped(name, t, "ref", first))
        if kind == "string":
            strs = self.strs()
            field = r.choice(strs)
            t = self.case.field_type(field)
            place = self.f(field)
        else:
            t = parse(kind)
            place = self.scalar_target(kind)

        def first():
            return self.store_to(self.f(name), t)
        return R.RefLocal(self.id(), name, str(t), R.AddrOf(self.id(), place), self.scoped(name, t, "ref", first))

    def foreach(self):
        r = self.r
        self.locals += 1
        name = f"q{self.locals}"
        if r.random() < 0.5:
            source = r.choice(["vals", "dv", "nil"])
            body = self.scoped(name, parse("IVal"), "ref", lambda: C.CallStmt(
                self.id(), C.Call(self.id(), self.f(name), "Add", (self.int_expr(1),))), True)
            return R.Foreach(self.id(), name, "IVal", True, self.f(source), body)
        member = r.choice(["a", "b", "b", "c"])

        def first():
            p, tt = self.target()
            read = S.Member(self.id(), self.f(name), member)
            if is_int(tt) or is_real(tt):
                return A.Assign(self.id(), p, A.Convert(self.id(), tt.name, A.Binary(
                    self.id(), r.choice("+-*"), read, self.int_expr(1))))
            return self.store_to(p, tt)
        return R.Foreach(self.id(), name, "P", False, self.f("pa"), self.scoped(name, parse("P"), "ro", first,
                                                                                  True))

    def call_stmt(self):
        r = self.r
        c = r.random()
        if c < 0.2:
            return C.CallStmt(self.id(), C.Call(self.id(), self.unit(), "M5", (R.RefArg(self.id(), self.world_struct()),)))
        if c < 0.4:
            return C.CallStmt(self.id(), C.Call(self.id(), self.unit(), "M7",
                                                (A.Convert(self.id(), "short", self.int_expr(1)),)))
        if c < 0.6:
            return C.CallStmt(self.id(), C.Call(self.id(), self.ival(), "Add", (self.int_expr(1),)))
        if c < 0.8:
            return R.BulkCall(self.id(), self.f(r.choice(["vals", "dv", "nil"])), "Add", (self.int_expr(1),))
        return C.CallStmt(self.id(), self.call(1))

    def nan_extreme(self):
        """special = min|max((pa.c < t) ? <NaN or infinity> : pa.c): a NaN in one element makes the result NaN
        wherever it is (9.2). t lies between the two elements of the start of the world, mostly."""
        r = self.r
        rel = r.choice(["<", ">"])
        t = r.choice(["-0.25", "-0.25", "0.0", "1.0", "2.5"])
        cond = A.Compare(self.id(), rel, R.Elem(self.id(), "pa", "c", None), RL.RealLit(self.id(), t))
        proj = S.Ternary(self.id(), cond, self.special_leaf(), R.Elem(self.id(), "pa", "c", None))
        target = r.choice(self.reals(True))
        tt = self.case.field_type(target)
        n = R.Aggregate(self.id(), r.choice(["min", "max"]), proj, None)
        a = self.type_of(n)
        if a is not None and a.type != tt:
            n = A.Convert(self.id(), tt.name, n)
        return A.Assign(self.id(), self.f(target), n)

    def stmt(self, depth):
        k = self.r.random()
        if k < 0.12:
            return self.call_stmt()
        if k < 0.14 and self.free():
            return self.nan_extreme()
        if k < 0.2 and self.free():
            return self.ref_local()
        if k < 0.26 and self.free():
            return self.foreach()
        return super().stmt(depth)
