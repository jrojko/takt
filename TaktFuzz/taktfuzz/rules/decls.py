"""Typing rules of fragment 14 (block 4), written from the specification: generated interfaces, component types,
properties, functions, globals, the instances with their ports and nested instances, the references of the program and
the event handlers."""
from ..ast import decls as D
from ..ast import scalars as A
from ..ast.calls import Return
from ..ast.types import BOOL, DOUBLE, FLOAT, INT, UINT, ArrT, CompT, IfaceT, StructT, is_num, is_scalar, is_str, parse
from ..ast.world import struct_member
from ..ast.worlds import IN, READONLY, bound, by_place, unref
from .calls import VOID
from .scalars import Reject, implicit

REF = "docs-web/src/content/docs/reference"
AGGREGATORS = ("any", "all", "min", "max", "sum")

RULES = {
    "R-PROP-01": (f"{REF}/komponenty-a-porty.md", "a property has a scalar or string type and a getter that returns it"),
    "R-PROP-02": (f"{REF}/komponenty-a-porty.md", "a property without a setter is read only (TK2048)"),
    "R-PROP-03": (f"{REF}/komponenty-a-porty.md", "a property has no address for ref and out (TK4016), nor for a local reference (TK3002)"),
    "R-PROP-04": (f"{REF}/komponenty-a-porty.md", "+= of a string property is refused (TK2048)"),
    "GAP-PROP-01": (f"{REF}/komponenty-a-porty.md", "the value of ++p or p++ of a property inside an expression: whether the setter's change "
                                  "shows is not specified"),
    "R-GLOBAL-01": (f"{REF}/deklarace-a-inicializace.md", "a global is a scalar, an enum, a string, a struct or an array of them (TK2008)"),
    "R-IMPL-01": (f"{REF}/rozhrani.md", "a type implements every method (TK2005) and event (TK2101) of its interfaces with the same "
                               "result and parameters (TK2006, TK2102); the names of the parameters may differ"),
    "R-AGGR-01": (f"{REF}/rozhrani.md", "[Aggregate] stands on a method with a result: any, all bool; sum int, uint, float, "
                               "double; min, max a number (TK2103)"),
    "R-GROUP-01": (f"{REF}/rozhrani.md", "an array of implementers in place of an interface: every method with a result has "
                                "[Aggregate] and none a ref or out parameter (TK2104); not empty with min or max (TK2105)"),
    "R-BIND-01": (f"{REF}/typovane-porty-a-io.md", "the initializer of an instance binds every port (TK3001) to a place of exactly its type "
                                "(TK3004), declared before when it leads through a reference (TK3009); a read-only place "
                                "only to an in port (TK3003); an in port also takes an expression"),
    "R-REC-01": (f"{REF}/metody-a-volani.md", "recursion is refused, direct, indirect and through an interface or an event (TK4009)"),
    "R-BIND-02": (f"{REF}/komponenty-a-porty.md", "the initializer names members of the type (TK3006) and gives them constants; it cannot "
                                "initialize a nested instance (TK2008)"),
    "R-ROOT-01": (f"{REF}/konfigurace-programu.md", "a ref member of the program has an interface type or an array of it and binds itself to "
                                "instances, arrays and references declared before (TK3009)"),
    "R-HAND-01": (f"{REF}/uzivatelske-udalosti.md", "on path.E(params): the path leads to a component or an array of them, its type has "
                                       "the event with exactly these parameters (TK2050); a handler of an event bool "
                                       "returns bool"),
    "R-HAND-02": (f"{REF}/uzivatelske-udalosti.md", "a registration of an array names no instance twice and does not lead through a "
                                       "reference to a whole group (TK2050)"),
}


def reject(code, rule):
    raise Reject(code, rule)


# --- the types

def check_decl(c):
    """Every declaration of the generated world of c.world."""
    w = c.world
    for i in w.decl.interfaces:
        for m in i.methods:
            aggregate(m)
    for comp in w.components.values():
        for name in comp.implements:
            implemented(w, comp, name)
    c.scopes = []
    for f in c.case.fields:
        instance_field(c, f)
    for comp in w.components.values():
        c.this = CompT(comp.name)
        nested(c, comp)
        for p in comp.props.values():
            prop(c, p)
        for m in comp.methods.values():
            method(c, m)
    c.this = None
    for p in w.props.values():
        prop(c, p)
    for m in w.methods.values():
        method(c, m)
    c.free = True
    for m in w.functions.values():
        method(c, m)
    c.free = False
    for h in w.handlers:
        handler(c, h)
    recursion(c)
    c.scopes, c.ret, c.body = [], VOID, None


def returns(body):
    return bool(body) and isinstance(body[-1], Return) and body[-1].value is not None


