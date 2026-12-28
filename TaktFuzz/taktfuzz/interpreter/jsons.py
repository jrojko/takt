"""Interpreter of fragment 15: raw literals and templates, JSON reads, their state and serialize.

The result of a read depends on the whole message; the targets of a failed read depend on it too, because another
message would have changed them.
"""
from ..ast import jsons as J
from ..ast import strings as T
from ..ast import structs as S
from ..ast import world as W
from ..ast.scalars import Field
from ..ast.types import ArrT, StructT, is_real
from ..rules.strings import hole_kind
from ..semantics import jsons as SJ
from ..semantics import scalars as SC
from ..semantics import strings as SS
from . import values as V
from .scalars import EMPTY, EVAL, EXEC, TD, Discard, Loc

GAP = "GAP-JSON"


def json_text(value, loss):
    """S-TPL-04: a JSON text; over 255 bytes it is replaced by the empty one."""
    if len(value) > SS.MAX:
        value, loss = "", True
    return SS.JsonLost(value) if loss else SS.JsonText(value)


def template(it, n):
    values, taint, loss = [], frozenset({n.nid}), False
    as_json = n.mode == "json"
    label = n.mode or "raw"
    for h in n.holes:                                               # once each, left to right (X04)
        v, th = it.eval(h.expr)
        taint |= th | {h.nid}
        t = it.type_of(h.expr)
        kind = hole_kind(t)
        if v is TD:
            return TD, taint
        if kind == "int":
            v = SC.conv(v, t)
        it.feat(h, f"Template:{label}:{kind}")
        loss = loss or SS.lost(v)
        r = SJ.json_hole(v, kind, h.fmt) if as_json else SS.hole(v, kind, h.fmt)
        if r is None:
            it.feat(h, f"Template:{label}:{kind}:target-defined")
            return TD, taint
        if as_json and kind == "real" and r == "null":
            it.feat(h, "Template:json:null")
        if as_json and kind == "str" and len(r) > len(v) + 2:
            it.feat(h, "Template:json:escaped")
        values.append(r)
    whole = SJ.MARK.join([h.pre for h in n.holes] + [n.post])
    value = SJ.render(n.mode, whole, n.block, values)
    it.step(n, {"": "S-TPL-01", "compact": "S-TPL-02", "json": "S-TPL-03"}[n.mode])
    it.feat(n, f"Template:{label}" + ("" if n.holes else ":literal"))
    if n.block:
        it.feat(n, "Template:block")
    if as_json:
        r = json_text(value, loss)
        it.step(n, "S-TPL-04")
        if len(value) > SS.MAX:
            it.feat(n, "Template:json:over-255")
            if len(n.holes) == 1 and whole == SJ.MARK and it.ann[n.nid].limit in (None, SS.MAX):
                it.feat(n, "Template:json:over-255:single-hole")       # N-017
    else:
        r = SS.carry(SS.text(value), loss or len(value) > SS.MAX)
    if loss:
        it.step(n, "S-TRK-03")
        it.feat(n, f"Template:{label}:lost")
    return r, taint


def written(it, value, t, fmt=""):
    """(JSON text, loss, taint) of a value of type t; the text is None when it is not specified."""
    if isinstance(t, StructT):
        parts, loss, taint = [], False, EMPTY
        for name, key, ft, f in W.json_members(t):
            text, ls, tv = written(it, value.member(name).get(), ft, f)
            if text is None:
                return None, ls, taint | tv
            parts.append(SJ.quote(SJ.key_bytes(key, False)) + ":" + text)
            loss, taint = loss or ls, taint | tv
        return "{" + ",".join(parts) + "}", loss, taint
    if isinstance(t, ArrT):
        items = [written(it, x, t.elem) for x in value.items]
        taint = frozenset().union(*(tv for _, _, tv in items))
        if any(x is None for x, _, _ in items):
            return None, False, taint
        return "[" + ",".join(x for x, _, _ in items) + "]", any(ls for _, ls, _ in items), taint
    v, taint = value
    if v is TD:
        return None, False, taint
    return SJ.json_hole(v, hole_kind(t), fmt), SS.lost(v), taint


def serialize(it, n):
    loc, at = it.locate(n.value)
    t = it.type_of(n.value)
    text, loss, taint = written(it, loc.get(), t)
    taint |= at | {n.nid, n.value.nid}
    it.step(n, "S-JSON-11")
    it.feat(n, f"Json:serialize:{'array' if isinstance(t, ArrT) else t}")
    if text is None:
        return TD, taint
    if len(text) > SS.MAX:
        it.feat(n, "Json:serialize:over-255")
    if loss:
        it.feat(n, "Json:serialize:lost")
    return json_text(text, loss), taint


# --- reads

def members(t):
    ms = W.json_members(t)
    return None if ms is None else [(name, key, ft) for name, key, ft, _ in ms]


def specs(it, entries, leaves):
    """The entries for semantics.mapping; `leaves` collects those with a target."""
    out = []
    for e in entries:
        if e.target is None:
            out.append((e.key, e.optional, None, None, False, specs(it, e.entries, leaves), False))
        else:
            leaves.append(e)
            out.append((e.key, e.optional, e, it.type_of(e.target), e.count is not None, None, e.default is not None))
    return out


