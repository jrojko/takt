"""Takt shared export, entities.json schema version 2 and 3 (TaktCompiler/docs/export-catalog.md); no HA runtime needed.

The PLC keeps the states of all exported devices in segments of one export root; each segment starts with an 8-byte
header whose first word is a change marker. A client reads only the read blocks of the catalog (at most 246 B each,
up to five in one UDP datagram), decodes each property at its address and compares markers and values, so that only
devices whose values changed are reported. A command with a direct target (D-106) is one write into the variable of the PLC; since
version 3 (D-107) such a command has no id and the PLC does not know it.
Other commands go through the Home Assistant mailbox of the PLC: one EPSNET
write of epoch … seq, then the matching receipt and the result code (acceptance of the command, not the device state). A catalog
of another build than the PLC (TaktRevision) is refused: no state is shown and no command is sent.
"""
from __future__ import annotations

from dataclasses import dataclass, field, replace
from datetime import date, datetime, time, timedelta
import logging
import json
import math
import secrets
import re
import struct
from threading import Lock, RLock
from time import monotonic, sleep
from weakref import WeakValueDictionary
from typing import Any, Mapping

from .epsnet import MAX_BLOCK, MAX_FRAMES_PER_DATAGRAM, EpsnetClient, EpsnetError

SCHEMA_VERSIONS = (2, 3)
_HEX8 = re.compile(r"[0-9a-f]{8}\Z")
_ID = re.compile(r"[a-z0-9_]+\Z")
_FORMATS = {"BOOL": "B", "USINT": "B", "BYTE": "B", "SINT": "b", "UINT": "H", "WORD": "H", "INT": "h",
            "UDINT": "I", "DWORD": "I", "DINT": "i", "REAL": "f", "LREAL": "d",
            "TIME": "i", "TIME_OF_DAY": "I", "TOD": "I", "DATE": "d", "DATE_AND_TIME": "d", "DT": "d"}
_VALUE_KINDS = frozenset({"bool", "integer", "real"})
PLATFORMS = frozenset({"light", "cover"})
CONTRACT_PLATFORMS = frozenset({"light", "cover", "sensor", "binary_sensor", "number", "select", "switch", "button",
                               "climate", "fan", "valve", "time", "date", "datetime"})
_CONTRACT_VALUES = _VALUE_KINDS | {"number", "string", "enum", "duration", "time", "date", "datetime"}
_STRING = re.compile(r"STRING\[(\d+)\]\Z", re.I)
_DATE = re.compile(r"\d{4}-\d{2}-\d{2}\Z")
_TIME = re.compile(r"(?:[01]\d|2[0-3]):\d{2}:\d{2}(?:\.\d{3})?\Z")
_EPOCH = datetime(1970, 1, 1)
_LOGGER = logging.getLogger(__name__)
_RUN = ("S", 2, 1)            # S2.2 = RUN
_RUN_BIT = 2
_IDENTITY = ("S", 70, 4)      # changes with every upload of a program
_CYCLES = ("S", 4, 1)         # cycle counter
_WORDS = ("boot", "ticket", "owner", "since", "ackTicket", "ackToken", "claim", "epoch", "grant", "token", "rev")
_RECEIPT = struct.Struct("<HHIIIIII")


class RevisionMismatchError(EpsnetError):
    """The PLC runs another build than the catalog: values and command ids do not apply."""


class CommandError(EpsnetError):
    """A command was not sent or not confirmed."""


@dataclass(frozen=True)
class Parameter:
    name: str
    type: str
    value: str
    min: float | None
    max: float | None
    options: Mapping[str, int] = field(default_factory=dict)


@dataclass(frozen=True)
class DirectValue:
    type: str
    parameter: int | None    # position of the argument, or None for the constant
    constant: float | None


@dataclass(frozen=True)
class DirectWrite:
    """Variables of the PLC a command assigns (D-106): one bit, or values next to each other in memory."""
    register: str
    address: int
    bit: int | None
    values: tuple[DirectValue, ...]


@dataclass(frozen=True)
class Property:
    name: str
    type: str
    value: str
    segment: str
    address: int
    bit: int | None
    size: int
    read: bool
    write: bool
    unit: str | None
    min: float | None
    max: float | None
    command: int | None
    parameters: tuple[Parameter, ...]
    options: Mapping[str, int] = field(default_factory=dict)
    step: float | None = None
    contract: bool = False
    direct: DirectWrite | None = None


@dataclass(frozen=True)
class Command:
    name: str
    command: int | None      # None: written directly, the dispatcher of the PLC has no such command
    parameters: tuple[Parameter, ...]
    binding: str = "method"
    direct: DirectWrite | None = None


@dataclass(frozen=True)
class Device:
    id: str
    name: str
    platform: str
    device_class: str | None
    path: str
    profile: str
    properties: Mapping[str, Property]
    commands: Mapping[str, Command]
    contract_id: str | None = None
    device_id: str | None = None
    device_name: str | None = None
    area: str | None = None
    state_class: str | None = None
    features: tuple[str, ...] = ()

    def command_of(self, name: str) -> tuple[int | None, tuple[Parameter, ...]] | None:
        """Id and parameters of a [Command] method, or of the setter of a writable [Control] property."""
        if name in self.commands:
            return self.commands[name].command, self.commands[name].parameters
        property = self.properties.get(name)
        if property is not None and property.write and (property.command is not None or property.direct is not None):
            return property.command, property.parameters
        return None

    def direct_of(self, name: str) -> DirectWrite | None:
        member = self.commands.get(name) or self.properties.get(name)
        return None if member is None else member.direct


