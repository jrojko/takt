"""Component worlds of fragments 5-8, 12 and 13: fixed component types whose methods are AST, and the event handlers of the program.

A case of a world has the instances among its fields (`FieldDecl("n0", "Node", {"id": 0})`) and lives directly in the
batch program (prefix `cK_`), because handlers (`on n0.Ev(...)`) can only be declared in the program. The method bodies
are written once here, from the specification, and run by the interpreter like the steps of a case.

World nodes have negative ids, so they never collide with the ids of a generated case.
"""
from . import calls as C
from . import flow as F
from . import reactive as X
from . import scalars as A
from . import structs as T
from . import times as M
from . import world as W
from .reactive import clocked
from .scalars import Case
from .strings import StrMethod
from .types import COMPONENT_NAMES, INTERFACE_NAMES, ArrT, CompT, IfaceT, parse

REF = "ref "
IN = "in "
READONLY = "readonly "
OUT = "out "
MODES = (REF, OUT)
QUALIFIERS = MODES + (IN, READONLY)


def unref(type_text):
    """The type text without the mode of a `ref` member or a `ref`/`out` parameter, or the qualifier of an `in` port
    or a `readonly` member."""
    for mode in QUALIFIERS:
        if type_text.startswith(mode):
            return type_text[len(mode):]
    return type_text


def bound(type_text):
    """A member bound by the initializer of the instance: a `ref`, `in` or `out` port."""
    return type_text.startswith((REF, IN, OUT))


def fixed(type_text):
    """A member the steps never write: a `readonly` member or an `in` port (R-RO-01)."""
    return type_text.startswith((READONLY, IN))


def by_place(type_text):
    """A ref or out parameter: the argument is a place of the caller."""
    return type_text.startswith(MODES)


class Method:
    def __init__(self, name, params, ret, body):
        self.name = name
        self.params = params            # ((name, type text, default constant or None), ...)
        self.ret = ret                  # type text or "void"
        self.body = body                # tuple of statements
        self.label = name               # its name in the coverage features

    def required(self):
        return sum(1 for _, _, d in self.params if d is None)


class Component:
    def __init__(self, name, members, events, methods, implements=()):
        self.name = name
        self.members = members          # ((name, type text, default), ...): what a field of the type starts with;
                                        # a `ref T` member or an `in T` port is bound by the initializer of the
                                        # instance (a field name, or a constant of an `in` port); `readonly T` has
                                        # its default declared and may be overridden by the initializer; any
                                        # other member declares a default that is not zero
        self.events = events            # {event: ((param, type text), ...)}
        self.methods = {m.name: m for m in methods}
        self.implements = implements    # interface names
        self.props = {}                 # {name: Prop}
        self.rets = {}                  # {event: "bool"} of the events with a result


class Prop:
    """A property: its getter and its setter (or None) as methods."""
    def __init__(self, decl):
        self.decl, self.name, self.type = decl, decl.name, decl.type
        self.get = Method(decl.name, (), decl.type, decl.getter)
        self.set = None if decl.setter is None else Method(decl.name, (("value", decl.type, None),), "void", decl.setter)
        self.get.label = "get"
        if self.set is not None:
            self.set.label = "set"


class Handler:
    """on <source>.<event>(params) { body } in the program; source is an instance field of the case, or an array
    of instances: `on cells[int i].E(...)` (index "i") or `on cells.E(...)` (index None) for every element."""
    def __init__(self, source, event, params, body, index=None):
        self.source, self.event, self.params, self.body = source, event, params, body
        self.index = index


