"""Stable identity shared by Foxtrot entities."""

from homeassistant.helpers.device_registry import DeviceInfo
from homeassistant.helpers.update_coordinator import CoordinatorEntity

from .catalog import EntitySpec
from .const import DOMAIN
from .coordinator import FoxtrotCoordinator


class FoxtrotEntity(CoordinatorEntity[FoxtrotCoordinator]):
    _attr_has_entity_name = True

    def __init__(self, coordinator: FoxtrotCoordinator, spec: EntitySpec) -> None:
        super().__init__(coordinator)
        self.spec = spec
        catalog = coordinator.catalog
        self._attr_unique_id = f"{catalog.controller_id}:{spec.id}"
        coordinator.unique_ids.add(self._attr_unique_id)
        self._attr_name = spec.name
        self._attr_device_info = DeviceInfo(
            identifiers={(DOMAIN, catalog.controller_id)},
            name=catalog.name,
            manufacturer="Teco",
            model="Foxtrot (EPSNET)",
        )

    @property
    def extra_state_attributes(self) -> dict[str, str]:
        return {"plc_symbol": self.spec.symbol, "catalog_revision": self.coordinator.catalog.revision}



class FoxtrotExportEntity(CoordinatorEntity[FoxtrotCoordinator]):
    """A device of the Takt export (entities.json version 2); writes its state only when its own values change."""

    _attr_has_entity_name = True

    def __init__(self, coordinator, device) -> None:
        super().__init__(coordinator)
        self.device = device
        export = coordinator.export
        self._attr_unique_id = f"{export.controller_id}:{device.id}"
        coordinator.unique_ids.add(self._attr_unique_id)
        self._attr_name = device.name
        self._attr_device_class = device.device_class
        self._attr_device_info = DeviceInfo(
            identifiers={(DOMAIN, export.controller_id)},
            name=export.name,
            manufacturer="Teco",
            model="Foxtrot (Takt export)",
        )
        self._written: tuple | None = None

    def plc_value(self, property: str):
        data = self.coordinator.data or {}
        return data.get((self.device.id, property))

    def _own(self) -> tuple:
        return (self.coordinator.last_update_success,
                *(self.plc_value(r) for r in self.device.properties))

    @property
    def extra_state_attributes(self) -> dict[str, str]:
        return {"plc_path": self.device.path, "takt_profile": self.device.profile,
                "catalog_revision": self.coordinator.export.revision}

    def _handle_coordinator_update(self) -> None:
        own = self._own()
        if own == self._written:
            return
        self._written = own
        super()._handle_coordinator_update()

    async def async_added_to_hass(self) -> None:
        await super().async_added_to_hass()
        self._written = self._own()


def scale(value, lo, hi, out_lo, out_hi):
    """Linear map of a property value onto an HA range (and back); None stays None."""
    if value is None:
        return None
    if hi == lo:
        return out_lo
    return out_lo + (value - lo) * (out_hi - out_lo) / (hi - lo)
