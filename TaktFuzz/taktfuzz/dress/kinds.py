"""The kinds of dressing: rewrites of a printed program that by the specification give the same program.

Every function takes the logical lines (dress/lex.py), changes them and counts what it did in `cov` (features `Dress:*`,
read by the register coverage/constructs.py). The names it adds begin with `z`, which the generator never uses.
"""
import re
import struct

from . import lex
from . import source as S
from .lex import Tok, make

WIDTH = "    "
IDENT = re.compile(r"[a-z][a-zA-Z0-9_]*\Z")


class Names:
    def __init__(self, tag):
        self.tag, self.n = tag, 0

    def __call__(self):
        self.n += 1
        return f"z{self.tag}{self.n}"


def line(text, d=0):
    ts = make(text)
    ts[0].ws = WIDTH * d
    return ts


def insert(ls, places):
    """Insert lines before the given indices: [(index, [line, ...])]."""
    for k, new in sorted(places, key=lambda x: -x[0]):
        ls[k:k] = new


# --- constants (L37, B01-B03, L43)

TIME = re.compile(r"(\d[\d_]*)ms\Z")
UNITS = {"ms": 1, "s": 1000, "min": 60000}


def exact32(text):
    v = float(text)
    return struct.unpack("<f", struct.pack("<f", v))[0] == v


def literal_type(t):
    """The type of a constant with the value of the literal, or None: left as it is."""
    if t.kind == "id":
        return "bool" if t.text in ("true", "false") else None
    if t.kind == "str":
        return "string" if t.text.startswith('"') and not t.text.startswith('"""') and "\\" not in t.text and len(t.text) > 2 \
            and t.text.isascii() else None
    if t.kind == "cal":
        return "dt" if "T" in t.text and "-" in t.text else "date" if "-" in t.text else "tod"
    if t.kind != "num":
        return None
    x = t.text.replace("_", "")
    if re.fullmatch(r"\d+|0x[0-9A-Fa-f]+", x):
        return "int" if int(x, 0) < 2 ** 31 else "uint" if int(x, 0) < 2 ** 32 else None
    if re.fullmatch(r"\d+ms", x):
        return "time" if int(x[:-2]) < 2 ** 31 else None
    return "float" if re.fullmatch(r"\d+\.\d+", x) and exact32(x) else None     # another real keeps its text (D-053)


class Const:
    """Random constant expressions of a given value."""

    def __init__(self, rng, names, cov):
        self.rng, self.names, self.cov = rng, names, cov
        self.top = []                       # lines of helper declarations
        self.room = 500                     # bytes of the globals for countof: the results share 64 KiB with them

    def note(self, what):
        self.cov[f"Dress:const:{what}"] += 1

    def int_(self, v, depth=2):
        """Text of a constant int expression with the value v."""
        r = self.rng
        form = r.choice(("lit", "sum", "mul", "cond", "sizeof", "countof", "enum", "shift")) if depth else "lit"
        if form == "sum":
            a = r.randint(-1000, 1000) if abs(v) < 2 ** 30 else r.randint(0, 1000) * (1 if v > 0 else -1)
            return f"({self.int_(v - a, depth - 1)} + {self.int_(a, depth - 1)})"
        if form == "mul" and v > 1:
            k = r.randint(2, 9)
            return f"({self.int_(v // k, depth - 1)} * {k} + {v % k})"
        if form == "shift" and 0 <= v < 2 ** 30:
            return f"({v} << 3 >> 3)" if v < 2 ** 27 else f"({v} | {v & 0xFF})"
        if form == "cond":
            return f"({self.bool_(True, depth - 1)} ? {self.int_(v, depth - 1)} : {r.randint(0, 99)})"
        if form in ("sizeof", "countof", "enum") and -2 ** 30 < v < 2 ** 30:
            n = r.randint(1, 40)
            z = self.names()
            t, size = r.choice((("int", 4), ("bool", 1), ("string[5]", 6)))
            if form == "countof" and n * size > self.room:
                form = "sizeof"
            if form == "countof":
                self.room -= n * size
                self.top.append(f"global {t}[{n}] {z};")
                text, k = f"countof({z})", n
            elif form == "enum":
                self.top.append(f"enum {z} {{ A = {n}, B }}")
                text, k = f"(int){z}.B", n + 1
            else:
                t, size = r.choice((("int", 4), ("double", 8), ("byte", 1), ("bool", 1), ("short", 2), ("dt", 8),
                                    (f"string[{n}]", n + 1)))
                self.top.append(f"alias {z} = {t};")
                text, k = f"sizeof({z})", size
            self.note(form)
            return f"({text} + {self.int_(v - k, 0)})"
        return str(v) if v >= 0 else f"({v})"

    def bool_(self, v, depth=1):
        r = self.rng
        form = r.choice(("lit", "cmp", "not", "and", "or", "is", "size", "text", "strings")) if depth else "lit"
        a, b = r.randint(-9, 9), r.randint(-9, 9)
        if form == "cmp":
            op = {"<": a < b, "<=": a <= b, ">": a > b, ">=": a >= b, "==": a == b, "!=": a != b}
            return "(%s %s %s)" % (a, r.choice([o for o, x in op.items() if x == v] or ["<"]), b) if v in op.values() else "false"
        if form == "not":
            return f"(!{self.bool_(not v, depth - 1)})"
        if form == "and":
            return f"({self.bool_(v, depth - 1)} && {self.bool_(True, depth - 1)})"
        if form == "or":
            return f"({self.bool_(False, depth - 1)} || {self.bool_(v, depth - 1)})"
        if form == "is":
            i, t = self.names(), self.names()
            self.top += [f"interface {i} {{ }}", f"type {t}{f' : {i}' if v else ''} {{ }}"]
            self.note("implements")
            return f"implements({t}, {i})" if r.random() < .5 else f"({t} implements {i})"
        if form == "size":
            return f"(sizeof(dt) {'==' if v else '!='} 8)"
        if form == "strings":
            self.note("strings")
            x, y = ("".join(r.choice("aAbZ0 ") for _ in range(r.randint(0, 3))) for _ in range(2))
            ops = {"<": x < y, "<=": x <= y, ">": x > y, ">=": x >= y, "==": x == y, "!=": x != y}
            return f'("{x}" {r.choice([o for o, c in ops.items() if c == v])} "{y}")'
        if form == "text":
            self.note("nameof")
            z = self.names()
            self.top.append(f"const int {z} = {r.randint(0, 9)};")
            return f"(nameof({z}).Length {'==' if v else '!='} {len(z)})"
        return "true" if v else "false"

    def of(self, typ, text):
        r = self.rng
        if typ == "int":
            return self.int_(int(text.replace("_", ""), 0))
        if typ == "bool":
            return self.bool_(text == "true", 2)
        if typ == "time":
            v = int(text.replace("_", "")[:-2])
            a = r.randint(0, v)
            return r.choice((text, f"{a}ms + {v - a}ms", f"{v // 1000}s + {v % 1000}ms", f"{v // 60000}min + {v % 60000}ms"))
        if typ == "string":
            body = text[1:-1]
            if IDENT.match(body) and body not in lex.KEYWORDS and r.random() < .6:
                z = self.names()
                self.top += [f"namespace {z} {{ const int {body} = 0; }}"]
                self.note("nameof")
                return f"nameof({z}.{body})"
            k = r.randint(0, len(body))
            return r.choice((text, f'"{body[:k]}" + "{body[k:]}"'))
        return text


