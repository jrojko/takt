"""Tests of fragment 14 (block 4): generated declarations - properties, ports, named arguments, locals, events, groups,
functions and globals. The values are computed by hand from the specification.

Run from TaktFuzz/:  python -m unittest discover -s tests
"""
import json
import random
import re
import sys
import unittest
from dataclasses import replace
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))

from taktfuzz.ast import calls as C                                     # noqa: E402
from taktfuzz.ast import cells as KC                                    # noqa: E402
from taktfuzz.ast import decls as D                                     # noqa: E402
from taktfuzz.ast import refs as R                                      # noqa: E402
from taktfuzz.ast import scalars as A                                   # noqa: E402
from taktfuzz.ast import structs as T                                   # noqa: E402
from taktfuzz.ast.worlds import Builder                                 # noqa: E402
from taktfuzz.batch import Batch                                        # noqa: E402
from taktfuzz.generator.plants import PlantGen                          # noqa: E402
from taktfuzz.l1 import case_lines                                      # noqa: E402
from taktfuzz.minimizer import core as M                                # noqa: E402
from taktfuzz.transformations import core as TR                         # noqa: E402
from taktfuzz.interpreter import values as V                            # noqa: E402
from taktfuzz.interpreter.scalars import Interpreter                    # noqa: E402
from taktfuzz.rules import scalars as RS                                # noqa: E402


class B(Builder):
    """Short names for the nodes; one builder gives the ids of a whole case."""
    def place(self, text):
        """a.b[1].c"""
        root, rest = re.match(r"(\w+)(.*)", text).groups()
        n = self.f(root)
        for m, k in re.findall(r"\.(\w+)|\[(\d+)\]", rest):
            n = self.member(n, m) if m else T.Index(self.id(), n, self.lit(int(k)))
        return n

    def x(self, v):
        """An operand: a number, a place as text, or a node."""
        return self.lit(v) if isinstance(v, int) else self.place(v) if isinstance(v, str) else v

    def op(self, a, op, b):
        return self.bin(op, self.x(a), self.x(b))

    def cmp(self, a, op, b):
        return A.Compare(self.id(), op, self.x(a), self.x(b))

    def set(self, place, v):
        return self.assign(self.x(place), self.x(v))

    def add(self, place, v, op="+"):
        return self.compound(self.x(place), op, self.x(v))

    def inc(self, place):
        return T.IncDec(self.id(), "++", False, self.x(place))

    def m(self, recv, method, *args):
        """recv.method(args) as an expression; recv None: a call without a receiver."""
        return self.call(None if recv is None else self.x(recv), method, *(self.x(a) for a in args))

    def run(self, recv, method, *args):
        return C.CallStmt(self.id(), self.m(recv, method, *args))

    def named(self, name, v):
        return D.NamedArg(self.id(), name, self.x(v))

    def out(self, place):
        return KC.OutArg(self.id(), self.x(place))

    def discard(self):
        return KC.OutArg(self.id(), None, "", D.DISCARD)

    def ref(self, place):
        return R.RefArg(self.id(), self.x(place))

    def ev(self, event, *args):
        return self.emit(event, *(self.x(a) for a in args))

    def back(self, v=None):
        return self.ret(None if v is None else self.x(v))

    def local(self, t, name, v=None):
        return C.Local(self.id(), name, t, v if v is None else self.x(v))

    def array(self, *items):
        return D.ArrayLit(self.id(), tuple(self.lit(v) for v in items))

    def when(self, cond, *then):
        return A.If(self.id(), cond, tuple(then), ())

    def method(self, ret, name, params, *body, agg=""):
        """params: "int a", "int b = 3", "out int o", ..."""
        out = []
        for p in params:
            head, _, default = p.partition(" = ")
            t, _, pn = head.rpartition(" ")
            out.append((pn, t, int(default) if default else None))
        return D.MethodDecl(self.id(), name, tuple(out), ret, body if body != (None,) else None, agg)

    def event(self, name, *params, ret="void", style=0):
        return D.EventDecl(self.id(), name, tuple((p.split()[1], p.split()[0]) for p in params), ret, style)

    def prop(self, t, name, getter, setter=None, short=True):
        return D.PropDecl(self.id(), name, t, tuple(getter), None if setter is None else tuple(setter), short)

    def on(self, source, event, params, *body, index=None, ret="void"):
        return D.HandlerDecl(self.id(), source, event, tuple((p.split()[1], p.split()[0]) for p in params), body, index, ret)


