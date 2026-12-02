// Usage Budget Control: an optional credit budget per execution (saved with the workflow), the progress display, pausing new agent runs when it is reached or when the cost is unknown, raising it and resuming without repeating work, accumulation across Retry / Continue Loop, parallel branches, the Project Manager and task execution, and the history. Uses the stub codex on PATH: no AI requests.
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
const isRunning = () => ev(`[...document.querySelectorAll('#node-requirements button')].some(b=>b.innerText.includes('Running'))`);

import fs from "node:fs";
import path from "node:path";
const E = process.env;
const LOG = E.STUBLOG, WDIR = E.AIORCHESTRATOR_WORKFLOWS, HDIR = E.AIORCHESTRATOR_HISTORY, TDIR = E.AIORCHESTRATOR_TASKS, PMFILE = E.STUBPMFILE,
  TRUST = E.STUBTRUSTFILE, CFGMODE = E.STUBCONFIGMODEFILE, USERCFG = E.STUBCONFIGFILE;
const calls = () => (fs.existsSync(LOG) ? fs.readFileSync(LOG, "utf8") : "").split("===CALL===").slice(1).map(s => s.replace(/^\r?\n/, ""));
const names = () => calls().map(c => c.split(/\r?\n/)[0].trim());
const fresh = async () => { await send("Page.navigate", { url: "http://localhost:5199/" }); await sleep(3500); };
const loadFile = async name => { await click(".wfbar .wf-load-btn"); await sleep(500); const pt = await ev(`(()=>{const r=[...document.querySelectorAll('.wf-row')].find(r=>r.querySelector('.wf-row-name').innerText===${q(name)});const b=r?.querySelector('.wf-load');if(!b)return null;const x=b.getBoundingClientRect();return{x:x.left+x.width/2,y:x.top+x.height/2}})()`); if (!pt) throw new Error("not listed: " + name); await clickAt(pt.x, pt.y); await sleep(800); if (await ev(`!!document.querySelector(".wf-confirm")`)) { await click(".wf-confirm"); await sleep(700); } };
const records = () => fs.readdirSync(HDIR).filter(f => f.endsWith(".json")).sort().map(f => JSON.parse(fs.readFileSync(path.join(HDIR, f), "utf8")));
const newest = () => records().at(-1);
const waitFor = async (cond, seconds = 120) => { for (let i = 0; i < seconds * 5; i++) { if (await cond()) return true; await sleep(200); } return false; };
const waitPaused = () => waitFor(() => ev(`!!document.querySelector('#node-requirements .run-state-paused')`), 90);
const waitDone = async () => { await waitFor(async () => !(await isRunning()), 240); await sleep(700); };
const startRun = async () => { await click("#node-requirements button:not(.icon)"); for (let i = 0; i < 25 && !(await isRunning()); i++) await sleep(100); };
const disabled = sel => ev(`document.querySelector(${q(sel)})?.disabled ?? null`);
const R = "#node-requirements";
const B = {   // what the budget block of the Requirements node shows
  field: () => ev(`document.querySelector('${R} .budget-input').value`),
  consumed: () => txt(`${R} .budget-consumed b`), remaining: () => txt(`${R} .budget-remaining`), usd: () => txt(`${R} .budget-usd`), pct: () => txt(`${R} .budget-consumed`),
  width: () => ev(`document.querySelector('${R} .budget-fill')?.style.width ?? null`), bar: () => ev(`!!document.querySelector('${R} .budget-bar')`),
  state: () => txt(`${R} .budget-state`), paused: () => txt(`${R} .budget-paused`), runState: () => txt(`${R} .run-state`), error: () => txt(`${R} .budget-error`),
};
const setBudget = async v => pick(`${R} .budget-input`, v);

