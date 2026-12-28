"""Runtime test of tests/verify/PublicStructs.takt: [Public] / [PublicOut] on a struct and an array (D-074).
Mosaic lists every member of a published struct or array in .pub under its Takt path; a client writes a member through the
.pub address and the program (constant and run-time index, whole-struct copies) sees it and answers in the same cell.
argv: <host:port> <project dir>"""
import sys
from pathlib import Path

from mosaic_sim import Plc, find_map, settle

endpoint, project = sys.argv[1], Path(sys.argv[2])
p = Plc(endpoint, find_map(str(project)))


def read_pub(path):
    rows = {}
    for raw in path.read_text(encoding="cp1250").splitlines():
        line = raw.partition(";")[0].strip()
        if line:
            parts = line.split()
            rows[parts[0]] = parts[1:]
    return rows


def get_str(name, capacity):
    return p.get_str(name, capacity)


# --- .pub: the published paths, their types and directions -------------------------------------------------------
blind = {"cmd": "USINT", "sp": "USINT", "pos": "USINT", "up": "BOOL", "label": "STRING[8]"}
expected = {
    "status.ok": "BOOL", "status.counter": "DINT",
    "status.history[0]": "DINT", "status.history[1]": "DINT", "status.history[2]": "DINT",
    "temperature": "REAL",
}
for root in ("status.first", "blind_a", "blind_b", "blind_c"):
    for member, typ in blind.items():
        expected[f"{root}.{member}"] = typ
for i in range(4):
    expected[f"lamps[{i}]"] = "BOOL"
panelled = {"cmd": "USINT", "outv": "USINT", "flag": "BOOL", "n": "DINT", "txt": "STRING[6]", "s16": "INT", "flag2": "BOOL"}
for root in ("pan", "q0", "q1", "qa[0]", "qa[1]"):
    for member, typ in panelled.items():
        expected[f"{root}.{member}"] = typ
expected["gauge.level"] = "REAL"
expected["gauge.count"] = "DINT"
for zone in ("None", "Hall", "Kitchen", "Garden"):
    expected[f"zones.{zone}"] = "BOOL"
outputs = {"temperature", "status.first.pos", "status.first.up",
           *(f"{b}.{m}" for b in ("blind_a", "blind_b", "blind_c") for m in ("pos", "up"))}

pubs = list(project.glob("*.pub"))
pub = read_pub(pubs[0]) if len(pubs) == 1 else None
if pub is None:
    print(f"NOTE no single .pub in the project ({[f.name for f in pubs]}); .pub checks skipped")
else:
    rows = {k: v for k, v in pub.items() if k != "TaktRevision"}
    p.check(".pub lists every published member, without the [NotPublic] one",
            set(rows) == set(expected), sorted(set(rows) ^ set(expected)))
    got = {k: (v[-2] if v[-1].startswith("PUB_") else v[-1]) for k, v in rows.items()}
    p.check(".pub: types of the members", got == expected, {k: (got.get(k), expected.get(k)) for k in expected if got.get(k) != expected[k]})
    p.check(".pub: [PublicOut] scalar is PUB_OUT", pub["temperature"][-1] == "PUB_OUT", pub["temperature"])
    p.check(".pub: [PublicOut] members of a struct are PUB_OUT too",
            all(pub[k][-1] == "PUB_OUT" for k in outputs), {k: pub[k][-1] for k in outputs})
    p.check(".pub: a struct that is an output as a whole lists its members as PUB_INOUT (the direction is on the root, in .pux)",
            pub["gauge.level"][-1] == "PUB_INOUT" and pub["gauge.count"][-1] == "PUB_INOUT", [pub["gauge.level"], pub["gauge.count"]])
    p.check(".pub: other members are PUB_INOUT",
            all(v[-1] == "PUB_INOUT" for k, v in rows.items() if k not in outputs), sorted(k for k, v in rows.items() if v[-1] != "PUB_INOUT" and k not in outputs))
    p.check("the program writes the output struct", p.get("GAUGE~COUNT") > 0 and p.get("GAUGE~LEVEL") > 21.5)