def hand():
    """(builder, WorldDecl, fields): a world with every construct of the fragment."""
    b = B(-1)
    ival = D.IfaceDecl(b.id(), "IVal_h", (
        b.method("int", "Get", ["int q = 2"], None, agg="sum"),
        b.method("bool", "On", ["int lim"], None, agg="any"),
        b.method("bool", "Off", ["int lim"], None, agg="all"),
        b.method("int", "Low", [], None, agg="min"),
        b.method("int", "Top", [], None, agg="max"),
        b.method("void", "Add", ["int d = 5"], None)), (b.event("Ch", "int v"),))
    cell = D.CompDecl(b.id(), "Cell_h", (
        ("n", "int", 3), ("k", "readonly int", 4), ("sp", "P", {}), ("on", "bool", 0), ("s", "string[8]", "")), (
        b.prop("int", "X", [b.back("n")], [b.set("n", "value")]),
        b.prop("int", "R", [b.back(b.op("n", "+", "k"))]),
        b.prop("string[8]", "S", [b.back("s")], [b.set("s", "value"), b.inc("sp.b")], short=False)), (
        b.event("Ch", "int v"), b.event("Ask", "int a", ret="bool"), b.event("Nul", style=1), b.event("Str", "P p")), (
        b.method("int", "Get", ["int q = 7"], b.back(b.op("n", "*", "q"))),
        b.method("bool", "On", ["int lim"], b.inc("sp.a"), b.back(b.cmp("n", ">", "lim"))),
        b.method("bool", "Off", ["int lim"], b.inc("sp.a"), b.back(b.cmp("n", "<", "lim"))),
        b.method("int", "Low", [], b.back("n")),
        b.method("int", "Top", [], b.back("R")),
        b.method("void", "Add", ["int d = 9"], b.add("X", "d"), b.ev("Ch", "n")),
        b.method("void", "Put", ["out int o", "ref int r", "int d = 1", "int e = 2"],
                 b.set("o", b.op("d", "+", "n")), b.set("r", b.op(b.op("r", "*", 10), "+", "e"))),
        b.method("int", "Try", ["int a"], b.when(b.ev("Ask", "a"), b.back(1)), C.Emit(b.id(), "Nul", ()), b.back(0)),
        b.method("void", "Snd", [], b.set("sp.a", 7), b.ev("Str", "sp"), b.inc("sp.a")),
        b.method("int", "Loc", ["int a"],
                 b.local("int", "z"), b.local("P", "p"), b.set("p.a", b.op("z", "+", "a")),
                 b.local("int[3]", "w", b.array(1, 2, 3)), b.local("int[2]", "y"),
                 b.add("w[0]", b.op("p.a", "+", "y[1]")), b.back(b.op(b.op("w[0]", "*", 10), "+", "w[1]")))),
        ("IVal_h",))
    unit = D.CompDecl(b.id(), "Unit_h", (
        ("i", "in int", None), ("ip", "in P", None), ("o", "out int", None), ("r", "ref int", None),
        ("t", "ref IVal_h", None), ("ts", "ref IVal_h[]", None), ("q", "int", 0), ("kid", "Cell_h", {"n": 9}),
        ("kids", "Cell_h[2]", ({"n": 1}, {}))), (), (), (
        b.method("void", "Run", [], b.set("q", b.op("i", "+", "ip.a")), b.set("o", b.op("q", "*", 2)), b.inc("r"),
                 b.run("t", "Add")),
        b.method("int", "All", [], b.back(R.Aggregate(b.id(), "sum", R.Elem(b.id(), "ts", "Get", ()), None))),
        b.method("int", "Kid", ["int a"], b.back(b.op(b.m("kid", "Try", "a"), "+", b.m("kids[1]", "Get"))))))
    world = D.WorldDecl(
        b.id(), "w_h", (ival,), (cell, unit),
        (b.method("int", "Fn_h", ["int a", "int c = 2"], b.add("g_h", 1),
                  b.back(b.op(b.op("a", "*", "c"), "+", "g_h"))),),
        (b.method("int", "Pm", ["int a"], b.back(b.op(b.m(None, "Fn_h", "a"), "+", "v0"))),
         b.method("int", "Ps", ["P x", "int d"], b.back(b.op(b.op("x.a", "*", 100), "+", "d"))),
         b.method("int", "Pc", [], b.add("p0.a", 2), b.back("p0.a"))),
        (b.prop("int", "Px", [b.back("v1")], [b.set("v1", b.op("value", "+", 1))]),),
        (b.on("c0", "Ch", ["int v"], b.set("v3", b.op(b.op("v3", "*", 10), "+", 1))),
         b.on("cs", "Ch", ["int w"], b.set("v3", b.op(b.op(b.op("v3", "*", 10), "+", "i"), "+", 5)), index="i"),
         b.on("vs[0]", "Ch", ["int a"], b.set("v3", b.op(b.op("v3", "*", 10), "+", b.op("a", "%", 10)))),
         b.on("u0.kid", "Ask", ["int a"], b.add("v3", 1000), b.back(b.cmp("a", ">", 3)), ret="bool"),
         b.on("u0.kid", "Ask", ["int a"], b.add("v3", 5000), b.back(b.cmp("a", "==", 2)), ret="bool"),
         b.on("u0.kid", "Nul", [], b.add("v3", 100)),
         b.on("c0", "Str", ["P x"], b.set("x.a", 50), b.add("v3", "x.a")),
         b.on("c0", "Str", ["P y"], b.add("v3", b.op("y.a", "*", 100)))))
    fields = (A.FieldDecl("g_h", "int", 5, "", False, "global"),
              A.FieldDecl("v0", "int", 0), A.FieldDecl("v1", "int", 0), A.FieldDecl("v2", "int", 0),
              A.FieldDecl("v3", "int", 0), A.FieldDecl("p0", "P", {"a": 7}),
              A.FieldDecl("c0", "Cell_h", {"n": 5}), A.FieldDecl("cs", "Cell_h[2]", ({"n": 1}, {"k": 6})),
              A.FieldDecl("grp", "IVal_h", "cs", "ref"), A.FieldDecl("vs", "IVal_h[2]", ("c0", "grp"), "ref"),
              A.FieldDecl("u0", "Unit_h", {"i": b.op("v0", "+", 1), "ip": "p0", "o": "v1", "r": "v2", "t": "cs",
                                           "ts": ("c0", "cs", "grp")}))
    return b, world, fields


