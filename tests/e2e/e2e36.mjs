// Project Manager and task execution on the Task Board: generated tasks are validated, assigned by stable agent id, scheduled only when their dependencies are completed, given to the agents with their context, moved through the statuses automatically, reviewed, sent back with the feedback, limited, and recorded in the history. Uses the stub codex on PATH: no AI requests.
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
const pick = async (sel, value) => { await ev(`(()=>{const e=document.querySelector(${q(sel)});e.value=${q(value)};e.dispatchEvent(new Event('change',{bubbles:true}))})()`); await sleep(350); };
const check = (label, cond, extra) => { console.log((cond ? "PASS" : "FAIL") + "  " + label + (extra ? "  " + extra : "")); if (!cond) process.exitCode = 1; };
const isRunning = () => ev(`[...document.querySelectorAll('#node-requirements button')].some(b=>b.innerText.includes('Running'))`);

import fs from "node:fs";
import path from "node:path";
const E = process.env;
const LOG = E.STUBLOG, WDIR = E.AIORCHESTRATOR_WORKFLOWS, TDIR = E.AIORCHESTRATOR_TASKS, HDIR = E.AIORCHESTRATOR_HISTORY, PMFILE = E.STUBPMFILE, EXECLOG = E.STUBEXECLOG, PIDS = E.STUBPIDFILE, FAILF = E.STUBFAILFILE;
const calls = () => (fs.existsSync(LOG) ? fs.readFileSync(LOG, "utf8") : "").split("===CALL===").slice(1).map(s => s.replace(/^\r?\n/, ""));
const first = c => c.split(/\r?\n/)[0].trim();
const names = () => calls().map(first);
const jl = f => (fs.existsSync(f) ? fs.readFileSync(f, "utf8") : "").split("\n").filter(Boolean).map(l => JSON.parse(l));
const fresh = async () => { await send("Page.navigate", { url: "http://localhost:5199/" }); await sleep(3500); };
const loadFile = async name => { await click(".wfbar .wf-load-btn"); await sleep(500); const pt = await ev(`(()=>{const r=[...document.querySelectorAll('.wf-row')].find(r=>r.querySelector('.wf-row-name').innerText===${q(name)});const b=r?.querySelector('.wf-load');if(!b)return null;const x=b.getBoundingClientRect();return{x:x.left+x.width/2,y:x.top+x.height/2}})()`); if (!pt) throw new Error("not listed: " + name); await clickAt(pt.x, pt.y); await sleep(800); if (await ev(`!!document.querySelector(".wf-confirm")`)) { await click(".wf-confirm"); await sleep(700); } };
const runWf = async () => { await click("#node-requirements button:not(.icon)"); for (let i = 0; i < 20 && !(await isRunning()); i++) await sleep(100); for (let i = 0; i < 400 && await isRunning(); i++) await sleep(150); await sleep(600); };
const editAgent = async (n, instr) => { await click(`#node-${n} button.settings`); await sleep(600); await type(".form-panel textarea", instr); await click(".form-panel button:not(.secondary)"); await sleep(400); };

