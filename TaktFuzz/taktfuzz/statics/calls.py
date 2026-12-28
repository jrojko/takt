"""L21 the depth of calls and recursion, L36 attributes and their targets, P05 conditional calls."""
from .probes import DEFINES, REF, accept, reject, rule

R1 = rule("R-REC-02", f"{REF}/metody-a-volani.md", "recursion is TK4009, also through an interface and an event")
R2 = rule("R-DEPTH-01", f"{REF}/metody-a-volani.md", "the depth from Takt() = 1, every nested call one more; the limit is F2 17, K 16, L 24 (TK4010)")
R3 = rule("R-ATTR-01", f"{REF}/atributy-taktu.md", "an unknown attribute is TK5001, one on another target TK5002, wrong arguments TK5007")
R4 = rule("R-ATTR-02", f"{REF}/atributy-taktu.md", "more sections and more attributes in a section mean the same")
R5 = rule("R-COND-01", f"{REF}/atributy-taktu.md", "a call of a [Conditional(S)] function counts only where S is defined at its start; its arguments are "
                                    "checked anyway")

LIMIT = {"F2": 17, "K": 16, "L": 24}


def graph(r, target):
    """A random graph of calls without a cycle, its longest path near the limit of the target."""
    want = LIMIT[target] + r.choice((-2, -1, 0, 0, 1, 1, 2))
    chain = want - 1                                            # functions below Takt
    nodes = list(range(chain + r.randint(0, 6)))
    calls = {k: set() for k in nodes}
    for k in range(chain - 1):
        calls[k].add(k + 1)
    for k in nodes[chain:]:                                     # shorter ways in and out of the chain
        a = r.randrange(chain)
        calls[a].add(k)
        if a + 2 < chain:
            calls[k].add(r.randint(a + 2, chain - 1))
    for _ in range(r.randint(0, 5)):
        a, b = sorted(r.sample(range(chain), 2))
        calls[a].add(b)
    dead = r.random() < .3                                      # the last function is conditional and not compiled
    text = [f"{'[Conditional(ZNO)] ' if dead and k == chain - 1 else ''}void §f{k}() {{ {' '.join(f'§f{j}();' for j in sorted(calls[k]))} }}"
            for k in nodes]
    r.shuffle(text)
    text.append("program §P { void Takt() { §f0(); } }")
    if 1 + longest(calls, {chain - 1} if dead else set()) > LIMIT[target]:
        return reject("L21", "depth", "TK4010", "\n".join(text) + "\n", rule=R2, target=target, solo=True)
    return accept("L21" + (" P05" if dead else ""), "depth", "\n".join(text) + "\n", rule=R2, target=target, solo=True)


def longest(calls, without):
    memo = {}

    def deep(k):
        if k not in memo:
            memo[k] = 1 + max((deep(j) for j in calls[k] if j not in without), default=0)
        return memo[k]
    return deep(0)


def recursion(r):
    n = r.randint(1, 5)
    k = r.choice(("functions", "methods", "interface", "event", "no cycle", "property"))
    if k == "functions":
        parts = [f"void §f{i}() {{ {'if (1 < 2) { ' if r.random() < .3 else '{ '}§f{(i + 1) % n}(); }} }}" for i in range(n)]
        r.shuffle(parts)
        return reject("L21", k, "TK4009", "\n".join(parts) + "\n", rule=R1)
    if k == "methods":
        return reject("L21", k, "TK4009", "type §T {\n" + "\n".join(f"void F{i}() {{ F{(i + 1) % n}(); }}" for i in range(n))
                      + "\n}\n", rule=R1)
    if k == "interface":
        return reject("L21", k, "TK4009", "interface §I { void Go(); }\ntype §T : §I { ref §I next; void Go() { next.Go(); } }\n"
                      "program §P { §T a = { next = &b }; §T b = { next = &a }; void Takt() { a.Go(); } }\n", rule=R1, solo=True)
    if k == "event":
        return reject("L21", k, "TK4009", "type §T { event E(); void Go() { emit E(); } }\n"
                      "program §P { §T a; on a.E() { a.Go(); } void Takt() { a.Go(); } }\n", rule=R1, solo=True)
    if k == "property":
        return reject("L21", k, "TK4009", "type §T { int X { get { return Y(); } } int Y() { return X; } }\n", rule=R1)
    parts = [f"void §f{i}() {{ §f{i + 1}(); §f{n}(); }}" for i in range(n)] + [f"void §f{n}() {{ }}"]
    r.shuffle(parts)
    return accept("L21", k, "\n".join(parts) + "\n", rule=R1)


