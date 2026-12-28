"""Tests of dates and times (block 3): hand-computed cases, rejections, the printer and the generator.

Run from TaktFuzz/:  python -m unittest discover -s tests
"""
import datetime
import random
import sys
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))

from taktfuzz.ast import scalars as A                                   # noqa: E402
from taktfuzz.ast import structs as S                                   # noqa: E402
from taktfuzz.ast import times as T                                     # noqa: E402
from taktfuzz.batch import Batch, differences, generate                 # noqa: E402
from taktfuzz.generator.cases import GENERATORS                         # noqa: E402
from taktfuzz.interpreter.scalars import Interpreter                    # noqa: E402
from taktfuzz.printer.scalars import Printer                            # noqa: E402
from taktfuzz.printer.times import constant, interval, literal          # noqa: E402
from taktfuzz.rules import scalars as R                                 # noqa: E402
from taktfuzz.rules import times as RT                                  # noqa: E402
from taktfuzz.runners.mosaic import milliseconds                        # noqa: E402
from taktfuzz.semantics import times as ST                              # noqa: E402

import test_e1                                                          # noqa: E402
import test_f10                                                         # noqa: E402

FIELDS = (("a", "int", 0), ("b", "int", 0), ("u", "uint", 0), ("sh", "short", 0), ("y", "byte", 0), ("k", "bool", 0),
          ("g", "double", "0.0"), ("r", "float", "0.0"), ("t", "time", 0), ("t2", "time", 0), ("c", "tod", 0),
          ("c2", "tod", 0), ("d", "date", 0), ("d2", "date", 0), ("s", "dt", 0), ("s2", "dt", 0),
          ("ta", "time[2]", [5, 7]), ("sa", "dt[1..2]", [0, 1000]), ("w", "W", {}))
SEC, MIN, HOUR, DAY = 1000, 60000, 3600000, 86400000


def ms(text):
    """Milliseconds of 2026-12-24 or 2026-12-24T18:00:00.5, by the standard library."""
    d = datetime.datetime.fromisoformat(text) - datetime.datetime(1970, 1, 1)
    return d.days * DAY + d.seconds * SEC + d.microseconds // 1000


class Times(test_f10.Extra):
    def case(self, *stmts, **init):
        fields = tuple(A.FieldDecl(n, t, init.get(n, v), special=t in ("float", "double")) for n, t, v in FIELDS)
        return A.Case(fields, (tuple(stmts),))

    def time(self, v):
        n = T.TimeLit(self.ids(), "time", abs(v), self.ids() % 6)
        return A.Neg(self.ids(), n) if v < 0 else n

    def tod(self, h, m=0, s=0, f=0):
        return T.TimeLit(self.ids(), "tod", h * HOUR + m * MIN + s * SEC + f, self.ids() % 2)

    def date(self, text):
        return T.TimeLit(self.ids(), "date", ms(text))

    def dt(self, text):
        return T.TimeLit(self.ids(), "dt", ms(text), self.ids() % 2)

    def of(self, x, prop):
        return T.TimeProp(self.ids(), self.x(x), prop)

    def make(self, kind, *args):
        return T.MakeTime(self.ids(), kind, tuple(self.x(v) for v in args))