// ---- task board helpers
const tbOpen = async () => { if (!(await ev(`!!document.querySelector('.task-panel')`))) { await click(".task-open"); await sleep(500); } };
const tbClose = async () => { if (await ev(`!!document.querySelector('.task-panel')`)) { await click(".task-close"); await sleep(250); } };
const tbText = () => ev(`document.querySelector('.task-panel')?.innerText ?? ''`);
const cards = () => ev(`JSON.stringify([...document.querySelectorAll('.task-card')].map(c=>({id:c.dataset.task,col:c.closest('.task-col').dataset.state,title:c.querySelector('.task-card-title').innerText,text:c.innerText})))`).then(JSON.parse);
const card = async tid => (await cards()).find(c => c.id === tid);
const reports = () => ev(`JSON.stringify([...document.querySelectorAll('.task-report')].map(p=>p.innerText))`).then(JSON.parse);
const disabled = sel => ev(`document.querySelector(${q(sel)})?.disabled ?? null`);
const boardPath = () => { const d = path.join(TDIR, "pm-flow"); return path.join(d, fs.readdirSync(d).find(f => f.endsWith(".json"))); };
const board = () => JSON.parse(fs.readFileSync(boardPath(), "utf8"));
const taskOf = tid => board().tasks.find(t => t.id === tid);
const plan = p => fs.writeFileSync(PMFILE, typeof p === "string" ? p : JSON.stringify({ tasks: p }));
const T = (key, title, agent, dependsOn = [], priority = "Medium", criteria = ["it works"], description = "d") => ({ key, title, description, priority, acceptanceCriteria: criteria, dependsOn, agent });
const waitIdle = async (seconds = 180) => { for (let i = 0; i < seconds * 5; i++) { await sleep(200); if (!(await ev(`!!document.querySelector('.task-running')`)) && (await disabled(".task-stop")) === true) { await sleep(300); return true; } } return false; };
const generate = async () => { await click(".task-plan"); await sleep(600); const ok = await waitIdle(60); return ok; };
const runTasks = async () => { await click(".task-run"); await sleep(600); return waitIdle(180); };
const historyRecords = () => fs.readdirSync(HDIR).filter(f => f.endsWith(".json")).sort().map(f => JSON.parse(fs.readFileSync(path.join(HDIR, f), "utf8")));
const taskRecord = () => historyRecords().find(r => r.steps.some(s => s.taskPhase === "implement" || s.taskPhase === "review"));

// ---- the workflow: Requirements > Architect > Developer (reuses its session) > Reviewer
const R = { id: "requirements", type: "requirements", x: 40, y: 100, slot: 0 };
const agent = (id, i, name, instr, extra = {}) => ({ id, type: "agent", x: 340 + 300 * i, y: 100, slot: i + 1, name, instructions: instr, ...extra });
fs.mkdirSync(WDIR, { recursive: true });
fs.writeFileSync(path.join(WDIR, "pm-flow.json"), JSON.stringify({ version: 1, requirements: "build a todo api", nodes: [R,
  agent("agent-1", 0, "Architect", "ARCH\nSTUBFINAL PLAN: design the api, build the api, write the docs"),
  agent("agent-2", 1, "Developer", "DEV\nSTUBFINAL implemented\nSTUBUSAGE 100 0 20", { reuseSession: true }),
  agent("agent-3", 2, "Reviewer", "REV\nSTUBAPPROVEAT 4")],
  connections: [{ from: "requirements", to: "agent-1" }, { from: "agent-1", to: "agent-2" }, { from: "agent-2", to: "agent-3" }] }));

await send("Page.enable");
await send("Emulation.setDeviceMetricsOverride", { width: 1500, height: 1300, deviceScaleFactor: 1, mobile: false });
await fresh();
await loadFile("pm-flow");

console.log("-- 1: the board needs a reviewer, and the Architect's plan is the default source");
await runWf(); // the Architect produces its plan (the Reviewer's first answer is consumed here: it approves from its 4th run)
check("the workflow ran and the Architect has its plan", (await ev(`document.querySelector('#node-agent-1 pre').innerText`)).includes("PLAN: design the api"));
await tbOpen();
check("the Project Manager controls exist", await ev(`['.task-reviewer','.task-rounds','.task-plan-source','.task-plan','.task-run','.task-stop'].every(s=>!!document.querySelector(s))`));
check("the plan source defaults to the Architect (it has an output)", (await ev(`document.querySelector('.task-plan-source').value`)) === "agent-1");
check("the options for the reviewer are the agents of the workflow", JSON.stringify(await ev(`[...document.querySelectorAll('.task-reviewer option')].map(o=>o.value)`)) === JSON.stringify(["", "agent-1", "agent-2", "agent-3"]));
check("Run tasks is disabled and says why (no tasks yet)", (await disabled(".task-run")) === true && /no tasks/i.test(await ev(`document.querySelector('.task-run-hint')?.innerText ?? ''`)));
await pick(".task-reviewer", "agent-3");
check("the reviewer is saved with the board", board().reviewerAgentId === "agent-3" && board().maxReviewRounds === 3);

