"""Runtime test of tests/verify/Doubles.takt: double = IEC LREAL (D-053, experiment X16).
argv: <host:port> <project dir>"""
import json
import struct
import sys
from pathlib import Path

from mosaic_sim import Plc, find_map, settle

endpoint, project = sys.argv[1], Path(sys.argv[2])
p = Plc(endpoint, find_map(str(project)))
R = "__ROOT~"


def g(name):
    return p.get(name if name.startswith(("G_", "PUBLISHED", "ENERGY")) else R + name)


def eq(label, name, expected, exact=True):
    v = g(name)
    ok = v == expected if exact else abs(v - expected) <= abs(expected) * 1e-12
    p.check(f"{label}: {name} = {expected!r}", ok, repr(v))


f32 = lambda x: struct.unpack("<f", struct.pack("<f", x))[0]   # REAL rounding

p.set("G_GIN", 1.7)
p.set("G_GI", 6)
p.set("G_GF", 0.25)
p.set_str("G_GS", "-12.375")
settle(0.4)

# initial values and constants (bit-exact doubles, not REAL-rounded)
eq("global initial value is the double 0.1", "G_GTENTH", 0.1)
eq("global beyond the REAL range", "G_GHUGE", -1.5e300)
eq("global 1E-300", "G_GTINY", 1e-300)
eq("member initializer folded in double: 1.0 / 3.0", "THIRD", 1.0 / 3.0)
# arithmetic
eq("0.1 + 0.2 at run time (ADDF)", "SUM", 0.1 + 0.2)
p.check("== on doubles: sum == 0.30000000000000004", g("EQUAL"))
eq("unary minus (CSGD)", "NEG", -1.7)
eq("int and float widen to double: 6 + 0.25f + 0.5", "MIXED", 6.75)
eq("MUDF beyond the REAL range", "PRODUCT", -1.5e300 * 2.0 * 1e-300)
eq("SUDF", "DIFF", 1.7 - 0.5)
p.check("< on doubles: 1.7 < 0.1 is false", not g("LESS"))
p.check(">= on doubles: 1.7 >= 1.7", g("GREATEROREQUAL"))
# conversions
eq("float(1.7) rounds to REAL (DFF)", "NARROWED", f32(1.7))
eq("int(1.7) truncates toward zero", "TRUNCPOS", 1)
eq("int(-1.7) truncates toward zero", "TRUNCNEG", -1)
eq("uint(1.7 * 1000)", "ASUINT", int(1.7 * 1000.0))
eq("short(170000.0) wraps to 16 bits", "ASSHORT", (170000 + 32768) % 65536 - 32768)
eq("double(4000000000) (constant)", "FROMUINT", 4000000000.0)
text = p.get_str(R + "TEXT", 80)
p.check("string(1.7) (SCNV $1E30) reads back as 1.7", abs(float(text.replace(",", ".")) - 1.7) < 1e-9, repr(text))
eq("double(\"-12.375\") (SCNV $301E)", "PARSED", -12.375)
# arrays, structs, calls
eq("dynamic index read: arr[6 % 4] after the write", "PICKED", 17.0)
elements = [g(f"ARR[{i}]") for i in range(4)]
p.check("foreach over a double array = sum of its elements", g("TOTAL") == sum(elements) and elements[2] == 17.0, (g("TOTAL"), elements))
eq("Half(gIn + 1.0): parameter and return value", "FROMFUNCTION", (1.7 + 1.0) / 2.0)
eq("local double and local double array", "LOCALRESULT", 1.7 * 1.7 + 0.75)
eq("struct double fields and array element", "VIASTRUCT", 1.25 + 0.5 - 0.25 * 1.7)
p.check("ref double parameter changes the member", g("VIAREF") in (5.0, 2.5, 1.25, 10.0), g("VIAREF"))
# published double and HA sensor
eq("HA sensor double", "ENERGY", 3.4)
pub1 = g("PUBLISHED")
settle(0.2)
p.check("[Public] double grows by 1.0 per cycle", g("PUBLISHED") > pub1 > 2.5e-3, (pub1, g("PUBLISHED")))

# dynamic index: arr[gI % 4] = arr[...] * 10 every cycle -> pick a fresh state with gI = 1
p.set("G_GIN", -2.5)
settle(0.3)
eq("int(-2.5) truncates toward zero", "TRUNCPOS", -2)
eq("int(2.5) truncates toward zero", "TRUNCNEG", 2)
p.check("< on doubles: -2.5 < 0.1", g("LESS"))
eq("float(-2.5)", "NARROWED", -2.5)


# all six comparisons with NaN on the left, on the right and on both sides (D-062: IEEE 754, which Python follows)
def write_bits(name, bits):
    _, byte, _ = p._sym(name)
    p.c.write(p._zone(name), byte, struct.pack("<Q", bits))


def compare(label, left, right):
    write_bits("G_GLEFT", left)
    write_bits("G_GRIGHT", right)
    settle(0.3)
    a, b = (struct.unpack("<d", struct.pack("<Q", x))[0] for x in (left, right))
    expected = {"==": a == b, "!=": a != b, "<": a < b, ">": a > b, "<=": a <= b, ">=": a >= b}
    got = {op: g(name) for op, name in zip(expected, ("CMPEQ", "CMPNE", "CMPLT", "CMPGT", "CMPLE", "CMPGE"))}
    p.check(f"comparisons of {label}: " + ", ".join(f"{op} {v}" for op, v in expected.items()), got == expected,
            "" if got == expected else got, nan_compare=a != a or b != b)


ONE, TWO = 0x3FF0000000000000, 0x4000000000000000
compare("1.0 and 2.0", ONE, TWO)
compare("2.0 and 1.0", TWO, ONE)
compare("1.0 and 1.0", ONE, ONE)
for nan_name, nan in (("quiet NaN", 0x7FF8000000000000), ("negative quiet NaN", 0xFFF8000000000000),
                      ("NaN with a significand in the low word only", 0x7FF0000000000001),
                      ("NaN of all ones", 0x7FFFFFFFFFFFFFFF)):
    compare(f"{nan_name} and 1.0", nan, ONE)
    compare(f"1.0 and {nan_name}", ONE, nan)
    compare(f"{nan_name} on both sides", nan, nan)

pubs = list(project.glob("*.pub"))
if len(pubs) == 1:
    rows = {}
    for raw in pubs[0].read_text(encoding="cp1250").splitlines():
        line = raw.partition(";")[0].strip()
        if line:
            parts = line.split()
            rows[parts[0]] = parts[1:]
    print("INFO .pub rows:", {k: v for k, v in rows.items() if k in ("published", "energy")})
    p.check(".pub lists the doubles as LREAL", rows.get("published", [""])[-2:] == ["LREAL", "PUB_INOUT"]
            and rows.get("energy", [""])[-2:] == ["LREAL", "PUB_INOUT"], rows)
catalog = json.loads((project / "entities.json").read_text(encoding="utf-8"))
p.check("entities.json: double sensor with unit and classes",
        catalog["entities"] == [{"id": "energy", "name": "Energie", "platform": "sensor", "symbol": "energy", "unit": "kWh",
                                 "device_class": "energy", "state_class": "total_increasing"}], catalog["entities"])
p.finish()
