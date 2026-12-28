"""Printer of fragment 14: the declarations of a generated world, its instances and handlers."""
import re

from ..ast import calls as C
from ..ast import decls as D
from ..ast import scalars as A
from ..ast.types import ArrT, CompT, IfaceT, parse
from ..ast.worlds import READONLY, bound, unref
from .calls import params_text
from .scalars import EXPR, Printer, field_decl, init_text


def named(p, n):
    return f"{n.name}: {p.expr(n.value)}"


def array_literal(p, n):
    return f"[{', '.join(p.expr(x) for x in n.items)}]"


# --- the declarations outside the program

def type_lines(world):
    d = world.decl
    p = Printer()
    lines = []
    for i in d.interfaces:
        lines += [f"interface {i.name}", "{"]
        for m in i.methods:
            attribute = f"[Aggregate({m.agg})] " if m.agg else ""
            lines.append(f"    {attribute}{m.ret} {m.name}({params_text(m.params)});")
        lines += [f"    {event_text(e)}" for e in i.events] + ["}", ""]
    for m in d.functions:
        lines += method_lines(p, m, "") + [""]
    for c in d.components:
        lines += [f"type {c.name}" + (f" : {', '.join(c.implements)}" if c.implements else ""), "{"]
        for name, t, default in c.members:
            lines.append(f"    {member_text(world, p, name, t, default)};")
        lines += [f"    {event_text(e)}" for e in c.events]
        for x in c.props:
            lines += prop_lines(p, x, "    ")
        for m in c.methods:
            lines += method_lines(p, m, "    ")
        lines += ["}", ""]
    return lines[:-1] if lines and not lines[-1] else lines


def global_lines(case):
    return [f"global {field_decl(f)}" for f in case.fields if f.scope]


def event_text(e):
    params = ", ".join(f"{t} {name}" for name, t in e.params)
    if e.ret != "void":
        return f"event {e.ret} {e.name}{f'({params})' if params else ''};"
    if params:
        return f"event {e.name}({params});"
    return ("event {};", "event void {};", "event {}();")[e.style].format(e.name)


def member_text(world, p, name, t, default):
    target = parse(unref(t))
    if isinstance(target, CompT) and not bound(t):
        return f"{t} {name} = {instance_text(world, p, target.name, default)}"
    if isinstance(target, ArrT) and isinstance(target.elem, CompT) and not bound(t):
        items = ", ".join(instance_text(world, p, target.elem.name, x) for x in default)
        return f"{t} {name} = [{items}]"
    if bound(t) or not default and not t.startswith(READONLY):
        return f"{t} {name}"
    return f"{t} {name} = {init_text(unref(t), default)}"


def method_lines(p, m, indent, name=None):
    return [f"{indent}{m.ret} {name or m.name}({params_text(m.params)})", f"{indent}{{"] + \
        p.block(m.body, indent + "    ") + [f"{indent}}}"]


def prop_lines(p, x, indent, name=None):
    """The short forms where the bodies have one statement and the declaration asks for them."""
    head = f"{indent}{x.type} {name or x.name}"
    arrow = x.short and len(x.getter) == 1 and isinstance(x.getter[0], C.Return)
    if arrow and x.setter is None:
        return [f"{head} => {p.whole(x.getter[0].value)};"]
    out = [head, f"{indent}{{"]
    inner = indent + "    "
    out += [f"{inner}get => {p.whole(x.getter[0].value)};"] if arrow else accessor(p, "get", x.getter, inner)
    if x.setter is not None:
        if x.short and len(x.setter) == 1 and isinstance(x.setter[0], (A.Assign, C.CallStmt)):
            out.append(f"{inner}set => {p.stmt(x.setter[0], '')[0]}")
        else:
            out += accessor(p, "set", x.setter, inner)
    return out + [f"{indent}}}"]


def accessor(p, name, body, indent):
    return [f"{indent}{name}", f"{indent}{{"] + p.block(body, indent + "    ") + [f"{indent}}}"]


# --- the members of the program

def place_text(p, text):
    root = re.match(r"\w+", text).group()
    return p.name(root) + text[len(root):]


def binding_text(p, target, x):
    if isinstance(x, A.Node):
        return p.whole(x)
    if isinstance(target, ArrT) and isinstance(target.elem, (CompT, IfaceT)):
        return "[" + ", ".join(f"&{place_text(p, y)}" for y in x) + "]"
    text = place_text(p, x)
    return text if len(x) % 2 and isinstance(target, CompT) else f"&{text}"         # & is optional (6.3)


def instance_text(world, p, name, init):
    members = {m: ft for m, ft, _ in world.components[name].members}
    parts = [f"{m} = " + (init_text(unref(members[m]), x) if m in members and not bound(members[m]) and
                          not isinstance(x, A.Node) else
                          binding_text(p, parse(unref(members.get(m, "int"))), x) if not isinstance(x, (int, dict))
                          else str(x) if isinstance(x, int) else "{ }") for m, x in (init or {}).items()]
    return f"{{ {', '.join(parts)} }}" if parts else "{ }"


def case_members(world, case, prefix):
    p = Printer(world.program_names(case), prefix)
    lines = []
    for f in case.fields:
        t = parse(f.type)
        name = prefix + f.name
        if f.scope:
            continue
        if f.mode == "ref" and isinstance(t, ArrT):
            lines.append(f"ref {f.type} {name} = {binding_text(p, t, f.init)};")
        elif f.mode == "ref":
            lines.append(f"ref {f.type} {name} = &{place_text(p, f.init)};")
        elif isinstance(t, CompT):
            lines.append(f"{f.type} {name} = {instance_text(world, p, t.name, f.init)};")
        elif isinstance(t, ArrT) and isinstance(t.elem, CompT):
            items = ", ".join(instance_text(world, p, t.elem.name, x) for x in f.init)
            lines.append(f"{f.type} {name} = [{items}];")
        else:
            lines.append(field_decl(f, name))
    for x in world.decl.props:
        lines += prop_lines(p, x, "", prefix + x.name)
    for m in world.decl.methods:
        lines += method_lines(p, m, "", prefix + m.name)
    for h in world.handlers:
        params = ", ".join(f"{t} {name}" for name, t in h.params)
        index = f"[int {h.index}]" if h.index is not None else ""
        head = f"on {place_text(p, h.source)}{index}.{h.event}" + (f"({params})" if params else "")
        lines += [head, "{"] + p.block(h.body, "    ") + ["}"]
    return lines


EXPR.update({D.NamedArg: named, D.ArrayLit: array_literal})
