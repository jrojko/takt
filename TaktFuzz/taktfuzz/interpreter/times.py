"""Interpreter of dates and times. The operators and conversions are called from the core (`interpreter.scalars`)."""
from ..ast import times as A
from ..ast.types import DATE, is_date, is_int
from ..semantics import scalars as S
from ..semantics import times as ST
from .scalars import EVAL, TD, Discard


def lit(it, n):
    it.feat(n, f"TimeLit:{n.type}")
    return it.ann[n.nid].const, frozenset({n.nid})


def in_calendar(v):
    """The behaviour outside the years 1..9999 is not specified."""
    if v is not TD and not ST.in_calendar(v):
        raise Discard("a date outside the calendar")
    return v


def whole(it, n, v):
    """An integer operand as a signed or unsigned 32-bit number."""
    return S.conv(v, it.type_of(n)) if is_int(it.type_of(n)) else v


def operate(it, node, op, x, y, a, b, t):
    """a op b with the types a, b and the result type t."""
    calendar = is_date(a) + is_date(b)
    kinds = "*".join(("int" if is_int(u) else u.name) for u in (a, b))
    it.feat(node, f"Time:{op}:{kinds}")
    it.step(node, ("S-TIME-01", "S-TIME-02", "S-TIME-03")[calendar])
    if TD in (x, y):
        return TD
    r = ST.run(op, x, y, calendar)
    if r is TD:
        it.feat(node, f"Time:{op}:{kinds}:target-defined")
        if y == -1:
            it.feat(node, S.PLATFORM_DIV_OVF)
        return TD
    if r != ST.exact(op, x, y, 0):
        it.feat(node, f"Time:{op}:{kinds}:{'limited' if calendar else 'wrapped'}")
    return in_calendar(r) if is_date(t) else r


def binary(it, n, x, y):
    x, y = (v if v is TD else whole(it, m, v) for m, v in ((n.left, x), (n.right, y)))
    return operate(it, n, n.op, x, y, it.type_of(n.left), it.type_of(n.right), it.type_of(n))


def compound(it, s, old, v):
    t = it.type_of(s.target)
    v = v if v is TD else whole(it, s.value, v)
    return operate(it, s, s.op, old, v, t, it.type_of(s.value), t)


def convert(it, n, v):
    s, t = it.type_of(n.operand), it.type_of(n)
    if v is TD:
        return TD
    v = whole(it, n.operand, v)
    if is_int(t) and is_date(s):
        it.step(n, "S-TCONV-02")
        r = ST.seconds(v, t)
        if r is TD:
            it.feat(n, f"Convert:{s}->{t}:target-defined")
        return r
    if is_date(t):
        it.step(n, "S-TCONV-03")
        v = v * 1000 if is_int(s) else v
        return in_calendar(ST.midnight(v) if t == DATE else v)
    it.step(n, "S-TCONV-01")
    return v % ST.DAY if is_date(s) else S.wrap(v, t)


def prop(it, n):
    v, taint = it.eval(n.operand)
    kind = it.type_of(n.operand).name
    it.step(n, "S-TPROP-03" if kind == "time" else "S-TPROP-01" if n.prop in ("Year", "Month", "Day", "DayOfWeek")
            else "S-TPROP-02")
    it.feat(n, f"TimeProp:{kind}.{n.prop}")
    if v is not TD and v < 0:
        it.feat(n, f"TimeProp:{kind}.{n.prop}:negative")
    return (TD if v is TD else ST.prop(n.prop, v, kind)), taint | {n.nid}


def make(it, n):
    taint, args = frozenset({n.nid}), []
    for x in n.args:
        v, tv = it.eval(x)
        args.append(v if v is TD else whole(it, x, v))
        taint |= tv
    it.step(n, "S-MAKE-01")
    if TD in args:
        return TD, taint
    v = ST.make(n.type, args)
    it.feat(n, f"MakeTime:{n.type}:{'constant' if it.ann[n.nid].const is not None else 'invalid' if v is None else 'valid'}")
    return v or 0, taint


EVAL.update({A.TimeLit: lit, A.TimeProp: prop, A.MakeTime: make})
