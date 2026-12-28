"""Mode Invalid (ch. 3.3): a valid case with one deliberately broken rule.

One node of a valid generated case is mutated (another leaf of any type, a dropped or added conversion, another
operator, a constant zero divisor, a literal out of range, a shift count over 31, another target, a condition of
another type, ...). The mutant is kept when the model rejects it with a TK code from a rule with a source in the
specification (not MODEL, not GAP-*); that code is the expectation: `takt check` must reject the case with it.
Rules that are rarely hit get preference (at most `per_rule` cases of one rule in a batch).
"""
import random
from dataclasses import replace

from ..ast import bits as AB
from ..ast import bounds as AN
from ..ast import calls as AC
from ..ast import reals as AR
from ..ast import flow as F
from ..ast import jsons as J
from ..ast import reactive as X
from ..ast import scalars as A
from ..ast import strings as AS
from ..ast import structs as AT
from ..ast import times as AM
from ..ast.rewrite import substitute
from ..rules.scalars import Reject, check_case
from ..minimizer.core import blocks, max_nid
from .broken import break_world, call_args
from .cases import make_case
from .unfiltered import BINARY, COMPARE, CONVERT, TIME_PROPS, Unfiltered


def model_verdict(case):
    """None when the model accepts the case, else (code, rule)."""
    try:
        check_case(case)
        return None
    except Reject as e:
        return e.code, e.rule
    except Exception as e:                      # the checker does not know the combination at all
        return "MODEL", f"MODEL-{type(e).__name__}"


def printable(case):
    """The printer can write the case (an unfiltered node in a context the printer does not know is skipped)."""
    from .. import batch as B
    try:
        B.Batch([case], len(case.steps)).program()
        return True
    except Exception:
        return False


def expected_reject(verdict):
    return verdict is not None and verdict[0].startswith("TK") and not verdict[1].startswith(("GAP-", "MODEL"))


PLACE_FIELDS = ("target", "base", "place", "recv")


def markers():
    """Argument markers `out x`, `out T x`, `ref x` and `&x`: syntax, not an expression. Wrapped in an operator or a
    conversion they print as text the parser rejects (`!out x`), so they only get another leaf."""
    from ..ast import cells as AC, refs as AR
    return AC.OutArg, AR.RefArg, AR.AddrOf


def place_ids(steps):
    """Nodes in a place position (target, base of a member or element, out/ref argument) and argument markers: a
    wrapped expression there would break two rules at once (the wrapper and the place) or the syntax, so they only
    get another leaf."""
    from dataclasses import fields as dc_fields
    out = set()
    mark = markers()
    for n in A.walk(steps):
        if isinstance(n, mark):
            out.add(id(n))
        for f in dc_fields(n):
            if f.name in PLACE_FIELDS and isinstance(getattr(n, f.name), A.Node):
                out.add(id(getattr(n, f.name)))
    return out


def mutations(n, u, stmt_ids, places=()):
    """Replacements for the node n (a list of nodes); u: an Unfiltered producer."""
    r = u.r
    out = []
    is_stmt = id(n) in stmt_ids
    if id(n) in places:
        return [u.leaf()]
    if not is_stmt:
        out += [u.leaf(), A.Convert(u.id(), r.choice(CONVERT), n), r.choice([A.Neg, A.BitNot, A.Not])(u.id(), n),
                A.Binary(u.id(), "*", A.Lit(u.id(), 100000), A.Lit(u.id(), 100000))]
    if isinstance(n, A.Convert):
        out.append(n.operand)
        out.append(A.Convert(n.nid, r.choice(CONVERT), n.operand))
    if isinstance(n, A.Binary):
        out.append(A.Binary(n.nid, r.choice(BINARY), n.left, n.right))
        if n.op in ("/", "%"):
            out.append(A.Binary(n.nid, n.op, n.left, A.Lit(u.id(), 0)))
        if n.op in ("<<", ">>"):
            out.append(A.Binary(n.nid, n.op, n.left, A.Lit(u.id(), r.choice([32, 33, 40]))))
    if isinstance(n, A.Compare):
        out.append(A.Compare(n.nid, r.choice(COMPARE), n.left, n.right))
    if isinstance(n, A.Logic):
        out.append(A.Logic(n.nid, n.op, n.left, u.leaf()))
    if isinstance(n, A.Lit):
        out.append(A.Lit(n.nid, r.choice([256, 65536, 2147483648, 4294967296])))
    if isinstance(n, (A.Assign, A.Compound)):
        out.append(replace(n, target=u.place()))
        if isinstance(n, A.Compound):
            out.append(A.Compound(n.nid, n.target, r.choice(BINARY), n.value))
    if isinstance(n, A.If):
        out.append(A.If(n.nid, u.leaf(), n.then, n.els))
    if isinstance(n, AT.Ternary):
        out.append(AT.Ternary(n.nid, u.leaf(), n.a, n.b))
        out.append(AT.Ternary(n.nid, n.cond, n.a, u.leaf()))
    out += flow_mutations(n, u, is_stmt)
    out += extra_mutations(n, u)
    out += json_mutations(n, u)
    out += reactive_mutations(n, u, is_stmt)
    if isinstance(n, AC.Call):
        out.append(call_args(n, u, r))
    return out


