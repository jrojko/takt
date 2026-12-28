"""Printer of fragment 6."""
from ..ast import refs as A
from .scalars import EXPR, STMT


def ref_local(p, s, indent):
    target = f"&{p.expr(s.target.place)}" if isinstance(s.target, A.AddrOf) else p.expr(s.target)
    lines = [f"{indent}{{", f"{indent}    ref {s.type} {s.name} = {target};"]
    lines += p.block(s.body, indent + "    ")
    return lines + [f"{indent}}}"]


def ref_arg(p, n):
    return f"ref {p.expr(n.place)}"


def foreach(p, s, indent):
    head = f"{indent}foreach ({'ref ' if s.ref else ''}{s.type} {s.name} in {p.expr(s.source)})"
    return [head, f"{indent}{{"] + p.block(s.body, indent + "    ") + [f"{indent}}}"]


def elem(p, n):
    text = f"{p.name(n.source)}.{n.member}"
    return text if n.args is None else f"{text}({', '.join(p.expr(a) for a in n.args)})"


def aggregate(p, n):
    empty = "" if n.empty is None else f", empty: {p.expr(n.empty)}"
    return f"{n.op}({p.expr(n.proj)}{empty})"


def bulk(p, s, indent):
    return [f"{indent}{p.expr(s.source)}.{s.method}({', '.join(p.expr(a) for a in s.args)});"]


EXPR.update({A.RefArg: ref_arg, A.Elem: elem, A.Aggregate: aggregate})
STMT.update({A.RefLocal: ref_local, A.Foreach: foreach, A.BulkCall: bulk})
