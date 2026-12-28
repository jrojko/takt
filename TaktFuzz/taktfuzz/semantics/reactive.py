"""State machines of the reactive constructs, written from the specification.

`cell` is the hidden state of one occurrence in one instance: an empty dict is the fresh state. `now` is the value of
Cycle.Now in milliseconds (a 32-bit counter). A machine changes the cell and returns its result for one evaluation.
"""
DOC = "TaktCompiler/docs/language-constructs/cycle-and-reactivity.md"
RULES_DOC = "TaktCompiler/docs/language-constructs/reactivity-rules.md"
REF = "docs-web/src/content/docs/reference"

RULES = {
    "S-RX-STATE": (f"{DOC}#Common model of implicit", "every occurrence has its own state in every instance; only a reached "
                                             "evaluation changes it, a repeated one shares it"),
    "S-EDGE-01": (f"{DOC}#R02", "rising: false -> true, falling: true -> false; the first sample gives false"),
    "S-CHANGED-01": (f"{DOC}#R03", "changed: the operand != its previous sample; the first sample gives false"),
    "S-PREV-01": (f"{DOC}#R01", "prev: the previous sample, at the first evaluation the current one"),
    "S-DUR-01": (f"{DOC}#R04", "duration: the first true starts at zero, false gives zero and resets, the result stops "
                               "at 2147483647ms"),
    "S-AFTER-01": (f"{DOC}#R05", "after: true once, at the first evaluation with the whole interval elapsed since the "
                                 "first true; an observed false arms it again"),
    "S-EVERY-01": (f"{DOC}#R06", "every: starts at the first evaluation; one pulse per evaluation also after several "
                                 "missed periods, the original phase is kept"),
    "S-ONCE-01": (f"{DOC}#R07", "once: the block runs when it is reached for the first time"),
    "S-ONSTMT-01": (f"{REF}/cyklus-a-reaktivita.md", "on event stmt: runs the statement when the detector gives true"),
    "S-PHASE-01": (f"{DOC}#R09", "startup runs before the first cycle; cycleStart, the cyclic methods and cycleEnd run "
                                 "in this order in every cycle"),
    "S-FIRST-01": (f"{DOC}#R10", "firstCycle() and Cycle.First are true in the whole first cycle, not in startup"),
    "S-CYCLE-01": (f"{DOC}#R22", "Cycle.Now is constant in a cycle; Delta is the time between the starts of two cycles, "
                                 "0 in the first; Count is 1 in the first cycle; both are 0 in startup"),
    "S-ELAPSED-01": (f"{DOC}#R23", "elapsed: Cycle.Now - start as an unsigned 32-bit difference, at most 2147483647ms"),
    "S-PULSE-01": (f"{RULES_DOC}#P9", "pulse: true from the activation; false and completed at the first evaluation "
                                      "with the interval elapsed"),
    "S-DELAY-01": (f"{RULES_DOC}#P9", "delay: false, completed at the first evaluation with the interval elapsed"),
    "S-BLINK-01": (f"{RULES_DOC}#P8", "blink: starts true, at most one change of the phase per evaluation, the next "
                                      "phase is measured from it"),
    "S-HOLD-01": (f"{RULES_DOC}#P9", "hold: true with the input and for the interval after the evaluation that first "
                                     "sees it false; a new true cancels the tail"),
    "S-REPEAT-01": (f"{RULES_DOC}#P10", "repeat of an event: the first N events pass, it completes with the N-th; N = 0 "
                                        "completes at once and does not evaluate the source"),
    "S-REPEAT-02": (f"{RULES_DOC}#P10", "repeat of a level: a true at the first sample counts; it completes at the first "
                                        "false after the N-th pulse"),
    "S-THEN-01": (f"{RULES_DOC}#P11", "then: only the current phase runs; the next one starts in the next evaluation"),
    "S-CTRL-01": (f"{RULES_DOC}#P6", "the conditions of the modifiers are evaluated once each, always, in the order "
                                     "of writing"),
    "S-CTRL-02": (f"{RULES_DOC}#P6", "until > while false > activation > step > completion"),
    "S-CTRL-03": (f"{RULES_DOC}#P4", "an activation resets all state written inside the operand and makes its first "
                                     "step in the same evaluation"),
    "S-SIGNAL-01": (f"{DOC}#R21", "signal: one step at the declaration; Active and Completed are snapshots of it"),
}

LIMIT = 2147483647
FRESH, ACTIVE, DONE, CANCELLED = "fresh", "active", "done", "cancelled"


def since(now, start):
    return (now - start) % 2**32


def elapsed(now, start):
    return min(since(now, start), LIMIT)


def signed(ms):
    """The counter as a value of type time."""
    return (ms + 2**31) % 2**32 - 2**31


def edge(cell, kind, v):
    old = cell.get("v", v)
    cell["v"] = v
    return int(bool(v) and not old) if kind == "rising" else int(bool(old) and not v)


def duration(cell, now, c):
    if not c:
        cell.clear()
        return 0
    if "start" not in cell:
        cell["start"] = now
    if not cell.get("full"):
        cell["full"] = since(now, cell["start"]) >= LIMIT
    return LIMIT if cell["full"] else since(now, cell["start"])


def after(cell, now, c, t):
    if not c:
        cell.clear()
        return 0
    if "start" not in cell:
        cell["start"] = now
        return 0
    if not cell.get("fired") and since(now, cell["start"]) >= t:
        cell["fired"] = True
        return 1
    return 0


def every(cell, now, t):
    if "start" not in cell:
        cell["start"] = now
        return 0
    n = since(now, cell["start"]) // t
    cell["start"] = (cell["start"] + n * t) % 2**32
    return int(n > 0)


def timed(cell, now, t, value):
    """pulse (value 1) and delay (value 0): (value, completed)"""
    if "start" not in cell:
        cell["start"] = now
    elif cell.get("done") or since(now, cell["start"]) >= t:
        cell["done"] = True
    return (0, True) if cell.get("done") else (value, False)


def blink(cell, now, on, off):
    if "start" not in cell:
        cell["start"], cell["on"] = now, 1
    elif since(now, cell["start"]) >= (on if cell["on"] else off):
        cell["start"], cell["on"] = now, 1 - cell["on"]
    return cell["on"], False


def hold(cell, now, v, t):
    if v:
        cell["v"], cell["tail"] = 1, None
        return 1, False
    if cell.get("v"):
        cell["v"], cell["tail"] = 0, now
        return 1, False
    if cell.get("tail") is not None and since(now, cell["tail"]) >= t:
        cell["tail"] = None
    return int(cell.get("tail") is not None), False


def repeat(cell, v, n, is_event):
    """One sample v of the source of repeat(source, n), n > 0."""
    if is_event:
        cell["n"] = cell.get("n", 0) + v
        cell["done"] = cell["n"] == n
        return v, cell["done"]
    if v and not cell.get("v"):
        cell["n"] = cell.get("n", 0) + 1
    cell["v"] = v
    cell["done"] = not v and cell.get("n", 0) == n
    return v, cell["done"]


def decide(cell, trigger, until, during):
    """The decision before the step (S-CTRL-02): "off", "start" or "step". A missing modifier is None."""
    state = cell.setdefault("state", FRESH)
    rise = during is not None and during and not cell.get("while")
    if during is not None:
        cell["while"] = during
    if until or during is not None and not during:
        if state != DONE:
            cell["state"] = CANCELLED
        return "off"
    if trigger or rise or trigger is None and during is None and state == FRESH:
        cell["state"] = ACTIVE
        return "start"
    return "step" if state == ACTIVE else "off"
