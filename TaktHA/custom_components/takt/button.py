"""One-shot PLC requests (e.g. switch off a light group); the PLC clears the request bit."""

from homeassistant.components.button import ButtonEntity

from .const import DOMAIN
from .contract_entities import entities_for
from .entity import FoxtrotEntity


async def async_setup_entry(hass, entry, async_add_entities) -> None:
    coordinator = hass.data[DOMAIN][entry.entry_id]
    async_add_entities(
        FoxtrotButton(coordinator, spec)
        for spec in coordinator.catalog.entities
        if spec.platform == "button"
    )
    async_add_entities(entities_for(coordinator, "button"))


class FoxtrotButton(FoxtrotEntity, ButtonEntity):
    async def async_press(self) -> None:
        await self.coordinator.async_command(self.spec, 1)
