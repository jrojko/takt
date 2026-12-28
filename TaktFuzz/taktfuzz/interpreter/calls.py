"""Interpreter of fragment 5: method calls on instances of the world, return, and synchronous events (emit).

A call prepares its arguments (values left to right, the places of `ref` arguments) and then invokes the method on
the instance; bulk calls and aggregates of fragment 6 prepare the arguments once and invoke the method on every
element.
"""
from ..ast import calls as A
from ..ast import cells as K
from ..ast import decls as D
from ..ast.scalars import written_fields
from ..ast.worlds import by_place, unref
from ..ast.types import ArrT, IfaceT, is_real, parse
from ..coverage.patterns import has_effects
from . import values as V
from .scalars import EMPTY, EVAL, EXEC, TD, Discard, Frame, Loc, initial


class Returning(Exception):
    """return: carries the result slot (value, taint) to the call."""
    def __init__(self, slot, stmt=None):
        super().__init__()
        self.slot, self.stmt = slot, stmt


def bind(it, node, holder, name, t, arg, slot=None):
    """Store the value of an argument expression (or its value already evaluated) into a new parameter slot, as by
    an assignment."""
    v, taint = it.eval(arg) if slot is None else slot
    if v is not TD and is_real(t):
        v = it.coerce(arg, v, t)
    holder[name] = V.default(t, it.world)
    if isinstance(node, (A.Local, A.Return)):
        it.unmarked_cut(node, arg, v, t)
    it.store(node, Loc(holder, name), t, v, taint)


def by_name(args, params):
    """[(position of the parameter, argument expression)] in the order of writing."""
    names = [p[0] for p in params]
    return [(names.index(a.name), a.value) if isinstance(a, D.NamedArg) else (k, a) for k, a in enumerate(args)]


def prepare(it, m, args):
    """The arguments of a call with the signature m, evaluated once in the order of writing, by parameters:
    ("ref", Loc) | ("value", arg, slot) | ("default", constant)."""
    out = [("default", d) for _, _, d in m.params]
    if any(has_effects(a) for a in args[1:]):
        it.feat(args[0], "Risk:later-arg-effects")
    if any(isinstance(a, D.NamedArg) for a in args):
        n = next(a for a in args if isinstance(a, D.NamedArg))
        it.step(n, "S-NAMED-01")
        it.feat(n.value, "Arg:named")
        order = [k for k, _ in by_name(args, m.params)]
        if order != sorted(order):
            it.feat(n.value, "Arg:named:reordered")
        if order and len(order) <= max(order):
            it.feat(n.value, "Arg:named:skipped")
    for k, arg in by_name(args, m.params):
        ptext = m.params[k][1]
        if isinstance(arg, K.OutArg) and arg.place is None:
            t = parse(unref(ptext))                                 # out T x: a new local of the enclosing block
            holder = {arg.name: V.default(t, it.world)}
            if arg.name == D.DISCARD:
                it.step(arg, "S-OUT-03")
                out[k] = ("ref", Loc(holder, arg.name), "discard")
                continue
            it.declare(arg.name, Loc(holder, arg.name))
            it.step(arg, "S-OUT-02")
            out[k] = ("ref", Loc(holder, arg.name), "declaration")
        elif by_place(ptext):
            loc, _ = it.locate(arg.place)                           # the parameter is the caller's place
            out[k] = ("ref", loc)
        else:
            v, taint = it.eval(arg)                                 # a struct is copied now: a later argument may
            out[k] = ("value", arg, (V.copy(v), taint))             # change the original
    return out


def cut_short(it, obj, body, slot):
    """A return leaves the method early: the members and fields the body could still write depend on it (ch. 8.1)."""
    taint = slot[1] | it.pc[-1]
    for name in written_fields(body):
        if obj is not None and name in obj.slots:
            V.retaint_place(obj.member(name), taint)
        elif name in it.state:
            V.retaint_place(Loc(it.state, name), taint)


