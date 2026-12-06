// Approval modes, interventions, the Project Chat and external-action authorization (fake Codex, Git available, waterfall projects): in Manual mode each task
// the Reviewer approved waits for Accept or Send back (the feedback reaches the Developer), a mode switch counts from the next gate, Autonomous approves a validated
// plan by itself, the chat answers from stored data with no agent call and "Ask with AI" is ONE read-only run, a requirement the person adds is a blueprint
// revision, and a task that names a deployment does not start until it is authorized. No AI requests.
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
const click = async sel => { await ev(`document.querySelector(${q(sel)})?.scrollIntoView({block:"center"})`); await sleep(150); const c = await center(sel); if (!c) throw new Error("nothing to click: " + sel); await clickAt(c.x, c.y); };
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

const Rq = { id: "requirements", type: "requirements", x: 40, y: 100, slot: 0 };
const wf = (name, workspace, ns, connections = [], requirements = "build a small shop") => fs.writeFileSync(path.join(WDIR, name + ".json"), JSON.stringify({ version: 1, requirements, workspace, nodes: ns, connections }));
const folder = name => { const d = path.join(WS, name); fs.mkdirSync(d, { recursive: true }); return d; };
fs.mkdirSync(WDIR, { recursive: true });

await send("Page.enable");
await send("Emulation.setDeviceMetricsOverride", { width: 1500, height: 1700, deviceScaleFactor: 1, mobile: false });


const J = o => JSON.stringify(o);
const ARCH = { summary: "PLAN: the catalog first, then the checkout",
  components: [{ name: "CatalogPage", responsibility: "lists the products", requirements: ["R1"], files: ["src/catalog.js"] },
               { name: "CheckoutFlow", responsibility: "takes the payment", requirements: ["R2"], files: ["src/checkout.js"] }],
  interfaces: [], dataModel: [], decisions: [{ decision: "Prices are integer cents", reason: "no rounding errors", requirements: ["R2"] }],
  constraints: [{ constraint: "Never store card numbers", kind: "security" }], commands: { build: "", test: "", run: "" }, risks: [], order: ["CatalogPage", "CheckoutFlow"] };
const report = (summary, files, openIssues, notesForNext) => ({ status: "done", summary, filesChanged: files, commands: [], decisions: [], limitations: [], openIssues, notesForNext });
const task = (key, title, agent, requirements, components, dependsOn) => ({ key, title, description: "d", priority: "Medium", complexity: "normal",
  acceptanceCriteria: [title + " works"], dependsOn, agent, requirements, components, files: [], tests: [], risk: "low", deliverables: [] });


const read = (d, f) => (fs.existsSync(path.join(d, f)) ? fs.readFileSync(path.join(d, f), "utf8") : null);
const shadowOf = () => { const all = []; const walk = d => { for (const e of fs.readdirSync(d, { withFileTypes: true })) { const p = path.join(d, e.name); if (e.isDirectory()) { if (e.name.endsWith(".shadow")) all.push(p); else if (!e.name.endsWith(".checkpoints")) walk(p); } } }; walk(TDIR); return all[0]; };
const openPanel = async () => { await ev(`document.querySelector('.proj-checkpoints')?.setAttribute('open','')`); await sleep(300); };


const readF = (d, f) => (fs.existsSync(path.join(d, f)) ? fs.readFileSync(path.join(d, f), "utf8") : null);
const setup = async (name, tasks, mode, devBLines = "") => {
  const dir = folder(name);
  wf(name, dir, [Rq,
    { id: "agent-1", type: "agent", x: 460, y: 100, slot: 1, name: "Architect", instructions: "ARCH\nSTUBFINAL " + J(ARCH) },
    { id: "agent-2", type: "agent", x: 40, y: 700, slot: 2, name: "DevA", instructions: "DEVA\nSTUBFINAL " + J(report("catalog built", ["src/catalog.js"], [], "")) + "\nSTUBWRITE src/catalog.js catalog-v1", sandbox: "workspace-write" },
    { id: "agent-4", type: "agent", x: 460, y: 700, slot: 3, name: "DevB", instructions: "DEVB\nSTUBFINAL " + J(report("checkout built", ["src/checkout.js"], [], "")) + "\nSTUBWRITE src/checkout.js checkout-v1" + devBLines, sandbox: "workspace-write" },
    { id: "agent-3", type: "agent", x: 900, y: 100, slot: 4, name: "Reviewer", instructions: "REV\nSTUBFINAL {\"approved\":true}" }],
    [], "- Users browse the catalog\n- Users pay at checkout");
  fs.writeFileSync(PMFILE, J({ tasks, deferred: [] }));
  for (const f of [LOG, EXECLOG, E.STUBFAILFILE]) fs.rmSync(f, { force: true });
  await fresh(); await loadFile(name); await click(".proj-open"); await sleep(1200);
  await pick(".proj-architect", "agent-1"); await pick(".proj-reviewer", "agent-3");
  await click('.proj-dev-check[data-agent="agent-2"]'); await click('.proj-dev-check[data-agent="agent-4"]'); await sleep(400);
  await pick(".proj-approval-mode", mode);
  return dir;
};
const twoTasks = [task("a", "Build the catalog", "agent-2", ["R1"], ["C1"], []), task("b", "Build the checkout", "agent-4", ["R2"], ["C2"], ["a"])];
const waitIdle = async (label, seconds = 150) => check(label, await idle(seconds), await status());
const count = n => names().filter(x => x === n).length;

