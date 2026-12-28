"""Evaluation rules of fragment 1, written from the specification. Only the interpreter (and constant folding in
`rules/`) uses them.

Value model (S-INT-01): an integer value of static type T is held as its 32-bit intermediate, signed for every type
except uint, unsigned for uint. A narrow type (sbyte, byte, short, ushort) may hold an intermediate outside its range
until it is stored, converted or passed by value.
"""
REF = "docs-web/src/content/docs/reference"
DD = "TaktCompiler/docs/design-decisions.md"

RULES = {
    "S-INT-01": (f"{REF}/skalarni-typy.md", "a narrow type keeps a signed 32-bit intermediate; uint is unsigned 32-bit (D-030)"),
    "S-INT-02": (f"{REF}/skalarni-typy.md", "a store narrows the value to the width of the target"),
    "S-INT-03": (f"{REF}/konverze.md", "an explicit integer conversion keeps the low bits of the target"),
    "S-INT-04": (f"{REF}/skalarni-typy.md", "runtime overflow of + - * is not checked: the 32-bit result wraps"),
    "S-DIV-01": (f"{REF}/skalarni-typy.md", "division and remainder truncate toward zero for signed types, unsigned for uint"),
    "S-DIV-0": (f"{DD}#D-097", "runtime integer division or remainder by zero gives a value defined by the target"),
    "S-DIV-OVF": (f"{DD}#D-097", "MinValue / -1 and MinValue % -1: overflow, value treated as defined by the target"),
    "S-BIT-01": (f"{REF}/vyrazy-operatori.md", "~ inverts the bits and keeps the type and width"),
    "S-BIT-02": (f"{REF}/vyrazy-operatori.md", "an operand of & | ^ ~ << >> of a narrow type is first taken in the width of its own "
                               "type (D-098); the result of << keeps the width of the left type"),
    "S-SHIFT-01": (f"{REF}/vyrazy-operatori.md", "shift count modulo 32, >> fills zeros, the result has the type of the left side"),
    "S-CMP-01": (f"{REF}/vyrazy-operatori.md", "comparison on the values converted to the common type"),
    "S-LOG-01": (f"{REF}/vyrazy-operatori.md", "&& and || evaluate the right side only when needed (D-035); & and | of two bools "
                               "evaluate both sides, left to right"),
    "S-CONST-01": (f"{REF}/konstanty-a-staticke-podminky.md", "a constant expression is evaluated exactly in its type; overflow is TK2004"),
    "S-ORD-01": (f"{REF}/vyrazy-operatori.md", "operands left to right, each exactly once"),
    "S-ASG-01": (f"{REF}/vyrazy-operatori.md", "the target is determined before the right side is evaluated"),
    "S-ASG-02": (f"{REF}/prikazy-prirazeni.md", "a compound assignment reads the old value once, before the right side"),
}

MASK = 0xFFFFFFFF


class _TargetDefined:
    """Result of an operation whose value the target defines (D-097); never compared."""
    def __repr__(self):
        return "TARGET_DEFINED"

    def __deepcopy__(self, memo):                   # a singleton, also in copies of the state
        return self

    def __copy__(self):
        return self


TARGET_DEFINED = _TargetDefined()
PLATFORM_DIV_OVF = "platform:TECO-DIV-MIN-DINT"     # feature of a run that executed S-DIV-OVF (known.py)


def s32(v):
    v &= MASK
    return v - (1 << 32) if v & 0x80000000 else v


def conv(v, t):
    """S-INT-01: implicit widening inside an expression keeps the 32 bits."""
    return v & MASK if getattr(t, "base", t).name in ("uint", "dword") else s32(v)


def wrap(v, t):
    """S-INT-02, S-INT-03: low bits of the target type, arithmetic version."""
    t = getattr(t, "base", t)                       # an enum: its underlying type
    span = 1 << t.bits
    return (v - t.lo) % span + t.lo


def wrap_bits(v, t):
    """The same as `wrap`, written with masks and sign extension (checked against `wrap` in tests)."""
    v &= (1 << t.bits) - 1
    if t.signed and v >> (t.bits - 1):
        v |= -1 << t.bits
    return v


def neg(v, t):
    return conv(-conv(v, t), t)


def bitnot(v, t):
    """S-BIT-01"""
    return wrap(~v, t)


def _tdiv(a, b):
    q = abs(a) // abs(b)
    return q if (a < 0) == (b < 0) else -q


def binary(op, x, y, t):
    """Arithmetic, bitwise and shift operators on values of common type t (for shifts t is the left type)."""
    if op in ("<<", ">>"):
        n = y & 31
        x = conv(x, t)
        return wrap(x << n, t) if op == "<<" else (x & MASK) >> n      # t is unsigned
    x, y = conv(x, t), conv(y, t)
    if op == "+":
        return conv(x + y, t)
    if op == "-":
        return conv(x - y, t)
    if op == "*":
        return conv(x * y, t)
    if op in ("/", "%"):
        if y == 0:
            return TARGET_DEFINED                                   # S-DIV-0
        if div_overflow(op, x, y, t):
            return TARGET_DEFINED                                   # S-DIV-OVF
        q = _tdiv(x, y)
        return conv(q if op == "/" else x - q * y, t)
    if op == "&":
        return conv(x & y, t)
    if op == "|":
        return conv(x | y, t)
    if op == "^":
        return conv(x ^ y, t)
    raise ValueError(op)


def div_overflow(op, x, y, t):
    """S-DIV-OVF: int.MinValue / -1 or % -1 at run time (the F2 simulator stops on it, see known.py)."""
    return op in ("/", "%") and t.name != "uint" and conv(x, t) == -2**31 and conv(y, t) == -1


def fold(op, x, y, t):
    """Constant folding (7.10): the exact value of the operation, without wrapping; the caller checks the range."""
    if op in ("/", "%"):
        if y == 0:
            return TARGET_DEFINED
        q = _tdiv(x, y)
        return q if op == "/" else x - q * y
    if op == "<<":
        return x << (y & 31)
    if op == ">>":
        return (x & MASK) >> (y & 31)
    return {"+": x + y, "-": x - y, "*": x * y, "&": x & y, "|": x | y, "^": x ^ y}[op]


def compare(op, x, y, t):
    """S-CMP-01; t is the common type (or bool). Reals compare by IEEE 754 (S-REAL-03), strings by bytes."""
    if t.name in ("bool", "float", "double", "date", "dt") or t.name.startswith("string"):
        pass
    else:
        x, y = conv(x, t), conv(y, t)
    return {"==": x == y, "!=": x != y, "<": x < y, "<=": x <= y, ">": x > y, ">=": x >= y}[op]


def in_width(v, t):
    """S-BIT-02: the operand of a bitwise operator or shift in the width of its own type."""
    return wrap(v, t) if t.bits < 32 else v


def rule_of_binary(op, result):
    if result is TARGET_DEFINED:
        return "S-DIV-0"
    if op in ("/", "%"):
        return "S-DIV-01"
    if op in ("<<", ">>"):
        return "S-SHIFT-01"
    return "S-INT-04"
