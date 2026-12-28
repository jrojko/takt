"""Printer of fragment 3."""
from ..ast import strings as A
from .scalars import EXPR, escaped, source, string_literal


INDENT = " " * 8                # deeper than a member of the program, so that l1.case_lines keeps the case


def lit(p, n):
    return string_literal(n.value, n.prefix)


def literal_text(text):
    """The static text of $"...": the escapes of a literal, and a brace is written twice (X04)."""
    return escaped(source(text)).replace("{", "{{").replace("}", "}}")


def interp(p, n):
    parts = []
    for h in n.holes:
        parts.append(literal_text(h.pre) + "{" + p.expr(h.expr) + (f":{h.fmt}" if h.fmt else "") + "}")
    return '$"' + "".join(parts) + literal_text(n.post) + '"'


def template(p, n):
    """`$$` stands before a template with holes. The lines of a block are indented by 8 blanks, which its last line drops."""
    text = source("".join(h.pre + "\x00" for h in n.holes) + n.post)
    for h in n.holes:
        text = text.replace("\x00", "{{" + p.expr(h.expr) + (f":{h.fmt}" if h.fmt else "") + "}}", 1)
    if n.block:
        text = "".join("\n" + (INDENT + line if line else "") for line in text.split("\n")) + "\n" + INDENT
    return (n.mode + " " if n.mode else "") + ("$$" if n.holes else "") + f'"""{text}"""'


def method(p, n):
    return f"{p.expr(n.recv)}.{n.method}({', '.join(p.expr(a) for a in n.args)})"


def prop(p, n):
    return f"{p.expr(n.operand)}.{n.prop}"


EXPR.update({A.StrLit: lit, A.Interp: interp, A.StrMethod: method, A.StrProp: prop, A.Template: template})
