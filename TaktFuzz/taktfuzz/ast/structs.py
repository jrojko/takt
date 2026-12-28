"""Fragment 4: structs, arrays of values, the conditional operator, ++ and --, and multiple assignment.

The struct types are declared in `ast.world` (STRUCTS). An Assign whose target is a struct copies it (3.7).
"""
from dataclasses import dataclass

from .scalars import Node, register


@dataclass(frozen=True, eq=False)
class Member(Node):
    base: Node              # a struct place
    name: str


@dataclass(frozen=True, eq=False)
class Index(Node):
    base: Node              # an array place
    index: Node             # an integer expression; the generator masks it into the bounds


@dataclass(frozen=True, eq=False)
class Ternary(Node):
    cond: Node
    a: Node
    b: Node


@dataclass(frozen=True, eq=False)
class IncDec(Node):
    """++ or -- of a numeric place; an expression or a statement."""
    op: str                 # "++", "--"
    prefix: bool
    target: Node

    def writes(self):
        return (self.target,)


@dataclass(frozen=True, eq=False)
class TupleAssign(Node):
    """(a, b) = (x, y);"""
    targets: tuple
    values: tuple

    def writes(self):
        return self.targets


register(Member, Index, Ternary, IncDec, TupleAssign)
