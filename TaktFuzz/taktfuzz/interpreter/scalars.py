"""Reference interpreter with dynamic coverage and taint (data and control dependence).

Core of the interpreter and the evaluation of fragment 1 (integers, bool) and of the operators of fragment 2 on
float and double. Other fragments add their nodes through the tables `EVAL`, `EXEC` and `LOCATE`.

Every scalar value travels with its taint: the set of node ids it was computed from. A write inside a branch also
carries the taint of all enclosing conditions (`pc`). When a branch is skipped, the fields it could write receive the
taint of the condition (approximation of implicit flow through a branch that did not run, ch. 8.1).

Storage: a holder (dict or list) maps keys to slots. A scalar slot is a tuple (value, taint); a struct, an array or an
instance is an object with its own holder. `Loc(holder, key)` is a place.
"""
import math

from ..ast import scalars as A
from ..ast import priority
from ..ast.types import (BOOL, DOUBLE, FLOAT, INT, UINT, is_bits, is_date, is_enum, is_int, is_num, is_real,
                         is_scalar, is_str, is_temporal, is_tracked, parse)
from ..coverage.core import Coverage
from ..coverage.patterns import has_effects
from ..semantics import reals as SR
from ..semantics import scalars as S
from ..semantics import strings as SS
from ..ast.jsons import STATE

BITWISE = ("&", "|", "^", "<<", ">>")

TD = S.TARGET_DEFINED
EMPTY = frozenset()

EVAL = {}       # node class -> function(interp, node) -> (value, taint)
EXEC = {}       # node class -> function(interp, stmt)
STORE = {}      # class of the target of a simple assignment that is not an ordinary place -> function(interp, stmt)
LOCATE = {}     # node class -> function(interp, place node) -> (Loc, taint of the address)


class Discard(Exception):
    """A value defined by the target decides the control flow or an address: the case cannot be predicted."""


class Loc:
    __slots__ = ("holder", "key")

    def __init__(self, holder, key):
        self.holder, self.key = holder, key

    def get(self):
        return self.holder[self.key]

    def set(self, slot):
        self.holder[self.key] = slot

    def same(self, other):
        return self.holder is other.holder and self.key == other.key


class Frame:
    def __init__(self, this=None):
        self.this = this            # instance whose method runs, or None for a step of the case
        self.scopes = [{}]          # name -> Loc
        self.loops = 0              # running loops of this call


def initial(t, init):
    """Slot of a field of scalar type t from its declaration."""
    if is_real(t):
        return (SR.real(SR.literal_value(str(init)), t), EMPTY)
    if is_str(t):
        return (SS.store(str(init or ""), t.cap, t.tracked), EMPTY)     # S-TRK-01: a long initializer is a loss
    return (init, EMPTY)


