"""Typing and context rules, written from the specification (not from the compiler).

Core of the checker and the rules of fragment 1 (integers, bool, conversions). The other fragments add their nodes
through the tables `EXPR`, `PLACE` and `STMT` (filled when `taktfuzz.rules` is imported) and their rule ids in their
own `RULES`.

`check_case` annotates every expression with (type, constant value) or raises `Reject(code, rule_id)`.
Rules whose outcome the specification leaves open have an id starting with GAP-; Valid mode never relies on them.
A rejection with the code MODEL marks a construct the model does not cover; the generator never produces it.
The gaps found in E1 (unary minus, common type, bitwise operators on a narrow intermediate) are decided by D-098.
"""
from dataclasses import dataclass

from ..ast.types import (BOOL, DOUBLE, FLOAT, INT, UINT, ArrT, IntT, is_bits, is_enum, is_flags, is_int, is_num,
                         is_real, is_scalar, is_str, is_temporal, parse)
from ..ast import scalars as A
from ..semantics import scalars as S
from ..semantics import reals as SR

REF = "docs-web/src/content/docs/reference"

# id -> (source, statement). Sources: a section of the reference manual or a design decision.
RULES = {
    "R-LIT-01": (f"{REF}/cela-cisla.md", "an integer literal is int if it fits, else uint"),
    "R-LIT-02": (f"{REF}/konverze.md", "an integer constant adapts to the other operand or the target if it fits"),
    "R-CONV-01": (f"{REF}/konverze.md", "implicit conversion only along the table of lossless conversions (D-016)"),
    "R-CONV-02": (f"{REF}/konverze.md", "int and uint have no common type (TK2002)"),
    "R-CONV-06": (f"{REF}/konverze.md", "the common type is one of the two types, the one the other widens to; without it "
                                "TK2002 (byte and sbyte, short and ushort, ..., D-098)"),
    "R-CONV-08": (f"{REF}/konverze.md", "two integer constants, each of which fits the type of the other, have the wider type, "
                                "the signed one of two equally wide (decided 23. 12. 2026, formerly GAP-CONST-PAIR)"),
    "R-CONV-03": (f"{REF}/konverze.md", "an explicit conversion between integers is allowed in both directions"),
    "R-CONV-04": (f"{REF}/konverze.md", "an explicit conversion of a constant outside the target range is TK2004; a constant "
                                "NaN or infinity to an integer type too (decided 17. 12. 2026, formerly GAP-RCONV-NAN)"),
    "R-CONV-05": (f"{REF}/konverze.md", "conversions between bool and other types are not allowed (TK2023), except "
                                "between bool and a string"),
    "R-CONV-07": (f"{REF}/konverze.md", "conversions between a string and a scalar (also bool) are allowed and run on the "
                                "PLC; (string)x is a text of the type string[80]"),
    "R-OP-01": (f"{REF}/vyrazy-operatori.md", "+ - * / % take numbers with a common type and give that type"),
    "R-OP-02": (f"{REF}/vyrazy-operatori.md", "unary minus keeps the type of sbyte, short and int, gives int for byte and ushort, "
                              "uint is TK2003; a negated integer constant is int whatever its operand (D-098)"),
    "R-OP-03": (f"{REF}/vyrazy-operatori.md", "& | ^ take integers with a common type and give that type (D-098)"),
    "R-OP-04": (f"{REF}/vyrazy-operatori.md", "~ takes an integer (else TK2003, docs/diagnostics.md), keeps the type and width"),
    "R-OP-05": (f"{REF}/vyrazy-operatori.md", "shifts need an unsigned left operand, any integer count, result has the left type"),
    "R-OP-06": (f"{REF}/vyrazy-operatori.md", "a constant shift count must be 0..31 (TK2027)"),
    "R-CMP-01": (f"{REF}/vyrazy-operatori.md", "== != < <= > >= on numbers with a common type, == != also on bool; result bool"),
    "R-LOG-01": (f"{REF}/vyrazy-operatori.md", "! && || take bool; codes: ! TK2003, && || TK2002 (docs/diagnostics.md); & | of two "
                               "bools are their eager forms"),
    "R-CONST-01": (f"{REF}/konstanty-a-staticke-podminky.md", "a constant expression outside its type is TK2004"),
    "R-CONST-03": (f"{REF}/cela-cisla.md", "an integer constant converted in its context to an integer type it does not fit is "
                                 "TK2004, not TK2001 (`byte b = 300`, an argument 70000 for short, `-3000000000`)"),
    "R-CONST-02": (f"{REF}/vyrazy-operatori.md", "integer division or remainder by a constant zero is TK2022"),
    "R-ASG-01": (f"{REF}/prikazy-prirazeni.md", "an assignment needs an implicit conversion to the target (TK2001); the target is a "
                               "variable, member or element (TK3015, docs/diagnostics.md)"),
    "R-ASG-02": (f"{REF}/prikazy-prirazeni.md", "a compound assignment uses the binary operator rules and stores in the target width"),
    "R-ASG-03": (f"{REF}/prikazy-prirazeni.md", "<<= and >>= need an unsigned target"),
    "R-STM-01": (f"{REF}/prikazy-rizeni.md", "the condition of if is bool (TK2013)"),
    "R-NAME-01": (f"{REF}/deklarace-a-inicializace.md", "a local declared with the name of a local or parameter of an enclosing scope is "
                                "TK1011"),
}

