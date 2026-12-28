"""Runtime test of tests/verify/StMath.takt: sin, cos, tan, asin, acos, atan, sqrt, deg, rad of float and double (D-072),
compared with Python's math and with the ST functions of the same Mosaic, plus the shading-angle formula of a real project.
argv: <host:port> <project dir>"""
import math
import struct
import sys

from mosaic_sim import Plc, find_map, settle

p = Plc(sys.argv[1], find_map(sys.argv[2]))

f32 = lambda x: struct.unpack("<f", struct.pack("<f", x))[0]   # REAL rounding
FLOAT_TOLERANCE = 2e-6      # relative, REAL has 24 bits of significand
DOUBLE_TOLERANCE = 1e-12


def close(value, expected, tolerance):
    return abs(value - expected) <= max(abs(expected) * tolerance, tolerance * 1e-3)


def run(x, d, sun=0.0, y=1.5, e=1.5, i=0):
    p.set("G_INX", x)
    p.set("G_IND", d)
    p.set("G_INY", y)
    p.set("G_INE", e)
    p.set("G_INI", i)
    p.set("G_SUNVER", sun)
    settle(0.5)


NAMES = ["Sin", "Cos", "Tan", "Asin", "Acos", "Atan", "Sqrt", "Exp", "Ln", "Log", "Abs"]
REF = {"Sin": math.sin, "Cos": math.cos, "Tan": math.tan, "Asin": math.asin, "Acos": math.acos, "Atan": math.atan, "Sqrt": math.sqrt,
       "Exp": math.exp, "Ln": math.log, "Log": math.log10, "Abs": abs}


def check_values(x, d, y=1.5, e=-0.5):
    run(x, d, y=y, e=e)
    for name in NAMES:
        func = REF[name]
        try:
            expected_f, expected_d = func(f32(x)), func(d)
        except ValueError:
            continue  # outside the domain: checked separately
        t, s = p.get("G_T" + name.upper()), p.get("G_S" + name.upper())
        if name == "Tan":
            # Takt uses a shared helper; ST still calls the restricted native instruction.
            u, v = p.get("G_UTAN"), p.get("G_VTAN")
            p.check(f"float tan({x}) = {expected_f:.7g}", close(t, expected_f, FLOAT_TOLERANCE), t)
            p.check(f"double tan({d}) = {expected_d:.15g}", close(u, expected_d, DOUBLE_TOLERANCE), u)
            if abs(x) > math.pi / 2:
                p.check(f"ST float tan({x}) remains infinite", math.isinf(s), s)
            if abs(d) > math.pi / 2:
                p.check(f"ST double tan({d}) remains infinite", math.isinf(v), v)
            continue
        p.check(f"float {name.lower()}({x}) = {expected_f:.7g}", close(t, expected_f, FLOAT_TOLERANCE), t)
        p.check(f"float {name.lower()}({x}): Takt equals ST ({s})", t == s, (t, s))
        u, v = p.get("G_U" + name.upper()), p.get("G_V" + name.upper())
        p.check(f"double {name.lower()}({d}) = {expected_d:.15g}", close(u, expected_d, DOUBLE_TOLERANCE), u)
        p.check(f"double {name.lower()}({d}): Takt equals ST ({v})", u == v, (u, v))
    if x > 0:
        t, s = p.get("G_TPOW"), p.get("G_SPOW")
        p.check(f"float pow({x}, {y}) = {math.pow(f32(x), f32(y)):.7g}", close(t, math.pow(f32(x), f32(y)), FLOAT_TOLERANCE) and t == s, (t, s))
    if d > 0:
        u, v = p.get("G_UPOW"), p.get("G_VPOW")
        p.check(f"double pow({d}, {e}) = {math.pow(d, e):.15g}", close(u, math.pow(d, e), DOUBLE_TOLERANCE) and u == v, (u, v))
    p.check(f"float deg({x})", close(p.get("G_TDEG"), math.degrees(f32(x)), FLOAT_TOLERANCE), p.get("G_TDEG"))
    p.check(f"float rad({x})", close(p.get("G_TRAD"), math.radians(f32(x)), FLOAT_TOLERANCE), p.get("G_TRAD"))
    p.check(f"double deg({d})", close(p.get("G_UDEG"), math.degrees(d), DOUBLE_TOLERANCE), p.get("G_UDEG"))
    p.check(f"double rad({d})", close(p.get("G_URAD"), math.radians(d), DOUBLE_TOLERANCE), p.get("G_URAD"))


check_values(0.5, 0.3)
check_values(0.9, -0.75)
check_values(-0.25, 1.0)
check_values(0.0, 0.0)
check_values(1.0, 1.0)
check_values(3.5, 12.25, y=-2.0, e=3.0)
check_values(-2.5, -0.001, y=2.0, e=2.0)

# Tangent alone at the pole, for large finite values and for non-finite inputs.
for angle in (2.0, -2.0, math.pi / 2 - 1e-7, math.pi / 2 + 1e-7,
              math.nextafter(math.pi / 2, -math.inf), math.pi / 2,
              math.nextafter(math.pi / 2, math.inf), 1e6, 1e30, math.inf, math.nan):
    run(angle, angle)
    for name, value, tol in (("G_TTAN", f32(angle), FLOAT_TOLERANCE), ("G_UTAN", angle, DOUBLE_TOLERANCE)):
        actual = p.get(name)
        if math.isfinite(value):
            expected = math.tan(value)
            p.check(f"{name} tan({value!r}) = {expected:.16g}", close(actual, expected, tol), actual)
        else:
            p.check(f"{name} tan({value!r}) = NaN", math.isnan(actual), actual)

