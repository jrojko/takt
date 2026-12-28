"""Evaluation rules of fragment 15 (block 5): reading JSON, JSON templates and the texts of raw and compact literals,
written from the specification.

A text is a Python str with one character per byte (code 0..255). A document is scanned to a tree first (RFC 8259), then
the mapping is checked against the tree without a write, and only a complete result gives the list of writes.

What the specification leaves open is never guessed: `Unspecified` (the case is not generated), or an error with more
possible kinds (the read gives false, the value of json.error is not predicted).
"""
import re
import struct
from decimal import Decimal

from ..ast.types import BOOL, ArrT, is_enum, is_int, is_real, is_str
from . import strings as SS

JSON = "TaktCompiler/docs/language-constructs/json.md"
STR = "TaktCompiler/docs/language-constructs/strings.md"

MAX_DEPTH = 32
ERRORS = ("None", "Syntax", "Type", "Range", "Missing", "Capacity", "Depth", "Duplicate")
CODE = {name: k for k, name in enumerate(ERRORS)}
MARK = "\ue000"             # a hole of a template in its static text
WHITE = " \t\n\r"

RULES = {
    "S-JSON-01": (f"{JSON}#Operations", "a read gives true and writes every target only when the whole document is valid and "
                                     "every value fits; otherwise it gives false and no target changes (J10)"),
    "S-JSON-02": (f"{JSON}#Mapping", "keys are compared exactly after decoding the escapes; unknown keys are validated and "
                                      "skipped"),
    "S-JSON-03": (f"{JSON}#Mapping", "a missing optional item changes nothing or stores its default; inside a missing "
                                      "optional object nothing is required and the defaults apply"),
    "S-JSON-04": (f"{JSON}#Types", "bool: true, false; an integer: a number without fraction and exponent in the range; a real: "
                                  "a number in the range; an enum: a declared value, of [Flags] any combination of bits; "
                                  "null is always an error of type"),
    "S-JSON-05": (f"{JSON}#Encoding", "a string holds at most N bytes in the chosen encoding; utf-8 validates the bytes and "
                                      "decodes the escapes only, Windows-1250 is the default: its bytes pass unchanged, an escape without a "
                                      "character there (C1, a surrogate) is Range"),
    "S-JSON-06": (f"{JSON}#Arrays", "an array has exactly N elements, with count at most N; the unused ones do not change"),
    "S-JSON-07": (f"{JSON}#Arrays", "deserialize needs every member without [JsonIgnore], in the order of the members"),
    "S-JSON-08": (f"{JSON}#Arrays", "a path of tryGet selects one value by keys and indices from 0; every character of a key is ordinary except "
                                      ". [ ] \" * ?, only a first key $ is written [\"$\"]"),
    "S-JSON-09": (f"{JSON}#Errors", "json.error and json.errorPosition describe the last read; the first error in the order of "
                                   "the check counts: a truncated input, the syntax of the document, then the items; of one item a "
                                   "duplicate before its value, in a text from the left. The position is the byte that is not valid, "
                                   "the start of the value, the second key, the first element too many or the bracket too deep"),
    "S-JSON-10": (f"{JSON}#Run time", "the message is copied first, so a target may be the variable it was read from; run-time "
                                     "indices are evaluated once before the read, the writes follow the mapping"),
    "S-JSON-11": (f"{JSON}#Serialization", "serialize is the JSON template of the type: members in their order, [JsonName] and "
                                         "[JsonFormat] applied, [JsonIgnore] left out"),
    "S-TPL-01": (f"{STR}#X01", "a raw literal keeps its characters; a line of blanks only is empty, ends of lines are LF"),
    "S-TPL-02": (f"{STR}#X07", "compact joins runs of blanks, tabs and ends of lines into one blank and drops them at both ends; "
                               "a hole is a boundary and its value does not change"),
    "S-TPL-03": (f"{STR}#X08", "json drops the white space outside strings; a string hole is quoted and escaped, a real one "
                               "outside the limits of its format is null"),
    "S-TPL-04": (f"{STR}#X08", "a JSON text longer than 255 bytes or than its direct target becomes empty and marks a loss; += "
                               "appends it whole or not at all"),
}


class Unspecified(Exception):
    """The specification does not say what the read gives."""