# 4.1 implicit conversions of the scalar types
WIDEN = {
    "byte": {"ushort", "short", "uint", "int", "float", "double", "word", "dword"},
    "sbyte": {"short", "int", "float", "double"},
    "short": {"int", "float", "double"},
    "ushort": {"int", "uint", "float", "double", "word", "dword"},
    "int": {"double"},
    "uint": {"double", "dword"},
    "float": {"double"},
    "double": set(),
    "bool": set(),
    "word": {"dword"},
    "dword": set(),
    "date": {"dt"},
}

EXPR = {}       # node class -> function(checker, node) -> Ann         (other fragments)
PLACE = {}      # node class -> function(checker, node) -> Ann of the place
STMT = {}       # node class -> function(checker, node)
TARGET = {}     # class of a target that only a simple assignment takes -> function(checker, assignment)


class Reject(Exception):
    def __init__(self, code, rule):
        super().__init__(f"{code or '?'} ({rule})")
        self.code, self.rule = code, rule


@dataclass(frozen=True)
class Ann:
    type: object
    const: object = None        # int (bool as 0/1), float or str for a constant expression, else None
    literal: str = None         # text of a real literal: used as double it has the exact value of the text (D-053)
    limit: int = None           # capacity of the direct target of a text template


def implicit(src_type, const, dst):
    """R-CONV-01, R-LIT-02, R-RCONV-01, R-RLIT-02, R-STR-02"""
    if src_type == dst:
        return True
    if is_str(src_type) and is_str(dst):
        return True
    if dst.name in WIDEN.get(src_type.name, ()):
        return True
    if const is not None and is_int(src_type):
        if is_int(dst) or is_bits(dst):
            return dst.fits(const)
        if dst == FLOAT:
            return SR.f32(const) == const                          # exactly representable in REAL
    return False


def not_implicit(src_type, const, dst, rule):
    """The rejection of an implicit conversion that `implicit` refused: R-CONST-03 for an integer constant that does
    not fit an integer target, else TK2001 of the rule of the context."""
    if const is not None and is_int(src_type) and (is_int(dst) or is_bits(dst)) and not dst.fits(const):
        return Reject("TK2004", "R-CONST-03")
    return Reject("TK2001", rule)