console.log("-- 1: Manual mode: each approved task waits for the person; Send back carries the feedback; Accept goes on");
{
  const dir = await setup("manual", twoTasks, "Manual");
  check("the mode is saved with the project and is Manual", boardOf("manual").project?.approval === "Manual", JSON.stringify(boardOf("manual").project?.approval));
  await click(".proj-start");
  check("the plan waits for approval, as in every mode but Autonomous", await waitFor(async () => (await disabled(".proj-approve-plan")) === false, 90), await status());
  await click(".proj-approve-plan");
  check("task-1 is approved by the Reviewer and waits for the person's acceptance", await waitFor(async () => await exists('.proj-accept[data-task="task-1"]'), 180) && await idle(60), await status());
  check("... the next task has not started, and nothing is Completed yet", count("DEVB") === 0 && boardOf("manual").tasks.every(t => t.state !== "Completed") && boardOf("manual").tasks[0].awaitingAcceptance === true);
  check("Send back needs the person's words", (await disabled('.proj-sendback[data-task="task-1"]')) === true);
  await type(".proj-sendback-text", "put the prices in cents");
  await click('.proj-sendback[data-task="task-1"]');
  check("sent back: the Developer runs again, and the feedback is in its prompt", await waitFor(async () => count("DEVA") === 2, 120) && calls().filter(c => c.startsWith("DEVA")).at(-1).includes("put the prices in cents"), String(count("DEVA")));
  check("it waits again after its second review", await waitFor(async () => await exists('.proj-accept[data-task="task-1"]'), 180) && await idle(60), await status());
  check("the round was counted like a Reviewer's rejection", boardOf("manual").tasks[0].rounds === 1, String(boardOf("manual").tasks[0].rounds));
  await pick(".proj-approval-mode", "Supervised");
  check("the mode can be switched while the project waits (it counts from the next gate)", boardOf("manual").project?.approval === "Supervised");
  await click('.proj-accept[data-task="task-1"]');
  check("Accept completes task-1 with its checkpoint, and the project goes on by itself with task-2", await waitFor(async () => count("DEVB") === 1, 180) && boardOf("manual").tasks[0].state === "Completed", String(count("DEVB")));
  await waitIdle("the project ends");
  check("in Supervised mode task-2 was not held: the project is Completed", (await status()) === "Completed" && boardOf("manual").tasks.every(t => t.state === "Completed") && count("DEVA") === 2, await status());
  await openPanel();
  check("the checkpoints include task-1's, taken at Accept", await ev(`[...document.querySelectorAll('.proj-checkpoint')].some(r=>r.children[1].innerText==='task-1')`));
}

console.log("-- 2: Autonomous mode approves a validated plan by itself");
{
  await setup("auto", twoTasks, "Autonomous");
  await click(".proj-start");
  check("the project completes with no approval asked", await waitFor(async () => (await status()) === "Completed", 240), await status());
  check("the plan says it was approved automatically", /automatically/.test(boardOf("auto").project?.planApprovedBy ?? ""), boardOf("auto").project?.planApprovedBy);
  const memFiles = fs.readdirSync(path.join(TDIR, "auto", "project")).filter(f => f.endsWith(".json") && !f.endsWith(".checkpoints.json") && !f.endsWith(".chat.json"));
  const mem = JSON.parse(fs.readFileSync(path.join(TDIR, "auto", "project", memFiles[0]), "utf8"));
  check("the memory records the plan as Approved by the app, not by the person", (mem.entries ?? []).some(e => e.key === "plan" && e.status === "Approved" && e.statusBy === "app"), JSON.stringify((mem.entries ?? []).filter(e => e.key === "plan").map(e => [e.status, e.statusBy])));
}

