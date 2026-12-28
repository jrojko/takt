"""Interpreter of fragment 3: string literals, interpolation, methods and properties. Concatenation, comparison
and += of strings are in `scalars`."""
from ..ast import strings as A
from ..ast.types import is_int, is_str
from ..semantics import scalars as S
from ..semantics import strings as SS
from ..rules.strings import hole_kind
from .scalars import EVAL, TD


def lit(it, n):
    it.feat(n, "Lit:string")
    if any(c in n.value for c in '\n\r\t"\\'):
        it.feat(n, "Lit:string:escape")
    if n.prefix:
        it.feat(n, "Lit:string:" + n.prefix)
    return n.value, frozenset({n.nid})


def interp(it, n):
    out, taint, loss = [], frozenset({n.nid}), False
    for h in n.holes:                                               # once each, left to right (X04)
        v, th = it.eval(h.expr)
        taint |= th | {h.nid}
        t = it.type_of(h.expr)
        kind = hole_kind(t)
        it.feat(h, f"Hole:{kind}:{h.fmt[:1] or '-'}")
        if v is TD:
            return TD, taint
        if kind == "int":
            w = S.conv(v, t)                                        # the 32-bit value of the intermediate
            if w != S.wrap(v, t):
                it.feat(h, "Hole:int:wide")
            v = w
        if kind == "real":
            it.step(h, "S-FMT-01")
        elif h.fmt.startswith("D"):
            it.step(h, "S-FMT-02")
        loss = loss or SS.lost(v)
        r = SS.hole(v, kind, h.fmt)
        if r is None:
            it.feat(h, "Hole:real:target-defined")
            return TD, taint
        out.append(h.pre + r)
    it.step(n, "S-INTERP-01")
    it.feat(n, "Interp")
    value = "".join(out) + n.post
    if len(value) > SS.MAX:
        it.feat(n, "Interp:truncated")
    r = SS.carry(SS.text(value), loss or len(value) > SS.MAX)
    if SS.lost(r):
        it.step(n, "S-TRK-03")
        it.feat(n, "Interp:lost")
    return r, taint


def deep(it, n, operand):
    """Risk pattern deep-string-operand (H-N-005): a string element with a run-time index under waiting operands."""
    if type(operand).__name__ == "Index" and it.pending >= 4:
        it.feat(n, "Risk:deep-string-operand")


def method(it, n):
    deep(it, n, n.recv)
    s, taint = it.eval(n.recv)                                      # receiver, then the arguments (3.5)
    args = []
    for a in n.args:
        v, ta = it.eval(a)
        taint |= ta
        t = it.type_of(a)
        if v is not TD and is_int(t):
            v = S.conv(v, t)
        args.append(v)
    taint |= {n.nid}
    it.feat(n, f"StrMethod:{n.method}")
    if TD in [s] + args:
        return TD, taint
    ints = [v for a, v in zip(n.args, args) if is_int(it.type_of(a))]
    if ints and n.method not in ("IndexOf", "Contains", "StartsWith", "EndsWith"):
        limit = len(s)
        if any(v < 0 for v in ints):
            it.feat(n, f"StrMethod:{n.method}:negative")
        if any(v > limit for v in ints):
            it.feat(n, f"StrMethod:{n.method}:past-end")
    r = SS.method(n.method, s, args)
    it.step(n, "S-STR-06" if n.method in ("IndexOf", "Contains", "StartsWith", "EndsWith") else "S-STR-05")
    if isinstance(r, str):
        r = SS.carry(r, SS.method_loss(n.method, s, args))
        if SS.lost(r):
            it.step(n, "S-TRK-03")
            it.feat(n, f"StrMethod:{n.method}:lost")
    if isinstance(r, str) and n.method in ("Insert", "Replace") and r != s[:0] and len(r) == SS.MAX:
        it.feat(n, f"StrMethod:{n.method}:full")
    return r, taint


def prop(it, n):
    t = it.type_of(n.operand)
    if n.prop == "Capacity":
        it.feat(n, "StrProp:Capacity")
        return t.cap, frozenset({n.nid})                            # from the type, the operand is not evaluated
    deep(it, n, n.operand)
    v, taint = it.eval(n.operand)
    it.feat(n, f"StrProp:{n.prop}")
    if n.prop == "Truncated":
        it.step(n, "S-TRK-04")
        if v is TD:
            return TD, taint | {n.nid}
        it.feat(n, f"StrProp:Truncated:{int(SS.lost(v))}")
        return int(SS.lost(v)), taint | {n.nid}
    it.step(n, "S-STR-07")
    if v is TD:
        return TD, taint | {n.nid}
    return SS.prop(n.prop, v, t.cap if is_str(t) else SS.MAX), taint | {n.nid}


EVAL.update({A.StrLit: lit, A.Interp: interp, A.StrMethod: method, A.StrProp: prop})
