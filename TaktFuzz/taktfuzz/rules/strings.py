"""Typing rules of fragment 3 (strings string[N]), written from the specification.

Concatenation `+`, comparison and `+=` of strings are checked by the core (`scalars`) under the rule ids below.
"""
from dataclasses import fields as dc_fields

from ..ast import scalars as AS
from ..ast import strings as A
from ..ast.flow import SwitchExpr
from ..ast.jsons import JsonRead
from ..ast.scalars import Node
from ..ast.types import BOOL, INT, StrT, is_bits, is_enum, is_int, is_real, is_str, is_temporal, is_tracked
from ..semantics import strings as S
from .scalars import EXPR, Ann, Reject

REF = "docs-web/src/content/docs/reference"
STR = "TaktCompiler/docs/language-constructs/strings.md"

STRING = StrT(S.MAX)        # every string expression is string[255] (3.5, X04)

RULES = {
    "R-STR-01": (f"{REF}/retezce.md", "+ joins two strings into string[255]; a string and another type is TK2002"),
    "R-STR-02": (f"{REF}/retezce.md", "strings of different capacities are compatible as values (a store truncates)"),
    "R-STR-03": (f"{REF}/retezce.md", "the only compound assignment of a string is += with a string"),
    "R-STR-04": (f"{REF}/retezce.md", "== != < <= > >= compare two strings by bytes; of two constants it is a constant "
                               "expression (D-113)"),
    "R-STR-05": (f"{REF}/retezce.md", "positions and counts of the methods are integers of any type; a negative constant "
                               "is TK2071"),
    "R-STR-06": (f"{REF}/retezce.md", "IndexOf is int, Contains, StartsWith, EndsWith are bool, the other methods give "
                               "string[255]; the searched and inserted texts are strings"),
    "R-STR-07": (f"{REF}/retezce.md", "Length, Capacity, FreeSpace are int, IsEmpty and IsFull bool (Capacity and the "
                               "properties derived from it are generated on fields only)"),
    "R-STR-08": (f"{REF}/retezce.md", "a method or property over constants is a constant"),
    "R-STR-09": (f"{STR}#X30", "Truncated is a bool of a tracked string (generated on tracked fields only; on a "
                               "plain string it is a diagnostic)"),
    "R-INTERP-01": (f"{STR}#X04", "holes take strings, bool, integers and enums; the result is string[255]; with constant "
                                  "string, bool and integer holes it is a constant"),
    "R-INTERP-03": (f"{STR}#X04", "a hole may contain string literals and one level of nested braces: no switch "
                                  "expression inside another one, nor with a template inside a template; a quote or a brace "
                                  "in a literal of a nested template is TK0016"),
    "R-INTERP-02": (f"{STR}#X04", "a real hole without a format prints SCNV, which the target defines (not "
                                  "generated)"),
    "R-FMT-01": (f"{STR}#X06", "F0-F9 only for float and double, D1-D9 only for integers (TK2073); bool has none"),
}

ARITY = {"IndexOf": "s", "Contains": "s", "StartsWith": "s", "EndsWith": "s", "Left": "i", "Right": "i",
         "Substring": "ii", "Insert": "is", "Remove": "ii", "Replace": "iis"}


def concat(a, b):
    """R-STR-01: annotation of a + b where one operand is a string (called by the core)."""
    if not (is_str(a.type) and is_str(b.type)):
        raise Reject("TK2002", "R-STR-01")
    const = None
    if a.const is not None and b.const is not None and len(a.const + b.const) <= S.MAX:
        const = a.const + b.const
    return Ann(STRING, const)


def hole_kind(t):
    if is_str(t):
        return "str"
    if t == BOOL:
        return "bool"
    if is_int(t):
        return "int"
    if is_real(t):
        return "real"
    if is_enum(t):
        return "enum"
    if is_bits(t) or is_temporal(t):
        raise Reject("MODEL", "R-INTERP-01")                # accepted by the language, not modelled
    raise Reject("TK2072", "R-INTERP-01")


