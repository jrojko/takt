"""L37, L40-L43, B01-B03: constants, questions about types, static assertions and conditions.

Constant expressions are built of the AST of the cases and evaluated by rules/scalars.Checker, whose rules come from the
manual too; a node `Known` stands for a constant of a given type and value written in any way (a name, sizeof, countof).
"""
from dataclasses import dataclass

from ..ast import scalars as A
from ..ast import structs as T
from ..ast.types import parse
from ..printer import scalars as P
from ..rules import scalars as R
from ..rules.scalars import Ann, Checker, Reject, implicit, not_implicit
from .probes import DOC, REF, accept, reject, rule

R1 = rule("R-CONST-05", f"{REF}/konstanty-a-staticke-podminky.md", "const T name = expression; the value is computed in the type; on every level; "
                                       "used before the declaration, except in a block; a cycle is TK2036")
R2 = rule("R-CONST-06", f"{REF}/konstanty-a-staticke-podminky.md", "a longer text than the capacity is TK2037; a constant of a type is Type.Name elsewhere (TK2038)")
R3 = rule("R-CONST-07", f"{REF}/konstanty-a-staticke-podminky.md", "const T[N] of byte sbyte short ushort int uint float with exactly N values (TK2107), only "
                                       "indexed (TK2108), not written (TK3014), index in the bounds (TK2018), other types TK2008")
R4 = rule("R-BOUND-01", f"{REF}/pole.md", "a bound is a constant integer expression (TK2084); length < 1 or lo > hi is TK0008")
R5 = rule("R-ENUM-06", f"{REF}/vycty-a-aliasy.md", "a value of a member is a constant integer or a member of the enum (TK2063) in the range of "
                                     "the type (TK2026); members and constants also later ones; a cycle is TK2036")
R6 = rule("R-SIZE-01", f"{DOC}/expressions-and-conversions.md", "sizeof: scalars, strings N + 1, tracked N + 2, bool[n] n / 8 up, structs packed, "
                                                     "consecutive bools in bits, an empty struct 1; else TK2035")
R7 = rule("R-SIZE-02", f"{REF}/vestavene-funkce.md", "countof: all elements of a fixed array; nameof: the last identifier; other arguments TK2035")
R8 = rule("R-IMPL-01", f"{REF}/vestavene-funkce.md", "implements: the type declares the interface, or is the interface itself")
R9 = rule("R-STATIC-01", f"{REF}/konstanty-a-staticke-podminky.md", "static assert: false is TK2034, not a constant bool TK2033; on every level")
R10 = rule("R-STATIC-02", f"{DOC}/basics.md", "static if in bodies: a constant bool (TK2039); only the chosen branch is checked")

R11 = rule("R-NAME-07", f"{REF}/deklarace-a-inicializace.md", "locals, constants and parameters share the names of all enclosing blocks: TK1011")
R12 = rule("R-CONST-08", f"{REF}/konstanty-a-staticke-podminky.md", "a comparison of constant strings is a constant expression, in the order of the stored bytes (D-113)")
R13 = rule("R-BOUND-02", f"{REF}/pole.md", "a bound may ask for a global or a member declared later; a type that depends on itself is TK2113")
R14 = rule("R-CONST-09", f"{REF}/konstanty-a-staticke-podminky.md", "a type sees its constants by their simple names, also in the head of a handler; other "
                                        "parameters than those of the event are TK2050")


@dataclass(frozen=True, eq=False)
class Known(A.Node):
    text: str
    type: str
    value: int


R.EXPR[Known] = lambda c, n: Ann(parse(n.type), n.value)
P.EXPR[Known] = lambda p, n: n.text

INTS = ("int", "int", "int", "uint", "byte", "sbyte", "short", "ushort")
TYPES = {t: parse(t) for t in set(INTS)}


