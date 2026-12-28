"""Interpreter of the reactive constructs: hidden state per occurrence and instance, over semantics/reactive.py.

The state lives in the slots of the instance whose method runs, or in the state of the case, under the key "#rx", so it
is copied with the state (generator trials). The taint of an occurrence only grows: a reset forgets the values, not
what they came from (an approximation, ch. 8.1).
"""
from ..ast import reactive as X
from ..ast.scalars import walk
from ..ast.types import is_real, is_str
from ..semantics import reactive as RX
from ..semantics import strings as SS
from .scalars import EMPTY, EVAL, EXEC, TD, Discard, Loc

KEY = "#rx"


class Clock:
    """The time base of a run: `now[c]` is Cycle.Now in cycle c (0: startup). Before a run on the target a nominal one."""
    START, STEP = 1000, 16

    def __init__(self, now=None):
        self.log = now

    def now(self, cycle):
        return self.log[cycle] if self.log is not None else self.START + cycle * self.STEP


def store(it):
    owner = it.frame.this.slots if it.frame.this is not None else it.state
    return owner.setdefault(KEY, {"cells": {}, "taint": {}})


def cell(it, n):
    it.step(n, "S-RX-STATE")
    return store(it)["cells"].setdefault(n.nid, {})


def tainted(it, n, *taints):
    """The taint of the state of n after a sample with the given taints."""
    t = store(it)["taint"]
    t[n.nid] = t.get(n.nid, EMPTY).union(it.pc[-1], {n.nid}, *taints)
    return t[n.nid]


def reset(it, operand):
    cells = store(it)["cells"]
    for x in walk(operand):
        if isinstance(x, X.STATEFUL):
            cells.pop(x.nid, None)


def now(it):
    return it.clock.now(it.cycle)


def boolean(it, n):
    v, taint = it.eval(n)
    if v is TD:
        raise Discard("target-defined value sampled by a reactive construct")
    return int(bool(v)), taint


def watched(it, n, operand):
    """A18: an operation with a state over an aggregated value."""
    if any(type(x).__name__ == "Aggregate" for x in walk(operand)):
        it.feat(n, "Watched:Aggregate")


def constant(it, n):
    return it.ann[n.nid].const


# --- detectors and timers

def sample(it, n):
    c = cell(it, n)
    watched(it, n, n.operand)
    first = "v" not in c
    if n.kind in ("rising", "falling"):
        v, taint = boolean(it, n.operand)
        it.step(n, "S-EDGE-01")
        r = RX.edge(c, n.kind, v)
    else:
        v, taint = it.eval(n.operand)
        if v is TD:
            raise Discard("target-defined value sampled by a reactive construct")
        t = it.type_of(n.operand)
        if is_real(t):
            v = it.coerce(n.operand, v, t)
        elif is_str(t):
            v = SS.store(v, t.cap, False)
        old = c.get("v", v)
        c["v"] = v
        if n.kind == "prev":
            it.step(n, "S-PREV-01")
            r = old
        else:
            it.step(n, "S-CHANGED-01")
            r = 0 if first else it.compare_as("!=", n.operand, v, it.ann[n.operand.nid], old)[0]
        it.feat(n, f"{n.kind}:{t}")
    state = "first" if first else "same" if n.kind == "prev" and r == v else "yes" if r or n.kind == "prev" else "no"
    it.feat(n, f"{n.kind}:{state}")
    return r, tainted(it, n, taint)


def duration(it, n):
    v, taint = boolean(it, n.cond)
    it.step(n, "S-DUR-01")
    r = RX.duration(cell(it, n), now(it), v)
    it.feat(n, "duration:" + ("running" if r else "start" if v else "reset"))
    return r, tainted(it, n, taint)


