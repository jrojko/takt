"""Loopback-only transport tests; never contact a PLC."""
from contextlib import nullcontext
from datetime import date
import importlib.util
import errno
from pathlib import Path
import socket
import struct
import threading
import unittest
from unittest.mock import Mock, patch
from types import SimpleNamespace

SPEC = importlib.util.spec_from_file_location("poc_epsnet", Path(__file__).parents[1] / "custom_components/takt/epsnet.py")
epsnet = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(epsnet)


def point(name="value", address=0, kind="REAL", bit=None, register="R"):
    return SimpleNamespace(name=name, address=address, data_type=kind, bit=bit, register=register)


class Responder:
    def __init__(self, handler, count=1, prefix=b"\x6c\x0b"):
        self.handler, self.count, self.requests, self.errors = handler, count, [], []
        self.prefix = prefix
        self.peers = []
        self.sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        self.sock.bind(("127.0.0.1", 0))
        self.sock.settimeout(1)
        self.port = self.sock.getsockname()[1]

    def __enter__(self):
        self.thread = threading.Thread(target=self.run)
        self.thread.start()
        return self

    def run(self):
        try:
            for _ in range(self.count):
                request, peer = self.sock.recvfrom(4096)
                self.requests.append(request)
                self.peers.append(peer)
                sequence, inner = epsnet._unwrap(request)
                # Each test explicitly permits only its runtime service.
                assert inner[4:6] == b"\x00\x01"
                services = {b"\x6c\x0b": 14, b"\x63\x0c": 15, b"\x6c\x10": 14}
                service = inner[6:8]
                assert service == self.prefix if self.prefix else service in services
                assert len(inner) == services[service]
                assert inner[-2] == sum(inner[4:-2]) & 255
                for reply in self.handler(sequence, inner):
                    self.sock.sendto(reply, peer)
        except Exception as err:
            self.errors.append(err)

    def __exit__(self, *args):
        self.thread.join(2)
        self.sock.close()
        if self.errors:
            raise self.errors[0]


def reply(sequence, data, station=0, service=8):
    return epsnet._wrap(sequence, epsnet._frame(1, station, bytes((service,)) + data))