def common(a, b, bitwise=False):
    """Common type of two numeric operands (R-LIT-02, R-CONV-01, R-CONV-02, R-CONV-06, R-RCONV-02) or of two operands
    one of which is a word or dword (R-BITS-02, R-BITS-03; `bitwise`: of & | ^)."""
    if a.type == b.type:
        return a.type
    if is_bits(a.type) or is_bits(b.type):
        for x, y in ((a, b), (b, a)):
            if y.type.name in WIDEN.get(x.type.name, ()) and is_bits(y.type):
                return y.type
            if is_bits(y.type) and is_int(x.type) and x.const is not None:
                if bitwise or y.type.fits(x.const):
                    return y.type
                raise Reject("MODEL", "R-BITS-03")
        raise Reject("TK2002", "R-BITS-02")
    if is_int(a.type) and is_int(b.type):
        if a.const is not None and b.const is None and b.type.fits(a.const):
            return b.type
        if b.const is not None and a.const is None and a.type.fits(b.const):
            return a.type
    else:
        if a.const is not None and b.const is None and implicit(a.type, a.const, b.type):
            return b.type
        if b.const is not None and a.const is None and implicit(b.type, b.const, a.type):
            return a.type
    if b.type.name in WIDEN[a.type.name]:
        return b.type
    if a.type.name in WIDEN[b.type.name]:
        return a.type
    if a.const is not None and b.const is not None:             # two constants: one adapts to the other (
        if is_int(a.type) and is_int(b.type) and b.type.fits(a.const) and a.type.fits(b.const):
            return max(a.type, b.type, key=lambda t: (t.bits, t.signed))        # R-CONV-08
        if is_int(a.type) and implicit(a.type, a.const, b.type):  # `9 & 2147483648`, `7.0 / 0`)
            return b.type
        if is_int(b.type) and implicit(b.type, b.const, a.type):
            return a.type
    if b.type.name in WIDEN[a.type.name]:
        return b.type
    if a.type.name in WIDEN[b.type.name]:
        return a.type
    if is_real(a.type) or is_real(b.type):
        raise Reject("TK2002", "R-RCONV-02")
    if {a.type.name, b.type.name} == {"int", "uint"} or UINT in (a.type, b.type):
        raise Reject("TK2002", "R-CONV-02")
    raise Reject("TK2002", "R-CONV-06")