def constant_spots(ls, decls):
    """(line, token) of the literals that a constant may replace: not in attributes, enums or JSON paths."""
    skip = set()
    for d in decls:
        if d.kind == "enum":
            skip.update(range(d.start, d.end))
    out = []
    for k, ln in enumerate(ls):
        if k in skip or not ln or ln[0].text == "[" and depth0_attr(ln):
            continue
        json = any(t.kind == "id" and t.text == "json" or t.kind == "id" and t.text.startswith("Json") for t in ln)
        for j, t in enumerate(ln):
            typ = literal_type(t)
            if typ is None or typ == "string" and json:
                continue
            prev = ln[j - 1] if j else None
            if typ == "bool" and prev is not None and prev.text == ".":
                continue
            if typ == "string" and j + 1 < len(ln) and ln[j + 1].kind == "ie":
                continue
            out.append((k, j, typ))
    return out


def depth0_attr(ln):
    return ln[0].text == "["


def const(ls, rng, cov, share=.06):
    """L37: literals become named constants of the four places, their values random constant expressions."""
    names = Names("c")
    decls = S.declarations(ls)
    owner, stmts = {}, {}
    for d in decls:
        for k in range(d.start, d.end):
            owner[k] = d
    for d, s in S.all_statements(ls):
        for k in range(s.start, s.end):
            stmts[k] = s                                                        # the innermost one wins
    ex = Const(rng, names, cov)
    places = []
    top, late = [], []
    for k, j, typ in constant_spots(ls, decls):
        if rng.random() >= share:
            continue
        d = owner.get(k)
        where = rng.choice(["top", "namespace", "member", "block"])
        if where == "member" and (d is None or d.kind not in ("type", "program") or k <= d.open):
            where = "top"
        if where == "block" and k not in stmts:
            where = "namespace"
        t = ls[k][j]
        z = names()
        cap = f"[{len(t.text) - 2}]" if typ == "string" else ""      # `string` has 80, the text adapts to the other arms
        text = f"const {typ}{cap} {z} = {ex.of(typ, t.text)};"
        use = z
        if where == "top":
            (top if rng.random() < .5 else late).append(line(text))
        elif where == "namespace":
            ns = names()
            late.append(line(f"namespace {ns}.{z} {{ {text} }}"))
            use = f"{ns}.{z}.{z}"
        elif where == "member":
            at = rng.choice((d.open + 1, d.end - 1)) if d.kind == "type" else d.end - 1
            places.append((at, [line(text, 1)]))
            use = z if d.kind == "program" or rng.random() < .5 else f"{d.name}.{z}"
        else:
            s = stmts[k]
            places.append((s.start, [line(text, S.depth(ls[s.start]))]))
        ls[k][j] = (make(use, t.ws), t.hole)
        cov[f"Dress:const:{where}"] += 1
        cov[f"Dress:const:type:{typ}"] += 1
    for ln in ls:                                                               # only now: the indices have been used
        for j in range(len(ln) - 1, -1, -1):
            if isinstance(ln[j], tuple):
                new, hole = ln[j]
                for t in new:
                    t.hole = hole
                ln[j:j + 1] = new
    helpers = [line(x) for x in ex.top]
    rng.shuffle(helpers)
    insert(ls, places)
    ls[0:0] = top + helpers
    ls += late


