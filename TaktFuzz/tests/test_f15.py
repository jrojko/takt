"""Tests of fragment 15 (block 5): JSON and the rest of strings. The values are computed by hand from the specification.

Run from TaktFuzz/:  python -m unittest discover -s tests
"""
import json
import random
import sys
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
sys.path.insert(0, str(ROOT / "tests"))

from taktfuzz.ast import bits as BT                                     # noqa: E402
from taktfuzz.ast import jsons as J                                     # noqa: E402
from taktfuzz.ast import calls as C                                      # noqa: E402
from taktfuzz.ast import scalars as A                                   # noqa: E402
from taktfuzz.ast import strings as S                                   # noqa: E402
from taktfuzz.ast import structs as T                                   # noqa: E402
from taktfuzz.ast.types import parse                                    # noqa: E402
from taktfuzz.ast.world import json_members                             # noqa: E402
from taktfuzz.ast.worlds import Builder                                 # noqa: E402
from taktfuzz.batch import GENERATOR_VERSION, Batch, generate           # noqa: E402
from taktfuzz.coverage.core import Coverage                             # noqa: E402
from taktfuzz.generator.cases import GENERATORS                         # noqa: E402
from taktfuzz.generator.invalid import make_invalid                     # noqa: E402
from taktfuzz.interpreter.scalars import TD, Interpreter, observe, run_case     # noqa: E402
from taktfuzz.known import issues_of                                    # noqa: E402
from taktfuzz.l1 import case_lines                                      # noqa: E402
from taktfuzz.minimizer import core as M                                # noqa: E402
from taktfuzz.rules import jsons as RJ                                  # noqa: E402
from taktfuzz.rules.scalars import Checker, Reject, check_case          # noqa: E402
from taktfuzz.semantics import jsons as SJ                              # noqa: E402
import test_e1                                                          # noqa: E402

FIELDS = (("m", "string[255]", ""), ("k", "string[8 tracked]", ""), ("a", "int", 5), ("n", "byte", 9), ("b", "bool", 0),
          ("s", "string[4]", "old"), ("t", "string[6 tracked]", "old"), ("f", "float", "1.5"), ("d", "double", "2.5"),
          ("h", "short[3]", [1, 2, 3]), ("p", "JA", {"a": 7, "s": 'x"y', "v": "1.25"}), ("q", "JB", {"skip": 3}),
          ("r", "JA[2]", [{}, {}]), ("e", "EByte", 0), ("g", "FByte", 0), ("i", "int", 0), ("w", "word", 0), ("u", "string[20]", ""),
          ("o", "time", 0), ("c", "JC", {}))


class B(Builder):
    def str(self, v, prefix=""):
        return S.StrLit(self.id(), v, prefix)

    def hole(self, pre, x, fmt=""):
        return S.Hole(self.id(), pre, self.f(x) if isinstance(x, str) else x, fmt)

    def tpl(self, mode, *parts, block=False):
        return S.Template(self.id(), mode, tuple(parts[:-1]), parts[-1], block)

    def set(self, place, v):
        return self.assign(self.f(place) if isinstance(place, str) else place, v)

    def entry(self, key, target=None, opt=False, default=None, count=None, sub=()):
        place = self.f(target) if isinstance(target, str) else target
        return J.Entry(self.id(), key, opt, place, default, None if count is None else self.f(count), tuple(sub))

    def parse(self, msg, *entries, utf8=False):
        return J.JsonRead(self.id(), "parse", self.str(msg) if isinstance(msg, str) else msg, tuple(entries), utf8=utf8)

    def get(self, msg, path, target, utf8=False):
        return J.JsonRead(self.id(), "tryGet", self.str(msg) if isinstance(msg, str) else msg, path=path,
                          target=self.f(target) if isinstance(target, str) else target, utf8=utf8)

    def des(self, msg, target, utf8=False):
        return J.JsonRead(self.id(), "deserialize", self.str(msg) if isinstance(msg, str) else msg, target=self.f(target), utf8=utf8)

    def state(self, prop="error"):
        return J.JsonState(self.id(), prop)


class Json(unittest.TestCase):
    def setUp(self):
        self.b = B(-1)

    def case(self, *stmts):
        return A.Case(tuple(A.FieldDecl(*f) for f in FIELDS), (tuple(stmts),))

    def run_(self, *stmts):
        """{column: value} after the statements; the parts of a long string are joined."""
        c = self.case(*stmts)
        rows, it = run_case(c, check_case(c))
        out = {}
        for (path, _), v in zip(observe(c), rows[0]):
            name = ".".join(str(x) for x in path)
            if ".Substring" in name:
                name = path[0]
                v = out.get(name, "") + v
            out[name] = v
        out["error"], out["pos"] = it.state.get(J.STATE, ((None, None), None))[0]
        return out

    def verdict(self, *stmts):
        try:
            check_case(self.case(*stmts))
            return None
        except Reject as e:
            return e.code

    def text(self, node, field="m"):
        return self.run_(self.b.set(field, node))[field]


