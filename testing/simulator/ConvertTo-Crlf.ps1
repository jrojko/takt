param([Parameter(Mandatory)][string]$Path)
# Normalizes line endings of project text files to CRLF (Mosaic ST compiler silently ignores LF-only files).
Get-ChildItem $Path -Recurse -File -Include *.st,*.mak,*.mcf,*.plc,*.mos,*.xpro,*.asm,*.inc | ForEach-Object {
  $b = [IO.File]::ReadAllBytes($_.FullName); $t = [Text.Encoding]::GetEncoding(1250).GetString($b)
  $n = ($t -replace "`r`n","`n") -replace "`n","`r`n"
  if ($n -ne $t) { [IO.File]::WriteAllBytes($_.FullName, [Text.Encoding]::GetEncoding(1250).GetBytes($n)); "CRLF: $($_.FullName)" }
}
