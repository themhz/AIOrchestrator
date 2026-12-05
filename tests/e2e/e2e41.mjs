// Budget and usage across an ACTUAL restart of the application (fake Codex, real Git): a project is killed in the middle of its tasks, the app is started again, and the project is continued - with the same history record, its tokens, costs and budget limit restored, the interrupted run counted as UNKNOWN cost (not zero), nothing done twice and nothing counted twice. No AI requests.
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
import { execFileSync, spawn } from "node:child_process";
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


// ---- restarting the application (the runner started it; the suite kills it and starts it again with the same environment)
const listenerPid = () => { try { return execFileSync("powershell", ["-NoProfile", "-Command", "(Get-NetTCPConnection -LocalPort 5199 -State Listen -ErrorAction SilentlyContinue | Select-Object -First 1).OwningProcess"], { encoding: "utf8" }).trim(); } catch { return ""; } };
const killApp = async () => {
  const pid = listenerPid();
  if (pid) { try { execFileSync("taskkill", ["/PID", pid, "/F"], { stdio: "ignore" }); } catch { } }   // like a crash: ONLY the app's process, no shutdown; its Job Object takes the running agents with it
  for (let i = 0; i < 60 && listenerPid() !== ""; i++) await sleep(500);
  return pid !== "" && listenerPid() === "";
};
const startApp = async () => {
  spawn("dotnet", ["run", "-c", "Release", "--no-build", "--launch-profile", "http"], { cwd: E.AIO_APP_DIR, env: process.env, stdio: "ignore", windowsHide: true }).unref();   // the suite must be able to end while it runs
  for (let i = 0; i < 120; i++) { try { if ((await fetch("http://localhost:5199/auth")).ok) return true; } catch { } await sleep(500); }   // (the sign-in page needs no session; the same token keeps the browser's cookie valid)
  return false;
};

// ---- the project: DevB hangs, so the application is killed while it works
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
const devB = hang => `DEVB\nSTUBFINAL done\nSTUBWRITE b.txt bravo\n${U}${hang ? "\nSTUBHANG 600\nSTUBCHILD" : ""}`;   // (hanging, with a child process of its own)
const PIDS = E.STUBPIDFILE;
const alive = pid => { try { process.kill(pid, 0); return true; } catch { return false; } };
const pidsOf = agent => (fs.existsSync(PIDS) ? fs.readFileSync(PIDS, "utf8") : "").split("\n").filter(Boolean).map(l => JSON.parse(l)).filter(x => x.agent === agent).flatMap(x => [x.pid, x.ppid, x.child]).filter(Boolean);
const nodes = [{ id: "requirements", type: "requirements", x: 40, y: 100, slot: 0 },
  { id: "agent-1", type: "agent", x: 460, y: 100, slot: 1, name: "Architect", instructions: `ARCH\nSTUBFINAL PLAN: two files\n${U}`, ...M },
  { id: "agent-2", type: "agent", x: 40, y: 760, slot: 2, name: "DevA", instructions: `DEVA\nSTUBFINAL done\nSTUBWRITE a.txt alpha\n${U}`, sandbox: "workspace-write", ...M },
  { id: "agent-4", type: "agent", x: 460, y: 760, slot: 3, name: "DevB", instructions: devB(true), sandbox: "workspace-write", ...M },
  { id: "agent-3", type: "agent", x: 880, y: 100, slot: 4, name: "Reviewer", instructions: `REV\nSTUBFINAL {"approved": true}\n${U}`, ...M }];
const REPO = mkRepo("restart-repo");
fs.mkdirSync(WDIR, { recursive: true });
fs.writeFileSync(path.join(WDIR, "restart-flow.json"), JSON.stringify({ version: 1, requirements: "two files", workspace: REPO, nodes, connections: [] }));   // NO budget in the saved workflow
fs.writeFileSync(PMFILE, JSON.stringify({ tasks: [
  { key: "a", title: "Write file A", description: "d", priority: "High", complexity: "normal", acceptanceCriteria: ["a.txt exists"], dependsOn: [], agent: "agent-2" },
  { key: "b", title: "Write file B", description: "d", priority: "High", complexity: "normal", acceptanceCriteria: ["b.txt exists"], dependsOn: [], agent: "agent-4" }] }));
