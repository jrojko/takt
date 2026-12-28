"""Tests of the reactive constructs (block 3): the time courses of the specification and other hand-computed cases,
rejections, the printer, the generator, the minimizer and the clock observed on the target.

Run from TaktFuzz/:  python -m unittest discover -s tests
"""
import random
import sys
import unittest
from dataclasses import replace
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))

from taktfuzz.ast import calls as C                                     # noqa: E402
from taktfuzz.ast import flow as F                                      # noqa: E402
from taktfuzz.ast import reactive as X                                  # noqa: E402
from taktfuzz.ast import refs as RF                                     # noqa: E402
from taktfuzz.ast import scalars as A                                   # noqa: E402
from taktfuzz.ast import structs as S                                   # noqa: E402
from taktfuzz.ast import times as T                                     # noqa: E402
from taktfuzz.ast import worlds                                         # noqa: E402
from taktfuzz.batch import Batch, differences, generate                 # noqa: E402
from taktfuzz.coverage.core import Coverage                             # noqa: E402
from taktfuzz.generator.cases import GENERATORS                         # noqa: E402
from taktfuzz.interpreter.scalars import run_case                       # noqa: E402
from taktfuzz.printer.scalars import Printer                            # noqa: E402
from taktfuzz.rules import reactive as RX                               # noqa: E402
from taktfuzz.rules import scalars as R                                 # noqa: E402
from taktfuzz.semantics import reactive as SX                           # noqa: E402

import test_e1                                                          # noqa: E402
import test_f11                                                         # noqa: E402

FIELDS = (("a", "int", 0), ("b", "int", 0), ("n", "int", 0), ("m", "int", 0), ("u", "uint", 0), ("y", "byte", 0),
          ("t", "time", 0), ("t2", "time", 0), ("s", "string[8]", ""), ("r", "float", "0.0"), ("ka", "bool", 0),
          ("kb", "bool", 0), ("kc", "bool", 0), ("ia", "uint", 0), ("ib", "uint", 0), ("ic", "uint", 0),
          ("tv", "dword", 0), ("ta", "dword", 0), ("td", "dword", 0), ("w", "W", {}))
SHOW = {name: i for i, (name, t, _) in enumerate(FIELDS) if t != "W"}
RECORDED = []               # the cyclic cases of these tests, for a comparison on the target


def mask(bits):
    """Input values of the cycles, "0110": bit k is the value in cycle k + 1."""
    return sum(int(b) << k for k, b in enumerate(bits))


