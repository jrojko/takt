"""Control flow (ch. 10, block 1): switch, while, do, for, break, continue, nobreak and the switch expression.

The end of a section of a switch is written as a statement (Break, NoBreak, Return, Continue), as in the program. The
declarators of a `for` are Local statements of one type.
"""
from dataclasses import dataclass

from .scalars import Node, register


@dataclass(frozen=True, eq=False)
class Break(Node):
    pass


@dataclass(frozen=True, eq=False)
class Continue(Node):
    pass


@dataclass(frozen=True, eq=False)
class NoBreak(Node):
    pass


@dataclass(frozen=True, eq=False)
class Default(Node):
    """The label `default` of a section."""


@dataclass(frozen=True, eq=False)
class Section(Node):
    labels: tuple           # constant expressions and Default nodes, in the order of writing
    body: tuple


@dataclass(frozen=True, eq=False)
class Switch(Node):
    selector: Node
    sections: tuple


@dataclass(frozen=True, eq=False)
class While(Node):
    cond: Node
    body: tuple


@dataclass(frozen=True, eq=False)
class DoWhile(Node):
    body: tuple
    cond: Node


@dataclass(frozen=True, eq=False)
class For(Node):
    init: tuple             # Local statements of one type, or expression statements
    cond: object            # an expression, or None (always true)
    iter: tuple             # expression statements
    body: tuple


@dataclass(frozen=True, eq=False)
class Arm(Node):
    op: str                 # "==" for an equality label, < <= > >= for a relational one, "_" for the default arm
    label: object           # a constant expression, None for "_"
    value: Node


@dataclass(frozen=True, eq=False)
class SwitchExpr(Node):
    selector: Node
    arms: tuple


LOOPS = (While, DoWhile, For)

register(Break, Continue, NoBreak, Default, Section, Switch, While, DoWhile, For, Arm, SwitchExpr)