@dataclass(frozen=True)
class Segment:
    name: str
    period: int
    address: int
    size: int
    mark_address: int
    data_address: int
    data_length: int


@dataclass(frozen=True)
class ReadBlock:
    register: str
    address: int
    length: int
    segments: tuple[str, ...]


@dataclass(frozen=True)
class Mailbox:
    register: str
    address: int
    size: int
    arguments: int
    members: Mapping[str, tuple[int, str]]   # name -> (address, type)


@dataclass(frozen=True)
class InputBlock:
    """Values the PLC takes from HA (D-105): next to each other in memory, the counter byte right after them."""
    id: str
    name: str
    address: int
    size: int
    values: tuple[Parameter, ...]


@dataclass(frozen=True)
class ExportCatalog:
    revision: str
    plc_revision: int
    controller_id: str
    name: str
    revision_point: tuple[str, int]          # register, address of TaktRevision (UDINT)
    segments: tuple[Segment, ...]
    reads: tuple[ReadBlock, ...]
    devices: tuple[Device, ...]
    mailbox: Mailbox | None
    results: Mapping[str, int]
    legacy_entities: tuple[dict, ...]        # version-1 rows, resolved against the .pub by catalog.parse_catalog
    string_encoding: str = "utf-8"
    string_bytes: tuple[str | None, ...] = ()
    plc_time_zone: str | None = None
    input_blocks: tuple[InputBlock, ...] = ()
    catalog_complete: bool = True  # false when a row was skipped or a list is missing

    @property
    def checks_identity(self) -> bool:
        """Something is written to addresses of this very upload, so S70..S73 must be known."""
        return bool(self.input_blocks) or any(
            member.direct is not None for d in self.devices for member in (*d.properties.values(), *d.commands.values()))

    def device(self, ident: str) -> Device:
        for device in self.devices:
            if device.id == ident:
                return device
        raise KeyError(ident)

    def result_name(self, code: int) -> str:
        for name, value in self.results.items():
            if value == code:
                return name
        return str(code)


def schema_version(text: str) -> int | None:
    """schema_version of a catalog JSON, or None when it cannot be read."""
    try:
        doc = json.loads(text)
    except (json.JSONDecodeError, TypeError):
        return None
    return doc.get("schema_version") if isinstance(doc, dict) and type(doc.get("schema_version")) is int else None


# --- parsing -----------------------------------------------------------------------------------------------------------
def _obj(value: Any, where: str) -> dict:
    if not isinstance(value, dict):
        raise ValueError(f"{where} must be an object")
    return value


def _int(value: Any, where: str, lo: int = 0, hi: int = 65535) -> int:
    if type(value) is not int or not lo <= value <= hi:
        raise ValueError(f"{where} must be an integer {lo}..{hi}")
    return value


def _str(value: Any, where: str) -> str:
    if not isinstance(value, str) or not value.strip():
        raise ValueError(f"{where} must be a non-empty string")
    return value


def _opt_str(value: Any, where: str) -> str | None:
    return None if value is None else _str(value, where)


def _num(value: Any, where: str) -> float | None:
    if value is None:
        return None
    if type(value) not in (int, float) or not math.isfinite(value):
        raise ValueError(f"{where} must be a finite number or null")
    return value


def _register(value: Any, where: str) -> str:
    if value != "R":
        raise ValueError(f"{where} must be register R")
    return value


def _type(value: Any, where: str) -> str:
    if not isinstance(value, str) or value not in _FORMATS and _string_capacity(value) is None:
        raise ValueError(f"{where} has unsupported type {value!r}")
    return value


def _string_capacity(kind: str) -> int | None:
    match = _STRING.fullmatch(kind)
    if match is not None and 1 <= (size := int(match[1])) <= 255:
        return size
    return None


def _type_size(kind: str) -> int:
    capacity = _string_capacity(kind)
    return capacity + 1 if capacity is not None else struct.calcsize("<" + _FORMATS[kind])


def _options(value: Any, where: str) -> dict[str, int]:
    return {key: _int(number, where, -2**31, 2**32 - 1)
            for key, number in _obj(value or {}, where).items()}


def _parameters(rows: Any, where: str, contract: bool = False) -> tuple[Parameter, ...]:
    if rows is None:
        return ()
    if not isinstance(rows, list) or len(rows) > 6:
        raise ValueError(f"{where} must be an array")
    out = []
    for i, row in enumerate(rows):
        w = f"{where}[{i}]"
        row = _obj(row, w)
        kind = _type(row.get("type"), f"{w}.type")
        value = row.get("value")
        if value not in (_CONTRACT_VALUES if contract else _VALUE_KINDS):
            raise ValueError(f"{w}.value has an unsupported logical type")
        if value == "string" or _string_capacity(kind) is not None or row.get("slots", 1) != 1:
            raise ValueError(f"{w}: only single numeric slots are supported")
        out.append(Parameter(_str(row.get("name"), f"{w}.name"), kind, value,
                             _num(row.get("min"), f"{w}.min"), _num(row.get("max"), f"{w}.max"),
                             _options(row.get("options"), f"{w}.options") if contract else {}))
    return tuple(out)


