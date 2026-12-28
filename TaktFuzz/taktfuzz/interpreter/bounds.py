"""Interpreter of chained comparison, `in`, arrays with bounds, properties of arrays and types, saturated arithmetic."""
from ..ast import bounds as A
from ..ast.types import is_str
from ..rules.scalars import Ann
from ..semantics import bounds as SB
from ..semantics import scalars as S
from .bits import exact
from .scalars import EVAL, LOCATE, TD, Discard, Loc


def known(v):
    if v is TD:
        raise Discard("target-defined value decides a comparison")
    return v


def kind(t):
    return "string" if is_str(t) else str(t)


def chain(it, n):
    it.step(n, "S-CHAIN-01")
    x, taint = it.eval(n.operands[0])
    taint = taint | {n.nid}
    known(x)
    for k, op in enumerate(n.ops):
        left, right = n.operands[k], n.operands[k + 1]
        y, ty = it.eval(right) if k == 0 else guarded(it, taint, right)
        taint |= ty
        r, t = it.compared(op, left, x, right, known(y))
        it.feat(n, f"Chain:{op}:{kind(t)}")
        if not r:
            it.feat(n, "Chain:false:" + ("last" if k + 1 == len(n.ops) else "early"))
            it.skipped(n.operands[k + 2:], (), it.pc[-1] | taint)
            return 0, taint
        x = y
    it.feat(n, "Chain:true")
    return 1, taint


def guarded(it, taint, n):
    """An operand that runs only because of the ones before it."""
    it.pc.append(it.pc[-1] | taint)
    try:
        return it.eval(n)
    finally:
        it.pc.pop()


def in_range(it, n):
    it.step(n, "S-IN-01")
    (x, tx), (lo, tl), (hi, th) = it.eval(n.value), it.eval(n.lo), it.eval(n.hi)
    taint = tx | tl | th | {n.nid}
    if TD in (x, lo, hi):
        return TD, taint
    a, t = it.compared("<=", n.lo, lo, n.value, x)
    b, _ = it.compared("<=", n.value, x, n.hi, hi)
    it.feat(n, f"InRange:{kind(t)}:{'in' if a and b else 'out'}")
    if S.compare(">", lo, hi, t):
        it.feat(n, "InRange:reversed")
    return int(a and b), taint


def in_list(it, n):
    it.step(n, "S-IN-02")
    x, taint = it.eval(n.value)
    taint = taint | {n.nid}
    known(x)
    for k, item in enumerate(n.items):
        y, ty = guarded(it, taint, item)
        taint |= ty
        r, t = it.compared("==", n.value, x, item, known(y))
        if r:
            it.feat(n, f"InList:{kind(t)}:match")
            it.skipped(n.items[k + 1:], (), it.pc[-1] | taint)
            return 1, taint
    it.feat(n, "InList:none" if n.items else "InList:empty")
    return 0, taint


def in_array(it, n):
    it.step(n, "S-IN-03")
    x, taint = it.eval(n.value)
    loc, at = it.locate(n.array)
    taint = taint | at | {n.nid}
    known(x)
    arr = loc.get()
    et = arr.type.elem
    for y, ty in arr.items:
        taint |= ty
        if it.compare_as("==", n.value, x, Ann(et), known(y))[0]:
            it.feat(n, f"InArray:{kind(et)}:match")
            return 1, taint
    it.feat(n, f"InArray:{kind(et)}:none")
    return 0, taint


def index_n(it, n):
    loc, at = it.locate(n.base)
    arr = loc.get()
    ks = []
    for i in n.indices:
        k, tk = it.eval(i)
        if k is TD:
            raise Discard("target-defined value decides an index")
        ks.append(S.conv(k, it.type_of(i)))
        at = at | tk
    p = arr.type.offset(ks)
    if p is None:
        raise Discard("index outside the bounds stops the PLC")
    it.step(n, "S-ARR-02")
    it.feat(n, f"IndexN:{len(ks)}")
    return Loc(arr.items, p), at


def arr_prop(it, n):
    it.step(n, "S-ARR-03")
    it.feat(n, f"ArrProp:{n.prop}")
    return it.ann[n.nid].const, frozenset({n.nid})


def saturate(it, n):
    t = it.type_of(n)
    x, tx = it.eval(n.x)
    y, ty = it.eval(n.y)
    taint = tx | ty | {n.nid}
    if TD in (x, y):
        return TD, taint
    x, y = exact(it, n.x, x), exact(it, n.y, y)
    r = SB.saturate(n.fn, S.conv(x, t), S.conv(y, t), t)
    it.step(n, "S-SAT-01")
    it.feat(n, f"Saturate:{n.fn}:{t}")
    if r in (t.lo, t.hi):
        it.feat(n, f"Saturate:{n.fn}:{t}:limit")
    return r, taint


def type_const(it, n):
    it.step(n, "S-TYPE-01")
    it.feat(n, f"TypeConst:{n.which}:{n.type}")
    return it.ann[n.nid].const, frozenset({n.nid})


LOCATE[A.IndexN] = index_n
EVAL.update({A.Chain: chain, A.InRange: in_range, A.InList: in_list, A.InArray: in_array, A.ArrProp: arr_prop,
             A.Saturate: saturate, A.TypeConst: type_const})
