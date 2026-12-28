"""Retention of `global retain` (L12): tests/verify/Retain.takt.

usage: test_retain.py <host:port> <project_dir> write|kept|cleared

The script does not restart the PLC. Run `write`, restart the simulator or PLC in the way under test (on the F2
simulator halt first: a restart sent in RUN reinitialises nothing, docs/mosaicl-and-simulator.md 3.7), then run
  kept     when the retained zone has to survive (warm restart, power failure),
  cleared  when it has to be cleared (cold restart).
In both the plain twins have to be zero. That is the control: if they survive, nothing was restarted and the phase
proves nothing.
"""
import sys

from mosaic_sim import Plc, find_map, settle

# (suffix of the global name, written value, value after clearing)
SCALARS = [
    ("INT", -123456789, 0),
    ("FLAG", True, False),
    ("FLOAT", 1234.5, 0.0),
    ("TIME", 3_600_123, 0),
]
ELEMENTS = [(f"ARRAY[{i}]", 1000 + i, 0) for i in range(4)]
# bits on both sides of the byte boundary
ELEMENTS += [(f"BITS[{i}]", i in (0, 7, 8), False) for i in range(10)]
MEMBERS = [("SAMPLE~COUNT", 77, 0), ("SAMPLE~FLAG", True, False), ("SAMPLE~ELAPSED", 1500, 0)]
for i in range(2):
    MEMBERS += [
        (f"SAMPLES[{i}]~COUNT", 500 + i, 0),
        (f"SAMPLES[{i}]~FLAG", i == 1, False),
        (f"SAMPLES[{i}]~ELAPSED", 2500 + i, 0),
    ]
CELLS = SCALARS + ELEMENTS + MEMBERS
TEXT = "Žluťoučký kůň"


def main():
    if len(sys.argv) != 4 or sys.argv[3] not in ("write", "kept", "cleared"):
        sys.exit(__doc__)
    endpoint, project_dir, phase = sys.argv[1:]
    p = Plc(endpoint, find_map(project_dir))

    if phase == "write":
        for prefix in ("G_KEEP", "G_PLAIN"):
            for name, value, _ in CELLS:
                p.set(prefix + name, value)
            p.set_str(prefix + "TEXT", TEXT)
        settle()

    for prefix, survives in (("G_KEEP", phase != "cleared"), ("G_PLAIN", phase == "write")):
        for name, value, zero in CELLS:
            expected = value if survives else zero
            actual = p.get(prefix + name)
            p.check(f"{phase}: {prefix}{name}", actual == expected, (expected, actual))
        expected = TEXT if survives else ""
        actual = p.get_str(prefix + "TEXT", 16)
        p.check(f"{phase}: {prefix}TEXT", actual == expected, (expected, actual))

    cycles = p.get("__ROOT~CYCLES")
    settle()
    later = p.get("__ROOT~CYCLES")
    p.check(f"{phase}: program runs", later > cycles, (cycles, later))
    p.finish()


if __name__ == "__main__":
    main()
