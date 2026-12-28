"""Native Home Assistant views of bound Takt contract entities."""

from datetime import date, datetime, time, timezone
from decimal import Decimal
import logging
from zoneinfo import ZoneInfo

from homeassistant.components.binary_sensor import BinarySensorDeviceClass, BinarySensorEntity
from homeassistant.components.button import ButtonDeviceClass, ButtonEntity
from homeassistant.components.climate import ClimateEntity, ClimateEntityFeature, HVACMode
from homeassistant.components.cover import ATTR_POSITION, ATTR_TILT_POSITION, CoverDeviceClass, CoverEntity, CoverEntityFeature
from homeassistant.components.date import DateEntity
from homeassistant.components.datetime import DateTimeEntity
from homeassistant.components.fan import FanEntity, FanEntityFeature
from homeassistant.components.light import ATTR_BRIGHTNESS, ATTR_COLOR_TEMP_KELVIN, ATTR_RGB_COLOR, ColorMode, LightEntity
from homeassistant.components.number import NumberDeviceClass, NumberEntity
from homeassistant.components.number.const import DEVICE_CLASS_UNITS as NUMBER_UNITS
from homeassistant.components.select import SelectEntity
from homeassistant.components.sensor import SensorDeviceClass, SensorEntity, SensorStateClass
from homeassistant.components.sensor.const import DEVICE_CLASS_STATE_CLASSES, DEVICE_CLASS_UNITS as SENSOR_UNITS
from homeassistant.components.switch import SwitchDeviceClass, SwitchEntity
from homeassistant.components.time import TimeEntity
from homeassistant.components.valve import ValveDeviceClass, ValveEntity, ValveEntityFeature
from homeassistant.const import ATTR_TEMPERATURE, UnitOfTemperature
from homeassistant.exceptions import HomeAssistantError
from homeassistant.helpers.device_registry import DeviceInfo

from .const import DOMAIN
from .entity import FoxtrotExportEntity

_LOGGER = logging.getLogger(__name__)

def ha_unit(unit):
    return {"l": "L", "ml": "mL", "l/min": "L/min", "l/h": "L/h"}.get(unit, unit)


class ContractEntity(FoxtrotExportEntity):
    def __init__(self, coordinator, device):
        super().__init__(coordinator, device)
        self._attr_device_info = None
        if device.device_id is not None:
            self._attr_device_info = DeviceInfo(
                identifiers={(DOMAIN, f"{coordinator.export.controller_id}:contract:{device.device_id}")},
                name=device.device_name or device.device_id,
                suggested_area=device.area,
                manufacturer="Teco",
                model="Foxtrot",
            )
            if device.name == (device.device_name or device.device_id):
                self._attr_name = None   # main entity of its device (e.g. a blind): HA would repeat the name
        elif device.area is not None:
            # HA assigns areas to devices: an entity outside a [Device] type keeps the Area of its [Expose]
            # as the main entity of its own device (same name, so the entity_id does not change).
            self._attr_device_info = DeviceInfo(
                identifiers={(DOMAIN, f"{coordinator.export.controller_id}:{device.id}")},
                name=device.name,
                suggested_area=device.area,
                manufacturer="Teco",
                model="Foxtrot",
            )
            self._attr_name = None

    async def command(self, name, *args):
        await self.coordinator.async_export_command(self.device.id, name, *args)


class ContractSensor(ContractEntity, SensorEntity):
    def __init__(self, coordinator, device):
        member = device.properties["Value"]
        super().__init__(coordinator, device)
        self._attr_native_unit_of_measurement = ha_unit(member.unit)
        self._attr_state_class = device.state_class
        if member.value == "enum":
            self._attr_device_class = SensorDeviceClass.ENUM
            self._attr_options = list(member.options)

    @property
    def native_value(self):
        return self.plc_value("Value")


class ContractBinarySensor(ContractEntity, BinarySensorEntity):
    @property
    def is_on(self):
        return self.plc_value("IsOn")


class ContractButton(ContractEntity, ButtonEntity):
    async def async_press(self):
        await self.command("Press")


