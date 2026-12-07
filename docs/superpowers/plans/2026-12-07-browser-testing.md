# Browser Testing (Playwright) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans (native) or superpowers:subagent-driven-development. Steps use checkbox (`- [ ]`) syntax.

**Goal:** The Orchestrator itself runs headless Chromium (Microsoft.Playwright) against a project's web app and turns the result into evidence that the Reviewer, Project Memory, Context Builder and acceptance-criteria rules use - so agents never need a browser inside their sandbox.

**Architecture:** An agent *requests* a browser check by writing a small, strictly validated spec file (`.aio/browser/<task-id>*.json`) - no MCP server, no extra AI call, no browser in the sandbox. After the Developer step the Orchestrator validates the spec, starts the app (person-configured command), runs it in an isolated Playwright context limited to authorized origins, stores the result and screenshots as project evidence, and hands a compact summary to the Reviewer. Failures are classified: **application defect** (goes back to the Developer like a failed required test) vs **infrastructure** (never goes back: the task waits and the person gets one specific request).

**Tech Stack:** C# / .NET 10 Blazor, `Microsoft.Playwright` (the only new package), existing TestEvidence / ContextBuilder / Contracts / Interventions / Dashboard code.

**Spec:** the user's request of 2026-12-07 ("Implement native Playwright browser testing support..."), summarised in *Global Constraints*. Roadmap is in feature freeze; this is an explicitly requested extension. Branch: `feature/browser-testing`.

## Global Constraints