class Arithmetic(Times):
    def test_time(self):
        self.assertEqual(self.value("t", self.bin("t", "+", self.time(1500)), t=-5000), -3500)
        self.assertEqual(self.value("t", self.bin("t", "-", "t2"), t=1, t2=3), -2)
        self.assertEqual(self.value("t", self.bin("t", "*", "a"), t=1500, a=-3), -4500)
        self.assertEqual(self.value("t", self.bin("y", "*", "t"), t=1500, y=200), 300000)
        self.assertEqual(self.value("t", self.bin("t", "/", "a"), t=-7, a=2), -3)       # toward zero
        self.assertEqual(self.value("t", A.Neg(self.ids(), self.x("t")), t=90061001), -90061001)

    def test_overflow_wraps(self):
        self.assertEqual(self.value("t", self.bin("t", "+", self.time(1)), t=2**31 - 1), -2**31)
        self.assertEqual(self.value("t", self.bin("t", "-", self.time(1)), t=-2**31), 2**31 - 1)
        self.assertEqual(self.value("t", self.bin("t", "*", "a"), t=100000, a=100000), 1410065408)
        self.assertEqual(self.value("t", A.Neg(self.ids(), self.x("t")), t=-2**31), -2**31)
        self.assertEqual(self.value("c", self.bin("c", "+", "t"), c=1, t=2**31 - 1), -2**31)

    def test_clock_does_not_wrap_at_midnight(self):
        self.assertEqual(self.value("c", self.bin("c", "+", self.time(2 * HOUR)), c=23 * HOUR), 25 * HOUR)
        self.assertEqual(self.value("c", self.bin(self.time(HOUR), "+", "c"), c=HOUR), 2 * HOUR)
        self.assertEqual(self.value("c", self.bin("c", "-", "t"), c=HOUR, t=2 * HOUR), -HOUR)
        self.assertEqual(self.value("t", self.bin("c", "-", "c2"), c=HOUR, c2=23 * HOUR), -22 * HOUR)

    def test_shift_of_a_date(self):
        end = ms("2026-11-24T23:59:59.999")
        self.assertEqual(self.value("s", self.bin("s", "+", self.time(1)), s=end), ms("2026-11-25"))
        self.assertEqual(self.value("s", self.bin("d", "+", self.time(18 * HOUR + 30 * MIN)), d=ms("2026-12-24")),
                         ms("2026-12-24T18:30:00"))
        self.assertEqual(self.value("s", self.bin(self.time(-1), "+", "d"), d=0), -1)
        self.assertEqual(self.value("s", self.bin("s", "-", "t"), s=0, t=DAY), -DAY)
        self.assertEqual(self.value("s", self.bin("d", "+", self.conv("time", "c")), d=ms("2026-12-24"), c=18 * HOUR),
                         ms("2026-12-24T18:00:00"))

    def test_difference_is_limited(self):
        self.assertEqual(self.value("t", self.bin("s", "-", "d"), s=ms("2026-12-24T18:00:00.5"), d=ms("2026-12-23")),
                         42 * HOUR + 500)
        self.assertEqual(self.value("t", self.bin("d", "-", "d2"), d=ms("2026-12-24"), d2=ms("2026-11-30")), 24 * DAY)
        self.assertEqual(self.value("t", self.bin("d", "-", "d2"), d=ms("2026-12-24"), d2=0), 2**31 - 1)
        self.assertEqual(self.value("t", self.bin("s", "-", "s2"), s=ms("0001-01-01"), s2=0), -2**31)

    def test_saturation(self):
        self.assertEqual(self.value("t", self.sat("Add", "t", self.time(10)), t=2**31 - 5), 2**31 - 1)
        self.assertEqual(self.value("t", self.sat("Sub", "t", self.time(10)), t=-2**31 + 5), -2**31)
        self.assertEqual(self.value("t", self.sat("Sub", "t", "t2"), t=5, t2=7), -2)

    def test_compound(self):
        self.assertEqual(self.values("t", self.add("t", self.time(500)), t=1000)[0], 1500)
        self.assertEqual(self.values("t", self.add("t", 3, "*"), t=1000)[0], 3000)
        self.assertEqual(self.values("c", self.add("c", "t", "-"), t=1000, c=500)[0], -500)
        self.assertEqual(self.values("s", self.add("s", self.time(-1)), s=DAY)[0], DAY - 1)

    def test_compare(self):
        self.assertEqual(self.value("k", self.cmp("t", "<", self.time(0)), t=-1), 1)
        self.assertEqual(self.value("k", self.cmp("d", "==", "s"), d=DAY, s=DAY), 1)
        self.assertEqual(self.value("k", self.cmp("s", ">", "d"), d=DAY, s=DAY + 1), 1)
        self.assertEqual(self.value("k", self.within("c", self.tod(10), self.tod(12)), c=12 * HOUR), 1)
        self.assertEqual(self.value("k", self.within("c", self.tod(10), self.tod(12)), c=12 * HOUR + 1), 0)
        self.assertEqual(self.value("k", self.one_of("s", "s2", "d"), s=DAY, d=DAY), 1)
        self.assertEqual(self.value("k", self.among("t", "ta"), t=7), 1)
        self.assertEqual(self.value("k", self.chain("d", "<", "s", "<=", "s2"), d=0, s=1, s2=1), 1)

    def test_ternary(self):
        tern = lambda *v: S.Ternary(self.ids(), *(self.x(i) for i in v))                # noqa: E731
        self.assertEqual(self.value("s", tern("k", "d", "s2"), k=1, d=DAY, s2=5), DAY)
        self.assertEqual(self.value("t", tern("k", "t", "t2"), t=1, t2=2), 2)


