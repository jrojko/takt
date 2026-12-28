"""entities.json version 2 (Takt export): parsing, block reads, change detection, commands; no HA, no PLC.

The fixture examples/entities-v2-pilot.json is the output of takt mosaic-verify for the pilot
examples/CP1001Projects/ExportPilot (Foxtrot 2 build)."""
import copy
from dataclasses import replace
import json
import math
from pathlib import Path
import socket
import struct
import sys
import tempfile
import threading
import types
import unittest

_PACKAGE = Path(__file__).resolve().parents[1] / "custom_components" / "takt"
_namespace = types.ModuleType("takt")
_namespace.__path__ = [str(_PACKAGE)]
sys.modules.setdefault("takt", _namespace)

from takt import export as ex  # noqa: E402
from takt.epsnet import EpsnetClient, EpsnetError, EpsnetFileNotFound, _frame, _unwrap, _wrap  # noqa: E402
from takt.files import StaleCatalogError, fetch_from_plc, load_any, parse_any  # noqa: E402

FIXTURE = Path(__file__).resolve().parents[1] / "examples" / "entities-v2-pilot.json"
TEXT = FIXTURE.read_text(encoding="utf-8")
DOC = json.loads(TEXT)


def variant(change):
    doc = copy.deepcopy(DOC)
    change(doc)
    return json.dumps(doc)


class FakePlc:
    """R and S memory with the command mailbox of the PLC (D-090): processes a new seq at the next read."""

    def __init__(self, catalog, revision=None):
        self.c = catalog
        self.r = bytearray(65536)
        self.s = bytearray(256)
        self.s[2] = 0b100   # RUN
        if catalog.mailbox:
            struct.pack_into("<II", self.r, catalog.mailbox.members["boot"][0], 123, 1)
        self.revision = catalog.plc_revision if revision is None else revision
        struct.pack_into("<I", self.r, catalog.revision_point[1], self.revision)
        self.writes = []
        self.calls = []
        self.batches = []
        self.respond = True

    def property(self, device, property, value):
        r = self.c.device(device).properties[property]
        if r.type == "BOOL":
            mask = 1 << r.bit
            self.r[r.address] = (self.r[r.address] | mask) if value else (self.r[r.address] & ~mask)
        else:
            struct.pack_into("<" + ex._FORMATS[r.type], self.r, r.address, value)

    def mark(self, segment, value):
        s = next(s for s in self.c.segments if s.name == segment)
        struct.pack_into("<H", self.r, s.mark_address, value)

    def _cycle(self):
        m = self.c.mailbox.members
        ack, seq = struct.unpack_from("<H", self.r, m["ack"][0])[0], struct.unpack_from("<H", self.r, m["seq"][0])[0]
        if seq == ack or not self.respond:
            return
        rev = struct.unpack_from("<I", self.r, m["rev"][0])[0]
        cmd = struct.unpack_from("<H", self.r, m["cmd"][0])[0]
        args = [struct.unpack_from("<d", self.r, m[f"arg{i}"][0])[0] for i in range(1, self.c.mailbox.arguments + 1)]
        result = 1 if rev == self.revision else 2
        if result == 1:
            self.calls.append((cmd, args))
        epoch, grant, token = struct.unpack_from("<III", self.r, m["epoch"][0])
        assert (epoch, grant) == struct.unpack_from("<II", self.r, m["boot"][0]) and token
        struct.pack_into("<II", self.r, m["ackTicket"][0], grant, token)
        struct.pack_into("<I", self.r, m["ticket"][0], grant + 1)
        struct.pack_into("<IIIIH", self.r, m["epoch"][0], 0, 0, 0, 0, 0)
        struct.pack_into("<HH", self.r, m["ack"][0], seq, result)

    def read_blocks(self, blocks):
        self.batches.append(list(blocks))
        self.s[4] = (self.s[4] + 1) & 255   # every read falls into another cycle
        self._cycle()
        return [bytes((self.r if reg == "R" else self.s)[a:a + n]) for reg, a, n in blocks]

    def write_bytes(self, register, address, data):
        self.writes.append((register, address, bytes(data)))
        self.r[address:address + len(data)] = data

    def write_bool(self, symbol, value):
        self.writes.append((symbol.register, symbol.address, symbol.bit, value))
        if symbol.register == "R":
            self.r[symbol.address] = self.r[symbol.address] & ~(1 << symbol.bit) | value << symbol.bit


