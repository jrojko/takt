"""Printer of fragment 2."""
from ..ast import reals as A
from .scalars import EXPR


def lit(p, n):
    return n.text


def special(p, n):
    return f"{n.type}.{n.which}"


def prop(p, n):
    return f"({p.expr(n.operand)}).{n.prop}"


def mathfn(p, n):
    return f"{n.fn}({', '.join(p.expr(a) for a in n.args)})"


EXPR.update({A.RealLit: lit, A.Special: special, A.RealProp: prop, A.MathFn: mathfn})
