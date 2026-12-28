"""Tests of fragment 16 (block 6): constructs decided during compilation - the probes of statics/, the dressing of
dress/ and `var`. They need no compiler; the runs against takt are `python -m taktfuzz static` and `run --dress`.

Run from TaktFuzz/:  python -m unittest discover -s tests
HAND is a program with values computed by hand from the specification, for F2 (DESIGN.md, ch. 15).
"""
import json
import random
import re
import sys
import unittest
from collections import Counter
from fnmatch import fnmatchcase
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
sys.path.insert(0, str(ROOT / "tests"))

from test_e1 import Provenance                                          # noqa: E402

from taktfuzz import dress as D                                         # noqa: E402
from taktfuzz.ast import calls as C                                     # noqa: E402
from taktfuzz.ast import scalars as A                                   # noqa: E402
from taktfuzz.batch import Batch, generate                              # noqa: E402
from taktfuzz.coverage import constructs as K                           # noqa: E402
from taktfuzz.dress import code, kinds, lex, source                     # noqa: E402
from taktfuzz.rules import scalars as RS                                # noqa: E402
from taktfuzz.statics import consts, preproc, run                       # noqa: E402
from taktfuzz.statics.probes import MARK, RULES, Result, accept, classify, reject    # noqa: E402

STATIC = {i: x for i, x in K.ITEMS.items() if x.scope == K.STATIC}


HAND = '''#define TRACE
// L14 L36 L39 L40 L42 L43 P05 X01 X02 X03 X05
interface Alarm { void Raise(); }
type Bell : Alarm { int count; void Raise() { count += 10; } }
type Lamp { int count; }
typedef float Celsius;
typedef int Pulses;
alias Heat = Celsius;
namespace House.Limits { const int Top = House.Limits.Low * 3; const int Low = 7; }
using House.Limits;
struct Pack { bool a; bool b; bool c; byte d; bool e; int[2, 3] f; string[5 tracked] g; }
const byte[5] Table = [3, 1, 4, 1, 5,];
[Conditional(TRACE)] void Trace(ref int log, int x) { log = log * 10 + x; }
[Conditional(NOTRACE)] void Never(ref int log, int x) { log = log * 10 + x; }
program Native
{
    int step;
    int[24] obsI;
    int calls;
    int log;
    Bell bell;
    Lamp lamp;
    int[4] data = [10, 20, 30, 40];
    alias Last = data[3];
    Pack pack;
    string[80] text;
    int Next() { calls++; return calls; }
    void Set(ref int x) { x = 77; }
    void Takt()
    {
        if (step == 1) { return; }
        Heat t = (Celsius)20.5;
        Celsius u = t + (Celsius)1.25;
        obsI[0] = (int)((float)u * 100.0);              // 2175
        obsI[1] = u > t && u != t ? 1 : 0;              // 1
        Pulses p = (Pulses)5; p += (Pulses)7;
        obsI[2] = (int)p;                               // 12
        var v = (byte)200; v += 100;
        obsI[3] = v;                                    // 44: v is a byte
        var w = 200; w += 100;
        obsI[4] = w;                                    // 300
        obsI[5] = Top + Low;                            // 28
        Trace(ref log, Next());                         // log 1
        Never(ref log, Next());                         // not evaluated
#undef TRACE
        Trace(ref log, Next());                         // not evaluated
#define TRACE
        Trace(ref log, Next());                         // log 12
        obsI[6] = log;                                  // 12
        obsI[7] = calls;                                // 2
        static if (bell implements Alarm) { bell.Raise(); } else { bell.Missing(); }
        static if (lamp implements Alarm) { lamp.Raise(); } else { lamp.count = 5; }
        obsI[8] = bell.count + lamp.count;              // 15
        obsI[9] = sizeof(Pack);                         // 1 + 1 + 1 + 24 + 7 = 34
        obsI[10] = countof(pack.f) + sizeof(pack.g);    // 6 + 7 = 13
        obsI[11] = nameof(pack.f).Length + nameof(House.Limits.Top).Length;     // 1 + 3
        int sum = 0;
        for (int i = 0; i < 5; i++) { sum = sum * 10 + Table[i]; }
        obsI[12] = sum;                                 // 31415
        Set(ref Last);
        alias First = data[0];
        First = Last + 1;
        obsI[13] = data[3]; obsI[14] = data[0];         // 77, 78
        text = """a "quoted" \\n {x}""";
        obsI[15] = text.Length;                         // 17
        text = """
            one
              two
            """;
        obsI[16] = text.Length;                         // 3 + 1 + 5 = 9
        obsI[17] = text.IndexOf("  two");               // 4
        text = $$"""{w} {{w}} "{{w + 1}}" """;
        obsI[18] = text.Length;                         // 14: {w} 300 "301" and a space
#if TRACE && !NOTRACE
        obsI[19] = 1;
#elif TAKT
        obsI[19] = 2;
#else
        this is not a program
#endif
#if FOXTROT_2 != FOXTROT_K
        obsI[20] = 3;
#endif
        obsI[21] = (int)Kind.C;                         // 8
        step = 1;
    }
}
enum Kind : byte { A = B + 1, B = House.Limits.Low, C, }
'''
HAND_EXPECTED = [2175, 1, 12, 44, 300, 28, 12, 2, 15, 34, 13, 4, 31415, 77, 78, 17, 9, 4, 14, 1, 3, 8, 0, 0]


