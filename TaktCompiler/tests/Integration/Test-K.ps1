# Runs the behaviour test of one K project against the Mosaic built-in simulator (UDP 61682, "Mosaic PLC" on, RUN).
# Set C: Toggle (K_D2_TON), Features (K_E1_CAI), X5 (K_C1_MIX).  Set D: Groups (K_D2_TON), Types (K_E1_CAI), Features (K_C1_MIX).
param([Parameter(Mandatory)][ValidateSet('Toggle','Features','X5','Groups','Types','Export','Public','ShortCircuit','LocalArrays','X8','X9')][string]$Name,
      [ValidateSet('C', 'D', 'E', 'F', 'G', 'H', 'I')][string]$Set = 'C', [string]$Plc = '127.0.0.1:61682')
$repo = Resolve-Path (Join-Path $PSScriptRoot '..\..')
$tests = @{ Toggle = 'tests\Integration\test_toggle.py'; Features = 'tests\Integration\test_features.py'; X5 = 'tests\Integration\probes\X5-st-calls-xpro\test_x5.py';
            Groups = 'tests\Integration\test_groups.py'; Types = 'tests\Integration\test_types.py'; Export = 'tests\Integration\test_export.py';
            Public = 'tests\Integration\test_public.py'; ShortCircuit = 'tests\Integration\test_shortcircuit.py';
            LocalArrays = 'tests\Integration\test_localarrays.py'; X8 = 'tests\Integration\probes\X8-frame-contents\test_x8.py';
            X9 = 'tests\Integration\probes\X9-link-call-storage\test_x9.py' }
$projects = @{ C = @{ Toggle = 'K_D2_TON'; Features = 'K_E1_CAI'; X5 = 'K_C1_MIX' };
               D = @{ Groups = 'K_D2_TON'; Types = 'K_E1_CAI'; Features = 'K_C1_MIX' };
               E = @{ Export = 'K_C1_MIX' };
               F = @{ Public = 'K_C1_MIX' };
               G = @{ ShortCircuit = 'K_D2_TON' };
               H = @{ LocalArrays = 'K_D2_TON'; X8 = 'K_E1_CAI' };
               I = @{ Export = 'K_D2_TON'; Types = 'K_E1_CAI'; X9 = 'K_C1_MIX' } }[$Set]
if (-not $projects.ContainsKey($Name)) { throw "$Name is not part of set $Set" }
$group = @{ C = 'K_takt'; D = 'K_takt_d'; E = 'K_takt_e'; F = 'K_takt_f'; G = 'K_takt_g'; H = 'K_takt_h'; I = 'K_takt_i' }[$Set]
$proj = Join-Path $repo "integration-work\$group\$($projects[$Name])"
$test = Join-Path $repo $tests[$Name]
# -I keeps the interpreter isolated; the helper module directory is added explicitly.
python -I -c "import runpy, sys; sys.path.insert(0, r'$(Join-Path $repo 'tests\Integration')'); sys.argv = [r'$test', r'$Plc', r'$proj']; runpy.run_path(r'$test', run_name='__main__')"
exit $LASTEXITCODE
