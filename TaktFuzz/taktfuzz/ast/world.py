"""The fixed declarations the generated cases use besides their own fields.

Fragment 4: the struct types (STRUCTS), declared once at the top of the batch program when a case uses them.
Fragments 5-8 add component worlds (`WORLDS`): component and interface types whose methods are AST bodies, which
the interpreter runs like the steps of a case.
"""
from .types import STRUCT_NAMES, ArrT, StructT, parse

# name -> ((member, type, default), ...); defaults are constants of the member type
STRUCTS = {"P": (("a", "int", 0), ("b", "short", 0), ("c", "float", "0.0")),
           "Q": (("n", "int", 0), ("a", "bool", 0), ("b", "bool", 0), ("c", "bool", 0)),
           "W": (("t", "time", 0), ("c", "tod", 0), ("d", "date", 0), ("s", "dt", 0))}
# block 5: the structs read and written as JSON, and the attributes of their members: name -> {member: [(attribute,
# argument or None)]}
STRUCTS.update({
    "JA": (("a", "int", 0), ("v", "float", "0.0"), ("on", "bool", 0), ("s", "string[6]", "")),
    "JB": (("skip", "int", 0), ("n", "byte", 0), ("sub", "JA", None), ("arr", "short[2]", None), ("d", "double", "0.0")),
    "JC": (("e", "EByte", 0), ("f", "FByte", 0), ("t", "string[5 tracked]", ""), ("w", "ushort", 0))})
ATTRIBUTES = {
    "JA": {"v": [("JsonName", "spd"), ("JsonFormat", "F2")]},
    "JB": {"skip": [("JsonIgnore", None)], "sub": [("JsonName", 'in "x"')], "d": [("JsonFormat", "F0")]},
    "JC": {"f": [("JsonName", "p\u0159")], "w": [("JsonName", "W")]}}
STRUCT_NAMES.update(STRUCTS)

WORLDS = {}             # name -> world object (fragments 5-7, ast.worlds)
COMPONENTS = {}         # component name -> ((member, type, default), ...)


def members_of(type_text):
    """Members of a struct or component type for an initializer {member: init}."""
    return STRUCTS[type_text] if type_text in STRUCTS else COMPONENTS[type_text]


def get(name):
    return WORLDS[name]


def struct_fields(t):
    """[(member, parsed type, default)] of a struct type."""
    return [(name, parse(ft), init) for name, ft, init in STRUCTS[t.name]]


def json_members(t):
    """[(member, key, parsed type, format)] of a struct as JSON, without the ignored members; None for another type."""
    if not isinstance(t, StructT):
        return None
    out = []
    for name, ft, _ in struct_fields(t):
        attrs = dict(ATTRIBUTES.get(t.name, {}).get(name, ()))
        if "JsonIgnore" not in attrs:
            out.append((name, attrs.get("JsonName", name), ft, attrs.get("JsonFormat", "")))
    return out


def struct_member(t, name):
    for m, ft, _ in struct_fields(t):
        if m == name:
            return ft
    return None


def structs_in(t, out):
    if isinstance(t, StructT):
        out.add(t.name)
        for _, ft, _ in struct_fields(t):
            structs_in(ft, out)
    elif isinstance(t, ArrT):
        structs_in(t.elem, out)
    return out


def structs_used(case):
    out = set()
    for f in case.fields:
        structs_in(parse(f.type), out)
    return out


def struct_lines(names):
    lines = []
    for name in sorted(names):
        lines += [f"struct {name}", "{"]
        for m, ft, _ in STRUCTS[name]:
            attrs = ["[" + a + ("" if x is None else '("' + x.replace('"', '\\"') + '")') + "] "
                     for a, x in ATTRIBUTES.get(name, {}).get(m, ())]
            lines.append("    " + "".join(attrs) + f"{ft} {m};")
        lines += ["}", ""]
    return lines