def case(make):
    """The case with the steps make(builder) returns: a list of statements, or a list of steps."""
    b, world, fields = hand()
    steps = make(b)
    if not isinstance(steps[0], list):
        steps = [steps]
    return A.Case(fields, tuple(tuple(s) for s in steps), world)


def run(make):
    c = case(make)
    it = Interpreter(c, RS.check_case(c))
    for k in range(len(c.steps)):
        it.run_step(k)
    return it


def val(it, path):
    out = []
    for p in path.replace("]", "").replace("[", ".").split("."):
        out.append(int(p) if p.isdigit() else p)
    return V.read_state(it.state, out)[0]


# name -> (the step, {path: value}); all of them also run on F2 (Hand.batch)
CASES = {
    "initial": (lambda b: [b.set("v0", 0)],
                {"c0.n": 5, "c0.k": 4, "cs[0].n": 1, "cs[1].n": 3, "cs[1].k": 6, "u0.kid.n": 9, "u0.kids[0].n": 1,
                 "u0.kids[1].n": 3, "g_h": 5}),
    # S-PROP-01..03: the setter of S counts in sp.b
    "properties": (lambda b: [b.set("c0.X", 8), b.add("c0.X", 3), b.inc("c0.X"), b.set("v0", "c0.R"),
                              b.set("c0.S", A.Field(b.id(), "v0") and T_str(b, "ab")), b.set("Px", 4), b.add("Px", 10),
                              b.inc("Px")],
                   {"c0.n": 12, "v0": 16, "c0.s": "ab", "c0.sp.b": 1, "v1": 18}),
    # a = 2, b before in the text: order of evaluation is that of writing
    "named": (lambda b: [b.set("v0", b.m(None, "Fn_h", b.named("c", b.m(None, "Fn_h", 1)), b.named("a", "g_h"))),
                         b.run("c0", "Put", b.out("v1"), b.ref("v2"), b.named("e", 7)),
                         b.run("c0", "Put", b.discard(), b.ref("v2"), 1, 4)],
              {"v0": 8 * 6 + 7, "g_h": 7, "v1": 6, "v2": 74}),
    # through the interface the default is 2, directly 7; the group sums
    "defaults": (lambda b: [b.set("v0", b.m("vs[0]", "Get")), b.set("v1", b.m("c0", "Get")),
                            b.set("v2", b.m("grp", "Get")), b.set("v3", b.m("vs[1]", "Get", 10))],
                 {"v0": 10, "v1": 35, "v2": 8, "v3": 40}),
    "functions": (lambda b: [b.set("v0", 1), b.set("v1", b.m(None, "Pm", 3)), b.set("v2", b.m(None, "Fn_h", 2, 4))],
                  {"v1": 13, "v2": 15, "g_h": 7}),
    "locals": (lambda b: [b.set("v0", b.m("c0", "Loc", 4)), b.set("v1", b.m("c0", "Loc", 5))], {"v0": 52, "v1": 62}),
    # Run: i = v0 + 1 at the time of the read, then Add of both elements with the default 5 of the interface
    "ports": (lambda b: [b.set("v0", 10), b.run("u0", "Run"), b.set("v0", b.m("u0", "All"))],
              {"u0.q": 18, "v1": 36, "v2": 1, "cs[0].n": 6, "cs[1].n": 8, "v3": 56, "v0": 2 * (5 + 14 + 14)}),
    # any stops at the first true, all at the first false
    "groups": (lambda b: [b.when(b.m("grp", "On", 0), b.add("v0", 1)), b.when(b.m("grp", "On", 5), b.add("v0", 10)),
                          b.when(b.m("grp", "Off", 0), b.add("v0", 100)), b.when(b.m("grp", "Off", 9), b.add("v0", 1000)),
                          b.set("v1", b.m("grp", "Low")), b.set("v2", b.m("grp", "Top"))],
               {"v0": 1001, "cs[0].sp.a": 4, "cs[1].sp.a": 2, "v1": 1, "v2": 9}),
    # c0 has two handlers under two paths, in the order of the declarations
    "paths": (lambda b: [b.run("c0", "Add", 2), b.run("cs[1]", "Add")], {"c0.n": 7, "cs[1].n": 12, "v3": 176}),
    # 5: the first handler ends it; 2: the second; 0: none, then Nul
    "event bool": (lambda b: [b.set("v0", b.m("u0", "Kid", 5)), b.set("v1", b.m("u0", "Kid", 2)),
                              b.set("v2", b.m("u0", "Kid", 0))], {"v0": 22, "v1": 22, "v2": 21, "v3": 1000 + 6000 + 6100}),
    # the first handler changes its own copy only
    "struct of an event": (lambda b: [b.run("c0", "Snd")], {"c0.sp.a": 8, "v3": 750}),
    # 7.8: the struct is copied before the later argument changes the original
    "struct before a call": (lambda b: [b.set("v0", b.m(None, "Ps", "p0", b.m(None, "Pc"))),
                                        b.set("v1", b.m(None, "Ps", b.named("d", b.m(None, "Pc")), b.named("x", "p0")))],
                             {"v0": 709, "v1": 1111, "p0.a": 11}),
    "bulk over groups": (lambda b: [R.BulkCall(b.id(), b.f("vs"), "Add", (b.lit(1),)),
                                    b.set("v0", R.Aggregate(b.id(), "max", R.Elem(b.id(), "cs", "R", None), None))],
                         {"c0.n": 6, "cs[0].n": 2, "cs[1].n": 4, "v3": 1656, "v0": 10}),
    "local group": (lambda b: [R.RefLocal(b.id(), "lg", "IVal_h", R.AddrOf(b.id(), b.f("cs")),
                                          (b.run("lg", "Add"), b.set("v0", b.m("lg", "Low"))))],
                    {"cs[0].n": 6, "cs[1].n": 8, "v0": 6, "v3": 56}),
}