class Documents(Json):
    def kinds(self, text, utf8=False):
        try:
            SJ.document(text, utf8)
            return None
        except SJ.Fail as e:
            return set(e.kinds)

    def test_syntax(self):
        for good in ("1", " -0.5e+3 ", '""', "null", "[]", "{}", '{"a":[1,{"b":"\\u0041\\/"}]}', "\t[ true , false ]\r\n", "0"):
            self.assertIsNone(self.kinds(good), good)
        for bad in ("", " ", "01", "1.", ".5", "+1", "1e", "-", "tru", "[1,]", "{,}", '{"a"}', '{"a":1,}', "{'a':1}", '"\t"', '"\\x"',
                    '"\\u12g4"', '"a', "[1", "1 2", "[1]]", '{a:1}', "nulll", "NaN"):
            self.assertEqual(self.kinds(bad), {"Syntax"}, bad)

    def test_depth(self):
        self.assertIsNone(self.kinds("[" * 32 + "]" * 32))
        self.assertEqual(self.kinds("[" * 33 + "]" * 33), {"Depth"})
        self.assertEqual(self.kinds("[" * 33), {"Depth", "Syntax"})     # the order is not specified
        self.assertEqual(self.position("[" * 33 + "]" * 33), 32)

    def test_utf8(self):
        self.assertIsNone(self.kinds('"\xc4\x8d"', True))
        for bad in ('"\xc4"', '"\xc0\x80"', '"\xed\xa0\x80"', '\xef\xbb\xbf1', '"\\ud800"', '"\\udc00\\ud800"'):
            self.assertEqual(self.kinds(bad, True), {"Syntax"}, bad)
        self.assertIsNone(self.kinds('"\\ud83d\\ude00"', True))
        self.assertIsNone(self.kinds('"\\ud800"'))

    def position(self, text, utf8=False):
        with self.assertRaises(SJ.Fail) as e:
            SJ.document(text, utf8)
        return e.exception.pos

    def test_positions(self):
        for text, plain, utf8 in (("", 0, 0), ("[1", 2, 2), ('"a', 2, 2), ("01", 1, 1), ("-x", 1, 1), ("1.x", 2, 2), ("1e+", 3, 3), ("tru", 0, 0),
                                  ("[nulll]", 5, 5), ('"\\x"', 2, 2), ('"a\\u12g4"', 6, 2), ('"a\\u1', 5, 2), ("[1,]", 3, 3), ('{"a" 1}', 5, 5),
                                  ("1 2", 2, 2), ('"a\t"', 2, 2), ('"a\\ud83d\\u00g0"', 12, 2)):
            self.assertEqual((self.position(text), self.position(text, True)), (plain, utf8), text)
        for text, at in (('"a\xc4"', 2), ('"\xc4\x8d\xe2\x82"', 3), ('"a\\ud800"', 2), ('"\\ud83d\\ude00\\udc00"', 13)):
            self.assertEqual(self.position(text, True), at, text)

    def test_path(self):
        self.assertEqual(SJ.path_steps("a.b[2]"), ["a", "b", 2])
        self.assertEqual(SJ.path_steps("[0].x"), [0, "x"])
        self.assertEqual(SJ.path_steps('["a.b"]["q\\""]'), ["a.b", 'q"'])
        for bad in ("", ".a", "a.", "a..b", "a[*]", "a[-1]", "a[", "[?(@)]", "ab]", "a.[1]", "[1]a", "$", "$.a", "$[0]", "a?", 'a"b'):
            self.assertIsNone(SJ.path_steps(bad), bad)
        self.assertEqual(SJ.path_steps("a b.$.x-y"), ["a b", "$", "x-y"])
        self.assertEqual(SJ.path_steps('["$"].$a'), ["$", "$a"])

    def test_reals(self):
        self.assertEqual(SJ.real("1e2", parse("float")), 100.0)
        self.assertEqual(SJ.real("0.1", parse("float")), 0.10000000149011612)
        self.assertEqual(SJ.real("2.25e1", parse("double")), 22.5)
        self.assertEqual(SJ.real("1e-400", parse("double")), 0.0)
        self.assertRaises(SJ.Fail, SJ.real, "1e39", parse("float"))
        self.assertRaises(SJ.Fail, SJ.real, "-1e400", parse("double"))
        self.assertRaises(SJ.Unspecified, SJ.real, "0.1", parse("double"))      # the last bit
        self.assertRaises(SJ.Unspecified, SJ.real, "1e-40", parse("float"))


