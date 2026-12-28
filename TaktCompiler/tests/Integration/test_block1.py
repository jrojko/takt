"""Runtime test of tests/verify/Block1.takt: L37, L40, B02, L55, T04, T05, L53, L38, L20, P05.
argv: <host:port> <project dir>"""
import datetime
import math
import sys
from mosaic_sim import Plc, find_map, settle

p = Plc(sys.argv[1], find_map(sys.argv[2]))
R = "__ROOT~"
LOW, HIGH = -2147483648, 2147483647
NAN = float("nan")


def saturate(value):
    return max(LOW, min(HIGH, value))


def wrap(value):
    """32-bit two's complement. The operators limit nothing; that the target wraps like this is what is checked."""
    return (value - LOW) % 2**32 + LOW


def truncate(a, b):
    """Integer division toward zero."""
    q = abs(a) // abs(b)
    return -q if (a < 0) != (b < 0) else q


def clamp(value, low, high):
    if any(isinstance(x, float) and math.isnan(x) for x in (value, low, high)):
        return NAN
    return min(max(value, low), high)


def same(actual, expected):
    if isinstance(expected, float) and math.isnan(expected):
        return math.isnan(actual)
    return actual == expected


def eq(label, name, expected):
    actual = p.get(R + name)
    p.check(f"{label}: {name} = {expected}", same(actual, expected), actual)


def apply(values):
    for name, value in values.items():
        p.set(name, value)
    settle(0.4)


apply({"G_GVALUE": 0, "G_GFACTOR": 1, "G_GINDEX": 0})

# L55
for value, low, high in [(5, 0, 10), (-5, 0, 10), (50, 0, 10), (5, 10, 0), (LOW, -1, HIGH), (HIGH, LOW, -1), (7, 7, 7)]:
    apply({"G_GVALUE": value, "G_GLOW": low, "G_GHIGH": high})
    eq(f"clamp({value}, {low}, {high})", "CLAMPED", clamp(value, low, high))

for value, low, high in [(1.5, 0.0, 2.0), (-1.5, -1.0, 2.0), (9.0, 0.0, 2.5), (1.0, 3.0, 2.0),
                         (NAN, 0.0, 1.0), (0.5, NAN, 1.0), (0.5, 0.0, NAN)]:
    apply({"G_GREAL": value, "G_GREALLOW": low, "G_GREALHIGH": high,
           "G_GWIDE": value, "G_GWIDELOW": low, "G_GWIDEHIGH": high})
    eq(f"float clamp({value}, {low}, {high})", "CLAMPEDREAL", clamp(value, low, high))
    eq(f"double clamp({value}, {low}, {high})", "CLAMPEDWIDE", clamp(value, low, high))

# T04
quotient = p.get(R + "QUOTIENT")
for t1, t2, factor, tod in [(1000, 400, 3, 36000000), (HIGH, 1, 2, HIGH), (LOW, 1, 2, LOW), (LOW, LOW, 0, 0),
                            (HIGH, -1, -2, 86399999), (2000000000, 2000000000, 2000000000, 2000000000),
                            (-7, HIGH, 2, 5), (123456789, -987654321, -17, 123)]:
    apply({"G_GT1": t1, "G_GT2": t2, "G_GFACTOR": factor, "G_GTOD": tod})
    label = f"time {t1}, {t2}, {factor}, tod {tod}"
    eq(label, "SUM", wrap(t1 + t2))
    eq(label, "DIFFERENCE", wrap(t1 - t2))
    eq(label, "PRODUCT", wrap(t1 * factor))
    if factor != 0:
        quotient = wrap(truncate(t1, factor))
    eq(label, "QUOTIENT", quotient)
    # no expectation for the negation of the smallest value: nothing is known about the target
    if t1 != LOW:
        eq(label, "NEGATED", -t1)
    eq(label, "CONSTANTSUM", HIGH)
    eq(label, "LIMITEDSUM", saturate(t1 + t2))
    eq(label, "LIMITEDDIFFERENCE", saturate(t1 - t2))
    eq(label, "LATERTOD", wrap(tod + t1))
    eq(label, "EARLIERTOD", wrap(tod - t1))

# T05
EPOCH = datetime.datetime(1970, 1, 1)
for text in ["1970-01-01 00:00:00", "1972-02-29 12:00:00", "1999-12-31 23:59:59.999", "2000-03-01 00:00:00",
             "2024-02-29 23:00:00", "2026-11-30 06:30:00", "2038-01-19 03:14:08", "2100-02-28 23:59:59",
             "2100-03-01 00:00:00", "2105-12-31 12:00:00"]:
    stamp = datetime.datetime.fromisoformat(text)
    date = datetime.datetime(stamp.year, stamp.month, stamp.day)
    apply({"G_GDATE": (date - EPOCH).total_seconds(), "G_GSTAMP": (stamp - EPOCH).total_seconds()})
    for name, expected in [("YEAR", stamp.year), ("MONTH", stamp.month), ("DAY", stamp.day),
                           ("STAMPYEAR", stamp.year), ("STAMPMONTH", stamp.month), ("STAMPDAY", stamp.day)]:
        eq(text, name, expected)

# L53, L38, L20
for value, low, index in [(20, 5, 0), (-9, 4, 1), (0, 3, 2), (41, -1, 3)]:
    apply({"G_GVALUE": value, "G_GLOW": low, "G_GINDEX": index})
    label = f"value {value}, index {index}"
    eq(label, "LEFT", low)
    eq(label, "RIGHT", value)
    cells = [10, 11, 12, 13]
    cells[index] = index * 100
    p.check(f"{label}: cells", [p.get(f"{R}CELLS[{i}]") for i in range(4)] == cells,
            [p.get(f"{R}CELLS[{i}]") for i in range(4)])
    eq(label, "CURSOR", index + 1)
    eq(label, "SHIFTED[0]", value)
    p.check(f"{label}: strings swapped",
            (p.get_str(R + "FIRST", 8), p.get_str(R + "SECOND", 8)) == ("second", "first"),
            (p.get_str(R + "FIRST", 8), p.get_str(R + "SECOND", 8)))
    eq(label, "ONE~CODE", 2)
    eq(label, "TWO~CODE", 1)
    eq(label, "ONE~A", True)
    eq(label, "TWO~A", False)
    eq(label, "ALIASED", value)
    eq(label, "ALIASEDCODE", 7)
    half = 0 if value == 0 else truncate(value, 2)
    taken = value > 0
    eq(label, "OUTVALUE", half)
    eq(label, "OUTTWICE", truncate(half, 2) if taken else 0)
    eq(label, "OUTTAKEN", taken)

# P05: neither the disabled calls nor their arguments run
eq("[Conditional] method and its argument", "METER~COUNT", 0)
eq("[Conditional] method body", "METER~TRACED", 0)

# L40, B02: bool[9] 2 bytes, two bools 1, short 2, string[3] 4
eq("sizeof(Item)", "ITEMSIZE", 9)
eq("sizeof(gItems)", "CELLSSIZE", 18)

p.finish()
