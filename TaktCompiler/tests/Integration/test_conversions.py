"""Runtime test of tests/verify/Conversions.takt: sbyte (D-044), explicit conversions (D-045), enums (D-046).
argv: <host:port> <project dir>"""
import sys
from mosaic_sim import Plc, find_map, settle

p = Plc(sys.argv[1], find_map(sys.argv[2]))
R = "__ROOT~"


def eq(label, name, expected):
    v = p.get(R + name)
    p.check(f"{label}: {name} = {expected}", v == expected, v)


def near(label, name, expected, tol=1e-3):
    v = p.get(R + name)
    p.check(f"{label}: {name} ~ {expected}", abs(v - expected) <= tol * max(1.0, abs(expected)), v)


p.set("G_FIN", 2.7)
p.set("G_IIN", 300)
settle(0.4)

# sbyte (SINT): sign kept on load (EXTB), implicit widening, array image with negative values
eq("sbyte global initial value -100", "S8", -100)
eq("sbyte -> int keeps the sign", "SWIDE", -100)
near("sbyte -> float", "SREAL", -100.0)
eq("sbyte -> short implicitly", "SSHORT", -100)
eq("sbyte array [-1, -2, 127] + foreach", "SARRSUM", 124)

# REAL -> integer
eq("int(2.7) truncates toward zero", "FTRUNC", 2)
eq("uint(2.7 * 2.7)", "FU", 7)
eq("short(2.7 * 10000.0)", "FSHORT", 27000)

# integer narrowing wraps around
eq("byte(300) = 300 & 0xFF", "TOBYTE", 44)
eq("sbyte(300)", "TOSBYTE", 44)
eq("ushort(300)", "TOUSHORT", 300)
eq("short(300000) wraps to -27680", "TOSHORT", -27680)
eq("uint(300)", "TOUINT", 300)
near("float(300) / 2.0", "IREAL", 150.0)
near("float(uint 300)", "UREAL", 300.0)
eq("time(300) = 300 ms", "TFROMINT", 300)
eq("int(300ms + 1s)", "MSFROMTIME", 1300)
eq("folded: int(2.9) + int(-2.9) * 10 + int(byte(255)) * 100", "CONSTCONV", 25482)

# enums
eq("enum default value 0 (Level.Normal)", "LEVELRAW", 0)
eq("int(command) * 100 + int(JalCmd.NightOff)", "CMDRAW", 106)
eq("JalCmd(300 % 7)", "FROMINT", 6)
p.check("Level(300) == Level.High is false", not p.get(R + "ISHIGH"))
p.check("enum ordering: Level.Low < Level.High && fromInt >= JalCmd.None", p.get(R + "ORDERED"))
eq("enum in-port: blind.last = JalCmd.Up", "BLINDLAST", 1)
eq("enum compare in a component: blind.pos rises to 100", "POSITION", 100)

p.set("G_FIN", -2.7)
p.set("G_IIN", -1)
p.set("G_SIN", -128)
settle(0.3)
eq("sbyte -128 -> int", "SWIDE", -128)
eq("int(-2.7) truncates toward zero", "FTRUNC", -2)
eq("short(-2.7 * 10000.0)", "FSHORT", -27000)
eq("byte(-1) = 255", "TOBYTE", 255)
eq("sbyte(-1) = -1", "TOSBYTE", -1)
eq("ushort(-1) = 65535", "TOUSHORT", 65535)
eq("short(-1000)", "TOSHORT", -1000)
eq("uint(-1) = 4294967295", "TOUINT", 4294967295)
near("float(-1) / 2.0", "IREAL", -0.5)
near("float(uint 4294967295)", "UREAL", 4294967296.0)
eq("time(-1)", "TFROMINT", -1)
eq("JalCmd(-1 % 7) wraps into the byte enum", "FROMINT", 255)

p.set("G_IIN", 10)
settle(0.3)
p.check("Level(10) == Level.High", p.get(R + "ISHIGH"))
eq("JalCmd(10 % 7)", "FROMINT", 3)
p.finish()
