"""Fragment 2: float and double, NaN and infinities.

Fields of type float and double use the nodes of fragment 1 (Field, Binary, Compare, Convert, Neg, Assign,
Compound). This module adds the real literals, the constants NaN and the infinities, the properties IsNaN, IsFinite,
IsInfinity and the functions abs, sqrt and clamp.
"""
from dataclasses import dataclass

from .scalars import Node, register


@dataclass(frozen=True, eq=False)
class RealLit(Node):
    text: str               # decimal literal as written: "0.5", "1e3"


@dataclass(frozen=True, eq=False)
class Special(Node):
    type: str               # float, double
    which: str              # NaN, PositiveInfinity, NegativeInfinity


@dataclass(frozen=True, eq=False)
class RealProp(Node):
    prop: str               # IsNaN, IsFinite, IsInfinity
    operand: Node


@dataclass(frozen=True, eq=False)
class MathFn(Node):
    fn: str                 # abs, sqrt, clamp
    args: tuple


register(RealLit, Special, RealProp, MathFn)
