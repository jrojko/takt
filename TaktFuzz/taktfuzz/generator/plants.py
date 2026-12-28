"""Generator of fragment 14 (block 4): cases with a generated world - interfaces, component types with members, ports,
properties, events and methods, functions, globals, methods and properties of the program, references of the program,
nested instances and event handlers.

The declarations come first, with empty bodies; the bodies follow one after another, and each may use only what is
finished. A handler is finished before the methods of the types whose events it handles. So nothing calls itself
(TK4009), and the depth of the calls is known (TK4010).

The expressions of the bodies are total: whatever the members and arguments hold, no value is defined by the target.
"""
import random
import re
from dataclasses import replace

from ..ast import bits as B
from ..ast import calls as C
from ..ast import cells as K
from ..ast import decls as D
from ..ast import refs as R
from ..ast import scalars as A
from ..ast import strings as T
from ..ast import structs as S
from ..ast import worlds
from ..ast.types import (BOOL, DOUBLE, FLOAT, INT, INT_TYPES, SHORT, UINT, ArrT, CompT, IfaceT, StructT, is_enum, is_flags,
                         is_int, is_num, is_real, is_scalar, is_str, parse)
from ..ast.reals import RealLit
from ..ast.world import struct_fields
from ..ast.worlds import bound, by_place, fixed, unref
from ..rules.calls import check_world
from ..rules.scalars import Reject, check_expr, check_stmt, implicit
from .extra import FLAGS
from .reactive import ReactiveGen

VOID = "void"
P = parse("P")
STR = parse("string[8]")
MAX_DEPTH = 8                   # calls below a method a body may use; F2 allows 17 in all (TK4010)
DIGITS = "abcdefghjkmnpqrstuvwxyz0123456789"
FUNCTION, PROGRAM = "", "program"          # owners of methods besides the names of the types


