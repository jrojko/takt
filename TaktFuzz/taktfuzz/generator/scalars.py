"""Valid-mode generator of fragment 1: random productions filtered by `rules/` (check) and by the interpreter
(a statement whose run gives a value defined by the target is generated again, ch. 7.3).

`ScalarGen` is the base of the generators of the later fragments (one subclass per fragment, each adds its field
types, productions and acceptance rules and calls the base for the rest).
"""
from ..ast import scalars as A
from ..ast.jsons import STATE
from ..ast.types import BOOL, INT_TYPES, is_int, parse
from ..interpreter.calls import Returning
from ..interpreter.scalars import Discard, Interpreter, TD
from ..interpreter import values as V
from .flow import FlowMixin
from ..rules.scalars import Reject, check_expr, check_stmt, implicit

ARITH = ["+", "-", "*", "/", "%"]
BITS = ["&", "|", "^"]
SHIFTS = ["<<", ">>"]
CMP = ["==", "!=", "<", "<=", ">", ">="]
LITERALS = [0, 1, 2, 3, 5, 7, 10, 100, 127, 128, 200, 255, 256, 1000, 32767, 32768, 65535, 65536,
            100000, 2147483647, 2147483648, 4294967295]


def interesting(rng, t):
    if t == BOOL:
        return rng.randint(0, 1)
    pool = [t.lo, t.hi, 0, 1, t.hi // 2, t.lo // 2 if t.signed else 7]
    if t.signed:
        pool += [-1, -2]
    return rng.choice(pool) if rng.random() < 0.6 else rng.randint(t.lo, t.hi)


class ScalarGen(FlowMixin):
    FRAGMENT = 1

    def __init__(self, rng, fields=8, steps=3, stmts=(2, 6), depth=3):
        self.r = rng
        self.depth = depth
        self.stmts = stmts
        self.nid = 0
        self.steps = steps
        self.nfields = fields
        self.fields = tuple(self.make_fields())
        self.case = A.Case(self.fields, (), self.world_name())
        self.ann = {}
        self.init_flow()
        self.scopes = []                # locals visible to the statement being generated: [{name: (type, mode)}]

    # --- the case

    def world_name(self):
        return ""

    def make_fields(self):
        types = [self.r.choice(INT_TYPES) for _ in range(self.nfields - 2)] + [BOOL, self.r.choice(INT_TYPES + (BOOL,))]
        self.r.shuffle(types)
        return [A.FieldDecl(f"v{k}", t.name, interesting(self.r, t)) for k, t in enumerate(types)]

    def id(self):
        self.nid += 1
        return self.nid

    def names(self, pred):
        return [f.name for f in self.fields if not f.mode and pred(parse(f.type))]

    def special(self, name):
        return self.case.field(name).special

    # --- expressions

    def int_leaf(self):
        n = self.local_leaf(is_int)
        if n is not None:
            return n
        if self.r.random() < 0.7:
            return A.Field(self.id(), self.r.choice(self.names(is_int)))
        return A.Lit(self.id(), self.r.choice(LITERALS))

    def narrow_shift(self):
        """Template of the risk pattern narrow-shift-wide (H-D098): (a - b) >> k of two fields of one unsigned narrow
        type, so that the intermediate often leaves its type before the shift narrows it."""
        r = self.r
        for name in ("byte", "ushort"):
            fields = self.names(lambda t, name=name: t.name == name)
            if fields and r.random() < 0.7:
                x = A.Binary(self.id(), r.choice(["-", "-", "+", "*"]), A.Field(self.id(), r.choice(fields)),
                             A.Field(self.id(), r.choice(fields)))
                return A.Binary(self.id(), r.choice(SHIFTS), x, A.Lit(self.id(), r.randint(0, 9)))
        return None

    def int_expr(self, depth):
        if depth <= 0 or self.r.random() < 0.25:
            return self.int_leaf()
        if self.r.random() < 0.04:
            n = self.narrow_shift()
            if n is not None and self.ok(n):
                return n
        if self.r.random() < 0.05:
            n = self.switch_expr(depth - 1, self.int_expr)
            if n is not None:
                return n
        for _ in range(12):
            k = self.r.random()
            if k < 0.55:
                op = self.r.choice(ARITH * 3 + BITS + SHIFTS)
                left, right = self.int_expr(depth - 1), self.int_expr(depth - 1)
                if isinstance(left, A.Lit) and isinstance(right, A.Lit):
                    continue
                n = A.Binary(self.id(), op, left, right)
            elif k < 0.75:
                operand = self.int_expr(depth - 1)
                if isinstance(operand, A.Lit):
                    continue
                n = A.Convert(self.id(), self.r.choice(INT_TYPES).name, operand)
            elif k < 0.85:
                n = A.Neg(self.id(), self.int_expr(depth - 1))
            else:
                n = A.BitNot(self.id(), A.Field(self.id(), self.r.choice(self.names(is_int))))
            if self.ok(n):
                return n
        return A.Field(self.id(), self.r.choice(self.names(is_int)))

    def bool_leaf(self):
        n = self.local_leaf(lambda t: t == BOOL)
        if n is not None:
            return n
        bools = self.names(lambda t: t == BOOL)
        if self.r.random() < 0.9:
            return A.Field(self.id(), self.r.choice(bools))
        return A.BoolLit(self.id(), self.r.random() < 0.5)

    def compare(self, depth):
        return A.Compare(self.id(), self.r.choice(CMP), self.int_expr(depth - 1), self.int_expr(depth - 1))

    def bool_expr(self, depth):
        if depth > 0 and self.r.random() < 0.04:
            n = self.switch_expr(depth - 1, self.bool_expr)
            if n is not None:
                return n
        for _ in range(12):
            k = self.r.random()
            if depth <= 0 or k < 0.15:
                n = self.bool_leaf()
            elif k < 0.65:
                n = self.compare(depth)
            elif k < 0.85:
                # && || short-circuit, & | of two bools evaluate both sides (eager)
                op = self.r.choice(["&&", "||", "&&", "||", "&", "|"])
                n = A.Logic(self.id(), op, self.bool_expr(depth - 1), self.bool_expr(depth - 1))
            else:
                n = A.Not(self.id(), self.bool_expr(depth - 1))
            if self.ok(n):
                return n
        return A.Field(self.id(), self.r.choice(self.names(lambda t: t == BOOL)))

    def ok(self, n):
        try:
            check_expr(self.case, n, self.ann, self.scopes)
            return True
        except Reject:
            return False

    def type_of(self, n):
        """Static type of a valid expression, or None."""
        try:
            return check_expr(self.case, n, self.ann, self.scopes)
        except Reject:
            return None

    def value_for(self, tt, depth):
        """An expression for a store into type tt (fragment 1: integers)."""
        value = self.int_expr(depth)
        a = self.type_of(value)
        if a is not None and not implicit(a.type, a.const, tt):
            value = A.Convert(self.id(), tt.name, value)
        return value

    # --- statements

    def target(self):
        """A place to write and its type."""
        local = self.local_target()
        if local is not None:
            return local
        name = self.r.choice([f.name for f in self.fields if not f.mode])
        return A.Field(self.id(), name), self.case.field_type(name)

    def assign_stmt(self, k):
        place, tt = self.target()
        if tt == BOOL:
            return A.Assign(self.id(), place, self.bool_expr(self.depth))
        if is_int(tt) and k < 0.45:
            ops = ARITH * 2 + BITS + (SHIFTS if not tt.signed else [])
            return A.Compound(self.id(), place, self.r.choice(ops), self.int_expr(self.depth - 1))
        return A.Assign(self.id(), place, self.value_for(tt, self.depth))

    def stmt(self, depth):
        if depth > 0 and self.r.random() < 0.16:
            return self.flow_stmt(depth)
        k = self.r.random()
        if k < 0.15 and depth > 0:
            then = tuple(self.stmt(depth - 1) for _ in range(self.r.randint(1, 2)))
            els = tuple(self.stmt(depth - 1) for _ in range(self.r.randint(0, 2)))
            return A.If(self.id(), self.bool_expr(2), then, els)
        return self.assign_stmt(k)

    def acceptable(self, state):
        """ch. 7.3: no field may keep a value defined by the target (fragment 2 allows it in special reals)."""
        for f in self.fields:
            if f.mode:
                continue
            for path, t in V._columns((f.name,), parse(f.type), self.case.world_obj()):
                v = V.read_state(state, path)[0]
                if v is TD and not f.special:
                    return False
                if not self.value_ok(v, t, f):
                    return False
        return True

    def value_ok(self, v, t, f):
        return True

    def accepted_stmt(self, it):
        dead = it.returned
        for _ in range(30):
            it.returned = dead                      # a refused attempt may have returned
            s = self.stmt(2)
            try:
                check_stmt(self.case, s, self.ann, self.scopes)
            except Reject:
                continue
            saved = V.snapshot_state(it.state)
            try:
                it.exec(s)
            except Returning:                       # what follows in the step never runs
                it.returned = True
            except Discard:
                self.restore(it, saved)
                continue
            if not self.acceptable(it.state):
                self.restore(it, saved)
                continue
            return s
        return None

    def restore(self, it, saved):
        it.state = saved            # the references inside the copy point into the copy itself
        it.rebind()

    def make(self):
        it = Interpreter(self.case, self.ann)
        steps = []
        for _ in range(self.steps):
            block = []
            it.returned = False
            it.state.pop(STATE, None)               # as Interpreter.method
            for _ in range(self.r.randint(*self.stmts)):
                if it.returned:
                    saved = V.snapshot_state(it.state)
                    s = self.accepted_stmt(it)
                    self.restore(it, saved)
                else:
                    s = self.accepted_stmt(it)
                if s is not None:
                    block.append(s)
            steps.append(tuple(block))
        return A.Case(self.fields, tuple(steps), self.case.world)


CaseGen = ScalarGen


def make_case(rng, **kw):
    return ScalarGen(rng, **kw).make()
