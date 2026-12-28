"""Typing and context rules of fragment 15 (block 5): JSON reads and serialize, raw and compact literals, the templates
`$$` and `json`, and the direct target of a JSON text, written from the specification."""
from dataclasses import replace

from ..ast import jsons as J
from ..ast import scalars as A
from ..ast import strings as T
from ..ast import structs as S
from ..ast import world as W
from ..ast.flow import SwitchExpr
from ..ast.scalars import Field, walk
from ..ast.types import BOOL, INT, ArrT, StructT, is_bits, is_enum, is_int, is_real, is_scalar, is_str, is_temporal, is_tracked
from ..semantics import jsons as SJ
from ..semantics import strings as SS
from .scalars import EXPR, PLACE, STMT, Ann, Reject, implicit, not_implicit

JSON = SJ.JSON
STR = SJ.STR
REF = "docs-web/src/content/docs/reference"
DIAG = "TaktCompiler/docs/diagnostics.md"

RULES = {
    "R-JSON-01": (f"{JSON}#Operations", "json.parse, tryGet and deserialize take a string (TK2078) and give bool; a read may stand as a "
                                     "statement; only in executed code"),
    "R-JSON-02": (f"{JSON}#Mapping", "an empty object, a key twice in one object and a key over 255 bytes are TK2081"),
    "R-JSON-03": (f"{JSON}#Mapping", "a default needs `?` and a constant (TK2081) that converts to a single value"),
    "R-JSON-04": (f"{JSON}#Types", "dates and times, word and dword, arrays of more dimensions have no JSON form (TK2080)"),
    "R-JSON-05": (f"{JSON}#Arrays", "count is an integer type that holds N (TK2079), after an array of a mapping"),
    "R-JSON-06": (f"{JSON}#Arrays", "a target is a writable variable, member or element, not a property (TK2079, "
                                  f"{DIAG}); the targets of one read do not overlap, run-time indices are not compared"),
    "R-JSON-07": (f"{JSON}#Arrays", "the path of tryGet has keys joined by dots, [index] from 0 and [\"key\"] (else TK2082); a first key $ is written [\"$\"]"),
    "R-JSON-08": (f"{JSON}#Errors", "json.error is JsonError, json.errorPosition an integer, both read only; they exist only in a "
                                   "program that reads JSON"),
    "R-JSON-09": (f"{JSON}#Serialization", "serialize takes a struct or an array: a variable, member or element with a simple "
                                         "index (a scalar is TK2078); a real needs [JsonFormat], a time and a word have no form (TK2080)"),
    "R-JSON-10": (f"{JSON}#Arrays", "deserialize takes a struct or an array"),
    "R-TPL-01": (f"{REF}/cela-cisla.md", "a raw literal ends at the next three quotes; how a text with them or beside them is read is not "
                               "modelled"),
    "R-TPL-02": (f"{STR}#X05", "a hole of $$ is {{x}}; of a longer run of { the last two open it (a run elsewhere and a nested "
                               "template or braces in the hole are not modelled)"),
    "R-TPL-03": (f"{STR}#X09", "a json template is one JSON value of RFC 8259 with holes for whole values, at most 32 levels "
                               "(TK0017)"),
    "R-TPL-04": (f"{STR}#X08", "a hole of a json template is a string, bool, integer, enum or a real with F0-F9 (TK2074); D is "
                               "TK2073"),
    "R-TPL-05": (f"{STR}#X13", "a constant JSON text longer than its direct target or 255 bytes is TK2077; the direct target "
                               "reaches through ?:, switch and (string); also of +="),
    "R-TPL-06": (f"{STR}#X13", "warnings: TK2075 when a JSON text may exceed an untracked target, TK2076 when a text template "
                               "always does"),
    "R-LIT-04": (f"{REF}/retezce.md", "a constant with a chosen encoding that does not fit its target is TK2030 (a constant computed "
                               "from such a literal and += are not modelled)"),
    "R-LIT-03": (f"{REF}/cela-cisla.md", "a string literal has at most 255 bytes in its encoding (TK2030)"),
}


# --- literals and templates

def printable(text, prefix=""):
    """The bytes have a source text in the encoding of the literal, without control characters other than the escapes."""
    if any(c < " " and c not in "\n\r\t" or c == "\x7f" for c in text):
        return False
    try:
        text.encode("latin-1").decode("utf-8" if prefix else "cp1250")
        return True
    except UnicodeDecodeError:
        return False


def literal(c, n):
    if not printable(n.value, n.prefix):
        raise Reject("MODEL", "R-LIT-03")
    if len(n.value) > SS.MAX:
        raise Reject("TK2030", "R-LIT-03")
    return Ann(c_string(), n.value)


