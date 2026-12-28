"""Strict, dependency-free readers for the Takt catalog and .pub files."""

from __future__ import annotations

from dataclasses import dataclass
import json
import re
from typing import Mapping


@dataclass(frozen=True)
class PubSymbol:
    name: str
    register: str
    address: int
    data_type: str
    bit: int | None = None
    access: str | None = None


@dataclass(frozen=True)
class EntitySpec:
    id: str
    name: str
    platform: str
    symbol: str
    unit: str | None = None
    device_class: str | None = None
    state_class: str | None = None
    command_symbol: str | None = None


@dataclass(frozen=True)
class Catalog:
    schema_version: int
    revision: str
    controller_id: str
    name: str
    entities: tuple[EntitySpec, ...]
    # Expected PLC build number when the .pub exports TaktRevision; None disables the check.
    plc_revision: int | None = None


# A Takt-generated program publishes its build number here; the catalog revision is the same number in hex.
TAKT_REVISION_SYMBOL = "TaktRevision"
_TAKT_REVISION_HEX = re.compile(r"[0-9a-fA-F]{8}\Z")
# Names the integration adds to its own reads; a catalog entity must not use them.
_RESERVED_SYMBOLS = frozenset({"__plc_run", "__takt_revision"})

# Mosaic .pub storage letters: B=byte, W=16-bit, L=32-bit integer, F=REAL, D=8-byte (DATE/LREAL).
_TYPES = {"BOOL": ("B", 1), "REAL": ("F", 4), "USINT": ("B", 1), "BYTE": ("B", 1),
          "UINT": ("W", 2), "INT": ("W", 2), "WORD": ("W", 2), "DINT": ("L", 4),
          "UDINT": ("L", 4), "DWORD": ("L", 4), "DATE": ("D", 8), "SINT": ("B", 1), "LREAL": ("D", 8)}
_SENSOR_TYPES = frozenset(_TYPES) - {"BOOL"}
# Text: Mosaic writes STRING[N] with storage B; N characters plus a terminating zero, CP1250 (Takt D-052).
_STRING = re.compile(r"STRING\[(?P<capacity>\d+)\]\Z")
MAX_STRING_CAPACITY = 255


def string_capacity(data_type: str) -> int | None:
    """N of a STRING[N] .pub type, None for any other type."""
    match = _STRING.fullmatch(data_type)
    return int(match.group("capacity")) if match else None


def type_width(data_type: str) -> int:
    """Bytes occupied by a supported .pub type (STRING[N] = N + 1)."""
    capacity = string_capacity(data_type)
    return capacity + 1 if capacity is not None else _TYPES[data_type][1]


def is_sensor_type(data_type: str) -> bool:
    return data_type in _SENSOR_TYPES or string_capacity(data_type) is not None
_PLATFORMS = ("sensor", "binary_sensor", "light", "switch", "button")
# Platforms that may write to the PLC; each needs an explicit catalog command symbol.
_CONTROL_PLATFORMS = frozenset({"light", "switch", "button"})
_READ_REGISTERS = frozenset({"R", "X", "Y"})
_ID = re.compile(r"[a-z0-9_]+\Z")
_PUB_ROW = re.compile(
    r"^(?P<name>[^\s;]+)\s+(?P<register>\S+)\s+(?P<storage>\S+)\s+"
    r"(?P<address>\d+)(?:\s+\.(?P<bit>\d+))?\s+(?P<type>\S+)"
    r"(?:\s+(?P<access>\S+))?\s*$"
)