class ContractSwitch(ContractEntity, SwitchEntity):
    @property
    def is_on(self):
        return self.plc_value("Value" if "Value" in self.device.properties else "IsOn")

    async def async_turn_on(self, **kwargs):
        if "Value" in self.device.properties:
            await self.command("Value", True)
        else:
            await self.command("TurnOn")

    async def async_turn_off(self, **kwargs):
        if "Value" in self.device.properties:
            await self.command("Value", False)
        else:
            await self.command("TurnOff")


class ContractNumber(ContractEntity, NumberEntity):
    def __init__(self, coordinator, device):
        member = device.properties["Value"]
        super().__init__(coordinator, device)
        self._duration = member.value == "duration"
        factor = 1000 if self._duration else 1
        self._attr_native_unit_of_measurement = "s" if self._duration else ha_unit(member.unit)
        self._attr_native_min_value = member.min / factor
        self._attr_native_max_value = member.max / factor
        self._attr_native_step = (member.step or 1) / factor

    @property
    def native_value(self):
        value = self.plc_value("Value")
        return value / 1000 if self._duration and value is not None else value

    async def async_set_native_value(self, value):
        if self._duration:
            milliseconds = Decimal(str(value)) * 1000
            if not milliseconds.is_finite() or milliseconds != milliseconds.to_integral_value():
                raise HomeAssistantError("Duration requires whole milliseconds")
            value = int(milliseconds)
        await self.command("Value", value)


class ContractSelect(ContractEntity, SelectEntity):
    def __init__(self, coordinator, device):
        super().__init__(coordinator, device)
        self._attr_options = list(device.properties["Option"].options)

    @property
    def current_option(self):
        return self.plc_value("Option")

    async def async_select_option(self, option):
        await self.command("Option", option)


class ContractTime(ContractEntity, TimeEntity):
    @property
    def native_value(self):
        value = self.plc_value("Value")
        return time.fromisoformat(value) if value is not None else None

    async def async_set_value(self, value):
        if value.tzinfo is not None or value.microsecond % 1000:
            raise HomeAssistantError("PLC time requires a local time with millisecond precision")
        await self.command("Value", value.isoformat(timespec="milliseconds"))


class ContractDate(ContractEntity, DateEntity):
    @property
    def native_value(self):
        value = self.plc_value("Value")
        return date.fromisoformat(value) if value is not None else None

    async def async_set_value(self, value):
        await self.command("Value", value.isoformat())


def unambiguous_time(local, zone):
    """Return the sole UTC instant that round-trips to the PLC's local time."""
    try:
        instants = {local.replace(tzinfo=zone, fold=fold).astimezone(timezone.utc) for fold in (0, 1)}
        matches = [instant for instant in instants if instant.astimezone(zone).replace(tzinfo=None) == local]
        return matches[0] if len(matches) == 1 else None
    except (OverflowError, ValueError):
        return None


class ContractDateTime(ContractEntity, DateTimeEntity):
    def __init__(self, coordinator, device):
        zone = coordinator.export.plc_time_zone
        if not zone:
            raise ValueError("datetime requires homeAssistant.plcTimeZone in the Takt project")
        self._zone = ZoneInfo(zone)
        super().__init__(coordinator, device)

    @property
    def native_value(self):
        value = self.plc_value("Value")
        return unambiguous_time(datetime.fromisoformat(value), self._zone) if value is not None else None

    async def async_set_value(self, value):
        if value.utcoffset() is None or value.microsecond % 1000:
            raise HomeAssistantError("PLC date and time requires a zoned timestamp with millisecond precision")
        local = value.astimezone(self._zone).replace(tzinfo=None)
        if unambiguous_time(local, self._zone) != value.astimezone(timezone.utc):
            raise HomeAssistantError("Date and time is ambiguous in the PLC time zone")
        await self.command("Value", local.isoformat(timespec="milliseconds"))


class ContractMotion(ContractEntity):
    @property
    def is_closed(self):
        return self.plc_value("IsClosed")

    @property
    def is_opening(self):
        return self.plc_value("IsOpening")

    @property
    def is_closing(self):
        return self.plc_value("IsClosing")

    def motion_features(self, flags, members):
        result = flags(0)
        for member, feature in members:
            if member in self.device.commands:
                result |= getattr(flags, feature)
        return result


_MOTION = (("Open", "OPEN"), ("Close", "CLOSE"), ("Stop", "STOP"), ("SetPosition", "SET_POSITION"))


