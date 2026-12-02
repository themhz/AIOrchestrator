<#
.SYNOPSIS
  LIVE tests: they use the REAL Codex CLI with YOUR ChatGPT login. Some make REAL AI requests (they count against your usage).
  They never run by accident: you must opt in explicitly with  $env:AIORCHESTRATOR_LIVE_TESTS = "1".

.EXAMPLE
  $env:AIORCHESTRATOR_LIVE_TESTS = "1"
  .\tests\live\run-live.ps1 -Test e2e14             # browser test: a real agent run with a temporary local MCP server
  .\tests\live\run-live.ps1 -Test resume            # 2 real AI requests: a new session, then `codex exec resume`
  .\tests\live\run-live.ps1 -Test sandbox           # real AI requests: the sandbox modes of the real Codex
  .\tests\live\run-live.ps1 -Test mcp-permissions   # read-only `codex mcp list/get` (no AI request)
  .\tests\live\run-live.ps1 -Test security-verify   # read-only `codex mcp` / `codex app-server config/read` (no AI request)

  Everything the tests write goes to tests/.work/live (git-ignored): workflows, history and the evidence of the run.
#>
param(
  [Parameter(Mandatory)][ValidateSet("e2e14", "resume", "sandbox", "mcp-permissions", "security-verify")][string]$Test,
  [string]$Configuration = "Release"
)
$ErrorActionPreference = "Stop"
if ($env:AIORCHESTRATOR_LIVE_TESTS -ne "1") {
  Write-Error ("LIVE test refused: it uses the REAL Codex CLI (and some tests make real AI requests with your ChatGPT login). " +
               "Opt in explicitly: `$env:AIORCHESTRATOR_LIVE_TESTS = '1'  (see tests/README.md).")
}
$live = $PSScriptRoot
$tests = Split-Path $live -Parent
$appDir = Split-Path $tests -Parent
$work = Join-Path $tests ".work\live"
New-Item -ItemType Directory -Force $work | Out-Null

$projects = @{ resume = "LiveResume"; sandbox = "LiveSandbox"; "mcp-permissions" = "McpPermissions"; "security-verify" = "SecurityVerify" }
if ($projects.ContainsKey($Test)) {
  # .NET checks that drive the app's own classes against the real Codex, in disposable folders under tests/.work/live
  dotnet run --project (Join-Path $live $projects[$Test]) --nologo -- $work
  exit $LASTEXITCODE
}

# e2e14: the real app UI + a real `codex exec`. The forwarding shim (codex-shim) only adds the temporary local test MCP server as runtime overrides.
$browser = $env:AIO_BROWSER
if (-not $browser) {
  $browser = @("${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe", "$env:ProgramFiles\Microsoft\Edge\Application\msedge.exe",
               "$env:ProgramFiles\Google\Chrome\Application\chrome.exe", "${env:ProgramFiles(x86)}\Google\Chrome\Application\chrome.exe") |
             Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
}
if (-not $browser) { Write-Error "No Edge or Chrome found. Set AIO_BROWSER to the path of a Chromium-based browser." }
if (-not (Test-Path (Join-Path $appDir "bin\$Configuration\net10.0\AIOrchestrator.dll"))) { Write-Error "Build the app first: dotnet build -c $Configuration" }
if (Get-NetTCPConnection -LocalPort 5199, 9333 -State Listen -ErrorAction SilentlyContinue) { Write-Error "Port 5199 or 9333 is already in use." }

$env:PATH = "$(Join-Path $live 'codex-shim');$env:PATH"
$env:AIO_LIVE_WORK = $work; $env:AIO_APP_DIR = $appDir
$env:AIORCHESTRATOR_WORKFLOWS = "$work\workflows"; $env:AIORCHESTRATOR_HISTORY = "$work\history"; $env:AIORCHESTRATOR_AGENTMEMORY = "$work\agentmem"; $env:AIORCHESTRATOR_TASKS = "$work\tasks"
# the app only accepts the browser that signed in with its access token (see LocalAccess.cs): the runner chooses it and the browser starts at the sign-in link
$tokenBytes = New-Object byte[] 32; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($tokenBytes)
$env:AIORCHESTRATOR_ACCESS_TOKEN = -join ($tokenBytes | ForEach-Object { $_.ToString('x2') })
$env:AIORCHESTRATOR_NO_BROWSER = "1"
$app = $null; $code = 1
try {
  $app = Start-Process dotnet -ArgumentList 'run', '-c', $Configuration, '--no-build', '--launch-profile', 'http' -WorkingDirectory $appDir -PassThru -WindowStyle Hidden
  for ($i = 0; $i -lt 60; $i++) { try { Invoke-WebRequest "http://localhost:5199/auth" -UseBasicParsing -TimeoutSec 2 | Out-Null; break } catch { Start-Sleep -Milliseconds 500 } }
  $profileDir = "$work\profile-$Test"; Remove-Item $profileDir -Recurse -Force -ErrorAction SilentlyContinue
  Start-Process $browser -ArgumentList '--headless=new', '--disable-gpu', '--window-size=1300,1000', '--remote-debugging-port=9333', "--user-data-dir=$profileDir", "http://localhost:5199/auth#$($env:AIORCHESTRATOR_ACCESS_TOKEN)" | Out-Null
  Start-Sleep 5
  node (Join-Path $live "$Test.mjs")
  $code = $LASTEXITCODE
} finally {
  Get-CimInstance Win32_Process -Filter "Name='msedge.exe' OR Name='chrome.exe'" | Where-Object { $_.CommandLine -like '*remote-debugging-port=9333*' } | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
  if ($app) { Stop-Process -Id $app.Id -Force -ErrorAction SilentlyContinue }
  Get-Process AIOrchestrator -ErrorAction SilentlyContinue | Stop-Process -Force
}
exit $code
