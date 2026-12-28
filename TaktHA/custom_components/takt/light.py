"""Lights: version-1 on/off entities and dimmable lights of the Takt export (profile light)."""

from homeassistant.components.light import ATTR_BRIGHTNESS, ColorMode, LightEntity
from homeassistant.exceptions import HomeAssistantError

from .const import DOMAIN
from .contract_entities import entities_for
from .entity import FoxtrotEntity, FoxtrotExportEntity, scale


async def async_setup_entry(hass, entry, async_add_entities) -> None:
    coordinator = hass.data[DOMAIN][entry.entry_id]
    entities = [
        FoxtrotLight(coordinator, spec)
        for spec in coordinator.catalog.entities
        if spec.platform == "light"
    ]
    export = getattr(coordinator, "export", None)
    if export is not None:
        entities += [FoxtrotExportLight(coordinator, d) for d in export.devices if d.platform == "light" and not d.contract_id]
    entities.extend(entities_for(coordinator, "light"))
    async_add_entities(entities)


class FoxtrotLight(FoxtrotEntity, LightEntity):
    _attr_supported_color_modes = {ColorMode.ONOFF}
    _attr_color_mode = ColorMode.ONOFF

    @property
    def is_on(self) -> bool | None:
        return self.coordinator.data.get(self.spec.symbol)

    async def async_turn_on(self, **kwargs) -> None:
        if kwargs:
            raise HomeAssistantError("This light supports on/off only")
        await self.coordinator.async_command(self.spec, 1)

    async def async_turn_off(self, **kwargs) -> None:
        if kwargs:
            raise HomeAssistantError("This light supports on/off only")
        await self.coordinator.async_command(self.spec, 2)


class FoxtrotExportLight(FoxtrotExportEntity, LightEntity):
    """Property on (bool) and optionally brightness (integer min..max, mapped onto HA 1..255)."""

    def __init__(self, coordinator, device) -> None:
        super().__init__(coordinator, device)
        self._dim = device.properties.get("brightness")
        if self._dim is not None:
            # Intersect the device scale with the setter's representable range.
            # Prefer the usual 0..255 defaults only where they leave a usable scale.
            param = self._dim.parameters[0] if self._dim.parameters else None
            low = self._dim.min
            high = self._dim.max
            if param is not None:
                if param.min is not None:
                    low = param.min if low is None else max(low, param.min)
                if param.max is not None:
                    high = param.max if high is None else min(high, param.max)
            self._lo = low if low is not None else 0
            self._hi = high if high is not None else 255
            if self._dim.min is None and self._lo < 0 < self._hi:
                self._lo = 0
            if self._dim.max is None and self._lo < 255 < self._hi:
                self._hi = 255
            if self._hi < self._lo:
                raise ValueError(f"No valid brightness range for {device.id}")
        mode = ColorMode.BRIGHTNESS if self._dim is not None and self._dim.write else ColorMode.ONOFF
        self._attr_supported_color_modes = {mode}
        self._attr_color_mode = mode

    @property
    def is_on(self) -> bool | None:
        return self.plc_value("on")

    @property
    def brightness(self) -> int | None:
        if self._dim is None:
            return None
        value = scale(self.plc_value("brightness"), self._lo, self._hi, 1, 255)
        return None if value is None else max(1, min(255, round(value)))

    async def async_turn_on(self, **kwargs) -> None:
        if ATTR_BRIGHTNESS in kwargs and self._attr_color_mode == ColorMode.BRIGHTNESS:
            level = round(scale(kwargs[ATTR_BRIGHTNESS], 1, 255, self._lo, self._hi))
            await self.coordinator.async_export_command(self.device.id, "brightness", max(self._lo, min(self._hi, level)))
        if not self.is_on:
            await self.coordinator.async_export_command(self.device.id, "on", True)

    async def async_turn_off(self, **kwargs) -> None:
        await self.coordinator.async_export_command(self.device.id, "on", False)
