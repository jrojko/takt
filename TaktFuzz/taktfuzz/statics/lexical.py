"""L01, L57, X01-X03, X05: the lexical level, trailing commas and raw literals."""
from .probes import DOC, REF, accept, reject, rule

R1 = rule("R-LEX-01", f"{REF}/klicova-slova-a-identifikatory.md", "an identifier is [A-Za-z_][A-Za-z0-9_]*, and the case of its letters matters")
R2 = rule("R-LEX-02", f"{REF}/klicova-slova-a-identifikatory.md", "keywords and the names of the built-in types are reserved")
R3 = rule("R-LEX-03", f"{REF}/lexikalni-stavba.md", "white space separates tokens; comments // and /* */, not nested; only ASCII outside comments "
                                    "and strings")
R4 = rule("R-LEX-04", "TaktCompiler/docs/diagnostics.md", "TK0002 a character, TK0003 a number with letters, TK0004 a string and "
                                                          "TK0005 a comment that is not closed")
R5 = rule("R-COMMA-01", "TaktCompiler/docs/design-decisions.md#D-096", "one comma may follow the last item of a list; not in an "
                                                                       "empty list, not two, not in (expr) and [lo..hi]")
R6 = rule("R-RAW-01", f"{REF}/cela-cisla.md", "a raw literal keeps backslashes and quotes; of more lines, the delimiters stand on lines of their "
                                    "own, the prefix of the closing one is removed, line ends become LF; else TK0012")
R7 = rule("R-RAW-02", f"{DOC}/strings.md", "in $$\"\"\" the hole is {{x}}, single braces are text and of a longer run the last two "
                                           "open the hole; there is no $\"\"\"")

LISTS = {               # name: (text with @ for the list, items)
    "enum": ("enum §e {{ {} }}", "ABCD", "{}"),
    "array": ("global int[{n}] §g = [{}];", "1234", "{}"),
    "indices": ("type §t {{ int[2, 3, 4] a; void M() {{ a[{}] = 1; }} }}", None, "0, 1, 2"),
    "dimensions": ("global byte[{}] §g; static assert(countof(§g) == 24);", None, "2, 3, 4"),
    "object": ("struct §s {{ int a; int b; int c; }} global §s §g = {{ {} }};", "abc", "{} = 1"),
    "parameters": ("int §f({}) {{ return 1; }}", "abcd", "int {}"),
    "arguments": ("int §f(int a = 0, int b = 1, int c = 2) {{ return a; }} type §t {{ int x; void M() {{ x = §f({}); }} }}", "123", "{}"),
    "named": ("int §f(int a = 0, int b = 1, int c = 2) {{ return a; }} type §t {{ int x; void M() {{ x = §f({}); }} }}", "abc", "{}: 1"),
    "interfaces": ("interface §ia {{ }} interface §ib {{ }} type §t : {} {{ }}", ("§ia", "§ib"), "{}"),
    "switch": ("type §t {{ int x; int M() {{ return x switch {{ {} }}; }} }}", None, "1 => 2, 3 => 4, _ => 5"),
    "in": ("static assert(3 in [{}]);", "3456", "{}"),
    "assert": ("static assert({});", None, 'true, "text"'),
    "assert one": ("static assert({});", None, "true"),
    "assign": ("type §t {{ int a; int b; int c; void M() {{ ({}) = (1, 2, 3); }} }}", None, "a, b, c"),
    "values": ("type §t {{ int a; int b; int c; void M() {{ (a, b, c) = ({}); }} }}", None, "1, 2, 3"),
    "for": ("type §t {{ int a; int b; void M() {{ for ({}; a < 3; a++) {{ }} }} }}", None, "a = 0, b = 1"),
    "for step": ("type §t {{ int a; int b; void M() {{ for (a = 0; a < 3; {}) {{ }} }} }}", None, "a++, b--"),
    "attributes": ("[{}] void §f() {{ }}", None, "Conditional(ZA)"),
    "attribute": ("[Conditional({})] void §f() {{ }}", None, "ZA"),
}

def comma(r):
    name = r.choice(sorted(LISTS))
    text, items, form = LISTS[name]
    if items is None:
        body, n = form, form.count(",") + 1
    else:
        n = r.randint(1, len(items))
        body = ", ".join(form.format(x) for x in items[:n]) if "{" in form else form
    k = r.random()
    gap = r.choice(("", " ", "\n", " /* , */ ", " // ,\n"))
    if k < .6:
        return accept("L57", name, text.format(body + gap + "," + r.choice(("", " ", "\n", "/**/")), n=n) + "\n", rule=R5)
    bad, what = r.choice(((body + ",,", "two"), (body + "," + gap + ",", "two"), ("," + body, "first"), (",", "alone")))
    return reject("L57", what, "TK0001", text.format(bad, n=n) + "\n", rule=R5)


def not_comma(r):
    k = r.choice(("parentheses", "range", "tracked"))
    if k == "parentheses":
        return reject("L57", k, "TK0001", "static assert((3,) == 3);\n", rule=R5)
    if k == "range":
        return reject("L57", k, "TK0001", "type §t { word w; int x; void M() { x = (int)w[7..0,]; } }\n", rule=R5)
    return reject("L57", k, "TK0001", "global string[4 tracked,] §g;\n", rule=R5)


