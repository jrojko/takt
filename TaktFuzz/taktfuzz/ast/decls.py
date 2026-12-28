"""Fragment 14 (block 4): generated declarations and the nodes that use them.

A generated world is a `WorldDecl` stored in the case itself (`Case.world`), so a replay, the minimizer and the store need
nothing else. `ast.worlds.World` is built from it (`Case.world_obj`). Every name declared outside the program ends with
the tag of the world, so that the cases of a batch do not collide.

The bodies are statements with negative ids like those of the fixed worlds. Type texts carry the qualifier of a member
(`in`, `out`, `ref`, `readonly`) or of a parameter (`ref`, `out`).

A member of a component type is bound by the initializer of its instance: text of a place (`"f0"`, `"arr[1]"`, `"u0.sp"`),
a tuple of texts for a port `ref T[]`, or an expression node for an `in` port. A nested instance is a member whose default is
the initializer of the instance; its places start from the members of the enclosing type.
"""
from dataclasses import dataclass

from .scalars import Node, register


@dataclass(frozen=True, eq=False)
class MethodDecl(Node):
    """A method, a function, or a method of an interface (body None)."""
    name: str
    params: tuple               # ((name, type text, default constant or None), ...)
    ret: str
    body: object
    agg: str = ""               # [Aggregate(...)] of a method of an interface

    label = "gen"               # the name of the method in the coverage features

    def required(self):
        return sum(1 for _, _, d in self.params if d is None)


@dataclass(frozen=True, eq=False)
class PropDecl(Node):
    """T name => e; or T name { get ...; set ...; }"""
    name: str
    type: str
    getter: tuple               # statements; the last one returns the value
    setter: object              # statements with the parameter `value`, or None
    short: bool = True          # bodies of one statement are written with =>


@dataclass(frozen=True, eq=False)
class EventDecl(Node):
    name: str
    params: tuple               # ((name, type text), ...)
    ret: str = "void"           # or "bool": the first handler that returns true ends the event
    style: int = 0              # void without parameters: E; void E; E();


@dataclass(frozen=True, eq=False)
class IfaceDecl(Node):
    name: str
    methods: tuple
    events: tuple = ()


@dataclass(frozen=True, eq=False)
class CompDecl(Node):
    name: str
    members: tuple              # ((name, type text, default), ...)
    props: tuple
    events: tuple
    methods: tuple
    implements: tuple = ()


@dataclass(frozen=True, eq=False)
class HandlerDecl(Node):
    """on source.event(params) body in the program. `source`: a path of owned members, references and constant indices;
    it may end with an array, `index` is then the name of the position or None."""
    source: str
    event: str
    params: tuple               # ((name, type text), ...)
    body: tuple
    index: object = None
    ret: str = "void"


@dataclass(frozen=True, eq=False)
class WorldDecl(Node):
    name: str                   # the tag
    interfaces: tuple
    components: tuple
    functions: tuple            # free functions
    methods: tuple              # methods of the program
    props: tuple                # properties of the program
    handlers: tuple


# --- expressions and statements

@dataclass(frozen=True, eq=False)
class NamedArg(Node):
    """name: value, after the positional arguments"""
    name: str
    value: Node


@dataclass(frozen=True, eq=False)
class ArrayLit(Node):
    """[1, 2, 3]: the initializer of a local array, constants only"""
    items: tuple


DISCARD = "_"                   # OutArg(nid, None, "", "_"): out _

register(MethodDecl, PropDecl, EventDecl, IfaceDecl, CompDecl, HandlerDecl, WorldDecl, NamedArg, ArrayLit)
