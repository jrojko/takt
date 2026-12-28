"""Typing rules of fragment 5 (instances, method calls, return, emit), written from the specification.

The bodies of the world's methods and handlers are checked like a case: a method with `this` set to its component and
its parameters in scope, a handler at program level with its parameters in scope.
"""
from ..ast import calls as A
from ..ast import cells as K
from ..ast import decls as D
from ..ast import refs as RA
from ..ast.types import ArrT, CompT, IfaceT, StructT, is_scalar, is_str, parse
from ..ast.worlds import by_place, unref
from ..ast.types import BOOL
from .scalars import EXPR, STMT, Ann, Checker, Reject, implicit, not_implicit

REF = "docs-web/src/content/docs/reference"

RULES = {
    "R-CALL-01": (f"{REF}/metody-a-volani.md", "recv.M(args) calls a method of the component of recv; M(args) inside a method calls "
                                "a method of the current instance; an unknown method is TK1007"),
    "R-CALL-02": (f"{REF}/metody-a-volani.md", "every required parameter gets an argument (TK4019), a defaulted one may be left out; "
                                "more arguments than parameters is TK4006"),
    "R-CALL-03": (f"{REF}/metody-a-volani.md", "an argument converts implicitly to the type of its parameter (TK2001); a struct "
                                "argument has exactly the struct type"),
    "R-CALL-04": (f"{REF}/metody-a-volani.md", "a call has the result type of the method; a void method is a statement only"),
    "R-CALL-05": (f"{REF}/metody-a-volani.md", "a ref argument is written with ref (TK4007) and is a writable place of exactly "
                                "the type of the parameter"),
    "R-CALL-06": (f"{REF}/rozhrani.md", "a call through an interface reference has the signature of the interface"),
    "R-OUT-01": (f"{REF}/metody-a-volani.md", "an out argument is written with out (TK4007): a writable place of exactly the type, "
                               "or out T x declaring a local visible to the end of the enclosing block"),
    "R-ON-01": (f"{REF}/uzivatelske-udalosti.md", "a handler of an array of instances runs for every element; on a[int i] "
                                     "gets the index of the element"),
    "R-NAMED-01": (f"{REF}/metody-a-volani.md", "name: value stands after the positional arguments; every parameter gets at most one "
                                 "argument, by an existing name (TK4015)"),
    "R-OUT-02": (f"{REF}/metody-a-volani.md", "out _ discards the result unless a declaration named _ is visible"),
    "R-LOCAL-01": (f"{REF}/deklarace-a-inicializace.md", "T name; is a local with the default of its type, also of a struct or an array type; a "
                                 "struct local is a copy of a struct of the same type; [constants] fill an array"),
    "R-VAR-01": (f"{REF}/deklarace-a-inicializace.md", "var name = value; is a local of the type of the value: a scalar, an enum, a string or a struct"),
    "R-NAME-02": (f"{REF}/metody-a-volani.md", "a method sees its parameters, locals, the members of its type, functions and globals; "
                                "a free function no members"),
    "R-RET-01": (f"{REF}/metody-a-volani.md", "return x converts x implicitly to the result type; a void method returns without "
                               "a value"),
    "R-EMIT-02": (f"{REF}/uzivatelske-udalosti.md", "emit of an event bool is also an expression of type bool; a void event has no value"),
    "R-EMIT-01": (f"{REF}/uzivatelske-udalosti.md", "emit E(args) in a method of the declaring type; the arguments convert "
                                       "implicitly to the parameters of the event"),
}

VOID = "void"


def argument(c, arg, ptext):
    if ptext.startswith("out "):
        # an out argument: `out` and a writable place of exactly the type, or the declaration of a local of the
        # type of the parameter, visible to the end of the enclosing block (9.2)
        if not isinstance(arg, K.OutArg):
            raise Reject("TK4007", "R-OUT-01")
        if arg.place is None and arg.name == D.DISCARD:
            if c.local("_"):
                raise Reject("MODEL", "R-OUT-02")
        elif arg.place is None:
            if arg.type != unref(ptext):
                raise Reject("TK2001", "R-OUT-01")
            c.declare(arg.name, parse(arg.type))
        elif c.address(arg.place).type != parse(unref(ptext)):
            raise Reject("TK2001", "R-OUT-01")
        return
    if isinstance(arg, K.OutArg):
        raise Reject("TK4007", "R-OUT-01")
    if ptext.startswith("ref "):
        # a ref argument: `ref` and a writable place of exactly the type (9.2, TK4007)
        if not isinstance(arg, RA.RefArg):
            raise Reject("TK4007", "R-CALL-05")
        if c.address(arg.place).type != parse(unref(ptext)):
            raise Reject("TK2001", "R-CALL-05")
        c.ann[arg.nid] = c.ann[arg.place.nid]
        return
    if isinstance(arg, RA.RefArg):
        raise Reject("TK4007", "R-CALL-05")
    pt = parse(ptext)
    a = c.expr(arg)
    if isinstance(pt, StructT):
        if a.type != pt:
            raise Reject("TK2001", "R-CALL-03")
        return
    if not implicit(a.type, a.const, pt):
        raise not_implicit(a.type, a.const, pt, "R-CALL-03")
    if is_str(pt):
        from .jsons import direct
        direct(c, arg, pt)


