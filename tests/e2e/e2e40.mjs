// Token economy of autonomous projects (Economy and Quality profiles), with REAL Git and the fake Codex: reasoning effort per role and complexity (from the model set on the agents), no review-only tasks, simple tasks reviewed by the final review in Economy (with their acceptance criteria), concise prompts, and tokens / estimated cost per phase and per task. No AI requests.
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


// ---- repositories and workflows: every agent has the model gpt-6.2-sol (the stub offers low, medium, high, xhigh) and no effort of its own
const mkRepo = name => {
  const dir = path.join(WS, name);
  fs.rmSync(dir, { recursive: true, force: true }); fs.rmSync(dir + ".aio-worktrees", { recursive: true, force: true });
  fs.mkdirSync(dir, { recursive: true });
  git(dir, "init", "-b", "main"); git(dir, "config", "user.name", "Test"); git(dir, "config", "user.email", "t@example.com");
  fs.writeFileSync(path.join(dir, "README.md"), "hello\n"); git(dir, "add", "-A"); git(dir, "commit", "-m", "first");
  return dir;
};
const U = "STUBUSAGE 400000 0 0";   // 20 credits per run on gpt-6.2-sol
const M = { model: "gpt-6.2-sol" };
const Rq = { id: "requirements", type: "requirements", x: 40, y: 100, slot: 0 };
const nodes = [Rq,
  { id: "agent-1", type: "agent", x: 460, y: 100, slot: 1, name: "Architect", instructions: `ARCH\nSTUBFINAL PLAN: config, sync engine, guide\n${U}`, ...M },
  { id: "agent-2", type: "agent", x: 40, y: 760, slot: 2, name: "DevA", instructions: `DEVA\nSTUBFINAL done\nSTUBWRITE a.txt alpha\n${U}`, sandbox: "workspace-write", ...M },
  { id: "agent-4", type: "agent", x: 460, y: 760, slot: 3, name: "DevB", instructions: `DEVB\nSTUBFINAL done\nSTUBWRITE b.txt bravo\n${U}`, sandbox: "workspace-write", ...M },
  { id: "agent-3", type: "agent", x: 880, y: 100, slot: 4, name: "Reviewer", instructions: `REV\nSTUBFINAL {"approved": true}\n${U}`, ...M }];
const REQ = "Build a small sync tool.\n\nCONFIG: a config file with the server address.\n\nSYNC: a sync engine that copies files both ways.\n\nGUIDE: a short user guide.";
const wf = (name, repo) => fs.writeFileSync(path.join(WDIR, name + ".json"), JSON.stringify({ version: 1, requirements: REQ, workspace: repo, nodes, connections: [] }));
fs.mkdirSync(WDIR, { recursive: true });
const R1 = mkRepo("prof-eco"), R2 = mkRepo("prof-quality");
wf("prof-eco", R1); wf("prof-quality", R2);
// the Project Manager's plan (with the complexity) - and a review-only task that must be left out
fs.writeFileSync(PMFILE, JSON.stringify({ tasks: [
  { key: "a", title: "Add the config file", description: "d", priority: "High", complexity: "simple", acceptanceCriteria: ["holds the server address"], dependsOn: [], agent: "agent-2" },
  { key: "b", title: "Build the sync engine", description: "d", priority: "High", complexity: "complex", acceptanceCriteria: ["copies both ways", "handles conflicts"], dependsOn: [], agent: "agent-4" },
  { key: "r", title: "Final code review", description: "check everything", priority: "Medium", complexity: "normal", acceptanceCriteria: ["all good"], dependsOn: ["a", "b"], agent: "agent-2" },
  { key: "c", title: "Write the user guide", description: "d", priority: "Low", complexity: "simple", acceptanceCriteria: ["explains the config", "explains the sync"], dependsOn: ["r"], agent: "agent-2" }] }));