def parse_pub(text: str) -> dict[str, PubSymbol]:
    """Parse Foxtrot .pub exports with data, input and output registers."""
    result: dict[str, PubSymbol] = {}
    for line_number, raw in enumerate(text.lstrip("\ufeff").splitlines(), 1):
        # Mosaic appends descriptions and export metadata after a semicolon.
        line = raw.partition(";")[0].strip()
        if not line:
            continue
        match = _PUB_ROW.fullmatch(line)
        if not match:
            raise ValueError(f"invalid .pub row at line {line_number}: {raw!r}")
        name, register, storage, addr, bit_s, type_name = (match.group(k) for k in
            ("name", "register", "storage", "address", "bit", "type"))
        if register not in _READ_REGISTERS:
            raise ValueError(f"unsupported register {register!r} at line {line_number}")
        if name in result:
            raise ValueError(f"duplicate .pub symbol {name!r} at line {line_number}")
        bit = int(bit_s) if bit_s is not None else None
        capacity = string_capacity(type_name)
        if capacity is not None:
            if storage != "B":
                raise ValueError(f"storage {storage!r} does not match {type_name} at line {line_number}")
            if not 1 <= capacity <= MAX_STRING_CAPACITY:
                raise ValueError(f"STRING capacity must be 1..{MAX_STRING_CAPACITY} at line {line_number}")
        if type_name in _TYPES and storage != _TYPES[type_name][0]:
            raise ValueError(f"storage {storage!r} does not match {type_name} at line {line_number}")
        if type_name not in _TYPES and storage not in {"B", "F", "W", "L", "D"}:
            raise ValueError(f"unsupported storage {storage!r} at line {line_number}")
        if type_name == "BOOL":
            if bit is None or bit > 7:
                raise ValueError(f"BOOL requires bit 0..7 at line {line_number}")
        elif bit is not None:
            raise ValueError(f"non-BOOL symbol cannot have a bit at line {line_number}")
        result[name] = PubSymbol(name, register, int(addr), type_name, bit, match.group("access"))
    return result