class Expr:
    """Random constant expressions over literals and known constants."""

    def __init__(self, r, known=()):
        self.r, self.known, self.nid = r, list(known), 0

    def id(self):
        self.nid += 1
        return self.nid

    def num(self, d):
        r = self.r
        k = r.random()
        if d == 0 or k < .15:
            if self.known and r.random() < .6:
                t = [x for x in self.known if x[1] != "bool"]
                if t:
                    return Known(self.id(), *r.choice(t))
            v = r.choice((0, 1, 2, 3, 7, 10, 31, 100, 127, 128, 255, 256, 32767, 32768, 65535, 65536, 2147483647, 2147483648, 4294967295,
                          r.randint(0, 50), r.randint(0, 1000)))
            return A.Lit(self.id(), v, r.choice(("", "", "", "x", "b_", "o")))
        if k < .65:
            op = r.choice("+-*/%&|^+-*" if r.random() < .85 else ("<<", ">>"))
            right = self.num(d - 1) if op not in ("<<", ">>") else A.Lit(self.id(), r.randint(0, 33))
            return A.Binary(self.id(), op, self.num(d - 1), right)
        if k < .72:
            return A.Neg(self.id(), self.num(d - 1))
        if k < .77:
            return A.BitNot(self.id(), self.num(d - 1))
        if k < .9:
            return A.Convert(self.id(), r.choice(INTS), self.num(d - 1))
        return T.Ternary(self.id(), self.bool(d - 1), self.num(d - 1), self.num(d - 1))

    def bool(self, d):
        r = self.r
        k = r.random()
        if d == 0 or k < .15:
            t = [x for x in self.known if x[1] == "bool"]
            return Known(self.id(), *r.choice(t)) if t and r.random() < .6 else A.BoolLit(self.id(), r.random() < .5)
        if k < .6:
            return A.Compare(self.id(), r.choice(("==", "!=", "<", "<=", ">", ">=")), self.num(d - 1), self.num(d - 1))
        if k < .85:
            return A.Logic(self.id(), r.choice(("&&", "||", "&", "|")), self.bool(d - 1), self.bool(d - 1))
        return A.Not(self.id(), self.bool(d - 1))


def judge(n, typ):
    """(value of the constant of type `typ` initialized by n, None) or (None, (code, rule))."""
    c = Checker(A.Case((), ()))
    try:
        a = c.expr(n)
        t = parse(typ)
        if not implicit(a.type, a.const, t):
            raise not_implicit(a.type, a.const, t, "R-ASG-01")
        if a.const is None:
            raise Reject("MODEL", "a value that is not constant")
        return a.const, None
    except Reject as e:
        return None, (e.code, e.rule)


def text(v, typ):
    return ("true" if v else "false") if typ == "bool" else str(v) if v >= 0 else f"({v})"


def expression(r):
    """A chain of constants, each with an expression over the ones before it, and an assertion of the last value."""
    names = [f"§c{k}" for k in range(r.randint(1, 4))]
    level = {n: r.choice(("", "§N.", "§T.")) for n in names}
    out = {"": [], "§N.": [], "§T.": []}
    known, asserts = [], []
    for k, n in enumerate(names):
        for _ in range(60):
            typ = r.choice(INTS + ("bool",) * 3)
            e = Expr(r, known)
            node = e.bool(3) if typ == "bool" else e.num(r.randint(1, 4))
            v, bad = judge(node, typ)
            if bad and (bad[0] == "MODEL" or not bad[0] or bad[1].startswith(("GAP", "MODEL"))):
                continue
            if bad and (k < len(names) - 1 or r.random() < .6):
                continue
            break
        else:
            return None
        line = f"const {typ} {n} = {P.expr(node)};"
        if bad:
            out[level[n]].append(line + " //!")
            code = bad[0]
            files = assemble(r, out, asserts)
            return reject("L37", "expression", code, files, rule=bad[1])
        out[level[n]].append(line)
        known.append((level[n] + n, typ, v))
        asserts.append(f"static assert({level[n]}{n} == {text(v, typ)});")
    r.shuffle(asserts)
    if r.random() < .15:
        n, typ, v = known[-1]
        asserts.append(f"static assert({n} {'!=' if typ == 'bool' or r.random() < .5 else '>'} {text(v, typ)}); //!")
        return reject("L37 L41", "wrong value", "TK2034", assemble(r, out, asserts), rule=R9)
    return accept("L37 L41", "expression", assemble(r, out, asserts), rule=R1)


def assemble(r, out, asserts):
    parts = list(out[""]) + [f"namespace §N\n{{\n{x}\n}}" for x in out["§N."]]
    if out["§T."]:
        parts.append("type §T\n{\n" + "\n".join(r.sample(out["§T."], len(out["§T."]))) + "\n}")
    parts += asserts
    r.shuffle(parts)
    return "\n".join(parts) + "\n"


