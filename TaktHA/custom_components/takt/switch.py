"""On/off PLC settings (e.g. presence simulation) with state confirmed by reading the PLC."""

from homeassistant.components.switch import SwitchEntity

from .const import DOMAIN
from .contract_entities import entities_for
from .entity import FoxtrotEntity


async def async_setup_entry(hass, entry, async_add_entities) -> None:
    coordinator = hass.data[DOMAIN][entry.entry_id]
    async_add_entities(
        FoxtrotSwitch(coordinator, spec)
        for spec in coordinator.catalog.entities
        if spec.platform == "switch"
    )
    async_add_entities(entities_for(coordinator, "switch"))


class FoxtrotSwitch(FoxtrotEntity, SwitchEntity):
    @property
    def is_on(self) -> bool | None:
        return self.coordinator.data.get(self.spec.symbol)

    async def async_turn_on(self, **kwargs) -> None:
        await self.coordinator.async_command(self.spec, 1)

    async def async_turn_off(self, **kwargs) -> None:
        await self.coordinator.async_command(self.spec, 2)