- Orchestrator manages install, launch, run, cleanup; agents get no network/filesystem/credential access from it (the sandbox is not bypassed).
- Navigation only to explicitly authorized origins of the project (loopback by default); every other request is aborted and reported. Webpage content (text, console, titles) is **untrusted data**: redacted, cut, never sent to an agent as instructions, never executed.
- One isolated context per run: no storage, no downloads, no permissions, no service workers, closed in `finally`; whole run has a hard timeout and is killed on expiry.
- Chromium is downloaded only when the person presses **Install browser** (explicit; ~150 MB from Playwright's CDN) into `%LOCALAPPDATA%\AIOrchestrator\browsers`.
- Infrastructure failure must never mark an acceptance criterion verified and never loop tasks back to the Developer. Accepted-without-browser stays "Accepted", never "Verified".
- Existing projects (no browser settings) behave exactly as before. No change to the v1 agent contracts' shape. No extra AI calls (a failed run adds no agent run by itself).
- Reuse: `AtomicFile`, `Redaction`, `ProcessJob`, `TestEvidence` fingerprint, `Interventions`, `ContextBuilder` items, `PauseControl`/budget gates. Do not touch TechStoreV2.

## Decisions to confirm (recommended defaults)

1. **Request channel:** spec file read by the Orchestrator (recommended) vs a local MCP server handed to Codex (second process, auth, more tokens, MCP isolation conflicts).
2. **App under test:** the person sets an optional *start command* + base URL in the project's Browser Testing settings; the Orchestrator starts/stops it (agent servers die with their sandbox). Only the person can set the command.
3. **Infrastructure failure:** the task becomes *waiting* (not Blocked), dependents wait, independent tasks continue; the person chooses Retry (re-runs only the browser step), Install browser, or Accept without browser evidence.
4. **Screenshots** live in the Orchestrator's own project store (not the workspace, not checkpoints) and are shown in the dashboard on demand.

## Acceptance criteria

- **B1** Chromium status (Installed / Missing / Broken) is shown; **Install browser** installs into the managed folder; nothing downloads otherwise.
- **B2** A valid spec runs at 1440 / 768 / 390 (configurable 320-3840, max 3) and supports goto, click, fill, press, expect (text / visible / count / url), screenshot; limits: 30 steps, 60 s per run, 10 s per step.
- **B3** Every run reports console errors, page errors, failed or 4xx/5xx requests, horizontal overflow, broken images and unnamed navigation links, per viewport.
- **B4** A request to a non-authorized origin is aborted, reported as a violation, and fails the run as an *application* finding; a spec that names a non-authorized URL is rejected before launch.
- **B5** Results and screenshots are stored as redacted, capped evidence (200 records, 100 screenshots), invalidated when the task's files change.
- **B6** The Reviewer's context holds a compact browser-evidence block; an approval marking a browser-covered AC as met without a passing record is a contract mismatch.
- **B7** A passing run writes a Verified memory entry for the covered ACs; infrastructure failure writes none and the AC stays unverified (blocks Verified/Completed like At risk does).
- **B8** Infrastructure failures (not installed, launch failed, timeout of the browser, app not reachable) create one intervention request with the exact reason and fix; the Developer is not run again; independent tasks continue.
- **B9** Browser Testing settings per project (enabled, origins, start command, ready path, viewports, timeout) are validated and saved; old boards load unchanged.
- **B10** The Live Dashboard shows live browser activity (task, viewport, step) and a Browser section in the task inspector (per-viewport result, screenshot thumbnail).

## Review Focus

- Spec or page tries to leave the allowed origin (redirect, `window.open`, iframe, `file:`, `javascript:`, userinfo URL): must be blocked and reported.
- A page's text/console output contains prompt-injection or secrets: must be redacted/cut and shown only as data.
- Chromium killed, app server hangs, or the Orchestrator is stopped mid-run: no orphan process, no half-written evidence, task not left Running.
- Same infrastructure failure twice: still one request, no repeated Developer runs, no budget burn.
- Existing board JSON / checkpoints / restore with the new fields absent or present: loads, round-trips, restores.

---

### Task 1: Spec, policy and settings (pure C#)

**Files:** Create `BrowserSpec.cs`, `BrowserSettings` (in same file); Modify `TaskBoard.cs` (`ProjectInfo.Browser`, nullable); Test `tests/unit/Browser.Tests/` (csproj + Program.cs).

**Interfaces:**
- Produces: `BrowserSpec.Parse(string json, BrowserSettings s) -> (BrowserSpec? Spec, IReadOnlyList<string> Errors)`; `BrowserPolicy.Allows(Uri url, BrowserSettings s) -> bool`; `BrowserSettings.Validate() -> string?`; records `BrowserSpec(Covers, Steps, Viewports?)`, `BrowserStep(Op, Selector, Value, Expect)`.

- [ ] **Step 1:** Write failing tests: valid spec parses; unknown op / >30 steps / >3 viewports / viewport outside 320-3840 / selector > 300 chars rejected with all errors listed; URLs `https://evil.example`, `file:///c:/x`, `javascript:alert(1)`, `http://u:p@localhost/` rejected; loopback allowed by default, other origins only when listed; `covers` ids must look like `AC\d+`; old board JSON without `Browser` loads with `Browser == null`.
- [ ] **Step 2:** Run `dotnet run --project tests/unit/Browser.Tests` - Expected: FAIL (types missing).
- [ ] **Step 3:** Implement the types; strict System.Text.Json, size cap 100 KB, text redacted with `Redaction`.
- [ ] **Step 4:** Run - Expected: ALL PASSED. Commit.

### Task 2: Browser runner (Playwright) and installer

**Files:** Modify `AIOrchestrator.csproj` (`Microsoft.Playwright`); Create `BrowserRunner.cs`, `BrowserInstall.cs`; Test `tests/unit/Browser.Tests`.

**Interfaces:**
- Consumes: Task 1 types.
- Produces: `interface IBrowserDriver { Task<BrowserRunResult> RunAsync(BrowserSpec, BrowserSettings, Action<BrowserProgress>, CancellationToken) }`; `BrowserRunResult(Outcome, Viewports[], Findings[], Screenshots[], Infra?)`; `BrowserOutcome { Passed, Failed, Infrastructure }`; `InfraKind { NotInstalled, LaunchFailed, BrowserTimeout, TargetUnreachable }`; `BrowserInstall.Status() / InstallAsync()` (sets `PLAYWRIGHT_BROWSERS_PATH`, calls `Microsoft.Playwright.Program.Main(["install","chromium"])`, never on its own).
- `AppHost`: starts the configured start command (cwd = workspace, inside `ProcessJob`), polls base URL + ready path, stops it; failure to start = `TargetUnreachable`.

- [ ] **Step 1:** Failing tests with a **fake driver**: classification (assertion/overflow/console/broken image = Failed; missing browser, launch exception, driver timeout = Infrastructure with the right `InfraKind`); findings are redacted and cut; an infrastructure result never contains `Passed` viewports.
- [ ] **Step 2:** Failing integration test against an in-process `HttpListener` page (overflowing 600 px element, broken `<img>`, `console.error`, link without name, a link to another origin): expected findings per viewport; test prints `SKIPPED (Chromium not installed)` and passes when `BrowserInstall.Status()` is Missing.
- [ ] **Step 3:** Implement `PlaywrightDriver`: new context per viewport (no storage/permissions/downloads, `ServiceWorkers = Block`), `RouteAsync("**/*")` aborts non-allowed origins and records them, listeners for console/pageerror/requestfailed/response>=400, DOM probes via `EvaluateAsync` (overflow: `scrollWidth > clientWidth + 1`; images: `complete && naturalWidth == 0`; nav links with empty accessible name), step timeouts, overall `CancelAfter`, browser closed in `finally`, kill on expiry.
- [ ] **Step 4:** Run `dotnet run --project tests/unit/Browser.Tests` - Expected: ALL PASSED (integration section passes or is skipped with the reason). Commit.

### Task 3: Evidence store

**Files:** Create `BrowserEvidence.cs`; Test `tests/unit/Browser.Tests`.

**Interfaces:** `BrowserEvidence(path, workspace)`: `Record(taskId, spec, result) -> BrowserRecord` (id `BE1..`, per-viewport verdict, findings, screenshot file names, fingerprint of the task files via the `TestEvidence` helper); `Holds(record) -> (bool, why)`; `Passing(taskId, acId) -> BrowserRecord?`; `Screenshot(id, file) -> byte[]?` (ids validated, 1.5 MB cap). Stored beside `ws-*.evidence.json`; atomic, redacted, capped (200 records / 100 screenshots, oldest removed), damaged file ignored and never overwritten.

- [ ] **Step 1:** Failing tests: round trip; caps; changed task file -> `Holds` false with reason; infrastructure results are stored but never `Passing`; damaged file ignored; path traversal in screenshot name refused.
- [ ] **Step 2-4:** Implement, run, commit (same command as Task 1).

### Task 4: Pipeline integration (Reviewer, ContextBuilder, Memory, AC rules, interventions)

**Files:** Modify `TaskRunner.cs` (browser step between Developer and Reviewer when `Browser.Enabled`), `ContextBuilder.cs` (Developer: one line telling how to request a check; Reviewer: keep-item "Browser evidence"), `Contracts.cs` (review validation rule only), `ProjectMemory.cs` (+ store), `Interventions.cs` (request kind `BrowserInfrastructure`), `Changes.cs`/`ProjectDirector.cs` (Blockers: browser-covered AC without passing record), `Approval.cs` (Accept path). Tests: `tests/unit/Waterfall.Tests`, `Approval.Tests`, `ContextBuilder.Tests`, `Browser.Tests` (fake driver).

**Interfaces:** Consumes Tasks 1-3. Produces `BrowserStep.RunAsync(task, board, settings, driver, evidence, progress, ct) -> BrowserStepResult(Pass, DefectFeedback?, InfraRequest?)`.

- [ ] **Step 1:** Failing scenarios (fake driver, no agent AI): defect -> Developer gets the findings as feedback once per round, counted by `ProgressTracker`; pass -> Reviewer context contains `BE1 passed (3 viewports)` and approval verifies AC with a Verified memory entry; infrastructure -> **zero** further Developer runs, one intervention, task waiting, dependents wait, independent task completes, AC unverified, project cannot end Verified; Retry re-runs only the browser step; Accept-without-browser yields `Accepted` standing; reviewer approval of a browser-covered AC with no passing record is a mismatch; disabled settings or missing spec = today's behaviour byte for byte.
- [ ] **Step 2-4:** Implement; run `Waterfall.Tests`, `Approval.Tests`, `ContextBuilder.Tests`, `Change.Tests`, `Browser.Tests`. Commit.

### Task 5: Settings UI, Dashboard and docs

**Files:** Create `Components/Pages/Home.Browser.cs`, `Components/Dashboard/DashBrowser.razor`; Modify `Home.razor` (project panel section **Browser Testing**: status, Install browser, enable, origins, start command, ready path, viewports, timeout, "Check now"), `Dashboard.cs`/`DashInspect.razor` (live activity chip, inspector Browser section, screenshot as data URI on selection), `wwwroot/app.css`, `README.md`, `docs/RELEASE.md`, `tests/e2e/CATALOG.md`; Test `tests/unit/Dashboard.Tests` (model rows), `tests/e2e/e2e52.mjs` (settings save + validation, fake-driver run showing activity and evidence; real-Chromium section skipped when not installed).

- [ ] **Step 1:** Failing Dashboard.Tests (browser rows, live activity, infra vs defect labels, screenshot reference) and e2e52 sections.
- [ ] **Step 2-4:** Implement; run `Dashboard.Tests`, then `.\tests\e2e\run-e2e.ps1 -Test e52` (+ e48/e51 only if the panels they touch changed). Commit. **No full regression** unless asked.

## Out of scope (YAGNI)

MCP browser server, Firefox/WebKit, visual diffing, auth/cart/checkout recipes (the spec format already supports them; recipes come with those tasks), cross-run video/trace, parallel browsers.

## Verification still needed after implementation

One real run: install Chromium, a real web project, defect cycle and an induced infrastructure failure (rename the browser folder); security review of origin blocking and the start-command setting.

## Implementation notes (2026-12-07)

All tasks are implemented on `feature/browser-testing`. Tests run: `Browser.Tests` (incl. real Chromium), `Alerts.Tests`, `Waterfall.Tests`, `Dashboard.Tests`, and the directly affected suites `Approval`, `Change`, `TaskBoard`, `ContextBuilder`, `Contracts`, `Checkpoints`, `ProjectMemory`, `TaskRunner`, `UsageBudget`; e2e `e2e52` (new) and `e2e51` (dashboard). The full ~40 min e2e regression was deliberately not run. Not merged, not pushed.

Manual checks still open: Notifications "Send a test" (Windows toast, ntfy), "Install browser" and "Check now" in a real project, one real run where a Developer writes a spec.
