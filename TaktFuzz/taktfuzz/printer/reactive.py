"""Printer of the reactive constructs."""
from ..ast import reactive as X
from .scalars import EXPR, OPERATOR, STMT


def call(name, *attrs):
    def text(p, n):
        args = [getattr(n, a) for a in attrs]
        return f"{name}({', '.join(p.expr(a) for a in args if a is not None)})"
    return text


def sample(p, n):
    return f"{n.kind}({p.expr(n.operand)})"


def then(p, n):
    return " then ".join(p.operand(n, x, "phase") for x in n.phases)


def control(p, n):
    out = p.operand(n, n.operand, "phase")
    for word, x in (("triggered", n.triggered), ("until", n.until), ("while", n.during)):
        if x is not None:
            out += f" {word} {p.operand(n, x, 'cond')}"
    return out


def cycle(p, n):
    return "firstCycle()" if n.prop == "first" else f"Cycle.{n.prop}"


def signal(p, s, indent):
    return [f"{indent}signal {s.name} = {p.whole(s.value)};"]


def once(p, s, indent):
    return [f"{indent}once", f"{indent}{{", *p.block(s.body, indent + "    "), f"{indent}}}"]


def on(p, s, indent):
    head = f"{indent}on {p.expr(s.event)}"
    if len(s.body) == 1 and s.nid % 2 and type(s.body[0]).__name__ in ("Assign", "Compound", "IncDec"):
        return [head, *p.block(s.body, indent + "    ")]            # one statement without a block
    return [head, f"{indent}{{", *p.block(s.body, indent + "    "), f"{indent}}}"]


EXPR.update({X.Sample: sample, X.Duration: call("duration", "cond"), X.After: call("after", "cond", "interval"),
             X.Every: call("every", "interval"), X.Pulse: call("pulse", "interval"), X.Delay: call("delay", "interval"),
             X.Blink: call("blink", "on", "off"), X.Hold: call("hold", "input", "interval"),
             X.Repeat: call("repeat", "source", "count"), X.CycleProp: cycle, X.Elapsed: call("elapsed", "start"),
             X.SignalProp: lambda p, n: f"{p.name(n.name)}.{n.prop}"})
OPERATOR.update({X.Then: then, X.Control: control})
STMT.update({X.Signal: signal, X.Once: once, X.On: on})