class ParseTests(unittest.TestCase):
    def test_two_axis_cover_needs_a_readable_tilt(self):
        doc = copy.deepcopy(DOC)
        device = next(d for d in doc["devices"] if d["id"] == "blind_living")
        del device["properties"]["tilt"]
        with self.assertRaisesRegex(ValueError, "tilt"):
            ex.parse_export(json.dumps(doc))
        device["commands"]["set_position"]["parameters"].pop()
        ex.parse_export(json.dumps(doc))

    def test_fixture_parses(self):
        c = ex.parse_export(TEXT)
        self.assertEqual(c.revision, DOC["revision"])
        self.assertEqual(c.controller_id, "export_pilot")
        self.assertEqual([s.name for s in c.segments], ["fast", "slow"])
        self.assertEqual({d.id: d.platform for d in c.devices}, {
            "bathroom": "light", "kitchen": "light", "study": "light", "living": "light", "garden": "light",
            "blind_living": "cover", "blind_study": "cover"})
        cover = c.device("blind_living")
        self.assertEqual([p.name for p in cover.commands["set_position"].parameters], ["position", "tilt"])
        self.assertEqual(c.device("study").command_of("brightness")[0], c.device("study").properties["brightness"].command)
        self.assertIsNone(cover.command_of("position"))   # a [Status] property has no setter
        self.assertEqual([e["id"] for e in c.legacy_entities], ["pilot_cycles", "pilot_mode"])
        self.assertEqual(c.mailbox.arguments, 2)
        self.assertEqual(ex.schema_version(TEXT), 2)

    def test_rejects_invalid_catalogs(self):
        cases = {
            "schema": lambda d: d.update(schema_version=4),
            "revision": lambda d: d.update(revision="XYZ"),
            "read block too long": lambda d: d["reads"][0].update(length=300),
            "property outside reads": lambda d: d["devices"][0]["properties"]["on"].update(address=4000),
            "light without on": lambda d: d["devices"][0]["properties"].pop("on"),
            "unknown platform": lambda d: d["devices"][0].update(platform="fan"),
            "bool without bit": lambda d: d["devices"][0]["properties"]["on"].update(bit=None),
            "mailbox member missing": lambda d: d["mailbox"]["members"].pop("arg2"),
            "seq not last": lambda d: d["mailbox"]["members"]["seq"].update(address=d["mailbox"]["members"]["rev"]["address"] - 2),
            "marker outside reads": lambda d: d["reads"][0].update(address=d["reads"][0]["address"] + 4, length=60),
            "duplicate id": lambda d: d["entities"][0].update(id="bathroom"),
        }
        for name, change in cases.items():
            with self.subTest(name), self.assertRaises(ValueError):
                ex.parse_export(variant(change))


class ReadTests(unittest.TestCase):
    def setUp(self):
        self.c = ex.parse_export(TEXT)
        self.plc = FakePlc(self.c)

    def test_snapshot_reads_blocks_in_one_datagram_and_decodes_properties(self):
        self.plc.property("living", "on", True)
        self.plc.property("living", "brightness", 42)
        self.plc.property("blind_living", "position", 63)
        self.plc.property("blind_living", "tilt", 17)
        self.plc.mark("fast", 7)
        snap = ex.read_snapshot(self.plc, self.c)
        self.assertEqual(len(self.plc.batches), 1)
        self.assertLessEqual(len(self.plc.batches[0]), 5)
        self.assertTrue(snap.running)
        self.assertEqual(snap.revision, self.c.plc_revision)
        self.assertEqual(snap.marks["fast"], 7)
        self.assertEqual(snap.values[("living", "on")], True)
        self.assertEqual(snap.values[("living", "brightness")], 42)
        self.assertEqual(snap.values[("blind_living", "position")], 63)
        self.assertEqual(snap.values[("blind_living", "tilt")], 17)
        self.assertEqual(snap.values[("kitchen", "on")], False)

    def test_state_reports_only_changed_devices_and_skips_unchanged_markers(self):
        state = ex.ExportState(self.c)
        self.plc.mark("fast", 1)
        first = state.update(ex.read_snapshot(self.plc, self.c))
        self.assertEqual(first, {d.id for d in self.c.devices})   # first read: every device
        self.assertEqual(state.update(ex.read_snapshot(self.plc, self.c)), set())
        self.plc.property("kitchen", "on", True)                       # data changed, marker not yet
        self.assertEqual(state.update(ex.read_snapshot(self.plc, self.c)), set())
        self.plc.mark("fast", 2)
        self.assertEqual(state.update(ex.read_snapshot(self.plc, self.c)), {"kitchen"})
        self.plc.mark("fast", 3)                                   # marker moved, no value changed
        self.assertEqual(state.update(ex.read_snapshot(self.plc, self.c)), set())
        self.plc.property("garden", "brightness", 5)                  # slow segment
        self.plc.mark("slow", 9)
        self.assertEqual(state.update(ex.read_snapshot(self.plc, self.c)), {"garden"})
        self.assertEqual(state.values[("garden", "brightness")], 5)

    def test_another_build_or_stop_is_refused(self):
        state = ex.ExportState(self.c)
        other = FakePlc(self.c, revision=self.c.plc_revision ^ 1)
        snap = ex.read_snapshot(other, self.c)
        self.assertEqual(snap.values, {})   # nothing decoded with offsets of another build
        with self.assertRaises(ex.RevisionMismatchError):
            state.update(snap)
        self.plc.s[2] = 0
        with self.assertRaises(EpsnetError):
            state.update(ex.read_snapshot(self.plc, self.c))


