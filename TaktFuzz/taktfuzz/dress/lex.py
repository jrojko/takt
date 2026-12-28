"""Tokens and logical lines of a printed program, written from chapter 1 of the reference manual.

A token keeps the white space before it, so the text of untouched tokens stays. An interpolated string is cut into its static
segments (`is`, `im`, `ie`) with the tokens of its holes between them, so names and literals in a hole are ordinary tokens
(`hole` is set). A raw literal of more lines is one token, so a logical line never ends inside a text.
"""
import re
from dataclasses import dataclass

BUILTIN = ("bool", "byte", "sbyte", "short", "ushort", "int", "uint", "float", "double", "time", "string", "date", "tod", "dt",
           "word", "dword")
KEYWORDS = BUILTIN + ("using", "namespace", "type", "struct", "interface", "program", "enum", "global", "extern", "retain", "in",
                      "out", "ref", "void", "if", "else", "do", "while", "for", "foreach", "break", "continue", "return", "true", "switch", "case", "when", "until", "triggered", "then", "by", "within",
                      "false")

PLAIN = re.compile(r"""
    (?P<com>//[^\n]*|/\*.*?\*/)
  | (?P<num>0[xXbBoO]\w+ | \d[\d_]*(?:\.\d[\d_]*)?(?:[eE][+-]?\d[\d_]*(?!\w))?\w*(?:\.\d\w*)?)
  | (?P<cal>@[\d:T.\-]*\d)
  | (?P<id>[A-Za-z_]\w*)
  | (?P<op><<=|>>=|=>|\|\||&&|==|!=|<=|>=|<<|>>|\+\+|--|\+=|-=|\*=|/=|%=|\|=|&=|\^=|\.\.|[-+*/%!&|^~?:;,.(){}\[\]=<>])
""", re.X | re.S)
STRING = re.compile(r'(?:[A-Za-z]\w*)?(?:"""|"|\$\$"""|\$")')
SEGMENT = re.compile(r'(?:[^"\\{}\n]|\\.|\{\{|\}\})*')


@dataclass
class Tok:
    kind: str           # id, num, cal, op, com, str (a literal without holes), is, im, ie (segments of a template)
    text: str
    ws: str = ""
    hole: bool = False

    def is_(self, *texts):
        return self.kind in ("op", "id") and self.text in texts


class LexError(Exception):
    pass


def tokens(text):
    """Tokens of the text; the white space after the last token is a token `end`."""
    out = []
    at = scan(text, 0, out, None)
    if at != len(text):
        raise LexError(text[at:at + 60])
    return out


def scan(text, at, out, stop):
    """Tokens from `at`; in a hole (`stop`: "}" or "}}") up to its end or its format, whose position is returned."""
    depth = 0
    ws = ""
    while True:
        m = re.compile(r"\s*").match(text, at)
        ws, at = m.group(), m.end()
        if at >= len(text):
            out.append(Tok("end", "", ws))
            return at
        if stop and depth == 0 and (text.startswith(stop, at) or text[at] == ":"):
            return at
        s = STRING.match(text, at)
        if s:
            at = string(text, at, s, out, ws, stop is not None)
            continue
        m = PLAIN.match(text, at)
        if not m:
            raise LexError(text[at:at + 60])
        t = Tok(m.lastgroup, m.group(), ws, stop is not None)
        depth += (t.text in ("(", "[", "{")) - (t.text in (")", "]", "}")) if t.kind == "op" else 0
        out.append(t)
        at = m.end()


def string(text, at, s, out, ws, hole):
    head = s.group()
    if head.endswith('$"'):
        return template(text, at, s.end(), out, ws, hole, "{", "}", '"')
    if head.endswith('$$"""'):
        return template(text, at, s.end(), out, ws, hole, "{{", "}}", '"""')
    if head.endswith('"""'):
        end = text.index('"""', s.end()) + 3
    else:
        end = re.compile(r'(?:[^"\\\n]|\\.)*"').match(text, s.end()).end()
    out.append(Tok("str", text[at:end], ws, hole))
    return end


def template(text, start, at, out, ws, hole, op, cl, quote):
    first = True
    begin = start
    while True:
        if quote == '"':
            end = SEGMENT.match(text, at).end()
        else:
            close, opening = text.index(quote, at), text.find(op, at)
            end = close
            if 0 <= opening < close:
                end = opening
                while text[end + 2:end + 3] == "{":             # the last two of a longer run open the hole (X05)
                    end += 1
        if text.startswith(quote, end):
            end += len(quote)
            out.append(Tok("str" if first else "ie", text[begin:end], ws if first else "", hole))
            return end
        if not text.startswith(op, end):
            raise LexError(text[end:end + 60])
        out.append(Tok("is" if first else "im", text[begin:end + len(op)], ws if first else "", hole))
        first = False
        stop = scan(text, end + len(op), out, cl)
        begin = stop
        if text[stop] == ":":
            stop = text.index(cl, stop)
        at = stop + len(cl)


def render(toks):
    return "".join(t.ws + t.text for t in toks)


def lines(text):
    """Logical lines: lists of tokens; the line break belongs to no token."""
    out, line = [], []
    for t in tokens(text):
        breaks = t.ws.split("\n")
        if len(breaks) > 1 and not t.hole:
            out.append(line)
            out += [[] for _ in breaks[2:]]
            line, t.ws = [], breaks[-1]
        if t.kind != "end":
            line.append(t)
    return out + ([line] if line else [])


def text_of(ls):
    return "".join(render(line) + "\n" for line in ls)


def make(text, ws=""):
    """Tokens of a small piece of text; `ws` stands before the first one."""
    ts = tokens(text)[:-1]
    if ts:
        ts[0].ws = ws + ts[0].ws
    return ts
