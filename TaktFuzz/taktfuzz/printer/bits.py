"""Printer of bit ranges, enums and flags."""
from ..ast import bits as A
from .scalars import EXPR, STMT


def bit_range(p, n):
    return f"{p.expr(n.base)}[{n.lo}..{n.hi}]"


def enum_lit(p, n):
    return f"{n.type}.{n.member}"


def has_flag(p, n):
    return f"{p.expr(n.value)}.{n.which}({p.whole(n.mask)})"


def flags_call(p, s, indent):
    return [f"{indent}{p.expr(s.target)}.{s.which}({p.whole(s.mask)});"]


EXPR.update({A.BitRange: bit_range, A.EnumLit: enum_lit, A.HasFlag: has_flag})
STMT[A.FlagsCall] = flags_call