// ---- workflows
const Rq = { id: "requirements", type: "requirements", x: 40, y: 100, slot: 0 };
const U = "STUBFINAL {\"x\":1}\nSTUBUSAGE 400000 0 0";   // 400,000 input tokens on gpt-6.2-sol = 20 credits = $0.80
const ag = (id, i, name, instr, extra = {}) => ({ id, type: "agent", x: 340 + 300 * i, y: 100 + 20 * i, slot: i + 1, name, instructions: instr, ...extra });
const con = (from, to, port) => ({ from, to, ...(port ? { port } : {}) });
const wfile = (name, wf) => fs.writeFileSync(path.join(WDIR, name + ".json"), JSON.stringify({ version: 1, requirements: "build a todo app", ...wf }));
const scenario = async name => {
  fs.writeFileSync(TRUST, "[]"); fs.writeFileSync(CFGMODE, "");
  fs.writeFileSync(USERCFG, JSON.stringify({ approval_policy: "on-request", sandbox_mode: "workspace-write", model: "gpt-6.2-sol", model_reasoning_effort: "high", service_tier: "default" }));
  fs.rmSync(LOG, { force: true });
  await fresh(); await loadFile(name);
};
fs.mkdirSync(WDIR, { recursive: true });
const chain = (instr = {}) => ({ nodes: [Rq, ag("agent-1", 0, "Architect", `ARCH\n${instr.a ?? U}`), ag("agent-2", 1, "Developer", `DEV\n${instr.d ?? U}`), ag("agent-3", 2, "Tester", `TEST\n${instr.t ?? U}`)], connections: [con("requirements", "agent-1"), con("agent-1", "agent-2"), con("agent-2", "agent-3")] });
wfile("bud-chain", chain());
wfile("bud-retry", { nodes: [Rq, ag("agent-1", 0, "Architect", `ARCH\n${U}`), ag("agent-2", 1, "Developer", `DEV\nSTUBFAILN 1\n${U}`)], connections: [con("requirements", "agent-1"), con("agent-1", "agent-2")] });
wfile("bud-loop", { nodes: [Rq, ag("agent-1", 0, "Architect", `ARCH\n${U}`), ag("agent-2", 1, "Developer", `DEV\n${U}`), ag("agent-3", 2, "Reviewer", `REV\nSTUBAPPROVEAT 99\nSTUBUSAGE 400000 0 0`),
  { id: "if-1", type: "if", x: 1300, y: 300, slot: 5, field: "approved", operator: "equals", value: "true" }, { id: "loop", type: "loop", x: 640, y: 400, slot: 9, maxIterations: 2 }],
  connections: [con("requirements", "agent-1"), con("agent-1", "loop"), con("loop", "agent-2"), con("agent-2", "agent-3"), con("agent-3", "if-1"), con("if-1", "loop", "false")] });
wfile("bud-parallel", { nodes: [Rq, ag("agent-1", 0, "Architect", `ARCH\n${U}`), ag("agent-2", 1, "Developer", `DEV\n${U}`), ag("agent-3", 2, "Tester", `TEST\n${U}`)], connections: [con("requirements", "agent-1"), con("requirements", "agent-2"), con("agent-1", "agent-3"), con("agent-2", "agent-3")] });
wfile("bud-unknown", chain({ a: "STUBFINAL {\"x\":1}\nSTUBNOUSAGE" }));
wfile("bud-tasks", { nodes: [Rq, ag("agent-1", 0, "Architect", `ARCH\n${U}`), ag("agent-2", 1, "Developer", `DEV\n${U}`), ag("agent-3", 2, "Reviewer", `REV\nSTUBFINAL {"approved": true}\nSTUBUSAGE 400000 0 0`)], connections: [con("requirements", "agent-1")] });
wfile("bud-plain", chain({ a: "STUBFINAL {\"x\":1}", d: "STUBFINAL {\"x\":1}", t: "STUBFINAL {\"x\":1}" }));

await send("Page.enable");
await send("Emulation.setDeviceMetricsOverride", { width: 1500, height: 1300, deviceScaleFactor: 1, mobile: false });

