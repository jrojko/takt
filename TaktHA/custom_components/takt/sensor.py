"""Sensor values read from the PLC."""

from datetime import date

from homeassistant.components.sensor import SensorEntity

from .const import DOMAIN
from .contract_entities import entities_for
from .entity import FoxtrotEntity


async def async_setup_entry(hass, entry, async_add_entities) -> None:
    coordinator = hass.data[DOMAIN][entry.entry_id]
    async_add_entities(
        FoxtrotSensor(coordinator, spec)
        for spec in coordinator.catalog.entities
        if spec.platform == "sensor"
    )
    async_add_entities(entities_for(coordinator, "sensor"))


class FoxtrotSensor(FoxtrotEntity, SensorEntity):
    def __init__(self, coordinator, spec) -> None:
        super().__init__(coordinator, spec)
        self._attr_native_unit_of_measurement = spec.unit
        self._attr_device_class = spec.device_class
        self._attr_state_class = spec.state_class

    @property
    def native_value(self) -> int | float | date | str | None:
        # STRING[N] symbols arrive as text (CP1250 decoded); a text sensor has no unit or classes.
        value = self.coordinator.data.get(self.spec.symbol)
        if self.spec.symbol == "davis_data.StartOfStorm" and isinstance(value, date):
            # Match the validity check used by the PLC web page.
            if value <= date(1992, 2, 24):
                return None
        return value