class Fail(Exception):
    """The read gives false. kinds: the possible errors (one when the specification decides); pos: json.errorPosition or
    None when it is not specified."""

    def __init__(self, *kinds, pos=None):
        super().__init__(kinds)
        self.kinds, self.pos = frozenset(kinds), pos

    @property
    def error(self):
        return CODE[next(iter(self.kinds))] if len(self.kinds) == 1 else None


# --- the document

class Value:
    __slots__ = ("kind", "at", "value")

    def __init__(self, kind, at, value=None):
        self.kind, self.at, self.value = kind, at, value

    def __repr__(self):
        return f"{self.kind}@{self.at}:{self.value!r}"


ESCAPES = {'"': '"', "\\": "\\", "/": "/", "b": "\b", "f": "\f", "n": "\n", "r": "\r", "t": "\t"}


class Syntax(Exception):
    """at: the byte where the text stopped being valid."""

    def __init__(self, text, at):
        super().__init__(f"{text} at {at}")
        self.at = at


class Scanner:
    """One value of RFC 8259. A string is a list of units: a byte (str) or a code point of \\u (int)."""

    def __init__(self, text, holes=False, utf8=False):
        self.s, self.i, self.holes, self.utf8 = text, 0, holes, utf8
        self.deep = None                            # the bracket that exceeds the depth

    def white(self):
        while self.i < len(self.s) and self.s[self.i] in WHITE:
            self.i += 1

    def peek(self):
        return self.s[self.i:self.i + 1]

    def expect(self, c):
        if self.peek() != c:
            raise Syntax(f"{c} expected", self.i)
        self.i += 1

    def document(self):
        v = self.value(0)
        if self.i != len(self.s):
            raise Syntax("text after the value", self.i)
        return v

    def value(self, level):
        self.white()
        at, c = self.i, self.peek()
        if c == "{":
            v = self.object(level + 1)
        elif c == "[":
            v = self.array(level + 1)
        elif c == '"':
            v = Value("string", at, self.string())
        elif c == MARK and self.holes:
            self.i += 1
            v = Value("hole", at)
        else:
            v = None
            for word in ("true", "false", "null"):
                if self.s.startswith(word, at):
                    self.i += len(word)
                    v = Value("null" if word == "null" else "bool", at, word == "true")
            if v is None:
                self.number()
                v = Value("number", at, self.s[at:self.i])
        self.white()
        return v

    def digits(self):
        start = self.i
        while "0" <= self.peek() <= "9":
            self.i += 1
        if self.i == start:
            raise Syntax("a digit expected", self.i)

    def number(self):
        self.i += self.peek() == "-"
        if self.peek() == "0":
            self.i += 1
        else:
            self.digits()
        if self.peek() == ".":
            self.i += 1
            self.digits()
        if self.peek() in ("e", "E"):
            self.i += 1
            self.i += self.peek() in ("+", "-")
            self.digits()

    def enter(self, level):
        if level > MAX_DEPTH and self.deep is None:
            self.deep = self.i

    def object(self, level):
        self.enter(level)
        out = Value("object", self.i, [])
        self.i += 1
        self.white()
        if self.peek() == "}":
            self.i += 1
            return out
        while True:
            self.white()
            if self.peek() != '"':
                raise Syntax("a key expected", self.i)
            at = self.i
            key = self.string()
            self.white()
            self.expect(":")
            out.value.append((key, self.value(level), at))
            if self.peek() != ",":
                self.expect("}")
                return out
            self.i += 1

    def array(self, level):
        self.enter(level)
        out = Value("array", self.i, [])
        self.i += 1
        self.white()
        if self.peek() == "]":
            self.i += 1
            return out
        while True:
            out.value.append(self.value(level))
            if self.peek() != ",":
                self.expect("]")
                return out
            self.i += 1

    def string(self):
        out = []
        self.i += 1
        while True:
            c = self.peek()
            if c == "" or c < " " or c == MARK:
                raise Syntax("an unfinished string or a control character", self.i)
            self.i += 1
            if c == '"':
                return out
            if self.utf8 and c >= "\x80":
                out.extend(self.sequence())
                continue
            if c != "\\":
                out.append(c)
                continue
            e = self.peek()
            self.i += 1
            if e in ESCAPES and e:
                out.append(ESCAPES[e])
            elif e == "u":
                out.extend(self.unicode())
            else:
                raise Syntax("an escape", self.i - 1)

    def sequence(self):
        """The bytes of one character of UTF-8; the first one is read."""
        at = self.i - 1
        for n in (2, 3, 4):
            try:
                self.s[at:at + n].encode("latin-1").decode("utf-8")
            except UnicodeDecodeError:
                continue
            self.i = at + n
            return self.s[at:self.i]
        raise Syntax("a sequence of UTF-8", at)

    def hex(self):
        """The code after \\u, or None and the position of the wrong digit."""
        for k in range(4):
            if self.s[self.i + k:self.i + k + 1] not in tuple("0123456789abcdefABCDEF"):
                self.i += k
                return None
        self.i += 4
        return int(self.s[self.i - 4:self.i], 16)

    def unicode(self):
        """The codes of \\uXXXX; in UTF-8 a surrogate only in a pair, and the error is at the start of the sequence."""
        at = self.i - 2
        u = self.hex()
        if u is None:
            raise Syntax("a hexadecimal digit expected", at if self.utf8 else self.i)
        if not self.utf8 or not 0xD800 <= u < 0xE000:
            return [u]
        low = None
        if u < 0xDC00 and self.s[self.i:self.i + 2] == "\\u":
            self.i += 2
            low = self.hex()
        if low is None or not 0xDC00 <= low < 0xE000:
            raise Syntax("a lone surrogate", at)
        return [u, low]


