"""Runtime test of tests/verify/Json.takt: reading and serialization of JSON. argv: <host:port> <project dir>

Every case writes a document and an operation and compares the results with the reference model below (the rules of
docs/language-constructs/json.md). The endpoint may be the F2 simulator, the K (Foxtrot 1) simulator or a PLC. The
model reproduces the order in which errors are found (the order of the mapping); the byte position of an error is
checked only where a case states it.
"""
import json
import math
import struct
import sys
from mosaic_sim import Plc, find_map, settle

p = Plc(sys.argv[1], find_map(sys.argv[2]))
R = "__ROOT~"
NONE, SYNTAX, TYPE, RANGE, MISSING, CAPACITY, DEPTH, DUPLICATE = range(8)


class Failed(Exception):
    def __init__(self, code):
        super().__init__(code)
        self.code = code


class Object(list):
    """The members of an object as pairs, so that duplicates are visible."""


class Integer(int):
    pass


class Real(float):
    pass


def single(value):
    return struct.unpack("<f", struct.pack("<f", value))[0]


def depth_of(text):
    depth = deepest = 0
    quoted = escaped = False
    for c in text:
        if quoted:
            if escaped:
                escaped = False
            elif c == "\\":
                escaped = True
            elif c == '"':
                quoted = False
        elif c == '"':
            quoted = True
        elif c in "[{":
            depth += 1
            deepest = max(deepest, depth)
        elif c in "]}":
            depth -= 1
    return deepest


def load(text):
    def constant(_):
        raise Failed(SYNTAX)
    try:
        value = json.loads(text, object_pairs_hook=Object, parse_int=Integer, parse_float=Real, parse_constant=constant)
    except ValueError:
        raise Failed(SYNTAX) from None
    if depth_of(text) > 32:
        raise Failed(DEPTH)
    return value


MISSING_VALUE = object()


def member(value, key):
    if value is MISSING_VALUE:
        return MISSING_VALUE
    if not isinstance(value, Object):
        raise Failed(TYPE)
    found = [item for name, item in value if name == key]
    if len(found) > 1:
        raise Failed(DUPLICATE)
    return found[0] if found else MISSING_VALUE


def element(value, index):
    if value is MISSING_VALUE:
        return MISSING_VALUE
    if not isinstance(value, list) or isinstance(value, Object):
        raise Failed(TYPE)
    return value[index] if index < len(value) else MISSING_VALUE


# --- types: a function from a document value to a Takt value -------------------------------------------------------

def integer(low, high, allowed=None):
    def read(value):
        if type(value) is not Integer:
            raise Failed(TYPE)
        # the scanner converts the magnitude to 32 bits before it looks at the sign
        if not low <= value <= high or (allowed is not None and not allowed(value)):
            raise Failed(RANGE)
        return int(value)
    return read


SBYTE = integer(-128, 127)
SHORT = integer(-32768, 32767)
INT = integer(-2147483648, 2147483647)
UINT = integer(0, 4294967295)
MODE = integer(0, 255, lambda v: v in (0, 2, 5))
BITS = integer(0, 255, lambda v: v & ~11 == 0)


def boolean(value):
    if type(value) is not bool:
        raise Failed(TYPE)
    return value


def real(narrow):
    def read(value):
        if type(value) not in (Integer, Real):
            raise Failed(TYPE)
        result = float(value)
        if not math.isfinite(result) or (narrow and abs(result) > 3.4028234663852886e38):
            raise Failed(RANGE)
        return single(result) if narrow else result
    return read


FLOAT = real(True)
DOUBLE = real(False)


def text(capacity):
    def read(value):
        if type(value) is not str:
            raise Failed(TYPE)
        length = 0
        for c in value:
            try:
                if c == "\0":
                    raise Failed(RANGE)
                c.encode("cp1250")
            except UnicodeEncodeError:
                raise Failed(RANGE) from None
            if length >= capacity:
                raise Failed(CAPACITY)
            length += 1
        return value
    return read


