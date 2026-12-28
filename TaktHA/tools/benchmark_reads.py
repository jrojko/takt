"""Bounded read-only EPSNET latency benchmark; does not change HA or PLC state."""

import argparse
from datetime import datetime, timezone
import json
import math
from pathlib import Path
from statistics import median
from time import monotonic, sleep

from read_plc import EpsnetClient, EpsnetError, PubSymbol, load_files
from takt.epsnet import _plan


def distribution(values):
    ordered = sorted(values)
    if not ordered:
        return None
    return {"n": len(ordered), "min_ms": round(ordered[0] * 1000, 2),
            "median_ms": round(median(ordered) * 1000, 2),
            "p95_ms": round(ordered[math.ceil(len(ordered) * .95) - 1] * 1000, 2),
            "max_ms": round(ordered[-1] * 1000, 2)}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--host", required=True)
    parser.add_argument("--port", type=int, default=61682)
    parser.add_argument("--catalog", type=Path, required=True)
    parser.add_argument("--pub", type=Path, required=True)
    parser.add_argument("--fast-symbol", required=True, help="Public BOOL symbol read by the fast profiles")
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    catalog, symbols = load_files(args.catalog, args.pub)
    selected = tuple({e.symbol: symbols[e.symbol] for e in catalog.entities}.values())
    state_names = {s.name for s in selected}
    fast_symbol = args.fast_symbol
    if fast_symbol not in state_names:
        raise ValueError("Fast symbol must be a selected catalog state")
    fast = (symbols[fast_symbol],)
    run = PubSymbol("__plc_run", "S", 2, "BOOL", 2)
    client = EpsnetClient(args.host, port=args.port, timeout=1)
    identity = client.read_program_identity()
    started = monotonic()

    def check_identity():
        if client.read_program_identity() != identity:
            raise RuntimeError("PLC program changed; benchmark stopped")

    def snapshot(points):
        check_identity()
        values = client.read_values((*points, run))
        check_identity()
        if not values[run.name]:
            raise RuntimeError("PLC not in RUN; benchmark stopped")

    def guarded_requests(points):
        return 2 + len(_plan((*points, run)))

    snapshot(selected)
    report = {"started_utc": datetime.now(timezone.utc).isoformat(),
              "catalog_revision": catalog.revision,
              "program_identity": list(identity),
              "fast_symbol": fast_symbol,
              "unique_state_symbols": len(selected), "profiles": []}
    profiles = [
        ("fast_raw", 2, 20, 1, lambda: client.read_values(fast)),
        ("fast_raw", 4, 32, 1, lambda: client.read_values(fast)),
        ("fast_raw", 8, 48, 1, lambda: client.read_values(fast)),
        ("fast_guarded", 2, 20, guarded_requests(fast), lambda: snapshot(fast)),
        ("fast_guarded", 4, 24, guarded_requests(fast), lambda: snapshot(fast)),
        ("all_guarded", 1, 12, guarded_requests(selected), lambda: snapshot(selected)),
        ("all_guarded", 2, 16, guarded_requests(selected), lambda: snapshot(selected)),
    ]
    try:
        for name, hz, count, requests, read in profiles:
            durations, start_intervals, errors = [], [], []
            overruns, previous, due = 0, None, monotonic()
            for _ in range(count):
                if monotonic() - started > 110:
                    raise RuntimeError("Benchmark time limit reached")
                sleep(max(0, due - monotonic()))
                begin = monotonic()
                if previous is not None:
                    start_intervals.append(begin - previous)
                previous = begin
                try:
                    read()
                except EpsnetError as err:
                    errors.append(str(err))
                    if len(errors) >= 2:
                        raise RuntimeError("Two communication failures; benchmark stopped") from err
                else:
                    durations.append(monotonic() - begin)
                finish = monotonic()
                due = begin + 1 / hz
                if finish > due:
                    overruns += 1
                    due = finish  # No queue or catch-up burst.
            item = {"name": name, "target_hz": hz, "attempts": count,
                    "requests_per_sample": requests, "errors": errors,
                    "period_overruns": overruns, "duration": distribution(durations),
                    "start_interval": distribution(start_intervals)}
            report["profiles"].append(item)
            print(json.dumps(item), flush=True)
            snapshot(selected)  # RUN and identity check between raw profiles too.
    except (OSError, EpsnetError, RuntimeError) as err:
        report["aborted"] = str(err)
        raise
    finally:
        report["elapsed_s"] = round(monotonic() - started, 2)
        report["local_udp_port"] = client._local_port
        args.output.parent.mkdir(parents=True, exist_ok=True)
        args.output.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
        print(f"Results: {args.output}", flush=True)


if __name__ == "__main__":
    main()
