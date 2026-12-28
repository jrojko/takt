"""Covers of the Takt export (profile cover): position, tilt, open/close/stop/set_position."""

from homeassistant.components.cover import ATTR_POSITION, ATTR_TILT_POSITION, CoverEntity, CoverEntityFeature

from homeassistant.exceptions import HomeAssistantError

from .const import DOMAIN
from .coordinator import PreserveAxis
from .contract_entities import entities_for
from .entity import FoxtrotExportEntity, scale


async def async_setup_entry(hass, entry, async_add_entities) -> None:
    coordinator = hass.data[DOMAIN][entry.entry_id]
    export = getattr(coordinator, "export", None)
    if export is None:
        return
    legacy = (FoxtrotExportCover(coordinator, d) for d in export.devices if d.platform == "cover" and not d.contract_id)
    async_add_entities([*legacy, *entities_for(coordinator, "cover")])


def _range(property):
    lo = property.min if property.min is not None else 0
    hi = property.max if property.max is not None else 100
    return lo, hi


class FoxtrotExportCover(FoxtrotExportEntity, CoverEntity):
    """Property position (maximum = open = HA 100) and optionally tilt (maximum = HA 100).

    set_position(position[, tilt]) carries both values when the method has two parameters: changing only the tilt sends the
    current position (a moving cover stops there), changing only the position sends the current tilt. A writable tilt
    property ([Control]) is set by its own command instead."""

    def __init__(self, coordinator, device) -> None:
        super().__init__(coordinator, device)
        self._pos = device.properties["position"]
        self._tilt = device.properties.get("tilt")
        self._set = device.commands.get("set_position")
        features = CoverEntityFeature(0)
        for name, flag in (("open", CoverEntityFeature.OPEN), ("close", CoverEntityFeature.CLOSE), ("stop", CoverEntityFeature.STOP)):
            if name in device.commands:
                features |= flag
        if self._set is not None or self._pos.write:
            features |= CoverEntityFeature.SET_POSITION
        if self._tilt is not None and (self._tilt.write or (self._set is not None and len(self._set.parameters) > 1)):
            features |= CoverEntityFeature.SET_TILT_POSITION
        self._attr_supported_features = features

    def _ha(self, property, value):
        if property is None or value is None:
            return None
        lo, hi = _range(property)
        return max(0, min(100, round(scale(value, lo, hi, 0, 100))))

    def _plc(self, property, percent, parameter=None):
        lo, hi = _range(property)
        if lo >= hi:
            raise HomeAssistantError(f"Invalid cover range for {property.name}")
        value = scale(percent, 0, 100, lo, hi)
        return value if (parameter or property).value == "real" else round(value)

    @property
    def current_cover_position(self) -> int | None:
        return self._ha(self._pos, self.plc_value("position"))

    @property
    def current_cover_tilt_position(self) -> int | None:
        return self._ha(self._tilt, self.plc_value("tilt"))

    @property
    def is_closed(self) -> bool | None:
        position = self.current_cover_position
        return None if position is None else position == 0

    async def async_open_cover(self, **kwargs) -> None:
        await self.coordinator.async_export_command(self.device.id, "open")

    async def async_close_cover(self, **kwargs) -> None:
        await self.coordinator.async_export_command(self.device.id, "close")

    async def async_stop_cover(self, **kwargs) -> None:
        await self.coordinator.async_export_command(self.device.id, "stop")

    async def _set_position(self, position: int | None, tilt: int | None) -> None:
        if self._set is None:
            await self.coordinator.async_export_command(self.device.id, "position", self._plc(self._pos, position))
            return
        # Use the same physical scale as the getter. Preserve the other axis in PLC
        # units without rounding it to whole HA percentages and back.
        args = []
        axes = ((self._pos, position), (self._tilt, tilt))
        for parameter, (prop, percent) in zip(self._set.parameters, axes):
            if prop is None or not prop.read:
                raise HomeAssistantError(f"No readable source for {parameter.name}")
            if percent is None:
                value = self.plc_value(prop.name)
                if value is None or not self.coordinator.last_update_success:
                    raise HomeAssistantError(f"Unknown current {prop.name}")
                value = PreserveAxis(prop.name)
            else:
                value = self._plc(prop, percent, parameter)
            args.append(value)
        await self.coordinator.async_export_command(self.device.id, "set_position", *args)

    async def async_set_cover_position(self, **kwargs) -> None:
        await self._set_position(kwargs[ATTR_POSITION], None)

    async def async_set_cover_tilt_position(self, **kwargs) -> None:
        if self._tilt is not None and self._tilt.write:
            await self.coordinator.async_export_command(self.device.id, "tilt", self._plc(self._tilt, kwargs[ATTR_TILT_POSITION]))
            return
        await self._set_position(None, kwargs[ATTR_TILT_POSITION])
