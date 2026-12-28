"""Runtime test of tests/verify/AggregateEdges.takt: the limits of the aggregates from D-060 - NaN and infinities in
float and double, overflow and widening of integer sums, unsigned extrema, 'ref T[]' and a static hierarchy of groups.
One rising edge of G_STEP is one evaluation. The expected values come from a reference model of IEEE arithmetic:
float sums round to single precision after every addition, in the order of the elements.
argv: <host:port> <project dir>"""
import math
import struct
import sys
import time

from mosaic_sim import Plc, find_map, settle

p = Plc(sys.argv[1], find_map(sys.argv[2]))
nan, inf = math.nan, math.inf


def single(value):
    """value rounded to float (REAL)"""
    try:
        return struct.unpack("<f", struct.pack("<f", value))[0]
    except OverflowError:
        return math.copysign(inf, value)


def total(values, rounded):
    result = 0.0
    for value in values:
        result = rounded(result + value)
    return result


def extremum(values, better):
    """NaN if any element is NaN; otherwise a later element replaces the value only when strictly better."""
    if any(math.isnan(v) for v in values):
        return nan
    result = values[0]
    for value in values[1:]:
        if better(value, result):
            result = value
    return result


def low(values):
    return extremum(values, lambda a, b: a < b)


def high(values):
    return extremum(values, lambda a, b: a > b)


def average(values):
    return total(values, float) / len(values)


def signed32(value):
    return (value + 2**31) % 2**32 - 2**31


def digits(ids):
    result = 0
    for number in ids:
        result = result * 10 + number
    return result


def until_bad(bad):
    """ids of the leaves evaluated by 'all(Ok())' and by 'any(Alarm())' over the hierarchy"""
    seen = []
    for number, state in enumerate(bad, 1):
        seen.append(number)
        if state:
            break
    return digits(seen)


def model(step, f, d, i, u, bad):
    f = [single(x) for x in f]
    m = {"STEPS": step}
    m.update(FMIN=low(f), FMAX=high(f), FSUM=total(f, single), FAVG=average(f),
             DMIN=low(d), DMAX=high(d), DSUM=total(d, float), DAVG=average(d),
             METHODMIN=low(f), MINREADS=1234, METHODMAX=high(f), MAXREADS=1234,
             POSITIVE=sum(x > 0 for x in f), ATLEAST=sum(x >= 0 for x in f), ANYBELOW=any(x <= 0 for x in f),
             ALLATLEAST=all(x >= 0 for x in f))
    part = [f[3], f[0], f[1]]
    m.update(SLICEMIN=low(part), SLICEMAX=high(part), SLICESUM=total(part, single), SLICEAVG=average(part),
             BLANKMIN=-1.0, BLANKSUM=0.0)
    m.update(ISUM=signed32(sum(i)), IMIN=min(i), IMAX=max(i), IAVG=sum(i) / 4.0,
             USUM=sum(u) % 2**32, UMIN=min(u), UMAX=max(u), UAVG=sum(u) / 4.0,
             BYTESUM=806, SHORTSUM=-120006, SBYTESUM=-2, USHORTSUM=262134, BYTEMIN=200, BYTEMAX=203,
             SBYTEMIN=-128, SBYTEMAX=127, BYTEAVG=201.5, SHORTAVG=-30001.5)
    # the hierarchy: leaves 1, 2 (left group) and 3, 4, 5 (right group)
    left, right = f[:2], [f[2], f[3], 5.0]
    sums = [total(left, single), total(right, single)]
    m.update(HOUSELOW=low([low(left), low(right)]), LOWTRACE=12345,
             HOUSEHIGH=high([high(left), high(right)]), HIGHTRACE=12345,
             HOUSETOTAL=total(sums, single), TOTALTRACE=12345,
             HOUSEOK=not any(bad), OKTRACE=until_bad(bad), HOUSEALARM=any(bad), ALARMTRACE=until_bad(bad),
             RESETTRACE=12345, RESETS=5 * step,
             TWICETOTAL=total([sums[0], sums[0]], single), TWICELOW=low(left),
             EMPTYTOTAL=0, EMPTYOK=True, EMPTYALARM=False, EMPTYTRACES=0,
             STORETOTAL=2, STOREOK=True, STOREALARM=False)
    return m


