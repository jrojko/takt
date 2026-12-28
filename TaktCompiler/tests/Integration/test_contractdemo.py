"""Exercise the resolved HA and web slices on a simulator, or on the CP-1001 test bench with --physical."""

import atexit
from command_v2 import confirmed, identity, reserve
import base64
import hashlib
import http.cookiejar
import json
import os
from pathlib import Path
import re
import struct
import sys
import time
import types
import urllib.parse
import urllib.request


if not __debug__:
    raise SystemExit("PLC tests require assertions; disable Python optimization before running them.")
if len(sys.argv) not in (3, 4) or sys.argv[3:] not in ([], ["--physical"]):
    raise SystemExit("Usage: test_contractdemo.py host:port project-directory [--physical]")
endpoint, project_path = sys.argv[1:3]
host, _, port = endpoint.partition(":")
physical = sys.argv[3:] == ["--physical"]
if physical:
    if endpoint != os.environ.get("TAKT_TEST_PLC"):
        raise SystemExit("Physical tests are restricted to the test PLC named by TAKT_TEST_PLC (host:port).")
elif host != "127.0.0.1" or not port.isascii() or not port.isdecimal() or not 1 <= int(port) <= 65535:
    raise SystemExit("Simulator tests require 127.0.0.1 and a valid port.")

project = Path(project_path)
package = types.ModuleType("takt")
package.__path__ = [str(Path(__file__).resolve().parents[3] / "TaktHA" / "custom_components" / "takt")]
sys.modules["takt"] = package

from takt.epsnet import EpsnetClient  # noqa: E402
from takt.export import CommandError, parse_export, read_identity, read_snapshot, send_command, write_direct  # noqa: E402


client = EpsnetClient(host, port=int(port))
ha = parse_export((project / "entities.json").read_text(encoding="utf-8"))
web_text = (project / "www" / "TKBIND.JS").read_text(encoding="utf-8")
web = json.loads(web_text[web_text.index("{"):web_text.rindex("}") + 1])
logical = web["contractCatalog"]
catalog_path, = project.glob("*.export.json")
catalog = json.loads(catalog_path.read_text(encoding="utf-8"))
if not catalog["resolved"] or not (catalog["revision"] == ha.revision == web["revision"]):
    raise RuntimeError("ContractDemo requires matching, resolved catalogs for both clients.")
if not all((project / "www" / template["file"]).is_file() for template in web["templates"]):
    raise RuntimeError("Missing web template in the ContractDemo build.")


class PlcWeb:
    def __init__(self):
        self.cookies = http.cookiejar.CookieJar()
        self.opener = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(self.cookies))

    def request(self, name, fields=None):
        headers = {"x-tecomat": "data"}
        body = urllib.parse.urlencode(fields).encode("ascii") if fields is not None else None
        if body is not None:
            headers["Content-Type"] = "application/x-www-form-urlencoded"
        req = urllib.request.Request(f"http://{host}/{name}", body, headers)
        with self.opener.open(req, timeout=5) as reply:
            return reply.read().decode("cp1250")

    def login(self):
        self.request("SYSWWW/LOGIN.HTM")
        nonce = next(cookie.value for cookie in self.cookies if cookie.name == "SoftPLC")
        user = os.environ.get("FOXTROT_CONTRACT_WEB_USER", "test")
        password = os.environ.get("FOXTROT_CONTRACT_WEB_PASSWORD", "")
        digest = hashlib.sha1((nonce + password).encode()).hexdigest()
        self.request("SYSWWW/LOGIN.XML", {"USER": user, "PASS": digest})

    def read_page(self, name, fields=None):
        page = self.request(name, fields)
        inputs = dict(re.findall(r'<INPUT\s+NAME="([^"]*)"\s+VALUE="([^"]*)"', page, re.I))
        data = dict(re.findall(r'<DATA\s+NAME="([^"]*)"\s+VALUE="([^"]*)"', page, re.I))
        if int(inputs[web["revisionField"]]) != ha.plc_revision:
            raise RuntimeError("The web page belongs to a different PLC build.")
        return inputs, data


