"""Tests of control flow (block 1): hand-computed loops, jumps, switch and the switch expression, rejections,
the printer and the generator.

Run from TaktFuzz/:  python -m unittest discover -s tests
"""
import random
import sys
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))

from taktfuzz.ast import calls as C                                     # noqa: E402
from taktfuzz.ast import cells as K                                     # noqa: E402
from taktfuzz.ast import flow as F                                      # noqa: E402
from taktfuzz.ast import reals as RL                                    # noqa: E402
from taktfuzz.ast import refs as RF                                     # noqa: E402
from taktfuzz.ast import scalars as A                                   # noqa: E402
from taktfuzz.ast import strings as T                                   # noqa: E402
from taktfuzz.ast import structs as S                                   # noqa: E402
from taktfuzz.ast import worlds                                         # noqa: E402
from taktfuzz.batch import generate                                     # noqa: E402
from taktfuzz.generator.cases import GENERATORS                         # noqa: E402
from taktfuzz.interpreter.flow import LIMIT                             # noqa: E402
from taktfuzz.interpreter.scalars import Discard, Interpreter, run_case  # noqa: E402
from taktfuzz.interpreter import values as V                            # noqa: E402
from taktfuzz.minimizer import core as MIN                              # noqa: E402
from taktfuzz.printer.scalars import Printer                            # noqa: E402
from taktfuzz.rules import flow as RFL                                  # noqa: E402
from taktfuzz.rules import scalars as R                                 # noqa: E402
from taktfuzz.semantics import flow as SF                               # noqa: E402

import test_e1                                                          # noqa: E402
from test_e1 import Ids                                                 # noqa: E402

FIELDS = (("a", "int", 0), ("b", "int", 0), ("c", "int", 0), ("y", "byte", 1), ("u", "uint", 0), ("k", "bool", 0),
          ("r", "float", "0.0"), ("s", "string[8]", ""), ("z", "short[4]", [5, -1, 7, 2]))


class Flow(unittest.TestCase):
    def setUp(self):
        self.ids = Ids()

    # --- building

    def x(self, v):
        """A field by its name, a constant, or a node as it is."""
        if isinstance(v, bool):
            return A.BoolLit(self.ids(), v)
        if isinstance(v, int):
            return A.Neg(self.ids(), A.Lit(self.ids(), -v)) if v < 0 else A.Lit(self.ids(), v)
        if isinstance(v, str):
            return A.Field(self.ids(), v)
        return v

    def cmp(self, a, op, b):
        return A.Compare(self.ids(), op, self.x(a), self.x(b))

    def bin(self, a, op, b):
        return A.Binary(self.ids(), op, self.x(a), self.x(b))

    def set(self, name, v):
        return A.Assign(self.ids(), self.x(name), self.x(v))

    def add(self, name, v, op="+"):
        return A.Compound(self.ids(), self.x(name), op, self.x(v))

    def inc(self, name, op="++", prefix=False):
        return S.IncDec(self.ids(), op, prefix, self.x(name))

    def when(self, cond, *then, els=()):
        return A.If(self.ids(), cond, tuple(then), tuple(els))

    def local(self, name, t, v):
        return C.Local(self.ids(), name, t, self.x(v))

    def brk(self):
        return F.Break(self.ids())

    def cont(self):
        return F.Continue(self.ids())

    def nobrk(self):
        return F.NoBreak(self.ids())

    def ret(self, v=None):
        return C.Return(self.ids(), v)

    def loop(self, init, cond, step, *body):
        return F.For(self.ids(), tuple(init), cond, tuple(step), tuple(body))

    def upto(self, n, *body, name="i"):
        """for (int i = 0; i < n; i++)"""
        return self.loop([self.local(name, "int", 0)], self.cmp(name, "<", n), [self.inc(name)], *body)

    def sec(self, labels, *body):
        return F.Section(self.ids(), tuple(F.Default(self.ids()) if x is None else self.x(x) for x in labels),
                         tuple(body))

    def switch(self, sel, *sections):
        return F.Switch(self.ids(), self.x(sel), tuple(sections))

    def swx(self, sel, *arms):
        """arms: (op, label, value); the label None for `_`"""
        return F.SwitchExpr(self.ids(), self.x(sel), tuple(
            F.Arm(self.ids(), op, None if label is None else self.x(label), self.x(v)) for op, label, v in arms))

    def real(self, text):
        return RL.RealLit(self.ids(), text)

    # --- running

    def case(self, *stmts, **init):
        fields = tuple(A.FieldDecl(n, t, init.get(n, v), special=t == "float") for n, t, v in FIELDS)
        return A.Case(fields, (tuple(stmts),))

    def run_(self, *stmts, **init):
        c = self.case(*stmts, **init)
        it = Interpreter(c, R.check_case(c), trace=True)
        it.run_step(0)
        return it

    def values(self, names, *stmts, **init):
        it = self.run_(*stmts, **init)
        return [it.state[n][0] for n in names]

    def rejected(self, code, *stmts):
        with self.assertRaises(R.Reject) as e:
            R.check_case(self.case(*stmts))
        self.assertEqual(e.exception.code, code)


