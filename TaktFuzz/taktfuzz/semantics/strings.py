"""Evaluation rules of fragment 3 (strings string[N]), written from the specification.

Value model: a string is a Python str of ASCII characters, one byte each (the generator uses ASCII only, so a
position counts bytes as the reference manual requires).
"""
import math
import re
from decimal import Decimal, ROUND_HALF_UP

from ..ast.types import BOOL, is_enum, is_int

REF = "docs-web/src/content/docs/reference"
STR = "TaktCompiler/docs/language-constructs/strings.md"

MAX = 255                   # capacity of an intermediate string (string[255])

RULES = {
    "S-STR-01": (f"{REF}/retezce.md", "+ joins two strings; the intermediate result holds at most 255 bytes"),
    "S-STR-02": (f"{REF}/retezce.md", "a store copies the text and truncates it to the capacity of the target"),
    "S-STR-03": (f"{REF}/retezce.md", "text += suffix appends and truncates; the target is read once, before the right side"),
    "S-STR-04": (f"{REF}/retezce.md", "== != < <= > >= compare byte by byte"),
    "S-STR-05": (f"{REF}/retezce.md", "Left, Right, Substring, Insert, Remove, Replace: positions and counts are clamped "
                               "to the text (a negative value is 0, uint is unsigned); the result holds at most 255"),
    "S-STR-06": (f"{REF}/retezce.md", "IndexOf gives the first position or -1; Contains, StartsWith, EndsWith; an empty "
                               "searched text is found at 0"),
    "S-STR-07": (f"{REF}/retezce.md", "Length, Capacity, FreeSpace are int; IsEmpty and IsFull are bool"),
    "S-INTERP-01": (f"{STR}#X04", "an interpolation joins the static text and the holes left to right: a string "
                                  "unchanged, bool as true or false, an integer in decimal; at most 255 bytes"),
    "S-FMT-01": (f"{STR}#X06", "F0-F9 round half away from zero on the exact binary value, no minus before zero; "
                               "for |v| >= 4294967295, NaN and the infinities the text is SCNV (target-defined)"),
    "S-FMT-02": (f"{STR}#X06", "D1-D9 pad the digits with zeros; the minus stands before them"),
    "S-TRK-01": (f"{STR}#X30", "a store to string[N tracked] sets Truncated when the text is longer than N or the "
                               "value carries a loss; a store to a plain string drops the flag; the default is false"),
    "S-TRK-02": (f"{STR}#X30", "+= on a tracked target keeps its flag and adds the loss of the suffix and of the "
                               "append itself"),
    "S-TRK-03": (f"{STR}#X30", "+, an interpolation, Insert and Replace carry the loss of their string operands and "
                               "add their own cut at 255 bytes; Left, Right, Substring, Remove carry the loss of the "
                               "receiver (the intended cut adds none)"),
    "S-CONV-01": (f"{STR}#X27", "(string)x: an integer in decimal, an enum as its number, a bool 1 or 0; the text of a real, a word and "
                                "a time is defined by Mosaic; (string)text is the text itself, also with its loss and a JSON text "
                                "for its direct target"),
    "S-CONV-02": (f"{STR}#X27", "(T)text is the opposite of (string): (T)((string)x) of an integer, bool or enum is x, an integer "
                                "is read from its decimal text, a bool from 1 and 0; of another text the result is defined by Mosaic"),
    "S-TRK-04": (f"{STR}#X30", "Truncated reads the flag of a tracked string"),
}

F_LIMIT = 4294967295.0


class Lost(str):
    """The text of a string value that carries a loss (Truncated, X30). Every slice or join gives a plain str, so the
    loss has to be carried explicitly by the rules S-TRK-*; a plain str carries none."""


class JsonText(str):
    """The value of a JSON template (X08) on its way to its direct target; every other operation gives a plain text."""


class JsonLost(JsonText, Lost):
    """The same with a loss: a truncated source of a hole, or a text over 255 bytes replaced by the empty one."""


def lost(v):
    return isinstance(v, Lost)


def carry(text_, loss):
    """S-TRK: the value `text_` with the loss `loss`."""
    return Lost(text_) if loss else str(text_)


def text(s, cap=MAX):
    return s[:cap]


def join(a, b):
    """S-STR-01, S-TRK-03: a + b."""
    r = a + b
    return carry(text(r), lost(a) or lost(b) or len(r) > MAX)


