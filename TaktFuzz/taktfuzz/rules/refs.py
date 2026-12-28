"""Typing rules of fragment 6 (references, interfaces, foreach, aggregates, bulk calls), written from the
specification."""
from ..ast import refs as A
from ..ast import scalars as S
from ..ast import structs as T
from ..ast import world as W
from ..ast.types import BOOL, DOUBLE, INT, ArrT, CompT, IfaceT, StructT, is_num, parse
from ..ast.worlds import by_place
from .calls import arguments
from .scalars import EXPR, STMT, Ann, Reject, implicit, not_implicit

REF = "docs-web/src/content/docs/reference"

RULES = {
    "R-REF-01": (f"{REF}/deklarace-a-inicializace.md", "a local ref is bound to a named place (an expression is TK3002) of exactly its "
                               "type (TK3004); it cannot be redirected"),
    "R-REF-02": (f"{REF}/rozhrani.md", "an interface is used only through references; a local ref to an interface takes an "
                              "element of an array of references or an instance"),
    "R-FOREACH-01": (f"{REF}/prikazy-rizeni.md", "foreach (T x in a): x aliases the element; over an array of values it is "
                                 "read-only (a struct is a copy); ref exactly over an array of references (TK2019)"),
    "R-AGG-01": (f"{REF}/metody-a-volani.md", "an aggregate projects the elements of one array: a member of the element or a call "
                               "of its method; the arguments see no current element"),
    "R-REF-03": ("TaktCompiler/docs/language-constructs/basics.md#L29", "a local reference to a component type or an "
                 "array of references is refused"),
    "R-AGG-02": (f"{REF}/metody-a-volani.md", "sum widens byte, sbyte, short, ushort to int and keeps other types; min and max "
                               "keep the type; avg is double; count is int; any, all, none are bool"),
    "R-AGG-03": (f"{REF}/metody-a-volani.md", "min, max and avg over an array of derived length need empty: (TK2047); empty: "
                               "converts to the type of the result"),
    "R-BULK-01": (f"{REF}/metody-a-volani.md", "arr.M(args); calls a void method with value parameters on every element"),
}

NUMERIC = ("sum", "min", "max", "avg")
WIDEN = ("byte", "sbyte", "short", "ushort")


def ref_local(c, s):
    t = parse(s.type)
    if isinstance(t, (CompT, ArrT)):
        raise Reject("TK2008", "R-REF-03")
    if isinstance(s.target, A.AddrOf):
        tt = c.place(s.target.place).type
        if c.prop_of(s.target.place) is not None:
            raise Reject("TK3002", "R-PROP-03")
        if not isinstance(tt, (CompT, IfaceT, ArrT)):
            c.not_fixed(s.target.place, "TK3003")
        c.ann[s.target.nid] = Ann(tt)
    elif isinstance(t, IfaceT):
        tt = c.place(s.target).type                 # an element of an array of references
    else:
        raise Reject("TK3002", "R-REF-01")
    if isinstance(t, IfaceT) and isinstance(tt, ArrT):
        from .decls import group
        group(c, t, tt, s.target.place if isinstance(s.target, A.AddrOf) else s.target)
    elif isinstance(t, IfaceT) and isinstance(tt, CompT):
        if t.name not in c.world.components[tt.name].implements:
            raise Reject("TK2001", "R-REF-02")
    elif tt != t:
        raise Reject("TK3004", "R-REF-01")
    c.scopes.append({s.name: (t, "ref")})
    try:
        for x in s.body:
            c.stmt(x)
    finally:
        c.scopes.pop()


def writes(stmts):
    for n in S.walk(stmts):
        if isinstance(n, (S.Assign, S.Compound, T.IncDec)):
            yield S.target_name(n.target)
        elif isinstance(n, T.TupleAssign):
            for t in n.targets:
                yield S.target_name(t)