# abs of an int, including the value that has no positive counterpart (the instruction decides: Takt equals ST)
for value in (-7, 5, 0, -2147483647):
    run(0.5, 0.5, i=value)
    t, s = p.get("G_TABSI"), p.get("G_SABSI")
    p.check(f"abs({value}) = {abs(value)} (Takt {t}, ST {s})", t == abs(value) and s == t, (t, s))
run(0.5, 0.5, i=-2147483648)
p.check(f"abs(int minimum) equals ST ({p.get('G_TABSI')}, {p.get('G_SABSI')})", p.get("G_TABSI") == p.get("G_SABSI"), (p.get("G_TABSI"), p.get("G_SABSI")))
print("INFO abs(-2147483648) =", p.get("G_TABSI"))

# ln, log, exp, pow outside their domain or range: the instruction decides, Takt equals ST
for x in (0.0, -1.0, 100.0):
    run(x, x, y=0.5, e=0.5)
    for name in ("Ln", "Log", "Exp", "Pow"):
        for prefix, other in (("T", "S"), ("U", "V")):
            a, b = p.get(f"G_{prefix}{name.upper()}"), p.get(f"G_{other}{name.upper()}")
            same = (math.isnan(a) and math.isnan(b)) or a == b
            p.check(f"{name.lower()}({x}) of {'float' if prefix == 'T' else 'double'} agrees with ST ({a}, {b})", same, (a, b))
run(0.0, 0.0)
print("INFO ln(0.0) =", p.get("G_TLN"), "; log(0.0) =", p.get("G_TLOG"))
run(-1.0, -1.0)
print("INFO ln(-1.0) =", p.get("G_TLN"), "; pow(-1.0, 1.5) =", p.get("G_TPOW"))
run(100.0, 1000.0)
print("INFO exp(100.0) =", p.get("G_TEXP"), "; exp(1000.0) double =", p.get("G_UEXP"))

# values beyond the range of asin and acos: the instruction decides, so Takt and ST must agree (NaN or a number)
run(2.5, 2.5)
for name in ("Asin", "Acos", "Sqrt"):
    t, s = p.get("G_T" + name.upper()), p.get("G_S" + name.upper())
    same = (math.isnan(t) and math.isnan(s)) or t == s
    p.check(f"float {name.lower()}(2.5) agrees with ST ({t}, {s})", same, (t, s))
    u, v = p.get("G_U" + name.upper()), p.get("G_V" + name.upper())
    same = (math.isnan(u) and math.isnan(v)) or u == v
    p.check(f"double {name.lower()}(2.5) agrees with ST ({u}, {v})", same, (u, v))
run(-4.0, -4.0)
t, s = p.get("G_TSQRT"), p.get("G_SSQRT")
p.check(f"sqrt(-4.0) of a float agrees with ST ({t}, {s})", (math.isnan(t) and math.isnan(s)) or t == s, (t, s))
p.check("outside the domain the xPRO instructions give NaN: asin(2.5), acos(2.5), sqrt(-4.0) of a float",
        all(math.isnan(p.get(n)) for n in ("G_TASIN", "G_TACOS", "G_TSQRT")), (p.get("G_TASIN"), p.get("G_TACOS"), p.get("G_TSQRT")))

# constants: folded or a runtime instruction
p.check("folded deg(atan(1.0)) = 45", close(p.get("G_CFOLD"), 45.0, FLOAT_TOLERANCE), p.get("G_CFOLD"))
p.check("folded double sin(rad(30.0)) = 0.5", close(p.get("G_CFOLDD"), 0.5, DOUBLE_TOLERANCE), p.get("G_CFOLDD"))
p.check("folded pow(2.0, 10.0) = 1024", p.get("G_CPOW") == 1024.0, p.get("G_CPOW"))
print("INFO constant ln(0.0) =", p.get("G_CLN"))
p.check("constant acos(2.0) and sqrt(-1.0) are not folded and give NaN at run time",
        math.isnan(p.get("G_COUT")) and math.isnan(p.get("G_CNEG")), (p.get("G_COUT"), p.get("G_CNEG")))

# the shading angle of bridge.st: a := DEG(ATAN(80.0 / 90.0)); lamellae for the sun height SUN_VER
LIMIT_ANGLE = math.degrees(math.atan(80.0 / 90.0))


def shade(sun):
    if 0.0 < sun < LIMIT_ANGLE:
        a = sun + math.degrees(math.acos(math.cos(math.radians(sun)) * 80.0 / 90.0))
        return min(max(a / 90.0, 0.0), 1.0)
    return 1.0


for sun in (5.0, 20.0, 40.0, 60.0, 0.0, 41.63, 90.0):
    run(0.5, 0.5, sun)
    t, s = p.get("G_TSHADE"), p.get("G_SSHADE")
    p.check(f"shading angle for SUN_VER={sun}: {shade(sun):.6f} (Takt {t:.6f}, ST {s:.6f})",
            close(t, shade(sun), 1e-5) and close(s, shade(sun), 1e-5) and abs(t - s) <= 1e-6, (t, s))

p.finish()
