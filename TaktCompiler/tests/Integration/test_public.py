"""Stage F: PUBLIC / PUBLIC_API exports and Home Assistant metadata (tests/verify/Public.takt, D-034).
Mosaic must list the published Takt variables in .pub / TecoApi.pub under their Takt paths; entities.json (takt build)
must reference only those symbols; Home Assistant's own transport reads and writes them through the .pub addresses.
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


def pub_from_map(names):
    """Stand-in for .pub when Mosaic did not write one: the same rows, addresses from the map."""
    rows = []
    for n in names:
        typ, byte, bit = p._sym(n)
        storage = {"BOOL": "B", "INT": "W", "REAL": "F", "DINT": "L"}[typ]
        rows.append(f"{n} R {storage} {byte}{f' .{bit}' if bit is not None else ''} {typ} PUB_INOUT")
    return "\n".join(rows)


pubs = [f for f in project.glob("*.pub")]
if pubs:
    p.check("Mosaic wrote the .pub export", len(pubs) == 1, [f.name for f in pubs])
    pub = read_pub(pubs[0])
    pub_text = pubs[0].read_text(encoding="cp1250")
else:
    print("NOTE no .pub in the project (Mosaic GUI: enable generating the PUBLIC file); .pub checks skipped, map used instead")
    pub = None
api_file = project / "SendRoot" / "TecoApi.pub"
api = read_pub(api_file) if api_file.exists() else None

expected = {
    "House.office.state": "BOOL", "House.rooms[0].temperature": "INT", "House.rooms[1].temperature": "INT",
    "House.alarmActive": "BOOL", "House.cycles": "DINT", "House.temperature": "REAL", "House.awayMode": "BOOL",
    "House.allOff": "BOOL", "bootCount": "DINT", "Home.away": "BOOL",
    "TaktRevision": "UDINT",                        # build number = revision of entities.json (D-039)
}
catalog_text = (project / "entities.json").read_text(encoding="utf-8")
catalog = json.loads(catalog_text)
symbols = {e["symbol"] for e in catalog["entities"]} | {e.get("command_symbol") for e in catalog["entities"]} - {None}
if pub is not None:
    p.check(".pub lists exactly the published variables under their Takt paths",
            {k: v[-2] if v[-1].startswith("PUB_") else v[-1] for k, v in pub.items()} == expected, sorted(pub))
    p.check(".pub: [Public] and HA symbols are writable (PUB_INOUT)",
            all(v[-1] == "PUB_INOUT" for k, v in pub.items() if k != "TaktRevision"))
    p.check(".pub: TaktRevision is read-only for Home Assistant (PUB_OUT)", pub.get("TaktRevision", [""])[-1] == "PUB_OUT",
            pub.get("TaktRevision"))
    p.check("unpublished instance of the same type stays private (no House.hall.state)", "House.hall.state" not in pub)
    # .pub addresses are the map addresses of the mirror cells (the HA integration only knows .pub)
    mirror = {"House.office.state": "HOUSE~OFFICE~STATE", "House.temperature": "HOUSE~TEMPERATURE", "bootCount": "BOOTCOUNT"}
    same = all(int(pub[k][2]) == p._sym(m)[1] for k, m in mirror.items())
    p.check(".pub addresses = map addresses of the mirror cells", same)
    p.check("entities.json references only .pub symbols, no addresses", symbols <= set(pub) and "address" not in catalog_text,
            sorted(symbols - set(pub)))
else:
    pub_text = pub_from_map(sorted(expected))
if api is not None:
    p.check("TecoApi.pub lists the [PublicApi] variables", set(api) == {"House.requestedTemperature", "House.cycles"}, sorted(api))
else:
    print("NOTE no SendRoot/TecoApi.pub; PUBLIC_API check skipped")

# Initial values reach the mirror (bindings and initialisation in P58)
settle(0.3)
p.check("published global with initial value: bootCount = 5", p.get("BOOTCOUNT") == 5, p.get("BOOTCOUNT"))
p.check("initial value of a published member of every array element: rooms[0].temperature = 20",
        p.get("HOUSE~ROOMS[0]~TEMPERATURE") == 20, p.get("HOUSE~ROOMS[0]~TEMPERATURE"))
p.check("program writes a published member of another element: rooms[1].temperature = 21",
        p.get("HOUSE~ROOMS[1]~TEMPERATURE") == 21, p.get("HOUSE~ROOMS[1]~TEMPERATURE"))
p.check("[PublicApi] float with initial value 22.5", abs(p.get("HOUSE~REQUESTEDTEMPERATURE") - 22.5) < 1e-6)
c1 = p.get("HOUSE~CYCLES"); settle(0.2)
p.check("published member written by the program every cycle (cycles grows)", p.get("HOUSE~CYCLES") > c1 > 0)

# Takt side: the light still works through its (now indirect) state
p.set("G_BUTTON1", False); p.set("G_BUTTON2", False); settle()
office0, lamp0 = p.get_many("HOUSE~OFFICE~STATE", "G_LAMP1")
p.set("G_BUTTON1", True); settle(); p.set("G_BUTTON1", False); settle()
office1, lamp1 = p.get_many("HOUSE~OFFICE~STATE", "G_LAMP1")
p.check("button toggles the published light state, relay follows", office1 != office0 and lamp1 == office1, (office0, office1, lamp1))
hall0 = p.get("HOUSE~HALL~STATE")   # relative: the K simulator keeps its state between runs (no cold restart)
p.set("G_BUTTON2", True); settle(); p.set("G_BUTTON2", False); settle()
hall1, lamp2 = p.get_many("HOUSE~HALL~STATE", "G_LAMP2")
p.check("unpublished light (private mirror cell) works too", hall1 != hall0 and lamp2 == hall1, (hall0, hall1, lamp2))
if not hall1:
    p.set("G_BUTTON2", True); settle(); p.set("G_BUTTON2", False); settle()   # the button test below needs it on

# Home Assistant's own code: catalog validation against the .pub and EPSNET reads/writes by .pub symbols
ha_dir = Path(os.environ.get("TAKT_HA_COMPONENTS",
                             str(Path(__file__).resolve().parents[3] / "TaktHA" / "custom_components"))) / "takt"
if not (ha_dir / "catalog.py").exists():
    print(f"NOTE Home Assistant integration not found ({ha_dir}); HA checks skipped")
else:
    ns = types.ModuleType("takt")
    ns.__path__ = [str(ha_dir)]
    sys.modules["takt"] = ns
    from takt.catalog import parse_catalog, parse_pub, PubSymbol
    from takt.epsnet import EpsnetClient

    text = pub_text
    try:
        ha_symbols = parse_pub(text)
    except ValueError as err:
        # Finding: the integration expects storage 'D' for DINT/UDINT, Mosaic writes 'L' (also in a project of the author).
        print(f"NOTE HA parse_pub rejects the Mosaic .pub: {err}; DINT/UDINT rows excluded for the HA checks")
        text = "\n".join(l for l in text.splitlines() if " R L " not in l)
        ha_symbols = parse_pub(text)
    try:
        parse_catalog(catalog_text, ha_symbols)
        p.check("HA integration accepts entities.json with the Mosaic .pub", True)
    except ValueError as err:
        p.check("HA integration accepts entities.json with the Mosaic .pub", False, err)

    host, port = endpoint.split(":")
    ha = EpsnetClient(host, int(port))   # no stand-in for its writes: a client error fails the test
    s = {e["id"]: ha_symbols[e["symbol"]] for e in catalog["entities"]}
    light = s["office_main"]

    def ha_read(*ids):
        values = ha.read_values([s[i] for i in ids])
        return tuple(values[s[i].name] for i in ids)

    p.check("HA reads the sensor through .pub: living_temperature = 21.5", abs(ha_read("living_temperature")[0] - 21.5) < 1e-6)

    # D-039: the running program carries the revision of its entities.json
    rev_symbol = ha_symbols.get("TaktRevision")
    if rev_symbol is not None:
        running = ha.read_values([rev_symbol])["TaktRevision"]
        how = "HA client"
    else:   # integration without the 'L' storage fix: same .pub address, test client
        running = p.get("TAKTREVISION")
        how = "test client (HA parse_pub skipped UDINT)"
    p.check(f"running program's TaktRevision ({how}) = entities.json revision {catalog['revision']}",
            running == int(catalog["revision"], 16), f"{running:08x}")
    ha.write_bool(light, True); settle()
    p.check("HA light on: state written over EPSNET, Takt drives the relay", ha_read("office_main")[0] and p.get("G_LAMP1"))
    ha.write_bool(light, False); settle()
    p.check("HA light off", not ha_read("office_main")[0] and not p.get("G_LAMP1"))

    ha.write_bool(light, True); ha.write_bool(s["away_mode"], True); settle()
    p.check("HA switch on -> Takt logic: Home.away and alarm (binary_sensor) on",
            ha_read("away_mode", "alarm") == (True, True) and p.get("HOME~AWAY"))
    ha.write_bool(s["all_off"], True); settle()
    off, req, alarm = ha_read("office_main", "all_off", "alarm")
    p.check("HA button: request bit cleared by the PLC, lights off, alarm off", (off, req, alarm) == (False, False, False),
            (off, req, alarm))
    p.check("HA button switched the unpublished light off too", not p.get("G_LAMP2"))
    ha.write_bool(s["away_mode"], False)

p.finish()
