"""Metamorphic transformations as semantic hypotheses (ch. 5.1).

Every transformation has a source in the specification, states what it preserves, a precondition `applies` and the
transformation `apply`, hand-written `positive` cases (it applies and the result does not change) and `negative`
cases (just outside the precondition: `applies` is False and a forced `apply` changes the result). tests/test_e4.py
checks both with the interpreter.

A transformation starts as `experimental` and runs only on L0 (`python -m taktfuzz metamorphic`). It may go to L4
when L0_REQUIRED programs of its current version passed without a difference (store meta `transform_l0`). A
difference on L0 is an error of the interpreter or of the transformation, never of the compiler.

The transformed case has the fields of the original in the same order (T-CONST-FIELD adds fields at the end), so
the first columns of every snapshot are compared.
"""
import re
from dataclasses import fields as dc_fields, replace

from ..ast import flow as AF
from ..ast import scalars as A
from ..ast import strings as AS
from ..ast import bits as AB
from ..ast import bounds as AN
from ..ast import structs as AT
from ..ast import times as AM
from ..ast import reals as AR
from ..ast.rewrite import map_nodes, substitute
from ..ast.worlds import computed, names
from ..ast.types import ENUMS, INT, UINT, is_int, is_str, parse
from ..interpreter.scalars import Discard, observe, run_case
from ..rules.scalars import Reject, check_case

REF = "docs-web/src/content/docs/reference"
L0_REQUIRED = 2000

PURE = (A.Field, A.Lit, A.BoolLit, A.Neg, A.BitNot, A.Not, A.Binary, A.Compare, A.Logic, A.Convert, AT.Member,
        AT.Index, AT.Ternary, AR.RealLit, AR.Special, AR.RealProp, AS.StrLit, AS.StrProp, AS.StrMethod, AS.Interp,
        AS.Hole, AF.SwitchExpr, AF.Arm, AB.BitRange, AB.EnumLit, AB.HasFlag, AN.Chain, AN.InRange, AN.InList,
        AN.InArray, AN.IndexN, AN.ArrProp, AN.Saturate, AN.TypeConst, AM.TimeLit, AM.TimeProp, AM.MakeTime)
COMMUTATIVE = ("+", "*", "&", "|", "^")
FLIP = {"==": "==", "!=": "!=", "<": ">", ">": "<", "<=": ">=", ">=": "<="}
RESERVED = {"none", "true", "false", "this", "step", "obsI", "obsF", "obsD", "obsS", "obsT", "time", "tod", "date",
            "dt", "int", "uint", "byte", "sbyte", "short", "ushort", "bool", "float", "double", "string", "if", "else",
            "for", "foreach", "while", "return", "out", "ref", "type", "program", "struct", "interface", "on", "emit",
            "switch", "case", "default", "new", "do", "break", "nobreak", "continue", "in", "word", "dword", "enum",
            "once", "signal", "Cycle", "clock", "skew", "sub", "json", "utf8", "parse", "count", "encoding"} | set(ENUMS)


def pure(node, case):
    """No effects: also no property and no in port, their reads may run code (6.1, 6.3)."""
    code = computed(case)
    return all(isinstance(n, PURE) and not (isinstance(n, (A.Field, AT.Member)) and n.name in code) for n in A.walk(node))


def parents(steps):
    out = {}
    for n in A.walk(steps):
        for f in dc_fields(n):
            v = getattr(n, f.name)
            for kid in (v if isinstance(v, tuple) else (v,)):
                if isinstance(kid, A.Node):
                    out[id(kid)] = n
    return out


def named_as_text(code):
    """Words in the attributes of the nodes other than Field, such as the array an aggregate runs over (Elem.source)."""
    def words(v):
        if isinstance(v, str):
            yield from re.findall(r"\w+", v)
        elif isinstance(v, (tuple, list)):
            for x in v:
                yield from words(x)
    return {w for n in A.walk(code) if not isinstance(n, A.Field) for f in dc_fields(n) for w in words(getattr(n, f.name))}


def max_nid(case):
    return max((n.nid for n in A.walk(case.code())), default=0)


def steps_with(case, old, new):
    return case.with_code(substitute(case.code(), old, new))


def observations(case):
    """Snapshot rows of the case from the interpreter, or None when the model rejects it."""
    try:
        rows, _ = run_case(case, check_case(case))
        return rows
    except (Reject, Discard):
        return None