# --- aliases (L38)

def fields_of(ls, decls):
    """{(declaration name, field): (type text, line)} of the data fields of the program and of the Case types."""
    out = {}
    for d in decls:
        if d.kind == "program" or d.kind == "type" and d.name.startswith("Case"):
            for k in range(d.open + 1, d.end):
                if S.depth(ls[k]) == 1:
                    m = re.match(r"([\w.]+(?:\[[^\]]*\])*) ((?:c\d+_)?v\d+)(?: =|;)", S.text(ls[k]))
                    if m:
                        out[d.name, m[2]] = (m[1], k)
    return out


def alias(ls, rng, cov, share=.25):
    """L38: names of types and paths to data become aliases on every level."""
    names = Names("a")
    decls = S.declarations(ls)
    top, places = [], []
    # paths
    fields = fields_of(ls, decls)
    stmts = S.all_statements(ls)
    for d in decls:
        mine = {f: t for (n, f), (t, _) in fields.items() if n == d.name}
        if not mine:
            continue
        chosen = {}
        for f, t in mine.items():
            if rng.random() < share:
                chosen[f] = t
        made = {}                                                               # (path text) -> member alias
        inner = {}
        for dd, s in stmts:
            if dd is d:
                for k in range(s.start, s.end):
                    inner[k] = s
        for k in range(d.open + 1, d.end - 1):
            ln = ls[k]
            if S.depth(ln) < 2:
                continue
            j = 0
            while j < len(ln):
                t = ln[j]
                if t.kind == "id" and t.text in chosen and (j == 0 or ln[j - 1].text != ".") and \
                        not (j + 1 < len(ln) and ln[j + 1].text in ("=", ":") and j and ln[j - 1].text in ("{", ",", "(")):
                    n = path_end(ln, j, chosen[t.text], rng)
                    path = "".join(x.text for x in ln[j:n])
                    how = rng.choice(("member", "member", "block", "chain"))
                    if how == "block" and k in inner:
                        z = names()
                        s = inner[k]
                        places.append((s.start, [line(f"alias {z} = {path};", S.depth(ls[s.start]))]))
                        cov["Dress:alias:block"] += 1
                    else:
                        z = made.get(path)
                        if z is None:
                            z = made[path] = names()
                            target = path
                            if how == "chain":
                                z2 = names()
                                places.append((rng.choice((d.open + 1, d.end - 1)) if d.kind == "type" else d.end - 1,
                                               [line(f"alias {z2} = {path};", 1)]))
                                target = z2
                                cov["Dress:alias:chain"] += 1
                            places.append((d.end - 1, [line(f"alias {z} = {target};", 1)]))
                            cov["Dress:alias:member"] += 1
                    cov["Dress:alias:" + ("bits" if any(x.text == ".." for x in ln[j:n]) else "bit" if chosen[t.text] in ("word", "dword") and n > j + 1 else
                                          "part" if n > j + 1 else "whole")] += 1
                    ln[j:n] = [Tok("id", z, t.ws, t.hole)]
                j += 1
    # globals
    for d in decls:
        if d.kind == "global" and rng.random() < .5:
            z = names()
            hit = False
            for k, ln in enumerate(ls):
                if k == d.head:
                    continue
                for j, t in enumerate(ln):
                    if t.kind == "id" and t.text == d.name and (j == 0 or ln[j - 1].text != ".") and rng.random() < .5:
                        t.text, hit = z, True
            if hit:
                top.append(line(f"alias {z} = {d.name};"))
                cov["Dress:alias:top"] += 1
    # types
    kinds = {d.name: d.kind for d in decls if d.kind in ("struct", "type", "enum", "interface")}
    types = {}
    for k, ln in enumerate(ls):
        for j, t in enumerate(ln):
            if t.kind != "id" or t.text not in lex.BUILTIN and t.text not in kinds or rng.random() >= share:
                continue
            nxt = ln[j + 1].text if j + 1 < len(ln) else ""
            prv = ln[j - 1].text if j else ""
            if nxt in ("(", ")", ".", "=", ":") or prv in (".", ":", "enum", "struct", "type", "interface", "const", "extern", "event"):
                continue                                                        # a cast, a call, float.NaN, a declaration
            if t.text == "string" and nxt == "[" or t.text in ("bool",) and nxt == "[":
                if t.text == "string" and j + 4 < len(ln) and ln[j + 3].text == "]" and ln[j + 2].kind == "num":
                    whole = "".join(x.text for x in ln[j:j + 4])
                    z = types.setdefault(whole, names())
                    ln[j:j + 4] = [Tok("id", z, t.ws, t.hole), *[Tok("com", "", "") for _ in range(3)]]
                    cov["Dress:alias:type:string"] += 1
                continue
            if prv == "," and nxt in (",", ")", "]"):
                continue
            z = types.setdefault(t.text, names())
            cov[f"Dress:alias:type:{kinds.get(t.text, 'builtin')}"] += 1
            t.text = z
    for ln in ls:
        ln[:] = [t for t in ln if t.text]
    top += [line(f"alias {z} = {t};") for t, z in types.items()]
    rng.shuffle(top)
    insert(ls, places)
    if rng.random() < .5:
        ls[0:0] = top
    else:
        ls += top


