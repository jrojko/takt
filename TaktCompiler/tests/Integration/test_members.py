"""Runtime test of tests/verify/Members.takt: L18, L19, L29, L35, L39, L48-L50, V15, V16, X07.
argv: <host:port> <project dir>"""
import math
import struct
import sys
from mosaic_sim import Plc, find_map, settle

p = Plc(sys.argv[1], find_map(sys.argv[2]))
INF, NAN = math.inf, math.nan
CAPACITY = {"GREETING1": 24, "GREETING2": 24, "TITLE": 8, "COMPACTED": 32, "TEMPLATED": 48,
            "PUREORDER": 48, "AROUNDCALLS": 48, "SAMEBLOCK": 48, "OLDTEXT": 48, "CELLSAFTER": 48,
            "VIAINTERFACE": 48, "MIXEDWIDTHS": 48}
for _name in ("DIRECT", "INTERFACE", "EXPLICIT", "AGAIN", "NESTEDOMITTED", "NESTEDEXPLICIT", "SAME", "SAMEAGAIN",
              "TEXTS", "EARLY", "WIDE", "VOID", "BOOT"):
    CAPACITY["REST" + _name] = 48


def f32(value):
    """The value rounded to the 32-bit REAL of the PLC."""
    return struct.unpack("<f", struct.pack("<f", value))[0]


def model(a, b, c, x, y, register, word):
    """Expected values of every output, computed from the rules of the language."""
    m = {}
    x = f32(x)
    # L18
    m["DEFAULTS1"] = a * 10000 + 20 * 100 + 3
    m["DEFAULTS2"] = a * 10000 + 7 * 100 + 3
    m["DEFAULTS3"] = a * 10000 + 20 * 100 + 9
    m["DEFAULTS4"] = a * 10000 + 20 * 100 + 8
    m["DEFAULTTRACE"] = 12
    m["GREETING1"] = "all/7"
    m["GREETING2"] = "all/0"
    m["WAITED"] = 30 * 60 * 1000
    m["DIRECT"] = 7
    m["THROUGH"] = 5
    # L19
    m["SPLITCALLS"] = 5
    m["TENS"] = a // 10
    m["ONES"] = (a + 1) % 10
    m["DISCARDTRACE"] = 3
    # L29
    m["SELECTED"] = 1100 + b + (100 + (b + 1) % 4) * 10000
    m["SELECTEDCELL"] = 1100 + b
    m["PAIRY"] = 2 * a * 10 + 1
    m["REFLEVEL"] = 5 * 100 + b
    # L35
    m["SETTRACE"] = 12
    m["READTWICE"] = 2 * a
    m["GETS"] = 2
    m["SETS"] = 2
    m["LITLAMPS"] = int(a > 0) + 1
    m["ISON"] = a > 0
    m["ISOFF"] = not a > 0
    m["LAMPTOTAL"] = a + 5
    m["TITLE"] = word[:8]
    m["NARROW"] = a % 256
    # L39
    low = x
    high = f32(low + 1.5)
    m["WARMER"] = f32(high - 0.25)
    m["ABOVE"] = high > low
    m["SAME"] = high == f32(low + 1.5)
    m["PERCENT"] = a % 100 + 20
    m["COUNTED"] = a + b - 1
    # L48, L49
    m["BIT"] = bool(register >> c & 1)
    written = register ^ (1 << c)
    other = (c + 8) % 16
    written = written | (1 << other) if a > 0 else written & ~(1 << other)
    m["WRITTEN"] = written & 0xFFFF
    m["HIGHBYTE"] = 129 * 1000
    m["REFERENCED"] = (written | 1) & 0x7FFF
    m["CHANGEDBYVALUE"] = 0xF1
    m["WIDE"] = (1 << 31) | (1 << c)
    m["BITTRACE"] = 41 if register >> c & 1 else 40
    m["NIBBLE"] = register >> 4 & 15
    m["INSERTED"] = (register & ~0x0F00) | (a % 16 << 8)
    m["WHOLEREAD"] = 0xAABBCCDD
    m["TOPBIT"] = 1
    m["WIDEINSERTED"] = (0xAABBCCDD & ~0x00FFFF00) | (register << 8)
    # L50: Fire 1, Intrusion 2, Water 4, Heat 8, Emergency 5
    first, second = a % 16, c % 16
    m["ORFLAGS"] = first | second
    m["ANDFLAGS"] = first & second
    m["XORFLAGS"] = first ^ second
    m["NOTFLAGS"] = first ^ 0xFFFF
    m["HASANY"] = first & second != 0
    m["HASALL"] = first & second == second
    m["ANYNONE"] = False
    m["ALLNONE"] = True
    m["COMPOUND"] = ((first | 8) & (second | 8 | 1)) ^ 5
    m["METHODS"] = ((first | second) & ~4 & 0xFFFF) ^ 2
    m["FLAGTRACE"] = 56
    m["INDEXED"] = (a % 16) * 100 ** (2 - c % 3)
    m["BYTENOT"] = 127 * 1000 + (255 ^ a % 256)
    # V15
    m["INTMIN"] = -2 ** 31
    m["INTMAX"] = 2 ** 31 - 1
    m["SHORTMIN"] = -32768
    m["SBYTEMIN"] = -128
    m["USHORTMAX"] = 65535
    m["UINTMAX"] = 2 ** 32 - 1
    m["BYTEMAX"] = 255
    m["WIDTHS"] = 8 * 1000000 + 16 * 10000 + 32 * 100 + 16
    m["FLOATLIMITS"] = math.isfinite(x)
    m["PERCENTMAX"] = 255
    # V16
    for prefix, value in (("F", x), ("D", y)):
        m[prefix + "NAN"] = math.isnan(value)
        m[prefix + "FINITE"] = math.isfinite(value)
        m[prefix + "INFINITY"] = math.isinf(value)
    for prefix in ("STORED", "WIDE"):
        m[prefix + "NAN"] = NAN
        m[prefix + "PLUS"] = INF
        m[prefix + "MINUS"] = -INF
    m["READS"] = 1
    m["READNAN"] = math.isnan(x)
    m["NOMINALNAN"] = math.isnan(x)
    m["CONSTANTPREDICATES"] = True
    # X07
    m["COMPACTED"] = "A B C"
    m["TEMPLATED"] = f"Value: {a} Word: [{word}]"
    # reordered named arguments: calls run in written order, a value written before a call is read before it
    cells = [10, 11, 12, 13]
    m["PUREORDER"] = f"{-a}/{a * 2}/{cells[b]}/{a + 4}"
    m["AROUNDCALLS"] = f"{a + 3000}/{a + 1000}/{a + 1000}/{a}"       # p/q/r/s, written s, r, q, p
    m["AROUNDTRACE"] = 12
    m["SAMEBLOCK"] = f"{a + 3}/{a + 2}/{len('8/2/3/9')}/{a + 1}"
    m["OLDTEXT"] = f"{word[:12]}:1"
    cells[b] += 50 * 3
    m["CELLSAFTER"] = "/".join(map(str, cells + [(b + 1) % 4]))
    m["VIAINTERFACE"] = f"{a + 6}/2/{a + 5}"                         # the default of 'q' comes from the interface
    m["MIXEDWIDTHS"] = f"{a * 3}/{a % 256}/{int(a > 5)}/{a * 2}"
    # omitted defaults rest in the parameter block: the interface and the type differ, explicit calls leave nothing behind
    m["RESTDIRECT"] = "15/type:5:-"                                  # direct call: the defaults of the type
    m["RESTINTERFACE"] = "6/if:2:-"                                  # through the interface: the defaults of the interface
    m["RESTEXPLICIT"] = "27/x:9:-"
    m["RESTAGAIN"] = "6/if:2:-"                                      # at rest again after the explicit call
    m["RESTNESTEDOMITTED"] = "122/if:2:if:2"                         # 60 * 2 + the nested call, whose own values survive
    m["RESTNESTEDEXPLICIT"] = "809/q:4:in:9"
    m["RESTSAME"] = f"{a * 7}/s:7"
    m["RESTSAMEAGAIN"] = f"{a * 2}/if:2"
    m["RESTTEXTS"] = "x!5/9|dflt!5/3|y?1/3|dflt?1/3"
    m["RESTWIDE"] = f"-1/{a * 15}/{a * 4}/{a * 15}/1{int(10 <= a <= 20)}{int(a >= 10)}{int(10 <= a <= 20)}"
    m["RESTVOID"] = "112"
    m["RESTEARLY"] = f"dflt{'!' if a > 2 else '?'}{a}/3"
    m["RESTBOOT"] = "12003/all/7/5/dflt?0/3"                          # called from the startup handler
    return m