def _direct(row: Any, where: str, parameters: tuple[Parameter, ...]) -> DirectWrite | None:
    if row is None:
        return None
    row = _obj(row, where)
    register, address, bit = row.get("register"), _int(row.get("address"), f"{where}.address"), row.get("bit")
    rows = row.get("values")
    if register not in ("R", "Y") or not isinstance(rows, list) or not rows:
        raise ValueError(f"{where} must name register R or Y and its values")
    names = [p.name for p in parameters]
    values = []
    for i, value in enumerate(rows):
        w = f"{where}.values[{i}]"
        value = _obj(value, w)
        kind = _type(value.get("type"), f"{w}.type")
        if _string_capacity(kind) is not None or ("parameter" in value) == ("constant" in value):
            raise ValueError(f"{w} must be a number from one parameter or constant")
        if "parameter" in value:
            if value["parameter"] not in names:
                raise ValueError(f"{w}.parameter is unknown")
            values.append(DirectValue(kind, names.index(value["parameter"]), None))
        else:
            constant = _num(value["constant"], f"{w}.constant")
            if constant is None:
                raise ValueError(f"{w}.constant must be a number")
            try:
                _pack(kind, constant)
            except CommandError as error:
                raise ValueError(f"{w}.constant: {error}") from error
            values.append(DirectValue(kind, None, constant))
    if bit is not None:
        _int(bit, f"{where}.bit", 0, 7)
    if any((v.type == "BOOL") != (bit is not None) for v in values) or bit is not None and len(values) != 1:
        raise ValueError(f"{where} must be one BOOL with its bit, or whole bytes")
    size = sum(_type_size(v.type) for v in values)
    if bit is None and register != "R" or size > MAX_BLOCK or address + size > 65536:
        raise ValueError(f"{where} does not fit one write")
    return DirectWrite(register, address, bit, tuple(values))


def _pack(kind: str, value: float) -> bytes:
    try:
        return struct.pack("<" + _FORMATS[kind], value if _FORMATS[kind] in "fd" else int(value))
    except (struct.error, OverflowError) as error:
        raise CommandError(f"{value} does not fit {kind}") from error


