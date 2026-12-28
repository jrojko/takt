"""Load the catalog and .pub, from the PLC (//TAKT, D-095) or from files; this module needs no HA runtime."""

from __future__ import annotations

from dataclasses import dataclass, replace
import json
from pathlib import Path
import struct
from typing import Callable

from .catalog import Catalog, PubSymbol, parse_catalog, parse_pub
from .epsnet import EpsnetError
from .export import SCHEMA_VERSIONS, ExportCatalog, parse_export, read_identity, schema_version

PLC_CATALOG = "//TAKT/ENTITIES.JSN"   # written by takt mosaic-verify into "export": { "haDirectory" }, sent by Mosaic
PLC_PUB = "//TAKT/VAR.PUB"             # the .pub of the same compile, only when entities.json has version-1 entities
MAX_CATALOG = 1024 * 1024
MAX_PUB = 2 * 1024 * 1024


class StaleCatalogError(EpsnetError):
    """//TAKT/ENTITIES.JSN belongs to another build than the PLC runs (e.g. a program uploaded without haDirectory)."""


@dataclass(frozen=True)
class LoadedFiles:
    """catalog: version-1 entities (from a version-1 file, or the entities[] of a version-2 file), or None.
    export: devices of the Takt export (version 2 only), or None.
    identity: S70..S73 of the PLC before the catalog was downloaded from it; None for files copied by hand."""
    catalog: Catalog | None
    symbols: dict[str, PubSymbol]
    export: ExportCatalog | None
    identity: tuple[int, int] | None = None

    @property
    def controller_id(self) -> str:
        return self.export.controller_id if self.export else self.catalog.controller_id

    @property
    def name(self) -> str:
        return self.export.name if self.export else self.catalog.name


def _read_bounded(path: str | Path, limit: int) -> bytes:
    with Path(path).open("rb") as stream:
        data = stream.read(limit + 1)
    if len(data) > limit:
        raise ValueError(f"File exceeds {limit} bytes: {path}")
    return data


def _read_pub(pub_path: str | Path) -> dict[str, PubSymbol]:
    return _decode_pub(_read_bounded(pub_path, MAX_PUB))


def _decode_pub(pub_bytes: bytes) -> dict[str, PubSymbol]:
    try:
        pub_text = pub_bytes.decode("utf-8-sig")
    except UnicodeDecodeError:
        pub_text = pub_bytes.decode("cp1250")
    return parse_pub(pub_text)


def load_files(
    catalog_path: str | Path, pub_path: str | Path
) -> tuple[Catalog, dict[str, PubSymbol]]:
    """Read a version-1 catalog (UTF-8 JSON) and Mosaic's UTF-8 or Windows-1250 public map."""
    symbols = _read_pub(pub_path)
    catalog = parse_catalog(
        _read_bounded(catalog_path, 1024 * 1024).decode("utf-8-sig"), symbols
    )
    return catalog, symbols


def load_any(catalog_path: str | Path, pub_path: str | Path | None) -> LoadedFiles:
    """entities.json version 1 (needs the .pub) or version 2 and 3 of takt mosaic-verify.

    A version-2 file needs the .pub only when it carries version-1 entities (entities[]); its devices have the addresses
    of the build in the file itself."""
    text = _read_bounded(catalog_path, MAX_CATALOG).decode("utf-8-sig")
    if pub_path is None or not Path(pub_path).is_file():
        return parse_any(text, None)
    return parse_any(text, lambda: _read_bounded(pub_path, MAX_PUB))


def fetch_from_plc(client) -> LoadedFiles:
    """Download //TAKT/ENTITIES.JSN (and //TAKT/VAR.PUB when needed) from the PLC.

    A version-2 catalog is checked against TaktRevision of the PLC: another build raises StaleCatalogError.
    EpsnetFileNotFound when the PLC has no catalog (the program was uploaded without "export": { "haDirectory" })."""
    identity = read_identity(client)
    text = client.read_file(PLC_CATALOG, MAX_CATALOG).decode("utf-8-sig")
    loaded = parse_any(text, lambda: client.read_file(PLC_PUB, MAX_PUB))
    if loaded.export is not None:
        raw = client.read_blocks([(loaded.export.revision_point[0], loaded.export.revision_point[1], 4)])[0]
        running = struct.unpack("<I", raw)[0]
        if running != loaded.export.plc_revision:
            raise StaleCatalogError(f"PLC runs build {running:08x}, {PLC_CATALOG} belongs to {loaded.export.revision}")
    return replace(loaded, identity=identity)


def parse_any(text: str, pub: Callable[[], bytes] | None) -> LoadedFiles:
    """entities.json text of version 1, 2 or 3; pub reads the bytes of the .pub when the catalog needs it (None: none)."""
    version = schema_version(text)
    if version is not None and version > max(SCHEMA_VERSIONS):
        raise ValueError(f"catalog version {version} needs a newer TaktHA (this one reads up to {max(SCHEMA_VERSIONS)})")
    if version not in SCHEMA_VERSIONS:
        if pub is None:
            raise ValueError("a version-1 catalog needs the .pub of the running program")
        symbols = _decode_pub(pub())
        return LoadedFiles(parse_catalog(text, symbols), symbols, None)
    export = parse_export(text)
    if not export.legacy_entities:
        return LoadedFiles(None, {}, export)
    if pub is None:
        raise ValueError("entities.json has version-1 entities; they need the .pub of the running program")
    symbols = _decode_pub(pub())
    legacy = parse_catalog(json.dumps({
        "schema_version": 1, "revision": export.revision, "controller_id": export.controller_id,
        "name": export.name, "entities": list(export.legacy_entities),
    }), symbols)
    return LoadedFiles(legacy, symbols, export)