def same_observations(original, variant):
    from ..semantics.reals import same
    a, b = observations(original), observations(variant)
    if a is None or b is None:
        return False
    n = len(observe(original))
    return all(len(x) >= n and len(y) >= n and all(
        (u is None and v is None) or (u is not None and v is not None and same(u, v)) for u, v in zip(x[:n], y[:n]))
        for x, y in zip(a, b))


def same_kind(target, a, b):
    """Both branches have the type of the target, so the rules of the ?: intermediate (D-030, R3-04) do not apply;
    strings of any capacity, since the store truncates to the target in both forms (D-050)."""
    if is_str(target):
        return is_str(a) and is_str(b)
    return a == target and b == target


class Transformation:
    ID = ""
    VERSION = 1
    SOURCE = ""
    PRESERVES = ""

    def sites(self, case, ann):
        """Nodes (or the case itself) where the transformation could be tried."""
        return []

    def applies(self, case, ann, site, **kw):
        return False

    def apply(self, case, ann, site, **kw):
        raise NotImplementedError

    @property
    def key(self):
        return f"{self.ID}@{self.VERSION}"

    def transform(self, case, rng, times=1):
        """The case with up to `times` applications at random sites where the precondition holds, and the number of
        applications. A variant the model rejects or cannot predict (Discard: a value defined by the target would decide
        the control flow, for example after swapping the operands of &&) is dropped."""
        n = 0
        for _ in range(times):
            try:
                ann = check_case(case)
            except Reject:
                break
            sites = [s for s in self.sites(case, ann) if self.applies(case, ann, s)]
            if not sites:
                break
            new = self.apply(case, ann, rng.choice(sites))
            if observations(new) is None:
                continue                        # rejected, or a value defined by the target now decides a branch
            case, n = new, n + 1
        return case, n


# --- T-COMMUTE: a op b -> b op a for commutative operators, a < b -> b > a

class Commute(Transformation):
    ID = "T-COMMUTE"
    SOURCE = f"{REF}/vyrazy-operatori.md, vyrazy-operatori.md, vyrazy-operatori.md, S-ORD-01"
    PRESERVES = "the value of the expression; operands without effects, so the order of their evaluation is invisible"

    def sites(self, case, ann):
        return [n for n in A.walk(case.code()) if isinstance(n, (A.Binary, A.Compare, A.Logic))]

    def applies(self, case, ann, n, **kw):
        if isinstance(n, A.Binary):
            a = ann.get(n.nid)
            if n.op not in COMMUTATIVE or a is None or is_str(a.type):
                return False
        return pure(n.left, case) and pure(n.right, case)

    def apply(self, case, ann, n, **kw):
        op = FLIP[n.op] if isinstance(n, A.Compare) else n.op
        return steps_with(case, n, replace(n, op=op, left=n.right, right=n.left))


# --- T-IF-TERN: if (c) x = a; else x = b;  ->  x = c ? a : b;

class IfToTernary(Transformation):
    ID = "T-IF-TERN"
    SOURCE = f"{REF}/vyrazy-operatori.md, prikazy-rizeni.md, D-055"
    PRESERVES = "the stored value and every other place: only the chosen branch is evaluated in both forms"

    def sites(self, case, ann):
        return [n for n in A.walk(case.code()) if isinstance(n, A.If) and len(n.then) == 1 and len(n.els) == 1
                and isinstance(n.then[0], A.Assign) and isinstance(n.els[0], A.Assign)]

    def applies(self, case, ann, n, **kw):
        p, q = n.then[0], n.els[0]
        if not (isinstance(p.target, A.Field) and isinstance(q.target, A.Field) and p.target.name == q.target.name):
            return False
        t = ann[p.target.nid].type
        a, b, c = ann[p.value.nid], ann[q.value.nid], ann[n.cond.nid]
        if c.const is not None or (a.const is not None and b.const is not None):
            return False                                    # R-TERN-02: not modelled
        return same_kind(t, a.type, b.type)

    def apply(self, case, ann, n, **kw):
        p, q = n.then[0], n.els[0]
        nid = max_nid(case)
        return steps_with(case, n, A.Assign(n.nid, p.target, AT.Ternary(nid + 1, n.cond, p.value, q.value)))


# --- T-TERN-IF: x = c ? a : b;  ->  if (c) x = a; else x = b;