def parse_export(text: str) -> ExportCatalog:
    """Parse and validate entities.json version 2 or 3 as written by takt mosaic-verify."""
    try:
        doc = json.loads(text)
    except (json.JSONDecodeError, TypeError) as exc:
        raise ValueError(f"invalid catalog JSON: {exc}") from exc
    doc = _obj(doc, "catalog")
    if schema_version(text) not in SCHEMA_VERSIONS:
        raise ValueError("schema_version must be 2 or 3")
    revision = doc.get("revision")
    if not isinstance(revision, str) or not _HEX8.fullmatch(revision):
        raise ValueError("revision must be 8 lowercase hex digits (TaktRevision)")
    controller_id = _str(doc.get("controller_id"), "controller_id")
    if not _ID.fullmatch(controller_id):
        raise ValueError("controller_id must contain lowercase letters, digits, and underscores")
    name = _str(doc.get("name"), "name")
    plc = _obj(_obj(doc.get("plc"), "plc").get("revision"), "plc.revision")
    if plc.get("type") != "UDINT":
        raise ValueError("plc.revision must be a UDINT")
    revision_point = (_register(plc.get("register"), "plc.revision.register"), _int(plc.get("address"), "plc.revision.address", 0, 65532))

    segments = []
    for i, row in enumerate(doc.get("segments") or []):
        w = f"segments[{i}]"
        row = _obj(row, w)
        seg = Segment(_str(row.get("name"), f"{w}.name"), _int(row.get("period"), f"{w}.period", 0, 3_600_000),
                      _int(row.get("address"), f"{w}.address"), _int(row.get("size"), f"{w}.size", 8),
                      _int(row.get("mark_address"), f"{w}.mark_address"), _int(row.get("data_address"), f"{w}.data_address"),
                      _int(row.get("data_length"), f"{w}.data_length"))
        if seg.mark_address != seg.address or seg.data_address + seg.data_length != seg.address + seg.size:
            raise ValueError(f"{w} header and data do not match its size")
        segments.append(seg)
    if not segments:
        raise ValueError("segments must not be empty")
    names = {s.name for s in segments}

    max_read = _int(doc.get("max_read"), "max_read", 1, MAX_BLOCK)
    if _int(doc.get("max_frames_per_datagram"), "max_frames_per_datagram", 1, 64) > MAX_FRAMES_PER_DATAGRAM:
        raise ValueError(f"max_frames_per_datagram above {MAX_FRAMES_PER_DATAGRAM}")
    reads = []
    for i, row in enumerate(doc.get("reads") or []):
        w = f"reads[{i}]"
        row = _obj(row, w)
        block = ReadBlock(_register(row.get("register"), f"{w}.register"), _int(row.get("address"), f"{w}.address"),
                          _int(row.get("length"), f"{w}.length", 1, max_read), tuple(row.get("segments") or ()))
        if block.address + block.length > 65536 or not set(block.segments) <= names:
            raise ValueError(f"{w} is outside the register space or names an unknown segment")
        reads.append(block)

    def covered(address: int, size: int) -> bool:
        return any(b.address <= address and address + size <= b.address + b.length for b in reads)

    for seg in segments:
        if not covered(seg.mark_address, 2):
            raise ValueError(f"segment {seg.name}: its marker is not inside a read block")

    devices = []
    ids = set()

    def parse_device(row: dict, where: str, contract: bool) -> Device:
        ident = _str(row.get("id"), f"{where}.id")
        if (not contract and not _ID.fullmatch(ident.replace("-", "_"))) or ident in ids:
            raise ValueError(f"{where}.id must be valid and unique")
        platform = row.get("platform")
        if platform not in (CONTRACT_PLATFORMS if contract else PLATFORMS):
            raise ValueError(f"{where}.platform {platform!r} is unsupported")
        properties = {}
        for property_name, r in _obj(row.get("properties"), f"{where}.properties").items():
            rw = f"{where}.properties.{property_name}"
            r = _obj(r, rw)
            kind = _type(r.get("type"), f"{rw}.type")
            if r.get("value") not in (_CONTRACT_VALUES if contract else _VALUE_KINDS):
                raise ValueError(f"{rw}.value has an unsupported logical type")
            size = _type_size(kind)
            property = Property(property_name, kind, r["value"], _str(r.get("segment"), f"{rw}.segment"),
                        _int(r.get("address"), f"{rw}.address"), r.get("bit"), size, r.get("read") is True,
                        r.get("write") is True, _opt_str(r.get("unit"), f"{rw}.unit"), _num(r.get("min"), f"{rw}.min"),
                        _num(r.get("max"), f"{rw}.max"),
                        None if r.get("command") is None else _int(r.get("command"), f"{rw}.command", 1),
                        _parameters(r.get("parameters"), f"{rw}.parameters", contract),
                        _options(r.get("options"), f"{rw}.options") if contract else {},
                        _num(r.get("step"), f"{rw}.step") if contract else None, contract)
            if contract and r.get("direct") is not None:
                property = replace(property, direct=_direct(r["direct"], f"{rw}.direct", property.parameters))
            if contract and property.write and property.command is None and property.direct is None:
                raise ValueError(f"{rw} is writable but has neither a command nor a direct target")
            segment = next((segment for segment in segments if segment.name == property.segment), None)
            if segment is None:
                raise ValueError(f"{rw}.segment is unknown")
            if (kind == "BOOL") != (type(property.bit) is int and 0 <= property.bit <= 7):
                raise ValueError(f"{rw}.bit must be 0..7 exactly for BOOL")
            if contract and not (segment.data_address <= property.address <= segment.data_address + segment.data_length - size):
                raise ValueError(f"{rw} lies outside the segment data")
            if property.read and not (covered_range(property.address, size) if contract else covered(property.address, size)):
                raise ValueError(f"{rw} is not inside the read plan")
            properties[property_name] = property
        commands = {}
        for cmd_name, c in _obj(row.get("commands") or {}, f"{where}.commands").items():
            cw = f"{where}.commands.{cmd_name}"
            c = _obj(c, cw)
            parameters = _parameters(c.get("parameters"), f"{cw}.parameters", contract)
            direct = _direct(c.get("direct"), f"{cw}.direct", parameters) if contract else None
            number = None if direct is not None and c.get("command") is None else _int(c.get("command"), f"{cw}.command", 1)
            commands[cmd_name] = Command(cmd_name, number, parameters, c.get("binding", "method"), direct)
        return Device(ident, _str(row.get("name"), f"{where}.name"), platform, _opt_str(row.get("device_class"), f"{where}.device_class"),
                      _str(row.get("path"), f"{where}.path"), _str(row.get("profile"), f"{where}.profile"), properties, commands,
                      _opt_str(row.get("contract_id"), f"{where}.contract_id"), row.get("device_id"), row.get("device_name"),
                      row.get("area"), row.get("state_class"), tuple(row.get("features") or ()))

    def covered_range(address: int, size: int) -> bool:
        end = address + size
        for block in sorted(reads, key=lambda read: read.address):
            if block.address <= address < block.address + block.length:
                address = block.address + block.length
            if address >= end:
                return True
        return False

    # A partial catalog can supply valid entities but must never trigger registry cleanup.
    catalog_complete = isinstance(doc.get("devices"), list) and isinstance(doc.get("entities"), list)
    for i, row in enumerate(doc.get("devices") or []):
        where = f"devices[{i}]"
        row = _obj(row, where)
        contract = row.get("contract_id") is not None
        try:
            device = parse_device(row, where, contract)
            if not contract:
                _check_profile(device, where)
        except ValueError as error:
            if not contract:
                raise
            _LOGGER.error("Foxtrot entity %s: %s", row.get("id", where), error)
            catalog_complete = False
            continue
        ids.add(device.id)
        devices.append(device)

    mailbox = None
    if doc.get("mailbox") is not None:
        m = _obj(doc["mailbox"], "mailbox")
        members = {}
        for member, v in _obj(m.get("members"), "mailbox.members").items():
            v = _obj(v, f"mailbox.members.{member}")
            members[member] = (_int(v.get("address"), f"mailbox.members.{member}.address"), _type(v.get("type"), f"mailbox.members.{member}.type"))
        if m.get("protocol") != 2 or "packed_commit" in m:
            raise ValueError("mailbox protocol 2 required")
        mailbox = Mailbox(_register(m.get("register"), "mailbox.register"), _int(m.get("address"), "mailbox.address"),
                          _int(m.get("size"), "mailbox.size", 1, MAX_BLOCK),
                          _int(m.get("arguments"), "mailbox.arguments", 1, 6), members)
        expected = ["ack", "result", *_WORDS, "cmd", *(f"arg{i}" for i in range(1, mailbox.arguments + 1)), "seq"]
        if sorted(members) != sorted(expected):
            raise ValueError(f"mailbox members must be {', '.join(expected)}")
        cursor = mailbox.address
        for member in expected:
            address, kind = members[member]
            if address != cursor:
                raise ValueError(f"mailbox member {member} must start at {cursor}")
            cursor += struct.calcsize("<" + _FORMATS[kind])
        if cursor != mailbox.address + mailbox.size:
            raise ValueError("mailbox size must end immediately after seq")
        if members["result"][0] != members["ack"][0] + 2 or members["ack"][1] != "UINT" or members["result"][1] != "UINT":
            raise ValueError("mailbox ack and result must be adjacent UINTs")
        for member in (*_WORDS, "cmd", "seq"):
            if members[member][1] != ("UDINT" if member in _WORDS else "UINT"):
                raise ValueError(f"invalid type of mailbox member {member}")
        if any(members[f"arg{i}"][1] != "LREAL" for i in range(1, mailbox.arguments + 1)):
            raise ValueError("mailbox arguments must be LREAL")
    results = {k: _int(v, f"results.{k}") for k, v in _obj(doc.get("results") or {}, "results").items()}
    if mailbox is not None and "ok" not in results:
        raise ValueError("results must name the code ok")

    input_blocks = _input_blocks(doc.get("input_blocks") or [])
    legacy = doc.get("entities") or []
    if not isinstance(legacy, list) or not all(isinstance(e, dict) for e in legacy):
        raise ValueError("entities must be an array of objects")
    for e in legacy:
        if e.get("id") in ids:
            raise ValueError(f"entity id {e.get('id')!r} is used by a device too")
    string_bytes = doc.get("string_bytes") or []
    if string_bytes and (not isinstance(string_bytes, list) or len(string_bytes) != 256
                         or any(value is not None and not isinstance(value, str) for value in string_bytes)):
        raise ValueError("string_bytes must be a character map of 256 entries")
    return ExportCatalog(revision, int(revision, 16), controller_id, name, revision_point, tuple(segments), tuple(reads),
                         tuple(devices), mailbox, results, tuple(legacy), doc.get("string_encoding", "utf-8"),
                         tuple(string_bytes), doc.get("plc_time_zone"), input_blocks, catalog_complete=catalog_complete)


