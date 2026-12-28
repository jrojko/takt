"""Typing rules of dates and times, written from the specification. The core of the checker (`rules.scalars`) calls
the functions of the operators and conversions here when an operand has one of these types."""
from ..ast import times as A
from ..ast.types import DATE, DOUBLE, DT, INT, TIME, TOD, UINT, is_date, is_int, is_num, is_temporal
from ..semantics import times as S
from .scalars import EXPR, Ann, Reject, implicit, not_implicit

REF = "docs-web/src/content/docs/reference"
CAS = "TaktCompiler/docs/language-constructs/date-and-time.md"

RULES = {
    "R-TLIT-01": (f"{REF}/cela-cisla.md", "a literal of time is at most 2147483647ms (TK0007), one more after unary minus"),
    "R-TIME-01": (f"{REF}/datum-a-cas.md", "time +- time, tod +- time, time + tod, tod - tod, time * integer, integer * time, "
                                "time / integer; every other operator with a time or tod is TK2002"),
    "R-TIME-02": (f"{REF}/datum-a-cas.md", "date or dt +- time and time + date or dt give dt, a difference of two of them time; "
                                "every other operator is TK2002"),
    "R-TIME-03": (f"{REF}/datum-a-cas.md", "a constant expression of time or tod outside its range is TK2004"),
    "R-TIME-04": (f"{REF}/datum-a-cas.md", "values of one type compare, and a date with a dt; else TK2002"),
    "R-TIME-05": (f"{REF}/vyrazy-operatori.md", "unary minus takes a time (else TK2003)"),
    "R-TIME-06": (f"{REF}/prikazy-prirazeni.md", "a compound assignment follows the operator; date += time, a division by a constant zero "
                                "and a uint as the integer (TK2001, it needs a cast to int) are "
                                "not modelled"),
    "R-TCONV-01": (f"{REF}/konverze.md", "time and tod convert to integers and back and to each other; a constant outside the "
                                 "target is TK2004"),
    "R-TCONV-02": (f"{REF}/konverze.md", "date and dt convert to integers and back, dt to date and tod; narrow integers and "
                                 "constants between two seconds are not modelled"),
    "R-TCONV-03": (f"{REF}/konverze.md", "reals with these types, date to tod and tod to date or dt are TK2023; pairs the "
                                 "table does not name are not modelled"),
    "R-TPROP-01": (f"{REF}/datum-a-cas.md", "the properties of each of the four types; another name or type is TK1007"),
    "R-MAKE-01": (f"{REF}/datum-a-cas.md", "date takes 3, tod 3 or 4, dt 6 or 7 numbers (TK2109) that convert to int (TK2001)"),
    "R-MAKE-02": (f"{REF}/datum-a-cas.md", "an invalid constant part is TK0010, also next to run-time ones"),
}

CALENDAR = {"Year": INT, "Month": INT, "Day": INT, "DayOfWeek": INT}
CLOCK = {"Hour": INT, "Minute": INT, "Second": INT, "Millisecond": INT}
PROPS = {"time": {"TotalMilliseconds": INT, "TotalSeconds": DOUBLE, "TotalMinutes": DOUBLE, "TotalHours": DOUBLE,
                  "TotalDays": DOUBLE},
         "tod": CLOCK, "date": CALENDAR, "dt": {**CALENDAR, **CLOCK, "Date": DATE, "TimeOfDay": TOD}}
COUNTS = {"date": (3,), "tod": (3, 4), "dt": (6, 7)}
PARTS = {"date": ((1, 9999), (1, 12), (1, 31)), "tod": ((0, 23), (0, 59), (0, 59), (0, 999))}
PARTS["dt"] = PARTS["date"] + PARTS["tod"]


def lit(c, n):
    if n.type == "time" and n.value > TIME.hi:
        raise Reject("TK0007", "R-TLIT-01")
    return Ann({"time": TIME, "tod": TOD, "date": DATE, "dt": DT}[n.type], n.value)


def neg(c, n):
    """Unary minus of the operand, whose annotation is made here, or None for an operand of another type."""
    if isinstance(n.operand, A.TimeLit) and n.operand.type == "time" and n.operand.value == TIME.hi + 1:
        c.ann[n.operand.nid] = Ann(TIME, n.operand.value)
        return Ann(TIME, TIME.lo)
    a = c.expr(n.operand)
    if not is_temporal(a.type):
        return None
    if a.type != TIME:
        raise Reject("TK2003", "R-TIME-05")
    return checked(TIME, None if a.const is None else -a.const)