def recursion(c):
    """R-REC-01: calls, also through an interface, and events with their handlers."""
    w = c.world
    after = {}
    for a, b in c.edges:
        after.setdefault(a, set()).add(b)
    for comp in w.components.values():
        for i in comp.implements:
            for m in w.interfaces[i]:
                after.setdefault(id(m), set()).add(id(comp.methods[m.name]))
    done, path = set(), set()

    def visit(n):
        if n in path:
            reject("TK4009", "R-REC-01")
        if n in done:
            return
        path.add(n)
        for x in after.get(n, ()):
            visit(x)
        path.discard(n)
        done.add(n)
    for n in list(after):
        visit(n)


def method(c, m):
    c.body = id(m)
    optional = False
    for _, t, d in m.params:
        if d is None and optional:
            reject("TK2059", "R-CALL-02")
        optional |= d is not None
    if m.ret != VOID and not returns(m.body):
        reject("MODEL", "R-RET-01")                                 # a deeper analysis of paths (TK4001) is not needed
    c.ret = m.ret
    c.scopes = [{p: (parse(unref(t)), "ref" if by_place(t) else "") for p, t, _ in m.params}]
    c.block(m.body)


def prop(c, p):
    t = parse(p.type)
    if not is_scalar(t):
        reject("TK2048", "R-PROP-01")
    method(c, p.get)
    if p.set is not None:
        method(c, p.set)


def aggregate(m):
    if not m.agg:
        return
    t = None if m.ret == VOID else parse(m.ret)
    ok = {"any": t == BOOL, "all": t == BOOL, "sum": t in (INT, UINT, FLOAT, DOUBLE)}.get(m.agg, t is not None and is_num(t))
    if not ok or m.agg not in AGGREGATORS:
        reject("TK2103", "R-AGGR-01")


def implemented(w, comp, name):
    for m in w.interfaces[name]:
        own = comp.methods.get(m.name)
        if own is None:
            reject("TK2005", "R-IMPL-01")
        if own.ret != m.ret or [t for _, t, _ in own.params] != [t for _, t, _ in m.params]:
            reject("TK2006", "R-IMPL-01")
    for e, params in w.events[name].items():
        own = comp.events.get(e)
        if own is None:
            reject("TK2101", "R-IMPL-01")
        if [t for _, t in own] != [t for _, t in params] or comp.rets.get(e) != w.event_rets[name, e]:
            reject("TK2102", "R-IMPL-01")


# --- places of the initializers

def place_type(c, text, before=None):
    """(type, read only) of a place written as text in the scope of c.this or of the program. `before`: the names declared
    before the binding; a path through a reference needs its root among them (TK3009)."""
    import re
    root, rest = re.match(r"(\w+)(.*)", text).groups()
    w = c.world
    steps = re.findall(r"\.(\w+)|\[(\d+)\]", rest)
    own = c.this is not None and w.member_text(c.this, root) is not None
    if own:
        ft = w.member_text(c.this, root)
        t, ro, through = parse(unref(ft)), ft.startswith((IN, READONLY)), False
    else:
        f = next((f for f in c.case.fields if f.name == root and (c.this is None or f.scope)), None)
        if f is None:
            reject("TK1002", "R-NAME-02")
        t, ro, through = parse(f.type), False, f.mode == "ref"
    for m, k in steps:
        if k:
            if not isinstance(t, ArrT):
                reject("TK2017", "R-ARR-01")
            if t.n is not None and int(k) >= t.n:
                reject("TK2018", "R-ARR-01")
            t = t.elem
        elif isinstance(t, StructT):
            t = struct_member(t, m)
        else:
            ft = w.member_text(t, m)
            if ft is None:
                reject("TK1007", "R-STRUCT-02")
            ro = ft.startswith((IN, READONLY)) or ro and not bound(ft)
            through |= bound(ft)
            t = parse(unref(ft))
        if t is None:
            reject("TK1007", "R-STRUCT-02")
    if through and before is not None and root not in before and not own:
        reject("TK3009", "R-BIND-01")
    return t, ro


def implements(w, t, iface):
    return t == iface or isinstance(t, CompT) and iface.name in w.components[t.name].implements


def group(c, iface, at, place=None):
    """R-GROUP-01: an array of the type `at` bound to a reference to the interface."""
    w = c.world
    if at.bounds is not None or not implements(w, at.elem, iface):
        reject("TK3004", "R-BIND-01")
    for m in w.interfaces[iface.name]:
        if m.ret != VOID and not m.agg or any(by_place(t) for _, t, _ in m.params):
            reject("TK2104", "R-GROUP-01")
    if at.n is None and any(m.agg in ("min", "max") for m in w.interfaces[iface.name]):
        name = place if isinstance(place, str) else getattr(place, "name", None)
        f = next((f for f in c.case.fields if f.name == name and c.this is None), None)
        if f is None:
            reject("MODEL", "R-GROUP-01")                           # the length is not known here
        if not f.init:
            reject("TK2105", "R-GROUP-01")


