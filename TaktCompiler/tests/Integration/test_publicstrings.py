"""Runtime test of tests/verify/PublicStrings.takt: published strings (D-052). A [Public] / [PublicApi] / [HaSensor]
string[N] lives in the ST mirror as STRING[N]; Mosaic lists it in .pub, entities.json names it as a text sensor.
argv: <host:port> <project dir>"""
import json
import os
import sys
import types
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


def s(label, name, expected, capacity):
    v = p.get_str(name, capacity)
    p.check(f"{label}: {name} = {expected!r}", v == expected, repr(v))


# --- exports -----------------------------------------------------------------------------------------------------
expected = {   # .pub symbol -> (map name of the mirror cell, capacity)
    "greeting": ("GREETING", 16), "boilerState": ("BOILERSTATE", 24),
    "Panel.displays[0].line": ("PANEL~DISPLAYS[0]~LINE", 20), "Panel.displays[1].line": ("PANEL~DISPLAYS[1]~LINE", 20),
    "Panel.lastEvent": ("PANEL~LASTEVENT", 32), "Panel.shortText": ("PANEL~SHORTTEXT", 8),
}
pubs = list(project.glob("*.pub"))
pub = read_pub(pubs[0]) if len(pubs) == 1 else None
if pub is None:
    print(f"NOTE no single .pub in the project ({[f.name for f in pubs]}); .pub checks skipped")
else:
    for k, v in pub.items():
        if k in expected:
            print(f"INFO .pub row: {k} {' '.join(v)}")
    p.check(".pub lists the published strings under their Takt paths (+ TaktRevision)",
            set(pub) == set(expected) | {"TaktRevision"}, sorted(pub))
    same = all(int(pub[k][2]) == p._sym(p._str_sym(m))[1] for k, (m, _) in expected.items() if k in pub)
    p.check(".pub addresses = map addresses of the STRING mirror cells", same)
    p.check(".pub: published strings are writable (PUB_INOUT)",
            all(pub[k][-1] == "PUB_INOUT" for k in expected if k in pub), {k: pub[k][-1] for k in expected if k in pub})

api_file = project / "SendRoot" / "TecoApi.pub"
if api_file.exists():
    api = read_pub(api_file)
    p.check("TecoApi.pub lists the [PublicApi] string", set(api) == {"Panel.apiText"}, sorted(api))
else:
    print("NOTE no SendRoot/TecoApi.pub; PUBLIC_API check skipped")

catalog = json.loads((project / "entities.json").read_text(encoding="utf-8"))
sensors = {e["id"]: e for e in catalog["entities"]}
p.check("entities.json: text sensors without unit/device_class/state_class",
        sensors == {"last_event": {"id": "last_event", "name": "Poslední událost", "platform": "sensor", "symbol": "Panel.lastEvent"},
                    "boiler_state": {"id": "boiler_state", "name": "Stav kotle", "platform": "sensor", "symbol": "boilerState"}},
        sensors)

# --- values ------------------------------------------------------------------------------------------------------
p.set("G_MODE", 0)
p.set_str("G_GIN", "")
settle(0.4)
s("published global with an initial value (P58)", "GREETING", "Ahoj", 16)
s("initial value of a published member of every array element", "PANEL~DISPLAYS[0]~LINE", "ready", 20)
s("method writes a published member through its reference", "PANEL~DISPLAYS[1]~LINE", "Ahoj!", 20)
s("[PublicApi] string copied from a published member", "PANEL~APITEXT", "ready", 10)
s("assignment to a published string truncates to its capacity 8", "PANEL~SHORTTEXT", "01234567", 8)
s("HA text sensor (global)", "BOILERSTATE", "vypnuto", 24)
s("HA text sensor (member), concatenation", "PANEL~LASTEVENT", "mode=0, in=", 32)

p.set("G_MODE", 1)
p.set_str("G_GIN", "Kuchyň")
settle(0.3)
s("HA text sensor follows the program, Czech in CP1250", "BOILERSTATE", "topí", 24)
s("HA text sensor with an input", "PANEL~LASTEVENT", "mode=1, in=Kuchyň", 32)
p.set("G_MODE", 2)
settle(0.3)
s("HA text sensor: concatenation with a conversion", "BOILERSTATE", "porucha č. 2", 24)

# A client (Home Assistant, SCADA) writes the published string through its .pub address; Takt sees it.
p.set_str("GREETING", "Nazdar")
settle(0.3)
n = p.get("__ROOT~ECHOLEN")
p.check("string written from outside into the mirror is read by the program (LEN = 6)", n == 6, n)
s("program uses the externally written string", "PANEL~DISPLAYS[1]~LINE", "Nazdar!", 20)
if pub is not None:
    addr = int(pub["boilerState"][2])
    raw = p.c.read("R", addr, 25)
    text = bytes(raw).split(b"\0", 1)[0].decode("cp1250")
    p.check("text sensor read by its .pub address (as an HA client would)", text == "porucha č. 2", repr(text))

# Home Assistant's own code: catalog validation against the .pub and text reads by .pub symbols (STRING[N], D-052)
ha_dir = Path(os.environ.get("TAKT_HA_COMPONENTS",
                             str(Path(__file__).resolve().parents[3] / "TaktHA" / "custom_components"))) / "takt"
if pub is None or not (ha_dir / "catalog.py").exists():
    print(f"NOTE Home Assistant integration or .pub not available ({ha_dir}); HA checks skipped")
else:
    ns = types.ModuleType("takt")
    ns.__path__ = [str(ha_dir)]
    sys.modules["takt"] = ns
    from takt.catalog import parse_catalog, parse_pub
    from takt.epsnet import EpsnetClient

    ha_symbols = parse_pub(pubs[0].read_text(encoding="cp1250"))
    p.check("HA parse_pub reads the STRING[N] rows", ha_symbols["Panel.lastEvent"].data_type == "STRING[32]",
            ha_symbols["Panel.lastEvent"])
    try:
        ha_catalog = parse_catalog((project / "entities.json").read_text(encoding="utf-8"), ha_symbols)
        p.check("HA integration accepts entities.json with text sensors", True)
    except ValueError as err:
        ha_catalog = None
        p.check("HA integration accepts entities.json with text sensors", False, err)
    if ha_catalog is not None:
        host, port = endpoint.split(":")
        ha = EpsnetClient(host, int(port))
        wanted = [ha_symbols[e.symbol] for e in ha_catalog.entities] + [ha_symbols["Panel.displays[1].line"]]
        values = ha.read_values(wanted)
        p.check("HA reads the global text sensor: boiler_state = 'porucha č. 2'", values["boilerState"] == "porucha č. 2",
                repr(values["boilerState"]))
        p.check("HA reads the member text sensor (Czech, CP1250)", values["Panel.lastEvent"] == "mode=2, in=Kuchyň",
                repr(values["Panel.lastEvent"]))
        p.check("HA reads a published string of an instance array element", values["Panel.displays[1].line"] == "Nazdar!",
                repr(values["Panel.displays[1].line"]))

p.set_str("GREETING", "Ahoj")
p.set("G_MODE", 0)
p.finish()
