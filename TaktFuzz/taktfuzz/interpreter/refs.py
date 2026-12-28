"""Interpreter of fragment 6: local references, foreach, aggregates and bulk calls. Calls through interface
references are dispatched in `calls.call` by the instance a reference holds."""
import math
from dataclasses import fields

from ..ast import refs as A
from ..ast import scalars as AS
from ..ast.types import DOUBLE, CompT, IfaceT, is_real, parse
from ..semantics import reals as SR
from ..semantics import scalars as S
from . import flow
from . import values as V
from .calls import dispatch, prepare
from .scalars import EVAL, EXEC, TD, Discard, Loc


def scoped(it, scope, body):
    it.frame.scopes.append(scope)
    try:
        for x in body:
            it.exec(x)
    finally:
        it.frame.scopes.pop()


def ref_local(it, s):
    it.step(s, "S-REF-01")
    target = s.target.place if isinstance(s.target, A.AddrOf) else s.target
    loc, _ = it.locate(target)                                      # bound once, here
    t = parse(s.type)
    if isinstance(t, IfaceT) and isinstance(loc.get(), V.Arr):      # an array as one component
        it.feat(s, "RefLocal:group")
        loc = Loc({s.name: V.Group(t, loc.get())}, s.name)
    it.feat(s, f"RefLocal:{'gen' if it.world and it.world.decl and s.type in it.world.interfaces else s.type}")
    it.under(s, scoped, it, {s.name: loc}, s.body)


def foreach(it, s):
    it.step(s, "S-FOREACH-01")
    loc, _ = it.locate(s.source)
    arr = loc.get()
    it.feat(s, f"Foreach:{'ref' if s.ref else 'value'}:{len(arr.items)}")
    taint, jumped = frozenset({s.nid}), False
    for k in range(len(arr.items)):
        if s.ref or isinstance(arr.type.elem, CompT):              # a reference or an instance: an alias
            scope = {s.name: Loc(arr.items, k)}
        else:
            own = {s.name: V.copy(arr.items[k])}                    # copied when the element is reached
            scope = {s.name: Loc(own, s.name)}
        try:
            flow.under(it, taint, scoped, it, scope, s.body)
        except flow.Jump as j:                                      # break ends the loop, continue the element
            taint, jumped = taint | j.taint, True
            it.feat(s, f"Foreach:{'break' if isinstance(j, flow.Breaking) else 'continue'}")
            if isinstance(j, flow.Breaking):
                break
    if jumped:
        flow.settle(it, s.body, taint)


def elements(it, name):
    return it.lookup(name).get()


def elem(it, n):
    arr, k = it.current[n.source]
    item = arr.items[k]
    if n.args is None:
        loc = it.member(n, item, n.member)
        v, taint = loc.get()
        it.feat(n, "Elem:property" if type(loc).__name__ == "PropLoc" else "Elem:member")
        return v, taint | {n.nid}
    v, taint = dispatch(it, n, item, n.member, it.prepared[n.nid])
    it.feat(n, "Elem:call")
    return v, taint | {n.nid}


def numeric(it, n, values, pt, t):
    """sum, min, max, avg of the projected values (all defined by the program)."""
    if n.op == "sum":
        it.step(n, "S-AGG-02")
        total = 0.0 if is_real(t) else 0
        for v in values:
            total = SR.binary("+", total, v, t) if is_real(t) else S.binary("+", total, v, t)
        return total
    if n.op == "avg":
        it.step(n, "S-AGG-02")
        total = 0.0
        for v in values:
            total = SR.binary("+", total, float(v), DOUBLE)
        return SR.binary("/", total, float(len(values)), DOUBLE)
    it.step(n, "S-AGG-03")
    total = values[0]
    for v in values[1:]:
        if is_real(pt) and math.isnan(v):
            total = v
        elif is_real(pt) and math.isnan(total):
            continue
        elif (v < total) if n.op == "min" else (v > total):
            total = v
    return total