def reactive_mutations(n, u, is_stmt):
    """An interval that is not a positive constant, an operand of another type, a level for an event, a modifier in a
    wrong place, a direct source or a phase that is not allowed (block 3)."""
    r = u.r
    out = []

    def level():
        return A.Compare(u.id(), "<", A.Lit(u.id(), 1), A.Lit(u.id(), 2))

    def pulse():
        return X.Pulse(u.id(), u.time_literal())
    for f in ("interval", "on", "off"):
        if isinstance(n, X.STATEFUL) and getattr(n, f, None) is not None:
            out += [replace(n, **{f: AM.TimeLit(u.id(), "time", 0)}), replace(n, **{f: u.leaf()}),
                    replace(n, **{f: A.Neg(u.id(), getattr(n, f))})]
    for f in ("operand", "cond", "input", "source"):
        if isinstance(n, X.STATEFUL) and getattr(n, f, None) is not None:
            out.append(replace(n, **{f: u.leaf()}))
            if isinstance(n, X.NODES + (X.Control,)):
                out.append(replace(n, **{f: X.Control(u.id(), pulse(), None, level(), None)}))
    if isinstance(n, X.Repeat):
        out += [replace(n, count=u.number(r.choice([-1, -2147483648]))), replace(n, count=u.leaf()),
                replace(n, source=pulse())]
    elif isinstance(n, X.Then):
        k = r.randrange(len(n.phases))
        out += [replace(n, phases=with_item(n.phases, k, u.leaf())), replace(n, phases=n.phases + (level(),)),
                replace(n, phases=(X.Every(u.id(), AM.TimeLit(u.id(), "time", 5)),) + n.phases)]
    elif isinstance(n, X.Control):
        out += [replace(n, triggered=level(), during=None), replace(n, triggered=u.leaf(), during=None),
                replace(n, operand=level())]
        if n.triggered is not None:
            out.append(replace(n, during=level()))
        elif n.during is not None:
            out.append(replace(n, triggered=X.Sample(u.id(), "rising", level())))
    elif isinstance(n, X.On):
        out.append(replace(n, event=X.Repeat(u.id(), level(), A.Lit(u.id(), 2))))
    elif isinstance(n, X.Signal):
        out += [replace(n, value=u.leaf()), replace(n, value=X.Sample(u.id(), "rising", level()))]
    elif isinstance(n, X.CycleProp):
        out.append(replace(n, prop=r.choice(["Now", "Delta", "Count", "First", "first"])))
    elif not is_stmt and r.random() < 0.15:
        out += [X.Sample(u.id(), r.choice(["rising", "falling", "changed", "prev"]), n), X.Duration(u.id(), n)]
    return out


