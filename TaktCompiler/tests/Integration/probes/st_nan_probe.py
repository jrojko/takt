"""Measures StNaNComparisons.st (plain ST) on a local simulator: all pairs of the sample bit patterns, REAL and LREAL.

argv: <host:port> <project dir> <results dir>.  Writes nan_probe.json (every measured pair) and prints, per type and
form, which results differ from IEEE 754. The exit code says only whether the measurement itself succeeded.
"""
import json
import math
import struct
import sys
import time
from pathlib import Path

from mosaic_sim import Plc, find_map

sys.stdout.reconfigure(line_buffering=True)
endpoint, project, results = sys.argv[1], Path(sys.argv[2]), Path(sys.argv[3])
if endpoint.split(":")[0] != "127.0.0.1":
    sys.exit("local simulator only")
p = Plc(endpoint, find_map(str(project)))

OPS = ["=", "<>", "<", ">", "<=", ">="]
FORMS = {"V": 8, "I": 6, "N": 6}
IEEE = [lambda a, b: a == b, lambda a, b: a != b, lambda a, b: a < b,
        lambda a, b: a > b, lambda a, b: a <= b, lambda a, b: a >= b]

# (label, bit pattern)
SAMPLES = {
    "R": [("qNaN+", 0x7FC00000), ("qNaN-", 0xFFC00000), ("sNaN+", 0x7F800001), ("NaN all ones", 0x7FFFFFFF),
          ("-inf", 0xFF800000), ("-max", 0xFF7FFFFF), ("-1", 0xBF800000), ("-0", 0x80000000), ("+0", 0x00000000),
          ("1", 0x3F800000), ("2", 0x40000000), ("+max", 0x7F7FFFFF), ("+inf", 0x7F800000)],
    "L": [("qNaN+", 0x7FF8000000000000), ("qNaN-", 0xFFF8000000000000), ("sNaN+ low word only", 0x7FF0000000000001),
          ("NaN all ones", 0x7FFFFFFFFFFFFFFF),
          ("-inf", 0xFFF0000000000000), ("-max", 0xFFEFFFFFFFFFFFFF), ("-1", 0xBFF0000000000000),
          ("-0", 0x8000000000000000), ("+0", 0x0000000000000000), ("1", 0x3FF0000000000000),
          ("1+ulp (differs in the low word)", 0x3FF0000000000001), ("2", 0x4000000000000000),
          ("+max", 0x7FEFFFFFFFFFFFFF), ("+inf", 0x7FF0000000000000)],
}
TYPES = {"R": ("REAL", 4, "<I", "<f"), "L": ("LREAL", 8, "<Q", "<d")}


def address(name):
    _, byte, _ = p._sym(name)
    return p._zone(name), byte


def write_bits(name, bits, kind):
    zone, byte = address(name)
    p.c.write(zone, byte, struct.pack(TYPES[kind][2], bits))


def read_bits(name, kind):
    zone, byte = address(name)
    size = TYPES[kind][1]
    return struct.unpack(TYPES[kind][2], bytes(p.c.read(zone, byte, size))[:size])[0]


def value(bits, kind):
    return struct.unpack(TYPES[kind][3], struct.pack(TYPES[kind][2], bits))[0]


def wait_cycles(n=2):
    """Waits until the program has run at least n more whole cycles."""
    start = p.get("GCYCLES")
    deadline = time.time() + 5
    while p.get("GCYCLES") - start < n:
        if time.time() > deadline:
            raise RuntimeError("the cycle counter does not advance")
        time.sleep(0.005)


def results_of(kind):
    """{"V": [...], "I": [...], "N": [...]} read with one request (the BOOL arrays are packed bits next to each other)."""
    symbols = {form: [p._sym(f"G{kind}{form}[{i}]") for i in range(count)] for form, count in FORMS.items()}
    every = [s for row in symbols.values() for s in row]
    start = min(byte for _, byte, _ in every)
    length = max(byte for _, byte, _ in every) - start + 1
    length += length % 2      # the K simulator pads some odd frames with a byte which the EPSNET client refuses
    data = p.c.read(p._zone(f"G{kind}V[0]"), start, length)
    return {form: [bool(data[byte - start] & (1 << bit)) for _, byte, bit in row] for form, row in symbols.items()}