def path_end(ln, j, typ, rng):
    """End of the static path that starts with the field on token j: members and constant selectors of its type."""
    n = j + 1
    if rng.random() < .3:
        return n
    m = re.fullmatch(r"(\w+)((?:\[[^\]]*\])*)", typ)
    base, dims = m[1], re.findall(r"\[([^\]]*)\]", m[2])
    if base == "string":
        dims = dims[1:]
    while n < len(ln):
        if ln[n].text == "[" and dims:
            e = n + 1
            while ln[e].text in (",", "-") or ln[e].kind == "num" and ln[e].text.isdigit():
                e += 1
            if ln[e].text != "]":
                return n
            index = "".join(x.text for x in ln[n + 1:e]).split(",")
            if not re.fullmatch(r"[-\d.,]+", dims[0]):             # a bound that is a named constant
                return n
            for i, size in zip(index, dims[0].split(",")):
                lo, hi = (size.split("..") + [None])[:2] if ".." in size else ("0", str(int(size) - 1))
                if not int(lo) <= int(i) <= int(hi):
                    return n
            n = e + 1
            dims = dims[1:]
        elif ln[n].text == "[" and base in ("word", "dword") and ln[n + 1].text.isdigit() and ln[n + 2].text == "]":
            return n + 3
        elif ln[n].text == "[" and base in ("byte", "word", "dword") and not dims and ln[n + 2].text == ".." and \
                ln[n + 1].text.isdigit() and ln[n + 3].text.isdigit() and ln[n + 4].text == "]":
            return n + 5                                            # a range of bits (D-114)
        elif ln[n].text == "." and base == "P" and not dims:
            return n + 2
        else:
            return n
    return n


# --- raw literals (X01-X03, X05)

ESC = {"n": "\n", "t": "\t", '"': '"', "\\": "\\"}


def decode(body):
    """The text of an ordinary literal, or None: an escape that a raw literal cannot say (or that this file does not know)."""
    out = []
    i = 0
    while i < len(body):
        if body[i] == "\\":
            c = ESC.get(body[i + 1])
            if c is None:
                return None
            out.append(c)
            i += 2
        else:
            out.append(body[i])
            i += 1
    return "".join(out)


def raw_layout(text, rng, holes=False):
    """(opening, function that lays a piece out, closing), or None when no raw literal has this text."""
    if '"""' in text:
        return None
    simple = text and "\n" not in text and not text.startswith('"') and not text.endswith('"')
    rows = text.split("\n")
    multi = all(r.strip(" \t") for r in rows)
    if not simple and not multi or simple and rng.random() < .5 or "\r" in text:
        if not simple or "\r" in text:
            return None
        return '"""', (lambda s: s), '"""', "single"
    if not multi:
        return None
    pad = rng.choice(("", " ", "    ", "\t", "  \t"))
    return '"""\n' + pad, (lambda s: s.replace("\n", "\n" + pad)), "\n" + pad + '"""', "multi" if len(rows) > 1 else "line"


def raw(ls, rng, cov, share=.5):
    """X01-X03, X05: ordinary literals and templates written as raw ones."""
    for ln in ls:
        if not ln or ln[0].text == "[" or any(t.kind == "id" and t.text in ("json", "Path", "Capture") for t in ln):
            continue
        j = 0
        while j < len(ln):
            t = ln[j]
            m = re.match(r"([A-Za-z]\w*)?\"(?!\"\")", t.text) if t.kind == "str" else None
            if m and not t.hole and t.text != '""' and rng.random() < share:
                v = decode(t.text[m.end():-1])
                r = raw_layout(v, rng) if v else None
                if r:
                    t.text = (m[1] or "") + r[0] + r[1](v) + r[2]
                    cov[f"Dress:raw:{r[3]}"] += 1
                    if '"' in v or "\\" in v:
                        cov["Dress:raw:quotes"] += 1
            if t.kind == "is" and t.text.endswith("{") and '$"' in t.text and not t.text.startswith("$$") and not t.hole:
                e = j
                while ln[e].kind != "ie" or ln[e].hole:
                    e += 1
                if rng.random() < share and template_raw(ln[j:e + 1], rng):
                    cov["Dress:raw:template"] += 1
                j = e
            j += 1


