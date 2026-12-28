"""HA entities of the Takt export against a running PLC or simulator (block 7 of TaktCompiler/docs/plan-spolecneho-exportu.md).

The real coordinator, light and cover platforms and EPSNET client of the integration, with the export pilot
(examples/CP1001Projects/ExportPilot) in the PLC. Skipped unless all three variables are set:
  FOXTROT_LIVE_TESTS=1  explicitly allow commands on the test PLC for this run
  FOXTROT_LIVE_PLC  host:port, e.g. 127.0.0.1:41700 (F2 simulator of Run-Integration.ps1) or 192.0.2.22:61682
  FOXTROT_LIVE_DIR  folder with entities.json (version 2, after takt mosaic-verify) and the .pub of that build
FOXTROT_LIVE_RESTART=1 also runs the warm restart (plc.exe halt / restart hot); only on a PLC that may be restarted."""
import asyncio
import importlib.util
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import time
from types import MappingProxyType
import unittest

if os.environ.get("FOXTROT_LIVE_TESTS") != "1":
    raise unittest.SkipTest("Live PLC tests require explicit FOXTROT_LIVE_TESTS=1")
if importlib.util.find_spec("homeassistant") is None:
    raise unittest.SkipTest("Home Assistant runtime is not installed")
LIVE_PLC = os.environ.get("FOXTROT_LIVE_PLC")
LIVE_DIR = os.environ.get("FOXTROT_LIVE_DIR")
if not (LIVE_PLC and LIVE_DIR):
    raise unittest.SkipTest("Both FOXTROT_LIVE_PLC and FOXTROT_LIVE_DIR must be set")

from homeassistant.config_entries import ConfigEntry, ConfigEntryState
from homeassistant.core import HomeAssistant
from homeassistant.exceptions import HomeAssistantError

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from custom_components.takt import cover, light  # noqa: E402
from custom_components.takt.const import DOMAIN  # noqa: E402
from custom_components.takt.coordinator import FoxtrotExportCoordinator  # noqa: E402
from custom_components.takt.epsnet import EpsnetClient  # noqa: E402
from custom_components.takt.export import read_snapshot  # noqa: E402
from custom_components.takt.files import load_any  # noqa: E402

PLCEXE = Path(r"C:\Program Files (x86)\Teco\Mosaic 2026.1\Application\plc.exe")


def plc(*action):
    """plc.exe local; the programming channel is refused while other EPSNET traffic holds it, so retry."""
    for _ in range(15):
        r = subprocess.run([str(PLCEXE), "local", LIVE_PLC, *action], capture_output=True, timeout=60)
        if r.returncode == 0:
            return True
        time.sleep(2)
    return False


