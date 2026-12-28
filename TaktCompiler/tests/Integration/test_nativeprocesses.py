"""Verify native task activation and self-disable in a local Mosaic simulator.
argv: <host:port> <project dir>"""
import subprocess
import sys
from pathlib import Path

from mosaic_sim import Plc, find_map, settle

# Keep the full traceback in the integration runner's PowerShell log.
sys.stderr = sys.stdout
endpoint = sys.argv[1]
if not endpoint.startswith("127.0.0.1:"):
    raise SystemExit("Native process tests require a local simulator")
p = Plc(endpoint, find_map(sys.argv[2]))

p.set("G_STARTTASK", False)
p.set("G_STOPSECONDTASK", False)
settle(0.3)
for name in ("G_PHASE1RUNS", "G_PHASE2RUNS", "G_PHASE3RUNS", "G_PHASE4RUNS",
             "G_TIMEDRUNS", "G_ENDCYCLERUNS"):
    p.check(f"{name} is live", p.get(name) > 0, p.get(name))
p.check("cold restart initialized shared marker", p.get("G_COLDOBSERVED") == 73,
        p.get("G_COLDOBSERVED"))
p.check("startup was cold", p.get("G_WARMOBSERVED") == 0, p.get("G_WARMOBSERVED"))
p.check("P0 runs two Takt methods in order and then ST before P64", p.get("G_ORDEROBSERVED") == 42,
        p.get("G_ORDEROBSERVED"))

p.set("G_STOPSECONDTASK", False)
p.set("G_STARTTASK", True)
settle(0.5)
first = p.get("G_TASKRUNS")
second_before = p.get("G_SECONDTASKRUNS")
settle(0.3)
second_after = p.get("G_SECONDTASKRUNS")
p.check("first task ran once", first == 1, first)
p.check("first task cleared only its own bit; adjacent task stays active",
        second_after > second_before and p.get("G_TASKENABLED") == 1,
        (second_before, second_after, p.get("G_TASKENABLED")))

p.set("G_STOPSECONDTASK", True)
settle(0.4)
second_final = p.get("G_SECONDTASKRUNS")
settle(0.3)
p.check("second task stops after its own disable", p.get("G_SECONDTASKRUNS") == second_final,
        (second_final, p.get("G_SECONDTASKRUNS")))
p.check("second task reports disabled", p.get("G_TASKENABLED") == 0, p.get("G_TASKENABLED"))

# The separate F2 simulator supports program control without Mosaic's GUI.
if endpoint != "127.0.0.1:61682":
    p.set("G_STARTTASK", False)
    p.set("G_STOPSECONDTASK", False)
    settle(0.1)
    p.set("G_STARTTASK", True)
    settle(0.3)
    p.check("one-shot task can be reactivated", p.get("G_TASKRUNS") == 2, p.get("G_TASKRUNS"))
    p.set("G_STARTTASK", False)
    p.check("second activation bit is set before restart", p.get("G_TASKENABLED"), p.get("G_TASKENABLED"))

    plc = Path(r"C:\Program Files (x86)\Teco\Mosaic 2026.1\Application\plc.exe")
    for action in (["halt"], ["restart", "hot"]):
        for attempt in range(3):
            settle(2)
            result = subprocess.run([plc, "local", endpoint, *action], capture_output=True, timeout=15)
            if result.returncode == 0:
                break
            if attempt == 2 or b"programming channel" not in result.stderr + result.stdout:
                raise RuntimeError(f"{' '.join(action)} failed: {result.stderr + result.stdout!r}")
    settle(0.5)
    p.check("warm restart observed initialized state", p.get("G_WARMOBSERVED") == 73, p.get("G_WARMOBSERVED"))
    p.check("restart clears the activation bit", not p.get("G_TASKENABLED"), p.get("G_TASKENABLED"))
p.finish()
