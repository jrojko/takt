"""Observe the offline-built reproductions on a newly started local F2 simulator."""

import argparse
import os
from pathlib import Path
import shutil
import socket
import subprocess
import sys
import tempfile
import time

REVIEW = Path(__file__).resolve().parent
sys.path.insert(0, str(REVIEW.parents[1] / "tests" / "Integration"))
from mosaic_sim import Plc, find_map

MOSAIC = Path(r"C:\Program Files (x86)\Teco\Mosaic 2026.1\Application")
CASES = {
    "left_before_call": ("Audit.observed",),
    "st_left_before_call": ("Main.observed",),
    "named_order": ("Audit.observed",),
    "shared_interface_params": ("Audit.observed",),
    "interface_ref_out": ("Audit.directValue", "Audit.directResult", "Audit.virtualValue", "Audit.virtualResult"),
    "instance_init": ("Audit.observed",),
    "st_instance_init": ("Main.observed",),
    "slice_index": ("__root.result", "G_first", "G_second"),
    "iec_export_mixed": ("G_observed", "auditStMeterValue"),
    "real_constant": ("Audit.folded", "Audit.runtime", "Audit.tiny"),
    "st_real_constant": ("Main.runtime", "Main.tiny"),
    "dynamic_assignment": ("__root.slots[0]", "__root.slots[1]"),
    "empty_component": ("__root.result",),
    "narrow_arithmetic": ("Audit.directComparison", "Audit.storedComparison"),
    "call_order": ("Audit.positional", "Audit.directResult", "Audit.interfaceResult", "Audit.addressResult",
                   "Audit.traceResult", "Audit.bitTarget", "Audit.narrowCompare", "Audit.divisionGuard",
                   "Audit.foreachTotal"),
    "iec_call_order": ("Audit.total", "Audit.firstInput", "Audit.secondInput", "Audit.resetInput",
                       "Audit.firstPreset", "Audit.secondPreset"),
    "argument_stack_depth": ("Audit.observed",),
    "iec_empty_export": ("G_observed",),
    "init_depth": ("__root.tree." + "child." * 17 + "value",),
}

STABILIZATION = {
    "shared_interface_params": (11,),
    "interface_ref_out": (12, 100, 22, 110),
    "instance_init": (4289,),
    "slice_index": (33, 11, 22),
    "iec_export_mixed": (45, 45),
    "real_constant": (True, True, 9.999999682655225e-21),
}

EVALUATION_ORDER = {
    "left_before_call": (4,),
    "st_left_before_call": (4,),
    "named_order": (21,),
    "dynamic_assignment": (73, 0),
    "call_order": (31, 7300, 4200, 7300, 1212, True, False, False, 12),
    "iec_call_order": (11, True, False, False, 9, 0),
}


def local_port():
    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as reservation:
        reservation.bind(("127.0.0.1", 0))
        return reservation.getsockname()[1]


def vsc(endpoint, directory, *args):
    return subprocess.run(
        [str(MOSAIC / "VSC2M.exe"), endpoint, *args],
        cwd=directory, capture_output=True, text=True, errors="replace", timeout=30,
        creationflags=subprocess.CREATE_NO_WINDOW,
    )


def wait_for_simulator(process, endpoint, directory):
    for _ in range(15):
        if process.poll() is not None:
            raise RuntimeError(f"new simulator exited with {process.returncode}")
        result = vsc(endpoint, directory, "getsw")
        if "PLC mode is" in result.stdout + result.stderr:
            return
        time.sleep(0.5)
    raise RuntimeError("new simulator did not answer")


def observe(endpoint, name, symbols, simulator_directory):
    directory = REVIEW / "out" / name
    packages = sorted(directory.glob("*.TTR"), key=lambda path: path.stat().st_mtime, reverse=True)
    if not packages:
        raise RuntimeError(f"no TTR package for {name}; run offline compilation first")
    # VSC2M forwards arguments to its client without preserving spaces in the file name.
    package = Path(simulator_directory) / "review.ttr"
    shutil.copyfile(packages[0], package)
    result = vsc(endpoint, simulator_directory, "upload-ttr", "--restart", "cold", package.name)
    if result.returncode or "Error" in result.stdout + result.stderr:
        raise RuntimeError(f"{name}: {result.stdout}{result.stderr}")
    status = vsc(endpoint, directory, "getsw")
    if "PLC mode is RUN" not in status.stdout + status.stderr:
        raise RuntimeError(f"{name}: PLC did not enter RUN: {status.stdout}{status.stderr}")
    time.sleep(0.25)
    plc = Plc(endpoint, find_map(directory))
    try:
        return dict(zip(symbols, plc.get_many(*symbols)))
    finally:
        plc.c.close()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("case", nargs="*", metavar="CASE", help=", ".join(CASES))
    verification = parser.add_mutually_exclusive_group()
    verification.add_argument("--verify-stabilization", action="store_const", dest="expected", const=STABILIZATION,
                              help="assert the expected results of the stabilization cases")
    verification.add_argument("--verify-evaluation-order", action="store_const", dest="expected", const=EVALUATION_ORDER,
                              help="assert the expected results of the evaluation order cases")
    args = parser.parse_args()
    expected = args.expected
    cases = expected if expected is not None else CASES
    for name in args.case:
        if name not in cases:
            parser.error(f"unknown case: {name}")
    out = REVIEW / "out"
    for name in args.case or cases:
        port = local_port()
        endpoint = f"127.0.0.1:{port}"
        with tempfile.TemporaryDirectory(prefix="sim-f2-", dir=out) as directory:
            encoded = directory.replace(os.sep, "|").replace(":", "?")
            with subprocess.Popen(
                [str(MOSAIC / "Tecomat.exe"), f"/D-{directory}",
                 f"/E-P{port}:A0:CI:I2000_CP-2000.tfi:D{encoded}:1Mosaic$0|"],
                cwd=MOSAIC, creationflags=subprocess.CREATE_NO_WINDOW,
            ) as process:
                try:
                    wait_for_simulator(process, endpoint, out)
                    values = observe(endpoint, name, CASES[name], directory)
                    print(f"{name}: {values}", flush=True)
                    if expected is not None and tuple(values.values()) != expected[name]:
                        raise AssertionError(f"{name}: expected {dict(zip(CASES[name], expected[name]))}")
                finally:
                    if process.poll() is None:
                        process.terminate()
                        process.wait(timeout=10)


if __name__ == "__main__":
    main()
