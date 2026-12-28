"""Runtime test of tests/verify/Aggregates.takt: bulk calls (A02, A03), aggregates (A04-A08), 'empty:' (A20) and
reactive operators over an aggregate (A18). One rising edge of G_STEP is one evaluation; the expected values come from
a reference model. The timed part (A18 with after and every) is checked with wide bounds.
argv: <host:port> <project dir>"""
import sys
import time

from mosaic_sim import Plc, find_map, settle

p = Plc(sys.argv[1], find_map(sys.argv[2]))
LATE = 100      # ms: an event is seen at most this late after its moment


def digits(ids):
    result = 0
    for number in ids:
        result = result * 10 + number
    return result


def short_any(items):
    """(result, ids of the evaluated elements) of 'any' over (id, state) pairs."""
    seen = []
    for number, state in items:
        seen.append(number)
        if state:
            return True, digits(seen)
    return False, digits(seen)


def short_all(items):
    seen = []
    for number, state in items:
        seen.append(number)
        if not state:
            return False, digits(seen)
    return True, digits(seen)


class Model:
    def __init__(self):
        self.last = {}
        self.counts = {"RISEANY": 0, "FALLANY": 0, "COUNTCHANGES": 0, "LAZYRISES": 0, "LEFTRISES": 0, "RIGHTRISES": 0}
        self.steps = 0

    def rising(self, place, value):
        result = place in self.last and not self.last[place] and value
        self.last[place] = value
        return result

    def falling(self, place, value):
        result = place in self.last and self.last[place] and not value
        self.last[place] = value
        return result

    def changed(self, place, value):
        result = place in self.last and self.last[place] != value
        self.last[place] = value
        return result

    def prev(self, place, value):
        before = self.last.get(place, value)
        self.last[place] = value
        return before

    def step(self, s, v, a, fallback, bound, pick):
        m = {}
        ids = [1, 2, 3]
        lamps = list(zip(ids, s))
        n = self.steps
        self.steps += 1
        m["STEPS"] = self.steps
        # A02: ids in the order of the calls
        m.update(BULKOWNED=123, BULKMIXED=3143, BULKSLICE=23, BULKNOTHING=0, TOUCHES2=2, TOUCHES4=4)
        # A03: written order, every argument once, captured before the first call and also for an empty array
        m.update(FIRSTLEVELCALLS=1, ARGUMENTORDER=12, LABEL0="text", LABEL1="text", LABEL2="text",
                 SOURCEAFTER="changed", LEVELSUM=21, MIXEDARGUMENTCALLS=1, SLICELEVELS=n + 20,
                 EMPTYLEVELCALLS=1, EMPTYORDER=12021)
        # A04, A05
        m["ANYON"], m["ANYTRACE"] = short_any(lamps)
        m["ALLON"], m["ALLTRACE"] = short_all(lamps)
        found, m["NONETRACE"] = short_any(lamps)
        m["NONEON"] = not found
        m["COUNTON"], m["COUNTTRACE"] = sum(s), 123
        mixed = [(3, s[2]), (1, s[0]), (4, False), (3, s[2])]
        m["MIXEDANY"], m["MIXEDANYTRACE"] = short_any(mixed)
        m["MIXEDALL"], m["MIXEDALLTRACE"] = short_all(mixed)
        m["MIXEDCOUNT"], m["MIXEDCOUNTTRACE"] = sum(state for _, state in mixed), 3143
        m.update(EMPTYANY=False, EMPTYALL=True, EMPTYNONE=True, EMPTYCOUNT=0, EMPTYTRACE=0)
        # A06
        m.update(SUM=sum(v), MIN=min(v), MAX=max(v), AVG=sum(v) / 3.0, METHODSUM=sum(v), METHODTRACE=123,
                 MINTRACE=123)
        # A07
        m.update(MEMBERSUM=sum(v), MEMBERANY=any(s), MEMBERMAX=max(v), GRIDSUM=21, GRIDMAX=6, GRIDODD=3,
                 PROPERTYSUM=2 * sum(v), PROPERTYTRACE=123)
        m["PROPERTYANY"], m["PROPERTYANYTRACE"] = short_any(list(zip(ids, [x > 10 for x in v])))
        # A08
        m.update(POWER=sum(x * y for x, y in zip(v, a)), BELOW=sum(x < bound for x in v),
                 ANYABOVE=any(x > bound for x in v), ALLABOVE=all(x > bound for x in v),
                 CHOSEN=sum(x if on else y for on, x, y in zip(s, v, a)),
                 SHORTCOUNT=sum(on and x > bound for on, x in zip(s, v)),
                 SHORTTRACE=digits([i for i, on in lamps if on]), SHORTBOUNDS=sum(s),
                 ABOVECOUNT=sum(x > bound for x in v), EMPTYABOVE=False, EXPECTEDCALLS=2,
                 PICKEDSUM=(6, 600)[pick], PICKEDCALLS=1, SHAREDPOWER=(60, 1200)[pick], SHAREDCALLS=1)
        # A20
        m.update(EMPTYSUM=0, EMPTYMIN=fallback, EMPTYMAX=fallback + 1, EMPTYAVG=fallback + 0.5, EMPTYFALLBACKS=3,
                 FULLMIN=min(v), FULLMAX=max(v), FULLAVG=sum(v) / 3.0, FULLFALLBACKS=0, FIXEDMIN=min(v),
                 FIXEDFALLBACKS=0)
        # A18
        c = self.counts
        c["RISEANY"] += self.rising("riseany", any(s))
        c["FALLANY"] += self.falling("fallany", any(s))
        c["COUNTCHANGES"] += self.changed("count", sum(s))
        m["ROSEALL"] = self.rising("roseall", all(s))
        m["PREVCOUNT"] = self.prev("prevcount", sum(s))
        m["SUMCHANGED"] = self.changed("sum", sum(v))
        c["LAZYRISES"] += self.rising("lazy", any(s))
        m["LAZYTRACE"] = m["ANYTRACE"]
        c["LEFTRISES"] += self.rising("left", s[0])
        c["RIGHTRISES"] += self.rising("right", s[1] or s[2])
        m.update(c)
        return m