console.log("-- 2: the Project Manager generates structured tasks from the requirements and the plan");
plan([T("a", "Design the API", "agent-1", [], "High", ["lists todos", "validates input"]), T("b", "Build the API", "agent-2", ["a"], "Critical", ["all endpoints work"]), T("c", "Write the docs", "agent-2", ["b"], "Low", ["covers every endpoint"])]);
fs.rmSync(LOG, { force: true }); fs.rmSync(EXECLOG, { force: true });
check("Generate tasks finished", await generate());
let all = await cards();
check("three tasks were added, in the plan's order, all Pending", all.length === 3 && all.map(c => c.id).join() === "task-1,task-2,task-3" && all.every(c => c.col === "Pending"), JSON.stringify(all.map(c => [c.id, c.col])));
const [b1, b2, b3] = board().tasks;
check("priorities, acceptance criteria and agents (by stable id) are set", b1.priority === "High" && b2.priority === "Critical" && b3.priority === "Low" && b1.acceptanceCriteria.join("|") === "lists todos|validates input" && [b1, b2, b3].map(t => t.assignedAgentId).join() === "agent-1,agent-2,agent-2");
check("dependencies point to the real task ids", b1.dependencies.length === 0 && b2.dependencies.join() === "task-1" && b3.dependencies.join() === "task-2");
check("the cards show their agent and mark the tasks the Project Manager made", /Agent: Developer/.test((await card("task-2")).text) && (await card("task-2")).text.includes("PM"));
check("the board reports what was added", (await reports()).some(r => /added 3 task\(s\): task-1, task-2, task-3/.test(r)), JSON.stringify(await reports()));
const pmCalls = calls().filter(c => first(c) === "Project Manager");
check("exactly one Project Manager run was made", pmCalls.length === 1, JSON.stringify(names()));
const pmPrompt = pmCalls[0] ?? "";
check("it got the requirements and the Architect's plan", pmPrompt.includes("Requirements:\nbuild a todo api") && /Plan of the architect \(Architect\):\nPLAN: design the api/.test(pmPrompt));
check("it got the agents by stable id, without the reviewer, and was told who reviews", pmPrompt.includes("- agent-1 - Architect") && pmPrompt.includes("- agent-2 - Developer") && !pmPrompt.includes("- agent-3 -") && pmPrompt.includes("The reviewer (agent-3)"));
const pmExec = jl(EXECLOG).find(x => x.agent === "Project Manager");
check("the Project Manager ran read-only with the usual security overrides, in a new session", !!pmExec && pmExec.argv.includes("read-only") && !pmExec.argv.join(" ").includes("workspace-write") && !pmExec.argv.join(" ").includes("danger-full-access") && pmExec.argv.join(" ").includes("approval_policy") && !pmExec.session?.resumed, JSON.stringify(pmExec?.argv));
const planRecord = historyRecords().find(r => r.steps.some(s => s.taskPhase === "plan"));
check("the planning is in the Execution History (the answer, its result and the usage slot)", !!planRecord && planRecord.steps.length === 1 && planRecord.steps[0].name === "Project Manager" && /3 task\(s\) created/.test(planRecord.steps[0].decision) && planRecord.status === "Completed", JSON.stringify(planRecord?.steps[0]).slice(0, 200));

console.log("-- 3: duplicates are not added again");
const afterFirst = fs.readFileSync(boardPath(), "utf8");
check("generating the same plan again finished", await generate());
check("nothing was added and the three duplicates are reported", (await cards()).length === 3 && (await reports()).some(r => /Skipped 3 duplicate/.test(r)) && (await reports()).some(r => /added 0 task/.test(r)), JSON.stringify(await reports()));
check("the board file is unchanged", JSON.parse(fs.readFileSync(boardPath(), "utf8")).tasks.length === 3 && board().nextNumber === 4);
plan([T("a", "design THE api!!", "agent-1"), T("d", "Deploy the API", "agent-2", ["a", "task-3"], "Medium", ["deployed"])]);
check("a plan with a renamed duplicate and a new task finished", await generate());
check("only the new task was added, and its dependency on the duplicate points at the existing task", (await cards()).length === 4 && taskOf("task-4").title === "Deploy the API" && taskOf("task-4").dependencies.join() === "task-1,task-3", JSON.stringify(taskOf("task-4")));

