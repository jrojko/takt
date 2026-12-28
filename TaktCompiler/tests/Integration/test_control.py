"""Runtime test of tests/verify/Control.takt: S03, S05, L45-L47, L52, L56.
argv: <host:port> <project dir>"""
import math
import sys
from mosaic_sim import Plc, find_map, settle

p = Plc(sys.argv[1], find_map(sys.argv[2]))
HOUR = 3_600_000


def digits(*sequence):
    value = 0
    for digit in sequence:
        value = value * 10 + digit
    return value


def model(a, b, c, x, now, word):
    """Expected values of every output, computed from the rules of the language."""
    m = {}
    m["PLAIN"] = {0: 1, 200: 2}.get(a, 0)
    m["CHAIN"] = {1: 12, 2: 2, 3: 3, 4: 3}.get(b, 93)
    m["LOOP"] = 147567
    classify = {1: 10, 2: 20}.get(c, -1)
    m["RETURNED"] = classify * 1000 + 10 * 10 - 1
    m["SELECTED"] = 11
    m["SCOPED"] = {1: 105, 2: 5}.get(b, 0)

    m["RANK"] = {0: 100, 1: 50, 2: 10}.get(a, 0)
    m["RANKTRACE"] = {0: 1, 1: 2, 2: 3}.get(a, 4)
    m["SPEED"] = 0 if x < 20.0 else 30 if x < 25.0 else 60 if x < 30.0 else 100
    m["NAME"] = "one" if b == 1 else "hundred plus" if b >= 100 else "two" if b == 2 else word
    m["YES"] = 1 if a > b else 2
    m["FROMREAL"] = 1 if x == 0.0 else 2 if x > 0.0 else 3 if x < 0.0 else 4

    m["ONCE"] = 1
    m["COUNTED"] = max(a, 1)
    m["SKIPPED"] = 134
    m["BROKEN"] = 3
    m["NESTED"] = 10
    m["CHECKS"] = 4 + 2

    m["CLOSED"] = a <= b <= c
    m["CLOSEDTRACE"] = 123 if a <= b else 12
    m["RISING"] = a < b < c < 1000
    m["RISINGTRACE"] = 12 if not a < b else 123 if not b < c else 1234
    m["MIXED"] = c >= b and b > a and a <= 5
    m["UNSIGNED"] = (b & 0xFFFFFFFF) < 4_000_000_000

    m["ININT"] = a <= b <= c
    m["ININTTRACE"] = 123
    m["INFLOAT"] = 18.0 <= x <= 24.0
    m["INTIME"] = 6 * HOUR <= now <= 22 * HOUR
    m["INTEXT"] = b"b" <= word.encode("cp1250") <= b"dz"

    m["INLIST"] = a in (1, b, c)
    m["INLISTTRACE"] = 12 if a == 1 else 123 if a == b else 1234
    m["INEMPTY"] = False
    m["INEMPTYTRACE"] = 5
    m["INENUM"] = a in (1, 2, 200)
    m["INWORDS"] = word in ("on", "off", "")
    m["INCELLS"] = a in (10, 20, 30, 40)
    m["INCELLSTRACE"] = 6
    m["INGRID"] = a in (1, 2, 3, 4, 5, b)
    m["INREFS"] = a in (b, c)
    m["INNOREFS"] = False

    m["FIXED"] = 16 * 100 + 1 * 10 + 4
    m["BOUNDS"] = -5 * 1000 + 10
    m["SHAPE"] = 2 * 1000 + 6 * 100 + 3 * 10 + 0 + 1
    m["REFLENGTH"] = 2
    m["REFUPPER"] = 1 * 100 + 0 * 10 + 2
    m["NOLENGTH"] = 0
    m["NOUPPER"] = -1
    m["WALKED"] = sum(range(-5, 11))
    m["INDEXINSIDE"] = -5 <= a <= 10
    return m


# each vector reaches other branches: A is also the Mode of the switches, B and C the labels and list items
VECTORS = [
    (0, 1, 2, 19.5, 6 * HOUR, "b"),
    (1, 2, 1, 20.0, 6 * HOUR - 1, "dz"),
    (2, 3, 4, 24.0, 22 * HOUR, "dza"),
    (200, 4, 300, 24.5, 22 * HOUR + 1, "a"),
    (3, 100, 100, 25.0, 0, "on"),
    (5, 6, 7, 30.0, 12 * HOUR, "off"),
    (10, 7, 10, 0.0, 12 * HOUR, ""),
    (30, 30, 30, -1.0, 12 * HOUR, "cat"),
    (4, -1, 4, math.nan, 12 * HOUR, "twelve chars"),
    (1, 5, 9, 18.0, 12 * HOUR, "c"),
    (11, 150, 999, 29.5, 12 * HOUR, "x"),
    (7, 7, 1000, 17.5, 12 * HOUR, "dz"),
]

for index, (a, b, c, x, now, word) in enumerate(VECTORS):
    p.set("G_RUN", False)
    p.set("G_A", a)
    p.set("G_B", b)
    p.set("G_C", c)
    p.set("G_X", x)
    p.set("G_NOW", now)
    p.set_str("G_WORD", word)
    settle(0.3)
    p.set("G_RUN", True)
    settle(0.4)
    case = f"A={a} B={b} C={c} X={x} word={word!r}"
    for name, expected in model(a, b, c, x, now, word).items():
        actual = p.get_str("G_" + name, 12) if isinstance(expected, str) else p.get("G_" + name)
        p.check(f"{name} [{index}: {case}] = {expected!r}", actual == expected, repr(actual),
                nan_compare=name in ("FROMREAL", "INFLOAT") and math.isnan(x))

p.finish()