class Reads(Json):
    def test_parse(self):
        b = self.b
        r = self.run_(b.set("b", b.parse('{"x":null,"a": -12,"s":"\\u0041\\u010c","h":[7,8]}', b.entry("a", "a"), b.entry("s", "s"),
                                         b.entry("h", "h", count="n"))))
        self.assertEqual((r["b"], r["a"], r["s"], r["h.0"], r["h.1"], r["h.2"], r["n"]), (1, -12, "A\xc8", 7, 8, 3, 2))
        self.assertEqual((r["error"], r["pos"]), (0, -1))

    def fails(self, msg, error, pos, *entries, utf8=False):
        b = self.b
        r = self.run_(b.set("b", b.parse(msg, *entries, utf8=utf8)))
        self.assertEqual((r["b"], r["a"], r["s"], r["error"], r["pos"]), (0, 5, "old", error if error is TD else SJ.CODE[error], pos))

    def test_nothing_is_written_when_one_item_fails(self):
        b = self.b
        for value, target, error in (("1.0", "n", "Type"), ("1e2", "n", "Type"), ("256", "n", "Range"), ("-1", "n", "Range"),
                                     ("null", "n", "Type"), ('"1"', "n", "Type"), ("1", "b", "Type"), ('"abcde"', "s", "Capacity"),
                                     ('"\\u0000"', "s", "Range"), ('"\\u0410"', "s", "Range"), ("1e39", "f", "Range"),
                                     ("77", "e", "Range"), ("[1,2,3,4]", "h", "Capacity"), ("{}", "h", "Type"), ("[1,2,40000]", "h", "Range")):
            if target in ("b",):
                continue
            entries = b.entry("a", "a"), b.entry("z", target)
            with self.subTest(value=value):
                self.fails(f'{{"a":1,"z":{value}}}', error, 18 if value == "[1,2,3,4]" else 16 if value == "[1,2,40000]" else 11, *entries)
        self.fails('{"a":1,"z":[1,40000,3]}', "Range", 14, b.entry("a", "a"), b.entry("z", "h"))

    def test_the_first_error_of_a_text(self):
        z = self.b.entry("z", "s")
        for value, error in (("abcd\\u0081", "Range"), ("abcde\\u0000", "Capacity"), ("\\ud800bcdef", "Range"), ("abc\\ud83d\\ude00", "Range"),
                             ("\\u009f", "Range"), ("abcd\\u010c", "Capacity")):
            self.fails(f'{{"z":"{value}"}}', error, 5, z)
        self.fails('{"z":"abc\\u010c"}', "Capacity", 5, z, utf8=True)

    def test_bytes_and_escapes_of_windows_1250(self):
        b = self.b
        r = self.run_(b.set("b", b.parse(b.str('{"\\u0081":1,"s":"\xc3\x81"}', "utf8"), b.entry("s", "s"))))     # raw 0x81 passes
        self.assertEqual((r["b"], r["s"]), (1, "\xc3\x81"))

    def test_a_composed_message(self):
        b = self.b
        for n, error, pos in ((255 - 7, 0, -1), (256 - 7, 5, -1)):
            r = self.run_(b.set("u", b.str('{"a":1}')), b.set("b", b.parse(b.bin("+", b.f("u"), b.str(" " * n)), b.entry("a", "a"))))
            self.assertEqual((r["b"], r["error"], r["pos"]), (int(not error), error, pos))
        r = self.run_(b.set("k", b.str('{"a":12}9')), b.set("b", b.parse(b.conv("string", b.f("k")), b.entry("a", "a"))))
        self.assertEqual((r["b"], r["error"], r["pos"]), (0, 5, -1))

    def test_missing_names_its_object(self):
        b = self.b
        self.fails(' {"b":1}', "Missing", 1, b.entry("a", "a"))
        self.fails('{"o":{"b":1}}', "Missing", 5, b.entry("o", sub=[b.entry("a", "a")]))
        self.fails('{"a":1,"h":[1]}', "Missing", 11, b.entry("a", "a"), b.entry("h", "h"))
        self.fails('{"a":1,"a":2}', "Duplicate", 7, b.entry("a", "a"))
        self.fails('{"a":"x","a":1,"a":2}', "Duplicate", 9, b.entry("a", "a"))

    def test_syntax_comes_before_the_items(self):
        self.fails('{"a":null', "Syntax", 9, self.b.entry("a", "a"))
        self.fails('{"a":1,"x":"\xc4"}', "Syntax", 12, self.b.entry("a", "a"), utf8=True)

    def test_optional(self):
        b = self.b
        es = [b.entry("a", "a", True, b.lit(8)), b.entry("s", "s", True), b.entry("h", "h", True, count="n"),
              b.entry("o", None, True, sub=[b.entry("i", "i"), b.entry("d", "d", True, b.lit(4))])]
        r = self.run_(b.set("b", b.parse("{}", *es)))
        self.assertEqual((r["b"], r["a"], r["s"], r["n"], r["i"], r["d"]), (1, 8, "old", 9, 0, 4.0))
        r = self.run_(b.set("b", b.parse('{"o":{}}', *es)))              # a present object requires its items
        self.assertEqual((r["b"], r["a"], r["error"], r["pos"]), (0, 5, 4, 5))
        r = self.run_(b.set("b", b.parse('{"a":null}', *es)))            # present and wrong is an error
        self.assertEqual((r["b"], r["a"], r["error"]), (0, 5, 2))

    def test_keys(self):
        b = self.b
        r = self.run_(b.set("b", b.parse('{"A":1,"\\u0061":2,"q\\"":3}', b.entry("a", "a"), b.entry('q"', "i"))))
        self.assertEqual((r["b"], r["a"], r["i"]), (1, 2, 3))
        r = self.run_(b.set("b", b.parse('{"\xe8":1}', b.entry("\u010d", "a"))))
        self.assertEqual((r["b"], r["a"]), (1, 1))
        r = self.run_(b.set("b", b.parse('{"\xc4\x8d":2}', b.entry("\u010d", "a"), utf8=True)))
        self.assertEqual((r["b"], r["a"]), (1, 2))
        r = self.run_(b.set("b", b.parse('{"a\\u0000":2}', b.entry("a", "a"))))
        self.assertEqual((r["b"], r["error"], r["pos"]), (0, 4, 0))

    def test_utf8_counts_bytes(self):
        b = self.b
        r = self.run_(b.set("b", b.parse('{"s":"\\u20ac5"}', b.entry("s", "s"), utf8=True)))
        self.assertEqual((r["b"], r["s"]), (1, "\xe2\x82\xac5"))
        r = self.run_(b.set("b", b.parse('{"s":"\\u20ac5"}', b.entry("s", "s"))))
        self.assertEqual((r["b"], r["s"]), (1, "\x805"))
        r = self.run_(b.set("b", b.parse('{"s":"\\ud83d\\ude005"}', b.entry("s", "s"), utf8=True)))
        self.assertEqual((r["b"], r["error"]), (0, 5))

    def test_try_get(self):
        b = self.b
        doc = '{"x":[1,{"a.b":[10,20]}]}'
        r = self.run_(b.set("b", b.get(doc, 'x[1]["a.b"][1]', "a")))
        self.assertEqual((r["b"], r["a"]), (1, 20))
        for path, error, pos in (("x[2]", 4, 5), ("x[1].c", 4, 8), ("y", 4, 0), ("x.a", 2, 5), ("x[0][0]", 2, 6)):
            r = self.run_(b.set("b", b.get(doc, path, "a")))
            self.assertEqual((r["b"], r["a"], r["error"], r["pos"]), (0, 5, error, pos), path)

    def test_deserialize(self):
        b = self.b
        r = self.run_(b.set("b", b.des('{"arr":[1,2],"d":2.5,"in \\"x\\"":{"s":"ab","on":true,"spd":0.5,"a":4},"n":6,"skip":9}', "q")))
        self.assertEqual((r["b"], r["q.skip"], r["q.n"], r["q.sub.a"], r["q.sub.v"], r["q.sub.on"], r["q.sub.s"], r["q.arr.1"], r["q.d"]),
                         (1, 3, 6, 4, 0.5, 1, "ab", 2, 2.5))
        r = self.run_(b.set("b", b.des('{"a":1,"v":0.5,"on":true,"s":""}', "p")))          # the member has another key
        self.assertEqual((r["b"], r["p.a"], r["error"], r["pos"]), (0, 7, 4, 0))
        r = self.run_(b.set("b", b.des("[1,2]", "h")))
        self.assertEqual((r["b"], r["h.0"], r["error"], r["pos"]), (0, 1, 4, 0))

    def test_enums(self):
        b = self.b
        flags = parse("FByte")
        top = max(v for _, v in flags.members)
        r = self.run_(b.set("b", b.parse(f'{{"g":{top | flags.members[1][1]}}}', b.entry("g", "g"))))
        self.assertEqual((r["b"], r["g"]), (1, top | flags.members[1][1]))
        r = self.run_(b.set("g", BT.EnumLit(b.id(), "FByte", flags.members[1][0])), b.set("b", b.parse('{"g":0}', b.entry("g", "g"))))
        self.assertEqual((r["b"], r["g"]), (1, 0))

    def test_message_variables(self):
        b = self.b
        r = self.run_(b.set("s", b.str('"ab"')), b.set("b", b.get('{"s":"x"}', "s", "s")))
        self.assertEqual(r["s"], "x")
        r = self.run_(b.set("u", b.str('{"u":"new"}')), b.set("b", b.get(b.f("u"), "u", "u")))     # the message is copied first
        self.assertEqual((r["b"], r["u"]), (1, "new"))
        r = self.run_(b.set("k", b.str('{"a":12}9')), b.set("b", b.parse(b.f("k"), b.entry("a", "a"))))    # a truncated message
        self.assertEqual((r["k"], r["b"], r["a"], r["error"], r["pos"]), ('{"a":12}', 0, 5, 5, -1))
        r = self.run_(b.set("s", b.str("[1]4")), b.set("b", b.des(b.f("s"), "h")))
        self.assertEqual((r["error"], r["pos"]), (1, 3))

    def test_state(self):
        b = self.b
        r = self.run_(J.JsonStmt(b.id(), b.get("{", "a", "a")), b.set("i", b.conv("int", b.state())),
                      b.set("b", A.Compare(b.id(), "==", b.state(), J.ErrorLit(b.id(), "Syntax"))),
                      b.set("m", J.Serialize(b.id(), b.f("p"))))
        self.assertEqual((r["i"], r["b"], r["error"]), (1, 1, 1))           # serialize does not change it
        r = self.run_(b.set("i", b.conv("int", b.state())))
        self.assertIsNone(r["i"])                                           # not predicted: the last read is in another case

    def test_failed_read_taints_its_targets(self):
        b = self.b
        c = self.case(b.set("b", b.parse('{"a":1}', b.entry("h", "h"))))
        cov = Coverage()
        run_case(c, check_case(c), cov)
        self.assertIn("Json:parse:false", cov.observable)