def items(value):
    if not isinstance(value, list) or isinstance(value, Object):
        raise Failed(TYPE)
    return value


# --- the operations of Json.takt -----------------------------------------------------------------------------------

def sentinels():
    return {"TEMPERATURE": -1.0, "SPEED": -1, "GUST": -1.0, "RAINING": False, "SMALL": -1, "BIG": 1, "NAME": "old",
            "VALUES": [-1, -1, -1, -1], "COUNT": -1, "MODE": 5, "BITS": 1, "READING": -1.0,
            "WEATHER.TEMPERATURE": -1.0, "WEATHER.HUMIDITY": -1, "WEATHER.RAINING": False, "WEATHER.MODE": 5,
            "WEATHER.WIND.SPEED": -1.0, "WEATHER.WIND.DIRECTION": "old", "WEATHER.HISTORY": [-1, -1, -1],
            "WEATHER.SEQUENCE": 77}


def parse(root, out):
    """Appends to out the assignments of the second pass; raises the first error of the first pass."""
    def entry(parent, key, symbol, read, optional=False, default=MISSING_VALUE):
        value = member(parent, key)
        if value is MISSING_VALUE:
            if not optional and parent is not MISSING_VALUE:
                raise Failed(MISSING)
            if default is not MISSING_VALUE:
                out[symbol] = default
        else:
            out[symbol] = read(value)

    entry(root, "temperature", "TEMPERATURE", FLOAT)
    wind = member(root, "wind")
    if wind is MISSING_VALUE:
        raise Failed(MISSING)
    entry(wind, "speed", "SPEED", INT)
    entry(wind, "gust", "GUST", DOUBLE, True, 1.5)
    entry(root, "raining", "RAINING", boolean, True, True)
    entry(root, "small", "SMALL", SBYTE, True)
    entry(root, "big", "BIG", UINT, True)
    entry(root, "name", "NAME", text(10), True, "none")
    values = member(root, "values")
    if values is not MISSING_VALUE:
        result = [-1, -1, -1, -1]
        for index, item in enumerate(items(values)):
            if index >= 4:
                raise Failed(CAPACITY)
            result[index] = SHORT(item)
        out["VALUES"] = result
        out["COUNT"] = len(values)
    entry(root, "mode", "MODE", MODE, True, 2)
    entry(root, "bits", "BITS", BITS, True)


def try_get(root, out):
    value = root
    for step in ("sensors", 2, "temperature"):
        child = element(value, step) if isinstance(step, int) else member(value, step)
        if child is MISSING_VALUE:
            raise Failed(MISSING)
        value = child
    out["READING"] = DOUBLE(value)


def struct_of(*fields):
    def read(value):
        result = {}
        for key, name, kind in fields:
            child = member(value, key)
            if child is MISSING_VALUE:
                raise Failed(MISSING)
            result[name] = kind(child)
        return result
    return read


def exact(length, kind):
    def read(value):
        result = []
        for index, item in enumerate(items(value)):
            if index >= length:
                raise Failed(CAPACITY)
            result.append(kind(item))
        if len(result) < length:
            raise Failed(MISSING)
        return result
    return read


WEATHER = struct_of(("temp", "TEMPERATURE", FLOAT), ("humidity", "HUMIDITY", INT), ("raining", "RAINING", boolean),
                    ("mode", "MODE", MODE),
                    ("wind", "WIND", struct_of(("spd", "SPEED", FLOAT), ("direction", "DIRECTION", text(12)))),
                    ("history", "HISTORY", exact(3, SHORT)))


def fixed(value, digits):
    """F0..F9 in JSON as in tests/Integration/test_interpolation.py."""
    magnitude = abs(value)
    if not math.isfinite(value) or not magnitude < 4294967295.0:
        return "null"
    scale = 10 ** digits
    whole = math.floor(magnitude)
    fraction = math.floor((magnitude - whole) * scale + 0.5)
    if fraction >= scale:
        fraction -= scale
        whole += 1
    sign = "-" if value < 0 and (whole or fraction) else ""
    return sign + str(int(whole)) + (f".{int(fraction):0{digits}d}" if digits else "")


