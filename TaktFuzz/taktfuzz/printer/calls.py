"""Printer of fragment 5: calls, return, emit, the component types of a world and the members of a world case."""
from ..ast import calls as A
from ..ast.types import ArrT, CompT, IfaceT, parse
from ..ast.worlds import IN, READONLY, bound, unref
from .scalars import EXPR, STMT, Printer, field_decl, init_text


def call(p, n):
    args = ", ".join(p.expr(a) for a in n.args)
    return f"{p.name(n.method)}({args})" if n.recv is None else f"{p.expr(n.recv)}.{n.method}({args})"


def call_stmt(p, s, indent):
    return [f"{indent}{call(p, s.call)};"]


def ret(p, s, indent):
    return [f"{indent}return;" if s.value is None else f"{indent}return {p.expr(s.value)};"]


def emit_value(p, n):
    return f"emit {n.event}({', '.join(p.expr(a) for a in n.args)})"


def emit(p, s, indent):
    return [f"{indent}{emit_value(p, s)};"]


def params_text(params):
    return ", ".join(f"{t} {name}" + ("" if d is None else f" = {init_text(t, d)}") for name, t, d in params)


def member_text(name, t, default):
    """A member of a component type; a readonly member declares its default (the proof of O09 uses it), another one only a
    default that is not zero."""
    if t.startswith(READONLY) or default and not bound(t):
        return f"{t} {name} = {init_text(unref(t), default)}"
    return f"{t} {name}"


def type_lines(world):
    if world.decl is not None:
        from . import decls
        return decls.type_lines(world)
    p = Printer()
    lines = []
    for name, methods in world.interfaces.items():
        lines += [f"interface {name}", "{"]
        lines += [f"    {m.ret} {m.name}({params_text(m.params)});" for m in methods]
        lines += ["}", ""]
    for comp in world.components.values():
        lines += [f"type {comp.name}" + (f" : {', '.join(comp.implements)}" if comp.implements else ""), "{"]
        lines += [f"    {member_text(name, t, d)};" for name, t, d in comp.members]
        for event, params in comp.events.items():
            lines.append(f"    event {event}({', '.join(f'{t} {name}' for name, t in params)});")
        for m in comp.methods.values():
            lines += [f"    {m.ret} {m.name}({params_text(m.params)})", "    {"]
            lines += p.block(m.body, "        ")
            lines.append("    }")
        lines += ["}", ""]
    return lines[:-1]


def target_text(text, prefix, target_type):
    """A reference initializer: an instance is bound by its name, any other place by its address."""
    return f"{prefix}{text}" if isinstance(target_type, (CompT, IfaceT)) else f"&{prefix}{text}"


def instance_text(world, name, init, prefix):
    """The initializer of an instance of the component `name`."""
    comp = world.components[name]
    members = {m: ft for m, ft, _ in comp.members}
    parts = []
    for m, x in init.items():
        ft = members[m]
        if ft.startswith("ref "):
            parts.append(f"{m} = {target_text(x, prefix, parse(ft[4:]))}")
        elif ft.startswith(IN):
            # an input port: a field of the case is read through its reference, a constant by a computed getter
            if isinstance(x, tuple):                    # a computed binding: a op b over two fields
                op, a, b = x
                parts.append(f"{m} = {prefix}{a} {op} {prefix}{b}")
            else:
                parts.append(f"{m} = {prefix}{x}" if isinstance(x, str) else f"{m} = {init_text(unref(ft), x)}")
        else:
            parts.append(f"{m} = {init_text(unref(ft), x)}")
    return f"{{ {', '.join(parts)} }}"


def instance_decl(world, f, prefix):
    t = parse(f.type)
    if isinstance(t, ArrT):
        text = f"[{', '.join(instance_text(world, t.elem.name, x, prefix) for x in f.init)}]"
    else:
        text = instance_text(world, f.type, f.init, prefix)
    return f"{f.type} {prefix}{f.name} = {text};"


def is_instances(t):
    return isinstance(t, CompT) or isinstance(t, ArrT) and isinstance(t.elem, CompT)


def case_members(world, case, prefix):
    if world.decl is not None:
        from . import decls
        return decls.case_members(world, case, prefix)
    lines = []
    for f in case.fields:
        if f.mode == "ref":
            items = ", ".join(f"&{prefix}{x}" for x in f.init)
            lines.append(f"ref {f.type} {prefix}{f.name} = [{items}];")
        elif is_instances(parse(f.type)):
            lines.append(instance_decl(world, f, prefix))
        else:
            lines.append(field_decl(f, prefix + f.name))
    p = Printer([f.name for f in case.fields], prefix)
    for h in world.handlers:
        params = ", ".join(f"{t} {name}" for name, t in h.params)
        index = f"[int {h.index}]" if h.index is not None else ""
        lines += [f"on {prefix}{h.source}{index}.{h.event}({params})", "{"]
        lines += p.block(h.body, "    ")
        lines.append("}")
    return lines


def local(p, s, indent):
    if s.value is None:
        return [f"{indent}{s.type} {s.name};"]
    return [f"{indent}{'var' if s.var else s.type} {s.name} = {p.expr(s.value)};"]


EXPR.update({A.Call: call, A.Emit: emit_value})
STMT.update({A.CallStmt: call_stmt, A.Return: ret, A.Emit: emit, A.Local: local})
