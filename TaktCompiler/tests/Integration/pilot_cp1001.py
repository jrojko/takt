"""Block 6: the pilot examples/CP1001Projects/ExportPilot onto the physical test PLC CP-1001 named by TAKT_TEST_PLC (and nowhere else).

Test infrastructure, not part of the build: it drives the Mosaic GUI (MosaicAuto) the way a user builds and uploads the pilot.
The build itself goes the standard way: TaktBridge runs the approved hook takt mosaic-frontend (takt.automation.json),
then takt mosaic-verify in the afterBuild phase writes the addresses, entities.json v2 and the web files, and copies the web
files into SendRoot/WWW ("export": { "webDirectory" }). Ctrl+F9 with a cold restart; Mosaic sends the newer files of SendRoot
to the PLC (autofiletransfer=1 in ExportPilot.PLC).

Usage: python tests/Integration/pilot_cp1001.py
Mosaic is killed before the build and after the upload. The program stays in the PLC."""
import os
import re
import shutil
import subprocess
import sys
import time
from pathlib import Path

HERE = Path(__file__).resolve().parent
REPO = HERE.parents[1]
sys.path.insert(0, str(REPO.parent / "testing" / "mosaic-auto"))
sys.dont_write_bytecode = True
import mosaic_auto as ma  # noqa: E402
import psutil  # noqa: E402
import win32gui  # noqa: E402

# The physical test PLC is never a default: name it explicitly.
HOST = os.environ.get("TAKT_TEST_PLC", "").partition(":")[0]
if not HOST:
    raise SystemExit("Set TAKT_TEST_PLC to the address of a dedicated test PLC (never a PLC in operation).")
ADDR = HOST + ":61682"
PLCEXE = str(Path(ma.DEFAULT_EXE).parent / "plc.exe")
GROUP = REPO.parent / "examples" / "CP1001Projects.mpr"
PROJECT = REPO.parent / "examples" / "CP1001Projects" / "ExportPilot"
AUTOMATION = REPO.parents[0] / "TaktAutomation" / "out" / "publish" / "TaktAutomation.exe"
LIB = Path(ma.DEFAULT_EXE).parents[1] / "LIB" / "StdLib_V23_20261021.mlb"


def kill_mosaic():
    for pid in ma.Mosaic.running_pids():
        psutil.Process(pid).kill()
    time.sleep(2)


def ident() -> str:
    r = subprocess.run([PLCEXE, "local", ADDR, "ident"], capture_output=True, text=True, timeout=40)
    m = re.search(r'id_string:\s*b"([^"]*)"', r.stdout + r.stderr)
    return m.group(1) if m else ""


def upload_real(m):
    """Ctrl+F9 to the PLC; the restart question may come after a long quiet pause (X18, X20)."""
    m.command("Control_Run")
    t0, answered, quiet = time.time(), False, None
    while time.time() - t0 < 300:
        dl = m.modal_dialogs()
        if dl:
            time.sleep(0.4)
            still = {d[0] for d in m.modal_dialogs()}
            dl = [d for d in dl if d[0] in still]
        if not dl:
            quiet = quiet or time.time()
            if answered and time.time() - quiet > 8:
                break
        else:
            quiet = None
        for h, cls, title in dl:
            if cls == "TMxPlcRestartTypeDlg":
                ma.click(ma.child_by_text(h, "TButton", "Studený"))
                answered = True
                time.sleep(0.5)
            elif cls == "TMxAskPlcAndStayAliveConnect" and title == "Nastavit režim RUN":
                ma.click(ma.child_by_text(h, "TButton", "Ano"))
                time.sleep(0.5)
            elif cls == "TMxPlcCheckProgNames":
                # another program (earlier experiment) runs in the PLC; replacing it is the point
                ma.click(ma.child_by_text(h, "TButton", "Ano"))
                time.sleep(0.5)
            elif cls == "TFormOnlineStatus1":
                ma.click(ma.child_by_text(h, "TButton", "Vyslat"))
                time.sleep(0.5)
            elif cls == "TMxPlcCommunResult" and title == "Chyba":
                raise ma.AutomationError("PLC reports an error: " + m.describe(h))
            elif cls in ("TCompilerForm", "TMxPlcCommunResult", "TNewUpdatesNotifyForm"):
                pass
            elif win32gui.IsWindow(h) and win32gui.IsWindowVisible(h):
                raise ma.AutomationError("unexpected window: " + m.describe(h))
        time.sleep(0.3)
    if not answered:
        raise ma.AutomationError("the restart question never came")
    m.idle()


kill_mosaic()
(PROJECT / "LocalLib").mkdir(exist_ok=True)
if not (PROJECT / "LocalLib" / LIB.name).exists():
    shutil.copy(LIB, PROJECT / "LocalLib")
# The hook configuration must be approved by the user beforehand (README.md of the pilot: TaktAutomation trust);
# without it the Bridge stops the build.
if ident() != "CP1001L":
    raise SystemExit(f"{ADDR} does not answer as CP1001L")
m = ma.Mosaic(ma.DEFAULT_EXE)
m.attach_or_start("nokey", 120)
m.open_project(str(GROUP), "ExportPilot")
cfg = m.simulator_settings()
assert cfg.get("connection") == "2" and cfg.get("mosaicplc") == "0" and cfg.get("ipaddr") == HOST, cfg
m.clear_messages()
info = m.build_all(600)
if not info.get("status"):
    # The Bridge gate (beforeCompile hook) hides the compile window while it runs; build_all then returns
    # before the compile has started. Wait for the window with the final status.
    def compiled():
        cf = next((d[0] for d in m.dialogs() if d[1] == "TCompilerForm"), 0)
        if not cf or not win32gui.IsWindowVisible(cf):
            return False
        info.clear()
        info.update(ma._compiler_info([win32gui.GetWindowText(c) for c in ma.children(cf)]))
        if info.get("status") and any(win32gui.GetWindowText(b).replace("&", "") == "OK"
                                      for b in ma.children(cf, "TButton")):
            ma.click(ma.child_by_text(cf, "TButton", "OK"))
            return True
        return False
    ma.wait_for(compiled, 600, "dokončení překladu po hooku", 0.3)
    m.idle()
    ma.log(f"Překlad: {info}")
messages = m.save_messages(str(PROJECT / "out" / "mosaic_messages.txt"))
if info.get("errors", 1) != 0 or "Bez chyb" not in info.get("status", ""):
    raise SystemExit(f"Mosaic build failed: {info}")
# the afterBuild hook (takt mosaic-verify) runs after the compile window closes
deadline = time.time() + 60
while time.time() < deadline and not (PROJECT / "SendRoot" / "WWW" / "TKBIND.JS").exists():
    time.sleep(0.5)
time.sleep(2)
web = sorted(p.name for p in (PROJECT / "SendRoot" / "WWW").iterdir())
ma.log(f"SendRoot/WWW after the build: {web}")
if "TKBIND.JS" not in web:
    raise SystemExit("takt mosaic-verify did not copy the web files into SendRoot/WWW (afterBuild phase)")
if ident() != "CP1001L":
    raise SystemExit(f"{ADDR} does not answer as CP1001L")
upload_real(m)
kill_mosaic()
listing = subprocess.run([PLCEXE, "local", ADDR, "list-files", "//WWW"], capture_output=True, text=True, timeout=60).stdout
ma.log("//WWW on the PLC:\n" + listing)
raise SystemExit(0)