fs.writeFileSync(PMFILE + ".usage", "400000 0 0");
const effortOf = x => { const pair = x?.argv.find(a => a.startsWith("model_reasoning_effort=")); return pair ? pair.split("=")[1] : null; };
const run = async (name, profile) => {
  fs.writeFileSync(TRUST, "[]"); fs.writeFileSync(CFGMODE, "");
  fs.writeFileSync(USERCFG, JSON.stringify({ approval_policy: "on-request", sandbox_mode: "workspace-write", model: "gpt-6.2-sol", model_reasoning_effort: "high", service_tier: "default" }));
  fs.rmSync(LOG, { force: true }); fs.rmSync(EXECLOG, { force: true });
  await fresh(); await loadFile(name);
  await click(".proj-open"); await sleep(1500);
  await pick(".proj-mode", "Parallel");   // (the tests of the parallel worktree projects)
  await pick(".proj-architect", "agent-1"); await pick(".proj-reviewer", "agent-3");
  for (const d of ["agent-2", "agent-4"]) await click(`.proj-dev-check[data-agent="${d}"]`);
  await pick(".proj-profile", profile);
  await click(".proj-start");
  await waitFor(async () => (await exists(".proj-approve-plan")) && (await disabled(".proj-approve-plan")) === false, 120); await click(".proj-approve-plan"); await sleep(600);   // the plan waits for the person's approval
  await waitFor(async () => (await status()) === "Running", 30);
  return idle(300);
};
const execsBy = name => execs().filter(x => x.agent === name);
const taskByTitle = (b, title) => b.tasks.find(t => t.title === title);

await send("Page.enable");
await send("Emulation.setDeviceMetricsOverride", { width: 1500, height: 1800, deviceScaleFactor: 1, mobile: false });

console.log("-- 1: Economy");
check("the project ran", await run("prof-eco", "Economy"));
check("it is Completed", (await status()) === "Completed", await status());
const b = boardOf("prof-eco");
check("the profile is saved with the project", b.project.profile === "Economy");
check("the review-only task was left out; the task after it now depends on what it depended on", b.tasks.length === 3 && !b.tasks.some(t => /review/i.test(t.title)) && taskByTitle(b, "Write the user guide").dependencies.slice().sort().join() === [taskByTitle(b, "Add the config file").id, taskByTitle(b, "Build the sync engine").id].sort().join(), JSON.stringify(b.tasks.map(t => [t.id, t.title, t.dependencies])));
check("the complexity from the Project Manager is on the tasks", taskByTitle(b, "Add the config file").complexity === "Simple" && taskByTitle(b, "Build the sync engine").complexity === "Complex");
check("the Architect ran with medium effort (the user's config says high)", effortOf(execsBy("ARCH")[0]) === "medium", JSON.stringify(execsBy("ARCH")[0]?.argv));
const devA = execsBy("DEVA"), devB = execsBy("DEVB");
check("simple tasks were implemented with low effort, the complex one with medium", devA.length === 2 && devA.every(x => effortOf(x) === "low") && devB.length === 1 && effortOf(devB[0]) === "medium", JSON.stringify([...devA, ...devB].map(effortOf)));
const revs = execsBy("REV");
check("only the complex task was reviewed on its own (low effort); the final review ran with medium, read-only", revs.length === 2 && effortOf(revs[0]) === "low" && effortOf(revs[1]) === "medium" && revs[1].argv.includes("read-only"), JSON.stringify(revs.map(x => [effortOf(x), x.argv[x.argv.indexOf("--sandbox") + 1]])));
check("the simple tasks are marked as reviewed by the final review", b.tasks.filter(t => t.reviewDeferred).map(t => t.title).sort().join("|") === "Add the config file|Write the user guide" && b.tasks.every(t => t.state === "Completed"));
const finalPrompt = calls().filter(c => c.startsWith("REV")).at(-1);
check("the final review checks every acceptance criterion of the tasks that were not reviewed on their own", finalPrompt.includes("NOT reviewed on their own") && ["holds the server address", "explains the config", "explains the sync"].every(c => finalPrompt.includes(c)) && finalPrompt.includes("Build a small sync tool."));
const devPrompt = calls().find(c => c.startsWith("DEVA"));
check("the task prompts ask for a short report and keep every acceptance criterion", devPrompt.includes("at most 80 words") && devPrompt.includes("- holds the server address"));
check("the Architect was asked for a concise plan", calls().find(c => c.startsWith("ARCH")).includes("at most 300 words"));
check("the Project Manager was told not to create review-only tasks", calls().find(c => c.startsWith("Project Manager")).includes("Do NOT create tasks that only review"));
const pc = b.project.phaseCosts;
check("tokens and cost are kept per phase: Architect 1, Project Manager 1, implementation 3, task reviews 1, final review 1 run", pc.architect?.runs === 1 && pc.plan?.runs === 1 && pc.implement?.runs === 3 && pc.review?.runs === 1 && pc["final-review"]?.runs === 1, JSON.stringify(pc));
check("each run is priced (20 credits): implementation 60, the project 140", Math.abs(pc.implement.credits - 60) < 0.01 && Math.abs(Object.values(pc).reduce((n, c) => n + c.credits, 0) - 140) < 0.01);
check("and per task: the complex task 40 (implementation + review), the simple ones 20", Math.abs(taskByTitle(b, "Build the sync engine").cost.credits - 40) < 0.01 && taskByTitle(b, "Build the sync engine").cost.runs === 2 && Math.abs(taskByTitle(b, "Add the config file").cost.credits - 20) < 0.01);
const rows = await ev(`JSON.stringify([...document.querySelectorAll('.proj-costs tbody tr')].map(r=>[...r.cells].map(c=>c.innerText)))`).then(JSON.parse);
check("the panel shows the table per phase, with the project total", rows.length === 6 && rows[0][0] === "Architect" && rows[2][0] === "Implementation" && rows[2][5] === "60.00" && rows[5][0] === "Project" && rows[5][5] === "140.00" && rows[5][6] === "$5.60", JSON.stringify(rows));
const taskRows = await ev(`JSON.stringify([...document.querySelectorAll('.proj-task-cost')].map(r=>[...r.cells].map(c=>c.innerText)))`).then(JSON.parse);
check("and per task, with the complexity and who reviewed it", taskRows.length === 3 && taskRows.some(r => r[0].includes("Add the config file (final review)") && r[1] === "simple" && r[5] === "20.00") && taskRows.some(r => r[0].includes("Build the sync engine") && r[1] === "complex" && r[2] === "2" && r[5] === "40.00"), JSON.stringify(taskRows));
await click(".proj-close"); await sleep(300); await click(".task-open"); await sleep(700);
const cost = await ev(`document.querySelector('.task-card[data-task="${taskByTitle(b, "Build the sync engine").id}"] .task-cost')?.innerText ?? ''`);
check("the Task Board card shows the task's tokens and estimated cost", /Tokens 800,000 in/.test(cost) && /≈ 40\.00 credits/.test(cost) && /2 run/.test(cost), cost);
check("and which tasks were reviewed by the final review", /Reviewed by the final review/.test(await ev(`document.querySelector('.task-card[data-task="${taskByTitle(b, "Add the config file").id}"]')?.innerText ?? ''`)));
await click(".task-close"); await sleep(300);

