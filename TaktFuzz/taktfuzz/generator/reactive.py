"""Valid-mode generator of the reactive constructs (block 3).

Ordinary steps get the constructs that do not depend on the time: detectors, prev, once, on, repeat of events and their
sequences, with any operands. Most cases also get ticks (Case.ticks): blocks that run at startup and in every cycle, with
the timers, the reactive nodes and their modifiers, signals and the time base.

What the ticks compute depends on the clock of the target, which is known only after the run. So a tick expression
is total by construction: no value of the clock may make it divide by zero, index out of bounds or decide by a value
defined by the target. The ticks write only their own fields `rx*`, which no step reads.
"""
from ..ast import calls as C
from ..ast import flow as F
from ..ast import reactive as X
from ..ast import scalars as A
from ..ast import structs as S
from ..ast import times as T
from ..ast.types import BOOL, DWORD, is_int, is_scalar, is_str
from ..rules.scalars import Reject, check_stmt
from .jsons import JsonGen

INTERVALS = [1, 2, 5, 10, 15, 20, 20, 30, 30, 40, 50, 60, 80, 100, 150, 250, 3600000, 2147483647]
PATTERNS = [0xFFFFFFFF, 0x55555555, 0xAAAAAAAA, 0xFFFFFF00, 0x0000FFFF, 0x00FFFFFE, 0x33333333, 0xCCCCCCCC, 0x11111111]
INPUTS, FLAGS, TRACES, SPANS, COUNTS = "rxp", "rxb", "rxt", "rxd", "rxi"
CYCLE = "rxn"
BITS = {INPUTS: 3, FLAGS: 3, TRACES: 4, SPANS: 3, COUNTS: 3}       # how many fields of each kind