class Uses:
    """Productions that use the declarations of a world: calls with every kind of argument, properties, aggregates, bulk calls,
    foreach and local references. The class using them gives

    value(t, depth)     an expression that a parameter or a place of the type t takes
    exact(t)            a writable place of exactly the type t, or None
    view()              (instances [(text, type)], arrays [(name, element type, n or None, reference)], methods without a
                        receiver [(owner, method)], own properties [Prop])
    ready(t, name)      whether a method or a property of the type may be used here
    """

    def place(self, text):
        root, rest = re.match(r"(\w+)(.*)", text).groups()
        n = self.f(root)
        for m, k in re.findall(r"\.(\w+)|\[(\d+)\]", rest):
            n = S.Member(self.id(), n, m) if m else S.Index(self.id(), n, self.lit(int(k)))
        return n

    def position(self, n):
        r = self.r
        if r.random() < 0.5:
            return self.lit(r.randrange(n))
        i = A.Binary(self.id(), "&", self.value(INT, 1), self.lit(31))
        return A.Binary(self.id(), "%", i, self.lit(n))

    def receivers(self):
        """[(builder, static type)]: the instances and the elements of the arrays."""
        insts, arrays, _, _ = self.view()
        return [(lambda x=x: self.place(x), t) for x, t in insts] + \
            [(lambda x=x, n=n: S.Index(self.id(), self.f(x), self.position(n)), t) for x, t, n, _ in arrays if n]

    def methods_of(self, t):
        w = self.world
        ms = w.interfaces[t.name] if isinstance(t, IfaceT) else w.components[t.name].methods.values()
        return [m for m in ms if self.ready(t, m.name)]

    def props_of(self, t):
        return [p for p in self.world.components[t.name].props.values() if self.ready(t, p.name)] \
            if isinstance(t, CompT) else []

    # --- arguments

    def args(self, m, depth, declare=None):
        """Arguments of a call, or None when a place is missing. ref and out by position, the others by position or by
        name, some of the defaulted ones left out. `declare`: a list that takes the locals declared by out T x."""
        r = self.r
        out = []
        last = max([k + 1 for k, p in enumerate(m.params) if by_place(p[1])], default=0)
        cut = r.randint(last, len(m.params)) if r.random() < 0.55 else len(m.params)
        for name, pt, d in m.params[:cut]:
            if by_place(pt):
                x = self.place_arg(pt, declare)
                if x is None:
                    return None
                out.append(x)
            else:
                out.append(self.value(parse(pt), depth))
        named = []
        free = [n for n, pt, d in m.params if d is not None and not by_place(pt)]
        only = free[-1] if len(free) > 1 and r.random() < 0.3 else None                # f(z: 1), the ones before it left out
        if only is not None:
            cut = min(cut, max(last, len(m.params) - len(free)))
            out = out[:cut]
        for name, pt, d in m.params[cut:]:
            if d is None or (r.random() < 0.5 if only is None else name == only):
                named.append(D.NamedArg(self.id(), name, self.value(parse(pt), depth)))
        if not named and last < cut and m.params and all(d is not None for _, _, d in m.params[cut - 1:]) and r.random() < 0.4:
            out.pop()                                               # the last defaulted ones left out
        r.shuffle(named)
        return tuple(out + named)

    def place_arg(self, pt, declare):
        t = parse(unref(pt))
        k = self.r.random()
        if pt.startswith("out "):
            if k < 0.25:
                return K.OutArg(self.id(), None, "", D.DISCARD)
            if k < 0.6 and declare is not None:
                name = self.new_local()
                declare.append((name, t))
                return K.OutArg(self.id(), None, t.name, name)
        x = self.exact(t)
        if x is None:
            return K.OutArg(self.id(), None, "", D.DISCARD) if pt.startswith("out ") else None
        return K.OutArg(self.id(), x) if pt.startswith("out ") else R.RefArg(self.id(), x)

    # --- expressions

    def used(self, want, depth):
        """An expression of a type `want` accepts: a call, a property, or an aggregate; None when there is none."""
        r = self.r
        _, arrays, own, props = self.view()
        k = r.random()
        if k < 0.25 and arrays:
            return self.gathered(want, depth)
        options = [(None, m, None) for _, m in own if m.ret != VOID and want(parse(m.ret))]
        options += [(None, None, p) for p in props if want(parse(p.type))]
        for build, t in self.receivers():
            options += [(build, m, None) for m in self.methods_of(t) if m.ret != VOID and want(parse(m.ret))]
            options += [(build, None, p) for p in self.props_of(t) if want(parse(p.type))]
        if not options:
            return None
        build, m, p = r.choice(options)
        if p is not None:
            return self.f(p.name) if build is None else S.Member(self.id(), build(), p.name)
        args = self.args(m, depth)
        return None if args is None else C.Call(self.id(), build and build(), m.name, args)

    def gathered(self, want, depth):
        """An aggregate over an array of instances or references."""
        r = self.r
        name, t, n, _ = r.choice(self.view()[1])
        parts = [(m.name, parse(m.ret), m) for m in self.methods_of(t)
                 if m.ret != VOID and not any(by_place(x) for _, x, _ in m.params)]
        if isinstance(t, CompT):
            parts += [(x, parse(unref(ft)), None) for x, ft, _ in self.world.components[t.name].members if not bound(ft)]
            parts += [(p.name, parse(p.type), None) for p in self.props_of(t)] * 2
        parts = [x for x in parts if is_num(x[1]) or x[1] == BOOL]
        r.shuffle(parts)
        for member, pt, m in parts:
            args = None if m is None else self.args(m, depth)
            proj = R.Elem(self.id(), name, member, args)
            if pt == BOOL:
                op = r.choice(["any", "all", "none"] if want(BOOL) else ["count"])
            else:
                op = r.choice(["sum", "min", "max"])
                if want(BOOL) and not want(INT):
                    op, proj = r.choice(["any", "all"]), A.Compare(self.id(), r.choice(["<", ">", "!="]), proj, self.lit(r.randint(0, 9)))
            empty = self.lit(r.randint(0, 9)) if op in ("min", "max") and (n is None or r.random() < 0.2) else None
            x = R.Aggregate(self.id(), op, proj, empty)
            a = self.type_of(x)
            if a is not None and want(a.type):
                return x
        return None

    # --- statements

    def action(self, depth):
        """A statement (or None) that uses the world."""
        r = self.r
        _, arrays, own, props = self.view()
        k = r.random()
        if k < 0.13 and arrays:
            return self.bulk(depth)
        if k < 0.2 and arrays:
            return self.walk(depth)
        if k < 0.42:
            s = self.prop_stmt(depth)
            if s is not None:
                return s
        if k < 0.5:
            s = self.group_stmt(depth)
            if s is not None:
                return s
        options = [(None, m) for _, m in own]
        for build, t in self.receivers():
            options += [(build, m) for m in self.methods_of(t)]
        if not options:
            return None
        options += [x for x in options if x[1].ret == VOID or any(by_place(t) for _, t, _ in x[1].params)]
        build, m = r.choice(options)
        return self.call_stmt(build, m, depth)

    def call_stmt(self, build, m, depth):
        declared = []
        args = self.args(m, depth, declared)
        if args is None:
            return None
        s = C.CallStmt(self.id(), C.Call(self.id(), build and build(), m.name, args))
        if not declared:
            return s
        follow = [self.keep(name, t) for name, t in declared]
        return K.Block(self.id(), (s,) + tuple(x for x in follow if x is not None))

    def keep(self, name, t):
        """Store a local where it is observed."""
        x = self.exact(t)
        return None if x is None else A.Assign(self.id(), x, self.f(name))

    def bulk(self, depth):
        r = self.r
        name, t, _, _ = r.choice(self.view()[1])
        ms = [m for m in self.methods_of(t) if m.ret == VOID and not any(by_place(x) for _, x, _ in m.params)]
        if not ms:
            return None
        m = r.choice(ms)
        return R.BulkCall(self.id(), self.f(name), m.name, self.args(m, depth))

    def through(self, name, t, depth):
        """A use of the local reference `name` to an instance of the static type t."""
        r = self.r
        ms = self.methods_of(t)
        props = [p for p in self.props_of(t) if p.set is not None]
        if props and r.random() < 0.3:
            p = r.choice(props)
            return A.Assign(self.id(), S.Member(self.id(), self.f(name), p.name), self.value(parse(p.type), depth))
        if not ms:
            return None
        m = r.choice(ms)
        x = None if m.ret == VOID else self.exact(parse(m.ret))
        if x is None:
            return self.call_stmt(lambda: self.f(name), m, depth)
        args = self.args(m, depth)
        return None if args is None else A.Assign(self.id(), x, C.Call(self.id(), self.f(name), m.name, args))

    def walk(self, depth):
        name, t, _, ref = self.r.choice(self.view()[1])
        x = self.new_local()
        s = self.through(x, t, depth)
        return None if s is None else R.Foreach(self.id(), x, t.name, ref, self.f(name), (s,))

    def group_stmt(self, depth):
        """{ ref I x = &place; use; use }, also of a whole array."""
        r = self.r
        insts, arrays, _, _ = self.view()
        options = []
        for i in self.world.interfaces:
            t = IfaceT(i)
            options += [(t, x) for x, it in insts if self.fits(it, t)]
            if self.groupable(i):
                options += [(t, x) for x, et, n, _ in arrays if self.fits(et, t) and (n or not self.extremes(i))] * 2
        if not options:                                             # not a reference to a component type (L29)
            return None
        t, x = r.choice(options)
        name = self.new_local()
        body = [self.through(name, t, depth) for _ in range(r.randint(1, 2))]
        body = tuple(s for s in body if s is not None)
        return R.RefLocal(self.id(), name, t.name, R.AddrOf(self.id(), self.place(x)), body) if body else None

    def fits(self, t, iface):
        return t == iface or isinstance(t, CompT) and iface.name in self.world.components[t.name].implements

    def groupable(self, iface):
        return all((m.ret == VOID or m.agg) and not any(by_place(t) for _, t, _ in m.params) for m in self.world.interfaces[iface])

    def extremes(self, iface):
        return any(m.agg in ("min", "max") for m in self.world.interfaces[iface])

    def prop_stmt(self, depth):
        r = self.r
        options = [(None, p) for p in self.view()[3] if p.set is not None]
        for build, t in self.receivers():
            options += [(build, p) for p in self.props_of(t) if p.set is not None]
        if not options:
            return None
        build, p = r.choice(options)
        place = self.f(p.name) if build is None else S.Member(self.id(), build(), p.name)
        t = parse(p.type)
        if is_num(t) and r.random() < 0.5:
            if is_int(t) and r.random() < 0.4:
                return S.IncDec(self.id(), r.choice(["++", "--"]), r.random() < 0.5, place)
            return A.Compound(self.id(), place, r.choice("+-"), self.value(t, depth))
        return A.Assign(self.id(), place, self.value(t, depth))