fs.writeFileSync(PMFILE + ".usage", "400000 0 0");
fs.writeFileSync(TRUST, "[]"); fs.writeFileSync(CFGMODE, "");
fs.writeFileSync(USERCFG, JSON.stringify({ approval_policy: "on-request", sandbox_mode: "workspace-write", model: "gpt-6.2-sol", model_reasoning_effort: "high", service_tier: "default" }));
fs.rmSync(LOG, { force: true }); fs.rmSync(EXECLOG, { force: true });
const recordsOf = () => records().filter(r => r.workflow === "restart-flow");
const board = () => boardOf("restart-flow");
const taskOf = title => board().tasks.find(t => t.title === title);
const consumedText = () => txt(".project-panel .budget-consumed b");

await send("Page.enable");
await send("Emulation.setDeviceMetricsOverride", { width: 1500, height: 1800, deviceScaleFactor: 1, mobile: false });
await fresh(); await loadFile("restart-flow");
await click(".proj-open"); await sleep(1500);
await pick(".proj-mode", "Parallel");   // (the tests of the parallel worktree projects)
await pick(".proj-architect", "agent-1"); await pick(".proj-reviewer", "agent-3");
for (const d of ["agent-2", "agent-4"]) await click(`.proj-dev-check[data-agent="${d}"]`);
await pick(".project-panel .budget-input", "500");   // a budget typed for this run only: the workflow is NOT saved with it

console.log("-- 1: the project runs, and the application is killed in the middle of the tasks");
await click(".proj-start");
await waitFor(async () => (await exists(".proj-approve-plan")) && (await disabled(".proj-approve-plan")) === false, 120); await click(".proj-approve-plan"); await sleep(600);   // the plan waits for the person's approval
check("DevA's task is merged and DevB is working", await waitFor(async () => { try { return taskOf("Write file A")?.state === "Completed" && names().includes("DEVB"); } catch { return false; } }, 180), JSON.stringify(board().tasks?.map(t => t.state)));
await sleep(1500);
const before = recordsOf();
check("while it runs, its history record is on disk as Running, with the run in progress", before.length === 1 && before[0].status === "Running" && before[0].running?.length === 1 && before[0].running[0].name === "DevB" && before[0].running[0].taskPhase === "implement", JSON.stringify(before.map(r => [r.status, r.running?.map(s => s.name)])));
const RECORD = before[0].id;
const usedBefore = before[0].budget.consumedCredits;
check("the record already holds the finished runs (Architect, Project Manager, DevA, its review) and the budget of 500 with what it used", before[0].steps.filter(s => s.type === "agent").length === 4 && before[0].budget.credits === 500 && Math.abs(usedBefore - 80) < 0.01, JSON.stringify(before[0].budget));
check("the board knows its execution", board().project.executionId === RECORD && board().project.status === "Running");
const callsBefore = names().length;
const devBPids = pidsOf("DEVB");
check("(DevB's agent is running: the fake Codex, its cmd.exe and a child process of its own are alive)", devBPids.length === 3 && devBPids.every(alive), JSON.stringify(devBPids));
check("the application was killed (no clean shutdown)", await killApp());
check("ONLY the app's process was killed, yet the agent it had started died with it (the app's Windows Job Object): the fake Codex, its cmd.exe and its child", await waitFor(async () => devBPids.every(p => !alive(p)), 15), JSON.stringify(devBPids.map(alive)));
check("the record still says Running, with DevB's run in progress: nothing was finished", recordsOf()[0].status === "Running" && recordsOf()[0].running?.length === 1);

