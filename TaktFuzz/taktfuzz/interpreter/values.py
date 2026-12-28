"""Composite values of the interpreter: structs, arrays, instances and references, and the observed columns.

A struct value, an instance and an array own a holder of slots (`Obj.slots` dict, `Arr.items` list). A scalar slot
is (value, taint). A reference port or element holds `Ref(loc)` for a scalar or struct target, or the instance
itself (identity) for a reference to an instance or interface.
"""
from ..ast import world as W
from ..ast.types import (BOOL, ArrT, BitT, BoolT, CompT, DateT, EnumT, IfaceT, IntT, RealT, StrT, StructT, TimeT,
                         is_scalar, is_str, is_tracked, parse)

EMPTY = frozenset()
PART = 32                   # bytes of a string in one column of the results (batch.S_CAP)



class Obj:
    """A struct value or a component instance."""
    __slots__ = ("type", "slots", "path")

    def __init__(self, t, slots, path=""):
        self.type, self.slots, self.path = t, slots, path

    def member(self, name):
        from .scalars import Loc
        slot = self.slots[name]
        if isinstance(slot, Ref):
            return slot.loc
        return Loc(self.slots, name)

    def __repr__(self):
        return f"Obj({self.type}, {self.path})"


class Arr:
    __slots__ = ("type", "items", "path")

    def __init__(self, t, items, path=""):
        self.type, self.items, self.path = t, items, path

    def __repr__(self):
        return f"Arr({self.type}, {len(self.items)})"


class Group:
    """An array of implementers bound in place of one instance (10): `arr` is the existing array."""
    __slots__ = ("type", "arr")

    def __init__(self, t, arr):
        self.type, self.arr = t, arr


class Ref:
    """A bound reference to a scalar or struct place."""
    __slots__ = ("loc",)

    def __init__(self, loc):
        self.loc = loc


def default(t, world=None, path=""):
    """The default value of a type: zeros, empty strings, struct defaults."""
    from .scalars import initial
    if isinstance(t, (IntT, BoolT, BitT, EnumT, TimeT, DateT)):
        return (0, EMPTY)
    if isinstance(t, RealT):
        return (0.0, EMPTY)
    if isinstance(t, StrT):
        return ("", EMPTY)
    if isinstance(t, StructT):
        return Obj(t, {name: (initial(ft, init) if is_scalar(ft) else default(ft, world, f"{path}.{name}"))
                       for name, ft, init in W.struct_fields(t)}, path)
    if isinstance(t, ArrT):
        return Arr(t, [default(t.elem, world, f"{path}[{k}]") for k in range(t.n)], path)
    raise TypeError(t)


def make(interp, t, init, path=""):
    """Value of a field of a composite type from its declaration: a struct from {member: init} (only the named
    members), an array from the list of its element initializers; components come from the world."""
    from .scalars import initial
    if isinstance(t, StructT):
        value = default(t, interp.world, path)
        for name, x in (init or {}).items():
            ft = W.struct_member(t, name)
            value.slots[name] = initial(ft, x) if is_scalar(ft) else make(interp, ft, x, f"{path}.{name}")
        return value
    if isinstance(t, ArrT) and not isinstance(t.elem, (CompT, IfaceT)):
        if init is None:
            return default(t, interp.world, path)
        return Arr(t, [initial(t.elem, x) if is_scalar(t.elem) else make(interp, t.elem, x, f"{path}[{k}]")
                       for k, x in enumerate(init)], path)
    if isinstance(t, ArrT) and isinstance(t.elem, IfaceT):
        return interp.world.make_refs(t, init)
    if isinstance(t, ArrT):                                         # an array of instances
        return Arr(t, [interp.world.make(interp, t.elem, x) for x in init], path)
    return interp.world.make(interp, t, init)


def copy(value):
    """A struct is a value: assignment and value parameters copy it (S-STRUCT-01)."""
    if isinstance(value, Obj):
        return Obj(value.type, {k: copy(v) for k, v in value.slots.items()}, value.path)
    if isinstance(value, Arr):
        return Arr(value.type, [copy(v) for v in value.items], value.path)
    return value