def code_points(units):
    """The units with the surrogate pairs joined; a lone surrogate is None."""
    out, k = [], 0
    while k < len(units):
        u = units[k]
        if isinstance(u, int) and 0xD800 <= u < 0xE000:
            v = units[k + 1] if k + 1 < len(units) else None
            if u < 0xDC00 and isinstance(v, int) and 0xDC00 <= v < 0xE000:
                out.append(0x10000 + ((u - 0xD800) << 10) + (v - 0xDC00))
                k += 2
                continue
            u = None
        out.append(u)
        k += 1
    return out


def strings_of(v):
    if v.kind == "string":
        yield v.value
    elif v.kind == "array":
        for x in v.value:
            yield from strings_of(x)
    elif v.kind == "object":
        for key, x, _ in v.value:
            yield key
            yield from strings_of(x)


def document(text, utf8):
    """The tree of a message; Fail(Syntax) or Fail(Depth)."""
    scanner = Scanner(text, utf8=utf8)
    try:
        doc = scanner.document()
    except Syntax as e:
        if scanner.deep is not None:                # which of them is reported is not specified
            raise Fail("Syntax", "Depth")
        raise Fail("Syntax", pos=e.at)
    if scanner.deep is not None:
        raise Fail("Depth", pos=scanner.deep)
    return doc


def characters(units, utf8):
    """The bytes of every character of a string of the document; None: it has none in Windows-1250 (a lone surrogate, C1 written
    by an escape). A byte of the document passes unchanged."""
    for u in code_points(units):
        if isinstance(u, str):
            yield u
        elif utf8:
            yield chr(u).encode("utf-8").decode("latin-1")
        elif u is None or 0x80 <= u < 0xA0:
            yield None
        else:
            try:
                yield chr(u).encode("cp1250").decode("latin-1")
            except UnicodeEncodeError:
                yield None


def encode(units, utf8):
    """The bytes of a string of the document, or None: a character outside Windows-1250."""
    out = list(characters(units, utf8))
    return None if None in out else "".join(out)


def key_bytes(key, utf8):
    """The bytes of a key of the program (Unicode text) in the encoding of the read."""
    return key.encode("utf-8" if utf8 else "cp1250").decode("latin-1")


# --- the values

def f32(v):
    return struct.unpack("<f", struct.pack("<f", v))[0]