def _input_blocks(rows: Any) -> tuple[InputBlock, ...]:
    if not isinstance(rows, list):
        raise ValueError("input_blocks must be an array")
    blocks = []
    for i, row in enumerate(rows):
        w = f"input_blocks[{i}]"
        row = _obj(row, w)
        ident = _str(row.get("id"), f"{w}.id")
        _register(row.get("register"), f"{w}.register")
        address = _int(row.get("address"), f"{w}.address")
        size = _int(row.get("size"), f"{w}.size", 2, MAX_BLOCK)
        rows_of_values = row.get("values")
        if not isinstance(rows_of_values, list) or not rows_of_values:
            raise ValueError(f"{w}.values must be a non-empty array")
        values, cursor = [], address
        for value in rows_of_values:
            values.extend(_parameters([value], f"{w}.values", contract=True))
            if value.get("address") != cursor or values[-1].value not in ("number", "integer", "enum"):
                raise ValueError(f"{w}: {values[-1].name} must be a number or an enum at {cursor}")
            cursor += _type_size(values[-1].type)
        if row.get("mark_address") != cursor or cursor + 1 != address + size or address + size > 65536:
            raise ValueError(f"{w} must end with its counter right after the values")
        if len({v.name for v in values}) != len(values) or any(b.id == ident for b in blocks):
            raise ValueError(f"{w} repeats a name")
        blocks.append(InputBlock(ident, _str(row.get("name"), f"{w}.name"), address, size, tuple(values)))
    return tuple(blocks)


def _check_profile(device: Device, where: str) -> None:
    if device.platform == "light":
        on = device.properties.get("on")
        if on is None or on.value != "bool" or not on.read:
            raise ValueError(f"{where} light requires a readable bool property 'on'")
        if "brightness" in device.properties and device.properties["brightness"].value != "integer":
            raise ValueError(f"{where} brightness must be an integer property")
    else:
        position = device.properties.get("position")
        if position is None or position.value == "bool" or not position.read:
            raise ValueError(f"{where} cover requires a readable numeric property 'position'")
        command = device.commands.get("set_position")
        if command is not None:
            names = tuple(p.name for p in command.parameters)
            if names not in (("position",), ("position", "tilt")):
                raise ValueError(f"{where} invalid set_position parameters")
            tilt = device.properties.get("tilt")
            if len(names) == 2 and (tilt is None or not tilt.read or tilt.value == "bool"):
                raise ValueError(f"{where} set_position requires readable numeric tilt")


# --- reading -------------------------------------------------------------------------------------------------------------
@dataclass
class Snapshot:
    """One read of the PLC: RUN, TaktRevision, segment markers and decoded property values."""
    running: bool
    revision: int
    marks: dict[str, int]
    values: dict[tuple[str, str], bool | int | float]