class CommandTests(unittest.TestCase):
    def test_foreign_receipt_with_same_sequence_is_never_success(self):
        for field in ("boot", "ackTicket", "ackToken"):
            plc = FakePlc(self.c)
            original = plc.read_blocks
            def read(blocks):
                values = original(blocks)
                if plc.writes:
                    receipt = bytearray(values[0])
                    receipt[self.c.mailbox.members[field][0] - self.c.mailbox.address] ^= 1
                    return [receipt]
                return values
            plc.read_blocks = read
            with self.assertRaisesRegex(ex.CommandError, "unknown"):
                ex.send_command(plc, self.c, "living", "brightness", (55,))
            self.assertEqual(len(plc.writes), 1)

    def test_refuse_text_and_old_protocol(self):
        with self.assertRaises(ValueError):
            ex.parse_export(variant(lambda d: d["mailbox"].pop("protocol")))
        with self.assertRaises(ValueError):
            ex._parameters([{"name":"x", "value":"string", "type":"STRING[3]"}], "parameter", True)

    def setUp(self):
        self.c = ex.parse_export(TEXT)
        self.plc = FakePlc(self.c)

    def test_second_sender_waits_until_first_transaction_releases_controller(self):
        from concurrent.futures import ThreadPoolExecutor

        entered = threading.Event()

        def second():
            entered.set()
            return ex.send_command(self.plc, self.c, "kitchen", "on", (False,))

        with ThreadPoolExecutor(max_workers=1) as pool:
            with ex.controller_lock(self.c.controller_id):
                pending = pool.submit(second)
                self.assertTrue(entered.wait(2))
                with self.assertRaises(TimeoutError):
                    pending.result(timeout=0.1)
                self.assertEqual(self.plc.writes, [])
                ex.send_command(self.plc, self.c, "kitchen", "on", (True,))
            self.assertEqual(pending.result(timeout=2), 1)
        self.assertEqual(len(self.plc.writes), 2)

    def test_busy_profile_keeps_pending_stop_until_late_ack(self):
        self.plc.respond = False
        def send(name):
            return ex.send_command(self.plc, self.c, "blind_living", name, timeout=0)
        with self.assertRaisesRegex(ex.CommandError, "unknown"):
            send("stop")
        with self.assertRaisesRegex(ex.CommandError, "busy"):
            send("open")
        self.assertEqual(len(self.plc.writes), 1)
        self.plc.respond = True
        self.assertEqual(send("open"), self.c.results["ok"])
        self.assertEqual([cmd for cmd, _ in self.plc.calls],
                         [self.c.device("blind_living").commands[n].command for n in ("stop", "open")])

    def test_profile_requires_all_idle_fields(self):
        for field in ("cmd", "rev", "seq"):
            plc = FakePlc(self.c)
            plc.respond = False
            plc.r[self.c.mailbox.members[field][0]] = 1
            with self.assertRaisesRegex(ex.CommandError, "busy"):
                ex.send_command(plc, self.c, "blind_living", "open")
            self.assertEqual(plc.writes, [])

    def test_mailbox_is_contiguous_in_protocol_order(self):
        members = (doc := copy.deepcopy(DOC))["mailbox"]["members"]
        a, b = members["arg1"]["address"], members["arg2"]["address"]
        for first, second in ((b, a), (a, a), (a, b + 1)):
            members["arg1"]["address"], members["arg2"]["address"] = first, second
            with self.assertRaises(ValueError):
                ex.parse_export(json.dumps(doc))

    def test_end_of_day_never_wraps_to_same_day(self):
        for kind, prefix in (("time", ""), ("datetime", "1970-01-01T")):
            parameter = ex.Parameter("clock", "UDINT", kind, None, None)
            def encode(value):
                return ex.contract_arguments((parameter,), (value,), self.c)
            with self.assertRaises(ex.CommandError):
                encode(prefix + "24:00:00")
            self.assertEqual(encode(prefix + "23:59:59.999"), (86399999,))
            self.assertEqual(encode(prefix + "00:00:00"), (0,))
        self.assertEqual(encode("1970-01-02T00:00:00"), (86400000,))

    def test_control_writes_one_block_epoch_to_seq(self):
        result = ex.send_command(self.plc, self.c, "living", "brightness", (55,))
        self.assertEqual(result, self.c.results["ok"])
        self.assertEqual(len(self.plc.writes), 1)
        register, address, data = self.plc.writes[0]
        m = self.c.mailbox.members
        self.assertEqual((register, address, len(data)), ("R", m["epoch"][0], m["seq"][0] + 2 - m["epoch"][0]))
        boot, ticket, token, rev, cmd, a1, a2, seq = struct.unpack("<IIIIHddH", data)
        self.assertEqual((boot, ticket), (123, 1))
        self.assertNotEqual(token, 0)
        self.assertEqual((rev, cmd, a1, seq), (self.c.plc_revision, self.c.device("living").properties["brightness"].command, 55.0, 1))
        self.assertTrue(math.isnan(a2))   # unused argument

    def test_seq_follows_ack_and_skips_zero(self):
        struct.pack_into("<H", self.plc.r, self.c.mailbox.members["ack"][0], 65535)
        struct.pack_into("<H", self.plc.r, self.c.mailbox.members["seq"][0], 65535)
        ex.send_command(self.plc, self.c, "blind_living", "open")
        self.assertEqual(struct.unpack("<H", self.plc.writes[0][2][-2:])[0], 1)
        ex.send_command(self.plc, self.c, "blind_living", "set_position", (30, 70))
        self.assertEqual(self.plc.calls[-1], (self.c.device("blind_living").commands["set_position"].command, [30.0, 70.0]))

    def test_bool_and_range_checks(self):
        ex.send_command(self.plc, self.c, "kitchen", "on", (True,))
        self.assertEqual(self.plc.calls[-1][1][0], 1.0)
        for args in ((0,), (101,), (2.5,)):
            with self.subTest(args), self.assertRaises(ex.CommandError):
                ex.send_command(self.plc, self.c, "living", "brightness", args)
        with self.assertRaises(ex.CommandError):
            ex.send_command(self.plc, self.c, "blind_living", "position", (1,))   # status only
        self.assertEqual(len(self.plc.writes), 1)

    def test_revision_mismatch_sends_nothing(self):
        other = FakePlc(self.c, revision=0x01020304)
        with self.assertRaises(ex.RevisionMismatchError):
            ex.send_command(other, self.c, "living", "on", (True,))
        self.assertEqual(other.writes, [])

    def test_missing_ack_is_not_repeated(self):
        self.plc.respond = False
        with self.assertRaises(ex.CommandError):
            ex.send_command(self.plc, self.c, "living", "on", (True,), timeout=0.05, poll=0.01)
        self.assertEqual(len(self.plc.writes), 1)


