"""Printer of fragment 7."""
from ..ast import cells as K
from ..ast.decls import DISCARD
from .scalars import EXPR, STMT


def out_arg(p, n):
    if n.place is None and n.name == DISCARD:
        return "out _"
    return f"out {p.expr(n.place)}" if n.place is not None else f"out {n.type} {n.name}"


def block(p, s, indent):
    return [f"{indent}{{"] + p.block(s.body, indent + "    ") + [f"{indent}}}"]


EXPR[K.OutArg] = out_arg
STMT[K.Block] = block
