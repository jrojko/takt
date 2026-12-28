"""Typing and context rules of control flow (switch, while, do, for, break, continue, nobreak, switch expression),
written from the specification."""
from ..ast import calls as C
from ..ast import cells as K
from ..ast import flow as A
from ..ast import refs as R
from ..ast import scalars as S
from ..ast import structs as T
from ..ast.types import BOOL, UINT, StrT, is_bits, is_enum, is_int, is_num, is_real, is_str, is_temporal
from .scalars import EXPR, STMT, WIDEN, Ann, Reject, implicit, not_implicit

REF = "docs-web/src/content/docs/reference"

RULES = {
    "R-LOOP-01": (f"{REF}/prikazy-rizeni.md", "the condition of while, do and for is bool (TK2013); the condition of do does not see "
                              "the locals of the body"),
    "R-LOOP-02": (f"{REF}/prikazy-rizeni.md", "for: the initializer declares locals of one type, visible in the condition, the "
                              "iterators and the body, or is a list of expression statements; every part is optional"),
    "R-JUMP-01": (f"{REF}/prikazy-rizeni.md", "break stands inside a loop or a switch, continue inside a loop (TK4003)"),
    "R-SWITCH-01": (f"{REF}/prikazy-rizeni.md", "the selector of switch is a scalar (TK4021)"),
    "R-SWITCH-02": (f"{REF}/prikazy-rizeni.md", "a label is a constant (TK4022) that converts implicitly to the type of the selector"),
    "R-SWITCH-03": (f"{REF}/prikazy-rizeni.md", "labels equal after the conversion are TK4023, a second default is TK4024"),
    "R-SWITCH-04": (f"{REF}/prikazy-rizeni.md", "a reachable end of a section is TK4025: every path leaves by break, nobreak, return "
                                "or continue"),
    "R-SWITCH-05": (f"{REF}/prikazy-rizeni.md", "nobreak is the last statement at the top level of a section that another one "
                                "follows (TK4026)"),
    "R-SWX-01": (f"{REF}/vyrazy-operatori.md", "x switch { ... }: selector and labels as in the statement; `_` stands last and only "
                               "a proved full coverage of bool or of the 32-bit intermediates of an integer may leave "
                               "it out (TK2065)"),
    "R-SWX-02": (f"{REF}/vyrazy-operatori.md", "the result has the uniquely narrowest type of an arm to which all arms convert "
                               "implicitly, strings the largest capacity (else TK2066)"),
    "R-SWX-03": (f"{REF}/vyrazy-operatori.md", "a constant selector of a switch expression is not modelled (only the chosen arm is "
                               "compiled)"),
}


def condition(c, n):
    a = c.expr(n)
    if a.type != BOOL:
        raise Reject("TK2013", "R-LOOP-01")
    return a


def body(c, stmts, kind):
    c.jumps.append(kind)
    try:
        c.block(stmts)
    finally:
        c.jumps.pop()


def while_(c, s):
    condition(c, s.cond)
    body(c, s.body, "loop")


def do_while(c, s):
    body(c, s.body, "loop")
    condition(c, s.cond)


EXPRESSION_STATEMENTS = (S.Assign, S.Compound, T.IncDec, C.CallStmt)


def for_(c, s):
    decls = [x for x in s.init if isinstance(x, C.Local)]
    if decls and (len(decls) != len(s.init) or len({x.type for x in decls}) != 1):
        raise Reject("MODEL", "R-LOOP-02")
    if any(not isinstance(x, EXPRESSION_STATEMENTS) for x in s.iter + (() if decls else s.init)):
        raise Reject("MODEL", "R-LOOP-02")
    c.scopes.append({})
    try:
        for x in s.init:
            c.stmt(x)
        if s.cond is not None:
            condition(c, s.cond)
        body(c, s.body, "loop")
        for x in s.iter:
            c.stmt(x)
    finally:
        c.scopes.pop()


def break_(c, s):
    if not c.jumps:
        raise Reject("TK4003", "R-JUMP-01")


def continue_(c, s):
    if "loop" not in c.jumps:
        raise Reject("TK4003", "R-JUMP-01")


def nobreak(c, s):
    raise Reject("TK4026", "R-SWITCH-05")               # the allowed place is handled by `switch`


# --- labels

def is_scalar(t):
    return t == BOOL or is_num(t) or is_bits(t) or is_enum(t) or is_temporal(t)


def label(c, n, t):
    """The value of a label in the type t of the selector."""
    a = c.expr(n)
    if a.const is None:
        raise Reject("TK4022", "R-SWITCH-02")
    if not implicit(a.type, a.const, t):
        raise not_implicit(a.type, a.const, t, "R-SWITCH-02")
    v = c.const_in(a, t)
    if is_real(t) and (v != v or v == 0):
        if v != v or str(v).startswith("-"):
            raise Reject("MODEL", "R-SWITCH-03")        # NaN and -0.0: which labels are equal is not specified
    return v