def signature(c, n):
    if n.recv is None:
        m = None if c.world is None else c.world.own_method(c.this, n.method, c.free)
    else:
        comp = c.place(n.recv).type
        if not isinstance(comp, (CompT, IfaceT)):
            raise Reject("TK1007", "R-CALL-01")                    # a value of another type has no such member
        m = c.world.method(comp, n.method) if c.world is not None else None
    if m is None:
        raise Reject("TK1007" if n.recv is not None or c.world is None or c.world.decl is None else "TK1002", "R-CALL-01")
    arguments(c, n.args, m.params)
    c.edges.append((c.body, id(m)))
    return m


def arguments(c, args, params, missing="TK4019"):
    """R-CALL-02, R-NAMED-01: the arguments of a call or an emit against ((name, type text, default or None), ...)."""
    if len(args) > len(params):
        raise Reject("TK4006", "R-CALL-02")
    named = False
    given = set()
    for k, arg in enumerate(args):
        if isinstance(arg, D.NamedArg):
            named = True
            p = next((p for p in params if p[0] == arg.name), None)
            if p is None or p[0] in given:
                raise Reject("TK4015", "R-NAMED-01")
            if by_place(p[1]):
                raise Reject("TK4007", "R-NAMED-01")                # ref and out only by position
            arg = arg.value
        elif named:
            raise Reject("TK4015", "R-NAMED-01")
        else:
            p = params[k]
        given.add(p[0])
        argument(c, arg, p[1])
    if any(d is None and name not in given for name, _, d in params):
        raise Reject(missing if any(d is not None for _, _, d in params) else "TK4006", "R-CALL-02")


def call(c, n):
    m = signature(c, n)
    if m.ret == VOID:
        raise Reject("MODEL", "R-CALL-04")
    return Ann(parse(m.ret))


def call_stmt(c, s):
    m = signature(c, s.call)
    c.ann[s.call.nid] = Ann(parse(m.ret) if m.ret != VOID else None)


def ret(c, s):
    if c.ret == VOID:
        if s.value is not None:
            raise Reject("TK4002", "R-RET-01")
        return
    if s.value is None:
        raise Reject("TK4002", "R-RET-01")
    argument(c, s.value, c.ret)


def emit(c, s):
    event_call(c, s)


def emit_value(c, n):
    event_call(c, n)
    if c.world.event_ret(c.this, n.event) != "bool":
        raise Reject("TK2015", "R-EMIT-02")
    return Ann(BOOL)


def event_call(c, s):
    params = c.world.event(c.this, s.event) if c.this is not None else None
    if params is None:
        raise Reject("TK2050", "R-EMIT-01")
    c.edges.append((c.body, (c.this.name, s.event)))
    if len(s.args) != len(params):
        raise Reject("TK4006", "R-EMIT-01")
    arguments(c, s.args, [(name, t, None) for name, t in params])


def local(c, s):
    t = parse(s.type)
    if not (is_scalar(t) or isinstance(t, StructT) or isinstance(t, ArrT) and is_scalar(t.elem)):
        raise Reject("TK2008", "R-LOCAL-01")
    if isinstance(t, ArrT) and s.value is not None:
        if not isinstance(s.value, D.ArrayLit) or t.bounds is not None:
            raise Reject("MODEL", "R-LOCAL-01")
        if len(s.value.items) != t.n:
            raise Reject("TK3008", "R-LOCAL-01")
        for x in s.value.items:
            a = c.expr(x)
            if a.const is None:
                raise Reject("MODEL", "R-LOCAL-01")
            if not implicit(a.type, a.const, t.elem):
                raise not_implicit(a.type, a.const, t.elem, "R-LOCAL-01")
    elif s.value is not None:
        if s.var and (c.expr(s.value).type != t or not inferable(s.value, t)):
            raise Reject("MODEL", "R-VAR-01")               # the local has another type: a different program
        argument(c, s.value, s.type)
    c.declare(s.name, t)


def inferable(n, t):
    """The model knows the exact type of the value: always, but for the capacity of a computed string."""
    return not is_str(t) or type(n).__name__ in ("Field", "Member")


def check_world(world, case):
    """Annotations of every method body and handler of the world (raises Reject on an error of the world itself)."""
    c = Checker(case, world)
    if world.decl is not None:
        from .decls import check_decl
        check_decl(c)
        return c.ann
    for comp in world.components.values():
        for m in comp.methods.values():
            c.this, c.ret = CompT(comp.name), m.ret
            c.scopes = [{p: (parse(unref(t)), "ref" if by_place(t) else "") for p, t, _ in m.params}]
            c.block(m.body)
    c.this, c.ret = None, VOID
    for h in world.handlers:
        c.scopes = [{p: (parse(t), "") for p, t in h.params}]
        if h.index is not None:
            c.scopes[0][h.index] = (parse("int"), "")
        c.block(h.body)
    c.scopes = []
    return c.ann


EXPR[A.Call] = call
EXPR[A.Emit] = emit_value
STMT[A.CallStmt] = call_stmt
STMT[A.Return] = ret
STMT[A.Emit] = emit
STMT[A.Local] = local