def block(r):
    """Constants of a block: from the declaration to the end of the block; of a method only from constants."""
    a, b = r.randint(1, 99), r.randint(1, 99)
    k = r.choice(("local", "inner", "before", "after", "not constant", "parameter", "shadow member", "redeclared"))
    body = lambda s, extra="": f"type §T\n{{\nint f;\nconst int M = {a};\n{extra}void Go(int p)\n{{\n{s}\n}}\n}}\n"     # noqa: E731
    if k == "local":
        return accept("L37", k, body(f"const int §k = M + {b};\nstatic assert(§k == {a + b});\nf = §k;"), rule=R1)
    if k == "inner":
        return accept("L37", k, body(f"const int §k = {b};\n{{\nconst int j = §k * 2;\nstatic assert(j == {2 * b});\n}}\n"
                                     f"{{\nconst int j = §k * 3;\nstatic assert(j == {3 * b});\n}}"), rule=R1)
    if k == "before":
        return reject("L37", k, "TK1002", body(f"f = §k; //!\nconst int §k = {b};"), rule=R1)
    if k == "after":
        return reject("L37", k, "TK1002", body(f"{{\nconst int §k = {b};\n}}\nf = §k; //!"), rule=R1)
    if k == "redeclared":
        s = r.choice(("const int p = 1;", "int p;", "var p = 1;", "{ int p = 2; }", "for (int p = 0; p < 2; p++) { f = p; }"))
        return reject("L37 L04", k, "TK1011", body(s + " //!"), rule=R11)
    if k == "shadow member":
        return accept("L37 L04", k, body(f"const int M = {b};\nstatic assert(M == {b});\nstatic assert(§T.M == {a});"), rule=R1)
    use = r.choice(("f", "p", "p + 1")) if k == "parameter" else "f * 2"
    return reject("L41", k, "TK2033", body(f"static assert({use} == 1); //!"), rule=R9)


def wrong(r):
    k = r.choice(("cycle", "cycle", "text", "text", "text fits", "simple name", "not bool", "reference"))
    if k == "cycle":
        n = r.randint(1, 4)
        items = [(f"§c{i}", "int", f"§c{(i + 1) % n} + 1") for i in range(n)]
        parts = [f"const int {a} = {e};" for a, _, e in items]
        r.shuffle(parts)
        return reject("L37", k, "TK2036", *r.choice((["\n".join(parts)], parts)), rule=R1)
    cap = r.randint(1, 9)
    if k == "text":
        return reject("L37", k, "TK2037", f'const string[{cap}] §k = "{"x" * (cap + r.choice((1, 1, 2, 3)))}"; //!\n', rule=R2)
    if k == "text fits":
        n = r.randint(1, cap)
        return accept("L37", k, f'const string[{cap}] §k = "{"x" * n}";\nstatic assert(§k.Length == {n});\n', rule=R2)
    if k == "simple name":
        return reject("L37", k, "TK2038|TK1002", "type §T { const int §k = 1; }\nconst int §j = §k; //!\n", rule=R2)
    if k == "not bool":
        return reject("L41", k, "TK2033", f"static assert({r.choice(('1', '2 + 3', '1.5', '5ms'))}); //!\n", rule=R9)
    return reject("L37", k, "TK3014|TK3015|TK4016|TK2048", "const int §k = 1;\ntype §T\n{\nvoid M()\n{\n§k = 2; //!\n}\n}\n", rule=R1)


def table(r):
    """Constant arrays."""
    t = r.choice(("byte", "sbyte", "short", "ushort", "int", "uint"))
    n = r.randint(1, 6)
    vals = [r.randint(0, 100) for _ in range(n)]
    lit = ", ".join(map(str, vals))
    k = r.choice(("read", "read", "count", "index", "write", "type", "whole", "value"))
    use = lambda s: f"type §T\n{{\n{t} x; int i;\nvoid M()\n{{\n{s}\n}}\n}}\n"                     # noqa: E731
    d = f"const {t}[{n}] §k = [{lit}];\n"
    if k == "read":
        return accept("L37", "array", d + use(f"x = §k[{r.randrange(n)}]; x = §k[i];"), rule=R3)
    if k == "count":
        m = n + r.choice((-1, 1)) if n > 1 else 2
        return reject("L37", "array count", "TK2107", f"const {t}[{m}] §k = [{lit}]; //!\n", rule=R3)
    if k == "index":
        return reject("L37", "array index", "TK2018", d + use(f"x = §k[{n + r.randint(0, 3)}]; //!"), rule=R3)
    if k == "write":
        return reject("L37", "array write", "TK3014", d + use("§k[0] = 1; //!"), rule=R3)
    if k == "type":
        b, v = r.choice((("bool", "true"), ("double", "1.0"), ("string[4]", '"a"')))
        return reject("L37", "array type", "TK2008", f"const {b}[1] §k = [{v}]; //!\n", rule=R3)
    if k == "value":
        lo, hi = TYPES[t].lo, TYPES[t].hi
        return reject("L37", "array value", "TK2004", f"const {t}[2] §k = [1, {r.choice((hi + 1, lo - 1))}]; //!\n", rule=R3)
    return reject("L37", "array whole", "TK2108", d + f"type §T\n{{\n{t}[{n}] y;\nvoid M()\n{{\ny = §k; //!\n}}\n}}\n", rule=R3)