plc_web = PlcWeb() if physical else None
if plc_web:
    if catalog["target"] != "L" or not read_snapshot(client, ha).values:
        raise RuntimeError("Expected an L build with a readable snapshot.")
    installed = client.read_file("//TAKT/ENTITIES.JSN").decode("utf-8-sig")
    if json.loads(installed) != json.loads((project / "entities.json").read_text(encoding="utf-8")):
        raise RuntimeError("The catalog on the CP-1001 differs from the local ContractDemo build.")
    plc_web.login()
    atexit.register(plc_web.request, "LOGOUT.HTM")
    served = plc_web.request("TKBIND.JS")
    if json.loads(served[served.index("{"):served.rindex("}") + 1]) != web:
        raise RuntimeError("The web bindings on the CP-1001 differ from the local build.")
    for template in web["templates"]:
        _, data = plc_web.read_page(template["file"])
        for segment in web["segments"]:
            if segment["name"] in template["segments"]:
                raw = base64.b64decode(data[segment["field"]], validate=True)
                assert len(raw) == segment["size"] and raw[4:6] == b"\x01\x02"


def snapshot():
    return read_snapshot(client, ha).values


upload = read_identity(client)


def ha_send(instance, property, *args):
    if ha.device(f"contract:{instance}:").direct_of(property):   # D-107: the dispatcher does not know the command
        write_direct(client, ha, f"contract:{instance}:", property, args, upload)
        return
    result = send_command(client, ha, f"contract:{instance}:", property, args)
    if result != ha.results["ok"]:
        raise AssertionError((instance, property, args, result))


def eventually(predicate):
    deadline = time.monotonic() + 2
    while not predicate():
        if time.monotonic() >= deadline:
            raise TimeoutError("Timed out waiting for the PLC state")
        time.sleep(0.03)


ha_send("limit", "Value", 25)
ha_send("start", "Value", "06:07:08.123")
ha_send("duration", "Value", -1500)
ha_send("date", "Value", "2026-12-13")
ha_send("when", "Value", "2026-12-13T21:59:32.001")
expected = {
    ("contract:limit:", "Value"): 25, ("contract:start:", "Value"): "06:07:08.123",
    ("contract:duration:", "Value"): -1500, ("contract:date:", "Value"): "2026-12-13",
    ("contract:when:", "Value"): "2026-12-13T21:59:32.001",
}
try:
    eventually(lambda: expected.items() <= snapshot().items())
except TimeoutError as error:
    raise AssertionError({key: (wanted, snapshot().get(key)) for key, wanted in expected.items()}) from error
try:
    ha_send("limit", "Value", 25.5)
except CommandError:
    pass
else:
    raise AssertionError("a fractional byte was accepted")

# D-107: the web names the same variables as Home Assistant, in the plain types of the memory.
fields = {instance["id"]: instance["entities"][0]["properties"]["Value"].get("direct") for instance in logical["instances"]
          if instance["id"] in ("limit", "start", "duration", "date", "when")}
for instance, kind in dict(limit="USINT_u", start="UDINT_u", duration="DINT_d", date="LREAL_f", when="LREAL_f").items():
    address = ha.device(f"contract:{instance}:").direct_of("Value").address
    assert fields[instance] == [{"field": f"__R{address}_{kind}", "parameter": "value"}], fields[instance]


def web_send(command, arguments):
    if plc_web:
        box = web["commands"]
        fields = box["mailboxes"][0]
        page, _ = plc_web.read_page(box["template"])
        if page[fields["ack"]] != page[fields["seq"]] or int(page[fields["cmd"]]) != 0:
            raise RuntimeError("Web command mailbox is busy.")
        sequence = int(page[fields["ack"]]) % 65535 + 1
        grant = reserve(fields, lambda form: plc_web.read_page(box["template"], form)[0])
        payload = [*grant.items(), (fields["rev"], ha.plc_revision), (fields["cmd"], command),
                   *zip(fields["args"], arguments), (fields["seq"], sequence)]
        reply, _ = plc_web.read_page(box["template"], payload)

        def acknowledged():
            nonlocal reply
            if confirmed(fields, reply, grant, sequence):
                return True
            reply, _ = plc_web.read_page(box["template"])
            return confirmed(fields, reply, grant, sequence)

        eventually(acknowledged)
        return int(reply[fields["result"]])

    box = next(item for item in catalog["commands"]["mailboxes"] if item["client"] == "web")
    members = {member["name"]: member["address"] for member in box["members"]}
    # Verify the generated form field for exactly this store before sending the same bytes via the simulator's EPSNET endpoint.
    if web["commands"]["mailboxes"][0]["seq"] != f"__R{members['seq']}_UINT_u":
        raise RuntimeError("The simulator mailbox does not match the generated web bindings.")
    ack = struct.unpack("<H", client.read_blocks([("R", members["ack"], 2)])[0])[0]
    sequence = ack % 65535 + 1
    boot, ticket, token = identity(lambda *block: client.read_blocks([block])[0], client.write_bytes, members["ack"], True)
    start = members["epoch"]
    blob = bytearray(members["seq"] + 2 - start)
    for member, form, value in [("epoch", "I", boot), ("grant", "I", ticket), ("token", "I", token),
                                ("rev", "I", ha.plc_revision), ("cmd", "H", command), ("seq", "H", sequence)]:
        struct.pack_into("<" + form, blob, members[member] - start, value)
    for index in range(catalog["commands"]["arguments"]):
        value = arguments[index] if index < len(arguments) else float("nan")
        struct.pack_into("<d", blob, members[f"arg{index + 1}"] - start, value)
    client.write_bytes("R", start, blob)
    result = None

    def acknowledged():
        nonlocal result
        ack, result, epoch, _, _, _, grant_id, nonce = struct.unpack("<HHIIIIII", client.read_blocks([("R", members["ack"], 28)])[0])
        return (ack, epoch, grant_id, nonce) == (sequence, boot, ticket, token)

    eventually(acknowledged)
    return result