def real(text, t):
    """S-JSON-04. The conversion to double takes 17 digits and may miss the last bit, so a double is predicted only for a
    decimal with an exact binary value, a float when the error cannot change it."""
    d = Decimal(text)
    a = abs(d)
    if d == 0 and text.startswith("-"):
        raise Unspecified("the sign of zero")
    if t.name == "double":
        if a >= Decimal("1.8e308"):
            raise Fail("Range")
        if a < Decimal("1e-330"):
            return 0.0
        if a > Decimal("1.79e308") or Decimal(float(d)) != d or len(d.normalize().as_tuple().digits) > 17:
            raise Unspecified("the last bit of a double")
        return float(d)
    if a >= Decimal("3.41e38"):
        raise Fail("Range")
    if a > Decimal("3.4e38") or a != 0 and a < Decimal("1.2e-38"):
        raise Unspecified("a limit of float")
    lo, hi = (f32(float(d) * (1 + e)) for e in (-2e-14, 2e-14))
    if lo != hi:
        raise Unspecified("the rounding of a float")
    return lo


def scalar(v, t, utf8):
    """The value of the scalar type t; Fail(Type), Fail(Range), Fail(Capacity)."""
    if t == BOOL:
        if v.kind != "bool":
            raise Fail("Type")
        return int(v.value)
    if is_str(t):
        if v.kind != "string":
            raise Fail("Type")
        out = ""
        for c in characters(v.value, utf8):         # the first problem from the left; of one character Range before Capacity
            if c is None or c == "\0":
                raise Fail("Range")
            out += c
            if len(out) > t.cap:
                raise Fail("Capacity")
        return out
    if v.kind != "number":
        raise Fail("Type")
    if is_real(t):
        return real(v.value, t)
    if not re.fullmatch(r"-?[0-9]+", v.value):
        raise Fail("Type")
    n = int(v.value)
    if is_enum(t):
        if t.flags:
            bits = 0
            for _, x in t.members:
                bits |= x & ((1 << t.base.bits) - 1)
            good = t.base.fits(n) and not (n & ((1 << t.base.bits) - 1)) & ~bits
        else:
            good = n in [x for _, x in t.members]
    else:
        good = is_int(t) and t.fits(n)
    if not good:
        raise Fail("Range")
    return n


# --- the check of a document: a list of writes (path in the target, scalar type, value)

def find(v, key, utf8):
    """[(value, position of the key)]: the occurrences of a mapped key in an object."""
    if v.kind != "object":
        raise Fail("Type", pos=v.at)
    return [(x, at) for k, x, at in v.value if encode(k, utf8) == key]


def item(v, key, utf8, check):
    """check(value) of the item with the key; None when it is missing. A duplicate comes before an error of the value."""
    found = find(v, key, utf8)
    if len(found) > 1:
        raise Fail("Duplicate", pos=found[1][1])
    return check(found[0][0]) if found else None


def convert(v, t, utf8, struct_members, count=False):
    """[(path, scalar type, value)] of a whole target; with count also the number of the elements: (writes, n)."""
    if isinstance(t, ArrT):
        if v.kind != "array":
            raise Fail("Type", pos=v.at)
        out, first = [], None
        for k, x in enumerate(v.value[:t.n]):
            try:
                out += [((k,) + p, st, y) for p, st, y in convert(x, t.elem, utf8, struct_members)]
            except Fail as e:
                first = e
                break
        n = len(v.value)
        length = Fail("Capacity", pos=v.value[t.n].at) if n > t.n else Fail("Missing", pos=v.at) if n < t.n and not count else None
        if first is not None and length is not None:
            raise Fail(*first.kinds, *length.kinds)
        if first is not None or length is not None:
            raise first or length
        return (out, n) if count else out
    members = struct_members(t)
    if members is None:
        try:
            return [((), t, scalar(v, t, utf8))]
        except Fail as e:
            raise Fail(*e.kinds, pos=v.at)
    out = []
    if v.kind != "object":
        raise Fail("Type", pos=v.at)
    for name, key, mt in members:
        got = item(v, key_bytes(key, utf8), utf8, lambda x, mt=mt: convert(x, mt, utf8, struct_members))
        if got is None:
            raise Fail("Missing", pos=v.at)
        out += [((name,) + p, st, y) for p, st, y in got]
    return out


