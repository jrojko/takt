"""Runtime test of tests/verify/StringMethods.takt: built-in string methods. argv: <host:port> <project dir>

Every case writes the inputs and compares the outputs with the reference model below (the semantics of
docs/language-constructs/strings.md). The endpoint may be the F2 simulator, the K (Foxtrot 1) simulator or a PLC.
"""
import sys
from mosaic_sim import Plc, find_map, settle

p = Plc(sys.argv[1], find_map(sys.argv[2]))
R = "__ROOT~"


def clamp(value, maximum):
    return max(0, min(value, maximum))


def model(s, t, i, n, u):
    """Expected values; one character is one CP1250 byte."""
    size = len(s)
    index = clamp(i, size)
    count = clamp(n, size - index)
    left = s[:clamp(n, size)]
    edit = lambda text, at, cut, new: (text[:at] + new + text[at + cut:])

    chain = ("ID:" + s[:10])[:255]
    chain_index = clamp(i, len(chain))
    chain = edit(chain, chain_index, clamp(n, len(chain) - chain_index), t)[:255][-12:]

    found = s.find(t)
    self_index = clamp(found, size)   # IndexOf = -1 is limited to 0 by Remove
    appended = s + s[index:index + count]
    tracked_append = ("" + left)[:8]
    append_lost = len(left) > 8 or len(tracked_append) + len(t) > 8
    tracked_append = (tracked_append + t)[:8]

    strings = {
        "LEFT": (left, 255),
        "RIGHT": (s[size - clamp(n, size):], 255),
        "SUB": (s[index:index + count], 255),
        "INSERTED": (edit(s, index, 0, t)[:255], 255),
        "REMOVED": (edit(s, index, count, ""), 255),
        "REPLACED": (edit(s, index, count, t)[:255], 255),
        "LEFTUNSIGNED": (s[:min(u, size)], 255),
        "CHAINED": (chain, 255),
        "UNCHANGED": (s, 255),
        "SELFINSERT": (edit(s, index, 0, s)[:255], 255),
        "SELFREPLACE": (edit(s, index, count, s)[:255], 255),
        "SELFREMOVE": (s[:self_index], 255),
        "SELFAPPEND": (appended[:255], 255),
        "SELFDOUBLE": ((s + s)[:255], 255),
        "SMALL": (edit(s, index, 0, t)[:8], 8),
        "ONE": (s[size - clamp(n, size):][:1], 1),
        "TRACKEDINSERTTEXT": (edit(s, index, 0, t)[:255], 255),
        "TRACKEDREPLACETEXT": (edit(s, index, count, t)[:255], 255),
        "TRACKEDSMALLTEXT": (s[:8], 8),
        "TRACKEDCUTTEXT": (left[:8], 8),
        "TRACKEDAPPENDTEXT": (tracked_append, 8),
    }
    values = {
        "LENGTH": size,
        "INDEXOF": found,
        "CONTAINS": t in s,
        "STARTSWITH": s.startswith(t),
        "ENDSWITH": s.endswith(t),
        "INSERTLOST": size + len(t) > 255,
        "REPLACELOST": size - count + len(t) > 255,
        "SMALLLOST": size > 8,
        "CUTLOST": len(left) > 8,
        "CUTAGAINLOST": size > 8,
        "APPENDLOST": append_lost,
        "CALLS": 12,
    }
    return strings, values


A255 = ("0123456789" * 26)[:255]
A254 = A255[:254]
CASES = [
    # name,                 s,                 t,        i,    n,   u
    ("basic",               "ABCDE",           "C",      1,    3,   2),
    ("absent",              "ABCDE",           "X",      2,    2,   0),
    ("case-sensitive",      "ABCDE",           "c",      0,    1,   5),
    ("empty needle",        "ABCDE",           "",       2,    0,   6),
    ("empty receiver",      "",                "AB",     0,    3,   1),
    ("both empty",          "",                "",       0,    0,   0),
    ("one byte",            "Z",               "Z",      1,    1,   1),
    ("needle longer",       "AB",              "ABC",    1,    1,   1),
    ("suffix CRLF",         "line\r\n",        "\r\n",   4,    2,   2),
    ("repeated",            "abababab",        "ab",     3,    3,   3),
    ("negative",            "ABCDE",           "x",      -3,   -2,  4),
    ("beyond the end",      "ABCDE",           "x",      99,   99,  99),
    ("index at the end",    "ABCDE",           "x",      5,    1,   5),
    ("huge unsigned",       "ABCDE",           "E",      0,    5,   4294967295),
    ("int limits",          "ABCDE",           "A",      -2147483648, 2147483647, 2147483648),
    ("capacity 254 + 1",    A254,              "X",      7,    0,   254),
    ("capacity 254 + 2",    A254,              "XY",     254,  0,   255),
    ("full receiver",       A255,              "X",      0,    1,   255),
    ("full replace fits",   A255,              "XY",     10,   2,   1),
    ("full replace grows",  A255,              "XYZ",    10,   2,   1),
    ("full needle",         A255,              A255,     0,    255, 255),
    ("exactly 8",           "12345678",        "",       8,    8,   8),
    ("9 into 8",            "123456789",       "",       0,    9,   9),
    ("CP1250",              "Žluťoučký kůň",   "kůň",    2,    4,   3),
]

for name, s, t, i, n, u in CASES:
    p.set_str("G_GS", s)
    p.set_str("G_GT", t)
    p.set("G_GI", i)
    p.set("G_GN", n)
    p.set("G_GU", u)
    settle(0.3)
    strings, values = model(s, t, i, n, u)
    wrong = []
    for symbol, (expected, capacity) in strings.items():
        actual = p.get_str(R + symbol, capacity)
        if actual != expected:
            wrong.append(f"{symbol}: {actual!r} != {expected!r}")
    for symbol, expected in values.items():
        actual = p.get(R + symbol)
        if actual != expected:
            wrong.append(f"{symbol}: {actual!r} != {expected!r}")
    # IEC FIND is 1-based with 0 for no match; its result for an empty text is the instruction's own
    p.check(name, not wrong, "; ".join(wrong))

p.finish()