def identifiers(r):
    """Names that differ in one letter or in the case only, and white space of every kind."""
    base = r.choice(("state", "State_1", "_", "__a", "x9", "Type", "Takt", "INT", "If", "namespace_", "until", "signal", "switch",
                     "alias", "const", "var", "readonly"))
    names = {f"§{base}", f"§{base.swapcase()}", f"§{base}_", f"§_{base}"}
    ws = lambda: r.choice((" ", "\t", "\n", "\r\n", " /**/ ", "\n// c \"\n", " /* /* */ ", "\r\n\r\n", "/***/ "))     # noqa: E731
    out = [f"const{ws()}int{ws()}{n}{ws()}={ws()}{k + 1}{ws()};" for k, n in enumerate(sorted(names))]
    out += [f"static{ws()}assert({ws()}{n}{ws()}=={ws()}{k + 1});" for k, n in enumerate(sorted(names))]
    r.shuffle(out)
    return accept("L01", "identifiers", ws().join(out) + "\n", rule=R1)


def lexical(r):
    k = r.choice(("character", "number", "string", "comment", "keyword", "nested", "contextual", "text"))
    if k == "character":
        c = r.choice(("ř", "€", "@", "`", "\\", "'", "é"))
        return reject("L01", k, "TK0002", f"{r.choice(('const int §a', 'const int §a = 1'))}{c} = 1; //!\n", rule=R3)
    if k == "number":
        return reject("L01", k, "TK0003", f"const int §a = {r.randint(1, 99)}{r.choice(('x', 'abc', 'q1', '_z', 'msx'))}; //!\n", rule=R4)
    if k == "string":
        return reject("L01", k, "TK0004", f"const int §a = 1;\nconst string[9] §b = \"abc{r.choice(('', ';', chr(92) + chr(34)))} //!\n", rule=R4)
    if k == "comment":
        return reject("L01", k, "TK0005", f"const int §a = 1;\n{r.choice(('/*', '/* a *', '/* /* '))} //!\nconst int §b = 2;\n", rule=R4)
    if k == "keyword":
        w = r.choice(("using namespace type struct interface program enum global extern retain in out ref void if else do while for "
                      "foreach break continue return true false int float string time").split())
        return reject("L01", k, "TK0001|TK1008", f"const int {w} = 1; //!\n", rule=R2)
    if k == "nested":
        return reject("L01", k, "TK0001", "/* /* */ */ //!\nconst int §a = 1;\n", rule=R3)
    if k == "contextual":
        w = r.choice(("triggered", "until", "then", "signal", "switch", "case", "default", "nobreak", "State", "Type", "INT"))
        return accept("L01", k, f"type §T {{ int {w}; void M() {{ {w} = {w} + 1; }} }}\n", rule=R2)
    return accept("L01", k, "// ěščř €\n/* 中 */ const string[9] §a = \"řeka\";\nstatic assert(§a.Length == 4);\n", rule=R3)


CHARS = ("a", "B", " ", "\\", "\\n", '"', '""', "{", "}", "/*", "//", "#", ";", "x y", "\t")


def piece(r, n=5):
    while True:
        s = "".join(r.choice(CHARS) for _ in range(r.randint(1, n)))
        if '"""' not in s and s.strip():
            return s


def checks(r, name, value):
    """Assertions that say the constant has this value."""
    out = [f"static assert({name}.Length == {len(value)});"]
    q = "".join({"\n": "\\n", "\t": "\\t", '"': '\\"', "\\": "\\\\"}.get(c, c) for c in value)
    out.append(f"static assert({name}.StartsWith(\"{q}\") && {name}.EndsWith(\"{q}\"));")
    return "\n".join(out) + "\n"


def raw(r):
    k = r.choice(("single", "lines", "lines", "lines", "indentation", "first line", "last line", "dollar"))
    if k == "single":
        v = "a" + piece(r) + "z"
        return accept("X03", k, f'const string[99] §s = """{v}""";\n' + checks(r, "§s", v), rule=R6)
    pad = r.choice(("", "  ", "\t", " \t ", "    "))
    rows = [r.choice(("", " ", "   ")) + piece(r, 3) if r.random() < .8 else "" for _ in range(r.randint(1, 4))]
    if k == "lines":
        text = [r.choice(("", " ", "\t", pad)) if not x else pad + x for x in rows]     # white space only: an empty line
        nl = r.choice(("\n", "\r\n"))
        body = nl.join(['"""', *text, pad + '"""'])
        v = "\n".join(rows)
        if not v:
            return raw(r)
        return accept("X01 X02 X03", k, f"const string[200] §s = {body};\n" + checks(r, "§s", v), rule=R6)
    if k == "indentation":
        good, bad = r.choice((("  ", " "), ("\t", "  "), ("    ", "  \t"), ("  ", "")))
        return reject("X02", k, "TK0012", f'const string[99] §s = """\n{good}one\n{bad}two\n{good}""";\n', rule=R6)
    if k == "first line":
        return reject("X01", k, "TK0012", 'const string[99] §s = """one\ntwo\n""";\n', rule=R6)
    if k == "last line":
        return reject("X01", k, "TK0012", 'const string[99] §s = """\none\ntwo""";\n', rule=R6)
    d = r.choice(('$"""a{1}"""', '$$$"""a{{{1}}}"""'))
    return reject("X05", k, "TK0002|TK0001|TK0004|TK0016", f"type §t {{ string[99] s; void M() {{ s = {d}; }} }}\n", rule=R7)


def make(r, target):
    return [comma(r) for _ in range(7)] + [not_comma(r)] + [identifiers(r)] + [lexical(r) for _ in range(4)] + [raw(r) for _ in range(6)]