class ContractCover(ContractMotion, CoverEntity):
    def __init__(self, coordinator, device):
        super().__init__(coordinator, device)
        self._attr_supported_features = self.motion_features(CoverEntityFeature, (*_MOTION,
            ("OpenTilt", "OPEN_TILT"), ("CloseTilt", "CLOSE_TILT"), ("StopTilt", "STOP_TILT"), ("SetTiltPosition", "SET_TILT_POSITION")))

    @property
    def current_cover_position(self):
        return self.plc_value("Position")

    @property
    def current_cover_tilt_position(self):
        return self.plc_value("TiltPosition")

    async def async_open_cover(self, **kwargs):
        await self.command("Open")

    async def async_close_cover(self, **kwargs):
        await self.command("Close")

    async def async_stop_cover(self, **kwargs):
        await self.command("Stop")

    async def async_set_cover_position(self, **kwargs):
        await self.command("SetPosition", kwargs[ATTR_POSITION])

    async def async_open_cover_tilt(self, **kwargs):
        await self.command("OpenTilt")

    async def async_close_cover_tilt(self, **kwargs):
        await self.command("CloseTilt")

    async def async_stop_cover_tilt(self, **kwargs):
        await self.command("StopTilt")

    async def async_set_cover_tilt_position(self, **kwargs):
        await self.command("SetTiltPosition", kwargs[ATTR_TILT_POSITION])


class ContractValve(ContractMotion, ValveEntity):
    def __init__(self, coordinator, device):
        super().__init__(coordinator, device)
        self._attr_reports_position = "Position" in device.properties
        self._attr_supported_features = self.motion_features(ValveEntityFeature, _MOTION)

    @property
    def current_valve_position(self):
        return self.plc_value("Position")

    async def async_open_valve(self):
        await self.command("Open")

    async def async_close_valve(self):
        await self.command("Close")

    async def async_stop_valve(self):
        await self.command("Stop")

    async def async_set_valve_position(self, position):
        await self.command("SetPosition", position)


class ContractFan(ContractEntity, FanEntity):
    def __init__(self, coordinator, device):
        super().__init__(coordinator, device)
        self._attr_supported_features = FanEntityFeature.TURN_ON | FanEntityFeature.TURN_OFF
        if "percentage" in device.features:
            self._attr_supported_features |= FanEntityFeature.SET_SPEED

    @property
    def is_on(self):
        return self.plc_value("IsOn")

    @property
    def percentage(self):
        return 0 if self.is_on is False else self.plc_value("Percentage")

    @property
    def speed_count(self):
        return self.plc_value("SpeedCount") or 100

    async def async_set_percentage(self, percentage):
        if percentage == 0:
            await self.async_turn_off()
        else:
            await self.command("SetPercentage", percentage)
            if self.device.commands["SetPercentage"].binding != "method" and self.is_on is not True:
                await self.command("TurnOn")

    async def async_turn_on(self, percentage=None, preset_mode=None, **kwargs):
        if percentage is None:
            await self.command("TurnOn")
        else:
            await self.async_set_percentage(percentage)

    async def async_turn_off(self, **kwargs):
        await self.command("TurnOff")


