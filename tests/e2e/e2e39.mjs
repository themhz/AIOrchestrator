// The autonomous development team ("Start Project"), with REAL Git and the fake Codex: team selection, Architect -> Project Manager -> tasks in parallel worktrees -> final review (read-only) -> Completed, the explicit approval before anything goes into the user's branch, Stop / Continue without repeating work, the budget gate between phases, and that nothing is pushed or run as a hook. No AI requests.
const target = await (await fetch("http://localhost:9333/json")).json();
const ws = new WebSocket(target.find(t => t.type === "page").webSocketDebuggerUrl);
await new Promise(r => (ws.onopen = r));
let id = 0; const pending = new Map();
ws.onmessage = m => { const d = JSON.parse(m.data); pending.get(d.id)?.(d); };
const send = (method, params = {}) => new Promise(r => { const i = ++id; pending.set(i, r); ws.send(JSON.stringify({ id: i, method, params })); });
const ev = async expr => { const r = (await send("Runtime.evaluate", { expression: expr, returnByValue: true, awaitPromise: true })).result; if (r.exceptionDetails) throw new Error(JSON.stringify(r.exceptionDetails)); return r.result.value; };
const sleep = ms => new Promise(r => setTimeout(r, ms));
const q = s => JSON.stringify(s);
const center = sel => ev(`(()=>{const e=document.querySelector(${q(sel)}); if(!e) return null; const r=e.getBoundingClientRect();return {x:r.left+r.width/2,y:r.top+r.height/2}})()`);
const mouse = (type, x, y, clickCount = 1) => send("Input.dispatchMouseEvent", { type, x, y, button: "left", clickCount, buttons: type === "mouseReleased" ? 0 : 1 });
const clickAt = async (x, y) => { await mouse("mouseMoved", x, y); await mouse("mousePressed", x, y); await mouse("mouseReleased", x, y); await sleep(400); };
const click = async sel => { const c = await center(sel); if (!c) throw new Error("nothing to click: " + sel); await clickAt(c.x, c.y); };
const type = async (sel, text) => { await ev(`(()=>{const e=document.querySelector(${q(sel)});e.value=${q(text)};e.dispatchEvent(new Event('input',{bubbles:true}))})()`); await sleep(300); };
const pick = async (sel, value) => { await ev(`(()=>{const e=document.querySelector(${q(sel)});e.value=${q(value)};e.dispatchEvent(new Event('change',{bubbles:true}))})()`); await sleep(450); };
const check = (label, cond, extra) => { console.log((cond ? "PASS" : "FAIL") + "  " + label + (extra ? "  " + extra : "")); if (!cond) process.exitCode = 1; };
const txt = sel => ev(`document.querySelector(${q(sel)})?.innerText ?? null`);
const disabled = sel => ev(`document.querySelector(${q(sel)})?.disabled ?? null`);
const exists = sel => ev(`!!document.querySelector(${q(sel)})`);

import fs from "node:fs";
import path from "node:path";
import { execFileSync } from "node:child_process";
const E = process.env;
const LOG = E.STUBLOG, WDIR = E.AIORCHESTRATOR_WORKFLOWS, HDIR = E.AIORCHESTRATOR_HISTORY, TDIR = E.AIORCHESTRATOR_TASKS, PMFILE = E.STUBPMFILE, WS = E.AIORCHESTRATOR_WSROOT, EXECLOG = E.STUBEXECLOG,
  TRUST = E.STUBTRUSTFILE, CFGMODE = E.STUBCONFIGMODEFILE, USERCFG = E.STUBCONFIGFILE;