def invoke(it, n, obj, m, prepared):
    """Runs m on the instance obj; the result slot (value, taint)."""
    holder, scope = {}, {}
    for (name, ptext, _), given in zip(m.params, prepared):
        if given[0] == "ref":
            it.step(n, "S-OUT-01" if ptext.startswith("out ") else "S-REF-02")
            it.feat(n, f"Call:{m.label}:{ptext.split()[0]}")
            scope[name] = given[1]
            if len(given) > 2:
                it.feat(n, f"Call:out-{given[2]}")
            continue
        t = parse(ptext)
        if given[0] == "value":
            bind(it, n, holder, name, t, given[1], given[2])
        else:
            it.step(n, "S-CALL-02")
            it.feat(n, f"Call:{m.label}:default")
            holder[name] = initial(t, given[1])
        scope[name] = Loc(holder, name)
    frame = Frame(this=obj)
    frame.scopes = [scope]
    frame.ret = m.ret
    it.frames.append(frame)
    it.pc.append(it.pc[-1] | {n.nid})                               # what the body stores, it stores because of the call
    result = (None, EMPTY)
    try:
        it.block(m.body)
    except Returning as r:
        result = r.slot
        if r.stmt is not m.body[-1]:
            cut_short(it, obj, m.body, result)
    finally:
        it.pc.pop()
        it.frames.pop()
    it.feat(n, f"Call:{m.label}")
    return result


def dispatch(it, n, obj, name, prepared):
    """The method `name` of an instance, or of every element of an array bound as one component."""
    if not isinstance(obj, V.Group):
        return invoke(it, n, obj, it.world.method(obj.type, name), prepared)    # the instance decides (10)
    m = it.world.method(obj.type, name)
    items = list(obj.arr.items)
    it.feat(n, f"Group:{m.agg or 'void'}:{'items' if items else 'empty'}")
    if any(isinstance(x, V.Group) for x in items):
        it.feat(n, "Group:nested")
    if m.ret == "void":
        it.step(n, "S-GROUP-01")
        for x in items:
            dispatch(it, n, x, name, prepared)
        return None, EMPTY
    it.step(n, "S-GROUP-02")
    taint, values = frozenset({n.nid}), []
    for x in items:
        v, tv = it.under(n, dispatch, it, n, x, name, prepared)
        taint |= tv
        if v is TD:
            raise Discard("target-defined value in a group")
        if m.agg in ("any", "all") and bool(v) == (m.agg == "any"):
            it.feat(n, f"Group:{m.agg}:decided")
            return int(m.agg == "any"), taint
        values.append(v)
    if m.agg in ("any", "all"):
        return int(m.agg == "all"), taint
    from .refs import folded
    return folded(m.agg, values, parse(m.ret)), taint


def call(it, n):
    it.step(n, "S-CALL-01")
    if n.recv is None:
        obj, at = it.frame.this, EMPTY
        m = it.world.own_method(None if obj is None else obj.type, n.method)
        if n.method in it.world.functions or obj is None:
            it.step(n, "S-FUNC-01")
            it.feat(n, "Call:function" if n.method in it.world.functions else "Call:program")
            obj = None
        v, taint = invoke(it, n, obj, m, prepare(it, m, n.args))
        return v, taint | {n.nid}
    loc, at = it.locate(n.recv)
    obj = loc.get()
    static = it.type_of(n.recv)
    m = it.world.method(static, n.method)
    if isinstance(static, IfaceT):
        it.step(n, "S-IFACE-01")
        it.feat(n, f"Iface:{'gen' if it.world.decl else obj.type}.{m.label}")
        if len(n.args) < len(m.params):
            it.step(n, "S-DEF-01")
            it.feat(n, "Iface:default")
    v, taint = dispatch(it, n, obj, n.method, prepare(it, m, n.args))
    return v, taint | at | {n.nid}


def call_stmt(it, s):
    call(it, s.call)


def ret(it, s):
    it.step(s, "S-RET-01")
    it.feat(s, f"Return:{'void' if s.value is None else 'value'}")
    if it.frame.loops:
        it.feat(s, "Return:loop")
    if s.value is None:
        raise Returning((None, frozenset({s.nid})), s)
    t = parse(it.frame.ret)
    holder = {}
    bind(it, s, holder, "r", t, s.value)
    raise Returning(holder["r"], s)


def local(it, s):
    it.step(s, "S-LOCAL-01")
    holder = {}
    t = parse(s.type)
    if s.value is None or isinstance(s.value, D.ArrayLit):
        it.step(s, "S-LOCAL-02")
        holder[s.name] = V.default(t, it.world)
        it.feat(s, "Local:default" if s.value is None else "Local:constants")
        for k, x in enumerate(s.value.items if s.value is not None else ()):
            v, taint = it.eval(x)
            it.store(s, Loc(holder[s.name].items, k), t.elem, it.coerce(x, v, t.elem) if is_real(t.elem) else v, taint)
        V.retaint_place(Loc(holder, s.name), it.pc[-1] | {s.nid})
    else:
        bind(it, s, holder, s.name, t, s.value)
    it.declare(s.name, Loc(holder, s.name))
    if s.var:
        it.feat(s, f"Local:var:{s.type}")
    it.feat(s, f"Local:{'array' if isinstance(t, ArrT) else s.type}")


