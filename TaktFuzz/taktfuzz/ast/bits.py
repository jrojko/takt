"""Bits and enums (block 2): word and dword, single bits and bit ranges, enums and [Flags].

A single bit `r[i]` of a byte, word or dword is the node `structs.Index`; the type of its base decides. The enum types
are fixed (DECLARATIONS) and printed at the top of a batch program that uses them.
"""
from dataclasses import dataclass

from .scalars import Node, register
from .types import BYTE, ENUMS, INT, SHORT, UINT, USHORT, EnumT

# name, underlying type, flags, ((member, text of the initializer or None, value), ...)
DECLARATIONS = (
    ("EByte", BYTE, False, (("Off", None, 0), ("Auto", "3", 3), ("Manual", None, 4), ("Late", "200", 200))),
    ("EInt", INT, False, (("Low", "-1", -1), ("Normal", None, 0), ("High", "10", 10),
                          ("Top", "2147483647", 2147483647))),
    ("EUint", UINT, False, (("Zero", None, 0), ("Big", "3000000000", 3000000000), ("Bigger", None, 3000000001))),
    ("FByte", BYTE, True, (("None", "0", 0), ("A", "1", 1), ("B", "1 << 1", 2), ("D", "128", 128),
                           ("All", "A | B | D", 131))),
    ("FShort", SHORT, True, (("None", None, 0), ("A", None, 1), ("M", "-32768", -32768), ("X", "A | M", -32767))),
    ("FUshort", USHORT, True, (("A", "1 << 0", 1), ("B", "1 << 8", 256), ("C", "0x8000", 32768),
                               ("Mask", "B | C", 33024))),
)
ENUMS.update({name: EnumT(name, base, flags, tuple((m, v) for m, _, v in members))
              for name, base, flags, members in DECLARATIONS})


def enum_lines(names):
    lines = []
    for name, base, flags, members in DECLARATIONS:
        if name in names:
            lines += ["[Flags]"] if flags else []
            lines += [f"enum {name}" + ("" if base == INT else f" : {base}"), "{"]
            lines += ["    " + ", ".join(m if init is None else f"{m} = {init}" for m, init, _ in members), "}", ""]
    return lines


@dataclass(frozen=True, eq=False)
class BitRange(Node):
    """r[lo..hi]: uint when read; a place of a simple assignment."""
    base: Node
    lo: int
    hi: int


@dataclass(frozen=True, eq=False)
class EnumLit(Node):
    type: str
    member: str


@dataclass(frozen=True, eq=False)
class HasFlag(Node):
    which: str              # HasAny, HasAll
    value: Node
    mask: Node


@dataclass(frozen=True, eq=False)
class FlagsCall(Node):
    """target.Set(mask); Clear and Toggle"""
    target: Node
    which: str
    mask: Node

    def writes(self):
        return (self.target,)


register(BitRange, EnumLit, HasFlag, FlagsCall)
