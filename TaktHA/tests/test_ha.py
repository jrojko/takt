"""Actual HA coordinator/entity smoke tests with a simulated EPSNET reader.

Run with HomeAssistant/.venv/Scripts/python.exe; the dependency-free test run
skips this module when Home Assistant is absent. No network or HA server starts.
"""
import asyncio
from datetime import date
import importlib.util
from pathlib import Path
import sys
import tempfile
from types import MappingProxyType
import unittest
from unittest.mock import Mock

if importlib.util.find_spec("homeassistant") is None:
    raise unittest.SkipTest("Home Assistant runtime is not installed")

from homeassistant.config_entries import ConfigEntry, ConfigEntryState
from homeassistant.core import HomeAssistant
from homeassistant.helpers.update_coordinator import UpdateFailed

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from custom_components.takt import binary_sensor, sensor
from custom_components.takt.catalog import EntitySpec, PubSymbol, parse_catalog
from custom_components.takt.const import DOMAIN
from custom_components.takt.coordinator import FoxtrotCoordinator
from custom_components.takt.epsnet import EpsnetClient, EpsnetError


class HomeAssistantSmokeTests(unittest.IsolatedAsyncioTestCase):
    async def asyncSetUp(self):
        config_root = ROOT / ".venv" / "test_configs"
        config_root.mkdir(parents=True, exist_ok=True)
        self.temp = tempfile.TemporaryDirectory(prefix="foxtrot_", dir=config_root)
        self.hass = HomeAssistant(self.temp.name)
        self.entry = ConfigEntry(
            version=1, minor_version=1, domain=DOMAIN, title="Foxtrot test",
            data={}, options={}, source="user", unique_id="test_house",
            discovery_keys=MappingProxyType({}), subentries_data=None,
            state=ConfigEntryState.SETUP_IN_PROGRESS,
        )
        self.symbols = {
            "davis_data.Temperature": PubSymbol("davis_data.Temperature", "R", 1, "REAL"),
            "davis_data.Humidity": PubSymbol("davis_data.Humidity", "R", 5, "USINT"),
            "HA_Living_State": PubSymbol("HA_Living_State", "R", 6, "BOOL", 0),
        }
        self.catalog = parse_catalog((ROOT / "tests/entities-v1.json").read_text(encoding="utf-8"), self.symbols)
        self.client = Mock(spec_set=EpsnetClient)
        self.client.read_program_identity.return_value = (55473, 55647)
        self.client.read_values.side_effect = self.values
        self.coordinator = FoxtrotCoordinator(self.hass, self.entry, self.client, self.catalog, self.symbols, 5)
        self.hass.data[DOMAIN] = {self.entry.entry_id: self.coordinator}

    @staticmethod
    def values(points):
        available = {"davis_data.Temperature": 8.89, "davis_data.Humidity": 79,
                     "HA_Living_State": False, "__plc_run": True}
        return {p.name: available[p.name] for p in points}

    async def asyncTearDown(self):
        await asyncio.wait_for(self.hass.async_stop(force=True), timeout=10)
        self.temp.cleanup()

    async def create_entities(self):
        entities = []
        await sensor.async_setup_entry(self.hass, self.entry, entities.extend)
        await binary_sensor.async_setup_entry(self.hass, self.entry, entities.extend)
        return entities

    async def test_real_platform_entities_and_metadata(self):
        await self.coordinator.async_config_entry_first_refresh()
        entities = await self.create_entities()
        self.assertEqual(len(entities), 3)
        temperature, humidity, light = entities
        self.assertIsInstance(temperature, sensor.SensorEntity)
        self.assertIsInstance(light, binary_sensor.BinarySensorEntity)
        self.assertEqual([e.unique_id for e in entities], [
            "test_house:davis_outdoor_temperature", "test_house:davis_outdoor_humidity",
            "test_house:light_living_state"])
        self.assertEqual([e.name for e in entities], [e.name for e in self.catalog.entities])
        self.assertEqual(temperature.native_value, 8.89)
        self.assertEqual(temperature.native_unit_of_measurement, "°C")
        self.assertEqual(temperature.device_class, "temperature")
        self.assertEqual(temperature.state_class, "measurement")
        self.assertEqual(humidity.native_value, 79)
        self.assertEqual(humidity.native_unit_of_measurement, "%")
        self.assertEqual(humidity.device_class, "humidity")
        self.assertEqual(humidity.state_class, "measurement")
        self.assertIs(light.is_on, False)
        self.assertEqual(light.device_class, "light")
        for entity in entities:
            self.assertTrue(entity.available)
            self.assertFalse(entity.should_poll)
            self.assertEqual(entity.device_info["identifiers"], {(DOMAIN, "test_house")})
            self.assertEqual(entity.extra_state_attributes["plc_symbol"], entity.spec.symbol)
            self.assertEqual(entity.extra_state_attributes["catalog_revision"], "2")
        self.assertNotIn("__plc_run", self.coordinator.data)
        self.assertEqual(self.client.read_program_identity.call_count, 2)
        self.assertEqual(self.client.read_values.call_count, 1)

    async def test_davis_storm_date_follows_plc_validity(self):
        spec = EntitySpec("davis_start_of_storm", "Začátek bouřky", "sensor",
                          "davis_data.StartOfStorm", device_class="date")
        entity = sensor.FoxtrotSensor(self.coordinator, spec)
        for plc_value in (date(1970, 1, 1), date(1992, 2, 24)):
            self.coordinator.data = {spec.symbol: plc_value}
            self.assertIsNone(entity.native_value)
        valid_date = date(2026, 7, 1)
        self.coordinator.data = {spec.symbol: valid_date}
        self.assertEqual(entity.native_value, valid_date)

    async def test_s307_tracks_on_and_off(self):
        await self.coordinator.async_config_entry_first_refresh()
        light = (await self.create_entities())[-1]
        self.assertIs(light.is_on, False)

        def switched_on(points):
            data = self.values(points)
            data["HA_Living_State"] = True
            return data

        self.client.read_values.side_effect = switched_on
        await self.coordinator.async_refresh()
        self.assertIs(light.is_on, True)
        self.client.read_values.side_effect = self.values
        await self.coordinator.async_refresh()
        self.assertIs(light.is_on, False)

    async def test_availability_failure_and_recovery(self):
        await self.coordinator.async_config_entry_first_refresh()
        entities = await self.create_entities()
        self.client.read_values.side_effect = EpsnetError("simulated timeout")
        with self.assertLogs("custom_components.takt.coordinator", level="ERROR"):
            await self.coordinator.async_refresh()
        self.assertFalse(self.coordinator.last_update_success)
        self.assertIsInstance(self.coordinator.last_exception, UpdateFailed)
        self.assertTrue(all(not e.available for e in entities))
        self.assertEqual(entities[0].native_value, 8.89)
        self.client.read_values.side_effect = self.values
        await self.coordinator.async_refresh()
        self.assertTrue(all(e.available for e in entities))

    async def test_program_change_latches_without_further_reads(self):
        await self.coordinator.async_config_entry_first_refresh()
        entities = await self.create_entities()
        self.client.read_program_identity.return_value = (1, 2)
        with self.assertLogs("custom_components.takt.coordinator", level="ERROR"):
            await self.coordinator.async_refresh()
        self.assertTrue(all(not e.available for e in entities))
        reads = self.client.read_program_identity.call_count
        self.client.read_program_identity.return_value = (55473, 55647)
        await self.coordinator.async_refresh()
        self.assertFalse(self.coordinator.last_update_success)
        self.assertEqual(self.client.read_program_identity.call_count, reads)
        self.assertEqual(self.client.read_values.call_count, 1)

    async def test_mid_snapshot_program_change_discards_values(self):
        await self.coordinator.async_config_entry_first_refresh()
        baseline = dict(self.coordinator.data)
        self.client.read_program_identity.side_effect = [(55473, 55647), (1, 2)]
        with self.assertLogs("custom_components.takt.coordinator", level="ERROR"):
            await self.coordinator.async_refresh()
        self.assertFalse(self.coordinator.last_update_success)
        self.assertEqual(self.coordinator.data, baseline)
        self.assertTrue(self.coordinator._program_changed)

    async def test_stopped_plc_unavailable_then_recovers(self):
        await self.coordinator.async_config_entry_first_refresh()
        entities = await self.create_entities()
        def stopped(points):
            data = self.values(points)
            data["__plc_run"] = False
            return data
        self.client.read_values.side_effect = stopped
        with self.assertLogs("custom_components.takt.coordinator", level="ERROR"):
            await self.coordinator.async_refresh()
        self.assertTrue(all(not e.available for e in entities))
        self.assertIn("not in RUN", str(self.coordinator.last_exception))
        self.assertFalse(self.coordinator._program_changed)
        self.client.read_values.side_effect = self.values
        await self.coordinator.async_refresh()
        self.assertTrue(all(e.available for e in entities))


if __name__ == "__main__":
    unittest.main()
