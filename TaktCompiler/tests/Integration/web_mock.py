"""Test infrastructure only: a stand-in for the web server of the PLC over a running simulator (EPSNET), to try a static page
such as SendRoot/WWW/PILOT.HTM of the export pilot in a browser. The Foxtrot 2 simulator has no web login (X19), so this is not
the server of the PLC; it follows its observed behaviour (X18-X20):
  - GET <page>.XML: each <DATA NAME="__R<a>_UDINT_u" ML="n"> gets VALUE = Base64 of R[a .. a+n) (the segment with its header),
    each <INPUT NAME="__R<a>_<TYPE>_<fmt>"> the current value (also of S and Y, and of a bit __R<a>.<b>_BOOL_i, D-107);
  - POST <page>.XML (application/x-www-form-urlencoded): every field written into its register, then the page as for GET;
  - any other file is served from the given folders (first match wins).
Usage: python tests/Integration/web_mock.py <host:port of the PLC> <port> <folder> [<folder> …]"""
import base64
import http.server
from pathlib import Path
import re
import struct
import sys
import threading
import urllib.parse

sys.path.insert(0, str(Path(__file__).resolve().parents[3] / "testing" / "simulator"))
from epsnet_test import Epsnet  # noqa: E402

FIELD = re.compile(r"__([RSY])(\d+)(?:\.([0-7]))?_(\w+?)_([ufdi])$")
FMT = {"BOOL": "<B", "USINT": "<B", "SINT": "<b", "INT": "<h", "UINT": "<H", "DINT": "<i", "UDINT": "<I", "REAL": "<f", "LREAL": "<d"}
host, port = sys.argv[1].split(":")
plc = Epsnet(host, int(port))
listen = int(sys.argv[2])
exchange = threading.Lock()   # one request of the page at a time talks to the PLC
folders = [Path(f) for f in sys.argv[3:]]


def find(name):
    for folder in folders:
        path = folder / name
        if path.is_file():
            return path
    return None


def render(template: str) -> bytes:
    def data(m):
        a, ml = int(FIELD.match(m.group(1)).group(2)), int(m.group(2))
        return f'<DATA NAME="{m.group(1)}" VALUE="{base64.b64encode(plc.read("R", a, ml)).decode()}" ML="{ml}"'

    def value(m):
        f = FIELD.match(m.group(1))
        fmt = FMT[f.group(4)]
        v = struct.unpack(fmt, plc.read(f.group(1), int(f.group(2)), struct.calcsize(fmt)))[0]
        if f.group(3):
            v = v >> int(f.group(3)) & 1
        return f'<INPUT NAME="{m.group(1)}" VALUE="{v}"'

    text = re.sub(r'<DATA NAME="([^"]+)" VALUE="[^"]*" ML="(\d+)"', data, template)
    text = re.sub(r'<INPUT NAME="([^"]+)" VALUE="[^"]*"', value, text)
    return text.encode("cp1250")


class Handler(http.server.BaseHTTPRequestHandler):
    def _file(self):
        path = find(urllib.parse.urlparse(self.path).path.lstrip("/") or "PILOT.HTM")
        if path is None:
            self.send_error(404)
        return path

    def _send(self, body: bytes, kind: str):
        self.send_response(200)
        self.send_header("Content-Type", kind)
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def do_GET(self):
        path = self._file()
        if path is None:
            return
        if path.suffix.upper() == ".XML":
            with exchange:
                page = render(path.read_bytes().decode("cp1250"))
            self._send(page, "text/xml")
        else:
            kinds = {".HTM": "text/html", ".JS": "application/javascript", ".CSS": "text/css", ".PNG": "image/png"}
            self._send(path.read_bytes(), kinds.get(path.suffix.upper(), "application/octet-stream"))

    def do_POST(self):
        path = self._file()
        if path is None:
            return
        body = self.rfile.read(int(self.headers.get("Content-Length", 0))).decode("ascii")
        fields = urllib.parse.parse_qsl(body, keep_blank_values=True)
        with exchange:
            page = self._write(fields, path)
        self._send(page, "text/xml")

    def _write(self, fields, path):
        blocks = []   # fields next to each other go in one write: the server writes a whole form between two cycles (X20)
        for name, value in sorted(fields, key=lambda kv: int(FIELD.match(kv[0]).group(2)) if FIELD.match(kv[0]) else 0):
            f = FIELD.match(name)
            if not f:
                continue
            zone, address = f.group(1), int(f.group(2))
            try:
                v = float(value) if f.group(5) == "f" else int(float(value))
                if f.group(3):
                    plc.writeb(zone, address, int(f.group(3)), bool(v))
                    continue
                data = struct.pack(FMT[f.group(4)], v)
            except (ValueError, struct.error):
                continue   # the server skips a field it cannot write (X20)
            end = blocks[-1][1] + len(blocks[-1][2]) if blocks and blocks[-1][0] == zone else None
            if end is not None and 0 <= address - end <= 8:   # a command without an argument leaves its field out
                blocks[-1][2] += (plc.read(zone, end, address - end) if address > end else b"") + data
            else:
                blocks.append([zone, address, data])
        for zone, address, data in blocks:
            plc.write(zone, address, data)
        return render(path.read_bytes().decode("cp1250"))

    def log_message(self, *args):
        pass


http.server.ThreadingHTTPServer(("127.0.0.1", listen), Handler).serve_forever()