def check_web_command(command, arguments, expected_result):
    result = web_send(command, arguments)
    if result != ha.results[expected_result]:
        raise AssertionError((command, arguments, expected_result, result))


heating = next(group for group in logical["groups"] if group["id"] == "heating")
mode = next(item for item in heating["commands"] if item["name"] == "SetHvacMode")
assert {option["code"] for option in mode["parameters"][0]["options"]} == {"off", "heat"}
check_web_command(mode["commandId"], [2], "value")  # valid only for the first target
assert snapshot()["contract:ContractDemo.downstairs:main", "HvacMode"] == "off"
check_web_command(mode["commandId"], [1], "ok")
eventually(lambda: all(snapshot()[f"contract:ContractDemo.{floor}:main", "HvacMode"] == "heat"
                      for floor in ("downstairs", "upstairs")))

thermostat = next(instance for instance in logical["instances"] if instance["path"] == "ContractDemo.downstairs")["entities"][0]
temperature_range = thermostat["commands"]["SetTemperatureRange"]["commandId"]
check_web_command(temperature_range, [24, 19], "range")
assert snapshot()["contract:ContractDemo.downstairs:main", "TargetTemperatureLow"] == 0
check_web_command(temperature_range, [19, 24], "ok")
eventually(lambda: snapshot()["contract:ContractDemo.downstairs:main", "TargetTemperatureHigh"] == 24)

lights = next(group for group in logical["groups"] if group["id"] == "ContractDemo.allLights")
assert lights["members"] == ["ContractDemo.kitchen", "ContractDemo.garden", "ContractDemo.kitchen"]
turn_on = next(item["commandId"] for item in lights["commands"] if item["name"] == "TurnOn")
check_web_command(turn_on, [], "ok")
eventually(lambda: all(snapshot()[f"contract:ContractDemo.{room}:main", "IsOn"] is True for room in ("kitchen", "garden")))

message = next(instance for instance in logical["instances"] if instance["id"] == "message")["entities"][0]["properties"]["Value"]
assert message.get("writeCommand") is None
assert message["value"]["stringCapacity"] in (16, 95)
placement = message["placement"]
segment = next(item for item in web["segments"] if item["name"] == placement["segment"])
if plc_web:
    template = next(item for item in web["templates"] if segment["name"] in item["segments"])
    _, fields = plc_web.read_page(template["file"])
    data = base64.b64decode(fields[segment["field"]], validate=True)
    raw = data[segment["headerSize"] + placement["offset"]:]
else:
    raw = client.read_blocks([("R", placement["address"], placement["size"])])[0]
assert raw and raw[0] == 0  # The exported IEC string starts empty.

tank = next(instance for instance in logical["instances"] if instance["path"] == "ContractDemo.rainwater")
main, volume = tank["entities"]
assert main["properties"]["Level"]["placement"]["segment"] == "fast"
assert main["properties"]["Volume"]["placement"]["segment"] == "slow"
assert main["properties"]["Volume"]["placement"]["address"] == volume["properties"]["Value"]["placement"]["address"]
if plc_web:
    print("CP-1001: actual HTTP XML and command POSTs, plus Home Assistant EPSNET reads and writes")
print("ContractDemo: resolved slices, direct writes, calendar, remapped group enum, grouped write, and read-only text metadata")
