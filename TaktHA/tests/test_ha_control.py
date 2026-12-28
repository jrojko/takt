"""Actual HA control tests with fake EPSNET I/O; no sockets or PLC writes."""
import asyncio
import errno
import importlib.util
from pathlib import Path
import sys
import tempfile
import threading
from types import MappingProxyType
import unittest
from unittest.mock import Mock, patch

if importlib.util.find_spec("homeassistant") is None:
    raise unittest.SkipTest("Home Assistant runtime is not installed")

from homeassistant.config_entries import ConfigEntry, ConfigEntryState
from homeassistant.core import HomeAssistant
from homeassistant.exceptions import HomeAssistantError

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from custom_components.takt import light
from custom_components.takt.catalog import Catalog, EntitySpec, PubSymbol
from custom_components.takt.const import DOMAIN
from custom_components.takt.coordinator import FoxtrotCoordinator
from custom_components.takt.epsnet import EpsnetClient, EpsnetError


class HomeAssistantControlTests(unittest.IsolatedAsyncioTestCase):
    async def asyncSetUp(self):
        config_root = ROOT / ".venv" / "test_configs"
        config_root.mkdir(parents=True, exist_ok=True)
        self.temp = tempfile.TemporaryDirectory(prefix="foxtrot_control_", dir=config_root)
        self.hass = HomeAssistant(self.temp.name)
        self.entry = ConfigEntry(
            version=1, minor_version=1, domain=DOMAIN, title="Control test",
            data={}, options={}, source="user", unique_id="control_test",
            discovery_keys=MappingProxyType({}), subentries_data=None,
            state=ConfigEntryState.SETUP_IN_PROGRESS,
        )
        self.spec = EntitySpec("s307", "Living room", "light", "state", command_symbol="request")
        self.direct_spec = EntitySpec("direct", "Hall", "light", "direct", command_symbol="direct")
        self.readonly = EntitySpec("readonly", "Observed state", "binary_sensor", "state")
        self.catalog = Catalog(1, "test", "control_test", "Test PLC", (self.spec, self.direct_spec, self.readonly))
        self.symbols = {"state": PubSymbol("state", "R", 10, "BOOL", 0),
                        "direct": PubSymbol("direct", "R", 10, "BOOL", 1, access="PUB_INOUT"),
                        "request": PubSymbol("request", "R", 20, "USINT")}
        self.state, self.direct_state, self.run, self.mailbox = False, False, True, 0
        self.client = Mock(spec_set=EpsnetClient)
        self.client.read_program_identity.return_value = (10, 20)
        self.client.read_values.side_effect = self.values
        self.coordinator = FoxtrotCoordinator(self.hass, self.entry, self.client, self.catalog, self.symbols, 5)
        self.hass.data[DOMAIN] = {self.entry.entry_id: self.coordinator}
        await self.coordinator.async_config_entry_first_refresh()
        entities = []
        await light.async_setup_entry(self.hass, self.entry, entities.extend)
        self.assertEqual(len(entities), 2)
        self.light, self.direct_light = entities

    def values(self, points):
        available = {"state": self.state, "direct": self.direct_state, "__plc_run": self.run,
                     "request": self.mailbox, "__takt_revision": getattr(self, "takt_revision", 0)}
        return {p.name: available[p.name] for p in points}

    async def asyncTearDown(self):
        await asyncio.wait_for(self.hass.async_stop(force=True), timeout=10)
        self.temp.cleanup()

    async def test_retired_direct_coordinator_cannot_write(self):
        self.coordinator.retired.set()
        with self.assertRaises(HomeAssistantError):
            await self.light.async_turn_on()
        self.client.write_command.assert_not_called()

    async def test_on_off_write_exact_command_without_optimistic_state(self):
        self.assertIsInstance(self.light, light.LightEntity)
        self.assertIs(self.light.is_on, False)
        await self.light.async_turn_on()
        self.client.write_command.assert_called_once_with(self.symbols["request"], 1)
        self.assertIs(self.light.is_on, False)
        await self.light.async_turn_off()
        self.assertEqual(self.client.write_command.call_args_list[-1].args, (self.symbols["request"], 2))
        self.assertIs(self.light.is_on, False)
        self.state = True
        await self.coordinator.async_refresh()
        self.assertIs(self.light.is_on, True)

    async def test_direct_light_writes_only_its_bit_and_reads_back_the_output(self):
        self.mailbox = 2
        self.client.read_values.reset_mock()
        await self.direct_light.async_turn_on()
        self.client.write_bool.assert_called_once_with(self.symbols["direct"], True)
        self.client.write_command.assert_not_called()
        self.assertIs(self.direct_light.is_on, False)
        self.assertEqual(self.client.read_values.call_count, 2)
        for call in self.client.read_values.call_args_list:
            self.assertFalse(any(point.name == "request" for point in call.args[0]))

        def write(_symbol, value):
            self.direct_state = value

        self.client.write_bool.side_effect = write
        await self.direct_light.async_turn_on()
        self.assertIs(self.direct_light.is_on, True)
        await self.direct_light.async_turn_off()
        self.client.write_bool.assert_called_with(self.symbols["direct"], False)
        self.assertIs(self.direct_light.is_on, False)
        self.assertIs(self.light.is_on, False)

    async def test_direct_light_checks_run_and_does_not_retry(self):
        self.run = False
        with self.assertRaisesRegex(HomeAssistantError, "not in RUN"):
            await self.direct_light.async_turn_on()
        self.client.write_bool.assert_not_called()
        self.run = True
        self.client.write_bool.side_effect = EpsnetError("ACK timed out; result unknown")
        with self.assertRaisesRegex(HomeAssistantError, "no automatic retry.*unknown"):
            await self.direct_light.async_turn_on()
        self.client.write_bool.assert_called_once_with(self.symbols["direct"], True)

    async def test_stop_blocks_write(self):
        self.run = False
        with self.assertRaisesRegex(HomeAssistantError, "not in RUN"):
            await self.light.async_turn_on()
        self.client.write_command.assert_not_called()
        self.assertFalse(self.light.available)

    async def test_program_change_blocks_write_and_latches(self):
        self.client.read_program_identity.return_value = (11, 20)
        with self.assertRaisesRegex(HomeAssistantError, "program changed"):
            await self.light.async_turn_on()
        self.client.read_program_identity.return_value = (10, 20)
        with self.assertRaisesRegex(HomeAssistantError, "program changed"):
            await self.light.async_turn_off()
        self.client.write_command.assert_not_called()

    async def test_takt_revision_mismatch_blocks_write_and_latches(self):
        catalog = Catalog(1, "610cc759", "control_test", "Test PLC", self.catalog.entities, 0x610CC759)
        symbols = self.symbols | {"TaktRevision": PubSymbol("TaktRevision", "R", 30, "UDINT", access="PUB_OUT")}
        coordinator = FoxtrotCoordinator(self.hass, self.entry, self.client, catalog, symbols, 5)
        self.takt_revision = 0x610CC759
        self.assertIs(coordinator._read_snapshot()["direct"], False)
        self.takt_revision = 0x12345678
        with self.assertRaisesRegex(EpsnetError, "different PLC program build"):
            coordinator._execute_command(self.direct_spec, 1)
        self.takt_revision = 0x610CC759
        with self.assertRaisesRegex(EpsnetError, "different PLC program build"):
            coordinator._read_snapshot()
        self.client.write_bool.assert_not_called()

    async def test_mid_snapshot_program_change_blocks_write(self):
        self.client.read_program_identity.side_effect = [(10, 20), (11, 20)]
        with self.assertRaisesRegex(HomeAssistantError, "program changed"):
            await self.light.async_turn_on()
        self.client.write_command.assert_not_called()

    async def test_busy_mailbox_blocks_write(self):
        self.mailbox = 2
        with self.assertRaisesRegex(HomeAssistantError, "mailbox is busy"):
            await self.light.async_turn_on()
        self.client.write_command.assert_not_called()

    async def test_readonly_unknown_and_invalid_values_do_not_write(self):
        unknown = EntitySpec("other", "Other", "light", "state", command_symbol="request")
        for spec, value in [(self.readonly, 1), (unknown, 1),
                            *((self.spec, v) for v in (0, 3, True, False, 1.0, "1", None))]:
            with self.subTest(spec=spec, value=value), self.assertRaises(HomeAssistantError):
                await self.coordinator.async_command(spec, value)
        self.client.write_command.assert_not_called()

    async def test_unsupported_light_options_do_not_write(self):
        for method in (self.light.async_turn_on, self.light.async_turn_off):
            with self.assertRaisesRegex(HomeAssistantError, "on/off only"):
                await method(brightness=100)
        self.client.write_command.assert_not_called()

    async def test_write_failure_is_unknown_without_retry(self):
        self.client.write_command.side_effect = EpsnetError("ACK timed out; result unknown")
        with self.assertRaisesRegex(HomeAssistantError, "no automatic retry.*unknown"):
            await self.light.async_turn_on()
        self.client.write_command.assert_called_once_with(self.symbols["request"], 1)
        self.assertFalse(self.light.available)
        self.assertIs(self.light.is_on, False)

    async def test_failed_verification_is_unavailable_without_rewriting_then_poll_recovers(self):
        client = EpsnetClient("127.0.0.1")
        client.read_program_identity = Mock(return_value=(10, 20))
        transient = False
        def write(*_):
            nonlocal transient
            transient = True
            self.state = True
        def read(spans):
            nonlocal transient
            if transient:
                transient = False
                raise ConnectionRefusedError(errno.ECONNREFUSED, "refused after write")
            # spans: (register, start, end, [(symbol, address, size), ...])
            return self.values([symbol for _, _, _, points in spans for symbol, _, _ in points])
        client.write_command = Mock(side_effect=write)
        client._read_values_once = Mock(side_effect=read)
        self.coordinator.client = client
        with self.assertRaisesRegex(HomeAssistantError, "refused after write"):
            await self.light.async_turn_on()
        client.write_command.assert_called_once_with(self.symbols["request"], 1)
        self.assertFalse(self.light.available)
        self.assertFalse(self.light.is_on)
        await self.coordinator.async_refresh()
        self.assertTrue(self.light.available)
        self.assertTrue(self.light.is_on)
        client.write_command.assert_called_once()

    async def test_consumption_timeout_is_bounded_without_retry(self):
        self.client.write_command.side_effect = lambda *_: setattr(self, "mailbox", 1)
        module = "custom_components.takt.coordinator"
        with patch(module + ".monotonic", side_effect=[0.0, 0.0, 0.5, 1.0, 1.5, 2.0]), patch(module + ".sleep") as pause:
            with self.assertRaisesRegex(HomeAssistantError, "did not consume.*unknown"):
                await self.light.async_turn_on()
        self.assertEqual(pause.call_count, 4)
        self.client.write_command.assert_called_once()
        self.assertFalse(self.light.available)

    async def test_concurrent_commands_serialize_complete_transactions(self):
        guard = threading.Lock()
        events = []
        first_written, release = threading.Event(), threading.Event()
        def write(symbol, value):
            with guard:
                events.append(("write", value))
            if value == 1:
                first_written.set()
                if not release.wait(2):
                    raise EpsnetError("test release timed out")
        def read(points):
            if any(p.name == "request" for p in points):
                with guard:
                    events.append(("mailbox", None))
            return self.values(points)
        self.client.write_command.side_effect = write
        self.client.read_values.side_effect = read
        first = asyncio.create_task(self.light.async_turn_on())
        try:
            self.assertTrue(await self.hass.async_add_executor_job(first_written.wait, 2))
            second = asyncio.create_task(self.light.async_turn_off())
            # Yield to dispatch the second worker while the first owns I/O.
            await asyncio.sleep(0.02)
            with guard:
                self.assertEqual(events, [("mailbox", None), ("write", 1)])
            release.set()
            await asyncio.gather(first, second)
        finally:
            release.set()
            await first
        self.assertEqual(events, [("mailbox", None), ("write", 1), ("mailbox", None),
                                  ("mailbox", None), ("write", 2), ("mailbox", None)])


if __name__ == "__main__":
    unittest.main()
