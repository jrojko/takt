"""Primitives of the first typed fuzzer (fuzz_typed.py, retired): an implementation of the integer rules that is
independent of taktfuzz.semantics. Used only by the parity test in test_e1.py."""

MASK = 0xFFFFFFFF
RANGE = {"sbyte": (-128, 127), "byte": (0, 255), "short": (-32768, 32767), "ushort": (0, 65535),
         "int": (-2**31, 2**31 - 1), "uint": (0, 2**32 - 1)}


def s32(v):
    v &= MASK
    return v - (1 << 32) if v & 0x80000000 else v


def cast(v, t):
    """Store, value parameter, return value or explicit conversion: an integer wraps."""
    lo, hi = RANGE[t]
    return (v - lo) % (hi - lo + 1) + lo


def cdiv(a, b):
    q = abs(a) // abs(b)
    return q if (a < 0) == (b < 0) else -q


def cmod(a, b):
    return a - cdiv(a, b) * b


def arith(op, x, y, t):
    if t == "uint":
        x, y = x & MASK, y & MASK
        r = x + y if op == "+" else x - y if op == "-" else x * y if op == "*" else x // y if op == "/" else x % y
        return r & MASK
    r = x + y if op == "+" else x - y if op == "-" else x * y if op == "*" else cdiv(x, y) if op == "/" else cmod(x, y)
    return s32(r)