class BodyGen(Uses):
    """The bodies of one world, in the order of their dependencies."""

    def __init__(self, gen, case):
        self.r, self.case, self.gen = gen.r, case, gen
        self.nid = 0
        self.ann = {}
        self.locals = 0
        self.depths = {}                # {(owner, name): calls below it}
        self.this, self.owner, self.ret, self.deepest = None, PROGRAM, VOID, 0
        self.scopes = [{}]

    @property
    def world(self):
        return self.case.world_obj()

    def id(self):
        self.nid -= 1
        return self.nid

    def new_local(self):
        self.locals += 1
        return f"q{self.locals}"

    def f(self, name):
        return A.Field(self.id(), name)

    def lit(self, v):
        return A.Neg(self.id(), A.Lit(self.id(), -v)) if v < 0 else A.Lit(self.id(), v)

    def context(self):
        return {"this": self.this, "ret": self.ret, "free": self.owner == FUNCTION}

    def type_of(self, n):
        try:
            return check_expr(self.case, n, self.ann, self.scopes, self.context())
        except Reject:
            return None

    # --- what is visible

    def ready(self, t, name):
        owners = [t.name] if isinstance(t, CompT) else [c.name for c in self.world.components.values() if t.name in c.implements]
        ds = [self.depths.get((o, name)) for o in owners]
        if None in ds or not ds:
            return False
        d = max(ds) + (3 if isinstance(t, IfaceT) else 0)           # an adapter of a group of groups
        if d > MAX_DEPTH:
            return False
        self.deepest = max(self.deepest, d + 1)
        return True

    def view(self):
        w = self.world
        insts, arrays = [], []
        if self.owner != FUNCTION:
            if self.this is None:
                members = [(f.name, ("ref " if f.mode else "") + f.type) for f in self.case.fields]
            else:
                members = [(m, ft) for m, ft, _ in w.components[self.this.name].members]
            for name, ft in members:
                t = parse(unref(ft))
                if isinstance(t, (CompT, IfaceT)):
                    insts.append((name, t))
                elif isinstance(t, ArrT) and isinstance(t.elem, (CompT, IfaceT)):
                    arrays.append((name, t.elem, t.n, ft.startswith("ref ")))
        own = [(FUNCTION, m) for m in w.functions.values() if self.known(FUNCTION, m.name)]
        props = []
        if self.owner != FUNCTION:
            ms = w.methods if self.this is None else w.components[self.this.name].methods
            ps = w.props if self.this is None else w.components[self.this.name].props
            own += [(self.owner, m) for m in ms.values() if self.known(self.owner, m.name)]
            props = [p for p in ps.values() if self.known(self.owner, p.name)]
        return insts, arrays, own, props

    def known(self, owner, name):
        d = self.depths.get((owner, name))
        if d is None or d > MAX_DEPTH:
            return False
        self.deepest = max(self.deepest, d + 1)
        return True

    def places(self, write=False):
        """[(text, type)] of the scalar and struct places in sight."""
        out = [(n, t) for s in self.scopes for n, (t, m) in s.items() if m != "ro" and n != "value" or not write]
        out += [x for x in out if re.fullmatch(r"q\d+", x[0])] * 3                     # locals are few and short-lived
        for f in self.case.fields:
            t = parse(f.type)
            if (f.scope or self.this is None and self.owner != FUNCTION) and not f.mode and not f.special:
                out.append((f.name, t))
        if self.this is not None:
            for m, ft, _ in self.world.components[self.this.name].members:
                if not (write and fixed(ft)):
                    self.deepest = max(self.deepest, 4 if ft.startswith("in ") else 0)
                    out += [(m, parse(unref(ft)))] * 3
        flat = []
        for n, t in out:
            if is_scalar(t):
                flat.append((n, t))
            elif isinstance(t, StructT):
                flat += [(n, t)] + [(f"{n}.{m}", mt) for m, mt, _ in struct_fields(t)]
            elif isinstance(t, ArrT) and t.bounds is None and is_scalar(t.elem):
                flat.append((f"{n}[{self.r.randrange(t.n)}]", t.elem))
        return flat

    def exact(self, t):
        names = [n for n, x in self.places(True) if x == t]
        return self.place(self.r.choice(names)) if names else None

    # --- total expressions

    def read(self, pred):
        names = [n for n, t in self.places() if pred(t)]
        return self.place(self.r.choice(names)) if names else None

    def value(self, t, depth):
        r = self.r
        if depth > 0 and r.random() < 0.3:
            x = self.used(lambda x: x == t, depth - 1)
            if x is not None and self.type_of(x) is not None:
                return x
        for _ in range(6):
            x = self.formula(t, depth)
            a = self.type_of(x) if x is not None else None
            if a is not None and (a.type == t if isinstance(t, StructT) else implicit(a.type, a.const, t)):
                return x
        return self.constant(t)

    def constant(self, t):
        r = self.r
        if t == BOOL:
            return A.BoolLit(self.id(), r.random() < 0.5)
        if is_int(t):
            return self.lit(r.choice([0, 1, 2, 5, 7, 100]))
        if is_real(t):
            return RealLit(self.id(), r.choice(["0.0", "1.5", "2.5", "0.25"]))
        if is_str(t):
            return T.StrLit(self.id(), r.choice(["", "a", "Q7", "abc"]))
        if is_enum(t):
            return B.EnumLit(self.id(), t.name, r.choice(t.members)[0])
        return self.read(lambda x: x == t) or self.gen_struct(t)

    def gen_struct(self, t):
        raise Reject("MODEL", "no struct in sight")

    def formula(self, t, depth):
        r = self.r
        k = r.random()
        if depth <= 0 or k < 0.3 or isinstance(t, StructT):
            return self.read(lambda x: x == t) or self.constant(t) if r.random() < 0.85 or isinstance(t, StructT) else self.constant(t)
        if k < 0.36:
            return S.Ternary(self.id(), self.value(BOOL, depth - 1), self.value(t, depth - 1), self.value(t, depth - 1))
        if t == BOOL:
            if k < 0.75:
                ot = r.choice([INT, INT, UINT, FLOAT, SHORT])
                return A.Compare(self.id(), r.choice(["==", "!=", "<", "<=", ">", ">="]), self.value(ot, depth - 1), self.value(ot, depth - 1))
            if k < 0.92:
                return A.Logic(self.id(), r.choice(["&&", "||", "&", "|"]), self.value(BOOL, depth - 1), self.value(BOOL, depth - 1))
            return A.Not(self.id(), self.value(BOOL, depth - 1))
        if t in (INT, UINT):
            if k < 0.75:
                return A.Binary(self.id(), r.choice(["+", "-", "+", "-", "*", "&", "|", "^"]), self.value(t, depth - 1), self.value(t, depth - 1))
            if k < 0.85:
                return A.Binary(self.id(), r.choice(["/", "%"]), self.value(t, depth - 1), self.lit(r.choice([2, 3, 7, 10])))
            return A.Convert(self.id(), t.name, self.read(is_int) or self.constant(INT))
        if is_int(t):
            return A.Convert(self.id(), t.name, self.value(INT, depth - 1))
        if is_real(t):
            if k < 0.7:
                return A.Binary(self.id(), r.choice("+-"), self.value(t, depth - 1), self.constant(t))
            if k < 0.85:
                return A.Binary(self.id(), "*", self.value(t, depth - 1), RealLit(self.id(), r.choice(["0.5", "0.25"])))
            return A.Convert(self.id(), t.name, self.value(INT, 0))
        if is_str(t):
            return A.Binary(self.id(), "+", self.value(t, depth - 1), self.constant(t))
        if is_flags(t):
            return A.Binary(self.id(), r.choice("&|^"), self.value(t, depth - 1), self.value(t, 0))
        return self.constant(t)

    # --- statements

    def checked(self, make, *args):
        """A statement that satisfies the rules, or None; the locals it declares become visible."""
        for _ in range(8):
            try:
                s = make(*args)
                if s is None:
                    continue
                check_stmt(self.case, s, self.ann, self.scopes, self.context())
            except Reject:
                continue
            if isinstance(s, C.Local):
                self.scopes[-1][s.name] = (parse(s.type), "")
            elif isinstance(s, (C.CallStmt, A.Assign)):             # out T x
                self.scopes[-1].update({n.name: (parse(n.type), "") for n in A.walk(s)
                                        if isinstance(n, K.OutArg) and n.type})
            return s
        return None

    def write(self):
        r = self.r
        names = self.places(True)
        if not names:
            return None
        text, t = r.choice(names)
        if is_int(t) and r.random() < 0.5:
            if r.random() < 0.3:
                return S.IncDec(self.id(), r.choice(["++", "--"]), r.random() < 0.5, self.place(text))
            return A.Compound(self.id(), self.place(text), r.choice(["+", "-", "+", "^", "*"]), self.value(t, 1))
        if is_str(t) and r.random() < 0.4:
            return A.Compound(self.id(), self.place(text), "+", self.value(t, 0))
        if is_flags(t) and r.random() < 0.7:
            return B.FlagsCall(self.id(), self.place(text), r.choice(["Set", "Clear", "Toggle"]), self.value(t, 1))
        return A.Assign(self.id(), self.place(text), self.value(t, 2))

    def local(self):
        r = self.r
        name, k = self.new_local(), r.random()
        if k < 0.25:
            t = r.choice(["P", "P", "int", "bool", "float", "string[8]", "short"])
            return C.Local(self.id(), name, t, None)
        if k < 0.4:
            return C.Local(self.id(), name, r.choice(["int[2]", "int[3]", "short[2]", "bool[2]", "float[2]"]), None)
        if k < 0.55:
            t, n = r.choice(["int", "short", "byte"]), r.randint(2, 4)
            return C.Local(self.id(), name, f"{t}[{n}]", D.ArrayLit(self.id(), tuple(self.lit(r.randint(0, 100)) for _ in range(n))))
        t = r.choice([INT, INT, BOOL, FLOAT, SHORT, STR, P])
        return C.Local(self.id(), name, t.name, self.value(t, 2))

    def emit(self):
        r = self.r
        if self.this is None:
            return None
        events = [(e, ps) for e, ps in self.world.components[self.this.name].events.items() if (self.owner, e) in self.depths]
        if not events:
            return None
        e, ps = r.choice(events)
        self.deepest = max(self.deepest, self.depths[self.owner, e] + 1)
        args = self.args(D.MethodDecl(0, e, tuple((n, t, None) for n, t in ps), VOID, None), 1)
        shared = self.int_globals()
        if args and shared and r.random() < 0.6:                    # a global alone: a handler may change it
            k = r.randrange(len(args))
            name = args[k].name if isinstance(args[k], D.NamedArg) else ps[k][0]
            if dict(ps)[name] == "int":
                x = self.place(r.choice(shared))
                args = args[:k] + (replace(args[k], value=x) if isinstance(args[k], D.NamedArg) else x,) + args[k + 1:]
        return C.Emit(self.id(), e, args)

    def int_globals(self):
        return [f.name + (".a" if f.type == "P" else "") for f in self.case.fields if f.scope == "global" and f.type in ("int", "P")]

    def branch(self, depth):
        r = self.r
        e = self.emit() if r.random() < 0.3 else None
        if e is not None and self.world.event_ret(self.this, e.event) != "bool":
            e = None
        cond = self.value(BOOL, 2) if e is None else A.Not(self.id(), e) if r.random() < 0.3 else e
        then = self.block(r.randint(1, 2), depth - 1)
        if r.random() < 0.3:
            then += (self.leave(),)
        return A.If(self.id(), cond, then, self.block(r.randint(1, 2), depth - 1) if r.random() < 0.3 else ())

    def leave(self):
        return C.Return(self.id(), None if self.ret == VOID else self.value(parse(self.ret), 1))

    def stmt(self, depth):
        k = self.r.random()
        if k < 0.35:
            return self.write()
        if k < 0.5:
            return self.local()
        if k < 0.65 and depth > 0:
            return self.branch(depth)
        if k < 0.8:
            return self.emit()
        return self.action(1)

    def block(self, n, depth):
        self.scopes.append({})
        try:
            out = [self.checked(self.stmt, depth) for _ in range(n)]
            return tuple(s for s in out if s is not None)
        finally:
            self.scopes.pop()

    def body(self, owner, this, ret, params, n):
        """(statements, depth): the parameters are ((name, type text), ...)."""
        self.owner, self.this, self.ret, self.deepest = owner, this, ret, 0
        self.scopes = [{p: (parse(unref(t)), "ref" if by_place(t) else "") for p, t in params}]
        out = [A.Assign(self.id(), self.f(p), self.value(parse(unref(t)), 1)) for p, t in params if t.startswith("out ")]
        for s in out:
            check_stmt(self.case, s, self.ann, [dict(x) for x in self.scopes], self.context())
        used = [p for p, t in params if not by_place(t)]
        for _ in range(n):
            s = self.checked(self.stmt, 1)
            if s is not None:
                out.append(s)
        if used and self.r.random() < 0.8:                          # a parameter that matters
            s = self.checked(self.absorb, self.r.choice(used))
            if s is not None:
                out.append(s)
        own = [(n, t) for n, (t, _) in self.scopes[0].items() if re.fullmatch(r"q\d+", n)]
        for name, t in own:                                         # and locals that matter
            if self.r.random() < 0.7:
                if isinstance(t, ArrT):
                    name = f"{name}[{self.r.randrange(t.n)}]"
                s = self.checked(self.absorb, name, t.elem if isinstance(t, ArrT) else t)
                if s is not None:
                    out.append(s)
        if ret != VOID:
            out.append(self.leave())
        return tuple(out), self.deepest

    def absorb(self, name, t=None):
        t = t or next(s[name][0] for s in self.scopes if name in s)
        x = self.exact(t)
        root = re.match(r"\w+", name).group()
        if x is not None and all(n.name != root for n in A.walk(x) if isinstance(n, A.Field)):
            return A.Assign(self.id(), x, self.place(name))
        return None