F, T = False, True
# (states, volts, amps, fallback, bound, rack)
STEPS = [
    ((F, F, F), (-5, 2, 9), (3, 4, 5), 100, 0, 0),     # first samples of the detectors
    ((F, T, T), (-5, 2, 9), (3, 4, 5), 100, 0, 1),     # the states of the verification scenario
    ((T, T, T), (-5, 2, 9), (3, 4, 5), -7, 9, 0),      # a further element does not raise 'rising(any)' again
    ((T, F, T), (12, 11, 30), (1, 1, 1), 0, 10, 1),
    ((F, F, T), (12, 11, 30), (1, 1, 1), 0, 11, 0),
    ((F, F, F), (0, 0, 0), (0, 0, 0), 5, -1, 1),       # falling edge
    ((T, F, F), (20, -20, 7), (-2, 3, 100), 5, 6, 0),
    ((T, F, F), (7, -20, 20), (100, 3, -2), 5, 20, 0),  # the same sum and count, other elements
    ((F, T, F), (-1, -2, -3), (-4, -5, -6), 1, -2, 1),  # the same count, another element
    ((T, T, T), (100, 200, 300), (7, 8, 9), 42, 150, 0),
    ((F, F, F), (3, 3, 3), (2, 2, 2), 3, 3, 1),
]

p.set("G_STEP", False)
p.set("G_TIMEDON", False)
settle(0.5)
p.check("no step before the first edge", p.get("G_STEPS") == 0, p.get("G_STEPS"))
model = Model()

for number, (s, v, a, fallback, bound, pick) in enumerate(STEPS, 1):
    p.set("G_STEP", False)
    for i in range(3):
        p.set(f"G_S{i}", s[i])
        p.set(f"G_V{i}", v[i])
        p.set(f"G_A{i}", a[i])
    p.set("G_FALLBACK", fallback)
    p.set("G_BOUND", bound)
    p.set("G_PICK", pick)
    settle(0.3)
    p.set("G_STEP", True)
    deadline = time.time() + 3.0
    while p.get("G_STEPS") < number and time.time() < deadline:
        settle(0.1)
    settle(0.2)
    case = f"step {number}: S={tuple(int(x) for x in s)} V={v}"
    for name, expected in model.step(s, v, a, fallback, bound, pick).items():
        actual = p.get_str("G_" + name, 12) if isinstance(expected, str) else p.get("G_" + name)
        p.check(f"{name} [{case}] = {expected!r}", actual == expected, repr(actual))


# A18 with timers: 'after' over 'all' and 'every' publishing a sum
def get(name):
    return p.get("G_" + name)


def switch(value, seconds):
    p.set("G_TIMEDON", value)
    time.sleep(seconds)


p.check("after(all): nothing while false", get("HELDHITS") == 0, get("HELDHITS"))
switch(True, 0.2)
p.check("after(all): nothing before the interval", get("HELDHITS") == 0, get("HELDHITS"))
time.sleep(0.9)
p.check("after(all): one impulse", get("HELDHITS") == 1, get("HELDHITS"))
at = get("HELDAT")
p.check(f"after(all): after 500..{500 + LATE} ms", 500 <= at <= 500 + LATE, at)
time.sleep(0.8)
p.check("after(all): no second impulse while true", get("HELDHITS") == 1, get("HELDHITS"))
switch(False, 0.3)
switch(True, 1.0)
p.check("after(all): rearmed by false", get("HELDHITS") == 2, get("HELDHITS"))
switch(False, 0.2)

clock, periods = p.get_many("G_SNAPCLOCK", "G_PERIODS")
p.check(f"every(200ms) at {clock} ms", clock // 200 - 1 <= periods <= clock // 200, periods)
# the volts are copied into the meters by Compute() only
for number, v in enumerate(((1, 2, 3), (40, 50, 60)), len(STEPS) + 1):
    p.set("G_STEP", False)
    for i in range(3):
        p.set(f"G_V{i}", v[i])
    settle(0.3)
    p.set("G_STEP", True)
    settle(0.7)
    p.check(f"every(200ms) publishes the current sum {sum(v)}", get("PUBLISHED") == sum(v), get("PUBLISHED"))

p.finish()
