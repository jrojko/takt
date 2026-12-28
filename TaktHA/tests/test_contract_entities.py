"""HA adapters and the shared contract value codec, without an external PLC."""

import asyncio
from dataclasses import replace
from datetime import datetime, timezone
import importlib.util
from pathlib import Path
import sys
import unittest
from unittest.mock import AsyncMock, Mock
from zoneinfo import ZoneInfo

if importlib.util.find_spec("homeassistant") is None:
    raise unittest.SkipTest("Home Assistant runtime is not installed")

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from homeassistant.components.cover import CoverEntityFeature  # noqa: E402
from homeassistant.components.light import ColorMode  # noqa: E402
from homeassistant.exceptions import HomeAssistantError  # noqa: E402
from custom_components.takt.contract_entities import entities_for, unambiguous_time  # noqa: E402
from custom_components.takt.export import (  # noqa: E402
    Command, CommandError, Device, Parameter, Property, contract_arguments
)


def property(name, kind, iec_type, **kwargs):
    return Property(name, iec_type, kind, "fast", 100, 0 if iec_type == "BOOL" else None,
                    1 if iec_type == "BOOL" else 4, True, kwargs.get("command") is not None, kwargs.get("unit"),
                    kwargs.get("min"), kwargs.get("max"), kwargs.get("command"), kwargs.get("parameters", ()),
                    kwargs.get("options", {}), kwargs.get("step"), True)


def device(platform, props=(), commands=(), **kwargs):
    return Device("contract:unit:main", "Entity", platform, kwargs.get("device_class"), "P.unit", "example.contract",
                  {p.name: p for p in props}, {c.name: c for c in commands}, "example.contract", kwargs.get("device_id"),
                  "Device", "Kitchen", kwargs.get("state_class"), kwargs.get("features", ()))


