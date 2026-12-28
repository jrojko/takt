"""Fragment 3: strings string[N].

Fields of type string[N] use the nodes of fragment 1 (Field, Binary "+", Compare, Assign, Compound "+="). This
module adds the string literal, the interpolation $"..." with the formats F0-F9 and D1-D9, the methods Left, Right,
Substring, Insert, Remove, Replace, IndexOf, Contains, StartsWith, EndsWith and the properties Length, Capacity,
FreeSpace, IsEmpty, IsFull, and Truncated of string[N tracked] (X30).

A text has one character per byte (code 0..255, block 5); the printer writes the bytes from 128 as characters of
Windows-1250, or of UTF-8 in a literal with the prefix utf8.
"""
from dataclasses import dataclass

from .scalars import Node, register


@dataclass(frozen=True, eq=False)
class StrLit(Node):
    value: str              # the bytes of the text
    prefix: str = ""        # "" or "utf8": the encoding of the source text (X14)


@dataclass(frozen=True, eq=False)
class Hole(Node):
    pre: str                # static text before the hole
    expr: Node
    fmt: str = ""           # "", "F0".."F9", "D1".."D9"


@dataclass(frozen=True, eq=False)
class Interp(Node):
    holes: tuple            # Hole nodes, left to right
    post: str = ""          # static text after the last hole


@dataclass(frozen=True, eq=False)
class StrMethod(Node):
    method: str             # Left, Right, Substring, Insert, Remove, Replace, IndexOf, Contains, StartsWith, EndsWith
    recv: Node
    args: tuple


@dataclass(frozen=True, eq=False)
class StrProp(Node):
    prop: str               # Length, Capacity, FreeSpace, IsEmpty, IsFull, Truncated (string[N tracked])
    operand: Node


@dataclass(frozen=True, eq=False)
class Template(Node):
    """A raw literal or, with holes, a template $$ (X01-X03, X05, X07, X08). The static texts are written as they are;
    `mode` compact joins the white space, json drops it outside JSON strings."""
    mode: str               # "", compact, json
    holes: tuple            # Hole nodes
    post: str
    block: bool = False     # the delimiters on their own lines


register(StrLit, Hole, Interp, StrMethod, StrProp, Template)