def read_snapshot(client: EpsnetClient, catalog: ExportCatalog) -> Snapshot:
    """RUN, TaktRevision and all read blocks in as few datagrams as possible (five frames each)."""
    blocks = [_RUN, (catalog.revision_point[0], catalog.revision_point[1], 4)]
    blocks += [(b.register, b.address, b.length) for b in catalog.reads]
    raw = client.read_blocks(blocks)
    running = bool(raw[0][0] & (1 << _RUN_BIT))
    revision = struct.unpack("<I", raw[1])[0]
    memory = sorted(zip(catalog.reads, raw[2:]), key=lambda entry: entry[0].address)

    def at(address: int, size: int) -> bytes:
        parts = bytearray()
        for block, data in memory:
            if block.address <= address < block.address + block.length:
                part = data[address - block.address:address - block.address + size - len(parts)]
                parts.extend(part)
                address += len(part)
                if len(parts) == size:
                    return bytes(parts)
        raise EpsnetError(f"address {address} is not in a read block")

    marks = {s.name: struct.unpack("<H", at(s.mark_address, 2))[0] for s in catalog.segments}
    values: dict[tuple[str, str], bool | int | float] = {}
    if revision == catalog.plc_revision:
        for device in catalog.devices:
            for property in device.properties.values():
                if property.read:
                    data = at(property.address, property.size)
                    values[(device.id, property.name)] = decode(property, data, catalog)
    return Snapshot(running, revision, marks, values)


def decode(property: Property, data: bytes, catalog: ExportCatalog | None = None):
    if property.value == "string":
        try:
            end = data.index(0)
            if catalog and catalog.string_bytes:
                return "".join(catalog.string_bytes[b] for b in data[:end])
            return data[:end].decode("utf-8")
        except (ValueError, TypeError):
            return None
    value = struct.unpack("<" + _FORMATS[property.type], data)[0]
    if property.type == "BOOL":
        return bool(value & (1 << property.bit))
    if isinstance(value, float) and not math.isfinite(value):
        if property.contract:
            return None
        raise EpsnetError(f"nonfinite value of property {property.name}")
    if property.value == "enum":
        return next((code for code, plc_value in property.options.items() if plc_value == value), None)
    if property.value == "time":
        if not 0 <= value < 86_400_000:
            return None
        return (_EPOCH + timedelta(milliseconds=value)).time().isoformat(timespec="milliseconds" if value % 1000 else "seconds")
    if property.value in ("date", "datetime"):
        try:
            instant = _EPOCH + timedelta(milliseconds=round(value * 1000))
            if property.value == "date":
                return instant.date().isoformat() if instant.time() == time() else None
            return instant.isoformat(timespec="milliseconds" if instant.microsecond else "seconds")
        except (OverflowError, ValueError):
            return None
    return value


@dataclass
class ExportState:
    """Last known values; update() reports the devices whose values changed.

    A segment whose marker did not change since the last read is skipped (the PLC has not finished a period of it);
    otherwise every property of the segment is compared with its previous value.
    """
    catalog: ExportCatalog
    marks: dict[str, int] = field(default_factory=dict)
    values: dict[tuple[str, str], bool | int | float] = field(default_factory=dict)

    def update(self, snapshot: Snapshot, force: bool = False) -> set[str]:
        """force: compare every segment even with an unchanged marker. The marker advances only at the end of a period, so a
        read right after a confirmed command usually still carries the old marker with the new values (block 7, CP-1001)."""
        if not snapshot.running:
            raise EpsnetError("PLC is not in RUN")
        if snapshot.revision != self.catalog.plc_revision:
            raise RevisionMismatchError(
                f"PLC runs build {snapshot.revision:08x}, entities.json belongs to {self.catalog.revision}; "
                "deploy the entities.json of the running program and reload")
        fresh = set(snapshot.marks) if force else {name for name, mark in snapshot.marks.items() if self.marks.get(name) != mark}
        self.marks.update(snapshot.marks)
        changed: set[str] = set()
        for device in self.catalog.devices:
            for property in device.properties.values():
                key = (device.id, property.name)
                if property.segment in fresh and key in snapshot.values and self.values.get(key) != snapshot.values[key]:
                    self.values[key] = snapshot.values[key]
                    changed.add(device.id)
        return changed


# --- commands ------------------------------------------------------------------------------------------------------------
def check_arguments(parameters: tuple[Parameter, ...], args: tuple) -> tuple[float, ...]:
    """Arguments as LREAL; bools as 0/1. Out-of-range values are refused here (the PLC refuses them too)."""
    if len(args) > len(parameters):
        raise CommandError(f"too many arguments ({len(args)} for {len(parameters)})")
    out = []
    for parameter, arg in zip(parameters, args):
        value = float(arg) if not isinstance(arg, bool) else float(int(arg))
        if not math.isfinite(value):
            raise CommandError(f"{parameter.name}: value must be finite")
        if parameter.value != "real" and value != int(value):
            raise CommandError(f"{parameter.name}: value must be an integer")
        if (parameter.min is not None and value < parameter.min) or (parameter.max is not None and value > parameter.max):
            raise CommandError(f"{parameter.name}: {arg} is outside {parameter.min} .. {parameter.max}")
        out.append(value)
    return tuple(out)


