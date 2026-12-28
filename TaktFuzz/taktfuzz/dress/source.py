"""The structure of a printed program (batch.py prints one statement per line and every brace of a block on a line of its
own): top level declarations, bodies and statements, found on logical lines (dress/lex.py)."""
import re
from dataclasses import dataclass, field

from . import lex

CONTINUES = ("else", "nobreak")


def blank(line):
    return not line


def depth(line):
    return len(line[0].ws) // 4 if line else -1


def text(line):
    return lex.render(line).strip()


@dataclass
class Decl:
    """A top level declaration with its attribute lines: lines[start:end]."""
    start: int
    end: int
    kind: str                   # enum, struct, type, interface, program, global, function
    name: str
    head: int                   # the line with the name
    open: int = None            # the line of the opening brace of the body


def close(ls, i):
    """The line of the brace that closes the one on line i."""
    d = depth(ls[i])
    for k in range(i + 1, len(ls)):
        if ls[k] and depth(ls[k]) == d and ls[k][0].text == "}":
            return k
    raise ValueError("no closing brace")


def declarations(ls):
    out = []
    i = 0
    while i < len(ls):
        if blank(ls[i]):
            i += 1
            continue
        start = i
        while text(ls[i]).startswith("["):
            i += 1
        head = [t.text for t in ls[i]]
        if head[0] in ("enum", "struct", "type", "interface", "program"):
            kind, name = head[0], head[1]
        elif head[0] in ("const", "alias", "static", "using", "namespace"):
            kind, name = head[0], ""
        elif head[0] == "global":
            kind, name = "global", next(a for a, b in zip(head[1:], head[2:] + [";"]) if b in ("=", ";"))
        else:
            kind, name = "function", head[head.index("(") - 1]
        at, opened = i, None
        if i + 1 < len(ls) and ls[i + 1] and ls[i + 1][0].text == "{" and not head[-1] == ";":
            opened = i + 1
            i = close(ls, opened)
        elif kind in ("type", "struct", "program", "interface", "enum", "function"):
            kind = "line"                                       # a helper that a kind of dressing wrote on one line
        out.append(Decl(start, i + 1, kind, name, at, opened))
        i += 1
    return out


def member_blocks(ls, decl):
    """Lines of the braces that open a body with statements in a declaration."""
    if decl.kind == "function":
        yield decl.open
    if decl.kind not in ("type", "program"):
        return
    k = decl.open + 1
    end = decl.end - 1
    while k < end:
        if ls[k] and ls[k][0].text == "{":
            head = text(ls[k - 1])
            if "(" in head or re.match(r"(on|get|set|init)\b", head):
                yield k
            elif depth(ls[k]) == 1:                             # a property: its accessors have the bodies
                k += 1
                continue
            k = close(ls, k)
        k += 1


@dataclass
class Stmt:
    start: int
    end: int
    blocks: list = field(default_factory=list)                  # opening braces of the blocks with statements


def statements(ls, opened):
    """The statements of the block whose brace stands on line `opened`."""
    d = depth(ls[opened]) + 1
    end = close(ls, opened)
    out = []
    i = opened + 1
    while i < end:
        s = Stmt(i, i)
        while True:
            first = ls[i][0].text if ls[i] else ""
            switch = first == "switch"
            if first != "{" and not (ls[i] and ls[i][-1].text == ";"):
                i += 1                                          # the head; its body is a block or one deeper statement
                while i < end and (blank(ls[i]) or depth(ls[i]) > d):
                    i += 1
                if i < end and ls[i][0].text == "{":
                    if not switch:
                        s.blocks.append(i)
                    i = close(ls, i) + 1
            elif first == "{":
                s.blocks.append(i)
                i = close(ls, i) + 1
            else:
                i += 1
            if i < end and ls[i] and (ls[i][0].text in CONTINUES or first == "do" and ls[i][0].text == "while"):
                continue
            break
        s.end = i
        out.append(s)
    return out


def all_statements(ls):
    """(declaration, statement) of every block of the program, outer before inner."""
    out = []
    for d in declarations(ls):
        stack = list(member_blocks(ls, d))
        while stack:
            b = stack.pop(0)
            for s in statements(ls, b):
                out.append((d, s))
                stack += s.blocks
    return out
