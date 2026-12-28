"""Fragment 6: references, interfaces and aggregates.

A reference is bound once to an existing place (3.10): a `ref` member of an instance or an element of an array of
references is bound by the initializer of the field, a local `ref` by its declaration. A call through an interface
reference is dynamic (10). `foreach` walks an array, aggregates (`sum`, `min`, `max`, `avg`, `count`, `any`, `all`,
`none`) and bulk calls (`arr.M(args);`) project every element of an array (9.2).
"""
from dataclasses import dataclass

from .scalars import Node, register


@dataclass(frozen=True, eq=False)
class AddrOf(Node):
    """&place: the target of a local `ref`."""
    place: Node


@dataclass(frozen=True, eq=False)
class RefLocal(Node):
    """{ ref T name = target; body }: a block whose first statement declares a local reference."""
    name: str
    type: str               # type text of the target
    target: Node            # AddrOf(place), or an element of an array of interface references
    body: tuple


@dataclass(frozen=True, eq=False)
class RefArg(Node):
    """ref place: an argument of a `ref` parameter."""
    place: Node


@dataclass(frozen=True, eq=False)
class Foreach(Node):
    """foreach ([ref] T name in source) { body }"""
    name: str
    type: str
    ref: bool
    source: Node            # a field of an array type
    body: tuple


@dataclass(frozen=True, eq=False)
class Elem(Node):
    """The current element of the array of the enclosing aggregate: `src.member` or `src.Method(args)`.
    The arguments are evaluated once, before the walk (9.2)."""
    source: str             # field name of the array
    member: str             # member or method name
    args: object            # None for a member, a tuple for a method


@dataclass(frozen=True, eq=False)
class Aggregate(Node):
    op: str                 # sum, min, max, avg, count, any, all, none
    proj: Node              # an expression with Elem nodes of one source
    empty: object           # the `empty:` expression or None


@dataclass(frozen=True, eq=False)
class BulkCall(Node):
    """arr.M(args); a void method on every element, the arguments evaluated once."""
    source: Node
    method: str
    args: tuple


register(AddrOf, RefLocal, RefArg, Foreach, Elem, Aggregate, BulkCall)
