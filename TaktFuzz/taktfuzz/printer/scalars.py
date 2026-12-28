"""AST -> Takt text, deterministic. An operator stands in parentheses except where `ast.priority` leaves them out.

Core of the printer and fragment 1; other fragments add their nodes through `EXPR` and `STMT`. A `Printer` knows the
names of the fields of the case and the prefix they get in the program (`c3_` when the case lives directly in the
program, nothing inside its own type); locals and members of components print as they are.
"""
from ..ast import priority
from ..ast import scalars as A
from ..ast.types import ENUMS, parse

EXPR = {}       # node class -> function(printer, node) -> str
OPERATOR = {}   # class of an operator of another fragment -> function(printer, node) -> str without parentheses
STMT = {}       # node class -> function(printer, stmt, indent) -> [lines]


class Printer:
    def __init__(self, fields=(), prefix=""):
        self.fields = set(fields)
        self.prefix = prefix

    def name(self, name):
        return self.prefix + name if name in self.fields else name

    def expr(self, n):
        if isinstance(n, A.Field):
            return self.name(n.name)
        if isinstance(n, A.Lit):
            return f"({n.value})" if n.value < 0 else number(n.value, n.radix)
        if isinstance(n, A.BoolLit):
            return "true" if n.value else "false"
        if type(n) in EXPR:
            return EXPR[type(n)](self, n)
        return f"({self.operator(n)})"

    def operator(self, n):
        """The text of an operator without its own parentheses."""
        if isinstance(n, A.Neg):
            return f"-{self.operand(n, n.operand)}"
        if isinstance(n, A.BitNot):
            return f"~{self.operand(n, n.operand)}"
        if isinstance(n, A.Not):
            return f"!{self.operand(n, n.operand)}"
        if isinstance(n, A.Convert):
            if priority.level(n.operand) == priority.PRIMARY:
                return f"({n.type})({self.expr(n.operand)})"
            text = self.operator(n.operand)
            return f"({n.type}){text}" if priority.bare(n, n.operand, "") else f"({n.type})({text})"
        if isinstance(n, (A.Binary, A.Compare, A.Logic)):
            return f"{self.operand(n, n.left, 'left')} {n.op} {self.operand(n, n.right, 'right')}"
        if type(n) in OPERATOR:
            return OPERATOR[type(n)](self, n)
        raise TypeError(type(n).__name__)

    def operand(self, parent, child, side=""):
        if priority.level(child) < priority.PRIMARY and priority.bare(parent, child, side):
            return self.operator(child)
        return self.expr(child)

    def whole(self, n):
        """An expression that fills its place (a right side, a condition)."""
        if priority.level(n) < priority.PRIMARY and priority.omitted(n):
            return self.operator(n)
        return self.expr(n)

    def stmt(self, s, indent):
        if isinstance(s, A.Assign):
            return [f"{indent}{self.expr(s.target)} = {self.whole(s.value)};"]
        if isinstance(s, A.Compound):
            return [f"{indent}{self.expr(s.target)} {s.op}= {self.whole(s.value)};"]
        if isinstance(s, A.If):
            lines = [f"{indent}if ({self.whole(s.cond)})", f"{indent}{{"]
            lines += self.block(s.then, indent + "    ")
            lines.append(f"{indent}}}")
            if s.els:
                lines += [f"{indent}else", f"{indent}{{"]
                lines += self.block(s.els, indent + "    ")
                lines.append(f"{indent}}}")
            return lines
        if type(s) in STMT:
            return STMT[type(s)](self, s, indent)
        raise TypeError(type(s).__name__)

    def block(self, stmts, indent):
        lines = []
        for x in stmts:
            lines += self.stmt(x, indent)
        return lines


def expr(n):
    return Printer().expr(n)


def stmt(s, indent):
    return Printer().stmt(s, indent)


def number(v, radix):
    """42, 0x2A, 0X2a, 0b10_1010, 0o52"""
    if not radix:
        return str(v)
    base = radix[0]
    digits = {"x": f"{v:X}", "X": f"{v:x}", "b": f"{v:b}", "o": f"{v:o}"}[base]
    if radix.endswith("_"):
        head = len(digits) % 4 or 4
        digits = "_".join([digits[:head]] + [digits[k:k + 4] for k in range(head, len(digits), 4)])
    return f"0{base}{digits}"


def source(v, prefix=""):
    """The characters of the bytes of a text: Windows-1250, or UTF-8 for the prefix utf8."""
    return v.encode("latin-1").decode("utf-8" if prefix else "cp1250")


def escaped(text):
    for c, e in (("\\", "\\\\"), ('"', '\\"'), ("\n", "\\n"), ("\r", "\\r"), ("\t", "\\t")):
        text = text.replace(c, e)
    return text


def string_literal(v, prefix=""):
    return f'{prefix}"{escaped(source(v, prefix))}"'


def field_init(f):
    """Initializer text of a field."""
    return init_text(f.type, f.init)


def init_text(type_text, init):
    """A scalar constant, a struct {member: init} as `{ a = 1, c = 0.5 }`, an array list as `[x, y]`."""
    if isinstance(init, dict):
        from ..ast import world
        members = dict((m, ft) for m, ft, _ in world.members_of(type_text))
        return "{ " + ", ".join(f"{m} = {init_text(members[m], x)}" for m, x in init.items()) + " }"
    if isinstance(init, (list, tuple)):
        elem = type_text[:type_text.rindex("[")]
        dims = type_text[len(elem) + 1:-1].split(",")
        if len(dims) > 1:                                       # rows of the first dimension
            rest = f"{elem}[{','.join(dims[1:])}]"
            row = parse(rest)
            return "[" + ", ".join(init_text(rest, init[k:k + row.n]) for k in range(0, len(init), row.n)) + "]"
        return "[" + ", ".join(init_text(elem, x) for x in init) + "]"
    if type_text == "bool":
        return "true" if init else "false"
    if type_text.startswith("string["):
        return string_literal(init or "")
    if type_text in ENUMS:
        t = ENUMS[type_text]
        name = next((m for m, v in t.members if v == init), None)
        return f"({t})({init})" if name is None else f"{t}.{name}"
    if type_text in ("word", "dword"):
        return number(init, "x")
    if type_text in ("time", "tod", "date", "dt"):
        from .times import constant
        return constant(type_text, init)
    return str(init)


def field_decl(f, name=None):
    name = name or f.name
    if f.mode == "ref":
        return f"ref {f.type} {name} = {f.init};"
    return f"{f.type} {name} = {field_init(f)};"


TICKS = ("Up", "Begin", "Body", "End")      # the methods of Case.ticks


def blocks_of(case):
    """[(method name, block)] of the steps and the ticks."""
    return [(f"S{k}", s) for k, s in enumerate(case.steps)] + list(zip(TICKS, case.ticks))


def case_type(case, name):
    """`type <name> { fields; void S0() { ... } ... }`, with the blocks of a cyclic case in the methods TICKS"""
    p = Printer()
    lines = [f"type {name}", "{"]
    lines += ["    " + field_decl(f) for f in case.fields]
    for name, step in blocks_of(case):
        lines += [f"    void {name}()", "    {"]
        lines += p.block(step, "        ")
        lines.append("    }")
    lines.append("}")
    return lines
