"""One checked read of the selected values; this module needs no HA runtime."""

from __future__ import annotations

from typing import Mapping

from .catalog import TAKT_REVISION_SYMBOL, Catalog, PubSymbol
from .epsnet import EpsnetClient, EpsnetError, EpsnetValue

_RUN_POINT = PubSymbol("__plc_run", "S", 2, "BOOL", 2)
_REVISION_POINT = "__takt_revision"


class ProgramMismatchError(EpsnetError):
    """The running PLC program no longer matches the loaded .pub/catalog; reload is required."""


def revision_point(catalog: Catalog, symbols: Mapping[str, PubSymbol]) -> PubSymbol | None:
    """Return the TaktRevision read point, or None when the catalog has no build check."""
    if catalog.plc_revision is None:
        return None
    takt = symbols[TAKT_REVISION_SYMBOL]
    # Own name so an entity may also show TaktRevision without a clash in the result.
    return PubSymbol(_REVISION_POINT, takt.register, takt.address, takt.data_type)


def read_checked_snapshot(
    client: EpsnetClient,
    points: tuple[PubSymbol, ...],
    known_identity: tuple[int, int] | None,
    plc_revision: tuple[PubSymbol, int] | None = None,
) -> tuple[dict[str, EpsnetValue], tuple[int, int]]:
    """Read points with RUN in one pass, bracketed by program identity reads.

    plc_revision is (TaktRevision read point, expected build number) or None.
    Raises ProgramMismatchError when the program changed or belongs to a different build.
    """
    before = client.read_program_identity()
    if known_identity is not None and before != known_identity:
        raise ProgramMismatchError("PLC program changed; update the .pub file and reload the integration")
    extra = (_RUN_POINT,) if plc_revision is None else (_RUN_POINT, plc_revision[0])
    values = client.read_values((*points, *extra))
    after = client.read_program_identity()
    if before != after:
        raise ProgramMismatchError("PLC program changed during the read; update .pub and reload")
    running = values.pop(_RUN_POINT.name)
    actual = values.pop(_REVISION_POINT, None)
    if not running:
        raise EpsnetError("PLC is not in RUN")
    if plc_revision is not None and actual != plc_revision[1]:
        shown = f"{actual:08x}" if isinstance(actual, int) else repr(actual)
        raise ProgramMismatchError(
            f"Catalog belongs to a different PLC program build: catalog revision {plc_revision[1]:08x}, "
            f"PLC {TAKT_REVISION_SYMBOL} {shown}; deploy the matching entities.json and .pub and reload"
        )
    return values, after
