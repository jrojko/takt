"""Foxtrot states and controls described by the catalog of the PLC program (//TAKT/ENTITIES.JSN, D-095)."""

import logging

import voluptuous as vol

from homeassistant.config_entries import ConfigEntry
from homeassistant.const import CONF_HOST, CONF_PORT
from homeassistant.core import HomeAssistant, ServiceCall
from homeassistant.exceptions import ConfigEntryError, ConfigEntryNotReady, ServiceValidationError
from homeassistant.helpers import config_validation as cv, entity_registry as er
from homeassistant.helpers.typing import ConfigType

from .const import (
    CONF_CATALOG_PATH,
    CONF_PUB_PATH,
    CONF_SCAN_INTERVAL,
    CONF_STATION,
    DOMAIN,
    PLATFORMS,
    SERVICE_WRITE_BLOCK,
)
from .coordinator import FoxtrotCoordinator, FoxtrotExportCoordinator
from .epsnet import EpsnetClient, EpsnetError, EpsnetFileNotFound
from .files import PLC_CATALOG, LoadedFiles, fetch_from_plc, load_any

_LOGGER = logging.getLogger(__name__)

CONFIG_SCHEMA = cv.config_entry_only_config_schema(DOMAIN)
WRITE_BLOCK_SCHEMA = vol.Schema({
    vol.Optional("config_entry_id"): cv.string,
    vol.Required("block"): cv.string,
    vol.Required("values"): dict,
})


async def async_setup(hass: HomeAssistant, config: ConfigType) -> bool:
    async def write_block(call: ServiceCall) -> None:
        await _input_coordinator(hass, call.data.get("config_entry_id"), call.data["block"]).async_write_input(
            call.data["block"], call.data["values"])

    hass.services.async_register(DOMAIN, SERVICE_WRITE_BLOCK, write_block, schema=WRITE_BLOCK_SCHEMA)
    return True


def _input_coordinator(hass: HomeAssistant, entry_id: str | None, block: str) -> FoxtrotExportCoordinator:
    """The loaded PLC with the block; the entry must be named when more of them have it."""
    found = [c for key, c in hass.data.get(DOMAIN, {}).items()
             if (entry_id is None or key == entry_id) and isinstance(c, FoxtrotExportCoordinator)
             and any(b.id == block for b in c.export.input_blocks)]
    if not found:
        raise ServiceValidationError(f"No loaded Foxtrot program has the input block {block!r}")
    if len(found) > 1:
        raise ServiceValidationError(f"More Foxtrot programs have the input block {block!r}; set config_entry_id")
    return found[0]


async def async_setup_entry(hass: HomeAssistant, entry: ConfigEntry) -> bool:
    client = EpsnetClient(
        entry.data[CONF_HOST],
        port=entry.data[CONF_PORT],
        station=entry.data[CONF_STATION],
    )
    from_plc = CONF_CATALOG_PATH not in entry.data
    if from_plc:
        # the PLC holds the catalog of its program; a missing, stale or half-written file is retried by HA
        try:
            loaded = await hass.async_add_executor_job(fetch_from_plc, client)
        except EpsnetFileNotFound as err:
            raise ConfigEntryNotReady(
                f"{err}: upload the program with \"export\": {{ \"haDirectory\": \"SendRoot/TAKT\" }} in its .taktproj") from err
        except (EpsnetError, OSError, ValueError, UnicodeError) as err:
            raise ConfigEntryNotReady(f"Cannot load {PLC_CATALOG} from the PLC: {err}") from err
        # The entry belongs to one program (its controller_id). Another program at the same address must neither
        # create entities in this entry nor remove the entry's own from the registry; another entry can add it.
        if entry.unique_id is not None and loaded.controller_id != entry.unique_id:
            raise ConfigEntryNotReady(
                f"The PLC runs controller {loaded.controller_id!r}, this entry belongs to {entry.unique_id!r}; "
                "add the program as a new entry")
    else:
        # entries created before 0.6: catalog and .pub copied into the HA configuration
        pub = entry.data.get(CONF_PUB_PATH)
        try:
            loaded = await hass.async_add_executor_job(
                load_any,
                hass.config.path(entry.data[CONF_CATALOG_PATH]),
                hass.config.path(pub) if pub else None,
            )
        except (OSError, ValueError, UnicodeError) as err:
            raise ConfigEntryError(f"Cannot load Foxtrot catalog or .pub: {err}") from err
    if loaded.export is not None:
        # entities.json version 2 (Takt export): devices light/cover plus its version-1 entities
        coordinator = FoxtrotExportCoordinator(hass, entry, client, loaded, entry.data[CONF_SCAN_INTERVAL])
    else:
        coordinator = FoxtrotCoordinator(
            hass, entry, client, loaded.catalog, loaded.symbols, entry.data[CONF_SCAN_INTERVAL]
        )
    coordinator.auto_reload = from_plc
    await coordinator.async_config_entry_first_refresh()
    hass.data.setdefault(DOMAIN, {})[entry.entry_id] = coordinator
    await hass.config_entries.async_forward_entry_setups(entry, PLATFORMS)
    if from_plc:
        _remove_stale_entities(hass, entry, loaded, coordinator.unique_ids)
    return True


def _remove_stale_entities(hass: HomeAssistant, entry: ConfigEntry, loaded: LoadedFiles, current: set[str]) -> None:
    """Only a complete catalog and setup can prove an entity was removed from the program."""
    declared = set()
    if loaded.catalog is not None:
        declared.update(f"{loaded.catalog.controller_id}:{spec.id}" for spec in loaded.catalog.entities)
    if loaded.export is not None:
        declared.update(f"{loaded.export.controller_id}:{device.id}" for device in loaded.export.devices)
    if (loaded.export is not None and not loaded.export.catalog_complete) or declared != current:
        _LOGGER.warning("%s: incomplete catalog or entity setup; keeping registry entries", entry.title)
        return
    registry = er.async_get(hass)
    for item in er.async_entries_for_config_entry(registry, entry.entry_id):
        if item.unique_id not in declared:
            _LOGGER.info("%s: %s is no longer in the catalog of the PLC; removing it", entry.title, item.entity_id)
            registry.async_remove(item.entity_id)


async def async_unload_entry(hass: HomeAssistant, entry: ConfigEntry) -> bool:
    if unloaded := await hass.config_entries.async_unload_platforms(entry, PLATFORMS):
        coordinator = hass.data[DOMAIN].pop(entry.entry_id, None)
        if coordinator is not None:
            coordinator.retired.set()
    return unloaded