const names = () => (fs.existsSync(LOG) ? fs.readFileSync(LOG, "utf8") : "").split("===CALL===").slice(1).map(s => s.replace(/^\r?\n/, "").split(/\r?\n/)[0].trim());
const calls = () => (fs.existsSync(LOG) ? fs.readFileSync(LOG, "utf8") : "").split("===CALL===").slice(1).map(s => s.replace(/^\r?\n/, ""));
const execs = () => (fs.existsSync(EXECLOG) ? fs.readFileSync(EXECLOG, "utf8") : "").split(String.fromCharCode(10)).filter(Boolean).map(l => JSON.parse(l));
const cdOf = x => x.argv[x.argv.indexOf("--cd") + 1];
const sandboxOf = x => x.argv[x.argv.indexOf("--sandbox") + 1];
const git = (cwd, ...args) => { try { return execFileSync("git", args, { cwd, encoding: "utf8", stdio: ["ignore", "pipe", "pipe"] }).trim(); } catch (e) { return "ERR:" + (e.stderr ?? e.message); } };
const fresh = async () => { await send("Page.navigate", { url: "http://localhost:5199/" }); await sleep(3500); };
const loadFile = async name => { await click(".wfbar .wf-load-btn"); await sleep(500); const pt = await ev(`(()=>{const r=[...document.querySelectorAll('.wf-row')].find(r=>r.querySelector('.wf-row-name').innerText===${q(name)});const b=r?.querySelector('.wf-load');if(!b)return null;const x=b.getBoundingClientRect();return{x:x.left+x.width/2,y:x.top+x.height/2}})()`); if (!pt) throw new Error("not listed: " + name); await clickAt(pt.x, pt.y); await sleep(800); if (await ev(`!!document.querySelector(".wf-confirm")`)) { await click(".wf-confirm"); await sleep(700); } };
const records = () => fs.readdirSync(HDIR).filter(f => f.endsWith(".json")).sort().map(f => JSON.parse(fs.readFileSync(path.join(HDIR, f), "utf8")));
const boardOf = wf => { const d = path.join(TDIR, wf); return JSON.parse(fs.readFileSync(path.join(d, fs.readdirSync(d).find(f => f.endsWith(".json"))), "utf8")); };
const idle = async (seconds = 240) => { for (let i = 0; i < seconds * 5; i++) { await sleep(200); if (!(await exists(".proj-running")) && (await disabled(".proj-stop")) === true) { await sleep(400); return true; } } return false; };
const waitFor = async (cond, seconds = 120) => { for (let i = 0; i < seconds * 5; i++) { if (await cond()) return true; await sleep(200); } return false; };
const status = () => txt(".proj-status-text");
const phases = () => ev(`JSON.stringify([...document.querySelectorAll('.proj-phase')].map(p=>p.innerText+':'+p.dataset.state))`).then(JSON.parse);
const editAgent = async (n, instr) => { await click(`#node-${n} button.settings`); await sleep(600); await type(".form-panel textarea", instr); await click(".form-panel button:not(.secondary)"); await sleep(400); };

