"""Productions without the filter of `rules/` (ch. 3.3), shared by the modes Invalid and Exploratory.

They build syntactically sensible nodes of any type in any context: fields, elements and members of every type,
literals of every kind (also out of range), every operator, conversions to every scalar type, `?:`, `++`/`--`,
compound assignments. Whether the result is valid is decided afterwards: by the model (`check_case`) and by `takt`.
"""
from ..ast import bits as AB
from ..ast import bounds as AN
from ..ast import jsons as J
from ..ast import reals as AR
from ..ast import reactive as X
from ..ast import scalars as A
from ..ast import strings as AS
from ..ast import structs as AT
from ..ast import times as AM
from ..ast import world
from ..ast.types import ENUMS, ArrT, StructT, is_register, parse

INT_LITERALS = [0, 1, 2, 7, 31, 32, 40, 127, 128, 255, 256, 32767, 32768, 65535, 65536, 2147483647, 2147483648,
                4294967295, 4294967296, 99999999999]
REAL_LITERALS = ["0.5", "2.0", "1e3", "3.4e38", "1e39", "1e-50", "0.1"]
STRINGS = ["", "a", "hello", "abcdefghijklmnopqrstuvwxyz0123456789"]
BINARY = ["+", "-", "*", "/", "%", "&", "|", "^", "<<", ">>"]
COMPARE = ["==", "!=", "<", "<=", ">", ">="]
CONVERT = ["sbyte", "byte", "short", "ushort", "int", "uint", "float", "double", "bool", "word", "dword",
           "time", "tod", "date", "dt", "string"]
MOMENTS = {"time": [0, 1, 1500, 5400000, 2147483647], "tod": [0, 43200000, 86399999],
           "date": [0, -86400000, 1798070400000], "dt": [0, 1798070400001]}
TIME_PROPS = ["Year", "Month", "Day", "DayOfWeek", "Hour", "Minute", "Second", "Millisecond", "Date", "TimeOfDay",
              "TotalMilliseconds", "TotalSeconds", "TotalHours"]