class Texts(Json):
    def test_escapes(self):
        b = self.b
        self.assertEqual(self.text(b.str('a\n\r\t\\"\xe8')), 'a\n\r\t\\"\xe8')
        p = Batch([self.case(b.set("m", b.str('a\n\r\t\\"\xe8')), b.set("m", b.str("\xc4\x8d", "utf8")))], 1).program()
        self.assertIn('m = "a\\n\\r\\t\\\\\\"\u010d";', p)
        self.assertIn('m = utf8"\u010d";', p)

    def test_raw(self):
        b = self.b
        self.assertEqual(self.text(b.tpl("", 'a\\n"b"  c')), 'a\\n"b"  c')
        self.assertEqual(self.text(b.tpl("", "a\n   \n  b\n", block=True)), "a\n\n  b\n")
        self.assertEqual(self.text(b.tpl("", b.hole("{x}", "a"), "}", block=False)), "{x}5}")

    def test_block_is_printed_with_an_indentation(self):
        b = self.b
        text = Batch([self.case(b.set("m", b.tpl("json", b.hole("[\n ", "a"), "\n]", block=True)))], 1).program()
        self.assertIn('m = json $$"""\n        [\n         {{a}}\n        ]\n        """;', text)
        lines = case_lines(text)
        last = max(k for k, line in enumerate(text.splitlines(), 1) if line == '        """;')
        self.assertEqual({lines.get(k) for k in range(last - 4, last + 1)}, {0})

    def test_compact(self):
        b = self.b
        self.assertEqual(self.text(b.tpl("compact", ' \n a \t "x   y"\n\n b ', block=True)), 'a "x y" b')
        self.assertEqual(self.text(b.tpl("compact", b.hole("  ", b.str("  z  ")), b.hole(" \t ", "a"), "   ")), "  z   5")
        self.assertEqual(self.text(b.tpl("compact", "a\xa0 \xa0b")), "a\xa0 \xa0b")          # only ASCII blanks

    def test_json(self):
        b = self.b
        n = b.tpl("json", b.hole('{ "a b" : ', "a"), b.hole(' , "s":[', "u"), b.hole(", ", "b"), b.hole(",", "f", "F2"),
                  b.hole(",", BT.EnumLit(b.id(), "EByte", "Auto")), " ] }")
        auto = dict(parse("EByte").members)["Auto"]
        r = self.run_(b.set("b", b.get('["q\\"\\\\\\n\\t\\u0001\xe8"]', "[0]", "u")), b.set("b", A.BoolLit(b.id(), False)), b.set("m", n))
        self.assertEqual(r["m"], '{"a b":5,"s":["q\\"\\\\\\n\\t\\u0001\xe8",false,1.50,%d]}' % auto)
        self.assertEqual(self.text(b.tpl("json", b.hole("[", b.conv("float", b.lit(2**32 - 1)), "F0"), "]")), "[null]")

    def test_direct_target(self):
        b = self.b
        five = lambda: b.tpl("json", b.hole("[", "a"), "]")                                  # noqa: E731  3 bytes
        long = lambda: b.tpl("json", b.hole("[", "a"), b.hole(",", "a"), "]")                # noqa: E731  5 bytes
        self.assertEqual((self.text(five(), "s"), self.text(long(), "s")), ("[5]", ""))
        self.assertEqual(self.text(b.bin("+", long(), b.str("")), "s"), "[5,5")              # + makes a plain text
        r = self.run_(b.set("t", b.str("abcd")), b.compound(b.f("t"), "+", five()))
        self.assertEqual((r["t"], r["t.Truncated"]), ("abcd", 1))
        r = self.run_(b.set("t", b.str("abc")), b.compound(b.f("t"), "+", five()))
        self.assertEqual((r["t"], r["t.Truncated"]), ("abc[5]", 0))
        other = lambda x: T.Ternary(b.id(), A.Compare(b.id(), "==", b.f("a"), b.lit(x)), long(), b.str("123456"))   # noqa: E731
        self.assertEqual((self.text(other(5), "s"), self.text(other(6), "s")), ("", "1234"))

    def test_converted_text(self):
        b = self.b
        r = self.run_(b.set("k", b.str("123456789")), b.set("t", b.conv("string", b.bin("+", b.conv("string", b.f("k")), b.str("")))))
        self.assertEqual((r["t"], r["t.Truncated"]), ("123456", 1))
        r = self.run_(b.set("k", b.str("123456789")), b.set("k", b.conv("string", b.f("k"))))
        self.assertEqual((r["k"], r["k.Truncated"]), ("12345678", 1))
        long = lambda: b.conv("string", b.tpl("json", b.hole("[", "a"), b.hole(",", "a"), "]"))     # noqa: E731  5 bytes
        self.assertEqual((self.text(long(), "s"), self.text(long(), "m")), ("", "[5,5]"))
        r = self.run_(b.set("t", b.str("ab")), b.compound(b.f("t"), "+", long()))
        self.assertEqual((r["t"], r["t.Truncated"]), ("ab", 1))
        self.assertEqual(self.text(b.conv("string", b.f("b"))), "0")
        number = b.conv("string", T.Ternary(b.id(), b.f("b"), b.f("i"), b.f("a")))
        self.assertEqual(self.text(number, "s"), "5")

    def test_truncated_source(self):
        b = self.b
        r = self.run_(b.set("k", b.str("123456789")), b.set("t", b.tpl("json", b.hole("", S.StrMethod(b.id(), "Left", b.f("k"), (b.lit(2),))), "")))
        self.assertEqual((r["t"], r["t.Truncated"]), ('"12"', 1))

    def test_over_255(self):
        b = self.b
        r = self.run_(b.set("m", b.str('"' * 130)), b.set("u", b.tpl("json", b.hole("", "m"), "")),
                      b.set("b", A.Compare(b.id(), "==", b.tpl("json", b.hole("", "m"), ""), b.str(""))))
        self.assertEqual((r["u"], r["b"]), ("", 1))

    def test_serialize(self):
        b = self.b
        self.assertEqual(self.text(J.Serialize(b.id(), b.f("p"))), '{"a":7,"spd":1.25,"on":false,"s":"x\\"y"}')
        self.assertEqual(self.text(J.Serialize(b.id(), b.f("h"))), "[1,2,3]")
        self.assertEqual(self.text(J.Serialize(b.id(), b.f("q"))),
                         '{"n":0,"in \\"x\\"":{"a":0,"spd":0.00,"on":false,"s":""},"arr":[0,0],"d":0}')

    def test_conversions(self):
        b = self.b
        text = lambda x: b.conv("string", x)                                                 # noqa: E731
        self.assertEqual(self.text(text(b.lit(-12))), "-12")
        self.assertEqual(self.text(text(b.f("b")), "s"), "0")
        self.assertEqual(self.run_(b.set("b", b.conv("bool", text(A.BoolLit(b.id(), True)))))["b"], 1)
        self.assertEqual(self.run_(b.set("i", b.conv("int", b.str("-2147483648"))))["i"], -2**31)
        self.assertIsNone(self.run_(b.set("i", b.conv("int", b.str("1x"))))["i"])

    def test_fixed_findings(self):
        """N-014, N-015 and N-017: the cases which the compiler had wrong; hand15 and the runs compare them on F2."""
        b = self.b
        value = lambda case, name: run_case(case, check_case(case))[0][0][[p for p, _ in observe(case)].index((name,))]  # noqa: E731

        def features(case):
            cov = Coverage()
            run_case(case, check_case(case), cov)
            self.assertEqual(issues_of(case), [])
            return {f for f in cov.dynamic if f in ("Json:append:plain-cut", "String:number-cut:tracked",
                                                    "Template:json:over-255:single-hole")}

        cond = A.Compare(b.id(), "==", b.f("a"), b.lit(1))
        n14 = self.case(b.compound(b.f("s"), "+", T.Ternary(b.id(), cond, b.tpl("json", b.hole("", "a"), ""), b.str("abcdef"))))
        self.assertEqual(features(n14), {"Json:append:plain-cut"})
        self.assertEqual(value(n14, "s"), "olda")
        self.assertEqual(features(self.case(b.set("t", b.conv("string", b.lit(1234567))))), {"String:number-cut:tracked"})
        self.assertEqual(features(self.case(b.set("t", b.conv("string", b.lit(123456))))), set())
        local = C.Local(b.id(), "loc", "string[6 tracked]", b.conv("string", b.lit(1234567)))
        self.assertEqual(features(self.case(local, b.set("t", b.f("loc")))), {"String:number-cut:tracked"})
        quotes = b.set("m", b.str('"' * 130))
        whole = lambda pre="": b.tpl("json", b.hole(pre, "m"), "]" if pre else "")           # noqa: E731
        self.assertEqual(features(self.case(quotes, b.set("m", whole()))), {"Template:json:over-255:single-hole"})
        self.assertEqual(features(self.case(quotes, b.set("u", whole()))), set())
        self.assertEqual(features(self.case(quotes, b.set("m", whole("[")))), set())
        self.assertEqual(features(self.case(quotes, b.set("b", A.Compare(b.id(), "==", whole(), b.str(""))))),
                         {"Template:json:over-255:single-hole"})