class World:
    def __init__(self, name, components, instances, handlers, interfaces=None, data=(), register=True):
        self.name = name
        self.data = data                # FieldDecls the instances refer to (targets of their references)
        self.refs = ()                  # FieldDecls of arrays of references to the instances
        self.components = {c.name: c for c in components}
        self.decl = None                # the WorldDecl of a generated world
        self.functions, self.methods, self.props = {}, {}, {}   # free functions, methods and properties of the program
        self.events, self.event_rets = {}, {}   # {interface: {event: params}}, {(interface, event): "bool"}
        self.interfaces = interfaces or {}  # {name: (Method without body, ...)}
        for i in self.interfaces:
            INTERFACE_NAMES.add(i)
        self.instances = instances      # ((field name, component, init {member: constant}), ...)
        self.handlers = handlers
        self.cyclic = any(clocked(m.body) for c in components for m in c.methods.values())
        for c in components:
            COMPONENT_NAMES.add(c.name)
            W.COMPONENTS[c.name] = c.members
        if register:
            W.WORLDS[name] = self

    # --- types

    def member_type(self, t, name):
        if t is not None and not isinstance(t, CompT):
            return None
        for m, ft, _ in self.components[t.name].members if t is not None else ():
            if m == name:
                return parse(unref(ft))
        p = self.prop(t, name)
        return None if p is None else parse(p.type)

    def prop(self, t, name):
        """The property `name` of a component type, or of the program (t None)."""
        if t is None:
            return self.props.get(name)
        return self.components[t.name].props.get(name) if isinstance(t, CompT) else None

    def member_text(self, t, name):
        """The type text of a data member or port with its qualifier, or None."""
        if not isinstance(t, CompT):
            return None
        return next((ft for m, ft, _ in self.components[t.name].members if m == name), None)

    def method(self, t, name):
        if isinstance(t, IfaceT):
            return next((m for m in self.interfaces[t.name] if m.name == name), None)
        return self.components[t.name].methods.get(name)

    def own_method(self, this, name, free=False):
        """What M(args) without a receiver calls: a method of the current instance or of the program, else a function."""
        m = None if free else self.methods.get(name) if this is None else self.components[this.name].methods.get(name)
        return m or self.functions.get(name)

    def event(self, t, name):
        if isinstance(t, IfaceT):
            return self.events.get(t.name, {}).get(name)
        return self.components[t.name].events.get(name)

    def event_ret(self, t, name):
        if isinstance(t, IfaceT):
            return self.event_rets.get((t.name, name), "void")
        return self.components[t.name].rets.get(name, "void")

    def observed(self, t):
        return [(m, parse(unref(ft))) for m, ft, _ in self.components[t.name].members if not bound(ft)]

    def fixed(self, t, name):
        if not isinstance(t, CompT):
            return False
        return any(m == name and fixed(ft) for m, ft, _ in self.components[t.name].members)

    # --- the interpreter

    def make(self, interp, t, init):
        from ..interpreter import values as V
        from ..interpreter.scalars import initial
        if isinstance(t, IfaceT):
            return None                 # a reference of the program: bound by bind()
        slots = {}
        for m, ft, default in self.components[t.name].members:
            if bound(ft):
                slots[m] = None         # bound by bind()
                continue
            pt = parse(unref(ft))
            value = (init or {}).get(m, default)
            slots[m] = initial(pt, value) if V.is_scalar(pt) else V.make(interp, pt, value, m)
        return V.Obj(t, slots)

    def make_refs(self, t, init):
        """An array of references: bound by bind()."""
        from ..interpreter import values as V
        return V.Arr(t, [None] * len(init or ()))

    def bind(self, interp):
        """Binds the references of the case: the ports of the instances and the references of the program (3.10)."""
        from ..interpreter import values as V
        for f in interp.case.fields:
            t = parse(f.type)
            if f.mode != "ref":
                self.bind_value(interp, t, interp.state[f.name], f.init, None)
            elif isinstance(t, ArrT):
                interp.state[f.name] = V.Arr(t, [self.reference(interp, x, t.elem, None) for x in f.init])
            else:
                interp.state[f.name] = self.reference(interp, f.init, t, None)
        self.connect(interp)

    def bind_value(self, interp, t, value, init, this):
        """The ports of an instance or of an array of them, `this` is the enclosing instance."""
        if isinstance(t, CompT):
            self.bind_instance(interp, t, value, init or {}, this)
        elif isinstance(t, ArrT) and isinstance(t.elem, CompT):
            for obj, x in zip(value.items, init):
                self.bind_instance(interp, t.elem, obj, x or {}, this)

    def bind_instance(self, interp, comp, obj, init, this):
        members = self.components[comp.name].members
        for m, ft, _ in members:
            if bound(ft) and m in init:
                obj.slots[m] = self.binding(interp, m, ft, init[m], this)
        for m, ft, default in members:          # the ports first, then the nested instances (6.4)
            if not bound(ft):
                self.bind_value(interp, parse(unref(ft)), obj.slots[m], default, obj)

    def binding(self, interp, m, ft, x, this):
        from ..interpreter import values as V
        from ..interpreter.scalars import Loc
        target = parse(unref(ft))
        if isinstance(x, A.Node):               # an expression, evaluated by every read
            return V.Ref(Getter(interp, x, target, this))
        if isinstance(target, ArrT) and isinstance(target.elem, (CompT, IfaceT)):
            return V.Arr(target, [self.reference(interp, y, target.elem, this) for y in x])
        if isinstance(x, tuple):                # op, a, b over two fields of a fixed world
            return V.Ref(Loc(Computed(interp.state, *x), m))
        if not isinstance(x, str):
            return V.Ref(Loc({m: (int(x), V.EMPTY)}, m))        # a constant
        if isinstance(target, (CompT, IfaceT)):
            return self.reference(interp, x, target, this)
        return V.Ref(resolve(interp, x, this))

    def reference(self, interp, text, target, this):
        """An instance, or an array of implementers as one component."""
        from ..interpreter import values as V
        value = resolve(interp, text, this).get()
        return V.Group(target, value) if isinstance(value, V.Arr) else value

    def connect(self, interp):
        """The instances each handler belongs to: interp.handlers = [(handler, [(instance, position), ...]), ...]."""
        from ..interpreter import values as V
        interp.handlers = []
        for h in self.handlers:
            value = resolve(interp, h.source).get()
            interp.handlers.append((h, list(zip(value.items, range(len(value.items)))) if isinstance(value, V.Arr)
                                    else [(value, None)]))

    def rebind(self, interp):
        """A deep copy of the state keeps the references inside it; the handlers belong to the copied instances."""
        self.connect(interp)

    # --- the rules

    def annotations(self, case):
        """Annotations of the method bodies and handlers, checked against the fields of `case`."""
        from ..rules import calls
        return calls.check_world(self, case)

    def fields(self):
        return self.data + tuple(A.FieldDecl(name, comp, dict(init)) for name, comp, init in self.instances) + \
            self.refs

    # --- the program text

    def bodies(self):
        """The bodies of all methods, accessors and handlers."""
        owners = [self, *self.components.values()]
        out = [m.body for o in owners for m in o.methods.values()] + [m.body for m in self.functions.values()]
        out += [m.body for o in owners for p in o.props.values() for m in (p.get, p.set) if m is not None]
        return out + [h.body for h in self.handlers]

    def program_names(self, case):
        """The names that get the prefix of the case in the program."""
        return [f.name for f in case.fields if not f.scope] + list(self.methods) + list(self.props)

    def type_lines(self):
        from ..printer import calls
        return calls.type_lines(self)

    def case_members(self, case, prefix):
        from ..printer import calls
        return calls.case_members(self, case, prefix)