// ---- repositories (real Git; hooks that would leave a marker if Git ever ran them) and workflows
const MARK = path.join(WS, "proj-hook-marker.txt");
const mkRepo = name => {
  const dir = path.join(WS, name);
  fs.rmSync(dir, { recursive: true, force: true }); fs.rmSync(dir + ".aio-worktrees", { recursive: true, force: true });
  fs.mkdirSync(path.join(dir, "src"), { recursive: true });
  git(dir, "init", "-b", "main"); git(dir, "config", "user.name", "Test"); git(dir, "config", "user.email", "t@example.com");
  fs.writeFileSync(path.join(dir, "README.md"), "hello\n"); fs.writeFileSync(path.join(dir, "src", "app.txt"), "line1\nline2\n");
  git(dir, "add", "-A"); git(dir, "commit", "-m", "first");
  for (const hook of ["pre-commit", "commit-msg", "pre-merge-commit", "post-merge", "post-checkout"]) fs.writeFileSync(path.join(dir, ".git", "hooks", hook), `#!/bin/sh\necho ran >> "${MARK.replace(/\\/g, "/")}"\nexit 0\n`);
  return dir;
};
fs.rmSync(MARK, { force: true });
const REPO = mkRepo("proj-main"), REPO2 = mkRepo("proj-stop"), REPO3 = mkRepo("proj-budget");
const mainState = repo => [git(repo, "rev-parse", "HEAD"), git(repo, "symbolic-ref", "--short", "HEAD"), git(repo, "status", "--porcelain"), fs.readFileSync(path.join(repo, "src", "app.txt"), "utf8")].join("|");
const Rq = { id: "requirements", type: "requirements", x: 40, y: 100, slot: 0 };
const U = "STUBUSAGE 400000 0 0";
const dev = (n, i, name, file, hang = "") => ({ id: "agent-" + n, type: "agent", x: 40 + 420 * (i % 3), y: 760, slot: i + 2, name, instructions: devText(name, file, hang), sandbox: "workspace-write" });
const devText = (name, file, hang = "") => `${name.toUpperCase()}\nSTUBFINAL implemented ${file}\nSTUBWRITE ${file} ${file.replace(".txt", "")}-content\n${hang}`;
const nodes = (hang = "", usage = "") => [Rq,
  { id: "agent-1", type: "agent", x: 460, y: 100, slot: 1, name: "Architect", instructions: `ARCH\nSTUBFINAL PLAN: a model, a view and a wiring step\n${usage}`, sandbox: "workspace-write" },
  dev(2, 0, "DevA", "a.txt", hang), dev(4, 1, "DevB", "b.txt", hang), dev(5, 2, "DevC", "c.txt", hang),
  { id: "agent-3", type: "agent", x: 880, y: 100, slot: 7, name: "Reviewer", instructions: 'REV\nSTUBFINAL {"approved": true}', sandbox: "workspace-write" },
  { id: "agent-6", type: "agent", x: 1300, y: 760, slot: 8, name: "Reader", instructions: "READER\nSTUBFINAL ok" }];   // read-only: not a useful Developer
const wf = (name, workspace, ns) => fs.writeFileSync(path.join(WDIR, name + ".json"), JSON.stringify({ version: 1, requirements: "build a small project", workspace, nodes: ns, connections: [] }));
fs.mkdirSync(WDIR, { recursive: true });
wf("proj-main", REPO, nodes()); wf("proj-stop", REPO2, nodes("STUBHANG 60")); wf("proj-budget", REPO3, nodes("", U));
fs.writeFileSync(PMFILE, JSON.stringify({ tasks: [
  { key: "a", title: "Build the model", description: "d", priority: "High", acceptanceCriteria: ["it works"], dependsOn: [], agent: "agent-2" },
  { key: "b", title: "Build the view", description: "d", priority: "Medium", acceptanceCriteria: ["it works"], dependsOn: [], agent: "agent-4" },
  { key: "c", title: "Wire model and view", description: "d", priority: "Medium", acceptanceCriteria: ["it works"], dependsOn: ["a", "b"], agent: "agent-5" }] }));
const scenario = async name => {
  fs.writeFileSync(TRUST, "[]"); fs.writeFileSync(CFGMODE, "");
  fs.writeFileSync(USERCFG, JSON.stringify({ approval_policy: "on-request", sandbox_mode: "workspace-write", model: "gpt-6.2-sol", model_reasoning_effort: "high", service_tier: "default" }));
  fs.rmSync(LOG, { force: true }); fs.rmSync(EXECLOG, { force: true });
  await fresh(); await loadFile(name);
  await click(".proj-open"); await sleep(1500);
};
// (these are the tests of the parallel worktree projects; every plan waits for the person's approval first)
const approve = async () => { if (await waitFor(async () => (await exists(".proj-approve-plan")) && (await disabled(".proj-approve-plan")) === false, 120)) { await click(".proj-approve-plan"); await sleep(600); return true; } return false; };
const team = async () => { await pick(".proj-mode", "Parallel"); await pick(".proj-architect", "agent-1"); await pick(".proj-reviewer", "agent-3"); for (const d of ["agent-2", "agent-4", "agent-5"]) await click(`.proj-dev-check[data-agent="${d}"]`); await sleep(300); };