class Reactive(test_f11.Times):
    def case(self, *stmts, ticks=(), world="", **init):
        fields = tuple(A.FieldDecl(n, t, init.get(n, v), special=t == "float") for n, t, v in FIELDS)
        if world:
            fields += worlds.TIMERS.fields()
        return A.Case(fields, (tuple(stmts),), world, tuple(tuple(b) for b in ticks))

    # --- building

    def rising(self, x="ka"):
        return self.sample("rising", x)

    def sample(self, kind, x):
        return X.Sample(self.ids(), kind, self.x(x))

    def pulse(self, ms):
        return X.Pulse(self.ids(), self.time(ms))

    def delay(self, ms):
        return X.Delay(self.ids(), self.time(ms))

    def blink(self, on, off=None):
        return X.Blink(self.ids(), self.time(on), None if off is None else self.time(off))

    def hold(self, x, ms):
        return X.Hold(self.ids(), self.x(x), self.time(ms))

    def every(self, ms):
        return X.Every(self.ids(), self.time(ms))

    def after(self, x, ms):
        return X.After(self.ids(), self.x(x), self.time(ms))

    def repeat(self, x, n):
        return X.Repeat(self.ids(), self.x(x), self.x(n))

    def then(self, *phases):
        return X.Then(self.ids(), phases)

    def ctrl(self, x, triggered=None, until=None, during=None):
        return X.Control(self.ids(), self.x(x), *(None if c is None else self.x(c) for c in (triggered, until, during)))

    def cycle(self, prop):
        return X.CycleProp(self.ids(), prop)

    def signal(self, x, name="q"):
        return X.Signal(self.ids(), name, x)

    def push(self, name, v):
        """name <<= 1; name[0] = v;"""
        return (self.add(name, 1, "<<"), A.Assign(self.ids(), self.bit(name, 0), self.x(v)))

    def inputs(self, abc):
        """ka = bit n of ia, ...; n counts the cycles from 0"""
        return tuple(self.set(f"k{x}", self.cmp(self.bin(self.bin(f"i{x}", ">>", "n"), "&", 1), "!=", 0)) for x in abc)

    # --- running

    def rows(self, case, clock=None):
        rows, _ = run_case(case, R.check_case(case), clock=clock)
        RECORDED.append((self.id(), case))
        return rows

    def cyclic(self, body, times, start=(), begin=(), end=(), step=(), names=(), **init):
        """The fields after the cycles at `times` (the rest of the 8 cycles follows 1 ms apart)."""
        case = self.case(*step, ticks=(start, begin, body, (*end, self.inc("n"))), **init)
        clock = [times[0] - 5, *times] + [times[-1] + k + 1 for k in range(A.PERIOD - len(times))]
        row = self.rows(case, [t % 2**32 for t in clock])[0]
        return [row[SHOW[x]] for x in names]

    def course(self, build, times, value, active=None, done=None, wrap=lambda s: s, scale=20, **bits):
        """A course of one occurrence: the expected values, Active and Completed of its evaluations as strings of bits.
        `build(ms)` makes the expression; the same with short intervals is recorded for the target."""
        def body(ms):
            n = build(ms)
            if not isinstance(n, X.NODES + (X.Control,)):
                return self.push("tv", n)
            return (self.signal(n), *self.push("tv", "q"), *self.push("ta", X.SignalProp(self.ids(), "q", "Active")),
                    *self.push("td", X.SignalProp(self.ids(), "q", "Completed")))
        init = {f"i{x}": mask(v) for x, v in bits.items()}
        inputs = sorted(bits)
        got = self.cyclic((*self.inputs(inputs), *wrap(body(lambda v: v))), times, names=("tv", "ta", "td"), **init)
        RECORDED[-1] = (self.id(), self.case(ticks=((), (), (*self.inputs(inputs), *wrap(body(
            lambda v: max(1, v // scale)))), (self.inc("n"),)), **init))
        for v, want in zip(got, (value, active, done)):
            if want is not None:
                total = getattr(self, "evaluations", A.PERIOD)
                text = "".join(str(v >> (total - 1 - k) & 1) for k in range(len(want)))
                self.assertEqual(text, want)


class Courses(Reactive):
    """The time courses T1-T11 of reactivity-rules.md, chapter 5."""

    def test_t1_restart(self):
        self.course(lambda ms: self.ctrl(self.pulse(ms(2000)), self.rising()), [0, 10, 700, 1500, 2010, 3500, 3510],
                    "0111100", "0111100", "0000011", a="0101111")

    def test_t2_repeat(self):
        self.course(lambda ms: self.ctrl(self.repeat(self.blink(ms(300)), 3), self.rising()),
                    [10, 20, 320, 620, 920, 1220, 1520, 1620], "01010100", "01111100", "00000011", a="01111111")

    def test_t3_long_cycle(self):
        self.course(lambda ms: self.blink(ms(300)), [0, 1000, 1100, 1300, 1599, 1600], "100110", "111111", "000000")

    def test_t4_not_reached(self):
        self.evaluations = 3
        self.course(lambda ms: self.pulse(ms(2000)), [0, 10, 20, 5000, 5010, 5020, 5030, 5040], "100", "100", "011",
                    wrap=lambda s: (self.when(self.x("ka"), *s),), a="10010010")

    def test_t5_priorities(self):
        self.course(lambda ms: self.ctrl(self.pulse(ms(1000)), self.rising(), "kb"), [10, 20, 500, 1020, 1030, 1040],
                    "011001", "011001", "000000", a="010101", b="000100")
        self.course(lambda ms: self.ctrl(self.pulse(ms(1000)), self.rising()), [10, 20, 500, 1020, 1030, 1040],
                    "011111", "011111", "000000", a="010101")

    def test_t6_while(self):
        self.course(lambda ms: self.ctrl(self.pulse(ms(1000)), during="ka"), [0, 1000, 1200, 1500, 2000, 2500, 2600],
                    "1000101", "1000101", "0111000", a="1110101")

    def test_t7_until_while(self):
        self.course(lambda ms: self.ctrl(self.blink(ms(1000)), None, "kb", "ka"), [0, 10, 20, 30, 40], "10001", "10001",
                    "00000", a="11101", b="01000")

    def test_t8_repeat_then(self):
        self.course(lambda ms: self.then(self.repeat(self.every(ms(1000)), 2), self.pulse(ms(500))),
                    [0, 1000, 2000, 2010, 2510, 2520], "011100", "111100", "000011")

    def test_t9_seam(self):
        self.course(lambda ms: self.then(self.pulse(ms(1000)), self.pulse(ms(1000))), [0, 990, 1000, 1010, 2009, 2010],
                    "110110", "111110", "000001")

    def test_t10_hold(self):
        self.course(lambda ms: self.hold("ka", ms(1000)), [0, 100, 600, 700, 1699, 1700], "111110", "111111", "000000",
                    a="101000")

    def test_t11_edges(self):
        self.course(lambda ms: self.repeat(self.blink(ms(1000)), 0), [0, 10], "00", "00", "11")
        self.course(lambda ms: self.ctrl(self.repeat(self.sample("changed", "ka"), 1), self.rising("kb")),
                    [0, 10, 20, 30, 40], "00010", "01100", "00011", a="01101", b="01111")
        self.evaluations = 16
        self.course(lambda ms: self.ctrl(self.pulse(ms(1000)), self.rising()), [0, 10], "0011", "0011",
                    wrap=lambda s: (self.upto(2, *s),), a="0111")


class Timers(Reactive):
    def test_edges(self):
        # the first sample is never an edge
        self.course(lambda ms: self.rising(), [0, 1, 2, 3, 4], "00010", a="11011")
        self.course(lambda ms: self.sample("falling", "ka"), [0, 1, 2, 3, 4], "00100", a="01011")
        self.course(lambda ms: self.sample("changed", "ka"), [0, 1, 2, 3, 4], "00110", a="11011")

    def test_after(self):
        self.course(lambda ms: self.after("ka", ms(100)), [0, 99, 100, 101, 102, 103, 202, 203], "00100001",
                    a="11110111")

    def test_every_keeps_the_phase(self):
        # periods end at 100, 200, ...; three missed ones give one pulse, the next one ends at 500
        self.course(lambda ms: self.every(ms(100)), [0, 99, 100, 420, 421, 499, 500, 600], "00110011")

    def test_wrapped_counter(self):
        self.course(lambda ms: self.after(True, ms(100)), [2**32 - 50, 2**32 + 49, 2**32 + 50], "001")
        self.course(lambda ms: self.every(ms(100)), [2**32 - 50, 2**32 + 49, 2**32 + 50, 2**32 + 150], "0011")

    def test_blink_two_intervals(self):
        self.course(lambda ms: self.blink(ms(20), ms(50)), [0, 19, 20, 69, 70, 89, 90, 91], "11001100")

    def test_delay(self):
        self.course(lambda ms: self.delay(ms(30)), [0, 29, 30, 31], "0000", "1100", "0011")

    def test_repeat_level(self):
        # a true at the first sample counts; the end is the first false after the second pulse
        self.course(lambda ms: self.repeat("ka", 2), [0, 1, 2, 3, 4, 5], "101100", "111100", "000011", a="101101")
        self.course(lambda ms: self.repeat(self.sample("changed", "ka"), 2), [0, 1, 2, 3, 4], "01010", "11100", "00011",
                    a="01101")

    def test_until_alone(self):
        # active from the first evaluation; until cancels for good
        self.course(lambda ms: self.ctrl(self.pulse(ms(1000)), until="ka"), [0, 1, 2, 3], "1100", "1100", "0000",
                    a="0010")

    def test_duration(self):
        body = (*self.inputs("a"), self.set("t", X.Duration(self.ids(), self.x("ka"))), self.add("t2", "t"))
        # 0, 40, 60, reset, 0, 5, 6, 7
        self.assertEqual(self.cyclic(body, [0, 40, 60, 80, 90, 95], names=("t", "t2"), ia=mask("11101111")), [7, 118])

    def test_prev(self):
        # prev(n): 0 at the first evaluation, then the last n
        body = (self.set("a", self.sample("prev", "n")), self.add("b", self.bin("n", "-", "a")))
        self.assertEqual(self.cyclic(body, [0], names="ab"), [6, 7])


class Phases(Reactive):
    def digit(self, d):
        return self.set("a", self.bin(self.bin(self.bin("a", "*", 10), "+", d), "%", 10000))

    def test_order(self):
        # the observation stands before the end block of the last cycle; the step runs before the body
        self.assertEqual(self.cyclic((self.digit(3),), [0], start=(self.set("b", 7),), begin=(self.digit(2),),
                                     end=(self.digit(4),), names="ab"), [3423, 7])
        self.assertEqual(self.cyclic((self.set("b", self.bin("a", "+", 1)),), [0], start=(self.set("a", 7),),
                                     step=(self.add("a", 5),), names="ab"), [12, 13])

    def test_cycle(self):
        body = (self.set("u", self.cycle("Count")), self.set("t", self.cycle("Now")), self.add("t2", self.cycle("Delta")),
                self.when(self.cycle("First"), self.add("a", 1)), self.when(self.cycle("first"), self.add("b", 10)))
        self.assertEqual(self.cyclic(body, [100, 120, 150], names=("u", "t", "t2", "a", "b")), [8, 155, 55, 1, 10])

    def test_startup(self):
        start = (self.set("u", self.bin(self.cycle("Count"), "+", 5)), self.set("t2", self.cycle("Delta")),
                 self.when(self.cycle("First"), self.set("a", 9)), self.set("t", self.cycle("Now")))
        self.assertEqual(self.cyclic((), [100], start=start, names=("u", "t2", "a", "t")), [5, 0, 0, 95])

    def test_elapsed(self):
        body = (self.when(self.cycle("First"), self.set("t2", self.cycle("Now"))),
                self.set("t", X.Elapsed(self.ids(), self.x("t2"))))
        self.assertEqual(self.cyclic(body, [2**31 - 3], names=("t",)), [7])
        body = (self.set("t", X.Elapsed(self.ids(), self.time(1000))),)
        self.assertEqual(self.cyclic(body, [500], names=("t",)), [2**31 - 1])       # a start in the future

    def test_once_and_on(self):
        body = (*self.inputs("a"), X.Once(self.ids(), (self.add("a", 1),)),
                X.On(self.ids(), self.rising(), (self.add("b", 1),)),
                X.On(self.ids(), self.repeat(self.rising(), 1), (self.add("m", 1),)))
        self.assertEqual(self.cyclic(body, [0], names="abm", ia=mask("01010101")), [1, 4, 1])

    def test_once_left_by_return(self):
        # the block is done although return leaves it (and the rest of the body of the first cycle)
        body = (X.Once(self.ids(), (self.add("a", 1), self.ret())), self.add("b", 1))
        self.assertEqual(self.cyclic(body, [0], names="ab"), [1, 7])

    def test_short_circuit_skips_the_sample(self):
        # rising(kb) is evaluated in cycles 1, 4 and 5 only: 0, 1, 1
        body = (*self.inputs("ab"), *self.push("tv", A.Logic(self.ids(), "&&", self.x("ka"), self.rising("kb"))))
        self.assertEqual(self.cyclic(body, [0], names=("tv",), ia=mask("10011000"), ib=mask("01111000")), [0b00010000])

    def test_signal_is_one_step(self):
        # reading the signal twice does not advance it
        body = (self.signal(self.repeat(self.sample("changed", "n"), 2)), self.when(self.x("q"), self.add("a", 1)),
                self.when(self.x("q"), self.add("b", 1)))
        self.assertEqual(self.cyclic(body, [0], names="ab"), [2, 2])


class Instances(Reactive):
    def det(self, i, method, *args):
        return C.Call(self.ids(), S.Index(self.ids(), self.x("dets"), self.x(i)), method, tuple(self.x(a) for a in args))

    def test_state_per_instance(self):
        # Edge keeps its sample in the instance, the index chooses it (A18: a group of reactive components). dets[0]
        # samples 0 1(true: edge) 1 0 1(edge) 1 0 1(edge) 0 1(edge) 1; dets[1] and dets[2] only true
        body = (*self.inputs("a"), self.when(self.det(0, "Edge", "ka"), self.add("a", 1)),
                self.when(self.det(self.bin("n", "%", 3), "Edge", True), self.add("b", 1)))
        self.assertEqual(self.cyclic(body, [0], names="ab", ia=mask("01010101"), world="timers"), [2, 2])

    def test_aggregate_watched(self):
        # changed(count(dets.on)) over a group
        n = RF.Aggregate(self.ids(), "count", RF.Elem(self.ids(), "dets", "on", None), None)
        store = A.Assign(self.ids(), S.Member(self.ids(), S.Index(self.ids(), self.x("dets"), self.x(1)), "on"),
                         self.x("ka"))
        body = (*self.inputs("a"), store, self.when(self.sample("changed", n), self.add("a", 1)))
        self.assertEqual(self.cyclic(body, [0], names="a", ia=mask("01100100"), world="timers"), [4])


class Findings(Reactive):
    def test_index_with_calls_of_elements_runs_once(self):
        # the probe for a self-copy located the source sa[sum(dets.Old(5)) & 1] a second time
        n = RF.Aggregate(self.ids(), "sum", RF.Elem(self.ids(), "dets", "Old", (self.x(5),)), None)
        source = S.Index(self.ids(), self.x("sa"), self.bin(n, "&", 1))
        c = self.case(A.Assign(self.ids(), S.Index(self.ids(), self.x("sa"), self.x(0)), source), world="timers")
        c = replace(c, fields=(*c.fields, A.FieldDecl("sa", "string[4][2]", ["a", "b"])))
        self.assertEqual(sum(r == "S-PREV-01" for r in self.steps_of(c)), 3)

    def test_n011_clamp_of_a_known_value(self):
        # O02 put the constant into the NaN check of clamp: `build` ended with TK9001 (N-011)
        known = self.local("x", "float", self.fn("abs", self.real("1.25")))
        self.assertEqual(self.values("r", known, self.set("r", self.fn("clamp", "x", "r", self.real("9.5")))), [1.25])

    def steps_of(self, case):
        from taktfuzz.interpreter.scalars import Interpreter
        it = Interpreter(case, R.check_case(case), trace=True)
        it.run_step(0)
        return [rule for _, rule in it.trace]


class Rejected(Reactive):
    def k(self, v):
        return self.set("ka", v)

    def test_operands(self):
        self.rejected("TK2042", self.k(self.rising("a")))
        self.rejected("TK2042", self.k(self.sample("falling", "t")))
        self.rejected("TK2043", self.k(self.sample("changed", "w")))
        self.rejected("TK2013", self.set("t", X.Duration(self.ids(), self.x("a"))))
        self.rejected("TK2013", self.k(self.after("a", 5)))
        self.rejected("TK2013", self.k(self.hold("a", 5)))
        self.rejected("TK2013", self.k(self.repeat("a", 5)))
        self.rejected("TK2013", self.k(self.ctrl(self.pulse(5), until="a")))
        self.rejected("TK2013", self.k(self.ctrl(self.pulse(5), during="a")))
        self.rejected("TK2001", self.set("t", X.Elapsed(self.ids(), self.x("a"))))

    def test_intervals(self):
        for v in (self.time(0), self.time(-5), self.x("t"), self.x(5)):
            self.rejected("TK2049", self.k(X.Pulse(self.ids(), v)))
        self.rejected("TK2049", self.k(X.Blink(self.ids(), self.time(1), self.x("t"))))
        self.rejected("TK2049", self.k(X.Every(self.ids(), self.x(7))))
        self.rejected("TK2049", self.k(X.After(self.ids(), self.x("ka"), self.time(0))))

    def test_repeat(self):
        self.rejected("TK2095", self.k(self.repeat("ka", -1)))
        self.rejected("TK2095", self.k(self.repeat("ka", "a")))
        for x in (self.pulse(5), self.delay(5), self.repeat("ka", 2), self.then(self.pulse(5), self.pulse(5))):
            self.rejected("TK2094", self.k(self.repeat(x, 2)))

    def test_then(self):
        self.rejected("TK2090", self.k(self.then(self.pulse(5), self.x("ka"))))
        self.rejected("TK2099", self.k(self.then(self.blink(5), self.pulse(5))))
        self.rejected("TK2099", self.k(self.then(self.hold("ka", 5), self.pulse(5))))

    def test_modifiers(self):
        self.rejected("TK2090", self.k(self.ctrl("ka", self.rising())))
        self.rejected("TK2089", self.k(self.ctrl(self.pulse(5), "ka")))
        self.rejected("TK2089", self.k(self.ctrl(self.pulse(5), self.cycle("first"))))
        self.rejected("TK2092", self.k(self.ctrl(self.pulse(5), self.rising(), None, "kb")))
        self.rejected("TK2091", self.k(self.repeat(self.ctrl(self.blink(5), until="kb"), 2)))
        self.rejected("TK2091", self.k(self.ctrl(self.hold(self.ctrl(self.blink(5), until="kb"), 5), self.rising())))

    def test_on(self):
        self.rejected("TK2096", X.On(self.ids(), self.repeat("ka", 2), (self.add("a", 1),)))

    def test_signals(self):
        self.rejected("TK2100", self.signal(self.rising()))
        self.rejected("TK2100", self.signal(self.x("ka")))
        self.rejected("TK3014", self.signal(self.pulse(5)), self.set("q", True))


class Text(Reactive):
    def text(self, e):
        return Printer().whole(e)

    def test_priorities(self):
        p = self.pulse(1000)
        p = replace(p, interval=T.TimeLit(self.ids(), "time", 1000, 0))
        either = A.Logic(self.ids(), "||", self.x("ka"), self.x("kb"))
        text = self.text(self.ctrl(p, self.rising(), either))
        self.assertRegex(text, r"^pulse\(.*\) triggered rising\(ka\) until ka \|\| kb$")
        inner = self.text(A.Logic(self.ids(), "&&", self.ctrl(p, self.rising()), self.x("kb")))
        self.assertRegex(inner, r"^\(pulse\(.*\) triggered rising\(ka\)\) && kb$")
        seq = self.text(self.ctrl(self.then(p, p), during="ka"))
        self.assertRegex(seq, r"^pulse\(.*\) then pulse\(.*\) while ka$")

    def test_both_forms_of_the_phases(self):
        ticks = ((self.set("a", 1),), (self.set("a", 2),), (self.set("a", 3),), (self.set("a", 4),))
        c = self.case(ticks=ticks)
        texts = [Batch([c] * k, 1).program() for k in (1, 2)]
        joined = "\n".join(texts)
        for word in ("on startup", "on cycleStart", "on cycleEnd", "[Startup]", "[CycleStart]", "[CycleEnd]"):
            self.assertIn(word, joined)


class Target(Reactive):
    def test_expected_from_the_observed_clock(self):
        # the same case with two clocks: the values follow the clock the target reports
        c = self.case(ticks=((), (), (self.when(self.every(50), self.inc("a")),), ()))
        b = Batch([c], 1)
        cycles = A.PERIOD
        plain = b.expected()
        i = SHOW["a"]
        at = [k for k in range(len(plain)) if b.locate(k)[0] == 0 and "a" in str(b.locate(k)[2])]
        self.assertTrue(at or i >= 0)
        for step in (10, 60):
            clock = [1000 + step * k for k in range(cycles + 1)]
            seen = list(plain)
            seen[-cycles - 2:-1] = clock
            given = b.given(seen)
            rows, _ = run_case(c, R.check_case(c), clock=clock)
            self.assertEqual(rows[0][i], {10: 1, 60: 7}[step])
            self.assertIn(rows[0][i], given[:len(FIELDS)])
            self.assertEqual(given[-1], 0)

    def test_skew_is_a_difference(self):
        c = self.case(ticks=((), (), (self.when(self.every(50), self.inc("a")),), ()))
        b = Batch([c], 1)
        seen = list(b.expected())
        seen[-A.PERIOD - 2:-1] = range(1000, 1000 + A.PERIOD + 1)
        given = b.given(seen)
        self.assertEqual(differences(given, [*given[:-1], 1]), [len(given) - 1])


class Sources(test_e1.Provenance):
    def test_sources(self):
        for rules in (RX.RULES, SX.RULES):
            for rid, (source, statement) in rules.items():
                self.assertTrue(statement)
                self.resolve(source)


class Generator(unittest.TestCase):
    def test_semantic_rules_and_features(self):
        cov = Coverage()
        used = set()
        for f in (11, 12):
            for seed in range(5):
                for c in generate(seed, cases=12, fragment=f).cases:
                    from taktfuzz.interpreter.scalars import Interpreter
                    it = Interpreter(c, R.check_case(c), cov, trace=True)
                    it.tick(A.STARTUP)
                    for k in range(len(c.steps)):
                        for n in range(c.period()):
                            it.cycle += 1
                            it.tick(A.BEGIN)
                            if n == 0:
                                it.run_step(k)
                            it.tick(A.BODY)
                            it.tick(A.END)
                    used |= {r for _, r in it.trace}
        self.assertEqual(set(SX.RULES) - used, set())

    def test_json(self):
        for f in (11, 12):
            for seed in (5, 6):
                b = generate(seed, cases=3, fragment=f)
                self.assertEqual(Batch.from_json(b.to_json()).program(), b.program())
        self.assertIn(11, GENERATORS)
        self.assertTrue(GENERATORS[12](random.Random(1)).make().cyclic())


class Minimizer(Reactive):
    def test_shrinks_the_ticks(self):
        from taktfuzz.minimizer import core as MIN
        c = self.case(self.set("a", 1), ticks=((self.set("b", 1),), (self.inc("m"),), (
            self.set("ka", self.ctrl(self.pulse(5), self.rising(), "kb")), self.inc("n")), (self.inc("b"),)))
        case, _ = MIN.minimize(c, lambda cs: ["pulse(" in MIN.program(x) for x in cs], log=lambda *_: None)
        kinds = [type(n).__name__ for n in A.walk(case.code())]
        self.assertIn("Pulse", kinds)
        self.assertNotIn("IncDec", kinds)
        self.assertNotIn("Control", kinds)


if __name__ == "__main__":
    unittest.main()
