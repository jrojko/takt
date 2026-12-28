"""Small EPSNET UDP transport; see THIRD_PARTY_NOTICES.md.

Supports runtime 6c 0b reads (also up to five frames in one datagram), single-bit
R/Y BOOL writes, one-byte R USINT command writes and contiguous R block writes
(6c 0c, the command mailbox of a Takt export), and reads of PLC files (6c 28, e.g. //TAKT/ENTITIES.JSN).
Byte offsets need not be aligned. STRING[N] symbols (N + 1 bytes,
CP1250, zero-terminated) longer than one span are read in pieces.
"""
from __future__ import annotations

from contextlib import contextmanager
from datetime import date, timedelta
import math
import re
import secrets
import socket
import struct
from threading import RLock
from time import monotonic
from types import SimpleNamespace


class EpsnetError(RuntimeError):
    """Communication or invalid operation configuration."""


class EpsnetProtocolError(EpsnetError):
    """A reply failed protocol validation."""


EpsnetValue = bool | int | float | date | str | None

_FORMATS = {"BOOL": "B", "BYTE": "B", "USINT": "B", "SINT": "b",
            "INT": "h", "UINT": "H", "WORD": "H", "DINT": "i",
            "UDINT": "I", "DWORD": "I", "REAL": "f", "LREAL": "d", "DATE": "d"}
_DATE_EPOCH = date(1970, 1, 1)
_ZONES = {"X": 0, "Y": 1, "S": 2, "R": 3}
MAX_READS = 128
MAX_SYMBOLS = 4096
_STRING = re.compile(r"STRING\[(\d+)\]\Z")
MAX_STRING_CAPACITY = 255
MAX_SPAN = 64   # bytes per read request; also the piece size of longer strings
MAX_BLOCK = 246               # bytes of one READ/WRITE frame (EpsnetLib TXV00373_01)
MAX_FRAMES_PER_DATAGRAM = 5   # READ frames in one UDP exchange
FILE_CHUNK = 220              # data bytes of one file READ reply (as Teco plc.exe asks)
MAX_FILE = 4 * 1024 * 1024
_FILE_OPEN, _FILE_CLOSE, _FILE_READ = 2, 3, 4


class EpsnetFileNotFound(EpsnetError):
    """The PLC has no such file (open status 3)."""


def _string_capacity(kind: str) -> int | None:
    match = _STRING.fullmatch(kind)
    return int(match.group(1)) if match else None


def _size(kind: str) -> int | None:
    capacity = _string_capacity(kind)
    if capacity is not None:
        return capacity + 1 if 1 <= capacity <= MAX_STRING_CAPACITY else None
    return struct.calcsize(_FORMATS[kind]) if kind in _FORMATS else None


def _frame(control: int, station: int, data: bytes) -> bytes:
    payload = bytes((control, station)) + data
    return bytes((0x68, len(payload), len(payload), 0x68)) + payload + bytes((sum(payload) & 255, 0x16))


def _wrap(sequence: int, frame: bytes) -> bytes:
    return sequence.to_bytes(2, "little") + b"\x02\x00" + len(frame).to_bytes(2, "big") + frame


def _unwrap(data: bytes) -> tuple[int, bytes]:
    if len(data) < 7 or data[2:4] != b"\x02\x00":
        raise EpsnetProtocolError("Invalid UDP wrapper")
    size = int.from_bytes(data[4:6], "big")
    payload_end = 6 + size
    # An odd-length frame may be followed by one pad byte, outside DPLEN. Its value
    # means nothing: the Mosaic PLC simulator of series K does not clear it and sends
    # what its reply buffer held before.
    if not size or (len(data) != payload_end and not (size % 2 and len(data) == payload_end + 1)):
        raise EpsnetProtocolError("Invalid UDP wrapper")
    return int.from_bytes(data[:2], "little"), data[6:payload_end]


def _read_reply(frame: bytes, source_station: int, size: int) -> bytes:
    if frame[:1] == b"\x10":
        if len(frame) != 6 or frame[-1] != 0x16 or frame[-2] != sum(frame[1:4]) & 255:
            raise EpsnetProtocolError("Invalid fixed status frame")
        raise EpsnetProtocolError(f"Read rejected: status {frame[3]:#x}")
    if len(frame) < 8 or frame[0] != 0x68 or frame[1] != frame[2] or frame[3] != 0x68 or frame[-1] != 0x16:
        raise EpsnetProtocolError("Invalid variable frame")
    payload = frame[4:-2]
    if len(payload) != frame[1] or frame[-2] != sum(payload) & 255:
        raise EpsnetProtocolError("Invalid frame length/checksum")
    if payload[:3] != bytes((1, source_station, 8)):
        raise EpsnetProtocolError("Unexpected response control/address/service")
    if len(payload[3:]) != size:
        raise EpsnetProtocolError("Read response byte count mismatch")
    return payload[3:]