BLOCK = {"id": "tc", "name": "Heat pump", "register": "R", "address": 40000, "size": 8, "mark_address": 40007, "values": [
    {"name": "Mode", "type": "USINT", "value": "enum", "options": {"Off": 0, "Heating": 4}, "address": 40000},
    {"name": "Supply", "type": "REAL", "value": "number", "min": -50, "max": 120, "address": 40001},
    {"name": "Level", "type": "INT", "value": "number", "min": -5, "max": 32767, "address": 40005}]}


class InputBlockTests(unittest.TestCase):
    """D-105: values from HA go to the PLC as one block."""
    VALUES = {"Level": -3, "Supply": 34.5, "Mode": "Heating"}

    def setUp(self):
        self.c = ex.parse_export(variant(lambda d: d.update(input_blocks=[BLOCK])))
        self.plc = FakePlc(self.c)
        self.plc.s[70:74] = bytes((1, 2, 3, 4))
        self.identity = ex.read_identity(self.plc)
        self.plc.batches.clear()

    def write(self, values=None, block="tc"):
        ex.write_input(self.plc, self.c, block, self.VALUES if values is None else values, self.identity)

    def test_one_check_and_one_write(self):
        self.plc.r[40007] = 255
        self.write()
        self.assertEqual(len(self.plc.batches), 1)
        self.assertLessEqual(len(self.plc.batches[0]), ex.MAX_FRAMES_PER_DATAGRAM)
        self.assertEqual(self.plc.writes, [("R", 40000, struct.pack("<BfhB", 4, 34.5, -3, 0))])
        self.write()
        self.assertEqual(self.plc.r[40007], 1)

    def test_incomplete_or_invalid_values_write_nothing(self):
        for change, message in (({"Supply": None}, "requires a number"), ({"Supply": "unknown"}, "requires a number"),
                                ({"Supply": True}, "requires a number"), ({"Supply": math.nan}, "finite"),
                                ({"Supply": 121}, "outside"), ({"Mode": "Boost"}, "unknown enum"), ({"Level": 1.5}, "whole"),
                                ({"Extra": 1}, "unknown values Extra")):
            with self.subTest(change=change), self.assertRaisesRegex(ex.CommandError, message):
                self.write({**self.VALUES, **change})
        with self.assertRaisesRegex(ex.CommandError, "missing values Supply"):
            self.write({"Mode": "Off", "Level": 1})
        with self.assertRaisesRegex(ex.CommandError, "no input block"):
            self.write(block="fve")
        self.assertEqual((self.plc.writes, self.plc.batches), ([], []))

    def test_another_program_or_stop_writes_nothing(self):
        self.plc.s[73] = 9
        with self.assertRaisesRegex(ex.RevisionMismatchError, "uploaded"):
            self.write()
        self.plc.s[73] = 4
        struct.pack_into("<I", self.plc.r, self.c.revision_point[1], self.c.plc_revision ^ 1)
        with self.assertRaisesRegex(ex.RevisionMismatchError, "build"):
            self.write()
        self.plc.s[2] = 0
        with self.assertRaisesRegex(ex.EpsnetError, "RUN"):
            self.write()
        self.assertEqual(self.plc.writes, [])

    def test_catalog_with_a_gap_is_refused(self):
        self.assertEqual(ex.parse_export(TEXT).input_blocks, ())
        for change in ({"size": 9}, {"mark_address": 40008}, {"values": []}, {"values": BLOCK["values"][::-1]}, {"register": "Y"}):
            with self.subTest(change=change), self.assertRaises(ValueError):
                ex.parse_export(variant(lambda d: d.update(input_blocks=[{**BLOCK, **change}])))


