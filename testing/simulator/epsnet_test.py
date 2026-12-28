"""Minimal EPSNET/UDP client for automated tests against the Mosaic PLC simulator.

Frame format as in TaktHA/custom_components/takt/epsnet.py, which is derived from ha-epsnet
(MIT, Copyright (c) Ondrej Cervinka; the full notice is in TaktHA/THIRD_PARTY_NOTICES.md):
UDP wrapper = seq(2, LE) + 02 00 + len(2, BE) + EPSNET frame
EPSNET frame = 68 L L 68 | control station data... | checksum 16

Services used:
  0x0b READ   : 6c 0b zone addr(2,LE) len
  0x0c WRITE  : 6c 0c zone addr(2,LE) len data...   (multi-byte, used here for test inputs)
  0x10 WRITEB : 6c 10 zone addr(2,LE) (bit | 0x80*value)
Zones: X=0, Y=1, S=2, R=3.

Usage (CLI):
  python epsnet_test.py 127.0.0.1:41682 read R 0 16
  python epsnet_test.py 127.0.0.1:41682 write R 0 01ff
  python epsnet_test.py 127.0.0.1:41682 writeb R 0 1 1
"""
import socket
import struct
import sys
import secrets

ZONES = {"X": 0, "Y": 1, "S": 2, "R": 3}


class EpsnetError(RuntimeError):
    pass


def _frame(control, station, data):
    payload = bytes((control, station)) + data
    return bytes((0x68, len(payload), len(payload), 0x68)) + payload + bytes((sum(payload) & 255, 0x16))


def _wrap(seq, frame):
    return seq.to_bytes(2, "little") + b"\x02\x00" + len(frame).to_bytes(2, "big") + frame


def _unwrap(data):
    if len(data) < 7 or data[2:4] != b"\x02\x00":
        raise EpsnetError(f"bad UDP wrapper: {data.hex()}")
    size = int.from_bytes(data[4:6], "big")
    return int.from_bytes(data[:2], "little"), data[6:6 + size]


class Epsnet:
    def __init__(self, host="127.0.0.1", port=41682, station=1, timeout=1.0):
        self.addr = (host, port)
        self.station = station
        self.sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        self.sock.settimeout(timeout)
        self.sock.connect(self.addr)
        self.seq = secrets.randbelow(65536)

    def close(self):
        self.sock.close()

    def _xfer(self, request, control=0x00):
        self.seq = (self.seq + 1) & 0xFFFF
        self.sock.send(_wrap(self.seq, _frame(control, self.station, request)))
        for _ in range(9):
            data = self.sock.recv(4096)
            if data == b"\xe5":
                return b"\xe5"
            seq, inner = _unwrap(data)
            if seq == self.seq:
                return inner
        raise EpsnetError("too many stale replies")

    @staticmethod
    def _payload(inner):
        if inner == b"\xe5":
            return b""
        if inner[:1] == b"\x10":
            raise EpsnetError(f"rejected, fixed frame {inner.hex()}")
        if len(inner) < 8 or inner[0] != 0x68 or inner[-1] != 0x16:
            raise EpsnetError(f"bad frame {inner.hex()}")
        p = inner[4:-2]
        if sum(p) & 255 != inner[-2]:
            raise EpsnetError("checksum")
        return p

    def read(self, zone, addr, length):
        out = b""
        while length > 0:
            n = min(length, 200)
            p = self._payload(self._xfer(b"\x6c\x0b" + bytes((ZONES[zone],)) + addr.to_bytes(2, "little") + bytes((n,))))
            if p[2:3] != b"\x08" or len(p) - 3 != n:
                raise EpsnetError(f"unexpected read reply {p.hex()}")
            out += p[3:]
            addr += n
            length -= n
        return out

    def write(self, zone, addr, data):
        p = self._payload(self._xfer(b"\x6c\x0c" + bytes((ZONES[zone],)) + addr.to_bytes(2, "little") + bytes((len(data),)) + data))
        if p[2:] not in (b"", b"\x08"):
            raise EpsnetError(f"unexpected write reply {p.hex()}")

    def writeb(self, zone, addr, bit, value):
        p = self._payload(self._xfer(b"\x6c\x10" + bytes((ZONES[zone],)) + addr.to_bytes(2, "little") + bytes((bit | (0x80 if value else 0),))))
        if p[2:] not in (b"", b"\x08"):
            raise EpsnetError(f"unexpected writeb reply {p.hex()}")

    # typed helpers (little-endian, matching Foxtrot memory)
    def read_fmt(self, zone, addr, fmt):
        return struct.unpack("<" + fmt, self.read(zone, addr, struct.calcsize("<" + fmt)))

    def write_fmt(self, zone, addr, fmt, *values):
        self.write(zone, addr, struct.pack("<" + fmt, *values))


if __name__ == "__main__":
    host, port = sys.argv[1].split(":")
    c = Epsnet(host, int(port))
    cmd = sys.argv[2]
    if cmd == "read":
        print(c.read(sys.argv[3], int(sys.argv[4]), int(sys.argv[5])).hex(" "))
    elif cmd == "write":
        c.write(sys.argv[3], int(sys.argv[4]), bytes.fromhex(sys.argv[5])); print("ok")
    elif cmd == "writeb":
        c.writeb(sys.argv[3], int(sys.argv[4]), int(sys.argv[5]), sys.argv[6] == "1"); print("ok")