class TernaryToIf(Transformation):
    ID = "T-TERN-IF"
    SOURCE = f"{REF}/vyrazy-operatori.md, prikazy-rizeni.md, D-055"
    PRESERVES = "the stored value and every other place: only the chosen branch is evaluated in both forms"

    def sites(self, case, ann):
        return [n for n in A.walk(case.code()) if isinstance(n, A.Assign) and isinstance(n.value, AT.Ternary)]

    def applies(self, case, ann, n, **kw):
        if not isinstance(n.target, A.Field):
            return False                                    # S-ASG-01: the place would be evaluated after c
        return same_kind(ann[n.target.nid].type, ann[n.value.a.nid].type, ann[n.value.b.nid].type)

    def apply(self, case, ann, n, **kw):
        tern = n.value
        nid = max_nid(case)
        return steps_with(case, n, A.If(tern.nid, tern.cond, (A.Assign(n.nid, n.target, tern.a),),
                                        (A.Assign(nid + 1, n.target, tern.b),)))


# --- T-CONST-FIELD: a literal -> a new field initialized to the same value

class ConstToField(Transformation):
    ID = "T-CONST-FIELD"
    SOURCE = f"{REF}/cela-cisla.md, konverze.md, konstanty-a-staticke-podminky.md (R-LIT-01, R-LIT-02, S-CONST-01)"
    PRESERVES = "every value, when the literal keeps its own type in its context (no adaptation, no folding)"

    def sites(self, case, ann):
        return [n for n in A.walk(case.code()) if isinstance(n, A.Lit)]

    def applies(self, case, ann, n, **kw):
        par = parents(case.code()).get(id(n))
        own = ann[n.nid].type                               # R-LIT-01: int, or uint above int
        if isinstance(par, (A.Binary, A.Compare)):
            other = par.right if par.left is n else par.left
            o = ann[other.nid]
            if o.const is not None:
                return False                                # folding (S-CONST-01) would become a run-time operation
            if isinstance(par, A.Binary) and par.op in ("<<", ">>"):
                return par.right is n                       # a count: any integer type
            return o.type == own                            # R-LIT-02 would adapt the literal to the other type
        if isinstance(par, (A.Assign, A.Compound)) and par.value is n:
            target = ann[par.target.nid].type
            return target == own and not (isinstance(par, A.Compound) and par.op in ("<<", ">>"))
        return False

    def apply(self, case, ann, n, **kw):
        t = ann[n.nid].type
        names = {f.name for f in case.fields}
        k = 0
        while f"k{k}" in names:
            k += 1
        field = A.FieldDecl(f"k{k}", t.name, n.value)
        new = steps_with(case, n, A.Field(n.nid, f"k{k}"))
        return replace(new, fields=case.fields + (field,))


# --- T-RENAME: consistent renaming of the fields

class Rename(Transformation):
    ID = "T-RENAME"
    SOURCE = f"{REF}/klicova-slova-a-identifikatory.md, deklarace-a-inicializace.md (names and scopes)"
    PRESERVES = "everything: names are not observable; no shadowing, no collision with reserved or built-in names"

    def sites(self, case, ann):
        return [case]

    def mapping(self, case):
        """Every field except the fields of the world: its methods and handlers name them."""
        w = case.world_obj()
        fixed = {f.name for f in w.fields()} | names(case) if w else set()
        fixed |= named_as_text(case.code())
        return {f.name: f"r{i}_{f.name}" for i, f in enumerate(case.fields) if f.name not in fixed}

    def applies(self, case, ann, site, mapping=None):
        m = mapping or self.mapping(case)
        new = list(m.values())
        locals_ = {getattr(n, "name", None) for n in A.walk(case.code()) if not isinstance(n, A.Field)}
        return len(set(new)) == len(new) and not (set(new) & (RESERVED | locals_)) and \
            not (set(new) & ({f.name for f in case.fields} - set(m)))

    def apply(self, case, ann, site, mapping=None):
        m = mapping or self.mapping(case)
        code = map_nodes(case.code(), lambda n: A.Field(n.nid, m[n.name])
                         if isinstance(n, A.Field) and n.name in m else n)
        fields = tuple(replace(f, name=m.get(f.name, f.name)) for f in case.fields)
        return replace(case.with_code(code), fields=fields)


ALL = (Commute(), IfToTernary(), TernaryToIf(), ConstToField(), Rename())
BY_ID = {t.ID: t for t in ALL}


def ready_for_l4(store):
    """Transformations whose current version passed L0_REQUIRED programs on L0 without a difference."""
    counts = store.meta("transform_l0", {})
    return [t for t in ALL if counts.get(t.key, {}).get("programs", 0) >= L0_REQUIRED
            and counts.get(t.key, {}).get("differences", 0) == 0]


__all__ = ["ALL", "BY_ID", "Transformation", "same_observations", "observations", "ready_for_l4", "parse", "INT",
           "UINT", "is_int"]