def template_raw(toks, rng):
    """`$"…{x:F2}…"` as `$$\"""…{{x:F2}}…\"""` in place; False when it cannot be written so."""
    if any(t.hole and t.kind not in ("id", "num", "op") for t in toks):
        return False
    segs = [t for t in toks if not t.hole and t.kind in ("is", "im", "ie")]
    pieces = []
    for t in segs:
        s = t.text
        head = ""
        if t is segs[0]:
            k = s.index('$"')
            head, s = s[:k], s[k + 2:]
        else:
            k = s.index("}")
            head, s = s[:k], s[k + 1:]
        s = s[:-1]                                      # { or the closing quote
        s = s.replace("{{", "\1").replace("}}", "\2")
        v = decode(s)
        if v is None or "\1\1" in v or "\2\2" in v:
            return False
        v = v.replace("\1", "{").replace("\2", "}")
        pieces.append((t, head, v))
    whole = "\0".join(v for _, _, v in pieces)
    r = raw_layout(whole, rng, True)
    if r is None or any(v.endswith("{") or v.startswith("}") for _, _, v in pieces):
        return False                                    # a brace next to a hole: the probes of X05 have it (statics)
    for t, head, v in pieces:
        first, last = t is pieces[0][0], t is pieces[-1][0]
        t.text = (head + "$$" + r[0] if first else head + "}}") + r[1](v) + (r[2] if last else "{{")
    return True


# --- code decided during compilation (L41, L42, P05)

GARBAGE = ("{z}Missing.Run(1, \"a\" * 2);", "int {z} = \"text\";", "{z}None = {z}Nil + 1;", "string {z} = 5 + true;",
           "if (5) {{ return 7 + \"x\"; }}", "{z}Type {z} = new{z}(1, 2);", "for (int {z} = 0; {z}; {z}++) {{ {z}X[{z}] = 1; }}")
DECL = re.compile(r"(?:const |ref |alias |using |static )|[\w.]+(?:\[[^\]]*\])*\s+[A-Za-z_]\w*\s*(?:=|;|$)")


def declares(ls, s):
    """Whether the statement brings a name to the rest of its block."""
    t = S.text(ls[s.start])
    if re.match(r"(?:return|if|while|for|switch|do|emit|once|on|break|continue)\b|\{", t):      # `double x` is no `do`
        return bool(re.search(r"\bout [\w.]+(\[[^\]]*\])* \w", t))
    return bool(DECL.match(t) or re.search(r"\bout [\w.]+(\[[^\]]*\])* \w", t))


def static_if(ls, rng, cov, share=.05):
    """L42: a statement becomes the chosen branch of a `static if`, the other branch does not type check."""
    names = Names("s")
    ex = Const(rng, names, cov)
    places = []
    used = set()
    for d, s in S.all_statements(ls):
        if rng.random() >= share or declares(ls, s) or any(k in used for k in range(s.start, s.end)):
            continue
        used.update(range(s.start, s.end))
        ind = S.depth(ls[s.start])
        yes = rng.random() < .5
        bad = rng.choice(GARBAGE).format(z=names())
        cond = ex.bool_(yes, 2)
        for k in range(s.start, s.end):
            if ls[k]:
                ls[k][0].ws = WIDTH + ls[k][0].ws
        head = line(f"static if ({cond})", ind)
        opening, closing = line("{", ind), line("}", ind)
        if yes:
            tail = [[], ["else {", bad, "}"], [f"else static if ({names()}Unknown) {{ }} else {{ {bad} }}"]][rng.randint(0, 2)]
            places += [(s.start, [head, opening]), (s.end, [closing] + [line(x, ind) for x in tail])]
            cov["Dress:staticIf:" + ("then" if tail else "alone")] += 1
        else:
            places += [(s.start, [head, line("{", ind), line(bad, ind + 1), line("}", ind), line("else", ind), opening]),
                       (s.end, [closing])]
            cov["Dress:staticIf:else"] += 1
    helpers = [line(x) for x in ex.top]
    insert_nested(places, ls)
    ls += helpers


def insert_nested(places, ls):
    """Insertions at the same index: a closing one before an opening one."""
    by = {}
    for k, new in places:
        by.setdefault(k, []).append(new)
    for k in sorted(by, reverse=True):
        news = sorted(by[k], key=lambda n: 0 if n[0][0].text == "}" else 1)
        ls[k:k] = [x for n in news for x in n]


