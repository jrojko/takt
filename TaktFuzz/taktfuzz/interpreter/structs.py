"""Interpreter of fragment 4: members of structs, elements of arrays, ?:, ++ and --, multiple assignment.
Struct copies on assignment are done by `scalars.Interpreter.store`."""
from . import values as V
from ..ast import structs as A
from ..ast.types import is_int, is_real
from ..semantics import reals as SR
from ..semantics import scalars as S
from .scalars import EVAL, EXEC, LOCATE, TD, Discard, Loc


def member(it, n):
    loc, at = it.locate(n.base)
    obj = loc.get()
    it.feat(n, "Member")
    return it.member(n, obj, n.name), at


def index(it, n):
    loc, at = it.locate(n.base)
    arr = loc.get()
    k, tk = it.eval(n.index)                                        # the address, before any value (7.8)
    if k is TD:
        raise Discard("target-defined value decides an index")
    k = S.conv(k, it.type_of(n.index))
    if arr.type.bounds is not None:
        k = arr.type.offset((k,))
        it.step(n, "S-ARR-02")
        it.feat(n, "Index:bounds")
    if k is None or not 0 <= k < len(arr.items):
        raise Discard("index outside the bounds stops the PLC")
    it.step(n, "S-ARR-01")
    it.feat(n, "Index")
    return Loc(arr.items, k), at | tk


def ternary(it, n):
    c, tc = it.cond(n.cond)
    it.step(n, "S-TERN-01")
    it.feat(n, f"Ternary:{'a' if c else 'b'}")
    branch = n.a if c else n.b
    it.pc.append(it.pc[-1] | tc)                                    # only the chosen branch runs (D-055)
    try:
        v, tv = it.eval(branch)
    finally:
        it.pc.pop()
    t = it.type_of(n)
    if v is not TD and is_real(t):
        v = it.coerce(branch, v, t)
    it.skipped([n.b if c else n.a], [branch], it.pc[-1] | tc | {n.nid})
    return v, tv | tc | {n.nid}


def step_value(it, n):
    """++ / --: (old, new) of the target, stored."""
    loc, at = it.locate(n.target)
    t = it.type_of(n.target)
    old, t_old = loc.get()
    d = 1 if n.op == "++" else -1
    it.step(n, "S-INC-01")
    if old is TD:
        new = TD
    elif is_int(t):
        new = S.wrap(old + d, t)
        if new != old + d:
            it.feat(n, f"IncDec:{n.op}:{t}:wrapped")
    else:
        new = SR.real(old + d, t)
    it.feat(n, f"IncDec:{n.op}:{'pre' if n.prefix else 'post'}:{t}")
    it.store(n, loc, t, new, t_old | at | {n.target.nid})
    if type(loc).__name__ == "PropLoc":                             # a statement: nobody reads the new value
        it.step(n, "S-PROP-03")
        it.feat(n, "Prop:incdec")
        return old, None, t_old | at
    return old, loc.get()[0], t_old | at


def incdec(it, n):
    old, new, taint = step_value(it, n)
    return (new if n.prefix else old), taint | {n.nid}


def incdec_stmt(it, s):
    step_value(it, s)


def temporary(slot):
    """A struct or array value copied at once (7.9), so a later value of the same statement cannot change it."""
    v, taint = slot
    return (V.copy(v), taint) if isinstance(v, (V.Obj, V.Arr)) else slot


def tuple_assign(it, s):
    it.step(s, "S-TUPLE-01")
    places = [it.locate(t) for t in s.targets]                      # addresses left to right
    values = [temporary(it.eval(v)) for v in s.values]              # then the values left to right into temporaries
    for t, (loc, at), (v, tv), node in zip(s.targets, places, values, s.values):
        tt = it.type_of(t)
        if v is not TD and is_real(tt):
            v = it.coerce(node, v, tt)
        it.store(s, loc, tt, v, tv | at)                            # then the stores in the order of the targets
    it.feat(s, f"TupleAssign:{len(s.targets)}")


LOCATE.update({A.Member: member, A.Index: index})
EVAL.update({A.Ternary: ternary, A.IncDec: incdec})
EXEC.update({A.IncDec: incdec_stmt, A.TupleAssign: tuple_assign})
