"""L02-L04: order, namespaces, `using` and the lookup of names. Constants and structs with different values stand on many
levels; an assertion at a random place says which one the name must mean."""
from .probes import REF, accept, reject, rule

R1 = rule("R-NS-01", f"{REF}/jmena-a-prostory.md", "a name is looked up in locals, members, namespaces from the inner one, usings")
R2 = rule("R-NS-02", f"{REF}/jmena-a-prostory.md", "no such name is TK1002, no such type TK1003, more symbols of usings TK1004")
R3 = rule("R-NS-03", f"{REF}/jmena-a-prostory.md", "a namespace may continue; two declarations of a name in one are TK1001, a namespace and a "
                                   "declaration of the same name TK1010")
R4 = rule("R-NS-04", f"{REF}/jmena-a-prostory.md", "the order of files and declarations does not matter; no plain variable at the top level")
R5 = rule("R-CONST-04", f"{REF}/konstanty-a-staticke-podminky.md", "a constant of a type is a simple name inside the type and Type.Name elsewhere")

SPACES = ("§A", "§A.B", "§A.B.C", "§D", "§D.B")


def outward(ns):
    """The namespaces from the inner one to the global one."""
    while ns:
        yield ns
        ns = ns.rpartition(".")[0]
    yield ""


def lookup(r, target=None):
    names = ("§x", "§X", "§y")
    types = r.random() < .4
    decls = {}                                      # {(ns, name): value}; values are different sizes
    value = 0
    for ns in ("",) + SPACES:
        for n in names:
            if r.random() < .3:
                value += r.randint(1, 9)
                decls[ns, n] = value
    members = {} if types else {n: 900 + k for k, n in enumerate(names) if r.random() < .25}
    local = {} if types else {n: 800 + k for k, n in enumerate(names) if r.random() < .2}
    where = r.choice(("ns", "member", "block"))
    at = r.choice(("",) + SPACES)
    existing = sorted({ns for ns, _ in decls if ns} | {at} - {""})
    outer = r.sample(existing, min(len(existing), r.choice((0, 0, 1, 2))))      # usings of the file and of the block
    inner = r.sample(existing, min(len(existing), r.choice((0, 0, 1)))) if at else []
    name = r.choice(names)

    found = None
    if where == "block" and name in local:
        found = [local[name]]
    elif where != "ns" and name in members:
        found = [members[name]]
    else:
        for ns in outward(at):
            if (ns, name) in decls:
                found = [decls[ns, name]]
                break
        else:
            found = sorted({decls[u, name] for u in outer + inner if (u, name) in decls})
    # the declarations, scattered in files
    def declare(n, v):
        return f"struct {n} {{ byte[{v}] a; }}" if types else f"const int {n} = {v};"
    pieces = [declare(n, v) if not ns else f"namespace {ns} {{ {declare(n, v)} }}" for (ns, n), v in decls.items()]
    pieces += [f"namespace {ns} {{ }}" for ns in existing]
    r.shuffle(pieces)
    what = "types" if types else "constants"
    wrong = r.random() < .3
    if len(found) == 1:
        v = found[0] + (r.randint(1, 5) if wrong else 0)
        code = "TK2034" if wrong else None
        query = f"static assert(sizeof({name}) == {v});" if types else f"static assert({name} == {v});"
    else:
        code = "TK1004" if found else "TK1003" if types else "TK1002|TK2038"
        query = f"{'struct §Q { ' if where == 'ns' else ''}{name} §f;{' }' if where == 'ns' else ''}" if types else \
            f"static assert({name} == 1);"
    query += " //!" if code else ""
    if where == "member":
        body = "type §T { " + " ".join(f"const int {n} = {v};" for n, v in members.items()) + f"\n{query}\n}}"
    elif where == "block":
        body = "type §T { " + " ".join(f"const int {n} = {v};" for n, v in members.items()) + " void §M() { " + \
            " ".join(f"const int {n} = {v};" for n, v in local.items()) + f"\n{query}\n}} }}"
    else:
        body = query
        if members:
            pieces.append("type §T { " + " ".join(f"const int {n} = {v};" for n, v in members.items()) + " }")
    head = "".join(f"using {u};\n" for u in outer)
    if at:
        body = f"namespace {at}\n{{\n" + "".join(f"using {u};\n" for u in inner) + body + "\n}"
    cut = r.randint(0, len(pieces))
    main = head + "\n".join(pieces[:cut]) + "\n" + body + "\n"
    files = [main, "\n".join(pieces[cut:]) + "\n"]
    level = "local" if where == "block" and name in local else "member" if where != "ns" and name in members else \
        "using" if found and not any((ns, name) in decls for ns in outward(at)) else "namespace"
    label = f"{what} {level}" if len(found) == 1 else f"{what} {'ambiguous' if found else 'missing'}"
    item = "L02 L03 L04"
    return reject(item, label, code, *files, rule=R1) if code else accept(item, label, *files, rule=R1)