def declared(decl):
    """The World of a generated declaration."""
    components = []
    for c in decl.components:
        comp = Component(c.name, c.members, {e.name: e.params for e in c.events}, c.methods, c.implements)
        comp.props = {p.name: Prop(p) for p in c.props}
        comp.rets = {e.name: e.ret for e in c.events}
        components.append(comp)
    w = World(decl.name, components, (), decl.handlers, {i.name: i.methods for i in decl.interfaces}, register=False)
    w.decl = decl
    w.events = {i.name: {e.name: e.params for e in i.events} for i in decl.interfaces}
    w.event_rets = {(i.name, e.name): e.ret for i in decl.interfaces for e in i.events}
    w.functions = {m.name: m for m in decl.functions}
    w.methods = {m.name: m for m in decl.methods}
    w.props = {p.name: Prop(p) for p in decl.props}
    return w


def names(case):
    """Every word of the generated declarations and of the initializers of the case: names its steps cannot change alone."""
    import json
    import re
    if not isinstance(case.world, A.Node):
        return set()
    inits = [f.init for f in case.fields if f.mode or isinstance(getattr(parse(f.type), "elem", parse(f.type)), CompT)]
    return set(re.findall(r"\w+", json.dumps(A.to_json([case.world, inits]))))


def computed(case):
    """The names whose read may run code of the case: properties and in ports bound to an expression."""
    w = case.world_obj()
    if w is None or w.decl is None:
        return set()
    out = set(w.props)
    for c in w.components.values():
        out |= set(c.props) | {m for m, ft, _ in c.members if ft.startswith(IN)}
    return out


class Computed:
    """The getter of an `in bool` port bound to `a op b` over two bool fields of the case: every read evaluates it.
    It holds the state of the interpreter, so a deep copy of the state keeps it pointing into the copy."""
    __slots__ = ("state", "op", "a", "b")

    def __init__(self, state, op, a, b):
        self.state, self.op, self.a, self.b = state, op, a, b

    def __getitem__(self, key):
        from ..interpreter.scalars import TD
        (x, tx), (y, ty) = self.state[self.a], self.state[self.b]
        if x is TD or y is TD:
            return (TD, tx | ty)
        v = (bool(x) | bool(y)) if self.op == "|" else (bool(x) & bool(y)) if self.op == "&" else bool(x) ^ bool(y)
        return (int(v), tx | ty)


class Getter:
    """An `in` port bound to an expression of the scope that declares the instance: every read evaluates it."""
    __slots__ = ("it", "node", "type", "this")

    def __init__(self, it, node, t, this):
        self.it, self.node, self.type, self.this = it, node, t, this

    def __deepcopy__(self, memo):
        from copy import deepcopy
        return Getter(self.it, self.node, self.type, deepcopy(self.this, memo))

    def get(self):
        from ..interpreter.calls import read_port
        return read_port(self.it, self.node, self.type, self.this)

    def same(self, other):
        return False


def resolve(interp, text, this=None):
    """Loc of a place written as text from the members of `this`, else from the fields of the case: `tr`, `arr[1]`, `u0.sp`."""
    import re
    from ..interpreter.scalars import Loc
    root, rest = re.match(r"(\w+)(.*)", text).groups()
    loc = this.member(root) if this is not None and root in this.slots else Loc(interp.state, root)
    for member, k in re.findall(r"\.(\w+)|\[(\d+)\]", rest):
        if member:
            loc = loc.get().member(member)
        else:
            loc = Loc(loc.get().items, int(k))
    return loc


class Builder:
    """AST with negative ids."""
    def __init__(self, start=-1):
        self.next = start

    def id(self):
        self.next -= 1
        return self.next + 1

    def f(self, name):
        return A.Field(self.id(), name)

    def lit(self, v):
        return A.Lit(self.id(), v)

    def bin(self, op, a, b):
        return A.Binary(self.id(), op, a, b)

    def conv(self, t, x):
        return A.Convert(self.id(), t, x)

    def assign(self, target, value):
        return A.Assign(self.id(), target, value)

    def compound(self, target, op, value):
        return A.Compound(self.id(), target, op, value)

    def member(self, base, name):
        return T.Member(self.id(), base, name)

    def call(self, recv, method, *args):
        return C.Call(self.id(), recv, method, tuple(args))

    def do(self, recv, method, *args):
        return C.CallStmt(self.id(), self.call(recv, method, *args))

    def ret(self, value=None):
        return C.Return(self.id(), value)

    def emit(self, event, *args):
        return C.Emit(self.id(), event, tuple(args))