class ContractEntityTests(unittest.TestCase):
    def entity(self, model, values=None, zone="Europe/Prague"):
        coordinator = Mock()
        coordinator.unique_ids = set()
        coordinator.export.devices = [model]
        coordinator.export.controller_id = "source"
        coordinator.export.plc_time_zone = zone
        coordinator.async_export_command = AsyncMock()
        coordinator.data = {(model.id, k): v for k, v in (values or {}).items()}
        entities = list(entities_for(coordinator, model.platform))
        self.assertEqual(len(entities), 1)
        return entities[0], coordinator

    def test_compound_cover_flags_and_device_group(self):
        model = device("cover", [property("IsClosed", "bool", "BOOL"), property("Position", "integer", "USINT")],
                       [Command("Open", 1, ()), Command("Close", 2, ())], device_id="unit", device_class="blind")
        entity, coordinator = self.entity(model, {"IsClosed": False, "Position": 35})
        self.assertFalse(entity.is_closed)
        self.assertEqual(entity.current_cover_position, 35)
        self.assertFalse(entity.supported_features & CoverEntityFeature.SET_POSITION)
        self.assertEqual(entity.device_info.suggested_area, "Kitchen")
        self.assertIn("source:contract:unit:main", coordinator.unique_ids)
        self.assertEqual(entity.name, "Entity")
        main, _ = self.entity(replace(model, name="Device"))
        self.assertIsNone(main.name)              # named like its device: not "Device Device" in HA

    def test_entity_without_device_type_keeps_its_area(self):
        """[Expose(Area = …)] on an entity outside a [Device] type: its own device carries the area (HA has no other)."""
        entity, _ = self.entity(device("switch", [property("Value", "bool", "BOOL", command=7)]))
        self.assertEqual(entity.device_info.suggested_area, "Kitchen")
        self.assertEqual(entity.device_info.name, "Entity")
        self.assertIn(("takt", "source:contract:unit:main"), entity.device_info.identifiers)
        self.assertIsNone(entity.name)
        model = replace(device("switch", [property("Value", "bool", "BOOL", command=7)]), area=None)
        entity, _ = self.entity(model)
        self.assertIsNone(entity.device_info)
        self.assertEqual(entity.name, "Entity")

    def test_light_write_fallback_sets_brightness_before_turning_on(self):
        model = device("light", [property("IsOn", "bool", "BOOL"), property("Brightness", "integer", "USINT")],
                       [Command("TurnOn", 1, ()), Command("TurnOff", 2, ()),
                        Command("SetBrightness", 3, (Parameter("level", "USINT", "integer", 1, 255),), "field")],
                       features=("brightness",))
        entity, coordinator = self.entity(model, {"IsOn": True, "Brightness": 10})
        self.assertEqual(entity.color_mode, ColorMode.BRIGHTNESS)
        asyncio.run(entity.async_turn_on(brightness=107))
        self.assertEqual([call.args[1:] for call in coordinator.async_export_command.call_args_list],
                         [("SetBrightness", 107), ("TurnOn",)])

    def test_duration_exposes_seconds_and_writes_whole_milliseconds(self):
        member = property("Value", "duration", "TIME", min=-2000, max=2000, step=1,
                          command=1, parameters=(Parameter("value", "TIME", "duration", -2000, 2000),))
        entity, coordinator = self.entity(device("number", [member], device_class="duration"), {"Value": 1500})
        self.assertEqual(entity.native_value, 1.5)
        self.assertEqual(entity.state, 1.5)
        self.assertEqual(entity.native_step, 0.001)
        asyncio.run(entity.async_set_native_value(1.501))
        coordinator.async_export_command.assert_awaited_once_with(entity.device.id, "Value", 1501)
        with self.assertRaises(HomeAssistantError):
            asyncio.run(entity.async_set_native_value(1.5001))

    def test_datetime_requires_unambiguous_plc_time(self):
        zone = ZoneInfo("Europe/Prague")
        self.assertIsNone(unambiguous_time(datetime(2026, 3, 29, 2, 30), zone))
        self.assertIsNone(unambiguous_time(datetime(2026, 10, 25, 2, 30), zone))
        member = property("Value", "datetime", "DATE_AND_TIME", command=1,
                          parameters=(Parameter("value", "DATE_AND_TIME", "datetime", None, None),))
        entity, coordinator = self.entity(device("datetime", [member]), {"Value": "2026-12-13T21:59:32.001"})
        self.assertEqual(entity.native_value, datetime(2026, 12, 13, 20, 59, 32, 1000, tzinfo=timezone.utc))
        asyncio.run(entity.async_set_value(entity.native_value))
        coordinator.async_export_command.assert_awaited_once_with(entity.device.id, "Value", "2026-12-13T21:59:32.001")
        with self.assertRaises(HomeAssistantError):
            asyncio.run(entity.async_set_value(datetime(2026, 10, 25, 0, 30, tzinfo=timezone.utc)))

    def test_invalid_native_metadata_isolated_from_other_entities(self):
        good = device("sensor", [property("Value", "number", "REAL", unit="°C")])
        broken = replace(good, id="bad", device_class="temperature",
                         properties={"Value": property("Value", "number", "REAL", unit="m")})
        entity, coordinator = self.entity(good)
        coordinator.export.devices = [broken, good]
        with self.assertLogs("custom_components.takt.contract_entities", level="ERROR"):
            self.assertEqual([item.device.id for item in entities_for(coordinator, "sensor")], [entity.device.id])

    def test_litres_from_the_contract_use_the_native_ha_unit(self):
        member = property("Value", "number", "REAL", unit="l")
        entity, _ = self.entity(device("sensor", [member], device_class="volume"), {"Value": 15})
        self.assertEqual(entity.native_unit_of_measurement, "L")
        self.assertEqual(entity.native_value, 15)

    def test_contract_wire_values_reject_wrong_input_without_write(self):
        catalog = Mock(string_bytes=())
        self.assertEqual(contract_arguments((Parameter("mode", "SINT", "enum", None, None, {"heat": 3}),),
                                            ("heat",), catalog), (3.0,))
        with self.assertRaises(CommandError):
            contract_arguments((Parameter("name", "STRING[4]", "string", None, None),), ("abc",), catalog)
        with self.assertRaises(CommandError):
            contract_arguments((Parameter("value", "USINT", "number", 0, 100),), (1.1,), catalog)
