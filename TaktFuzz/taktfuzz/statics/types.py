"""L38 aliases, L39 typedef, L14 var."""
from .probes import DOC, REF, accept, reject, rule

R1 = rule("R-ALIAS-01", f"{DOC}/basics.md", "a path alias names a global, constant, member, parameter, element or bit with constant "
                                             "selectors; anything else is TK2088, also unused")
R2 = rule("R-ALIAS-02", f"{REF}/jmena-a-prostory.md", "a type alias is the same type, at the top level or in a namespace; a cycle is TK1013")
R3 = rule("R-NOM-01", f"{REF}/vycty-a-aliasy.md", "typedef: a type of its own; (T)x converts from and to the built-in types")
R4 = rule("R-NOM-02", f"{DOC}/basics.md", "values of one typedef: == !=, numeric also < <= > >= + -; other operators TK2002 or TK2003; "
                                           "typedef to typedef TK2023; another type TK2001")
R5 = rule("R-VAR-02", f"{DOC}/basics.md", "var takes the type of the value; without a value or with a list TK2060; a visible type named "
                                           "var comes first")

NUM = {"byte": "7", "sbyte": "-7", "short": "7", "ushort": "7", "int": "7", "uint": "7", "float": "1.5", "double": "1.5"}
BASES = {**NUM, "word": "0x7", "dword": "0x7"}


def typedef(r):
    t, u = r.choice(list(BASES)), r.choice(list(BASES))
    same = r.choice(("A", "A", "Alias"))
    head = f"typedef {t} §A;\ntypedef {u} §B;\nalias §Alias = §A;\nalias §Base = {t};\ntypedef §Base §C;\n"
    body = lambda s: head + f"type §T\n{{\n§A a; §{same} a2; §B b; {t} raw; bool q; §A[3] arr;\n§A Get(§A p) {{ return p; }}\n" \
        f"void M()\n{{\n{s}\n}}\n}}\n"                                                              # noqa: E731
    numeric = t in NUM
    k = r.choice(("operator", "operator", "operator", "equal", "assign", "assign wrong", "assign base", "convert", "between", "argument",
                  "argument wrong", "base", "literal", "relational"))
    if k == "operator":
        op = r.choice(("+", "-", "*", "/", "%", "&", "|", "^"))
        good = op in "+-" and numeric
        s = f"a = a {op} a2;"
        return accept("L39", "operator " + op, body(s), rule=R4) if good else \
            reject("L39", "operator", "TK2002|TK2003", body(s + " //!"), rule=R4)
    if k == "equal":
        return accept("L39", k, body(f"q = a {r.choice(('==', '!='))} a2;"), rule=R4)
    if k == "relational":
        s = f"q = a {r.choice(('<', '<=', '>', '>='))} a2;"
        return accept("L39", k, body(s), rule=R4) if numeric else reject("L39", k, "TK2002", body(s + " //!"), rule=R4)
    if k == "assign":
        return accept("L39", k, body(f"a = a2; a = Get(a2); arr[1] = a; a = (§A)(raw); a = (§A)({BASES[t]}); raw = ({t})a;"), rule=R3)
    if k == "assign wrong":
        return reject("L39", k, "TK2001", body(r.choice(("a = b; //!", "b = a; //!"))), rule=R3)
    if k == "assign base":
        return reject("L39", k, "TK2001", body(r.choice(("a = raw; //!", "raw = a; //!"))), rule=R3)
    if k == "convert":
        return accept("L39", k, body(f"b = (§B)(({u})(({t})a));" if (t in NUM) == (u in NUM) or not {t, u} & {"float", "double"} else "a = a2;"), rule=R4)
    if k == "between":
        return reject("L39", k, "TK2023", body("b = (§B)a; //!"), rule=R4)
    if k == "argument":
        return accept("L39", k, body("a = Get(a);\nvar v = Get(a);\nv = a;"), rule=R3)
    if k == "argument wrong":
        return reject("L39", k, "TK2001", body("a = Get(b); //!"), rule=R3)
    if k == "base":
        x = r.choice(("bool", "string[5]", "time", "date", "dt", "tod", "§S", "§E", "§I"))
        return reject("L39", k, "TK2062", f"struct §S {{ int a; }}\nenum §E {{ A }}\ntype §I {{ }}\ntypedef {x} §A; //!\n", rule=R3)
    return accept("L39 L40", "size", body(f"static assert(sizeof(§A) == sizeof({t}) && sizeof(§Alias) == sizeof(a));"), rule=R3)