console.log("-- 2: after the restart: the execution is restored");
check("the application started again", await startApp());
await fresh(); await loadFile("restart-flow");
await click(".proj-open"); await sleep(1800);
check("the project is Stopped (the application was closed while it ran)", (await status()) === "Stopped" && /application was closed/.test((await txt(".proj-message")) ?? ""), await txt(".proj-status"));
check("the budget limit of the execution is back (500), although the workflow was never saved with it", (await ev(`document.querySelector('.project-panel .budget-input').value`)) === "500" && JSON.parse(fs.readFileSync(path.join(WDIR, "restart-flow.json"), "utf8")).budgetCredits === undefined);
check("what it used before the restart still counts: 80.00 credits", (await consumedText()) === "80.00", await consumedText());
check("the interrupted run is UNKNOWN cost, not zero: the budget says so", /Cost information is not available for 1 run/.test((await txt(".project-panel .budget-state")) ?? ""), await txt(".project-panel .budget-state"));
check("the panel says the execution was restored, with one interrupted run", /restored after a restart/.test((await txt(".proj-notice")) ?? "") && /1 agent run\(s\) were interrupted/.test(await txt(".proj-notice")), await txt(".proj-notice"));
const after = recordsOf();
check("it is the same history record (no second one); the interrupted run is in it now as Interrupted, with no usage", after.length === 1 && after[0].id === RECORD && after[0].running === undefined && after[0].steps.filter(s => s.status === "Interrupted").length === 1 && after[0].steps.find(s => s.status === "Interrupted").usage === undefined && after[0].steps.find(s => s.status === "Interrupted").taskId === taskOf("Write file B").id);
check("the phase costs count the interrupted run once, as not priced", board().project.phaseCosts.implement.runs === 2 && board().project.phaseCosts.implement.unpriced === 1 && board().project.phaseCosts.architect.runs === 1);
await click(".proj-close"); await sleep(300);
await click(".hist-open"); await sleep(600);
check("the Execution History shows the record as Interrupted", /Interrupted/.test((await txt(".hist-row .hist-status")) ?? ""), await txt(".hist-row .hist-status"));
await click(".hist-close"); await sleep(300);

console.log("-- 3: continuing: nothing is done twice, the budget restriction still applies");
await editAgent("agent-4", devB(false));            // DevB will not hang this time
await click(".proj-open"); await sleep(1200);
fs.rmSync(LOG, { force: true });
await click(".proj-continue");
check("Continue pauses at once: with the budget on, the unknown cost of the interrupted run stops new runs", await waitFor(async () => /Paused by the budget/.test((await txt(".proj-running")) ?? ""), 60) && names().length === 0, await txt(".proj-running"));
await pick(".project-panel .budget-input", "");
check("turning the budget off allows Resume", (await disabled(".proj-resume")) === false);
await click(".proj-resume");
check("the project finished", await waitFor(async () => (await status()) === "Completed", 240) && await idle(60), await status());
check("after the restart only the missing work ran: DevB's task (again), its review and the final review", names().join(" ") === "DEVB REV REV", names().join(" "));
const fin = recordsOf();
check("ONE history record for the whole project, now Completed, with the interrupted run and its re-run", fin.length === 1 && fin[0].id === RECORD && fin[0].status === "Completed" && fin[0].steps.filter(s => s.taskId === taskOf("Write file B").id && s.taskPhase === "implement").map(s => s.status).join() === "Interrupted,Completed", JSON.stringify(fin[0]?.steps.map(s => [s.name, s.status])));
check("the Architect and the Project Manager are in it once each (they were not repeated)", fin[0].steps.filter(s => s.taskPhase === "architect").length === 1 && fin[0].steps.filter(s => s.taskPhase === "plan").length === 1);
const pc = board().project.phaseCosts;
check("costs per phase without double counting: Architect 1, plan 1, implementation 3 (A, the interrupted B, B again), reviews 2, final review 1", pc.architect.runs === 1 && pc.plan.runs === 1 && pc.implement.runs === 3 && pc.review.runs === 2 && pc["final-review"].runs === 1, JSON.stringify(pc));
check("the record's budget: 140 credits known (80 + B, its review, the final review), the limit was changed by the user, the unknown run is kept", Math.abs(fin[0].budget.consumedCredits - 140) < 0.01 && fin[0].budget.initialCredits === 500 && fin[0].budget.credits === undefined && fin[0].budget.paused >= 1, JSON.stringify(fin[0].budget));
check("both files are on the integration branch; nothing reached the user's branch", ["a.txt", "b.txt"].every(f => fs.existsSync(path.join(board().integrationPath, f))) && git(REPO, "log", "--oneline").split("\n").length === 1);

