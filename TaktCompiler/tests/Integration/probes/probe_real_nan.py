"""Runtime test of ProbeRealNaN.takt (D-062): the six comparisons of float and double, NaN left, right and on both sides.
argv: <host:port> <project dir>. Prints per type and operator how many pairs with NaN gave true. Both projects must give
IEEE 754 results on F2 with the fixed GTF/GTDF (simulator 2.6.083); on older firmware the mode "platform" may not."""
import math
import struct
import sys
import time

from mosaic_sim import Plc, find_map

endpoint, project = sys.argv[1], sys.argv[2]
if not endpoint.startswith("127.0.0.1:"):
    sys.exit("local simulator only")
p = Plc(endpoint, find_map(project))

OPS = [("Eq", "==", lambda a, b: a == b), ("Ne", "!=", lambda a, b: a != b), ("Lt", "<", lambda a, b: a < b),
       ("Gt", ">", lambda a, b: a > b), ("Le", "<=", lambda a, b: a <= b), ("Ge", ">=", lambda a, b: a >= b)]
TYPES = {
    "f": ("float", "G_GFA", "G_GFB", "<I", "<f",
          [("qNaN+", 0x7FC00000), ("qNaN-", 0xFFC00000), ("sNaN+", 0x7F800001), ("NaN all ones", 0xFFFFFFFF)],
          [("-inf", 0xFF800000), ("-1", 0xBF800000), ("-0", 0x80000000), ("+0", 0), ("1", 0x3F800000),
           ("2", 0x40000000), ("+inf", 0x7F800000)]),
    "d": ("double", "G_GDA", "G_GDB", "<Q", "<d",
          [("qNaN+", 0x7FF8000000000000), ("qNaN-", 0xFFF8000000000000), ("sNaN low word only", 0x7FF0000000000001),
           ("NaN all ones", 0xFFFFFFFFFFFFFFFF)],
          [("-inf", 0xFFF0000000000000), ("-1", 0xBFF0000000000000), ("-0", 0x8000000000000000), ("+0", 0),
           ("1", 0x3FF0000000000000), ("1+ulp", 0x3FF0000000000001), ("2", 0x4000000000000000),
           ("+inf", 0x7FF0000000000000)]),
}


def wait_cycles(n=2):
    start = p.get("G_GCYCLES")
    deadline = time.time() + 5
    while p.get("G_GCYCLES") - start < n:
        if time.time() > deadline:
            raise RuntimeError("the cycle counter does not advance")
        time.sleep(0.005)


for kind, (type_name, name_a, name_b, bits_fmt, value_fmt, nans, others) in TYPES.items():
    def write(name, bits):
        _, byte, _ = p._sym(name)
        p.c.write(p._zone(name), byte, struct.pack(bits_fmt, bits))

    def value(bits):
        return struct.unpack(value_fmt, struct.pack(bits_fmt, bits))[0]

    pairs = [(f"{x} vs {y}", a, b, "none") for x, a in others for y, b in others]
    for n, nan in nans:
        pairs += [(f"NaN {n} vs {o}", nan, other, "left") for o, other in others]
        pairs += [(f"{o} vs NaN {n}", other, nan, "right") for o, other in others]
        pairs += [(f"NaN {n} vs NaN {m}", nan, second, "both") for m, second in nans]
    names = ["__ROOT~" + (kind + op).upper() for op, _, _ in OPS]
    counts = {}
    for label, a_bits, b_bits, side in pairs:
        write(name_a, a_bits)
        write(name_b, b_bits)
        wait_cycles()
        got = p.get_many(*names)
        a, b = value(a_bits), value(b_bits)
        for (op, text, ieee), result in zip(OPS, got):
            if side != "none":
                key = (text, side)
                counts.setdefault(key, [0, 0])[0 if result else 1] += 1
            p.check(f"{type_name} {label}: a {text} b = {result}", result == ieee(a, b), f"IEEE 754: {ieee(a, b)}")
    print(f"== {type_name}, pairs with NaN (true / false):")
    for op, text, _ in OPS:
        print(f"   a {text:2} b   " + "   ".join(f"{side} {counts[(text, side)][0]:2}/{counts[(text, side)][1]:2}"
                                            for side in ("left", "right", "both")))
p.finish()