await send("Page.enable");
await send("Emulation.setDeviceMetricsOverride", { width: 1500, height: 1700, deviceScaleFactor: 1, mobile: false });
const BEFORE = mainState(REPO);

console.log("-- 1: choosing the team");
await scenario("proj-main");
check("the Project button opens the panel: Start is disabled and says what is missing", (await exists(".project-panel")) && (await disabled(".proj-start")) === true && /Choose the Architect/.test((await txt(".proj-hint")) ?? ""), JSON.stringify([await exists(".project-panel"), await disabled(".proj-start"), await txt(".proj-hint")]));
check("every agent of the workflow can be chosen (Architect, Reviewer, Developers)", JSON.stringify(await ev(`[...document.querySelectorAll('.proj-architect option')].map(o=>o.value)`)) === JSON.stringify(["", "agent-1", "agent-2", "agent-4", "agent-5", "agent-3", "agent-6"]) && (await ev(`document.querySelectorAll('.proj-dev-check').length`)) === 6);
await pick(".proj-mode", "Parallel");
await pick(".proj-architect", "agent-1"); await pick(".proj-reviewer", "agent-3");
await click('.proj-dev-check[data-agent="agent-1"]');
check("the same agent in two roles is refused with a reason", /different agents/.test((await txt(".proj-team-hint")) ?? "") && (await disabled(".proj-start")) === true, await txt(".proj-team-hint"));
await click('.proj-dev-check[data-agent="agent-1"]');
await click('.proj-dev-check[data-agent="agent-6"]');
check("a read-only Developer is flagged: it cannot change files", /Reader is read-only/.test((await txt(".proj-readonly-hint")) ?? ""), await txt(".proj-readonly-hint"));
await click('.proj-dev-check[data-agent="agent-6"]');
for (const d of ["agent-2", "agent-4", "agent-5"]) await click(`.proj-dev-check[data-agent="${d}"]`);
await sleep(400);
check("a complete, valid team enables Start Project and is saved with the board", (await disabled(".proj-start")) === false && boardOf("proj-main").project.architectId === "agent-1" && boardOf("proj-main").project.developerIds.join() === "agent-2,agent-4,agent-5" && boardOf("proj-main").reviewerAgentId === "agent-3");
check("Retry / Continue, Pause, Resume and Stop are not available before a project runs", (await disabled(".proj-continue")) === true && (await disabled(".proj-pause")) === true && (await disabled(".proj-stop")) === true);
check("the Git repository was recognised (Start would be blocked otherwise)", (await txt(".proj-hint")) === null);

