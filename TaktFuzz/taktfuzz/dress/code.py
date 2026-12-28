"""Equality of the generated code of two programs up to what a dressing may change: names of the helpers it added, the order
of declarations, the numbers of string constants and labels, and comments.

A `.mos` is cut into sections (`#struct`, `#reg`, `#data`, `#pou`…). Sections of helpers (names `z…`, which the generator
never uses) are left out, references to string and real constants are replaced by their bytes, and the rest is compared as a multiset.
"""
import re
from collections import Counter

HELPER = re.compile(r"[A-Z]_z[castp]\d|[A-Z]_[A-Z]_z[castp]\d")
NUMBERED = re.compile(r"\b(?:S_str\w+|R_l?real\d+|R_(?:input|output)\d+)\b")
ACCESSOR = re.compile(r"\b([A-Z])_((?:input|output)\d+)(?=_[a-z]|\b)")
NAMESPACE = re.compile(r"(?<=_)zn\d+_(?:zn\d+_)?|\bzn\d+_(?:zn\d+_)?")
COLLISION = re.compile(r"_c\d+\b|(?<=[a-z0-9])_c\d+(?=_)")           # names that differ in the case of a letter only
PAIR = re.compile(r"LD [^\n]+\nWR B_[^\n]+~[^\n]+\n")
DEFAULTS = re.compile("(?:" + PAIR.pattern + "){2,}")          # defaults of parameters, in the order of the functions
LABEL = re.compile(r"\bL_?\d+\b|\bl\d+\b")


def comment_free(line):
    out, quoted = [], False
    for c in line:
        quoted ^= c == '"'
        if c == ";" and not quoted:
            break
        out.append(c)
    return " ".join("".join(out).split())


def sections(text):
    out, cur, pou = [], None, False
    for raw in text.splitlines():
        ln = comment_free(raw)
        if not ln:
            continue
        if ln.startswith("#") and not pou:
            cur = [ln]
            out.append(cur)
            pou = ln.startswith("#pou")
        elif cur is None:
            cur = [ln]
            out.append(cur)
        else:
            cur.append(ln)
            pou = pou and not ln.startswith("#endpou")
    return out


def canonical(text, names=None, lines=False):
    """Counter of the sections of a `.mos` in the canonical form. `names`: {old: new} of the renamed identifiers; `lines`:
    the lines of a section in any order, for a program whose declarations have another order."""
    if names:
        back = {new: old for old, new in names.items()}
        text = re.sub("(?:" + "|".join(sorted(map(re.escape, back), key=len, reverse=True)) + r")(?![A-Za-z0-9])",
                      lambda m: back[m[0]], text)
    text = COLLISION.sub("", NAMESPACE.sub("", text))
    parts = sections(text)
    data = {}                                           # numbered by the order of use: strings and pairs of a port
    for p in parts:
        m = re.match(r"#data byte (S_str\w+|R_l?real\d+) = (.*)", p[0])
        n = re.match(r"#struct (R_(?:input|output)\d+)$", p[0])
        if m:
            data[m[1]] = "<" + m[2] + " ".join(p[1:]) + ">"
        elif n:
            data[n[1]] = "<" + " ".join(p[1:]) + ">"
    out = Counter()
    for p in parts:
        name = " ".join(p[0].split()[:4])
        if HELPER.search(name) or re.match(r"#data byte (?:S_str|R_l?real\d)", p[0]):
            continue
        body = "\n".join(x for x in p if not re.match(r"#(module|program)", x))
        body = DEFAULTS.sub(lambda m: "".join(sorted(PAIR.findall(m[0]))), body)
        body = NUMBERED.sub(lambda m: data.get(m[0], m[0]), body)
        body = ACCESSOR.sub(lambda m: f"{m[1]}_{data.get('R_' + m[2], m[2])}", body)
        labels = {}
        body = LABEL.sub(lambda m: "L" if lines else labels.setdefault(m[0], f"L{len(labels)}"), body)
        out["\n".join(sorted(body.split("\n"))) if lines else body] += 1
    return out


def differences(a, b, names=None, lines=False):
    """[(section of a or "", section of b or "")] that have no equal partner; paired by their first lines."""
    x, y = canonical(a, None, lines), canonical(b, names, lines)
    left, right = list((x - y).elements()), list((y - x).elements())
    out = []
    for s in left:
        head = s.split("\n", 1)[0]
        t = next((t for t in right if t.split("\n", 1)[0] == head), None)
        if t is not None:
            right.remove(t)
        out.append((s, t or ""))
    return out + [("", t) for t in right]