# --- initial values and the cells -----------------------------------------------------------------------------------
p.set("G_MODE", 0)
p.set("G_IDX", 0)
settle(0.5)
p.check("struct member default of a published struct is written at start (label)", get_str("BLIND_A~LABEL", 8) == "none", get_str("BLIND_A~LABEL", 8))
p.check("... in every element", get_str("BLIND_C~LABEL", 8) == "none")
p.check("PUBLIC_OUT scalar has its initial value and the program writes it", p.get("TEMPERATURE") > 21.5, p.get("TEMPERATURE"))
c1 = p.get("STATUS~COUNTER")
settle(0.3)
c2 = p.get("STATUS~COUNTER")
p.check("member of a published struct is written by the program in every cycle", c2 > c1, (c1, c2))
p.check("bool member", p.get("STATUS~OK") in (1, True))
h = p.get("STATUS~HISTORY[1]")
p.check("array member of a published struct", h > 0, h)

# --- constant indexes: elements with names of their own -----------------------------------------------------------------
p.check("blinds[0].pos = 10 lands in the root blind_a", p.get("BLIND_A~POS") == 10, p.get("BLIND_A~POS"))
p.set("BLIND_B~CMD", 4)
p.set("BLIND_C~CMD", 1)
settle(0.4)
p.check("a member written from outside is read by the program: blinds[1].pos = cmd + 1", p.get("BLIND_B~POS") == 5, p.get("BLIND_B~POS"))
p.check("bool member computed from a written one", p.get("BLIND_C~UP") in (1, True), p.get("BLIND_C~UP"))
p.check("a [NotPublic] member is a cell too", p.get("BLIND_C~SECRET") == 77, p.get("BLIND_C~SECRET"))
p.check("whole-struct copy to an ordinary global (member by member)", p.get("G_COPYCHECK") == 77, p.get("G_COPYCHECK"))
p.check("... and from a global into a nested published struct", p.get("STATUS~FIRST~CMD") == 5, p.get("STATUS~FIRST~CMD"))
p.check("... strings are copied too", get_str("STATUS~FIRST~LABEL", 8) == "none", get_str("STATUS~FIRST~LABEL", 8))
p.check("a copied-in [NotPublic] member is read back", p.get("G_FIRSTSECRET") == 0)

# --- run-time index: the table of pointers --------------------------------------------------------------------------------
p.set("BLIND_A~CMD", 9)
p.set("G_IDX", 0)
settle(0.4)
p.check("blinds[idx].cmd with idx = 0 reads blind_a", p.get("G_CMDSEEN") == 9, p.get("G_CMDSEEN"))
p.check("blinds[idx].sp = ... writes blind_a", p.get("BLIND_A~SP") == 109, p.get("BLIND_A~SP"))
p.set("G_IDX", 1)
settle(0.4)
p.check("idx = 1 reads blind_b", p.get("G_CMDSEEN") == 4, p.get("G_CMDSEEN"))
p.check("... and writes blind_b", p.get("BLIND_B~SP") == 104, p.get("BLIND_B~SP"))
p.set("G_IDX", 2)
settle(0.4)
p.check("idx = 2 reads blind_c", p.get("G_CMDSEEN") == 1, p.get("G_CMDSEEN"))
p.check("... and writes blind_c", p.get("BLIND_C~SP") == 101, p.get("BLIND_C~SP"))

# --- plain array and the enum-named members ------------------------------------------------------------------------------
p.set("G_MODE", 1)
p.set("G_IDX", 2)
settle(0.4)
p.set("G_IDX", 1)
settle(0.4)
p.check("lamps[idx] = ... with the elements 1 and 2 set", p.get("LAMPS[2]") in (1, True) and p.get("LAMPS[1]") in (1, True)
        and p.get("LAMPS[0]") in (0, False) and p.get("LAMPS[3]") in (0, False), [p.get(f"LAMPS[{i}]") for i in range(4)])
