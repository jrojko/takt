"""One serialized read cycle shared by all entities."""

from dataclasses import dataclass
from datetime import timedelta
import logging
from threading import Event
from time import monotonic, sleep

from homeassistant.config_entries import ConfigEntry
from homeassistant.core import HomeAssistant
from homeassistant.exceptions import HomeAssistantError, ServiceValidationError
from homeassistant.helpers.update_coordinator import DataUpdateCoordinator, UpdateFailed

from .catalog import Catalog, EntitySpec, PubSymbol
from .const import DOMAIN
from .epsnet import EpsnetClient, EpsnetError, EpsnetValue
from .export import (
    CommandError, ExportState, RevisionMismatchError, controller_lock, read_identity, read_snapshot, send_command, write_direct,
    write_input,
)
from .snapshot import ProgramMismatchError, read_checked_snapshot, revision_point

_LOGGER = logging.getLogger(__name__)


@dataclass(frozen=True)
class PreserveAxis:
    name: str


class FoxtrotCoordinator(DataUpdateCoordinator[dict[str, EpsnetValue]]):
    """Keep last-known values unavailable after a read failure or program change."""

    def __init__(
        self,
        hass: HomeAssistant,
        entry: ConfigEntry,
        client: EpsnetClient,
        catalog: Catalog,
        symbols: dict[str, PubSymbol],
        scan_interval: int,
    ) -> None:
        super().__init__(
            hass,
            _LOGGER,
            name=DOMAIN,
            config_entry=entry,
            update_interval=timedelta(seconds=scan_interval),
            always_update=False,
        )
        self.client = client
        self.catalog = catalog
        self.symbols = tuple({e.symbol: symbols[e.symbol] for e in catalog.entities}.values())
        self.command_symbols = {
            e.id: symbols[e.command_symbol]
            for e in catalog.entities if e.command_symbol is not None
        }
        # Build check: only a Takt-generated .pub exports TaktRevision.
        point = revision_point(catalog, symbols)
        self._plc_revision = None if point is None else (point, catalog.plc_revision)
        # A cancelled async caller must not let polling overlap a running worker.
        self._io_lock = controller_lock(catalog.controller_id)
        self.retired = Event()
        self._program_identity: tuple[int, int] | None = None
        self._program_changed = False
        self._program_error = ""
        # catalog downloaded from the PLC: a program change reloads the entry, which downloads the new catalog
        self.auto_reload = False
        self._reload_requested = False
        self.unique_ids: set[str] = set()   # entities created by this setup (the rest of the registry is removed)

    def _request_reload(self, err: Exception) -> None:
        """Reload the entry once after a program change seen by a running coordinator (not during the first refresh,
        where the failed setup is retried by HA)."""
        if not self.auto_reload or self._reload_requested or self.data is None or self.config_entry is None:
            return
        self._reload_requested = True
        _LOGGER.info("%s: %s; downloading the catalog from the PLC again", self.config_entry.title, err)
        self.hass.config_entries.async_schedule_reload(self.config_entry.entry_id)

    def _read_snapshot(self) -> dict[str, EpsnetValue]:
        with self._io_lock:
            return self._read_snapshot_locked()

    def _read_snapshot_locked(self) -> dict[str, EpsnetValue]:
        # A program change or a build mismatch latches until the integration is reloaded.
        if self._program_changed:
            raise EpsnetError(self._program_error)
        try:
            values, self._program_identity = read_checked_snapshot(
                self.client, self.symbols, self._program_identity, self._plc_revision
            )
        except ProgramMismatchError as err:
            self._program_changed = True
            self._program_error = str(err)
            raise
        return values

    def _check_active(self) -> None:
        if self.retired.is_set():
            raise EpsnetError("Catalog unloaded, command cancelled")

    def _execute_command(self, spec: EntitySpec, value: int) -> dict[str, EpsnetValue]:
        with self._io_lock:
            self._check_active()
            # light/switch: 1 = on, 2 = off; button: only 1 (set the PLC request bit).
            allowed = (1,) if spec.platform == "button" else (1, 2)
            if (spec not in self.catalog.entities
                    or spec.platform not in ("light", "switch", "button")
                    or spec.id not in self.command_symbols
                    or type(value) is not int or value not in allowed):
                raise EpsnetError("Command is not allowed by this catalog")
            self._read_snapshot_locked()  # Fresh RUN/identity check before any write.
            symbol = self.command_symbols[spec.id]
            if symbol.data_type == "BOOL":
                self._check_active()
                self.client.write_bool(symbol, value == 1)
                return self._read_snapshot_locked()
            if self.client.read_values((symbol,))[symbol.name] != 0:
                raise EpsnetError("PLC command mailbox is busy; no command was sent")
            self._check_active()
            self.client.write_command(symbol, value)
            deadline = monotonic() + 2.0
            while monotonic() < deadline:
                if self.client.read_values((symbol,))[symbol.name] == 0:
                    return self._read_snapshot_locked()
                sleep(0.05)
            raise EpsnetError("PLC did not consume the command; its result is unknown")

    async def async_command(self, spec: EntitySpec, value: int) -> None:
        try:
            values = await self.hass.async_add_executor_job(self._execute_command, spec, value)
        except (EpsnetError, OSError, ValueError) as err:
            if isinstance(err, (ProgramMismatchError, RevisionMismatchError)):
                self._request_reload(err)
            self.async_set_update_error(UpdateFailed(str(err)))
            raise HomeAssistantError(f"Foxtrot command failed (no automatic retry): {err}") from err
        self.async_set_updated_data(values)

    async def _async_update_data(self) -> dict[str, EpsnetValue]:
        try:
            return await self.hass.async_add_executor_job(self._read_snapshot)
        except (EpsnetError, OSError, ValueError) as err:
            if isinstance(err, (ProgramMismatchError, RevisionMismatchError)):
                self._request_reload(err)
            raise UpdateFailed(str(err)) from err