class Properties(Times):
    def test_calendar(self):
        for text, dow in (("2026-12-24", 4), ("2000-02-29", 2), ("1970-01-01", 4), ("1900-03-01", 4), ("0001-01-01", 1),
                          ("9999-12-31", 5)):
            y, m, d = map(int, text.split("-"))
            for name, want in (("Year", y), ("Month", m), ("Day", d), ("DayOfWeek", dow)):
                self.assertEqual(self.value("a", self.of("d", name), d=ms(text)), want, (text, name))
        self.assertEqual(self.value("a", self.of("s", "DayOfWeek"), s=-1), 3)           # @1970-01-01 - 1ms (T05)
        self.assertEqual(self.value("a", self.of("s", "Year"), s=-1), 1969)

    def test_clock(self):
        at = ms("2026-12-24T18:05:09.007")
        for name, want in (("Hour", 18), ("Minute", 5), ("Second", 9), ("Millisecond", 7)):
            self.assertEqual(self.value("a", self.of("s", name), s=at), want)
            self.assertEqual(self.value("a", self.of("c", name), c=at % DAY), want)
        self.assertEqual(self.value("a", self.of(self.bin("c", "+", self.time(2 * HOUR)), "Hour"), c=23 * HOUR), 25)
        negative = -(HOUR + 2 * MIN + 3 * SEC + 4)
        self.assertEqual([self.value("a", self.of("c", n), c=negative) for n in ("Hour", "Minute", "Second", "Millisecond")],
                         [-1, -2, -3, -4])
        self.assertEqual(self.value("a", self.of("s", "Hour"), s=-1), 23)

    def test_parts_of_dt(self):
        at = ms("1969-12-31T18:00:00.250")
        self.assertEqual(self.value("d", self.of("s", "Date"), s=at), -DAY)
        self.assertEqual(self.value("c", self.of("s", "TimeOfDay"), s=at), 18 * HOUR + 250)

    def test_totals(self):
        self.assertEqual(self.value("a", self.of("t", "TotalMilliseconds"), t=-5), -5)
        self.assertEqual(self.value("g", self.of("t", "TotalSeconds"), t=1500), 1.5)
        self.assertEqual(self.value("g", self.of("t", "TotalMinutes"), t=-90000), -1.5)
        self.assertEqual(self.value("g", self.of("t", "TotalHours"), t=5400000), 1.5)
        self.assertEqual(self.value("g", self.of("t", "TotalDays"), t=21600000), 0.25)
        self.assertEqual(self.value("g", self.of(self.time(1500), "TotalSeconds")), 1.5)


class Conversions(Times):
    def test_milliseconds(self):
        self.assertEqual(self.value("a", self.conv("int", self.time(1500))), 1500)
        self.assertEqual(self.value("sh", self.conv("short", "t"), t=65537), 1)
        self.assertEqual(self.value("u", self.conv("uint", "t"), t=-1), 2**32 - 1)
        self.assertEqual(self.value("t", self.conv("time", "u"), u=2**32 - 1), -1)
        self.assertEqual(self.value("c", self.conv("tod", "t"), t=-7), -7)
        self.assertEqual(self.value("t", self.conv("time", "c"), c=9), 9)

    def test_seconds(self):
        self.assertEqual(self.value("a", self.conv("int", "s"), s=1499), 1)
        self.assertEqual(self.value("a", self.conv("int", "s"), s=1501), 2)
        self.assertEqual(self.value("a", self.conv("int", "s"), s=-1499), -1)
        self.assertEqual(self.value("a", self.conv("int", "d"), d=-DAY), -86400)
        self.assertEqual(self.value("u", self.conv("uint", "d"), d=ms("2100-01-01")), 4102444800)
        self.assertEqual(self.value("s", self.conv("dt", "a"), a=-1), -1000)
        self.assertEqual(self.value("d", self.conv("date", "a"), a=-1), -DAY)
        self.assertEqual(self.value("d", self.conv("date", "a"), a=86399), 0)

    def test_dt(self):
        self.assertEqual(self.value("d", self.conv("date", "s"), s=-1), -DAY)
        self.assertEqual(self.value("c", self.conv("tod", "s"), s=-1), DAY - 1)
        self.assertEqual(self.value("s", "d", d=DAY), DAY)


