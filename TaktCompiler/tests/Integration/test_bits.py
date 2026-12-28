"""Runtime test of tests/verify/Bits.takt: word, dword, & | ^ ~ << >> and hex literals (D-048).
argv: <host:port> <project dir>"""
import sys
from mosaic_sim import Plc, find_map, settle

p = Plc(sys.argv[1], find_map(sys.argv[2]))
R = "__ROOT~"


def eq(label, name, expected):
    v = p.get(R + name)
    p.check(f"{label}: {name} = {expected:#x}" if isinstance(expected, int) and expected >= 0 else f"{label}: {name} = {expected}",
            v == expected, hex(v) if isinstance(v, int) and v >= 0 else v)


p.set("G_DIN", 0x12345678)
p.set("G_WIN", 0x1234)
p.set("G_BIN", 0xAB)
p.set("G_UIN", 5)
p.set("G_IIN", -2)
p.set("G_NIN", 3)
p.set("G_NBIG", 33)
p.set("G_P", True)
p.set("G_Q", False)
settle(0.4)

eq("word &", "ANDW", 0x0034)
eq("word |", "ORW", 0x9234)
eq("word ^", "XORW", 0xEDCB)
eq("~word keeps 16 bits", "NOTW", 0xEDCB)
eq("word << 8 drops bits above 16", "SHLW", 0x3400)
eq("dword << n", "SHLD", 0x91A2B3C0)
eq("dword >> 4 (logical)", "SHRD", 0x01234567)
eq("shift count 33 = 1 (modulo 32)", "SHLMOD", 0x2468ACF0)
p.check("(dIn & (1 << 3)) != 0", p.get(R + "BITTEST"))
eq("dIn | 1 << 31 (<< binds tighter than |)", "DSET", 0x92345678)
p.check("word == hex constant", p.get(R + "EQW"))
eq("word global with hex initial value", "MASKCOPY", 0x00F0)
eq("wIn & ~0x00FF (constant taken as 0xFF00)", "CLEARLOW", 0x1200)

eq("~byte keeps 8 bits", "NOTB", 0x54)
eq("byte << 4 keeps 8 bits", "SHLB", 0xB0)
eq("byte >> n", "SHRB", 0x15)
eq("int & 0xFF with negative int", "IAND", 0xFE)
eq("~int", "INOT", 1)
eq("int ^ -1", "IXOR", 1)
eq("uint | 0x80000000", "UOR", 0x80000005)

p.check("bool & (true & false)", not p.get(R + "PQAND"))
p.check("bool | (true | false)", p.get(R + "PQOR"))
p.check("bool ^ (true ^ false)", p.get(R + "PQXOR"))

eq("word(-2)", "WFROMINT", 0xFFFE)
eq("dword(-2)", "DFROMINT", 0xFFFFFFFE)
eq("uint(dword)", "UFROMD", 0x12345678)
eq("int(word)", "IFROMW", 0x1234)
eq("word(dword) = low 16 bits", "WFROMD", 0x5678)
eq("word -> dword implicitly", "DFROMW", 0x1234)
eq("byte -> word implicitly", "WFROMB", 0xAB)
eq("uint -> dword implicitly", "DFROMU", 5)

eq("hex literal 0xDEADBEEF", "HEXC", 0xDEADBEEF)
eq("folded ~0x0F & 0xFF", "HEXFOLD", 0xF0)
eq("foreach over word array, acc | w", "ACC", 0x8003)
eq("word function: w << 8 | w >> 8", "SWAPPED", 0x3412)

p.set("G_NIN", 31)
p.set("G_Q", True)
settle(0.3)
eq("dword << 31", "SHLD", 0)
p.check("bit 31 of 0x12345678 is clear", not p.get(R + "BITTEST"))
eq("byte >> 31", "SHRB", 0)
p.check("bool ^ (true ^ true)", not p.get(R + "PQXOR"))
p.check("bool & (true & true)", p.get(R + "PQAND"))
p.finish()