def _split_batch(inner: bytes, sizes: list[int], source_station: int) -> list[bytes]:
    """Replies of several READ frames concatenated in one UDP payload, in request order."""
    parts, offset = [], 0
    for size in sizes:
        if offset + 4 > len(inner) or inner[offset] != 0x68:
            if inner[offset:offset + 1] == b"":
                raise EpsnetProtocolError("Read rejected in batch")
            raise EpsnetProtocolError("Missing EPSNET read frame in batch reply")
        end = offset + inner[offset + 1] + 6
        parts.append(_read_reply(inner[offset:end], source_station, size))
        offset = end
    if offset != len(inner):
        raise EpsnetProtocolError("Unexpected trailing bytes in batch reply")
    return parts


def _file_replies(inner: bytes, count: int, source_station: int) -> list[bytes]:
    """Payloads (after control, address and service) of the file service replies in one UDP payload."""
    replies, offset = [], 0
    while offset < len(inner):
        if inner[offset] != 0x68 or offset + 6 > len(inner):
            raise EpsnetProtocolError("Invalid file service reply")
        end = offset + inner[offset + 1] + 6
        frame = inner[offset:end]
        payload = frame[4:-2]
        if (len(frame) < 9 or frame[1] != frame[2] or frame[3] != 0x68 or frame[-1] != 0x16
                or len(payload) != frame[1] or frame[-2] != sum(payload) & 255):
            raise EpsnetProtocolError("Invalid file service frame")
        if payload[:3] != bytes((1, source_station, 8)) or len(payload) < 7:
            raise EpsnetProtocolError("Unexpected file service reply")
        replies.append(payload[3:])
        offset = end
    if len(replies) != count:
        raise EpsnetProtocolError(f"File service answered {len(replies)} of {count} requests")
    return replies


def _plan(symbols):
    points = []
    names = set()
    for symbol in symbols:
        if len(points) >= MAX_SYMBOLS:
            raise EpsnetError("Too many symbols")
        name, register, address = symbol.name, symbol.register.upper(), symbol.address
        kind, bit = symbol.data_type.upper(), symbol.bit
        size = _size(kind)
        if register not in _ZONES or size is None:
            raise EpsnetError(f"Unsupported symbol {name!r}")
        if not isinstance(address, int) or not 0 <= address <= 65536 - size:
            raise EpsnetError(f"Invalid byte offset for {name!r}")
        if bit is not None and (kind != "BOOL" or not isinstance(bit, int) or not 0 <= bit <= 7):
            raise EpsnetError(f"Invalid bit for {name!r}")
        if name in names:
            raise EpsnetError(f"Duplicate symbol name {name!r}")
        names.add(name)
        # A piece is (symbol, address, size); only a string longer than one span has several.
        for offset in range(0, size, MAX_SPAN):
            piece = min(MAX_SPAN, size - offset)
            points.append((register, address + offset, piece, (symbol, address + offset, piece)))
    spans = []
    for register, address, size, piece in sorted(points, key=lambda p: (p[0], p[1])):
        end = address + size
        if spans and spans[-1][0] == register and address - spans[-1][2] <= 8 and max(end, spans[-1][2]) - spans[-1][1] <= MAX_SPAN:
            spans[-1][2] = max(end, spans[-1][2])
            spans[-1][3].append(piece)
        else:
            spans.append([register, address, end, [piece]])
    if len(spans) > MAX_READS:
        raise EpsnetError(f"Read requires more than {MAX_READS} requests")
    return spans


