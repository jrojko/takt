"""Web view (tests/verify/WebView.takt + web/WebView.webview.json, D-041): packed bit fields, published values and one
command channel generated from the page description. The test works like the page: it takes fields, bits and command
codes from web_test.web.json, addresses from .pub (map as a fallback), reads the UDINT fields and writes web_cmd.
argv: <host:port> <project dir>"""
import json
import sys
from pathlib import Path

from mosaic_sim import Plc, find_map, settle

endpoint, project = sys.argv[1], Path(sys.argv[2])
p = Plc(endpoint, find_map(str(project)))
P = "__ROOT~"
web = json.loads((project / "web_test.web.json").read_text(encoding="utf-8"))
items = {i["symbol"]: i for g in web["groups"] for i in g["items"]}
fields = {f["symbol"]: f["type"] for f in web["fields"]}


def read_pub(path):
    rows = {}
    for raw in path.read_text(encoding="cp1250").splitlines():
        line = raw.partition(";")[0].strip()
        if line:
            parts = line.split()
            rows[parts[0]] = parts[1:]
    return rows


pubs = list(project.glob("*.pub"))
pub = read_pub(pubs[0]) if len(pubs) == 1 else None
FMT = {"UDINT": "I", "DINT": "i", "UINT": "H"}


def addr(symbol):
    """Byte address of a symbol as the page sees it: .pub row (zone R, storage, byte, type), map otherwise."""
    if pub is not None:
        row = pub[symbol]
        return int(row[2]), row[3]
    typ, byte, _ = p._sym(symbol)
    return byte, typ


def page_read(symbol):
    byte, typ = addr(symbol)
    return p.c.read_fmt("R", byte, FMT[typ])[0]


def page_command(code):
    byte, typ = addr(web["command"])
    p.c.write_fmt("R", byte, FMT[typ], code)
    settle()


# --- metadata against the running program
if pub is not None:
    expected = {**fields, web["command"]: "UINT", "TaktRevision": "UDINT"}
    got = {k: v[3] for k, v in pub.items()}
    p.check(".pub lists the web view fields, the command channel and TaktRevision", got == expected, sorted(got))
    p.check(".pub addresses = map addresses of the mirror cells",
            all(int(pub[s][2]) == p._sym(s)[1] for s in [*fields, web["command"]]))
else:
    print("NOTE no .pub in the project; addresses from the map")
p.check("web.json: 40 windows split into okna (32) + okna2 (8)",
        items["WebView.windows[31]"]["field"] == "web_test.okna" and items["WebView.windows[31]"]["bit"] == 31
        and items["WebView.windows[32]"]["field"] == "web_test.okna2" and items["WebView.windows[32]"]["bit"] == 0)
p.check("web.json: light codes 4096 + n*16 + 1/2 (n from 1)",
        (items["WebView.hall"]["command_on"], items["WebView.porch"]["command_off"]) == (4113, 4146))
settle(0.3)
running = p.get("TAKTREVISION")
p.check(f"running program's TaktRevision = web.json revision {web['revision']}", running == int(web["revision"], 16),
        f"{running:08x}")

# --- lights: state packed after the cycle, commands dispatched before it
svetla = "web_test.svetla"
p.check("start: all lights off, field 0", page_read(svetla) == 0, page_read(svetla))
p.set(P + "HALL~BUTTON", True); settle(); p.set(P + "HALL~BUTTON", False); settle()
p.check("button switches hall on -> bit 0 of svetla", page_read(svetla) == 1 << items["WebView.hall"]["bit"], page_read(svetla))
page_command(items["WebView.kitchen"]["command_on"])
p.check("web_cmd kitchen on: light on, bit 1 set, channel cleared",
        p.get(P + "KITCHEN~STATE") and page_read(svetla) == 0b011 and page_read(web["command"]) == 0,
        (page_read(svetla), page_read(web["command"])))
page_command(items["WebView.hall"]["command_off"])
p.check("web_cmd hall off: bit 0 cleared", not p.get(P + "HALL~STATE") and page_read(svetla) == 0b010, page_read(svetla))
page_command(items["WebView.porch"]["command_on"])
page_command(items["WebView.porch"]["command_on"])
p.check("repeated 'on' keeps the light on (no toggle)", page_read(svetla) == 0b110, page_read(svetla))
p.set(P + "PORCH~BUTTON", True); settle(); p.set(P + "PORCH~BUTTON", False); settle()
p.check("button after a web command still toggles (manual switch semantics)", page_read(svetla) == 0b010, page_read(svetla))
state, packed = p.get_many(P + "KITCHEN~STATE", "WEB_TEST~SVETLA")
p.check("field is consistent with the state in one snapshot", state and packed & 0b010, (state, packed))
page_command(4096 + 16 * 4 + 1)   # light number 4 does not exist
p.check("unknown code: channel cleared, nothing changed", page_read(web["command"]) == 0 and page_read(svetla) == 0b010)

# --- bits over two fields
for i in (0, 5, 31, 32, 39):
    p.set(f"{P}WINDOWS[{i}]", True)
settle()
okna, okna2 = page_read("web_test.okna"), page_read("web_test.okna2")
p.check("windows 0, 5, 31 -> okna bits", okna == (1 | 1 << 5 | 1 << 31), hex(okna))
p.check("windows 32, 39 -> okna2 bits 0, 7", okna2 == (1 | 1 << 7), hex(okna2))
p.set(P + "WINDOWS[31]", False); settle()
p.check("window 31 closed -> bit 31 cleared", page_read("web_test.okna") == (1 | 1 << 5), hex(page_read("web_test.okna")))
p.set("G_ALARM", True); settle()
p.check("global bool -> poplach bit 0", page_read("web_test.poplach") == 1)
p.set("G_ALARM", False); settle()
p.check("global bool off -> poplach 0", page_read("web_test.poplach") == 0)

# --- commands into an instance member, state field per item
z101 = items["WebView.z101"]
page_command(z101["command_first"] + 2)   # down (10 per cycle: at the end long before the next read)
settle(0.3)
pos, field = p.get_many(P + "Z101~POSITION", "WEB_TEST~Z101")
p.check("blind command 'down' reached z101.cmd: position 100, state field z101 = 100", pos == field == 100, (pos, field))
p.check("other blind untouched (zaluzie2 = 0)", page_read("web_test.zaluzie2") == 0 and p.get(P + "Z102~POSITION") == 0)
page_command(z101["command_first"] + 1)   # up
settle(0.3)
p.check("blind command 'up': state field z101 back to 0", page_read("web_test.z101") == 0 == p.get(P + "Z101~POSITION"))
page_command(items["WebView.z102"]["command_first"] + 2)
settle(0.5)
p.check("blind 2 down to the end: zaluzie2 = 100", page_read("web_test.zaluzie2") == 100, page_read("web_test.zaluzie2"))

# --- plain field
c1 = page_read("web_test.cykly"); settle(0.2)
c2 = page_read("web_test.cykly")
p.check("field cykly follows the program counter", c2 > c1 > 0, (c1, c2))

p.finish()
