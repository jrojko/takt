import importlib.util
import json
from pathlib import Path
import sys
import unittest


MODULE_PATH = Path(__file__).parents[1] / "custom_components" / "takt" / "catalog.py"
spec = importlib.util.spec_from_file_location("foxtrot_catalog", MODULE_PATH)
catalog_module = importlib.util.module_from_spec(spec)
sys.modules[spec.name] = catalog_module
spec.loader.exec_module(catalog_module)

parse_catalog = catalog_module.parse_catalog
parse_pub = catalog_module.parse_pub


class PubParserTests(unittest.TestCase):
    def test_bits_unaligned_real_and_mosaic_comments(self):
        symbols = parse_pub("""; header
Status R B 2464 .7 BOOL PUB_INOUT ;*Crc=abc
Temperature R F 2465 REAL PUB_INOUT
S007 R B 2360 .2 BOOL PUB_INOUT ;světlo sauna
""")
        self.assertEqual(symbols["Status"].bit, 7)
        self.assertEqual((symbols["Temperature"].address, symbols["Temperature"].data_type), (2465, "REAL"))
        self.assertEqual((symbols["S007"].bit, symbols["S007"].access), (2, "PUB_INOUT"))

    def test_map_keeps_unselected_rows_of_other_types(self):
        symbols = parse_pub("RHM_IN.AI.AI1 R F 10 REAL PUB_IN\nweather.StartOfStorm R D 14 DATE PUB_OUT\n")
        self.assertEqual(symbols["RHM_IN.AI.AI1"].data_type, "REAL")
        self.assertEqual(symbols["weather.StartOfStorm"].data_type, "DATE")

    def test_bad_and_duplicate_rows_fail(self):
        with self.assertRaisesRegex(ValueError, "duplicate"):
            parse_pub("X R B 1 .0 BOOL PUB\nX R B 2 .0 BOOL PUB")
        with self.assertRaisesRegex(ValueError, "bit 0..7"):
            parse_pub("X R B 1 .8 BOOL PUB")
        with self.assertRaisesRegex(ValueError, "storage"):
            parse_pub("X R D 1 REAL PUB")

    def test_32bit_integers_use_mosaic_storage_l(self):
        symbols = parse_pub("bootCount R L 20 DINT PUB_INOUT\n"
                            "web_1np.j101 R L 5710 UDINT PUB_INOUT\n"
                            "Mask R L 5714 DWORD PUB_IN\n"
                            "Storm R D 5720 DATE PUB_OUT")
        self.assertEqual((symbols["bootCount"].address, symbols["bootCount"].data_type), (20, "DINT"))
        self.assertEqual((symbols["web_1np.j101"].address, symbols["web_1np.j101"].data_type), (5710, "UDINT"))
        self.assertEqual(symbols["Mask"].data_type, "DWORD")
        self.assertEqual(symbols["Storm"].data_type, "DATE")
        for row in ("X R D 20 DINT PUB", "X R D 20 UDINT PUB", "X R L 20 DATE PUB"):
            with self.subTest(row=row), self.assertRaisesRegex(ValueError, "storage"):
                parse_pub(row)

    def test_string_rows_use_storage_b_and_a_capacity(self):
        symbols = parse_pub("Panel.lastEvent R B 42 STRING[32] PUB_INOUT\nshort R B 0 STRING[1] PUB_OUT\n"
                            "long R B 100 STRING[255] PUB_INOUT")
        self.assertEqual((symbols["Panel.lastEvent"].address, symbols["Panel.lastEvent"].data_type), (42, "STRING[32]"))
        self.assertEqual(catalog_module.type_width("STRING[32]"), 33)
        self.assertEqual(catalog_module.string_capacity(symbols["long"].data_type), 255)
        self.assertIsNone(catalog_module.string_capacity("REAL"))
        for row, error in (("X R W 1 STRING[8] PUB", "storage"), ("X R B 1 STRING[0] PUB", "capacity"),
                           ("X R B 1 STRING[256] PUB", "capacity"), ("X R B 1 .0 STRING[8] PUB", "bit")):
            with self.subTest(row=row), self.assertRaisesRegex(ValueError, error):
                parse_pub(row)

    def test_map_without_access_flags(self):
        symbols = parse_pub("Temperature R F 2465 REAL\nStatus R B 42 .7 BOOL")
        self.assertEqual(symbols["Temperature"].address, 2465)
        self.assertEqual(symbols["Status"].bit, 7)