def parse_catalog(text: str, symbols: Mapping[str, PubSymbol]) -> Catalog:
    """Parse and validate the version-1 entity catalog JSON."""
    try:
        doc = json.loads(text)
    except (json.JSONDecodeError, TypeError) as exc:
        raise ValueError(f"invalid catalog JSON: {exc}") from exc
    if not isinstance(doc, dict):
        raise ValueError("catalog root must be an object")
    _keys(doc, {"schema_version", "revision", "controller_id", "name", "entities"}, "catalog")
    if type(doc.get("schema_version")) is not int or doc["schema_version"] != 1:
        raise ValueError("schema_version must be 1")
    for field in ("revision", "controller_id", "name"):
        if not isinstance(doc.get(field), str) or not doc[field].strip():
            raise ValueError(f"{field} must be a non-empty string")
    if not _ID.fullmatch(doc["controller_id"]):
        raise ValueError("controller_id must contain lowercase letters, digits, and underscores")
    plc_revision = None
    takt = symbols.get(TAKT_REVISION_SYMBOL)
    if takt is not None:
        if (takt.register != "R" or takt.data_type != "UDINT" or takt.bit is not None
                or not 0 <= takt.address <= 65536 - _TYPES["UDINT"][1]):
            raise ValueError(f"{TAKT_REVISION_SYMBOL} in .pub must be an R UDINT within the EPSNET byte address range")
        if not _TAKT_REVISION_HEX.fullmatch(doc["revision"]):
            raise ValueError(f".pub exports {TAKT_REVISION_SYMBOL}, so revision must be exactly 8 hex digits "
                             f"(the PLC build number), got {doc['revision']!r}")
        plc_revision = int(doc["revision"], 16)
    rows = doc.get("entities")
    if not isinstance(rows, list):
        raise ValueError("entities must be an array")
    if not 1 <= len(rows) <= 4096:
        raise ValueError("entities must contain between 1 and 4096 entries")
    entities: list[EntitySpec] = []
    seen: set[str] = set()
    for i, row in enumerate(rows):
        where = f"entities[{i}]"
        if not isinstance(row, dict):
            raise ValueError(f"{where} must be an object")
        _keys(row, {"id", "name", "platform", "symbol", "unit", "device_class", "state_class", "command_symbol"}, where)
        for field in ("id", "name", "platform", "symbol"):
            if not isinstance(row.get(field), str) or not row[field].strip():
                raise ValueError(f"{where}.{field} must be a non-empty string")
        ident = row["id"]
        if not _ID.fullmatch(ident):
            raise ValueError(f"{where}.id must contain lowercase letters, digits, and underscores")
        if ident in seen:
            raise ValueError(f"duplicate entity id {ident!r}")
        seen.add(ident)
        platform = row["platform"]
        if platform not in _PLATFORMS:
            raise ValueError(f"{where}.platform must be sensor, binary_sensor, light, switch or button")
        symbol_name = row["symbol"]
        sym = symbols.get(symbol_name)
        if sym is None:
            raise ValueError(f"{where} references unknown symbol {symbol_name!r}")
        if sym.register not in _READ_REGISTERS:
            raise ValueError(f"{where} symbol must use an R, X or Y register")
        if symbol_name in _RESERVED_SYMBOLS:
            raise ValueError(f"{symbol_name} is reserved for PLC runtime status")
        if platform != "sensor" and sym.data_type != "BOOL":
            raise ValueError(f"{where} {platform} requires a BOOL symbol")
        if platform == "sensor" and not is_sensor_type(sym.data_type):
            raise ValueError(f"{where} sensor requires a numeric, DATE or STRING[N] symbol")
        width = type_width(sym.data_type)
        if not 0 <= sym.address <= 65536 - width:
            raise ValueError(f"{where} symbol exceeds the EPSNET byte address range")
        extras: dict[str, str | None] = {}
        for field in ("unit", "device_class", "state_class"):
            value = row.get(field)
            if value is not None and (not isinstance(value, str) or not value.strip()):
                raise ValueError(f"{where}.{field} must be a non-empty string when present")
            extras[field] = value
        if platform == "binary_sensor" and (extras["unit"] or extras["state_class"]):
            raise ValueError(f"{where} binary_sensor cannot define unit or state_class")
        if sym.data_type == "DATE" and (extras["device_class"] != "date" or extras["unit"] or extras["state_class"]):
            raise ValueError(f"{where} DATE requires device_class 'date' and cannot define unit or state_class")
        if string_capacity(sym.data_type) is not None and any(extras.values()):
            # Home Assistant rejects unit and state_class for text; device_class enum would need its options.
            raise ValueError(f"{where} STRING text sensor cannot define unit, device_class or state_class")
        command_name = row.get("command_symbol")
        if platform in _CONTROL_PLATFORMS:
            if any(extras.values()):
                raise ValueError(f"{where} {platform} cannot define sensor metadata")
            if not isinstance(command_name, str) or not command_name.strip():
                raise ValueError(f"{where} {platform} requires command_symbol")
            command = symbols.get(command_name)
            if command is None:
                raise ValueError(f"{where} references unknown command symbol {command_name!r}")
            if platform == "button" and command.data_type != "BOOL":
                # A button only sets a request bit that the PLC clears after acting on it.
                raise ValueError(f"{where} button command_symbol must be the same state bit")
            if command.data_type == "BOOL":
                if command.register not in {"R", "Y"}:
                    raise ValueError(f"{where} BOOL command_symbol must use an R or Y register")
                if command_name != symbol_name or command.bit is None or not 0 <= command.bit <= 7:
                    raise ValueError(f"{where} BOOL command_symbol must be the same state bit")
            elif command.register != "R" or command.data_type != "USINT" or command.bit is not None:
                raise ValueError(f"{where} command_symbol must be the state BOOL or a full-byte R USINT")
            if command.access not in ("PUB_IN", "PUB_INOUT"):
                raise ValueError(f"{where} command_symbol must be exported writable in .pub")
            if not 0 <= command.address <= 65535:
                raise ValueError(f"{where} command exceeds the EPSNET byte address range")
        elif command_name is not None:
            raise ValueError(f"{where} only light, switch or button may define command_symbol")
        entities.append(EntitySpec(ident, row["name"], platform, symbol_name, **extras, command_symbol=command_name))
    for entity in entities:
        if entity.command_symbol is None:
            continue
        command = symbols[entity.command_symbol]
        if command.data_type != "USINT":
            continue
        for state in (symbols[e.symbol] for e in entities):
            state_width = type_width(state.data_type)
            if state.register == "R" and state.address <= command.address < state.address + state_width:
                raise ValueError("command_symbol overlaps a selected state symbol")
    return Catalog(doc["schema_version"], doc["revision"], doc["controller_id"], doc["name"], tuple(entities),
                   plc_revision)


def _keys(value: dict, allowed: set[str], where: str) -> None:
    unknown = set(value) - allowed
    if unknown:
        raise ValueError(f"{where} has unknown field(s): {', '.join(sorted(unknown))}")
