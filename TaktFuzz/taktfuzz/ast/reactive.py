"""Reactive constructs (block 3, items R01-R23): detectors, timers, once, on, the reactive expressions with their
modifiers, local signals and the time base of the cycle.

Every stateful node owns a hidden state per instance. The intervals and counts are expressions, so that Invalid mode
can break them; the rules require constants.
"""
from dataclasses import dataclass

from .scalars import Node, register, walk

EDGES = ("rising", "falling", "changed")


@dataclass(frozen=True, eq=False)
class Sample(Node):
    """rising(b), falling(b), changed(x), prev(x)"""
    kind: str
    operand: Node


@dataclass(frozen=True, eq=False)
class Duration(Node):
    cond: Node


@dataclass(frozen=True, eq=False)
class After(Node):
    cond: Node
    interval: Node


@dataclass(frozen=True, eq=False)
class Every(Node):
    interval: Node


@dataclass(frozen=True, eq=False)
class Pulse(Node):
    interval: Node


@dataclass(frozen=True, eq=False)
class Delay(Node):
    interval: Node


@dataclass(frozen=True, eq=False)
class Blink(Node):
    on: Node
    off: object             # None: as long as `on`


@dataclass(frozen=True, eq=False)
class Hold(Node):
    input: Node
    interval: Node


@dataclass(frozen=True, eq=False)
class Repeat(Node):
    source: Node
    count: Node


@dataclass(frozen=True, eq=False)
class Then(Node):
    phases: tuple


@dataclass(frozen=True, eq=False)
class Control(Node):
    """operand triggered e until c while c; a missing modifier is None."""
    operand: Node
    triggered: object
    until: object
    during: object


@dataclass(frozen=True, eq=False)
class CycleProp(Node):
    """Cycle.Now, Cycle.Delta, Cycle.Count, Cycle.First, or firstCycle() (prop "first")"""
    prop: str


@dataclass(frozen=True, eq=False)
class Elapsed(Node):
    start: Node


@dataclass(frozen=True, eq=False)
class SignalProp(Node):
    """name.Active, name.Completed of a local signal; its value is read as a plain name."""
    name: str
    prop: str


@dataclass(frozen=True, eq=False)
class Signal(Node):
    """signal name = value;"""
    name: str
    value: Node


@dataclass(frozen=True, eq=False)
class Once(Node):
    body: tuple


@dataclass(frozen=True, eq=False)
class On(Node):
    """on event { body }"""
    event: Node
    body: tuple


NODES = (Pulse, Delay, Blink, Hold, Repeat, Then)           # the reactive nodes
TIMERS = (After, Every)
STATEFUL = NODES + TIMERS + (Sample, Duration, Control, Once)
CLOCKED = (Duration, After, Every, Pulse, Delay, Blink, Hold, CycleProp, Elapsed)   # depend on the time or the cycle

register(Sample, Duration, After, Every, Pulse, Delay, Blink, Hold, Repeat, Then, Control, CycleProp, Elapsed,
         SignalProp, Signal, Once, On)


def clocked(tree):
    """The tree contains a construct whose result depends on the time or on the number of the cycle."""
    return any(isinstance(n, CLOCKED) for n in walk(tree))


def phases(n):
    """The phases of a sequence; a nested `then` is the same flat sequence."""
    if isinstance(n, Then):
        return [p for x in n.phases for p in phases(x)]
    return [n]


def finite(n):
    """The node finishes by itself: pulse, delay, repeat, or `then` with a finite last phase."""
    return isinstance(n, (Pulse, Delay, Repeat)) or isinstance(n, Then) and finite(n.phases[-1])


def event(n):
    """The expression is statically an event: it may stand after `triggered`."""
    from .scalars import Logic
    if isinstance(n, Sample):
        return n.kind in EDGES
    if isinstance(n, TIMERS):
        return True
    if isinstance(n, Repeat):
        return event(n.source)
    if isinstance(n, Logic) and n.op == "||":
        return event(n.left) and event(n.right)
    if isinstance(n, Logic) and n.op == "&&":
        return event(n.left) or event(n.right)
    return False