def bounds(r):
    a, b = r.randint(1, 9), r.randint(0, 5)
    k = r.choice(("length", "length", "range", "two", "string", "variable", "real", "bool", "zero", "reversed", "size"))
    c = f"const int §a = {a};\nconst int §b = §a + {b};\n"
    where = r.choice(("global {t} §g;\nstatic assert(countof(§g) == {n});", "struct §S {{ {t} f; }}\nglobal §S §g;\nstatic assert(countof(§g.f) == {n});",
                      "type §T\n{{\n{t} f;\nstatic assert(countof(f) == {n});\n}}"))
    if k == "length":
        x, n = r.choice((("§a * 2 + 1", 2 * a + 1), ("§b", a + b), ("(int)§E.Q", 7), ("sizeof(dt) * §a", 8 * a), ("sizeof(§R)", 6)))
        return accept("L37 L40", "bound", c + "enum §E { Q = 7 }\nstruct §R { int i; short s; }\n" + where.format(t=f"int[{x}]", n=n) + "\n", rule=R4)
    if k == "range":
        return accept("L37", "bound range", c + where.format(t=r.choice(("short", "float", "bool")) + "[-§a..§b]", n=2 * a + b + 1) + "\n", rule=R4)
    if k == "two":
        return accept("L37", "bounds", c + where.format(t="byte[§a, 1..§b]", n=a * (a + b)) + "\n", rule=R4)
    if k == "string":
        return accept("L37 B02", "capacity", c + f"global string[§b] §g;\nstatic assert(sizeof(§g) == {a + b + 1});\n", rule=R4)
    if k == "size":
        return accept("L37 B03", "bound countof", f"type §T\n{{\nint[{a}] f;\nint[countof(f) + 1] g;\nstatic assert(countof(g) == {a + 1});\n}}\n", rule=R4)
    bad = {"variable": ("§v", "TK2084"), "real": ("1.5", "TK2084"), "bool": ("true", "TK2084"), "zero": (r.choice(("§a - §a", "-§a")), "TK0008"),
           "reversed": (f"§a..§a - {r.randint(1, 4)}", "TK0008")}[k]
    return reject("L37", "bound " + k, bad[1], c + f"global int §v = 3;\nglobal int[{bad[0]}] §g; //!\n", rule=R4)


def enum(r):
    base = r.choice(("", " : byte", " : sbyte", " : short", " : ushort", " : int", " : uint"))
    t = parse(base[3:] or "int")
    top = r.randint(1, 20)
    lines, values, prev = [], {}, -1
    n = r.randint(2, 6)
    bad = None
    for k in range(n):
        how = r.choice(("next", "next", "value", "member", "constant", "shift", "qualified"))
        name = f"M{k}"
        old = sorted(values)
        if how in ("member", "qualified") and not old:
            how = "next"
        if how == "next":
            v, e = prev + 1, name
        elif how == "value":
            v = r.choice((r.randint(0, 100), t.hi, t.lo)) if t.name != "uint" else r.randint(0, 100)
            e = f"{name} = {v}"
        elif how == "member":
            o = r.choice(old)
            v, e = values[o] + 1, f"{name} = {o} + 1"
        elif how == "qualified":
            o = r.choice(old)
            v, e = values[o], f"{name} = §E.{o}"
        elif how == "shift":
            v, e = 1 << (top % 7), f"{name} = 1 << (§k % 7)"
        else:
            v, e = top * 2, f"{name} = §k * 2"
        if not t.lo <= v <= t.hi:
            bad = k
        lines.append(e)
        values[name] = prev = v
        if bad is not None:
            break
    head = f"enum §E{base}\n{{\n"
    body = [x + "," for x in lines]
    asserts = "".join(f"static assert(({'uint' if t.name == 'uint' else 'int'})§E.{m} == {v});\n" for m, v in values.items()
                      if bad is None) + f"const int §k = {top};\n"
    if bad is not None:
        if lines[-1].endswith("+ 1") and t.name in ("int", "uint"):
            return None                                             # the overflow of the expression, not of the member
        body[-1] += " //!"
        return reject("L37", "enum range", "TK2026", head + "\n".join(body) + "\n}\n" + asserts, rule=R5)
    if r.random() < .25:
        x, code = r.choice((("1.5", "TK2063"), ("true", "TK2063"), ("§F.A", "TK2063"), ("Bad + 1", "TK2036"), ('"a"', "TK2063")))
        return reject("L37", "enum value", code, "enum §F { A }\n" + head + "\n".join(body) + f"\nBad = {x} //!\n}}\n" + asserts, rule=R5)
    return accept("L37", "enum", *r.choice(([head + "\n".join(body) + "\n}\n" + asserts], [asserts, head + "\n".join(body) + "\n}\n"])), rule=R5)


SCALARS = {"bool": 1, "byte": 1, "sbyte": 1, "short": 2, "ushort": 2, "int": 4, "uint": 4, "float": 4, "double": 8, "time": 4, "tod": 4,
           "date": 8, "dt": 8, "word": 2, "dword": 4}


