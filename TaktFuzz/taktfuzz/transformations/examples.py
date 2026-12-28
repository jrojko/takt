"""Hand-written positive and negative cases of the transformations (ch. 5.1).

An example is (case, site, extra): `site(case)` finds the node (or the case) to transform; `extra` are keyword
arguments of `applies`/`apply` (the mapping of T-RENAME). Positive: `applies` is True and the interpreter sees the
same snapshots. Negative: `applies` is False and a forced `apply` changes the snapshots.
"""
from ..ast import scalars as A
from ..ast import structs as AT
from . import core as T

_nid = [1000]


def n():
    _nid[0] += 1
    return _nid[0]


def F(name):
    return A.Field(n(), name)


def L(v):
    return A.Lit(n(), v)


def case(fields, *stmts):
    """One step with the statements, two empty steps."""
    return A.Case(tuple(A.FieldDecl(*f) for f in fields), (tuple(stmts), (), ()))


def first(cls):
    return lambda c: next(x for x in A.walk(c.steps) if isinstance(x, cls))


INTS = (("a", "int", 5), ("b", "int", 7), ("r", "int", 0), ("s", "int", 0), ("c", "bool", 0))

# T-COMMUTE
commute_pos = (case(INTS, A.Assign(n(), F("r"), A.Binary(n(), "-", F("a"), A.Binary(n(), "+", F("b"), L(3))))),
               lambda c: next(x for x in A.walk(c.steps) if isinstance(x, A.Binary) and x.op == "+"), {})
commute_pos2 = (case(INTS, A.Assign(n(), F("c"), A.Compare(n(), "<", F("a"), F("b")))), first(A.Compare), {})
# a++ + a: the left operand writes a, so the order is visible (S-ORD-01)
commute_neg = (case(INTS, A.Assign(n(), F("r"), A.Binary(n(), "+", AT.IncDec(n(), "++", False, F("a")), F("a")))),
               first(A.Binary), {})

# T-IF-TERN
if_tern_pos = (case(INTS, A.If(n(), F("c"), (A.Assign(n(), F("r"), F("a")),), (A.Assign(n(), F("r"), F("b")),))),
               first(A.If), {})
# different places: the forced form writes r instead of s
if_tern_neg = (case(INTS, A.If(n(), F("c"), (A.Assign(n(), F("r"), F("a")),), (A.Assign(n(), F("s"), F("b")),))),
               first(A.If), {})

# T-TERN-IF
tern_if_pos = (case(INTS, A.Assign(n(), F("r"), AT.Ternary(n(), F("c"), F("a"), F("b")))), first(A.Assign), {})
# arr[i] = (i++ > 0) ? a : b: the target is fixed before the condition runs (S-ASG-01); as if/else it moves to arr[1]
_ARR = INTS + (("i", "int", 0), ("arr", "int[4]", [0, 0, 0, 0]))
tern_if_neg = (case(_ARR, A.Assign(n(), AT.Index(n(), F("arr"), F("i")),
                                   AT.Ternary(n(), A.Compare(n(), ">", AT.IncDec(n(), "++", False, F("i")), L(0)),
                                              F("a"), F("b")))),
               first(A.Assign), {})

# T-CONST-FIELD
const_pos = (case(INTS, A.Assign(n(), F("r"), A.Binary(n(), "*", F("a"), L(5)))), first(A.Lit), {})
# (b - 1) & 511 with byte b = 0: the literal adapts to byte (R-LIT-02) and the operand of & is taken in byte width
# (S-BIT-02): 255; as an int field the difference is int: 511
const_neg = (case((("b", "byte", 0), ("r", "int", 0), ("c", "bool", 0)),
                  A.Assign(n(), F("r"), A.Binary(n(), "&", A.Binary(n(), "-", F("b"), L(1)), L(511)))),
             lambda c: next(x for x in A.walk(c.steps) if isinstance(x, A.Lit) and x.value == 1), {})

# T-RENAME
rename_pos = (case(INTS, A.Assign(n(), F("r"), A.Binary(n(), "+", F("a"), F("b")))), lambda c: c, {})
# two fields under one name: the reads of b see a
rename_neg = (case(INTS, A.Assign(n(), F("r"), A.Binary(n(), "+", F("a"), F("b")))), lambda c: c,
              {"mapping": {"a": "x", "b": "x"}})

EXAMPLES = {
    "T-COMMUTE": ([commute_pos, commute_pos2], [commute_neg]),
    "T-IF-TERN": ([if_tern_pos], [if_tern_neg]),
    "T-TERN-IF": ([tern_if_pos], [tern_if_neg]),
    "T-CONST-FIELD": ([const_pos], [const_neg]),
    "T-RENAME": ([rename_pos], [rename_neg]),
}

for _t in T.ALL:
    _t.positive, _t.negative = EXAMPLES[_t.ID]