console.log("-- 2: one click runs the whole project");
fs.rmSync(LOG, { force: true }); fs.rmSync(EXECLOG, { force: true });
await click(".proj-start");
check("the project started: Running, with the phases shown", await waitFor(async () => (await status()) === "Running", 30));
check("the plan waits for the approval: nothing was built yet", await waitFor(() => exists(".proj-plan-approval"), 60) && !names().some(n => n.startsWith("DEV")) && (await status()) === "Awaiting your approval");
await approve();
check("while it runs, Start is disabled (no duplicate execution) and Pause / Stop are available", (await disabled(".proj-start")) === true && (await disabled(".proj-stop")) === false && (await disabled(".proj-pause")) === false);
check("the activity line shows the current phase and what the agent is doing", /working|Project/.test((await txt(".proj-running")) ?? ""), await txt(".proj-running"));
check("the project finished", await idle(240));
check("the project is Completed (all tasks done and the final review succeeded)", (await status()) === "Completed" && boardOf("proj-main").project.status === "Completed" && boardOf("proj-main").project.phase === "Done", await status());
const ph = await phases();
check("the phase tracker: every phase done, and the approval is what is left", ph.slice(0, 5).every(p => p.endsWith(":done")) && ph[5] === "Your approval:current", JSON.stringify(ph));
check("the task progress: 3 of 3 completed", /Tasks: 3 of 3 completed/.test(await txt(".proj-progress-text")), await txt(".proj-progress-text"));
const order = names();
check("the order: the Architect, the Project Manager, three implementations and reviews, then the final review", order[0] === "ARCH" && order[1] === "Project Manager" && order.filter(n => n.startsWith("DEV")).length === 3 && order.filter(n => n === "REV").length === 4 && order.at(-1) === "REV" && order.filter(n => n === "ARCH").length === 1, order.join(" "));
const ex = execs();
const archExec = ex.find(x => x.agent === "ARCH"), pmExec = ex.find(x => x.agent === "Project Manager"), finalExec = ex.filter(x => x.agent === "REV").at(-1);
check("the Architect ran READ-ONLY (its node is workspace-write) in the workspace", sandboxOf(archExec) === "read-only" && cdOf(archExec).toLowerCase() === REPO.toLowerCase(), JSON.stringify(archExec.argv));
check("the Project Manager ran read-only too", sandboxOf(pmExec) === "read-only");
check("the implementers ran in worktrees with workspace-write", ex.filter(x => x.agent.startsWith("DEV")).length === 3 && ex.filter(x => x.agent.startsWith("DEV")).every(x => sandboxOf(x) === "workspace-write" && cdOf(x).includes(".aio-worktrees") && !cdOf(x).toLowerCase().endsWith("integration")));
check("the final review ran READ-ONLY inside the integration worktree", sandboxOf(finalExec) === "read-only" && cdOf(finalExec).endsWith("integration"), JSON.stringify(finalExec.argv));
const finalPrompt = calls().filter(c => c.startsWith("REV")).at(-1);
check("the final reviewer got the original requirements, the tasks and what changed", finalPrompt.includes("Final review of the integrated application") && finalPrompt.includes("build a small project") && finalPrompt.includes("- task-3: Wire model and view") && finalPrompt.includes("a.txt"));
const b = boardOf("proj-main");
check("three tasks, assigned to Developers only, all Completed and merged", b.tasks.length === 3 && b.tasks.every(t => ["agent-2", "agent-4", "agent-5"].includes(t.assignedAgentId) && t.state === "Completed" && t.integration === "Merged"));
check("the integration branch has the work of every task", ["a.txt", "b.txt", "c.txt"].every(f => fs.existsSync(path.join(b.integrationPath, f))));
check("THE USER'S BRANCH IS UNTOUCHED: nothing was integrated without an approval", mainState(REPO) === BEFORE && !fs.existsSync(path.join(REPO, "a.txt")));
check("the usage and the estimated cost are shown, and so is the budget", (await exists(".proj-usage")) && /Input/.test((await txt(".proj-usage")) ?? "") && /Estimated cost/.test((await txt(".proj-usage")) ?? "") && (await exists(".project-panel .budget-input")), JSON.stringify([await exists(".proj-usage"), await txt(".proj-usage")]));
const rec = records().find(r => r.workflow === "proj-main");
check("ONE history record holds every phase, in order, with the usage", !!rec && rec.status === "Completed" && records().filter(r => r.workflow === "proj-main").length === 1 && rec.steps[0].taskPhase === "architect" && rec.steps[1].taskPhase === "plan" && rec.steps.at(-1).taskPhase === "final-review" && rec.steps.filter(s => s.type === "integration").length === 3 && rec.usage !== undefined, JSON.stringify(rec?.steps.map(s => s.taskPhase ?? s.type)));
check("no Git hook ran", !fs.existsSync(MARK));