class TransportTests(unittest.TestCase):
    def client(self, server):
        return epsnet.EpsnetClient("127.0.0.1", port=server.port, timeout=0.1)

    def test_read_errors_are_not_retried(self):
        for error in (ConnectionRefusedError(errno.ECONNREFUSED, "refused"),
                      TimeoutError("timeout"), PermissionError(errno.EACCES, "denied")):
            with self.subTest(error=error):
                client = epsnet.EpsnetClient("127.0.0.1")
                with patch.object(client, "_read_values_once", side_effect=error) as read:
                    with self.assertRaises(epsnet.EpsnetError):
                        client.read_values([point(kind="BYTE")])
                read.assert_called_once()

    def test_same_port_for_reads_identity_and_write_across_calls(self):
        def handler(seq, inner):
            if inner[6:8] in (b"\x63\x0c", b"\x6c\x10"):
                return [epsnet._wrap(seq, b"\xe5")]
            return [reply(seq, bytes(inner[11]))]
        with Responder(handler, count=6, prefix=None) as server:
            client = self.client(server)
            client.read_values([point(kind="BYTE")])
            client.read_program_identity()
            client.write_command(point(kind="USINT"), 1)
            client.write_bool(point(kind="BOOL", bit=7), True)
            client.read_values([point(kind="BYTE")])
            client.read_program_identity()
        self.assertEqual(len(server.peers), 6)
        self.assertEqual(len(set(server.peers)), 1)

    def test_port_bind_conflict_fails_without_switching_endpoint(self):
        with Responder(lambda s, _: [reply(s, b"\x2a")], count=2) as server:
            client = self.client(server)
            client.read_values([point(kind="BYTE")])
            port = server.peers[0][1]
            with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as blocker:
                blocker.bind(("", port))
                with self.assertRaises(epsnet.EpsnetError):
                    client.read_values([point(kind="BYTE")])
            self.assertEqual(client.read_values([point(kind="BYTE")]), {"value": 42})
        self.assertEqual(len(set(server.peers)), 1)

    def test_separate_clients_do_not_share_a_bound_port(self):
        a, b = epsnet.EpsnetClient("127.0.0.1"), epsnet.EpsnetClient("127.0.0.1")
        with a._open_socket() as first, b._open_socket() as second:
            self.assertNotEqual(first.getsockname()[1], second.getsockname()[1])
            self.assertEqual(first.getsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR), 0)

    def test_protocol_errors_are_not_retried(self):
        with Responder(lambda s, _: [reply(s, b"", service=9)]) as server:
            with self.assertRaises(epsnet.EpsnetProtocolError):
                self.client(server).read_values([point(kind="BYTE")])
        self.assertEqual(len(server.requests), 1)

    def test_command_golden_frame_and_ack_variants(self):
        acknowledgements = [lambda s: b"\xe5", lambda s: epsnet._wrap(s, b"\xe5"),
                            lambda s: epsnet._wrap(s, epsnet._frame(1, 0, b"")),
                            lambda s: reply(s, b"")]
        for ack in acknowledgements:
            with self.subTest(ack=ack), Responder(lambda s, _: [ack(s)], prefix=b"\x63\x0c") as server:
                with patch.object(epsnet.secrets, "randbelow", return_value=0x1234):
                    self.assertIsNone(self.client(server).write_command(point(address=0x1234, kind="USINT"), 2))
            self.assertEqual(server.requests, [bytes.fromhex("34120200000f680909680001630c0334120102bc16")])

    def test_command_stale_sequence_and_bounded_flood(self):
        with Responder(lambda s, _: [epsnet._wrap((s - 1) & 65535, b"\xe5"), epsnet._wrap(s, b"\xe5")],
                       prefix=b"\x63\x0c") as server:
            self.client(server).write_command(point(kind="USINT"), 1)
        with Responder(lambda s, _: [epsnet._wrap((s - 1) & 65535, b"\xe5")] * 9,
                       prefix=b"\x63\x0c") as server:
            with self.assertRaisesRegex(epsnet.EpsnetProtocolError, "stale"):
                self.client(server).write_command(point(kind="USINT"), 1)

    def test_command_rejects_bad_acknowledgements(self):
        cases = {
            "nak": lambda s: epsnet._wrap(s, b"\x10\x01\x00\x03\x04\x16"),
            "unknown": lambda s: reply(s, b"", service=9),
            "station": lambda s: reply(s, b"", station=1),
            "control": lambda s: epsnet._wrap(s, epsnet._frame(0, 0, b"\x08")),
            "checksum": lambda s: reply(s, b"")[:-2] + b"\xff\x16",
            "length": lambda s: epsnet._wrap(s, bytes.fromhex("6803036801000116")),
            "wrapper": lambda s: b"garbage",
            "bare_nak": lambda s: b"\xa2",
        }
        for label, build in cases.items():
            with self.subTest(label=label), Responder(lambda s, _: [build(s)], prefix=b"\x63\x0c") as server:
                with self.assertRaises(epsnet.EpsnetProtocolError):
                    self.client(server).write_command(point(kind="USINT"), 1)

    def test_command_timeout_sends_once(self):
        with Responder(lambda *_: [], prefix=b"\x63\x0c") as server:
            with self.assertRaises(epsnet.EpsnetError):
                self.client(server).write_command(point(kind="USINT"), 1)
            # Keep the server socket open long enough to observe any retry.
            server.sock.settimeout(0.15)
            with self.assertRaises(socket.timeout):
                server.sock.recvfrom(4096)
        self.assertEqual(len(server.requests), 1)
        with Responder(lambda s, _: [epsnet._wrap((s - 1) & 65535, b"\xe5")],
                       prefix=b"\x63\x0c") as server:
            with self.assertRaises(epsnet.EpsnetError):
                self.client(server).write_command(point(kind="USINT"), 1)
        self.assertEqual(len(server.requests), 1)

    def test_command_validation_precedes_socket_creation(self):
        invalid_points = [point(kind="BOOL", bit=0), point(kind="USINT", register="Y"),
                          point(kind="USINT", bit=0), point(kind="BYTE"),
                          point(kind="USINT", address=-1), point(kind="USINT", address=65536),
                          point(kind="USINT", address=True)]
        with patch.object(epsnet.socket, "socket") as create_socket:
            for symbol in invalid_points:
                with self.subTest(symbol=symbol), self.assertRaises(epsnet.EpsnetError):
                    epsnet.EpsnetClient("127.0.0.1").write_command(symbol, 1)
            for value in (0, 3, 255, True, False, 1.0, "1", None):
                with self.subTest(value=value), self.assertRaises(epsnet.EpsnetError):
                    epsnet.EpsnetClient("127.0.0.1").write_command(point(kind="USINT"), value)
            create_socket.assert_not_called()

    def test_write_bool_golden_frames_and_padded_ack(self):
        sequence = 0x1234
        stale = epsnet._wrap(sequence - 1, b"\xe5")
        ack = epsnet._wrap(sequence, b"\xe5") + b"\x00"
        for value, packet in ((True, "34120200000e6808086800016c10033412874d16"),
                              (False, "34120200000e6808086800016c1003341207cd16")):
            with self.subTest(value=value):
                client = epsnet.EpsnetClient("127.0.0.1")
                sock = Mock()
                sock.recv.side_effect = [stale, ack]
                with (patch.object(client, "_open_socket", return_value=nullcontext(sock)),
                      patch.object(epsnet.secrets, "randbelow", return_value=sequence)):
                    client.write_bool(point(address=0x1234, kind="BOOL", bit=7), value)
                sock.send.assert_called_once_with(bytes.fromhex(packet))

    def test_write_bool_rejects_uncorrelated_or_malformed_replies_without_retry(self):
        sequence = 0x1234
        cases = (b"\xe5", epsnet._wrap(sequence, b"\xe5") + b"\x00\x00",
                 reply(sequence, b"", station=1),
                 epsnet._wrap(sequence - 1, b"\xe5"))
        for response in cases:
            with self.subTest(response=response):
                client = epsnet.EpsnetClient("127.0.0.1")
                sock = Mock()
                sock.recv.side_effect = [response, TimeoutError("no matching ACK")]
                with (patch.object(client, "_open_socket", return_value=nullcontext(sock)),
                      patch.object(epsnet.secrets, "randbelow", return_value=sequence),
                      self.assertRaises(epsnet.EpsnetError)):
                    client.write_bool(point(kind="BOOL", bit=0), True)
                sock.send.assert_called_once()

    def test_write_bool_updates_one_bit_in_simulated_register(self):
        memory = 0xA5

        def handler(sequence, inner):
            nonlocal memory
            if inner[6:8] == b"\x6c\x10":
                self.assertEqual(inner[8:11], b"\x03\x2a\x00")
                bit_value = inner[11]
                mask = 1 << (bit_value & 7)
                memory = (memory | mask) if bit_value & 0x80 else (memory & ~mask)
                return [epsnet._wrap(sequence, b"\xe5") + b"\x00"]
            self.assertEqual(inner[8:12], b"\x03\x2a\x00\x01")
            return [reply(sequence, bytes((memory,)))]

        with Responder(handler, count=4, prefix=None) as server:
            client = self.client(server)
            light = point("light", address=42, kind="BOOL", bit=3)
            whole = point("whole", address=42, kind="BYTE")
            client.write_bool(light, True)
            self.assertEqual(client.read_values([light, whole]), {"light": True, "whole": 0xAD})
            client.write_bool(light, False)
            self.assertEqual(client.read_values([light, whole]), {"light": False, "whole": 0xA5})

    def test_write_bool_validation_precedes_socket_creation(self):
        bad_symbols = [point(kind="USINT", bit=0), point(kind="BOOL", register="X", bit=0),
                       point(kind="BOOL", register="S", bit=0)]
        bad_symbols.extend(point(kind="BOOL", bit=bit) for bit in (None, -1, 8, True, 1.0))
        bad_symbols.extend(point(kind="BOOL", bit=0, address=addr) for addr in (-1, 65536, True))
        client = epsnet.EpsnetClient("127.0.0.1")
        with patch.object(client, "_open_socket") as open_socket:
            for symbol in bad_symbols:
                with self.subTest(symbol=symbol), self.assertRaises(epsnet.EpsnetError):
                    client.write_bool(symbol, True)
            for value in (0, 1, "1", None):
                with self.subTest(value=value), self.assertRaises(epsnet.EpsnetError):
                    client.write_bool(point(kind="BOOL", bit=0), value)
            open_socket.assert_not_called()

    def test_ioconfigurator_output_write_and_mixed_register_read(self):
        address = b"\x65\x00"
        requests = []

        def handler(sequence, inner):
            requests.append(inner[6:-2])
            if inner[7] == 0x10:
                return [epsnet._wrap(sequence, b"\xe5") + b"\x00"]
            values = {0: b"\x00", 1: b"\x02", 3: b"\x2a"}
            return [reply(sequence, values[inner[8]])]

        output = point("output", 101, "BOOL", 1, "Y")
        with Responder(handler, count=4, prefix=None) as server:
            client = self.client(server)
            client.write_bool(output, True)
            values = client.read_values([output, point("input", 101, "BOOL", 1, "X"),
                                         point("data", 101, "USINT")])
        self.assertEqual(values, {"output": True, "input": False, "data": 42})
        self.assertEqual(requests, [b"\x6c\x10\x01" + address + b"\x81",
                                    *(b"\x6c\x0b" + bytes((zone,)) + address + b"\x01"
                                      for zone in (3, 0, 1))])

    def test_read_unaligned_date_and_neighbor(self):
        epoch = date(1970, 1, 1)
        expected = date(2026, 11, 18)
        memory = struct.pack("<Bd", 9, (expected - epoch).days * 86400)
        client = epsnet.EpsnetClient("127.0.0.1")
        sock = Mock()
        sock.recv.return_value = reply(1, memory)
        with (patch.object(client, "_open_socket", return_value=nullcontext(sock)),
              patch.object(epsnet.secrets, "randbelow", return_value=0)):
            values = client.read_values([point("flag", kind="BOOL", bit=3), point("day", 1, "DATE")])
        self.assertEqual(values, {"flag": True, "day": expected})
        self.assertEqual(epsnet._unwrap(sock.send.call_args.args[0])[1][8:12], b"\x03\x00\x00\x09")

    def test_read_date_epoch_and_invalid_values(self):
        client = epsnet.EpsnetClient("127.0.0.1")
        sock = Mock()
        symbol = point(kind="DATE")
        with (patch.object(client, "_open_socket", return_value=nullcontext(sock)),
              patch.object(epsnet.secrets, "randbelow", return_value=0)):
            sock.recv.return_value = reply(1, struct.pack("<d", 0))
            self.assertEqual(client.read_values([symbol]), {"value": date(1970, 1, 1)})
            for invalid in (float("nan"), float("inf"), 1e100):
                with self.subTest(invalid=invalid), self.assertRaises(epsnet.EpsnetProtocolError):
                    sock.recv.return_value = reply(1, struct.pack("<d", invalid))
                    client.read_values([symbol])

    def test_grouped_unaligned_float_bool_and_signed(self):
        memory = bytearray(14)
        memory[0] = 8
        struct.pack_into("<f", memory, 1, 12.5)
        struct.pack_into("<h", memory, 12, -123)
        def handler(seq, inner):
            self.assertEqual(inner[8:12], b"\x03\x00\x00\x0e")
            return [reply(seq, memory)]
        with Responder(handler) as server:
            values = self.client(server).read_values([point("flag", 0, "BOOL", 3), point("real", 1), point("signed", 12, "INT")])
        self.assertEqual(values, {"flag": True, "real": 12.5, "signed": -123})

    def test_stale_sequence_is_ignored(self):
        with Responder(lambda s, _: [reply((s - 1) & 65535, b"\x00"), reply(s, b"\x2a")]) as server:
            self.assertEqual(self.client(server).read_values([point(kind="BYTE")]), {"value": 42})

    def test_request_matches_captured_layout_and_multiple_spans(self):
        addresses = []
        def handler(seq, inner):
            address = int.from_bytes(inner[9:11], "little")
            addresses.append(address)
            # Golden FT1.2 read frame, calculated independently of helpers.
            expected = b"\x68\x08\x08\x68\x00\x01\x6c\x0b\x03" + address.to_bytes(2, "little") + b"\x01"
            expected += bytes((sum(expected[4:]) & 255, 0x16))
            self.assertEqual(inner, expected)
            return [reply(seq, bytes((address,)))]
        with Responder(handler, count=2) as server:
            self.assertEqual(self.client(server).read_values([point("a", 0, "BYTE"), point("b", 20, "BYTE")]), {"a": 0, "b": 20})
        self.assertEqual(addresses, [0, 20])

    def test_stale_response_flood_is_bounded(self):
        with Responder(lambda s, _: [reply((s - 1) & 65535, b"\x00")] * 9) as server:
            with self.assertRaisesRegex(epsnet.EpsnetProtocolError, "stale"):
                self.client(server).read_values([point(kind="BYTE")])

    def test_pad_byte_after_an_odd_frame_may_have_any_value(self):
        # The K simulator leaves the pad uninitialised; the frame keeps its own length and checksum.
        for pad in (b"", b"\x00", b"\x5a", b"\xe4", b"\xff"):
            with self.subTest(pad=pad), Responder(lambda s, _: [reply(s, b"\x2a\x2b") + pad]) as server:
                self.assertEqual(len(reply(0, b"\x2a\x2b")[6:]) % 2, 1)
                self.assertEqual(self.client(server).read_values([point(kind="WORD")]), {"value": 0x2B2A})

    def test_unwrap_rejects_every_other_extra_or_missing_byte(self):
        odd, even = reply(7, b"\x2a\x2b"), reply(7, b"\x2a")
        self.assertEqual((len(odd[6:]) % 2, len(even[6:]) % 2), (1, 0))
        for label, data in (("two bytes after an odd frame", odd + b"\x00\x00"),
                            ("a zero after an even frame", even + b"\x00"),
                            ("a byte after an even frame", even + b"\x5a"),
                            ("odd frame cut short", odd[:-1]),
                            ("even frame cut short", even[:-1])):
            with self.subTest(label=label), self.assertRaises(epsnet.EpsnetProtocolError):
                epsnet._unwrap(data)

    def test_bad_replies(self):
        cases = {
            "station": lambda s: reply(s, b"\x00", station=1),
            "service": lambda s: reply(s, b"\x00", service=9),
            "count": lambda s: reply(s, b"\x00\x00"),
            "checksum": lambda s: reply(s, b"\x00")[:-2] + b"\xff\x16",
            "wrapper": lambda s: reply(s, b"\x00")[:4] + b"\x00\x01" + reply(s, b"\x00")[6:],
            "nak": lambda s: epsnet._wrap(s, b"\x10\x01\x00\x03\x04\x16"),
            "ack": lambda s: b"\xe5",
        }
        for label, build in cases.items():
            with self.subTest(label=label), Responder(lambda s, _: [build(s)]) as server:
                with self.assertRaises(epsnet.EpsnetProtocolError):
                    self.client(server).read_values([point(kind="BYTE")])

    def test_timeout_and_nonfinite_are_errors(self):
        with Responder(lambda *_: []) as server:
            with self.assertRaises(epsnet.EpsnetError):
                self.client(server).read_values([point()])
        with Responder(lambda s, _: [reply(s, struct.pack("<f", float("nan")))]) as server:
            with self.assertRaises(epsnet.EpsnetProtocolError):
                self.client(server).read_values([point()])

    def test_wrong_sender_is_ignored(self):
        def handler(seq, inner):
            # A connected client must ignore a valid-looking response from a
            # different source UDP port before accepting the actual responder.
            with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as rogue:
                rogue.sendto(reply(seq, b"\x63"), self.peer)
            return [reply(seq, b"\x2a")]
        class SenderResponder(Responder):
            def run(self):
                try:
                    request, self_peer = self.sock.recvfrom(4096)
                    self.requests.append(request)
                    test.peer = self_peer
                    seq, inner = epsnet._unwrap(request)
                    for response in self.handler(seq, inner):
                        self.sock.sendto(response, self_peer)
                except Exception as err:
                    self.errors.append(err)
        test = self
        with SenderResponder(handler) as server:
            self.assertEqual(self.client(server).read_values([point(kind="BYTE")]), {"value": 42})

    def test_read_strings_in_cp1250_with_a_neighbor(self):
        memory = bytearray(30)
        memory[0] = 7
        text = "Kuchyň".encode("cp1250")
        memory[1:1 + len(text)] = text          # STRING[20]: zero after the text, garbage after it ignored
        memory[1 + len(text) + 1] = 0x41
        memory[22:30] = b"abcdefgh"             # STRING[7] without a terminating zero: cut to 7 characters
        def handler(seq, inner):
            self.assertEqual(inner[8:12], b"\x03\x00\x00\x1e")   # one request covers the byte and both strings
            return [reply(seq, bytes(memory))]
        with Responder(handler) as server:
            values = self.client(server).read_values([point("n", 0, "USINT"), point("room", 1, "STRING[20]"),
                                                      point("full", 22, "STRING[7]")])
        self.assertEqual(values, {"n": 7, "room": "Kuchyň", "full": "abcdefg"})

    def test_long_string_is_read_in_pieces_and_reassembled(self):
        memory = bytearray(400)
        text = ("Poslední událost " * 15)[:255].encode("cp1250")
        memory[100:100 + len(text)] = text      # STRING[255] at 100..355, zero at 355
        requests = []
        def handler(seq, inner):
            address, size = int.from_bytes(inner[9:11], "little"), inner[11]
            requests.append((address, size))
            return [reply(seq, bytes(memory[address:address + size]))]
        with Responder(handler, count=4) as server:
            values = self.client(server).read_values([point("text", 100, "STRING[255]")])
        self.assertEqual(values["text"], text.decode("cp1250"))
        self.assertEqual(requests, [(100, 64), (164, 64), (228, 64), (292, 64)])
        spans = epsnet._plan([point("text", 100, "STRING[255]"), point("after", 356, "BYTE")])
        self.assertEqual([(start, end) for _, start, end, _ in spans], [(100, 164), (164, 228), (228, 292), (292, 356), (356, 357)])

    def test_string_symbol_validation(self):
        for kind in ("STRING[0]", "STRING[256]", "STRING", "STRING[8"):
            with self.subTest(kind=kind), self.assertRaisesRegex(epsnet.EpsnetError, "Unsupported"):
                epsnet._plan([point(kind=kind)])
        with self.assertRaisesRegex(epsnet.EpsnetError, "byte offset"):
            epsnet._plan([point(address=65530, kind="STRING[8]")])
        with self.assertRaisesRegex(epsnet.EpsnetError, "bit"):
            epsnet._plan([point(kind="STRING[8]", bit=1)])

    def test_identity_and_span_bounds(self):
        def handler(seq, inner):
            self.assertEqual(inner[8:12], b"\x02\x46\x00\x04")
            return [reply(seq, b"\x34\x12\xcd\xab")]
        with Responder(handler) as server:
            self.assertEqual(self.client(server).read_program_identity(), (0x1234, 0xabcd))
        spans = epsnet._plan([point(str(i), i * 8, "BYTE") for i in range(20)])
        self.assertTrue(all(end - start <= 64 for _, start, end, _ in spans))
        self.assertEqual(len(epsnet._plan([point("a", 0), point("b", 13)])), 2)
        with self.assertRaises(epsnet.EpsnetError):
            epsnet._plan([point(str(i), i * 20) for i in range(129)])
        with self.assertRaises(epsnet.EpsnetError):
            epsnet._plan([point(address=65535)])


if __name__ == "__main__":
    unittest.main()