class Loops(Flow):
    def test_while(self):
        # b: 5, 5+4, ... = 15; the condition is tested before the first iteration
        body = (self.add("b", "a"), self.inc("a", "--"))
        self.assertEqual(self.values("ab", F.While(self.ids(), self.cmp("a", ">", 0), body), a=5), [0, 15])
        body = (self.add("b", "a"), self.inc("a", "--"))
        self.assertEqual(self.values("ab", F.While(self.ids(), self.cmp("a", ">", 0), body), a=-1), [-1, 0])

    def test_while_condition_with_effects(self):
        # while (a++ < 3) b += a;  a: 1, 2, 3 in the body, the failing test makes it 4
        w = F.While(self.ids(), self.cmp(self.inc("a"), "<", 3), (self.add("b", "a"),))
        self.assertEqual(self.values("ab", w), [4, 6])

    def test_do_runs_once(self):
        w = F.DoWhile(self.ids(), (self.inc("a"),), self.cmp("a", "<", 0))
        self.assertEqual(self.values("a", w, a=7), [8])

    def test_do_continue_tests_break_does_not(self):
        # do { a++; if (a == 2) continue; if (a == 4) break; b += a; } while (c++ < 9);  b = 1 + 3, c = 3 tests
        w = F.DoWhile(self.ids(), (self.inc("a"), self.when(self.cmp("a", "==", 2), self.cont()),
                                   self.when(self.cmp("a", "==", 4), self.brk()), self.add("b", "a")),
                      self.cmp(self.inc("c"), "<", 9))
        self.assertEqual(self.values("abc", w), [4, 4, 3])

    def test_for(self):
        # continue goes to the iterators: 0 + 1 + 3 + 4
        self.assertEqual(self.values("b", self.upto(5, self.when(self.cmp("i", "==", 2), self.cont()),
                                                    self.add("b", "i"))), [8])

    def test_for_break_skips_iterators(self):
        # for (a = 0; a < 5; a++, c += 10) if (a == 3) break;
        f = self.loop([self.set("a", 0)], self.cmp("a", "<", 5), [self.inc("a"), self.add("c", 10)],
                      self.when(self.cmp("a", "==", 3), self.brk()))
        self.assertEqual(self.values("ac", f, a=9), [3, 30])

    def test_for_two_declarators(self):
        # i, j: (0,5) (1,4) (2,3); a = 3 iterations, b = 5 + 4 + 3
        f = self.loop([self.local("i", "int", 0), self.local("j", "int", 5)], self.cmp("i", "<", "j"),
                      [self.inc("i"), self.inc("j", "--")], self.inc("a"), self.add("b", "j"))
        self.assertEqual(self.values("ab", f), [3, 12])

    def test_for_without_condition(self):
        f = self.loop([], None, [], self.inc("a"), self.when(self.cmp("a", ">=", 4), self.brk()))
        self.assertEqual(self.values("a", f), [4])

    def test_narrow_counter_wraps(self):
        # for (byte i = 253; i > 5; i++): 253, 254, 255, then 0
        f = self.loop([self.local("i", "byte", 253)], self.cmp("i", ">", 5), [self.inc("i")], self.inc("a"))
        self.assertEqual(self.values("a", f), [3])

    def test_local_is_new_in_every_iteration(self):
        # int t = 1; t += i; b += t;  1 + 2 + 3
        f = self.upto(3, self.local("t", "int", 1), self.add("t", "i"), self.add("b", "t"))
        self.assertEqual(self.values("b", f), [6])

    def test_jumps_belong_to_the_inner_loop(self):
        # the inner loop ends at j == i: 0 + 1 + 2 increments of a, b counts the outer iterations
        inner = self.upto(5, self.when(self.cmp("j", "==", "i"), self.brk()), self.inc("a"), name="j")
        self.assertEqual(self.values("ab", self.upto(3, inner, self.inc("b"))), [3, 3])

    def test_foreach_jumps(self):
        # {5, -1, 7, 2}: skip negative, stop at 7
        body = (self.when(self.cmp("e", "<", 0), self.cont()), self.when(self.cmp("e", "==", 7), self.brk()),
                self.add("a", "e"), self.inc("b"))
        f = RF.Foreach(self.ids(), "e", "short", False, self.x("z"), body)
        self.assertEqual(self.values("ab", f), [5, 1])

    def test_return_leaves_the_step(self):
        f = self.upto(9, self.when(self.cmp("i", "==", 3), self.ret()), self.inc("a"))
        self.assertEqual(self.values("ab", f, self.set("b", 1)), [3, 0])

    def test_limit(self):
        with self.assertRaises(Discard):
            self.run_(F.While(self.ids(), self.x(True), (self.inc("a"),)))
        self.assertEqual(self.values("a", self.upto(LIMIT, self.inc("a"))), [LIMIT])


