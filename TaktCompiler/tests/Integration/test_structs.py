"""Runtime test of tests/verify/Structs.takt: struct (D-049) and the IEC STRUCT globals of Structs_user.st.
argv: <host:port> <project dir>"""
import sys
from mosaic_sim import Plc, find_map, settle

p = Plc(sys.argv[1], find_map(sys.argv[2]))
R = "__ROOT~"


def eq(label, name, expected, tol=None):
    v = p.get(name)
    ok = v == expected if tol is None else abs(v - expected) <= tol
    p.check(f"{label}: {name} = {expected}", ok, v)


p.set("G_TIN", 1)          # command 'up' for zal_101
p.set("G_IDX", 1)
p.set("G_ALARMIN", True)
settle(1.0)                # the blind needs 10 cycles to reach 100

# defaults and initializers
eq("struct field default", R + "CFG~UP", 1)
eq("default of a nested array of structs", R + "CFG~LIMITS[1]~VALUE", 100)
p.check("default bool in a nested struct", p.get(R + "CFG~LIMITS[1]~MOVING"))
p.check("default bool field", p.get(R + "CFG~ENABLED"))
eq("default float field", R + "CFG~GAIN", 0.5, 1e-6)
eq("initializer overrides a default", R + "CFG2~UP", 7)
eq("field not named keeps its default", R + "CFG2~DOWN", 2)
eq("initializer of an array of structs", R + "CFG2~LIMITS[0]~VALUE", 5)
eq("struct global: override", "G_GCFG~DOWN", 3)
eq("struct global: default", "G_GCFG~UP", 1)
eq("struct global read in a method", R + "GLOBALDOWN", 3)

# IEC STRUCT global through a reference port (T_JAL zal_101) and Takt struct through an in port
eq("ref T_JAL port: blind moved zal_101 up to the limit from cfg", "ZAL_101~POS", 100)
p.check("bool field of an IEC struct written through the reference", p.get("ZAL_101~NAHORU"))
p.check("other bool field stays false", not p.get("ZAL_101~DOLU"))
eq("struct member of a component", R + "BLIND~LAST~VALUE", 100)
eq("10 steps", R + "BLIND~STEPS", 10)

# copies
eq("IEC global field written directly", "ZAL_103~SP", 42)
eq("copy of an IEC struct global into a member", R + "COPY103~SP", 42)
p.check("bool field copied", p.get(R + "COPY103~T3"))
eq("the copy is independent (cmd changed in the copy only)", "ZAL_103~CMD", 0)
eq("field of the copy written back to the global", "ZAL_103~REZIM", 9)
p.check("T_EZS: bool field from a Takt input", p.get("EZS~POPLACH"))
eq("T_EZS: REAL field", "EZS~VLHKOST", 55.5, 1e-4)
p.check("T_EZS copied", p.get(R + "EZSCOPY~POPLACH"))
eq("T_EZS REAL copied", R + "EZSCOPY~VLHKOST", 55.5, 1e-4)
eq("Takt struct copy, then a field changed", R + "CFGCOPY~UP", 99)
eq("nested array copied", R + "CFGCOPY~LIMITS[0]~VALUE", 5)
p.check("source of the copy unchanged, nested bool copied", p.get(R + "COPYINDEPENDENT"))

# arrays of structs, parameters
eq("element copy with a run-time index", R + "HISTORY[1]~VALUE", 100)
p.check("bool of an element copied", p.get(R + "HISTORY[1]~MOVING"))
p.check("member of an element written", p.get(R + "HISTORY[0]~MOVING"))
h2, cycles = p.get_many(R + "HISTORY[2]~VALUE", R + "CYCLES")
p.check("ref Pos parameter: Bump increments every cycle", h2 == cycles % 256, (h2, cycles))
eq("value parameters and out parameter: Average", R + "AVG~VALUE", 5)
p.check("out parameter bool", p.get(R + "AVG~MOVING"))
eq("value parameter is a copy (caller unchanged)", R + "CFG2~LIMITS[0]~VALUE", 5)

# local structs
eq("local struct gets the defaults: 1 * 100 + 100", R + "LOCALUP", 200)
eq("local struct float default", R + "LOCALGAINX10", 5)
eq("local struct starts cleared on every call, local copy", R + "ZEROCHECK", 77)
eq("foreach over an array of structs", R + "LOOPSUM", 11)

# command 'down'
p.set("G_TIN", 2)
p.set("G_ALARMIN", False)
settle(1.0)
eq("ref T_JAL port: blind moved down to the lower limit", "ZAL_101~POS", 0)
p.check("dolu set through the reference", p.get("ZAL_101~DOLU"))
p.check("T_EZS poplach follows the input", not p.get("EZS~POPLACH"))
p.finish()
