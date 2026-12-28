"""Typing rules of ranges, membership, array bounds and saturated arithmetic, written from the specification."""
from ..ast import bounds as A
from ..ast.types import (BOOL, INT, TIME, ArrT, is_bits, is_enum, is_int, is_num, is_real, is_scalar, is_str,
                         is_temporal, parse)
from ..semantics import bounds as S
from .scalars import EXPR, Ann, Reject, common, implicit, not_implicit
from .times import meet

REF = "docs-web/src/content/docs/reference"
ZAK = "TaktCompiler/docs/language-constructs/basics.md"

RULES = {
    "R-CHAIN-01": (f"{ZAK}#L45", "every neighbouring pair of a chain follows the rules of a comparison (TK2002)"),
    "R-CHAIN-02": (f"{ZAK}#L45", "a chain of constants is folded (not modelled)"),
    "R-IN-01": (f"{ZAK}#L46", "x in lo..hi needs a common ordered type (TK2051); not modelled when the pairs with x "
                              "have different common types"),
    "R-IN-02": (f"{ZAK}#L46", "reversed constant bounds are TK2052"),
    "R-IN-03": (f"{ZAK}#L47", "x in [...]: x is a scalar or a string (TK2053), every item compares with it by =="),
    "R-IN-04": (f"{ZAK}#L47", "x in array: an array of scalars or strings (TK2064) comparable with x"),
    "R-ARR-03": (f"{REF}/pole.md", "as many indices as dimensions (TK2031), a constant one inside its bounds (TK2018)"),
    "R-ARR-04": (f"{ZAK}#L56", "the properties of an array (another type has none, TK1007) are int constants; the "
                              "dimension is inside 0..Rank-1 "
                               "(TK2070); LowerBound and UpperBound need one dimension"),
    "R-SAT-01": (f"{ZAK}#L55", "saturatingAdd and saturatingSub have the type of the first argument, an integer or time "
                               "(else TK2067), the second one converts to it implicitly"),
    "R-TYPE-01": (f"{REF}/skalarni-typy.md", "MinValue and MaxValue are constants of the type, BitCount of int"),
}


def pair(a, b, ordered):
    """The type in which the operands of a comparison meet; Reject TK2002 without one."""
    if is_temporal(a.type) or is_temporal(b.type):
        t = meet(a.type, b.type)
        if t is None:
            raise Reject("TK2002", "R-TIME-04")
        return t
    if a.type == BOOL or b.type == BOOL or is_bits(a.type) or is_bits(b.type):
        if ordered or (a.type == BOOL) != (b.type == BOOL):
            raise Reject("TK2002", "R-CMP-01")
        return BOOL if a.type == BOOL else common(a, b)
    if is_str(a.type) and is_str(b.type) or is_enum(a.type) and a.type == b.type:
        return a.type
    if is_num(a.type) and is_num(b.type):
        return common(a, b)
    raise Reject("TK2002", "R-CMP-01")


def constant(*anns):
    return all(a.const is not None for a in anns)


def chain(c, n):
    anns = [c.expr(x) for x in n.operands]
    for a, b in zip(anns, anns[1:]):
        pair(a, b, True)
    if any(constant(a, b) for a, b in zip(anns, anns[1:])):
        raise Reject("MODEL", "R-CHAIN-02")
    return Ann(BOOL)


def in_range(c, n):
    x, lo, hi = c.expr(n.value), c.expr(n.lo), c.expr(n.hi)
    types = [a.type for a in (x, lo, hi)]
    try:
        t, u = pair(x, lo, True), pair(x, hi, True)
    except Reject:
        if all(is_num(t) for t in types):
            raise Reject("MODEL", "R-IN-01")                # another type may be common to all three
        raise Reject("TK2051", "R-IN-01")
    if not is_str(t) and t != u:
        raise Reject("MODEL", "R-IN-01")
    if constant(lo, hi):
        if is_str(t):
            raise Reject("MODEL", "R-IN-02")
        a, b = c.const_in(lo, t), c.const_in(hi, t)
        if a != a or b != b:
            raise Reject("MODEL", "R-IN-02")
        if a > b:
            raise Reject("TK2052", "R-IN-02")
        if constant(x):
            raise Reject("MODEL", "R-IN-01")
    return Ann(BOOL)