def T_str(b, text):
    from taktfuzz.ast.strings import StrLit
    return StrLit(b.id(), text)


class Hand(unittest.TestCase):
    @staticmethod
    def batch():
        """Every hand-computed case in one batch (each with its own tag), also for a run on F2."""
        out = []
        for k, (make, _) in enumerate(CASES.values()):
            data = json.dumps(A.to_json(case(make)))
            out.append(A.from_json(json.loads(data.replace("_h\"", f"_h{k}\"").replace("_h[", f"_h{k}["))))
        return Batch(out, 1)

    def test_values(self):
        for name, (make, expected) in CASES.items():
            it = run(make)
            for path, v in expected.items():
                self.assertEqual(val(it, path), v, (name, path))

    def test_json(self):
        c = case(CASES["ports"][0])
        d = A.from_json(json.loads(json.dumps(A.to_json(c))))
        self.assertEqual(A.to_json(c), A.to_json(d))
        self.assertEqual(Batch([c], 1).program(), Batch([d], 1).program())
        self.assertEqual(Batch([c], 1).expected(), Batch([d], 1).expected())


# --- rejections: every one agrees with `takt check` (scratch run on 2026-12-24)

def steps(make):
    return lambda: case(make)


def world(change):
    """The case with other declarations: change(b, world, fields) -> (world, fields)."""
    def make():
        b, w, fields = hand()
        w, fields = change(b, w, fields)
        return A.Case(fields, ((b.set("v0", 1),),), w)
    return make


