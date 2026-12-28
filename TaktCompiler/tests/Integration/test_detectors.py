"""Runtime test of tests/verify/Detectors.takt: R01, R02, R03, R07.
One rising edge of G_STEP is one sample of every detector; the expected values come from a reference model.
argv: <host:port> <project dir>"""
import math
import sys
import time
from mosaic_sim import Plc, find_map, settle

p = Plc(sys.argv[1], find_map(sys.argv[2]))


class Model:
    """The rules of the detectors: every place keeps the sample of its last evaluation."""

    def __init__(self):
        self.last = {}
        self.out = {"METER1": 0, "MOVED1": False, "GATEDONCE": 0, "VISITS1": 0, "ROSEHITS": 0, "FELLHITS": 0,
                    "CHANGEDHITS": 0, "ONCESTEP": 1}
        self.steps = 0

    def prev(self, place, value):
        before = self.last.get(place, value)
        self.last[place] = value
        return before

    def changed(self, place, value):
        result = place in self.last and self.last[place] != value    # '!=' of the type: NaN differs from NaN
        self.last[place] = value
        return result

    def rising(self, place, value):
        result = place in self.last and not self.last[place] and value
        self.last[place] = value
        return result

    def falling(self, place, value):
        result = place in self.last and self.last[place] and not value
        self.last[place] = value
        return result

    def step(self, a, b, x, word, gate):
        m = self.out
        self.steps += 1
        mode = (a + 9) % 3
        m["PREVA"] = self.prev("a", a)
        m["PREVX"] = self.prev("x", x)
        m["PREVWORD"] = self.prev("word", word)
        m["PREVB"] = self.prev("b", b)
        m["PREVMODE"] = self.prev("mode", mode)
        m["UP"] = a > self.prev("up", a)

        m["ROSE"] = self.rising("rose", b)
        m["FELL"] = self.falling("fell", b)
        m["ROSEHITS"] += self.rising("onrise", b)
        m["FELLHITS"] += self.falling("onfall", b)

        m["CHANGEDA"] = self.changed("ca", a)
        m["CHANGEDB"] = self.changed("cb", b)
        m["CHANGEDX"] = self.changed("cx", x)
        m["CHANGEDWORD"] = self.changed("cword", word)
        m["CHANGEDMODE"] = self.changed("cmode", mode)
        m["CHANGEDHITS"] += self.changed("onchange", a)

        m["GATEDPREV"], m["GATEDROSE"], m["GATEDCHANGED"] = -999, False, False
        if gate:
            m["GATEDPREV"] = self.prev("gp", a)
            m["GATEDROSE"] = self.rising("gr", b)
            m["GATEDCHANGED"] = self.changed("gc", a)
        m["ANDROSE"] = bool(gate and self.rising("and", b))
        m["ORROSE"] = True if gate else self.rising("or", b)

        m["TRACE"] = 123
        m["SEENPREV"] = self.prev("sp", a)
        m["SEENCHANGED"] = self.changed("sc", a)
        m["SEENROSE"] = self.rising("sr", b)

        for i in range(3):
            m[f"LOOP{i}"] = self.prev("loop", a * 10 + i)

        m["METER0"] = self.prev("m0", a)
        m["MOVED0"] = self.changed("mm0", a)
        if gate:
            m["METER1"] = self.prev("m1", a * 2)
            m["MOVED1"] = self.changed("mm1", a * 2)
            if "gatedonce" not in self.last:
                self.last["gatedonce"] = True
                m["GATEDONCE"] = 100 + a
            m["VISITS1"] = 1

        m["ONCE"] = 1
        m["ONCESECOND"] = 1
        m["LOOPONCE"] = 1
        m["PASSES"] = 3 * self.steps
        m["EARLYENTERED"] = 1
        m["EARLYAFTER"] = self.steps - 1
        m["VISITS0"] = 1
        m["STEPS"] = self.steps
        return m


nan, inf = math.nan, math.inf
# (A, B, X, Word, Gate)
STEPS = [
    (5, True, 1.5, "alpha", False),      # first samples: rising and changed are false, prev gives the current value
    (5, True, 1.5, "alpha", False),      # nothing changes
    (7, False, 2.25, "Alpha", False),    # falling edge, case differs
    (7, True, nan, "Alpha", True),       # first sample of the gated places
    (6, True, nan, "", True),            # NaN differs from NaN
    (6, False, 0.0, "", False),          # gate closed: the gated places keep their samples
    (-9, True, -0.0, "a", False),        # -0.0 equals 0.0
    (-9, False, inf, "a b", True),       # the gated places compare with the samples of step 5
    (9, False, inf, "a b c d e f", True),
    (0, True, -inf, "a b c d e f", True),
    (0, True, 2.25, "x", False),
    (1, False, 2.25, "x", True),
    (1, True, 2.25, "x", True),
    (-3, True, 3.5, "last", False),
]


def same(actual, expected):
    if isinstance(expected, float) and math.isnan(expected):
        return isinstance(actual, float) and math.isnan(actual)
    return actual == expected


model = Model()
previous_x = 0.0
p.set("G_STEP", False)
settle(0.5)
p.check("no step before the first edge", p.get("G_STEPS") == 0, p.get("G_STEPS"))

for number, (a, b, x, word, gate) in enumerate(STEPS, 1):
    p.set("G_STEP", False)
    p.set("G_A", a)
    p.set("G_B", b)
    p.set("G_X", x)
    p.set_str("G_WORD", word)
    p.set("G_GATE", gate)
    settle(0.3)
    p.set("G_STEP", True)
    deadline = time.time() + 3.0
    while p.get("G_STEPS") < number and time.time() < deadline:
        settle(0.1)
    settle(0.2)
    case = f"step {number}: A={a} B={b} X={x} word={word!r} gate={gate}"
    for name, expected in model.step(a, b, x, word, gate).items():
        actual = p.get_str("G_" + name, 12) if isinstance(expected, str) else p.get("G_" + name)
        p.check(f"{name} [{case}] = {expected!r}", same(actual, expected), repr(actual),
                nan_compare=name == "CHANGEDX" and (math.isnan(x) or math.isnan(previous_x)))
    previous_x = x

p.finish()