class Rules(Json):
    def test_templates(self):
        b = self.b
        for text in ("1 2", "[1,]", "{a:1}", "{}}", "01", "", "'a'", "[" * 33 + "]" * 33):
            self.assertIn(self.verdict(b.set("m", b.tpl("json", text + " "))), ("TK0017",), text)
        for pre, post in (('{', ':1}'), ('["', '"]'), ("1", ""), ("[", "")):
            self.assertEqual(self.verdict(b.set("m", b.tpl("json", b.hole(pre, "a"), post + " "))), "TK0017", pre)
        self.assertIsNone(self.verdict(b.set("m", b.tpl("json", '{"a":1,"a":2}'))))          # keys may repeat
        self.assertIsNone(self.verdict(b.set("m", b.tpl("json", "[" * 32 + "]" * 32))))

    def test_holes(self):
        b = self.b
        for x, fmt, code in (("f", "", "TK2074"), ("w", "", "TK2074"), ("o", "", "TK2074"), ("a", "D3", "TK2073"), ("e", "D3", "TK2073"),
                             ("a", "F1", "TK2073"), ("f", "F1", None), ("s", "", None)):
            self.assertEqual(self.verdict(b.set("m", b.tpl("json", b.hole("", x, fmt), ""))), code, (x, fmt))

    def test_paths(self):
        b = self.b
        read = lambda path: J.JsonStmt(b.id(), b.get("{}", path, "a"))                       # noqa: E731
        self.assertEqual([self.verdict(read(p)) for p in ("a.b[2]", '["$"]', "a..b", "[-1]", "a[*]", "$.a", "a b")],
                         [None, None, "TK2082", "TK2082", "TK2082", "TK2082", None])

    def test_constant_with_an_encoding(self):
        b = self.b
        self.assertEqual(self.verdict(b.set("s", b.str("A\xc4\x8c\xc4\x8c", "utf8"))), "TK2030")
        self.assertIsNone(self.verdict(b.set("s", b.str("\xc4\x8c\xc4\x8c", "utf8"))))
        self.assertIsNone(self.verdict(b.set("s", b.str("ABCDE"))))

    def test_quote_in_a_nested_template(self):
        b = self.b
        text = lambda x: S.Interp(b.id(), (b.hole("", x),), "")                              # noqa: E731
        plus = lambda v: A.Binary(b.id(), "+", b.f("s"), b.str(v))                           # noqa: E731
        self.assertIsNone(self.verdict(b.set("m", text(plus('a"b{')))))
        self.assertIsNone(self.verdict(b.set("m", text(text(plus("a\\b"))))))
        for v in ('"', "{", "}"):
            self.assertEqual(self.verdict(b.set("m", text(text(plus(v))))), "TK0016")

    def test_constant_length(self):
        b = self.b
        self.assertEqual(self.verdict(b.set("s", b.tpl("json", "[1, 2]"))), "TK2077")
        self.assertIsNone(self.verdict(b.set("s", b.tpl("json", "[ 12 ]"))))
        self.assertEqual(self.verdict(b.set("s", T.Ternary(b.id(), b.f("b"), b.f("u"), b.tpl("json", "[1, 2]")))), "TK2077")
        self.assertIsNone(self.verdict(b.set("s", b.str("abcdefgh"))))
        self.assertEqual(self.verdict(b.set("m", b.str("x" * 256))), "TK2030")
        self.assertIsNone(self.verdict(b.set("m", b.str("x" * 255))))

    def test_warnings(self):
        b = self.b

        def warnings(target, node):
            c = self.case(b.set(target, node))
            k = Checker(c)
            k.check_stmt(c.steps[0][0]) if hasattr(k, "check_stmt") else k.stmt(c.steps[0][0])
            return [w for _, w in k.warnings]
        hole = lambda x, fmt="": b.hole("[", x, fmt)                                         # noqa: E731
        self.assertEqual(warnings("u", b.tpl("json", hole("s"), "]")), ["TK2075"])           # 2 + 2 + 6 * 4 = 28 > 20
        self.assertEqual(warnings("u", b.tpl("json", hole("a"), "]")), [""])                 # 2 + 11
        self.assertEqual(warnings("s", b.tpl("json", hole("n"), "]")), ["TK2075"])           # 2 + 3 > 4
        self.assertEqual(warnings("t", b.tpl("json", hole("s"), "]")), [""])                 # tracked
        self.assertEqual(warnings("s", b.tpl("", hole("a"), "abc")), ["TK2076"])             # 4 + 1 > 4
        self.assertEqual(warnings("s", b.tpl("", hole("a"), "ab")), [""])

    def test_reads(self):
        b = self.b
        e = b.entry
        for node, code in ((b.parse("{}"), "TK2081"), (b.parse("{}", e("a", "a"), e("a", "i")), "TK2081"),
                           (b.parse("{}", e("k" * 256, "a")), "TK2081"), (b.parse("{}", e("k" * 255, "a")), None),
                           (b.parse("{}", e("o", sub=[])), "TK2081"), (b.parse("{}", e("a", "a"), e("c", "a")), "TK2079"),
                           (b.parse("{}", e("a", "h", count="h")), "TK2079"), (b.parse("{}", e("a", "a", True, b.f("i"))), "TK2081"), (b.parse("{}", e("a", "w")), "TK2080"),
                           (b.parse("{}", e("a", "o")), "TK2080"), (b.get("{}", "a[-1]", "a"), "TK2082"), (b.get("{}", "", "a"), "TK2082"),
                           (b.get("{}", "a", "w"), "TK2080"), (b.des("{}", "p"), None), (b.parse(b.f("a"), e("a", "a")), "TK2078"),
                           (b.parse("{}", e("a", "a", True, b.str("x"))), "TK2001"),
                           (b.parse("{}", e("a", "p"), e("b", b.member(b.f("p"), "a"))), "TK2079")):
            self.assertEqual(self.verdict(b.set("b", node)), code, repr(node)[:160])

    def test_struct_attributes(self):
        self.assertEqual([(m, k, f) for m, k, _, f in json_members(parse("JB"))],
                         [("n", "n", ""), ("sub", 'in "x"', ""), ("arr", "arr", ""), ("d", "d", "F0")])