def checked(t, const):
    if const is not None and is_date(t) and not S.in_calendar(const):
        raise Reject("MODEL", "R-TIME-03")
    if const is not None and not is_date(t) and not t.fits(const):
        raise Reject("TK2004", "R-TIME-03")
    return Ann(t, const)


def result(op, a, b):
    """The type of `a op b`, or None."""
    if is_date(a) or is_date(b):
        if op == "-" and is_date(a) and is_date(b):
            return TIME
        if op in "+-" and is_date(a) and b == TIME or op == "+" and a == TIME and is_date(b):
            return DT
        return None
    if a == TIME and b == TIME:
        return TIME if op in "+-" else None
    if a == TOD and b == TIME:
        return TOD if op in "+-" else None
    if a == TIME and b == TOD:
        return TOD if op == "+" else None
    if a == TOD and b == TOD:
        return TIME if op == "-" else None
    if a == TIME and is_int(b):
        return TIME if op in "*/" else None
    return TIME if is_int(a) and b == TIME and op == "*" else None


def binary(op, a, b):
    t = result(op, a.type, b.type) if op in ("+", "-", "*", "/") else None
    if t is None:
        raise Reject("TK2002", "R-TIME-02" if is_date(a.type) or is_date(b.type) else "R-TIME-01")
    if UINT in (a.type, b.type) or op == "/" and b.const == 0:
        raise Reject("MODEL", "R-TIME-06")
    const = None
    if a.const is not None and b.const is not None:
        const = S.exact(op, a.const, b.const, is_date(a.type) + is_date(b.type))
    return checked(t, const)


def compound(op, t, v):
    r = binary(op, t, v).type
    if r != t.type:
        raise Reject("MODEL", "R-TIME-06")


def meet(a, b):
    """The type in which two of these types compare or meet in ?:, or None."""
    if a == b:
        return a
    return DT if is_date(a) and is_date(b) else None


def convert(a, t):
    s = a.type
    if is_num(s) and not is_int(s) or is_num(t) and not is_int(t):
        raise Reject("TK2023", "R-TCONV-03")
    if s == DATE and t == TOD or s == TOD and is_date(t):
        raise Reject("TK2023", "R-TCONV-03")
    if s == t or not (is_int(s) or is_temporal(s)) or not (is_int(t) or is_temporal(t)) \
            or s == TIME and is_date(t) or is_date(s) and t == TIME:
        raise Reject("MODEL", "R-TCONV-03")
    if is_date(s) and is_int(t):
        if t.bits < 32:
            raise Reject("MODEL", "R-TCONV-02")
        if a.const is None:
            return Ann(t)
        if a.const % 1000 == 500:
            raise Reject("MODEL", "R-TCONV-02")
        v = S.seconds(a.const, t)
        if v is S.TARGET_DEFINED:
            raise Reject("TK2004", "R-TCONV-01")
        return Ann(t, v)
    if a.const is None:
        return Ann(t)
    if is_date(t):
        v = a.const * 1000 if is_int(s) else a.const
        return Ann(t, S.midnight(v) if t == DATE else v)
    if is_date(s):
        return Ann(t, a.const % S.DAY)                              # dt to tod
    if not t.fits(a.const):
        raise Reject("TK2004", "R-TCONV-01")
    return Ann(t, a.const)


def prop(c, n):
    a = c.expr(n.operand)
    t = PROPS.get(a.type.name if is_temporal(a.type) else "", {}).get(n.prop)
    if t is None:
        raise Reject("TK1007", "R-TPROP-01")
    return Ann(t, None if a.const is None else S.prop(n.prop, a.const, a.type.name))


def make(c, n):
    args = [c.expr(x) for x in n.args]
    if len(args) == 1:
        raise Reject("MODEL", "R-MAKE-01")                          # T(x) is the old conversion (TK2024)
    if len(args) not in COUNTS[n.type]:
        raise Reject("TK2109", "R-MAKE-01")
    for a in args:
        if not implicit(a.type, a.const, INT):
            raise not_implicit(a.type, a.const, INT, "R-MAKE-01")
    values = [a.const for a in args]
    if any(v is not None and not lo <= v <= hi for v, (lo, hi) in zip(values, PARTS[n.type])):
        raise Reject("TK0010", "R-MAKE-02")
    if n.type != "tod" and values[1] is not None and values[2] is not None:
        y = 2000 if values[0] is None else values[0]                # any year may be a leap one
        if S.from_date(y, values[1], values[2]) is None:
            raise Reject("TK0010", "R-MAKE-02")
    t = {"date": DATE, "tod": TOD, "dt": DT}[n.type]
    return Ann(t, None if None in values else S.make(n.type, values))


EXPR.update({A.TimeLit: lit, A.TimeProp: prop, A.MakeTime: make})