class ReactiveGen(JsonGen):
    FRAGMENT = 11
    TICKS = 0.25                # how often a case of a world has ticks

    # --- the case

    def make(self):
        case = super().make()
        if self.r.random() >= (0.85 if self.FRAGMENT == 11 else self.TICKS):
            return case
        return self.with_ticks(case)

    def with_ticks(self, case):
        r = self.r
        own = [A.FieldDecl(CYCLE, "int", 0)]
        for k in range(BITS[INPUTS]):
            own.append(A.FieldDecl(f"{INPUTS}{k}", "uint", r.choice(PATTERNS + [r.getrandbits(32)] * 6)))
        for kind, types in ((FLAGS, ("bool",)), (TRACES, ("dword", "uint")), (COUNTS, ("int",))):
            own += [A.FieldDecl(f"{kind}{k}", types[k % len(types)], 0) for k in range(BITS[kind])]
        own += [A.FieldDecl(f"{SPANS}{k}", "time", r.choice([0, 0, 5, -1, 2147483647, -2147483648])) for k in range(BITS[SPANS])]
        self.inputs = [f.name for f in self.fields if not f.mode and f.type == "bool" and not f.special]
        self.traces = [f"{TRACES}{k}" for k in range(BITS[TRACES])]
        self.fields = case.fields + tuple(own)
        self.case = A.Case(self.fields, (), case.world)
        self.scopes, self.jumps = [{}], []
        self.signals = []
        blocks = [self.tick_block(r.choice([0, 0, 1, 2])), self.tick_block(r.choice([0, 0, 1])),
                  self.tick_block(r.randint(3, 6)), self.tick_block(r.choice([0, 0, 1]))]
        advance = S.IncDec(self.id(), "++", False, self.f(CYCLE))
        blocks[A.BODY] += (advance,)
        return A.Case(self.fields, case.steps, case.world, tuple(blocks))

    def tick_block(self, n):
        out = []
        self.scopes = [{}]
        self.signals = []
        while n > 0:
            stmts = self.tick_stmts(2)
            scopes = [dict(s) for s in self.scopes]
            try:
                for s in stmts:
                    check_stmt(self.case, s, self.ann, scopes)
                    if isinstance(s, X.Signal):
                        scopes[-1][s.name] = (BOOL, "signal")
            except Reject:
                continue
            self.scopes = scopes
            self.signals = [n for n, (_, m) in scopes[-1].items() if m == "signal"]
            out += stmts
            n -= 1
        return tuple(out)

    # --- total expressions of the ticks

    def own(self, kind):
        return self.f(f"{kind}{self.r.randrange(BITS[kind])}")

    def interval(self):
        v = self.r.choice(INTERVALS)
        lit = T.TimeLit(self.id(), "time", v, self.r.randrange(6))
        if v < 1000 and self.r.random() < 0.1:
            return A.Binary(self.id(), "+", lit, T.TimeLit(self.id(), "time", self.r.choice([1, 10]), 0))
        return lit

    def pattern(self):
        """A bit of an input pattern: another value in every cycle, known in advance."""
        k = A.Binary(self.id(), "&", self.f(CYCLE), self.lit(31))
        bit = A.Binary(self.id(), "&", A.Binary(self.id(), ">>", self.own(INPUTS), k), self.lit(1))
        return A.Compare(self.id(), "!=", bit, self.lit(0))

    def group(self):
        """A bool over a group of instances (A18), in a world with one."""
        return None

    def input(self, depth):
        """A total bool expression."""
        r = self.r
        k = r.random()
        if depth <= 0 or k < 0.34:
            return self.pattern()
        if k < 0.4:
            return self.own(FLAGS)
        if k < 0.44 and self.inputs:
            return self.f(r.choice(self.inputs))
        if k < 0.48:                                                    # a side effect: how often the operand runs
            n = S.IncDec(self.id(), r.choice(["++", "--"]), r.random() < 0.5, self.own(COUNTS))
            return A.Compare(self.id(), r.choice(["==", "!="]), A.Binary(self.id(), "&", n, self.lit(3)), self.lit(1))
        if k < 0.52:
            return A.Not(self.id(), self.input(depth - 1))
        if k < 0.6:
            return A.Logic(self.id(), r.choice(["&&", "||", "&", "|"]), self.input(depth - 1), self.input(depth - 1))
        if k < 0.63:
            return S.Ternary(self.id(), self.input(0), self.input(depth - 1), self.input(depth - 1))
        if k < 0.67:
            return self.cycle_test()
        if k < 0.72:
            return A.Compare(self.id(), r.choice([">=", "<", ">", "=="]), self.span_expr(depth - 1), self.interval())
        if k < 0.75 and self.signals:
            return self.signal_read()
        if k < 0.78:
            return X.Sample(self.id(), "prev", self.input(depth - 1))
        if k < 0.84:
            n = self.group()
            if n is not None:
                return n
        if k < 0.9:
            return self.event(depth - 1)
        return self.root(depth - 1)

    def cycle_test(self):
        r = self.r
        if r.random() < 0.5:
            return X.CycleProp(self.id(), r.choice(["First", "first"]))
        n = A.Binary(self.id(), r.choice(["%", "&"]), X.CycleProp(self.id(), "Count"), self.lit(r.choice([2, 3, 4])))
        return A.Compare(self.id(), r.choice(["==", "!="]), n, self.lit(r.choice([0, 1])))

    def signal_read(self):
        n = self.r.choice(self.signals)
        k = self.r.random()
        return self.f(n) if k < 0.4 else X.SignalProp(self.id(), n, "Active" if k < 0.7 else "Completed")

    def span_expr(self, depth):
        """A total expression of type time."""
        r = self.r
        k = r.random()
        if k < 0.5:
            return X.Duration(self.id(), self.input(depth))
        if k < 0.8:
            return X.Elapsed(self.id(), self.own(SPANS) if r.random() < 0.8 else X.CycleProp(self.id(), "Now"))
        return X.CycleProp(self.id(), "Delta")

    def event(self, depth):
        r = self.r
        k = r.random()
        if depth > 0 and k < 0.1:
            return A.Logic(self.id(), "||", self.event(depth - 1), self.event(depth - 1))
        if depth > 0 and k < 0.25:
            pair = [self.event(depth - 1), self.input(depth - 1)]
            r.shuffle(pair)
            return A.Logic(self.id(), "&&", *pair)
        return self.source(depth)

    def source(self, depth):
        """An event the header of `on` takes."""
        r = self.r
        k = r.random()
        if k < 0.45:
            return X.Sample(self.id(), r.choice(["rising", "rising", "falling"]), self.input(depth))
        if k < 0.6:
            x = self.input(depth) if r.random() < 0.5 else self.own(r.choice([FLAGS, COUNTS, SPANS])) \
                if r.random() < 0.6 else A.Binary(self.id(), "/", self.f(CYCLE), self.lit(r.choice([2, 3, 5])))
            return X.Sample(self.id(), "changed", x)
        if k < 0.75:
            return X.After(self.id(), self.input(depth), self.interval())
        if k < 0.88 or depth <= 0:
            return X.Every(self.id(), self.interval())
        return X.Repeat(self.id(), self.event(depth - 1), self.lit(r.choice([0, 1, 2, 2, 3, 5])))

    def node(self, depth, finite=None):
        """A reactive node; finite: True only one that finishes."""
        r = self.r
        k = r.random()
        if k < 0.25:
            return X.Pulse(self.id(), self.interval())
        if k < 0.35:
            return X.Delay(self.id(), self.interval())
        if k < 0.6:
            if r.random() < 0.4:
                src = self.event(depth - 1)
            else:
                src = self.node(0, False) if r.random() < 0.6 else self.input(depth - 1)
            n = X.Repeat(self.id(), src, self.lit(r.choice([0, 1, 1, 2, 2, 3, 4])))
            return n if not self.modified(n) else X.Pulse(self.id(), self.interval())
        if k < 0.75 and depth > 0:
            parts = [self.node(depth - 1, True) for _ in range(r.randint(1, 2))]
            last = self.node(depth - 1, finite) if r.random() < 0.8 or finite else self.source(0)
            return X.Then(self.id(), (*parts, last))
        if finite:
            return X.Pulse(self.id(), self.interval())
        if k < 0.88:
            return X.Blink(self.id(), self.interval(), self.interval() if r.random() < 0.5 else None)
        x = self.input(depth - 1)
        return X.Hold(self.id(), self.pattern() if self.modified(x) else x, self.interval())

    @staticmethod
    def modified(n):
        return any(isinstance(x, X.Control) for x in A.walk(n))

    def root(self, depth, signal=False):
        """A reactive expression with or without modifiers."""
        r = self.r
        n = self.node(depth) if r.random() < 0.85 else self.source(max(depth, 0))
        if self.modified(n):
            n = X.Pulse(self.id(), self.interval())
        k = r.random()
        if k < (0.2 if isinstance(n, X.NODES) else 0 if signal else 0.4):
            return n
        d = min(depth, 1)
        triggered = self.event(d) if k < 0.62 else None
        during = self.input(d) if k >= 0.62 and r.random() < 0.85 else None
        until = self.input(d) if r.random() < 0.35 or triggered is None and during is None else None
        return X.Control(self.id(), n, triggered, until, during)

    # --- statements of the ticks

    def next_trace(self):
        name = self.traces[0]
        self.traces = self.traces[1:] + [name]
        return name

    def trace(self, e):
        """rxt <<= 1; rxt[0] = e; (or if (e) rxt++;): the values of the last 32 evaluations in one field."""
        name = self.next_trace()
        shift = A.Compound(self.id(), self.f(name), "<<", self.lit(1))
        if self.case.field_type(name) == DWORD:
            return [shift, A.Assign(self.id(), S.Index(self.id(), self.f(name), self.lit(0)), e)]
        return [shift, A.If(self.id(), e, (S.IncDec(self.id(), "++", False, self.f(name)),), ())]

    def count(self):
        return S.IncDec(self.id(), "++", False, self.own(COUNTS))

    def effect(self, depth):
        """One statement of a guarded block."""
        r = self.r
        k = r.random()
        if k < 0.6 or depth <= 0:
            return self.count()
        if k < 0.75:
            return A.Assign(self.id(), self.own(SPANS), X.CycleProp(self.id(), "Now"))
        return A.If(self.id(), self.input(depth), (self.count(),), ())

    def effects(self, depth):
        return tuple(self.effect(depth) for _ in range(self.r.randint(1, 2)))

    def tick_stmts(self, depth):
        """The statements of one production (a signal with the reads of it)."""
        r = self.r
        k = r.random()
        if k < 0.36:
            return self.trace(self.root(2))
        if k < 0.46:
            return self.trace(self.input(2))
        if k < 0.52:
            return [A.Assign(self.id(), self.own(FLAGS), self.root(1) if r.random() < 0.7 else self.input(2))]
        if k < 0.6:
            return [X.On(self.id(), self.source(1), self.effects(depth))]
        if k < 0.66:
            return [A.If(self.id(), self.root(1), self.effects(depth), self.effects(0) if r.random() < 0.4 else ())]
        if k < 0.7:
            return [A.If(self.id(), self.input(1), self.effects(depth), ())]
        if k < 0.74:
            body = self.effects(depth)
            if r.random() < 0.5:                                        # done even when return leaves the block
                leave = C.Return(self.id(), None)
                body += (A.If(self.id(), self.input(1), (leave,), ()) if r.random() < 0.5 else leave,)
            return [X.Once(self.id(), body)]
        if k < 0.82:
            return [self.span_stmt()]
        if k < 0.86:
            c = self.new_local()                                        # one state for all iterations
            body = (A.If(self.id(), self.input(2), self.effects(0), ()),)
            return [F.For(self.id(), (C.Local(self.id(), c, "int", self.lit(0)),),
                          A.Compare(self.id(), "<", self.f(c), self.lit(r.choice([2, 3]))),
                          (S.IncDec(self.id(), "++", False, self.f(c)),), body)]
        if depth < 2:
            return self.trace(self.root(1))
        name = self.new_local()
        out = [X.Signal(self.id(), name, self.root(2, True))]
        saved, self.signals = self.signals, [name]
        self.scopes.append({name: (BOOL, "signal")})
        try:
            for _ in range(r.randint(1, 3)):
                k = r.random()
                if k < 0.5:
                    out += self.trace(self.signal_read())
                elif k < 0.75:
                    out.append(A.If(self.id(), X.Sample(self.id(), r.choice(["rising", "falling"]), self.signal_read()),
                                    self.effects(0), ()))
                else:
                    out.append(A.Assign(self.id(), self.own(FLAGS), self.signal_read()))
        finally:
            self.scopes.pop()
            self.signals = saved
        return out

    def span_stmt(self):
        r = self.r
        k = r.random()
        if k < 0.6:
            return A.Assign(self.id(), self.own(SPANS), self.span_expr(1))
        if k < 0.8:
            return A.Compound(self.id(), self.own(SPANS), "+", self.span_expr(0))
        name = self.next_trace()
        return A.Assign(self.id(), self.f(name), X.CycleProp(self.id(), "Count"))

    # --- the constructs without the time in ordinary code

    RATE = 0.04

    def rate(self):
        return 0.12 if self.FRAGMENT == 11 else self.RATE

    def sampled(self, kind, t, depth):
        """prev or changed of a place, or of an expression of a full width."""
        x = self.place_of(lambda u: u == t)[0]
        if x is None or depth > 0 and not is_str(t) and self.r.random() < 0.3:
            x = self.of_type(t, depth)
        return X.Sample(self.id(), kind, x)

    def detector(self, depth):
        r = self.r
        if r.random() < 0.6:
            return X.Sample(self.id(), r.choice(["rising", "falling"]), self.bool_expr(depth))
        types = self.own_types(is_scalar) + self.own_types(is_str)
        return X.Sample(self.id(), "changed", self.sampled("changed", r.choice(types), depth).operand)

    def step_event(self, depth):
        r = self.r
        k = r.random()
        if depth > 0 and k < 0.15:
            return A.Logic(self.id(), "||", self.step_event(0), self.step_event(0))
        if depth > 0 and k < 0.3:
            return A.Logic(self.id(), "&&", self.step_event(0), self.bool_expr(1))
        if depth > 0 and k < 0.45:
            return X.Repeat(self.id(), self.step_event(0), self.lit(r.choice([0, 1, 2])))
        return self.detector(1)

    def step_root(self):
        """repeat, a sequence of them or a detector, sometimes with modifiers: nothing depends on the time."""
        r = self.r

        def part():
            src = self.step_event(0) if r.random() < 0.6 else self.bool_expr(1)
            return X.Repeat(self.id(), src, self.lit(r.choice([0, 1, 1, 2])))
        n = part() if r.random() < 0.6 else X.Then(self.id(), (part(), part() if r.random() < 0.5 else self.detector(1)))
        k = r.random()
        if k < 0.3 or self.modified(n):
            return n
        return X.Control(self.id(), n, self.step_event(1) if k < 0.6 else None,
                         self.bool_expr(1) if r.random() < 0.4 or k >= 0.85 else None,
                         self.bool_expr(1) if 0.6 <= k < 0.85 else None)

    def bool_expr(self, depth):
        if depth > 0 and self.r.random() < self.rate():
            n = self.detector(depth - 1) if self.r.random() < 0.8 else self.step_root()
            if self.ok(n):
                return n
        return super().bool_expr(depth)

    def int_leaf(self):
        if self.r.random() < self.rate() / 2:
            types = self.own_types(is_int)
            if types:
                n = self.sampled("prev", self.r.choice(types), 0)
                if self.ok(n):
                    return n
        return super().int_leaf()

    def time_leaf(self, t):
        if self.r.random() < self.rate() / 2:
            n = self.sampled("prev", t, 0)
            if self.ok(n):
                return n
        return super().time_leaf(t)

    def real_leaf(self):
        if self.r.random() < self.rate() / 2:
            n = self.real_prev()
            if n is not None and self.ok(n):
                return n
        return super().real_leaf()

    def real_prev(self):
        from ..ast.types import DOUBLE, FLOAT
        x = self.place_of(lambda t: t in (FLOAT, DOUBLE))[0]
        return None if x is None else X.Sample(self.id(), "prev", x)

    def str_leaf(self):
        if self.r.random() < self.rate() / 2:
            x = self.place_of(is_str)[0]
            n = None if x is None else X.Sample(self.id(), "prev", x)
            if n is not None and self.ok(n):
                return n
        return super().str_leaf()

    def rx_stmt(self, depth):
        r = self.r
        k = r.random()
        if k < 0.35:
            return X.On(self.id(), self.detector(1) if r.random() < 0.7 else X.Repeat(
                self.id(), self.step_event(0), self.lit(r.choice([1, 2]))), self.body(depth, jump=0))
        if k < 0.6:
            return X.Once(self.id(), self.body(depth, jump=0))
        names = self.names(lambda t: t == BOOL)
        return A.Assign(self.id(), self.f(r.choice(names)), self.step_root())

    def stmt(self, depth):
        if depth > 0 and self.r.random() < self.rate():
            return self.rx_stmt(depth)
        return super().stmt(depth)
