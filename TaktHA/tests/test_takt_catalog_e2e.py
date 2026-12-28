"""Fresh compiler outputs accepted by the real HA and web catalog readers.

Optional Windows integration check: .NET CLI, Node, MosaicL and the build scripts
of testing/simulator. It only compiles and resolves the map.
No simulator, open Mosaic window, network connection or physical PLC is used.
"""
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import types
import unittest

ROOT = Path(__file__).resolve().parents[2]
TAKT = ROOT / "TaktCompiler"
PACKAGE = ROOT / "TaktHA" / "custom_components" / "takt"
namespace = types.ModuleType("takt")
namespace.__path__ = [str(PACKAGE)]
sys.modules.setdefault("takt", namespace)
from takt.export import parse_export  # noqa: E402


class TaktCatalogEndToEnd(unittest.TestCase):
    def checked(self, argv, **kwargs):
        result = subprocess.run(argv, capture_output=True, timeout=100, **kwargs)
        self.assertEqual(result.returncode, 0, (result.stdout + result.stderr).decode("utf-8", errors="replace"))
        return result.stdout

    def test_same_resolved_contract_in_both_clients(self):
        if os.name != "nt":
            self.skipTest("MosaicL compile-only check requires Windows")
        explicit = os.environ.get("TAKT_CLI")
        default = TAKT / "src" / "Takt.Cli" / "bin" / "Debug" / "net10.0" / "takt.exe"
        cli = Path(explicit).resolve() if explicit else default
        scripts = ROOT / "testing" / "simulator"
        mosaic = Path(os.environ.get("ProgramFiles(x86)", "C:\\Program Files (x86)")) / "Teco/Mosaic 2026.1/Application/MosaicL.exe"
        node = shutil.which("node")
        pwsh = shutil.which("pwsh")
        if explicit and not cli.is_file():
            self.fail("TAKT_CLI is set but does not point to an existing executable")
        if not (cli.is_file() and node and pwsh and mosaic.is_file() and (scripts / "New-TestProject.ps1").is_file()
                and (scripts / "Invoke-MosaicL.ps1").is_file()):
            self.skipTest("Build Takt CLI; Node, PowerShell 7 and MosaicL are required")

        source = ROOT / "examples" / "contracts" / "ContractDemo.taktproj"
        with tempfile.TemporaryDirectory(prefix="takt-catalog-e2e-") as directory:
            work = Path(directory)
            self.checked([str(cli), "build", str(source), "-o", str(work)])
            env = dict(os.environ, TAKT_CATALOG_WORK=str(work), TAKT_CATALOG_SCRIPTS=str(scripts),
                       TAKT_CATALOG_MOSAIC=str(mosaic))
            self.checked([pwsh, "-NoProfile", "-NonInteractive", "-Command", """
$ErrorActionPreference = 'Stop'
$work = $env:TAKT_CATALOG_WORK
$scripts = $env:TAKT_CATALOG_SCRIPTS
$sources = @(Get-Content -LiteralPath (Join-Path $work 'ContractDemo.files') | Where-Object { $_ })
& (Join-Path $scripts 'New-TestProject.ps1') -Dir $work -Sources $sources -Target F2 -Name ContractDemo
& (Join-Path $scripts 'Invoke-MosaicL.ps1') -ProjectDir $work -Mosaic $env:TAKT_CATALOG_MOSAIC -Opts @('-sl', '-epub') -TimeoutSec 60
exit $LASTEXITCODE
"""], env=env)
            map_file, = (work / "Sysgen").glob("*.map")
            self.checked([str(cli), "mosaic-verify", str(source), "-o", str(work), "--map", str(map_file)])
            catalog = parse_export((work / "entities.json").read_text(encoding="utf-8"))
            self.assertTrue(catalog.catalog_complete)
            limit = catalog.device("contract:limit:").properties["Value"]
            self.assertTrue(limit.write and limit.read)
            self.assertEqual((limit.min, limit.max, limit.step), (5, 100, 5))
            self.assertIsNone(limit.command)   # D-107: written directly by both clients
            self.assertEqual((limit.direct.register, len(limit.direct.values)), ("R", 1))

            provider = json.dumps((ROOT / "TaktWeb" / "runtime" / "plc-provider.js").as_uri())
            script = """
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { PlcProvider } from PROVIDER_URI;
const source = readFileSync(process.argv[1], "utf8");
const match = /^(?:\\s*\\/\\/[^\\n]*\\n)*\\s*window\\.TaktExport\\s*=\\s*(\\{[\\s\\S]*\\})\\s*;\\s*$/.exec(source);
assert(match, "expected web bindings from mosaic-verify");
const bindings = JSON.parse(match[1]);
const provider = new PlcProvider(bindings);
const p = provider.component("contract:limit:").contract.properties.Value;
assert.equal(p.writable, true);
console.log(JSON.stringify({ revision: bindings.revision, min: p.min, max: p.max, step: p.step,
  address: p.placement.address, field: p.direct[0].field, fields: p.direct.length }));
""".replace("PROVIDER_URI", provider)
            web = json.loads(self.checked([node, "--input-type=module", "-e", script, str(work / "www" / "TKBIND.JS")]))
            self.assertEqual(web, dict(revision=catalog.revision, min=limit.min, max=limit.max, step=limit.step,
                                       address=limit.address, field=f"__R{limit.direct.address}_USINT_u", fields=1))