class Switches(Flow):
    def example(self, sel):
        """case 1: a = 1; nobreak;  case 5: case 6: b += 10; break;  default: c = 7; nobreak;  case 2: c++; break;"""
        return self.switch(sel, self.sec([1], self.set("a", 1), self.nobrk()),
                           self.sec([5, 6], self.add("b", 10), self.brk()),
                           self.sec([None], self.set("c", 7), self.nobrk()),
                           self.sec([2], self.inc("c"), self.brk()))

    def test_sections(self):
        for a, want in ((1, [1, 10, 0]), (5, [5, 10, 0]), (6, [6, 10, 0]), (2, [2, 0, 1]), (3, [3, 0, 8])):
            self.assertEqual(self.values("abc", self.example("a"), a=a), want, a)

    def test_no_match(self):
        s = self.switch("a", self.sec([1], self.set("b", 1), self.brk()))
        self.assertEqual(self.values("b", s, a=2), [0])

    def test_selector_is_evaluated_once(self):
        # switch (a++) { case 1: ...; case 0: b = a; break; }
        s = self.switch(self.inc("a"), self.sec([1], self.set("b", 9), self.brk()),
                        self.sec([0], self.set("b", "a"), self.brk()))
        self.assertEqual(self.values("ab", s), [1, 1])

    def test_narrow_selector_keeps_its_intermediate(self):
        # byte y = 1: y - 2 is -1 before a store, so the label 255 does not match
        s = self.switch(self.bin("y", "-", 2), self.sec([255], self.set("a", 1), self.brk()),
                        self.sec([None], self.set("a", 2), self.brk()))
        self.assertEqual(self.values("a", s), [2])

    def test_uint_label(self):
        s = self.switch("u", self.sec([4294967295], self.set("a", 1), self.brk()))
        self.assertEqual(self.values("a", s, u=4294967295), [1])

    def test_break_and_continue_inside_a_loop(self):
        # i = 0: break leaves the switch, c++; i = 1: continue skips c++; i = 2: default, c++
        s = self.switch("i", self.sec([0], self.inc("a"), self.brk()), self.sec([1], self.inc("b"), self.cont()),
                        self.sec([None], self.brk()))
        self.assertEqual(self.values("abc", self.upto(3, s, self.inc("c"))), [1, 1, 2])

    def test_real_selector(self):
        def s(self=self):
            return self.switch("r", self.sec([self.real("0.1")], self.set("a", 1), self.brk()),
                               self.sec([None], self.set("a", 2), self.brk()))
        self.assertEqual(self.values("a", s(), r="0.1"), [1])
        self.assertEqual(self.values("a", s(), r="float.NaN"), [2])

    def test_world_methods(self):
        def seek(x, on=0):
            b = worlds.Builder(1000)
            c = A.Case(worlds.LAMPS.fields() + (A.FieldDecl("v0", "int", 0),),
                       ((b.assign(b.f("v0"), b.call(b.f("l1"), "Seek", b.lit(x))),),), "lamps")
            it = Interpreter(c, R.check_case(c))
            it.state["l1"].slots["on"] = (on, frozenset())
            it.run_step(0)
            return V.read_state(it.state, ("v0",))[0]
        self.assertEqual(seek(4), 0)            # 4 & 3 == 0: return i
        self.assertEqual(seek(3), -1)           # x = 9; (9 + 1) & 3 == 2: nobreak, x = 27; (27 + 2) & 3 == 1; the end
        self.assertEqual(seek(23), 68)          # x = 69 > 50: return x - id