def _nodes():
    b = Builder(-1)
    f, lit, bin_, conv = b.f, b.lit, b.bin, b.conv
    log = lambda k: b.do(None, "Log", bin_("+", lit(k), f("id")))
    methods = [
        # trace of the calls of this instance: the order of calls is observable
        Method("Log", (("k", "int", None),), "void",
               (b.assign(f("tr"), bin_("%", bin_("+", bin_("*", f("tr"), lit(100)), f("k")), lit(100000000))),)),
        Method("M3", (("x", "byte", None),), "byte",
               (log(30), b.compound(f("nb"), "+", f("x")), b.ret(conv("byte", bin_("-", f("nb"), f("id")))))),
        Method("M2", (("x", "short", None), ("w", "int", 7)), "short",
               (log(20), b.assign(f("ns"), conv("short", bin_("-", f("ns"), bin_("*", f("x"), f("w"))))),
                b.emit("Ev", f("ns")),
                b.ret(conv("short", bin_("+", bin_("+", f("ns"), f("x")), f("w")))))),
        Method("M1", (("x", "int", None),), "int",
               (log(10), b.assign(f("ni"), bin_("+", bin_("*", f("ni"), lit(3)), f("x"))),
                b.ret(bin_("+", bin_("*", f("ni"), lit(2)), b.call(None, "M3", conv("byte", f("x"))))))),
        Method("M4", (("q", "P", None),), "int",
               (log(40), b.assign(b.member(f("q"), "a"), bin_("+", bin_("+", b.member(f("q"), "a"), f("id")), lit(1))),
                b.assign(b.member(f("q"), "c"), bin_("+", bin_("*", b.member(f("q"), "c"), lit(2)), lit(1))),
                b.assign(f("sp"), f("q")),
                b.ret(bin_("+", b.member(f("q"), "a"), b.member(f("q"), "b"))))),
        # a defaulted parameter written by the method, and an early return: the next call without the argument sees
        # the default again (9.2, the parameter block is restored before every return)
        Method("M7", (("x", "short", None), ("w", "int", 7)), "void",
               (log(70), b.compound(f("w"), "+", f("x")),
                A.If(b.id(), A.Compare(b.id(), ">", f("x"), lit(100)),
                     (b.assign(f("ni"), bin_("+", f("ni"), f("w"))), b.ret()), ()),
                b.assign(f("ni"), bin_("-", f("ni"), f("w"))))),
        Method("M6", (("s", "string[8]", None),), "void",
               (log(60), b.assign(f("nt"), bin_("+", StrMethod(b.id(), "Right", f("nt"), (lit(4),)), f("s"))))),
        # calls of the peer instance through a reference member: the event cascade of M2 runs inside, and the
        # instance that runs M8 may be called again by a handler
        Method("M8", (("x", "int", None),), "int",
               (log(80), b.assign(f("ni"), bin_("+", bin_("*", f("ni"), lit(3)), f("x"))),
                b.ret(bin_("+", bin_("+", bin_("*", f("ni"), lit(2)),
                                     b.call(f("peer"), "M2", conv("short", bin_("+", f("x"), f("ni"))))),
                           b.call(f("peer"), "M3", conv("byte", f("x"))))))),
    ]
    node = Component("Node",
                     (("id", "byte", 0), ("nb", "byte", 0), ("ns", "short", 0), ("ni", "int", 0), ("sp", "P", {}),
                      ("nt", "string[12]", ""), ("tr", "int", 0), ("peer", "ref Node", None)),
                     {"Ev": (("v", "short"),)}, methods)
    handlers = [
        Handler("n0", "Ev", (("v", "short"),), (b.do(f("n1"), "M2", f("v"), lit(3)),)),
        Handler("n1", "Ev", (("v", "short"),), (b.do(f("n2"), "M2", conv("short", bin_("+", f("v"), lit(1)))),)),
    ]
    instances = (("n0", "Node", {"id": 0, "peer": "n1"}), ("n1", "Node", {"id": 1, "peer": "n2"}),
                 ("n2", "Node", {"id": 2, "peer": "n0"}))
    return World("nodes", [node], instances, handlers)


NODES = _nodes()