def after(it, n):
    v, taint = boolean(it, n.cond)
    watched(it, n, n.cond)
    it.step(n, "S-AFTER-01")
    c = cell(it, n)
    r = RX.after(c, now(it), v, constant(it, n.interval))
    it.feat(n, "after:" + ("fire" if r else "off" if not v else "fired" if c.get("fired") else "wait"))
    return r, tainted(it, n, taint)


def every(it, n):
    it.step(n, "S-EVERY-01")
    c, t = cell(it, n), constant(it, n.interval)
    missed = "start" in c and RX.since(now(it), c["start"]) >= 2 * t
    r = RX.every(c, now(it), t)
    it.feat(n, "every:" + ("missed" if missed else "pulse" if r else "wait"))
    return r, tainted(it, n)


# --- reactive nodes: advance(it, node) -> (value, completed, taint)

def advance(it, n):
    if isinstance(n, X.Then):
        return sequence(it, n)
    if isinstance(n, X.Repeat):
        return repeat(it, n)
    if isinstance(n, X.Hold):
        v, taint = boolean(it, n.input)
        it.step(n, "S-HOLD-01")
        c = cell(it, n)
        r, done = RX.hold(c, now(it), v, constant(it, n.interval))
        it.feat(n, "hold:" + ("input" if v else "tail" if r else "off"))
        return r, done, tainted(it, n, taint)
    if not isinstance(n, X.NODES):                                  # a detector or a timer as an operand
        v, taint = it.eval(n)
        return v, False, taint
    c = cell(it, n)
    if isinstance(n, X.Blink):
        it.step(n, "S-BLINK-01")
        on = constant(it, n.on)
        r, done = RX.blink(c, now(it), on, on if n.off is None else constant(it, n.off))
        it.feat(n, f"blink:{'on' if r else 'off'}")
    else:
        name = type(n).__name__.lower()
        it.step(n, "S-PULSE-01" if name == "pulse" else "S-DELAY-01")
        r, done = RX.timed(c, now(it), constant(it, n.interval), int(name == "pulse"))
        it.feat(n, f"{name}:{'done' if done else 'active'}")
    return r, done, tainted(it, n)


def repeat(it, n):
    c = cell(it, n)
    count, is_event = constant(it, n.count), X.event(n.source)
    it.step(n, "S-REPEAT-01" if is_event else "S-REPEAT-02")
    kind = "event" if is_event else "level"
    if count == 0:
        it.step(n, "S-REPEAT-01")
        c["done"] = True
        it.feat(n, "repeat:zero")
    if c.get("done"):
        it.feat(n, f"repeat:{kind}:done")
        return 0, True, tainted(it, n)
    v, taint = boolean(it, n.source)
    r, done = RX.repeat(c, v, count, is_event)
    it.feat(n, f"repeat:{kind}:{'last' if done else 'pass' if r else 'wait'}")
    return r, done, tainted(it, n, taint)


def sequence(it, n):
    c = cell(it, n)
    it.step(n, "S-THEN-01")
    parts = X.phases(n)
    k = c.setdefault("k", 0)
    if k == len(parts):
        return 0, True, tainted(it, n)
    r, done, taint = advance(it, parts[k])
    if done:
        c["k"] = k + 1
    it.feat(n, f"then:{k}" + (":end" if done else ""))
    return r, k + 1 == len(parts) and done, tainted(it, n, taint)