class Layout:
    """A random struct with its size by the manual."""

    def __init__(self, r, name, structs):
        self.r, self.name = r, name
        self.members, self.size = [], 0
        bits = 0
        flags = r.randint(7, 18) if r.random() < .35 else 0        # a run of bools over the end of a byte
        for k in range(max(flags, r.choice((0, 1, 2, 3, 4, 6, 9)))):
            form = "bool" if k < flags else r.choice(("scalar", "scalar", "bool", "bool", "string", "array", "enum", "struct"))
            count = None
            if form == "bool":
                t, n = "bool", 1
                if bits % 8 == 0:
                    self.size += 1
                bits += 1
                self.members.append((t, f"m{k}", None, 1))
                continue
            bits = 0
            if form == "scalar":
                t = r.choice([x for x in SCALARS if x != "bool"])
                n = SCALARS[t]
            elif form == "string":
                c = r.randint(1, 40)
                tr = r.random() < .3
                t, n = f"string[{c}{' tracked' if tr else ''}]", c + 1 + tr
            elif form == "array":
                b = r.choice([x for x in SCALARS if x != "bool"])
                dims = [r.randint(1, 4) for _ in range(r.randint(1, 3))]
                count = 1
                for d in dims:
                    count *= d
                t, n = f"{b}[{', '.join(map(str, dims))}]", count * SCALARS[b]
            elif form == "enum":
                t, n = "§E", 2
            elif structs:
                s = r.choice(structs)
                t, n = s.name, s.bytes()
            else:
                t, n = "int", 4
            self.size += n
            self.members.append((t, f"m{k}", count, n))

    def bytes(self):
        return self.size or 1

    def text(self):
        return f"struct {self.name}\n{{\n" + "\n".join(f"{t} {m};" for t, m, _, _ in self.members) + "\n}\n"


def sizes(r):
    structs = []
    for k in range(r.randint(1, 3)):
        structs.append(Layout(r, f"§S{k}", structs))
    s = structs[-1]
    asserts = [f"static assert(sizeof({x.name}) == {x.bytes()});" for x in structs]
    asserts += [f"static assert(sizeof(§g) == {s.bytes()});"]
    for t, m, count, n in s.members:
        asserts.append(f"static assert(sizeof(§g.{m}) == {n});")
        if count:
            asserts.append(f"static assert(countof(§g.{m}) == {count});")
    n = r.randint(1, 5)
    asserts += [f"static assert(sizeof(§h) == {n * s.bytes()} && countof(§h) == {n});",
                f"static assert(sizeof({r.choice(list(SCALARS))}) > 0);", "static assert(sizeof(§E) == 2);"]
    t = r.choice(list(SCALARS))
    asserts.append(f"static assert(sizeof({t}) == {SCALARS[t]});")
    b = r.randint(1, 40)
    asserts.append(f"static assert(sizeof(§b) == {(b + 7) // 8} && countof(§b) == {b});")
    texts = [x.text() for x in structs] + [f"enum §E : short {{ A }}\nglobal {s.name} §g;\nglobal {s.name}[{n}] §h;\nglobal bool[{b}] §b;\n"]
    r.shuffle(texts)
    r.shuffle(asserts)
    if r.random() < .2:
        x = r.choice(structs)
        asserts.append(f"static assert(sizeof({x.name}) == {x.bytes() + r.choice((-1, 1))}); //!")
        return reject("L40 B02", "wrong size", "TK2034", "".join(texts) + "\n".join(asserts) + "\n", rule=R6)
    return accept("L40 B02 B03", "struct", "".join(texts) + "\n".join(asserts) + "\n", rule=R6)


def bad_query(r):
    x, item = r.choice((("sizeof(§T)", "B02"), ("sizeof(§I)", "B02"), ("sizeof(p)", "B02"), ("sizeof(t)", "B02"), ("sizeof(1 + 2)", "B02"),
                        ("countof(n)", "B03"), ("countof(§O)", "B03"), ("countof(t)", "B03"), ("nameof(1)", "B01"),
                        ("nameof(a[0])", "B01"), ("nameof(M())", "B01"), ("sizeof(oa)", "B02"), ("countof(s)", "B03"), ("sizeof(§O)", "B02")))
    code = "TK2035|TK2034" if x == "sizeof(§O)" else "TK2035"
    y = f"{x}.Length" if x.startswith("nameof") else x
    return reject(f"L40 {item}", "argument", code, "interface §I { }\nstruct §O { byte b; bool[3] c; }\ntype §T\n{\nint n;\nint[3] a;\nstring[5] s;\n"
                  f"ref §T t;\nint r;\nint M() {{ return 1; }}\nvoid Go(ref int p, out int o)\n{{\no = 1;\n§O oa;\nr = {y}; //!\n}}\n}}\n", rule=R7)