def quote(value):
    short = {'"': '\\"', "\\": "\\\\", "\n": "\\n", "\r": "\\r", "\t": "\\t"}
    return '"' + "".join(short.get(c, f"\\u00{ord(c):02X}" if c < " " else c) for c in value) + '"'


def serialize(w):
    message = ('{"temp":' + fixed(w["TEMPERATURE"], 1) + ',"humidity":' + str(w["HUMIDITY"])
               + ',"raining":' + ("true" if w["RAINING"] else "false") + ',"mode":' + str(w["MODE"])
               + ',"wind":{"spd":' + fixed(w["WIND"]["SPEED"], 2) + ',"direction":' + quote(w["WIND"]["DIRECTION"])
               + '},"history":[' + ",".join(map(str, w["HISTORY"])) + "]}")
    return message if len(message) <= 255 else ""


def deserialize(root, out):
    w = WEATHER(root)
    for key in ("TEMPERATURE", "HUMIDITY", "RAINING", "MODE", "HISTORY"):
        out["WEATHER." + key] = w[key]
    out["WEATHER.WIND.SPEED"] = w["WIND"]["SPEED"]
    out["WEATHER.WIND.DIRECTION"] = w["WIND"]["DIRECTION"]
    out["SERIALIZED"] = serialize(w)


def model(kind, document):
    state = sentinels()
    state["SERIALIZED"] = ""
    try:
        if kind == 3:
            wrapped = f"[{document}]"
            if len(wrapped) > 255:
                raise Failed(CAPACITY)
            value = element(load(wrapped), 0)
            if value is MISSING_VALUE:
                raise Failed(MISSING)
            state["NAME"] = text(10)(value)
        else:
            assigned = {}
            (parse, try_get, deserialize)[kind](load(document), assigned)
            state.update(assigned)
        return True, NONE, state
    except Failed as failure:
        return False, failure.code, state


# --- cases ---------------------------------------------------------------------------------------------------------

def base(extra="", wind='"wind":{"speed":3}', temperature='"temperature":21.5'):
    return "{" + ",".join(part for part in (temperature, wind, extra) if part) + "}"


def weather(**changes):
    fields = {"temp": "21.5", "humidity": "40", "raining": "false", "mode": "2",
              "wind": '{"spd":3.25,"direction":"NE"}', "history": "[1,-2,3]"}
    fields.update(changes)
    return "{" + ",".join(f'"{k}":{v}' for k, v in fields.items() if v is not None) + "}"


def nested(depth):
    return base('"x":' + "[" * (depth - 1) + "]" * (depth - 1))


