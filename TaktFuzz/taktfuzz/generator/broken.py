"""One broken declaration of a generated world (mode Invalid, block 4): a missing or wrong binding, a member of an
interface that is not implemented, a wrong [Aggregate], a handler of another signature, an expression of a body."""
from dataclasses import replace

from ..ast import calls as C
from ..ast import decls as D
from ..ast import scalars as A
from ..ast.rewrite import substitute
from ..ast.types import ArrT, CompT, is_scalar, parse
from ..ast.worlds import bound, by_place, unref

TYPES = ["int", "short", "bool", "float", "byte", "uint", "string[8]", "string[4]", "P"]


def other(r, t):
    return r.choice([x for x in TYPES if x != t])


def break_world(case, u):
    """(case with one change in the world, id of a changed node or None), or None. `u` makes the unfiltered nodes."""
    r = u.r
    kind = r.choice([instance, instance, instance, reference, implementation, implementation, interface, handler, handler,
                     signature, prop, body, body, body, global_])
    return kind(case, u, r)


def with_field(case, f, **kw):
    return replace(case, fields=tuple(replace(f, **kw) if x is f else x for x in case.fields))


def with_node(case, n, new):
    return replace(case, world=substitute(case.world, n, new))


def comps(case, t):
    t = parse(t)
    t = t.elem if isinstance(t, ArrT) else t
    return next((c for c in case.world.components if isinstance(t, CompT) and c.name == t.name), None)


def instance(case, u, r):
    """The initializer of an instance (R-BIND-01, R-BIND-02)."""
    fields = [f for f in case.fields if not f.mode and comps(case, f.type)]
    f = r.choice(fields)
    comp = comps(case, f.type)
    many = isinstance(f.init, tuple)
    i = r.randrange(len(f.init)) if many else 0
    init = dict(f.init[i] if many else f.init or {})
    ports = [(m, ft) for m, ft, _ in comp.members if bound(ft)]
    k = r.random()
    if ports and k < 0.7:
        m, ft = r.choice(ports)
        t = parse(unref(ft))
        names = [x.name for x in case.fields if is_scalar(parse(x.type))] + [x.name for x in fields]
        fixed = [f"{x.name}.{y}" for x in fields if isinstance(parse(x.type), CompT)
                 for y, yt, _ in comps(case, x.type).members if yt.startswith("readonly ")]
        if k < 0.15:
            del init[m]
        elif isinstance(t, ArrT):
            init[m] = init[m] + (r.choice(names),) if r.random() < 0.7 else init[m] + init[m][:1]
        elif k < 0.3 and is_scalar(t):
            init[m] = u.expr(1)
        elif k < 0.4 and fixed:
            init[m] = r.choice(fixed)
        else:
            init[m] = r.choice(names)
    elif k < 0.8:
        init["zz"] = 1
    else:
        kids = [m for m, ft, _ in comp.members if not bound(ft) and isinstance(parse(unref(ft)), CompT)]
        plain = [m for m, ft, _ in comp.members if not bound(ft) and unref(ft) in ("int", "bool")]
        if kids and r.random() < 0.5:
            init[kids[0]] = {}
        elif plain:
            init[r.choice(plain)] = A.Field(u.id(), "v0")
    return with_field(case, f, init=f.init[:i] + (init,) + f.init[i + 1:] if many else init), None


def reference(case, u, r):
    """A reference of the program (R-ROOT-01, R-GROUP-01)."""
    refs = [f for f in case.fields if f.mode]
    if not refs:
        return None
    f = r.choice(refs)
    names = [x.name for x in case.fields if x.mode or comps(case, x.type) or x.type in ("int", "P")]
    k = r.random()
    if isinstance(f.init, tuple):
        if k < 0.7:
            return with_field(case, f, init=f.init + (r.choice(names),), type=f.type.split("[")[0] + "[]"), None
        return with_field(case, f, init=()), None
    if k < 0.2:
        x = r.choice([x for x in case.fields if comps(case, x.type) and not isinstance(x.init, tuple)] or [None])
        return x and (with_field(case, f, type=x.type, init=x.name), None)
    return with_field(case, f, init=r.choice(names)), None