console.log("-- 2: Quality");
check("the project ran", await run("prof-quality", "Quality"));
check("it is Completed", (await status()) === "Completed");
const qb = boardOf("prof-quality");
check("every task was reviewed on its own (nothing deferred); the review-only task was still left out", qb.tasks.length === 3 && qb.tasks.every(t => !t.reviewDeferred) && execsBy("REV").length === 4);
check("the efforts: Architect high, simple tasks medium, the complex one high, reviews and final review high", effortOf(execsBy("ARCH")[0]) === "high" && execsBy("DEVA").every(x => effortOf(x) === "medium") && effortOf(execsBy("DEVB")[0]) === "high" && execsBy("REV").every(x => effortOf(x) === "high"), JSON.stringify(execs().map(x => [x.agent, effortOf(x)])));
check("Quality asks for a longer plan and reports than Economy", calls().find(c => c.startsWith("ARCH")).includes("at most 1200 words") && calls().find(c => c.startsWith("DEVA")).includes("at most 200 words"));
check("the Quality project cost more than the Economy one (more runs)", Object.values(qb.project.phaseCosts).reduce((n, c) => n + c.credits, 0) > 140);
check("every agent run kept the security overrides and the read-only Architect / final review", execs().every(x => x.argv.join(" ").includes("approval_policy") && !x.argv.join(" ").includes("danger-full-access")) && execsBy("ARCH").every(x => x.argv.includes("read-only")) && execsBy("REV").at(-1).argv.includes("read-only"));
check("nothing reached the user's branch in either project", git(R1, "log", "--oneline").split("\n").length === 1 && git(R2, "log", "--oneline").split("\n").length === 1);
fs.rmSync(PMFILE + ".usage", { force: true });
ws.close();
