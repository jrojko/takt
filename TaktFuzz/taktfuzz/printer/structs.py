"""Printer of fragment 4."""
from ..ast import structs as A
from .scalars import EXPR, OPERATOR, STMT


def member(p, n):
    return f"{p.expr(n.base)}.{n.name}"


def index(p, n):
    return f"{p.expr(n.base)}[{p.whole(n.index)}]"


def ternary(p, n):
    return f"{p.operand(n, n.cond, 'left')} ? {p.operand(n, n.a, 'left')} : {p.operand(n, n.b, 'right')}"


def incdec_text(p, n):
    t = p.expr(n.target)
    return f"{n.op}{t}" if n.prefix else f"{t}{n.op}"


def incdec_stmt(p, s, indent):
    return [f"{indent}{incdec_text(p, s)};"]


def tuple_assign(p, s, indent):
    return [f"{indent}({', '.join(p.expr(t) for t in s.targets)}) = ({', '.join(p.expr(v) for v in s.values)});"]


EXPR.update({A.Member: member, A.Index: index})
OPERATOR.update({A.Ternary: ternary, A.IncDec: incdec_text})
STMT.update({A.IncDec: incdec_stmt, A.TupleAssign: tuple_assign})