def static_assert(ls, rng, cov, share=.02):
    """L41: true assertions on every place where one may stand."""
    names = Names("t")
    ex = Const(rng, names, cov)
    places = []

    def one():
        tail = rng.choice(("", ', "message"', ","))
        return f"static assert({ex.bool_(True, 2)}{tail});"
    for d in S.declarations(ls):
        if d.kind in ("type", "struct", "program") and rng.random() < .4:
            places.append((d.end - 1, [line(one(), 1)]))
            cov[f"Dress:assert:{d.kind}"] += 1
        elif rng.random() < .1:
            places.append((d.start, [line(one())]))
            cov["Dress:assert:file"] += 1
    for d, s in S.all_statements(ls):
        if rng.random() < share:
            places.append((s.start, [line(one(), S.depth(ls[s.start]))]))
            cov["Dress:assert:block"] += 1
    insert(ls, places)
    ls += [line(x) for x in ex.top] + [line(f"namespace {names()} {{ static assert(true); }}")]
    cov["Dress:assert:namespace"] += 1


INTS = ("int", "short", "ushort", "byte", "sbyte")


def conditional(ls, rng, cov, share=.06):
    """P05: calls that are not compiled, with side effects in their arguments; functions whose symbol is defined."""
    names = Names("p")
    f, m, g = names(), names(), names()
    decls = S.declarations(ls)
    fields = fields_of(ls, decls)
    places = []
    owners = {}
    for d, s in S.all_statements(ls):
        if rng.random() >= share:
            continue
        mine = [n for (o, n), (t, _) in fields.items() if o == d.name and t in INTS]
        args = [f"{x}++" if rng.random() < .5 else f"++{x}" for x in rng.sample(mine, min(len(mine), 2))] or ["1"]
        args += ["2"] * (2 - len(args))
        ind = S.depth(ls[s.start])
        if d.kind in ("type", "program") and rng.random() < .5:
            owners[d.name] = d
            text = f"{m}({args[0]}, {args[1]});"
            cov["Dress:conditional:method"] += 1
        else:
            text = f"{f}({args[0]}, {args[1]});"
            cov["Dress:conditional:function"] += 1
        places.append((s.start, [line(text, ind)]))
    for d in owners.values():
        places.append((d.end - 1, [line("[Conditional(ZOFF)]", 1), line(f"void {m}(int a, int b) {{ {g} += a * b; }}", 1)]))
    for d in decls:
        if d.kind == "function" and ls[d.head][0].text == "void" and rng.random() < .7:
            places.append((d.start, [line(f"[Conditional({rng.choice(('TAKT', 'FOXTROT_2'))})]")]))
            cov["Dress:conditional:defined"] += 1
    insert(ls, places)
    ls += [line(f"global int {g};"), line("[Conditional(ZOFF)]"), line(f"void {f}(int a, int b) {{ {g} += a - b; }}")]


# --- lists (L57, L36)

LISTS = {"(": ")", "[": "]", "{": "}"}


def commas(ls, rng, cov, share=.2):
    """L57: a trailing comma in lists of more than one item, and in some lists of one item."""
    for ln in ls:
        stack = []
        add = []
        for j, t in enumerate(ln):
            if t.kind != "op":
                continue
            if t.text in LISTS:
                stack.append([j, 0, False])
            elif t.text in (")", "]", "}") and stack:
                o, n, dots = stack.pop()
                if dots or j == o + 1 or t.hole and t.text == "}":
                    continue
                prev = ln[o - 1] if o else None
                kind = ln[o].text
                if kind == "(":
                    call = prev is not None and prev.kind == "id" and prev.text not in lex.KEYWORDS
                    what = "call" if call else None
                    if prev is not None and prev.text in ("rising", "falling", "changed", "prev", "every", "after"):
                        what = None
                    if n and not call:
                        what = None
                elif kind == "[":
                    what = None if not n or prev is not None and prev.text == "string" else "brackets"
                    if ln[0] is ln[o]:
                        what = "attribute" if j == len(ln) - 1 else None
                else:
                    what = "braces" if n or ln[o + 2:o + 3] and ln[o + 2].text == "=" else None
                if ln[j - 1].text in (",", ";"):
                    what = None
                if what and rng.random() < share:
                    add.append(j)
                    cov[f"Dress:comma:{what}"] += 1
            elif t.text == "," and stack:
                stack[-1][1] += 1
            elif t.text in ("..", ";") and stack:
                stack[-1][2] = True
        for j in reversed(add):
            ln.insert(j, Tok("op", ",", rng.choice(("", " ")), ln[j].hole))


def attributes(ls, rng, cov):
    """L36: sections of attributes joined and split."""
    k = 0
    while k + 1 < len(ls):
        a, b = ls[k], ls[k + 1]
        if a and b and a[0].text == b[0].text == "[" and a[-1].text == b[-1].text == "]" and rng.random() < .7:
            a[-1:] = [Tok("op", ",")] + ([Tok("id", b[1].text, " ")] + b[2:])
            del ls[k + 1]
            cov["Dress:attribute:joined"] += 1
            continue
        k += 1
    for ln in ls:
        j = 0
        while ln and ln[0].text == "[" and j + 1 < len(ln):         # [A] [B] int x; -> [A, B] int x;
            if ln[j].text == "]" and ln[j + 1].text == "[" and rng.random() < .7:
                ln[j:j + 2] = [Tok("op", ",")]
                cov["Dress:attribute:joined"] += 1
            j += 1