def nameof(r):
    n = r.choice(("a", "Some_Name", "_x9", "LongIdentifier" * r.randint(1, 5)))
    path = r.choice(("§k." + n, "§g." + n, "§E." + n, "§T." + n))
    return accept("L40 B01", "path", f"struct §S {{ int {n}; }}\nenum §E {{ {n} }}\ntype §T {{ const int {n} = 1; }}\nnamespace §k {{ const int {n} = 2; }}\n"
                  f"global §S §g;\nconst string[99] §c = nameof({path});\nstatic assert(§c.Length == {len(n)} && §c.StartsWith(\"{n}\"));\n"
                  f"static assert(nameof({path}).EndsWith(\"{n[-1]}\"));\n", rule=R7)


def implements(r):
    ifs = [f"§I{k}" for k in range(r.randint(1, 3))]
    types = {f"§T{k}": [i for i in ifs if r.random() < .5] for k in range(r.randint(1, 3))}
    parts = [f"interface {i} {{ }}" for i in ifs] + ["struct §S { int a; }"]
    asserts, body = [], []
    ask = lambda a, i: r.choice((f"({a} implements {i})", f"implements({a}, {i})"))                # noqa: E731
    is_ = lambda v: "" if v else "!"                                                               # noqa: E731
    for t, base in types.items():
        parts.append(f"type {t}{' : ' + ', '.join(base) if base else ''} {{ }}")
        for i in ifs:
            asserts.append(f"static assert({is_(i in base)}{ask(t, i)});")
            body.append(f"static assert({is_(i in base)}{ask('f_' + t[1:], i)});")
            body.append(f"static assert({is_(i in base)}(a_{t[1:]}[n] implements {i}));")
    for i in ifs:
        for j in ifs:
            body.append(f"static assert({is_(i == j)}{ask('r_' + i[1:], j)});")
        asserts.append(f"static assert(!(§S implements {i}));")
    host = ["type §H", "{", "int n;"] + [f"{t} f_{t[1:]};\n{t}[2] a_{t[1:]};" for t in types] + [f"ref {i} r_{i[1:]};" for i in ifs] + \
        ["void M()", "{", *body, "}", "}"]
    parts += asserts + ["\n".join(host)]
    r.shuffle(parts)
    if r.random() < .2:
        parts.append(f"static assert({ask('§S', ifs[0])}); //!")
        return reject("L43", "wrong", "TK2034", "\n".join(parts) + "\n", rule=R8)
    return accept("L43", "matrix", "\n".join(parts) + "\n", rule=R8)


ILL = ("§none.Go(1);", "int q = \"a\";", "x = true;", "return 1;", "static assert(false);", "§Type z = 1;")


def strings(r):
    """Comparisons of constant strings by their bytes in Windows-1250, wherever a constant is asked for (D-113)."""
    word = lambda: "".join(r.choice("aAbz~ žéŽ1") for _ in range(r.randint(0, 3)))                  # noqa: E731
    x = word()
    y = r.choice((x, x + "a", word(), word()))
    a, b = x.encode("cp1250"), y.encode("cp1250")
    op, v = r.choice((("==", a == b), ("!=", a != b), ("<", a < b), ("<=", a <= b), (">", a > b), (">=", a >= b)))
    cut = r.randint(0, len(x))
    left = r.choice((f'"{x}"', f'("{x[:cut]}" + "{x[cut:]}")', "§k"))
    e = f'{left} {op} "{y}"'
    k = f'const string[{max(1, len(x))}] §k = "{x}";\n'
    good = e if v else f"!({e})"
    how = r.choice(("assert", "const", "if", "bound", "false"))
    if how == "assert":
        return accept("L41", "strings", k + f"static assert({good});\n", rule=R12)
    if how == "const":
        return accept("L37", "strings", k + f"const bool §b = {e};\nstatic assert(§b == {'true' if v else 'false'});\n", rule=R12)
    if how == "if":
        return accept("L42", "strings", k + f"type §T\n{{\nint x;\nvoid M()\n{{\nstatic if ({good}) {{ x = 1; }}\nelse {{ x = none; }}\n}}\n}}\n",
                      rule=R12)
    if how == "bound":
        return accept("L37", "strings bound", f"global int[{good} ? 3 : 5] §g;\nstatic assert(countof(§g) == 3);\n" + k, rule=R12)
    return reject("L41", "strings", "TK2034", k + f"static assert({'!(' + e + ')' if v else e}); //!\n", rule=R12)


