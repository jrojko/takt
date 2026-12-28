"""Interpreter of word and dword, single bits and bit ranges, enums and flags. The operators are in `scalars`."""
from ..ast import bits as A
from ..ast import structs as AT
from ..ast.types import is_int, is_register
from ..semantics import bits as SB
from ..semantics import scalars as S
from .scalars import EVAL, EXEC, STORE, TD, Discard


def exact(it, n, v):
    """A narrow intermediate outside its own type in a context where the specification does not say which bits count."""
    t = it.type_of(n)
    if v is not TD and is_int(t) and not t.fits(v):
        raise Discard("an intermediate outside its type where its bits are not specified")
    return v


def position(it, n, width):
    """The value of a bit index and its taint."""
    k, tk = it.eval(n)
    if k is TD:
        raise Discard("target-defined value decides an index")
    k = S.conv(k, it.type_of(n))
    if not 0 <= k < width:
        raise Discard("index outside the register stops the PLC")
    return k, tk


def register(it, n):
    v, taint = it.eval(n)
    return exact(it, n, v), taint


def index(it, n):
    """An element of an array, or bit i of a register (S-BIT-SEL-01)."""
    t = it.type_of(n.base)
    if not is_register(t):
        return it.read_place(n)
    v, tv = register(it, n.base)
    k, tk = position(it, n.index, t.bits)
    it.step(n, "S-BIT-SEL-01")
    it.feat(n, f"Bit:read:{t}")
    return (TD if v is TD else SB.get_bits(v, k, k)), tv | tk | {n.nid}


def bit_range(it, n):
    v, taint = register(it, n.base)
    it.step(n, "S-BIT-SEL-03")
    it.feat(n, f"BitRange:read:{it.type_of(n.base)}")
    if n.lo == n.hi:
        it.feat(n, "BitRange:read:one")
    if n.hi - n.lo == 31:
        it.feat(n, "BitRange:read:all")
    return (TD if v is TD else SB.get_bits(v, n.lo, n.hi)), taint | {n.nid}


def write_bits(it, s, loc, lo, hi, x, taint):
    """Read, change and write the register as it is after the right side."""
    old, t_old = loc.get()
    if old is TD or x is TD:
        raise Discard("target-defined bits")
    t = it.type_of(s.target.base)
    loc.set((S.wrap(SB.set_bits(old, lo, hi, x), t), t_old | taint | it.pc[-1] | {s.nid, s.target.nid}))


def index_store(it, s):
    t = it.type_of(s.target.base)
    if not is_register(t):
        return it.store_value(s)
    it.step(s, "S-BIT-SEL-02")
    loc, at = it.locate(s.target.base)
    k, tk = position(it, s.target.index, t.bits)
    v, taint = it.eval(s.value)
    it.feat(s, f"Bit:write:{t}")
    write_bits(it, s, loc, k, k, v, taint | at | tk)


def range_store(it, s):
    n = s.target
    it.step(s, "S-BIT-SEL-04")
    loc, at = it.locate(n.base)
    v, taint = it.eval(s.value)
    if exact(it, s.value, v) is not TD and not 0 <= v < 1 << (n.hi - n.lo + 1):
        raise Discard("a value wider than the range stops the PLC")
    it.feat(s, f"BitRange:write:{it.type_of(n.base)}")
    if n.hi - n.lo == 31:
        it.feat(s, "BitRange:write:all")
    write_bits(it, s, loc, n.lo, n.hi, v, taint | at)


def enum_lit(it, n):
    it.feat(n, f"EnumLit:{n.type}")
    return it.ann[n.nid].const, frozenset({n.nid})


def has_flag(it, n):
    v, tv = it.eval(n.value)
    m, tm = it.eval(n.mask)
    it.step(n, "S-FLAGS-01")
    it.feat(n, f"HasFlag:{n.which}")
    if m == 0:
        it.feat(n, f"HasFlag:{n.which}:zero-mask")
    return (TD if TD in (v, m) else int(SB.has(n.which, v, m))), tv | tm | {n.nid}


def flags_call(it, s):
    it.step(s, "S-FLAGS-02")
    loc, at = it.locate(s.target)
    old, t_old = loc.get()
    m, tm = it.eval(s.mask)
    t = it.type_of(s.target)
    it.feat(s, f"Flags:{s.which}:{t.base}")
    it.store(s, loc, t, TD if TD in (old, m) else SB.change(s.which, old, m, t), t_old | tm | at)


EVAL.update({AT.Index: index, A.BitRange: bit_range, A.EnumLit: enum_lit, A.HasFlag: has_flag})
STORE.update({AT.Index: index_store, A.BitRange: range_store})
EXEC[A.FlagsCall] = flags_call