def comp(name, **new):
    """The world with changed parts of one type; a value is a function of (b, the old value)."""
    def change(b, w, fields):
        cs = tuple(replace(c, **{k: f(b, getattr(c, k)) for k, f in new.items()}) if c.name == name else c
                   for c in w.components)
        return replace(w, components=cs), fields
    return world(change)


def inst(name, init):
    """Another initializer (a function of (b, the old one)) of the field `name`."""
    return world(lambda b, w, fs: (w, tuple(replace(f, init=init(b, f.init)) if f.name == name else f for f in fs)))


def field(make):
    return world(lambda b, w, fs: (w, fs + (make(b),)))


def handler(make):
    return world(lambda b, w, fs: (replace(w, handlers=w.handlers + (make(b),)), fs))


def iface(change):
    return world(lambda b, w, fs: (replace(w, interfaces=(change(b, w.interfaces[0]),)), fs))


def body(make):
    """One more method of Cell_h with the statements make(b)."""
    return comp("Cell_h", methods=lambda b, ms: ms + (b.method("void", "New", [], *make(b)),))


def without(name):
    return lambda b, xs: tuple(x for x in xs if x.name != name)


REJECTED = {
    "property without a setter": ("TK2048", steps(lambda b: [b.set("c0.R", 1)])),
    "compound of a read-only property": ("TK2048", steps(lambda b: [b.add("c0.R", 1)])),
    "increment of a read-only property": ("TK2048", steps(lambda b: [b.inc("c0.R")])),
    "string +=": ("TK2048", steps(lambda b: [b.add("c0.S", T_str(b, "a"))])),
    "property as ref": ("TK4016", steps(lambda b: [b.run("c0", "Put", b.out("v0"), b.ref("c0.X"))])),
    "property as out": ("TK4016", steps(lambda b: [b.run("c0", "Put", b.out("c0.X"), b.ref("v0"))])),
    "address of a property": ("TK3002", steps(lambda b: [R.RefLocal(b.id(), "q", "int", R.AddrOf(b.id(), b.place("c0.X")), ())])),
    "type of the setter": ("TK2001", steps(lambda b: [b.set("c0.X", A.BoolLit(b.id(), True))])),
    "write of readonly": ("TK3014", steps(lambda b: [b.set("c0.k", 1)])),
    "readonly as ref": ("TK4016", steps(lambda b: [b.run("c0", "Put", b.out("v0"), b.ref("c0.k"))])),
    "write of an in port": ("TK3014", comp("Unit_h", methods=lambda b, ms: ms + (b.method("void", "New", [], b.set("i", 1)),))),
    "write of a member of an in port": ("TK3014", comp("Unit_h", methods=lambda b, ms: ms + (b.method("void", "New", [], b.set("ip.a", 1)),))),
    "unknown name": ("TK4015", steps(lambda b: [b.run(None, "Fn_h", b.named("zz", 1))])),
    "name twice": ("TK4015", steps(lambda b: [b.run(None, "Fn_h", 1, b.named("a", 1))])),
    "positional after named": ("TK4015", steps(lambda b: [b.run(None, "Fn_h", b.named("a", 1), 2)])),
    "missing argument": ("TK4019", steps(lambda b: [b.run(None, "Fn_h", b.named("c", 1))])),
    "missing argument, no defaults": ("TK4006", steps(lambda b: [b.run("grp", "On")])),
    "a value from a void method": ("TK4002", body(lambda b: [b.back(1)])),
    "too many arguments": ("TK4006", steps(lambda b: [b.run(None, "Fn_h", 1, 2, 3)])),
    "missing out": ("TK4007", steps(lambda b: [b.run("c0", "Put", "v0", b.ref("v1"))])),
    "required after optional": ("TK2059", comp("Cell_h", methods=lambda b, ms: ms + (b.method("void", "New", ["int a = 1", "int c"], ),))),
    "emit without an event": ("TK2050", body(lambda b: [b.ev("Zz")])),
    "emit with few arguments": ("TK4006", body(lambda b: [b.ev("Ch")])),
    "value of a void event": ("TK2015", body(lambda b: [b.when(b.ev("Ch", 1), b.inc("n"))])),
    "recursion": ("TK4009", comp("Cell_h", methods=lambda b, ms: ms + (b.method("void", "New", [], b.run(None, "New")),))),
    "recursion through a property": ("TK4009", comp("Cell_h", methods=lambda b, ms: ms + (b.method("int", "New", [], b.back("Y")),),
                                                    props=lambda b, ps: ps + (b.prop("int", "Y", [b.back(b.m(None, "New"))]),))),
    "recursion through an event": ("TK4009", handler(lambda b: b.on("cs", "Ch", ["int v"], b.run("cs[0]", "Add")))),
    "missing method": ("TK2005", comp("Cell_h", methods=without("Low"))),
    "other parameters": ("TK2006", comp("Cell_h", methods=lambda b, ms: tuple(
        b.method("void", "Add", ["short d"], b.inc("n")) if m.name == "Add" else m for m in ms))),
    "missing event": ("TK2101", comp("Cell_h", events=without("Ch"), methods=lambda b, ms: tuple(
        b.method("void", "Add", ["int d"], b.inc("n")) if m.name == "Add" else m for m in ms))),
    "aggregator of another type": ("TK2103", iface(lambda b, i: replace(i, methods=(replace(i.methods[0], agg="any"),) + i.methods[1:]))),
    "group without [Aggregate]": ("TK2104", iface(lambda b, i: replace(i, methods=(replace(i.methods[0], agg=""),) + i.methods[1:]))),
    "empty group with min": ("TK2105", world(lambda b, w, fs: (w, fs + (
        A.FieldDecl("e0", "IVal_h[]", (), "ref"), A.FieldDecl("e1", "IVal_h", "e0", "ref"))))),
    "ref of the program to a type": ("TK2106", field(lambda b: A.FieldDecl("x0", "Cell_h", "c0", "ref"))),
    "reference before its target": ("TK3009", world(lambda b, w, fs: (w, tuple(
        replace(f, init="vs") if f.name == "grp" else f for f in fs)))),
    "missing port": ("TK3001", inst("u0", lambda b, x: {k: v for k, v in x.items() if k != "o"})),
    "unknown member": ("TK3006", inst("c0", lambda b, x: x | {"zz": 1})),
    "member from a place": ("TK3007", inst("c0", lambda b, x: x | {"n": b.f("v0")})),
    "nested instance": ("TK2008", inst("u0", lambda b, x: x | {"kid": {"n": 1}})),
    "expression for out": ("TK3002", inst("u0", lambda b, x: x | {"o": b.op("v0", "+", 1)})),
    "type of a port": ("TK3004", inst("u0", lambda b, x: x | {"o": "p0"})),
    "readonly for a ref port": ("TK3003", inst("u0", lambda b, x: x | {"r": "c0.k"})),
    "type of an in expression": ("TK2001", inst("u0", lambda b, x: x | {"i": A.BoolLit(b.id(), True)})),
    "length of a ref array": ("TK3008", field(lambda b: A.FieldDecl("x0", "IVal_h[3]", ("c0",), "ref"))),
    "global instance": ("TK2008", field(lambda b: A.FieldDecl("x_h", "Cell_h", {}, "", False, "global"))),
    "handler of an unknown event": ("TK2050", handler(lambda b: b.on("c0", "Zz", [], b.inc("v0")))),
    "handler of an int": ("TK2050", handler(lambda b: b.on("v0", "Ch", ["int v"], b.inc("v0")))),
    "handler with other parameters": ("TK2050", handler(lambda b: b.on("c0", "Ch", ["short v"], b.inc("v0")))),
    "index of a single instance": ("TK2050", handler(lambda b: b.on("c0", "Ch", ["int v"], b.inc("v0"), index="i"))),
    "handler of a group": ("TK2050", handler(lambda b: b.on("vs", "Ch", ["int v"], b.inc("v0")))),
}


