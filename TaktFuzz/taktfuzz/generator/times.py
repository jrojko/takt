"""Valid-mode generator of dates and times (block 3): fields, locals, elements and members of time, tod, date and
dt, their operators, properties, conversions and the values composed from numbers.

It stands between fragment 9 and the worlds, so every world case has these constructs too.
"""
from ..ast import bounds as N
from ..ast import scalars as A
from ..ast import structs as S
from ..ast import times as T
from ..ast.types import DATE, DT, TEMPORAL_TYPES, TIME, TOD, UINT, StructT, is_date, is_temporal, parse
from ..rules.scalars import implicit
from ..rules.times import CALENDAR, CLOCK
from ..semantics.times import DAY, from_date
from .extra import ExtraGen

W = StructT("W")
MEMBERS = {TIME: "t", TOD: "c", DATE: "d", DT: "s"}
TIMES = [0, 1, -1, 999, 1000, -1000, 1500, 60000, 61500, 5400000, 90061001, -90061001, 2147483647, -2147483648]
CLOCKS = [0, 1, 999, 43200000, 79200000, 82800000, 86399999]
DAYS = [(1970, 1, 1), (1969, 12, 31), (2000, 2, 29), (1900, 3, 1), (2100, 2, 28), (2026, 12, 24), (2024, 12, 31),
        (1, 1, 1), (9999, 12, 31), (2023, 1, 1), (1999, 12, 31)]
GROUPS = (("time", "time"), ("time", "tod", "tod"), ("date", "dt"), ("dt", "dt"), ("time[2]",), ("tod[1..2]",), ("dt[2]",),
          ("date[0..1, 2]",), ("W",), ("time", "dt"))


