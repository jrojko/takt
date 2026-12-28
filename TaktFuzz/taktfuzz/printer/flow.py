"""Printer of control flow."""
from ..ast import calls as C
from ..ast import flow as A
from .scalars import EXPR, STMT


def braces(p, stmts, indent):
    return [f"{indent}{{"] + p.block(stmts, indent + "    ") + [f"{indent}}}"]


def while_(p, s, indent):
    return [f"{indent}while ({p.expr(s.cond)})"] + braces(p, s.body, indent)


def do_while(p, s, indent):
    return [f"{indent}do"] + braces(p, s.body, indent) + [f"{indent}while ({p.expr(s.cond)});"]


def inline(p, stmts):
    """Expression statements separated by commas, or the declarators of one type."""
    if stmts and isinstance(stmts[0], C.Local):
        return ("var " if all(x.var for x in stmts) else f"{stmts[0].type} ") + ", ".join(f"{x.name} = {p.expr(x.value)}" for x in stmts)
    return ", ".join(p.stmt(x, "")[0][:-1] for x in stmts)


def for_(p, s, indent):
    cond = "" if s.cond is None else p.expr(s.cond)
    return [f"{indent}for ({inline(p, s.init)}; {cond}; {inline(p, s.iter)})"] + braces(p, s.body, indent)


def switch(p, s, indent):
    lines = [f"{indent}switch ({p.expr(s.selector)})", f"{indent}{{"]
    for sec in s.sections:
        for x in sec.labels:
            lines.append(f"{indent}    " + ("default:" if isinstance(x, A.Default) else f"case {p.expr(x)}:"))
        lines += p.block(sec.body, indent + "        ")
    return lines + [f"{indent}}}"]


def arm(p, a):
    head = "_" if a.op == "_" else p.expr(a.label) if a.op == "==" else f"{a.op} {p.expr(a.label)}"
    return f"{head} => {p.expr(a.value)}"


def switch_expr(p, n):
    return f"(({p.expr(n.selector)}) switch {{ {', '.join(arm(p, a) for a in n.arms)} }})"


def word(text):
    return lambda p, s, indent: [f"{indent}{text};"]


STMT.update({A.While: while_, A.DoWhile: do_while, A.For: for_, A.Switch: switch, A.Break: word("break"),
             A.Continue: word("continue"), A.NoBreak: word("nobreak")})
EXPR[A.SwitchExpr] = switch_expr
