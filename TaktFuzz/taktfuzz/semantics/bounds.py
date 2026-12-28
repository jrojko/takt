"""Evaluation rules of ranges, membership, array bounds and saturated arithmetic, written from the specification."""
from .reals import f32

REF = "docs-web/src/content/docs/reference"
ZAK = "TaktCompiler/docs/language-constructs/basics.md"

RULES = {
    "S-CHAIN-01": (f"{ZAK}#L45", "a chain compares every neighbouring pair in its own common type, evaluates every "
                                 "operand at most once and stops at the first false pair"),
    "S-IN-01": (f"{ZAK}#L46", "x in lo..hi evaluates all three once in this order; both bounds belong to the range; "
                              "reversed run-time bounds give false"),
    "S-IN-02": (f"{ZAK}#L47", "x in [...] evaluates x once and compares the items by == in order; the first match "
                              "skips the rest; an empty list gives false"),
    "S-IN-03": (f"{ZAK}#L47", "x in array evaluates x before the address of the array and goes through the elements "
                              "by rows"),
    "S-ARR-02": (f"{REF}/pole.md", "an array with bounds lo..hi and more dimensions is stored by rows; every index is "
                               "checked against its dimension"),
    "S-ARR-03": (f"{ZAK}#L56", "Length is the number of all elements, Rank of the dimensions; the bounds are those of "
                               "the declaration; the array expression is not evaluated"),
    "S-SAT-01": (f"{ZAK}#L55", "saturatingAdd and saturatingSub limit the exact result to the type of the first "
                               "argument; both arguments are evaluated once, left to right"),
    "S-CLAMP-02": (f"{ZAK}#L55", "clamp of integers is min(max(x, lo), hi), so reversed run-time bounds give hi"),
    "S-ABS-01": (f"{REF}/vestavene-funkce.md", "abs of a signed integer is int; abs of the smallest int is the same int"),
    "S-TYPE-01": (f"{REF}/skalarni-typy.md", "MinValue and MaxValue are the limits of the type (finite ones of a real), BitCount "
                                "its width"),
}


def saturate(fn, x, y, t):
    v = x + y if fn == "saturatingAdd" else x - y
    return min(max(v, t.lo), t.hi)


def clamp(x, lo, hi):
    return min(max(x, lo), hi)


def type_const(t, which):
    if which == "BitCount":
        return t.bits
    if t.name in ("float", "double"):
        top = f32((2 - 2 ** -23) * 2.0 ** 127) if t.name == "float" else (2 - 2 ** -52) * 2.0 ** 1023
        return top if which == "MaxValue" else -top
    return t.hi if which == "MaxValue" else t.lo
