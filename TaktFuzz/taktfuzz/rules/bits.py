"""Typing rules of word, dword, bit selection, enums and flags, written from the specification. The operators and
conversions of these types are checked by the core (`scalars`) under the rule ids below."""
from ..ast import bits as A
from ..ast.scalars import Field
from ..ast.types import BOOL, ENUMS, UINT, is_bits, is_flags, is_int, is_register
from .scalars import EXPR, PLACE, STMT, TARGET, Ann, Reject

REF = "docs-web/src/content/docs/reference"
ZAK = "TaktCompiler/docs/language-constructs/basics.md"

RULES = {
    "R-BITS-01": (f"{REF}/skalarni-typy.md", "word and dword have no arithmetic and no ordering (TK2002); == != & | ^ ~ << >> work"),
    "R-BITS-02": (f"{REF}/konverze.md", "byte, ushort and word widen to dword, byte and ushort to word, uint to dword; word "
                                "and uint have no common type"),
    "R-BITS-03": (f"{REF}/vyrazy-operatori.md", "in & | ^ an integer constant of any value adapts to the word or dword; elsewhere it "
                                "must fit"),
    "R-BITS-04": (f"{REF}/konverze.md", "explicit conversions between integers, word and dword (not modelled: reals)"),
    "R-BIT-01": (f"{REF}/vyrazy-operatori.md", "r[i] of a byte, word or dword is bool; the index is an integer, a constant one inside "
                               "the width (TK2056)"),
    "R-BIT-02": (f"{ZAK}#L49", "r[lo..hi] is uint; the base is a byte, word or dword (TK2054), the bounds are ordered "
                               "and inside the width (TK2056)"),
    "R-BIT-03": (f"{REF}/prikazy-prirazeni.md", "a bit or a range is a target of the simple assignment only"),
    "R-BIT-04": (f"{ZAK}#L49", "a range takes an integer or bit value; a constant must be within 0..2^width-1 "
                               "(TK2057)"),
    "R-ENUM-01": (f"{REF}/vycty-a-aliasy.md", "an enum is assigned and compared only with the same enum (TK2001, TK2002); no "
                                "arithmetic"),
    "R-ENUM-02": (f"{REF}/vycty-a-aliasy.md", "conversions between an enum and an integer are explicit; two enums do not convert "
                                "(TK2023)"),
    "R-FLAGS-01": (f"{REF}/vycty-a-aliasy.md", "& | ^ ~, HasAny and HasAll take values of one [Flags] enum"),
    "R-FLAGS-02": (f"{REF}/vycty-a-aliasy.md", "Set, Clear and Toggle are statements over a writable flags value and a mask of the "
                                 "same type"),
}


def writable(c, n):
    if not (isinstance(n, Field) or type(n) in PLACE):
        raise Reject("TK3015", "R-ASG-01")
    return c.place(n)


def bit_range(c, n):
    from .structs import base
    t = base(c, n.base)
    if not is_register(t.type):
        raise Reject("TK2054", "R-BIT-02")
    if not 0 <= n.lo <= n.hi < t.type.bits:
        raise Reject("TK2056", "R-BIT-02")
    if t.const is not None:
        raise Reject("MODEL", "R-BIT-02")               # whether it folds is not specified
    return Ann(UINT)


def no_place(c, n):
    raise Reject("MODEL", "R-BIT-03")


def range_store(c, s):
    a = bit_range(c, s.target)
    writable(c, s.target.base)
    c.ann[s.target.nid] = a
    v = c.expr(s.value)
    if not (is_int(v.type) or is_bits(v.type)):
        raise Reject("TK2057", "R-BIT-04")
    if v.const is not None and not 0 <= v.const < 1 << (s.target.hi - s.target.lo + 1):
        raise Reject("TK2057", "R-BIT-04")


def enum_lit(c, n):
    t = ENUMS[n.type]
    return Ann(t, t.value(n.member))


def has_flag(c, n):
    a, b = c.expr(n.value), c.expr(n.mask)
    if not is_flags(a.type) or a.type != b.type:
        raise Reject("MODEL", "R-FLAGS-01")
    if a.const is not None and b.const is not None:
        raise Reject("MODEL", "R-FLAGS-01")
    return Ann(BOOL)


def flags_call(c, s):
    t = c.place(s.target).type
    if not is_flags(t) or c.expr(s.mask).type != t:
        raise Reject("MODEL", "R-FLAGS-02")


EXPR.update({A.BitRange: bit_range, A.EnumLit: enum_lit, A.HasFlag: has_flag})
PLACE[A.BitRange] = no_place
TARGET[A.BitRange] = range_store
STMT[A.FlagsCall] = flags_call
