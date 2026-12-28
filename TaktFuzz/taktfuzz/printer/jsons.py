"""Printer of fragment 15 (JSON)."""
from ..ast import jsons as A
from .scalars import EXPR, STMT, escaped


def key(text):
    return f'"{escaped(text)}"'


def mapping(p, entries):
    return "{ " + ", ".join(entry(p, e) for e in entries) + ("," if len(entries) % 3 == 2 else "") + " }"


def entry(p, e):
    head = key(e.key) + ("?" if e.optional else "") + ": "
    if e.target is None:
        return head + mapping(p, e.entries)
    return head + f"out {p.expr(e.target)}" + (f" = {p.expr(e.default)}" if e.default is not None else "") + \
        (f", count: out {p.expr(e.count)}" if e.count is not None else "")


def read(p, n):
    args = [p.expr(n.message)]
    if n.op == "parse":
        args.append(mapping(p, n.entries))
    else:
        args += ([key(n.path)] if n.op == "tryGet" else []) + [f"out {p.expr(n.target)}"]
    return f"json.{n.op}({', '.join(args)}{', encoding: ' + key('utf-8') if n.utf8 else ''})"


EXPR.update({A.JsonRead: read,
             A.Serialize: lambda p, n: f"json.serialize({p.expr(n.value)})",
             A.JsonState: lambda p, n: f"json.{n.prop}",
             A.ErrorLit: lambda p, n: f"JsonError.{n.member}"})
STMT[A.JsonStmt] = lambda p, s, indent: [f"{indent}{p.expr(s.call)};"]