def path_alias(r):
    if r.random() < .2:
        return bits_alias(r)
    n = r.randint(0, 3)
    good = {"member": "f", "part": "s.a", "element": f"arr[{n}]", "constant index": "arr[K]", "nested": "ss[1].b[K]", "bit": f"w[{n}]",
            "global": "§g", "global element": f"§ga[{n}]", "constant": "K", "chain": "First", "two dimensions": "m[1, K]"}
    bad = {"dynamic index": "arr[i]", "dynamic bit": "w[i]", "property": "Prop", "call": "Get()", "operator": "f + 1", "literal": "5",
           "conversion": "(int)f", "type": "int", "parentheses": None}
    head = "struct §S { int a; int[3] b; }\nglobal int §g;\nglobal int[4] §ga;\ntype §T\n{\nconst int K = 2;\nint f; int i; §S s; §S[2] ss; int[4] arr; " \
        "word w; int[2, 3] m; int Prop { get => 1; }\nint Get() { return 1; }\nalias First = arr[0];\n"
    where = r.choice(("member", "block"))
    k = r.random()
    if k < .5:
        name = r.choice(list(good))
        p = good[name]
        use = {"bit": "Z = true; if (Z) { i = 1; }", "constant": "i = Z; static assert(Z == 2);"}.get(
            name, "Z = Z + 1; Z += 2; i = Z; int o = 0; Take(ref Z);")
        decl = f"alias Z = {p};"
        text = head + "void Take(ref int x) { x = 1; }\n" + (decl + "\nvoid M()\n{\n" if where == "member" else f"void M()\n{{\n{decl}\n") + use + "\n}\n}\n"
        return accept("L38", f"{where} {name}", text, rule=R1)
    if k < .85:
        name = r.choice([x for x, v in bad.items() if v])
        decl = f"alias Z = {bad[name]}; //!"
        text = head + (decl + "\nvoid M()\n{\n" if where == "member" else f"void M()\n{{\n{decl}\n") + "}\n}\n"
        return reject("L38", name, "TK2088|TK0001", text, rule=R1)
    if k < .9:
        return reject("L38", "cycle", "TK2088", head + "alias Z1 = Z2;\nalias Z2 = Z1;\n}\n", rule=R1)
    if k < .95:
        return reject("L38", "through an instance", "TK1007|TK2088", head + "void M()\n{\n}\n}\ntype §U\n{\n§T t; int x;\nvoid M()\n{\nx = t.First; //!\n}\n}\n", rule=R1)
    return reject("L38", "scope", "TK1002", head + "void M()\n{\n{\nalias Z = f;\nZ = 1;\n}\nZ = 2; //!\n}\n}\n", rule=R1)


def bits_alias(r):
    """An alias of a range of bits is the range, for reading and writing, with its errors (D-114)."""
    path, bits = r.choice((("w", 16), ("d", 32), ("b", 8), ("ws[1]", 16), ("s.w", 16), ("§gw", 16)))
    lo = r.randint(0, bits - 2)
    hi = r.randint(lo + 1, bits - 1)
    k = r.choice(("read write", "read write", "constant bounds", "chain", "too wide", "outside", "variable", "not bits"))
    top = (1 << (hi - lo + 1)) - 1
    text, code, use = f"{path}[{lo}..{hi}]", None, f"Z = {r.randint(0, top)}; u = Z + 1; Z = u; if (Z == {top}) {{ u = 0; }}"
    if k == "constant bounds":
        text = f"{path}[K - {40 - lo}..K - {40 - hi}]"
    elif k == "too wide":
        if hi - lo == 31:
            hi, top = 30 + lo, (1 << 31) - 1
            text = f"{path}[{lo}..{hi}]"
        code, use = "TK2057", f"Z = {top + r.randint(1, 5)}; //!"
    elif k == "outside":
        code, text = "TK2056", f"{path}[{lo}..{bits + r.randint(0, 3)}]"
    elif k == "variable":
        code, text = "TK2055", f"{path}[{r.choice((f'i..{hi}', f'0..i'))}]"
    elif k == "not bits":
        code, text = "TK2054", f"{r.choice(('i', 'f', 's.a'))}[0..3]"
    decl = f"alias Z = {text};" + (" //!" if code and k != "too wide" else "")
    if k == "chain":
        decl = f"alias Y = {text};\nalias Z = Y;"
    if code and k != "too wide":
        use = ""
    where = r.choice(("member", "block"))
    src = "struct §S { int a; word w; }\nglobal word §gw;\ntype §T\n{\nconst int K = 40;\nword w; dword d; byte b; word[2] ws; §S s; int i; float f; uint u;\n" + \
        (decl + "\nvoid M()\n{\n" if where == "member" else f"void M()\n{{\n{decl}\n") + use + "\n}\n}\n"
    return reject("L38", "bits " + k, code, src, rule=R1) if code else accept("L38", "bits " + k, src, rule=R1)