def assign(loc, value):
    """Store a copy of a struct into the place: the slots of the existing value are overwritten in place, so an
    address of one of its members taken before (a target of a multiple assignment, a reference) stays valid."""
    from .scalars import Loc
    old = loc.get()
    new = copy(value)
    if isinstance(old, Obj) and isinstance(new, Obj):
        for k, v in new.slots.items():
            if isinstance(old.slots[k], (Obj, Arr)):
                assign(Loc(old.slots, k), v)
            else:
                old.slots[k] = v
    elif isinstance(old, Arr) and isinstance(new, Arr):
        for k, v in enumerate(new.items):
            if isinstance(old.items[k], (Obj, Arr)):
                assign(Loc(old.items, k), v)
            else:
                old.items[k] = v
    else:
        loc.set(new)


def retaint(value, taint):
    """Add taint to every scalar slot of a struct value."""
    if isinstance(value, Obj):
        for k, v in value.slots.items():
            if isinstance(v, tuple):
                value.slots[k] = (v[0], v[1] | taint)
            else:
                retaint(v, taint)
    elif isinstance(value, Arr):
        for k, v in enumerate(value.items):
            if isinstance(v, tuple):
                value.items[k] = (v[0], v[1] | taint)
            else:
                retaint(v, taint)


def retaint_place(loc, taint):
    """Add taint to whatever the place holds."""
    slot = loc.get()
    if isinstance(slot, tuple):
        loc.set((slot[0], slot[1] | taint))
    else:
        retaint(slot, taint)


def snapshot_state(state):
    """A deep copy of all values of the case (aliases and references keep their identity within the copy)."""
    import copy as _copy
    return _copy.deepcopy(state)


def columns(case):
    """[(path, scalar type)] of everything the batch program observes after a step."""
    world = case.world_obj()
    out = []
    for f in case.fields:
        if f.mode:
            continue
        out += _columns((f.name,), parse(f.type), world)
    return out


def _columns(path, t, world):
    if is_str(t) and t.cap > PART:                              # by parts that fit the array of the results
        parts = [(path + (f"Substring({k}, {PART})",), StrT(PART)) for k in range(0, t.cap, PART)]
        return parts + ([(path + ("Truncated",), BOOL)] if t.tracked else [])
    if is_tracked(t):
        return [(path, t), (path + ("Truncated",), BOOL)]       # the flag of a tracked string, as bool (X30)
    if is_scalar(t):
        return [(path, t)]
    if isinstance(t, StructT):
        cols = []
        for name, ft, _ in W.struct_fields(t):
            cols += _columns(path + (name,), ft, world)
        return cols
    if isinstance(t, ArrT):
        cols = []
        for k in t.coordinates() if t.bounds else range(t.n):       # (i, j) with explicit bounds, else the index
            cols += _columns(path + (k,), t.elem, world)
        return cols
    if isinstance(t, CompT):
        cols = []
        for name, ft in world.observed(t):
            cols += _columns(path + (name,), ft, world)
        return cols
    if isinstance(t, IfaceT):
        return []
    raise TypeError(t)


def read(interp, path):
    """The slot at a path from the fields of the case."""
    return read_state(interp.state, path)


def read_state(state, path):
    v = state[path[0]]
    for p in path[1:]:
        if isinstance(p, str) and p.startswith("Substring("):
            from .scalars import TD
            k = int(p[10:p.index(",")])
            return (TD if v[0] is TD else str(v[0][k:k + PART]), v[1])
        if p == "Truncated" and isinstance(v, tuple):              # the slot (text, taint) of a tracked string
            from ..semantics.strings import lost
            from .scalars import TD
            return (TD if v[0] is TD else int(lost(v[0])), v[1])
        if isinstance(v, Obj):
            v = v.slots[p]
            if isinstance(v, Ref):
                v = v.loc.get()
        else:
            v = v.items[v.type.offset(p) if isinstance(p, tuple) else p]
    return v
