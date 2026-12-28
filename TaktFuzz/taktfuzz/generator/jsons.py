"""Valid-mode generator of fragment 15 (block 5): JSON and the rest of strings.

Expressions: literals with escapes, characters above 127 and the prefix utf8, raw literals and templates in one line or in
a block, compact, json, json.serialize, and conversions between texts, integers, bools and enums.

Statements: a message is built (a literal, a template with holes, a serialized struct, joined parts) and read by json.parse,
tryGet or deserialize. The document is made for the targets of the read; almost a half of them get one fault: another type, a
number out of range, a missing or repeated key, another length, a text too long, broken syntax, or a message cut by its
variable. What the read gives is decided by the interpreter, never by the generator.

It stands between fragment 10 and the reactive one, so a part of the world cases has these constructs too.
"""
import re

from ..ast import bits as B
from ..ast import cells as K
from ..ast import jsons as J
from ..ast import scalars as A
from ..ast import strings as T
from ..ast import structs as S
from ..ast import world as W
from ..ast.types import BOOL, INT_TYPES, ArrT, StructT, is_enum, is_int, is_real, is_scalar, is_str, is_tracked
from ..rules import jsons as RJ
from ..rules.scalars import Reject
from ..semantics import jsons as SJ
from .times import TimeGen

SHARE = 0.35                    # of the cases of a world
TEXTS = ["a\nb", "\t", 'say "hi"', "c:\\d", "\r\n", "\xe8\xe1p", "{x}", "\\n", "1\n2\n3", "\x80", 'q"\\\t', "\xa0-"]
UTF8 = ["\u010d\u00e1", "\u20ac5", "\U0001f600", "x\u0159"]
WHITE = ["", "", "", "", " ", "  ", "\n", "\t", " \r\n "]
KEYS = ["a", "b", "cd", "temp", "x y", 'q"', "k\\", "\u010d", "A", "a.b", "0", "n_1"]
CHARS = ["a", "Z", "7", " ", '\\"', "\\\\", "\\/", "\\n", "\\t", "\\u0041", "\\u010D", "\xe8", "\\u000a", "\\b"]
REALS = ["0", "1.5", "-0.5", "2.25e1", "1E2", "100", "0.125", "-3.75E+0", "12e-1", "0.1", "1234.5", "5e-324", "1e-400",
         "0.30000001192092896", "16777217"]
BAD_REALS = ["1e39", "-1e39", "1e400", "null", '"1.5"', "true"]
PIECES = ["", " ", "a", "Q7", "  x  y ", "=", "\t", "é".encode("cp1250").decode("latin-1"), "{x}", '"q"', "\\n", "-"]
MESSAGES = [40, 64, 100, 128, 200, 255]
STRUCT_INITS = {"JA": {"a": [5, -7], "v": ["1.25", "-0.5"], "on": [0, 1], "s": ["", 'a"b', "abcdef"]},
                "JB": {"skip": [3], "n": [0, 200], "d": ["2.5", "-1000.0"]},
                "JC": {"w": [7, 65535], "t": ["", "abcdefg", "xy"]}}


def raw(text):
    """The Unicode text as bytes of Windows-1250."""
    return text.encode("cp1250").decode("latin-1")