def scope(r):
    """The path is bound where the alias stands: a later local of the same name does not change it. The types differ, so
    another binding is an error."""
    after = r.choice(("short f = 1;\ng = f;\n{0}", "{{\nshort f = 1;\ng = f;\n{0}\n}}", "for (short f = 1; f < 2; f++)\n{{\n{0}\n}}",
                      "{{\nstring[3] f = \"a\";\n{{\n{0}\n}}\n}}")).format("Take(ref Z); Z = 70000;")
    member = r.random() < .5
    return accept("L38", "binding", "type §T\n{\nint f; short g;\n" + ("alias Z = f;\n" if member else "") + "void Take(ref int x) { x = 1; }\n"
                  "void M()\n{\n" + ("" if member else "alias Z = f;\n") + after + "\n}\n}\n", rule=R1)


def type_alias(r):
    t = r.choice(("int", "float", "string[12]", "byte[3]", "bool", "§S", "§E", "time", "word", "int[2, 3]", "string[5][2]", "short[-1..1]"))
    k = r.choice(("same", "same", "chain", "cycle", "namespace", "enum", "constant"))
    pre = "struct §S { int a; }\nenum §E { A, B = 4 }\n"
    if k == "same":
        return accept("L38", "type", pre + f"alias §A = {t};\nglobal §A §g;\nglobal {t} §h;\nstatic assert(sizeof(§g) == sizeof(§h));\ntype §T\n{{\n"
                      "void M()\n{\n" + ("§g = §h;\n" if "[" not in t or t.startswith("string[12") else "") + "}\n}\n", rule=R2)
    if k == "chain":
        n = r.randint(2, 5)
        parts = [f"alias §A{i} = §A{i + 1};" for i in range(n)] + [f"alias §A{n} = double;", "static assert(sizeof(§A0) == 8);"]
        r.shuffle(parts)
        return accept("L38", "type chain", "\n".join(parts) + "\n", rule=R2)
    if k == "cycle":
        n = r.randint(1, 4)
        return reject("L38", "type cycle", "TK1013|TK2088", "\n".join(f"alias §A{i} = §A{(i + 1) % n};" for i in range(n)) + "\nglobal §A0 §g;\n", rule=R2)
    if k == "namespace":
        return accept("L38 L04", "type namespace", "namespace §N { alias A = §S; struct §S { int a; int b; } }\nusing §N;\nstatic assert(sizeof(A) == 8);\n"
                      "static assert(sizeof(§N.A) == 8);\n", rule=R2)
    if k == "enum":
        return accept("L38", "type enum", pre + "alias §A = §E;\nstatic assert((int)§A.B == 4 && §A.B == §E.B);\n", rule=R2)
    return accept("L38 L37", "type constant", f"type §T {{ const int K = {n_(r)}; }}\nalias §A = §T;\nstatic assert(§A.K == §T.K);\n", rule=R2)


def n_(r):
    return r.randint(1, 99)


def var(r):
    values = {"int": "f", "short": "sh", "ushort": "us", "byte": "(byte)f", "uint": "u", "float": "fl", "bool": "f > 1", "time": "5ms",
              "string": "st", "§E": "§E.B", "dt": "@2026-01-01T00:00", "§S": "s", "word": "w", "double": "(double)f", "tod": "@12:00"}
    pre = "struct §S { int a; }\nenum §E { A, B }\nvoid §by(ref {t} x) { }\n"
    head = "type §T\n{\nint f; short sh; ushort us; uint u; float fl; string[7] st; §S s; word w; int[3] arr; ref int port;\n"
    k = r.choice(("type", "type", "type", "list", "no value", "array", "void", "for", "own type", "again"))
    if k == "type":
        t = r.choice(list(values))
        tt = "string[7]" if t == "string" else t
        return accept("L14", "type", pre.replace("{t}", tt) + head + f"void M()\n{{\nvar v = {values[t]};\n§by(ref v);\n}}\n}}\n", rule=R5)
    pre = pre.replace("{t}", "int")
    if k == "for":
        return accept("L14", k, pre + head + "void M()\n{\nfor (var i = 0, j = 5; i < j; i++)\n{\n§by(ref i);\n§by(ref j);\n}\n}\n}\n", rule=R5)
    if k == "own type":
        return accept("L14", k, "namespace §N\n{\nstruct var { int a; }\ntype §T\n{\nvoid M()\n{\nvar v;\nv.a = 1;\n}\n}\n}\n", rule=R5)
    if k == "again":
        return reject("L14", k, "TK2001", pre + head + "void M()\n{\nvar v = f;\nv = fl; //!\n}\n}\n", rule=R5)
    s, code = {"list": ("var v = [1, 2];", "TK2060"), "no value": ("var v;", "TK2060"), "array": ("var v = arr;", "TK2061"),
               "void": ("var v = §by(ref f);", "TK2015|TK2061|TK2060")}[k]
    return reject("L14", k, code, pre + head + f"void M()\n{{\n{s} //!\n}}\n}}\n", rule=R5)


def make(r, target):
    return [typedef(r) for _ in range(7)] + [path_alias(r) for _ in range(6)] + [scope(r), scope(r)] + [type_alias(r) for _ in range(3)] + \
        [var(r) for _ in range(4)]