def switch(c, s):
    t = c.expr(s.selector).type
    if not is_scalar(t):
        raise Reject("TK4021", "R-SWITCH-01")
    if is_temporal(t):
        raise Reject("MODEL", "R-SWITCH-01")
    seen, defaults = set(), 0
    for sec in s.sections:
        if not sec.labels:
            raise Reject("MODEL", "R-SWITCH-02")
        for x in sec.labels:
            if isinstance(x, A.Default):
                defaults += 1
                if defaults > 1:
                    raise Reject("TK4024", "R-SWITCH-03")
                continue
            v = label(c, x, t)
            if v in seen:
                raise Reject("TK4023", "R-SWITCH-03")
            seen.add(v)
    for k, sec in enumerate(s.sections):
        stmts = sec.body
        if stmts and isinstance(stmts[-1], A.NoBreak) and k + 1 < len(s.sections):
            stmts = stmts[:-1]                          # its only allowed place
        body(c, stmts, "switch")
        if "end" in flow(c, sec.body):
            raise Reject("TK4025", "R-SWITCH-04")


# --- how a block of statements may end: a set of "end" (its end is reachable), "break", "continue", "leave"

def flow(c, stmts):
    out = set()
    for s in stmts:
        r = ends(c, s)
        out |= r - {"end"}
        if "end" not in r:
            return out
    return out | {"end"}


def loop(c, stmts, cond, first):
    """A loop around `stmts`; `cond`: the constant value of its condition or None. `first`: the body runs before the
    first test."""
    b = flow(c, stmts)
    tested = not first or b & {"end", "continue"}
    out = b & {"leave"}
    if "break" in b or (tested and cond != 1):
        out.add("end")
    return out


def ends(c, s):
    if isinstance(s, A.Break):
        return {"break"}
    if isinstance(s, A.Continue):
        return {"continue"}
    if isinstance(s, (C.Return, A.NoBreak)):
        return {"leave"}
    if isinstance(s, S.If):
        a, b = flow(c, s.then), flow(c, s.els)
        if a != b and c.ann[s.cond.nid].const is not None:
            raise Reject("MODEL", "R-SWITCH-04")        # whether a constant condition counts is not specified
        return a | b
    if isinstance(s, A.While):
        return loop(c, s.body, c.ann[s.cond.nid].const, False)
    if isinstance(s, A.DoWhile):
        return loop(c, s.body, c.ann[s.cond.nid].const, True)
    if isinstance(s, A.For):
        return loop(c, s.body, 1 if s.cond is None else c.ann[s.cond.nid].const, False)
    if isinstance(s, R.Foreach):
        return loop(c, s.body, None, False)
    if isinstance(s, (K.Block, R.RefLocal)):
        return flow(c, s.body)
    if isinstance(s, A.Switch):
        out = set().union(*(flow(c, x.body) for x in s.sections)) if s.sections else set()
        if "break" in out or not any(isinstance(x, A.Default) for sec in s.sections for x in sec.labels):
            out.add("end")
        return out - {"break"}
    return {"end"}


# --- the switch expression

def covered(t, tests):
    """The labels cover every value of the type t of the selector: both bools, or the whole range of the 32-bit
    intermediates of an integer."""
    if t == BOOL:
        return {v for op, v in tests if op == "=="} == {0, 1}
    if not is_int(t):
        return False
    lo, hi = (0, 2**32 - 1) if t == UINT else (-2**31, 2**31 - 1)
    spans = sorted({"==": (v, v), "<": (lo, v - 1), "<=": (lo, v), ">": (v + 1, hi), ">=": (v, hi)}[op]
                   for op, v in tests)
    at = lo
    for a, b in spans:
        if a > at:
            return False
        at = max(at, b + 1)
    return at > hi


def result_type(arms):
    types = [a.type for a in arms]
    if all(is_str(t) for t in types):
        return StrT(max(t.cap for t in types))
    if not all(t is not None and is_scalar(t) for t in types):
        raise Reject("TK2066", "R-SWX-02")
    fit = []
    for t in types:
        if t not in fit and all(implicit(a.type, a.const, t) for a in arms):
            fit.append(t)
    best = [t for t in fit if all(u == t or u.name in WIDEN.get(t.name, ()) for u in fit)]
    if len(best) != 1:
        raise Reject("TK2066", "R-SWX-02")
    return best[0]


def switch_expr(c, n):
    sel = c.expr(n.selector)
    t = sel.type
    if not is_scalar(t):
        raise Reject("TK4021", "R-SWITCH-01")
    if is_temporal(t):
        raise Reject("MODEL", "R-SWITCH-01")
    tests, seen = [], set()
    for k, arm in enumerate(n.arms):
        if arm.op == "_":
            if k + 1 < len(n.arms):
                raise Reject("TK2065", "R-SWX-01")
            continue
        v = label(c, arm.label, t)
        if arm.op == "==":
            if v in seen:
                raise Reject("TK4023", "R-SWITCH-03")
            seen.add(v)
        elif t == BOOL or is_bits(t):
            raise Reject("MODEL", "R-SWX-01")           # an ordering of bool: the code is not specified
        tests.append((arm.op, v))
    if n.arms and n.arms[-1].op != "_" and (is_enum(t) or is_bits(t)):
        raise Reject("MODEL", "R-SWX-01")               # which values of an enum must be covered is not specified
    if not n.arms or (n.arms[-1].op != "_" and not covered(t, tests)):
        raise Reject("TK2065", "R-SWX-01")
    r = result_type([c.expr(arm.value) for arm in n.arms])
    if sel.const is not None:
        raise Reject("MODEL", "R-SWX-03")
    return Ann(r)


STMT.update({A.While: while_, A.DoWhile: do_while, A.For: for_, A.Break: break_, A.Continue: continue_,
             A.NoBreak: nobreak, A.Switch: switch})
EXPR[A.SwitchExpr] = switch_expr