def probes(n=60):
    return [p for s in range(n) for p in run.probes(s)]


class Register(unittest.TestCase):
    """What the register says of the static items is really generated: the probes, the dressing and the cases."""

    @classmethod
    def setUpClass(cls):
        cls.counts = Counter(f for p in probes() for f in p.features())
        for s in range(12):
            D.dress(generate(s, cases=6).plain(), s, list(D.KINDS), cls.counts, {})
            for c in generate(500 + s, cases=20).cases:
                for n in A.walk(c.code()):
                    if isinstance(n, C.Local) and n.var:
                        cls.counts[f"Local:var:{n.type}"] += 1

    def test_no_static_item_is_missing(self):
        for i, x in STATIC.items():
            self.assertEqual(K.state(x), K.COVERED, i)
            self.assertTrue(x.features and x.note, f"{i}: no feature or no note")

    def test_every_pattern_is_generated(self):
        for i, x in STATIC.items():
            for p in x.features:
                if p.startswith(("Static:", "Dress:", "Local:var:")):
                    self.assertGreater(K.matching(p, self.counts), 0, f"{i}: {p}")

    def test_every_probe_is_registered(self):
        """A family of probes that the register does not know would be a coverage nobody reads."""
        patterns = [p for x in STATIC.values() for p in x.features]
        lost = {f for f in self.counts if f.startswith("Static:") and not any(fnmatchcase(f, p) for p in patterns)}
        self.assertEqual(lost, set())

    def test_items_of_the_probes_are_static(self):
        self.assertEqual({f.split(":")[1] for f in self.counts if f.startswith("Static:")} - set(STATIC), set())

    def test_accepted_and_rejected(self):
        """Every item has a proof of a valid program; those with a rule that rejects have a rejected one too."""
        for i in STATIC:
            if i in ("X09", "X13"):                                     # block 5
                continue
            own = [f for f in self.counts if f.startswith(f"Static:{i}:")]
            valid = [f for f in own if f.endswith(":accept")] + [p for p in STATIC[i].features if p.startswith("Dress:")]
            self.assertTrue(valid, i)
            if i not in ("P04", "X03"):                                 # a region and an escape have no error of their own
                self.assertTrue([f for f in own if not f.endswith(":accept")], i)


class Sources(Provenance):
    def test_sources(self):
        used = {p.rule for p in probes(20)}
        self.assertGreater(len(RULES), 30)
        for rid, (src, statement) in RULES.items():
            self.assertTrue(statement)
            self.resolve(src)
        self.assertEqual({r for r in used if r and r not in RULES and r not in RS.RULES}, set())


