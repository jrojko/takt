"""Evaluation rules of fragment 2 (float, double, NaN, infinities), written from the specification.

Value model (S-REAL-01): a value of type float is a Python float holding exactly a binary32 number (rounded to
nearest after every operation), a double is a Python float (binary64). NaN and the infinities are ordinary values.
"""
import math
import struct

REF = "docs-web/src/content/docs/reference"
DD = "TaktCompiler/docs/design-decisions.md"

RULES = {
    "S-REAL-01": (f"{REF}/skalarni-typy.md", "float is IEEE 754 binary32, double binary64; every operation rounds to the type"),
    "S-REAL-02": (f"{DD}#D-053", "a float literal used as double has the exact double value of its text"),
    "S-REAL-03": (f"{REF}/vyrazy-operatori.md", "comparisons with NaN follow IEEE 754: != is true, all others false (D-062)"),
    "S-RDIV-0": (f"{DD}#D-097", "real division by zero (run-time or constant) gives a value defined by the target"),
    "S-RCONV-01": (f"{REF}/konverze.md", "a real converted to an integer is truncated toward zero; outside the range of "
                                 "DINT (UDINT for uint), NaN and the infinities the result is not defined"),
    "S-RCONV-02": (f"{REF}/konverze.md", "an integer or double converted to float gives the nearest REAL"),
    "S-RMATH-01": (f"{REF}/vestavene-funkce.md", "abs and sqrt of a real; sqrt of a negative number and NaN give NaN"),
    "S-CLAMP-01": (f"{REF}/vestavene-funkce.md", "clamp(x, lo, hi) is min(max(x, lo), hi); a NaN argument gives NaN"),
    "S-RPROP-01": (f"{REF}/skalarni-typy.md", "IsNaN, IsFinite and IsInfinity test the class of the value"),
}

SPECIAL = {"NaN": math.nan, "PositiveInfinity": math.inf, "NegativeInfinity": -math.inf}
FLOAT_MAX = 3.4028234663852886e38


def f32(x):
    """Round to the nearest binary32 (ties to even); overflow gives an infinity."""
    x = float(x)
    try:
        return struct.unpack("<f", struct.pack("<f", x))[0]
    except OverflowError:
        return math.copysign(math.inf, x)


def f32_bits(x):
    """The same rounding written with the bit pattern of the double (checked against `f32` in tests)."""
    x = float(x)
    if math.isnan(x) or math.isinf(x) or x == 0:
        return x
    sign = -1.0 if x < 0 else 1.0
    m, e = math.frexp(abs(x))               # abs(x) = m * 2**e, 0.5 <= m < 1
    if e < -125:                            # subnormal: fixed quantum 2**-149
        q = 2.0 ** -149
        n = abs(x) / q
    else:
        q = 2.0 ** (e - 24)
        n = abs(x) / q                      # 2**23 <= n < 2**24 (exact: power of two scaling)
    fl = math.floor(n)
    r = n - fl
    if r > 0.5 or (r == 0.5 and fl % 2 == 1):
        fl += 1
    v = fl * q
    if v > FLOAT_MAX:
        return sign * math.inf
    return sign * v


def real(v, t):
    """A number as a value of the real type t."""
    v = float(v)
    return f32(v) if t.name == "float" else v


def literal_value(text):
    if "." in text and text.split(".")[-1] in SPECIAL:
        return SPECIAL[text.split(".")[-1]]
    return float(text)


def real_const(const, literal, t):
    """S-REAL-02: a constant converted to the real type t; a literal used as double keeps its exact value."""
    if literal is not None and t.name == "double":
        return literal_value(literal)
    return real(const, t)


def truncate(v):
    """S-RCONV-01 without the range: the integer toward zero, or None for NaN and the infinities."""
    if not math.isfinite(v):
        return None
    return int(v)


def binary(op, x, y, t):
    """+ - * / on values already converted to the real type t; None for a division by zero (S-RDIV-0)."""
    if op == "+":
        return real(x + y, t)
    if op == "-":
        return real(x - y, t)
    if op == "*":
        return real(x * y, t)
    if y == 0:
        return None
    return real(x / y, t)


def prop(name, v):
    return {"IsNaN": math.isnan, "IsFinite": math.isfinite, "IsInfinity": math.isinf}[name](v)


def rabs(v, t):
    return real(abs(v), t)


def rsqrt(v, t):
    if math.isnan(v) or v < 0:
        return math.nan
    return real(math.sqrt(v), t)


def clamp(x, lo, hi):
    if math.isnan(x) or math.isnan(lo) or math.isnan(hi):
        return math.nan
    return min(max(x, lo), hi)


def same(expected, observed):
    """Expected against observed: every NaN equals every NaN (the bit pattern of NaN is not specified)."""
    if isinstance(expected, float) and isinstance(observed, float) and math.isnan(expected) and math.isnan(observed):
        return True
    return expected == observed
