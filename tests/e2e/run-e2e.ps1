<#
.SYNOPSIS
  Runs ONE browser end-to-end suite against the app, using the FAKE Codex (tests/fake-codex): no AI requests, no network.

.EXAMPLE
  .\tests\e2e\run-e2e.ps1 -Test e2e33              # one suite (build the app in Release first, or add -Build)
  .\tests\e2e\run-e2e.ps1 -Test e2e33 -Build       # build first
  .\tests\e2e\run-e2e.ps1 -List                    # the available suites

.DESCRIPTION
  Starts the app (dotnet run --no-build, profile "http", http://localhost:5199) and a headless Edge/Chrome with the DevTools port 9333,
  runs tests/e2e/<Test>.mjs (Node.js) against them and stops both again. The suite's exit code is this script's exit code.
  All state (workflows, history, agent memory, fake-Codex logs, browser profile) lives in tests/.work, which is git-ignored and
  safe to delete; nothing is ever written to your real workflows / history / Codex configuration. Alerts are turned off for the test instance
  (its own settings file), so it sends no Windows or phone notification.

  -Real puts the REAL codex on the PATH instead of the fake one (only for suites that are meant to ask it read-only questions). It
  is a live test: it needs the explicit opt-in AIORCHESTRATOR_LIVE_TESTS=1 (see tests/README.md).
#>
param(
  [string]$Test,
  [switch]$List,
  [string]$Configuration = "Release",   # the configuration the app is run in (it must be built; -Build does that)
  [switch]$Build,
  [switch]$Real
)
$ErrorActionPreference = "Stop"
$e2e = $PSScriptRoot
$tests = Split-Path $e2e -Parent
$appDir = Split-Path $tests -Parent
$fake = Join-Path $tests "fake-codex"
$work = Join-Path $tests ".work"

if ($List -or -not $Test) {
  Get-ChildItem $e2e -Filter "e2e*.mjs" | Sort-Object { if ($_.BaseName -eq "e2e") { 9999 } else { [int]($_.BaseName -replace '\D', '') } } | ForEach-Object { $_.BaseName }
  Get-ChildItem (Join-Path $e2e "diagnostics") -Filter "*.mjs" -ErrorAction SilentlyContinue | ForEach-Object { "diagnostics/$($_.BaseName)   (a diagnostic script, not a test)" }
  if (-not $List) { Write-Error "Say which suite to run: -Test e2e33 (or -List)." }
  return
}
$suite = Join-Path $e2e "$Test.mjs"
if (-not (Test-Path $suite)) { Write-Error "There is no suite '$Test' in $e2e (see -List)." }
if ($Real -and $env:AIORCHESTRATOR_LIVE_TESTS -ne "1") {
  Write-Error "-Real uses the REAL Codex CLI. It is a live test and needs an explicit opt-in: set AIORCHESTRATOR_LIVE_TESTS=1 (see tests/README.md)."
}

# the browser: AIO_BROWSER, else Edge, else Chrome
$browser = $env:AIO_BROWSER
if (-not $browser) {
  $browser = @("${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe", "$env:ProgramFiles\Microsoft\Edge\Application\msedge.exe",
               "$env:ProgramFiles\Google\Chrome\Application\chrome.exe", "${env:ProgramFiles(x86)}\Google\Chrome\Application\chrome.exe") |
             Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
}
if (-not $browser) { Write-Error "No Edge or Chrome found. Set AIO_BROWSER to the path of a Chromium-based browser." }

if ($Build) { dotnet build $appDir -c $Configuration --nologo -v q; if ($LASTEXITCODE -ne 0) { Write-Error "The build failed." } }
if (-not (Test-Path (Join-Path $appDir "bin\$Configuration\net10.0\AIOrchestrator.dll"))) {
  Write-Error "The app is not built in $Configuration. Run: dotnet build -c $Configuration   (or add -Build)."
}
# the suites drive http://localhost:5199 and the browser on 9333: refuse to touch an instance that is already running there
if (Get-NetTCPConnection -LocalPort 5199, 9333 -State Listen -ErrorAction SilentlyContinue) {
  Write-Error "Port 5199 or 9333 is already in use (a running app or browser?). Stop it first: the suites need these ports."
}

New-Item -ItemType Directory -Force $work | Out-Null
if (-not $Real) { $env:PATH = "$fake;$env:PATH" }   # the fake codex.cmd first: it answers every `codex` call of the app

# where the suites and the fake Codex find things
$env:AIO_E2E_DIR = $e2e;  $env:AIO_STUB_DIR = $fake;  $env:AIO_APP_DIR = $appDir
$env:AIO_APP_BIN = Join-Path $appDir "bin\$Configuration\net10.0"   # the folder the app runs from (a Project Workspace may never be it, inside it or contain it)
$env:STUBLOG = "$work\stub-calls.log"
$env:STUBMCPFILE = "$work\stub-mcp.json"
$env:STUBARGSLOG = "$work\stub-args.log"
$env:AIORCHESTRATOR_WORKFLOWS = "$work\workflows-test";   Remove-Item $env:AIORCHESTRATOR_WORKFLOWS -Recurse -Force -ErrorAction SilentlyContinue   # saved workflows: a throw-away folder
$env:AIORCHESTRATOR_HISTORY = "$work\history-test";       Remove-Item $env:AIORCHESTRATOR_HISTORY -Recurse -Force -ErrorAction SilentlyContinue     # execution history: a throw-away folder
$env:AIORCHESTRATOR_AGENTMEMORY = "$work\agentmem-test";  Remove-Item $env:AIORCHESTRATOR_AGENTMEMORY -Recurse -Force -ErrorAction SilentlyContinue # agent memories: a throw-away folder
$env:AIORCHESTRATOR_TASKS = "$work\tasks-test";           Remove-Item $env:AIORCHESTRATOR_TASKS -Recurse -Force -ErrorAction SilentlyContinue         # task boards: a throw-away folder
# alerts: the test instance never reads your alerts.json. The file must exist and turn everything off - without one the app's default is a real Windows notification.
$env:AIORCHESTRATOR_ALERTS = "$work\alerts-test.json"
Set-Content $env:AIORCHESTRATOR_ALERTS '{"Windows":false,"NtfyTopic":""}'
$env:MOCK_TOKEN = "tok-abc123"; $env:MOCK_FROM_ENV = "from-env-value"; $env:OPENAI_API_KEY = "sk-leak-check"   # fake canary values: the MCP tests check they are only used as intended
$env:STUBLIMITSFILE = "$work\stub-limits.json"; $env:STUBAPPLOG = "$work\stub-app.log"   # fake `codex app-server` (usage limits): behaviour file + request log
$env:STUBWRITELOG = "$work\stub-write.log"; Remove-Item $env:STUBWRITELOG -ErrorAction SilentlyContinue   # what the fake sandbox did (flags it received, files it wrote or denied)
$env:AIORCHESTRATOR_WSROOT = "$work\ws-test"; Remove-Item $env:AIORCHESTRATOR_WSROOT -Recurse -Force -ErrorAction SilentlyContinue   # folder for the throw-away project workspaces (the tests create them)
$env:STUBTRUSTFILE = "$work\stub-trust.json"; $env:STUBEXECLOG = "$work\stub-exec.log"; $env:STUBMCPCWDLOG = "$work\stub-mcpcwd.log"; $env:STUBMCPMODEFILE = "$work\stub-mcpmode.txt"   # project-level MCP simulation
Remove-Item $env:STUBTRUSTFILE, $env:STUBEXECLOG, $env:STUBMCPCWDLOG, $env:STUBMCPMODEFILE -ErrorAction SilentlyContinue
$env:STUBCONFIGMODEFILE = "$work\stub-configmode.txt"; $env:STUBCONFIGFILE = "$work\stub-userconfig.json"   # fake `codex app-server` config/read: failure mode + the fake user-level config
Remove-Item $env:STUBCONFIGMODEFILE, $env:STUBCONFIGFILE -ErrorAction SilentlyContinue
$env:STUBSESSIONFILE = "$work\stub-sessions.json"; Remove-Item $env:STUBSESSIONFILE -ErrorAction SilentlyContinue   # the fake Codex's saved sessions (for resume)
$env:STUBSTDINLOG = "$work\stub-stdin.log"; Remove-Item $env:STUBSTDINLOG -ErrorAction SilentlyContinue            # the raw stdin BYTES every fake agent received
$env:STUBPIDFILE = "$work\stub-pids.log"; Remove-Item $env:STUBPIDFILE -ErrorAction SilentlyContinue               # the pids of every fake agent run (for the Stop tests)
$env:STUBPMFILE = "$work\stub-pm.json"; Remove-Item $env:STUBPMFILE, "$env:STUBPMFILE.usage" -ErrorAction SilentlyContinue   # what the fake Project Manager answers (the tests write the plan here)
$env:STUBFAILFILE = "$work\stub-fail.json"; Remove-Item $env:STUBFAILFILE -ErrorAction SilentlyContinue           # how often each fake agent has failed already (STUBFAILN) / been run (STUBAPPROVEAT)
$env:STUBIMPACTFILE = "$work\stub-impact.json"; Remove-Item $env:STUBIMPACTFILE -ErrorAction SilentlyContinue      # what the fake Impact Analyst answers (the tests write it)
$env:STUBMODELSMODE = "$work\stub-modelsmode.txt"; $env:STUBMODELSFILE = "$work\stub-models.json"; Remove-Item $env:STUBMODELSMODE, $env:STUBMODELSFILE -ErrorAction SilentlyContinue   # fake `codex app-server` model/list
Remove-Item $env:STUBLIMITSFILE, $env:STUBAPPLOG -ErrorAction SilentlyContinue
Remove-Item $env:STUBLOG, $env:STUBARGSLOG, "$($env:STUBLOG).times" -ErrorAction SilentlyContinue
Set-Content $env:STUBMCPFILE "[]"   # default: no MCP servers configured

# The app only accepts the browser that signed in with its access token (see LocalAccess.cs). As its launcher, the runner chooses the token (random,
# for this run only; the app removes it from its own environment) and the headless browser starts at the sign-in link. The app opens no browser itself.
$tokenBytes = New-Object byte[] 32; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($tokenBytes)
$env:AIORCHESTRATOR_ACCESS_TOKEN = -join ($tokenBytes | ForEach-Object { $_.ToString('x2') })
$env:AIORCHESTRATOR_NO_BROWSER = "1"

$app = $null; $code = 1
try {
  $app = Start-Process dotnet -ArgumentList 'run', '-c', $Configuration, '--no-build', '--launch-profile', 'http' -WorkingDirectory $appDir -PassThru -WindowStyle Hidden
  for ($i = 0; $i -lt 60; $i++) {                       # wait (up to 30 s) until the app answers (its sign-in page needs no session)
    try { Invoke-WebRequest "http://localhost:5199/auth" -UseBasicParsing -TimeoutSec 2 | Out-Null; break } catch { Start-Sleep -Milliseconds 500 }
  }
  $profileDir = "$work\profile-$($Test -replace '[\\/]', '-')"; Remove-Item $profileDir -Recurse -Force -ErrorAction SilentlyContinue
  Start-Process $browser -ArgumentList '--headless=new', '--disable-gpu', '--window-size=1300,900', '--remote-debugging-port=9333', "--user-data-dir=$profileDir", "http://localhost:5199/auth#$($env:AIORCHESTRATOR_ACCESS_TOKEN)" | Out-Null
  $signedIn = $false                                     # the sign-in page posts the token and moves on to the app: wait (up to 20 s) until it is there
  for ($i = 0; $i -lt 40 -and -not $signedIn; $i++) {
    Start-Sleep -Milliseconds 500
    try { $signedIn = (Invoke-WebRequest "http://127.0.0.1:9333/json" -UseBasicParsing -TimeoutSec 3).Content -match '"url":\s*"http://localhost:5199/"' } catch { }   # (the DevTools port is IPv4 only: "localhost" would try ::1 first)
  }
  if (-not $signedIn) { Write-Warning "The test browser did not get past the app's sign-in page." }
  Start-Sleep 1
  node $suite
  $code = $LASTEXITCODE
} finally {
  Get-CimInstance Win32_Process -Filter "Name='msedge.exe' OR Name='chrome.exe'" | Where-Object { $_.CommandLine -like '*remote-debugging-port=9333*' } |
    ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
  if ($app) { Stop-Process -Id $app.Id -Force -ErrorAction SilentlyContinue }
  Get-Process AIOrchestrator -ErrorAction SilentlyContinue | Stop-Process -Force
}
exit $code
