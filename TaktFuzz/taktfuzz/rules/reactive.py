"""Typing and context rules of the reactive constructs (block 3), written from the specification."""
from ..ast import calls as C
from ..ast import reactive as X
from ..ast import scalars as S
from ..ast.types import BOOL, TIME, UINT, is_int, is_scalar, is_str
from ..semantics.reactive import DOC, RULES_DOC
from .scalars import EXPR, STMT, Ann, Reject

REF = "docs-web/src/content/docs/reference"

RULES = {
    "R-RX-01": (f"{DOC}#Common model of implicit", "a stateful operation stands in a run-time method outside the projection of "
                                          "an aggregate"),
    "R-RX-02": (f"{DOC}#R02", "rising and falling take one bool (TK2042)"),
    "R-RX-03": (f"{DOC}#R01", "prev and changed take one scalar or string (TK2043); prev has the type of the operand"),
    "R-RX-04": (f"{REF}/cyklus-a-reaktivita.md", "an interval is a positive constant of type time (TK2049)"),
    "R-RX-14": (f"{REF}/cyklus-a-reaktivita.md", "the condition of duration, after, until and while, the input of hold and the source of "
                              "repeat are bool (TK2013, docs/diagnostics.md)"),
    "R-RX-05": (f"{RULES_DOC}#P10", "the count of repeat is a constant 0..2147483647 (TK2095); its direct source is not "
                                    "pulse, delay, repeat or a finite then (TK2094)"),
    "R-RX-06": (f"{RULES_DOC}#P11", "the phases of then are reactive (TK2090), all but the last one finite (TK2099)"),
    "R-RX-07": (f"{RULES_DOC}#P5", "the operand of a modifier is reactive (TK2090) and holds no other modifier (TK2091)"),
    "R-RX-08": (f"{RULES_DOC}#P2", "triggered takes an event (TK2089)"),
    "R-RX-09": (f"{RULES_DOC}#P7", "triggered and while cannot be combined (TK2092)"),
    "R-RX-10": (f"{RULES_DOC}#4", "on takes a detector, after, every or repeat of an event (TK2096)"),
    "R-RX-11": (f"{DOC}#R21", "a signal is a local initialized by a reactive node or a modified expression (TK2100); it is "
                              "read only"),
    "R-RX-12": (f"{DOC}#R22", "Cycle.Now and Cycle.Delta are time, Cycle.Count is uint, Cycle.First and firstCycle() are "
                              "bool"),
    "R-RX-13": (f"{DOC}#R23", "elapsed takes and gives a time (TK2001)"),
}

REACTIVE = X.NODES + X.TIMERS


def reactive(n):
    return isinstance(n, REACTIVE) or isinstance(n, X.Sample) and n.kind in X.EDGES


def context(c):
    if getattr(c, "agg", None) is not None:
        raise Reject("MODEL", "R-RX-01")


def boolean(c, n, code, rule):
    a = c.expr(n)
    if a.type != BOOL:
        raise Reject(code, rule)
    return a


def interval(c, n):
    a = c.expr(n)
    if a.type != TIME or a.const is None or a.const <= 0:
        raise Reject("TK2049", "R-RX-04")


def sampled(c, n, a):
    """The operand of prev or changed: where the width of a stored intermediate is not specified, not modelled."""
    if not (is_scalar(a.type) or is_str(a.type)):
        raise Reject("TK2043", "R-RX-03")
    place = isinstance(n, S.Field) or type(n).__name__ in ("Member", "Index", "IndexN")
    if is_str(a.type) and (not place or a.type.tracked):
        raise Reject("MODEL", "R-RX-03")
    if is_int(a.type) and a.type.bits < 32 and not place and not isinstance(n, (S.Convert, C.Call)):
        raise Reject("MODEL", "R-RX-03")
    if a.const is not None:
        raise Reject("MODEL", "R-RX-03")


def sample(c, n):
    context(c)
    if n.kind in ("rising", "falling"):
        boolean(c, n.operand, "TK2042", "R-RX-02")
        return Ann(BOOL)
    a = c.expr(n.operand)
    sampled(c, n.operand, a)
    return Ann(a.type if n.kind == "prev" else BOOL)