CASES = [
    # kind, name, document, expected byte position or None
    (0, "required only", base(), None),
    (0, "everything", base('"raining":false,"small":-128,"big":4294967295,"name":"Žluťoučký","values":[1,2],'
                           '"mode":0,"bits":11', '"wind":{"gust":-2.5e-3,"speed":-2147483648}'), None),
    (0, "four values", base('"values":[32767,-32768,0,5]'), None),
    (0, "no values", base('"values":[]'), None),
    (0, "five values", base('"values":[1,2,3,4,5]'), None),
    (0, "bad element", base('"values":[1,"2"]'), None),
    (0, "element range", base('"values":[1,32768]'), None),
    (0, "values object", base('"values":{}'), None),
    (0, "unknown keys", base('"other":{"temperature":null,"a":[{"speed":"}"}]}'), None),
    (0, "whitespace", ' \t{ "temperature" : 1 ,\r\n "wind" : { "speed" : 2 } } ', None),
    (0, "escaped key", base(temperature='"temper\\u0061ture":7'), None),
    (0, "key case", base(temperature='"Temperature":7'), None),
    (0, "missing wind", base(wind=""), None),
    (0, "missing speed", base(wind='"wind":{}'), None),
    (0, "wind not an object", base(wind='"wind":3'), None),
    (0, "root array", "[1]", None),
    (0, "null", base('"raining":null'), None),
    (0, "late error", base('"bits":4'), None),
    (0, "enum value", base('"mode":1'), None),
    (0, "integer from real", base(wind='"wind":{"speed":3.0}'), None),
    (0, "integer from exponent", base(wind='"wind":{"speed":3e0}'), None),
    (0, "int range", base(wind='"wind":{"speed":2147483648}'), None),
    (0, "sbyte range", base('"small":128'), None),
    (0, "uint negative", base('"big":-1'), None),
    (0, "uint minus zero", base('"big":-0'), None),
    (0, "uint range", base('"big":4294967296'), None),
    (0, "float range", base(temperature='"temperature":1e39'), None),
    (0, "double range", base(wind='"wind":{"speed":1,"gust":1e400}'), None),
    (0, "long name", base('"name":"12345678901"'), None),
    (0, "full name", base('"name":"1234567890"'), None),
    (0, "escapes", base('"name":"a\\"\\\\\\/\\n\\t\\u0159"'), None),
    (0, "not CP1250", base('"name":"\\u4e2d"'), None),
    (0, "zero character", base('"name":"a\\u0000"'), None),
    (0, "duplicate", base('"mode":0,"mode":2'), None),
    (0, "unmapped duplicate", base('"z":0,"z":2'), None),
    (0, "empty", "", 0),
    (0, "trailing comma", '{"a":1,}', 7),
    (0, "second value", base() + " 1", len(base()) + 1),
    (0, "cut document", '{"temperature":1,"wind":{"speed":2}', 35),
    (0, "leading zero", base(temperature='"temperature":01'), None),
    (0, "single quotes", "{'a':1}", 1),
    (0, "NaN", base(temperature='"temperature":NaN'), None),
    (0, "depth 32", nested(32), None),
    (0, "depth 33", nested(33), None),
    (0, "255 bytes", base('"pad":"' + "x" * (255 - len(base('"pad":""'))) + '"'), None),

    (1, "path", '{"sensors":[0,{},{"temperature":-12.25}]}', None),
    (1, "path short array", '{"sensors":[1,2]}', None),
    (1, "path missing key", '{"sensors":[1,2,{}]}', None),
    (1, "path not an array", '{"sensors":{"2":{}}}', None),
    (1, "path not an object", '{"sensors":[1,2,3]}', None),
    (1, "path integer", '{"sensors":[1,2,{"temperature":123456789012}]}', None),
    (1, "path string", '{"sensors":[1,2,{"temperature":"1"}]}', None),
    (1, "path syntax after the value", '{"sensors":[1,2,{"temperature":1}]', None),

    (2, "round trip", weather(), None),
    (2, "extra keys", weather(sequence="1", extra='{"a":[]}'), None),
    (2, "negative", weather(temp="-0.04", humidity="-5", raining="true", history="[-32768,0,32767]"), None),
    (2, "missing member", weather(mode=None), None),
    (2, "missing nested", weather(wind='{"spd":1}'), None),
    (2, "short history", weather(history="[1,2]"), None),
    (2, "long history", weather(history="[1,2,3,4]"), None),
    (2, "last member wrong", weather(history="[1,2,true]"), None),
    (2, "long direction", weather(wind='{"spd":1,"direction":"abcdefghijklm"}'), None),
    (2, "escaped result", weather(wind='{"spd":4000000000,"direction":"' + "\\u0001" * 12 + '"}',
                                   humidity="-2147483648"), None),

    (3, "tracked", '"abc"', None),
    (3, "tracked cut", '"' + "a" * 252 + '"', None),
    (3, "tracked long text", '"' + "a" * 251 + '"', None),
]

TYPES = {"VALUES": 4, "WEATHER.HISTORY": 3}
STRINGS = {"NAME": 10, "WEATHER.WIND.DIRECTION": 12, "SERIALIZED": 255}