class PlantGen(Uses, ReactiveGen):
    FRAGMENT = 14
    TICKS = 0.15

    def __init__(self, rng, **kw):
        super().__init__(rng, **kw)
        self.ann.update(check_world(self.world, self.case))

    def world_name(self):
        return self.decl

    @property
    def world(self):
        return self.decl.__dict__["_world"]

    # --- the declarations

    def make_fields(self):
        base = super().make_fields()
        for _ in range(40):
            saved = self.nid
            try:
                fields = tuple(base) + tuple(self.declare(base))
                case = A.Case(fields, (), self.decl)
                check_world(case.world_obj(), case)
                return list(fields)
            except Reject as e:
                self.refused = e                                    # for the tests: how often and why
                self.nid = saved
        raise RuntimeError(f"no world: {self.refused}")

    def pick(self, *pool):
        return self.r.choice(pool)

    def type_text(self, struct=True):
        """The type of a member or a parameter."""
        pool = ["int"] * 4 + ["bool"] * 2 + ["byte", "short", "ushort", "uint", "float", "float", "string[8]", self.flags]
        return self.r.choice(pool + (["P", "P"] if struct else []))

    def default(self, t):
        return self.const_for(parse(t))

    def params(self, events=False, places=True):
        r = self.r
        out, optional = [], False
        for k in range(r.choice([0, 1, 1, 2, 2, 3])):
            t = self.type_text()
            x = r.random()
            if places and not optional and x < 0.3:
                out.append((f"p{k}", ("ref " if x < 0.16 else "out ") + self.pick(t, "int", "short", self.flags), None))
            elif not events and t != "P" and (optional or r.random() < 0.35):
                optional = True
                out.append((f"p{k}", t, self.default(t)))
            elif not optional:
                out.append((f"p{k}", t, None))
        return tuple(out)

    def result(self, iface=False):
        t = self.pick(VOID, VOID, VOID, "int", "int", "int", "bool", "bool", "float", "short", "uint", "string[8]", self.flags)
        return "int" if iface and t in ("string[8]", self.flags) else t

    def neg(self):
        self.dn -= 1
        return self.dn

    def event_decl(self, name, iface=False):
        ps = tuple((n, t) for n, t, _ in self.params(True, False)[:2])
        return D.EventDecl(self.neg(), name, ps, "bool" if self.r.random() < 0.35 else VOID, self.r.randrange(3))

    def interface(self, tag):
        r = self.r
        methods = []
        for k in range(r.randint(1, 3)):
            ret = self.result(True) if k else self.pick("int", "bool", "float", "int")
            ps = self.params(False, r.random() < 0.15)
            agg = ""
            if ret != VOID and r.random() < 0.93:
                agg = self.pick("any", "all") if ret == "bool" else self.pick("min", "max") if ret == "short" else \
                    self.pick("sum", "sum", "min", "max")
            methods.append(D.MethodDecl(self.neg(), f"I{k}", ps, ret, None, agg))
        if all(m.ret != VOID for m in methods):
            methods.append(D.MethodDecl(self.neg(), "Iv", self.params(False, False), VOID, None))
        events = (self.event_decl("Ei", True),) if r.random() < 0.7 else ()
        return D.IfaceDecl(self.neg(), f"I{tag}", tuple(methods), events)

    def port(self, name):
        t = self.pick("int", "int", "bool", "float", "short", "string[8]", "P", "uint")
        return (name, self.pick("in ", "in ", "ref ", "out ") + t, None)

    def members(self, unit):
        r = self.r
        out = [("m0", "int", self.default("int"))]
        for k in range(1, r.randint(3, 6) if not unit else r.randint(2, 4)):
            t = self.type_text()
            out.append((f"m{k}", t, self.default(t) if t != "P" else {}))
        if r.random() < 0.4:
            t = self.pick("int", "short", "bool", "float")
            out.append(("mr", "readonly " + t, self.default(t)))
        for k in range(r.choice([0, 0, 1, 1, 2]) if not unit else r.randint(1, 3)):
            out.append(self.port(f"d{k}"))
        return out

    def component(self, name, iface, unit=()):
        """The signatures of a type; `unit`: the types it may contain."""
        r = self.r
        members = self.members(bool(unit))
        if unit:
            target = iface.name if iface else r.choice(unit).name
            if r.random() < 0.75:
                members.append(("rt", f"ref {target}", None))
            if r.random() < 0.6:
                members.append(("rs", f"ref {target}[{self.pick('', '', 2, 3)}]", None))
            kid = r.choice(unit)
            if r.random() < 0.8:
                members.append(("kid", kid.name, None))
            if r.random() < 0.4 or members[-1][0] != "kid":
                kid = r.choice(unit)
                members.append(("kids", f"{kid.name}[2]", None))
        props = []
        for k in range(r.choice([0, 1, 1, 2])):
            t = self.type_text(False)
            props.append(D.PropDecl(self.neg(), f"X{k}", t, (), () if r.random() < 0.7 else None, r.random() < 0.7))
        events = [self.event_decl(f"E{k}") for k in range(r.choice([0, 1, 1, 2]))]
        methods = [D.MethodDecl(self.neg(), f"M{k}", self.params(), self.result(), ()) for k in range(r.randint(1, 3))]
        implements = ()
        if iface and not unit:
            implements = (iface.name,)
            for m in iface.methods:                                 # other names of the parameters and other defaults
                ps = tuple((n if r.random() < 0.6 else n.replace("p", "a"), t, None if d is None else self.default(t))
                           for n, t, d in m.params)
                methods.append(D.MethodDecl(self.neg(), m.name, ps, m.ret, ()))
            events += [replace(e, nid=self.neg(), style=r.randrange(3)) for e in iface.events]
        r.shuffle(methods)
        return D.CompDecl(self.neg(), name, tuple(members), tuple(props), tuple(events), tuple(methods), implements)

    # --- the instances

    def port_place(self, t, bodies):
        """A place in the program for a port of a scalar or struct type."""
        names = [n for n, x in bodies.places(True) if x == t]
        return self.r.choice(names) if names else None

    def initializer(self, comp, bodies, inner=None):
        """{member: ...} of an instance; `inner`: the type that contains it."""
        r = self.r
        init = {}
        for m, ft, d in comp.members:
            t = parse(unref(ft))
            if not bound(ft):
                if is_scalar(t) and r.random() < 0.4:
                    init[m] = self.const_for(t)
                elif t == P and r.random() < 0.4:
                    init[m] = {x: self.const_for(xt) for x, xt, _ in struct_fields(P) if r.random() < 0.6}
                continue
            if isinstance(t, (CompT, IfaceT)):
                init[m] = self.target(t, inner) if inner is None else None
            elif isinstance(t, ArrT):
                init[m] = tuple(self.target(t.elem, inner) for _ in range(t.n or r.randint(0, 3)))
            else:
                x = self.port_place(t, bodies)
                if ft.startswith("in ") and (x is None or r.random() < 0.45) and t != P:
                    x = bodies.value(t, 2)
                if x is None:
                    raise Reject("MODEL", "no place for a port")
                init[m] = x
        items = list(init.items())
        r.shuffle(items)
        return dict(items)

    def target(self, *a):
        """A target for a reference in the program; without arguments the hook of the base."""
        if not a:
            return super().target()
        t = a[0]
        options = [x for x, it in self.singles if self.fits(it, t) or it == t]
        if isinstance(t, IfaceT) and self.groupable(t.name):
            options += [x for x, et, n in self.rows if self.fits(et, t) and (n or not self.extremes(t.name))] * 2
        return self.r.choice(options)

    def fits(self, t, iface):
        return isinstance(iface, IfaceT) and Uses.fits(self, t, iface)

    def declare(self, base):
        """The world (self.decl) and the fields it adds to the case."""
        r = self.r
        self.dn = -1_000_000
        self.flags = r.choice(FLAGS).name
        tag = "_k" + "".join(r.choice(DIGITS) for _ in range(5))
        iface = self.interface(tag) if r.random() < 0.8 else None
        leaves = [self.component(f"{'AB'[k]}{tag}", iface if k == 0 or r.random() < 0.6 else None) for k in range(r.randint(1, 2))]
        unit = self.component(f"U{tag}", iface, tuple(leaves)) if r.random() < 0.65 else None
        functions = tuple(D.MethodDecl(self.neg(), f"F{k}{tag}", self.params(), self.result(), ()) for k in range(r.choice([0, 1, 1, 2])))
        methods = tuple(D.MethodDecl(self.neg(), f"Pm{k}", self.params(), self.result(), ()) for k in range(r.choice([0, 1, 2])))
        props = tuple(D.PropDecl(self.neg(), "Px", self.type_text(False), (), () if r.random() < 0.7 else None, r.random() < 0.7)
                      for _ in range(r.choice([0, 1])))
        shared = [A.FieldDecl(f"g{k}{tag}", t, [self.default(parse(t).elem.name) for _ in range(3)] if t == "int[3]"
                              else {"a": 3} if t == "P" else self.default(t), "", False, "global")
                  for k, t in enumerate(self.pick("int", "int", "float", "string[8]", "P", self.flags, "int[3]")
                                        for _ in range(r.choice([0, 1, 1, 2])))]
        comps = leaves + ([unit] if unit else [])
        parts = {c.name: c for c in comps}
        data = tuple(base) + tuple(shared)

        def build(handlers=()):
            self.decl = D.WorldDecl(self.neg(), tag, (iface,) if iface else (), tuple(parts.values()), functions, methods,
                                    props, tuple(handlers))
            return A.Case(data + tuple(added), (), self.decl)

        added = []
        bodies = BodyGen(self, build())
        # the nested instances: the ports are bound to the members of the container
        if unit:
            bodies.owner, bodies.this = unit.name, CompT(unit.name)
            out = []
            for m, ft, d in unit.members:
                if m == "kid":
                    d = self.initializer(parts[ft], bodies, unit)
                elif m == "kids":
                    d = tuple(self.initializer(parts[ft[:-3]], bodies, unit) for _ in range(2))
                out.append((m, ft, d))
            parts[unit.name] = unit = replace(unit, members=tuple(out))
        # the instances and the references of the program
        self.singles, self.rows = [], []
        bodies.owner, bodies.this = PROGRAM, None
        many = r.choice(leaves)
        for k, c in enumerate(comps):
            bodies.case = build()
            for j in range(2 if c is not unit and r.random() < 0.3 else 1):
                name = f"w{'abu'[k] if c is not unit else 'u'}{j}"
                added.append(A.FieldDecl(name, c.name, self.initializer(c, bodies)))
                self.singles.append((name, CompT(c.name)))
            if c is many and r.random() < 0.8:
                n = r.choice([2, 2, 3])
                added.append(A.FieldDecl(f"ws{k}", f"{c.name}[{n}]", tuple(self.initializer(c, bodies) for _ in range(n))))
                self.rows.append((f"ws{k}", CompT(c.name), n))
                self.singles += [(f"ws{k}[{i}]", CompT(c.name)) for i in range(n)]
            if iface and c is leaves[-1]:
                t = IfaceT(iface.name)
                for j in range(r.choice([1, 2, 2, 3])):
                    if r.random() < 0.5:
                        added.append(A.FieldDecl(f"rg{j}", iface.name, self.target(t), "ref"))
                        self.singles.append((f"rg{j}", t))
                    else:
                        items = tuple(self.target(t) for _ in range(r.choice([0, 1, 2, 2, 2, 3])))
                        n = len(items) if items and r.random() < 0.6 else ""
                        added.append(A.FieldDecl(f"rg{j}", f"{iface.name}[{n}]", items, "ref"))
                        self.rows.append((f"rg{j}", t, n or None))
        bodies.case = build()
        # the bodies
        handlers = []

        def finish(owner, this, m):
            body, d = bodies.body(owner, this, m.ret, [(n, t) for n, t, _ in m.params], r.randint(0, 3))
            bodies.depths[owner, m.name] = d
            return replace(m, body=body)

        def finish_prop(owner, this, p):
            getter, d = bodies.body(owner, this, p.type, (), 0 if p.short else r.randint(0, 1))
            setter = p.setter
            if setter is not None:
                setter, d2 = bodies.body(owner, this, VOID, [("value", p.type)], 0 if p.short else r.randint(0, 2))
                x = next((n for n, t in bodies.places(True) if t == parse(p.type) and n != "value"), None)
                if not setter and x is not None:
                    setter = (A.Assign(bodies.id(), bodies.place(x), bodies.f("value")),)
                d = max(d, d2)
            bodies.depths[owner, p.name] = d
            return replace(p, getter=getter, setter=setter)

        for k in range(len(functions)):
            functions = functions[:k] + (finish(FUNCTION, None, functions[k]),) + functions[k + 1:]
            bodies.case = build()
        early = r.randint(0, len(methods))
        props = tuple(finish_prop(PROGRAM, None, p) for p in props)
        methods = tuple(finish(PROGRAM, None, m) for m in methods[:early]) + methods[early:]
        bodies.case = build()
        for c in comps:
            first = c.name == next((x.name for x in comps if x.implements), None)      # its handlers call no component
            made, d = self.handlers(parts[c.name], iface if first else None, bodies, handlers)
            handlers += made
            for e in c.events:
                bodies.depths[c.name, e.name] = d
            this = CompT(c.name)
            c = replace(parts[c.name], props=tuple(finish_prop(c.name, this, p) for p in c.props))
            parts[c.name] = c
            bodies.case = build()
            order = list(c.methods)
            r.shuffle(order)
            done = {m.name: finish(c.name, this, m) for m in order}
            parts[c.name] = replace(c, methods=tuple(done[m.name] for m in c.methods))
            bodies.case = build()
        methods = methods[:early] + tuple(finish(PROGRAM, None, m) for m in methods[early:])
        r.shuffle(handlers)
        case = build(handlers)
        case.world_obj()
        self.depths = bodies.depths
        return shared + added

    def handlers(self, comp, iface, bodies, before):
        """(handlers, depth) for the events of the type; those of an interface come with its first implementer."""
        r = self.r
        t = CompT(comp.name)
        out, depth = [], 0
        for e in comp.events:
            sources = [(x, None) for x, it in self.singles if it == t]
            sources += [(x, r.choice([None, "ix"])) for x, et, _ in self.rows if et == t] * 2
            if iface and e.name == "Ei":
                sources += [(x, r.choice([None, "ix"])) for x, et, _ in self.rows if isinstance(et, IfaceT)] * 6
                sources += [(x, None) for x, it in self.singles if isinstance(it, IfaceT)] * 6
                sources = [s for s in sources if self.admitted(D.HandlerDecl(self.neg(), *s[:1], e.name, e.params, (), s[1], e.ret), bodies.case)]
            for x, it in self.singles:
                if isinstance(it, CompT):
                    sources += [(f"{x}.{m}", None) for m, ft, _ in bodies.world.components[it.name].members if ft == t.name] * 2
            for _ in range(r.choice([0, 1, 1, 2, 2])):
                source, index = r.choice(sources)
                ps = tuple((n if r.random() < 0.5 else n.replace("p", "h"), x) for n, x in e.params)
                body, d = bodies.body(PROGRAM, None, e.ret, ps + ((index, "int"),) if index else ps, r.randint(1, 2))
                shared = bodies.int_globals()
                if shared and r.random() < 0.4:                     # the arguments were captured before
                    x = bodies.place(r.choice(shared))
                    body = (A.Compound(bodies.id(), x, "+", bodies.lit(r.randint(1, 9))),) + body
                h = D.HandlerDecl(self.neg(), source, e.name, ps, body, index, e.ret)
                if self.admitted(h, bodies.case):
                    out.append(h)
                    sources += [(source, index)] * (len(sources) // 2)                  # more handlers of one instance
                    depth = max(depth, d + 1)
        if any(h.event == "Ei" for h in before):
            depth = max(depth, MAX_DEPTH // 2)
        return out, depth

    def admitted(self, h, case):
        """Whether the source may be subscribed (no instance twice, no whole group)."""
        from ..rules.decls import subscribed
        from ..rules.scalars import Checker
        probe = A.Case(case.fields, (), replace(case.world, handlers=(h,)))
        try:
            subscribed(Checker(probe, probe.world_obj()), probe.world_obj().handlers[0])
            return True
        except Reject:
            return False

    # --- the steps

    def ready(self, t, name):
        return True

    def view(self):
        if not hasattr(self, "_view"):
            insts, arrays = [], []
            for f in self.case.fields:
                t = parse(f.type)
                if isinstance(t, (CompT, IfaceT)):
                    insts.append((f.name, t))
                    if isinstance(t, CompT):
                        insts += [(f"{f.name}.{m}", CompT(ft)) for m, ft, _ in self.world.components[t.name].members if m == "kid"]
                elif isinstance(t, ArrT) and isinstance(t.elem, (CompT, IfaceT)):
                    arrays.append((f.name, t.elem, t.n, f.mode == "ref"))
            w = self.world
            self._view = insts, arrays, [("", m) for m in (*w.functions.values(), *w.methods.values())], list(w.props.values())
        return self._view

    def exact(self, t):
        r = self.r
        names = self.names(lambda x: x == t)
        if r.random() < 0.4:
            for build, c in r.sample(rs := self.receivers(), len(rs)):
                if isinstance(c, CompT):
                    ms = [m for m, ft, _ in self.world.components[c.name].members if ft == t.name]
                    if ms:
                        return S.Member(self.id(), build(), r.choice(ms))
        return self.f(r.choice(names)) if names else None

    def value(self, t, depth):
        if t == P:
            x = self.exact(t) if self.r.random() < 0.4 else None
            return x or self.struct_place()
        if t == BOOL:
            return self.bool_expr(depth)
        return self.value_for(t, depth)

    def member_leaf(self, pred):
        """A member of an instance as a value."""
        r = self.r
        build, t = r.choice(self.receivers())
        if not isinstance(t, CompT):
            return None
        ms = [m for m, ft, _ in self.world.components[t.name].members if pred(parse(unref(ft)))]
        return S.Member(self.id(), build(), r.choice(ms)) if ms else None

    def wanted(self, pred, depth):
        n = self.used(pred, depth)
        return n if n is not None and self.ok(n) else None

    def int_leaf(self):
        if self.r.random() < 0.1:
            n = self.member_leaf(is_int)
            if n is not None:
                return n
        return super().int_leaf()

    def int_expr(self, depth):
        if depth > 0 and self.r.random() < 0.13:
            n = self.wanted(is_int, depth - 1)
            if n is not None:
                return n
        return super().int_expr(depth)

    def bool_expr(self, depth):
        if depth > 0 and self.r.random() < 0.13:
            n = self.wanted(lambda t: t == BOOL, depth - 1)
            if n is not None:
                return n
        return super().bool_expr(depth)

    def real_expr(self, depth):
        if depth > 0 and self.r.random() < 0.08:
            n = self.wanted(is_real, depth - 1)
            if n is not None:
                return n
        return super().real_expr(depth)

    def str_expr(self, depth):
        if depth > 0 and self.r.random() < 0.1:
            n = self.wanted(is_str, depth - 1)
            if n is not None:
                return n
        return super().str_expr(depth)

    def flags_stmt(self):
        """f.Set(call with ref f): the mask changes the target after its old value was read (S-FLAGS-02)."""
        r = self.r
        t = parse(self.flags)
        options = [(b, m) for b, c in self.receivers() for m in self.methods_of(c)] + [(None, m) for _, m in self.view()[2]]
        options = [(b, m) for b, m in options if m.ret == self.flags]
        x = self.exact(t)
        if x is None or not options:
            return None
        b, m = r.choice(options)
        args = self.args(m, 1)
        if args is None:
            return None
        if isinstance(x, A.Field):
            args = tuple(replace(a, place=self.f(x.name)) if isinstance(a, (R.RefArg, K.OutArg)) and a.place is not None
                         and (self.type_of(a.place) or a).__dict__.get("type") == t else a for a in args)
        return B.FlagsCall(self.id(), x, r.choice(["Set", "Clear", "Toggle"]), C.Call(self.id(), b and b(), m.name, args))

    def stmt(self, depth):
        k = self.r.random()
        s = None
        if k < 0.04:
            s = self.flags_stmt()
        elif k < 0.4:
            s = self.action(1)
        elif k < 0.44:
            t = self.pick(INT, BOOL, FLOAT, SHORT, P)
            name = self.new_local()
            first = C.Local(self.id(), name, t.name, None if self.r.random() < 0.6 else self.value(t, 1))
            keep = self.keep(name, t)
            s = None if keep is None else K.Block(self.id(), (first, keep))
        return s if s is not None else super().stmt(depth)