console.log("-- 1: an optional budget: entry, validation, the display, saved with the workflow");
await scenario("bud-chain");
check("a budget field is in the Requirements node and is empty by default (no budget, no bar)", (await B.field()) === "" && !(await B.bar()));
check("the note says it is an estimate and that active requests may exceed it", /estimate/i.test(await txt(`${R} .budget-note`)) && /already running/i.test(await txt(`${R} .budget-note`)) && /exceed/i.test(await txt(`${R} .budget-note`)) && /not your subscription charge/i.test(await txt(`${R} .budget-note`)));
for (const bad of ["abc", "-5", "0", "20000000"]) { await setBudget(bad); check(`refused: '${bad}' (an error is shown and the field is empty again)`, !!(await B.error()) && (await B.field()) === "" && !(await B.bar())); }
await setBudget("12,5");
check("a comma is accepted as the decimal separator", (await B.field()) === "12.5" && (await B.error()) === null && (await B.bar()));
await setBudget("50");
check("with a budget: the progress bar, the consumed (0) and the remaining credits are shown", (await B.bar()) && (await B.width()) === "0%" && (await B.remaining()) === "Remaining 50.00 credits" && /of \$2\.00/.test(await B.usd()), await B.usd());
await click(".wfbar .wf-saveas"); await sleep(400); await type(".wf-name", "bud-s1"); await click(".wf-submit"); await sleep(600);
check("the budget is saved in the workflow file", JSON.parse(fs.readFileSync(path.join(WDIR, "bud-s1.json"), "utf8")).budgetCredits === 50);
await fresh(); await loadFile("bud-s1");
check("loading the workflow brings the budget back", (await B.field()) === "50");
await fresh(); await loadFile("bud-chain");
check("a workflow without a budget has none", (await B.field()) === "");

console.log("-- 2: a regular workflow: the budget is reached, active agents finish, nothing new starts; raise it and Resume");
await scenario("bud-chain");
await setBudget("30");
await startRun();
check("the execution paused itself after the second agent", await waitPaused());
check("the third agent did not start; the first two ran once each", names().join(" ") === "ARCH DEV" && (await ev(`document.querySelector('#node-agent-3 .status')?.innerText`)) === "Idle", names().join(" "));
check("the numbers: 40.00 credits consumed (the Developer was started before the budget was reached), over the budget by 10.00", (await B.consumed()) === "40.00" && /133%/.test(await B.pct()) && /Over the budget by 10\.00/.test(await B.remaining()), await B.pct());
check("the estimated USD cost is shown: $1.60 of a $1.20 budget", /\$1\.60 USD-equivalent of \$1\.20/.test(await B.usd()), await B.usd());
check("the bar is full and red", (await B.width()) === "100%" && await ev(`!!document.querySelector('${R} .budget-fill-reached')`));
check("it says why: Budget reached, nothing new starts, active agents finish, raise the budget and Resume", /Budget reached/.test(await B.state()) && /No new agent run starts/.test(await B.state()) && /Raise the budget and press Resume/.test(await B.state()));
check("the run state says it is paused by the budget", /Paused by the budget/.test(await B.runState()) && /Budget reached/.test(await B.paused()), await B.runState());
check("Resume is disabled while the budget is still reached", (await disabled(`${R} .resume-btn`)) === true);
await setBudget("100");
check("raising the budget enables Resume (it does not resume by itself)", (await disabled(`${R} .resume-btn`)) === false && /Paused/.test(await B.runState()) && names().join(" ") === "ARCH DEV");
await click(`${R} .resume-btn`);
await waitDone();
check("after Resume the third agent ran once; the first two were not repeated", names().join(" ") === "ARCH DEV TEST" && (await ev(`document.querySelector('#node-agent-3 .status')?.innerText`)) === "Completed", names().join(" "));
check("60.00 credits consumed, 40.00 remaining, $2.40, 60%", (await B.consumed()) === "60.00" && (await B.remaining()) === "Remaining 40.00 credits" && /\$2\.40 USD-equivalent of \$4\.00/.test(await B.usd()) && /60%/.test(await B.pct()) && (await B.width()) === "60%");
let rec = newest();
check("the history keeps the budget: started with 30, now 100, changed once, paused once, 60 credits = $2.40, within", rec.budget?.initialCredits === 30 && rec.budget?.credits === 100 && rec.budget?.changes === 1 && rec.budget?.paused === 1 && Math.abs(rec.budget?.consumedCredits - 60) < 1e-6 && Math.abs(rec.budget?.usd - 2.4) < 1e-6 && rec.budget?.state === "Within", JSON.stringify(rec.budget));
check("and why it paused", /Budget reached/.test(rec.budget?.lastReason ?? ""));
check("the execution is one record with the three agent steps", rec.status === "Completed" && rec.steps.filter(s => s.type === "agent").length === 3);
await click(".hist-open"); await sleep(500); await click(".hist-row .hist-view"); await sleep(500);
check("the Execution History shows the budget line (an estimate)", /Budget: 100\.00 credits \(started with 30\.00\)/.test(await txt(".hist-budget") ?? "") && /used 60\.00 credits/.test(await txt(".hist-budget")) && /estimated/.test(await txt(".hist-budget")), await txt(".hist-budget"));
await click(".hist-close"); await sleep(250);

