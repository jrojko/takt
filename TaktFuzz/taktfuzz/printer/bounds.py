"""Printer of chained comparison, `in`, arrays with bounds, properties of arrays and types, saturated arithmetic."""
from ..ast import bounds as A
from .scalars import EXPR, OPERATOR


def chain(p, n):
    out = p.operand(n, n.operands[0], "left")
    for op, x in zip(n.ops, n.operands[1:]):
        out += f" {op} {p.operand(n, x, 'left')}"
    return out


def in_range(p, n):
    return f"{p.operand(n, n.value, 'left')} in {p.operand(n, n.lo, 'left')}..{p.operand(n, n.hi, 'left')}"


def in_list(p, n):
    return f"{p.operand(n, n.value, 'left')} in [{', '.join(p.whole(x) for x in n.items)}]"


def in_array(p, n):
    return f"{p.operand(n, n.value, 'left')} in {p.expr(n.array)}"


def index_n(p, n):
    return f"{p.expr(n.base)}[{', '.join(p.whole(i) for i in n.indices)}]"


def arr_prop(p, n):
    return f"{p.expr(n.base)}.{n.prop}" + ("" if n.dim is None else f"({n.dim})")


def saturate(p, n):
    return f"{n.fn}({p.whole(n.x)}, {p.whole(n.y)})"


def type_const(p, n):
    return f"{n.type}.{n.which}"


OPERATOR.update({A.Chain: chain, A.InRange: in_range, A.InList: in_list, A.InArray: in_array})
EXPR.update({A.IndexN: index_n, A.ArrProp: arr_prop, A.Saturate: saturate, A.TypeConst: type_const})
