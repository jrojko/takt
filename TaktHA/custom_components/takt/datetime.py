"""Takt contract entities for the datetime platform."""

from .const import DOMAIN
from .contract_entities import entities_for


async def async_setup_entry(hass, entry, async_add_entities) -> None:
    async_add_entities(entities_for(hass.data[DOMAIN][entry.entry_id], "datetime"))