console.log("-- 4: everything the Project Manager proposes is validated before it is applied");
const snapshot = fs.readFileSync(boardPath(), "utf8");
const refuse = async (label, p, pattern) => {
  plan(p);
  const ok = await generate();
  const lines = (await reports()).join(" | ");
  check(`refused, nothing added: ${label}`, ok && pattern.test(lines) && fs.readFileSync(boardPath(), "utf8") === snapshot && (await cards()).length === 4, lines.slice(0, 220));
};
await refuse("an agent that does not exist", [T("x", "Fine task", "agent-2"), T("y", "Ghost task", "agent-9")], /agent-9 is not an agent/);
await refuse("a task for the reviewer", [T("x", "Reviewed by itself", "agent-3")], /reviewer/);
await refuse("a task without an agent", [{ key: "x", title: "Nobody", description: "", priority: "Low", acceptanceCriteria: ["ok"], dependsOn: [] }], /no agent/);
await refuse("a task without acceptance criteria", [T("x", "No criteria", "agent-2", [], "Low", [])], /acceptance criterion/);
await refuse("an unknown priority", [T("x", "Urgent one", "agent-2", [], "Urgent")], /priority/);
await refuse("a dependency that does not exist", [T("x", "Needs a ghost", "agent-2", ["ghost"])], /neither/);
await refuse("a circular dependency", [T("x", "One", "agent-2", ["z"]), T("y", "Two", "agent-2", ["x"]), T("z", "Three", "agent-2", ["y"])], /Circular dependency in the plan/);
await refuse("text that is not JSON", "I think you should start with the database.", /no JSON object/);
await refuse("too many tasks", Array.from({ length: 31 }, (_, i) => T("k" + i, "Task number " + i, "agent-2")), /more than 30/);
plan("FAIL");
check("a failing Project Manager run adds nothing and is reported", await generate() && (await reports()).some(r => /codex exec failed/.test(r)) && fs.readFileSync(boardPath(), "utf8") === snapshot);
check("the refused plans are recorded as failed steps in the history", historyRecords().filter(r => r.steps.some(s => s.taskPhase === "plan" && s.status === "Failed")).length >= 10);
check("the Project Manager can only add tasks: the existing ones were not touched", board().tasks.slice(0, 3).every(t => t.state === "Pending" && t.rounds === 0));