class FoxtrotExportCoordinator(FoxtrotCoordinator):
    """entities.json version 2: devices of the Takt export plus the version-1 entities of the same file.

    One poll reads RUN, TaktRevision and the read blocks of the export (up to five per UDP datagram) and, when the file has
    version-1 entities, their .pub symbols as before. Data keys: (device id, property) for exported properties, symbol names for
    version-1 entities. For a matching revision read_snapshot decodes all readable export properties. ExportState.update
    normally compares cached values only for segments with a new marker. Entities write their state only when their
    own values change. Another build in the PLC latches the integration (no values, no commands) until reload.
    """

    def __init__(self, hass, entry, client, loaded, scan_interval: int) -> None:
        legacy = loaded.catalog or Catalog(2, loaded.export.revision, loaded.export.controller_id, loaded.export.name, ())
        super().__init__(hass, entry, client, legacy, loaded.symbols, scan_interval)
        self.export = loaded.export
        self.state = ExportState(loaded.export)
        self.changed: set[str] = set()
        self._program_identity = loaded.identity

    def _read_snapshot_locked(self, force: bool = False) -> dict:
        if self._program_changed:
            raise EpsnetError(self._program_error)
        try:
            self.changed = self.state.update(read_snapshot(self.client, self.export), force)
            values: dict = dict(self.state.values)
            if self.export.checks_identity and self._program_identity is None:   # catalog copied by hand
                self._program_identity = read_identity(self.client)
            if self.symbols:
                legacy, self._program_identity = read_checked_snapshot(
                    self.client, self.symbols, self._program_identity, self._plc_revision)
                values.update(legacy)
        except (ProgramMismatchError, RevisionMismatchError) as err:
            self._program_changed = True
            self._program_error = str(err)
            raise
        return values

    def _execute_export(self, device_id: str, name: str, args: tuple) -> dict:
        with self._io_lock:
            self._check_active()
            preserve = any(isinstance(arg, PreserveAxis) for arg in args)
            direct = self.export.device(device_id).direct_of(name) is not None
            if self._program_changed:
                raise EpsnetError(self._program_error)
            if preserve or not direct or self._program_identity is None:   # a direct write checks the program itself
                snapshot = self._read_snapshot_locked(force=preserve)
            if preserve:
                args = tuple(snapshot.get((device_id, arg.name)) if isinstance(arg, PreserveAxis) else arg
                             for arg in args)
                if None in args:
                    raise CommandError("Unknown current cover axis")
            try:
                if direct:
                    write_direct(self.client, self.export, device_id, name, args, self._program_identity,
                                 before_write=self._check_active)
                    code = self.export.results.get("ok", 1)
                else:
                    code = send_command(self.client, self.export, device_id, name, args, before_write=self._check_active)
            except RevisionMismatchError as err:
                self._program_changed = True
                self._program_error = str(err)
                raise
            if code != self.export.results.get("ok", 1):
                raise CommandError(f"PLC refused {device_id}.{name}: {self.export.result_name(code)} ({code})")
            # Compare values despite unchanged markers: markers advance only at the end of the segment period.
            return self._read_snapshot_locked(force=True)

    def _write_input(self, block_id: str, values: dict) -> None:
        with self._io_lock:
            self._check_active()
            if self._program_changed:
                raise EpsnetError(self._program_error)
            if self._program_identity is None:
                raise EpsnetError("the PLC was not read yet")
            try:
                write_input(self.client, self.export, block_id, values, self._program_identity, before_write=self._check_active)
            except RevisionMismatchError as err:
                self._program_changed = True
                self._program_error = str(err)
                raise

    async def async_write_input(self, block_id: str, values: dict) -> None:
        """All values of an input block with one write; entities show them after the next poll."""
        try:
            await self.hass.async_add_executor_job(self._write_input, block_id, values)
        except CommandError as err:
            raise ServiceValidationError(str(err)) from err
        except (EpsnetError, OSError, ValueError) as err:
            if isinstance(err, RevisionMismatchError):
                self._request_reload(err)
            raise HomeAssistantError(f"Foxtrot write failed (no automatic retry): {err}") from err

    async def async_export_command(self, device_id: str, name: str, *args) -> None:
        try:
            values = await self.hass.async_add_executor_job(self._execute_export, device_id, name, tuple(args))
        except CommandError as err:
            raise HomeAssistantError(f"Foxtrot command failed (no automatic retry): {err}") from err
        except (EpsnetError, OSError, ValueError) as err:
            if isinstance(err, (ProgramMismatchError, RevisionMismatchError)):
                self._request_reload(err)
            self.async_set_update_error(UpdateFailed(str(err)))
            raise HomeAssistantError(f"Foxtrot command failed (no automatic retry): {err}") from err
        self.async_set_updated_data(values)