for kind, name, document, at in CASES:
    assert len(document.encode("cp1250")) <= 255, name
    p.set_str("G_GS", document)
    p.set("G_GKIND", kind)
    settle(0.6)
    expected_ok, expected_error, expected = model(kind, document)
    wrong = []

    def compare(label, actual, value):
        if actual != value:
            wrong.append(f"{label}: {actual!r} != {value!r}")

    compare("checked", p.get(R + "CHECKED"), kind)
    compare("ok", p.get(R + "OK"), expected_ok)
    compare("error", p.get(R + "ERROR"), expected_error)
    if at is not None:
        compare("position", p.get(R + "POSITION"), at)
    elif expected_ok:
        compare("position", p.get(R + "POSITION"), -1)
    for symbol, value in expected.items():
        if symbol in STRINGS:
            compare(symbol, p.get_str(R + symbol, STRINGS[symbol]), value)
        elif symbol in TYPES:
            compare(symbol, [p.get(f"{R}{symbol}[{i}]") for i in range(TYPES[symbol])], value)
        else:
            actual = p.get(R + symbol)
            if symbol in ("GUST", "READING") and not math.isclose(actual, value, rel_tol=1e-14):
                wrong.append(f"{symbol}: {actual!r} != {value!r}")
            elif symbol not in ("GUST", "READING"):
                compare(symbol, actual, value)
    p.check(name, not wrong, "; ".join(wrong))

def utf8_case(kind, label, document, error=NONE, result=b"old", number=-1):
    _, addr, _ = p._sym("G_GS")
    p.c.write("R", addr, document + b"\0")
    p.set("G_GKIND", kind)
    settle()
    _, addr, _ = p._sym(R + "NAME[0]")
    actual = (p.get(R + "CHECKED"), p.get(R + "OK"), p.get(R + "ERROR"),
              p.c.read("R", addr, 11).split(b"\0", 1)[0], p.get(R + "SPEED"))
    expected = (kind, error == NONE, error, result, number)
    p.check(label, actual == expected, actual if actual != expected else "")


utf8_case(4, "UTF-8 raw key and value", '{"název":"Č😀","číslo":1}'.encode(), result="Č😀".encode(), number=1)
utf8_case(4, "UTF-8 escaped key and value", b'{"n\\u00e1zev":"\\u010c\\ud83d\\ude00","\\u010d\\u00edslo":2}',
          result="Č😀".encode(), number=2)
utf8_case(4, "UTF-8 duplicate raw/escaped key", '{"název":"A","n\\u00e1zev":"B","číslo":3}'.encode(), DUPLICATE)
utf8_case(4, "UTF-8 invalid sequence in unknown member",
          '{"název":"A","číslo":3,"other":"'.encode() + b'\xed\xa0\x80"}', SYNTAX)
utf8_case(4, "UTF-8 invalid overlong form", '{"název":"'.encode() + b'\xc0\xaf","' + 'číslo":3}'.encode(), SYNTAX)
utf8_case(4, "UTF-8 isolated surrogate", '{"název":"\\ud83d","číslo":3}'.encode(), SYNTAX)
utf8_case(4, "UTF-8 NUL is not a PLC string", '{"název":"\\u0000","číslo":3}'.encode(), RANGE)
utf8_case(4, "UTF-8 byte limit matches", '{"název":"Č😀😀","číslo":3}'.encode(), result="Č😀😀".encode(), number=3)
utf8_case(4, "UTF-8 byte limit is atomic", '{"číslo":3,"název":"Č😀😀A"}'.encode(), CAPACITY)
utf8_case(5, "UTF-8 path and three-byte code point", '{"název":["€"]}'.encode(), result="€".encode())
utf8_case(6, "UTF-8 deserialize with escaped surrogate pair as key",
          b'{"\\ud83d\\ude00":"\\u010c"}', result="Č".encode())
utf8_case(3, "Legacy mode resets after UTF-8", b'"\\u010c"', result="Č".encode("cp1250"))

p.finish()