class LiveExportEntityTests(unittest.IsolatedAsyncioTestCase):
    async def asyncSetUp(self):
        config_root = ROOT / ".venv" / "test_configs"
        config_root.mkdir(parents=True, exist_ok=True)
        self.temp = tempfile.TemporaryDirectory(prefix="foxtrot_live_", dir=config_root)
        self.hass = HomeAssistant(self.temp.name)
        self.entry = ConfigEntry(
            version=1, minor_version=1, domain=DOMAIN, title="Export live",
            data={}, options={}, source="user", unique_id="export_pilot_live",
            discovery_keys=MappingProxyType({}), subentries_data=None,
            state=ConfigEntryState.SETUP_IN_PROGRESS,
        )
        folder = Path(LIVE_DIR)
        pub = next(iter(sorted(folder.glob("*.pub"))), None)
        self.loaded = load_any(folder / "entities.json", pub)
        host, port = LIVE_PLC.split(":")
        self.client = EpsnetClient(host, port=int(port), timeout=1.0)
        self.probe = EpsnetClient(host, port=int(port), timeout=1.0)    # independent reads of the PLC memory
        self.coordinator = FoxtrotExportCoordinator(self.hass, self.entry, self.client, self.loaded, 5)
        self.hass.data[DOMAIN] = {self.entry.entry_id: self.coordinator}
        await self.coordinator.async_config_entry_first_refresh()
        lights, covers = [], []
        await light.async_setup_entry(self.hass, self.entry, lights.extend)
        await cover.async_setup_entry(self.hass, self.entry, covers.extend)
        self.lights = {e.device.id: e for e in lights if hasattr(e, "device")}
        self.covers = {e.device.id: e for e in covers}

    async def asyncTearDown(self):
        await asyncio.wait_for(self.hass.async_stop(force=True), timeout=10)
        self.temp.cleanup()

    def plc_value(self, device, property):
        return read_snapshot(self.probe, self.loaded.export).values[(device, property)]

    async def until(self, condition, seconds=8.0):
        end = time.monotonic() + seconds
        while time.monotonic() < end:
            await self.coordinator.async_refresh()
            if condition():
                return True
            await asyncio.sleep(0.1)
        return False

    async def test_light_entities_drive_the_plc(self):
        kitchen = self.lights["kitchen"]
        await kitchen.async_turn_on()
        self.assertIs(kitchen.is_on, True)
        self.assertIs(self.plc_value("kitchen", "on"), True)
        await kitchen.async_turn_off()
        self.assertIs(kitchen.is_on, False)
        self.assertIs(self.plc_value("kitchen", "on"), False)

        study = self.lights["study"]
        await study.async_turn_on(brightness=128)
        self.assertEqual(self.plc_value("study", "brightness"), 50)
        self.assertIs(self.plc_value("study", "on"), True)
        self.assertEqual(study.brightness, round(1 + (50 - 1) * 254 / 99))
        await study.async_turn_on(brightness=255)
        self.assertEqual(self.plc_value("study", "brightness"), 100)
        await study.async_turn_off()
        self.assertIs(study.is_on, False)
        # garden lies in the slow segment (1000 ms): the entity follows once its marker advances
        garden = self.lights["garden"]
        await garden.async_turn_on(brightness=1)
        self.assertEqual(self.plc_value("garden", "brightness"), 1)
        self.assertTrue(await self.until(lambda: garden.is_on is True and garden.brightness == 1, 3))
        await garden.async_turn_off()

    async def test_cover_entity_moves_the_simulated_blind(self):
        blind = self.covers["blind_study"]
        await blind.async_close_cover()
        self.assertTrue(await self.until(lambda: blind.current_cover_position == 0))
        await blind.async_set_cover_position(position=30)
        self.assertTrue(await self.until(lambda: blind.current_cover_position == 30), blind.current_cover_position)
        self.assertFalse(blind.is_closed)
        await blind.async_set_cover_tilt_position(tilt_position=60)
        self.assertTrue(await self.until(lambda: blind.current_cover_tilt_position == 60), blind.current_cover_tilt_position)
        self.assertEqual(blind.current_cover_position, 30)       # a cover at rest keeps its position on a tilt change
        await blind.async_open_cover()
        self.assertTrue(await self.until(lambda: (blind.current_cover_position or 0) > 40))
        await blind.async_stop_cover()
        await asyncio.sleep(0.3)
        await self.coordinator.async_refresh()
        held = blind.current_cover_position
        await asyncio.sleep(0.5)
        await self.coordinator.async_refresh()
        self.assertEqual(blind.current_cover_position, held)
        self.assertLess(held, 100)
        await blind.async_close_cover()
        self.assertTrue(await self.until(lambda: blind.is_closed is True))

    async def test_commands_out_of_range_are_refused_before_sending(self):
        ack = self.client.read_blocks([("R", self.loaded.export.mailbox.members["ack"][0], 2)])[0]
        with self.assertRaises(HomeAssistantError):
            await self.coordinator.async_export_command("study", "brightness", 150)
        self.assertEqual(self.client.read_blocks([("R", self.loaded.export.mailbox.members["ack"][0], 2)])[0], ack)

    @unittest.skipUnless(os.environ.get("FOXTROT_LIVE_RESTART") == "1", "FOXTROT_LIVE_RESTART is not 1")
    async def test_warm_restart_entities_recover_without_reload(self):
        kitchen = self.lights["kitchen"]
        await kitchen.async_turn_on()
        self.assertIs(kitchen.is_on, True)
        self.assertTrue(plc("halt"))
        await self.coordinator.async_refresh()
        self.assertFalse(self.coordinator.last_update_success)
        self.assertFalse(kitchen.available)
        with self.assertRaises(HomeAssistantError):
            await kitchen.async_turn_off()
        self.assertTrue(plc("restart", "hot"))
        self.assertTrue(await self.until(lambda: self.coordinator.last_update_success, 5))
        self.assertTrue(kitchen.available)
        self.assertIs(kitchen.is_on, False)                      # initial value after the restart
        await kitchen.async_turn_on()
        self.assertIs(self.plc_value("kitchen", "on"), True)
        await kitchen.async_turn_off()


if __name__ == "__main__":
    unittest.main()
