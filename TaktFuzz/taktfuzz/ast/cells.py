"""Fragment 7: out parameters, arrays of instances and handlers of a whole array.

An `out` argument is a writable place of exactly the type of the parameter, or the declaration of a local (`out int
o`) visible to the end of the enclosing block (9.2). An array of instances (`Cell[4] cells`) holds full instances; a
handler `on cells[int i].Changed(...)` or `on cells.Changed(...)` runs for an event of any element (11).
"""
from dataclasses import dataclass

from .scalars import Node, register


@dataclass(frozen=True, eq=False)
class OutArg(Node):
    """out place, or out T name (place None) declaring a local in the enclosing block."""
    place: object
    type: str = ""
    name: str = ""


@dataclass(frozen=True, eq=False)
class Block(Node):
    """{ body }: a block with its own scope of locals."""
    body: tuple


register(OutArg, Block)
