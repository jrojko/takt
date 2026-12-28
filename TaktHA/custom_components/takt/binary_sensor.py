"""Observed PLC bits, including the read-only state of a light."""

from homeassistant.components.binary_sensor import BinarySensorEntity

from .const import DOMAIN
from .contract_entities import entities_for
from .entity import FoxtrotEntity


async def async_setup_entry(hass, entry, async_add_entities) -> None:
    coordinator = hass.data[DOMAIN][entry.entry_id]
    async_add_entities(
        FoxtrotBinarySensor(coordinator, spec)
        for spec in coordinator.catalog.entities
        if spec.platform == "binary_sensor"
    )
    async_add_entities(entities_for(coordinator, "binary_sensor"))


class FoxtrotBinarySensor(FoxtrotEntity, BinarySensorEntity):
    def __init__(self, coordinator, spec) -> None:
        super().__init__(coordinator, spec)
        self._attr_device_class = spec.device_class

    @property
    def is_on(self) -> bool | None:
        return self.coordinator.data.get(self.spec.symbol)