def json_mutations(n, u):
    """A template that is not one JSON value, a format or a type of a hole, a constant text over its target; a mapping that is
    empty, repeats a key or a target, a target that is not a place, a type without a JSON form, a wrong path (block 5)."""
    r = u.r
    out = []
    if isinstance(n, AS.Template):
        if n.mode == "json":
            out += [replace(n, post=n.post + r.choice([",", "}", "]", "1", " x", ":", '"'])),
                    replace(n, post=n.post[:-1] or "?", holes=n.holes)]
            texts = [h.pre for h in n.holes] + [n.post]
            whole = "".join(texts)
            if "1" in whole and not n.holes:
                out.append(replace(n, post=whole.replace("1", r.choice(["01", "1.", "+1", "'1'", "1 1"]), 1)))
        if n.holes:
            k = r.randrange(len(n.holes))
            h = n.holes[k]
            out += [replace(n, holes=with_item(n.holes, k, replace(h, **new))) for new in (
                {"fmt": r.choice(["D3", "F2", "", "D1"])}, {"expr": u.leaf()}, {"expr": u.time_literal(), "fmt": ""},
                {"expr": AR.RealLit(u.id(), "1.5"), "fmt": ""},
                {"pre": h.pre + r.choice(['"', "1", "x", ":", ","])})]
        else:
            out += [replace(n, mode="json"), replace(n, mode="json", post='{"k":[' + "1," * 130 + "1]}")]
    elif isinstance(n, (A.Assign, A.Compound)) and r.random() < 0.3:
        out.append(replace(n, value=AS.Template(u.id(), "json", (), r.choice(['["0123456789","0123456789","0123456789"]', "[1, 2]"]))))
    elif isinstance(n, J.JsonRead):
        if n.op == "parse":
            k = r.randrange(len(n.entries))
            e = n.entries[k]

            def with_entry(*new):
                return replace(n, entries=n.entries[:k] + new + n.entries[k + 1:])
            out += [replace(n, entries=()), with_entry(e, replace(e, nid=u.id())), with_entry(replace(e, key="k" * 256)),
                    with_entry(replace(e, entries=(), target=None, default=None, count=None))]
            if e.target is not None:
                out += [with_entry(e, J.Entry(u.id(), e.key + "2", False, e.target)), with_entry(replace(e, target=u.place(), count=None))]
        else:
            out.append(replace(n, target=u.place()))
        if n.op == "tryGet":
            out += [replace(n, path=p) for p in (r.choice(["", ".", "a.", ".a", "a..b", "[", "[-1]", "[a]", "*", "a[*]", "$.a", "a b",
                                                           "[?(@.a)]", '["a]', "a[1", "[1]b"]), n.path + r.choice(["]", ".", "[-1]", "[]"]))]
        out.append(replace(n, message=u.leaf()))
    elif isinstance(n, J.Entry) and n.default is not None:
        out.append(replace(n, default=u.leaf()))
    elif isinstance(n, J.Serialize):
        out.append(replace(n, value=u.place(0)))
    elif isinstance(n, J.JsonState):
        out.append(replace(n, prop="errorPosition" if n.prop == "error" else "error"))
    elif isinstance(n, AS.StrLit):
        out += [replace(n, value="x" * r.choice([255, 256, 300])), AS.Template(u.id(), "", (), "y" * r.choice([255, 256]))]
    return out


def with_item(items, k, new):
    return items[:k] + (new,) + items[k + 1:]


def extra_mutations(n, u):
    """One operand of another type, bounds reversed or outside, another number of indices (block 2)."""
    r = u.r
    out = []
    if isinstance(n, AN.Chain):
        k = r.randrange(len(n.operands))
        out.append(replace(n, operands=with_item(n.operands, k, u.leaf())))
    elif isinstance(n, AN.InRange):
        out += [replace(n, value=u.leaf()), replace(n, lo=u.leaf()), replace(n, hi=u.leaf()),
                replace(n, lo=A.Lit(u.id(), 7), hi=A.Lit(u.id(), 3))]
    elif isinstance(n, AN.InList):
        out += [replace(n, value=u.leaf()), replace(n, items=n.items + (u.leaf(),))]
    elif isinstance(n, AN.InArray):
        out += [replace(n, value=u.leaf()), replace(n, array=u.place())]
    elif isinstance(n, AN.IndexN):
        k = r.randrange(len(n.indices))
        out += [replace(n, indices=with_item(n.indices, k, u.number(r.choice([-9, 9])))),
                replace(n, indices=with_item(n.indices, k, u.leaf())), replace(n, indices=n.indices + (u.number(0),))]
    elif isinstance(n, AN.ArrProp):
        out.append(replace(n, base=u.place(0)))
        if n.dim is not None:
            out.append(replace(n, dim=r.choice([-1, 3, 7])))
    elif isinstance(n, AN.Saturate):
        out += [replace(n, x=u.leaf()), replace(n, y=u.leaf())]
    elif isinstance(n, AB.BitRange):
        out += [replace(n, hi=r.choice([32, 40])), replace(n, lo=n.hi + 1), replace(n, base=u.leaf())]
    elif isinstance(n, AB.HasFlag):
        out += [replace(n, value=u.leaf()), replace(n, mask=u.leaf())]
    elif isinstance(n, AB.FlagsCall):
        out += [replace(n, target=u.place()), replace(n, mask=u.leaf())]
    elif isinstance(n, AT.Index):
        out += [replace(n, index=u.number(r.choice([-9, 40]))), replace(n, index=u.leaf())]
    elif isinstance(n, AM.TimeProp):
        out += [replace(n, prop=r.choice(TIME_PROPS)), replace(n, operand=u.leaf())]
    elif isinstance(n, AM.MakeTime):
        k = r.randrange(len(n.args))
        out += [replace(n, args=with_item(n.args, k, u.number(r.choice([-1, 0, 32, 60, 1000, 10000])))),
                replace(n, args=with_item(n.args, k, u.leaf())), replace(n, args=n.args[:-1]),
                replace(n, args=n.args + (u.number(1), u.number(1)))]
        if n.type != "tod":
            out.append(replace(n, args=n.args[:1] + (u.number(4), u.number(31)) + n.args[3:]))
    elif isinstance(n, AM.TimeLit):
        out += [u.time_literal(), A.Binary(u.id(), "*", n, A.Lit(u.id(), 2147483647))]
    elif isinstance(n, A.Assign) and isinstance(n.target, AB.BitRange):
        out.append(replace(n, value=A.Lit(u.id(), 4294967295)))
    return out