def same(actual, expected):
    if isinstance(expected, float) and math.isnan(expected):
        return math.isnan(actual)
    return actual == expected


# A, B (0..3), C (bit 0..15), REAL, LREAL, register, text
VECTORS = [
    (0, 0, 0, 10.5, 1.5, 0x0000, "plain"),
    (1, 1, 1, -3.25, -2.5, 0xFFFF, "a  b"),
    (7, 2, 7, 0.0, 0.0, 0x00A5, ""),
    (42, 3, 8, -0.0, -0.0, 0x8001, "  edges  "),
    (99, 0, 15, NAN, NAN, 0x1234, "twelve chars"),
    (15, 1, 12, INF, INF, 0x5AF0, "x"),
    (100, 2, 4, -INF, -INF, 0x7FFE, "y"),
    (300, 3, 5, 1e-45, 5e-324, 0xC3C3, "z"),
    (6, 1, 2, 3.0e38, 1.7e308, 0x0F0F, "last"),
]

for index, (a, b, c, x, y, register, word) in enumerate(VECTORS):
    p.set("G_RUN", False)
    p.set("G_A", a)
    p.set("G_B", b)
    p.set("G_C", c)
    p.set("G_X", x)
    p.set("G_Y", y)
    p.set("G_REGISTER", register)
    p.set_str("G_WORD", word)
    settle(0.3)
    p.set("G_RUN", True)
    settle(0.4)
    case = f"A={a} B={b} C={c} X={x} Y={y} R={register:#06x} word={word!r}"
    for name, expected in model(a, b, c, x, y, register, word).items():
        key = "G_" + name
        actual = p.get_str(key, CAPACITY[name]) if isinstance(expected, str) else p.get(key)
        p.check(f"{name} [{index}: {case}] = {expected!r}", same(actual, expected), repr(actual),
                nan_compare=name in ("SAME", "FLOATLIMITS") and math.isnan(x))

p.finish()