console.log("-- 5: running the tasks: dependencies, assignment, status, review, corrections");
plan([]); // nothing more to plan
await tbClose(); await tbOpen();
// task-4 (Deploy) depends on tasks 1 and 3: keep this run to the first three tasks by removing it
await click('.task-card[data-task="task-4"] .task-delete'); await click('.task-card[data-task="task-4"] .task-delete');
check("(task-4 removed: this run is about the first three)", (await cards()).length === 3);
check("Run tasks is enabled now (a reviewer and tasks)", (await disabled(".task-run")) === false);
fs.rmSync(LOG, { force: true }); fs.rmSync(EXECLOG, { force: true });
const seen = new Set();
const watcher = setInterval(() => { try { seen.add(taskOf("task-1")?.state); } catch { } }, 120);
await click(".task-run"); await sleep(1200);
check("while the tasks run, the panel shows what is going on and Stop is available", (await ev(`!!document.querySelector('.task-running')`)) && (await disabled(".task-stop")) === false, await ev(`document.querySelector('.task-running')?.innerText ?? ''`));
check("while they run, the board cannot be edited by hand", (await disabled(".task-new")) === true && (await disabled(".task-edit")) === true && (await disabled(".task-delete")) === true && (await disabled(".task-run")) === true && (await disabled(".task-plan")) === true && (await disabled(".task-reviewer")) === true && (await disabled(".task-move")) === true);
check("the tasks finished", await waitIdle(240), JSON.stringify(await reports()));
clearInterval(watcher);
check("task-1 went through Pending, In Progress and In Review by itself, and was Completed", ["InProgress", "InReview", "Completed"].every(s => seen.has(s)), JSON.stringify([...seen]));
check("all three tasks are Completed", board().tasks.every(t => t.state === "Completed") && (await cards()).every(c => c.col === "Completed"), JSON.stringify(board().tasks.map(t => t.state)));
const order = names();
check("the agents ran in dependency order, each implementation followed by its review: task-1 was sent back twice and corrected", order.join(" ") === "ARCH REV ARCH REV ARCH REV DEV REV DEV REV", order.join(" "));
const cl = calls();
check("the first implementation got its task with the requirements, the acceptance criteria and no feedback", cl[0].includes("Requirements:\nbuild a todo api") && cl[0].includes("Task task-1: Design the API") && cl[0].includes("Priority: High") && cl[0].includes("- lists todos\n- validates input") && !cl[0].includes("Reviewer feedback"));
check("the review got the result and asks for a JSON decision", cl[1].includes("A task to review") && cl[1].includes("Result of the implementation:\nPLAN: design the api") && /"approved": true or false/.test(cl[1]));
check("the correction got the reviewer's feedback and the previous result", cl[2].includes("Reviewer feedback:\nreview #2") && cl[2].includes("Your previous result:\nPLAN: design the api") && cl[4].includes("Reviewer feedback:\nreview #3"));
check("the task that depends on task-1 got its result as context", cl[6].includes("Task task-2: Build the API") && cl[6].includes("Completed tasks this one depends on:\n- task-1: Design the API") && cl[6].includes("Result: PLAN: design the api"));
check("task-3 got task-2's result (the second Developer run)", cl[8].includes("Task task-3: Write the docs") && cl[8].includes("- task-2: Build the API") && cl[8].includes("Result: implemented"));
check("the rejected task counts its rounds and keeps the last feedback", taskOf("task-1").rounds === 2 && taskOf("task-1").reviewFeedback === "review #3" && taskOf("task-1").result === "PLAN: design the api, build the api, write the docs");
const execs = jl(EXECLOG);
const devRuns = execs.filter(x => x.agent === "DEV");
check("the Developer (Reuse session) started a session and resumed it for its next task; the others never resume", devRuns.length === 2 && !devRuns[0].session.resumed && devRuns[1].session.resumed && execs.filter(x => x.agent !== "DEV").every(x => !x.session.resumed), JSON.stringify(devRuns.map(x => x.session)));
check("every run had the security overrides", execs.every(x => x.argv.join(" ").includes("approval_policy") && !x.argv.join(" ").includes("danger-full-access")));
const rec = taskRecord();
check("one history record holds the whole task execution: 10 agent steps, each with its task and role", !!rec && rec.steps.length === 10 && rec.steps.every(s => s.taskId && (s.taskPhase === "implement" || s.taskPhase === "review")) && rec.status === "Completed", JSON.stringify(rec?.steps.map(s => s.taskId + s.taskPhase)));
check("the review steps record the decisions; the corrections are numbered", rec.steps.filter(s => s.taskPhase === "review").map(s => s.decision).join("|") === "task-1 sent back|task-1 sent back|task-1 approved|task-2 approved|task-3 approved" && rec.steps.filter(s => s.taskRound > 0).map(s => s.taskRound).join() === "1,2");
const devSteps = rec.steps.filter(s => s.nodeId === "agent-2");
check("the usage every agent reported is kept and adds up (the Developer's two runs report 100 in / 20 out each)", devSteps.length === 2 && devSteps.every(s => s.usage?.inputTokens === 100 && s.usage?.outputTokens === 20) && rec.usage?.inputTokens === rec.steps.reduce((n, s) => n + (s.usage?.inputTokens ?? 0), 0) && rec.usage.inputTokens >= 200, JSON.stringify(rec.usage));
check("the Developer's session is recorded and the second run says it resumed it", rec.steps.filter(s => s.nodeId === "agent-2").length === 2 && rec.steps.filter(s => s.nodeId === "agent-2")[1].resumed === true);
check("the agents' nodes show what they did", (await ev(`document.querySelector('#node-agent-2 .status')?.innerText`)) === "Completed" && (await ev(`document.querySelector('#node-agent-2 pre').innerText`)) === "implemented");
check("the board reports the result", (await reports()).some(r => /3 task\(s\) completed in 10 agent run/.test(r)), JSON.stringify(await reports()));
check("with everything Completed there is nothing to run", (await disabled(".task-run")) === true && /nothing to run/i.test(await ev(`document.querySelector('.task-run-hint')?.innerText ?? ''`)));
check("the Execution History shows the task of every step", await (async () => { await tbClose(); await click(".hist-open"); await sleep(500); const rows = await ev(`[...document.querySelectorAll('.hist-row')].length`); await click(".hist-close"); await sleep(250); await tbOpen(); return rows >= 2; })());