def contract_arguments(parameters: tuple[Parameter, ...], args: tuple, catalog: ExportCatalog) -> tuple[float, ...]:
    if len(args) != len(parameters):
        raise CommandError(f"expected {len(parameters)} arguments, got {len(args)}")
    values = []
    for parameter, value in zip(parameters, args):
        kind = parameter.value
        try:
            if kind == "string":
                raise ValueError("text command arguments are unsupported")
            if kind == "enum":
                if not isinstance(value, str) or value not in parameter.options:
                    raise ValueError("unknown enum code")
                value = parameter.options[value]
            elif kind == "bool":
                if type(value) is not bool:
                    raise ValueError("requires a boolean")
                value = int(value)
            elif kind == "time":
                if not isinstance(value, str) or not _TIME.fullmatch(value):
                    raise ValueError("requires a local time HH:mm:ss[.fff]")
                parsed = time.fromisoformat(value)
                value = ((parsed.hour * 60 + parsed.minute) * 60 + parsed.second) * 1000 + parsed.microsecond // 1000
            elif kind in ("date", "datetime"):
                if not isinstance(value, str):
                    raise ValueError("requires a local ISO date or date and time")
                day, separator, clock = value.partition("T")
                if not _DATE.fullmatch(day) or (kind == "date" and separator) or (kind == "datetime" and not _TIME.fullmatch(clock)):
                    raise ValueError("requires a local ISO date or date and time")
                instant = datetime.combine(date.fromisoformat(day), time.fromisoformat(clock) if clock else time())
                delta = instant - _EPOCH
                value = (delta.days * 86400 + delta.seconds) * 1000 + delta.microseconds // 1000
            elif type(value) not in (int, float):
                raise ValueError("requires a number")
            if not math.isfinite(value):
                raise ValueError("requires a finite number")
            if (kind not in ("real", "number") or parameter.type not in ("REAL", "LREAL")) and value != int(value):
                raise ValueError("requires a whole number")
            if parameter.min is not None and value < parameter.min or parameter.max is not None and value > parameter.max:
                raise ValueError(f"is outside {parameter.min} .. {parameter.max}")
            values.append(float(value))
        except (ValueError, KeyError, OverflowError) as error:
            raise CommandError(f"{parameter.name}: {error}") from error
    return tuple(values)


def mailbox_image(mailbox: Mailbox, revision: int, command: int, args: tuple[float, ...], seq: int,
                  boot: int, ticket: int, token: int) -> tuple[int, bytes]:
    """Address and bytes of epoch … seq: unused arguments are NaN (the PLC reports a missing argument)."""
    start = mailbox.members["epoch"][0]
    end = mailbox.members["seq"][0] + 2
    image = bytearray(end - start)

    def put(member: str, value) -> None:
        address, kind = mailbox.members[member]
        struct.pack_into("<" + _FORMATS[kind], image, address - start, value)

    put("epoch", boot)
    put("grant", ticket)
    put("token", token)
    put("rev", revision)
    put("cmd", command)
    for i in range(1, mailbox.arguments + 1):
        put(f"arg{i}", args[i - 1] if i <= len(args) else math.nan)
    put("seq", seq)
    return start, bytes(image)


_locks = WeakValueDictionary()
_registry_lock = Lock()


def controller_lock(controller_id: str):
    """Serialize local writers across clients, reloads and cancelled executor jobs."""
    with _registry_lock:
        return _locks.setdefault(controller_id, RLock())


def send_command(client: EpsnetClient, catalog: ExportCatalog, device_id: str, name: str, args: tuple = (),
                 timeout: float = 2.0, poll: float = 0.02, *, before_write=None) -> int:
    with controller_lock(catalog.controller_id):
        return _send_locked(client, catalog, device_id, name, args, timeout, poll, before_write=before_write)


def _send_locked(client: EpsnetClient, catalog: ExportCatalog, device_id: str, name: str, args: tuple = (),
                 timeout: float = 2.0, poll: float = 0.02, *, before_write=None) -> int:
    """Send one command through the Home Assistant mailbox and return the result code of the PLC.

    Reads ack and TaktRevision first: with another build in the PLC nothing is written (RevisionMismatchError).
    seq = ack + 1 (0 skipped); a command whose ack does not arrive in time is not repeated (CommandError).
    """
    box = catalog.mailbox
    if box is None:
        raise CommandError("the catalog has no Home Assistant mailbox")
    device = catalog.device(device_id)
    target = device.command_of(name)
    if target is None:
        raise CommandError(f"{device_id} has no command {name!r}")
    command, parameters = target
    if command is None:
        raise CommandError(f"{device_id}.{name} is written directly, the PLC does not take it from the mailbox")
    values = contract_arguments(parameters, args, catalog) if device.contract_id else check_arguments(parameters, args)
    if len(values) > box.arguments:
        raise CommandError("the mailbox has fewer arguments than the command")
    ack_address = box.members["ack"][0]
    checks = [(catalog.revision_point[0], catalog.revision_point[1], 4), (box.register, ack_address, _RECEIPT.size)]
    start = box.members["epoch"][0]
    checks.extend([(box.register, start, box.members["cmd"][0] + 2 - start),
                   (box.register, box.members["seq"][0], 2)])
    head = client.read_blocks(checks)
    plc = struct.unpack("<I", head[0])[0]
    if plc != catalog.plc_revision:
        raise RevisionMismatchError(f"PLC runs build {plc:08x}, entities.json belongs to {catalog.revision}; no command was sent")
    ack, _, boot, ticket, *_ = _RECEIPT.unpack(head[1])
    if not boot:
        raise CommandError("the Home Assistant mailbox is not initialized")
    if any(head[2]) or struct.unpack("<H", head[3])[0] != ack:
        raise CommandError("the Home Assistant mailbox is busy")
    seq = ack % 65535 + 1
    token = secrets.randbelow(0xffffffff) + 1
    address, image = mailbox_image(box, catalog.plc_revision, command, values, seq, boot, ticket, token)
    if before_write is not None:
        before_write()
    client.write_bytes(box.register, address, image)
    deadline = monotonic() + timeout
    while True:
        receipt = client.read_blocks([(box.register, ack_address, _RECEIPT.size)])[0]
        ack, result, epoch, current, _, _, grant, owner = _RECEIPT.unpack(receipt)
        if (epoch, grant, owner, ack) == (boot, ticket, token, seq):
            return result
        if epoch != boot or current != ticket:
            raise CommandError("PLC restarted or another command was served; result unknown, not repeated")
        if monotonic() > deadline:
            raise CommandError("PLC did not confirm the command (ack ≠ seq); its result is unknown, not repeated")
        sleep(poll)