class SwitchExpressions(Flow):
    def test_order_and_ranges(self):
        # < 0 => 10, 3 => 20, <= 5 => 30, _ => 40
        for a, want in ((-4, 10), (3, 20), (5, 30), (6, 40)):
            e = self.swx("a", ("<", 0, 10), ("==", 3, 20), ("<=", 5, 30), ("_", None, 40))
            self.assertEqual(self.values("b", self.set("b", e), a=a), [want])

    def test_only_the_chosen_arm_runs(self):
        e = self.swx(self.inc("a"), ("==", 0, self.inc("b")), ("_", None, self.inc("c")))
        self.assertEqual(self.values("abc", self.set("u", A.Convert(self.ids(), "uint", e))), [1, 1, 0])

    def test_full_coverage(self):
        e = self.swx("a", ("<", 0, 1), (">=", 0, 2))
        self.assertEqual(self.values("b", self.set("b", e), a=-1), [1])
        e = self.swx("k", ("==", True, 1), ("==", False, 2))
        self.assertEqual(self.values("b", self.set("b", e)), [2])
        # a byte is counted with its 32-bit intermediates: 0..255 is not enough
        self.rejected("TK2065", self.set("b", self.swx("y", (">=", 0, 1))))

    def test_nan_matches_no_relation(self):
        e = self.swx("r", ("<", self.real("1.0"), 1), (">=", self.real("1.0"), 2), ("_", None, 3))
        self.assertEqual(self.values("b", self.set("b", e), r="float.NaN"), [3])

    def test_result_type(self):
        def t(*arms):
            e = self.swx("a", *arms)
            c = self.case(self.set("b", A.Convert(self.ids(), "int", e)))
            return R.check_case(c)[e.nid].type.name
        self.assertEqual(t(("==", 1, "y"), ("_", None, 100)), "byte")       # 100 fits byte, byte is narrower than int
        self.assertEqual(t(("==", 1, "y"), ("_", None, 300)), "int")
        self.assertEqual(t(("==", 1, "r"), ("_", None, 3)), "float")
        self.rejected("TK2066", self.set("b", self.swx("a", ("==", 1, "b"), ("_", None, "u"))))
        self.rejected("TK2066", self.set("b", self.swx("a", ("==", 1, "b"), ("_", None, "k"))))

    def test_narrow_result_keeps_the_intermediate(self):
        # y - 2 is -1 also as the result of the expression
        e = self.swx("a", ("==", 0, self.bin("y", "-", 2)), ("_", None, "y"))
        self.assertEqual(self.values("b", self.set("b", e)), [-1])

    def test_strings(self):
        e = self.swx("a", ("==", 0, T.StrLit(self.ids(), "ab")), ("_", None, "s"))
        self.assertEqual(self.values("s", A.Compound(self.ids(), self.x("s"), "+", e), s="x"), ["xab"])