def mapping(v, entries, utf8, struct_members):
    """The writes of json.parse in the order of the mapping: [(leaf, writes, n)] with the leaf of the entry, or (leaf, None,
    None) for a default. entries: (key, optional, leaf, type, count, nested entries or None, has a default)."""
    out = []
    if v is not None and v.kind != "object":
        raise Fail("Type", pos=v.at)
    for key, optional, leaf, t, count, nested, has_default in entries:
        def check(x):
            if nested is not None:
                return mapping(x, nested, utf8, struct_members)
            got = convert(x, t, utf8, struct_members, count)
            return [(leaf, *(got if count else (got, None)))]
        got = None if v is None else item(v, key_bytes(key, utf8), utf8, check)
        if got is None and v is not None and not optional:
            raise Fail("Missing", pos=v.at)
        if got is not None:
            out += got
        elif nested is not None:                    # nothing is required inside a missing optional object
            out += mapping(None, nested, utf8, struct_members)
        elif has_default:
            out.append((leaf, None, None))
    return out


PATH = re.compile(r'(?P<key>[^.\[\]"*?]+)|\[(?P<index>[0-9]+)\]|\["(?P<quoted>(?:[^"\\]|\\["\\])*)"\]')


def path_steps(path):
    """S-JSON-08: the keys (str) and indices (int) of a constant path, or None when it is not valid."""
    out, i = [], 0
    while i < len(path):
        m = PATH.match(path, i)
        if not m:
            return None
        if m.group("key") is not None:
            if out and path[i - 1] != "." or not out and m.group("key") == "$":     # $ is not the root
                return None
            out.append(m.group("key"))
        elif i and path[i - 1] == ".":
            return None
        elif m.group("index") is not None:
            out.append(int(m.group("index")))
        else:
            out.append(re.sub(r"\\(.)", r"\1", m.group("quoted")))
        i = m.end()
        if i < len(path) and path[i] == ".":
            i += 1
            if i == len(path):
                return None
    return out or None


def select(v, steps, utf8):
    """The value at the path of tryGet."""
    for s in steps:
        if isinstance(s, int):
            if v.kind != "array":
                raise Fail("Type", pos=v.at)
            if s >= len(v.value):
                raise Fail("Missing", pos=v.at)
            v = v.value[s]
            continue
        found = find(v, key_bytes(s, utf8), utf8)
        if len(found) > 1:
            raise Unspecified("a duplicate key on a path")
        if not found:
            raise Fail("Missing", pos=v.at)
        v = found[0][0]
    return v


# --- templates and literals

def lines(text):
    """S-TPL-01: the value of the text written in a raw literal."""
    return "\n".join("" if not line.strip(" \t") else line for line in text.split("\n"))


def compact(text):
    """S-TPL-02 over a text with MARK for every hole."""
    return re.sub(r"[ \t\r\n]+", " ", text).strip(" ")


def template_error(text):
    """X09: why the text (MARK: a hole) is not one JSON value, or None."""
    scanner = Scanner(text, True)
    try:
        doc = scanner.document()
    except Syntax as e:
        return str(e)
    if scanner.deep is not None:
        return "too deep"
    if any(None in code_points(s) for s in strings_of(doc)):
        raise Unspecified("a lone surrogate in a template")
    return None


def minify(text):
    """S-TPL-03: the text without the white space outside its strings."""
    return "".join(m.group() for m in re.finditer(r'"(?:[^"\\]|\\.)*"|[^\s"]+', text))


def quote(s):
    """S-TPL-03: a string value as a JSON string; None: the case of the hexadecimal digits decides the text, or 0x7F."""
    out = []
    for c in s:
        if c in '"\\':
            out.append("\\" + c)
        elif c in "\n\r\t":
            out.append({"\n": "\\n", "\r": "\\r", "\t": "\\t"}[c])
        elif c < " ":
            x = f"{ord(c):04x}"
            if x != x.upper():
                return None
            out.append("\\u" + x)
        elif c == "\x7f":
            return None
        else:
            out.append(c)
    return '"' + "".join(out) + '"'


def json_hole(v, kind, fmt):
    """The JSON text of a hole of kind str, bool, int or real; None: not specified."""
    if kind == "str":
        return quote(v)
    if kind == "real":
        return SS.fixed(v, int(fmt[1:])) or "null"
    return SS.hole(v, kind, "")


def render(mode, whole, block, values):
    """The text of a literal or template: `whole` has MARK for every hole, `values` are the texts of the holes."""
    text = lines(whole) if block else whole
    text = compact(text) if mode == "compact" else minify(text) if mode == "json" else text
    parts = text.split(MARK)
    return parts[0] + "".join(v + p for v, p in zip(values, parts[1:]))
