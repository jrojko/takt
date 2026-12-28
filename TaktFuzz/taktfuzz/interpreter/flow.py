"""Interpreter of control flow: loops, switch, break, continue, nobreak and the switch expression.

Taint: what a body stores depends on every test made so far and on the jumps that changed the run. When a loop or a
switch ends, the fields its bodies could write receive the same taint (the iteration or the section that did not run,
ch. 8.1).
"""
from ..ast import flow as A
from ..ast.scalars import written_fields
from ..ast.types import is_real
from ..semantics import flow as SF
from ..semantics import reals as SR
from . import values as V
from .scalars import EVAL, EXEC, TD, Discard, Loc

LIMIT = 24          # iterations inside one outermost loop; more is not predicted (and the watchdog stops a PLC cycle)


class Jump(Exception):
    def __init__(self, taint):
        super().__init__()
        self.taint = taint


class Breaking(Jump):
    pass


class Continuing(Jump):
    pass


def break_(it, s):
    it.step(s, "S-JUMP-01")
    it.feat(s, "Break")
    raise Breaking(it.pc[-1] | {s.nid})


def continue_(it, s):
    it.step(s, "S-JUMP-01")
    it.feat(s, "Continue")
    raise Continuing(it.pc[-1] | {s.nid})


def nobreak(it, s):
    it.step(s, "S-SWITCH-02")
    it.feat(s, "NoBreak")


def under(it, taint, run, *args):
    it.pc.append(it.pc[-1] | taint)
    try:
        return run(*args)
    finally:
        it.pc.pop()


def settle(it, stmts, taint):
    """The places named in stmts that they could write, also locals and members, get the taint."""
    taint = it.pc[-1] | taint
    for name in written_fields(stmts):
        loc = next((scope[name] for scope in reversed(it.frame.scopes) if name in scope), None)
        if loc is None and it.frame.this is not None and name in it.frame.this.slots:
            loc = it.frame.this.member(name)
        if loc is None and name in it.state:
            loc = Loc(it.state, name)
        if loc is not None:
            V.retaint_place(loc, taint)


def iteration(it, taint, run, *args):
    """One iteration of a loop: (the loop goes on, taint)."""
    it.iterations += 1
    if it.iterations > LIMIT:
        raise Discard("too many iterations")
    try:
        under(it, taint, run, *args)
    except Breaking as j:
        return False, taint | j.taint
    except Continuing as j:
        return True, taint | j.taint
    return True, taint


def looping(run):
    """The counter of iterations belongs to the outermost loop."""
    def wrapped(it, s):
        if it.looping == 0:
            it.iterations = 0
        frame = it.frame
        it.looping += 1
        frame.loops += 1
        try:
            run(it, s)
        finally:
            it.looping -= 1
            frame.loops -= 1
    return wrapped


def count(n):
    return "0" if n == 0 else "1" if n == 1 else "n"


@looping
def while_(it, s):
    taint, n, on = frozenset({s.nid}), 0, True
    while on:
        it.step(s, "S-WHILE-01")
        c, tc = under(it, taint, it.cond, s.cond)
        taint |= tc
        if not c:
            break
        n += 1
        on, taint = iteration(it, taint, it.block, s.body)
    it.feat(s, f"While:{count(n)}")
    settle(it, (s.body, s.cond), taint)


@looping
def do_while(it, s):
    taint, n, on = frozenset({s.nid}), 0, True
    while on:
        it.step(s, "S-DO-01")
        n += 1
        on, taint = iteration(it, taint, it.block, s.body)
        if on:
            c, tc = under(it, taint, it.cond, s.cond)
            taint |= tc
            on = bool(c)
    it.feat(s, f"DoWhile:{count(n)}")
    settle(it, (s.body, s.cond), taint)


def statements(it, stmts):
    for x in stmts:
        it.exec(x)


@looping
def for_(it, s):
    it.step(s, "S-FOR-01")
    taint, n, on = frozenset({s.nid}), 0, True
    it.frame.scopes.append({})
    try:
        under(it, taint, statements, it, s.init)
        while on:
            if s.cond is not None:
                c, tc = under(it, taint, it.cond, s.cond)
                taint |= tc
                if not c:
                    break
            n += 1
            on, taint = iteration(it, taint, it.block, s.body)
            if on:
                under(it, taint, statements, it, s.iter)
        it.feat(s, f"For:{count(n)}")
        if s.cond is None:
            it.feat(s, "For:no-condition")
        settle(it, (s.body, s.iter) + ((s.cond,) if s.cond is not None else ()), taint)
    finally:
        it.frame.scopes.pop()


# --- switch

def label_value(it, n, t):
    a = it.ann[n.nid]
    return SR.real_const(a.const, a.literal, t) if is_real(t) else a.const


def chosen(it, s, v, t):
    """Index of the section to enter, or None; the kind of the match."""
    default = None
    for k, sec in enumerate(s.sections):
        for x in sec.labels:
            if isinstance(x, A.Default):
                default = k
            elif SF.matches("==", v, label_value(it, x, t), t):
                return k, "case"
    return default, "none" if default is None else "default"


def switch(it, s):
    it.step(s, "S-SWITCH-01")
    t = it.type_of(s.selector)
    v, taint = it.cond(s.selector)
    taint = taint | {s.nid}
    at, how = chosen(it, s, v, t)
    it.feat(s, f"Switch:{how}")
    it.feat(s, f"Switch:{t}")
    try:
        while at is not None and at < len(s.sections):
            body = s.sections[at].body
            taint |= {s.sections[at].nid}
            under(it, taint, it.block, body)
            if not (body and isinstance(body[-1], A.NoBreak)):
                raise AssertionError("the end of a section was reached")
            taint |= {body[-1].nid}
            at += 1
    except Breaking as j:
        taint |= j.taint
    settle(it, tuple(x.body for x in s.sections), taint)


def switch_expr(it, n):
    t = it.type_of(n.selector)
    v, tc = it.cond(n.selector)
    it.step(n, "S-SWX-01")
    arm = next(a for a in n.arms if a.op == "_" or SF.matches(a.op, v, label_value(it, a.label, t), t))
    it.feat(arm, f"SwitchExpr:{'default' if arm.op == '_' else arm.op}")
    it.feat(n, f"SwitchExpr:{t}")
    if n.arms[-1].op != "_":
        it.feat(n, "SwitchExpr:exhaustive")
    tc = tc | {n.nid, arm.nid}
    r, tv = under(it, tc, it.eval, arm.value)               # only the chosen arm runs
    rt = it.type_of(n)
    if r is not TD and is_real(rt):
        r = it.coerce(arm.value, r, rt)
    it.skipped([a.value for a in n.arms if a is not arm], [arm.value], it.pc[-1] | tc)
    return r, tv | tc


EXEC.update({A.Break: break_, A.Continue: continue_, A.NoBreak: nobreak, A.While: while_, A.DoWhile: do_while,
             A.For: for_, A.Switch: switch})
EVAL[A.SwitchExpr] = switch_expr