console.log("-- 3: Retry keeps the accumulated cost");
await scenario("bud-retry");
await setBudget("500");
await startRun(); await waitDone();
check("the Developer failed on its first run", (await ev(`document.querySelector('#node-agent-2 .status')?.innerText`)) === "Failed" && !(await disabled(`${R} .retry-btn`)));
const afterFail = parseFloat((await B.consumed()).replace(",", ""));
check("the budget counted what was used so far (the Architect's 20 credits at least)", afterFail >= 20, String(afterFail));
await click(`${R} .retry-btn`); await waitDone();
const retried = newest();
const sumSteps = retried.steps.filter(s => s.type === "agent").reduce((n, s) => n + (s.cost?.credits ?? 0), 0);
check("after Retry the consumed credits are the sum of ALL the steps of the execution (accumulated, not restarted)", (await B.consumed()) === sumSteps.toFixed(2) && sumSteps >= afterFail + 20 - 1e-6 && retried.retryCount === 1, `${await B.consumed()} vs ${sumSteps}`);
check("the same history record: budget 500, consumed as shown", retried.budget?.credits === 500 && Math.abs(retried.budget.consumedCredits - sumSteps) < 1e-6 && records().filter(r => r.workflow === "bud-retry").length === 1);

console.log("-- 4: a loop: Continue Loop keeps counting; the budget pauses it and the iteration counter goes on after the raise");
await scenario("bud-loop");
await setBudget("1000");
await startRun(); await waitDone();
check("the loop ran out of iterations (Architect once, Developer and Reviewer twice): 100.00 credits", names().join(" ") === "ARCH DEV REV DEV REV" && (await B.consumed()) === "100.00" && !!(await ev(`!!document.querySelector('${R} .continue-btn')`)), names().join(" ") + " " + await B.consumed());
await setBudget("120");
await type(`${R} .continue-extra`, "3");
await click(`${R} .continue-btn`);
check("Continue Loop pauses again: the 100 credits used before count at once", await waitPaused());
check("only the Developer of iteration 3 ran (120.00 of 120): the Reviewer waits", names().join(" ") === "ARCH DEV REV DEV REV DEV" && (await B.consumed()) === "120.00" && /Budget reached/.test(await B.state()), names().join(" "));
await setBudget("1000");
check("Resume is available after the raise", (await disabled(`${R} .resume-btn`)) === false);
await click(`${R} .resume-btn`); await waitDone();
check("it went on from the Reviewer of iteration 3 to iteration 5; the Architect did not run again", names().join(" ") === "ARCH DEV REV DEV REV DEV REV DEV REV DEV REV" && names().filter(n => n === "ARCH").length === 1, names().join(" "));
check("11 runs = 220.00 credits, accumulated across the continuation", (await B.consumed()) === "220.00" && /22%/.test(await B.pct()));
rec = newest();
check("the history: one record, 1 continuation, budget 1000 -> 120 -> 1000, paused once, 220 credits", records().filter(r => r.workflow === "bud-loop").length === 1 && rec.continueCount === 1 && rec.budget?.initialCredits === 1000 && rec.budget?.changes === 2 && rec.budget?.paused === 1 && Math.abs(rec.budget.consumedCredits - 220) < 1e-6, JSON.stringify(rec.budget));
check("the loop iterations are 1..5 in that record", [...new Set(rec.steps.filter(s => s.type === "loop" && s.output?.startsWith("Iteration")).map(s => s.iteration))].sort().join() === "1,2,3,4,5");