def _units():
    """References and interfaces (fragment 6): Unit and Acc implement IVal; the instances share one trace through
    `ref int tr`, Unit has a peer instance, a short and a struct it refers to, and arrays of IVal references hold the
    instances, one of them twice."""
    b = Builder(-1)
    f, lit, bin_, conv, mem = b.f, b.lit, b.bin, b.conv, b.member
    log = lambda k, own=True: b.do(None, "Log", bin_("+", lit(k), f("id")) if own else lit(k))
    trace = Method("Log", (("k", "int", None),), "void",
                   (b.assign(f("tr"), bin_("%", bin_("+", bin_("*", f("tr"), lit(100)), f("k")), lit(100000000))),))
    unit = Component("Unit", (
        ("id", "byte", 0), ("nb", "byte", 0), ("ns", "short", 0), ("ni", "int", 0), ("sp", "P", {}),
        ("tr", "ref int", None), ("peer", "ref Unit", None), ("rs", "ref short", None), ("rp", "ref P", None)), {}, [
        trace,
        Method("M3", (("x", "byte", None),), "byte",
               (log(30), b.compound(f("nb"), "+", f("x")), b.ret(conv("byte", bin_("-", f("nb"), f("id")))))),
        # a call through a reference member to another instance
        Method("M1", (("x", "int", None),), "int",
               (log(10), b.assign(f("ni"), bin_("+", bin_("*", f("ni"), lit(3)), f("x"))),
                b.ret(bin_("+", bin_("*", f("ni"), lit(2)), b.call(f("peer"), "M3", conv("byte", f("x"))))))),
        # a ref parameter: the caller's struct changes
        Method("M5", (("q", "ref P", None),), "void",
               (log(50), b.assign(mem(f("q"), "b"), conv("short", bin_("+", mem(f("q"), "b"), f("nb")))),
                b.assign(mem(f("q"), "a"), bin_("-", mem(f("q"), "a"), mem(f("sp"), "a"))))),
        # writes through the reference members
        Method("M7", (("x", "short", None),), "void",
               (log(65), b.assign(f("rs"), conv("short", bin_("+", bin_("*", f("rs"), lit(2)), f("x")))),
                b.assign(mem(f("rp"), "a"), bin_("+", mem(f("rp"), "a"), f("rs"))))),
        Method("Get", (), "int", (log(70), b.ret(bin_("+", f("ni"), f("nb"))))),
        Method("Add", (("x", "int", None),), "void", (log(75), b.assign(f("ni"), bin_("+", f("ni"), f("x"))))),
        Method("Peek", (("x", "int", None),), "int", (b.ret(bin_("-", f("ni"), f("x"))),)),
    ], implements=("IVal",))
    acc = Component("Acc", (("v", "int", 0), ("tr", "ref int", None)), {}, [
        trace,
        Method("Get", (), "int", (log(80, False), b.ret(f("v")))),
        Method("Add", (("x", "int", None),), "void",
               (log(85, False), b.assign(f("v"), bin_("+", bin_("*", f("v"), lit(2)), f("x"))))),
        Method("Peek", (("x", "int", None),), "int", (b.ret(bin_("+", f("v"), f("x"))),)),
    ], implements=("IVal",))
    ival = (Method("Get", (), "int", None), Method("Add", (("x", "int", None),), "void", None),
            Method("Peek", (("x", "int", None),), "int", None))
    data = (A.FieldDecl("tr", "int", 0), A.FieldDecl("arr", "short[4]", [3, -2, 7, 100]),
            A.FieldDecl("p0", "P", {"a": 4, "b": 2, "c": "0.5"}),
            A.FieldDecl("pa", "P[2]", [{"a": 1, "b": -3, "c": "1.5"}, {"a": -7, "b": 5, "c": "-2.0"}]),
            A.FieldDecl("s0", "short", 9))
    instances = (("u0", "Unit", {"id": 0, "ni": 2, "tr": "tr", "peer": "u1", "rs": "arr[1]", "rp": "p0"}),
                 ("u1", "Unit", {"id": 1, "nb": 3, "tr": "tr", "peer": "u2", "rs": "arr[1]", "rp": "pa[1]"}),
                 ("u2", "Unit", {"id": 2, "ni": -5, "tr": "tr", "peer": "u0", "rs": "s0", "rp": "u0.sp"}),
                 ("acc", "Acc", {"v": 5, "tr": "tr"}))
    world = World("units", [unit, acc], instances, [], {"IVal": ival}, data)
    world.refs = (A.FieldDecl("vals", "IVal[4]", ["u0", "acc", "u2", "u0"], "ref"),
                  A.FieldDecl("dv", "IVal[]", ["acc", "u1"], "ref"),
                  A.FieldDecl("nil", "IVal[]", [], "ref"))
    return world


UNITS = _units()


def _cells():
    """out parameters, an array of instances and handlers of the whole array (fragment 7). Every Changed of an
    element runs both handlers in their order; the index handler knows the element."""
    from . import cells as K
    b = Builder(-1)
    f, lit, bin_, conv = b.f, b.lit, b.bin, b.conv
    changed = lambda: b.emit("Changed", f("v"))     # noqa: E731
    cell = Component("Cell", (("v", "int", 0), ("w", "short", 0)), {"Changed": (("v", "int"),)}, [
        # out writes the caller's place directly, before the method continues
        Method("Set", (("x", "int", None), ("old", "out int", None)), "void",
               (b.assign(f("old"), f("v")), b.assign(f("v"), f("x")), changed())),
        Method("TryTake", (("k", "int", None), ("got", "out short", None)), "bool",
               (A.If(b.id(), A.Compare(b.id(), ">", f("v"), f("k")),
                     (b.assign(f("got"), conv("short", bin_("-", f("v"), f("k")))), b.assign(f("v"), f("k")),
                      b.ret(A.BoolLit(b.id(), True))), ()),
                b.assign(f("got"), f("w")), b.ret(A.BoolLit(b.id(), False)))),
        Method("Bump", (("d", "int", None),), "int",
               (b.assign(f("v"), bin_("+", f("v"), f("d"))), b.assign(f("w"), conv("short", bin_("-", f("w"), f("d")))),
                changed(), b.ret(f("v")))),
        Method("Shift", (("d", "int", None),), "void",
               (b.assign(f("v"), bin_("+", bin_("*", f("v"), lit(2)), f("d"))), changed())),
    ])
    log = lambda k: b.assign(f("trc"), bin_("%", bin_("+", bin_("*", f("trc"), lit(100)), k), lit(100000000)))  # noqa
    handlers = [
        Handler("cells", "Changed", (("x", "int"),),
                (log(bin_("+", lit(40), f("i"))),
                 b.assign(f("hsum"), bin_("+", bin_("+", bin_("*", f("hsum"), lit(3)), f("x")), f("i")))), index="i"),
        Handler("cells", "Changed", (("x", "int"),), (log(lit(49)),)),
    ]
    data = (A.FieldDecl("trc", "int", 0), A.FieldDecl("hsum", "int", 0),
            A.FieldDecl("cells", "Cell[4]", [{"v": 1, "w": 10}, {"v": 2}, {"v": 3}, {"v": 4, "w": -7}]))
    del K
    return World("cells", [cell], (), handlers, None, data)