# --- places of declarations (L02, L03, L04)

FILE = "//~ file"
DEFINES = "//~ defines"


def order(ls, rng, cov):
    """L02: declarations in another order; only the globals keep theirs, which is the order of their initializers."""
    blocks = [(d, ls[d.start:d.end]) for d in S.declarations(ls)]
    globals_ = [b for d, b in blocks if d.kind == "global"]
    others = [b for d, b in blocks if d.kind != "global"]
    rng.shuffle(others)
    for b in globals_[::-1]:
        others.insert(0, b)
    ls[:] = [ln for b in others for ln in b]
    cov["Dress:order"] += 1


def places(ls, rng, cov):
    """L02-L04: declarations in namespaces and in more files."""
    names = Names("n")
    blocks = [(d, ls[d.start:d.end]) for d in S.declarations(ls)]
    nfiles = rng.randint(1, 3)
    files = [[] for _ in range(nfiles)]
    for b, k in zip(blocks, sorted(rng.randrange(nfiles) for _ in blocks)):
        files[k].append(b)
    spaces = [f"{names()}.{names()}", names()]
    out = []
    used = set()
    for k, f in enumerate(files):
        body = []
        for d, lines_ in f:
            r = rng.random()
            if d.kind in ("program", "using") or lines_ and lines_[0] and lines_[0][0].text == "namespace" or r < .6:
                body += lines_
                continue
            ns = rng.choice(spaces)
            used.add(ns)
            cov["Dress:namespace:" + d.kind] += 1
            body += [line(f"namespace {ns}"), line("{")] + lines_ + [line("}")]
        out.append(body)
    result = []
    for k, body in enumerate(out):
        if k:
            result.append([Tok("com", f"{FILE} part{k}")])
            cov["Dress:file"] += 1
        result += [line(f"using {ns};") for ns in sorted(used)] + body
    ls[:] = result


# --- directives (P01, P02, P04)

UNLEXABLE = ('"never closed', "/* never closed", "@@@ $ ` \u00e9\u4e2d", "}}} )) ]", "'x' 12ab 0x", 'string s = "\\q;', "else else { (",
             '$"{', '"""', "case ~ \\", "// a comment", "int fine = 5;")


class Symbols:
    def __init__(self, rng, defined=(), prefix="Z"):
        self.rng = rng
        self.on = {"TAKT", "FOXTROT_2", *defined}
        self.off = {"FOXTROT_K", "FOXTROT_L", "zon", "UNKNOWN", "takt"}

    def cond(self, v, depth=3):
        """A condition with the value v."""
        r = self.rng
        form = r.choice(("sym", "lit", "not", "and", "or", "eq", "par")) if depth else r.choice(("sym", "lit"))
        if form == "sym":
            return r.choice(sorted(self.on if v else self.off))
        if form == "not":
            return "!" + self.atom(not v, depth - 1)
        if form == "and":
            a = v or r.random() < .5
            b = v or not a or r.random() < .5
            if not v and a and b:
                b = False
            return f"{self.atom(a, depth - 1)} && {self.atom(b, depth - 1)}"
        if form == "or":
            a = v and r.random() < .5
            b = v and (not a or r.random() < .5)
            return f"{self.atom(a, depth - 1)} || {self.atom(b, depth - 1)}"
        if form == "eq":
            a = r.random() < .5
            op = r.choice(("==", "!="))
            b = a if (op == "==") == v else not a
            return f"{self.atom(a, depth - 1)} {op} {self.atom(b, depth - 1)}"
        if form == "par":
            return f"({self.cond(v, depth - 1)})"
        return "true" if v else "false"

    def atom(self, v, depth):
        c = self.cond(v, depth)
        return c if re.fullmatch(r"!?\w+", c) else f"({c})"


