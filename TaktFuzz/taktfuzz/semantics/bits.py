"""Evaluation rules of word, dword, bit selection, enums and flags, written from the specification."""
from .scalars import MASK, bitnot

REF = "docs-web/src/content/docs/reference"
ZAK = "TaktCompiler/docs/language-constructs/basics.md"

RULES = {
    "S-BITS-01": (f"{REF}/skalarni-typy.md", "word and dword hold 16 and 32 bits; & | ^ ~ << >> work within that width"),
    "S-BITS-02": (f"{REF}/vyrazy-operatori.md", "an integer constant next to a word or dword is taken by its bits in that width"),
    "S-BIT-SEL-01": (f"{ZAK}#L48", "r[i] is bit i, 0 the least significant; a read evaluates the register, then the "
                                   "index"),
    "S-BIT-SEL-02": (f"{ZAK}#L48", "a write fixes the address and the index, evaluates the right side and changes one "
                                   "bit of the register as it is then"),
    "S-BIT-SEL-03": (f"{ZAK}#L49", "r[lo..hi] reads the bits as uint aligned to bit 0"),
    "S-BIT-SEL-04": (f"{ZAK}#L49", "a write of a range evaluates the value once after the target; a value outside "
                                   "0..2^width-1 stops the PLC; the other bits stay as they are after the right side"),
    "S-ENUM-01": (f"{REF}/vycty-a-aliasy.md", "an enum is held as its underlying type and compared by it; a conversion does not "
                                "check that the value is a member"),
    "S-FLAGS-01": (f"{REF}/vycty-a-aliasy.md", "& | ^ ~ of flags work in the width of the underlying type; HasAny is a nonempty "
                                 "intersection, HasAll the whole mask"),
    "S-FLAGS-02": (f"{ZAK}#L50", "Set, Clear and Toggle fix the target and its old value, then evaluate the mask"),
}


def get_bits(v, lo, hi):
    return (v & MASK) >> lo & ((1 << (hi - lo + 1)) - 1)


def set_bits(v, lo, hi, x):
    mask = ((1 << (hi - lo + 1)) - 1) << lo
    return v & ~mask & MASK | x << lo


def has(which, v, mask):
    """S-FLAGS-01"""
    return v & mask != 0 if which == "HasAny" else v & mask == mask


def change(which, old, mask, t):
    """S-FLAGS-02"""
    return {"Set": old | mask, "Clear": old & bitnot(mask, t), "Toggle": old ^ mask}[which]