CELLS = _cells()


def _lamps():
    """Configured instances (fragment 8): the shapes the optional passes of the compiler rewrite. A readonly
    configuration branch (O09 variants), small getters and a setter called by the same instance (O05), scalar `ref`
    ports read and written from the program (O08 direct access), a method with many bit accesses through a struct
    port (O08 cached bit base) and an `in bool` port bound to constants or to a field (O09 computed inputs). The
    port `lv` has only computed bindings, two of them the same expression (O07), and Mix reuses subexpressions of
    its locals (O11)."""
    b = Builder(-1)
    f, lit, bin_ = b.f, b.lit, b.bin
    mem = b.member
    log = lambda k: b.do(None, "Log", lit(k))   # noqa: E731
    cmp = lambda op, x, y: A.Compare(b.id(), op, x, y)  # noqa: E731
    lamp = Component("Lamp", (
        ("id", "byte", 0), ("auto", "readonly bool", 0), ("mode", "readonly int", 0),
        ("n", "int", 0), ("acc", "int", 0), ("on", "bool", 0), ("tr", "int", 0),
        ("src", "ref int", None), ("q", "ref Q", None), ("en", "in bool", None), ("lv", "in bool", None)), {}, [
        Method("Log", (("k", "int", None),), "void",
               (b.assign(f("tr"), bin_("%", bin_("+", bin_("*", f("tr"), lit(100)), f("k")), lit(100000000))),)),
        # a single return with the parameter used once, and a parameterless getter
        Method("Scale", (("x", "int", None),), "int", (b.ret(bin_("+", bin_("*", f("n"), lit(3)), f("x"))),)),
        Method("Peek", (), "int", (b.ret(bin_("-", f("acc"), f("n"))),)),
        # a parameterless helper with one call site, and a setter of own members
        Method("Bump", (), "void", (b.assign(f("acc"), bin_("+", f("acc"), lit(2))),
                                    b.assign(f("on"), A.Not(b.id(), f("on"))))),
        Method("Set", (("a", "int", None), ("c", "int", None)), "void",
               (b.assign(f("n"), f("a")), b.assign(f("acc"), f("c")))),
        # the first statement is a condition over the readonly configuration
        Method("Run", (), "void",
               (A.If(b.id(), f("auto"), (b.do(None, "Bump"), log(11)),
                     (b.assign(f("n"), bin_("+", f("n"), f("src"))), log(12))),)),
        Method("Tune", (), "void",
               (A.If(b.id(), cmp("==", f("mode"), lit(2)), (b.assign(f("acc"), bin_("*", f("acc"), lit(2))),), ()),
                b.do(None, "Set", bin_("+", f("src"), f("id")), bin_("-", f("acc"), lit(1))))),
        # bit accesses through the struct port
        Method("Mark", (), "void",
               (b.assign(mem(f("q"), "a"), A.Not(b.id(), mem(f("q"), "a"))),
                b.assign(mem(f("q"), "b"), cmp("!=", mem(f("q"), "a"), mem(f("q"), "c"))),
                b.assign(mem(f("q"), "c"), A.Logic(b.id(), "&", mem(f("q"), "b"), mem(f("q"), "a"))),
                b.assign(mem(f("q"), "n"), bin_("+", mem(f("q"), "n"),
                                                T.Ternary(b.id(), mem(f("q"), "c"), f("id"), lit(2)))))),
        # an input port with only computed bindings
        Method("Pulse", (), "void",
               (A.If(b.id(), f("lv"), (b.assign(f("n"), bin_("+", f("n"), lit(1))),),
                     (b.assign(f("acc"), bin_("-", f("acc"), lit(1))),)),)),
        # repeated pure subexpressions of scalar locals: within one statement and across statements
        Method("Mix", (("x", "int", None), ("y", "int", None)), "int",
               (C.Local(b.id(), "a", "int", f("x")), C.Local(b.id(), "c", "int", f("y")),
                C.Local(b.id(), "s", "int", bin_("*", bin_("+", f("a"), f("c")), bin_("+", f("a"), f("c")))),
                C.Local(b.id(), "d", "int", bin_("-", bin_("+", f("a"), f("c")), bin_("^", f("a"), f("c")))),
                C.Local(b.id(), "g", "bool", A.Not(b.id(), f("on"))),
                C.Local(b.id(), "h", "bool", A.Logic(b.id(), "&", f("g"), A.Not(b.id(), f("on")))),
                b.assign(f("n"), bin_("+", f("s"), f("d"))),
                b.assign(f("acc"), bin_("+", f("acc"), bin_("|", bin_("&", f("a"), f("c")), bin_("&", f("a"), f("c"))))),
                b.assign(f("on"), f("h")),
                b.ret(bin_("-", f("s"), f("d"))))),
        # an eager condition over the input port
        Method("Gate", (), "void",
               (b.assign(f("on"), A.Logic(b.id(), "&", f("on"), f("en"))),
                b.assign(f("acc"), bin_("+", f("acc"), T.Ternary(b.id(), f("en"), f("n"), lit(1)))))),
        # return out of a loop and of a switch inside it, nobreak into default, a parameter written in the loop
        Method("Seek", (("x", "int", None),), "int",
               (F.For(b.id(), (C.Local(b.id(), "i", "int", lit(0)),), cmp("<", f("i"), lit(3)),
                      (T.IncDec(b.id(), "++", False, f("i")),),
                      (F.Switch(b.id(), bin_("&", bin_("+", f("x"), f("i")), lit(3)),
                                (F.Section(b.id(), (lit(0),), (b.ret(f("i")),)),
                                 F.Section(b.id(), (lit(1),),
                                           (b.compound(f("acc"), "+", f("i")), F.Break(b.id()))),
                                 F.Section(b.id(), (lit(2),),
                                           (A.If(b.id(), f("on"), (F.Continue(b.id()),), ()),
                                            b.compound(f("n"), "+", lit(1)), F.NoBreak(b.id()))),
                                 F.Section(b.id(), (F.Default(b.id()),),
                                           (b.compound(f("x"), "*", lit(3)), F.Break(b.id()))))),
                       A.If(b.id(), cmp(">", f("x"), lit(50)), (b.ret(bin_("-", f("x"), f("id"))),), ()))),
                b.ret(lit(-1)))),
        # a small body of one switch
        Method("Pick", (("x", "int", None),), "void",
               (F.Switch(b.id(), f("x"),
                         (F.Section(b.id(), (lit(0),), (b.assign(f("n"), f("acc")), F.Break(b.id()))),
                          F.Section(b.id(), (lit(1), lit(2)),
                                    (b.assign(f("on"), A.Not(b.id(), f("on"))), F.Break(b.id()))),
                          F.Section(b.id(), (F.Default(b.id()),),
                                    (b.compound(f("acc"), "+", f("x")), F.Break(b.id()))))),)),
        # break and continue in a while
        Method("Drain", (), "void",
               (C.Local(b.id(), "k", "int", lit(3)),
                F.While(b.id(), cmp(">", f("k"), lit(0)),
                        (T.IncDec(b.id(), "--", False, f("k")),
                         A.If(b.id(), cmp("==", f("n"), lit(0)), (F.Break(b.id()),), ()),
                         b.compound(f("n"), "/", lit(4)),
                         A.If(b.id(), f("on"), (F.Continue(b.id()),), ()),
                         T.IncDec(b.id(), "++", False, f("acc")))))),
    ])
    data = (A.FieldDecl("s0", "int", 5), A.FieldDecl("s1", "int", -3), A.FieldDecl("b0", "bool", 1),
            A.FieldDecl("b1", "bool", 0),
            A.FieldDecl("q0", "Q", {}), A.FieldDecl("q1", "Q", {"a": 1}),
            A.FieldDecl("qa", "Q[2]", [{}, {"n": 3, "c": 1}]))
    instances = (("l0", "Lamp", {"id": 0, "src": "s0", "q": "q0", "en": 0, "lv": ("|", "b0", "b1")}),
                 ("l1", "Lamp", {"id": 1, "auto": 1, "mode": 2, "src": "s1", "q": "q1", "en": "b0",
                                 "lv": ("&", "b0", "b1")}),
                 ("l2", "Lamp", {"id": 2, "src": "s0", "q": "qa[1]", "en": 0, "lv": ("|", "b0", "b1")}))
    return World("lamps", [lamp], instances, [], None, data)