report = {"endpoint": endpoint, "pairs": {}, "made": {}, "written_bits_kept": True}
wait_cycles()
for kind, samples in SAMPLES.items():
    type_name = TYPES[kind][0]
    rows = []
    for label_a, bits_a in samples:
        for label_b, bits_b in samples:
            write_bits(f"G{kind}A", bits_a, kind)
            write_bits(f"G{kind}B", bits_b, kind)
            wait_cycles()
            if read_bits(f"G{kind}A", kind) != bits_a or read_bits(f"G{kind}B", kind) != bits_b:
                report["written_bits_kept"] = False
            rows.append({"a": label_a, "b": label_b, "a_bits": f"{bits_a:X}", "b_bits": f"{bits_b:X}",
                         **results_of(kind)})
    report["pairs"][type_name] = rows
    print(f"{type_name}: {len(rows)} pairs measured")
    bits = dict(samples)
    ordinary, unordered = [], []
    for row in rows:
        a, b = value(bits[row["a"]], kind), value(bits[row["b"]], kind)
        (unordered if math.isnan(a) or math.isnan(b) else ordinary).append((row, a, b))
    print(f"== {type_name}: {len(ordinary)} pairs without NaN, {len(unordered)} pairs with NaN")
    for form in ("V", "I", "N"):
        wrong = []
        for row, a, b in ordinary:
            for i, op in enumerate(OPS):
                expected = IEEE[i](a, b) != (form == "N")
                if row[form][i] != expected:
                    wrong.append(f"{row['a']} {op} {row['b']} = {row[form][i]}")
        print(f"  form {form}, without NaN: {len(wrong)} results differ from IEEE 754" + "".join(f"\n    {w}" for w in wrong[:40]))
    self_wrong = [f"{row['a']}: a=a {row['V'][6]}, a<>a {row['V'][7]}" for row, a, b in ordinary + unordered
                  if row["V"][6] != (a == a) or row["V"][7] != (a != a)]
    print(f"  a = a, a <> a: {len(self_wrong)} pairs differ from IEEE 754: {sorted(set(self_wrong))}")
    for form in ("V", "I", "N"):
        print(f"  form {form}, with NaN (count of pairs per result):")
        for i, op in enumerate(OPS):
            expected = (op == "<>") != (form == "N")
            wrong = [(row["a"], row["b"]) for row, a, b in unordered if row[form][i] != expected]
            true = sum(row[form][i] for row, a, b in unordered)
            print(f"    {('NOT ' if form == 'N' else '') + 'a ' + op + ' b':10} True {true:3}  False {len(unordered) - true:3}"
                  f"  differs from IEEE 754 in {len(wrong):3}" + (f", e.g. {wrong[0]}" if wrong else ""))

# NaN produced by the PLC itself
write_bits("GINFR", 0x7F800000, "R")
write_bits("GINFL", 0x7FF0000000000000, "L")
p.set("GMAKE", 1)
wait_cycles()
for name, kind, how in (("GDIVR", "R", "0/0"), ("GDIVL", "L", "0/0"), ("GSUBR", "R", "inf - inf"), ("GSUBL", "L", "inf - inf")):
    bits = read_bits(name, kind)
    report["made"][name] = f"{bits:X}"
    print(f"made by the PLC, {TYPES[kind][0]} {how}: bits {bits:0{TYPES[kind][1] * 2}X}, NaN {math.isnan(value(bits, kind))}")
print("written bit patterns kept in the PLC:", report["written_bits_kept"])
p.set("GMAKE", 0)
wait_cycles()

(results / "nan_probe.json").write_text(json.dumps(report, indent=1), encoding="utf-8")
print("MEASUREMENT DONE")