def foreach(c, s):
    at = c.place(s.source).type
    if not isinstance(at, ArrT):
        raise Reject("TK2020", "R-FOREACH-01")
    refs = isinstance(s.source, S.Field) and is_ref_array(c, s.source.name)
    if s.ref != refs:
        raise Reject("TK2019", "R-FOREACH-01")
    if parse(s.type) != at.elem:
        raise Reject("TK2001", "R-FOREACH-01")
    values = not isinstance(at.elem, (IfaceT, CompT))
    if values and s.name in writes(s.body):
        raise Reject("TK3002", "R-FOREACH-01")
    c.scopes.append({s.name: (at.elem, "ro" if values else "ref")})
    c.jumps.append("loop")
    try:
        for x in s.body:
            c.stmt(x)
    finally:
        c.jumps.pop()
        c.scopes.pop()


def is_ref_array(c, name):
    """A field or a port declared `ref T[...]`."""
    if c.this is not None:
        return (c.world.member_text(c.this, name) or "").startswith("ref ")
    try:
        return c.case.field(name).mode == "ref"
    except StopIteration:
        return False


def source_type(c, name):
    t = c.lookup(name)
    if not isinstance(t, ArrT):
        raise Reject("TK2047", "R-AGG-01")
    return t


def elem(c, n):
    if getattr(c, "agg", None) != n.source:
        raise Reject("MODEL", "R-AGG-01")           # outside its aggregate, or a second array
    et = source_type(c, n.source).elem
    if n.args is None:
        if isinstance(et, StructT):
            t = W.struct_member(et, n.member)
        else:
            t = c.world.member_type(et, n.member)
        if t is None:
            raise Reject("TK1007", "R-AGG-01")
        return Ann(t)
    m = c.world.method(et, n.member)
    if m is None or m.ret == "void":
        raise Reject("TK2015" if m is not None else "TK2047", "R-AGG-01")
    saved, c.agg = c.agg, None                      # the arguments bind without a current element
    try:
        if any(by_place(t) for _, t, _ in m.params):
            raise Reject("TK2047", "R-AGG-01")
        arguments(c, n.args, m.params)
        c.edges.append((c.body, id(m)))
    finally:
        c.agg = saved
    return Ann(parse(m.ret))


def aggregate(c, n):
    if getattr(c, "agg", None) is not None:
        raise Reject("MODEL", "R-AGG-01")
    sources = {x.source for x in S.walk(n.proj) if isinstance(x, A.Elem)}
    if len(sources) != 1:
        raise Reject("MODEL", "R-AGG-01")
    source = sources.pop()
    at = source_type(c, source)
    c.agg = source
    try:
        p = c.expr(n.proj)
    finally:
        c.agg = None
    if n.op in NUMERIC:
        if not is_num(p.type):
            raise Reject("TK2047", "R-AGG-02")
        t = DOUBLE if n.op == "avg" else INT if n.op == "sum" and p.type.name in WIDEN else p.type
    else:
        if p.type != BOOL:
            raise Reject("TK2047", "R-AGG-02")
        t = INT if n.op == "count" else BOOL
    if n.empty is not None:
        if n.op not in ("min", "max", "avg"):
            raise Reject("TK2047", "R-AGG-03")
        e = c.expr(n.empty)
        if not implicit(e.type, e.const, t):
            raise not_implicit(e.type, e.const, t, "R-AGG-03")
    elif n.op in ("min", "max", "avg") and at.n is None:
        raise Reject("TK2047", "R-AGG-03")
    return Ann(t)


def bulk(c, s):
    at = c.place(s.source).type
    if not isinstance(at, ArrT) or not isinstance(at.elem, (IfaceT, CompT)):
        raise Reject("TK2046", "R-BULK-01")
    m = c.world.method(at.elem, s.method)
    if m is None or m.ret != "void" or any(by_place(t) for _, t, _ in m.params):
        raise Reject("TK2046", "R-BULK-01")
    arguments(c, s.args, m.params, "TK4006")
    c.edges.append((c.body, id(m)))


STMT.update({A.RefLocal: ref_local, A.Foreach: foreach, A.BulkCall: bulk})
EXPR.update({A.Elem: elem, A.Aggregate: aggregate})