class ContractLight(ContractEntity, LightEntity):
    def __init__(self, coordinator, device):
        super().__init__(coordinator, device)
        modes = {mode for feature, mode in (("rgb", ColorMode.RGB), ("colorTemperature", ColorMode.COLOR_TEMP)) if feature in device.features}
        self._attr_supported_color_modes = modes or {ColorMode.BRIGHTNESS if "brightness" in device.features else ColorMode.ONOFF}

    @property
    def color_mode(self):
        if len(self._attr_supported_color_modes) == 1:
            return next(iter(self._attr_supported_color_modes))
        value = self.plc_value("ColorMode")
        return ColorMode(value) if value in self._attr_supported_color_modes else None

    @property
    def is_on(self):
        return self.plc_value("IsOn")

    @property
    def brightness(self):
        return self.plc_value("Brightness")

    @property
    def rgb_color(self):
        values = tuple(self.plc_value(key) for key in ("Red", "Green", "Blue"))
        return values if all(value is not None for value in values) else None

    @property
    def color_temp_kelvin(self):
        return self.plc_value("ColorTempKelvin")

    @property
    def min_color_temp_kelvin(self):
        return self.plc_value("MinColorTempKelvin") or super().min_color_temp_kelvin

    @property
    def max_color_temp_kelvin(self):
        return self.plc_value("MaxColorTempKelvin") or super().max_color_temp_kelvin

    async def async_turn_on(self, **kwargs):
        commands = []
        if ATTR_RGB_COLOR in kwargs and ATTR_COLOR_TEMP_KELVIN in kwargs:
            raise HomeAssistantError("Choose one color mode")
        if ATTR_RGB_COLOR in kwargs:
            commands.append(("SetRgb", tuple(kwargs[ATTR_RGB_COLOR])))
        if ATTR_COLOR_TEMP_KELVIN in kwargs:
            temperature = kwargs[ATTR_COLOR_TEMP_KELVIN]
            if not self.min_color_temp_kelvin <= temperature <= self.max_color_temp_kelvin:
                raise HomeAssistantError("Color temperature is outside the light's range")
            commands.append(("SetColorTempKelvin", (temperature,)))
        if ATTR_BRIGHTNESS in kwargs:
            commands.append(("SetBrightness", (kwargs[ATTR_BRIGHTNESS],)))
        for name, _ in commands:
            if name not in self.device.commands:
                raise HomeAssistantError(f"Light does not support {name}")
        for name, args in commands:
            await self.command(name, *args)
        if all(self.device.commands[name].binding != "method" for name, _ in commands):
            await self.command("TurnOn")

    async def async_turn_off(self, **kwargs):
        await self.command("TurnOff")


class ContractClimate(ContractEntity, ClimateEntity):
    _attr_native_temperature_unit = UnitOfTemperature.CELSIUS

    def __init__(self, coordinator, device):
        super().__init__(coordinator, device)
        self._attr_hvac_modes = [HVACMode(mode) for mode in device.properties["HvacMode"].options]
        flags = ClimateEntityFeature(0)
        if "targetTemperature" in device.features:
            flags |= ClimateEntityFeature.TARGET_TEMPERATURE
        if "targetTemperatureRange" in device.features:
            flags |= ClimateEntityFeature.TARGET_TEMPERATURE_RANGE
        self._attr_supported_features = flags

    @property
    def hvac_mode(self):
        mode = self.plc_value("HvacMode")
        return HVACMode(mode) if mode in self._attr_hvac_modes else None

    @property
    def native_current_temperature(self):
        return self.plc_value("CurrentTemperature")

    @property
    def native_target_temperature(self):
        return self.plc_value("TargetTemperature")

    @property
    def native_target_temperature_low(self):
        return self.plc_value("TargetTemperatureLow")

    @property
    def native_target_temperature_high(self):
        return self.plc_value("TargetTemperatureHigh")

    async def async_set_hvac_mode(self, hvac_mode):
        await self.command("SetHvacMode", str(hvac_mode))

    async def async_set_temperature(self, **kwargs):
        low, high = kwargs.get("target_temp_low"), kwargs.get("target_temp_high")
        if low is not None or high is not None:
            if low is None or high is None or low > high:
                raise HomeAssistantError("Both temperature limits are required, with low no greater than high")
            await self.command("SetTemperatureRange", low, high)
        elif ATTR_TEMPERATURE in kwargs:
            await self.command("SetTemperature", kwargs[ATTR_TEMPERATURE])


ADAPTERS = {
    "sensor": ContractSensor, "binary_sensor": ContractBinarySensor, "button": ContractButton,
    "switch": ContractSwitch, "number": ContractNumber, "select": ContractSelect, "time": ContractTime,
    "date": ContractDate, "datetime": ContractDateTime, "cover": ContractCover, "valve": ContractValve,
    "fan": ContractFan, "light": ContractLight, "climate": ContractClimate,
}
CONTRACT_ADAPTERS = {}

_CLASSES = {"sensor": SensorDeviceClass, "number": NumberDeviceClass, "binary_sensor": BinarySensorDeviceClass,
            "cover": CoverDeviceClass, "valve": ValveDeviceClass, "button": ButtonDeviceClass, "switch": SwitchDeviceClass}