def directives(ls, rng, cov, share=.03):
    """P01, P02, P04: conditional compilation around ranges of lines that need not be whole statements."""
    files = [[]]
    for ln in ls:
        if ln and ln[0].text.startswith(FILE):
            files.append([])
        files[-1].append(ln)
    out = []
    cli = rng.sample(("ZCLI", "zcli", "Zcli"), rng.randint(0, 2))
    for f in files:
        sym = Symbols(rng, cli)
        sym.off |= {"ZCLI", "zcli", "Zcli"} - set(cli)
        head = f[:1] if f and f[0] and f[0][0].text.startswith(FILE) else []
        body = f[len(head):]
        new = []
        opened = []                                                     # (remaining lines, tail of the group)

        def d(text):
            new.append([Tok("com", rng.choice(("", " ", "\t", "    ")) + "#" + rng.choice(("", "", " ")) + text)])

        def dead():
            for _ in range(rng.randint(0, 3)):
                new.append([Tok("com", rng.choice(UNLEXABLE))])
            if rng.random() < .3:                                       # a whole group inside an inactive block
                d("if " + sym.cond(rng.random() < .5))
                new.append([Tok("com", rng.choice(UNLEXABLE))])
                if rng.random() < .5:
                    d("else")
                    d("define ZDEAD")
                    d("error dead")
                d("endif")
                cov["Dress:if:nested"] += 1

        for ln in body:
            for o in opened:
                o[0] -= 1
            while opened and opened[-1][0] < 0:
                opened.pop()[1]()
            r = rng.random()
            if r < share:
                n = min([rng.choice((0, 1, 2, 5, 20, 100))] + [o[0] for o in opened])
                form = rng.choice(("if", "else", "elif", "region", "symbol"))
                if form == "region":
                    d("region " + rng.choice(("", "Name", 'any "text /*')))
                    opened.append([n, lambda: d("endregion")])
                elif form == "symbol":
                    s = rng.choice(("ZA", "ZB", "ZC", "zcli"))
                    if s in sym.on:
                        d(f"undef {s}")
                        sym.on.discard(s)
                        sym.off.add(s)
                    else:
                        d(f"define {s}")
                        sym.off.discard(s)
                        sym.on.add(s)
                else:
                    if form == "if":
                        d("if " + sym.cond(True))
                    else:
                        d("if " + sym.cond(False))
                        dead()
                        if form == "elif":
                            if rng.random() < .5:
                                d("elif " + sym.cond(False))
                                dead()
                            d("elif " + sym.cond(True))
                        else:
                            d("else")

                    def tail(form=form, c=rng.random() < .5):
                        if form != "else" and rng.random() < .6:
                            if rng.random() < .5:
                                d("elif " + sym.cond(rng.random() < .5))
                                dead()
                            d("else")
                            dead()
                        d("endif")
                    opened.append([n, tail])
                cov[f"Dress:if:{form}"] += 1
            new.append(ln)
        while opened:
            opened.pop()[1]()
        out += head + new
    if cli:
        out[0:0] = [[Tok("com", f"{DEFINES} {','.join(cli)}")]]
        cov["Dress:if:cli"] += 1
    ls[:] = out


# --- lexical layout (L01)

SPACES = ("", "", " ", "  ", "\t", "\n", "\n\n    ", " /* c */ ", '/* "quote */', "/*\n#if NOT_A_DIRECTIVE\n*/", "/**/", "/* // */",
          " // to the end of the line \" /*\n", "\n//\n", "/* one /* only */")
WORD = re.compile(r"[\w\"$@]")


def layout(ls, rng, cov, share=.05):
    """L01: other white space, line ends and comments between tokens."""
    crlf = rng.random() < .3
    for ln in ls:
        if not ln or ln[0].kind == "com":
            continue
        for a, b in zip(ln, ln[1:]):
            if a.hole or b.hole or b.kind in ("im", "ie") or a.kind in ("is", "im"):
                continue
            if rng.random() >= share:
                continue
            ws = rng.choice(SPACES)
            if not ws and b.ws:
                if WORD.match(a.text[-1]) and WORD.match(b.text[0]) or a.kind == "op" and b.kind == "op" or a.kind == "num":
                    continue
            if a.text == "/" and ws.startswith("/"):
                continue
            b.ws = ws
            cov["Dress:layout:" + ("comment" if "/" in ws else "lines" if "\n" in ws else "space" if ws else "none")] += 1
        if rng.random() < share:
            ln.append(Tok("com", rng.choice(("// end \"", "/* end */", "//", "// é \\")), " "))
            cov["Dress:layout:comment"] += 1
    if crlf:
        for ln in ls:
            for t in ln:
                t.ws = t.ws.replace("\n", "\r\n")
                t.text = t.text.replace("\n", "\r\n")
        cov["Dress:layout:crlf"] += 1
    return crlf


RENAMED = re.compile(r"(?:c\d+_)?v\d+\Z|q\d+\Z|Case\d+\Z|C\d+[A-Z]\w*\Z|[A-Z]\d*_k[a-z0-9]{5}x*\Z")


def rename(ls, rng, cov, seen):
    """L01: other identifiers, some of which differ in the case of a letter only."""
    pool = []
    for ln in ls:
        for t in ln:
            if t.kind == "id" and RENAMED.match(t.text) and t.text not in seen:
                n = len(seen)
                if pool and rng.random() < .5:
                    new = pool.pop().swapcase()
                else:
                    new = rng.choice(("z", "_z", "Zz", "z_")) + rng.choice("abcXYZ_") + f"x{n}" + rng.choice(("", "_", "Q"))
                    pool.append(new)
                seen[t.text] = new
    for ln in ls:
        for t in ln:
            if t.kind == "id" and t.text in seen:
                t.text = seen[t.text]
    cov["Dress:rename"] += len(seen)
