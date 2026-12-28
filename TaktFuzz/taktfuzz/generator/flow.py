"""Productions of control flow, shared by the generators of all fragments (a mixin of ScalarGen): switch, while, do,
for, blocks with locals, jumps and the switch expression.

A loop is bounded by its shape most of the time; the rest is decided by the interpreter: a statement with more than
interpreter.flow.LIMIT iterations is discarded and generated again.
"""
from ..ast import calls as C
from ..ast import cells as K
from ..ast import flow as F
from ..ast import scalars as A
from ..ast import structs as S
from ..ast.types import BOOL, BYTE, INT, INT_TYPES, SBYTE, SHORT, UINT, USHORT, is_bits, is_int

COUNTERS = (INT, INT, INT, SHORT, BYTE, UINT, SBYTE, USHORT)
LOCAL, COUNTER = "local", "counter"         # modes of the locals declared here


class FlowMixin:
    def init_flow(self):
        self.local_count = 0
        self.jumps = []                     # enclosing loops and switches of the statement being generated

    # --- locals

    def new_local(self):
        self.local_count += 1
        return f"i{self.local_count}"

    def free(self):
        """No local of a world production is visible (locals of this mixin do not matter)."""
        return all(mode in (LOCAL, COUNTER) for s in self.scopes for _, mode in s.values())

    def local_leaf(self, pred, chance=0.35):
        """A read of a visible local declared here, or None."""
        names = [n for s in self.scopes for n, (t, mode) in s.items() if mode in (LOCAL, COUNTER) and pred(t)]
        if names and self.r.random() < chance:
            return A.Field(self.id(), self.r.choice(names))
        return None

    def local_target(self):
        """A write of a visible local, a loop counter rarely."""
        names = [(n, t) for s in self.scopes for n, (t, mode) in s.items()
                 if mode == LOCAL or (mode == COUNTER and self.r.random() < 0.15)]
        if names and self.r.random() < 0.25:
            n, t = self.r.choice(names)
            return A.Field(self.id(), n), t
        return None

    def local_types(self):
        return INT_TYPES + (BOOL,)

    def declaration(self, t=None, value=None, mode=LOCAL):
        """T i = value; the local becomes visible in the innermost scope."""
        t = t or self.r.choice(self.local_types())
        if value is None:
            value = self.bool_expr(1) if t == BOOL else self.value_for(t, 1)
        name = self.new_local()
        n = C.Local(self.id(), name, t.name, value)
        self.scopes[-1][name] = (t, mode)
        return n

    # --- bodies and jumps

    def body(self, depth, kind=None, count=(1, 2), jump=0.35):
        """Statements of a nested block, sometimes with a local and a conditional jump."""
        r = self.r
        self.scopes.append({})
        if kind:
            self.jumps.append(kind)
        try:
            out = []
            if r.random() < 0.25:
                out.append(self.declaration())
            out += [self.stmt(depth - 1) for _ in range(r.randint(*count))]
            if self.jumps and r.random() < jump:
                out.insert(r.randint(0, len(out)) if not out or not isinstance(out[0], C.Local)
                           else r.randint(1, len(out)), self.jump_stmt())
            return tuple(out)
        finally:
            if kind:
                self.jumps.pop()
            self.scopes.pop()

    def jump(self):
        r = self.r
        if r.random() < 0.08:
            return C.Return(self.id(), None)
        if "loop" in self.jumps and r.random() < 0.5:
            return F.Continue(self.id())
        return F.Break(self.id())

    def jump_stmt(self):
        """if (c) { [statement] break; }"""
        then = (self.jump(),) if self.r.random() < 0.6 else (self.stmt(0), self.jump())
        els = (self.stmt(0),) if self.r.random() < 0.15 else ()
        return A.If(self.id(), self.bool_expr(1), then, els)

    # --- loops

    def f(self, name):
        return A.Field(self.id(), name)

    def lit(self, v):
        return A.Neg(self.id(), A.Lit(self.id(), -v)) if v < 0 else A.Lit(self.id(), v)

    def advance(self, name, step):
        """i++, ++i, i += k or the same downwards."""
        if abs(step) == 1 and self.r.random() < 0.7:
            return S.IncDec(self.id(), "++" if step > 0 else "--", self.r.random() < 0.5, self.f(name))
        return A.Compound(self.id(), self.f(name), "+" if step > 0 else "-", self.lit(abs(step)))

    def also(self, cond):
        """The condition of a bounded loop, sometimes with another one before or after it."""
        if self.r.random() < 0.25:
            pair = [cond, self.bool_expr(1)]
            self.r.shuffle(pair)
            return A.Logic(self.id(), self.r.choice(["&&", "&&", "&"]), *pair)
        return cond

    def span(self, t):
        """(start, comparison, bound, step) of a short walk of a counter of type t."""
        r = self.r
        n, step = r.choice([0, 1, 2, 3, 3, 4, 5]), r.choice([1, 1, 1, 2, 3])
        if r.random() < 0.08:                               # up to the end of the type: the counter wraps
            return t.hi - n, r.choice([">", ">="]), t.hi - n - 1, step
        lo = r.choice([0, 0, 0, 1, 3] + ([-2, -5] if t.signed else []))
        if r.random() < 0.65:
            return lo, r.choice(["<", "<", "<=", "!="]), lo + n, step
        return lo + n, r.choice([">", ">=", "!="]), lo, -step

    def for_stmt(self, depth):
        r = self.r
        t = r.choice(COUNTERS)
        self.scopes.append({})
        try:
            fields = self.names(is_int)
            own = r.random() < 0.8 or not fields            # declared here, or a field of the case
            name = None if own else r.choice(fields)
            if not own:
                t = self.case.field_type(name)
            start, op, bound, step = self.span(t)
            if own:
                init = [self.declaration(t, self.lit(start), COUNTER)]
                name = init[0].name
                if r.random() < 0.15:
                    init.append(self.declaration(t, self.lit(r.randint(0, 9)), COUNTER))
            else:
                init = [A.Assign(self.id(), self.f(name), self.lit(start))]
            cond = self.also(A.Compare(self.id(), op, self.f(name), self.lit(bound)))
            steps = [self.advance(name, step)]
            if len(init) > 1:
                steps.append(self.advance(init[1].name, r.choice([1, -1, 2])))
            if r.random() < 0.1:
                steps.append(A.Compound(self.id(), self.f(r.choice(fields)), "+", self.int_expr(1)))
            body = self.body(depth, "loop")
            if r.random() < 0.1:                            # the test inside: for (...; ; ...)
                body = (A.If(self.id(), A.Not(self.id(), cond), (F.Break(self.id()),), ()),) + body
                cond = None
            if r.random() < 0.06:                           # the iterator inside
                body, steps = body + tuple(steps), []
            if not own and r.random() < 0.2:                # the initializer before the loop
                return K.Block(self.id(), (init[0], F.For(self.id(), (), cond, tuple(steps), body)))
            return F.For(self.id(), tuple(init), cond, tuple(steps), body)
        finally:
            self.scopes.pop()

    def while_stmt(self, depth, do):
        """while and do: a counter local, a shrinking field or any condition."""
        r = self.r
        make = (lambda c, b: F.DoWhile(self.id(), b, c)) if do else (lambda c, b: F.While(self.id(), c, b))
        k = r.random()
        fields = self.names(is_int)
        if k < 0.15 or not fields:
            return make(self.bool_expr(2), self.body(depth, "loop"))
        if k < 0.45:                                        # while (x > c) { ...; x /= 4; }
            name = r.choice(fields)
            t = self.case.field_type(name)
            shrink = A.Compound(self.id(), self.f(name), ">>" if not t.signed and r.random() < 0.5 else "/",
                                self.lit(r.choice([3, 4, 5])))
            cond = A.Compare(self.id(), r.choice([">", "!=", ">="]), self.f(name), self.lit(r.choice([0, 1, 7])))
            body = self.body(depth, "loop")
            return make(self.also(cond), (shrink,) + body if r.random() < 0.5 else body + (shrink,))
        self.scopes.append({})
        try:
            t = r.choice(COUNTERS)
            start, op, bound, step = self.span(t)
            decl = self.declaration(t, self.lit(start), COUNTER)
            if r.random() < 0.25 and abs(step) == 1:        # while (i++ < n)
                cond = A.Compare(self.id(), op, S.IncDec(self.id(), "++" if step > 0 else "--", r.random() < 0.5,
                                                         self.f(decl.name)), self.lit(bound))
                return K.Block(self.id(), (decl, make(self.also(cond), self.body(depth, "loop"))))
            cond = self.also(A.Compare(self.id(), op, self.f(decl.name), self.lit(bound)))
            body, move = self.body(depth, "loop"), (self.advance(decl.name, step),)
            return K.Block(self.id(), (decl, make(cond, move + body if r.random() < 0.6 else body + move)))
        finally:
            self.scopes.pop()

    # --- switch

    def selector(self):
        """(expression, its type, a function giving likely label values)."""
        r = self.r
        k = r.random()
        if k < 0.12:
            return self.bool_expr(1), BOOL, lambda: r.randint(0, 1)
        if k < 0.24 and hasattr(self, "call"):              # a call alone: its effects happen once (S04)
            n = self.call(1)
            t = self.type_of(n)
            if t is not None and is_int(t.type) and t.const is None:
                return n, t.type, lambda: r.randint(-2 if t.type.signed else 0, 4)
        if k < 0.6:
            m = r.choice([3, 3, 7])
            n = A.Binary(self.id(), "&", self.int_expr(1), self.lit(m))
            t = self.type_of(n)
            if t is not None and t.const is None:
                return n, t.type, lambda: r.randint(0, m)
        if k < 0.7:
            n = A.Binary(self.id(), "%", self.int_expr(1), self.lit(3))
            t = self.type_of(n)
            if t is not None and t.const is None:
                return n, t.type, lambda: r.randint(-2 if t.type.signed else 0, 2)
        n = self.local_leaf(is_int, 0.6)
        if n is not None:
            t = self.type_of(n).type
            return n, t, lambda: r.randint(-2 if t.signed else 0, 4)
        name = r.choice(self.names(is_int))
        t = self.case.field_type(name)
        n, init = self.f(name), self.case.field(name).init
        if r.random() < 0.3:                                # the intermediate may leave the narrow type
            n = A.Binary(self.id(), r.choice("+-"), n, self.lit(r.randint(1, 3)))
            t = self.type_of(n).type
        from .scalars import interesting
        return n, t, lambda: init if r.random() < 0.4 and t.fits(init) else interesting(r, t)

    def label(self, v, t):
        if t == BOOL:
            return A.BoolLit(self.id(), bool(v))
        if not is_int(t):
            return self.real_label(v)
        n = self.lit(v)
        if self.r.random() < 0.15:
            n = A.Convert(self.id(), t.name, n)
        return n

    def section_end(self, last):
        r = self.r
        k = r.random()
        if k < 0.22 and not last:
            return (F.NoBreak(self.id()),)
        if k < 0.34 and "loop" in self.jumps:
            return (F.Continue(self.id()),)
        if k < 0.38:
            return (C.Return(self.id(), None),)
        if k < 0.5:                                         # both branches leave
            return (A.If(self.id(), self.bool_expr(1), (self.stmt(0), F.Break(self.id())),
                         (self.stmt(0), self.jump())),)
        return (F.Break(self.id()),)

    def switch_stmt(self, depth):
        r = self.r
        sel, t, value = self.selector()
        groups, seen = [], set()
        for _ in range(r.randint(1, 4)):
            labels = []
            for _ in range(r.choice([1, 1, 1, 2, 3])):
                v = value()
                if v not in seen:
                    seen.add(v)
                    labels.append(self.label(v, t))
            if labels:
                groups.append(labels)
        if r.random() < 0.65:                               # default anywhere, sometimes together with labels
            if r.random() < 0.2:
                g = r.choice(groups)
                g.insert(r.randint(0, len(g)), F.Default(self.id()))
            else:
                groups.insert(r.randint(0, len(groups)), [F.Default(self.id())])
        sections = []
        for k, labels in enumerate(groups):
            body = self.body(depth, "switch", (0, 2) if r.random() < 0.3 else (1, 2), 0.15)
            self.jumps.append("switch")
            try:
                body += self.section_end(k + 1 == len(groups))
            finally:
                self.jumps.pop()
            sections.append(F.Section(self.id(), tuple(labels), body))
        return F.Switch(self.id(), sel, tuple(sections))

    def flow_stmt(self, depth):
        k = self.r.random()
        if k < 0.35:
            return self.switch_stmt(depth)
        if k < 0.65:
            return self.for_stmt(depth)
        if k < 0.8:
            return self.while_stmt(depth, False)
        if k < 0.92:
            return self.while_stmt(depth, True)
        self.scopes.append({})
        try:
            first = self.declaration()
            return K.Block(self.id(), (first,) + self.body(depth, None, (1, 3)))
        finally:
            self.scopes.pop()

    # --- the switch expression

    def switch_expr(self, depth, make):
        """x switch { ... } with arms made by make(depth), or None when the rules refuse it."""
        r = self.r
        sel, t, value = self.selector()
        arms, seen = [], set()
        ordered = t != BOOL and not is_bits(t)
        for _ in range(r.randint(1, 4)):
            v = value()
            op = r.choice(["<", "<=", ">", ">="]) if ordered and r.random() < 0.35 else "=="
            if (op, v) in seen:
                continue
            seen.add((op, v))
            arms.append(F.Arm(self.id(), op, self.label(v, t), make(depth)))
        if r.random() < 0.12 and (t == BOOL or is_int(t)):   # full coverage without `_`
            tail = [("==", 0), ("==", 1)] if t == BOOL else [("<", value()), (">=", None)]
            if t == BOOL:
                arms = [F.Arm(self.id(), op, self.label(v, t), make(depth)) for op, v in tail]
            else:
                v = tail[0][1]
                arms += [F.Arm(self.id(), op, self.label(v, t), make(depth)) for op in ("<", ">=")]
        else:
            arms.append(F.Arm(self.id(), "_", None, make(depth)))
        n = F.SwitchExpr(self.id(), sel, tuple(arms))
        return n if self.ok(n) else None
