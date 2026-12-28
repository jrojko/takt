"""Runtime test of tests/verify/Events.takt: E01-E06.
argv: <host:port> <project dir>"""
import sys
from mosaic_sim import Plc, find_map, settle

p = Plc(sys.argv[1], find_map(sys.argv[2]))


def eq(label, name, expected):
    actual = p.get(name)
    p.check(f"{label}: {name} = {expected}", actual == expected, actual)


p.set("G_START", False)
settle(0.3)
p.set("G_START", True)
settle(0.4)

eq("four spellings of one instance, declaration order", "G_ORDER", 1234)
eq("interface paths choose their instance; an unbound instance is silent", "G_OTHERORDER", 567)
eq("the first handler that returns true stops a consumable event", "G_OFFERED", 1)
eq("the consumable event was consumed", "G_CONSUMED", True)


def run(take_by, enabled, level, label):
    """One rising edge of Run with the given inputs, then every E02, E03 and E05 check."""
    p.set("G_RUN", False)
    p.set("G_TAKEBY", take_by)
    p.set("G_ENABLED", enabled)
    p.set("G_LEVEL", level)
    p.set_str("G_LABEL", label)
    settle(0.3)
    p.set("G_RUN", True)
    settle(0.4)
    case = f"take={take_by} enabled={int(enabled)} level={level}"

    def check(rule, name, expected):
        eq(f"{rule} [{case}]", name, expected)

    def check_str(rule, name, expected):
        actual = p.get_str(name, 12)
        p.check(f"{rule} [{case}]: {name} = {expected!r}", actual == expected, repr(actual))

    # E02: 1 before emit, 2 handler, 4 nested handler, 5 handler after it, 3 after emit; 6 between the instances
    check("E02 handlers run synchronously, also nested", "G_TRACE", 12453613)
    check("E02 the three spellings, only on the bound instance", "G_SPELLINGS", 123)
    check("E02 one call per emit, none from the other instance", "G_REPEATS", 7)

    check("E03 named arguments evaluate once in written order", "G_EVALUATED", 21)
    for name, expected in (("G_FIRST1", 10), ("G_SECOND1", 20), ("G_FIRST2", 10), ("G_SECOND2", 20)):
        check("E03 parameters by name; a handler's own copy", name, expected)
    check("E03 the first handler receives the value", "G_LEVEL1", level)
    check("E03 the second handler receives the value from emit", "G_LEVEL2", level)
    check("E03 the source was changed once", "G_LEVEL", level + 100)
    check_str("E03 the first handler receives the text", "G_LABEL1", label)
    check_str("E03 the second handler receives the text from emit", "G_LABEL2", label)
    check_str("E03 the source text was changed", "G_LABEL", "changed")
    for name, expected in (("G_FLAG", True), ("G_SMALL", -5), ("G_MID", -30000), ("G_BIG", 4000000000),
                           ("G_RATIO", 2.5), ("G_DELAY", 1500), ("G_SHADE", 6)):
        check("E03 parameter types", name, expected)
    check("E02 arguments of events without handlers are evaluated", "G_UNHEARD", 123)
    check("E05 an event bool without handlers is false", "G_UNHEARDRESULT", False)

    calls = {1: 1, 2: 12, 3: 123, 0: 123}[take_by]
    taken = take_by != 0
    check("E05 the first true stops the handlers", "G_CALLS", calls)
    check("E05 result of emit", "G_RESULT", taken)
    check("E05 emit as a statement calls the same handlers", "G_DROPPED", calls)
    check("E05 default action only when nobody took it", "G_DEFAULTS", 0 if taken else 1)
    check("E05 short-circuited emit", "G_GUARDED", enabled and taken)
    check("E05 arguments once per emit, none when short-circuited", "G_READS", 5 if enabled else 4)
    check("E05 a result does not carry over to the next emit", "G_PAIR", 11 if taken else 10)
    check("E05 another instance has its own handlers", "G_OTHERGATE", 4)


run(1, True, 5, "abc")
run(2, False, -7, "")
run(3, True, 1000, "twelve chars")
run(0, True, 0, "x")
run(0, False, 42, "abc")

p.finish()