def control(it, n):
    """(value, active, completed, taint) of a modified expression."""
    it.step(n, "S-CTRL-01")
    conds, taints = [], []
    for x in (n.triggered, n.until, n.during):
        if x is None:
            conds.append(None)
            continue
        v, taint = boolean(it, x)
        conds.append(v)
        taints.append(taint)
    c = cell(it, n)
    was = c.get("state", RX.FRESH)
    it.step(n, "S-CTRL-02")
    what = RX.decide(c, *conds)
    name = "triggered" if n.triggered is not None else "while" if n.during is not None else "until"
    if conds[1]:
        it.feat(n, f"until:{was}" + (":trigger" if conds[0] else ""))
    elif what == "off":
        it.feat(n, f"{name}:off:{was}")
    taint = tainted(it, n, *taints)
    if what == "off":
        return 0, False, c["state"] == RX.DONE, taint
    if what == "start":
        it.step(n, "S-CTRL-03")
        it.feat(n, f"{name}:{'restart' if was == RX.ACTIVE else 'start'}:{was}")
        reset(it, n.operand)
    else:
        it.feat(n, f"{name}:step")
    it.pc.append(it.pc[-1] | taint)                                 # the operand runs because of the conditions
    try:
        v, done, own = advance(it, n.operand)
    finally:
        it.pc.pop()
    if done:
        c["state"] = RX.DONE
        it.feat(n, f"{name}:completed")
    return v, not done, done, tainted(it, n, own)


def root(it, n):
    if isinstance(n, X.Control):
        return control(it, n)
    v, done, taint = advance(it, n)
    return v, not done, done, taint


def value(it, n):
    v, _, _, taint = root(it, n)
    return v, taint


# --- the time base

def cycle(it, n):
    now_, k = now(it), it.cycle
    taint = it.pc[-1] | {n.nid}
    it.feat(n, f"Cycle:{n.prop}" + (":startup" if k == 0 else ""))
    if n.prop in ("First", "first"):
        it.step(n, "S-FIRST-01")
        it.feat(n, f"Cycle:{n.prop}:{'yes' if k == 1 else 'no'}")
        return int(k == 1), taint
    it.step(n, "S-CYCLE-01")
    if n.prop == "Now":
        return RX.signed(now_), taint
    if n.prop == "Count":
        return k, taint
    return (RX.signed(now_ - it.clock.now(k - 1)) if k > 1 else 0), taint


def elapsed(it, n):
    v, taint = it.eval(n.start)
    if v is TD:
        return TD, taint | {n.nid}
    it.step(n, "S-ELAPSED-01")
    r = RX.elapsed(now(it), v)
    it.feat(n, "elapsed:" + ("limit" if r == RX.LIMIT else "exact"))
    return r, taint | {n.nid}


# --- statements

def signal(it, s):
    it.step(s, "S-SIGNAL-01")
    v, active, done, taint = root(it, s.value)
    taint = taint | {s.nid}
    holder = {s.name: (v, taint), "Active": (int(active), taint), "Completed": (int(done), taint)}
    it.feat(s, f"Signal:{'active' if active else 'completed' if done else 'idle'}")
    it.declare(s.name, Loc(holder, s.name))


def signal_prop(it, n):
    v, taint = it.lookup(n.name).holder[n.prop]
    it.feat(n, f"SignalProp:{n.prop}:{v}")
    return v, taint | {n.nid}


def guarded(it, s, run, taint):
    ctrl = it.pc[-1] | taint | {s.nid}
    if run:
        it.pc.append(ctrl)
        try:
            it.block(s.body)
        finally:
            it.pc.pop()
    else:
        it.skipped(s.body, (), ctrl)


def once(it, s):
    it.step(s, "S-ONCE-01")
    c = cell(it, s)
    run = "done" not in c
    c["done"] = True                                                # before the body
    it.feat(s, f"once:{'run' if run else 'skip'}")
    guarded(it, s, run, tainted(it, s))


def on(it, s):
    it.step(s, "S-ONSTMT-01")
    v, taint = boolean(it, s.event)
    kind = s.event.kind if isinstance(s.event, X.Sample) else type(s.event).__name__.lower()
    it.feat(s, f"on:{kind}:{'run' if v else 'skip'}")
    guarded(it, s, v, taint)


EVAL.update({X.Sample: sample, X.Duration: duration, X.After: after, X.Every: every, X.CycleProp: cycle,
             X.Elapsed: elapsed, X.SignalProp: signal_prop, X.Control: value, **{c: value for c in X.NODES}})
EXEC.update({X.Signal: signal, X.Once: once, X.On: on})
