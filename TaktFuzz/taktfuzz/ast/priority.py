"""Priority and associativity of the operators (manual 7.1): which parentheses the printer may leave out.

About two thirds of the redundant ones are left out (chosen by the node id, so the text of a case is deterministic).
"""
from . import bounds as B
from . import reactive as R
from . import scalars as A
from . import structs as S
from .types import BY_NAME

LEVEL = {"||": 3, "&&": 4, "|": 5, "^": 6, "&": 7, "==": 8, "!=": 8, "<": 9, "<=": 9, ">": 9, ">=": 9,
         "<<": 10, ">>": 10, "+": 11, "-": 11, "*": 12, "/": 12, "%": 12}
CONTROL, THEN, TERNARY, RELATIONAL, PREFIX, POSTFIX, PRIMARY = 0, 1, 2, 9, 14, 15, 16


def level(n):
    if isinstance(n, (A.Binary, A.Compare, A.Logic)):
        return LEVEL[n.op]
    if isinstance(n, S.Ternary):
        return TERNARY
    if isinstance(n, (B.Chain, B.InRange, B.InList, B.InArray)):
        return RELATIONAL
    if isinstance(n, (A.Neg, A.BitNot, A.Not, A.Convert)):
        return PREFIX
    if isinstance(n, S.IncDec):
        return PREFIX if n.prefix else POSTFIX
    if isinstance(n, R.Control):
        return CONTROL
    if isinstance(n, R.Then):
        return THEN
    return PRIMARY


def omitted(n):
    """The choice for parentheses that are redundant."""
    return n.nid % 3 != 0


def bare(parent, child, side):
    """The operand `child` of `parent` is printed without its parentheses. side: "left", "right" or "" (unary); of the
    reactive modifiers and `then` "phase" (the driven expression or a phase) or "cond"."""
    p, c = level(parent), level(child)
    if not omitted(child):
        return False
    if p in (CONTROL, THEN):
        return c >= TERNARY or side == "phase" and p == CONTROL and c == THEN
    if isinstance(parent, A.Convert):
        if parent.type not in BY_NAME and (isinstance(child, A.Neg) or isinstance(child, S.IncDec) and child.prefix):
            return False                                    # (Name)-b is a subtraction, (Name)++b a postfix ++ (4.2)
        return c >= PREFIX
    if p == PREFIX:
        if isinstance(parent, A.Neg) and (isinstance(child, A.Neg) or isinstance(child, S.IncDec) and child.prefix):
            return False                                    # `--` is another token
        return c >= PREFIX
    if p == TERNARY:
        return c >= p if side == "right" else c > p         # right associative
    if p == RELATIONAL or side == "right":
        return c > p
    return c >= p


def operands(n):
    """[(child, side)] of an operator."""
    if isinstance(n, (A.Binary, A.Compare, A.Logic)):
        return [(n.left, "left"), (n.right, "right")]
    if isinstance(n, (A.Neg, A.BitNot, A.Not, A.Convert)):
        return [(n.operand, "")]
    if isinstance(n, S.Ternary):
        return [(n.cond, "left"), (n.a, "left"), (n.b, "right")]
    if isinstance(n, R.Control):
        return [(n.operand, "phase")] + [(x, "cond") for x in (n.triggered, n.until, n.during) if x is not None]
    if isinstance(n, R.Then):
        return [(x, "phase") for x in n.phases]
    if isinstance(n, B.Chain):
        return [(x, "left") for x in n.operands]
    if isinstance(n, B.InRange):
        return [(n.value, "left"), (n.lo, "left"), (n.hi, "left")]
    if isinstance(n, (B.InList, B.InArray)):
        return [(n.value, "left")]
    return []