def verdict(make):
    try:
        RS.check_case(make())
        return None
    except RS.Reject as e:
        return e.code


class Rejections(unittest.TestCase):
    def test_model(self):
        for name, (code, make) in REJECTED.items():
            self.assertEqual(verdict(make), code, name)

    def test_unspecified(self):
        """++p.X as a value (GAP-PROP-01): the generator does not write it."""
        make = steps(lambda b: [b.set("v0", T.IncDec(b.id(), "++", True, b.place("c0.X")))])
        with self.assertRaises(RS.Reject) as e:
            RS.check_case(make())
        self.assertTrue(e.exception.rule.startswith("GAP-PROP"))


# The native processes of L05 the batches do not use (chapter 11): run on F2 by hand, not by the unit tests.
# 44 cycles: Work is enabled in the third and disabled in the seventh, both take effect in the next one, so it runs in
# the cycles 4-7; the end of the cycle runs in each. Every phase runs in one of four cycles; counted from the fifth one,
# because the first cycles after a start are not regular on F2 (9, 10, 10, 11 runs in the cycles 1-40).
TASKS = """program Native
{
    int step;
    int[8] obsI;
    int c;
    int n;
    int ends;
    int[4] phases;
    [Cycle] void Takt()
    {
        if (step == 1) { return; }
        c++;
        if (c == 3) { Tasks.Work.Enable(); }
        if (c == 5) { obsI[6] = Tasks.Work.Enabled ? 1 : 0; }
        if (c == 7) { Tasks.Work.Disable(); }
        if (c == 9) { obsI[7] = Tasks.Work.Enabled ? 1 : 0; }
    }
    [Task] void Work() { n++; }
    [Phase1] void First() { if (step == 0 && c > 4) { phases[0]++; } }
    [Phase2] void Second() { if (step == 0 && c > 4) { phases[1]++; } }
    [Phase3] void Third() { if (step == 0 && c > 4) { phases[2]++; } }
    [Phase4] void Fourth() { if (step == 0 && c > 4) { phases[3]++; } }
    [EndCycle] void Finish()
    {
        if (step == 1) { return; }
        ends++;
        if (c == 44)
        {
            obsI[0] = n;
            obsI[1] = ends;
            for (int i = 0; i < 4; i++) { obsI[2 + i] = phases[i]; }
            step = 1;
        }
    }
}
"""
TASKS_EXPECTED = [4, 44, 10, 10, 10, 10, 1, 0]


