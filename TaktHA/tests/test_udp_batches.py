"""Read-only experimental batched UDP framing; loopback only."""

from pathlib import Path
import socket
import sys
import threading
import unittest

sys.path.insert(0, str(Path(__file__).parents[1] / "tools"))
import benchmark_udp_batches as batch


class BatchTests(unittest.TestCase):
    def test_split_at_documented_boundary(self):
        self.assertEqual(batch.split_blocks(2043, 1230),
                         [(2043 + 246 * i, 246) for i in range(5)])
        self.assertEqual(batch.split_blocks(2043, 256), [(2043, 246), (2289, 10)])
        for address, size in ((0, 0), (0, 1231), (-1, 1), (65535, 2)):
            with self.assertRaises(ValueError):
                batch.split_blocks(address, size)

    def test_reply_validation(self):
        good = batch._frame(1, 0, b"\x08abcd")
        self.assertEqual(batch.parse_batch(good, [(0, 4)], 0), b"abcd")
        for reply in (good[:-1], good + good, good[:-2] + b"\x00\x16",
                      batch._frame(1, 1, b"\x08abcd"), batch._frame(1, 0, b"\x08abc")):
            with self.assertRaises(batch.EpsnetProtocolError):
                batch.parse_batch(reply, [(0, 4)], 0)

    def test_five_read_frames_in_one_datagram(self):
        errors = []
        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as server:
            server.bind(("127.0.0.1", 0))
            server.settimeout(1)
            def respond():
                try:
                    raw, peer = server.recvfrom(4096)
                    seq, frames = batch._unwrap(raw)
                    self.assertEqual(len(frames), 5 * 14)
                    replies = []
                    for i in range(5):
                        frame = frames[14 * i:14 * (i + 1)]
                        self.assertEqual(frame[4:9], b"\x00\x01\x6c\x0b\x03")
                        self.assertEqual(int.from_bytes(frame[9:11], "little"), 2043 + 246 * i)
                        self.assertEqual(frame[11], 246)
                        self.assertEqual(frame[-2], sum(frame[4:-2]) & 255)
                        replies.append(batch._frame(1, 0, b"\x08" + bytes((i,)) * 246))
                    payload = b"".join(replies)
                    server.sendto(batch._wrap((seq - 1) & 65535, payload), peer)
                    server.sendto(batch._wrap(seq, payload), peer)
                except Exception as err:
                    errors.append(err)
            worker = threading.Thread(target=respond)
            worker.start()
            try:
                client = batch.EpsnetClient("127.0.0.1", port=server.getsockname()[1], timeout=.5)
                result = batch.read_batch(client, 2043, 1230)
                self.assertEqual(result, b"".join(bytes((i,)) * 246 for i in range(5)))
            finally:
                worker.join(2)
            if errors:
                raise errors[0]


if __name__ == "__main__":
    unittest.main()