console.log("-- 5: parallel branches: agents started together may overrun; nothing new starts");
await scenario("bud-parallel");
await setBudget("10");
await startRun();
check("paused by the budget", await waitPaused());
check("both parallel agents ran (they started before anything was consumed): 40.00 credits for a budget of 10", names().sort().join(" ") === "ARCH DEV" && (await B.consumed()) === "40.00", names().join(" "));
check("the agent that waits for both did not start", (await ev(`document.querySelector('#node-agent-3 .status')?.innerText`)) === "Idle");
await setBudget("1000"); await click(`${R} .resume-btn`); await waitDone();
check("after the raise it ran once; the parallel agents were not repeated", names().sort().join(" ") === "ARCH DEV TEST" && (await B.consumed()) === "60.00", names().join(" "));

console.log("-- 6: cost information that is not available pauses scheduling while a budget is on");
await scenario("bud-unknown");
await setBudget("1000");
await startRun();
check("paused after the first agent: its cost is not available", await waitPaused());
check("the second agent did not start", names().join(" ") === "ARCH");
check("the budget block says why, in the warning colour, with the way out", /Cost information is not available for 1 run/.test(await B.state()) && /turn the budget off/i.test(await B.state()) && await ev(`!!document.querySelector('${R} .budget-fill-unknown')`), await B.state());
check("raising the budget does not help: Resume stays disabled", await (async () => { await setBudget("5000"); return (await disabled(`${R} .resume-btn`)) === true; })());
await setBudget("");
check("with the budget turned off (empty) Resume is possible and the bar is gone", (await disabled(`${R} .resume-btn`)) === false && !(await B.bar()));
await click(`${R} .resume-btn`); await waitDone();
check("it went on: the second and third agents ran", names().join(" ") === "ARCH DEV TEST");
rec = newest();
check("the history says the budget was turned off, and that scheduling paused once", rec.budget?.credits === undefined && rec.budget?.initialCredits === 1000 && rec.budget?.paused === 1 && rec.budget?.state === "Off", JSON.stringify(rec.budget));

console.log("-- 7: the Project Manager and the task execution share the budget");
await scenario("bud-tasks");
fs.writeFileSync(PMFILE, JSON.stringify({ tasks: [
  { key: "a", title: "First task", description: "d", priority: "High", acceptanceCriteria: ["ok"], dependsOn: [], agent: "agent-2" },
  { key: "b", title: "Second task", description: "d", priority: "Medium", acceptanceCriteria: ["ok"], dependsOn: ["a"], agent: "agent-2" },
  { key: "c", title: "Third task", description: "d", priority: "Low", acceptanceCriteria: ["ok"], dependsOn: ["b"], agent: "agent-2" }] }));