def implementation(case, u, r):
    """A method or an event of an interface in its implementer (R-IMPL-01)."""
    options = [c for c in case.world.components if c.implements]
    if not options:
        return None
    c = r.choice(options)
    iface = next(i for i in case.world.interfaces if i.name == c.implements[0])
    names = {x.name for x in iface.methods + iface.events}
    m = r.choice([x for x in c.methods + c.events if x.name in names])
    if r.random() < 0.4:
        return with_node(case, m, ()), None
    ps = list(m.params)
    if not ps or r.random() < 0.3:
        return with_node(case, m, replace(m, params=(("zz", "int") + ((None,) if isinstance(m, D.MethodDecl) else ()),) + m.params)), None
    i = r.randrange(len(ps))
    t = ps[i][1]
    ps[i] = (ps[i][0], ("out " if t.startswith("ref ") else "ref ") + unref(t) if by_place(t) and r.random() < 0.5 else other(r, t)) + \
        tuple(None for _ in ps[i][2:])
    return with_node(case, m, replace(m, params=tuple(ps))), None


def interface(case, u, r):
    """[Aggregate] of a method (R-AGGR-01, R-GROUP-01)."""
    if not case.world.interfaces:
        return None
    m = r.choice(case.world.interfaces[0].methods)
    return with_node(case, m, replace(m, agg=r.choice([x for x in ("", "any", "all", "min", "max", "sum", "count", "avg") if x != m.agg]))), None


def handler(case, u, r):
    """A handler (R-HAND-01, R-HAND-02)."""
    if not case.world.handlers:
        return None
    h = r.choice(case.world.handlers)
    k = r.random()
    if k < 0.3 and h.params:
        i = r.randrange(len(h.params))
        n, t = h.params[i]
        return with_node(case, h, replace(h, params=h.params[:i] + ((n, other(r, t)),) + h.params[i + 1:])), None
    if k < 0.45:
        return with_node(case, h, replace(h, params=h.params + (("zz", "int"),))), None
    if k < 0.6:
        return with_node(case, h, replace(h, event="Zz")), None
    names = [f.name for f in case.fields if f.mode or comps(case, f.type) or f.type == "int"]
    return with_node(case, h, replace(h, source=r.choice(names))), None


def signature(case, u, r):
    """A required parameter after a defaulted one."""
    ms = [m for c in case.world.components if not c.implements for m in c.methods] + list(case.world.functions)
    ms = [m for m in ms if m.params and m.params[-1][2] is not None]
    if not ms:
        return None
    m = r.choice(ms)
    return with_node(case, m, replace(m, params=m.params + (("zz", "int", None),))), None


def prop(case, u, r):
    """A property without its setter: every write of it is an error."""
    ps = [p for c in case.world.components for p in c.props if p.setter is not None] + \
        [p for p in case.world.props if p.setter is not None]
    if not ps:
        return None
    p = r.choice(ps)
    return with_node(case, p, replace(p, setter=None)), None


def global_(case, u, r):
    gs = [f for f in case.fields if f.scope]
    cs = [c for c in case.world.components if not any(bound(ft) for _, ft, _ in c.members)]
    if not gs or not cs:
        return None
    return with_field(case, r.choice(gs), type=r.choice(cs).name, init={}), None


def body(case, u, r):
    """An expression or a statement of a body."""
    nodes = [n for b in case.world_obj().bodies() for n in A.walk(b)]
    nodes = [n for n in nodes if isinstance(n, (A.Assign, A.Compound, A.Binary, A.Compare, A.Logic, C.Call, C.Emit, C.Return))]
    if not nodes:
        return None
    n = r.choice(nodes)
    if isinstance(n, (A.Assign, A.Compound)):
        new = replace(n, target=u.place()) if r.random() < 0.3 else replace(n, value=u.leaf())
    elif isinstance(n, (A.Binary, A.Compare, A.Logic)):
        new = replace(n, right=u.leaf())
    elif isinstance(n, C.Return):
        new = replace(n, value=None if n.value is not None else u.leaf())
    else:
        new = call_args(n, u, r)
    return with_node(case, n, new), new.nid


def call_args(n, u, r):
    """A wrong list of arguments of a call or an emit (R-CALL-02, R-NAMED-01)."""
    k = r.random()
    if n.args and k < 0.3:
        i = r.randrange(len(n.args))
        return replace(n, args=n.args[:i] + n.args[i + 1:])
    if k < 0.45:
        return replace(n, args=n.args + (D.NamedArg(u.id(), "zz", A.Lit(u.id(), 1)),))
    if n.args and k < 0.65:
        i = r.randrange(len(n.args))
        a = n.args[i]
        return replace(n, args=n.args + (a,)) if isinstance(a, D.NamedArg) else \
            replace(n, args=n.args[:i] + (u.leaf(),) + n.args[i + 1:])
    if k < 0.8:
        return replace(n, args=n.args + (A.Lit(u.id(), 1),))
    if isinstance(n, C.Emit):
        return replace(n, event="Zz")
    return replace(n, method="Zz")


__all__ = ["break_world", "call_args"]
