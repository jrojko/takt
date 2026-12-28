"""P01-P04: directives. `#warning` on every active line shows which lines the compiler took."""
from .probes import DOC, REF, accept, reject, rule
from .probes import DEFINES

R1 = rule("R-PP-01", f"{REF}/preprocesor.md", "#if, #elif, #else and #endif choose the first true branch, nested; conditions have ! == != && || ()")
R2 = rule("R-PP-02", f"{REF}/preprocesor.md", "#define and #undef in active code change the symbols of the file, --define gives the first ones")
R3 = rule("R-PP-03", f"{REF}/preprocesor.md", "#error is TK0014, #warning TK0015; in an inactive block nothing")
R4 = rule("R-PP-04", f"{REF}/preprocesor.md", "#region and #endregion are left out without a check of the pairs")
R5 = rule("R-PP-05", f"{REF}/preprocesor.md", "an invalid directive, condition or pairing is TK0013")

PREC = {"||": 1, "&&": 2, "==": 3, "!=": 3}
SYMBOLS = ("ZA", "ZB", "Za", "ZC1", "_z", "ZCLI", "Zcli", "zcli")
GARBAGE = ('"never closed', "/* never closed", "@@@ $ ` é中", "}}} )) ]", "'x' 12ab", "static assert(false);", '$"{', '"""',
           "int = = ;", "plain words")


def condition(r, on, depth=3):
    """(text, value, precedence): with as few parentheses as the precedence allows."""
    k = r.random()
    if depth == 0 or k < .3:
        if r.random() < .15:
            v = r.random() < .5
            return ("true" if v else "false"), v, 5
        s = r.choice(SYMBOLS + ("TAKT", "FOXTROT_2", "FOXTROT_K", "FOXTROT_L"))
        return s, s in on, 5
    if k < .45:
        t, v, p = condition(r, on, depth - 1)
        return "!" + r.choice(("", "", " ")) + (t if p >= 4 else f"({t})"), not v, 4
    op = r.choice(("||", "&&", "==", "!="))
    a, va, pa = condition(r, on, depth - 1)
    b, vb, pb = condition(r, on, depth - 1)
    p = PREC[op]
    a = a if pa > p or pa == p and p < 3 else f"({a})"
    b = b if pb > p else f"({b})"
    s = r.choice((" ", " ", ""))
    v = {"||": va or vb, "&&": va and vb, "==": va == vb, "!=": va != vb}[op]
    return f"{a}{s}{op}{s}{b}", v, p


class File:
    """A random file with directives and the lines of the warnings it gives."""

    def __init__(self, r, target):
        self.r = r
        self.on = {"TAKT", {"F2": "FOXTROT_2", "K": "FOXTROT_K", "L": "FOXTROT_L"}[target], *DEFINES}
        self.lines, self.warned, self.n = [], set(), 0

    def put(self, text):
        self.lines += text.split("\n")

    def d(self, text, note=""):
        r = self.r
        self.put(r.choice(("", "", "  ", "\t")) + "#" + r.choice(("", "", " ")) + text + note)

    def body(self, depth, active):
        for _ in range(self.r.randint(1, 5)):
            self.item(depth, active)

    def item(self, depth, active):
        r = self.r
        k = r.random()
        if k < .35:
            self.d(f"warning w{len(self.lines)}")
            if active:
                self.warned.add((0, len(self.lines)))
        elif k < .5:
            s = r.choice(SYMBOLS)
            how = r.choice(("define", "undef"))
            self.d(f"{how} {s}")
            if active:
                (self.on.add if how == "define" else self.on.discard)(s)
        elif k < .75 and depth:
            self.group(depth - 1, active)
        elif k < .8:
            self.d(r.choice(("region Name", "endregion", 'region "x /*')))
        elif not active:
            self.put(r.choice(GARBAGE))
            if r.random() < .2:
                self.d(r.choice(("error not here", *IGNORED)))
        else:
            self.n += 1
            self.put(r.choice(("static assert(true);", "/* c\n#warning no\n#if never\n#endif bad */", "// #if x",
                               f'const string[99] §s{self.n} = """\n#warning no\n#else\n""";',
                               f"const int §k{self.n} = 1 +\n  2;")))

    def group(self, depth, active):
        r = self.r
        t, v, _ = condition(r, self.on)
        self.d("if " + t, r.choice(("", "", " ")))
        taken = v
        self.body(depth, active and v)
        for _ in range(r.choice((0, 0, 1, 2))):
            t, v, _ = condition(r, self.on)
            self.d("elif " + t)
            self.body(depth, active and v and not taken)
            taken = taken or v
        if r.random() < .6:
            self.d("else")
            self.body(depth, active and not taken)
        self.d("endif")