class JsonGen(TimeGen):
    FRAGMENT = 15

    # --- fields

    def make_fields(self):
        fields = super().make_fields()
        r = self.r
        self.json = r.random() < (1 if self.FRAGMENT == 15 else 0 if self.FRAGMENT == 11 else SHARE)
        if not self.json:
            return fields

        def add(t, init):
            fields.append(A.FieldDecl(f"v{len(fields)}", t, init))
        self.messages = []
        for _ in range(r.choice([1, 1, 2]) if self.FRAGMENT == 15 else 1):
            self.messages.append(f"v{len(fields)}")
            cap = r.choice(MESSAGES)
            add(f"string[{cap} tracked]" if r.random() < 0.35 else f"string[{cap}]", "")
        for name in r.sample(list(STRUCT_INITS), 2 if self.FRAGMENT == 15 else 1):
            init = {m: r.choice(vs) for m, vs in STRUCT_INITS[name].items() if r.random() < 0.7}
            add(name, init)
        if r.random() < 0.4:
            add("JA[2]", [{}, {"a": 1}])
        return fields

    def names(self, pred):
        """A message is not an ordinary text: its value would leave every other use long."""
        return [n for n in super().names(pred) if n not in getattr(self, "messages", ())]

    # --- texts

    def str_leaf(self):
        if self.json and self.r.random() < 0.12:
            if self.r.random() < 0.2:
                return T.StrLit(self.id(), self.r.choice(UTF8).encode("utf-8").decode("latin-1"), "utf8")
            return T.StrLit(self.id(), self.r.choice(TEXTS))
        return super().str_leaf()

    def str_expr(self, depth):
        if self.json and depth > 0 and self.r.random() < 0.2:
            for _ in range(6):
                n = self.new_text(depth)
                if n is not None and self.ok(n):
                    return n
        return super().str_expr(depth)

    def new_text(self, depth):
        k = self.r.random()
        if k < 0.22:
            return self.raw_text("", depth)
        if k < 0.42:
            return self.raw_text("compact", depth)
        if k < 0.7:
            return self.json_text(depth)
        if k < 0.78:
            return self.serialized()
        t = self.r.choice(["int", "bool", "enum", "str"])
        types = self.own_types(is_enum)
        x = self.bool_expr(depth - 1) if t == "bool" else self.text_source(depth) if t == "str" else \
            self.enum_expr(self.r.choice(types), depth - 1) if t == "enum" and types else self.int_expr(depth - 1)
        return A.Convert(self.id(), "string", x)

    def text_source(self, depth):
        """The operand of (string)text: often a tracked variable or a JSON text."""
        k = self.r.random()
        names = self.names(is_tracked)
        if k < 0.35 and names:
            return self.f(self.r.choice(names))
        return self.json_text(depth - 1) if k < 0.5 else self.str_expr(depth - 1)

    def hole(self, pre, depth, json=False):
        """A hole of any kind that the template takes."""
        r = self.r
        k = r.random()
        types = self.own_types(is_enum)
        if k < 0.35:
            x, fmt = self.int_expr(depth), "" if json or r.random() < 0.6 else f"D{r.randint(1, 9)}"
        elif k < 0.6:
            x, fmt = self.str_expr(depth), ""
        elif k < 0.72:
            x, fmt = self.bool_expr(depth), ""
        elif k < 0.82 and types:
            x, fmt = self.enum_expr(r.choice(types), depth), ""
        else:
            x, fmt = self.real_operand(depth), f"F{r.randint(0, 9)}"
            a = self.type_of(x)
            if a is not None and not is_real(a.type):
                x = A.Convert(self.id(), r.choice(["float", "double"]), x)
        return T.Hole(self.id(), pre, x, fmt)

    def raw_text(self, mode, depth):
        r = self.r
        block = r.random() < 0.4
        ends = ["\n", "\n", " \n", "\n\n", "\n  "] if block else [""]

        def piece():
            return r.choice(PIECES) + (r.choice(ends) if r.random() < 0.6 else "") + r.choice(PIECES)
        holes = tuple(self.hole(piece(), depth - 1) for _ in range(r.choice([0, 1, 1, 2])))
        return T.Template(self.id(), mode, holes, piece(), block)

    def white(self):
        return self.r.choice(WHITE)

    def json_text(self, depth):
        """A template of a JSON value: an object, an array or one hole."""
        r = self.r
        holes, text = [], ""
        block = r.random() < 0.4

        def gap():
            w = self.white().replace("\r", "")
            return w if block else w.replace("\n", " ")

        def value(level):
            nonlocal text
            k = r.random()
            if k < 0.6:
                holes.append(self.hole(text, depth - 1, True))
                text = ""
            elif k < 0.85 or level > 1:
                text += r.choice(["1", "-2.5", "true", "null", '"a b"', '"\\u0041 {"', '" : "', "[]", "{}"])
            elif k < 0.93:
                composite(level, "[", "]", 3)
            else:
                composite(level, "{", "}", 2)

        def composite(level, a, b, most):
            nonlocal text
            text += a + gap()
            for i in range(r.randint(1, most)):
                text += ("," + gap() if i else "")
                if a == "{":
                    text += f'"{r.choice(["a", "b c", "id", "k"])}"' + gap() + ":" + gap()
                value(level + 1)
                text += gap()
            text += b
        if r.random() < 0.1:
            value(2)
        else:
            composite(0, *r.choice([("{", "}", 3), ("{", "}", 3), ("[", "]", 3)]))
        if block and r.random() < 0.3:
            text += "\n"
        return T.Template(self.id(), "json", tuple(holes), text, block)

    def serialized(self):
        names = self.composite(lambda t: isinstance(t, StructT) and t.name in STRUCT_INITS)
        arrays = self.composite(lambda t: isinstance(t, ArrT) and t.bounds is None and t.n <= 4 and
                                not isinstance(t.elem, StructT) and is_scalar(t.elem) and not is_real(t.elem))
        r = self.r
        if arrays and r.random() < 0.25:
            return J.Serialize(self.id(), self.f(r.choice(arrays)))
        name = r.choice(names)
        p = self.f(name)
        if self.case.field_type(name).name == "JB" and r.random() < 0.3:
            p = S.Member(self.id(), p, "sub")
        return J.Serialize(self.id(), p)

    def int_expr(self, depth):
        if self.json and depth > 0 and self.r.random() < 0.03:
            r = self.r
            t = r.choice(INT_TYPES)
            x = T.StrLit(self.id(), str(r.choice([0, 7, t.hi, t.lo]))) if r.random() < 0.4 else \
                A.Convert(self.id(), "string", A.Convert(self.id(), t.name, self.int_expr(depth - 1)))
            n = A.Convert(self.id(), t.name, x)
            if self.ok(n):
                return n
        return super().int_expr(depth)

    def bool_expr(self, depth):
        if self.json and depth > 0 and self.r.random() < 0.02:
            n = A.Convert(self.id(), "bool", A.Convert(self.id(), "string", self.bool_expr(depth - 1)))
            k = self.r.random()                                     # as an operand: it must be all bits (N-023)
            if k < 0.2:
                n = A.Not(self.id(), n)
            elif k < 0.6:
                pair = [n, self.bool_expr(depth - 1)]
                self.r.shuffle(pair)
                op = self.r.choice(("==", "!=", "==", "!=", "&", "|"))
                n = (A.Logic if op in "&|" else A.Compare)(self.id(), op, *pair)
            if self.ok(n):
                return n
        return super().bool_expr(depth)

    # --- documents: a list of parts, a text or a hole

    def number_text(self, t):
        r = self.r
        return str(r.choice([t.lo, t.hi, 0, r.randint(0, 100), r.randint(t.lo, t.hi)]))

    def value_text(self, t, utf8, count=False):
        """The text of a value that a target of type t takes."""
        r = self.r
        if isinstance(t, ArrT):
            n = r.choice([0, 1, t.n - 1, t.n]) if count else t.n
            return "[" + ",".join(self.white() + self.value_text(t.elem, utf8) for _ in range(min(n, t.n))) + self.white() + "]"
        if isinstance(t, StructT):
            items = [(key, self.value_text(ft, utf8)) for _, key, ft, _ in W.json_members(t)]
            return self.object_text(items, utf8)
        if t == BOOL:
            return r.choice(["true", "false"])
        if is_enum(t):
            values = [v for _, v in t.members]
            return str(r.choice([0, r.choice(values) | r.choice(values)]) if t.flags else r.choice(values))
        if is_int(t):
            return self.number_text(t)
        if is_real(t):
            return r.choice(REALS)
        chars, size = [], 0
        for _ in range(r.randint(0, t.cap)):
            c = r.choice(CHARS)
            if utf8 and c == "\xe8":
                c = "\xc4\x8d"
            size += 2 if utf8 and c in ("\xc4\x8d", "\\u010D") else 1
            if size > t.cap:
                break
            chars.append(c)
        return '"' + "".join(chars) + '"'

    def key_text(self, key, utf8):
        r = self.r
        text = SJ.key_bytes(key, utf8).replace("\\", "\\\\").replace('"', '\\"')
        if key and r.random() < 0.12:                   # an escaped character is the same character
            c = r.randrange(len(key))
            text = "".join(f"\\u{ord(x):04x}" if i == c else SJ.key_bytes(x, utf8).replace("\\", "\\\\").replace('"', '\\"')
                           for i, x in enumerate(key))
        return f'"{text}"'

    def object_text(self, items, utf8):
        r = self.r
        items = list(items)
        if r.random() < 0.3:
            r.shuffle(items)
        if r.random() < 0.25:                           # an unknown key, also one that differs in a letter's case
            items.insert(r.randint(0, len(items)), (r.choice(["zz", "Temp", "", "u\n"]).replace("\n", "1"),
                                                    r.choice(["null", "[1,{}]", '"\\u0000"', "-1e5", "{\"a\":[]}"])))
        w = self.white
        return "{" + w() + ",".join(w() + self.key_text(k, utf8) + w() + ":" + w() + v + w() for k, v in items) + "}"

    def wrong(self, t, utf8):
        """A value that a target of type t mostly does not take."""
        r = self.r
        if isinstance(t, ArrT):
            n = r.choice([t.n - 1, t.n + 1, t.n + 1])
            return r.choice(["{}", "null", "3"]) if r.random() < 0.2 else \
                "[" + ",".join(self.value_text(t.elem, utf8) for _ in range(n)) + "]"
        if isinstance(t, StructT):
            items = [(key, self.value_text(ft, utf8), ft) for _, key, ft, _ in W.json_members(t)]
            k = r.randrange(len(items))
            if r.random() < 0.4:
                del items[k]
            elif r.random() < 0.3:
                items.append(items[k])
            else:
                items[k] = (items[k][0], self.wrong(items[k][2], utf8), None)
            return self.object_text([x[:2] for x in items], utf8)
        if is_str(t):
            return r.choice(['"' + "x" * (t.cap + 1) + '"', '"' + "x" * (t.cap + 1) + '"', '"\\u0000"', '"\\u0410"', "12", "null",
                             '"\\u0081"', '"\\ud800"', '"' + "x" * t.cap + '\\u0095"', '"' + "x" * (t.cap + 1) + '\\u0000"',
                             '"' + "y" * (t.cap - 1) + '\\ud83d\\ude00"'])
        if is_real(t):
            return r.choice(BAD_REALS)
        if t == BOOL:
            return r.choice(["1", "0", '"true"', "null", "[]"])
        if is_int(t):
            return r.choice([str(t.hi + 1), str(t.lo - 1), "1.0", "1e2", '"5"', "null", "true", "99999999999999999999"])
        return r.choice(["77", "1.0", '"A"', "null", "-1", "300"])

    def broken(self, doc):
        """The document with an error of syntax, or too deep."""
        r = self.r
        k = r.randrange(10)
        if k == 0:
            return doc[:-1]
        if k == 9:                                      # a needless zero before a number
            return re.sub(r"([:,\[]\s*-?|^-?)([0-9])", r"\g<1>0\2", doc, count=1)
        if k == 1:
            return doc + r.choice(["x", "}", ",", " 1"])
        if k == 2 and "," in doc:
            return doc.replace(",", r.choice([",,", ";", " "]), 1)
        if k == 3 and ":" in doc:
            return doc.replace(":", r.choice(["", "=", "::"]), 1)
        if k == 4 and doc[-1] in "}]":
            return doc[:-1] + "," + doc[-1]
        if k == 5 and doc[-1] == "}":
            return doc[:-1] + "," + r.choice(['"y":01', '"y":+1', '"y":.5', '"y":"\\x"', "'y':1", '"y":"\t"', '"y":tru', '"y":"\\u00g0"']) + "}"
        if k >= 6 and doc[-1:] in ("}", "]") and len(doc) > 2 and r.random() < 0.75:
            n = r.choice([31, 31, 32, 40])              # 32 levels are the limit, 33 an error
            return doc[:-1] + (',"y":' if doc[-1] == "}" else ",") + "[" * n + "]" * n + doc[-1]
        if k == 7:
            return r.choice(["", " ", "\xef\xbb\xbf" + doc])
        return doc[:r.randrange(1, len(doc) + 1)]

    # --- targets

    def json_place(self, pred):
        """(place, type) of a target."""
        r = self.r
        for _ in range(8):
            k = r.random()
            if k < 0.3:
                names = [n for n in self.composite(lambda t: isinstance(t, (ArrT, StructT))) if pred(self.case.field_type(n))]
                p = self.f(r.choice(names)) if names else None
            elif k < 0.55:
                structs = self.composite(lambda t: isinstance(t, StructT) and t.name in ("P", "JA", "JC"))
                p = self.f(r.choice(structs))
                p = S.Member(self.id(), p, r.choice(W.struct_fields(self.case.field_type(p.name)))[0])
            elif k < 0.7:
                p, _ = self.place_of(is_scalar)
            else:
                names = self.names(lambda t: is_scalar(t) and pred(t))
                p = self.f(r.choice(names)) if names else None
            if p is None:
                continue
            a = self.type_of(p)
            if a is None or not pred(a.type):
                continue
            try:
                RJ.json_type(a.type)
            except Reject:
                continue
            return p, a.type
        name = r.choice(self.names(is_int))
        return self.f(name), self.case.field_type(name)

    def entries(self, level, utf8, count, fault):
        """([Entry], [(key, text of the value)]); fault: whether one of the values is wrong."""
        r = self.r
        keys = r.sample(KEYS, count)
        bad = r.randrange(count) if fault else -1
        out, items = [], []
        for i, key in enumerate(keys):
            optional = r.random() < 0.35
            if level < 2 and r.random() < 0.15:
                sub, inner = self.entries(level + 1, utf8, r.randint(1, 2), i == bad)
                out.append(J.Entry(self.id(), key, optional, None, None, None, tuple(sub)))
                if not optional or r.random() < 0.6:
                    items.append((key, self.object_text(inner, utf8)))
                continue
            p, t = self.json_place(lambda t: True)
            default = number = None
            if optional and is_scalar(t) and r.random() < 0.75:
                default = self.json_default(t)
            if isinstance(t, ArrT) and r.random() < 0.6:
                names = self.names(is_int)
                number = self.f(r.choice(names))
            out.append(J.Entry(self.id(), key, optional, p, default, number))
            if i == bad:
                k = r.random()
                if k < 0.2:
                    continue
                if k < 0.35:
                    items.append((key, self.value_text(t, utf8)))
                items.append((key, self.wrong(t, utf8) if k >= 0.35 else self.value_text(t, utf8)))
            elif not optional or r.random() < 0.6:
                items.append((key, self.value_text(t, utf8, number is not None)))
        return out, items

    def json_default(self, t):
        if is_enum(t):
            return B.EnumLit(self.id(), t.name, self.r.choice(t.members)[0])
        if t == BOOL:
            return A.BoolLit(self.id(), self.r.random() < 0.5)
        if is_str(t):
            return T.StrLit(self.id(), self.r.choice(["", "def", "-"])[:t.cap])
        return self.lit(self.r.choice([0, 1, 7, 100]))

    # --- statements

    def message_place(self):
        return self.f(self.r.choice(self.messages))

    def build(self, place, doc):
        """Statements that store the document into the message."""
        r = self.r
        k = r.random()
        if k < 0.4 or len(doc) < 4 or len(doc) > 240:
            return [A.Assign(self.id(), place, T.StrLit(self.id(), doc))]
        cut = r.randrange(1, len(doc))
        if k < 0.6:
            return [A.Assign(self.id(), place, T.StrLit(self.id(), doc[:cut])),
                    A.Compound(self.id(), self.f(place.name), "+", T.StrLit(self.id(), doc[cut:]))]
        mode = "compact" if k > 0.9 else ""
        text = doc.replace("\r", "")
        block = "\n" in text or text[-1:] == '"' or text[:1] == '"'
        numbers = [i for i in range(len(text)) if text[i].isdigit() and text[i - 1] in ":[, "]
        holes = ()
        if numbers and r.random() < 0.7:                # a value written by the program
            i = r.choice(numbers)
            j = i
            while j < len(text) and text[j].isdigit():
                j += 1
            x = self.int_expr(1) if r.random() < 0.5 else self.lit(min(int(text[i:j]), 2147483647))
            holes, text = (T.Hole(self.id(), text[:i], x),), text[j:]
        return [A.Assign(self.id(), place, T.Template(self.id(), mode, holes, text, block))]

    def read(self):
        """(statements before the read, the read)"""
        r = self.r
        utf8 = r.random() < 0.3
        k = r.random()
        fault = r.random()
        value_fault = fault < 0.25
        target, entries, path = None, (), ""
        if k < 0.55:
            es, items = self.entries(0, utf8, r.choice([1, 2, 2, 3]), value_fault)
            op, entries, doc = "parse", tuple(es), self.object_text(items, utf8)
        else:
            op = "tryGet" if k < 0.8 else "deserialize"
            target, t = self.json_place((lambda t: True) if op == "tryGet" else lambda t: isinstance(t, (ArrT, StructT)))
            if op == "deserialize" and is_scalar(t):
                name = r.choice(self.composite(lambda t: isinstance(t, StructT) and t.name in STRUCT_INITS))
                target, t = self.f(name), self.case.field_type(name)
            if op == "deserialize" and r.random() < 0.25 and isinstance(target, A.Field) and isinstance(t, StructT) and \
                    t.name in STRUCT_INITS:
                place = self.message_place()            # what serialize wrote, deserialize reads
                source = r.choice([n for n in self.composite(lambda x: x == t)])
                return [A.Assign(self.id(), place, J.Serialize(self.id(), self.f(source)))], \
                    J.JsonRead(self.id(), op, self.f(place.name), target=target)
            doc = self.wrong(t, utf8) if value_fault else self.value_text(t, utf8)
            if op == "tryGet":
                path, doc = self.at_path(doc, utf8, fault)
        if 0.25 <= fault < 0.4:
            doc = self.broken(doc)
        if len(doc) > 255:
            return None, None
        place = self.message_place()
        before, message = [], T.StrLit(self.id(), doc)
        if r.random() < 0.85:
            before, message = self.build(place, doc), self.f(place.name)
            k = r.random()
            if k < 0.05:
                message = A.Convert(self.id(), "string", message)
            elif k < 0.2:                                   # a composed message, sometimes over 255 bytes
                size = r.choice([0, 1, 9, 255 - len(doc), 256 - len(doc), 250])
                message = A.Binary(self.id(), "+", message, T.StrLit(self.id(), " " * size + r.choice(["", "", "x"])
                                                                     if size < 250 else " " * size))
        return before, J.JsonRead(self.id(), op, message, entries, path, target, utf8)

    def at_path(self, doc, utf8, fault):
        """(path, document) with the value at the end of the path."""
        r = self.r
        steps = [r.choice(KEYS + ["$", "$x", "a-b"]) if r.random() < 0.65 else r.randrange(3) for _ in range(r.randint(1, 3))]
        path = ""
        for s in steps:
            if isinstance(s, int):
                path += f"[{s}]"
            elif not set(s) & set('.[]"*?') and (path or s != "$") and r.random() < 0.8:
                path += ("." if path else "") + s
            else:
                path += '["' + s.replace("\\", "\\\\").replace('"', '\\"') + '"]'
        if 0.4 <= fault < 0.5:                          # another document than the path
            steps[r.randrange(len(steps))] = r.choice([0, "zz"])
        for s in reversed(steps):
            if isinstance(s, int):
                doc = "[" + ",".join([r.choice(["1", "null", "[]", '"]"'])] * s + [doc]) + "]"
            else:
                doc = self.object_text([(s, doc)], utf8)
        return path, doc

    def state_use(self):
        """A statement that uses json.error or json.errorPosition."""
        r = self.r
        i = self.f(r.choice(self.names(is_int)))
        t = self.case.field_type(i.name)
        k = r.random()
        if k < 0.35:
            return A.Assign(self.id(), i, A.Convert(self.id(), t.name, J.JsonState(self.id(), "error")))
        if k < 0.65:
            return A.Assign(self.id(), i, A.Convert(self.id(), t.name, J.JsonState(self.id(), "errorPosition")))
        b = self.f(r.choice(self.names(lambda t: t == BOOL)))
        test = A.Compare(self.id(), r.choice(["==", "==", "!="]), J.JsonState(self.id(), "error"),
                         J.ErrorLit(self.id(), r.choice(SJ.ERRORS)))
        return A.Assign(self.id(), b, test)

    def json_stmt(self):
        r = self.r
        k = r.random()
        if k < 0.12:
            return self.text_store()
        if k < 0.24:
            s = self.text_fit()
            if s is not None:
                return s
        before, call = self.read()
        if call is None:
            return None
        k = r.random()
        b = self.f(r.choice(self.names(lambda t: t == BOOL)))
        if k < 0.25:
            out = [J.JsonStmt(self.id(), call)]
        elif k < 0.6:
            out = [A.Assign(self.id(), b, call)]
        elif k < 0.75:
            sides = [self.bool_expr(1), call]
            r.shuffle(sides)
            out = [A.Assign(self.id(), b, A.Logic(self.id(), r.choice(["&&", "||", "&", "|"]), *sides))]
        else:
            cond = A.Not(self.id(), call) if r.random() < 0.3 else call
            out = [A.If(self.id(), cond, (self.assign_stmt(r.random()),), (self.state_use(),) if r.random() < 0.6 else ())]
        for _ in range(r.choice([0, 1, 1, 2])):
            out.append(self.state_use())
        stmts = tuple(before + out)
        return stmts[0] if len(stmts) == 1 else K.Block(self.id(), stmts)

    def text_store(self):
        """A JSON text into its direct target, often a short one."""
        r = self.r
        place = self.f(r.choice(self.names(is_tracked) or self.names(is_str) if r.random() < 0.4 else self.names(is_str)))
        if r.random() < 0.25:
            place = self.message_place()
        n = self.serialized() if r.random() < 0.3 else self.json_text(2)
        if r.random() < 0.2:
            n = S.Ternary(self.id(), self.bool_expr(1), *r.sample([n, self.str_expr(1)], 2))
        if r.random() < 0.15:
            n = A.Convert(self.id(), "string", n)
        return A.Compound(self.id(), place, "+", n) if r.random() < 0.35 else A.Assign(self.id(), place, n)

    def text_fit(self):
        """A JSON text with a known variable whose length is at the capacity of the target of = or += ."""
        r = self.r
        names = self.names(is_str)
        source, target = r.choice(names), r.choice(self.names(is_tracked) or names if r.random() < 0.5 else names)
        if r.random() < 0.3:
            source = r.choice(self.names(is_tracked) or names)
        lossy = [n for n in self.names(is_tracked) if self.case.field_type(n).cap < 60]
        lose = r.random() < 0.35 and len(lossy) > 1     # the source loses its end and the target must know it
        if lose:
            source, target = r.sample(lossy, 2)
        if source == target:
            return None
        room, cap = (self.case.field_type(n).cap for n in (source, target))
        text = "".join(r.choice(TEXTS + ["ab", "\t"]) for _ in range(r.randint(1, 3)))
        if lose or r.random() < 0.2 and room < 60:
            text += "z" * (room - len(text) + 1)
        quoted = SJ.quote(text[:room])
        if quoted is None:
            return None
        free = cap - len(quoted) + (0 if lose else r.choice([-1, 0, 0, 0, 1, 1]))      # bytes for the rest of the text
        hole = lambda pre: (T.Hole(self.id(), pre, self.f(source)),)                             # noqa: E731
        out = [A.Assign(self.id(), self.f(source), T.StrLit(self.id(), text))]
        if r.random() < 0.5 and free >= 2:
            out += [A.Assign(self.id(), self.f(target), T.StrLit(self.id(), "x" * min(free - 2, cap))),
                    A.Compound(self.id(), self.f(target), "+", T.Template(self.id(), "json", hole("["), "]"))]
        elif 5 <= free <= 200:
            out.append(A.Assign(self.id(), self.f(target), T.Template(
                self.id(), "json", hole('["' + "x" * (free - 5) + '",'), "]")))
        else:
            out.append(A.Assign(self.id(), self.f(target), T.Template(self.id(), "json", hole("["), "]")))
        return K.Block(self.id(), tuple(out))

    def stmt(self, depth):
        if self.json and self.r.random() < (0.4 if self.FRAGMENT == 15 else 0.2):
            s = self.json_stmt()
            if s is not None:
                return s
        return super().stmt(depth)


