"""Generator of fragment 13: cases of the world `banks` (Slot[] and Cnt[], one of them with 6 to 20 instances). Unlike the
other worlds, the sizes, the initial values and the bindings of the instances are random: values common to all
instances, common to most of them, different ones and defaults of the type, which decide how the pass O15 shares the
initialization. The steps call the methods of the elements, in bulk and in aggregates."""
from ..ast import calls as C
from ..ast import refs as R
from ..ast import scalars as A
from ..ast import structs as S
from ..ast import worlds
from ..ast.types import BOOL, StructT, is_bits, is_enum, parse
from ..ast.world import struct_fields
from ..rules.calls import check_world
from .reactive import ReactiveGen

SIZES = (6, 6, 8, 8, 8, 10, 12, 12, 16, 20)
STYLES = ("common", "common", "mostly", "distinct", "some", "default", "default")
CELLS = {"int": ("wk", 8), "short": ("sh", 4)}      # the arrays the references point into


class BankGen(ReactiveGen):
    FRAGMENT = 13
    WORLD = worlds.BANKS

    def __init__(self, rng, **kw):
        super().__init__(rng, **kw)
        self.ann.update(check_world(self.WORLD, self.case))

    def world_name(self):
        return self.WORLD.name

    # --- the declarations

    def make_fields(self):
        r = self.r
        small = r.randint(2, 4)
        self.sizes = {"slots": r.choice(SIZES), "cnts": small} if r.random() < 0.6 else \
                     {"slots": small, "cnts": r.choice(SIZES)}
        fields = super().make_fields()
        for f in self.WORLD.fields():
            if f.name in self.sizes:
                comp = parse(f.type).elem.name
                n = self.sizes[f.name]
                f = A.FieldDecl(f.name, f"{comp}[{n}]", self.instances(f.name, comp, n))
            else:
                t = parse(f.type)
                f = A.FieldDecl(f.name, f.type, [self.const_for(t.elem) for _ in range(t.n)])
            fields.append(f)
        return fields

    def const_for(self, t):
        if is_enum(t):
            return self.r.choice(t.members)[1]
        if is_bits(t):
            return self.r.choice([0, 1, 0x8000, 0xFFFF, self.r.randrange(0x10000)])
        if t == BOOL:
            return self.r.randint(0, 1)
        if isinstance(t, StructT):
            return {m: self.const_for(ft) for m, ft, _ in struct_fields(t) if self.r.random() < 0.6}
        return super().const_for(t)

    def instances(self, name, comp, n):
        r = self.r
        out = [{} for _ in range(n)]
        for m, text, _ in worlds.BANKS.components[comp].members:
            if text.startswith(worlds.REF):
                for i, x in enumerate(self.bindings(name, worlds.unref(text), n)):
                    out[i][m] = x
                continue
            t = parse(worlds.unref(text))
            style = r.choice(STYLES)
            common = self.const_for(t)
            for x in out:
                if style == "common" or style == "mostly" and r.random() < 0.8:
                    x[m] = common
                elif style in ("distinct", "mostly") or style == "some" and r.random() < 0.5:
                    x[m] = self.const_for(t)
        for i, x in enumerate(out):                 # the order of the initializers does not matter
            items = list(x.items())
            r.shuffle(items)
            out[i] = dict(items)
        return out

    def bindings(self, name, target, n):
        """One place for all instances, the cells in their order, or random ones, also a member of the other array."""
        r = self.r
        cells, k = CELLS[target]
        style = r.random()
        if style < 0.2:
            return [f"{cells}[{r.randrange(k)}]"] * n
        if style < 0.6:
            return [f"{cells}[{i % k}]" for i in range(n)]
        other = ("cnts", {"int": "n", "short": "v"}) if name == "slots" else ("slots", {"int": "n", "short": "lo"})
        return [f"{other[0]}[{r.randrange(self.sizes[other[0]])}].{other[1][target]}" if r.random() < 0.2
                else f"{cells}[{r.randrange(k)}]" for _ in range(n)]

    # --- places and calls

    def at(self, name):
        n = self.sizes[name]
        if self.r.random() < 0.6:
            return S.Index(self.id(), self.f(name), self.lit(self.r.randrange(n)))
        i = A.Binary(self.id(), "%", A.Binary(self.id(), "&", self.int_expr(1), self.lit(31)), self.lit(n))
        return S.Index(self.id(), self.f(name), i)

    def invoke(self, name, method, *args):
        return C.Call(self.id(), self.at(name), method, args)

    def call(self, depth):
        k = self.r.random()
        if k < 0.35:
            return self.invoke("slots", "Take", self.int_expr(depth))
        if k < 0.7:
            return self.invoke("slots", "Low")
        return self.invoke("cnts", "Get")

    def aggregate(self):
        r = self.r
        op = r.choice(["sum", "min", "max", "count"])
        if op == "count":
            return R.Aggregate(self.id(), op, R.Elem(self.id(), "slots", "on", None), None)
        name, member, args = r.choice([("slots", "n", None), ("slots", "gain", None), ("slots", "Low", ()),
                                       ("cnts", "n", None), ("cnts", "Get", ())])
        return R.Aggregate(self.id(), op, R.Elem(self.id(), name, member, args), None)

    # --- hooks of the base

    def int_leaf(self):
        if self.r.random() < 0.12:
            name, member = self.r.choice([("slots", "id"), ("slots", "n"), ("slots", "lo"), ("slots", "gain"),
                                          ("slots", "src"), ("slots", "lim"), ("cnts", "n"), ("cnts", "k"), ("cnts", "p")])
            return S.Member(self.id(), self.at(name), member)
        return super().int_leaf()

    def bool_leaf(self):
        if self.r.random() < 0.1:
            return S.Member(self.id(), self.at("slots"), "on")
        return super().bool_leaf()

    def int_expr(self, depth):
        k = self.r.random()
        if depth > 0 and k < 0.1:
            n = self.call(depth - 1) if k < 0.07 else self.aggregate()
            if self.ok(n):
                return n
        return super().int_expr(depth)

    def stmt(self, depth):
        r = self.r
        k = r.random()
        if k < 0.1:
            return C.CallStmt(self.id(), self.invoke("slots", "Step", self.int_expr(1)))
        if k < 0.16:
            return C.CallStmt(self.id(), self.invoke("slots", "Flip"))
        if k < 0.22:
            return C.CallStmt(self.id(), self.invoke("cnts", "Add", self.int_expr(1)))
        if k < 0.3:
            name, method, args = r.choice([("slots", "Step", 1), ("slots", "Flip", 0), ("cnts", "Add", 1)])
            return R.BulkCall(self.id(), self.f(name), method, (self.int_expr(1),) if args else ())
        if k < 0.35:
            name, member = r.choice([("slots", "n"), ("slots", "src"), ("cnts", "n"), ("cnts", "p")])
            return A.Assign(self.id(), S.Member(self.id(), self.at(name), member), self.int_expr(1))
        return super().stmt(depth)
