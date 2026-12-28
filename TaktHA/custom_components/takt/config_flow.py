"""UI configuration: only the PLC address; the catalog comes from the PLC (//TAKT/ENTITIES.JSN, D-095)."""

from ipaddress import IPv4Address

import voluptuous as vol

from homeassistant import config_entries
from homeassistant.const import CONF_HOST, CONF_PORT
from homeassistant.data_entry_flow import FlowResult

from .const import (
    CONF_SCAN_INTERVAL,
    CONF_STATION,
    DEFAULT_PORT,
    DEFAULT_SCAN_INTERVAL,
    DEFAULT_STATION,
    DOMAIN,
)
from .epsnet import EpsnetClient, EpsnetError, EpsnetFileNotFound
from .export import read_snapshot
from .files import StaleCatalogError, fetch_from_plc

_SCHEMA = vol.Schema(
    {
        vol.Required(CONF_HOST): str,
        vol.Required(CONF_PORT, default=DEFAULT_PORT): vol.All(int, vol.Range(min=1, max=65535)),
        vol.Required(CONF_STATION, default=DEFAULT_STATION): vol.All(int, vol.Range(min=0, max=255)),
        vol.Required(CONF_SCAN_INTERVAL, default=DEFAULT_SCAN_INTERVAL): vol.All(int, vol.Range(min=1, max=300)),
    }
)


def _probe(client: EpsnetClient):
    """Download the catalog and read its values once."""
    loaded = fetch_from_plc(client)
    if loaded.export is not None:
        read_snapshot(client, loaded.export)
    if loaded.catalog is not None:
        client.read_values(tuple({e.symbol: loaded.symbols[e.symbol] for e in loaded.catalog.entities}.values()))
    return loaded


class FoxtrotConfigFlow(config_entries.ConfigFlow, domain=DOMAIN):
    VERSION = 1

    async def async_step_user(self, user_input=None) -> FlowResult:
        errors = {}
        if user_input is not None:
            try:
                user_input[CONF_HOST] = str(IPv4Address(user_input[CONF_HOST].strip()))
            except ValueError:
                errors[CONF_HOST] = "invalid_host"
            if not errors:
                client = EpsnetClient(user_input[CONF_HOST], port=user_input[CONF_PORT], station=user_input[CONF_STATION])
                try:
                    loaded = await self.hass.async_add_executor_job(_probe, client)
                except EpsnetFileNotFound:
                    errors["base"] = "no_catalog"
                except StaleCatalogError:
                    errors["base"] = "stale_catalog"
                except (ValueError, UnicodeError, KeyError):
                    errors["base"] = "invalid_files"
                except (EpsnetError, OSError):
                    errors["base"] = "cannot_connect"
                else:
                    await self.async_set_unique_id(loaded.controller_id)
                    self._abort_if_unique_id_configured()
                    return self.async_create_entry(title=loaded.name, data=user_input)
        return self.async_show_form(step_id="user", data_schema=self.add_suggested_values_to_schema(_SCHEMA, user_input or {}),
                                    errors=errors)