def _values(*values):
    return [{"type": kind, **({"parameter": value} if isinstance(value, str) else {"constant": value})} for kind, value in values]


def direct_text(change=lambda d: None):
    """A contract device with direct commands and one command left to the dispatcher."""
    def number(name, kind, low, high, value="number"):
        return {"name": name, "type": kind, "value": value, "min": low, "max": high}

    def edit(doc):
        position = number("position", "USINT", 0, 100)
        doc["devices"].append({
            "id": "zal", "name": "Blind", "platform": "button", "contract_id": "takt.test", "path": "House.zal",
            "profile": "takt.test", "properties": {},
            "commands": {
                "Open": {"command": 901, "parameters": [], "binding": "method", "direct": {
                    "register": "R", "address": 41000, "values": _values(("USINT", 1))}},
                "SetPosition": {"command": 902, "parameters": [position], "binding": "method", "direct": {
                    "register": "R", "address": 41000, "values": _values(("USINT", 5), ("USINT", "position"))}},
                "Lamp": {"command": 903, "parameters": [{"name": "value", "type": "BOOL", "value": "bool"}], "binding": "setter",
                         "direct": {"register": "Y", "address": 45, "bit": 3, "values": _values(("BOOL", "value"))}},
                "Level": {"command": 904, "parameters": [number("value", "REAL", 0.1, 0.7)], "binding": "setter", "direct": {
                    "register": "R", "address": 41010, "values": _values(("REAL", "value"))}},
                "Wide": {"command": 905, "parameters": [number("value", "USINT", None, None)], "binding": "setter", "direct": {
                    "register": "R", "address": 41020, "values": _values(("USINT", "value"))}},
                "Slow": {"command": 906, "parameters": [], "binding": "method"},
            }})
        change(doc["devices"][-1]["commands"])
    return variant(edit)


def direct_catalog(change=lambda d: None):
    return ex.parse_export(direct_text(change))


def version_3(doc_text):
    """The same catalog as takt writes it since D-107: a direct command has no id."""
    doc = json.loads(doc_text)
    doc["schema_version"] = 3
    for device in doc["devices"]:
        for command in (*device["commands"].values(), *device["properties"].values()):
            if command.get("direct"):
                command["command"] = None
    return json.dumps(doc)


