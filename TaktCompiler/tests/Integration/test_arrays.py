"""Runtime test of tests/verify/Arrays.takt: arrays with bounds and several dimensions (D-054, X15), imported IEC
arrays, and the operator ?: (D-055). The map lists every array with a flat index from 0: NAME[i]{written index}.
argv: <host:port> <project dir>"""
import sys

from mosaic_sim import Plc, find_map, settle

p = Plc(sys.argv[1], find_map(sys.argv[2]))
R = "__ROOT~"


def g(name):
    return p.get(name if name.startswith(("G_", "IECSHIFT", "IECNEG", "IECM", "IECREC")) else R + name)


def eq(label, name, expected):
    v = g(name)
    p.check(f"{label}: {name} = {expected!r}", v == expected, repr(v))


def flat(label, name, index, expected):
    eq(label, f"{name}[{index}]", expected)


p.set("G_IDX", 1)
p.set("G_ROW", 1)
p.set("G_COL", 2)
settle(0.4)

# --- bounds ------------------------------------------------------------------------------------------------------
eq("scores[1] is the first element (written as scores[idx] in the cycle before)", "FIRST", 101)
eq("scores[5] is the last element", "LAST", 5)
flat("scores[idx] = 100 + idx with idx = 1 writes flat element 0", "SCORES", 0, 101)
flat("order[slotIdx] = Bump() with idx = 1 writes element 1, not element 2 (the address is taken first)", "ORDER", 0, 70)
flat("... the element after it is untouched", "ORDER", 1, 0)
flat("pure[idx] = scores[idx] + 1 with idx = 1", "PURE", 0, 102)
flat("other elements keep their initial values", "SCORES", 1, 2)
flat("offs[2] is flat element 4", "OFFS", 4, 20)
flat("offs[-2] = -20, then offs[idx - 3] with idx = 1 is offs[-2] = flat element 0 = 7", "OFFS", 0, 7)
eq("global gScores[idx] with bounds 1..5", "FROMGLOBAL", 10)
s = p.get_str(R + "PICKED", 8)
p.check("string array names[idx % 3 + 1] = names[2] = 'bb'", s == "bb", repr(s))
eq("struct field with bounds: cells[2].d[-1] + cells[1].d[1] = -50 + 5", "FROMSTRUCT", -45)
# --- several dimensions ------------------------------------------------------------------------------------------
eq("m[2, 3] (constant indices, nested initializer)", "MCONST", 12)
eq("m[row, col] = m[1, 2] (dynamic)", "MDYN", 7)
flat("m1[1, 1] is flat element 0", "M1", 0, 11)
flat("m1[3, 4] is flat element 11", "M1", 11, 34)
flat("m1[row + 1, col + 1] = m1[2, 3] is flat (2-1)*4 + (3-1) = 6", "M1", 6, 77)
eq("foreach over a 2D array, row by row: 1 + ... + 12", "TOTAL", 78)
flat("grid[1, 0] of float[2, 2] is flat element 2", "GRID", 2, 2.5)
# --- IEC arrays (Arrays_user.st) ---------------------------------------------------------------------------------
flat("IEC ARRAY[1..5]: iecShift[1] is element 0", "IECSHIFT", 0, 11)
flat("IEC ARRAY[1..5]: iecShift[5] is element 4", "IECSHIFT", 4, 55)
flat("IEC ARRAY[-2..2] OF DINT: iecNeg[-2]", "IECNEG", 0, -2)
flat("IEC ARRAY[-2..2] OF DINT: iecNeg[2]", "IECNEG", 4, 2)
flat("IEC ARRAY[0..2, 0..3]: iecM[1, 2] = element 6", "IECM", 6, 77)   # iecM[row, col] = 77 overwrites 12 (row 1, col 2)
flat("IEC ARRAY[1..3, 1..4]: iecM1[3, 4] = element 11", "IECM1", 11, 34)
flat("IEC STRUCT member ARRAY[1..3] OF REAL: iecRec.v[3]", "IECREC~V", 2, 3.5)
p.check("IEC STRUCT member ARRAY[0..1, 0..1] OF BOOL: iecRec.g[1, 0] = element 2", p.get("IECREC~G[2]") and not p.get("IECREC~G[1]"))
eq("Takt reads IEC arrays: iecShift[1] + iecNeg[-2]", "IECREAD", 11 - 2)
# --- ?: ----------------------------------------------------------------------------------------------------------
eq("?: false branch: -idx", "TERN", -1)
eq("?: with array elements", "LARGER", g("SCORES[1]") if g("SCORES[1]") > g("SCORES[0]") else g("SCORES[0]"))
w = p.get_str(R + "LABELTEXT", 8)
p.check("nested ?: with strings: idx = 1 -> 'jedna'", w == "jedna", repr(w))
eq("?: double / float literal -> double, false branch 0.25", "DSEL", 0.25)
eq("?: time values: 500ms", "DELAY", 500)
c1 = g("CALLS")
settle(0.2)
eq("the branch not chosen is not evaluated: Half not called", "CALLS", c1)
eq("halfOrZero = 0", "HALFORZERO", 0)

p.set("G_IDX", 3)
p.set("G_ROW", 2)
p.set("G_COL", 3)
settle(0.3)
eq("?: true branch: idx * 10", "TERN", 30)
w = p.get_str(R + "LABELTEXT", 8)
p.check("nested ?: with strings: idx = 3 -> 'hodně' (CP1250)", w == "hodně", repr(w))
eq("?: double true branch", "DSEL", 0.125)
eq("?: time values: 2s", "DELAY", 2000)
eq("halfOrZero = Half(3) = 1", "HALFORZERO", 1)
c2 = g("CALLS")
settle(0.2)
p.check("the chosen branch runs every cycle: Half called", g("CALLS") > c2 > c1, (c1, c2, g("CALLS")))
flat("offs[idx - 3] with idx = 3 is offs[0] = flat element 2", "OFFS", 2, 7)
flat("order[slotIdx] = Bump() writes the element named before the call (idx = 3)", "ORDER", 2, 70)
flat("... and not the one named after it", "ORDER", 3, 0)
eq("Bump changed the index after the address was taken", "SLOTIDX", 4)
flat("pure[idx] = scores[idx] + 1 with idx = 3", "PURE", 2, 104)
flat("scores[3] = 103", "SCORES", 2, 103)
eq("m[row, col] = m[2, 3] (dynamic, last element)", "MDYN", 12)
flat("IEC iecM[row, col] = iecM[2, 3] = element 11", "IECM", 11, 77)
eq("gScores[3]", "FROMGLOBAL", 30)
p.finish()