LAMPS = _lamps()


def _timers():
    """Hidden state per instance (block 3): the same method run on several instances, also twice in a cycle and
    from the operand of a modifier, which does not reset it. The methods of Det do not depend on the time, so the
    steps call them; the timers t0 and t1 are driven only by the ticks. `dets` is a group for A18."""
    b = Builder(-1)
    f, lit, bin_ = b.f, b.lit, b.bin
    ms = lambda v: M.TimeLit(b.id(), "time", v, 0)      # noqa: E731
    sample = lambda kind, x: X.Sample(b.id(), kind, x)  # noqa: E731
    last = lambda: T.Index(b.id(), f("tr"), lit(0))     # noqa: E731
    trace = lambda e: (b.compound(f("tr"), "<<", lit(1)), b.assign(last(), e))      # noqa: E731
    det = Component("Det", (("id", "byte", 0), ("on", "bool", 0), ("n", "int", 0), ("tr", "dword", 0)), {}, [
        Method("Edge", (("x", "bool", None),), "bool", (b.ret(sample("rising", f("x"))),)),
        Method("Moved", (("x", "int", None),), "bool",
               (*trace(sample("changed", f("x"))), b.ret(last()))),
        Method("Old", (("x", "int", None),), "int",
               (X.Once(b.id(), (b.assign(f("n"), bin_("+", f("n"), lit(100))),)), b.ret(sample("prev", f("x"))))),
        Method("Feed", (("x", "bool", None),), "void",
               (b.assign(f("on"), f("x")),
                X.On(b.id(), sample("falling", f("x")), (b.assign(f("n"), bin_("+", f("n"), lit(1))),)))),
        Method("IsOn", (), "bool", (b.ret(f("on")),)),
    ])
    timer = Component("Timer", (
        ("id", "byte", 0), ("q", "bool", 0), ("act", "bool", 0), ("fin", "bool", 0), ("n", "int", 0), ("tr", "dword", 0),
        ("d", "time", 0), ("det", "ref Det", None)), {}, [
        Method("Run", (("x", "bool", None),), "void",
               (X.Signal(b.id(), "s", X.Control(b.id(), X.Pulse(b.id(), ms(20)), sample("rising", f("x")),
                                                b.member(f("det"), "on"), None)),
                b.assign(f("q"), f("s")), b.assign(f("act"), X.SignalProp(b.id(), "s", "Active")),
                b.assign(f("fin"), X.SignalProp(b.id(), "s", "Completed")),
                X.On(b.id(), sample("falling", f("s")), (b.assign(f("n"), bin_("+", f("n"), lit(1))),)),
                *trace(f("q")))),
        Method("Late", (("x", "bool", None),), "bool", (b.ret(X.After(b.id(), f("x"), ms(30))),)),
        Method("Held", (("x", "bool", None),), "time", (b.ret(X.Duration(b.id(), f("x"))),)),
        Method("Tail", (("x", "bool", None),), "bool", (b.ret(X.Hold(b.id(), f("x"), ms(25))),)),
        Method("Walk", (("x", "bool", None),), "void",
               (b.assign(f("d"), X.Duration(b.id(), f("x"))),
                A.If(b.id(), X.Then(b.id(), (X.Repeat(b.id(), X.Every(b.id(), ms(15)), lit(3)),
                                             X.Blink(b.id(), ms(20), ms(10)))),
                     (b.assign(f("n"), bin_("+", f("n"), lit(10))),), ()))),
    ])
    data = (A.FieldDecl("dets", "Det[3]", [{"id": 0}, {"id": 1, "on": 1}, {"id": 2}]),)
    instances = (("t0", "Timer", {"id": 0, "det": "dets[0]"}), ("t1", "Timer", {"id": 1, "det": "dets[1]"}))
    return World("timers", [det, timer], instances, [], None, data)