def c_string():
    from .strings import STRING
    return STRING


def template(c, n):
    texts = [h.pre for h in n.holes] + [n.post]
    whole = SJ.MARK.join(texts)
    if '"""' in whole or "\r" in whole or not all(printable(t) for t in texts) or \
            not n.block and ("\n" in whole or whole[:1] == '"' or whole[-1:] in ('"', "")) or n.block and not whole.strip():
        raise Reject("MODEL", "R-TPL-01")
    if n.holes:
        if any("{{" in t.rstrip("{") for t in texts[:-1]) or "{{" in n.post or len(whole) > SS.MAX:
            raise Reject("MODEL", "R-TPL-02")
        for h in n.holes:
            if any(isinstance(x, (T.Template, T.Interp, SwitchExpr, J.JsonRead)) for x in walk(h.expr)):
                raise Reject("MODEL", "R-TPL-02")
    elif len(whole) > SS.MAX:
        raise Reject(*(("MODEL", "R-TPL-01") if n.mode else ("TK2030", "R-LIT-03")))
    if n.mode == "json":
        try:
            error = SJ.template_error(whole)
        except SJ.Unspecified:
            raise Reject("MODEL", "R-TPL-03")
        if error:
            raise Reject("TK0017", "R-TPL-03")
    values = [json_hole(c, h) if n.mode == "json" else text_hole(c, h) for h in n.holes]
    if None in values:
        if n.mode != "json" and any(is_enum(c.ann[h.expr.nid].type) for h in n.holes) and \
                all(c.ann[h.expr.nid].const is not None for h in n.holes):
            raise Reject("MODEL", "R-TPL-02")                       # whether a constant enum folds is not specified
        return Ann(c_string())
    value = SJ.render(n.mode, whole, n.block, values)
    if n.mode == "json":
        if len(value) > SS.MAX:
            raise Reject("TK2077", "R-TPL-05")
        return Ann(c_string(), SS.JsonText(value))
    return Ann(c_string(), value if len(value) <= SS.MAX else None)


def text_hole(c, h):
    """The text of a constant hole, else None."""
    from .strings import checked_hole
    kind, const = checked_hole(c, h)
    return None if const is None or kind in ("real", "enum") else SS.hole(const, kind, h.fmt)


def json_hole(c, h):
    a = c.expr(h.expr)
    if is_bits(a.type) or is_temporal(a.type):
        raise Reject("TK2074", "R-TPL-04")
    from .strings import hole_kind
    kind = hole_kind(a.type)
    if kind == "real":
        if not h.fmt:
            raise Reject("TK2074", "R-TPL-04")
        if not h.fmt.startswith("F"):
            raise Reject("TK2073", "R-TPL-04")
        return None
    if h.fmt:
        raise Reject("TK2073", "R-TPL-04")
    return None if a.const is None else SJ.json_hole(a.const, kind, "")


# --- the direct target of a text (X08, X13)

def converted(n):
    """(string) of a text expression that may be a template: the value itself."""
    return isinstance(n, A.Convert) and n.type == "string" and \
        (isinstance(n.operand, (T.Template, T.Interp, J.Serialize, S.Ternary, SwitchExpr)) or converted(n.operand))


def branches(n):
    """The expressions whose value a direct target may get: through ?:, switch and (string)."""
    if isinstance(n, S.Ternary):
        return branches(n.a) + branches(n.b)
    if isinstance(n, SwitchExpr):
        return [x for arm in n.arms for x in branches(arm.value)]
    if converted(n):
        return branches(n.operand)
    return [n]


def is_json(n):
    return isinstance(n, J.Serialize) or isinstance(n, T.Template) and n.mode == "json"


def direct(c, value, t, append=False):
    """A string stored straight into a target of type t: an assignment, a value parameter, return, a local, += ."""
    inside = {x.nid for k in walk(value) if converted(k) for x in walk(k)}
    for n in branches(value):
        if not is_str(c.ann[n.nid].type):           # (string) of a condition with numbers
            continue
        const = c.ann[n.nid].const
        if is_json(n) and const is not None and len(const) > t.cap:
            raise Reject("TK2077", "R-TPL-05")
        if const is not None and len(const) > t.cap and any(isinstance(x, T.StrLit) and x.prefix for x in walk(n)):
            raise Reject("MODEL" if append or not isinstance(n, T.StrLit) else "TK2030", "R-LIT-04")
        if isinstance(n, (T.Template, T.Interp, J.Serialize)):
            # whether TK2076 looks into (string) of a plain template is not specified
            c.warnings.append((n.nid, warning(c, n, t, append) if is_json(n) or n.nid not in inside else None))
            c.ann[n.nid] = replace(c.ann[n.nid], limit=t.cap)