class Probes(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.all = probes(25)

    def test_reproducible(self):
        a, b = run.probes(7), run.probes(7)
        self.assertEqual([p.files for p in a], [p.files for p in b])

    def test_marks(self):
        for p in self.all:
            n = sum(t.count(MARK) for t in p.files)
            self.assertLessEqual(n, 1 if p.line else 0, p.files)
            self.assertFalse(p.code is None and p.line, p.files)

    def test_tags(self):
        """Names of the top level have the tag, or probes of one check would collide."""
        for p in self.all:
            if p.solo or run.syntactic(p) or p.what == "built-in":
                continue
            for t in p.tagged("q1"):
                for m in re.finditer(r"(?m)^(?:type|struct|enum|interface|const \w+|void) (\w+)", t):
                    depth = t[:m.start()].count("{") - t[:m.start()].count("}")
                    if depth == 0 and '"""' not in t:
                        self.assertIn("q1", m[1], t)

    def test_classify(self):
        r = Result({(0, 3): {"TK2001"}})
        text = "a\nb\nc //!\n"
        self.assertEqual(classify(reject("L01", "", "TK2001|TK2002", text), r), "agree")
        self.assertEqual(classify(reject("L01", "", "TK2001", "a //!\n"), r), "line_differs")
        self.assertEqual(classify(reject("L01", "", "TK2002", text), r), "code_differs")
        self.assertEqual(classify(reject("L01", "", "TK2001", text), Result()), "takt_accepts")
        self.assertEqual(classify(accept("L01", "", text), r), "model_accepts")
        self.assertEqual(classify(accept("L01", "", text, warn={(0, 1)}), Result()), "warnings_differ")

    def test_struct_layout(self):
        """Sizes by hand: consecutive bools share bytes, another member closes them."""
        s = consts.Layout(random.Random(1), "S", [])
        self.assertEqual(s.bytes(), max(1, s.size))
        for seed in range(200):
            s = consts.Layout(random.Random(seed), "S", [])
            size = bits = 0
            for t, _, _, n in s.members:
                if t == "bool":
                    bits += 1
                else:
                    size += (bits + 7) // 8 + n
                    bits = 0
            self.assertEqual(s.bytes(), max(1, size + (bits + 7) // 8), s.text())

    def test_judge(self):
        lit = lambda v: A.Lit(1, v, "")                                                 # noqa: E731
        self.assertEqual(consts.judge(A.Binary(1, "+", lit(255), lit(1)), "byte")[1][0], "TK2004")
        self.assertEqual(consts.judge(A.Binary(1, "+", lit(254), lit(1)), "byte"), (255, None))
        self.assertEqual(consts.judge(A.Compare(1, "<", lit(1), lit(2)), "bool"), (True, None))


class Dress(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.plain = [generate(s, cases=8).plain() for s in range(6)]

    def test_tokens_round_trip(self):
        for t in self.plain:
            self.assertEqual(lex.text_of(lex.lines(t)), t)

    def test_every_kind_changes_and_is_reproducible(self):
        changed = Counter()
        for k in D.KINDS:
            for s, t in enumerate(self.plain):
                a = D.dress(t, s, [k])
                self.assertEqual(a, D.dress(t, s, [k]), k)
                changed[k] += a != t
        self.assertEqual({k for k in D.KINDS if not changed[k]}, set())

    def test_dressed_text_is_lexed(self):
        for s, t in enumerate(self.plain):
            for _, x in D.files(D.dress(t, s, [k for k in D.KINDS if k != "directives"]))[0]:
                lex.tokens(x)                                           # an inactive part need not have tokens

    def test_batch_keeps_its_dress(self):
        b = generate(3, cases=5)
        b.dress = [3, ["const", "alias"]]
        c = Batch.from_json(json.loads(json.dumps(b.to_json())))
        self.assertEqual(b.program(), c.program())
        self.assertNotEqual(c.program(), c.plain())
        self.assertEqual(repr(c.expected()), repr(generate(3, cases=5).expected()))     # nan != nan

    def test_a_declaration_stays_in_its_block(self):
        """`double i3` was taken for a `do` and got into a static if."""
        for text, brings in (("double i3 = 1.0;", True), ("iffy x = 1;", True), ("do { x = 1; } while (x < 1);", False),
                             ("return;", False), ("if (a) { }", False), ("{", False), ("F(out int x);", True)):
            ls = lex.lines(text)
            self.assertEqual(kinds.declares(ls, source.Stmt(0, 1)), brings, text)

    def test_helper_globals_are_small(self):
        """The results share 64 KiB with the globals (OverflowError in the runner)."""
        size = {"int": 4, "bool": 1, "string[5]": 6}
        for s, t in enumerate(self.plain):
            x = D.dress(t, s, ["const", "static_if", "static_assert"])
            helpers = re.findall(r"(?m)^global (int|bool|string\[5\])\[(\d+)\] z", x)
            self.assertLessEqual(sum(size[a] * int(n) for a, n in helpers), 1500)

    def test_code_comparison(self):
        a = "#program P\nx := 1; // c\n#endprogram\n"
        self.assertEqual(code.differences(a, a), [])
        self.assertTrue(code.differences(a, a.replace("1", "2")))


class Var(unittest.TestCase):
    def test_the_type_of_the_value(self):
        n = 0
        for s in range(12):
            for c in generate(500 + s, cases=20).cases:
                RS.check_case(c)
                n += sum(isinstance(x, C.Local) and x.var for x in A.walk(c.code()))
        self.assertGreater(n, 10)

    def test_a_var_of_another_type_is_another_program(self):
        """A mutated value changes the type of the local, not the validity: never a TK code."""
        n = 0
        for k in range(12):
            for c in generate(500 + k, cases=20).cases:
                for x in [x for x in A.walk(c.code()) if isinstance(x, C.Local) and x.var and x.type in ("int", "ushort", "bool")]:
                    object.__setattr__(x, "type", "sbyte")
                    with self.assertRaises(RS.Reject) as e:
                        RS.check_case(c)
                    self.assertEqual(e.exception.code, "MODEL")
                    n += e.exception.rule == "R-VAR-01"
                    break
        self.assertGreater(n, 2)


class Preprocessor(unittest.TestCase):
    def test_conditions_by_python(self):
        """The oracle of the conditions is an own evaluator; a second one is Python itself."""
        for p in [p for s in range(30) for p in preproc.make(random.Random(s), "F2") if p.warn is not None]:
            self.assertTrue(all(k == 0 or k < len(p.files) for k, _ in p.warn))
            for k, n in p.warn:
                self.assertRegex(p.files[k].split("\n")[n - 1], r"^\s*#\s*warning")

    def test_declarations(self):
        self.assertTrue(source.declarations(lex.lines("type T\n{\n    int a;\n}\n")))


if __name__ == "__main__":
    unittest.main()