class Checker:
    """Annotates expressions. Names resolve to locals (innermost first), then to members of `this` (a component
    when checking a method of the world), then to the fields of the case."""

    def __init__(self, case, world=None):
        self.case = case
        self.world = world
        self.ann = {}
        self.scopes = []            # list of {name: (type, mode)}
        self.this = None            # CompT while checking a method body
        self.ret = "void"           # return type of the method being checked; a step is a void method
        self.jumps = []             # enclosing loops and switches of the statement: "loop", "switch"
        self.free = False           # checking a free function: no `this`, no fields
        self.body = None            # the declaration being checked and its calls and events, for R-REC-01
        self.edges = []
        self.warnings = []          # (nid, code, "" for none, None for not specified) of the templates, R-TPL-06

    # --- names

    def local(self, name):
        return any(name in s for s in self.scopes)

    def lookup(self, name):
        for scope in reversed(self.scopes):
            if name in scope:
                return scope[name][0]
        if self.this is not None:
            t = self.world.member_type(self.this, name)
            if t is not None:
                return t
        elif not self.free and self.world is not None and self.world.prop(None, name) is not None:
            return self.world.member_type(None, name)
        if (self.this is not None or self.free) and all(f.name != name or not f.scope for f in self.case.fields):
            raise Reject("TK1002", "R-NAME-02")
        return self.case.field_type(name)

    def prop_of(self, n):
        """The property a place names, or None."""
        if self.world is None:
            return None
        if isinstance(n, A.Field):
            return None if self.local(n.name) or self.free else self.world.prop(self.this, n.name)
        base = self.ann.get(n.base.nid) if type(n).__name__ == "Member" else None
        return None if base is None else self.world.prop(base.type, n.name)

    def writable(self, n):
        """R-RO-01, R-PROP-02: the target of a write (checked as a place before): a member marked readonly, an in port or
        a part of one, or a property without a setter."""
        p = self.prop_of(n)
        if p is not None:
            if p.set is None:
                raise Reject("TK2048", "R-PROP-02")
            self.edges.append((self.body, id(p.set)))
        self.not_fixed(n, "TK3014")

    def not_fixed(self, n, code):
        while n is not None and self.world is not None:
            if isinstance(n, A.Field):
                if self.this is not None and not self.local(n.name) and self.world.fixed(self.this, n.name):
                    raise Reject(code, "R-RO-01")
            elif type(n).__name__ == "Member":
                b = self.ann.get(n.base.nid)
                if b is not None and self.world.fixed(b.type, n.name):
                    raise Reject(code, "R-RO-01")
            n = getattr(n, "base", None)

    def address(self, n):
        """A place passed by ref or out (R-RO-01, R-PROP-03)."""
        a = self.place(n)
        if self.prop_of(n) is not None:
            raise Reject("TK4016", "R-PROP-03")
        self.not_fixed(n, "TK4016")
        return a

    def declare(self, name, t, mode=""):
        if any(name in s for s in self.scopes):
            raise Reject("TK1011", "R-NAME-01")
        self.scopes[-1][name] = (t, mode)

    # --- expressions

    def expr(self, n):
        a = self._expr(n)
        self.ann[n.nid] = a
        p = self.prop_of(n) if self.body is not None and (isinstance(n, A.Field) or type(n).__name__ == "Member") else None
        if p is not None:
            self.edges.append((self.body, id(p.get)))
        return a

    def place(self, n):
        """Annotation of a place (target of a store, ref, out)."""
        if isinstance(n, A.Field):
            if any(s.get(n.name, ("", ""))[1] == "signal" for s in self.scopes):
                raise Reject("TK3014", "R-RX-11")                   # read only (docs/diagnostics.md)
            a = Ann(self.lookup(n.name))
        elif type(n) in PLACE:
            a = PLACE[type(n)](self, n)
        else:
            raise Reject("TK3015", "R-ASG-01")
        self.ann[n.nid] = a
        return a

    def _expr(self, n):
        if isinstance(n, A.Field):
            return Ann(self.lookup(n.name))
        if isinstance(n, A.BoolLit):
            return Ann(BOOL, int(n.value))
        if isinstance(n, A.Lit):
            if INT.fits(n.value):
                return Ann(INT, n.value)
            if UINT.fits(n.value):
                return Ann(UINT, n.value)
            raise Reject("TK2004", "R-LIT-01")
        if isinstance(n, A.Neg):
            from .times import neg
            t = neg(self, n)
            if t is not None:
                return t
            a = self.ann[n.operand.nid]
            if is_real(a.type):
                if a.const is not None:
                    raise Reject("MODEL", "R-RFOLD-01")
                return Ann(a.type)
            if not is_int(a.type):
                raise Reject("TK2003", "R-OP-02")
            if a.const is not None:                                 # a negated constant is int, of any operand type
                if not INT.fits(-a.const):                          # (D-098, 23. 12. 2026): -2147483648, -((uint)2)
                    raise Reject("TK2004", "R-CONST-03")            # -3000000000, -(-2147483648)
                return Ann(INT, -a.const)
            if a.type == UINT:
                raise Reject("TK2003", "R-OP-02")
            return Ann(INT if a.type.name in ("byte", "ushort") else a.type)
        if isinstance(n, A.BitNot):
            a = self.expr(n.operand)
            if not (is_int(a.type) or is_bits(a.type) or is_flags(a.type)):
                raise Reject("TK2003", "R-OP-04")
            return self.fold(a.type, None if a.const is None else S.bitnot(a.const, a.type))
        if isinstance(n, A.Not):
            a = self.expr(n.operand)
            if a.type != BOOL:
                raise Reject("TK2003", "R-LOG-01")
            return Ann(BOOL, None if a.const is None else int(not a.const))
        if isinstance(n, A.Convert):
            return self.convert(self.expr(n.operand), parse(n.type))
        if isinstance(n, A.Binary):
            return self.binary(n.op, self.expr(n.left), self.expr(n.right), n.left, n.right)
        if isinstance(n, A.Compare):
            a, b = self.expr(n.left), self.expr(n.right)
            if is_temporal(a.type) or is_temporal(b.type):
                from .times import meet
                t = meet(a.type, b.type)
                if t is None:
                    raise Reject("TK2002", "R-TIME-04")
            elif a.type == BOOL or b.type == BOOL:
                if a.type != b.type or n.op not in ("==", "!="):
                    raise Reject("TK2002", "R-CMP-01")
                t = BOOL
            elif is_str(a.type) or is_str(b.type):
                if not (is_str(a.type) and is_str(b.type)):
                    raise Reject("TK2002", "R-STR-04")
                t = a.type
            elif is_bits(a.type) or is_bits(b.type):
                if n.op not in ("==", "!=") or not all(is_int(x.type) or is_bits(x.type) for x in (a, b)):
                    raise Reject("TK2002", "R-BITS-01")
                t = common(a, b)
            elif is_enum(a.type) or is_enum(b.type):
                if a.type != b.type:
                    raise Reject("TK2002", "R-ENUM-01")
                t = a.type
            elif is_num(a.type) and is_num(b.type):
                t = common(a, b)
            else:
                raise Reject("TK2002", "R-CMP-01")
            const = None
            if a.const is not None and b.const is not None:
                x, y = (a.const, b.const) if is_str(t) else (self.const_in(a, t), self.const_in(b, t))
                const = int(S.compare(n.op, x, y, t))
            return Ann(BOOL, const)
        if isinstance(n, A.Logic):
            a, b = self.expr(n.left), self.expr(n.right)
            if a.type != BOOL or b.type != BOOL:
                raise Reject("TK2002", "R-LOG-01")
            const = None
            if a.const is not None and b.const is not None:
                both = n.op in ("&&", "&")
                const = int(bool(a.const) and bool(b.const)) if both else int(bool(a.const) or bool(b.const))
            return Ann(BOOL, const)
        if type(n) in EXPR:
            return EXPR[type(n)](self, n)
        raise TypeError(type(n).__name__)

    def const_in(self, a, t):
        """Value of a constant operand converted to the type t of the operation."""
        if is_real(t):
            return SR.real_const(a.const, a.literal, t)
        return a.const

    def convert(self, a, t):
        if is_str(a.type) or is_str(t):
            if not (is_scalar(a.type) and is_scalar(t)):
                raise Reject("MODEL", "R-CONV-07")
            return Ann(t)                                           # at run time, also of a constant
        if (t == BOOL) != (a.type == BOOL):
            raise Reject("TK2023", "R-CONV-05")
        if t == BOOL:
            return Ann(BOOL, a.const)
        if is_temporal(a.type) or is_temporal(t):
            from . import times
            return times.convert(a, t)
        if is_enum(a.type) and is_enum(t):
            raise Reject(*(("MODEL", "R-ENUM-02") if a.type == t else ("TK2023", "R-ENUM-02")))
        if is_bits(a.type) or is_bits(t) or is_enum(a.type) or is_enum(t):
            enum = is_enum(a.type) or is_enum(t)
            if not all(is_int(x) or is_enum(x) or is_bits(x) and not enum for x in (a.type, t)):
                raise Reject("MODEL", "R-BITS-04")                  # reals, and an enum with a word
            if a.const is not None and not t.fits(a.const):
                raise Reject("TK2004", "R-CONV-04")
            return Ann(t, a.const)
        if not is_num(a.type):
            raise Reject("MODEL", "R-CONV-03")
        if a.const is None:
            return Ann(t)
        if is_real(t):
            v = SR.real_const(a.const, a.literal, t)                # R-RCONV-03: nearest REAL, exact double
            if v in (float("inf"), float("-inf")) and a.const not in (float("inf"), float("-inf")):
                raise Reject("TK2004", "R-CONV-04")
            return Ann(t, v)
        if is_real(a.type):
            v = SR.truncate(a.const)
            if v is None:
                raise Reject("TK2004", "R-CONV-04")                 # NaN and the infinities are outside every range
            if not t.fits(v):
                raise Reject("TK2004", "R-CONV-04")
            return Ann(t, v)
        if not t.fits(a.const):
            raise Reject("TK2004", "R-CONV-04")
        return Ann(t, a.const)

    def binary(self, op, a, b, ln, rn):
        if (is_temporal(a.type) or is_temporal(b.type)) and not (is_str(a.type) or is_str(b.type)):
            from . import times
            return times.binary(op, a, b)
        if is_str(a.type) or is_str(b.type):
            if op != "+":
                raise Reject("TK2002", "R-STR-01")
            from .strings import concat
            return concat(a, b)
        if is_enum(a.type) or is_enum(b.type):
            if a.type != b.type or not is_flags(a.type) or op not in ("&", "|", "^"):
                raise Reject("TK2002", "R-ENUM-01")
            return Ann(a.type, None if a.const is None or b.const is None else S.fold(op, a.const, b.const, a.type))
        if is_bits(a.type) or is_bits(b.type):
            return self.bit_binary(op, a, b)
        if is_real(a.type) or is_real(b.type):
            if not (is_num(a.type) and is_num(b.type)) or op not in ("+", "-", "*", "/"):
                raise Reject("TK2002", "R-ROP-01")
            t = common(a, b)
            if a.const is not None and b.const is not None:
                raise Reject("MODEL", "R-RFOLD-01")
            return Ann(t)
        if not is_int(a.type) or not is_int(b.type):
            raise Reject("TK2002", "R-OP-01")
        if op in ("<<", ">>"):
            lt = a.type
            if a.const is not None and a.const >= 0 and a.type == INT:
                lt = UINT                                   # a nonnegative int constant counts as uint, also
                                                            # with a constant count (`5 << 40` is TK2027, E4);
                                                            # (sbyte)(5) keeps its type (long test, run 7)
            if lt.signed:
                raise Reject("TK2002", "R-OP-05")
            if b.const is not None and not 0 <= b.const <= 31:
                raise Reject("TK2027", "R-OP-06")
            t = lt
        else:
            t = common(a, b)
        if op in ("/", "%") and b.const == 0:
            raise Reject("TK2022", "R-CONST-02")
        const = None
        if a.const is not None and b.const is not None:
            const = S.fold(op, a.const, b.const, t)                 # S-CONST-01
            if const is S.TARGET_DEFINED:
                raise Reject("TK2004", "R-CONST-01")
            if op == "<<":
                const = S.wrap(const, t)                            # 7.5: the lost bits of a constant are lost as at run time (D-114)
        return self.fold(t, const)

    def bit_binary(self, op, a, b):
        """R-BITS-01: & | ^ << >> with a word or dword."""
        if op in ("<<", ">>"):
            if not is_bits(a.type) or not is_int(b.type):
                raise Reject("TK2002", "R-BITS-01")
            if b.const is not None and not 0 <= b.const <= 31:
                raise Reject("TK2027", "R-OP-06")
            if a.const is not None and b.const is not None:
                return Ann(a.type, S.wrap(S.fold(op, a.const, b.const, a.type), a.type))
            return Ann(a.type)
        if op not in ("&", "|", "^") or not all(is_int(x.type) or is_bits(x.type) for x in (a, b)):
            raise Reject("TK2002", "R-BITS-01")
        t = common(a, b, True)
        if a.const is None or b.const is None:
            return Ann(t)
        return Ann(t, S.wrap(S.fold(op, a.const, b.const, t), t))

    def fold(self, t, const):
        if const is not None and not t.fits(const):
            raise Reject("TK2004", "R-CONST-01")
        return Ann(t, const)

    # --- statements

    def assignable(self, v, tt):
        if not implicit(v.type, v.const, tt):
            raise not_implicit(v.type, v.const, tt, "R-ASG-01")

    def store(self, s):
        """target = value;"""
        tt = self.place(s.target).type
        self.writable(s.target)
        v = self.expr(s.value)
        if not is_scalar(tt):
            if isinstance(tt, ArrT):
                raise Reject("TK2008", "R-ARR-02")
            if type(tt).__name__ == "CompT":
                raise Reject("TK2014", "R-ASG-01")              # an instance cannot be assigned (7.9)
            if tt != v.type:
                raise Reject("TK2001", "R-ASG-01")
            return
        self.assignable(v, tt)
        if is_str(tt):
            from .jsons import direct
            direct(self, s.value, tt)

    def stmt(self, s):
        if isinstance(s, A.Assign) and type(s.target) in TARGET:
            TARGET[type(s.target)](self, s)
        elif isinstance(s, A.Assign):
            self.store(s)
        elif isinstance(s, A.Compound):
            tt = self.place(s.target).type
            self.writable(s.target)
            if is_str(tt) and self.prop_of(s.target) is not None:
                raise Reject("TK2048", "R-PROP-04")
            t = self.expr(s.target)
            v = self.expr(s.value)
            if is_str(tt):
                if s.op != "+" or not is_str(v.type):
                    raise Reject("TK2002", "R-STR-03")
                from .jsons import direct
                direct(self, s.value, tt, True)
                return
            if is_temporal(tt) or is_temporal(v.type):
                from . import times
                times.compound(s.op, t, v)
                return
            if is_flags(tt) and s.op in ("&", "|", "^") and v.type != tt:
                raise Reject("MODEL", "R-ENUM-01")                  # which code (TK2001, TK2002) is not specified
            if is_enum(tt) or is_bits(tt):
                if self.binary(s.op, t, v, s.target, s.value).type != tt:
                    raise Reject("MODEL", "R-ASG-02")               # word |= dword
                return
            if not is_num(tt):
                raise Reject("TK2002", "R-ASG-02")
            if s.op in ("<<", ">>") and (not is_int(tt) or tt.signed):     # a real target too
                raise Reject("TK2002", "R-ASG-03")
            r = self.binary(s.op, t, v, s.target, s.value)
            if (is_real(r.type) or is_real(tt)) and r.type != tt and not implicit(r.type, None, tt):
                raise Reject("TK2001", "R-RASG-01")
        elif isinstance(s, A.If):
            c = self.expr(s.cond)
            if c.type != BOOL:
                raise Reject("TK2013", "R-STM-01")
            self.block(s.then)
            self.block(s.els)
        elif type(s) in STMT:
            STMT[type(s)](self, s)
        else:
            raise TypeError(type(s).__name__)

    def block(self, stmts):
        self.scopes.append({})
        try:
            for x in stmts:
                self.stmt(x)
        finally:
            self.scopes.pop()


