"""Typing rules of fragment 4 (structs, arrays of values, ?:, ++ and --, multiple assignment), written from the
specification. A struct assignment and the refusal of a whole-array assignment are checked by the core."""
from ..ast import structs as A
from ..ast.bounds import IndexN
from ..ast.flow import Arm
from dataclasses import fields

from ..ast.scalars import Field, Node
from ..ast import world as W
from ..ast.cells import OutArg
from ..ast.decls import NamedArg
from ..ast.refs import RefArg
from ..ast.types import BOOL, ArrT, StrT, StructT, is_bits, is_enum, is_int, is_num, is_register, is_str, is_temporal
from ..printer.scalars import Printer
from .bounds import check_indices, index_n
from .scalars import EXPR, PLACE, STMT, TARGET, Ann, Reject, common, implicit, not_implicit
from .times import meet

REF = "docs-web/src/content/docs/reference"

RULES = {
    "R-STRUCT-01": (f"{REF}/struktury.md", "a struct is a value: assignment copies it; == and arithmetic are TK2002"),
    "R-STRUCT-02": (f"{REF}/struktury.md", "s.m is the member m of the struct type (an unknown member is TK1007)"),
    "R-ARR-01": (f"{REF}/pole.md", "a[i] is an element of an array (else TK2017); the index is an integer (TK2020); "
                               "a constant index outside the bounds is TK2018"),
    "R-ARR-02": (f"{REF}/pole.md", "a whole array cannot be assigned (TK2008)"),
    "R-TERN-01": (f"{REF}/vyrazy-operatori.md", "c ? a : b: c is bool (TK2013); the branches have a common type: numbers by the "
                                "binary rules, strings, the same type, date with dt; else TK2032 (also structs)"),
    "R-TERN-02": (f"{REF}/vyrazy-operatori.md", "a constant condition or two constant branches are not modelled (the folded "
                                "constant takes part in value checks)"),
    "R-INC-01": (f"{REF}/prikazy-prirazeni.md", "++ and -- change a writable numeric place by one; the result has its type"),
    "R-TUPLE-01": (f"{REF}/prikazy-prirazeni.md", "(a, b) = (x, y): at least two targets, as many values (TK2085); each value "
                                 "converts implicitly to its target; a target named twice is TK2087 "
                                 "(constant indices compared by value)"),
    "R-RO-01": (f"{REF}/typovane-porty-a-io.md", "a readonly member and an in port, also a member or element of one, are not written "
                              "(TK3014) nor passed by ref or out (TK4016)"),
}


def member(c, n):
    b = base(c, n.base)
    if not isinstance(b.type, StructT):
        if type(b.type).__name__ in ("CompT", "IfaceT") and c.world is not None:
            t = c.world.member_type(b.type, n.name)
            if t is not None:
                return Ann(t)
        raise Reject("TK1007", "R-STRUCT-02")
    t = W.struct_member(b.type, n.name)
    if t is None:
        raise Reject("TK1007", "R-STRUCT-02")
    return Ann(t)


def base(c, n):
    """Annotation of the base of a member or element: a place, or an expression whose type is checked first,
    as the compiler does (`1e3.b` is TK1007, `false[0]` TK2017); its use as a place is TK3015 afterwards."""
    if isinstance(n, Field) or type(n) in PLACE:
        return c.place(n)
    return c.expr(n)


def place_of(f):
    def check(c, n):
        a = f(c, n)
        if isinstance(n, A.Index) and is_register(c.ann[n.base.nid].type):
            raise Reject("MODEL", "R-BIT-03")                       # a place only for the simple assignment
        if not (isinstance(n.base, Field) or type(n.base) in PLACE):
            raise Reject("TK3015", "R-ASG-01")
        return a
    return check


def index(c, n):
    b = base(c, n.base)
    if is_register(b.type):
        return bit(c, n, b)
    if not isinstance(b.type, ArrT):
        raise Reject("TK2017", "R-ARR-01")
    return check_indices(c, b.type, (n.index,))


def bit(c, n, t):
    """R-BIT-01: r[i] of a byte, word or dword."""
    i = c.expr(n.index)
    if not is_int(i.type):
        raise Reject("TK2055", "R-BIT-01")
    if i.const is not None and not 0 <= i.const < t.type.bits:
        raise Reject("TK2056", "R-BIT-01")
    if t.const is not None:
        raise Reject("MODEL", "R-BIT-01")               # whether it folds is not specified
    return Ann(BOOL)


