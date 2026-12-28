"""Printer of dates and times."""
from ..ast import times as A
from ..semantics.times import DAY, to_date
from .scalars import EXPR

UNITS = (("d", DAY), ("h", 3600000), ("m", 60000), ("s", 1000), ("ms", 1))


def decimal(v, unit):
    """v / unit with at most three decimal places as text, or None."""
    if v * 1000 % unit:
        return None
    q = v * 1000 // unit
    text = f"{q // 1000}.{q % 1000:03}".rstrip("0")
    return text + "0" if text.endswith(".") else text


def interval(v, style):
    """The texts of a time: 90061001ms, 1d1h1m1s1ms, 1d_1h_1min_1s_1ms, 1.5h, 1m30.5s, 1_500ms"""
    if style == 1 or style == 2:
        parts, rest = [], v
        for name, unit in UNITS:
            if rest >= unit:
                parts.append(f"{rest // unit}{'min' if style == 2 and name == 'm' else name}")
                rest %= unit
        if parts:
            return ("_" if style == 2 else "").join(parts)
    if style == 3:
        for name, unit in UNITS[:4]:
            text = decimal(v, unit) if v >= unit else None
            if text is not None:
                return text + name
    if style == 4 and v >= 60000:
        text = decimal(v % 60000, 1000)
        return f"{v // 60000}m{text}s"
    if style == 5 and v >= 1000:
        return f"{v:_}ms"
    return f"{v}ms"


def clock(v, style):
    """22:00, 22:00:00, 22:00:00.500, 22:00:00.5"""
    h, m, s, ms = v // 3600000, v // 60000 % 60, v // 1000 % 60, v % 1000
    out = f"{h:02}:{m:02}"
    if s or ms or style % 2:
        out += f":{s:02}"
    if ms:
        out += f".{ms:03}" if style % 2 else f".{ms:03}".rstrip("0")
    return out


def day(v):
    return "{:04}-{:02}-{:02}".format(*to_date(v))


def literal(kind, v, style):
    if kind == "time":
        return interval(v, style)
    if kind == "tod":
        return "@" + clock(v, style)
    return "@" + day(v) + ("" if kind == "date" else "T" + clock(v % DAY, style))


def constant(kind, v):
    """An initializer; the style follows from the value."""
    if kind == "tod" and not 0 <= v < DAY:                      # no literal has this value
        return f"(tod)({v})"
    return "-" + literal(kind, -v, 0) if kind == "time" and v < 0 else literal(kind, v, v // 500 % 6)


def lit(p, n):
    return literal(n.type, n.value, n.style)


def prop(p, n):
    text = p.expr(n.operand)
    if isinstance(n.operand, A.TimeLit) and n.operand.type in ("tod", "dt"):
        text = f"({text})"
    return f"{text}.{n.prop}"


def make(p, n):
    return f"{n.type}({', '.join(p.whole(x) for x in n.args)})"


EXPR.update({A.TimeLit: lit, A.TimeProp: prop, A.MakeTime: make})
