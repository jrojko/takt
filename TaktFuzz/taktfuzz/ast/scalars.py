"""Fragment 1: scalar integer and bool expressions and statements over the fields of a case.

Nodes are immutable. Every node has an id (`nid`) unique within its case; coverage and taint refer to it.
Expressions and places are separate classes: a `Field` is the only place of this fragment.
"""
from dataclasses import dataclass, fields as dc_fields, replace

from .types import parse


@dataclass(frozen=True, eq=False)
class Node:
    nid: int


# --- places ---------------------------------------------------------------------------------------------------

@dataclass(frozen=True, eq=False)
class Field(Node):
    """A field of the case instance; as an expression it reads the field."""
    name: str


# --- expressions ----------------------------------------------------------------------------------------------

@dataclass(frozen=True, eq=False)
class Lit(Node):
    value: int
    radix: str = ""         # "", x, X, b, o; with "_" also digit separators


@dataclass(frozen=True, eq=False)
class BoolLit(Node):
    value: bool


@dataclass(frozen=True, eq=False)
class Neg(Node):
    operand: Node


@dataclass(frozen=True, eq=False)
class BitNot(Node):
    operand: Node


@dataclass(frozen=True, eq=False)
class Not(Node):
    operand: Node


@dataclass(frozen=True, eq=False)
class Binary(Node):
    """Arithmetic, bitwise and shift operators: + - * / % & | ^ << >>"""
    op: str
    left: Node
    right: Node


@dataclass(frozen=True, eq=False)
class Compare(Node):
    op: str                 # == != < <= > >=
    left: Node
    right: Node


@dataclass(frozen=True, eq=False)
class Logic(Node):
    op: str                 # && || (short), & | (eager, both sides always run)
    left: Node
    right: Node


@dataclass(frozen=True, eq=False)
class Convert(Node):
    type: str               # type name
    operand: Node


# --- statements -----------------------------------------------------------------------------------------------

@dataclass(frozen=True, eq=False)
class Assign(Node):
    target: Node            # a place
    value: Node

    def writes(self):
        return (self.target,)


@dataclass(frozen=True, eq=False)
class Compound(Node):
    target: Node            # a place
    op: str                 # + - * / % & | ^ << >>  (written op=)
    value: Node

    def writes(self):
        return (self.target,)


@dataclass(frozen=True, eq=False)
class If(Node):
    cond: Node
    then: tuple
    els: tuple


# --- a case ---------------------------------------------------------------------------------------------------

PERIOD = 8          # cycles of one step of a cyclic case
STARTUP, BEGIN, BODY, END = range(4)        # the blocks of Case.ticks


@dataclass(frozen=True, eq=False)
class FieldDecl:
    name: str
    type: str               # Takt text of the type
    init: object            # integer types and bool (0 or 1): int; float, double: text of the value
                            # ("1.5", "float.NaN"); string: str; other types: see the fragment
    mode: str = ""          # "" or "ref"
    special: bool = False   # a real that may hold NaN, an infinity or a value defined by the target (D-097)
    scope: str = ""         # "global": a global variable of a generated world, not a field of the case


@dataclass(frozen=True, eq=False)
class Case:
    """Own state (fields) and steps; step k is a block of statements that runs once, in the first cycle of step k.

    `ticks`, when not empty, are four blocks: startup (once before the first cycle), and the begin, body and end of
    every cycle (block 3). A case whose results depend on the cycles lasts PERIOD cycles per step."""
    fields: tuple
    steps: tuple            # tuple of tuples of statements
    world: object = ""      # name of the fixed component world the case instantiates (fragments 5-13), the
                            # declarations of a generated one (decls.WorldDecl, fragment 14), or ""
    ticks: tuple = ()

    def __post_init__(self):
        if self.world and not isinstance(self.world, str):
            self.world_obj()                    # the types of the fields are known from now on

    def code(self):
        """All blocks of the case: the steps and then the ticks."""
        return self.steps + self.ticks

    def with_code(self, code):
        """The case with other blocks (in the shape of code())."""
        n = len(self.steps)
        ticks = tuple(code[n:])
        return replace(self, steps=tuple(code[:n]), ticks=ticks if any(ticks) else ())

    def cyclic(self):
        """The results depend on the number or the time of the cycles."""
        from .reactive import clocked
        w = self.world_obj()
        return bool(self.ticks) or clocked(self.steps) or w is not None and w.cyclic

    def period(self):
        """Cycles of one step."""
        return PERIOD if self.cyclic() else 1

    def field_type(self, name):
        for f in self.fields:
            if f.name == name:
                return parse(f.type)
        raise KeyError(name)

    def field(self, name):
        return next(f for f in self.fields if f.name == name)

    def world_obj(self):
        if not self.world:
            return None
        if isinstance(self.world, str):
            from . import world
            return world.get(self.world)
        if "_world" not in self.world.__dict__:
            from . import worlds
            object.__setattr__(self.world, "_world", worlds.declared(self.world))
        return self.world.__dict__["_world"]


CLASSES = {c.__name__: c for c in (Field, Lit, BoolLit, Neg, BitNot, Not, Binary, Compare, Logic, Convert,
                                   Assign, Compound, If, FieldDecl, Case)}


def register(*classes):
    """Node classes of another fragment (for JSON)."""
    for c in classes:
        CLASSES[c.__name__] = c
    return classes


def to_json(node):
    """Plain JSON-compatible data; `from_json` restores the same tree (lists come back as tuples)."""
    if isinstance(node, (tuple, list)):
        return [to_json(n) for n in node]
    if type(node).__name__ in CLASSES:
        return {"k": type(node).__name__, **{f.name: to_json(getattr(node, f.name)) for f in dc_fields(node)}}
    if isinstance(node, dict):                      # a struct initializer {member: init}
        return {"k": "{}", "items": [[k, to_json(v)] for k, v in node.items()]}
    return node


def from_json(data):
    if isinstance(data, list):
        return tuple(from_json(d) for d in data)
    if isinstance(data, dict):
        if data["k"] == "{}":
            return {k: from_json(v) for k, v in data["items"]}
        cls = CLASSES[data["k"]]
        return cls(**{k: from_json(v) for k, v in data.items() if k != "k"})
    return data


def walk(node):
    """All nodes of a statement, expression or tuple of statements, parents first."""
    if isinstance(node, (tuple, list)):
        for n in node:
            if isinstance(n, (Node, tuple, list)):  # not the operators of a chain, names and types of a declaration
                yield from walk(n)
        return
    yield node
    for f in dc_fields(node):
        v = getattr(node, f.name)
        if isinstance(v, (Node, tuple)):
            yield from walk(v)


def target_name(place):
    """Name of the field or local a place starts from."""
    while not isinstance(place, Field):
        place = getattr(place, "base", None) or getattr(place, "obj", None)
        if place is None:
            return None
    return place.name


def written_fields(stmts):
    """Names of the fields a block may write (structural effects)."""
    out = set()
    for n in walk(stmts):
        for p in getattr(n, "writes", lambda: ())():
            name = target_name(p)
            if name is not None:
                out.add(name)
    return out