# --- values from HA (D-105) ------------------------------------------------------------------------------------------------
def read_identity(client: EpsnetClient) -> tuple[int, int]:
    return struct.unpack("<HH", client.read_blocks([_IDENTITY])[0])


def _check_program(client: EpsnetClient, catalog: ExportCatalog, identity: tuple[int, int], *blocks) -> list[bytes]:
    """One read before a write to an address: RUN, TaktRevision and the identity of the upload, then the given blocks.

    TaktRevision covers the sources; the addresses come from Mosaic, so the identity of the upload is checked too."""
    run, revision, upload, *rest = client.read_blocks([_RUN, (*catalog.revision_point, 4), _IDENTITY, *blocks])
    if not run[0] & (1 << _RUN_BIT):
        raise EpsnetError("PLC is not in RUN; nothing was written")
    plc = struct.unpack("<I", revision)[0]
    if plc != catalog.plc_revision:
        raise RevisionMismatchError(f"PLC runs build {plc:08x}, entities.json belongs to {catalog.revision}; nothing was written")
    if struct.unpack("<HH", upload) != tuple(identity):
        raise RevisionMismatchError("a program was uploaded to the PLC since the catalog was read; nothing was written")
    return rest


def write_input(client: EpsnetClient, catalog: ExportCatalog, block_id: str, values: Mapping[str, Any],
                identity: tuple[int, int], *, before_write=None) -> None:
    """Write all values of a block and its counter with one request, which the PLC takes over between two cycles.

    Nothing is written when a value is missing, unknown or invalid, or when the PLC runs another program than the one the catalog
    was read with.
    """
    with controller_lock(catalog.controller_id):
        block = next((b for b in catalog.input_blocks if b.id == block_id), None)
        if block is None:
            raise CommandError(f"the program has no input block {block_id!r}")
        names = [v.name for v in block.values]
        if missing := [n for n in names if n not in values]:
            raise CommandError(f"{block_id}: missing values {', '.join(missing)}; nothing was written")
        if unknown := [str(n) for n in values if n not in names]:
            raise CommandError(f"{block_id}: unknown values {', '.join(unknown)}; nothing was written")
        numbers = contract_arguments(block.values, tuple(values[n] for n in names), catalog)
        image = b"".join(struct.pack("<" + _FORMATS[v.type], n if v.type in ("REAL", "LREAL") else int(n))
                         for v, n in zip(block.values, numbers))
        mark, = _check_program(client, catalog, identity, ("R", block.address + block.size - 1, 1))
        if before_write is not None:
            before_write()
        client.write_bytes("R", block.address, image + bytes(((mark[0] + 1) & 255,)))


# --- direct commands (D-106) -----------------------------------------------------------------------------------------------
@dataclass(frozen=True)
class _Bit:
    """The symbol EpsnetClient.write_bool takes."""
    register: str
    address: int
    bit: int
    data_type: str = "BOOL"


def _direct_image(direct: DirectWrite, parameters: tuple[Parameter, ...], numbers: tuple[float, ...]) -> bytes:
    image = b""
    for value in direct.values:
        if value.parameter is None:
            image += _pack(value.type, value.constant)
            continue
        parameter, number = parameters[value.parameter], numbers[value.parameter]
        if parameter.value in ("date", "datetime"):
            number /= 1000   # the PLC keeps seconds
        image += _pack(value.type, number)
    return image


def write_direct(client: EpsnetClient, catalog: ExportCatalog, device_id: str, name: str, args: tuple, identity: tuple[int, int],
                 *, before_write=None, timeout: float = 1.0, poll: float = 0.01) -> None:
    """Assign the variables of a command with one write. The accepted write is the confirmation; an uncertain one is not repeated.

    Range and type are checked here, because the PLC does not check them. The function returns after the PLC finished a cycle with the
    new value, so that the next read shows its effect."""
    with controller_lock(catalog.controller_id):
        device = catalog.device(device_id)
        direct, target = device.direct_of(name), device.command_of(name)
        if direct is None or target is None:
            raise CommandError(f"{device_id} has no direct command {name!r}")
        image = _direct_image(direct, target[1], contract_arguments(target[1], args, catalog))
        _check_program(client, catalog, identity)
        if before_write is not None:
            before_write()
        if direct.bit is not None:
            client.write_bool(_Bit(direct.register, direct.address, direct.bit), bool(image[0]))
        else:
            client.write_bytes(direct.register, direct.address, image)
        deadline = monotonic() + timeout
        start = client.read_blocks([_CYCLES])[0]
        while client.read_blocks([_CYCLES])[0] == start and monotonic() < deadline:
            sleep(poll)