class Sources(test_e1.Provenance):
    def test_sources(self):
        for rules in (RJ.RULES, SJ.RULES):
            for source, statement in rules.values():
                self.assertTrue(statement)
                self.resolve(source)


class Generated(unittest.TestCase):
    def test_version_and_fragment(self):
        self.assertRegex(GENERATOR_VERSION, r"^f1[5-9]\.")
        self.assertIn(15, GENERATORS)

    def test_deterministic_and_stored(self):
        a, b = generate(5, cases=4, fragment=15), generate(5, cases=4, fragment=15)
        self.assertEqual(a.program(), b.program())
        self.assertEqual(Batch.from_json(json.loads(json.dumps(a.to_json()))).program(), a.program())

    def test_a_second_run_gives_the_same(self):
        for seed in range(40):
            c = GENERATORS[15](random.Random(seed)).make()
            run_case(c, check_case(c))                                      # no Discard: json.error of an earlier step is not used

    def test_every_rule_is_used(self):
        used, seen = set(), set()
        for seed in range(150):
            c = GENERATORS[15](random.Random(seed)).make()
            cov = Coverage()
            run_case(c, check_case(c), cov)
            it = Interpreter(c, check_case(c), trace=True)
            for k in range(len(c.steps)):
                it.run_step(k)
            used |= {r for _, r in it.trace}
            seen |= {f for f in cov.observable if f.startswith("Json:error:")}
        self.assertEqual(set(SJ.RULES) - used, set())
        self.assertLessEqual({f"Json:error:{e}" for e in SJ.ERRORS[1:]}, seen)

    def test_invalid(self):
        rules = {i["verdict"] for s in range(5) for _, i in make_invalid(s)}
        self.assertTrue({"TK2081", "TK2082"} <= {c for c, _ in rules})


