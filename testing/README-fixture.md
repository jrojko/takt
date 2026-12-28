# tools

## New-MosaicFixture.ps1

Creates a new working copy of the K-series test fixture for an isolated Mosaic
(`C:\Program Files (x86)\Teco\Mosaic 2026.1`). It copies
`K_group.mpr` and the directory `K_group` (the projects `K_C1_MIX`,
`K_D2_TON`, `K_E1_CAI`) to `<WorkRoot>\<Name>-<8 hex>`. The source is only read.

```powershell
pwsh -NoProfile -File testing\New-MosaicFixture.ps1 -Name x1 -Json
```

| Parameter | Default | Meaning |
|---|---|---|
| `-Name` | `fixture` | prefix of the directory (`A-Z a-z 0-9 . _ -`) |
| `-WorkRoot` | env `MOSAIC_TEST_WORK`, otherwise `C:\Work` | root of the copies |
| `-Source` | env `MOSAIC_TEST_FIXTURE`, otherwise `C:\Work\templates` | directory with `K_group.mpr` and `K_group\` |
| `-Json` | — | stdout = one JSON `{workDir, groupPath, projects:[{name, dir, plcFile}]}`, progress on stderr |
| `-RemoveOlderThanDays n` | — | deletes older copies before creating one (see below) |
| `-CleanupOnly` | — | with `-RemoveOlderThanDays` only cleans up, with `-Json` prints `{removed:[...]}` |

The order of `projects` follows `K_group.mpr`; the active project of the group is `K_C1_MIX`.

Exit codes: `0` OK, `1` an error (source, copying, parameters), `2` the safety check failed.

### Guarantees

- **Simulated PLC only.** After copying, all `*.PLC` files in the copy are checked; each must have
  `connection=3` and `mosaicplc=1` in the section `[plcselection]`. Otherwise the copy is deleted and the script ends with code 2.
  Projects with a real connection (`connection=2`) therefore do not get into the tests.
- **Nothing is overwritten.** Each call creates a new directory with a random suffix; an existing one is not used.
- **The copy matches the source.** The list of files and their sizes are compared with the source after copying.
- **The cleanup deletes only its own copies.** Each copy gets a `.mosaic-fixture` file (JSON with `tool`, `createdUtc`,
  `name`, `source`). `-RemoveOlderThanDays` deletes only direct subdirectories of `WorkRoot` with this mark
  that are older than n days. Junctions and symlinks inside are deleted as links, never their target. A directory held
  by a running Mosaic is skipped with a warning.
