"""Exercise the Takt house simulation over the verified Home Assistant slice."""

import os
import sys
import time
import types
from pathlib import Path

if not __debug__:
    raise SystemExit("PLC tests require assertions; disable Python optimization before running them.")
if len(sys.argv) not in (3, 4) or sys.argv[3:] not in ([], ["--physical"]):
    raise SystemExit("Usage: test_takt_house.py host:port project-directory [--physical]")
endpoint, project_path = sys.argv[1:3]
host, _, port = endpoint.partition(":")
physical = sys.argv[3:] == ["--physical"]
if physical:
    if endpoint != os.environ.get("TAKT_TEST_PLC"):
        raise SystemExit("Physical tests are restricted to the test PLC named by TAKT_TEST_PLC (host:port).")
elif host != "127.0.0.1" or not port.isascii() or not port.isdecimal() or not 1 <= int(port) <= 65535:
    raise SystemExit("Simulator tests require 127.0.0.1 and a valid port.")

package = types.ModuleType("takt")
package.__path__ = [str(Path(__file__).resolve().parents[3] / "TaktHA" / "custom_components" / "takt")]
sys.modules["takt"] = package

from takt.epsnet import EpsnetClient  # noqa: E402
from takt.export import parse_export, read_snapshot, send_command  # noqa: E402
from takt.files import fetch_from_plc  # noqa: E402


client = EpsnetClient(host, port=int(port))
catalog = parse_export((Path(project_path) / "entities.json").read_text(encoding="utf-8"))
if catalog.controller_id != "takt_house":
    raise RuntimeError("The test requires the TaktHouse catalog.")
if physical and fetch_from_plc(client).export != catalog:
    raise RuntimeError("The catalog on the CP-1001 differs from the local TaktHouse build.")

living_light = "contract:living:main"
living_blind = "contract:living:blind"
bedroom_blind = "contract:bedroom:blind"
living_heat = "contract:living:heating"
gust = "contract:weather:gust"
weather_lock = "contract:weather:Protected"
meters = "contract:meter:energy"


def snapshot():
    return read_snapshot(client, catalog).values


def command(device, name, *args):
    result = send_command(client, catalog, device, name, args)
    if result != catalog.results["ok"]:
        raise AssertionError((device, name, args, result))


def wait_for(predicate, seconds=8):
    deadline = time.monotonic() + seconds
    while True:
        values = snapshot()
        if predicate(values):
            return values
        if time.monotonic() >= deadline:
            raise TimeoutError(f"Timed out waiting for TaktHouse state: {values}")
        time.sleep(0.08)


baseline = snapshot()
try:
    command(living_light, "TurnOn")
    command(living_light, "SetBrightness", 200)
    wait_for(lambda values: values[living_light, "IsOn"] and values[living_light, "Brightness"] == 200)

    command(living_heat, "SetTemperature", 22.5)
    wait_for(lambda values: values[living_heat, "TargetTemperature"] == 22.5)

    command(gust, "Value", False)
    wait_for(lambda values: values[weather_lock, "IsOn"] is False)
    command(living_blind, "SetPosition", 35)
    wait_for(lambda values: values[living_blind, "Position"] == 35)
    command(gust, "Value", True)
    wait_for(lambda values: values[weather_lock, "IsOn"] is True and values["contract:weather:wind", "Value"] == 16)
    command(living_blind, "Close")
    wait_for(lambda values: values[living_blind, "Position"] == values[bedroom_blind, "Position"] == 100)
    command(living_blind, "Close")
    time.sleep(0.45)
    assert snapshot()[living_blind, "Position"] == 100

    wait_for(lambda values: values[meters, "Value"] > baseline[meters, "Value"])
    print("TaktHouse: dimming, thermostat, gradual shade travel, wind interlock and accumulating energy verified")
finally:
    command(gust, "Value", False)
    wait_for(lambda values: values[weather_lock, "IsOn"] is False)
    for shade in (living_blind, bedroom_blind):
        command(shade, "SetPosition", baseline[shade, "Position"])
    command(gust, "Value", baseline[gust, "Value"])
    command(living_heat, "SetTemperature", baseline[living_heat, "TargetTemperature"])
    command(living_light, "SetBrightness", baseline[living_light, "Brightness"])
    command(living_light, "TurnOn" if baseline[living_light, "IsOn"] else "TurnOff")
