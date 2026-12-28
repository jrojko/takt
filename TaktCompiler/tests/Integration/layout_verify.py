"""Layout check after the Mosaic compile (D-075).

takt writes <name>.layout.json: the memory layout its rule expects (members in declaration order without alignment, BOOLs sharing a
byte, ...) for every published root of the ST mirror and for the sample instance of every Takt struct whose member offsets became
constants (project option constantOffsets). This script compares it with the .map that Mosaic (MosaicL for F2, the GUI for K) made.
Any difference means the program must not be loaded: constant offsets would read and write the wrong bytes.

With the shared web / Home Assistant export (D-089) the manifest also has "export": the root TaktExport with its segments. The gate
then checks that the root is one contiguous block of the expected size, that every segment header (marker, length, tag 01 02, inner
length) lies directly before its data, that the segments follow each other without a gap, that both lengths are data + 4 and that
every property lies at its offset. A web page reads a segment by the address of its header and the length from the header: a header
that is not directly in front of its data would make the web server return other bytes.

With strategy full (D-091) the export also has "instances": the block of every full declaration (the instance, or a whole
component array) inside its segment, an ARRAY OF BYTE in ST, and the static layout instance of its type (kind "instance" in
"objects", every member of it checked like a struct). The gate then checks that each block lies at its offset inside the data of its
segment, that the layout instance occupies exactly the instance size of the block, and that every property stored inside a block lies at
block + element x size + the offset its member has in the layout instance (the map lists the members only there; all instances of a
type share one layout).

With the command channel (D-090) the manifest has "commands": the root TaktCommand with one mailbox per client. The gate checks
that the root is one contiguous block, that the mailboxes follow each other and that every member lies at its offset: Home
Assistant writes rev ... seq of its mailbox in one EPSNET request, the web page names the members by their addresses.

usage: layout_verify.py <name.layout.json> <name.map>      exit code 0 = same, 1 = different, 2 = input missing
"""
import json
import os
import re
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from mosaic_sim import parse_map  # noqa: E402

sys.stdout.reconfigure(errors="backslashreplace")


def verify(layout_path, map_path):
    manifest = json.load(open(layout_path, encoding="utf-8-sig"))
    symbols = parse_map(map_path)
    bounds = extents(map_path)
    problems = []
    checked = 0
    for obj in manifest["objects"]:
        name = obj["name"].upper()
        cells = obj["cells"]
        if not cells:
            continue

        def find(cell):
            full = (name + cell[0]).upper()
            return symbols.get(full) or symbols.get(full + "[0]")   # a string is listed by its characters

        first = find(cells[0])
        if first is None:
            problems.append(f"{obj['kind']} {name}: {cells[0][0] or '(root)'} is not in the map")
            continue
        base = first[1] - cells[0][1]
        if obj["kind"] == "struct":
            if name not in bounds:
                problems.append(f"struct {name}: missing map extent")
                continue
            base, last = bounds[name]
        for cell, byte, bit in cells:
            found = find((cell, byte, bit))
            checked += 1
            if found is None:
                problems.append(f"{obj['kind']} {name}{cell}: not in the map")
                continue
            if obj["kind"] == "struct" and not base <= found[1] <= last:
                problems.append(f"struct {name}{cell}: outside map extent")
            if found[1] - base != byte or found[2] != bit:
                problems.append(f"{obj['kind']} {name}{cell}: expected byte {byte} bit {bit}, the map has byte {found[1] - base} bit {found[2]}")
    return checked, problems


_EXTENT = re.compile(r"^R\s+(?P<first>\d+)\s*:\s*(?P<last>\d+)\s*=\s*\w+\s+(?P<name>[\w~]+)")


def extents(map_path):
    """name of a global (upper case) -> (first byte, last byte) from the header rows of the map (R first : last = TYPE NAME)."""
    result = {}
    with open(map_path, encoding="cp1250", errors="replace") as f:
        for line in f:
            m = _EXTENT.match(line)
            if m:
                result[m.group("name").upper()] = (int(m.group("first")), int(m.group("last")))
    return result