fs.writeFileSync(PMFILE + ".usage", "400000 0 0");   // the Project Manager's run also uses 20 credits
await setBudget("70");
await click(".task-open"); await sleep(500);
const P = ".task-panel";
check("the Task Board shows the same budget block", (await ev(`document.querySelector('${P} .budget-input').value`)) === "70" && !!(await ev(`!!document.querySelector('${P} .budget-bar')`)));
await pick(".task-reviewer", "agent-3");
await click(".task-plan"); await sleep(600);
await waitFor(async () => !(await ev(`!!document.querySelector('.task-running')`)) && (await disabled(".task-stop")) === true, 90); await sleep(400);
check("the Project Manager planned three tasks, and its 20 credits are on the budget", (await ev(`document.querySelectorAll('.task-card').length`)) === 3 && (await txt(`${P} .budget-consumed b`)) === "20.00" && (await txt(`${P} .budget-remaining`)) === "Remaining 50.00 credits", await txt(`${P} .budget-consumed b`));
fs.rmSync(LOG, { force: true });
await click(".task-run");
check("the task execution paused itself", await waitFor(() => ev(`/Paused by the budget/.test(document.querySelector('.task-running')?.innerText ?? '')`), 120));
check("the first task was implemented and reviewed, the second implemented; its review did not start", names().join(" ") === "DEV REV DEV" && (await txt(`${P} .budget-consumed b`)) === "80.00" && /Over the budget by 10\.00/.test(await txt(`${P} .budget-remaining`)), names().join(" "));
check("the statuses are on the board: task 1 Completed, task 2 In Review, task 3 Pending", JSON.stringify(await ev(`[...document.querySelectorAll('.task-card')].map(c=>c.dataset.task+":"+c.closest('.task-col').dataset.state).sort()`)) === JSON.stringify(["task-1:Completed", "task-2:InReview", "task-3:Pending"]));
check("Resume is disabled until the budget is raised", (await disabled(".task-resume")) === true);
await pick(`${P} .budget-input`, "1000");
check("then it is enabled", (await disabled(".task-resume")) === false);
await click(".task-resume");
check("the task execution finished", await waitFor(async () => !(await ev(`!!document.querySelector('.task-running')`)) && (await disabled(".task-stop")) === true, 120));
await sleep(400);
check("only the missing work ran: the review of task 2 and task 3 (implementation and review); nothing was repeated", names().join(" ") === "DEV REV DEV REV DEV REV", names().join(" "));
check("all three tasks are Completed and 140.00 credits were used (the planning included)", JSON.parse(fs.readFileSync(path.join(TDIR, "bud-tasks", fs.readdirSync(path.join(TDIR, "bud-tasks"))[0]), "utf8")).tasks.every(t => t.state === "Completed") && (await txt(`${P} .budget-consumed b`)) === "140.00");
const taskRec = records().find(r => r.steps.some(s => s.taskPhase === "implement"));
check("the task execution's history record keeps the budget, including the planning's cost", taskRec.budget?.initialCredits === 70 && taskRec.budget?.credits === 1000 && taskRec.budget?.paused === 1 && Math.abs(taskRec.budget.consumedCredits - 140) < 1e-6, JSON.stringify(taskRec.budget));
check("the Project Manager planning is not repeated by running the tasks", names().filter(n => n === "Project Manager").length === 0);
await pick(`${P} .budget-input`, "100");
fs.writeFileSync(PMFILE, JSON.stringify({ tasks: [{ key: "x", title: "Another task", description: "d", priority: "Low", acceptanceCriteria: ["ok"], dependsOn: [], agent: "agent-2" }] }));
const planCalls = names().length;
await click(".task-plan"); await sleep(1200);
check("with the budget already reached the Project Manager does not run: it is an agent run too", names().length === planCalls && /Budget reached/.test((await txt(".task-report")) ?? "") && (await ev(`document.querySelectorAll('.task-card').length`)) === 3, await txt(".task-report"));
await click(".task-close"); await sleep(250);

console.log("-- 8: without a budget nothing changes");
await scenario("bud-plain");
await startRun(); await waitDone();
check("the workflow ran to the end, there is no bar and no pause", names().join(" ") === "ARCH DEV TEST" && !(await B.bar()) && (await B.state()) === null && !(await ev(`!!document.querySelector('${R} .run-state')`)));
rec = newest();
check("its history record has no budget", rec.budget === undefined);
fs.rmSync(PMFILE + ".usage", { force: true });
ws.close();