def folded(op, values, t):
    """sum, min or max of the results of a group, all of the type t."""
    if not values:
        return 0.0 if is_real(t) else 0                             # only a sum may be empty (TK2105)
    total = values[0]
    for v in values[1:]:
        if op == "sum":
            total = SR.binary("+", total, v, t) if is_real(t) else S.binary("+", total, v, t)
        elif is_real(t) and math.isnan(total):
            break
        elif is_real(t) and math.isnan(v) or ((v < total) if op == "min" else (v > total)):
            total = v
    return total


def own_elems(node):
    """The elements a projection reads, without those of an aggregate inside the arguments of a call: that one prepares
    its own arguments when it runs."""
    if isinstance(node, (tuple, list)):
        return [x for part in node for x in own_elems(part)]
    if isinstance(node, A.Elem):
        return [node]
    if not isinstance(node, AS.Node):
        return []
    return [x for f in fields(node) for x in own_elems(getattr(node, f.name))]


def aggregate(it, n):
    it.step(n, "S-AGG-01")
    own = own_elems(n.proj)
    source = own[0].source
    arr = elements(it, source)                                      # the array, once
    sig = arr.type.elem
    prepared = {}
    for x in own:                                                   # the arguments, once, in the order of writing
        if x.args is not None:
            prepared[x.nid] = prepare(it, it.world.method(sig, x.member), x.args)
    saved = it.__dict__.get("current", {}), it.__dict__.get("prepared", {})
    it.current = dict(saved[0])
    it.prepared = {**saved[1], **prepared}
    kind = "empty" if not arr.items else "ref" if isinstance(sig, (IfaceT, CompT)) else "value"
    it.feat(n, f"Agg:{n.op}:{kind}")
    t, pt = it.type_of(n), it.type_of(n.proj)
    taint = {n.nid}
    try:
        if n.op in ("any", "all", "none", "count"):
            it.step(n, "S-AGG-05")
            hits = 0
            for k in range(len(arr.items)):
                it.current[source] = (arr, k)
                v, tv = it.eval(n.proj)
                if v is TD:
                    raise Discard("target-defined value decides an aggregate")
                taint |= tv
                if n.op == "count":
                    hits += 1 if v else 0
                elif bool(v) == (n.op != "all"):                    # any, none: a true ends; all: a false ends
                    return (int(n.op == "any"), taint)
            if not arr.items:
                it.step(n, "S-AGG-04")
            return (hits, taint) if n.op == "count" else (int(n.op != "any"), taint)
        if not arr.items:
            it.step(n, "S-AGG-04")
            if n.op == "sum":
                return (0.0 if is_real(t) else 0), taint
            v, tv = it.eval(n.empty)                                # only for an empty array
            return (it.coerce(n.empty, v, t) if v is not TD and is_real(t) else v), taint | tv
        values, defined = [], True
        for k in range(len(arr.items)):
            it.current[source] = (arr, k)
            v, tv = it.eval(n.proj)
            taint |= tv
            if v is TD:
                defined = False
            elif is_real(t) and not is_real(pt):
                v = float(v)
            values.append(v)
        if not defined:
            return TD, taint
        if not is_real(t):
            values = [S.conv(v, t) for v in values]
        return numeric(it, n, values, pt, t), taint
    finally:
        it.current, it.prepared = saved


def bulk(it, s):
    it.step(s, "S-BULK-01")
    loc, _ = it.locate(s.source)
    arr = loc.get()                                                 # the array, once
    prepared = prepare(it, it.world.method(arr.type.elem, s.method), s.args)
    it.feat(s, f"Bulk:{'gen' if it.world.decl else s.method}:{len(arr.items)}")
    for item in list(arr.items):
        dispatch(it, s, item, s.method, prepared)


EXEC.update({A.RefLocal: ref_local, A.Foreach: foreach, A.BulkCall: bulk})
EVAL.update({A.Elem: elem, A.Aggregate: aggregate})