def validate(device):
    props, commands = device.properties, device.commands

    def prop(name, *types, write=False):
        member = props.get(name)
        if member is None or member.value not in types or (write and device.command_of(name) is None):
            raise ValueError(f"{device.platform} requires {'writable ' if write else ''}{name} ({', '.join(types)})")
        return member

    def command(name, length):
        if name not in commands or len(commands[name].parameters) != length:
            raise ValueError(f"{device.platform} requires {name} with {length} arguments")
        return commands[name]

    class_enum = _CLASSES.get(device.platform)
    if device.device_class is not None:
        if class_enum is None:
            raise ValueError(f"{device.platform} has no device classes")
        class_enum(device.device_class)
    if device.platform == "sensor":
        member = prop("Value", "number", "integer", "enum", "string")
        if device.device_class and (units := SENSOR_UNITS.get(device.device_class)) and ha_unit(member.unit) not in units:
            raise ValueError(f"invalid unit {member.unit!r} for {device.device_class}")
        if device.state_class is not None:
            if member.value not in ("integer", "number") or SensorStateClass(device.state_class) not in (
                DEVICE_CLASS_STATE_CLASSES.get(device.device_class, set(SensorStateClass))
            ):
                raise ValueError(f"invalid state class {device.state_class!r}")
    elif device.platform == "number":
        member = prop("Value", "number", "integer", "duration", write=True)
        unit = "s" if member.value == "duration" else ha_unit(member.unit)
        if device.device_class and (units := NUMBER_UNITS.get(device.device_class)) and unit not in units:
            raise ValueError(f"invalid unit {unit!r} for {device.device_class}")
        if member.min is None or member.max is None or member.min > member.max:
            raise ValueError("number requires effective limits")
    elif device.platform == "binary_sensor":
        prop("IsOn", "bool")
    elif device.platform == "button":
        command("Press", 0)
    elif device.platform in ("time", "date", "datetime"):
        prop("Value", device.platform, write=True)
    elif device.platform == "select":
        if not prop("Option", "enum", write=True).options:
            raise ValueError("select requires enum options")
    elif device.platform in ("cover", "valve"):
        prop("IsClosed", "bool")
    elif device.platform in ("switch", "fan", "light"):
        if device.platform == "switch" and "Value" in props:
            prop("Value", "bool", write=True)
            return
        prop("IsOn", "bool")
        command("TurnOn", 0)
        command("TurnOff", 0)
        if "percentage" in device.features:
            prop("Percentage", "integer")
            command("SetPercentage", 1)
        if "brightness" in device.features:
            prop("Brightness", "integer")
            command("SetBrightness", 1)
        if "colorTemperature" in device.features:
            prop("ColorTempKelvin", "integer")
            command("SetColorTempKelvin", 1)
        if "rgb" in device.features:
            for name in ("Red", "Green", "Blue"):
                prop(name, "integer")
            command("SetRgb", 3)
            if "colorTemperature" in device.features and set(prop("ColorMode", "enum").options) != {"rgb", "color_temp"}:
                raise ValueError("RGB and color temperature require ColorMode codes rgb and color_temp")
    elif device.platform == "climate":
        modes = set(prop("HvacMode", "enum").options)
        if not modes or modes != set(command("SetHvacMode", 1).parameters[0].options) or not modes <= set(HVACMode):
            raise ValueError("HvacMode and SetHvacMode require the same supported HVAC codes")
        for key in ("CurrentTemperature", "TargetTemperature", "TargetTemperatureLow", "TargetTemperatureHigh"):
            if key in props and prop(key, "number", "integer").unit != "°C":
                raise ValueError(f"{key} must use °C")
        if "targetTemperature" in device.features:
            prop("TargetTemperature", "number", "integer")
            command("SetTemperature", 1)
        if "targetTemperatureRange" in device.features:
            prop("TargetTemperatureLow", "number", "integer")
            prop("TargetTemperatureHigh", "number", "integer")
            command("SetTemperatureRange", 2)


def entities_for(coordinator, platform):
    export = getattr(coordinator, "export", None)
    if export is None:
        return
    for device in export.devices:
        if not device.contract_id or device.platform != platform:
            continue
        try:
            adapter = CONTRACT_ADAPTERS.get(device.contract_id)
            if adapter is None:
                validate(device)
                adapter = ADAPTERS[platform]
            yield adapter(coordinator, device)
        except (ValueError, KeyError) as error:
            _LOGGER.error("Cannot create Foxtrot entity %s (%s): %s", device.id, device.contract_id, error)
