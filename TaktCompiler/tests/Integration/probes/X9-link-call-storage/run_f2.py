"""Run the offline-built X9 package in a fresh local Foxtrot 2 simulator."""

import os
from pathlib import Path
import runpy
import shutil
import subprocess
import sys
import tempfile


def main():
    if len(sys.argv) != 2:
        raise SystemExit("Usage: run_f2.py <Mosaic-project-dir>")
    project = Path(sys.argv[1]).resolve()
    packages = list(project.glob("*.TTR"))
    if len(packages) != 1:
        raise SystemExit(f"Expected one .TTR in {project}, found {len(packages)}")

    here = Path(__file__).resolve().parent
    helpers = runpy.run_path(str(here.parents[2] / "review/Run-IsolatedF2.py"))
    mosaic = helpers["MOSAIC"]
    port = helpers["local_port"]()
    endpoint = f"127.0.0.1:{port}"
    with tempfile.TemporaryDirectory(prefix="sim-f2-", dir=project) as directory:
        encoded = directory.replace(os.sep, "|").replace(":", "?")
        with subprocess.Popen(
            [str(mosaic / "Tecomat.exe"), f"/D-{directory}",
             f"/E-P{port}:A0:CI:I2000_CP-2000.tfi:D{encoded}:1Mosaic$0|"],
            cwd=mosaic, creationflags=subprocess.CREATE_NO_WINDOW,
        ) as simulator:
            try:
                helpers["wait_for_simulator"](simulator, endpoint, directory)
                shutil.copyfile(packages[0], Path(directory) / "x9.ttr")
                vsc = helpers["vsc"]
                upload = vsc(endpoint, directory, "upload-ttr", "--restart", "cold", "x9.ttr")
                if upload.returncode or "Error" in upload.stdout + upload.stderr:
                    raise RuntimeError(upload.stdout + upload.stderr)
                status = vsc(endpoint, directory, "getsw")
                if "PLC mode is RUN" not in status.stdout:
                    raise RuntimeError(status.stdout + status.stderr)
                return subprocess.run(
                    [sys.executable, str(here / "test_x9.py"), endpoint, str(project)], timeout=30
                ).returncode
            finally:
                if simulator.poll() is None:
                    simulator.terminate()
                    simulator.wait(timeout=10)


if __name__ == "__main__":
    raise SystemExit(main())