class Composed(Times):
    def test_valid(self):
        self.assertEqual(self.value("d", self.make("date", "a", 12, 24), a=2026), ms("2026-12-24"))
        self.assertEqual(self.value("d", self.make("date", "a", 2, 29), a=2024), ms("2024-02-29"))
        self.assertEqual(self.value("c", self.make("tod", 18, "a", 0), a=30), 18 * HOUR + 30 * MIN)
        self.assertEqual(self.value("c", self.make("tod", 18, 30, 0, "a"), a=500), 18 * HOUR + 30 * MIN + 500)
        self.assertEqual(self.value("s", self.make("dt", 2026, 12, 24, 18, "a", 0), a=30), ms("2026-12-24T18:30:00"))
        self.assertEqual(self.value("s", self.make("dt", 1, 1, 1, 0, 0, 0, "a"), a=999), ms("0001-01-01T00:00:00.999"))
        self.assertEqual(self.value("d", self.make("date", 2026, 12, 24)), ms("2026-12-24"))

    def test_invalid_part_gives_zero(self):
        for a in (1900, 2100, 2023, 0, 10000, -1):
            self.assertEqual(self.value("d", self.make("date", "a", 2, 29), a=a, d=DAY), 0)
        self.assertEqual(self.value("d", self.make("date", 2026, "a", 31), a=4, d=DAY), 0)
        self.assertEqual(self.value("d", self.make("date", 2026, "a", 31), a=13, d=DAY), 0)
        self.assertEqual(self.value("c", self.make("tod", "a", 0, 0), a=24, c=1), 0)
        self.assertEqual(self.value("c", self.make("tod", 0, 0, 0, "a"), a=1000, c=1), 0)
        self.assertEqual(self.value("s", self.make("dt", 2026, 12, 24, 18, "a", 0), a=60, s=1), 0)
        self.assertEqual(self.value("s", self.make("dt", 2026, 2, "a", 18, 0, 0), a=29, s=1), 0)

    def test_left_to_right_once(self):
        i = lambda: self.inc("a")                                                       # noqa: E731
        self.assertEqual(self.values(["d", "a"], self.set("d", self.make("date", 2026, i(), i())), a=3),
                         [ms("2026-03-04"), 5])


class Rejections(Times):
    def test_operators(self):
        for e in (self.bin("t", "%", 3), self.bin(3, "/", "t"), self.bin("t", "/", "t2"), self.bin("t", "+", 1),
                  self.bin("c", "+", "c2"), self.bin("t", "-", "c"), self.bin("c", "*", 2), self.bin("d", "+", "d2"),
                  self.bin("t", "-", "d"), self.bin("d", "*", 2)):
            self.rejected("TK2002", self.set("t", e))
        self.rejected("TK2003", self.set("d", A.Neg(self.ids(), self.x("d"))))
        for a, b in (("t", "c"), ("d", "t"), ("c", "s"), ("t", "a")):
            self.rejected("TK2002", self.set("k", self.cmp(a, "==", b)))
        self.rejected("TK2051", self.set("k", self.within("t", "c", "c2")))
        self.rejected("TK2067", self.set("c", self.sat("Add", "c", "t")))

    def test_constants(self):
        self.rejected("TK2004", self.set("t", self.bin(self.time(2**31 - 1), "+", self.time(1))))
        self.rejected("TK2004", self.set("t", self.bin(self.time(DAY), "*", 25)))
        self.rejected("TK0007", self.set("t", T.TimeLit(self.ids(), "time", 2**31)))
        self.assertEqual(self.value("t", self.time(-2**31)), -2**31)
        self.assertEqual(self.value("t", self.bin(self.date("2026-12-24"), "-", self.date("1970-01-01"))), 2**31 - 1)

    def test_conversions(self):
        self.rejected("TK2001", self.set("t", "a"))
        self.rejected("TK2001", self.set("a", "t"))
        self.rejected("TK2001", self.set("d", "s"))
        for t, v in (("tod", "d"), ("date", "c"), ("dt", "c"), ("time", "r"), ("float", "t"), ("bool", "t")):
            self.rejected("TK2023", self.set("a", self.conv(t, v)))

    def test_properties(self):
        for x, name in (("d", "Hour"), ("t", "Hour"), ("c", "Year"), ("d", "Date"), ("a", "Year"), ("s", "TotalSeconds")):
            self.rejected("TK1007", self.set("a", self.of(x, name)))

    def test_composed(self):
        self.rejected("TK2109", self.set("d", self.make("date", 1, 2)))
        self.rejected("TK2109", self.set("s", self.make("dt", 1, 1, 1)))
        self.rejected("TK2001", self.set("d", self.make("date", "r", 1, 2)))
        for args in ((2026, 4, 31), ("a", 13, 1), ("a", 2, 30), (0, 1, 1), (2023, 2, 29), ("a", "b", 32)):
            self.rejected("TK0010", self.set("d", self.make("date", *args)))
        self.rejected("TK0010", self.set("c", self.make("tod", 24, "a", 0)))