def bit_store(c, s):
    """An assignment to an element, or to a bit of a register (R-BIT-03)."""
    b = base(c, s.target.base)
    if is_register(b.type):
        a = bit(c, s.target, b)
        if not (isinstance(s.target.base, Field) or type(s.target.base) in PLACE):
            raise Reject("TK3015", "R-ASG-01")
        c.place(s.target.base)
        c.writable(s.target.base)
        c.ann[s.target.nid] = a
        c.assignable(c.expr(s.value), BOOL)
        return
    c.store(s)


def ternary(c, n):
    k = c.expr(n.cond)
    if k.type != BOOL:
        raise Reject("TK2013", "R-TERN-01")
    a, b = c.expr(n.a), c.expr(n.b)
    if k.const is not None or (a.const is not None and b.const is not None):
        raise Reject("MODEL", "R-TERN-02")
    if is_str(a.type) and is_str(b.type):
        return Ann(StrT(max(a.type.cap, b.type.cap)))
    if a.type == b.type and (a.type == BOOL or is_bits(a.type) or is_enum(a.type)):
        return Ann(a.type)
    if is_temporal(a.type) and is_temporal(b.type) and meet(a.type, b.type) is not None:
        return Ann(meet(a.type, b.type))
    if is_bits(a.type) or is_bits(b.type):
        raise Reject("MODEL", "R-TERN-01")
    if is_num(a.type) and is_num(b.type):
        try:
            return Ann(common(a, b))
        except Reject:
            raise Reject("TK2032", "R-TERN-01")
    raise Reject("TK2032", "R-TERN-01")


def incdec(c, n):
    t = c.place(n.target).type
    c.writable(n.target)
    if is_temporal(t):
        raise Reject("MODEL", "R-INC-01")
    if not is_num(t):
        raise Reject("TK2003", "R-INC-01")
    return Ann(t)


def incdec_expr(c, n):
    a = incdec(c, n)
    if c.prop_of(n.target) is not None:
        raise Reject("MODEL", "GAP-PROP-01")
    return a


def incdec_stmt(c, s):
    incdec(c, s)


def text(n):
    return Printer().expr(n)


ARGUMENTS = (Arm, OutArg, RefArg, NamedArg)        # parts of expressions that are not expressions


def selector(c, n):
    """Key of a target as the compiler compares them (SameSelectorExpression): members by name, an index by its value
    when it is constant (a[(-1) & 1] and a[3 & 1] are the same element), else by its structure."""
    if isinstance(n, A.Index):
        return ("[]", selector(c, n.base), index_key(c, n.index))
    if isinstance(n, A.Member):
        return (".", selector(c, n.base), n.name)
    return text(n)


def index_key(c, n):
    a = None if isinstance(n, ARGUMENTS) else c.expr(n)
    if a is not None and a.const is not None:
        return ("const", str(a.type), repr(a.const))
    parts = [type(n).__name__]
    for f in fields(n):
        if f.name == "nid":
            continue
        v = getattr(n, f.name)
        if isinstance(v, Node):
            v = index_key(c, v)
        elif isinstance(v, tuple):
            v = tuple(index_key(c, x) if isinstance(x, Node) else x for x in v)
        parts.append(v)
    return tuple(parts)


def tuple_assign(c, s):
    from .jsons import branches, is_json
    if len(s.targets) < 2 or len(s.targets) != len(s.values):
        raise Reject("TK2085", "R-TUPLE-01")
    keys = [selector(c, t) for t in s.targets]
    if len(set(keys)) != len(keys):
        raise Reject("TK2087", "R-TUPLE-01")
    types = [c.place(t).type for t in s.targets]
    for t in s.targets:
        if c.prop_of(t) is not None:
            raise Reject("TK2086", "R-TUPLE-01")
        c.writable(t)
    for v, tt in zip(s.values, types):
        a = c.expr(v)
        if isinstance(tt, ArrT):
            raise Reject("TK2008", "R-ARR-02")
        if is_str(tt) and any(is_json(x) for x in branches(v)):
            raise Reject("MODEL", "R-TUPLE-01")                     # through a temporary: is the target the direct one?
        if isinstance(tt, StructT) or isinstance(a.type, StructT):
            if a.type != tt:
                raise Reject("TK2001", "R-TUPLE-01")
            continue
        if not implicit(a.type, a.const, tt):
            raise not_implicit(a.type, a.const, tt, "R-TUPLE-01")


EXPR.update({A.Member: member, A.Index: index, A.Ternary: ternary, A.IncDec: incdec_expr})
PLACE.update({A.Member: place_of(member), A.Index: place_of(index), IndexN: place_of(index_n)})
TARGET[A.Index] = bit_store
STMT.update({A.IncDec: incdec_stmt, A.TupleAssign: tuple_assign})