class TimeGen(ExtraGen):
    FRAGMENT = 10
    TIME_GROUPS = (1, 2)            # how many of the groups a world case has

    # --- fields

    def make_fields(self):
        fields = super().make_fields()
        r = self.r
        count = r.randint(2, 4) if self.FRAGMENT == 10 else r.randint(*self.TIME_GROUPS)
        for t in [t for g in r.sample(GROUPS, count) for t in g]:
            t = parse(t)
            if t == W:
                init = {m: self.const_for(x) for x, m in MEMBERS.items() if r.random() < 0.7}
            elif getattr(t, "n", None):
                init = [self.const_for(t.elem) for _ in range(t.n)]
            else:
                init = self.const_for(t)
            fields.append(A.FieldDecl(f"v{len(fields)}", t.name, init))
        return fields

    def const_for(self, t):
        r = self.r
        if t == TIME:
            return r.choice(TIMES + [r.randint(-100000, 100000), r.randint(-2**31, 2**31 - 1)])
        if t == TOD:
            return r.choice(CLOCKS + [r.randrange(DAY)] * 3)
        if is_date(t):
            k = r.random()                                  # often within a few days, so that a difference fits time
            v = from_date(*r.choice(DAYS)) if k < 0.3 else r.randint(20600, 20615) * DAY if k < 0.7 else \
                r.randint(-24000, 24000) * DAY
            return v if t == DATE else v + self.const_for(TOD)
        return super().const_for(t)

    # --- leaves

    def literal(self, t):
        v = self.const_for(t)
        n = T.TimeLit(self.id(), t.name, abs(v) if t == TIME else v, self.r.randrange(6))
        return A.Neg(self.id(), n) if v < 0 and t == TIME else n

    def time_leaf(self, t):
        r = self.r
        if r.random() < 0.2:
            return self.literal(t)
        structs = self.composite(lambda x: x == W)
        if structs and r.random() < 0.3:
            return S.Member(self.id(), self.f(r.choice(structs)), MEMBERS[t])
        n = self.leaf_of(t)
        return n if n is not None else self.literal(t)

    def moment(self):
        """A leaf of date or dt."""
        return self.time_leaf(self.r.choice((DATE, DT)))

    # --- expressions

    def factor(self, zero):
        n = self.any_factor(zero)
        a = self.type_of(n)
        return A.Convert(self.id(), "int", n) if a is not None and a.type == UINT else n

    def any_factor(self, zero):
        """An integer factor or divisor: a constant, small or arbitrary."""
        r = self.r
        k = r.random()
        if k < 0.35:
            return self.lit(r.choice([2, 3, 7, 10, -1, -3, 1000]))
        if k < 0.75:
            n = A.Binary(self.id(), "&", self.int_expr(1), self.lit(7))
            return n if zero else A.Binary(self.id(), "+", n, self.lit(1))
        return self.int_expr(1)

    def time_expr(self, t, depth):
        """An expression of the type t (time, tod, date or dt), or for dt also a date."""
        r = self.r
        if depth <= 0 or r.random() < 0.25:
            return self.time_leaf(DATE if t == DT and r.random() < 0.15 else t)
        for _ in range(8):
            k = r.random()
            d = depth - 1
            if k < 0.1:
                n = S.Ternary(self.id(), self.bool_expr(d), self.time_expr(t, d), self.time_expr(t, d))
            elif k < 0.14:
                n = self.switch_expr(d, lambda e: self.time_expr(t, e))
            else:
                n = {TIME: self.new_time, TOD: self.new_tod, DATE: self.new_date, DT: self.new_dt}[t](r.random(), d)
            a = None if n is None else self.type_of(n)
            if a is not None and implicit(a.type, None, t):
                return n
        return self.time_leaf(t)

    def new_time(self, k, d):
        r = self.r
        if k < 0.3:
            return A.Binary(self.id(), r.choice("+-"), self.time_expr(TIME, d), self.time_expr(TIME, d))
        if k < 0.42:
            pair = [self.time_expr(TIME, d), self.factor(True)]
            r.shuffle(pair)
            return A.Binary(self.id(), "*", *pair)
        if k < 0.52:
            return A.Binary(self.id(), "/", self.time_expr(TIME, d), self.factor(False))
        if k < 0.58:
            return A.Neg(self.id(), self.time_expr(TIME, d))
        if k < 0.66:
            return A.Binary(self.id(), "-", self.time_expr(TOD, d), self.time_expr(TOD, d))
        if k < 0.78:
            a, b = (self.time_expr(r.choice((DATE, DT)), d) for _ in range(2))
            return A.Binary(self.id(), "-", a, b)
        if k < 0.88:
            return N.Saturate(self.id(), r.choice(["saturatingAdd", "saturatingSub"]), self.time_expr(TIME, d),
                              self.time_expr(TIME, d))
        return A.Convert(self.id(), "time", self.int_expr(1) if k < 0.95 else self.time_expr(TOD, d))

    def new_tod(self, k, d):
        r = self.r
        if k < 0.45:
            pair = [self.time_expr(TOD, d), self.time_expr(TIME, d)]
            op = r.choice("+-")
            if op == "+" and r.random() < 0.4:
                pair.reverse()
            return A.Binary(self.id(), op, *pair)
        if k < 0.65:
            if r.random() < 0.5:
                return T.TimeProp(self.id(), self.time_expr(DT, d), "TimeOfDay")
            return A.Convert(self.id(), "tod", self.time_expr(DT, d))
        if k < 0.85:
            return T.MakeTime(self.id(), "tod", self.clock_parts())
        return A.Convert(self.id(), "tod", self.int_expr(1) if k < 0.93 else self.time_expr(TIME, d))

    def new_date(self, k, d):
        if k < 0.3:
            return T.TimeProp(self.id(), self.time_expr(DT, d), "Date")
        if k < 0.55:
            return A.Convert(self.id(), "date", self.time_expr(DT, d))
        if k < 0.85:
            return T.MakeTime(self.id(), "date", self.day_parts())
        return A.Convert(self.id(), "date", self.int_expr(1))

    def new_dt(self, k, d):
        r = self.r
        if k < 0.6:
            pair = [self.time_expr(r.choice((DATE, DT)), d), self.time_expr(TIME, d)]
            op = r.choice("+-")
            if op == "+" and r.random() < 0.4:
                pair.reverse()
            return A.Binary(self.id(), op, *pair)
        if k < 0.85:
            return T.MakeTime(self.id(), "dt", self.day_parts() + self.clock_parts())
        return A.Convert(self.id(), "dt", self.int_expr(1) if k < 0.95 else self.time_expr(DATE, d))

    def part(self, lo, hi, mask, base):
        """A part of a date or time: a constant inside its range, or a run-time value that may lie outside."""
        r = self.r
        if r.random() < 0.45:
            return self.lit(r.choice([lo, hi, r.randint(lo, hi), r.randint(lo, hi)]))
        if r.random() < 0.1:
            return self.int_expr(1)
        n = A.Binary(self.id(), "&", self.int_expr(1), self.lit(mask))
        return A.Binary(self.id(), "+", n, self.lit(base)) if base else n

    def day_parts(self):
        return self.part(1950, 2050, 127, 1960), self.part(1, 12, self.r.choice([7, 15]), 1), \
            self.part(1, 28, self.r.choice([15, 31]), 1)

    def clock_parts(self):
        r = self.r
        out = (self.part(0, 23, r.choice([15, 31]), 0), self.part(0, 59, r.choice([31, 63]), 0),
               self.part(0, 59, r.choice([31, 63]), 0))
        return out + ((self.part(0, 999, r.choice([511, 1023]), 0),) if r.random() < 0.5 else ())

    def time_int(self, depth):
        """An integer from a date or time."""
        r = self.r
        k = r.random()
        if k < 0.6:
            t = r.choice(TEMPORAL_TYPES)
            name = "TotalMilliseconds" if t == TIME else r.choice(
                list(CLOCK) if t == TOD else list(CALENDAR) if t == DATE else list(CALENDAR) + list(CLOCK))
            x = self.time_expr(DATE if t == DT and name in CALENDAR and r.random() < 0.3 else t, depth)
            return T.TimeProp(self.id(), x, name)
        if k < 0.85:
            return A.Convert(self.id(), r.choice(["int", "int", "uint", "short", "byte"]),
                             self.time_expr(r.choice((TIME, TOD)), depth))
        return A.Convert(self.id(), r.choice(["int", "uint"]), self.time_expr(r.choice((DATE, DT)), depth))

    # --- hooks of the base

    def new_int(self, depth):
        if self.r.random() < 0.3:
            return self.time_int(depth - 1)
        return super().new_int(depth)

    def real_expr(self, depth):
        if depth > 0 and self.r.random() < 0.07:
            which = self.r.choice(["TotalSeconds", "TotalMinutes", "TotalHours", "TotalDays"])
            n = T.TimeProp(self.id(), self.time_expr(TIME, depth - 1), which)
            if self.ok(n):
                return n
        return super().real_expr(depth)

    def compared(self, depth):
        r = self.r
        if r.random() < 0.25:
            t = r.choice(TEMPORAL_TYPES)
            return lambda: self.time_expr(t, depth), True
        return super().compared(depth)

    def of_type(self, t, depth):
        return self.time_expr(t, depth) if is_temporal(t) else super().of_type(t, depth)

    def value_for(self, tt, depth):
        return self.time_expr(tt, depth) if is_temporal(tt) else super().value_for(tt, depth)

    def local_types(self):
        return super().local_types() + TEMPORAL_TYPES

    def time_place(self):
        """(a place of one of the types, its type)"""
        r = self.r
        types = self.own_types(is_temporal)
        arrays = self.composite(lambda t: is_temporal(getattr(t, "elem", None)))
        structs = self.composite(lambda t: t == W)
        k = r.random()
        if structs and (k < 0.3 or not types and not arrays):
            t = r.choice(TEMPORAL_TYPES)
            return S.Member(self.id(), self.f(r.choice(structs)), MEMBERS[t]), t
        if arrays and (k < 0.55 or not types):
            name = r.choice(arrays)
            t = self.case.field_type(name)
            return (self.element(name) if t.bounds else S.Index(self.id(), self.f(name), self.index(2))), t.elem
        if not types:
            return None, None
        t = r.choice(types)
        return self.f(r.choice(self.names(lambda x: x == t))), t

    def time_stmt(self):
        r = self.r
        p, t = self.time_place()
        if p is None:
            return None
        if t != DATE and r.random() < 0.35:
            if t == TIME and r.random() < 0.4:
                op = r.choice("*/")
                return A.Compound(self.id(), p, op, self.factor(op == "*"))
            return A.Compound(self.id(), p, r.choice("+-"), self.time_expr(TIME, 2))
        structs = self.composite(lambda x: x == W)
        if len(structs) > 1 and r.random() < 0.1:
            return A.Assign(self.id(), *(self.f(x) for x in r.sample(structs, 2)))
        return A.Assign(self.id(), p, self.time_expr(t, self.depth))

    def stmt(self, depth):
        if self.r.random() < (0.3 if self.FRAGMENT == 10 else 0.1):
            s = self.time_stmt()
            if s is not None:
                return s
        return super().stmt(depth)