def store(v, cap, tracked):
    """S-STR-02, S-TRK-01, S-TPL-04: the value that a store of v leaves in a string[cap] (tracked or not)."""
    if isinstance(v, JsonText) and len(v) > cap:
        return carry("", tracked)
    return carry(v[:cap], tracked and (lost(v) or len(v) > cap))


def append(old, v, cap):
    """S-STR-03, S-TRK-02, S-TPL-04: the value of old += v before its store in a string[cap]; a JSON text is appended whole or
    not at all."""
    if isinstance(v, JsonText) and len(old) + len(v) > cap:
        return Lost(old)
    return join(old, v)


def to_text(v, t):
    """S-CONV-01: the text of (string)v, or None where Mosaic defines it."""
    return decimal(v) if is_int(t) or is_enum(t) or t == BOOL else None


def from_text(s, t):
    """S-CONV-02: the value of (T)s for the text that (string) gives, or None."""
    if is_int(t) and re.fullmatch(r"0|-?[1-9][0-9]*", s) and t.fits(int(s)):
        return int(s)
    if t == BOOL and s in ("0", "1"):
        return int(s)
    return None


def method_loss(m, s, args):
    """S-TRK-03: does s.m(args) carry a loss (the string methods only)."""
    if m in ("Left", "Right", "Substring", "Remove"):
        return lost(s)
    n = len(s)
    i = position(args[0], n)
    if m == "Insert":
        return lost(s) or lost(args[1]) or n + len(args[1]) > MAX
    if m == "Replace":
        cnt = position(args[1], n - i)
        return lost(s) or lost(args[2]) or n - cnt + len(args[2]) > MAX
    raise ValueError(m)


def position(v, length):
    """S-STR-05: a position or count clamped to 0..length (v is the value of its integer type)."""
    return min(max(v, 0), length)


def method(m, s, args):
    """S-STR-05, S-STR-06: the value of s.m(args); args are values of their types (strings or integers)."""
    if m == "IndexOf":
        return s.find(args[0])
    if m == "Contains":
        return int(args[0] in s)
    if m == "StartsWith":
        return int(s.startswith(args[0]))
    if m == "EndsWith":
        return int(s.endswith(args[0]))
    n = len(s)
    if m == "Left":
        return s[:position(args[0], n)]
    if m == "Right":
        k = position(args[0], n)
        return s[n - k:]
    i = position(args[0], n)
    if m == "Insert":
        return text(s[:i] + args[1] + s[i:])
    cnt = position(args[1], n - i)
    if m == "Substring":
        return s[i:i + cnt]
    if m == "Remove":
        return s[:i] + s[i + cnt:]
    if m == "Replace":
        return text(s[:i] + args[2] + s[i + cnt:])
    raise ValueError(m)


def prop(p, s, cap):
    """S-STR-07"""
    return {"Length": len(s), "Capacity": cap, "FreeSpace": cap - len(s), "IsEmpty": int(not s),
            "IsFull": int(len(s) == cap)}[p]


def fixed(v, digits):
    """S-FMT-01: the text of F<digits>, or None where the target defines it."""
    if not math.isfinite(v) or not abs(v) < F_LIMIT:
        return None
    units = int(Decimal(abs(v)).quantize(Decimal(1).scaleb(-digits), rounding=ROUND_HALF_UP) * 10 ** digits)
    whole, frac = divmod(units, 10 ** digits)
    sign = "-" if v < 0 and units else ""
    return sign + str(whole) + (f".{frac:0{digits}d}" if digits else "")


def fixed_ints(v, digits):
    """S-FMT-01 by integer arithmetic on the exact fraction (independent check of `fixed`)."""
    if not math.isfinite(v) or not abs(v) < F_LIMIT:
        return None
    num, den = abs(v).as_integer_ratio()
    scaled, rest = divmod(num * 10 ** digits, den)
    if 2 * rest >= den:
        scaled += 1
    s = str(scaled).rjust(digits + 1, "0")
    body = s[:-digits] + "." + s[-digits:] if digits else s
    return ("-" if v < 0 and scaled else "") + body


def decimal(v, digits=0):
    """S-FMT-02 (digits 0: no format)"""
    return ("-" if v < 0 else "") + str(abs(v)).zfill(digits)


def hole(v, kind, fmt):
    """S-INTERP-01: the text of one hole; kind is 'str', 'bool', 'int', 'enum' or
    'real'. None: target-defined."""
    if kind == "str":
        return v
    if kind == "enum":
        return decimal(v)
    if kind == "bool":
        return "true" if v else "false"
    if fmt.startswith("F"):
        return fixed(v, int(fmt[1:]))
    return decimal(v, int(fmt[1:]) if fmt else 0)
