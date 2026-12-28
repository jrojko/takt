"""Runtime test of ProbeDoubleNaN.takt (D-062): < and > of double with NaN on the left, on the right and on both sides.
argv: <host:port> <project dir>"""
import math
import struct
import sys
import time

from mosaic_sim import Plc, find_map

endpoint, project = sys.argv[1], sys.argv[2]
if not endpoint.startswith("127.0.0.1:"):
    sys.exit("local simulator only")
p = Plc(endpoint, find_map(project))

NANS = [("qNaN+", 0x7FF8000000000000), ("qNaN-", 0xFFF8000000000000), ("sNaN low word only", 0x7FF0000000000001),
        ("NaN all ones", 0x7FFFFFFFFFFFFFFF)]
OTHERS = [("-inf", 0xFFF0000000000000), ("-1", 0xBFF0000000000000), ("+0", 0), ("1", 0x3FF0000000000000),
          ("2", 0x4000000000000000), ("+inf", 0x7FF0000000000000)]
NAMES = ("less", "greater", "ifLess", "ifGreater", "lessOne", "greaterOne", "oneLess", "oneGreater")


def value(bits):
    return struct.unpack("<d", struct.pack("<Q", bits))[0]


def write_bits(name, bits):
    _, byte, _ = p._sym(name)
    p.c.write(p._zone(name), byte, struct.pack("<Q", bits))


def read_bits(name):
    _, byte, _ = p._sym(name)
    return struct.unpack("<Q", bytes(p.c.read(p._zone(name), byte, 8)))[0]


def wait_cycles(n=2):
    start = p.get("G_GCYCLES")
    deadline = time.time() + 5
    while p.get("G_GCYCLES") - start < n:
        if time.time() > deadline:
            raise RuntimeError("the cycle counter does not advance")
        time.sleep(0.005)


def measure(label, a_bits, b_bits):
    write_bits("G_GA", a_bits)
    write_bits("G_GB", b_bits)
    wait_cycles()
    kept = read_bits("G_GA") == a_bits and read_bits("G_GB") == b_bits
    a, b = value(a_bits), value(b_bits)
    expected = (a < b, a > b, a < b, a > b, a < 1.0, a > 1.0, 1.0 < b, 1.0 > b)      # Python follows IEEE 754
    got = tuple(p.get("__ROOT~" + n.upper()) for n in NAMES)
    wrong = [f"{n} = {g}, expected {e}" for n, g, e in zip(NAMES, got, expected) if g != e]
    p.check(f"{label}: " + ", ".join(f"{n} {g}" for n, g in zip(NAMES, got)), kept and not wrong,
            "; ".join(wrong + ([] if kept else ["the written bits changed"])))


# ordinary values first: the comparisons must be able to give both results
for name_a, a in OTHERS:
    for name_b, b in OTHERS:
        measure(f"no NaN, {name_a} and {name_b}", a, b)
for name, nan in NANS:
    for other_name, other in OTHERS:
        measure(f"NaN left ({name}), right {other_name}", nan, other)
        measure(f"NaN right ({name}), left {other_name}", other, nan)
    for second_name, second in NANS:
        measure(f"NaN both ({name} and {second_name})", nan, second)
p.finish()
