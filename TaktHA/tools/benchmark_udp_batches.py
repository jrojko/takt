"""Read-only test of up to five EPSNET reads in a single UDP exchange.

Teco EpsnetLib manual TXV00373_01, sections 5.3 and 6.3: 246 bytes per
READN frame, up to five frames/1230 bytes per UDP exchange. Experimental
benchmark only; this does not change the deployed integration transport.
"""

import argparse
from datetime import datetime, timezone
import json
import math
from pathlib import Path
import random
import secrets
from statistics import mean
from time import monotonic, sleep

from benchmark_reads import distribution
from read_plc import EpsnetClient, PubSymbol
from takt.epsnet import EpsnetProtocolError, _frame, _read_reply, _unwrap, _wrap


def split_blocks(address, size):
    if type(address) is not int or type(size) is not int or not 1 <= size <= 1230 or not 0 <= address <= 65536 - size:
        raise ValueError("Expected 1..1230 bytes within the 16-bit register space")
    return [(address + offset, min(246, size - offset)) for offset in range(0, size, 246)]


def parse_batch(inner, blocks, source_station):
    parts, offset = [], 0
    for _, size in blocks:
        if offset + 4 > len(inner) or inner[offset] != 0x68:
            raise EpsnetProtocolError("Missing EPSNET variable read frame in batch")
        end = offset + inner[offset + 1] + 6
        parts.append(_read_reply(inner[offset:end], source_station, size))
        offset = end
    if offset != len(inner):
        raise EpsnetProtocolError("Unexpected trailing bytes/frames in batch reply")
    return b"".join(parts)


def read_batch(client, address, size):
    blocks = split_blocks(address, size)
    frames = b"".join(_frame(0, client.station, b"\x6c\x0b\x03" +
                             start.to_bytes(2, "little") + bytes((length,)))
                      for start, length in blocks)
    sequence = secrets.randbelow(65536)
    with client._open_socket() as sock:
        deadline = monotonic() + client.timeout
        sock.send(_wrap(sequence, frames))
        for _ in range(9):
            remaining = deadline - monotonic()
            if remaining <= 0:
                raise TimeoutError("Timed out waiting for batched EPSNET reply")
            sock.settimeout(remaining)
            received, inner = _unwrap(sock.recv(4096))
            if received == sequence:
                return parse_batch(inner, blocks, client.source_station)
    raise EpsnetProtocolError("Too many stale batch replies")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--host", required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--samples", type=int, default=30)
    args = parser.parse_args()
    if not 1 <= args.samples <= 40:
        parser.error("Use 1..40 samples per profile")
    client = EpsnetClient(args.host, timeout=1)
    identity = client.read_program_identity()
    run = PubSymbol("__plc_run", "S", 2, "BOOL", 2)

    def guard():
        if client.read_program_identity() != identity:
            raise RuntimeError("PLC program changed; benchmark stopped")
        if not client.read_values((run,))[run.name]:
            raise RuntimeError("PLC not in RUN; benchmark stopped")

    def sequential(address, size):
        spans = [("R", a, a + n, ()) for a, n in split_blocks(address, size)]
        return client._read_values_once(spans)

    base = 2043  # Existing I/O image in the inspected current .map; no writes.
    profiles = {f"udp_{size}": (size, 1, lambda n=size: read_batch(client, base, n))
                for size in (240, 246, 256, 480, 738, 984, 1133, 1230)}
    profiles["sequential_1133"] = (1133, math.ceil(1133 / 246), lambda: sequential(base, 1133))
    samples = {name: [] for name in profiles}
    report = {"started_utc": datetime.now(timezone.utc).isoformat(),
              "base_address": base, "program_identity": list(identity),
              "samples_per_profile": args.samples, "profiles": {}}
    rng = random.Random(20261117)
    started = monotonic()
    try:
        guard()
        # Validate every profile once before the timed series; do not retry errors.
        for name, (_, _, read) in profiles.items():
            read()
            print(f"probe {name}: OK", flush=True)
            sleep(.125)
        for round_index in range(args.samples):
            if monotonic() - started > 110:
                raise RuntimeError("Benchmark time limit reached")
            names = list(profiles)
            rng.shuffle(names)
            for name in names:
                begin = monotonic()
                profiles[name][2]()
                samples[name].append(monotonic() - begin)
                sleep(max(0, .125 - (monotonic() - begin)))
            if round_index % 5 == 0:
                guard()
                print(f"round {round_index + 1}/{args.samples}: OK", flush=True)
        guard()
    except Exception as err:
        report["aborted"] = str(err)
        raise
    finally:
        for name, values in samples.items():
            size, datagrams, _ = profiles[name]
            report["profiles"][name] = {
                "payload_bytes": size, "request_datagrams": datagrams,
                "epsnet_frames": math.ceil(size / 246),
                "duration": distribution(values),
                "mean_ms": round(mean(values) * 1000, 2) if values else None,
            }
        report["elapsed_s"] = round(monotonic() - started, 2)
        report["local_udp_port"] = client._local_port
        args.output.parent.mkdir(parents=True, exist_ok=True)
        args.output.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
        print(json.dumps(report, indent=2), flush=True)


if __name__ == "__main__":
    main()