class Text(Times):
    def test_literals(self):
        texts = [interval(90061001, k) for k in range(6)]
        self.assertEqual(texts, ["90061001ms", "1d1h1m1s1ms", "1d_1h_1min_1s_1ms", "90061.001s", "1501m1.001s",
                                 "90_061_001ms"])
        self.assertEqual([interval(5400000, k) for k in (1, 3)], ["1h30m", "1.5h"])
        self.assertEqual([interval(0, k) for k in range(6)], ["0ms"] * 6)
        self.assertEqual(constant("time", -5000), "-5000ms")
        self.assertEqual([literal("tod", 79200000, k) for k in (0, 1)], ["@22:00", "@22:00:00"])
        self.assertEqual([literal("tod", 500, k) for k in (0, 1)], ["@00:00:00.5", "@00:00:00.500"])
        self.assertEqual(literal("dt", ms("0001-01-01T18:00:00"), 0), "@0001-01-01T18:00")

    def test_texts_mean_the_value(self):
        """The printed intervals read back by another implementation."""
        import re
        unit = {"d": DAY, "h": HOUR, "m": MIN, "min": MIN, "s": SEC, "ms": 1}
        rng = random.Random(3)
        for _ in range(3000):
            v = rng.choice([rng.randrange(2**31), rng.randrange(10**6) * 100, rng.randrange(2000) * MIN])
            for k in range(6):
                text = interval(v, k).replace("_", "")
                got = sum(round(float(x) * unit[u] * 1000) for x, u in re.findall(r"([\d.]+)(ms|min|[dhms])", text))
                self.assertEqual(got, v * 1000, text)

    def test_calendar_against_the_library(self):
        rng = random.Random(4)
        first = datetime.date(1, 1, 1).toordinal()
        for n in [0, 58, 59, 60, 365, 3652058] + [rng.randrange(3652059) for _ in range(5000)]:
            d = datetime.date.fromordinal(first + n)
            v = (n + first - datetime.date(1970, 1, 1).toordinal()) * DAY
            self.assertEqual(ST.to_date(v), (d.year, d.month, d.day))
            self.assertEqual(ST.from_date(d.year, d.month, d.day), v)
            self.assertEqual(ST.prop("DayOfWeek", v + DAY - 1, "dt"), d.isoweekday())
        for y, m, d in ((1900, 2, 29), (2100, 2, 29), (2026, 4, 31), (0, 1, 1), (10000, 1, 1), (2026, 0, 1)):
            self.assertIsNone(ST.from_date(y, m, d))

    def test_program_and_observation(self):
        c = self.case(self.set("s", self.dt("2026-12-24T18:00:00.123")), self.set("t", self.time(7)))
        b = Batch([c], 1)
        text = b.program()
        for line in ("struct W", "obsT[", "= (int)c0.t;", "dt[1..2] sa = [@1970-01-01T00:00, @1970-01-01T00:00:01];"):
            self.assertIn(line, text)
        got = b.expected()
        self.assertIn(ms("2026-12-24T18:00:00.123"), got)
        self.assertEqual(milliseconds(ms("2026-12-24T18:00:00.123") / 1000), ms("2026-12-24T18:00:00.123"))
        self.assertEqual(differences([5], [milliseconds(0.0054)]), [0])


class Sources(test_e1.Provenance):
    def test_sources(self):
        for rules in (RT.RULES, ST.RULES):
            for rid, (source, statement) in rules.items():
                self.assertTrue(statement)
                self.resolve(source)


class Generator(unittest.TestCase):
    def test_semantic_rules_used(self):
        used = set()
        for seed in range(8):
            for c in generate(seed, cases=10, fragment=10).cases:
                it = Interpreter(c, R.check_case(c), trace=True)
                for k in range(len(c.steps)):
                    it.run_step(k)
                used |= {r for _, r in it.trace}
        self.assertEqual(set(ST.RULES) - used, set())

    def test_json(self):
        for c in GENERATORS[10](random.Random(5)).make(), GENERATORS[10](random.Random(6)).make():
            again = A.from_json(A.to_json(c))
            self.assertEqual(Printer().block(again.steps[0], ""), Printer().block(c.steps[0], ""))


class Minimizer(Times):
    def test_shrinks_to_the_construct(self):
        from taktfuzz.minimizer import core as MIN
        case, _ = MIN.minimize(self.case(self.set("t", self.bin("t", "+", "t2")), self.set(
            "s", self.make("dt", 2026, "a", "b", 1, 2, 3))), lambda cs: ["dt(" in MIN.program(x) for x in cs],
            log=lambda *_: None)
        self.assertEqual([type(n).__name__ for n in A.walk(case.steps)][:3], ["Assign", "Field", "MakeTime"])


if __name__ == "__main__":
    unittest.main()
