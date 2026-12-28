"""Runtime test of tests/verify/Interpolation.takt: interpolation and JSON templates. argv: <host:port> <project dir>

Every case writes the inputs and compares the outputs with the reference model below (the rules of
docs/language-constructs/strings.md). Every JSON message is also parsed. The endpoint may be the F2 simulator, the K
(Foxtrot 1) simulator or a PLC. The format of the default conversion of real values is not part of the model.
"""
import json
import math
import struct
import sys
from decimal import Decimal, ROUND_HALF_UP
from mosaic_sim import Plc, find_map, settle

p = Plc(sys.argv[1], find_map(sys.argv[2]))
R = "__ROOT~"


def fixed(value, digits, in_json=False):
    """F0..F9: round half away from zero on the exact binary value (R3-08), no minus before zero."""
    magnitude = abs(value)
    if not math.isfinite(value) or not magnitude < 4294967295.0:
        return "null" if in_json else None
    scale = 10 ** digits
    units = int(Decimal(magnitude).quantize(Decimal(1).scaleb(-digits), rounding=ROUND_HALF_UP) * scale)
    whole, fraction = divmod(units, scale)
    sign = "-" if value < 0 and (whole or fraction) else ""
    return sign + str(int(whole)) + (f".{int(fraction):0{digits}d}" if digits else "")


def padded(number, digits):
    return ("-" if number < 0 else "") + str(abs(number)).zfill(digits)


def quote(text):
    short = {'"': '\\"', "\\": "\\\\", "\n": "\\n", "\r": "\\r", "\t": "\\t"}
    return '"' + "".join(short.get(c, f"\\u00{ord(c):02X}" if c < " " else c) for c in text) + '"'


def message_of(parts, limit):
    """A JSON text, or None when it does not fit and has to be replaced by an empty string."""
    text = "".join(parts)
    return text if len(text) <= limit else None


A255 = ("0123456789" * 26)[:255]
CASES = [
    # name,                s,                              f,          d,                   i,            u,          b
    ("basic",              "kitchen",                      21.5,       3.14159265358979,    7,            42,         True),
    ("empty",              "",                             0.0,        0.0,                 0,            0,          False),
    ("negative",           "x",                            -21.4375,   -0.5,                -5,           1,          False),
    ("rounds to zero",     "x",                            -0.0004,    -0.0000000004,       -1,           9,          True),
    ("carry",              "x",                            9.9995,     0.9999999999,        9999,         9999,       True),
    ("halves",             "x",                            2.5,        1.005,               10000,        10000,      False),
    ("below a half",       "x",                            0.15,       0.045,               1,            1,          False),
    ("product on a half",  "x",                            0.25,       0.49999999999999994, 1,            1,          False),
    ("large",              "x",                            100000.0,   4000000000.25,       123456789,    4294967295, True),
    ("out of range",       "x",                            1e12,       -1e30,               -2147483648,  4294967295, True),
    ("quotes",             'a"b\\c',                       1.0,        1.0,                 1,            1,          True),
    ("control bytes",      "l1\r\nl2\t\x01\x1f",           1.0,        1.0,                 1,            1,          True),
    ("CP1250",             "Žluťoučký kůň",                1.0,        1.0,                 1,            1,          True),
    ("18 bytes",           "123456789012345678",           1.0,        1.0,                 1,            1,          True),
    ("message too long",   A255[:200],                     1.0,        1.0,                 1,            1,          True),
    ("escape too long",    '"' * 200,                      1.0,        1.0,                 1,            1,          True),
    ("127 bytes",          A255[:127],                     1.0,        1.0,                 1,            1,          True),
    ("128 bytes",          A255[:128],                     1.0,        1.0,                 1,            1,          True),
    ("full",               A255,                           1.0,        1.0,                 1,            1,          True),
]

for name, s, f, d, i, u, b in CASES:
    f = struct.unpack("<f", struct.pack("<f", f))[0]   # the value of a REAL
    p.set_str("G_GS", s)
    p.set("G_GF", f)
    p.set("G_GD", d)
    p.set("G_GI", i)
    p.set("G_GU", u)
    p.set("G_GB", b)
    settle(0.5)
    flag = "true" if b else "false"
    wrong = []

    def text(symbol, expected, capacity=255):
        actual = p.get_str(R + symbol, capacity)
        if actual != expected:
            wrong.append(f"{symbol}: {actual!r} != {expected!r}")
        return actual

    def value(symbol, expected):
        actual = p.get(R + symbol)
        if actual != expected:
            wrong.append(f"{symbol}: {actual!r} != {expected!r}")

    text("PLAIN", f"[{s}] i={i} u={u} b={flag} {{}}"[:255])
    numbers = [fixed(f, 0), fixed(f, 1), fixed(f, 3), fixed(d, 0), fixed(d, 2), fixed(d, 9)]
    if None not in numbers:
        text("FIXED", "|".join(numbers))
    text("PADDED", f"{padded(i, 1)}|{padded(i, 4)}|{padded(i, 9)}|{padded(u, 4)}")
    text("SMALL", f"{s}:{i}"[:16], 16)

    quoted = quote(s)
    full = None if len(quoted) > 255 else message_of(
        ['{"name":', quoted, ',"value":', fixed(f, 2, True), ',"precise":', fixed(d, 6, True),
         ',"index":', str(i), ',"count":', str(u), ',"on":', flag, "}"], 255)
    actual = text("MESSAGETEXT", full or "")
    value("MESSAGELOST", full is None)
    short = None if len(quoted) > 255 else message_of(['{"s":', quoted, ',"i":', str(i), "}"], 40)
    short_actual = text("SHORTJSON", short or "", 40)
    for label, candidate in (("message", actual), ("short message", short_actual)):
        if candidate:
            try:
                json.loads(candidate)
            except ValueError as error:
                wrong.append(f"{label} is not JSON: {error}")

    items = "["
    lost = False
    for fragment, whole in (('{"i":%d}' % i, True), (",", False),
                            (None if len(quoted) > 255 else '{"s":' + quoted + "}", True), ("]", False)):
        if whole:
            if fragment is None or len(fragment) > 255 - len(items):
                lost = True
            else:
                items += fragment
        else:
            lost = lost or len(items) + len(fragment) > 255
            items = (items + fragment)[:255]
    text("LISTTEXT", items)
    value("LISTLOST", lost)

    text("APPENDED", f"<{i}:{s}, {s}>"[:255])
    own = f"{s}|{len(s)}"[:255]
    text("SELF", (own + own)[:255])
    value("INSERTLOST", len(s) * 2 > 255)
    value("REPLACELOST", len(s) * 2 - min(2, len(s)) > 255)
    p.check(name, not wrong, "; ".join(wrong))

p.finish()