def later(r):
    """The length or size of a global in a declaration that stands before it; a type that depends on itself is an error."""
    t, size = r.choice((("int", 4), ("byte", 1), ("double", 8), ("§R", 6), ("§I", 4)))
    n = r.randint(1, 9)
    ask, v, item = r.choice(((f"countof({{}}§g)", n, "B03"), (f"sizeof({{}}§g)", n * size, "B02")))
    ns = r.choice(("", "", "§N."))
    ask = ask.format(ns)
    x = r.choice((ask, f"{ask} + 1", "§k"))
    m = v + (x[-1] == "1")
    decl = f"global {t}[{n}] §g;"
    if ns:
        decl = f"namespace §N {{ {decl} }}"
    use = r.choice((f"global int[{x}] §h;\nstatic assert(countof(§h) == {m});", f"struct §S {{ string[{x}] s; }}\nstatic assert(sizeof(§S) == {m + 1});",
                    f"alias §A = short[{x}];\nstatic assert(sizeof(§A) == {2 * m});", f"type §T\n{{\nint[{x}] f;\nstatic assert(countof(f) == {m});\n}}",
                    f"type §T : §F {{ void Go(string[{m}] p) {{ }} }}\ninterface §F {{ void Go(string[{x}] p); }}",
                    f"void §f(string[{x}] p) {{ static assert(sizeof(p) == {m + 1}); }}"))
    parts = [use, "struct §R { int a; short b; }", "typedef int §I;", f"const int §k = {ask};", decl]
    if r.random() < .3:
        parts[1:] = r.sample(parts[1:], 4)
    if r.random() < .25:
        q = r.choice(("countof", "sizeof"))
        k = r.randint(1, 3)
        ring = [f"global int[{q}(§g{(i + 1) % k})] §g{i};" for i in range(k)]
        if r.random() < .3:
            ring = [f"const int §c = {q}(§g0);", "global byte[§c] §g0;"]
        return reject("B03" if q == "countof" else "B02", "cyclic global", "TK2113", " ".join(ring) + " //!\n", rule=R13)
    return accept(item, "later global", *r.choice((["\n".join(parts) + "\n"], [parts[0] + "\n", "\n".join(parts[1:]) + "\n"])), rule=R13)


def member(r):
    """The length or size of a data member, wherever it is declared; in a struct too (D-114). The member wins over a global of
    the same name, and a member that depends on itself is an error."""
    struct = r.random() < .5
    t, size = r.choice((("int", 4), ("byte", 1), ("double", 8), ("§R", 6), ("§I", 4)))
    n = r.randint(1, 9)
    q, v = r.choice((("countof", n), ("sizeof", n * size)))
    item = "B03" if q == "countof" else "B02"
    if r.random() < .25:
        k = r.randint(1, 3)
        ring = [f"byte[{q}(m{(i + 1) % k})] m{i};" for i in range(k)]
        if not struct and r.random() < .3:
            ring = [f"const int C = {q}(m0);", "byte[C] m0;"]
        return reject(item, "cyclic member", "TK2113", f"{'struct' if struct else 'type'} §S {{ {' '.join(ring)} }} //!\n", rule=R13)
    k = r.choice(("own", "own", "nested") + (() if struct else ("constant", "alias", "instance")))
    ask = f"{q}({ {'own': 'h', 'constant': 'h', 'nested': 'q.h', 'alias': 'Z', 'instance': 'c.h'}[k]})"
    plus = r.randint(0, 2)
    x = ("K" if k == "constant" else ask) + (f" + {plus}" if plus else "")
    parts = [f"short[{x}] x;"]
    parts += {"own": [f"{t}[{n}] h;"], "constant": [f"{t}[{n}] h;", f"const int K = {ask};"], "alias": [f"{t}[{n}] h;", "alias Z = h;"],
              "nested": ["§Q q;"], "instance": ["§U c;"]}[k]
    if r.random() < .4:
        r.shuffle(parts)
    assertion = f"static assert(countof({'§g.x' if struct else 'x'}) == {v + plus});"
    decl = f"{'struct' if struct else 'type'} §S {{ {' '.join(parts)}{'' if struct else ' ' + assertion} }}"
    tops = [decl, "struct §R { int a; short b; }", "typedef int §I;", f"struct §Q {{ {t}[{n}] h; }}", f"type §U {{ {t}[{n}] h; }}"]
    if struct:
        tops += ["global §S §g;", assertion]
    r.shuffle(tops)
    if r.random() < .2:                                     # a global with the name of the member, in its own namespace
        tops = ["namespace §M {", "global byte[50] h;", *tops, "}"]
    return accept(item, "later member", "\n".join(tops) + "\n", rule=R13)