def outcome(it, n, message, items):
    """[(leaf, writes, n)] of the read; Fail."""
    if SS.lost(message):
        it.feat(n, "Json:message-cut:" + ("variable" if isinstance(n.message, (Field, S.Member, S.Index)) else "expression"))
        raise SJ.Fail("Capacity", pos=-1)
    doc = SJ.document(str(message), n.utf8)
    if n.op == "parse":
        return SJ.mapping(doc, items, n.utf8, members)
    if n.op == "tryGet":
        doc = SJ.select(doc, SJ.path_steps(n.path), n.utf8)
    return [(n, SJ.convert(doc, it.type_of(n.target), n.utf8, members), None)]


def kind_of(t):
    return "array" if isinstance(t, ArrT) else "struct" if isinstance(t, StructT) else type(t).__name__[:-1].lower()


def read(it, n):
    message, taint = it.eval(n.message)
    taint = taint | {n.nid}
    leaves = []
    items = specs(it, n.entries, leaves) if n.op == "parse" else []
    leaves = leaves or [n]
    places, addresses = {}, EMPTY
    for e in leaves:                                                # the addresses once, before the read, in order
        places[e.nid], at = it.locate(e.target)
        addresses |= at
        if getattr(e, "count", None) is not None:
            places[-e.nid], at = it.locate(e.count)
            addresses |= at
    if message is TD:
        raise Discard("target-defined message")
    it.step(n, "S-JSON-10")
    if isinstance(n.message, Field) and any(it.locate(n.message)[0].same(p) for p in places.values()):
        it.feat(n, "Json:message-is-target")
    taint |= addresses
    label = n.op + (":utf8" if n.utf8 else "")
    it.feat(n, f"Json:{label}")
    it.step(n, "S-JSON-09")
    try:
        result = outcome(it, n, message, items)
    except SJ.Unspecified as e:
        raise Discard(f"{GAP}: {e}")
    except SJ.Fail as e:
        for p in places.values():
            V.retaint_place(p, taint | it.pc[-1])
        error = TD if e.error is None else e.error
        pos = TD if e.pos is None else e.pos
        it.feat(n, f"Json:{n.op}:false")
        it.feat(n, f"Json:error:{SJ.ERRORS[error] if error is not TD else 'several'}" + (":utf8" if n.utf8 else ""))
        it.state[J.STATE] = ((error, pos), taint | it.pc[-1])
        return 0, taint
    it.step(n, "S-JSON-01")
    it.feat(n, f"Json:{n.op}:true")
    steps = {"parse": "S-JSON-02", "tryGet": "S-JSON-08", "deserialize": "S-JSON-07"}
    it.step(n, steps[n.op])
    for leaf, writes, count in result:
        t = it.type_of(leaf.target)
        loc = places[leaf.nid]
        if writes is None:
            it.step(leaf, "S-JSON-03")
            it.feat(leaf, f"Json:default:{kind_of(t)}")
            v, tv = it.eval(leaf.default)
            it.store(leaf, loc, t, it.coerce(leaf.default, v, t) if is_real(t) else v, taint | tv)
            continue
        it.feat(leaf, f"Json:value:{kind_of(t)}")
        it.step(leaf, "S-JSON-04" if kind_of(t) not in ("array", "str") else "S-JSON-05" if kind_of(t) == "str" else "S-JSON-06")
        for path, st, v in writes:
            it.store(leaf, inside(loc, path), st, v, taint)
        if leaf is not n and leaf.count is not None:
            it.feat(leaf, f"Json:count:{'full' if count == t.n else 'empty' if count == 0 else 'part'}")
            it.store(leaf, places[-leaf.nid], it.type_of(leaf.count), count, taint)
    if n.op == "parse" and len(result) < len(leaves):
        it.step(n, "S-JSON-03")
        it.feat(n, "Json:absent")
        done = {leaf.nid for leaf, _, _ in result}
        for e in leaves:                                            # it did not change because of the message
            if e.nid not in done:
                V.retaint_place(places[e.nid], taint | it.pc[-1])
    it.state[J.STATE] = ((0, -1), taint | it.pc[-1])
    return 1, taint


def inside(loc, path):
    for p in path:
        v = loc.get()
        loc = Loc(v.items, p) if isinstance(v, V.Arr) else v.member(p)
    return loc


def read_stmt(it, s):
    it.feat(s, "Json:statement")
    read(it, s.call)


def state(it, n):
    """S-JSON-09. The state is global: what a method of the case did not read itself comes from another case."""
    pair, taint = it.state.get(J.STATE, ((TD, TD), EMPTY))
    v = pair[0 if n.prop == "error" else 1]
    if v is not TD:
        it.step(n, "S-JSON-09")
        it.feat(n, f"Json:{n.prop}" + (":position" if n.prop == "errorPosition" and v >= 0 else ""))
    return v, taint | {n.nid}


def error_lit(it, n):
    it.feat(n, "Json:JsonError")
    return it.ann[n.nid].const, frozenset({n.nid})


EVAL.update({T.Template: template, J.Serialize: serialize, J.JsonRead: read, J.JsonState: state, J.ErrorLit: error_lit})
EXEC[J.JsonStmt] = read_stmt
