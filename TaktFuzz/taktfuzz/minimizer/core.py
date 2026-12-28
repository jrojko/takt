"""Minimization of a finding: greedy delta debugging over the AST of one case (ch. 11.2).

It works only from the stored replay bundle (`findings/<id>/batch.json`), so it does not depend on the generator or
its version. Candidates are one-step reductions of the current case:
- empty a whole step, remove one statement, replace an `if` by one of its branches;
- replace an expression by one of its subexpressions, or by the literal 0, 1, false or true;
- set the initial value of a field to 0 or 1, remove a field nobody names.

A candidate counts only if the model accepts it (rules, interpreter, no known platform problem) and the printer prints
it. The oracle (minimizer/run.py) decides which candidates still show the finding; the smallest one becomes the
current case and the search repeats until no candidate shows it.
"""
from dataclasses import fields as dc_fields, replace

from .. import batch as B
from .. import known as K
from ..ast import bits as BT
from ..ast import bounds as BN
from ..ast import decls as D
from ..ast import cells as KC
from ..ast import flow as F
from ..ast import jsons as J
from ..ast import reactive as RX
from ..ast import scalars as A
from ..ast import strings as ST
from ..ast import times as TM
from ..ast.rewrite import map_nodes, substitute
from ..ast.worlds import names
from ..coverage.core import Coverage
from ..ast.types import BOOL, is_bits, is_enum, is_int, is_temporal, parse
from ..interpreter.scalars import run_case
from ..rules.scalars import check_case

PRUNE_ABOVE = 200           # smaller cases go one declaration at a time
BLOCK_FIELDS = ("then", "els", "body", "init", "iter")


# --- size

def size(case):
    """Nodes plus fields; a small part for the digits of the initial values, so that a simpler value counts."""
    n = sum(1 for _ in A.walk(case.code())) + len(case.fields)
    if isinstance(case.world, A.Node):
        n += sum(1 for _ in A.walk(case.world)) + sum(len(c.members) for c in case.world.components)
    return n + 0.001 * (sum(len(str(f.init)) for f in case.fields) + sum(texts(x) for x in A.walk(case.code())))


def texts(n):
    """Characters of the texts of a node."""
    if isinstance(n, ST.StrLit):
        return len(n.value)
    if isinstance(n, ST.Template):
        return len(n.post) + n.block
    return len(n.pre) if isinstance(n, ST.Hole) else len(n.key) if isinstance(n, J.Entry) else 0


