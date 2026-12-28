"""Mode Exploratory (ch. 3.3): constructs outside the rules of the model, to find gaps.

A valid generated case gets one unfiltered construct (generator/unfiltered.py): either a new statement in a random
place of a random step, or a random expression of the case replaced by an unfiltered expression of any type (so
also arguments, indices, holes of interpolation and conditions get foreign types). Nothing is filtered: the verdict
of the model is recorded with the case and compared with `takt check` (l1.py). A case both accept continues as
Valid when the interpreter can run it (`runs`).
"""
import random

from ..ast import scalars as A
from ..ast.rewrite import substitute
from ..coverage.core import Coverage
from ..interpreter.scalars import run_case
from ..known import BY_FEATURE
from ..minimizer.core import blocks, max_nid, statement_ids
from ..rules.scalars import check_case
from .cases import make_case
from .invalid import model_verdict, printable
from .unfiltered import Unfiltered


def runs(case):
    """The interpreter runs the case to the end without a known platform problem."""
    try:
        cov = Coverage()
        run_case(case, check_case(case), cov)
        return not any(f in BY_FEATURE for f in cov.dynamic)
    except Exception:
        return False


def explore(case, rng):
    u = Unfiltered(rng, case, max_nid(case))
    steps = case.code()
    stmts = statement_ids(steps)
    exprs = [n for n in A.walk(steps) if id(n) not in stmts]
    if rng.random() < 0.5 or not exprs:
        k = rng.randrange(len(steps))
        s = u.stmt(rng.randint(1, 3))
        pos = rng.randint(0, len(steps[k]))
        new = steps[:k] + (steps[k][:pos] + (s,) + steps[k][pos:],) + steps[k + 1:]
        return case.with_code(new), s.nid
    n = rng.choice(exprs)
    e = u.expr(rng.randint(0, 2))
    return case.with_code(substitute(steps, n, e)), e.nid


def make_exploratory(seed, cases=40, steps=3):
    """[(case, info)] for one batch; info: verdict of the model, id of the new node, whether the interpreter runs it."""
    rng = random.Random(seed)
    out = []
    while len(out) < cases:
        base = make_case(rng, rng.choice([None, None, 1, 2, 3, 4, 9, 10, 11, 12, 13, 14, 14, 15, 15, 15]), steps=steps)
        case, nid = explore(base, rng)
        if nid is None or not printable(case):
            continue
        v = model_verdict(case)
        out.append((case, {"verdict": v, "nid": nid, "runs": v is None and runs(case)}))
    return out


__all__ = ["make_exploratory", "explore", "blocks"]