console.log("-- 4: another restart counts nothing again");
const pcBefore = JSON.stringify(board().project.phaseCosts), stepsBefore = recordsOf()[0].steps.length;
check("the application was killed again", await killApp());
check("and started again", await startApp());
await fresh(); await loadFile("restart-flow");
await click(".proj-open"); await sleep(1500);
check("the project is still Completed and waits for the approval", (await status()) === "Completed");
check("the costs and the history record are exactly as they were", JSON.stringify(board().project.phaseCosts) === pcBefore && recordsOf().length === 1 && recordsOf()[0].steps.length === stepsBefore && recordsOf()[0].status === "Completed");

console.log("-- 5: the manual planning ('Generate tasks') still counts for the budget after a restart");
const REPO2 = mkRepo("restart-manual-repo");
const manualNodes = nodes.map(n => n.id === "agent-4" ? { ...n, instructions: devB(false) } : n);
fs.writeFileSync(path.join(WDIR, "restart-manual.json"), JSON.stringify({ version: 1, requirements: "two files", workspace: REPO2, nodes: manualNodes, connections: [] }));
const mBoard = () => boardOf("restart-manual");
const taskIdle = async () => { for (let i = 0; i < 1200; i++) { await sleep(200); if (!(await exists(".task-running")) && (await disabled(".task-stop")) === true) { await sleep(400); return true; } } return false; };
const tConsumed = () => txt(".task-panel .budget-consumed b");
fs.rmSync(LOG, { force: true });
await fresh(); await loadFile("restart-manual");
await click(".task-open"); await sleep(800);
await pick(".task-reviewer", "agent-3");
await pick(".task-panel .budget-input", "1000");
await click(".task-plan"); await sleep(600);
check("the Project Manager planned the two tasks; its 20 credits count for the board's execution", await taskIdle() && mBoard().tasks.length === 2 && (await tConsumed()) === "20.00", await tConsumed());
const execId = mBoard().executionId;
const planRecord = records().find(r => r.workflow === "restart-manual" && r.steps.some(s => s.taskPhase === "plan"));
check("the planning has its own history record, linked to the board's execution", !!execId && planRecord?.countsFor === execId && !records().some(r => r.id === execId), JSON.stringify([execId, planRecord?.countsFor]));
check("the application was killed", await killApp());
check("and started again", await startApp());
await fresh(); await loadFile("restart-manual");
await click(".task-open"); await sleep(1500);
check("after the restart the Task Board still counts the planning: 20.00 credits, budget 1000", (await tConsumed()) === "20.00" && (await ev(`document.querySelector('.task-panel .budget-input').value`)) === "1000", JSON.stringify([await tConsumed(), await ev(`document.querySelector('.task-panel .budget-input').value`)]));
check("and says so", /planning \(1 run\(s\)\) counts for its budget again/.test((await txt(".task-notice")) ?? ""), await txt(".task-notice"));
await click(".task-run"); await sleep(800);
check("the tasks ran", await taskIdle() && mBoard().tasks.every(t => t.state === "Completed"), JSON.stringify(mBoard().tasks.map(t => t.state)));
check("the execution counts the planning once and the four task runs: 100.00 credits", (await tConsumed()) === "100.00", await tConsumed());
const execRecord = records().find(r => r.id === execId);
check("the execution's history record is the one the board pointed to; it holds the task runs only, its budget counts the planning too", !!execRecord && execRecord.steps.filter(s => s.type === "agent").length === 4 && !execRecord.steps.some(s => s.taskPhase === "plan") && Math.abs(execRecord.budget.consumedCredits - 100) < 0.01, JSON.stringify(execRecord?.budget));
check("the application was killed once more", await killApp());
check("and started again", await startApp());
await fresh(); await loadFile("restart-manual");
await click(".task-open"); await sleep(1500);
check("after a second restart nothing is counted twice: still 100.00 credits", (await tConsumed()) === "100.00", await tConsumed());
await click(".task-close"); await sleep(300);
fs.rmSync(PMFILE + ".usage", { force: true });
await killApp();   // the app this suite started (the runner stops its own one)
ws.close();
process.exit(process.exitCode ?? 0);