class Interpreter:
    def __init__(self, case, ann, coverage=None, trace=False):
        self.case, self.ann = case, ann
        self.world = case.world_obj()
        self.cov = coverage if coverage is not None else Coverage()
        self.features = {}              # nid -> features of that node seen during the run
        self.trace = [] if trace else None
        self.pc = [EMPTY]
        self.pending = 0                # levels of left operands waiting while a right one runs (double: 2)
        self.looping = self.iterations = 0      # depth of the running loops, iterations of the outermost one
        self.returned = False           # the current step ended by return
        self.state = {}                 # fields of the case: name -> slot
        self.cycle = 0                  # number of the running cycle, 0: startup
        from .reactive import Clock
        self.clock = Clock()
        self.frames = [Frame()]
        for f in case.fields:
            self.state[f.name] = self.make_field(f)
        self.handlers = []
        if self.world is not None:
            self.world.bind(self)

    def rebind(self):
        """After the state was replaced by a copy (generator trials)."""
        if self.world is not None:
            self.world.rebind(self)

    def make_field(self, f):
        t = parse(f.type)
        if is_scalar(t):
            return initial(t, f.init)
        return self.world_value(f, t)

    def world_value(self, f, t):
        from . import values
        return values.make(self, t, f.init)

    # --- bookkeeping

    def feat(self, node, name):
        self.cov.dynamic[name] += 1
        self.features.setdefault(node.nid, set()).add(name)

    def step(self, node, rule):
        if self.trace is not None:
            self.trace.append((node.nid, rule))

    def type_of(self, node):
        return self.ann[node.nid].type

    @property
    def frame(self):
        return self.frames[-1]

    # --- places

    def lookup(self, name, node=None):
        f = self.frame
        for scope in reversed(f.scopes):
            if name in scope:
                return scope[name]
        if f.this is not None and name in f.this.slots:
            return f.this.member(name)
        if node is not None and self.world is not None:
            p = self.world.prop(None if f.this is None else f.this.type, name)
            if p is not None:
                from .calls import PropLoc
                return PropLoc(self, node, f.this, p)
        return Loc(self.state, name)

    def member(self, node, obj, name):
        """The place of a member or a property of an instance or a struct."""
        if name not in obj.slots:
            from .calls import PropLoc
            return PropLoc(self, node, obj, self.world.prop(obj.type, name))
        return obj.member(name)

    def locate(self, n):
        """(Loc, taint of the address) of a place."""
        if isinstance(n, A.Field):
            return self.lookup(n.name, n), EMPTY
        return LOCATE[type(n)](self, n)

    def declare(self, name, loc):
        self.frame.scopes[-1][name] = loc

    # --- conversions

    def coerce(self, node, v, t):
        """S-INT-01, S-REAL-02: the value of `node` converted implicitly to the type t."""
        if v is TD:
            return TD
        src = self.type_of(node)
        if is_real(t):
            a = self.ann[node.nid]
            if is_real(src) and a.literal is not None and a.const is not None and v == a.const:
                if t.name == "double":
                    self.step(node, "S-REAL-02")
                    self.feat(node, "Literal:double")
                return SR.real_const(a.const, a.literal, t)
            return SR.real(v, t)
        if is_int(t) or is_bits(t):
            return S.conv(v, t)
        return v

    # --- expressions: (value, taint)

    def eval(self, n):
        for child, side in priority.operands(n):
            if priority.level(child) < priority.PRIMARY and priority.bare(n, child, side):
                self.feat(n, f"Bare:{priority.level(n)}:{priority.level(child)}:{side}")
        if isinstance(n, A.Field):
            loc, _ = self.locate(n)
            slot = loc.get()
            t = self.type_of(n)
            self.feat(n, f"Read:{t}")
            if isinstance(slot, tuple):
                v, taint = slot
                return v, taint | {n.nid}
            return slot, frozenset({n.nid})
        if isinstance(n, (A.Lit, A.BoolLit)):
            self.feat(n, f"Lit:{self.type_of(n)}")
            if getattr(n, "radix", ""):
                self.feat(n, f"Lit:radix:{n.radix}")
            return self.ann[n.nid].const, frozenset({n.nid})
        if isinstance(n, A.Neg):
            t = self.type_of(n)
            v, taint = self.eval(n.operand)
            self.step(n, "S-INT-01")
            self.feat(n, f"Neg:{t}")
            if v is TD:
                return TD, taint | {n.nid}
            return (-v if is_real(t) else S.neg(v, t)), taint | {n.nid}
        if isinstance(n, A.BitNot):
            t = self.type_of(n)
            v, taint = self.eval(n.operand)
            self.step(n, "S-BIT-01")
            self.feat(n, f"BitNot:{t}")
            v = self.in_width(n, n.operand, v)
            return (TD if v is TD else S.bitnot(v, t)), taint | {n.nid}
        if isinstance(n, A.Not):
            v, taint = self.eval(n.operand)
            self.feat(n, "Not")
            self.text_operand(n, n.operand)
            return (TD if v is TD else int(not v)), taint | {n.nid}
        if isinstance(n, A.Convert):
            return self.convert(n)
        if isinstance(n, A.Binary):
            t = self.type_of(n)
            self.risks(n)
            x, tx = self.eval(n.left)
            y, ty = self.eval_right(n)                              # S-ORD-01
            taint = tx | ty | {n.nid}
            if is_temporal(t):
                from . import times
                return times.binary(self, n, x, y), taint
            if is_str(t):
                self.step(n, "S-STR-01")
                self.feat(n, "Binary:+:string")
                r = TD if TD in (x, y) else SS.join(x, y)
                if r is not TD and len(x + y) > 255:
                    self.feat(n, "Binary:+:string:truncated")
                if SS.lost(r):
                    self.step(n, "S-TRK-03")
                    self.feat(n, "Binary:+:string:lost")
                return r, taint
            if is_real(t):
                x, y = self.coerce(n.left, x, t), self.coerce(n.right, y, t)
                r = TD if TD in (x, y) else SR.binary(n.op, x, y, t)
                if r is None:
                    r = TD
                    self.step(n, "S-RDIV-0")
                    self.feat(n, f"Binary:{n.op}:{t}:target-defined")
                else:
                    self.step(n, "S-REAL-01")
                    if r is not TD and not math.isfinite(r):
                        self.feat(n, f"Binary:{n.op}:{t}:{'nan' if math.isnan(r) else 'inf'}")
                self.feat(n, f"Binary:{n.op}:{t}")
                return r, taint
            if n.op in BITWISE:
                x = self.in_width(n, n.left, x)
                if n.op not in ("<<", ">>"):
                    y = self.in_width(n, n.right, y)
            r = TD if TD in (x, y) else S.binary(n.op, x, y, t)
            if is_bits(t) and r is not TD:
                self.step(n, "S-BITS-01")
                if not (self.fits(n.left, x, t) and self.fits(n.right, y, t)):
                    self.step(n, "S-BITS-02")
                    self.feat(n, f"Binary:{n.op}:{t}:masked-constant")
                r = S.wrap(r, t)
            self.step(n, S.rule_of_binary(n.op, r))
            self.feat(n, f"Binary:{n.op}:{t}")
            if t == UINT and TD not in (x, y) and max(x, y) >= 2**31:
                self.feat(n, f"Binary:{n.op}:{t}:high")
            if TD not in (x, y) and S.div_overflow(n.op, x, y, t):
                self.feat(n, S.PLATFORM_DIV_OVF)
            if r is TD:
                self.feat(n, f"Binary:{n.op}:{t}:target-defined")
            elif is_int(t) and not t.fits(r):
                self.feat(n, f"Binary:{n.op}:{t}:wide")
            return r, taint
        if isinstance(n, A.Compare):
            self.risks(n)
            x, tx = self.eval(n.left)
            y, ty = self.eval_right(n)
            ct = self._compare_type(n)
            if TD in (x, y):
                r = TD
            else:
                r, _ = self.compared(n.op, n.left, x, n.right, y)
                if is_real(ct):
                    self.step(n, "S-REAL-03")
                    if math.isnan(x) or math.isnan(y):
                        self.feat(n, f"Compare:{n.op}:{ct}:nan")
                elif is_str(ct):
                    self.step(n, "S-STR-04")
                elif is_enum(ct):
                    self.step(n, "S-ENUM-01")
                elif is_temporal(ct):
                    self.step(n, "S-TIME-04")
            self.step(n, "S-CMP-01")
            self.feat(n, f"Compare:{n.op}:{ct}")
            self.text_operand(n, n.left, n.right)
            if TD not in (x, y) and n.op in ("<", "<=", ">", ">=") and x == y:
                self.feat(n, f"Compare:{n.op}:{ct}:eq")
            if ct == UINT and TD not in (x, y) and max(x, y) >= 2**31:
                self.feat(n, f"Compare:{n.op}:{ct}:high")
            return r, tx | ty | {n.nid}
        if isinstance(n, A.Logic):
            x, tx = self.eval(n.left)
            if x is TD:
                raise Discard("target-defined value decides && / ||")
            self.step(n, "S-LOG-01")
            if n.op in ("&", "|"):                                  # eager: the right side always runs
                y, ty = self.eval(n.right)
                if y is TD:
                    raise Discard("target-defined value in & / |")
                self.feat(n, f"Logic:{n.op}:eager")
                self.text_operand(n, n.left, n.right)
                return int(bool(x) and bool(y)) if n.op == "&" else int(bool(x) or bool(y)), tx | ty | {n.nid}
            if (n.op == "&&" and not x) or (n.op == "||" and x):
                self.feat(n, f"Logic:{n.op}:short")
                return x, tx | {n.nid}
            self.pc.append(self.pc[-1] | tx)                        # the right side runs only because of the left
            try:
                y, ty = self.eval(n.right)
            finally:
                self.pc.pop()
            self.feat(n, f"Logic:{n.op}:full")
            return y, tx | ty | {n.nid}
        if type(n) in EVAL:
            return EVAL[type(n)](self, n)
        if type(n) in LOCATE:
            return self.read_place(n)
        raise TypeError(type(n).__name__)

    def read_place(self, n):
        """A place other than a name read as a value."""
        loc, at = self.locate(n)
        slot = loc.get()
        self.feat(n, f"Read:{type(n).__name__}:{self.type_of(n)}")
        if isinstance(slot, tuple):
            return slot[0], slot[1] | at | {n.nid}
        return slot, at | {n.nid}

    def fits(self, n, v, t):
        return not is_int(self.type_of(n)) or t.fits(v)

    def compared(self, op, left, x, right, y):
        """(0 or 1, common type) of two values of expressions compared by S-CMP-01."""
        return self.compare_as(op, left, x, self.ann[right.nid], y, right)

    def compare_as(self, op, left, x, b, y, right=None):
        """The same; the right operand is known by its annotation only (an element of an array)."""
        a = self.ann[left.nid]
        t = self.meet(a, b)
        if is_real(t):
            x = self.coerce(left, x, t)
            y = self.coerce(right, y, t) if right is not None else SR.real(y, t)
        if is_bits(t) and any(is_int(s.type) and not s.type.fits(v) for s, v in ((a, x), (b, y))):
            raise Discard("a narrow intermediate outside its type compared with bits")
        return int(S.compare(op, x, y, t)), t

    def text_operand(self, n, *operands):
        """N-023: a bool read from a text is an operand of an operator that works with all its bits."""
        if any(isinstance(x, A.Convert) and self.type_of(x) == BOOL and is_str(self.type_of(x.operand)) for x in operands):
            self.feat(n, f"Convert:text:bool:{n.op if hasattr(n, 'op') else '!'}")

    def convert(self, n):
        t = self.type_of(n)
        inner = n.operand
        if isinstance(inner, A.Convert) and is_str(self.type_of(inner)) and self.type_of(inner.operand) == t \
                and (is_int(t) or is_enum(t) or t == BOOL):         # there and back, also where the text is not known
            v, taint = self.eval(inner.operand)
            self.step(n, "S-CONV-02")
            self.feat(n, f"Convert:text:{t}")
            return (S.conv(v, t) if v is not TD and is_int(t) else v), taint | {n.nid, inner.nid}
        v, taint = self.eval(n.operand)
        src = self.type_of(n.operand)
        taint = taint | {n.nid}
        self.feat(n, f"Convert:{src}->{t}")
        if is_str(src) or is_str(t):
            return self.convert_text(n, v, src, t), taint
        if is_temporal(src) or is_temporal(t):
            from . import times
            return times.convert(self, n, v), taint
        if is_enum(src) or is_enum(t):
            self.step(n, "S-ENUM-01")
        if t == BOOL or v is TD:
            return v, taint
        if is_real(t):
            self.step(n, "S-RCONV-02")
            if src == UINT and v >= 2**31:
                self.feat(n, f"Convert:{src}->{t}:high")
            return self.coerce(n.operand, v, t), taint
        if is_real(src):
            q = SR.truncate(v)
            lo, hi = (0, 2**32 - 1) if t == UINT else (-2**31, 2**31 - 1)
            self.step(n, "S-RCONV-01")
            if q is None or not lo <= q <= hi:
                self.feat(n, f"Convert:{src}->{t}:target-defined")
                return TD, taint
            r = S.wrap(q, t)
            if r != q:
                self.feat(n, f"Convert:{src}->{t}:wrapped")
            return r, taint
        self.step(n, "S-INT-03")
        if src == UINT and v >= 2**31:
            self.feat(n, f"Convert:{src}->{t}:high")
        r = S.wrap(v, t)
        if r != v:
            self.feat(n, f"Convert:{src}->{t}:wrapped")
        return r, taint

    def json_branch(self, n):
        """n is ?: or switch with a JSON text in a branch (known.py, N-014)."""
        from ..rules.jsons import branches, is_json
        return len(branches(n)) > 1 and any(is_json(x) for x in branches(n))

    def convert_text(self, n, v, src, t):
        """S-CONV-01, S-CONV-02 (X27)"""
        if v is TD:
            return TD
        if is_str(src) and is_str(t):
            self.step(n, "S-CONV-01")
            if SS.lost(v):
                self.feat(n, "Convert:text:lost")
            if isinstance(v, SS.JsonText):
                self.feat(n, "Convert:text:json")
            return v
        if is_str(t):
            r = SS.to_text(S.conv(v, src) if is_int(src) else v, src)
            self.step(n, "S-CONV-01")
        else:
            r = SS.from_text(v, t)
            self.step(n, "S-CONV-02")
        if r is None:
            self.feat(n, f"Convert:{src}->{t}:target-defined")
            return TD
        return r

    def eval_right(self, n):
        """The right operand while the left one waits on the stack (an approximation of the D-056 depth)."""
        w = 2 if self.type_of(n.left) == DOUBLE else 1
        self.pending += w
        try:
            return self.eval(n.right)
        finally:
            self.pending -= w

    def risks(self, n):
        """Risk patterns of a binary operation or comparison (coverage/patterns.py)."""
        if has_effects(n.right):
            self.feat(n, "Risk:right-effects")
            if isinstance(n, A.Binary) and n.op in BITWISE:
                lt = self.type_of(n.left)
                if is_int(lt) and lt.bits < 32:
                    self.feat(n, "Risk:narrow-left-before-effects")

    def in_width(self, op_node, operand, v):
        """S-BIT-02 (D-098)"""
        t = self.type_of(operand)
        if v is TD or not is_int(t):
            return v
        r = S.in_width(v, t)
        if r != v:
            self.step(op_node, "S-BIT-02")
            self.feat(op_node, f"InWidth:{t}")
            if getattr(op_node, "op", None) in ("<<", ">>"):
                self.feat(op_node, "Risk:narrow-shift-wide")
        return r

    def _compare_type(self, n):
        return self.meet(self.ann[n.left.nid], self.ann[n.right.nid])

    def meet(self, a, b):
        """The type in which two compared operands meet."""
        if a.type == BOOL or is_str(a.type) or is_enum(a.type):
            return a.type
        if is_temporal(a.type):
            from ..rules.times import meet
            return meet(a.type, b.type)
        from ..rules.scalars import common
        return common(a, b)

    def cond(self, n):
        """A condition: its value decides the control flow."""
        c, taint = self.eval(n)
        if c is TD:
            raise Discard("target-defined value decides a branch")
        return c, taint

    # --- statements

    def store(self, node, loc, t, value, taint):
        """Write a value of the target type's family to a place: integers narrow (S-INT-02), strings truncate."""
        if value is not TD and (is_int(t) or is_bits(t)):
            r = S.wrap(value, t)
            self.step(node, "S-INT-02")
            if r != value:
                self.feat(node, f"Store:{t}:wrapped")
            value = r
        elif value is not TD and is_str(t):
            r = SS.store(value, t.cap, t.tracked)
            self.step(node, "S-STR-02")
            if isinstance(value, SS.JsonText):
                self.step(node, "S-TPL-04")
                self.feat(node, "Json:store:" + ("emptied" if len(value) > t.cap else "whole"))
            if r != value:
                self.feat(node, f"Store:{t}:truncated")
            if t.tracked:
                self.step(node, "S-TRK-01")
                if SS.lost(r):
                    self.feat(node, "Store:tracked:" + ("cut" if len(value) > t.cap else "carried"))
            elif SS.lost(value):
                self.feat(node, "Store:plain:dropped")
            value = r
        elif value is not TD and is_real(t) and not math.isfinite(value):
            self.feat(node, f"Store:{t}:{'nan' if math.isnan(value) else 'inf'}")
        self.feat(node, f"Store:{t}")
        if isinstance(value, tuple) or not is_scalar(t):
            from . import values
            self.step(node, "S-STRUCT-01")
            values.assign(loc, value)                               # copied into the target's memory (S-STRUCT-01)
            values.retaint(loc.get(), taint | self.pc[-1] | {node.nid})
            return
        loc.set((value, taint | self.pc[-1] | {node.nid}))

    def assign(self, s):
        if type(s.target) in STORE:
            STORE[type(s.target)](self, s)
        else:
            self.store_value(s)

    def unmarked_cut(self, node, x, v, t):
        """(string)number cut by a tracked target of an assignment, a local or a return (N-015)."""
        if is_tracked(t) and isinstance(x, A.Convert) and not is_str(self.type_of(x.operand)) and v is not TD and len(v) > t.cap:
            self.feat(node, "String:number-cut:tracked")

    def store_value(self, s):
        self.step(s, "S-ASG-01")
        loc, at = self.locate(s.target)                             # target before the value (S-ASG-01)
        tt = self.type_of(s.target)
        v, taint = self.eval(s.value)
        if is_num(tt) or is_bits(tt):
            if self.type_of(s.value) != tt:
                self.feat(s, f"Implicit:{self.type_of(s.value)}->{tt}")
            v = self.coerce(s.value, v, tt) if is_real(tt) else v
        if is_str(tt) and type(s.target).__name__ == "Index" and type(s.value).__name__ == "Index" \
                and not has_effects(s.value) and self.locate(s.value)[0].same(loc):
            self.feat(s, "Risk:self-copy")
        self.unmarked_cut(s, s.value, v, tt)
        self.store(s, loc, tt, v, taint | at)

    def exec(self, s):
        if isinstance(s, A.Assign):
            self.assign(s)
        elif isinstance(s, A.Compound):
            self.step(s, "S-ASG-02")
            loc, at = self.locate(s.target)
            tt = self.type_of(s.target)
            old, t_old = loc.get()                                  # read once, before the right side
            if type(loc).__name__ == "PropLoc":
                self.step(s, "S-PROP-03")
                self.feat(s, "Prop:compound")
            self.feat(s.target, f"Read:{tt}")
            t_old = t_old | {s.target.nid}
            v, taint = self.eval(s.value)
            if is_str(tt):
                if isinstance(s.value, A.Field) and self.locate(s.value)[0].same(loc):
                    self.feat(s, "Risk:self-append" + (":tracked" if tt.tracked else ""))
                self.step(s, "S-STR-03")
                r = TD if TD in (old, v) else SS.append(old, v, tt.cap)
                self.feat(s, f"Compound:+:{tt}")
                if v is not TD and old is not TD and self.json_branch(s.value) and not isinstance(v, SS.JsonText) \
                        and len(old) < tt.cap < len(old) + len(v):     # a full target takes nothing either way
                    self.feat(s, "Json:append:plain-cut")              # N-014
                if isinstance(v, SS.JsonText):
                    self.step(s, "S-TPL-04")
                    self.feat(s, "Json:append:" + ("skipped" if len(old) + len(v) > tt.cap else "whole"))
                if tt.tracked:
                    self.step(s, "S-TRK-02")
                self.store(s, loc, tt, r, t_old | taint | at)
                return
            if is_temporal(tt):
                from . import times
                self.store(s, loc, tt, times.compound(self, s, old, v), t_old | taint | at)
                return
            t = self.compound_type(s)
            if is_real(t):
                old, v = SR.real(old, t) if old is not TD else TD, self.coerce(s.value, v, t)
                r = TD if TD in (old, v) else SR.binary(s.op, old, v, t)
                if r is None:
                    r = TD
                    self.step(s, "S-RDIV-0")
                if r is not TD and t != tt:
                    r = SR.real(r, tt)
            else:
                if s.op in ("&", "|", "^"):
                    v = self.in_width(s, s.value, v)
                r = TD if TD in (old, v) else S.binary(s.op, old, v, t)
                if TD not in (old, v) and S.div_overflow(s.op, old, v, t):
                    self.feat(s, S.PLATFORM_DIV_OVF)
            self.feat(s, f"Compound:{s.op}:{t}")
            if r is TD:
                self.feat(s, f"Compound:{s.op}:{t}:target-defined")
            self.store(s, loc, tt, r, t_old | taint | at)
        elif isinstance(s, A.If):
            c, taint = self.cond(s.cond)
            branch, other = (s.then, s.els) if c else (s.els, s.then)
            self.feat(s, f"If:{'then' if c else 'else'}")
            ctrl = self.pc[-1] | taint | {s.nid}
            self.pc.append(ctrl)
            try:
                self.block(branch)
            finally:
                self.pc.pop()
            self.skipped(other, branch, ctrl)
        elif type(s) in EXEC:
            EXEC[type(s)](self, s)
        else:
            raise TypeError(type(s).__name__)

    def skipped(self, other, ran, ctrl):
        """Fields the skipped branch could write get the taint of the condition (ch. 8.1)."""
        for name in A.written_fields(other) - A.written_fields(ran):
            if name in self.state:
                from . import values
                values.retaint_place(Loc(self.state, name), ctrl)

    def under(self, node, run, *args):
        """Runs `run(*args)`; what it stores, it stores because of `node` (a loop, a block, a bound reference)."""
        self.pc.append(self.pc[-1] | {node.nid})
        try:
            return run(*args)
        finally:
            self.pc.pop()

    def block(self, stmts):
        self.frame.scopes.append({})
        try:
            for x in stmts:
                self.exec(x)
        finally:
            self.frame.scopes.pop()

    def compound_type(self, s):
        tt = self.type_of(s.target)
        if s.op in ("<<", ">>"):
            return tt
        from ..rules.scalars import Ann, common
        return tt if is_enum(tt) else common(Ann(tt), self.ann[s.value.nid], s.op in ("&", "|", "^"))

    # --- running a case

    def run_step(self, k):
        self.returned = self.method(self.case.steps[k])

    def method(self, body):
        """The body of a void method of the case: return ends it. True when it did."""
        from . import calls
        self.state.pop(STATE, None)             # other cases read JSON between the methods of this one
        try:
            self.block(body)
        except calls.Returning as r:
            calls.cut_short(self, None, body, r.slot)
            return True
        return False

    def tick(self, k):
        """One of the blocks that run in every cycle, or at startup."""
        if self.case.ticks:
            if self.trace is not None:
                self.trace.append((None, "S-PHASE-01"))
            for n in A.walk(self.case.ticks[k]):
                if isinstance(n, A.Field):
                    self.feat(n, "Phase:" + ("startup", "begin", "body", "end")[k])
            self.method(self.case.ticks[k])

    def snapshot(self, columns=None):
        """Observed values of the columns (default: all scalar fields); marks the features behind them observable."""
        from . import values
        values_, observed = [], set()
        for path, t in (columns if columns is not None else observe(self.case)):
            slot = values.read(self, path)
            v, taint = slot
            values_.append(v)
            if v is not TD:
                observed |= taint
        for nid in observed:
            for name in self.features.get(nid, ()):
                self.cov.observable[name] += 1
        return values_