p.check("loop over the elements counts them", p.get("G_SUMUP") == 2, p.get("G_SUMUP"))
p.set("G_MODE", 2)
settle(0.4)
p.check("array published with the enumerators as members: zones.Kitchen", p.get("ZONES~KITCHEN") in (1, True))
p.check("... zones.Garden copied from zones.Kitchen", p.get("ZONES~GARDEN") in (1, True))
p.check("... zones.Hall untouched", p.get("ZONES~HALL") in (0, False))

# --- phase B: a published struct bound to a ref port and passed by ref (the Takt struct is laid out as the mirror structure) --------
p.set("PAN~CMD", 5)
p.set("Q1~CMD", 2)
p.set("QA[1]~CMD", 7)
settle(0.5)
for root, cmd in (("PAN", 5), ("Q1", 2), ("QA[1]", 7)):
    p.check(f"ref port on {root}: outv = cmd + 1", p.get(f"{root}~OUTV") == cmd + 1, p.get(f"{root}~OUTV"))
    p.check(f"... bool member flag = cmd > 3", (p.get(f"{root}~FLAG") in (1, True)) == (cmd > 3), p.get(f"{root}~FLAG"))
    p.check(f"... second bool member in the same byte", (p.get(f"{root}~FLAG2") in (1, True)) == (cmd <= 3), p.get(f"{root}~FLAG2"))
    p.check(f"... string member", get_str(f"{root}~TXT", 6) == "ref", get_str(f"{root}~TXT", 6))
    p.check(f"... short member", p.get(f"{root}~S16") == -cmd, p.get(f"{root}~S16"))
    p.check(f"... the member written from outside is untouched", p.get(f"{root}~CMD") == cmd)
p.check("neighbouring element qa[0] is untouched", p.get("QA[0]~OUTV") == 0 and p.get("QA[0]~S16") == 0, (p.get("QA[0]~OUTV"), p.get("QA[0]~S16")))
p.set("G_MODE", 3)
settle(0.5)
p.check("a published struct passed by ref (Bump adds 1000 once): pan", p.get("PAN~N") == 1000, p.get("PAN~N"))
p.check("... qs[1]", p.get("Q1~N") == 1000, p.get("Q1~N"))
p.check("... qa[1]", p.get("QA[1]~N") == 1000, p.get("QA[1]~N"))
p.check("... and qa[0] is untouched", p.get("QA[0]~N") == 0)

# --- block copy of a published struct, to and from an odd address ------------------------------------------------------------
p.check("the copy target lies on an odd byte address", p.map["G_MIRROR2~CMD"][1] % 2 == 1, p.map["G_MIRROR2~CMD"])
for member in ("CMD", "OUTV", "FLAG", "FLAG2", "N", "S16"):
    p.check(f"mirror2.{member} is a copy of pan.{member}", p.get(f"G_MIRROR2~{member}") == p.get(f"PAN~{member}"), (p.get(f"G_MIRROR2~{member}"), p.get(f"PAN~{member}")))
p.check("... the string", get_str("G_MIRROR2~TXT", 6) == get_str("PAN~TXT", 6) == "ref")
for member in ("CMD", "OUTV", "FLAG", "FLAG2", "N", "S16"):
    p.check(f"qs[0].{member} (copied back from the global) equals pan.{member}", p.get(f"Q0~{member}") == p.get(f"PAN~{member}"), (p.get(f"Q0~{member}"), p.get(f"PAN~{member}")))
p.check("... the string", get_str("Q0~TXT", 6) == "ref")
p.check("by value: SumOf(pan) = n + cmd + s16", p.get("G_SUMBYVALUE") == p.get("PAN~N") + p.get("PAN~CMD") + p.get("PAN~S16"), p.get("G_SUMBYVALUE"))

# --- a client writes through the .pub address --------------------------------------------------------------------------
if pub is not None:
    addr = int(pub["blind_b.cmd"][2])
    p.c.write_fmt("R", addr, "B", 7)
    p.set("G_IDX", 1)
    settle(0.4)
    p.check("write through the .pub address of blind_b.cmd is seen by blinds[idx].cmd", p.get("G_CMDSEEN") == 7, p.get("G_CMDSEEN"))

p.finish()