console.log("-- 6: a failing agent blocks its task and stops the run; after a fix it goes on from the board");
await tbClose();
await editAgent("agent-2", "DEV\nSTUBSTDERRFAIL boom\nSTUBFINAL implemented\nSTUBUSAGE 100 0 20");
await tbOpen();
plan([T("e", "Breaks", "agent-2", [], "Critical", ["it breaks"]), T("f", "Other", "agent-1", [], "Low", ["works"])]);
check("two more tasks were planned", await generate() && (await cards()).length === 5);
fs.rmSync(LOG, { force: true });
check("the run finished", await runTasks());
check("the failing task is Blocked with the reason, and the run stopped before the other task", taskOf("task-5").state === "Blocked" && /boom/.test(taskOf("task-5").note) && taskOf("task-6").state === "Pending" && !names().includes("ARCH") && !names().includes("REV"),JSON.stringify([taskOf("task-5").state, taskOf("task-5").note, names()]));
check("the board says so", (await reports()).some(r => /task-5 failed/.test(r)) && /The agent run failed/.test((await card("task-5")).text), JSON.stringify(await reports()));
check("the history has the failed step for that task", (taskRecord().steps.at(-1).status === "Failed") && taskRecord().steps.at(-1).taskId === "task-5" && taskRecord().status === "Failed");
check("it is the SAME history record that went on", historyRecords().filter(r => r.steps.some(s => s.taskPhase === "implement")).length === 1 && taskRecord().steps.length === 11);
await tbClose(); await editAgent("agent-2", "DEV\nSTUBFINAL implemented\nSTUBUSAGE 100 0 20"); await tbOpen();
await pick('.task-card[data-task="task-5"] .task-move', "Pending");
check("the user moves the task back to Pending (its rounds are reset, the note is gone)", taskOf("task-5").state === "Pending" && taskOf("task-5").note === undefined && taskOf("task-5").rounds === 0);
check("running again finished", await runTasks());
check("both tasks are now Completed (the failed one first: it has the higher priority)", ["task-5", "task-6"].every(t => taskOf(t).state === "Completed") && names().filter(n => n !== "REV")[0] === "DEV", names().join(" "));
check("the earlier failure is settled in the history: the execution is Completed again", taskRecord().status === "Completed" && taskRecord().steps.filter(s => s.taskId === "task-5").map(s => s.status).join() === "Failed,Completed,Completed");