def in_list(c, n):
    x = c.expr(n.value)
    if not is_scalar(x.type):
        raise Reject("TK2053", "R-IN-03")
    items = [c.expr(i) for i in n.items]
    for i in items:
        pair(x, i, False)
    if constant(x):
        raise Reject("MODEL", "R-IN-03")
    return Ann(BOOL)


def in_array(c, n):
    x = c.expr(n.value)
    if not is_scalar(x.type):
        raise Reject("TK2053", "R-IN-03")
    t = c.place(n.array).type
    if not isinstance(t, ArrT) or not is_scalar(t.elem):
        raise Reject("TK2064", "R-IN-04")
    pair(x, Ann(t.elem), False)
    return Ann(BOOL)


def index_n(c, n):
    from .structs import base
    t = base(c, n.base).type
    if not isinstance(t, ArrT):
        raise Reject("TK2017", "R-ARR-01")
    return check_indices(c, t, n.indices)


def check_indices(c, t, indices):
    anns = [c.expr(i) for i in indices]
    if len(indices) != (1 if t.n is None else len(t.dims)):
        raise Reject("TK2031", "R-ARR-03")
    if any(not is_int(a.type) for a in anns):
        raise Reject("TK2020", "R-ARR-01")
    if t.n is not None and any(a.const is not None and not lo <= a.const <= hi for a, (lo, hi) in zip(anns, t.dims)):
        raise Reject("TK2018", "R-ARR-01")
    return Ann(t.elem)


def arr_prop(c, n):
    if getattr(c, "agg", None) is not None:
        raise Reject("MODEL", "R-ARR-04")                   # inside an aggregate a.X is a projection of the elements
    t = c.place(n.base).type
    if not isinstance(t, ArrT) and not (is_str(t) and n.prop == "Length"):
        raise Reject("TK1007", "R-ARR-04")
    if not isinstance(t, ArrT) or t.n is None:
        raise Reject("MODEL", "R-ARR-04")
    if n.dim is None:
        if n.prop == "Length":
            return Ann(INT, t.n)
        if n.prop == "Rank":
            return Ann(INT, len(t.dims))
        if len(t.dims) != 1:
            raise Reject("MODEL", "R-ARR-04")
        return Ann(INT, t.dims[0][n.prop == "UpperBound"])
    if not 0 <= n.dim < len(t.dims):
        raise Reject("TK2070", "R-ARR-04")
    lo, hi = t.dims[n.dim]
    return Ann(INT, {"GetLength": hi - lo + 1, "GetLowerBound": lo, "GetUpperBound": hi}[n.prop])


def saturate(c, n):
    x, y = c.expr(n.x), c.expr(n.y)
    if not is_int(x.type) and x.type != TIME:
        raise Reject("TK2067", "R-SAT-01")
    if not implicit(y.type, y.const, x.type):
        raise not_implicit(y.type, y.const, x.type, "R-SAT-01")
    return Ann(x.type, S.saturate(n.fn, x.const, y.const, x.type) if constant(x, y) else None)


def type_const(c, n):
    t = parse(n.type)
    if t == BOOL or n.which == "BitCount" and is_real(t):
        raise Reject("MODEL", "R-TYPE-01")
    return Ann(INT if n.which == "BitCount" else t, S.type_const(t, n.which))


EXPR.update({A.Chain: chain, A.InRange: in_range, A.InList: in_list, A.InArray: in_array, A.IndexN: index_n,
             A.ArrProp: arr_prop, A.Saturate: saturate, A.TypeConst: type_const})