def check_case(case):
    """Annotations of every expression of the case: {nid: Ann}."""
    c = Checker(case, case.world_obj())
    for f in case.fields:
        if f.mode:
            continue
        t = parse(f.type)
        if f.scope and type(t).__name__ in ("CompT", "IfaceT"):
            raise Reject("TK2008", "R-GLOBAL-01")
        if is_int(t) and not t.fits(f.init):
            raise Reject("TK2004", "R-CONST-01")
    for step in case.code():
        c.block(step)
    if c.world is not None:
        c.ann.update(c.world.annotations(case))
    return c.ann


def check_stmt(case, stmt, ann, scopes=None, place=None):
    """Check one statement and add its annotations to `ann` (generator). `scopes`: visible locals; `place`: attributes
    of the checker for a statement of a method (this, ret, free)."""
    c = Checker(case, case.world_obj())
    c.__dict__.update(place or {})
    c.ann = dict(ann)
    c.scopes = [dict(s) for s in scopes] if scopes else []
    c.scopes.append({})
    c.stmt(stmt)
    ann.update(c.ann)
    return ann


def check_expr(case, expr, ann, scopes=None, place=None):
    c = Checker(case, case.world_obj())
    c.__dict__.update(place or {})
    c.ann = dict(ann)
    c.scopes = [dict(s) for s in scopes] if scopes else []
    a = c.expr(expr)
    ann.update(c.ann)
    return a


__all__ = ["RULES", "Reject", "Ann", "check_case", "check_stmt", "check_expr", "implicit", "WIDEN", "IntT"]