console.log("-- 3: the Project Chat answers from stored data (no agent call); Ask with AI is one read-only run");
{
  await openPanel();
  const before = names().length;
  await type(".proj-chat-input", "How far are we? progress");
  await click(".proj-chat-send");
  const log = await txt(".proj-chat-log");
  check("progress is answered from the board: 2 of 2 completed", /2 of 2 task/.test(log ?? ""), log);
  await type(".proj-chat-input", "what about R1?");
  await click(".proj-chat-send");
  check("a requirement is answered with its tasks", /Users browse the catalog/.test((await txt(".proj-chat-log")) ?? "") && /task-1 \(Completed\)/.test((await txt(".proj-chat-log")) ?? ""));
  await type(".proj-chat-input", "explain the meaning of life");
  await click(".proj-chat-send");
  check("a question it cannot answer is said so, and nothing was sent to an AI", /can't answer that from the stored data/.test((await txt(".proj-chat-log")) ?? "") && names().length === before);
  check("no agent ran for any of these answers", names().length === before, `${names().length} vs ${before}`);
  await click(".proj-chat-ai");
  check("Ask with AI answers with one more run", await waitFor(async () => names().length === before + 1 && /Project \(AI\)/.test((await txt(".proj-chat-log")) ?? ""), 90), String(names().length - before));
  const chatCall = calls().at(-1);
  check("that run is the chat's, answer-only, with only the project data in its prompt", chatCall.startsWith("Project Chat") && chatCall.includes("Project data") && !chatCall.includes("catalog-v1"), chatCall.slice(0, 200));
  const x = execs().at(-1);
  check("it ran read-only, with no MCP tool", sandboxOf(x) === "read-only" && !(x.mcp?.length), sandboxOf(x));
  check("the earlier chat messages are not in that agent's prompt (the history is never sent on its own)", !chatCall.includes("How far are we?") && !chatCall.includes("what about R1?") && chatCall.includes("explain the meaning of life"));
  const chatFile = fs.readdirSync(path.join(TDIR, "auto", "project")).find(f => f.endsWith(".chat.json"));
  const saved = chatFile ? JSON.parse(fs.readFileSync(path.join(TDIR, "auto", "project", chatFile), "utf8")) : [];
  check("the chat history is saved next to the project's board (bounded, redacted file)", saved.length >= 7 && saved.some(m => m.Who === "You" && /How far are we/.test(m.Text)) && saved.some(m => m.Who === "Project (AI)"), `${saved.length} messages`);
}

console.log("-- 4: a requirement the person adds is a blueprint revision; an instruction is applied at once when nothing runs");
{
  await pick(".proj-req-kind", "Requirement");
  await pick(".proj-req-op", "add");
  await type(".proj-req-text", "Users can wish-list products");
  await click(".proj-req-send");
  const li = await txt(".proj-request");
  check("the request is Applied and says which requirement it became", /Applied/.test(li ?? "") && /R3 was added to the blueprint/.test(li ?? ""), li);
  const memFile = fs.readdirSync(path.join(TDIR, "auto", "project")).filter(f => f.endsWith(".json") && !f.endsWith(".checkpoints.json") && !f.endsWith(".chat.json"))[0];
  const m = JSON.parse(fs.readFileSync(path.join(TDIR, "auto", "project", memFile), "utf8"));
  const last = m.revisions.at(-1);
  check("the blueprint has a new revision by the person", last.author === "user" && /^Person: /.test(last.reason) && last.changes.some(c => /wish-list/.test(c.text ?? "")), JSON.stringify(last).slice(0, 200));
  await pick(".proj-req-kind", "Requirement");
  await pick(".proj-req-op", "modify");
  await pick(".proj-req-target", "R1");
  await type(".proj-req-text", "Users browse the catalog by category");
  await click(".proj-req-send");
  const first = await txt(".proj-request");
  check("changing a requirement keeps the completed work and marks only its memory Outdated", /Applied/.test(first ?? "") && /Completed work is kept/.test(first ?? "") && boardOf("auto").tasks.every(t => t.state === "Completed"), first);
  await pick(".proj-req-kind", "Feedback");
  check("a request cannot be sent without a target and words", (await disabled(".proj-req-send")) === true);
}

console.log("-- 5: a task that names a deployment is not started until the person authorizes it");
{
  const dep = [task("a", "Deploy to production with kubectl apply", "agent-2", ["R1"], ["C1"], []), task("b", "Build the checkout", "agent-4", ["R2"], ["C2"], ["a"])];
  await setup("ext", dep, "Autonomous");
  await click(".proj-start");
  check("the project stops: it needs attention, no Developer ran", await waitFor(async () => /Needs attention/.test((await status()) ?? ""), 240) && count("DEVA") === 0, await status());
  check("the panel offers the authorization of that action for that task", await exists('.proj-authorize[data-task="task-1"][data-action="Deploy"]'));
  check("even in Autonomous mode nothing was authorized by itself", (boardOf("ext").project?.authorizations ?? []).length === 0);
  await click('.proj-authorize[data-task="task-1"][data-action="Deploy"]');
  check("the authorization is recorded for that task and action", (boardOf("ext").project?.authorizations ?? []).some(a => a.taskId === "task-1" && a.action === "Deploy"), JSON.stringify(boardOf("ext").project?.authorizations));
  await click(".proj-continue");
  check("then the project goes on and completes", await waitFor(async () => (await status()) === "Completed", 240) && count("DEVA") === 1, await status());
  check("the sandbox of the Developer was not widened by the authorization", sandboxOf(execs().find(x => (x.argv.join(" ")).includes("--sandbox"))) !== "danger-full-access");
}

ws.close();
process.exit(process.exitCode ?? 0);
