"""Typing rules of fragment 2 (float, double, NaN and infinities), written from the specification."""
import math

from ..ast import reals as A
from ..ast.types import BOOL, DOUBLE, FLOAT, INT, is_int, is_real
from ..semantics import reals as S
from .scalars import EXPR, Ann, Reject, implicit, not_implicit

REF = "docs-web/src/content/docs/reference"
DD = "TaktCompiler/docs/design-decisions.md"

RULES = {
    "R-RLIT-01": (f"{REF}/cela-cisla.md", "a decimal literal is float if it fits REAL, else double"),
    "R-RLIT-02": (f"{REF}/konverze.md", "an integer constant converts to float only when REAL represents it exactly"),
    "R-RCONV-01": (f"{REF}/konverze.md", "integers widen to float and double along the table, int and uint only to double, "
                                 "float to double"),
    "R-RCONV-02": (f"{REF}/konverze.md", "the common type of two numbers is one of them (int and float have none: TK2002)"),
    "R-RCONV-03": (f"{REF}/konverze.md", "explicit conversions between integers and reals in both directions"),
    "R-RCONV-04": (f"{REF}/konverze.md", "a constant real converted to an integer is truncated; outside the target TK2004"),
    "R-ROP-01": (f"{REF}/skalarni-typy.md", "% and the bitwise operators are not defined for float and double (TK2002)"),
    "R-RFOLD-01": (f"{REF}/skalarni-typy.md", "constants fold in the precision of the target type (not modelled: Valid mode does "
                                 "not combine two real constants)"),
    "R-RASG-01": (f"{REF}/prikazy-prirazeni.md", "a compound assignment with a real result stores it only by an implicit "
                                "conversion (f += d is TK2001)"),
    "R-RCONST-01": (f"{REF}/skalarni-typy.md", "float.NaN, PositiveInfinity and NegativeInfinity are constants of the type"),
    "R-RPROP-01": (f"{REF}/skalarni-typy.md", "IsNaN, IsFinite and IsInfinity are bool properties of a real value"),
    "R-RMATH-01": (f"{REF}/vestavene-funkce.md", "abs and sqrt take one float or double and give its type"),
    "R-RMATH-02": (f"{REF}/vestavene-funkce.md", "abs of uint, byte or ushort is TK2067"),
    "R-RMATH-03": (f"{DD}#D-072", "abs and sqrt of a constant fold only when the argument and the result are finite; "
                                  "NaN or an infinity is computed at run time, so the call is not a constant"),
    "R-CLAMP-01": (f"{REF}/vestavene-funkce.md", "clamp(x, lo, hi) has the type of x; lo and hi convert to it implicitly"),
    "R-CLAMP-02": (f"{REF}/vestavene-funkce.md", "reversed constant bounds of clamp are TK2069"),
    "R-RDIV-01": (f"{REF}/vyrazy-operatori.md", "real division by a constant zero is accepted (TK2022 only for integers); the value is "
                               "defined by the target as at run time (decided 17. 12. 2026, formerly GAP-RDIV-CONST0)"),
}


def lit(c, n):
    v = float(n.text)
    if math.isfinite(S.f32(v)):
        return Ann(FLOAT, S.f32(v), n.text)
    return Ann(DOUBLE, v, n.text)


def special(c, n):
    t = FLOAT if n.type == "float" else DOUBLE
    return Ann(t, S.SPECIAL[n.which])


def prop(c, n):
    a = c.expr(n.operand)
    if not is_real(a.type):
        raise Reject("TK1007", "R-RPROP-01")                       # no such member (docs/diagnostics.md)
    return Ann(BOOL, None if a.const is None else int(S.prop(n.prop, c.const_in(a, a.type))))


def int_fn(c, n, args):
    """abs and clamp of integers"""
    x = args[0]
    t = x.type
    if n.fn == "sqrt" or len(args) != (1 if n.fn == "abs" else 3):
        raise Reject("MODEL", "R-RMATH-01")                         # sqrt of an integer converts it to float
    if n.fn == "abs":
        if not t.signed:
            raise Reject("TK2067", "R-RMATH-01")
        if x.const is not None:
            raise Reject("MODEL", "R-RMATH-01")
        return Ann(INT)
    lo, hi = args[1:]
    for b in (lo, hi):
        if not implicit(b.type, b.const, t):
            raise not_implicit(b.type, b.const, t, "R-CLAMP-01")
    if lo.const is not None and hi.const is not None and lo.const > hi.const:
        raise Reject("TK2069", "R-CLAMP-02")
    if all(a.const is not None for a in args):
        return Ann(t, min(max(x.const, lo.const), hi.const))
    return Ann(t)


def mathfn(c, n):
    args = [c.expr(x) for x in n.args]
    x = args[0]
    if n.fn == "abs" and is_int(x.type) and not x.type.signed:
        raise Reject("TK2067", "R-RMATH-02")
    if is_int(x.type):
        return int_fn(c, n, args)
    if not is_real(x.type):
        raise Reject("TK2067", "R-RMATH-01")
    t = x.type
    if n.fn in ("abs", "sqrt"):
        if len(args) != 1:
            raise Reject("TK4006", "R-RMATH-01")
        if x.const is None:
            return Ann(t)
        v = c.const_in(x, t)
        if not math.isfinite(v):
            return Ann(t)                                           # R-RMATH-03: computed by the PLC
        r = S.rabs(v, t) if n.fn == "abs" else S.rsqrt(v, t)
        return Ann(t, r if math.isfinite(r) else None)              # R-RMATH-03: a NaN result is computed by the PLC
    if len(args) != 3:
        raise Reject("TK4006", "R-CLAMP-01")
    lo, hi = args[1], args[2]
    for b in (lo, hi):
        if not implicit(b.type, b.const, t):
            raise not_implicit(b.type, b.const, t, "R-CLAMP-01")
    if lo.const is not None and hi.const is not None:
        a, b = c.const_in(lo, t), c.const_in(hi, t)
        if math.isnan(a) or math.isnan(b):
            raise Reject("MODEL", "R-CLAMP-02")
        if not a <= b:
            raise Reject("TK2069", "R-CLAMP-02")
    if all(a.const is not None for a in args):
        return Ann(t, S.clamp(*[c.const_in(a, t) for a in args]))
    return Ann(t)


EXPR.update({A.RealLit: lit, A.Special: special, A.RealProp: prop, A.MathFn: mathfn})
