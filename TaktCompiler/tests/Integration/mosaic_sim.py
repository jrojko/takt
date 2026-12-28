"""Helpers for Takt integration tests against the Mosaic Foxtrot 2 simulator.

* Addresses are taken from the Mosaic map (Sysgen/<project>.map), never hard-coded.
* EPSNET access uses the minimal client testing/simulator/epsnet_test.py.
Names in the map are upper case (the xPRO assembler is case-insensitive, experiment X1).
"""
import os
import re
import sys
import time

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "..", "testing", "simulator"))
from epsnet_test import Epsnet  # noqa: E402

# Labels and values may be Czech (CP1250 strings, D-050); a redirected console (cp1252) must not abort the test.
sys.stdout.reconfigure(errors="backslashreplace")

_LINE = re.compile(r"^\s*(?P<zone>[RXY])(?P<w>[LWFD]?)\s*(?P<byte>\d+)(?:\.(?P<bit>\d))?\s*(?::\s*\d+\s*)?(?:=|>+)\s*(?P<type>\w+)\s+(?P<name>[\w~\[\]{}@,\-]+)")
_INDEX_NOTE = re.compile(r"\{[^}]*\}")   # map writes array elements as NAME[3]{3}, NAME[0]{-2}, NAME[6]{1,2} (D-054)
_BLOCK = re.compile(r"^R\s+(?P<byte>\d+)\s*:")   # header of a variable: R <first byte> : <last byte> = TYPE NAME


def parse_map(path, zones=None):
    """name (upper case, '~' separated, array elements as NAME[i]) -> (type, byte, bit or None).
    zones (optional dict) receives name -> register zone (R; X/Y from the .mapx/.mapy next to the .map)."""
    symbols = {}
    base = next_byte = adjustment = 0
    array = None
    origins = {}
    with open(path, encoding="cp1250", errors="replace") as f:
        for line in f:
            b = _BLOCK.match(line)
            if b:
                base = next_byte = int(b.group("byte"))
                array = None
                origins.clear()
            m = _LINE.match(line)
            if m:
                bit = m.group("bit")
                raw = m.group("name")
                name = _INDEX_NOTE.sub("", raw).upper()
                byte = int(m.group("byte"))
                # Relative bit offsets restart at each array element of a record type.
                parent, separator, _ = raw.rpartition("}~")
                origin = origins.setdefault(parent, max(next_byte, byte)) if separator else base
                # An xPRO array can start inside the preceding member's address range.
                # Keep the first element's origin across byte boundaries.
                if m.group("type").upper() == "BOOL" and "~" in raw and raw.endswith("}") and "[" in raw:
                    group = raw.rsplit("[", 1)[0]
                    if array != group:
                        array = group
                        adjustment = origin if byte < next_byte else 0
                    byte += adjustment
                if "~" in raw and m.group("zone") == "R":
                    width = {"W": 2, "L": 4, "F": 4, "D": 8}.get(m.group("w"), 1)
                    next_byte = max(next_byte, byte + width)
                symbols[name] = (m.group("type").upper(), byte, int(bit) if bit else None)
                if zones is not None:
                    zones[name] = m.group("zone")
    return symbols


def find_map(project_dir):
    sysgen = os.path.join(project_dir, "Sysgen")
    maps = [f for f in os.listdir(sysgen) if f.lower().endswith(".map")]
    if len(maps) != 1:
        raise RuntimeError(f"expected one .map in {sysgen}, found {maps}")
    return os.path.join(sysgen, maps[0])


# The built-in simulator of series K and L (Mosaic PLC, UDP 61682 on this computer) compares NaN differently from the
# real PLC, which the code of Takt follows (D-083): with NaN '==', '<=' and '>=' are true there and '!=' is false.
SERIES_1_SIMULATOR = "127.0.0.1:61682"