class DirectWriteTests(unittest.TestCase):
    """D-106: a command with a direct target is one write into the variable it assigns."""

    def setUp(self):
        self.c = direct_catalog()
        self.plc = FakePlc(self.c)
        self.plc.s[70:74] = bytes((1, 2, 3, 4))
        self.identity = ex.read_identity(self.plc)
        self.plc.batches.clear()

    def write(self, name, *args, **options):
        ex.write_direct(self.plc, self.c, "zal", name, args, self.identity, **options)

    def test_one_check_then_one_write_without_the_mailbox(self):
        self.write("SetPosition", 40)
        self.assertEqual(self.plc.writes, [("R", 41000, b"\x05\x28")])
        self.assertEqual(len(self.plc.batches[0]), 3)
        self.write("Open")
        self.write("Lamp", True)
        self.write("Lamp", False)
        self.assertEqual(self.plc.writes[1:], [("R", 41000, b"\x01"), ("Y", 45, 3, True), ("Y", 45, 3, False)])
        self.assertEqual(self.plc.calls, [])
        self.assertTrue(self.c.checks_identity)
        self.assertFalse(ex.parse_export(TEXT).checks_identity)

    def test_version_3_has_direct_commands_without_an_id(self):
        text = version_3(direct_text())
        self.c = ex.parse_export(text)
        self.assertEqual([d.id for d in self.c.devices][-1], "zal")
        self.assertIsNone(self.c.device("zal").commands["Open"].command)
        self.write("SetPosition", 40)
        self.assertEqual(self.plc.writes, [("R", 41000, b"\x05\x28")])
        with self.assertRaisesRegex(ex.CommandError, "written directly"):
            ex.send_command(self.plc, self.c, "zal", "Open")
        self.assertEqual(ex.send_command(self.plc, self.c, "zal", "Slow"), 1)
        # Neither a command id nor a target: the device is left out and reported.
        broken = json.loads(text)
        broken["devices"][-1]["commands"]["Slow"]["command"] = None
        with self.assertLogs(ex._LOGGER, "ERROR"):
            self.assertNotIn("zal", [d.id for d in ex.parse_export(json.dumps(broken)).devices])
        with self.assertRaisesRegex(ValueError, "version 4 needs a newer TaktHA"):
            parse_any(text.replace('"schema_version": 3', '"schema_version": 4'), None)

    def test_the_integration_checks_type_and_range(self):
        for name, args in (("SetPosition", (101,)), ("SetPosition", (-1,)), ("SetPosition", (2.5,)), ("SetPosition", ("40",)),
                           ("SetPosition", ()), ("Lamp", (1,)), ("Wide", (256,)), ("Wide", (-1,)), ("Level", (0.71,)),
                           ("Level", (math.nan,)), ("Slow", ()), ("Missing", ())):
            with self.subTest(name=name, args=args), self.assertRaises(ex.CommandError):
                self.write(name, *args)
        self.assertEqual((self.plc.writes, self.plc.batches), ([], []))

    def test_a_limit_that_real_cannot_represent_is_accepted(self):
        for limit in (0.1, 0.7):
            self.write("Level", limit)
        self.assertEqual([w[2] for w in self.plc.writes], [struct.pack("<f", 0.1), struct.pack("<f", 0.7)])

    def test_another_program_stop_or_unload_writes_nothing(self):
        def unloaded():
            raise EpsnetError("unloaded")
        with self.assertRaisesRegex(EpsnetError, "unloaded"):
            self.write("Open", before_write=unloaded)
        self.plc.s[73] = 9
        with self.assertRaisesRegex(ex.RevisionMismatchError, "uploaded"):
            self.write("Open")
        self.plc.s[73] = 4
        struct.pack_into("<I", self.plc.r, self.c.revision_point[1], self.c.plc_revision ^ 1)
        with self.assertRaisesRegex(ex.RevisionMismatchError, "build"):
            self.write("Open")
        self.plc.s[2] = 0
        with self.assertRaisesRegex(EpsnetError, "RUN"):
            self.write("Open")
        self.assertEqual(self.plc.writes, [])

    def test_an_uncertain_write_is_not_repeated(self):
        attempts = []

        def lost(*args):
            attempts.append(args)
            raise EpsnetError("timeout")
        self.plc.write_bytes = self.plc.write_bool = lost
        for name, args in (("Open", ()), ("Lamp", (True,))):
            with self.assertRaisesRegex(EpsnetError, "timeout"):
                self.write(name, *args)
        self.assertEqual(len(attempts), 2)

    def test_invalid_targets_are_refused(self):
        changes = {
            "register": lambda d: d.update(register="S"),
            "bytes in Y": lambda d: d.update(register="Y"),
            "bit without BOOL": lambda d: d.update(bit=1),
            "BOOL without bit": lambda d: d.update(values=_values(("BOOL", 1))),
            "bit 8": lambda d: d.update(bit=8, values=_values(("BOOL", 1))),
            "two bits": lambda d: d.update(bit=1, values=_values(("BOOL", 1), ("BOOL", 0))),
            "no values": lambda d: d.update(values=[]),
            "unknown parameter": lambda d: d.update(values=_values(("USINT", "speed"))),
            "both": lambda d: d["values"][0].update(parameter="position"),
            "neither": lambda d: d["values"][0].pop("constant"),
            "constant outside the type": lambda d: d["values"][0].update(constant=256),
            "past the memory": lambda d: d.update(address=65535),
            "too long": lambda d: d.update(values=_values(*[("LREAL", 0)] * 31)),
        }
        for name, change in changes.items():
            with self.subTest(name), self.assertLogs(ex._LOGGER, "ERROR"):   # the entity is left out, the others stay
                c = direct_catalog(lambda commands: change(commands["SetPosition"]["direct"]))
                self.assertEqual([d.id for d in c.devices], [d["id"] for d in DOC["devices"]])