class Rules(Flow):
    def test_jumps(self):
        self.rejected("TK4003", self.brk())
        self.rejected("TK4003", self.cont())
        self.rejected("TK4003", self.switch("a", self.sec([1], self.cont())))
        self.rejected("TK4026", self.nobrk())

    def test_conditions(self):
        for s in (F.While(self.ids(), self.x("a"), ()), F.DoWhile(self.ids(), (), self.x("a")),
                  self.loop([], self.x("a"), [], self.brk())):
            self.rejected("TK2013", s)

    def test_sections(self):
        ok = self.when(self.cmp("b", ">", 0), self.brk(), els=(self.ret(),))
        R.check_case(self.case(self.switch("a", self.sec([1], ok))))
        endless = F.While(self.ids(), self.x(True), (self.inc("b"),))
        R.check_case(self.case(self.switch("a", self.sec([1], endless))))
        inner = self.switch("b", self.sec([None], self.brk()))              # its break ends only the inner switch
        for body in ((), (self.inc("b"),), (self.when(self.cmp("b", ">", 0), self.brk()),), (inner,)):
            self.rejected("TK4025", self.switch("a", self.sec([1], *body)))
        self.rejected("TK4026", self.switch("a", self.sec([1], self.nobrk())))
        self.rejected("TK4026", self.switch("a", self.sec([1], self.when(self.cmp("b", ">", 0), self.nobrk()),
                                                          self.brk()), self.sec([2], self.brk())))

    def test_labels(self):
        def sw(sel, *labels):
            return self.switch(sel, *(self.sec([x], self.brk()) for x in labels))
        self.rejected("TK4021", sw("s", 1))
        self.rejected("TK4022", sw("a", "b"))
        self.rejected("TK4023", sw("a", 1, 2, 1))
        self.rejected("TK4024", sw("a", None, None))
        self.rejected("TK2004", sw("y", 300))
        self.rejected("TK2001", sw("a", True))
        dup = A.Convert(self.ids(), "byte", self.x(7))
        self.rejected("TK4023", sw("a", 7, dup))

    def test_switch_expression(self):
        self.rejected("TK2065", self.set("b", self.swx("a", ("==", 1, 1))))
        self.rejected("TK2065", self.set("b", self.swx("a", ("_", None, 1), ("==", 1, 1))))
        self.rejected("TK2065", self.set("b", self.swx("r", ("<", self.real("0.5"), 1), (">=", self.real("0.5"), 2))))
        self.rejected("TK4023", self.set("b", self.swx("a", ("==", 1, 1), ("==", 1, 2), ("_", None, 3))))
        self.rejected("TK4022", self.set("b", self.swx("a", ("==", "b", 1), ("_", None, 3))))

    def test_hole_has_one_level_of_braces(self):
        def text(value):
            hole = T.Hole(self.ids(), "", self.swx("a", ("==", 1, value), ("_", None, 2)), "")
            return self.set("s", T.Interp(self.ids(), (hole,), ""))
        R.check_case(self.case(text(1)))
        self.rejected("MODEL", text(self.swx("b", ("==", 1, 1), ("_", None, 3))))

        def template(x):
            return T.Interp(self.ids(), (T.Hole(self.ids(), "", x, ""),), "")
        choice = self.swx("a", ("==", 1, 1), ("_", None, 2))
        R.check_case(self.case(self.set("s", template(template(choice)))))
        self.rejected("MODEL", self.set("s", template(template(template(choice)))))

    def test_names(self):
        self.rejected("TK1011", self.upto(3, self.local("i", "int", 1)))
        self.rejected("TK1011", self.upto(3, self.upto(3)))
        R.check_case(self.case(self.upto(3), self.upto(3)))                 # the name is free again
        with self.assertRaises(KeyError):                                   # do: the condition does not see the body
            R.check_case(self.case(F.DoWhile(self.ids(), (self.local("t", "int", 1),), self.cmp("t", ">", 1))))