def flow_mutations(n, u, is_stmt):
    """A condition of another type, a jump outside its construct, a section or an arm broken in one place."""
    r = u.r
    out = []
    if isinstance(n, F.LOOPS):
        if n.cond is not None:
            out.append(replace(n, cond=u.leaf()))
    elif isinstance(n, F.Switch):
        k = r.randrange(len(n.sections))
        sec = n.sections[k]

        def with_section(new, more=()):
            return replace(n, sections=n.sections[:k] + (new,) + more + n.sections[k + 1:])
        lab = r.choice(sec.labels)
        out += [replace(n, selector=u.leaf()),
                with_section(replace(sec, body=sec.body[:-1])),                             # a reachable end
                with_section(replace(sec, body=sec.body[:-1] + (F.NoBreak(u.id()),))),      # last section: TK4026
                with_section(replace(sec, body=(F.NoBreak(u.id()),) + sec.body)),
                with_section(replace(sec, labels=sec.labels + (replace(lab, nid=u.id()),))),
                with_section(replace(sec, labels=(u.leaf(),)))]
    elif isinstance(n, F.SwitchExpr):
        k = r.randrange(len(n.arms))
        arm = n.arms[k]

        def with_arm(*new):
            return replace(n, arms=n.arms[:k] + new + n.arms[k + 1:])
        out += [replace(n, selector=u.leaf()), with_arm(), with_arm(replace(arm, value=u.leaf())),
                with_arm(arm, replace(arm, nid=u.id()))]
        if arm.label is not None:
            out.append(with_arm(replace(arm, label=u.leaf())))
    elif is_stmt and r.random() < 0.3:
        out.append(r.choice([F.Break, F.Continue, F.NoBreak])(n.nid))
    return out


def mutate(case, rng, tries=40):
    """(mutant, {"verdict": (code, rule), "nid": id of the new node}) with one broken rule, or None."""
    nodes = list(A.walk(case.code()))
    if not nodes:
        return None
    stmt_ids = {id(s) for b in blocks(case.code()) for s in b}
    places = place_ids(case.code())
    special = [n for n in nodes if isinstance(n, (AS.Template, J.JsonRead, J.Entry, J.Serialize, J.JsonState))]
    u = Unfiltered(rng, case, max_nid(case))
    for _ in range(tries):
        if isinstance(case.world, A.Node) and rng.random() < 0.6:
            broken = break_world(case, u)
            if broken is not None:
                v = model_verdict(broken[0])
                if expected_reject(v) and printable(broken[0]):
                    return broken[0], {"verdict": v, "nid": broken[1] or 0}
            continue
        if special and rng.random() < 0.5:                  # few among the nodes, but with many rules of their own
            n = rng.choice(special)
            options = json_mutations(n, u)
        else:
            n = rng.choice(nodes)
            options = mutations(n, u, stmt_ids, places)
        if not options:
            continue
        new = rng.choice(options)
        mutant = case.with_code(substitute(case.code(), n, new))
        v = model_verdict(mutant)
        if expected_reject(v) and printable(mutant):
            return mutant, {"verdict": v, "nid": new.nid}
    return None


def make_invalid(seed, cases=40, steps=3, per_rule=4):
    """[(case, info)] for one batch."""
    rng = random.Random(seed)
    out, per = [], {}
    attempts = 0
    while len(out) < cases and attempts < cases * 20:
        attempts += 1
        base = make_case(rng, rng.choice([None, None, 1, 2, 3, 4, 9, 9, 10, 10, 11, 11, 12, 14, 14, 14, 14, 15, 15, 15, 15]), steps=steps)
        m = mutate(base, rng)
        if m is None:
            continue
        rule = m[1]["verdict"][1]
        if per.get(rule, 0) >= per_rule:
            continue
        per[rule] = per.get(rule, 0) + 1
        out.append(m)
    return out


__all__ = ["make_invalid", "mutate", "model_verdict", "expected_reject", "max_nid"]
