"""Runtime test of tests/verify/Types.takt (stage D). argv: <host:port> <project dir>"""
import sys
from mosaic_sim import Plc, find_map, settle

p = Plc(sys.argv[1], find_map(sys.argv[2]))
R = "__ROOT~"

p.set("G_IN1", 3)
p.set("G_FIN", 2.5)
settle(0.3)

c1, c2 = p.get_many(R + "C1~N", R + "C2~N")
p.check("reference to an instance (direct.Bump(1)) and interface port (any.Bump(10)): c2 = 10 * c1", c1 > 0 and c2 == 10 * c1, (c1, c2))
p.check("interface call with return value: probe.seen = c2 of that cycle", 0 < p.get(R + "PROBE~SEEN") <= p.get(R + "C2~N"))
p.check("fixed reference array + foreach (ref int): probe.sum = x + y = 15", p.get(R + "PROBE~SUM") == 15, p.get(R + "PROBE~SUM"))
p.check("foreach over int array: total = 15", p.get(R + "TOTAL") == 15, p.get(R + "TOTAL"))
p.check("dynamic index read: values[3] * 10 = 40", p.get(R + "IDXSUM") == 40, p.get(R + "IDXSUM"))
m0, m1, m2 = p.get_many(R + "MANY[0]~N", R + "MANY[1]~N", R + "MANY[2]~N")
p.check("array of instances, methods with dynamic index: many = k, 2k, 3k", m0 > 0 and (m1, m2) == (2 * m0, 3 * m0), (m0, m1, m2))
avg = p.get(R + "AVG")
p.check("float array and arithmetic: avg((2.5, 5.0, 1.5)) = 3.0", abs(avg - 3.0) < 1e-6, avg)
p.check("short -> float (EXTW + ILF): scaled = -5.0", abs(p.get(R + "SCALED") + 5.0) < 1e-6, p.get(R + "SCALED"))
p.check("short arithmetic with sign: sExt = -5 * 1000 = -5000", p.get(R + "SEXT") == -5000, p.get(R + "SEXT"))
p.check("ushort widened: usSum = 65000 + 1000 = 66000", p.get(R + "USSUM") == 66000, p.get(R + "USSUM"))
p.check("byte widened: bSum = 200 + 200 = 400", p.get(R + "BSUM") == 400, p.get(R + "BSUM"))
p.check("1s + 500ms = 1500ms", p.get(R + "T2") == 1500, p.get(R + "T2"))
p.check("IEC function !fin.IsFinite for 2.5 = false", not p.get(R + "INVALID"))
p.check("explicit call order: Step(1); Step(2); Step(3) -> 123", p.get(R + "ORDER") == 123, p.get(R + "ORDER"))
p.check("global bool array, dynamic write: bits[3] = true", p.get("G_BITS[3]"))
# The Mosaic map lists elements of a bool-array MEMBER at a wrong byte (experiment X6), so the program counts them itself.
p.check("member bool array, dynamic write + foreach over bool: flags[0], flags[3] -> flagCount = 2", p.get(R + "FLAGCOUNT") == 2, p.get(R + "FLAGCOUNT"))
p.check("bits[0] && bits[1] still false", not p.get(R + "BITSALL"))
p.set("G_IN1", 0); settle(0.2)
p.set("G_IN1", 1); settle(0.2)
p.check("bits[0] and bits[1] set by dynamic index -> bitsAll", p.get(R + "BITSALL"))
p.check("flags[1] added -> flagCount = 3", p.get(R + "FLAGCOUNT") == 3, p.get(R + "FLAGCOUNT"))
k1 = p.get("G_KEEP"); settle(0.2)
p.check("retain global counts (#rem)", p.get("G_KEEP") > k1, (k1, p.get("G_KEEP")))
p.set("G_FIN", float("inf"))   # +INF in single precision
settle(0.2)
p.check("!fin.IsFinite for +INF", p.get(R + "INVALID"))
p.finish()