def duration(c, n):
    context(c)
    boolean(c, n.cond, "TK2013", "R-RX-14")
    return Ann(TIME)


def after(c, n):
    context(c)
    boolean(c, n.cond, "TK2013", "R-RX-14")
    interval(c, n.interval)
    return Ann(BOOL)


def timed(c, n):
    context(c)
    interval(c, n.interval)
    return Ann(BOOL)


def blink(c, n):
    context(c)
    interval(c, n.on)
    if n.off is not None:
        interval(c, n.off)
    return Ann(BOOL)


def no_modifier(n):
    """A modifier anywhere inside the operand of a reactive expression."""
    if any(isinstance(x, X.Control) for x in S.walk(n)):
        raise Reject("TK2091", "R-RX-07")


def hold(c, n):
    context(c)
    no_modifier(n.input)
    boolean(c, n.input, "TK2013", "R-RX-14")
    interval(c, n.interval)
    return Ann(BOOL)


def repeat(c, n):
    context(c)
    no_modifier(n.source)
    boolean(c, n.source, "TK2013", "R-RX-14")
    if X.finite(n.source):
        raise Reject("TK2094", "R-RX-05")
    a = c.expr(n.count)
    if not is_int(a.type) or a.const is None or not 0 <= a.const <= 2147483647:
        raise Reject("TK2095", "R-RX-05")
    return Ann(BOOL)


def then(c, n):
    context(c)
    for k, p in enumerate(n.phases):
        no_modifier(p)
        c.expr(p)
        if not reactive(p):
            raise Reject("TK2090", "R-RX-06")
        if k + 1 < len(n.phases) and not X.finite(p):
            raise Reject("TK2099", "R-RX-06")
    return Ann(BOOL)


def control(c, n):
    context(c)
    no_modifier(n.operand)
    c.expr(n.operand)
    if not reactive(n.operand):
        raise Reject("TK2090", "R-RX-07")
    if n.triggered is not None and n.during is not None:
        raise Reject("TK2092", "R-RX-09")
    if n.triggered is not None:
        a = c.expr(n.triggered)
        if not X.event(n.triggered):
            raise Reject("TK2089" if a.type == BOOL else "MODEL", "R-RX-08")
    for x in (n.until, n.during):
        if x is not None:
            boolean(c, x, "TK2013", "R-RX-14")
    return Ann(BOOL)


def cycle(c, n):
    return Ann({"Now": TIME, "Delta": TIME, "Count": UINT, "First": BOOL, "first": BOOL}[n.prop])


def elapsed(c, n):
    if c.expr(n.start).type != TIME:
        raise Reject("TK2001", "R-RX-13")
    return Ann(TIME)


def signal(c, s):
    if not isinstance(s.value, X.NODES + (X.Control,)):
        c.expr(s.value)
        raise Reject("TK2100", "R-RX-11")
    c.expr(s.value)
    c.declare(s.name, BOOL, "signal")


def signal_prop(c, n):
    if not any(s.get(n.name, (None, None))[1] == "signal" for s in c.scopes):
        raise Reject("MODEL", "R-RX-11")
    return Ann(BOOL)


def once(c, s):
    context(c)
    c.block(s.body)


def on(c, s):
    e = s.event
    if isinstance(e, X.Repeat):
        if not X.event(e.source):
            c.expr(e)
            raise Reject("TK2096", "R-RX-10")
    elif not (isinstance(e, X.TIMERS) or isinstance(e, X.Sample) and e.kind in X.EDGES):
        raise Reject("MODEL", "R-RX-10")            # another header is a syntax error
    c.expr(e)
    c.block(s.body)


EXPR.update({X.Sample: sample, X.Duration: duration, X.After: after, X.Every: timed, X.Pulse: timed, X.Delay: timed,
             X.Blink: blink, X.Hold: hold, X.Repeat: repeat, X.Then: then, X.Control: control, X.CycleProp: cycle,
             X.Elapsed: elapsed, X.SignalProp: signal_prop})
STMT.update({X.Signal: signal, X.Once: once, X.On: on})