class Plc:
    _FMT = {"DINT": "i", "UDINT": "I", "INT": "h", "UINT": "H", "USINT": "B", "SINT": "b", "BYTE": "B", "REAL": "f", "TIME": "i", "WORD": "H", "DWORD": "I", "TIME_OF_DAY": "i", "DATE": "d", "DATE_AND_TIME": "d", "POINTER": "I", "LREAL": "d"}

    def __init__(self, endpoint, map_path):
        host, port = endpoint.split(":")
        self.c = Epsnet(host, int(port))
        self.zone = {}
        self.map = parse_map(map_path, self.zone)
        for extra in (".mapx", ".mapy"):   # inputs (X) and outputs (Y) of the I/O images
            other = os.path.splitext(map_path)[0] + extra
            if os.path.exists(other):
                self.map.update(parse_map(other, self.zone))
        self.fails = 0
        self.nan_differs = endpoint == SERIES_1_SIMULATOR
        self.simdiffs = 0

    def _sym(self, name):
        key = name.upper().replace(".", "~")
        if key not in self.map:
            raise KeyError(f"{name} not in map; known: {sorted(self.map)}")
        return self.map[key]

    def _zone(self, name):
        return self.zone.get(name.upper().replace(".", "~"), "R")

    def get(self, name):
        typ, byte, bit = self._sym(name)
        zone = self._zone(name)
        if typ == "BOOL":
            return bool(self.c.read(zone, byte, 1)[0] & (1 << (bit or 0)))
        return self.c.read_fmt(zone, byte, self._FMT[typ])[0]

    def get_many(self, *names):
        """Reads several variables with ONE EPSNET request (consistent snapshot of a single PLC cycle)."""
        import struct
        syms = [self._sym(n) for n in names]
        zone = self._zone(names[0])
        if any(self._zone(n) != zone for n in names):
            return tuple(self.get(n) for n in names)   # one request per zone
        sizes = {"BOOL": 1}
        start = min(byte for _, byte, _ in syms)
        end = max(byte + (1 if typ == "BOOL" else struct.calcsize(self._FMT[typ])) for typ, byte, _ in syms)
        data = self.c.read(zone, start, end - start)
        values = []
        for typ, byte, bit in syms:
            if typ == "BOOL":
                values.append(bool(data[byte - start] & (1 << (bit or 0))))
            else:
                fmt = "<" + self._FMT[typ]
                values.append(struct.unpack_from(fmt, data, byte - start)[0])
        return tuple(values)

    def set(self, name, value):
        typ, byte, bit = self._sym(name)
        zone = self._zone(name)
        if typ == "BOOL":
            self.c.writeb(zone, byte, bit or 0, bool(value))
        else:
            self.c.write_fmt(zone, byte, self._FMT[typ], value)

    def _str_sym(self, name):
        # the map lists a global string by name, a string member only by its characters NAME[0], NAME[1], ...
        return name if name in self.map else name + "[0]"

    def get_str(self, name, capacity=255):
        """String (D-050): CP1250 bytes up to the terminating zero; capacity = declared N (N + 1 bytes are read)."""
        name = self._str_sym(name)
        typ, byte, _ = self._sym(name)
        zone = self._zone(name)
        raw = self.c.read_fmt(zone, byte, f"{capacity + 1}s")[0]
        return raw.split(b"\0", 1)[0].decode("cp1250")

    def get_str_elem(self, name, index, capacity):
        """Element of an array of strings string[N][M] (D-051): one block, element i at i × (N + 1)."""
        name = self._str_sym(name)
        typ, byte, _ = self._sym(name)
        zone = self._zone(name)
        raw = self.c.read_fmt(zone, byte + index * (capacity + 1), f"{capacity + 1}s")[0]
        return raw.split(b"\0", 1)[0].decode("cp1250")

    def set_str(self, name, text):
        name = self._str_sym(name)
        typ, byte, _ = self._sym(name)
        zone = self._zone(name)
        data = text.encode("cp1250") + b"\0"
        # one EPSNET frame holds at most 247 data bytes; a longer string is written in parts, so not within one cycle
        for start in range(0, len(data), 200):
            self.c.write(zone, byte + start, data[start:start + 200])

    def check(self, label, cond, info="", nan_compare=False):
        """nan_compare: the expected value depends on a comparison with NaN. A difference on the simulator of series K
        and L is then only reported (SIMDIFF), not counted; everywhere else the check is as strict as any other."""
        simdiff = not cond and nan_compare and self.nan_differs
        word = "PASS " if cond else "SIMDIFF " if simdiff else "FAIL "
        print(word + label + ("  " + str(info) if info != "" else ""))
        if simdiff:
            self.simdiffs += 1
        elif not cond:
            self.fails += 1

    def finish(self):
        note = f", {self.simdiffs} NaN differences of the simulator not counted" if self.simdiffs else ""
        print("RESULT:", ("PASS" if self.fails == 0 else f"FAIL ({self.fails})") + note)
        sys.exit(1 if self.fails else 0)


def settle(seconds=0.25):
    time.sleep(seconds)