IGNORED = ("nonsense", "include x", "define TAKT", "undef 1A", "IF TAKT")          # not checked in an inactive part (D-114)


def valid(r, target="F2"):
    f = File(r, target)
    for _ in range(4):
        f.item(3, True)
    f.group(2, True)
    f.d("warning end")
    f.warned.add((0, len(f.lines)))
    return accept("P01 P02 P03 P04", "random", "\n".join(f.lines) + "\n", warn=f.warned, target=target, rule=R1)




def invalid(r, target="F2"):
    on, off = r.choice(("TAKT", "ZCLI", "true")), r.choice(("ZNO", "false", "takt"))
    k = r.choice(("else alone", "endif alone", "elif alone", "no endif", "two else", "elif after else", "else text", "condition",
                  "condition inactive", "define reserved", "define word", "unknown", "unknown inactive", "error", "error inactive"))
    pre = r.choice(("", "static assert(true);\n", "#if TAKT\n#endif\n", "#region\n"))
    n = pre.count("\n") + 1
    kw = dict(target=target, rule=R5)
    if k in ("else alone", "endif alone", "elif alone"):
        w = k.split()[0]
        return reject("P01", k, "TK0013", f"{pre}#{w}{' ' + on if w == 'elif' else ''}\n", line=(0, n), **kw)
    if k == "no endif":
        return reject("P01", k, "TK0013", f"{pre}#if {r.choice((on, off))}\n" + r.choice(("", "#else\n", "#if ZA\n#endif\n")), **kw)
    if k == "two else":
        return reject("P01", k, "TK0013", f"{pre}#if {on}\n#else\n#else\n#endif\n", line=(0, n + 2), **kw)
    if k == "elif after else":
        return reject("P01", k, "TK0013", f"{pre}#if {on}\n#else\n#elif {off}\n#endif\n", line=(0, n + 2), **kw)
    if k == "else text":
        return reject("P01", k, "TK0013", f"{pre}#if {on}\n#else {on}\n#endif\n", line=(0, n + 1), **kw)
    bad = r.choice(("", "ZA ZB", "ZA &&", "|| ZA", "(ZA", "ZA)", "ZA = ZB", "ZA & ZB", "1", "ZA + 1", "!", "ZA == ", '"x"'))
    if k == "condition":
        return reject("P01", k, "TK0013", f"{pre}#if {bad}\n#endif\n", line=(0, n), **kw)
    if k == "condition inactive":
        return reject("P01", k, "TK0013", f"{pre}#if {off}\n#if {bad}\n#endif\n#endif\n", line=(0, n + 1), **kw)
    if k == "define reserved":
        s = r.choice(("TAKT", "FOXTROT_2", "FOXTROT_K", "FOXTROT_L"))
        return reject("P02", k, "TK0013", f"{pre}#{r.choice(('define', 'undef'))} {s}\n", line=(0, n), **kw)
    if k == "define word":
        return reject("P02", k, "TK0013", f"{pre}#{r.choice(('define', 'undef'))} {r.choice(('', '1A', 'A-B', 'Ž', 'A B'))}\n",
                      line=(0, n), **kw)
    if k == "unknown":
        return reject("P01", k, "TK0013", f"{pre}#{r.choice(('IF TAKT', 'include x', 'ifdef TAKT', 'pragma', 'elseif TAKT'))}\n",
                      line=(0, n), **kw)
    if k == "unknown inactive":
        return accept("P01", k, f"{pre}#if {off}\n#{r.choice(IGNORED)}\n#endif\n", target=target, rule=R5)
    if k == "error":
        return reject("P03", k, "TK0014", f"{pre}#if {on}\n#error {r.choice(('stop', 'one, two', ''))}\n#endif\n", line=(0, n + 1),
                      target=target, rule=R3)
    return accept("P03", k, f"{pre}#if {off}\n#error stop\n#else\n#warning here\n#endif\n", warn={(0, n + 3)}, target=target, rule=R3)


def make(r, target):
    return [valid(r, target) for _ in range(3)] + [invalid(r, target) for _ in range(5)]


__all__ = ["make", "condition", "DOC"]