# target: text with @ for the attributes
TARGETS = {
    "enum": "@ enum §e { A, B }", "struct": "@ struct §s { int a; }", "type": "@ type §t { void Takt() { } }", "interface": "@ interface §i { }",
    "scalar global": "@ global int §g;", "void function": "@ void §f() { }", "function": "@ int §f() { return 1; }",
    "struct member": "struct §s { int b; @ float a; }", "member": "type §t { @ int a; }", "void method": "type §t { @ void M() { } }",
    "method": "type §t { @ int M() { return 1; } }", "interface method": "interface §i { @ int M(); }",
    "void interface method": "interface §i { @ void M(); }", "property": "type §t { @ int X { get => 1; } }",
}
GOOD = {        # attribute: (arguments, targets, further codes of a wrong target)
    "Flags": ("", {"enum"}, ""), "JsonName": ('("k")', {"struct member"}, "TK2083"), "JsonFormat": ('("F1")', {"struct member"}, "TK2083"),
    "JsonIgnore": ("", {"struct member"}, "TK2083"), "Aggregate": ("(sum)", {"interface method"}, "TK2103"),
    "Conditional": ("(ZA)", {"void function", "void method"}, ""), "NotPublic": ("", {"struct member"}, "TK5007"),
    "Public": ("", {"scalar global", "member", "struct member"}, "TK5009"), "PublicOut": ("", {"scalar global", "member", "struct member"}, "TK5009"),
    "Startup": ("", set(), "TK5007"), "CycleEnd": ("", set(), "TK5007"), "Cycle": ("", set(), "TK5007"), "Task": ("", set(), "TK5007"),
    "WarmRestart": ("", set(), "TK5007"), "Every400ms": ("", set(), "TK5007"),
}


def attribute(r):
    name = r.choice(sorted(GOOD))
    args, targets, more = GOOD[name]
    k = r.random()
    if r.random() < .12:                                    # every attribute stands at most once (D-114)
        if not targets:
            name, target = r.choice(("Startup", "CycleStart", "CycleEnd")), "program §p { void Takt() { } @ void M() { } }"
        else:
            target = TARGETS[r.choice(sorted(targets))]
        other = args.replace("ZA", r.choice(("ZA", "ZB")))
        two = r.choice((f"[{name}{args}, {name}{other}]", f"[{name}{args}] [{name}{other}]"))
        return reject("L36", "repeated", "TK5007", target.replace("@", two) + " //!\n", rule=R3, solo=not targets)
    if k < .35 and targets:
        t = r.choice(sorted(targets))
        return accept("L36", name, TARGETS[t].replace("@", f"[{name}{args}]") + "\n", rule=R3)
    if k < .8:
        t = r.choice(sorted(set(TARGETS) - targets - ({"struct"} if name.startswith("Public") else set())))
        return reject("L36", "target", "TK5002" + ("|" + more if more else ""), TARGETS[t].replace("@", f"[{name}{args}]") + " //!\n", rule=R3)
    t = r.choice(sorted(targets) or ["void method"])
    bad = r.choice((name.lower(), name.upper(), name + "s", "My." + name, "Unknown"))
    return reject("L36", "unknown", "TK5001", TARGETS[t].replace("@", f"[{bad}{args}]") + " //!\n", rule=R3)


LIFE = ("Startup", "CycleStart", "CycleEnd", "Cycle", "Phase1", "Phase2", "Phase3", "Phase4", "Every400ms", "Every3200ms", "Every25600ms",
        "Every204800ms", "Every1638400ms", "Task", "WarmRestart", "ColdRestart", "EndCycle")