def nesting(n, kind):
    """How many nodes of the kind stand inside one another."""
    inner = max((nesting(x, kind) for f in dc_fields(n) for v in [getattr(n, f.name)]
                 for x in (v if isinstance(v, tuple) else (v,)) if isinstance(x, Node)), default=0)
    return inner + isinstance(n, kind)


def nested_quote(n):
    """A quote or a brace in a literal of a template inside a hole: TK0016 (decided 24. 12. 2026, formerly GAP-HOLE-01)."""
    return any(set(x.value) & set('"{}') for t in AS.walk(n) if isinstance(t, A.Interp) for h in t.holes
               for x in AS.walk(h.expr) if isinstance(x, A.StrLit))


def checked_hole(c, h):
    """(kind, constant value or None) of a hole of a text."""
    a = c.expr(h.expr)
    kind = hole_kind(a.type)
    if h.fmt.startswith("F") and kind != "real" or h.fmt.startswith("D") and kind != "int" or kind == "bool" and h.fmt:
        raise Reject("TK2073", "R-FMT-01")
    if kind == "real" and not h.fmt:
        raise Reject("MODEL", "R-INTERP-02")
    return kind, a.const


def interp(c, n):
    parts, const, enums = [], True, False
    for h in n.holes:
        c.expr(h.expr)
        switches = nesting(h.expr, SwitchExpr)                  # with a mapping the only expression written with { }
        if switches > 1 or switches and nesting(h.expr, A.Interp) > 1 or nesting(h.expr, A.Template) \
                or nesting(h.expr, JsonRead):
            raise Reject("MODEL", "R-INTERP-03")
        if nested_quote(h.expr):
            raise Reject("TK0016", "R-INTERP-03")
        kind, value = checked_hole(c, h)
        if value is None or kind == "real":                     # reals are formatted at run time (X04)
            const = False
            continue
        enums |= kind == "enum"
        parts.append(h.pre + S.hole(value, kind, h.fmt))
    if const and enums:
        raise Reject("MODEL", "R-INTERP-01")                    # whether a constant enum folds is not specified
    if const:
        value = "".join(parts) + n.post
        return Ann(STRING, value if len(value) <= S.MAX else None)
    return Ann(STRING)


def method(c, n):
    s = c.expr(n.recv)
    if not is_str(s.type):
        raise Reject("TK1007", "R-STR-06")
    kinds = ARITY[n.method]
    if len(n.args) != len(kinds):
        raise Reject("TK4006", "R-STR-06")
    args = []
    for x, k in zip(n.args, kinds):
        a = c.expr(x)
        if k == "s" and not is_str(a.type):
            raise Reject("TK2001", "R-STR-06")
        if k == "i":
            if not is_int(a.type):
                raise Reject("TK2001", "R-STR-05")
            if a.const is not None and a.const < 0:
                raise Reject("TK2071", "R-STR-05")
        args.append(a)
    t = INT if n.method == "IndexOf" else BOOL if n.method in ("Contains", "StartsWith", "EndsWith") else STRING
    if s.const is None or any(a.const is None for a in args):
        return Ann(t)
    return Ann(t, S.method(n.method, s.const, [a.const for a in args]))     # R-STR-08


def prop(c, n):
    a = c.expr(n.operand)
    if not is_str(a.type):                                          # Length of an array is another node (ArrProp)
        raise Reject("MODEL" if type(a.type).__name__ == "ArrT" else "TK1007", "R-STR-07")
    if n.prop == "Truncated":
        if not (is_tracked(a.type) and isinstance(n.operand, AS.Field)):
            raise Reject("MODEL", "R-STR-09")
        return Ann(BOOL)
    if n.prop in ("Capacity", "FreeSpace", "IsFull") and not isinstance(n.operand, AS.Field):
        raise Reject("MODEL", "R-STR-07")
    t = BOOL if n.prop in ("IsEmpty", "IsFull") else INT
    if n.prop == "Capacity":
        return Ann(t, a.type.cap)
    if a.const is None:
        return Ann(t)
    return Ann(t, S.prop(n.prop, a.const, a.type.cap))


EXPR.update({A.Interp: interp, A.StrMethod: method, A.StrProp: prop})