def bounds(c, h, quoted):
    """(shortest, longest) text of a hole that is a variable; None: not known from the specification."""
    a = c.ann[h.expr.nid]
    t = a.type
    if a.const is not None:
        s = SJ.json_hole(a.const, "str", "") if quoted and is_str(t) else None
        size = len(s) if s else len(a.const) if is_str(t) else None
        return None if size is None else (size, size)
    if t == BOOL:
        return 4, 5
    if is_str(t):
        if not isinstance(h.expr, Field):
            return None
        return (2, 2 + 6 * t.cap) if quoted else (0, t.cap)
    if is_int(t):
        digits = int(h.fmt[1:]) if h.fmt else 1
        longest = [max(len(str(abs(v))), digits) + (v < 0) for v in (t.lo, t.hi)]
        return digits, max(longest)
    if is_real(t) and h.fmt:
        d = int(h.fmt[1:])
        return 0, 11 + (d + 1 if d else 0)                      # the shortest text of a value outside is not specified
    return None


def warning(c, n, t, append):
    """R-TPL-06: "TK2075", "TK2076", "" for none, None when the specification does not decide."""
    if is_tracked(t):
        return ""
    if append or isinstance(n, J.Serialize) or c.ann[n.nid].const is not None:
        return None
    parts = [bounds(c, h, is_json(n)) for h in n.holes]
    if None in parts:
        return None
    texts = [h.pre for h in n.holes] + [n.post]
    whole = SJ.MARK.join(texts)
    size = len(SJ.render(n.mode, whole, n.block, [""] * len(n.holes)) if isinstance(n, T.Template) else whole.replace(SJ.MARK, ""))
    if is_json(n):
        return "TK2075" if size + sum(hi for _, hi in parts) > t.cap else ""
    if size + sum(lo for lo, _ in parts) > t.cap:
        return "TK2076"
    return None if any(is_real(c.ann[h.expr.nid].type) for h in n.holes) else ""


# --- reads

def json_type(t):
    """R-JSON-04"""
    if isinstance(t, ArrT):
        if t.bounds is not None and len(t.bounds) > 1:
            raise Reject("TK2080", "R-JSON-04")
        if t.bounds is not None or t.n is None or isinstance(t.elem, ArrT):
            raise Reject("MODEL", "R-JSON-04")                      # T[lo..hi]: which index the first element gets
        json_type(t.elem)
    elif is_temporal(t) or is_bits(t):
        raise Reject("TK2080", "R-JSON-04")
    elif isinstance(t, StructT):
        for _, _, ft, _ in W.json_members(t):
            json_type(ft)
    elif not is_scalar(t):
        raise Reject("MODEL", "R-JSON-04")


def target(c, p):
    """R-JSON-06: the type of a target."""
    if not (isinstance(p, Field) or type(p) in PLACE):
        raise Reject("MODEL", "R-JSON-06")
    t = c.place(p).type
    if c.prop_of(p) is not None:
        raise Reject("TK2079", "R-JSON-06")
    c.not_fixed(p, "MODEL")
    if isinstance(p, Field) and any(s.get(p.name, ("", ""))[1] == "ro" for s in c.scopes):
        raise Reject("MODEL", "R-JSON-06")
    return t


def path_of(c, p):
    """The steps from the variable: names, constant indices, None for a run-time index."""
    if isinstance(p, Field):
        return (p.name,)
    if isinstance(p, S.Member):
        return path_of(c, p.base) + (p.name,)
    indices = p.indices if hasattr(p, "indices") else (p.index,)
    return path_of(c, p.base) + tuple(c.ann[i.nid].const for i in indices)


def overlap(c, places):
    """True: certainly; None: only with some values of the run-time indices (not compared)."""
    paths = [path_of(c, p) for p in places]
    out = False
    for i, a in enumerate(paths):
        for b in paths[:i]:
            pairs = list(zip(a, b))
            if all(x is not None and x == y for x, y in pairs):
                return True
            if all(x is None or y is None or x == y for x, y in pairs):
                out = None
    return out


