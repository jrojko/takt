"""Runtime test of tests/verify/Reactive.takt: R12-R21.
The waits are chosen far from every phase boundary; the PLC counts the edges itself.
argv: <host:port> <project dir>"""
import sys
import time
from mosaic_sim import Plc, find_map, settle

p = Plc(sys.argv[1], find_map(sys.argv[2]))
R = "__ROOT~"


def eq(label, name, expected):
    actual = p.get(name)
    p.check(f"{label}: {name} = {expected}", actual == expected, actual)


def edge(name):
    """A new rising edge of a command which stays true until the next call."""
    p.set(name, False)
    settle(0.3)
    p.set(name, True)


for name in ("G_GSTART", "G_GSTOP", "G_GRUN", "G_GINPUT"):
    p.set(name, False)

# on repeat(every(400ms), 3) started with the program and ends by itself
time.sleep(3.0)
eq("on repeat", R + "SENT", 3)
time.sleep(1.0)
eq("on repeat stays finished", R + "SENT", 3)
eq("nothing is activated", "G_GPULSE", False)
eq("while is false", "G_GBLINK", False)

# R12, R14, R17
edge("G_GSTART")
time.sleep(0.7)
eq("0.7 s after the edge", "G_GPULSE", True)
eq("0.7 s after the edge", "G_GCONTROLLED", True)
time.sleep(2.8)
eq("3.5 s after the edge", "G_GPULSE", False)
eq("3.5 s after the edge", "G_GCONTROLLED", True)
eq("three impulses of 300 ms", R + "BURSTRISES", 3)
eq("the burst has ended", "G_GBURST", False)
eq("one pulse", R + "PULSERISES", 1)

# R17: a restart of a running pulse makes no new edge
edge("G_GSTART")
time.sleep(0.7)
eq("restart", "G_GCONTROLLED", True)
eq("restart makes no edge", R + "CONTROLLEDRISES", 1)

# R18: until cancels, and afterwards only a new edge starts again
p.set("G_GSTOP", True)
settle(0.4)
eq("until", "G_GCONTROLLED", False)
eq("until", "G_GBURST", False)
edge("G_GSTART")
settle(0.4)
eq("an edge during until is consumed", "G_GCONTROLLED", False)
p.set("G_GSTOP", False)
settle(0.4)
eq("no start after until", "G_GCONTROLLED", False)
edge("G_GSTART")
settle(0.4)
eq("a new edge", "G_GCONTROLLED", True)
p.set("G_GSTOP", True)
settle(0.3)
p.set("G_GSTOP", False)

# R13, R19: 500 ms on, 1 s off
periodic = p.get(R + "PERIODIC")
eq("every while a false condition", R + "PERIODIC", 0)
p.set("G_GRUN", True)
time.sleep(0.2)
eq("blink starts on", "G_GBLINK", True)
time.sleep(6.0)
rises = p.get(R + "BLINKRISES")
p.check("about 4 or 5 periods of 1.5 s", rises in (4, 5), rises)
periodic = p.get(R + "PERIODIC")
p.check("about 12 periods of 500 ms", 10 <= periodic <= 13, periodic)
p.set("G_GRUN", False)
settle(0.4)
eq("while falls", "G_GBLINK", False)
periodic = p.get(R + "PERIODIC")
time.sleep(1.5)
eq("every is cancelled", R + "PERIODIC", periodic)

# R16: the output outlasts the input by 2 s, a new input cancels the tail
eq("hold without input", "G_GHELD", False)
p.set("G_GINPUT", True)
settle(0.4)
eq("hold follows the input", "G_GHELD", True)
p.set("G_GINPUT", False)
time.sleep(1.0)
eq("hold 1 s after the input", "G_GHELD", True)
p.set("G_GINPUT", True)
settle(0.3)
p.set("G_GINPUT", False)
time.sleep(1.4)
eq("the tail started again", "G_GHELD", True)
time.sleep(1.2)
eq("hold ends", "G_GHELD", False)

# R15, R20, R21: 0.9 s of two beeps, 1 s of pause, 1 s of the long beep
p.set("G_GSTOP", False)
settle(0.3)
rises = p.get(R + "SEQUENCERISES")
completions = p.get(R + "COMPLETIONS")
edge("G_GSTART")
time.sleep(1.4)
eq("in the pause", "G_GSEQUENCE", False)
eq("the pause is active", "G_GSEQUENCEACTIVE", True)
eq("the pause is not completed", "G_GSEQUENCEDONE", False)
eq("two beeps", R + "SEQUENCERISES", rises + 2)
time.sleep(1.0)
eq("the long beep", "G_GSEQUENCE", True)
time.sleep(1.6)
eq("after the sequence", "G_GSEQUENCE", False)
eq("not active", "G_GSEQUENCEACTIVE", False)
eq("completed", "G_GSEQUENCEDONE", True)
eq("one completion", R + "COMPLETIONS", completions + 1)
eq("three beeps", R + "SEQUENCERISES", rises + 3)

# a cancelled sequence is not completed
edge("G_GSTART")
time.sleep(0.4)
p.set("G_GSTOP", True)
settle(0.4)
eq("cancelled: not active", "G_GSEQUENCEACTIVE", False)
eq("cancelled: not completed", "G_GSEQUENCEDONE", False)
eq("no further completion", R + "COMPLETIONS", completions + 1)
p.set("G_GSTOP", False)

p.finish()