class Coverage(Flow):
    def observed(self, *stmts, **init):
        from taktfuzz.coverage.core import Coverage as Cov
        c = self.case(*stmts, **init)
        cov = Cov()
        run_case(c, R.check_case(c), cov)
        return cov.observable

    def test_a_jump_is_observed_through_what_it_skipped(self):
        got = self.observed(self.upto(3, self.when(self.cmp("i", "==", 1), self.brk()), self.inc("a")))
        for name in ("Break", "For:n", "If:then"):
            self.assertGreater(got[name], 0, name)

    def test_unobserved(self):
        got = self.observed(self.upto(3))                                   # nothing depends on an empty loop
        self.assertEqual(got["For:n"], 0)


class Printing(Flow):
    def text(self, s):
        return [x.strip() for x in Printer().stmt(s, "")]

    def test_loops(self):
        f = self.loop([self.local("i", "int", 0), self.local("j", "int", 9)], self.cmp("i", "<", "j"),
                      [self.inc("i"), self.add("j", 1, "-")], self.brk())
        self.assertEqual(self.text(f), ["for (int i = 0, j = 9; (i < j); i++, j -= 1)", "{", "break;", "}"])
        self.assertEqual(self.text(self.loop([], None, [], self.brk()))[0], "for (; ; )")
        self.assertEqual(self.text(F.DoWhile(self.ids(), (self.cont(),), self.x("k"))),
                         ["do", "{", "continue;", "}", "while (k);"])

    def test_switch(self):
        s = self.switch("a", self.sec([1, -2], self.nobrk()), self.sec([None], self.brk()))
        self.assertEqual(self.text(s), ["switch (a)", "{", "case 1:", "case (-2):", "nobreak;", "default:", "break;", "}"])
        e = self.swx("a", ("==", 1, "b"), (">=", 4, "c"), ("_", None, 0))
        self.assertEqual(Printer().expr(e), "((a) switch { 1 => b, >= 4 => c, _ => 0 })")


class Sources(test_e1.Provenance):
    def test_sources(self):
        for rules in (RFL.RULES, SF.RULES):
            for rid, (source, statement) in rules.items():
                self.assertTrue(statement)
                self.resolve(source)


class Generator(unittest.TestCase):
    def test_semantic_rules_used(self):
        used = set()
        for seed in range(4):
            for c in generate(seed, cases=20).cases:
                it = Interpreter(c, R.check_case(c), trace=True)
                for k in range(len(c.steps)):
                    it.run_step(k)
                used |= {r for _, r in it.trace}
        self.assertEqual(set(SF.RULES) - used, set())

    def test_every_fragment_has_control_flow(self):
        for n, gen in GENERATORS.items():
            rng = random.Random(n)
            nodes = {type(x).__name__ for _ in range(100) for x in A.walk(gen(rng).make().steps)}
            self.assertTrue({"Switch", "For", "While", "DoWhile", "SwitchExpr"} <= nodes, (n, nodes))

    def test_json(self):
        for c in generate(77, cases=10).cases:
            again = A.from_json(A.to_json(c))
            self.assertEqual(Printer().block(again.steps[0], ""), Printer().block(c.steps[0], ""))


class Minimizer(Flow):
    def test_shrinks_loops_and_switches(self):
        """The oracle wants `nobreak` to be printed: one switch with two sections is left."""
        s = Switches.example(self, "i")
        c = self.case(self.set("c", 3), self.upto(4, self.inc("b"), s), self.set("b", self.swx(
            "a", ("==", 1, 1), ("_", None, 2))))
        small, _ = MIN.minimize(c, lambda cs: ["nobreak;" in MIN.program(x) for x in cs], log=lambda *_: None)
        kinds = [type(n).__name__ for n in A.walk(small.steps)]
        self.assertEqual((kinds.count("Switch"), kinds.count("Section"), kinds.count("For"), kinds.count("SwitchExpr")),
                         (1, 2, 0, 0))


if __name__ == "__main__":
    unittest.main()