# --- properties and computed ports

class PropLoc:
    """A property as a place: get runs the getter, set the setter."""
    __slots__ = ("it", "node", "obj", "prop")

    def __init__(self, it, node, obj, prop):
        self.it, self.node, self.obj, self.prop = it, node, obj, prop

    def get(self):
        self.it.step(self.node, "S-PROP-01")
        self.it.feat(self.node, f"Prop:get:{'program' if self.obj is None else 'type'}")
        return invoke(self.it, self.node, self.obj, self.prop.get, [])

    def set(self, slot):
        it, node = self.it, self.node
        it.step(node, "S-PROP-02")
        it.feat(node, f"Prop:set:{'program' if self.obj is None else 'type'}")
        it.under(node, invoke, it, node, self.obj, self.prop.set, [("value", node, slot)])

    def same(self, other):
        return False


def read_port(it, node, t, this):
    """An in port bound to an expression of the scope `this` (None: the program)."""
    it.step(node, "S-PORT-01")
    it.frames.append(Frame(this=this))
    try:
        v, taint = it.eval(node)
        if v is not TD and is_real(t):
            v = it.coerce(node, v, t)
    finally:
        it.frames.pop()
    it.feat(node, "Port:expression")
    return v, taint


def emit(it, s):
    run_event(it, s)


def through_interface(it, source):
    """Whether the path of a handler leads through a reference to an interface (E06)."""
    import re
    root, *rest = re.sub(r"\[\d+\]", "", source).split(".")
    t = next(parse(f.type) for f in it.case.fields if f.name == root)
    for m in rest + [None]:
        t = t.elem if isinstance(t, ArrT) else t
        if isinstance(t, IfaceT):
            return True
        t = m and parse(unref(it.world.member_text(t, m)))
    return False


def run_event(it, s):
    """The handlers of an event; (0 or 1, taint) of an event bool."""
    it.step(s, "S-EMIT-01")
    obj = it.frame.this
    params = it.world.event(obj.type, s.event)
    ret = it.world.event_ret(obj.type, s.event)
    label = "gen" if it.world.decl else s.event
    holder = {}
    for k, arg in by_name(s.args, params):                      # once, in order, also without handlers
        name, ptext = params[k]
        bind(it, arg, holder, name, parse(ptext), arg)
        if isinstance(s.args[-1], D.NamedArg):
            it.feat(s, "Emit:named")
    own = [(h, index) for h, targets in it.handlers if h.event == s.event for o, index in targets if o is obj]
    it.feat(s, f"Emit:{label}:{len(own)}")
    if len({h.source for h, _ in own}) > 1:
        it.step(s, "S-ON-02")
        it.feat(s, "On:paths")
    taint = frozenset({s.nid})
    for h, index in own:                                        # in the order of their declarations
        # by position; every handler gets the same captured values, also when one before it changed its parameter
        scope = {hp: V.copy(holder[ep]) for (hp, _), (ep, _) in zip(h.params, params)}
        if index is not None:
            it.feat(s, "On:array")
        if h.index is not None:
            it.step(s, "S-ON-01")
            it.feat(s, "On:index")
            scope[h.index] = (index, EMPTY)
        if "." in h.source or "[" in h.source:
            it.feat(s, "On:path")
        if through_interface(it, h.source):
            it.feat(s, "On:interface")
        frame = Frame(this=None)
        frame.scopes = [{name: Loc(scope, name) for name in scope}]
        frame.ret = ret
        it.frames.append(frame)
        it.pc.append(it.pc[-1] | taint)
        slot = (0, EMPTY)
        try:
            it.block(h.body)
        except Returning as r:
            slot = r.slot
        finally:
            it.pc.pop()
            it.frames.pop()
        if ret == "bool":
            it.step(s, "S-EMIT-02")
            if slot[0] is TD:
                raise Discard("target-defined result of a handler")
            taint |= slot[1]
            if slot[0]:
                it.feat(s, "Emit:bool:true" + (":skips" if h is not own[-1][0] else ""))
                return 1, taint
    if ret == "bool":
        it.feat(s, "Emit:bool:false")
    return 0, taint


def emit_value(it, n):
    it.feat(n, "Emit:value")
    return run_event(it, n)


EVAL[A.Call] = call
EVAL[A.Emit] = emit_value
EXEC[A.CallStmt] = call_stmt
EXEC[A.Return] = ret
EXEC[A.Emit] = emit
EXEC[A.Local] = local