def verify_export(export, symbols, blocks):
    """D-089: the export root, its segment headers, lengths and properties against the map. Returns (checks, problems)."""
    problems = []
    checks = 0
    root = export["root"].upper()
    header = export["headerSize"]
    segments = export["segments"]

    # the manifest itself: segments one after another, lengths = data + 4, the root ends with the last segment
    position = 0
    for s in segments:
        checks += 1
        if s["offset"] != position:
            problems.append(f"export {s['name']}: header at {s['offset']}, expected {position} (segments must follow each other)")
        if s["dataOffset"] != s["offset"] + header:
            problems.append(f"export {s['name']}: data at {s['dataOffset']}, not directly after the header at {s['offset']}")
        if s["length"] != s["dataLength"] + 4:
            problems.append(f"export {s['name']}: length {s['length']} is not data {s['dataLength']} + 4")
        position = s["dataOffset"] + s["dataLength"]
    if position != export["size"]:
        problems.append(f"export: the segments end at {position}, the root has {export['size']} bytes")

    first = symbols.get(f"{root}~{segments[0]['name'].upper()}~MARK") if segments else None
    if first is None:
        problems.append(f"export: {root} is not in the map")
        return checks, problems
    base = first[1] - segments[0]["offset"]
    extent = blocks.get(root)
    checks += 1
    if extent is None:
        problems.append(f"export: the map has no extent of {root}")
    elif extent[0] != base or extent[1] - extent[0] + 1 != export["size"]:
        problems.append(f"export: {root} occupies bytes {extent[0]}..{extent[1]}, expected {base}..{base + export['size'] - 1} (one contiguous block)")

    for s in segments:
        name = s["name"].upper()
        for member, offset in (("MARK", 0), ("LEN", 2), ("TAG", 4), ("ILEN", 6)):
            checks += 1
            found = symbols.get(f"{root}~{name}~{member}")
            if found is None:
                problems.append(f"export {s['name']}: header member {member.lower()} is not in the map")
            elif found[1] - base != s["offset"] + offset:
                problems.append(f"export {s['name']}: {member.lower()} at byte {found[1] - base}, expected {s['offset'] + offset}")

    by_segment = {s["name"]: s for s in segments}

    def symbol(cell):
        name = cell.replace(".", "~").upper()
        return symbols.get(name) or symbols.get(name + "[0]")   # an ARRAY OF BYTE may be listed by its first element

    blocks_by_cell = {}
    for i in export.get("instances", []):
        checks += 1
        s = by_segment[i["segment"]]
        blocks_by_cell[i["cell"]] = i
        if i["size"] != i["elementSize"] * i["count"] or len(i["elements"]) != i["count"]:
            problems.append(f"export instance {i['instance']}: size {i['size']} is not {i['count']} x {i['elementSize']} or the elements do not match")
        if not (0 <= i["offset"] and i["offset"] + i["size"] <= s["dataLength"]):
            problems.append(f"export instance {i['instance']}: bytes {i['offset']}..{i['offset'] + i['size'] - 1} are outside the {s['dataLength']} data bytes of '{s['name']}'")
        found = symbol(i["cell"])
        if found is None:
            problems.append(f"export instance {i['instance']}: block {i['cell']} is not in the map")
        elif found[1] - base - s["dataOffset"] != i["offset"]:
            problems.append(f"export instance {i['instance']}: block at data byte {found[1] - base - s['dataOffset']}, expected {i['offset']}")
        layout = blocks.get(i["layout"].upper())
        checks += 1
        if layout is None:
            problems.append(f"export instance {i['instance']}: the map has no extent of the layout instance {i['layout']}")
        elif layout[1] - layout[0] + 1 != i["elementSize"]:
            problems.append(f"export instance {i['instance']}: the type {i['type']} has {layout[1] - layout[0] + 1} bytes in the map, the block assumes {i['elementSize']}")

    for r in export["properties"]:
        checks += 1
        s = by_segment[r["segment"]]
        kind = r["type"]
        width = int(kind[7:-1]) + 1 if kind.startswith("STRING[") else 1

        def find_property(name):
            if not kind.startswith("STRING["):
                return symbols.get(name)
            first = symbols.get(f"{name}[0]")
            if first is None or any(symbols.get(f"{name}[{i}]") != ("STRING", first[1] + i, None) for i in range(width)):
                return None
            return first

        if r.get("member") is not None:
            # D-091: a stored field inside a full block: member offset from the layout instance, position from the block
            block = blocks_by_cell.get(r["cell"])
            if block is None:
                problems.append(f"export property {r['instance']}.{r['property']}: no block {r['cell']}")
                continue
            layout = blocks.get(block["layout"].upper())
            member = find_property((block["layout"] + r["member"]).upper())
            if layout is None or member is None:
                problems.append(f"export property {r['instance']}.{r['property']}: member {block['layout']}{r['member']} is not in the map")
                continue
            if member[1] - layout[0] != r["memberOffset"] or member[2] != r["bit"]:
                problems.append(f"export property {r['instance']}.{r['property']}: member at byte {member[1] - layout[0]} bit {member[2]} of {block['type']}, expected {r['memberOffset']} bit {r['bit']}")
            expected = block["offset"] + (r["element"] or 0) * block["elementSize"] + r["memberOffset"]
            if r["offset"] != expected:
                problems.append(f"export property {r['instance']}.{r['property']}: data byte {r['offset']}, the block gives {expected}")
            continue
        cell = r["cell"].replace(".", "~").upper()
        found = find_property(cell)
        if found is None:
            problems.append(f"export property {r['instance']}.{r['property']}: {cell} is not in the map")
            continue
        offset = found[1] - base - s["dataOffset"]
        if offset != r["offset"] or found[2] != r["bit"]:
            problems.append(f"export property {r['instance']}.{r['property']}: expected data byte {r['offset']} bit {r['bit']}, the map has {offset} bit {found[2]}")
        elif not 0 <= offset <= s["dataLength"] - width:
            problems.append(f"export property {r['instance']}.{r['property']}: byte {offset} is outside the {s['dataLength']} data bytes of '{s['name']}'")
    return checks, problems