console.log("-- 3: the explicit approval before anything goes into the user's branch");
await waitFor(() => exists(".proj-preview"), 30);   // the merge preview is read after the run ends (git diff): wait for it, do not race it
check("the panel says the project waits for the user's approval and shows what would be merged", /waits for your approval/.test((await txt(".proj-await")) ?? "") && /commit\(s\) from aio\/.* would be merged into main/.test((await txt(".proj-preview")) ?? "") && /a\.txt/.test(await txt(".proj-preview")), JSON.stringify([await txt(".proj-preview"), await txt(".proj-approval"), await txt(".proj-preview-error")]));
check("the preview also lists the changed files and the full diff of the exact commit (nothing security-sensitive here, so no warning and no extra confirmation)",
      /a\.txt/.test(await ev(`document.querySelector('.proj-files')?.textContent ?? ''`)) && /diff --git a\/a\.txt/.test(await ev(`document.querySelector('.proj-diff')?.textContent ?? ''`)) && !(await exists(".proj-sensitive")) && /of commit [0-9a-f]{8}/.test(await ev(`document.querySelector('.proj-diff-box summary')?.textContent ?? ''`)));
check("Start is disabled for a completed project (it cannot run twice)", (await disabled(".proj-start")) === true && /approve its integration/.test((await txt(".proj-hint")) ?? ""));
await click(".proj-approve");
check("one click only asks for confirmation (and says what exactly will happen); the workspace is still untouched", (await exists(".proj-confirm-text")) && /nothing is pushed/.test(await txt(".proj-confirm-text")) && mainState(REPO) === BEFORE);
await click(".proj-approve-cancel");
check("Cancel changes nothing", !(await exists(".proj-confirm-text")) && mainState(REPO) === BEFORE);
fs.writeFileSync(path.join(REPO, "mine.txt"), "my own uncommitted work");
await click(".proj-approve"); await click(".proj-approve-confirm"); await sleep(1500);
check("with uncommitted work of the user the approval is refused and nothing is touched", /uncommitted/.test((await txt(".proj-notice")) ?? "") && fs.readFileSync(path.join(REPO, "mine.txt"), "utf8") === "my own uncommitted work" && !fs.existsSync(path.join(REPO, "a.txt")) && git(REPO, "rev-parse", "HEAD") === BEFORE.split("|")[0], await txt(".proj-notice"));
fs.rmSync(path.join(REPO, "mine.txt"));
await click(".proj-approve"); await click(".proj-approve-confirm"); await sleep(2000);
check("after the explicit approval the integration branch is merged into the user's branch", /Integrated into main/.test((await txt(".proj-integrated")) ?? "") && ["a.txt", "b.txt", "c.txt"].every(f => fs.existsSync(path.join(REPO, f))) && git(REPO, "symbolic-ref", "--short", "HEAD") === "main", await txt(".proj-integrated"));
check("as a merge commit (two parents) with the project's work; the workspace is clean", git(REPO, "log", "-1", "--format=%P").split(" ").length === 2 && git(REPO, "status", "--porcelain") === "" && boardOf("proj-main").project.integratedCommit === git(REPO, "rev-parse", "HEAD"));
check("nothing was pushed: there is no remote, and no push is ever made", git(REPO, "remote") === "");
check("no Git hook ran, not even in the user's branch", !fs.existsSync(MARK));
check("the approval button is gone: it can only be approved once; the approval is in the history", !(await exists(".proj-approve")) && records().find(r => r.workflow === "proj-main").steps.some(s => s.taskPhase === "approve"));
check("the approval step of the tracker is done", (await phases())[5] === "Your approval:done");
await click(".proj-reset"); await click(".proj-reset-confirm"); await sleep(500);
check("Reset: no project any more, the team and the tasks stay, Start is possible again", (await status()) === "Idle" && boardOf("proj-main").project.status === "Idle" && boardOf("proj-main").tasks.length === 3 && (await disabled(".proj-start")) === false);