def early(r):
    """`implements` in the constants that are needed before the bodies: bounds, capacities, enums."""
    v = r.random() < .6
    ask = r.choice(("implements(§T, §I)", "(§T implements §I)"))
    a, b = r.randint(1, 9), r.randint(10, 19)
    n = a if v else b
    x = f"({ask} ? {a} : {b})"
    parts = [r.choice((f"global int[{x}] §g;\nstatic assert(countof(§g) == {n});", f"global string[§k] §g;\nstatic assert(sizeof(§g) == {n + 1});",
                       f"enum §E {{ A = {x} }}\nglobal int[(int)§E.A] §g;\nstatic assert(countof(§g) == {n});",
                       f"struct §S {{ byte[{x}] a; }}\nstatic assert(sizeof(§S) == {n});")),
             f"const int §k = {x};\nstatic assert(§k == {n});", "interface §I { }", "interface §J { }",
             f"type §T : {r.choice(('§I', '§J, §I')) if v else '§J'} {{ }}"]
    r.shuffle(parts)
    return accept("L43", "early", "\n".join(parts) + "\n", rule=R8)


def handler(r):
    """The head of a handler sees the constants of its program."""
    n, m = r.randint(2, 9), r.randint(1, 5)
    bad = r.random() < .3
    cap = r.choice(("§K", f"§K + {m} - {m}", f"§P.§K")) if not bad else "§K + 1"
    group = r.random() < .4
    text = (f"type §A {{ event E(string[{n}] p); }}\nprogram §P\n{{\nconst int §K = {n};\n§A{'[2]' if group else ''} a;\n"
            f"on a{'[int i]' if group else ''}.E(string[{cap}] p) {{ }}{' //!' if bad else ''}\nvoid Takt() {{ }}\n}}\n")
    return reject("L37", "handler", "TK2050", text, rule=R14, solo=True) if bad else accept("L37", "handler", text, rule=R14, solo=True)


def static_if(r):
    """Nested static conditions: the chosen branches carry true assertions, the others code that does not type check."""
    marks = []

    def build(depth, live):
        v = r.random() < .5
        e = Expr(r)
        for _ in range(50):
            node = e.bool(2)
            val, bad = judge(node, "bool")
            if not bad and bool(val) == v:
                cond = P.expr(node)
                break
        else:
            cond = "true" if v else "1 > 2"
        a, b = inner(depth, live and v), inner(depth, live and not v)
        out = [f"static if ({cond})", "{", *a, "}"]
        if r.random() < .8 or not v and live:
            out += ["else", "{", *b, "}"]
        elif live and not v:
            marks.pop()
        return out

    def inner(depth, live):
        if not live:
            return [r.choice(ILL)] + (build(depth - 1, False) if depth and r.random() < .5 else [])
        marks.append(1)
        return [f"x = x + {len(marks)};", "static assert(true);"] + (build(depth - 1, True) if depth and r.random() < .6 else [])
    body = build(2, True)
    k = r.random()
    if k < .2:
        c = r.choice(("x == 1", "1", "x > 0 || true"))
        body.append(f"static if ({c}) {{ x = 1; }} //!")
        return reject("L42", "condition", "TK2039", "type §T\n{\nint x;\nvoid M()\n{\n" + "\n".join(body) + "\n}\n}\n", rule=R10)
    if k < .4:
        return reject("L42", "chosen branch", "TK2001|TK1002", "type §T\n{\nint x;\nvoid M()\n{\nstatic if (1 < 2)\n{\n"
                      + r.choice(('x = "a"; //!', "x = none; //!")) + "\n}\n}\n}\n", rule=R10)
    if k < .5:
        return reject("L42", "syntax", "TK0001", "type §T\n{\nint x;\nvoid M()\n{\nstatic if (true) { }\nelse { x = = 1; } //!\n}\n}\n", rule=R10)
    return accept("L42", "nested", "type §T\n{\nint x;\nvoid M()\n{\n" + "\n".join(body) + "\n}\n}\n", rule=R10)


def assertion(r):
    """A false assertion on every level is reported at its line."""
    k = r.choice(("file", "namespace", "type", "struct", "block", "function"))
    s = r.choice(("static assert(1 > 2); //!", 'static assert(false, "text"); //!', "static assert(2h30m != 150min); //!"))
    t = {"file": "{}", "namespace": "namespace §N\n{{\n{}\n}}", "type": "type §T\n{{\n{}\n}}", "struct": "struct §S\n{{\nint a;\n{}\n}}",
         "block": "type §T\n{{\nvoid M()\n{{\n{}\n}}\n}}", "function": "void §f()\n{{\n{}\n}}"}[k].format("static assert(true, \"ok\");\n" + s)
    return reject("L41", k, "TK2034", t + "\n", rule=R9)


def make(r, target):
    fs = [expression] * 7 + [block] * 2 + [wrong] * 4 + [table] * 2 + [bounds] * 3 + [enum] * 3 + [sizes] * 3 + [bad_query] * 2 + \
        [nameof, implements, implements, early] + [strings] * 2 + [later] * 2 + [member] * 2 + [handler] * (r.random() < .1) + [static_if] * 3 + [assertion]
    return [p for p in (f(r) for f in fs) if p is not None]