def relative(r):
    """The first part of `B.x` is looked up from the inner namespace outwards; the nearest one decides also when it has no
    such member (TK1007), and `using A;` does not make the namespaces nested in A visible (TK1002)."""
    spaces = r.sample(("§A", "§A.§B", "§A.§C", "§A.§C.§B", "§B", "§D", "§D.§B", "§A.§B.§C"), r.randint(2, 6))
    have = {n: v for v, n in enumerate(spaces, 1) if r.random() < .75}          # the namespaces with a constant §x
    known = {ns for n in spaces for ns in outward(n) if ns}
    at = r.choice(("",) + tuple(sorted(known)) * 2)
    path = r.choice(("§B", "§B", "§B", "§C", "§C.§B", "§A.§B"))
    head, _, rest = path.partition(".")
    using = r.choice(sorted(known)) if r.random() < .4 else ""
    near = next((ns for ns in (f"{o}.{head}".lstrip(".") for o in outward(at)) if ns in known), None)
    full = near and near + (rest and "." + rest)
    v = have.get(full)
    code = "TK1002" if near is None else "TK1007" if v is None else None
    query = f"static assert({path}.§x == {v or 1});" + (" //!" if code else "")
    use = f"using {using};\n" if using else ""
    body = f"namespace {at}\n{{\n{use}{query}\n}}\n" if at else f"{use}{query}\n"
    parts = [f"namespace {n} {{ {f'const int §x = {have[n]};' if n in have else 'const int §z = 0;'} }}\n" for n in spaces]
    r.shuffle(parts)
    files = r.choice(([body, "".join(parts)], [body + "".join(parts)], ["".join(parts), body]))
    label = "relative" if v else "relative no member" if near else "relative missing"
    return reject("L03 L04", label, code, *files, rule=R1) if code else accept("L03 L04", label, *files, rule=R1)


def qualified(r):
    ns = r.choice(SPACES)
    v = r.randint(1, 99)
    forms = [("constant", f"const int §k = {v};", f"{ns}.§k", v), ("enum", f"enum §E {{ A = {v} }}", f"(int){ns}.§E.A", v),
             ("member", f"type §T {{ const int K = {v}; }}", f"{ns}.§T.K", v),
             ("struct", f"struct §S {{ byte[{v}] a; }}", f"sizeof({ns}.§S)", v),
             ("global", f"global byte[{v}] §g;", f"countof({ns}.§g)", v)]
    what, decl, use, v = r.choice(forms)
    a, b = f"namespace {ns} {{ {decl} }}", f"static assert({use} == {v});"
    return accept("L03", f"qualified {what}", *r.choice(([a, b], [b, a], [a + "\n" + b])), rule=R3)


def errors(r):
    ns = r.choice(SPACES)
    kinds = ("const int §k = 1;", "enum §k { A }", "struct §k { int a; }", "type §k { }", "interface §k { }", "global int §k;",
             "void §k() { }", "alias §k = int;", "typedef int §k;")
    a, b = r.choice(kinds), r.choice(kinds)
    k = r.choice(("duplicate", "duplicate file", "no namespace", "both", "wrong kind", "no member", "plain variable", "built-in",
                  "different namespaces", "case", "forward"))
    if k == "duplicate":
        return reject("L03", k, "TK1001", f"namespace {ns}\n{{\n{a}\n{b} //!\n}}\n", rule=R3)
    if k == "duplicate file":
        return reject("L02 L03", k, "TK1001", f"namespace {ns} {{ {a} }}", f"namespace {ns} {{ {b} }}", rule=R3)
    if k == "no namespace":
        return reject("L04", k, "TK1005", f"using §Missing.{r.choice(('A', 'B.C'))}; //!\n", rule=R2)
    if k == "both":
        return reject("L03", k, "TK1010", f"namespace §k {{ const int a = 1; }}\n{a}\n", rule=R3)
    if k == "wrong kind":
        d = r.choice(("const int §k = 1;", "global int §k;", "void §k() { }"))
        return reject("L04", k, "TK1006|TK1003", f"{d}\nstruct §S\n{{\n§k f; //!\n}}\n", rule=R2)
    if k == "no member":
        return reject("L04", k, "TK1007|TK1006", f"{r.choice(('enum §k { A }', 'type §k { }'))}\nstatic assert(1 == (int)§k.Nope); //!\n", rule=R2)
    if k == "plain variable":
        return reject("L02", k, "TK0001", f"{r.choice(('bool', 'int', 'float'))} §x; //!\n", rule=R4)
    if k == "built-in":
        n = r.choice(("bool", "byte", "int", "float", "time", "string", "word", "dt", "tod"))
        return reject("L01", k, "TK1008|TK0001", f"{r.choice(('struct', 'type', 'enum'))} {n} {{ }} //!\n",
                      rule="R-LEX-02")
    if k == "different namespaces":
        return accept("L03", k, f"namespace §A {{ {a} }} namespace §D {{ {b} }}", f"namespace §A.B {{ {b} }}", rule=R3)
    if k == "case":
        return accept("L01", k, a + "\n" + b.replace("§k", "§K") + "\n", rule="R-LEX-01")
    return accept("L02", k, "type §T { §S s; §E e; const int K = §k + 1; }\nstatic assert(§T.K == 8);",
                  "struct §S { §E e; }\nenum §E { A }\nconst int §k = 7;", rule=R4)


def make(r, target):
    return [lookup(r) for _ in range(9)] + [qualified(r) for _ in range(2)] + [relative(r) for _ in range(3)] + [errors(r) for _ in range(5)]