console.log("-- 4: Stop and Continue do not repeat what is done");
await scenario("proj-stop");
await team();
check("the team is chosen", (await disabled(".proj-start")) === false);
await click(".proj-start");
await approve();
check("the tasks started (the Developers hang)", await waitFor(async () => (await ev(`document.querySelector('.proj-phase-execution')?.dataset.state`)) === "current" && names().filter(n => n.startsWith("DEV")).length >= 2, 90));
await click(".proj-stop");
check("Stop ended the run", await idle(60));
check("the project is Stopped in the Tasks phase, with its plan and tasks", (await status()) === "Stopped" && (await phases())[3] === "Tasks:stopped" && boardOf("proj-stop").project.plan?.includes("PLAN") && boardOf("proj-stop").tasks.every(t => t.state === "Pending") && (await disabled(".proj-continue")) === false, JSON.stringify([await status(), await phases(), boardOf("proj-stop").project, boardOf("proj-stop").tasks.map(t => t.state)]).slice(0, 700));
check("Retry / Continue is offered; Start is not (no duplicate execution)", (await disabled(".proj-start")) === true && (await disabled(".proj-continue")) === false);
const archBefore = names().filter(n => n === "ARCH").length, pmBefore = names().filter(n => n === "Project Manager").length;
await click(".proj-close"); await sleep(300);
await editAgent("agent-2", devText("DevA", "a.txt")); await editAgent("agent-4", devText("DevB", "b.txt")); await editAgent("agent-5", devText("DevC", "c.txt"));
await click(".proj-open"); await sleep(1200);
await click(".proj-continue");
check("Continue ran the rest", await waitFor(async () => (await status()) === "Running", 30) && await idle(240));
check("the project is Completed", (await status()) === "Completed", await status());
check("the Architect and the Project Manager were NOT asked again", names().filter(n => n === "ARCH").length === archBefore && archBefore === 1 && names().filter(n => n === "Project Manager").length === pmBefore && pmBefore === 1, names().join(" "));
check("one history record, and the final review ran once", records().filter(r => r.workflow === "proj-stop").length === 1 && names().filter(n => n === "REV").length === 4);

console.log("-- 5: the budget pauses the project between the phases");
await scenario("proj-budget");
await team();
await pick(".project-panel .budget-input", "10");
await click(".proj-start");
check("it paused by the budget after the Architect (20 credits against a budget of 10)", await waitFor(async () => /Paused by the budget/.test((await txt(".proj-running")) ?? ""), 60), await txt(".proj-running"));
check("the Project Manager did not start", names().join(" ") === "ARCH" && (await phases())[0] === "Architect:done");
check("the project panel shows consumed and remaining credits and that scheduling is paused", /Consumed 20\.00 credits/.test((await txt(".project-panel .budget-consumed")) ?? "") && /Over the budget by 10\.00/.test((await txt(".project-panel .budget-remaining")) ?? ""));
check("Resume is disabled until the budget is raised", (await disabled(".proj-resume")) === true);
await pick(".project-panel .budget-input", "1000");
check("then it is enabled", (await disabled(".proj-resume")) === false);
await click(".proj-resume");
await approve();
check("the project went on to the end", await waitFor(async () => (await status()) === "Completed", 240) && await idle(60));
check("the Architect was not run again; the other agents ran after the resume", names().filter(n => n === "ARCH").length === 1 && names().includes("Project Manager") && names().at(-1) === "REV", names().join(" "));
check("the cost of all phases is on the budget: the Architect's 20 credits at least", parseFloat(((await txt(".project-panel .budget-consumed b")) ?? "0").replace(",", "")) >= 20);
const rec3 = records().find(r => r.workflow === "proj-budget");
check("the history record keeps the budget and the pause", rec3.budget?.initialCredits === 10 && rec3.budget?.credits === 1000 && rec3.budget?.paused === 1, JSON.stringify(rec3?.budget));
check("nothing reached the user's branch, and no hook ran", git(REPO3, "log", "--oneline").split("\n").length === 1 && !fs.existsSync(MARK));
ws.close();
