"""HA entities of the Takt export (entities.json version 2): light and cover over a fake PLC memory; no sockets.

The fixture examples/entities-v2-pilot.json is the catalog of the pilot examples/CP1001Projects/ExportPilot."""
import asyncio
import copy
from dataclasses import replace
import importlib.util
import json
import math
from pathlib import Path
import struct
import sys
import tempfile
from types import MappingProxyType
import unittest
from unittest.mock import AsyncMock, Mock, patch

if importlib.util.find_spec("homeassistant") is None:
    raise unittest.SkipTest("Home Assistant runtime is not installed")

from homeassistant.components.cover import CoverEntityFeature
from homeassistant.components.light import ColorMode
from homeassistant.config_entries import ConfigEntry, ConfigEntryState
from homeassistant.core import HomeAssistant
from homeassistant.exceptions import HomeAssistantError

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from custom_components.takt import _remove_stale_entities, cover, er, light  # noqa: E402
from custom_components.takt.const import DOMAIN  # noqa: E402
from custom_components.takt.coordinator import FoxtrotExportCoordinator  # noqa: E402
from custom_components.takt.export import parse_export  # noqa: E402
from custom_components.takt.files import LoadedFiles  # noqa: E402

sys.path.insert(0, str(Path(__file__).resolve().parent))
from test_export import FakePlc  # noqa: E402

FIXTURE = ROOT / "examples" / "entities-v2-pilot.json"


def catalog():
    doc = json.loads(FIXTURE.read_text(encoding="utf-8"))
    doc = copy.deepcopy(doc)
    doc["entities"] = []          # version-1 entities need a .pub; covered by test_ha_control
    return parse_export(json.dumps(doc))


class RegistryCleanupTests(unittest.TestCase):
    def test_partial_catalog_or_setup_preserves_settings_until_complete_reload(self):
        doc = json.loads(FIXTURE.read_text(encoding="utf-8"))
        doc["entities"] = []
        complete = parse_export(json.dumps(doc))
        current = {f"{complete.controller_id}:{device.id}" for device in complete.devices}
        existing = Mock(unique_id=next(iter(current)), entity_id="light.custom_name")
        stale = Mock(unique_id="export_pilot:old", entity_id="light.old")
        registry, hass, entry = Mock(), Mock(), Mock()
        doc["devices"].append({"id": "old", "contract_id": "custom.light", "platform": "unknown"})
        with self.assertLogs("custom_components.takt.export", level="ERROR"):
            partial = parse_export(json.dumps(doc))
        self.assertEqual(partial.devices, complete.devices)
        with patch.object(er, "async_get", return_value=registry), \
                patch.object(er, "async_entries_for_config_entry", return_value=[existing, stale]):
            with self.assertLogs("custom_components.takt", level="WARNING"):
                _remove_stale_entities(hass, entry, LoadedFiles(None, {}, partial), current)
                _remove_stale_entities(hass, entry, LoadedFiles(None, {}, complete), current - {existing.unique_id})
            registry.async_remove.assert_not_called()
            _remove_stale_entities(hass, entry, LoadedFiles(None, {}, complete), current)
            registry.async_remove.assert_called_once_with(stale.entity_id)

    def test_entry_of_another_controller_keeps_its_entities(self):
        """Another program at the entry's address (e.g. a new project on the test PLC) is not adopted by the entry."""
        from homeassistant.exceptions import ConfigEntryNotReady
        from custom_components import takt
        hass = Mock()
        hass.async_add_executor_job = AsyncMock(return_value=LoadedFiles(None, {}, catalog()))
        hass.config_entries.async_forward_entry_setups = AsyncMock()
        entry = Mock(unique_id="takt_house", data={"host": "192.0.2.22", "port": 61682, "station": 1, "scan_interval": 5})
        with patch.object(takt, "_remove_stale_entities") as cleanup, \
                patch.object(takt, "FoxtrotExportCoordinator") as coordinator:
            with self.assertRaisesRegex(ConfigEntryNotReady, "'export_pilot'.*'takt_house'"):
                asyncio.run(takt.async_setup_entry(hass, entry))
        cleanup.assert_not_called()
        coordinator.assert_not_called()
        hass.config_entries.async_forward_entry_setups.assert_not_called()