def life(r):
    """Attributes of the parts of a cycle: a method without parameters and a result, of a program."""
    names = r.sample(LIFE, r.randint(1, 6))
    methods = [f"[{a}] void M{k}() {{ n++; }}" for k, a in enumerate(names)]
    k = r.choice(("program", "program", "parameter", "result", "arguments"))
    if k == "arguments":
        a, on = r.choice((("JsonName", "struct member"), ("JsonName()", "struct member"), ("Conditional", "void function"), ("JsonFormat", "struct member"),
                          ("Aggregate", "interface method")))
        return reject("L36", k, "TK5007|TK2083|TK2103", TARGETS[on].replace("@", f"[{a}]") + " //!\n", rule=R3)
    code = None
    if k != "program":
        bad = {"parameter": "void X(int p) { }", "result": "int X() { return 1; }"}[k]
        methods.append(f"[{r.choice(LIFE)}] {bad} //!")
        code = "TK5002|TK5007"
    r.shuffle(methods)
    text = "program §P\n{\nint n;\nvoid Takt() { }\n" + "\n".join(methods) + "\n}\n"
    return reject("L36", k, code, text, rule=R3, solo=True) if code else accept("L36", "life", text, rule=R3, solo=True)


def sections(r):
    """Three attributes in any sections; the effect of [Conditional] shows that it was read."""
    a = ['JsonName("k")', 'JsonFormat("F1")', "Public"]
    r.shuffle(a)
    n = r.randint(1, 3)
    cut = sorted(r.sample((1, 2), n - 1)) + [3]
    out, lo = "", 0
    for hi in cut:
        out += "[" + ", ".join(a[lo:hi]) + r.choice(("", ",", " ,")) + "]" + r.choice((" ", "\n", ""))
        lo = hi
    return accept("L36", "sections", f"struct §s {{ {out} float a; }}\n", rule=R4)


def conditional(r):
    k = r.choice(("effect", "effect", "effect", "effect", "argument", "value", "reserved", "interface", "event", "implements"))
    if k == "effect":
        # an active call closes a cycle of calls (TK4009), an inactive one does not
        s = r.choice(("ZA", *DEFINES, "TAKT", "ZNO", "zcli"))
        on = s in DEFINES or s == "TAKT"
        lines = []
        for _ in range(r.randint(0, 3)):
            if s != "TAKT":
                on = r.random() < .5
                lines.append(f"#{'define' if on else 'undef'} {s}")
        after = r.choice(("", f"#define {s}", f"#undef {s}")) if s != "TAKT" else ""
        call = r.choice((f"§f();\n{after}", f"§f(\n{after}\n);" if after else "§f();"))
        text = "\n".join(lines) + f"\nvoid §g()\n{{\n{call}\n}}\n"
        decl = f"[Conditional({s})] void §f() {{ §g(); }}\n"
        if r.random() < .5:                                     # the declaration in another file, with its own symbols
            files = [text, r.choice(("", f"#define {s}\n", f"#undef {s}\n") if s != "TAKT" else ("",)) + decl]
        else:
            files = [decl + text]
        return reject("P05 P02", "active", "TK4009", *files, rule=R5) if on else accept("P05 P02", "inactive", *files, rule=R5)
    if k == "argument":
        return reject("P05", k, "TK2001", "[Conditional(ZNO)] void §f(int a) { }\nvoid §g()\n{\n§f(\"text\"); //!\n}\n", rule=R5)
    if k == "value":
        return reject("P05", k, "TK5002", "[Conditional(ZA)] int §f() { return 1; } //!\n", rule=R5)
    if k == "reserved":
        return reject("P05", k, "TK5002", "type §T\n{\n[Conditional(TAKT)] void Takt() { } //!\n}\n", rule=R5)
    if k == "interface":
        return reject("P05", k, "TK5002", "interface §I\n{\n[Conditional(TAKT)] void M(); //!\n}\n", rule=R5)
    if k == "event":
        return reject("P05", k, "TK5002", "type §T\n{\n[Conditional(TAKT)] event E(); //!\n}\n", rule=R5)
    return reject("P05", k, "TK5002", "interface §I { void M(); }\ntype §T : §I\n{\n[Conditional(TAKT)] void M() { } //!\n}\n", rule=R5)


def make(r, target):
    return [graph(r, target)] + [recursion(r) for _ in range(2)] + [attribute(r) for _ in range(7)] + [life(r), sections(r)] + \
        [conditional(r) for _ in range(5)]
