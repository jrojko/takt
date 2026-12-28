"""Date and time (block 3): literals of time, tod, date and dt, their built-in properties and the values composed
from numbers. The operators and conversions are the ordinary nodes; the types of their operands decide.

A value of every one of these types is held in whole milliseconds: time and tod as signed 32 bits, date and dt since
1970-01-01T00:00 (a date is a multiple of a day)."""
from dataclasses import dataclass

from .scalars import Node, register


@dataclass(frozen=True, eq=False)
class TimeLit(Node):
    """800ms, 2h30m, @22:00, @2026-12-24, @2026-12-24T18:00"""
    type: str               # time, tod, date, dt
    value: int              # milliseconds, not negative for time and tod
    style: int = 0          # one of the equal texts (printer.times)


@dataclass(frozen=True, eq=False)
class TimeProp(Node):
    """x.Hour, x.TotalSeconds, x.Date, ..."""
    operand: Node
    prop: str


@dataclass(frozen=True, eq=False)
class MakeTime(Node):
    """date(y, m, d), tod(h, m, s[, ms]), dt(y, m, d, h, m, s[, ms])"""
    type: str
    args: tuple


register(TimeLit, TimeProp, MakeTime)
