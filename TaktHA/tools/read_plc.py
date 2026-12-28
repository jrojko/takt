"""Validate metadata and read exactly the selected values without Home Assistant.

This command contains no PLC write path and does not acquire a management session.
"""

import argparse
from datetime import date
import json
from pathlib import Path
import sys
import types

# Import the dependency-free modules without executing HA's integration entry point.
_PACKAGE = Path(__file__).resolve().parents[1] / "custom_components" / "takt"
_namespace = types.ModuleType("takt")
_namespace.__path__ = [str(_PACKAGE)]
sys.modules["takt"] = _namespace

from takt.epsnet import EpsnetClient, EpsnetError  # noqa: E402
from takt.catalog import PubSymbol  # noqa: E402,F401 - re-exported for the benchmark tools
from takt.files import load_files  # noqa: E402
from takt.snapshot import read_checked_snapshot, revision_point  # noqa: E402


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--host", help="PLC IPv4 address; omit with --validate-only")
    parser.add_argument("--port", type=int, default=61682)
    parser.add_argument("--station", type=int, default=1)
    parser.add_argument("--catalog", type=Path, required=True)
    parser.add_argument("--pub", type=Path, required=True)
    parser.add_argument("--validate-only", action="store_true")
    args = parser.parse_args()
    try:
        catalog, symbols = load_files(args.catalog, args.pub)
        if not catalog.entities:
            raise ValueError("Catalog contains no entities")
        result = {
            "controller_id": catalog.controller_id,
            "catalog_revision": catalog.revision,
            # Build check against the PLC's TaktRevision; off unless the .pub exports it.
            "plc_revision_check": catalog.plc_revision is not None,
            "entities": [
                {"id": e.id, "symbol": e.symbol, "type": symbols[e.symbol].data_type}
                for e in catalog.entities
            ],
        }
        if not args.validate_only:
            if not args.host:
                parser.error("--host is required unless --validate-only is used")
            client = EpsnetClient(args.host, port=args.port, station=args.station)
            selected = tuple({e.symbol: symbols[e.symbol] for e in catalog.entities}.values())
            point = revision_point(catalog, symbols)
            values, after = read_checked_snapshot(
                client, selected, None, None if point is None else (point, catalog.plc_revision)
            )
            result["program_identity"] = {"code_crc": after[0], "header_crc": after[1]}
            result["values"] = values
        print(json.dumps(result, ensure_ascii=True, indent=2, default=date.isoformat))
        return 0
    except (OSError, ValueError, EpsnetError) as err:
        print(f"Reading failed: {err}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