class Unfiltered:
    def __init__(self, rng, case, nid):
        self.r = rng
        self.case = case
        self.nid = nid
        self.fields = [f for f in case.fields if not f.mode]

    def id(self):
        self.nid += 1
        return self.nid

    # --- places and leaves of any type

    def place(self, depth=1):
        f = self.r.choice(self.fields)
        p = A.Field(self.id(), f.name)
        try:
            t = parse(f.type)
        except ValueError:
            return p
        if depth > 0 and self.r.random() < 0.5:
            if isinstance(t, ArrT) and (t.bounds is not None or self.r.random() < 0.05):
                ks = [self.index_near(lo, hi) for lo, hi in (t.dims if t.n else ((0, 0),))]
                if self.r.random() < 0.15:              # another number of indices
                    ks = ks + [self.index_near(0, 1)] if len(ks) == 1 or self.r.random() < 0.5 else ks[:-1]
                return AT.Index(self.id(), p, ks[0]) if len(ks) == 1 else AN.IndexN(self.id(), p, tuple(ks))
            if isinstance(t, ArrT):
                n = t.n or 1
                idx = A.Lit(self.id(), self.r.choice([0, n - 1, n])) if self.r.random() < 0.7 else self.expr(0)
                return AT.Index(self.id(), p, idx)
            if isinstance(t, StructT):
                return AT.Member(self.id(), p, self.r.choice(world.struct_fields(t))[0])
            if self.r.random() < (0.5 if is_register(t) else 0.1):
                n = getattr(t, "bits", 32)
                if self.r.random() < 0.5:
                    return AT.Index(self.id(), p, self.index_near(0, n - 1))
                return AB.BitRange(self.id(), p, self.r.choice([0, 1, n - 1, n]), self.r.choice([0, 3, n - 1, n]))
        return p

    def index_near(self, lo, hi):
        return self.expr(0) if self.r.random() < 0.3 else self.number(self.r.choice([lo, hi, lo - 1, hi + 1]))

    def number(self, v):
        return A.Neg(self.id(), A.Lit(self.id(), -v)) if v < 0 else A.Lit(self.id(), v)

    def enum_literal(self):
        t = self.r.choice(list(ENUMS.values()))
        return AB.EnumLit(self.id(), t.name, self.r.choice(t.members)[0])

    def time_literal(self):
        t = self.r.choice(list(MOMENTS))
        return AM.TimeLit(self.id(), t, self.r.choice(MOMENTS[t]), self.r.randrange(6))

    def time_expr(self, d):
        """The constructs of dates and times (block 3) over operands of any type."""
        r = self.r
        if r.random() < 0.5:
            return AM.TimeProp(self.id(), self.time_literal() if r.random() < 0.5 else self.expr(d), r.choice(TIME_PROPS))
        t = r.choice(["date", "tod", "dt"])
        n = {"date": 3, "tod": r.choice([3, 4]), "dt": r.choice([6, 7])}[t] + r.choice([0, 0, 0, 0, -1, 1])
        return AM.MakeTime(self.id(), t, tuple(self.number(r.choice([1, 2, 12, 23, 31])) if r.random() < 0.8
                                               else self.expr(d) for _ in range(n)))

    def interval(self):
        return AM.TimeLit(self.id(), "time", self.r.choice([1, 10, 50])) if self.r.random() < 0.9 else self.leaf()

    def reactive(self, d):
        """The reactive constructs (block 3) over operands of any type."""
        r = self.r
        k = r.randrange(12)
        if k < 3:
            return X.Sample(self.id(), r.choice(["rising", "falling", "changed", "prev"]), self.expr(d))
        if k == 3:
            return X.Duration(self.id(), self.expr(d))
        if k == 4:
            return X.After(self.id(), self.expr(d), self.interval())
        if k == 5:
            return X.CycleProp(self.id(), r.choice(["Now", "Delta", "Count", "First", "first"]))
        if k == 6:
            return X.Elapsed(self.id(), self.expr(d))
        node = r.choice([lambda: X.Pulse(self.id(), self.interval()), lambda: X.Delay(self.id(), self.interval()),
                         lambda: X.Blink(self.id(), self.interval(), None), lambda: X.Every(self.id(), self.interval()),
                         lambda: X.Hold(self.id(), self.expr(d), self.interval())])
        if k == 7:
            return X.Repeat(self.id(), node() if r.random() < 0.5 else self.expr(d), self.number(r.choice([0, 1, 3, -1])))
        if k == 8:
            return X.Then(self.id(), (node(), node()))
        if k == 9:
            return node()
        return X.Control(self.id(), node() if r.random() < 0.8 else self.expr(d),
                         *(self.expr(d) if r.random() < 0.4 else None for _ in range(2)), self.expr(d))

    def new_expr(self, d):
        """The constructs of block 2 over operands of any type."""
        r = self.r
        k = r.randrange(15)
        if k > 12:
            return self.text(d)
        if k > 9:
            return self.reactive(d)
        if k > 7:
            return self.time_expr(d)
        if k == 0:
            m = r.choice([2, 2, 3])
            return AN.Chain(self.id(), tuple(r.choice(COMPARE[2:]) for _ in range(m)),
                            tuple(self.expr(d) for _ in range(m + 1)))
        if k == 1:
            return AN.InRange(self.id(), self.expr(d), self.expr(d), self.expr(d))
        if k == 2:
            return AN.InList(self.id(), self.expr(d), tuple(self.expr(d) for _ in range(r.randint(0, 3))))
        if k == 3:
            return AN.InArray(self.id(), self.expr(d), self.place(0))
        if k == 4:
            return AN.Saturate(self.id(), r.choice(["saturatingAdd", "saturatingSub"]), self.expr(d), self.expr(d))
        if k == 5:
            which = r.choice(["Length", "Rank", "LowerBound", "GetLength", "GetUpperBound"])
            return AN.ArrProp(self.id(), self.place(0), which, r.randint(-1, 2) if which.startswith("Get") else None)
        if k == 6:
            fn = r.choice(["clamp", "clamp", "abs"])
            return AR.MathFn(self.id(), fn, tuple(self.expr(d) for _ in range(3 if fn == "clamp" else 1)))
        return AB.HasFlag(self.id(), r.choice(["HasAny", "HasAll"]), self.expr(d), self.expr(d))

    def text(self, d):
        """Templates, serialize and the reads of JSON over operands and targets of any type (block 5)."""
        r = self.r
        k = r.randrange(6)
        if k < 3:
            mode = r.choice(["", "compact", "json", "json"])
            hole = AS.Hole(self.id(), r.choice(["", "[", '{"a": ']), self.expr(min(d, 1)), r.choice(["", "", "D2", "F1"]))
            return AS.Template(self.id(), mode, (hole,), {"": " x", "[": "]", '{"a": ': "}"}[hole.pre])
        if k == 3:
            return J.Serialize(self.id(), self.place())
        message = AS.StrLit(self.id(), r.choice(['{"a":1}', "[1,2]", '{"b":"x"}'])) if r.random() < 0.8 else self.expr(0)
        if k == 4:
            return J.JsonRead(self.id(), r.choice(["tryGet", "tryGet", "deserialize"]), message, path=r.choice(["a", "b", "[1]", "a.b"]),
                              target=self.place(), utf8=r.random() < 0.3)
        entries = tuple(J.Entry(self.id(), key, r.random() < 0.5, self.place(), self.literal() if r.random() < 0.3 else None,
                                self.place(0) if r.random() < 0.2 else None) for key in r.sample("abc", r.randint(1, 2)))
        return J.JsonRead(self.id(), "parse", message, entries)

    def literal(self):
        k = self.r.random()
        if k < 0.45:
            v = A.Lit(self.id(), self.r.choice(INT_LITERALS))
            return A.Neg(self.id(), v) if self.r.random() < 0.2 else v
        if k < 0.6:
            return A.BoolLit(self.id(), self.r.random() < 0.5)
        if k < 0.8:
            return AR.RealLit(self.id(), self.r.choice(REAL_LITERALS))
        if k < 0.88:
            return AS.StrLit(self.id(), self.r.choice(STRINGS))
        if k < 0.92:
            return self.enum_literal()
        if k < 0.97:
            return self.time_literal()
        return AR.Special(self.id(), self.r.choice(["float", "double"]),
                          self.r.choice(["NaN", "PositiveInfinity", "NegativeInfinity"]))

    def leaf(self):
        return self.place() if self.r.random() < 0.6 else self.literal()

    # --- expressions of any type

    def expr(self, depth):
        if depth <= 0 or self.r.random() < 0.3:
            return self.leaf()
        k = self.r.random()
        d = depth - 1
        if self.r.random() < 0.2:
            return self.new_expr(d)
        if k < 0.35:
            return A.Binary(self.id(), self.r.choice(BINARY), self.expr(d), self.expr(d))
        if k < 0.5:
            return A.Compare(self.id(), self.r.choice(COMPARE), self.expr(d), self.expr(d))
        if k < 0.58:
            return A.Logic(self.id(), self.r.choice(["&&", "||"]), self.expr(d), self.expr(d))
        if k < 0.72:
            return A.Convert(self.id(), self.r.choice(CONVERT), self.expr(d))
        if k < 0.8:
            return self.r.choice([A.Neg, A.BitNot, A.Not])(self.id(), self.expr(d))
        if k < 0.88:
            return AT.Ternary(self.id(), self.expr(d), self.expr(d), self.expr(d))
        if k < 0.92:
            return AT.IncDec(self.id(), self.r.choice(["++", "--"]), self.r.random() < 0.5, self.place())
        if k < 0.96:
            return AR.RealProp(self.id(), self.r.choice(["IsNaN", "IsFinite", "IsInfinity"]), self.expr(d))
        return AS.StrProp(self.id(), self.r.choice(["Length", "Capacity", "IsEmpty"]), self.expr(d))

    # --- statements

    def stmt(self, depth=2):
        if self.r.random() < 0.15:
            return A.Assign(self.id(), self.place(), self.text(depth - 1))
        k = self.r.random()
        if k < 0.5:
            return A.Assign(self.id(), self.place(), self.expr(depth))
        if k < 0.75:
            return A.Compound(self.id(), self.place(), self.r.choice(BINARY), self.expr(depth))
        if k < 0.8:
            return AB.FlagsCall(self.id(), self.place(), self.r.choice(["Set", "Clear", "Toggle"]), self.expr(depth - 1))
        if k < 0.9:
            return A.If(self.id(), self.expr(depth), (A.Assign(self.id(), self.place(), self.expr(depth - 1)),), ())
        return AT.IncDec(self.id(), self.r.choice(["++", "--"]), self.r.random() < 0.5, self.place())