class PilotPlc(FakePlc):
    """FakePlc whose accepted commands change the properties like the pilot program (blinds jump to the target)."""

    def __init__(self, c, revision=None):
        super().__init__(c, revision)
        self.codes = {cmd.command: (d.id, name) for d in c.devices for name, cmd in d.commands.items()}
        for d in c.devices:
            for property in d.properties.values():
                if property.command is not None:
                    self.codes[property.command] = (d.id, property.name)
        self.mark("fast", 1)
        self.mark("slow", 1)
        self.bump = True          # False: the marker stays until the end of the period (a read right after ack)

    def _cycle(self):
        before = len(self.calls)
        super()._cycle()
        if len(self.calls) == before:
            return
        code, args = self.calls[-1]
        device, name = self.codes[code]
        if name in ("on", "brightness"):
            self.property(device, name, bool(args[0]) if name == "on" else int(args[0]))
        elif name == "open":
            self.property(device, "position", 100)
        elif name == "close":
            self.property(device, "position", 0)
        elif name == "set_position":
            self.property(device, "position", int(args[0]))
            self.property(device, "tilt", int(args[1]))
        if not self.bump:
            return
        segment = self.c.device(device).properties[next(iter(self.c.device(device).properties))].segment
        s = next(s for s in self.c.segments if s.name == segment)
        self.mark(segment, struct.unpack_from("<H", self.r, s.mark_address)[0] % 65535 + 1)