class EpsnetClient:
    """Synchronous transport with one stable local UDP port per client.

    Upstream captures use request station 1 and response station 0. The latter
    is called source_station here; the request has no separate source field.
    CP-10xx reads become unreliable when every operation changes source port.
    Sockets are short-lived, but every call rebinds the port allocated by the
    first operation. Neither reads nor writes are automatically retransmitted.
    Stale sequences are skipped at most 8 times within one exchange timeout.
    """

    def __init__(self, host: str, port: int = 61682, station: int = 1,
                 source_station: int = 0, timeout: float = 1.0):
        if not host or not 1 <= port <= 65535 or not 0 <= station <= 255 or not 0 <= source_station <= 255:
            raise EpsnetError("Invalid endpoint/station")
        if not math.isfinite(timeout) or not 0 < timeout <= 30:
            raise EpsnetError("Timeout must be finite and between 0 and 30 seconds")
        self.host, self.port = host, port
        self.station, self.source_station, self.timeout = station, source_station, timeout
        self._local_port: int | None = None
        self._socket_lock = RLock()

    @contextmanager
    def _open_socket(self):
        # Serialize port allocation/rebinding too, including direct client use.
        # Do not use SO_REUSEADDR: a different client must not share this port.
        with self._socket_lock:
            with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as sock:
                sock.settimeout(self.timeout)
                if self._local_port is not None:
                    sock.bind(("", self._local_port))
                sock.connect((self.host, self.port))
                self._local_port = sock.getsockname()[1]
                yield sock

    def write_command(self, symbol, value: int) -> None:
        """Send one on/off command, without retrying an uncertain transaction."""
        if (symbol.register.upper() != "R" or symbol.data_type.upper() != "USINT"
                or symbol.bit is not None or type(symbol.address) is not int
                or not 0 <= symbol.address <= 65535):
            raise EpsnetError("Command requires an R USINT byte symbol")
        if type(value) is not int or value not in (1, 2):
            raise EpsnetError("Command must be integer 1 (on) or 2 (off)")
        request = b"\x63\x0c\x03" + symbol.address.to_bytes(2, "little") + bytes((1, value))
        self._write(request, allow_bare_ack=True)

    def write_bool(self, symbol, value: bool) -> None:
        """Set or clear one R or Y bit with WRITEB, preserving neighboring bits."""
        register = symbol.register.upper()
        if (register not in {"R", "Y"} or symbol.data_type.upper() != "BOOL"
                or type(symbol.address) is not int or not 0 <= symbol.address <= 65535
                or type(symbol.bit) is not int or not 0 <= symbol.bit <= 7):
            raise EpsnetError("WRITEB requires an R or Y BOOL bit symbol")
        if type(value) is not bool:
            raise EpsnetError("WRITEB value must be a bool")
        # TECO TXV 004 03.01 §3.7.3: bit index and value share a byte.
        # Teco plc.exe uses the 0x6C request control for UDP WRITEB.
        bit_value = symbol.bit | (0x80 if value else 0)
        request = b"\x6c\x10" + bytes((_ZONES[register],)) + symbol.address.to_bytes(2, "little") + bytes((bit_value,))
        self._write(request)

    def _write(self, request: bytes, *, allow_bare_ack: bool = False) -> None:
        sequence = secrets.randbelow(65536)
        try:
            with self._open_socket() as sock:
                deadline = monotonic() + self.timeout
                sock.send(_wrap(sequence, _frame(0, self.station, request)))
                for _ in range(9):
                    remaining = deadline - monotonic()
                    if remaining <= 0:
                        raise EpsnetError("Timed out waiting for EPSNET command reply")
                    sock.settimeout(remaining)
                    response = sock.recv(4096)
                    if allow_bare_ack and response == b"\xe5":
                        return
                    received, inner = _unwrap(response)
                    if received != sequence:
                        continue
                    if inner == b"\xe5":
                        return
                    if (len(inner) < 8 or inner[:1] != b"\x68"
                            or inner[1] != inner[2] or inner[3] != 0x68
                            or inner[-1] != 0x16):
                        raise EpsnetProtocolError("Invalid command acknowledgement frame")
                    payload = inner[4:-2]
                    if len(payload) != inner[1] or inner[-2] != sum(payload) & 255:
                        raise EpsnetProtocolError("Invalid command acknowledgement length/checksum")
                    if payload[:2] != bytes((1, self.source_station)) or payload[2:] not in (b"", b"\x08"):
                        raise EpsnetProtocolError("Unexpected command acknowledgement")
                    return
                raise EpsnetProtocolError("Too many stale EPSNET command replies")
        except OSError as err:
            raise EpsnetError(f"EPSNET UDP command failed: {err}") from err

    def read_values(self, symbols) -> dict[str, EpsnetValue]:
        spans = _plan(symbols)
        if not spans:
            return {}
        try:
            return self._read_values_once(spans)
        except OSError as err:
            raise EpsnetError(f"EPSNET UDP read failed: {err}") from err

    def _read_values_once(self, spans) -> dict[str, EpsnetValue]:
        # A failed batch is discarded; never mix partial results from attempts.
        values = {}
        texts: dict[str, list] = {}   # string symbol name -> [symbol, bytearray of its pieces in address order]
        sequence = secrets.randbelow(65536)
        # Connected UDP filters packets from any other sender IP/port.
        with self._open_socket() as sock:
            for register, start, end, points in spans:
                sequence = (sequence + 1) & 65535
                request = b"\x6c\x0b" + bytes((_ZONES[register],)) + start.to_bytes(2, "little") + bytes((end - start,))
                deadline = monotonic() + self.timeout
                sock.send(_wrap(sequence, _frame(0, self.station, request)))
                for _ in range(9):
                    remaining = deadline - monotonic()
                    if remaining <= 0:
                        raise TimeoutError("Timed out waiting for EPSNET reply")
                    sock.settimeout(remaining)
                    received, inner = _unwrap(sock.recv(4096))
                    if received == sequence:
                        raw = _read_reply(inner, self.source_station, end - start)
                        break
                else:
                    raise EpsnetProtocolError("Too many stale EPSNET replies")
                for symbol, address, size in points:
                    kind = symbol.data_type.upper()
                    if _string_capacity(kind) is not None:
                        texts.setdefault(symbol.name, [symbol, bytearray()])[1] += raw[address - start:address - start + size]
                        continue
                    value = struct.unpack_from("<" + _FORMATS[kind], raw, symbol.address - start)[0]
                    if kind == "BOOL":
                        value = bool(value if symbol.bit is None else value & (1 << symbol.bit))
                    if isinstance(value, float) and not math.isfinite(value):
                        raise EpsnetProtocolError(f"Nonfinite value for {symbol.name!r}")
                    if kind == "DATE":
                        try:
                            value = _DATE_EPOCH + timedelta(days=math.floor(value / 86400))
                        except OverflowError as err:
                            raise EpsnetProtocolError(f"Invalid DATE for {symbol.name!r}") from err
                    values[symbol.name] = value
        for symbol, data in texts.values():
            # Up to the terminating zero; a string without one is cut to its capacity N.
            text = bytes(data[:_string_capacity(symbol.data_type.upper())]).split(b"\0", 1)[0]
            values[symbol.name] = text.decode("cp1250", errors="replace")
        return values

    def read_blocks(self, blocks) -> list[bytes]:
        """Read raw byte blocks [(register, address, length)], up to MAX_FRAMES_PER_DATAGRAM READ frames
        in one UDP exchange (Teco EpsnetLib TXV00373_01 5.3/6.3: at most MAX_BLOCK bytes per frame).

        A failed exchange is discarded as a whole; nothing is retransmitted.
        """
        plan = []
        for register, address, length in blocks:
            register = str(register).upper()
            if (register not in _ZONES or type(address) is not int or type(length) is not int
                    or not 1 <= length <= MAX_BLOCK or not 0 <= address <= 65536 - length):
                raise EpsnetError(f"Invalid read block {register} {address} {length}")
            plan.append((register, address, length))
        result: list[bytes] = []
        try:
            with self._open_socket() as sock:
                sequence = secrets.randbelow(65536)
                for first in range(0, len(plan), MAX_FRAMES_PER_DATAGRAM):
                    batch = plan[first:first + MAX_FRAMES_PER_DATAGRAM]
                    frames = b"".join(_frame(0, self.station, b"l" + bytes((_ZONES[r],)) + a.to_bytes(2, "little")
                                             + bytes((n,))) for r, a, n in batch)
                    sequence = (sequence + 1) & 65535
                    deadline = monotonic() + self.timeout
                    sock.send(_wrap(sequence, frames))
                    for _ in range(9):
                        remaining = deadline - monotonic()
                        if remaining <= 0:
                            raise TimeoutError("Timed out waiting for EPSNET reply")
                        sock.settimeout(remaining)
                        received, inner = _unwrap(sock.recv(4096))
                        if received == sequence:
                            result.extend(_split_batch(inner, [n for _, _, n in batch], self.source_station))
                            break
                    else:
                        raise EpsnetProtocolError("Too many stale EPSNET replies")
        except OSError as err:
            raise EpsnetError(f"EPSNET UDP read failed: {err}") from err
        return result

    def write_bytes(self, register: str, address: int, data: bytes) -> None:
        """Write a contiguous R block with one WRITE request (6c 0c), e.g. a whole command mailbox request epoch … seq."""
        if (str(register).upper() != "R" or type(address) is not int or not isinstance(data, (bytes, bytearray))
                or not 1 <= len(data) <= MAX_BLOCK or not 0 <= address <= 65536 - len(data)):
            raise EpsnetError("WRITE requires 1..246 bytes of the R register")
        self._write(b"l" + address.to_bytes(2, "little") + bytes((len(data),)) + bytes(data))

    def read_file(self, path: str, limit: int = MAX_FILE) -> bytes:
        """Read a whole PLC file, named from the root of its file system (//TAKT/ENTITIES.JSN).

        File service 6c 28 as Teco plc.exe uses it: open (02, read mode 01) gives a handle and the size, READ (04) asks
        for FILE_CHUNK bytes at an offset (up to MAX_FRAMES_PER_DATAGRAM in one datagram), CLOSE (03) frees the handle.
        Each request is sent once and retried at most twice on a timeout; the handle is always closed.
        """
        name = path.encode("ascii")
        if not name.startswith(b"//") or b"\0" in name or len(name) > 200:
            raise EpsnetError(f"Invalid PLC file name {path!r}")
        try:
            with self._open_socket() as sock:
                sequence = [secrets.randbelow(65536)]

                def exchange(requests: list[bytes]) -> list[bytes]:
                    for attempt in range(3):
                        sequence[0] = (sequence[0] + 1) & 65535
                        sock.send(_wrap(sequence[0], b"".join(_frame(0, self.station, r) for r in requests)))
                        deadline = monotonic() + self.timeout
                        try:
                            for _ in range(9):
                                remaining = deadline - monotonic()
                                if remaining <= 0:
                                    raise TimeoutError
                                sock.settimeout(remaining)
                                received, inner = _unwrap(sock.recv(4096))
                                if received == sequence[0]:
                                    return _file_replies(inner, len(requests), self.source_station)
                        except TimeoutError:
                            if attempt == 2:
                                raise
                    raise EpsnetProtocolError("Too many stale EPSNET replies")

                opened = exchange([b"\x6c\x28" + bytes((_FILE_OPEN, 1)) + bytes(4) + name + b"\0"])[0]
                status, handle, size = struct.unpack_from("<iII", opened)
                if status == 3:
                    raise EpsnetFileNotFound(f"PLC has no file {path}")
                if status != 0:
                    raise EpsnetProtocolError(f"PLC refused to open {path}: status {status}")
                try:
                    if size > limit:
                        raise EpsnetError(f"{path} has {size} bytes, more than {limit}")
                    data = bytearray()
                    while len(data) < size:
                        requests = []
                        for offset in range(len(data), min(size, len(data) + FILE_CHUNK * MAX_FRAMES_PER_DATAGRAM), FILE_CHUNK):
                            requests.append(b"\x6c\x28" + bytes((_FILE_READ,))
                                            + struct.pack("<III", handle, offset, min(FILE_CHUNK, size - offset)))
                        for reply in exchange(requests):
                            status, _, offset, count = struct.unpack_from("<iIII", reply)
                            if status != 0 or offset != len(data) or count == 0 or len(reply) < 16 + count:
                                raise EpsnetProtocolError(f"Invalid file read reply for {path} at {len(data)}")
                            data += reply[16:16 + count]
                    return bytes(data[:size])
                finally:
                    try:
                        exchange([b"\x6c\x28" + bytes((_FILE_CLOSE, 0)) + struct.pack("<I", handle) + bytes(16)])
                    except (OSError, EpsnetError):
                        pass
        except OSError as err:
            raise EpsnetError(f"EPSNET UDP file read failed: {err}") from err

    def read_program_identity(self) -> tuple[int, int]:
        """Read S70..73 as two little-endian WORDs, not as a CRC32."""
        points = [SimpleNamespace(name=f"word{i}", register="S", address=70 + i * 2,
                                  data_type="WORD", bit=None) for i in range(2)]
        values = self.read_values(points)
        return values["word0"], values["word1"]
