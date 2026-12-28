"""Fragment 5: instances of component types, method calls, return and synchronous events (emit).

The component types, their methods and the handlers are fixed: a world (`ast.worlds`) declares them as AST, and a case
of the world has the instances among its fields. A step calls methods of the instances; a method may call its own
methods and emit an event, whose handlers in the program run before the method continues (11, events).
"""
from dataclasses import dataclass

from .scalars import Node, register


@dataclass(frozen=True, eq=False)
class Call(Node):
    """recv.method(args), or method(args) on the current instance when recv is None."""
    recv: object            # a place of a component type, or None
    method: str
    args: tuple


@dataclass(frozen=True, eq=False)
class CallStmt(Node):
    call: Node


@dataclass(frozen=True, eq=False)
class Return(Node):
    value: object           # an expression, or None in a void method


@dataclass(frozen=True, eq=False)
class Emit(Node):
    event: str
    args: tuple


@dataclass(frozen=True, eq=False)
class Local(Node):
    """T name = value; a scalar local of a method body, visible to the rest of its block. `var`: written with `var`,
    `type` is the inferred type."""
    name: str
    type: str
    value: Node
    var: bool = False


register(Call, CallStmt, Return, Emit, Local)