class ExportEntityTests(unittest.IsolatedAsyncioTestCase):
    async def asyncSetUp(self):
        config_root = ROOT / ".venv" / "test_configs"
        config_root.mkdir(parents=True, exist_ok=True)
        self.temp = tempfile.TemporaryDirectory(prefix="foxtrot_export_", dir=config_root)
        self.hass = HomeAssistant(self.temp.name)
        self.entry = ConfigEntry(
            version=1, minor_version=1, domain=DOMAIN, title="Export test",
            data={}, options={}, source="user", unique_id="export_pilot",
            discovery_keys=MappingProxyType({}), subentries_data=None,
            state=ConfigEntryState.SETUP_IN_PROGRESS,
        )
        self.c = catalog()
        self.plc = PilotPlc(self.c)
        self.plc.property("study", "brightness", 100)
        self.plc.property("blind_living", "position", 40)
        self.plc.property("blind_living", "tilt", 30)
        self.coordinator = FoxtrotExportCoordinator(self.hass, self.entry, self.plc, LoadedFiles(None, {}, self.c), 5)
        self.hass.data[DOMAIN] = {self.entry.entry_id: self.coordinator}
        await self.coordinator.async_config_entry_first_refresh()
        lights, covers = [], []
        await light.async_setup_entry(self.hass, self.entry, lights.extend)
        await cover.async_setup_entry(self.hass, self.entry, covers.extend)
        self.lights = {e.device.id: e for e in lights}
        self.covers = {e.device.id: e for e in covers}

    async def asyncTearDown(self):
        await asyncio.wait_for(self.hass.async_stop(force=True), timeout=10)
        self.temp.cleanup()

    def last_call(self):
        code, args = self.plc.calls[-1]
        return self.plc.codes[code], args

    def test_entities_follow_the_ha_selection_of_the_export(self):
        self.assertEqual(set(self.lights), {"bathroom", "kitchen", "study", "living", "garden"})
        self.assertEqual(set(self.covers), {"blind_living", "blind_study"})
        self.assertEqual(self.lights["kitchen"].unique_id, "export_pilot:kitchen")
        self.assertEqual(self.lights["kitchen"].supported_color_modes, {ColorMode.ONOFF})
        self.assertEqual(self.lights["study"].supported_color_modes, {ColorMode.BRIGHTNESS})
        features = self.covers["blind_living"].supported_features
        for flag in (CoverEntityFeature.OPEN, CoverEntityFeature.CLOSE, CoverEntityFeature.STOP,
                     CoverEntityFeature.SET_POSITION, CoverEntityFeature.SET_TILT_POSITION):
            self.assertTrue(features & flag, flag)

    async def test_light_on_off_through_the_mailbox_and_state_from_the_plc(self):
        kitchen = self.lights["kitchen"]
        self.assertIs(kitchen.is_on, False)
        await kitchen.async_turn_on()
        self.assertEqual(self.last_call()[0], ("kitchen", "on"))
        self.assertEqual(self.last_call()[1][0], 1.0)
        self.assertTrue(math.isnan(self.last_call()[1][1]))   # unused argument
        self.assertIs(kitchen.is_on, True)
        await kitchen.async_turn_off()
        self.assertEqual(self.last_call()[0], ("kitchen", "on"))
        self.assertEqual(self.last_call()[1][0], 0.0)
        self.assertIs(kitchen.is_on, False)
        # one write of the whole mailbox per command, register R
        self.assertTrue(all(reg == "R" for reg, _, _ in self.plc.writes))
        self.assertEqual(len(self.plc.writes), 2)

    async def test_brightness_defaults_respect_setter_and_one_sided_limits(self):
        lamp = self.lights["study"]
        dim = lamp.device.properties["brightness"]
        for low, high, minimum, maximum, expected in (
            (None, None, -128, 127, [0, 64, 127]),
            (None, -10, -32768, -10, [-32768, -16389, -10]),
            (300, None, 300, 65535, [300, 32918, 65535]),
            (300, None, 300, 4294967295, [300, 2147483798, 4294967295]),
            (None, None, 0, 65535, [0, 128, 255]),
        ):
            param = replace(dim.parameters[0], min=minimum, max=maximum)
            prop = replace(dim, min=low, max=high, parameters=(param,))
            device = replace(lamp.device, properties={**lamp.device.properties, "brightness": prop})
            entity = light.FoxtrotExportLight(self.coordinator, device)
            with patch.object(self.coordinator, "async_export_command", new_callable=AsyncMock) as send:
                for brightness, wanted in zip((1, 128, 255), expected):
                    send.reset_mock()
                    await entity.async_turn_on(brightness=brightness)
                    self.assertEqual(send.await_args_list[0].args, (device.id, "brightness", wanted))
                    with patch.object(entity, "plc_value", return_value=wanted):
                        self.assertAlmostEqual(entity.brightness, brightness, delta=1)

    async def test_brightness_maps_onto_the_property_range(self):
        study = self.lights["study"]
        self.assertEqual(study.brightness, 255)
        await study.async_turn_on(brightness=128)
        calls = [self.plc.codes[c] for c, _ in self.plc.calls]
        self.assertEqual(calls, [("study", "brightness"), ("study", "on")])
        level = self.plc.calls[0][1][0]
        self.assertEqual(level, 50.0)
        self.assertIs(study.is_on, True)
        self.assertEqual(study.brightness, round(1 + (50 - 1) * 254 / 99))

    async def test_cover_position_tilt_and_commands(self):
        blind = self.covers["blind_living"]
        self.assertEqual(blind.current_cover_position, 40)
        self.assertEqual(blind.current_cover_tilt_position, 30)
        self.assertFalse(blind.is_closed)
        await blind.async_set_cover_position(position=55)
        self.assertEqual(self.last_call(), (("blind_living", "set_position"), [55.0, 30.0]))
        # the pilot has a writable tilt with its own command: only the slats move
        await blind.async_set_cover_tilt_position(tilt_position=35)
        key, args = self.last_call()
        self.assertEqual((key, args[0]), (("blind_living", "tilt"), 35.0))
        # a cover without that command goes through set_position with the current position
        blind._tilt = replace(blind._tilt, write=False)
        await blind.async_set_cover_tilt_position(tilt_position=25)
        self.assertEqual(self.last_call(), (("blind_living", "set_position"), [55.0, 25.0]))
        await blind.async_close_cover()
        self.assertEqual(self.last_call()[0], ("blind_living", "close"))
        self.assertTrue(blind.is_closed)
        await blind.async_open_cover()
        self.assertEqual(blind.current_cover_position, 100)
        await blind.async_stop_cover()
        self.assertEqual(self.last_call()[0], ("blind_living", "stop"))

    async def test_cover_uses_property_scale_even_with_wide_command_limits(self):
        blind = self.covers["blind_living"]
        param, tilt = blind._set.parameters
        blind._set = replace(blind._set, parameters=(replace(param, min=-32768, max=32767), tilt))
        for low, high, raw in ((None, None, 60), (10, None, 64), (None, 80, 48)):
            blind._pos = replace(blind._pos, min=low, max=high)
            await blind.async_set_cover_position(position=60)
            self.assertEqual(self.last_call()[1], [float(raw), 30.0])
            self.assertEqual(blind.current_cover_position, 60)

    async def test_unknown_axis_prevents_write_and_known_axis_is_preserved_exactly(self):
        blind = self.covers["blind_living"]
        blind._tilt = replace(blind._tilt, write=False)      # both axes only through set_position
        with patch.object(blind, "plc_value", return_value=None):
            with self.assertRaises(HomeAssistantError):
                await blind.async_set_cover_position(position=60)
            with self.assertRaises(HomeAssistantError):
                await blind.async_set_cover_tilt_position(tilt_position=55)
        self.assertEqual(self.plc.writes, [])
        blind._tilt = replace(blind._tilt, min=0, max=1000)
        self.plc.property("blind_living", "tilt", 31)
        await blind.async_set_cover_position(position=60)
        self.assertEqual(self.last_call()[1], [60.0, 31.0])

    async def test_preserved_axis_uses_locked_read_even_without_marker_change(self):
        blind = self.covers["blind_living"]
        self.plc.property("blind_living", "tilt", 71)
        self.assertEqual(blind.current_cover_tilt_position, 30)
        await blind.async_set_cover_position(position=60)
        self.assertEqual(self.last_call()[1], [60.0, 71.0])

    async def test_reload_serializes_generations_and_cancels_queued_command(self):
        from custom_components.takt import async_unload_entry

        old = self.coordinator
        new = FoxtrotExportCoordinator(self.hass, self.entry, self.plc, LoadedFiles(None, {}, self.c), 5)
        self.assertIs(old._io_lock, new._io_lock)
        self.hass.config_entries = Mock()
        unload = self.hass.config_entries.async_unload_platforms = AsyncMock(return_value=False)
        self.assertFalse(await async_unload_entry(self.hass, self.entry))
        self.assertFalse(old.retired.is_set())
        loop = asyncio.get_running_loop()
        started = asyncio.Event()
        execute = old._execute_export

        def worker(*args):
            loop.call_soon_threadsafe(started.set)
            return execute(*args)

        old._execute_export = worker
        with old._io_lock:
            pending = asyncio.create_task(self.lights["kitchen"].async_turn_on())
            await asyncio.wait_for(started.wait(), 3)
            unload.return_value = True
            self.assertTrue(await async_unload_entry(self.hass, self.entry))
        with self.assertRaises(HomeAssistantError):
            await pending
        self.assertEqual(self.plc.writes, [])
        await new.async_export_command("kitchen", "on", True)
        self.assertEqual(len(self.plc.writes), 1)

    async def test_state_right_after_a_command_with_the_old_marker(self):
        # block 7 on CP-1001: the PLC confirms the command before the period ends, the read after ack has the old marker
        self.plc.bump = False
        kitchen, study = self.lights["kitchen"], self.lights["study"]
        await kitchen.async_turn_on()
        self.assertIs(kitchen.is_on, True)
        await study.async_turn_on(brightness=128)
        self.assertEqual(study.brightness, round(1 + (50 - 1) * 254 / 99))
        # a plain poll with the old marker keeps the decoded values
        await self.coordinator.async_refresh()
        self.assertIs(kitchen.is_on, True)

    async def test_refused_command_is_an_error_without_retry(self):
        self.plc.respond = False
        with self.assertRaisesRegex(HomeAssistantError, "no automatic retry"):
            await self.lights["kitchen"].async_turn_on()
        self.assertEqual(len(self.plc.writes), 1)

    async def test_other_build_in_the_plc_blocks_commands_and_latches(self):
        struct.pack_into("<I", self.plc.r, self.c.revision_point[1], self.c.plc_revision ^ 1)
        with self.assertRaisesRegex(HomeAssistantError, "no automatic retry"):
            await self.lights["kitchen"].async_turn_on()
        self.assertEqual(self.plc.writes, [])
        struct.pack_into("<I", self.plc.r, self.c.revision_point[1], self.c.plc_revision)
        await self.coordinator.async_refresh()
        self.assertFalse(self.coordinator.last_update_success)
        self.assertFalse(self.lights["kitchen"].available)

    async def test_catalog_from_the_plc_reloads_the_entry_once_after_another_build(self):
        self.assertEqual(self.coordinator.unique_ids, {f"export_pilot:{d}" for d in (*self.lights, *self.covers)})
        self.hass.config_entries = Mock()
        await self.coordinator.async_refresh()
        self.hass.config_entries.async_schedule_reload.assert_not_called()   # files copied by hand: latch only
        self.coordinator.auto_reload = True
        self.coordinator._program_changed = False
        struct.pack_into("<I", self.plc.r, self.c.revision_point[1], self.c.plc_revision ^ 1)
        await self.coordinator.async_refresh()
        await self.coordinator.async_refresh()
        with self.assertRaisesRegex(HomeAssistantError, "no automatic retry"):
            await self.lights["kitchen"].async_turn_on()
        self.hass.config_entries.async_schedule_reload.assert_called_once_with(self.entry.entry_id)
        self.assertFalse(self.coordinator.last_update_success)

    async def test_write_block_service_finds_the_plc_and_reloads_after_another_upload(self):
        from custom_components import takt
        from homeassistant.exceptions import ServiceValidationError
        from test_export import BLOCK, variant
        c = parse_export(variant(lambda d: d.update(input_blocks=[BLOCK], entities=[])))
        plc = PilotPlc(c)
        coordinator = FoxtrotExportCoordinator(self.hass, self.entry, plc, LoadedFiles(None, {}, c), 5)
        coordinator.data = {}
        coordinator.auto_reload = True
        await takt.async_setup(self.hass, {})

        async def call(**data):
            await self.hass.services.async_call(DOMAIN, "write_block", {"block": "tc", **data}, blocking=True)

        values = {"Mode": "Off", "Supply": 30, "Level": 2}
        with self.assertRaisesRegex(ServiceValidationError, "No loaded"):
            await call(values=values)
        self.hass.data[DOMAIN]["second"] = coordinator
        coordinator._read_snapshot()
        await call(values=values)
        await call(values=values, config_entry_id="second")
        self.assertEqual([w[2][-1] for w in plc.writes], [1, 2])
        with self.assertRaisesRegex(ServiceValidationError, "missing"):
            await call(values={})
        self.hass.data[DOMAIN]["third"] = coordinator
        with self.assertRaisesRegex(ServiceValidationError, "config_entry_id"):
            await call(values=values)
        del self.hass.data[DOMAIN]["third"]
        self.hass.config_entries = Mock()
        plc.s[70] = 9
        with self.assertRaisesRegex(HomeAssistantError, "uploaded"):
            await call(values=values)
        self.hass.config_entries.async_schedule_reload.assert_called_once_with(self.entry.entry_id)
        self.assertEqual(len(plc.writes), 2)

    async def test_direct_command_bypasses_the_mailbox_and_reads_the_state(self):
        from test_export import direct_catalog
        c = direct_catalog()
        plc = PilotPlc(c)
        plc.bump = False   # the device has no property, so no segment to mark
        coordinator = FoxtrotExportCoordinator(self.hass, self.entry, plc, LoadedFiles(None, {}, c), 5)
        coordinator.auto_reload = True
        await coordinator.async_export_command("zal", "SetPosition", 40)   # reads the identity first
        self.assertEqual(coordinator._program_identity, (0, 0))
        self.assertEqual(plc.writes, [("R", 41000, b"\x05\x28")])
        batches = len(plc.batches)
        await coordinator.async_export_command("zal", "Lamp", True)
        self.assertEqual(plc.writes[1:], [("Y", 45, 3, True)])
        self.assertEqual(plc.batches[batches], [("S", 2, 1), (*c.revision_point, 4), ("S", 70, 4)])
        self.assertEqual(len(plc.batches[-1]), len(c.reads) + 2)           # the fresh state after the write
        self.assertEqual(plc.calls, [])
        with self.assertRaisesRegex(HomeAssistantError, "outside"):
            await coordinator.async_export_command("zal", "SetPosition", 101)
        await coordinator.async_export_command("zal", "Slow")              # no target: the mailbox
        self.assertEqual(plc.calls[-1][0], 906)
        writes = len(plc.writes)
        self.hass.config_entries = Mock()
        plc.s[70] = 9
        for message in ("uploaded", "uploaded"):                           # latched until the reload
            with self.assertRaisesRegex(HomeAssistantError, message):
                await coordinator.async_export_command("zal", "Lamp", False)
        self.hass.config_entries.async_schedule_reload.assert_called_once_with(self.entry.entry_id)
        self.assertEqual(len(plc.writes), writes)

    async def test_stop_mode_blocks_commands(self):
        self.plc.s[2] = 0
        with self.assertRaises(HomeAssistantError):
            await self.covers["blind_living"].async_open_cover()
        self.assertEqual(self.plc.writes, [])

    async def test_entity_writes_its_state_only_when_its_values_change(self):
        kitchen, living = self.lights["kitchen"], self.lights["living"]
        written = []
        for entity in (kitchen, living):
            entity.hass = self.hass
            entity.entity_id = f"light.{entity.device.id}"
            entity._written = entity._own()
            entity.async_write_ha_state = (lambda e=entity: written.append(e.device.id))
            self.coordinator.async_add_listener(entity._handle_coordinator_update)
        self.plc.property("kitchen", "on", True)
        self.plc.mark("fast", 2)
        await self.coordinator.async_refresh()
        self.assertEqual(written, ["kitchen"])
        await self.coordinator.async_refresh()
        self.assertEqual(written, ["kitchen"])


if __name__ == "__main__":
    unittest.main()