def reference(c, text, target, before):
    t, _ = place_type(c, text, before)
    if isinstance(target, IfaceT) and isinstance(t, ArrT):
        group(c, target, t, text)
    elif not (implements(c.world, t, target) if isinstance(target, IfaceT) else t == target):
        reject("TK3004", "R-BIND-01")


def initializer(c, comp, init, before, nested_names=()):
    members = {m: ft for m, ft, _ in c.world.components[comp.name].members}
    init = init or {}
    for m, x in init.items():
        if m not in members:
            reject("TK3006", "R-BIND-02")
        ft = members[m]
        target = parse(unref(ft))
        if bound(ft):
            port(c, ft, target, x, before)
        elif isinstance(target, CompT) or isinstance(target, ArrT) and isinstance(target.elem, CompT):
            reject("TK2008", "R-BIND-02")
        elif isinstance(x, A.Node):
            reject("TK3007", "R-BIND-02")
    if any(bound(ft) and m not in init for m, ft in members.items()):
        reject("TK3001", "R-BIND-01")


def port(c, ft, target, x, before):
    if isinstance(x, A.Node):
        if not ft.startswith(IN):
            reject("TK3002", "R-BIND-01")
        a = c.expr(x)
        if isinstance(target, StructT) or not implicit(a.type, a.const, target):
            reject("TK2001", "R-BIND-01")
    elif isinstance(target, ArrT) and isinstance(target.elem, (CompT, IfaceT)):
        if target.n is not None and target.n != len(x):
            reject("TK3008", "R-BIND-01")
        for y in x:
            reference(c, y, target.elem, before)
    elif isinstance(target, (CompT, IfaceT)):
        reference(c, x, target, before)
    else:
        t, ro = place_type(c, x, before)
        if t != target:
            reject("TK3004", "R-BIND-01")
        if ro and not ft.startswith(IN):
            reject("TK3003", "R-BIND-01")


def instance_field(c, f):
    """A field of the case that holds instances, or a reference of the program."""
    t = parse(f.type)
    names = [g.name for g in c.case.fields]
    before = set(names[:names.index(f.name)])
    if f.mode == "ref":
        target = t.elem if isinstance(t, ArrT) else t
        if not isinstance(target, IfaceT):
            reject("TK2106", "R-ROOT-01")
        if isinstance(t, ArrT) and t.n is not None and t.n != len(f.init):
            reject("TK3008", "R-BIND-01")
        for x in f.init if isinstance(t, ArrT) else (f.init,):
            reference(c, x, target, before)
    elif isinstance(t, CompT):
        initializer(c, t, f.init, before)
    elif isinstance(t, ArrT) and isinstance(t.elem, CompT):
        if any(ft.startswith("ref ") and ft.endswith("[]") for _, ft, _ in c.world.components[t.elem.name].members):
            reject("TK9001", "R-BIND-01")
        for x in f.init:
            initializer(c, t.elem, x, before)


def nested(c, comp):
    """The nested instances of a type, bound to the members before them."""
    for m, ft, default in comp.members:
        t = parse(unref(ft))
        if bound(ft):
            continue
        if isinstance(t, CompT):
            initializer(c, t, default, None)
        elif isinstance(t, ArrT) and isinstance(t.elem, CompT):
            for x in default:
                initializer(c, t.elem, x, None)


# --- the handlers

def handler(c, h):
    w = c.world
    t, _ = place_type(c, h.source)
    if isinstance(t, ArrT):
        t = t.elem
    elif h.index is not None:
        reject("TK2050", "R-HAND-01")
    params = w.event(t, h.event) if isinstance(t, (CompT, IfaceT)) else None
    if params is None or [x for _, x in h.params] != [x for _, x in params] or h.ret != w.event_ret(t, h.event):
        reject("TK2050", "R-HAND-01")
    if h.ret != VOID and not returns(h.body):
        reject("MODEL", "R-HAND-01")
    subscribed(c, h)
    c.body = id(h)
    for name, comp in w.components.items():
        if CompT(name) == t or isinstance(t, IfaceT) and t.name in comp.implements:
            c.edges.append(((name, h.event), id(h)))
    c.ret = h.ret
    c.scopes = [{p: (parse(x), "") for p, x in h.params}]
    if h.index is not None:
        c.scopes[0][h.index] = (INT, "")
    c.block(h.body)


def subscribed(c, h):
    """R-HAND-02, decided on the bound instances."""
    from ..interpreter import values as V
    from ..interpreter.scalars import Interpreter
    if getattr(c, "bound", None) is None:
        c.bound = Interpreter(c.case, {})
    targets = next(ts for x, ts in c.bound.handlers if x is h)
    if any(isinstance(o, V.Group) for o, _ in targets) or len({id(o) for o, _ in targets}) != len(targets):
        reject("TK2050", "R-HAND-02")
