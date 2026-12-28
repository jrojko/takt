"""Fragment 15 (block 5): reading and writing JSON (json.parse, tryGet, deserialize, serialize and the state of the
last read). The JSON template is `strings.Template`; the structs with JSON attributes are in `world`."""
from dataclasses import dataclass

from .scalars import Field, Node, register
from .types import INT, EnumT
from ..semantics.jsons import ERRORS

ERROR = EnumT("JsonError", INT, False, tuple((m, k) for k, m in enumerate(ERRORS)))      # only next to a read
STATE = "json."                 # the slot of the state of the last read among the fields of the case


@dataclass(frozen=True, eq=False)
class Entry(Node):
    """An entry of a mapping: `"key"?: out target = default, count: out n`, or a nested object (target None)."""
    key: str                    # Unicode text
    optional: bool = False
    target: object = None
    default: object = None
    count: object = None
    entries: tuple = ()


@dataclass(frozen=True, eq=False)
class JsonRead(Node):
    op: str                     # parse, tryGet, deserialize
    message: Node
    entries: tuple = ()         # parse
    path: str = ""              # tryGet
    target: object = None       # tryGet, deserialize
    utf8: bool = False

    def leaves(self):
        """The entries with a target, in the order of the mapping; the only target of tryGet and deserialize."""
        def walk(entries):
            for e in entries:
                if e.target is None:
                    yield from walk(e.entries)
                else:
                    yield e
        return list(walk(self.entries))

    def targets(self):
        if self.op != "parse":
            return [self.target]
        return [p for e in self.leaves() for p in (e.target, e.count) if p is not None]

    def writes(self):
        return (*self.targets(), Field(0, STATE))


@dataclass(frozen=True, eq=False)
class JsonStmt(Node):
    """A read as a statement; its result is not used."""
    call: Node


@dataclass(frozen=True, eq=False)
class Serialize(Node):
    value: Node


@dataclass(frozen=True, eq=False)
class JsonState(Node):
    prop: str                   # error, errorPosition


@dataclass(frozen=True, eq=False)
class ErrorLit(Node):
    member: str                 # of JsonError


register(Entry, JsonRead, JsonStmt, Serialize, JsonState, ErrorLit)
