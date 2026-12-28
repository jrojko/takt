"""Types of the Takt subset that TaktFuzz generates."""
from dataclasses import dataclass
from itertools import product
from math import prod


@dataclass(frozen=True)
class IntT:
    name: str
    bits: int
    signed: bool

    @property
    def lo(self):
        return -(1 << (self.bits - 1)) if self.signed else 0

    @property
    def hi(self):
        return (1 << (self.bits - 1)) - 1 if self.signed else (1 << self.bits) - 1

    def fits(self, v):
        return self.lo <= v <= self.hi

    def __str__(self):
        return self.name


@dataclass(frozen=True)
class BitT:
    """word or dword: a string of bits, held as an unsigned number."""
    name: str
    bits: int
    signed = False
    lo = 0

    @property
    def hi(self):
        return (1 << self.bits) - 1

    def fits(self, v):
        return self.lo <= v <= self.hi

    def __str__(self):
        return self.name


@dataclass(frozen=True)
class EnumT:
    """An enum over the integer type `base`; a value is held as the value of `base`."""
    name: str
    base: IntT
    flags: bool
    members: tuple          # ((name, value), ...)

    def fits(self, v):
        return self.base.fits(v)

    def value(self, member):
        return dict(self.members).get(member)

    def __str__(self):
        return self.name


@dataclass(frozen=True)
class BoolT:
    name: str = "bool"

    def __str__(self):
        return self.name


@dataclass(frozen=True)
class RealT:
    """float (REAL, IEEE binary32) or double (LREAL, IEEE binary64)."""
    name: str
    bits: int

    def __str__(self):
        return self.name


@dataclass(frozen=True)
class TimeT:
    """time or tod: signed 32-bit milliseconds."""
    name: str
    bits = 32
    signed = True
    lo = -2**31
    hi = 2**31 - 1

    def fits(self, v):
        return self.lo <= v <= self.hi

    def __str__(self):
        return self.name


@dataclass(frozen=True)
class DateT:
    """date or dt: an instant, held in whole milliseconds since 1970 (LREAL seconds in the PLC)."""
    name: str

    def __str__(self):
        return self.name


@dataclass(frozen=True)
class StrT:
    """string[cap] or string[cap tracked]: at most cap bytes; a tracked string also has the flag Truncated (X30)."""
    cap: int
    tracked: bool = False

    @property
    def name(self):
        return f"string[{self.cap}{' tracked' if self.tracked else ''}]"

    def __str__(self):
        return self.name


@dataclass(frozen=True)
class StructT:
    name: str

    def __str__(self):
        return self.name


@dataclass(frozen=True)
class CompT:
    """A component type (`type Name { ... }`); its declaration is in the world of the case."""
    name: str

    def __str__(self):
        return self.name


@dataclass(frozen=True)
class IfaceT:
    name: str

    def __str__(self):
        return self.name


@dataclass(frozen=True)
class ArrT:
    """T[n]; n None is a derived length (only arrays of references). An array with explicit bounds or more
    dimensions has `bounds` ((lo, hi), ...) and n is the number of all its elements, stored by rows."""
    elem: object
    n: object
    bounds: object = None

    @property
    def name(self):
        if self.bounds is not None:
            return f"{self.elem.name}[{', '.join(str(h + 1) if lo == 0 else f'{lo}..{h}' for lo, h in self.bounds)}]"
        return f"{self.elem.name}[{'' if self.n is None else self.n}]"

    @property
    def dims(self):
        return self.bounds or ((0, self.n - 1),)

    def offset(self, indices):
        """Position of an element in the storage, or None outside the bounds."""
        at = 0
        for k, (lo, hi) in zip(indices, self.dims):
            if not lo <= k <= hi:
                return None
            at = at * (hi - lo + 1) + k - lo
        return at

    def coordinates(self):
        """Indices of all elements in the order of the storage."""
        return list(product(*(range(lo, hi + 1) for lo, hi in self.dims)))

    def __str__(self):
        return self.name


SBYTE = IntT("sbyte", 8, True)
BYTE = IntT("byte", 8, False)
SHORT = IntT("short", 16, True)
USHORT = IntT("ushort", 16, False)
INT = IntT("int", 32, True)
UINT = IntT("uint", 32, False)
WORD = BitT("word", 16)
DWORD = BitT("dword", 32)
BOOL = BoolT()
FLOAT = RealT("float", 32)
DOUBLE = RealT("double", 64)
TIME = TimeT("time")
TOD = TimeT("tod")
DATE = DateT("date")
DT = DateT("dt")

INT_TYPES = (SBYTE, BYTE, SHORT, USHORT, INT, UINT)
REAL_TYPES = (FLOAT, DOUBLE)
BIT_TYPES = (WORD, DWORD)
TEMPORAL_TYPES = (TIME, TOD, DATE, DT)
BY_NAME = {t.name: t for t in INT_TYPES + REAL_TYPES + BIT_TYPES + TEMPORAL_TYPES + (BOOL,)}
BY_NAME["string"] = StrT(80)        # the type of (string)x (X27)

STRUCT_NAMES = set()            # filled by ast.world
COMPONENT_NAMES = set()
INTERFACE_NAMES = set()
ENUMS = {}                      # name -> EnumT, filled by ast.bits


def is_int(t):
    return isinstance(t, IntT)


def is_real(t):
    return isinstance(t, RealT)


def is_num(t):
    return isinstance(t, (IntT, RealT))


def is_str(t):
    return isinstance(t, StrT)


def is_tracked(t):
    return isinstance(t, StrT) and t.tracked


def is_bits(t):
    return isinstance(t, BitT)


def is_enum(t):
    return isinstance(t, EnumT)


def is_flags(t):
    return isinstance(t, EnumT) and t.flags


def is_temporal(t):
    return isinstance(t, (TimeT, DateT))


def is_date(t):
    """date and dt"""
    return isinstance(t, DateT)


def is_register(t):
    """Types whose bits are selected by [i] and [lo..hi]."""
    return t == BYTE or isinstance(t, BitT)


def is_scalar(t):
    return isinstance(t, (IntT, RealT, BoolT, StrT, BitT, EnumT, TimeT, DateT))


def narrow(t):
    return is_int(t) and t.bits < 32


def parse(text):
    """Type from its Takt text: int, float, string[12], string[8 tracked], short[4], P, P[2], Node, Cell[4], IVal[4], IVal[]."""
    text = text.strip()
    if text in BY_NAME:
        return BY_NAME[text]
    if text.endswith("]"):
        head, _, n = text[:-1].rpartition("[")
        if head == "string":
            cap, _, mode = n.partition(" ")
            return StrT(int(cap), mode == "tracked")
        if ".." in n or "," in n:
            dims = [d.partition("..") for d in n.split(",")]
            bounds = tuple((int(a), int(b)) if sep else (0, int(a) - 1) for a, sep, b in dims)
            return ArrT(parse(head), prod(hi - lo + 1 for lo, hi in bounds), bounds)
        return ArrT(parse(head), int(n) if n else None)
    if text in ENUMS:
        return ENUMS[text]
    if text in STRUCT_NAMES:
        return StructT(text)
    if text in COMPONENT_NAMES:
        return CompT(text)
    if text in INTERFACE_NAMES:
        return IfaceT(text)
    raise ValueError(f"unknown type {text!r}")
