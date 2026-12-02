<#
.SYNOPSIS
  FULL REGRESSION: runs every offline end-to-end suite one after the other (fake Codex, no AI requests). It takes a LONG time
  (roughly 40-60 minutes): for a normal change run only the suites that touch it (run-e2e.ps1 -Test <suite>).

.EXAMPLE
  .\tests\e2e\run-all.ps1 -Build                      # everything
  .\tests\e2e\run-all.ps1 -Only e2e29,e2e33           # just these (same as running them one by one, with a summary)
  .\tests\e2e\run-all.ps1 -Skip e2e12,e2e24           # everything except these

  A summary is written to tests/.work/full-regression/summary.txt and one log per suite next to it. The exit code is 0 only if
  every suite passed. The live suites (tests/live) are never part of this.
#>
param(
  [string[]]$Only,
  [string[]]$Skip = @(),
  [switch]$Build,
  [string]$Configuration = "Release"
)
$ErrorActionPreference = "Stop"
$e2e = $PSScriptRoot
$work = Join-Path (Split-Path $e2e -Parent) ".work"
$out = Join-Path $work "full-regression"
New-Item -ItemType Directory -Force $out | Out-Null
$summary = Join-Path $out "summary.txt"; Remove-Item $summary -ErrorAction SilentlyContinue

# numbered suites in order, the first one (e2e.mjs) last, as before
$suites = Get-ChildItem $e2e -Filter "e2e*.mjs" | Where-Object { $_.BaseName -ne "e2e" } | Sort-Object { [int]($_.BaseName -replace '\D', '') } | ForEach-Object { $_.BaseName }
$suites = @($suites) + @("e2e")
if ($Only) { $suites = @($suites | Where-Object { $Only -contains $_ }) }
$suites = @($suites | Where-Object { $Skip -notcontains $_ })
if ($suites.Count -eq 0) { Write-Error "No suite selected." }

if ($Build) { dotnet build (Split-Path (Split-Path $e2e -Parent) -Parent) -c $Configuration --nologo -v q; if ($LASTEXITCODE -ne 0) { Write-Error "The build failed." } }

$failed = @()
foreach ($s in $suites) {
  $t0 = Get-Date
  $log = Join-Path $out "$s.log"
  & powershell -NoProfile -File (Join-Path $e2e "run-e2e.ps1") -Test $s -Configuration $Configuration *> $log
  $exit = $LASTEXITCODE
  $secs = [int]((Get-Date) - $t0).TotalSeconds
  $text = Get-Content $log -Raw
  $ok = ([regex]::Matches($text, '(?m)^\s*(PASS|ok)\b')).Count
  $fail = ([regex]::Matches($text, '(?m)^\s*(FAIL|not ok)\b')).Count
  $result = if ($exit -eq 0 -and $fail -eq 0) { "PASSED" } else { $failed += $s; "FAILED" }
  $line = "$s`t$result`t${secs}s`tpass=$ok`tfail=$fail`texit=$exit"
  $line | Add-Content $summary
  Write-Host $line
}
"" | Add-Content $summary
$final = if ($failed.Count -eq 0) { "ALL $($suites.Count) SUITES PASSED" } else { "FAILED: $($failed -join ', ')" }
$final | Add-Content $summary
Write-Host $final
exit ($(if ($failed.Count -eq 0) { 0 } else { 1 }))