def same(actual, expected):
    if isinstance(expected, bool):
        return actual is expected
    if isinstance(expected, float):
        if math.isnan(expected):
            return math.isnan(actual)
        return actual == expected and math.copysign(1.0, actual) == math.copysign(1.0, expected)
    return actual == expected


# four reals, used for float and for double
REALS = [
    (1.5, -2.25, 7.0, 3.0),
    (nan, 2.0, 3.0, 4.0),               # NaN first
    (1.0, 2.0, nan, 4.0),               # NaN in the middle
    (1.0, 2.0, 3.0, nan),               # NaN last
    (1.0, nan, 3.0, 4.0),
    (nan, nan, nan, nan),
    (inf, 1.0, 2.0, 3.0),
    (1.0, -inf, 2.0, 3.0),
    (inf, -inf, 1.0, 2.0),              # the sum is NaN, the extrema are not
    (0.0, -0.0, 1.0, 2.0),              # equal zeros: the first one is kept
    (-0.0, 0.0, -1.0, -2.0),
    (-0.0, -0.0, -0.0, -0.0),
    (3e38, 3e38, 0.0, 0.0),             # the float sum overflows, the average in double does not
    (16777216.0, 1.0, 1.0, 1.0),        # single precision: every addition rounds back
    (1.0, 1.0, 1.0, 16777216.0),
]
DOUBLES = REALS[:12] + [(1e308, 1e308, 0.0, 0.0), (0.1, 0.2, 0.3, 0.4), (1e16, 1.0, 1.0, 1.0)]
INTS = [
    (1, 2, 3, 4),
    (2147483647, 1, 0, 0),              # the sum wraps, like '+'
    (-2147483648, -1, 0, 0),
    (2147483647, 2147483647, 2147483647, 2147483647),
    (-5, 2, 9, 0),
]
UINTS = [
    (1, 2, 3, 4),
    (4294967295, 1, 0, 5),
    (3000000000, 2000000000, 1, 2147483648),
    (2147483648, 2147483647, 4294967295, 0),
    (4294967295, 4294967295, 4294967295, 4294967295),
]
# bad leaves 1..5
BAD = ["00000", "01000", "00100", "00001", "10010", "11111", "00010"]

p.set("G_STEP", False)
settle(0.5)
p.check("no step before the first edge", p.get("G_STEPS") == 0, p.get("G_STEPS"))

for number in range(1, len(REALS) + 1):
    k = number - 1
    f, d = REALS[k], DOUBLES[k]
    i, u = INTS[k % len(INTS)], UINTS[k % len(UINTS)]
    bad = [c == "1" for c in BAD[k % len(BAD)]]
    p.set("G_STEP", False)
    for j in range(4):
        p.set(f"G_F{j}", f[j])
        p.set(f"G_D{j}", d[j])
        p.set(f"G_I{j}", i[j])
        p.set(f"G_U{j}", u[j])
    for j in range(5):
        p.set(f"G_H{j}", bad[j])
    settle(0.3)
    p.set("G_STEP", True)
    deadline = time.time() + 3.0
    while p.get("G_STEPS") < number and time.time() < deadline:
        settle(0.1)
    settle(0.2)
    case = f"step {number}: f={f} d={d} i={i} u={u} bad={BAD[k % len(BAD)]}"
    for name, expected in model(number, f, d, i, u, bad).items():
        actual = p.get("G_" + name)
        p.check(f"{name} [{case}] = {expected!r}", same(actual, expected), repr(actual),
                nan_compare=name in ("ATLEAST", "ANYBELOW", "ALLATLEAST") and any(map(math.isnan, f)))

p.finish()
