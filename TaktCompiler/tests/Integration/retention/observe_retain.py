"""Records the globals of a running variant of Retain (N8). The behaviour under test is not known beforehand, so the
values are recorded and compared with the written ones, not judged. Only the controls are checks:
  the program runs, it is the expected program (retainVariant) and every ordinary global was cleared.

usage: observe_retain.py <host:port> <project_dir> <out.json> [variant number]
"""
import json
import os
import re
import struct
import sys

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), ".."))
from mosaic_sim import Plc, find_map, settle     # noqa: E402
import test_retain                               # noqa: E402

CHARACTER = re.compile(r"^(.*)\[(\d+)\]$")


def written():
    """name in the map -> the value which test_retain.py writes"""
    values = {"G_KEEP" + name: value for name, value, _ in test_retain.CELLS}
    values["G_KEEPTEXT"] = test_retain.TEXT
    return values


def read_all(p):
    """name -> (type, value, bytes as hex) of every global of the map; a string is one entry"""
    result, strings = {}, {}
    for name, (kind, byte, _) in p.map.items():
        if not name.startswith("G_"):
            continue
        if kind == "STRING":
            match = CHARACTER.match(name)
            if match:
                strings.setdefault(match.group(1), []).append(byte)
            continue
        if kind != "BOOL" and kind not in p._FMT:
            continue                                # the header row of a structure; its members have their own rows
        if any(other.startswith(name + "[0]") for other in p.map):
            continue                                # the header row of an array; its elements have their own rows
        zone = p._zone(name)
        size = 1 if kind == "BOOL" else struct.calcsize(p._FMT[kind])
        raw = p.c.read(zone, byte, size)
        result[name] = (kind, p.get(name), None if kind == "BOOL" else raw.hex())
    for name, bytes_ in strings.items():
        capacity = len(bytes_) - 1
        raw = p.c.read(p._zone(name + "[0]"), min(bytes_), len(bytes_))
        result[name] = (f"STRING[{capacity}]", p.get_str(name, capacity), raw.hex())
    return dict(sorted(result.items()))


def main():
    if len(sys.argv) not in (4, 5):
        sys.exit(__doc__)
    endpoint, project_dir, out = sys.argv[1:4]
    p = Plc(endpoint, find_map(project_dir))
    cycles = p.get("__ROOT~CYCLES")
    settle()
    later = p.get("__ROOT~CYCLES")
    p.check("program runs", later > cycles, (cycles, later))
    if len(sys.argv) == 5:
        number = p.get("G_RETAINVARIANT")
        p.check("the expected program runs", number == int(sys.argv[4]), number)

    values = read_all(p)
    plain = {n: v for n, (_, v, _) in values.items() if n.startswith("G_PLAIN")}
    p.check(f"the {len(plain)} ordinary globals were cleared", plain and not any(plain.values()),
            {n: v for n, v in plain.items() if v})

    expected = written()
    for name, (kind, value, raw) in values.items():
        if name.startswith("G_PLAIN") or name == "G_RETAINVARIANT":
            continue
        if name in expected and type(value) is type(expected[name]) and value == expected[name]:
            verdict = "written value"
        elif not value and (raw is None or not raw.strip("0")):
            verdict = "zero"
        else:
            verdict = "other"
        note = f"  written {expected[name]!r}" if name in expected else "  not written"
        print(f"OBS {name:28} {kind:10} {verdict:13} {value!r}{'' if raw is None else '  [' + raw + ']'}{note}")
    with open(out, "w", encoding="utf-8") as f:
        json.dump(values, f, ensure_ascii=False, indent=1)
    p.finish()


if __name__ == "__main__":
    main()