def entries_(c, entries):
    if not entries:
        raise Reject("TK2081", "R-JSON-02")
    if len({e.key for e in entries}) != len(entries):
        raise Reject("TK2081", "R-JSON-02")
    for e in entries:
        if any(x < " " and x not in "\n\r\t" for x in e.key):
            raise Reject("MODEL", "R-JSON-02")
        if e.target is None:
            if e.default is not None or e.count is not None:
                raise Reject("MODEL", "R-JSON-03")
            entries_(c, e.entries)
            continue
        t = target(c, e.target)
        json_type(t)
        if e.count is not None:
            if not isinstance(t, ArrT):
                raise Reject("MODEL", "R-JSON-05")
            ct = target(c, e.count)
            if not is_int(ct) or not ct.fits(t.n):
                raise Reject("TK2079", "R-JSON-05")
        if e.default is not None:
            a = c.expr(e.default)
            if e.optional and is_scalar(t) and a.const is None:
                if not implicit(a.type, None, t):
                    raise not_implicit(a.type, None, t, "R-JSON-03")
                raise Reject("TK2081", "R-JSON-03")
            if not e.optional or not is_scalar(t) or is_str(t) and len(a.const) > t.cap:
                raise Reject("MODEL", "R-JSON-03")
            if not implicit(a.type, a.const, t):
                raise not_implicit(a.type, a.const, t, "R-JSON-03")


def keys(entries):
    for e in entries:
        yield e.key
        yield from keys(e.entries)


def read(c, n):
    if not is_str(c.expr(n.message).type):
        raise Reject("TK2078", "R-JSON-01")
    names = list(keys(n.entries))
    if n.op == "parse":
        entries_(c, n.entries)
    else:
        t = target(c, n.target)
        json_type(t)
        if n.op == "tryGet":
            if any(x < " " for x in n.path):
                raise Reject("MODEL", "R-JSON-07")
            names = SJ.path_steps(n.path)
            if names is None:
                raise Reject("TK2082", "R-JSON-07")
            names = [s for s in names if isinstance(s, str)]
        elif not isinstance(t, (StructT, ArrT)):
            raise Reject("MODEL", "R-JSON-10")
    try:
        sizes = [len(SJ.key_bytes(k, n.utf8)) for k in names]
    except UnicodeEncodeError:
        raise Reject("MODEL", "R-JSON-02")
    if n.op == "parse" and any(s > 255 for s in sizes):
        raise Reject("TK2081", "R-JSON-02")
    if overlap(c, n.targets()):
        raise Reject("TK2079", "R-JSON-06")
    return Ann(BOOL)


def read_stmt(c, s):
    if not isinstance(s.call, J.JsonRead):
        raise Reject("MODEL" if isinstance(s.call, J.Serialize) else "TK4004", "R-JSON-01")      # only a call is a statement (8)
    c.expr(s.call)


def simple(c, n):
    """R-JSON-09: a variable, member or element with a simple index."""
    if isinstance(n, Field):
        return True
    if isinstance(n, S.Member):
        return simple(c, n.base)
    return isinstance(n, S.Index) and simple(c, n.base) and (isinstance(n.index, Field) or c.ann[n.index.nid].const is not None)


def serialized(t, fmt=""):
    """R-JSON-09 for the type of a value."""
    if isinstance(t, StructT):
        for _, _, ft, f in W.json_members(t):
            serialized(ft, f)
    elif isinstance(t, ArrT):
        if t.bounds is not None or t.n is None or t.n > 4:          # so that the text can fit 255 bytes
            raise Reject("MODEL", "R-JSON-09")
        serialized(t.elem)
    elif is_real(t):
        if not fmt:
            raise Reject("TK2080", "R-JSON-09")
    elif is_temporal(t) or is_bits(t):
        raise Reject("TK2080", "R-JSON-09")
    elif not is_scalar(t):
        raise Reject("MODEL", "R-JSON-09")


def serialize(c, n):
    if not (isinstance(n.value, Field) or type(n.value) in PLACE):
        raise Reject("MODEL", "R-JSON-09")
    t = c.place(n.value).type
    if is_scalar(t) and c.prop_of(n.value) is None:
        raise Reject("TK2080" if is_temporal(t) or is_bits(t) else "TK2078", "R-JSON-09")
    if not isinstance(t, (StructT, ArrT)) or c.prop_of(n.value) is not None or not simple(c, n.value):
        raise Reject("MODEL", "R-JSON-09")
    serialized(t)
    return Ann(c_string())


def state(c, n):
    return Ann(J.ERROR if n.prop == "error" else INT)


def error_lit(c, n):
    return Ann(J.ERROR, J.ERROR.value(n.member))


EXPR.update({T.StrLit: literal, T.Template: template, J.JsonRead: read, J.Serialize: serialize, J.JsonState: state,
             J.ErrorLit: error_lit})
STMT[J.JsonStmt] = read_stmt