TIMERS = _timers()


def _banks():
    """Arrays of like instances (fragment 13). The initializer of every instance has values and references, the types
    declare defaults other than zero (Slot) or none at all (Cnt), so the initialization has all the parts the pass O15
    distinguishes. The generator replaces the sizes, the values and the bindings; those here serve the tests."""
    b = Builder(-1)
    f, lit, bin_, conv, mem = b.f, b.lit, b.bin, b.conv, b.member
    slot = Component("Slot", (
        ("id", "byte", 0), ("n", "int", 7), ("lo", "short", -5), ("u", "uint", 3000000000), ("on", "bool", 1),
        ("f", "float", "1.5"), ("m", "EByte", 3), ("w", "word", 0x1234), ("sp", "P", {}),
        ("gain", "readonly int", 3), ("src", "ref int", None), ("lim", "ref short", None)), {}, [
        Method("Step", (("d", "int", None),), "void",
               (b.assign(f("n"), bin_("+", f("n"), bin_("*", f("d"), f("gain")))),
                b.assign(f("src"), bin_("-", bin_("+", f("src"), f("n")), f("id"))))),
        Method("Take", (("x", "int", None),), "int",
               (b.assign(f("lim"), conv("short", bin_("+", f("lim"), f("x")))), b.ret(bin_("+", f("src"), f("lim"))))),
        Method("Flip", (), "void",
               (b.assign(f("on"), A.Not(b.id(), f("on"))), b.assign(f("lo"), conv("short", bin_("-", f("lo"), f("id")))),
                b.assign(mem(f("sp"), "a"), bin_("+", mem(f("sp"), "a"), f("gain"))))),
        Method("Low", (), "int", (b.ret(bin_("+", f("n"), f("lo"))),)),
    ])
    cnt = Component("Cnt", (("n", "int", 0), ("v", "short", 0), ("k", "sbyte", 0), ("nm", "string[6]", ""),
                             ("p", "ref int", None)), {}, [
        Method("Add", (("x", "int", None),), "void",
               (b.assign(f("n"), bin_("+", f("n"), f("x"))), b.assign(f("p"), bin_("+", f("p"), f("v"))))),
        Method("Get", (), "int", (b.ret(bin_("+", bin_("*", f("n"), lit(2)), f("k"))),)),
    ])
    data = (A.FieldDecl("wk", "int[8]", [100 * k for k in range(8)]), A.FieldDecl("sh", "short[4]", [1, 2, 3, 4]),
            A.FieldDecl("slots", "Slot[6]", [{"id": k, "n": 40, "src": f"wk[{k}]", "lim": f"sh[{k % 4}]"} for k in range(5)]
                        + [{"gain": -2, "sp": {"b": 9}, "src": "cnts[1].n", "lim": "sh[0]"}]),
            A.FieldDecl("cnts", "Cnt[2]", [{"v": 5, "nm": "ab", "p": "wk[0]"}, {"p": "slots[0].n"}]))
    return World("banks", [slot, cnt], (), [], None, data)


BANKS = _banks()
