"""Interpreter of fragment 2: real literals, NaN and infinity constants, IsNaN/IsFinite/IsInfinity, abs, sqrt,
clamp. The real operators of fragment 1 nodes are in `scalars`."""
import math

from ..ast import reals as A
from ..ast.types import is_int
from ..semantics import bounds as SB
from ..semantics import reals as SR
from ..semantics import scalars as S
from .scalars import EVAL, TD


def lit(it, n):
    it.feat(n, f"Lit:{'special' if isinstance(n, A.Special) else 'real'}")
    return it.ann[n.nid].const, frozenset({n.nid})


def prop(it, n):
    v, taint = it.eval(n.operand)
    it.step(n, "S-RPROP-01")
    t = it.type_of(n.operand)
    it.feat(n, f"RealProp:{n.prop}:{t}")
    if v is TD:
        return TD, taint | {n.nid}
    v = it.coerce(n.operand, v, t)
    if not math.isfinite(v):
        it.feat(n, f"RealProp:{n.prop}:{t}:{'nan' if math.isnan(v) else 'inf'}")
    return int(SR.prop(n.prop, v)), taint | {n.nid}


def int_fn(it, n):
    """abs and clamp of integers"""
    from .bits import exact
    t = it.type_of(n)
    vals, taint = [], frozenset({n.nid})
    for a in n.args:
        v, ta = it.eval(a)
        vals.append(v if v is TD or n.fn == "abs" else S.conv(exact(it, a, v), t))
        taint |= ta
    it.feat(n, f"MathFn:{n.fn}:{it.type_of(n.args[0])}")
    if TD in vals:
        return TD, taint
    if n.fn == "abs":
        it.step(n, "S-ABS-01")
        return S.conv(abs(vals[0]), t), taint
    it.step(n, "S-CLAMP-02")
    if vals[1] > vals[2]:
        it.feat(n, f"MathFn:clamp:{t}:reversed")
    return SB.clamp(*vals), taint


def mathfn(it, n):
    t = it.type_of(n)
    if is_int(t):
        return int_fn(it, n)
    vals, taint = [], frozenset({n.nid})
    for a in n.args:                                                # each argument once, in order (7.2)
        v, ta = it.eval(a)
        vals.append(it.coerce(a, v, t))
        taint |= ta
    it.feat(n, f"MathFn:{n.fn}:{t}")
    if TD in vals:
        return TD, taint
    if any(math.isnan(v) or math.isinf(v) for v in vals):
        it.feat(n, f"MathFn:{n.fn}:{t}:special")
    if n.fn == "abs":
        it.step(n, "S-RMATH-01")
        return SR.rabs(vals[0], t), taint
    if n.fn == "sqrt":
        it.step(n, "S-RMATH-01")
        return SR.rsqrt(vals[0], t), taint
    it.step(n, "S-CLAMP-01")
    return SR.clamp(*vals), taint


EVAL.update({A.RealLit: lit, A.Special: lit, A.RealProp: prop, A.MathFn: mathfn})