class Minimizer(Json):
    def test_shrinks_a_read(self):
        b = self.b
        c = self.case(b.set("m", b.str('{"a":[1,2,3],"s":"xy","h":7}')),
                      A.If(b.id(), b.parse(b.f("m"), b.entry("s", "s"), b.entry("o", None, True, sub=[b.entry("x", "i"), b.entry("y", "n")]),
                                           b.entry("h", "a")), (b.set("i", b.lit(1)),), ()))
        case, _ = M.minimize(c, lambda cs: ["json.parse(" in M.program(x) for x in cs], log=lambda *_: None)
        reads = [n for n in A.walk(case.code()) if isinstance(n, J.JsonRead)]
        self.assertEqual([len(n.entries) for n in reads], [1])
        self.assertFalse(any(isinstance(n, A.If) for n in A.walk(case.code())))
        self.assertEqual(reads[0].entries[0].entries, ())

    def test_shrinks_a_template_and_a_document(self):
        b = self.b
        c = self.case(b.set("m", b.tpl("json", b.hole('{ "a": ', "a"), b.hole(',\n "s": ', "s"), "}", block=True)))
        case, _ = M.minimize(c, lambda cs: ["json " in M.program(x) for x in cs], log=lambda *_: None)
        self.assertLessEqual(max(len(n.holes) for n in A.walk(case.code()) if isinstance(n, S.Template)), 1)




if __name__ == "__main__":
    unittest.main()