def verify_commands(commands, symbols, blocks):
    """D-090: the mailbox root and the members of every mailbox against the map. Returns (checks, problems)."""
    problems = []
    checks = 0
    root = commands["root"].upper()
    boxes = commands["mailboxes"]
    if not boxes:
        # direct writes only: the program has no command channel, so the map has no TaktCommand either
        return 0, []
    first = symbols.get(f"{root}~{boxes[0]['client'].upper()}~ACK") if boxes else None
    if first is None:
        return 1, [f"commands: {root} is not in the map"]
    base = first[1] - boxes[0]["offset"]
    extent = blocks.get(root)
    checks += 1
    if extent is None:
        problems.append(f"commands: the map has no extent of {root}")
    elif extent[0] != base or extent[1] - extent[0] + 1 != commands["size"]:
        problems.append(f"commands: {root} occupies bytes {extent[0]}..{extent[1]}, expected {base}..{base + commands['size'] - 1}")
    for i, box in enumerate(boxes):
        checks += 1
        if box["offset"] != i * commands["mailboxSize"]:
            problems.append(f"commands {box['client']}: mailbox at {box['offset']}, expected {i * commands['mailboxSize']}")
        if list(box["members"])[-1] != "seq":
            problems.append(f"commands {box['client']}: seq is not the last member (the client writes it last)")
        for member, offset in box["members"].items():
            checks += 1
            found = symbols.get(f"{root}~{box['client'].upper()}~{member.upper()}")
            if found is None:
                problems.append(f"commands {box['client']}: member {member} is not in the map")
            elif found[1] - base != box["offset"] + offset:
                problems.append(f"commands {box['client']}: {member} at byte {found[1] - base}, expected {box['offset'] + offset}")
    return checks, problems


def main(argv):
    if len(argv) != 2 or not (os.path.exists(argv[0]) and os.path.exists(argv[1])):
        print(f"layout_verify: usage: layout_verify.py <name.layout.json> <name.map> (missing: {[a for a in argv if not os.path.exists(a)]})")
        return 2
    checked, problems = verify(argv[0], argv[1])
    manifest = json.load(open(argv[0], encoding="utf-8-sig"))
    export = manifest.get("export")
    if export is not None:
        checks, export_problems = verify_export(export, parse_map(argv[1]), extents(argv[1]))
        checked += checks
        problems += export_problems
    commands = manifest.get("commands")
    if commands is not None:
        checks, command_problems = verify_commands(commands, parse_map(argv[1]), extents(argv[1]))
        checked += checks
        problems += command_problems
    if problems:
        print(f"layout_verify: FAIL {len(problems)} of {checked} cells differ from the layout rule")
        for p in problems[:30]:
            print("  " + p)
        return 1
    print(f"layout_verify: PASS {checked} cells agree with the layout rule")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
