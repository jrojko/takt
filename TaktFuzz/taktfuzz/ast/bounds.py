"""Ranges and bounds (block 2): chained comparison, `in`, arrays with explicit bounds and more dimensions, the
built-in properties of arrays and types, and saturated arithmetic. clamp and abs of integers are `reals.MathFn`."""
from dataclasses import dataclass

from .scalars import Node, register


@dataclass(frozen=True, eq=False)
class Chain(Node):
    """a < b <= c"""
    ops: tuple              # at least two of < <= > >=
    operands: tuple         # one more


@dataclass(frozen=True, eq=False)
class InRange(Node):
    """x in lo..hi"""
    value: Node
    lo: Node
    hi: Node


@dataclass(frozen=True, eq=False)
class InList(Node):
    """x in [a, b]"""
    value: Node
    items: tuple


@dataclass(frozen=True, eq=False)
class InArray(Node):
    """x in array"""
    value: Node
    array: Node             # a place


@dataclass(frozen=True, eq=False)
class IndexN(Node):
    """m[i, j]"""
    base: Node
    indices: tuple


@dataclass(frozen=True, eq=False)
class ArrProp(Node):
    """Length, Rank, LowerBound, UpperBound, or GetLength(dim), GetLowerBound(dim), GetUpperBound(dim)"""
    base: Node
    prop: str
    dim: object = None      # int for the methods


@dataclass(frozen=True, eq=False)
class Saturate(Node):
    fn: str                 # saturatingAdd, saturatingSub
    x: Node
    y: Node


@dataclass(frozen=True, eq=False)
class TypeConst(Node):
    """byte.MaxValue, word.BitCount"""
    type: str
    which: str              # MinValue, MaxValue, BitCount


register(Chain, InRange, InList, InArray, IndexN, ArrProp, Saturate, TypeConst)