class LoopbackPlc:
    """UDP responder that answers a datagram of several READ frames (and WRITE) from a memory image."""

    def __init__(self, memory, files=None):
        self.memory = memory
        self.files = files or {}      # PLC file name -> bytes (file service 6c 28)
        self.handles = {}             # open handle -> file content
        self.datagrams = []
        self.sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        self.sock.bind(("127.0.0.1", 0))
        self.sock.settimeout(2)
        self.port = self.sock.getsockname()[1]
        self.thread = threading.Thread(target=self.run, daemon=True)
        self.thread.start()

    def run(self):
        try:
            while True:
                data, peer = self.sock.recvfrom(4096)
                seq, inner = _unwrap(data)
                self.datagrams.append(inner)
                out, i = b"", 0
                while i < len(inner):
                    length = inner[i + 1]
                    payload = inner[i + 4:i + 4 + length]
                    i += length + 6
                    request = payload[2:]
                    address = int.from_bytes(request[3:5], "little")
                    if request[:2] == b"\x6c\x0b":
                        out += _frame(1, 0, b"\x08" + bytes(self.memory[address:address + request[5]]))
                    elif request[:2] == b"\x6c\x28":
                        out += self.file_service(request)
                    elif request[:2] == b"\x6c\x0c":
                        self.memory[address:address + request[5]] = request[6:6 + request[5]]
                        out += b"\xe5"
                self.sock.sendto(_wrap(seq, out), peer)
        except OSError:
            return

    def file_service(self, request):
        op = request[2]
        if op == 2:   # open: mode, 4 bytes, name\0 -> status, handle, size, times
            name = request[8:].split(b"\0", 1)[0].decode()
            if name not in self.files:
                return _frame(1, 0, b"\x08" + struct.pack("<iI", 3, 0xFFFFFFFF) + bytes(20))
            handle = len(self.handles) + 1
            self.handles[handle] = self.files[name]
            return _frame(1, 0, b"\x08" + struct.pack("<iII", 0, handle, len(self.files[name])) + bytes(16))
        if op == 4:   # read: handle, offset, count -> status, handle, offset, count, data
            handle, offset, count = struct.unpack_from("<III", request, 3)
            data = self.handles[handle][offset:offset + count]
            return _frame(1, 0, b"\x08" + struct.pack("<iIII", 0, handle, offset, len(data)) + data)
        handle = struct.unpack_from("<I", request, 4)[0]   # close: 0, handle, 16 bytes
        self.handles.pop(handle)
        return _frame(1, 0, b"\x08" + struct.pack("<iI", 0, 0xFFFFFFFF))

    def close(self):
        self.sock.close()