def shorter(text):
    """The text without a half, a quarter or an eighth of it, or without one character of a short one."""
    out, size = [], len(text)
    for parts in (2, 4, 8) if size > 8 else (max(size, 1),):
        step = max(1, -(-size // parts))
        out += [text[:k] + text[k + step:] for k in range(0, size, step)]
    return out


def statements(case):
    return sum(len(b) for b in blocks(case.code()))


def statement_ids(steps):
    return {id(s) for b in blocks(steps) for s in b}


# --- rewriting

def with_steps(case, steps):
    """The case with other blocks: the steps and the ticks (Case.code)."""
    return case.with_code(steps)


def max_nid(case):
    return max((n.nid for n in A.walk(case.code())), default=0)


def world_candidates(case):
    """One declaration, statement, member or subexpression of a generated world less."""
    w = case.world
    out = []

    def with_world(new):
        out.append(replace(case, world=new))
    stmts = {id(s) for body in case.world_obj().bodies() for b in blocks((body,)) for s in b}
    for n in A.walk(w):
        if isinstance(n, (D.HandlerDecl, D.MethodDecl, D.PropDecl, D.EventDecl, D.CompDecl, D.IfaceDecl)) or id(n) in stmts:
            with_world(substitute(w, n, ()))
        if isinstance(n, A.If):
            with_world(substitute(w, n, n.then))
            with_world(substitute(w, n, n.els))
        if isinstance(n, D.PropDecl) and n.setter is not None:
            with_world(substitute(w, n, replace(n, setter=None)))
        if isinstance(n, D.CompDecl):
            for k, (m, _, _) in enumerate(n.members):
                fs = tuple(replace(f, init=without(f.init, m)) if f.type.split("[")[0] == n.name and not f.mode else f
                           for f in case.fields)
                new = substitute(w, n, replace(n, members=n.members[:k] + n.members[k + 1:]))
                out.append(replace(case, world=new, fields=fs))
            if n.implements:
                with_world(substitute(w, n, replace(n, implements=())))
        elif not isinstance(n, (D.WorldDecl, D.IfaceDecl, D.MethodDecl, D.PropDecl, D.EventDecl, D.HandlerDecl)) and id(n) not in stmts:
            for f in dc_fields(n):
                v = getattr(n, f.name)
                for kid in [v] if isinstance(v, A.Node) else [x for x in v if isinstance(x, A.Node)] if isinstance(v, tuple) else []:
                    if id(kid) not in stmts:
                        with_world(substitute(w, n, kid))
    return out


def pruned(case):
    """The case without every declaration and field its code does not need, as one candidate; the handlers stay."""
    def smaller(c):
        w = c.world
        for n in (*w.functions, *w.methods, *w.props, *w.components, *w.interfaces,
                  *(x for k in w.components for x in k.props + k.events + k.methods)):
            yield replace(c, world=substitute(w, n, ()))
        for i in reversed(range(len(c.fields))):
            yield replace(c, fields=c.fields[:i] + c.fields[i + 1:])
    changed = True
    while changed:
        changed = False
        for c in smaller(case):
            if valid(c):
                case, changed = c, True
                break
    return case


def without(init, member):
    if isinstance(init, tuple):
        return tuple(without(x, member) for x in init)
    return {k: v for k, v in init.items() if k != member} if isinstance(init, dict) else init


def names_used(case):
    return {n.name for n in A.walk(case.code()) if isinstance(n, A.Field)} | \
           {getattr(n, "name", None) for n in A.walk(case.code())}


def unrolled(loop):
    """The body of a loop with the start values in the place of its own counters."""
    starts = {x.name: x.value for x in getattr(loop, "init", ()) if type(x).__name__ == "Local"}
    return map_nodes(loop.body, lambda n: starts[n.name] if isinstance(n, A.Field) and n.name in starts else n)


def candidates(case):
    """One-step reductions of the case, biggest first (not yet checked)."""
    out = []
    steps = case.code()
    for k, step in enumerate(steps):
        if step:
            out.append(with_steps(case, steps[:k] + ((),) + steps[k + 1:]))
    try:
        ann = check_case(case)
    except Exception:
        ann = {}
    nid = max_nid(case)
    for n in A.walk(steps):
        if isinstance(n, A.If):
            out.append(with_steps(case, substitute(steps, n, n.then)))
            out.append(with_steps(case, substitute(steps, n, n.els)))
        elif isinstance(n, F.LOOPS):                    # the body once (a jump in it makes the candidate invalid)
            out.append(with_steps(case, substitute(steps, n, unrolled(n))))
        elif isinstance(n, F.Switch):
            for sec in n.sections:
                out.append(with_steps(case, substitute(steps, n, sec.body[:-1])))
                if len(n.sections) > 1:
                    out.append(with_steps(case, substitute(steps, sec, ())))
                if len(sec.labels) > 1:
                    out += [with_steps(case, substitute(steps, x, ())) for x in sec.labels]
        elif isinstance(n, F.SwitchExpr):
            out += [with_steps(case, substitute(steps, n, a.value)) for a in n.arms]
            out += [with_steps(case, substitute(steps, a, ())) for a in n.arms]
        elif isinstance(n, BN.Chain):                   # one operand less, or one comparison
            last = len(n.ops)
            for k in range(last + 1):
                if last > 2:
                    out.append(with_steps(case, substitute(steps, n, replace(
                        n, ops=n.ops[:min(k, last - 1)] + n.ops[min(k, last - 1) + 1:],
                        operands=n.operands[:k] + n.operands[k + 1:]))))
                if k < last:
                    out.append(with_steps(case, substitute(steps, n, A.Compare(n.nid, n.ops[k], *n.operands[k:k + 2]))))
        elif isinstance(n, BN.InList):
            out += [with_steps(case, substitute(steps, n, replace(n, items=n.items[:k] + n.items[k + 1:])))
                    for k in range(len(n.items))]
        elif isinstance(n, RX.Control):                 # one modifier less
            kept = [f for f in ("triggered", "until", "during") if getattr(n, f) is not None]
            if len(kept) > 1:
                out += [with_steps(case, substitute(steps, n, replace(n, **{f: None}))) for f in kept]
        elif isinstance(n, RX.Then) and len(n.phases) > 2:
            out += [with_steps(case, substitute(steps, n, replace(n, phases=n.phases[:k] + n.phases[k + 1:])))
                    for k in range(len(n.phases))]
        elif isinstance(n, KC.Block):
            out.append(with_steps(case, substitute(steps, n, n.body)))
        elif isinstance(n, ST.StrLit):
            out += [with_steps(case, substitute(steps, n, replace(n, value=v))) for v in shorter(n.value)]
        elif isinstance(n, ST.Template):
            out += [with_steps(case, substitute(steps, n, replace(n, post=v))) for v in shorter(n.post)]
            for k, h in enumerate(n.holes):             # the texts around a dropped hole join
                rest = n.holes[k + 1:]
                for value in ("", "0"):
                    post = n.post if rest else h.pre + value + n.post
                    holes = n.holes[:k] + ((replace(rest[0], pre=h.pre + value + rest[0].pre),) + rest[1:] if rest else ())
                    out.append(with_steps(case, substitute(steps, n, replace(n, holes=holes, post=post))))
        elif isinstance(n, ST.Hole):
            out += [with_steps(case, substitute(steps, n, replace(n, pre=v))) for v in shorter(n.pre)]
        elif isinstance(n, J.JsonRead) and n.entries:
            out += [with_steps(case, substitute(steps, n, replace(n, entries=n.entries[:k] + n.entries[k + 1:])))
                    for k in range(len(n.entries))]
            out += [with_steps(case, substitute(steps, n, replace(n, op="tryGet", path=e.key, entries=(), target=e.target)))
                    for e in n.entries if e.target is not None and e.count is None and e.key.isidentifier() and e.key.isascii()]
        elif isinstance(n, J.Entry):
            if n.default is not None or n.count is not None:
                out.append(with_steps(case, substitute(steps, n, replace(n, default=None, count=None))))
            if n.optional and n.default is None:
                out.append(with_steps(case, substitute(steps, n, replace(n, optional=False))))
            if len(n.entries) > 1:
                out += [with_steps(case, substitute(steps, n, replace(n, entries=n.entries[:k] + n.entries[k + 1:])))
                        for k in range(len(n.entries))]
        elif isinstance(n, RX.Blink) and n.off is not None:
            out.append(with_steps(case, substitute(steps, n, replace(n, off=None))))
    for block in blocks(steps):
        for s in block:
            for f in ("cond", "value"):                 # a read of JSON alone
                reads = [x for x in A.walk(getattr(s, f)) if isinstance(x, J.JsonRead)] if isinstance(getattr(s, f, None), A.Node) else []
                out += [with_steps(case, substitute(steps, s, J.JsonStmt(s.nid, x))) for x in reads]
            out.append(with_steps(case, substitute(steps, s, ())))
    stmts = statement_ids(steps)
    for n in A.walk(steps):
        if id(n) in stmts or isinstance(n, (F.Section, F.Arm, F.Default)):
            continue
        for f in dc_fields(n):
            v = getattr(n, f.name)
            kids = [v] if isinstance(v, A.Node) else [x for x in v if isinstance(x, A.Node)] if isinstance(v, tuple) else []
            for kid in kids:
                if id(kid) not in stmts:
                    out.append(with_steps(case, substitute(steps, n, kid)))
        a = ann.get(n.nid)
        if a is None or isinstance(n, (A.Lit, A.BoolLit)):
            continue
        if is_enum(a.type) and not isinstance(n, BT.EnumLit):
            nid += 1
            out.append(with_steps(case, substitute(steps, n, BT.EnumLit(nid, a.type.name, a.type.members[0][0]))))
        if is_temporal(a.type) and not (isinstance(n, TM.TimeLit) and n.value == 0):
            nid += 1
            out.append(with_steps(case, substitute(steps, n, TM.TimeLit(nid, a.type.name, 0))))
        if is_int(a.type) or is_bits(a.type):
            for v in (0, 1):
                nid += 1
                out.append(with_steps(case, substitute(steps, n, A.Lit(nid, v))))
        elif a.type == BOOL:
            for v in (False, True):
                nid += 1
                out.append(with_steps(case, substitute(steps, n, A.BoolLit(nid, v))))
    used = names_used(case)
    w = case.world_obj()
    used |= {f.name for f in w.fields()} | names(case) if w else set()      # its methods and handlers name them
    if isinstance(case.world, A.Node):
        out += world_candidates(case)
        used -= {f.name for f in case.fields if f.mode and not named_elsewhere(case, f)}
    for i, f in enumerate(case.fields):
        if f.mode and not isinstance(case.world, A.Node):
            continue
        try:
            t = parse(f.type)
        except ValueError:
            continue
        if f.name not in used:
            out.append(replace(case, fields=case.fields[:i] + case.fields[i + 1:]))
        if (is_int(t) or is_bits(t) or is_temporal(t) or t == BOOL) and isinstance(f.init, int):
            for v in (0,) if is_temporal(t) else (0, 1):
                if f.init != v and abs(f.init) > v:
                    fs = case.fields[:i] + (replace(f, init=v),) + case.fields[i + 1:]
                    out.append(replace(case, fields=fs))
    return out


def named_elsewhere(case, f):
    rest = replace(case, fields=tuple(x for x in case.fields if x is not f))
    return f.name in names(rest) or f.name in names_used(case)


def blocks(steps):
    """Every block of statements: the steps and the bodies of compound statements."""
    for step in steps:
        yield step
    for n in A.walk(steps):
        for f in dc_fields(n):
            if f.name in BLOCK_FIELDS:
                yield getattr(n, f.name)


def program(case):
    """Printed program of the case if the model accepts it (rules, a complete interpreter run, no known platform
    problem), else None."""
    try:
        cov = Coverage()
        run_case(case, check_case(case), cov)
        if any(f in K.BY_FEATURE for f in cov.dynamic):
            return None
        return B.Batch([case], len(case.steps)).program()
    except Exception:
        return None


def valid(case):
    return program(case) is not None


def reductions(case, accept=None):
    """Valid one-step reductions, smallest first, without duplicates (same printed program)."""
    seen = set()
    out = []
    base = size(case)
    whole = [pruned(case)] if accept is None and isinstance(case.world, A.Node) and base > PRUNE_ABOVE else []
    for c in whole + candidates(case):
        if size(c) >= base:
            continue
        key = (accept or program)(c)
        if key is None or key in seen:
            continue
        seen.add(key)
        out.append(c)
    out.sort(key=size)
    return out


def minimize(case, oracle, chunk=160, log=print, max_rounds=200, accept=None):
    """Greedy: in every round the smallest reduction the oracle confirms. `oracle(list of cases) -> list of bool`.
    `accept(case)`: printed program of a candidate the model accepts (default `program`); for L1 findings the
    candidate must keep the verdict of the model instead. Returns (minimal case, statistics)."""
    stats = {"rounds": 0, "tried": 0, "size_before": size(case), "statements_before": statements(case)}
    cur = case
    while stats["rounds"] < max_rounds:
        cands = reductions(cur, accept)
        found = None
        for i in range(0, len(cands), chunk):
            part = cands[i:i + chunk]
            stats["tried"] += len(part)
            res = oracle(part)
            ok = [c for c, r in zip(part, res) if r]
            if ok:
                found = min(ok, key=size)
                break
        stats["rounds"] += 1
        if found is None:
            break
        cur = found
        log(f"round {stats['rounds']}: size {size(cur):.0f}, {statements(cur)} statements, "
            f"{len(cands)} candidates")
    stats["size_after"] = size(cur)
    stats["statements_after"] = statements(cur)
    return cur, stats