console.log("-- 7: a task the reviewer keeps rejecting is blocked, not repeated forever");
await tbClose(); await editAgent("agent-3", 'REV\nSTUBFINAL {"approved": false, "feedback": "never good enough"}'); await tbOpen();
await pick(".task-rounds", "2");
check("the limit is saved with the board", board().maxReviewRounds === 2);
plan([T("g", "Stubborn feature", "agent-2", [], "High", ["perfect"]), T("h", "Follow-up", "agent-2", ["g"], "Medium", ["done"])]);
check("two more tasks were planned", await generate() && (await cards()).length === 7);
fs.rmSync(LOG, { force: true });
check("the run finished by itself", await runTasks());
check("the stubborn task was implemented and rejected exactly twice, then blocked", names().join(" ") === "DEV REV DEV REV" && taskOf("task-7").state === "Blocked" && taskOf("task-7").rounds === 2 && taskOf("task-7").reviewFeedback === "never good enough" && /limit of 2/.test(taskOf("task-7").note), names().join(" ") + " " + taskOf("task-7").state);
check("the task that depends on it was never started", taskOf("task-8").state === "Pending" && /task-8 waits for task-7 \(Blocked\)/.test((await reports()).join(" ")), JSON.stringify(await reports()));
check("the card shows the rounds, the feedback and the reason", /Sent back 2 time/.test((await card("task-7")).text) && /never good enough/.test((await card("task-7")).text) && /limit of 2/.test((await card("task-7")).text));
const quiet = calls().length; await sleep(3000);
check("nothing runs on by itself afterwards", calls().length === quiet && !(await ev(`!!document.querySelector('.task-running')`)));
check("the history says the execution has a blocked task", taskRecord().status === "Failed" && /Blocked/.test(taskRecord().error ?? ""), taskRecord().error);

console.log("-- 8: Stop returns the running task to where it was");
await tbClose(); await editAgent("agent-3", 'REV\nSTUBFINAL {"approved": true}'); await editAgent("agent-2", "DEV\nSTUBHANG 60\nSTUBFINAL implemented"); await tbOpen();
plan([T("i", "Hangs forever", "agent-2", [], "Critical", ["never"])]);
check("another task was planned", await generate() && (await cards()).length === 8);
fs.rmSync(PIDS, { force: true });
await click(".task-run"); await sleep(4000);
check("it is running (live phase shown) and Stop is available", (await ev(`!!document.querySelector('.task-running')`)) && (await disabled(".task-stop")) === false && /Developer is working/.test(await ev(`document.querySelector('.task-running')?.innerText ?? ''`)), await ev(`document.querySelector('.task-running')?.innerText ?? ''`));
check("the task is In Progress meanwhile", taskOf("task-9").state === "InProgress" && (await card("task-9")).col === "InProgress");
await click(".task-stop"); check("the run ended after Stop", await waitIdle(60));
check("the task is back to Pending, nothing else was started, and the board says it was stopped", taskOf("task-9").state === "Pending" && (await reports()).some(r => /Stopped by the user/.test(r)) && (await ev(`document.querySelector('#node-agent-2 .status')?.innerText`)) === "Cancelled");
check("the agent's step is recorded as Cancelled", taskRecord().steps.at(-1).status === "Cancelled" && taskRecord().steps.at(-1).taskId === "task-9");
const pids = jl(PIDS).flatMap(x => [x.pid, x.child]).filter(Boolean);
check("the fake agent's process was stopped", pids.length > 0 && pids.every(p => { try { process.kill(p, 0); return false; } catch { return true; } }), JSON.stringify(pids));

console.log("-- 9: nothing else changed");
await tbClose();
const boardBefore = fs.readFileSync(boardPath(), "utf8");
await editAgent("agent-2", "DEV\nSTUBFINAL implemented");
await runWf();
check("an ordinary workflow run still works and ignores the Task Board", (await ev(`document.querySelector('#node-agent-2 .status')?.innerText`)) === "Completed" && fs.readFileSync(boardPath(), "utf8") === boardBefore);
check("no execution of the tasks is offered as Retry or Continue Loop", await ev(`document.querySelector('.retry-btn').disabled`) && !(await ev(`!!document.querySelector('.continue-btn')`)));
check("the Task Board still opens and shows all tasks", await (async () => { await tbOpen(); const n = (await cards()).length; await tbClose(); return n === 8; })());
ws.close();