class Generated(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.cases = [PlantGen(random.Random(s)).make() for s in range(40)]

    def test_json(self):
        for c in self.cases[:10]:
            d = A.from_json(json.loads(json.dumps(A.to_json(c))))
            self.assertEqual(Batch([c], 3).program(), Batch([d], 3).program())

    def test_a_variant_in_the_same_batch_has_its_own_names(self):
        c = self.cases[0]
        text = Batch([c, c], 3).program()
        names = re.findall(r"(?m)^(?:type|interface|global \S+) (\w+)", text)
        self.assertEqual(len(names), len(set(names)))

    def test_rename_keeps_names_held_as_text(self):
        """An aggregate holds the name of its array as text; a campaign stopped at a variant without the array."""
        rename = TR.BY_ID["T-RENAME"]
        seen = 0
        for c in self.cases:
            sources = {n.source for n in A.walk(c.code()) if type(n).__name__ == "Elem"}
            seen += len(sources)
            self.assertFalse(sources & set(rename.mapping(c)))
            if rename.applies(c, None, c):
                self.assertTrue(TR.same_observations(c, rename.apply(c, None, c)))
        self.assertGreater(seen, 0)

    def test_no_recursion_through_handlers(self):
        """Handlers of an interface event belong to the first implementer, so its methods are not finished yet."""
        for c in self.cases:
            RS.check_case(c)

    def test_bodies_use_their_locals(self):
        used = 0
        for c in self.cases:
            for body in c.world_obj().bodies():
                own = {n.name for n in A.walk(body) if isinstance(n, C.Local) and "[" in n.type}
                used += sum(1 for n in A.walk(body) if isinstance(n, A.Field) and n.name in own)
        self.assertGreater(used, 0)

    def test_lines_of_a_world_belong_to_its_case(self):
        batch = Batch(self.cases[:3], 3)
        text = batch.program()
        where = case_lines(text)
        found = 0
        for k, line in enumerate(text.splitlines(), 1):
            for i, c in enumerate(batch.cases):
                if re.match(rf"(type|interface) \w+{c.world.name}\b", line):
                    self.assertEqual(where.get(k), i, line)
                    found += 1
        self.assertGreater(found, 5)

    def test_minimizer(self):
        c = self.cases[1]
        smaller = M.reductions(c)
        self.assertTrue(any(A.to_json(x.world) != A.to_json(c.world) for x in smaller))
        self.assertTrue(all(M.size(x) < M.size(c) for x in smaller))


if __name__ == "__main__":
    unittest.main()