class CatalogTests(unittest.TestCase):
    def setUp(self):
        self.symbols = parse_pub("""Flag R B 2464 .0 BOOL PUB
Temp R F 2465 REAL PUB
""")
        self.doc = {
            "schema_version": 1, "revision": "1", "controller_id": "test_house",
            "name": "Test house", "entities": [
                {"id": "flag", "name": "Flag", "platform": "binary_sensor", "symbol": "Flag"},
                {"id": "temp", "name": "Temperature", "platform": "sensor", "symbol": "Temp", "unit": "°C", "state_class": "measurement"},
            ],
        }

    def test_valid_catalog(self):
        parsed = parse_catalog(json.dumps(self.doc), self.symbols)
        self.assertEqual(parsed.controller_id, "test_house")
        self.assertEqual([e.id for e in parsed.entities], ["flag", "temp"])

    def test_unknown_fields_ids_and_unresolved_symbols_fail(self):
        doc = dict(self.doc, typo=True)
        with self.assertRaisesRegex(ValueError, "unknown field"):
            parse_catalog(json.dumps(doc), self.symbols)
        doc = json.loads(json.dumps(self.doc))
        doc["entities"][0]["id"] = "Bad-ID"
        with self.assertRaisesRegex(ValueError, "lowercase"):
            parse_catalog(json.dumps(doc), self.symbols)
        doc = json.loads(json.dumps(self.doc))
        doc["entities"][0]["symbol"] = "missing"
        with self.assertRaisesRegex(ValueError, "unknown symbol"):
            parse_catalog(json.dumps(doc), self.symbols)

    def test_platform_requires_matching_type(self):
        doc = json.loads(json.dumps(self.doc))
        doc["entities"][0]["symbol"] = "Temp"
        with self.assertRaisesRegex(ValueError, "BOOL"):
            parse_catalog(json.dumps(doc), self.symbols)
        doc = json.loads(json.dumps(self.doc))
        doc["entities"][1]["symbol"] = "Flag"
        with self.assertRaisesRegex(ValueError, "numeric"):
            parse_catalog(json.dumps(doc), self.symbols)

    def test_takt_revision_enables_build_check_with_hex_revision(self):
        symbols = self.symbols | parse_pub("TaktRevision R L 2470 UDINT PUB_OUT")
        parsed = parse_catalog(json.dumps(dict(self.doc, revision="610cc759")), symbols)
        self.assertEqual(parsed.plc_revision, 0x610CC759)
        self.assertEqual(parsed.revision, "610cc759")

    def test_catalog_without_takt_revision_keeps_free_revision(self):
        for revision in ("1", "7", "610cc759"):
            with self.subTest(revision=revision):
                parsed = parse_catalog(json.dumps(dict(self.doc, revision=revision)), self.symbols)
                self.assertIsNone(parsed.plc_revision)

    def test_takt_revision_requires_eight_hex_digits(self):
        symbols = self.symbols | parse_pub("TaktRevision R L 2470 UDINT PUB_OUT")
        for revision in ("7", "610cc75", "610cc7590", "0x610cc7", "610cc75g", " 610cc759"):
            with self.subTest(revision=revision), self.assertRaisesRegex(ValueError, "8 hex digits"):
                parse_catalog(json.dumps(dict(self.doc, revision=revision)), symbols)

    def test_takt_revision_symbol_must_be_r_udint(self):
        for row in ("TaktRevision R W 2470 UINT PUB_OUT", "TaktRevision X L 2470 UDINT PUB_OUT",
                    "TaktRevision R L 65533 UDINT PUB_OUT"):
            symbols = self.symbols | parse_pub(row)
            with self.subTest(row=row), self.assertRaisesRegex(ValueError, "R UDINT"):
                parse_catalog(json.dumps(dict(self.doc, revision="610cc759")), symbols)

    def test_internal_read_names_are_reserved(self):
        for name in ("__plc_run", "__takt_revision"):
            symbols = self.symbols | {name: catalog_module.PubSymbol(name, "R", 2480, "BOOL", 0)}
            doc = json.loads(json.dumps(self.doc))
            doc["entities"][0]["symbol"] = name
            with self.subTest(name=name), self.assertRaisesRegex(ValueError, "reserved"):
                parse_catalog(json.dumps(doc), symbols)

    def test_empty_catalog_and_out_of_range_symbol_fail(self):
        with self.assertRaisesRegex(ValueError, "between 1"):
            parse_catalog(json.dumps(dict(self.doc, entities=[])), self.symbols)
        symbols = dict(self.symbols)
        symbols["Temp"] = catalog_module.PubSymbol("Temp", "R", 65535, "REAL")
        with self.assertRaisesRegex(ValueError, "address range"):
            parse_catalog(json.dumps(self.doc), symbols)

    def test_light_requires_explicit_writable_usint_mailbox(self):
        symbols = dict(self.symbols)
        symbols["Request"] = catalog_module.PubSymbol("Request", "R", 3000, "USINT", access="PUB_INOUT")
        doc = json.loads(json.dumps(self.doc))
        doc["entities"].append({"id": "control", "name": "Light", "platform": "light", "symbol": "Flag", "command_symbol": "Request"})
        parsed = parse_catalog(json.dumps(doc), symbols)
        self.assertEqual(parsed.entities[-1].command_symbol, "Request")
        symbols["Request"] = catalog_module.PubSymbol("Request", "R", 3000, "USINT", access="PUB_OUT")
        with self.assertRaisesRegex(ValueError, "writable"):
            parse_catalog(json.dumps(doc), symbols)
        doc["entities"][-1]["command_symbol"] = "Flag"
        with self.assertRaisesRegex(ValueError, "writable"):
            parse_catalog(json.dumps(doc), symbols)

    def test_direct_lights_share_a_byte_and_can_share_a_read_only_entity(self):
        symbols = self.symbols | parse_pub(
            "Flag R B 2464 .0 BOOL PUB_INOUT\nHall R B 2464 .1 BOOL PUB_INOUT"
        )
        doc = dict(self.doc, entities=self.doc["entities"] + [
            {"id": "direct_flag", "name": "Light", "platform": "light",
             "symbol": "Flag", "command_symbol": "Flag"},
            {"id": "direct_hall", "name": "Hall", "platform": "light",
             "symbol": "Hall", "command_symbol": "Hall"},
        ])
        parsed = parse_catalog(json.dumps(doc), symbols)
        self.assertEqual([e.command_symbol for e in parsed.entities[-2:]], ["Flag", "Hall"])

    def test_direct_command_rejects_other_or_read_only_bit(self):
        symbols = self.symbols | parse_pub(
            "Flag R B 2464 .0 BOOL PUB_OUT\nHall R B 2464 .1 BOOL PUB_INOUT"
        )
        light = {"id": "direct", "name": "Light", "platform": "light", "symbol": "Flag"}
        for command, reason in (("Hall", "same state bit"), ("Flag", "writable")):
            with self.subTest(command=command), self.assertRaisesRegex(ValueError, reason):
                doc = dict(self.doc, entities=[dict(light, command_symbol=command)])
                parse_catalog(json.dumps(doc), symbols)

    def test_ioconfigurator_inputs_are_readable_and_outputs_control_lights(self):
        symbols = parse_pub("Input X B 101 .1 BOOL PUB_INOUT\nS307 Y B 101 .1 BOOL PUB_INOUT\n"
                            "Request R B 101 USINT PUB_INOUT")
        input_state = {"id": "input", "name": "Input", "platform": "binary_sensor", "symbol": "Input"}
        light = {"id": "light", "name": "Light", "platform": "light", "symbol": "S307"}
        for command in ("S307", "Request"):
            with self.subTest(command=command):
                doc = dict(self.doc, entities=[input_state, dict(light, command_symbol=command)])
                self.assertEqual(len(parse_catalog(json.dumps(doc), symbols).entities), 2)
        doc = dict(self.doc, entities=[dict(light, symbol="Input", command_symbol="Input")])
        with self.assertRaisesRegex(ValueError, "R or Y"):
            parse_catalog(json.dumps(doc), symbols)

    def test_signed_byte_and_double_are_legacy_numeric_sensors(self):
        rows = (("Signed", "B", 65535, "SINT"), ("Double", "D", 65528, "LREAL"))
        for name, storage, address, kind in rows:
            with self.subTest(kind=kind):
                entity = {"id": name.lower(), "name": name, "platform": "sensor", "symbol": name}
                doc = json.dumps(dict(self.doc, entities=[entity]))
                valid = parse_pub(f"{name} R {storage} {address} {kind} PUB_OUT")
                self.assertEqual(parse_catalog(doc, valid).entities[0].symbol, name)
                with self.assertRaisesRegex(ValueError, "address range"):
                    parse_catalog(doc, parse_pub(f"{name} R {storage} {address + 1} {kind} PUB_OUT"))
                with self.assertRaisesRegex(ValueError, "storage"):
                    parse_pub(f"{name} R W {address} {kind} PUB_OUT")

    def test_date_sensor_metadata_and_eight_byte_bounds(self):
        symbols = parse_pub("Storm R D 65528 DATE PUB_OUT")
        date_sensor = {"id": "storm", "name": "Storm", "platform": "sensor",
                       "symbol": "Storm", "device_class": "date"}
        doc = dict(self.doc, entities=[date_sensor])
        parsed = parse_catalog(json.dumps(doc), symbols)
        self.assertEqual(parsed.entities[0].device_class, "date")
        for metadata in ({"device_class": None}, {"unit": "s"}, {"state_class": "measurement"}):
            with self.subTest(metadata=metadata), self.assertRaisesRegex(ValueError, "DATE requires"):
                bad_doc = dict(doc, entities=[date_sensor | metadata])
                parse_catalog(json.dumps(bad_doc), symbols)
        with self.assertRaisesRegex(ValueError, "address range"):
            parse_catalog(json.dumps(doc), parse_pub("Storm R D 65529 DATE PUB_OUT"))

    def test_string_text_sensor_without_metadata_and_bounds(self):
        symbols = parse_pub("Panel.lastEvent R B 42 STRING[32] PUB_INOUT\nEnd R B 65500 STRING[35] PUB_INOUT")
        text = {"id": "last_event", "name": "Poslední událost", "platform": "sensor", "symbol": "Panel.lastEvent"}
        parsed = parse_catalog(json.dumps(dict(self.doc, entities=[text])), symbols)
        self.assertEqual((parsed.entities[0].platform, parsed.entities[0].unit), ("sensor", None))
        for metadata in ({"unit": "W"}, {"device_class": "enum"}, {"state_class": "measurement"}):
            with self.subTest(metadata=metadata), self.assertRaisesRegex(ValueError, "text sensor"):
                parse_catalog(json.dumps(dict(self.doc, entities=[text | metadata])), symbols)
        with self.assertRaisesRegex(ValueError, "BOOL"):
            parse_catalog(json.dumps(dict(self.doc, entities=[text | {"platform": "binary_sensor"}])), symbols)
        # N + 1 bytes must fit the EPSNET byte address range: 65500 + 36 = 65536 still fits
        end = dict(text, id="end", symbol="End")
        self.assertEqual(len(parse_catalog(json.dumps(dict(self.doc, entities=[end])), symbols).entities), 1)
        with self.assertRaisesRegex(ValueError, "address range"):
            parse_catalog(json.dumps(dict(self.doc, entities=[end])), parse_pub("End R B 65501 STRING[35] PUB_INOUT"))

    def test_mailbox_cannot_alias_any_selected_state_byte(self):
        symbols = dict(self.symbols)
        symbols["Request"] = catalog_module.PubSymbol("Request", "R", 2466, "USINT", access="PUB_INOUT")
        doc = json.loads(json.dumps(self.doc))
        doc["entities"].append({"id": "control", "name": "Light", "platform": "light", "symbol": "Flag", "command_symbol": "Request"})
        with self.assertRaisesRegex(ValueError, "overlaps"):
            parse_catalog(json.dumps(doc), symbols)

    def test_switch_and_button_use_their_writable_bit(self):
        symbols = parse_pub("sim_povoleno R B 20341 .0 BOOL PUB_INOUT\n"
                            "sk_pozadavek.dum R B 20335 .0 BOOL PUB_INOUT\n"
                            "sk_zap.dum R B 20338 .0 BOOL PUB_INOUT")
        doc = dict(self.doc, entities=[
            {"id": "sim", "name": "Simulation", "platform": "switch",
             "symbol": "sim_povoleno", "command_symbol": "sim_povoleno"},
            {"id": "house_off", "name": "House off", "platform": "button",
             "symbol": "sk_pozadavek.dum", "command_symbol": "sk_pozadavek.dum"},
            {"id": "house_on", "name": "House lit", "platform": "binary_sensor",
             "symbol": "sk_zap.dum", "device_class": "light"},
        ])
        parsed = parse_catalog(json.dumps(doc), symbols)
        self.assertEqual([e.platform for e in parsed.entities], ["switch", "button", "binary_sensor"])

    def test_switch_and_button_require_a_writable_same_bit_command(self):
        symbols = parse_pub("Req R B 3000 .0 BOOL PUB_INOUT\nOther R B 3000 .1 BOOL PUB_INOUT\n"
                            "ReadOnly R B 3000 .2 BOOL PUB_OUT\nMailbox R B 3001 USINT PUB_INOUT\n"
                            "Value R F 3002 REAL PUB_INOUT")
        for platform in ("switch", "button"):
            base = {"id": "ctl", "name": "Control", "platform": platform, "symbol": "Req"}
            cases = [({}, "requires command_symbol"),
                     ({"command_symbol": "Other"}, "same state bit"),
                     ({"symbol": "ReadOnly", "command_symbol": "ReadOnly"}, "writable"),
                     ({"symbol": "Value", "command_symbol": "Value"}, "requires a BOOL"),
                     ({"command_symbol": "Req", "device_class": "light"}, "sensor metadata")]
            for extra, reason in cases:
                with self.subTest(platform=platform, extra=extra), self.assertRaisesRegex(ValueError, reason):
                    parse_catalog(json.dumps(dict(self.doc, entities=[dict(base, **extra)])), symbols)
        button = {"id": "ctl", "name": "Control", "platform": "button", "symbol": "Req", "command_symbol": "Mailbox"}
        with self.assertRaisesRegex(ValueError, "button command_symbol must be the same state bit"):
            parse_catalog(json.dumps(dict(self.doc, entities=[button])), symbols)
        sensor = {"id": "s", "name": "S", "platform": "binary_sensor", "symbol": "Req", "command_symbol": "Req"}
        with self.assertRaisesRegex(ValueError, "only light, switch or button"):
            parse_catalog(json.dumps(dict(self.doc, entities=[sensor])), symbols)


if __name__ == "__main__":
    unittest.main()