class TransportTests(unittest.TestCase):
    def test_read_blocks_batches_five_frames_per_datagram_and_write_bytes(self):
        memory = bytearray(range(256)) * 4
        plc = LoopbackPlc(memory)
        try:
            client = EpsnetClient("127.0.0.1", port=plc.port, timeout=1)
            blocks = [("R", 10 * i, 3 + i) for i in range(7)]
            parts = client.read_blocks(blocks)
            self.assertEqual(parts, [bytes(memory[a:a + n]) for _, a, n in blocks])
            self.assertEqual([d.count(b"\x6c\x0b") for d in plc.datagrams], [5, 2])
            client.write_bytes("R", 300, b"\x01\x02\x03")
            self.assertEqual(bytes(memory[300:303]), b"\x01\x02\x03")
            with self.assertRaises(EpsnetError):
                client.read_blocks([("R", 0, 247)])
            with self.assertRaises(EpsnetError):
                client.write_bytes("Y", 0, b"\x00")
        finally:
            plc.close()


class PlcFileTests(unittest.TestCase):
    """D-095: the catalog of the running program in //TAKT of the PLC."""

    def plc(self, files, revision=None):
        memory = bytearray(65536)
        address = DOC["plc"]["revision"]["address"]
        struct.pack_into("<I", memory, address, int(DOC["revision"], 16) if revision is None else revision)
        plc = LoopbackPlc(memory, files)
        self.addCleanup(plc.close)
        return plc, EpsnetClient("127.0.0.1", port=plc.port, timeout=1)

    def test_read_file_reads_five_chunks_per_datagram_and_closes_the_handle(self):
        content = bytes(range(256)) * 6   # 1536 bytes: 7 chunks of 220
        plc, client = self.plc({"//WWW/X.BIN": content})
        self.assertEqual(client.read_file("//WWW/X.BIN"), content)
        reads = [d.count(b"\x6c\x28\x04") for d in plc.datagrams if b"\x6c\x28\x04" in d]
        self.assertEqual(reads, [5, 2])
        self.assertEqual(plc.handles, {})
        with self.assertRaises(EpsnetFileNotFound):
            client.read_file("//TAKT/ENTITIES.JSN")
        with self.assertRaises(EpsnetError):
            client.read_file("//WWW/X.BIN", limit=1000)
        self.assertEqual(plc.handles, {})   # closed after the refused size too
        with self.assertRaises(EpsnetError):
            client.read_file("TAKT/ENTITIES.JSN")

    def test_fetch_downloads_the_catalog_and_the_pub_and_checks_the_revision(self):
        pub = (f"Pilot.cycles R L 200 DINT PUB_OUT\nPilot.mode R B 204 .0 BOOL PUB_INOUT\n"
               f"TaktRevision R L {DOC['plc']['revision']['address']} UDINT PUB_OUT\n").encode()
        _, client = self.plc({"//TAKT/ENTITIES.JSN": b"\xef\xbb\xbf" + TEXT.encode(), "//TAKT/VAR.PUB": pub})
        loaded = fetch_from_plc(client)
        self.assertEqual([e.id for e in loaded.catalog.entities], ["pilot_cycles", "pilot_mode"])
        self.assertEqual(loaded.export.revision, DOC["revision"])
        _, client = self.plc({"//TAKT/ENTITIES.JSN": TEXT.encode()})
        with self.assertRaises(EpsnetFileNotFound):   # version-1 entities without //TAKT/VAR.PUB
            fetch_from_plc(client)
        _, client = self.plc({"//TAKT/ENTITIES.JSN": variant(lambda d: d.update(entities=[])).encode()},
                             revision=int(DOC["revision"], 16) ^ 1)
        with self.assertRaisesRegex(StaleCatalogError, "belongs to " + DOC["revision"]):
            fetch_from_plc(client)


class FileTests(unittest.TestCase):
    def test_version_2_needs_the_pub_only_for_version_1_entities(self):
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / "entities.json"
            path.write_text(variant(lambda d: d.update(entities=[])), encoding="utf-8")
            loaded = load_any(path, None)
            self.assertIsNone(loaded.catalog)
            self.assertEqual(loaded.controller_id, "export_pilot")
            path.write_text(TEXT, encoding="utf-8")
            with self.assertRaises(ValueError):
                load_any(path, Path(tmp) / "missing.pub")
            pub = Path(tmp) / "var.pub"
            pub.write_text(f"Pilot.cycles R L 200 DINT PUB_OUT\nPilot.mode R B 204 .0 BOOL PUB_INOUT\n"
                           f"TaktRevision R L {DOC['plc']['revision']['address']} UDINT PUB_OUT\n", encoding="utf-8")
            loaded = load_any(path, pub)
            self.assertEqual([e.id for e in loaded.catalog.entities], ["pilot_cycles", "pilot_mode"])
            self.assertEqual(loaded.catalog.plc_revision, int(DOC["revision"], 16))
            self.assertEqual(len(loaded.export.devices), 7)


if __name__ == "__main__":
    unittest.main()
