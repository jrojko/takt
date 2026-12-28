"""Checked snapshot reads (RUN, program identity, TaktRevision) with a fake client; no HA, no sockets."""
from pathlib import Path
import sys
import types
import unittest
from unittest.mock import Mock

# Import the dependency-free modules without executing HA's integration entry point.
_PACKAGE = Path(__file__).resolve().parents[1] / "custom_components" / "takt"
_namespace = types.ModuleType("takt")
_namespace.__path__ = [str(_PACKAGE)]
sys.modules.setdefault("takt", _namespace)

from takt.catalog import Catalog, EntitySpec, PubSymbol, parse_catalog, parse_pub  # noqa: E402
from takt.epsnet import EpsnetError  # noqa: E402
from takt.snapshot import ProgramMismatchError, read_checked_snapshot, revision_point  # noqa: E402

PUB = "Flag R B 100 .0 BOOL PUB_INOUT\nTaktRevision R L 120 UDINT PUB_OUT\n"
CATALOG = ('{"schema_version": 1, "revision": "%s", "controller_id": "takt", "name": "Takt",'
           ' "entities": [{"id": "flag", "name": "Flag", "platform": "binary_sensor", "symbol": "Flag"}]}')


class CheckedSnapshotTests(unittest.TestCase):
    def setUp(self):
        self.symbols = parse_pub(PUB)
        self.flag = self.symbols["Flag"]
        self.run, self.plc_revision, self.identity = True, 0x610CC759, (10, 20)
        self.client = Mock()
        self.client.read_program_identity.side_effect = lambda: self.identity
        self.client.read_values.side_effect = self.values

    def values(self, points):
        available = {"Flag": True, "__plc_run": self.run, "__takt_revision": self.plc_revision}
        return {p.name: available[p.name] for p in points}

    def check(self, revision="610cc759", known=None, pub_symbols=None):
        catalog = parse_catalog(CATALOG % revision, pub_symbols or self.symbols)
        point = revision_point(catalog, pub_symbols or self.symbols)
        expected = None if point is None else (point, catalog.plc_revision)
        return read_checked_snapshot(self.client, (self.flag,), known, expected)

    def test_matching_revision_is_read_with_the_selected_values(self):
        values, identity = self.check()
        self.assertEqual((values, identity), ({"Flag": True}, (10, 20)))
        (points,), _ = self.client.read_values.call_args
        revision = [p for p in points if p.name == "__takt_revision"]
        self.assertEqual(len(revision), 1)
        self.assertEqual((revision[0].register, revision[0].address, revision[0].data_type), ("R", 120, "UDINT"))
        self.assertEqual(self.client.read_values.call_count, 1)  # same read as the other symbols

    def test_mismatching_revision_blocks_with_clear_error(self):
        self.plc_revision = 0x12345678
        with self.assertRaisesRegex(ProgramMismatchError, "different PLC program build.*610cc759.*12345678"):
            self.check()

    def test_pub_without_takt_revision_reads_no_revision(self):
        symbols = parse_pub("Flag R B 100 .0 BOOL PUB_INOUT")
        values, _ = self.check(revision="7", pub_symbols=symbols)
        self.assertEqual(values, {"Flag": True})
        (points,), _ = self.client.read_values.call_args
        self.assertEqual([p.name for p in points], ["Flag", "__plc_run"])

    def test_invalid_revision_format_fails_before_any_read(self):
        with self.assertRaisesRegex(ValueError, "8 hex digits"):
            self.check(revision="7")
        self.client.read_values.assert_not_called()

    def test_stopped_plc_is_reported_before_revision(self):
        self.run, self.plc_revision = False, 0
        with self.assertRaises(EpsnetError) as caught:
            self.check()
        self.assertNotIsInstance(caught.exception, ProgramMismatchError)
        self.assertIn("not in RUN", str(caught.exception))

    def test_program_identity_change_is_a_mismatch(self):
        with self.assertRaisesRegex(ProgramMismatchError, "program changed"):
            self.check(known=(11, 20))
        self.client.read_program_identity.side_effect = [(10, 20), (11, 20)]
        with self.assertRaisesRegex(ProgramMismatchError, "during the read"):
            self.check()

    def test_hand_written_catalog_object_has_no_revision_check(self):
        catalog = Catalog(1, "test", "takt", "Takt", (EntitySpec("flag", "Flag", "binary_sensor", "Flag"),))
        self.assertIsNone(revision_point(catalog, self.symbols))


if __name__ == "__main__":
    unittest.main()