def observe(case):
    """Observed columns of a case: [(path, scalar type)]; a path is a tuple of member names and indices."""
    from . import values
    return values.columns(case)


def observed_value(v, t):
    """The value that the batch program writes to its result row for a column of type t."""
    if v is TD:
        return None
    if t == BOOL:
        return int(bool(v))
    if is_int(t) or is_bits(t) or is_enum(t):
        return S.s32(v)
    if is_date(t):
        return int(v)
    if t == FLOAT or t == DOUBLE:
        return float(v)
    return v


def run_case(case, ann, coverage=None, clock=None):
    """Snapshots at the end of the last cycle of every step (before its end block): list of lists of observed values
    (None = defined by the target). `clock`: Cycle.Now of startup and of every cycle, else a nominal time."""
    it = Interpreter(case, ann, coverage)
    it.clock.log = clock
    cols = observe(case)
    rows = []
    period = case.period()
    it.tick(A.STARTUP)
    for k in range(len(case.steps)):
        for c in range(period):
            it.cycle += 1
            it.tick(A.BEGIN)
            if c == 0:
                it.run_step(k)
            it.tick(A.BODY)
            if c == period - 1:
                rows.append([observed_value(v, t) for v, (_, t) in zip(it.snapshot(cols), cols)])
            it.tick(A.END)
    return rows, it
