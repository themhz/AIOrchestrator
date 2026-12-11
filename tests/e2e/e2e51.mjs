// The Live Dashboard (Phase 7; fake Codex, waterfall project): the lifecycle ring with the Blueprint permanently at its centre, the active stage highlighted, every stage / task / agent / memory entry
// inspectable, Completed / Verified / Accepted / Outdated / At risk told apart, cost shown once per task, the Project Chat and the requests docked, a bug cycle seen live (iteration 2), accepting an
// unverified change from the dashboard, a narrow screen. Browsing the dashboard makes NO agent call (the stub log does not grow). No AI requests.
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
const memoryOf = name => { const dir = path.join(TDIR, name, "project"); const f = fs.readdirSync(dir).filter(x => x.endsWith(".json") && !x.endsWith(".checkpoints.json") && !x.endsWith(".chat.json"))[0]; return JSON.parse(fs.readFileSync(path.join(dir, f), "utf8")); };
const completionOf = (name, taskId) => memoryOf(name).entries.filter(e => e.key.startsWith("done:") && e.taskId === taskId).at(-1);
const finalReviews = () => calls().filter(c => c.startsWith("REV") && c.includes("Final review")).length;
// what the report concerns is chosen by name in the picker (choosing the kind empties the form); nothing chosen = the app works it out
const report2 = async (kind, text, ...ids) => { await pick(".proj-req-kind", kind); for (const x of ids) await click(`.proj-steer .fp-option[data-id="${x}"] input`); await type(".proj-req-text", text); await click(".proj-req-send"); };
const ask = async question => { await type(".proj-chat-input", question); await click(".proj-chat-send"); return await txt(".proj-chat-log"); };
const openChanges = async () => { await ev(`document.querySelector('.proj-changes')?.setAttribute('open','')`); await sleep(300); };

const shot = async n => { if (E.AIO_SHOT) fs.writeFileSync(E.AIO_SHOT + "-" + n + ".png", Buffer.from((await send("Page.captureScreenshot", { format: "png" })).result.data, "base64")); };
const dashOpen = async () => { await click(".proj-dashboard"); await waitFor(async () => await exists(".dash-panel"), 20); await sleep(500); };
const dashClose = async () => { await click(".dash-close"); await sleep(500); };
const tab = async name => { await click(`.dash-tab[data-tab="${name}"]`); await sleep(400); };
const inspect = () => ev(`document.querySelector('.dash-inspect')?.innerText ?? ''`);
const segState = stage => ev(`document.querySelector('.dash-seg[data-stage="${stage}"]')?.dataset.state ?? null`);
const stageNode = stage => `.dash-seg[data-stage="${stage}"]`;

console.log("-- 1: a finished project: the ring, the Blueprint at its centre, nothing active");
{
  await setup("dash", twoTasks, "Supervised");
  await click(".proj-start");
  check("the plan waits for approval", await waitFor(async () => (await disabled(".proj-approve-plan")) === false, 90), await status());
  await click(".proj-approve-plan");
  await waitIdle("the project is built");
  check("the project is Completed", (await status()) === "Completed", await status());
  await dashOpen();
  check("the dashboard replaces the project panel (one set of controls)", (await exists(".dash-panel")) && !(await exists(".proj-close")) && (await exists(".dash-chat, .proj-chat")) );
  check("six stages on the ring and the Blueprint at the centre", (await ev(`document.querySelectorAll('.dash-seg').length`)) === 6 && (await exists(".dash-center")) && /PROJECT BLUEPRINT/.test((await ev(`document.querySelector('.dash-center')?.textContent`)) ?? ""));
  await shot("finished");
  const states = [];
  for (const s of ["Requirements", "Architecture", "Plan", "Execute", "Verify", "Change"]) states.push(await segState(s));
  check("a finished project: every stage Done, Change is available, no stage is active", states.slice(0, 5).every(s => s === "done") && states[5] === "idle" && !(await exists(".dash-seg.is-active")), states.join());
  const strip = (await txt(".dash-strip")) ?? "";
  check("the strip: Completed, 2 of 2 tasks verified, Iteration 1, the cost so far", /Completed/.test(strip) && /2 of 2 tasks verified/.test(strip) && /Iteration 1/.test(strip) && /credits/.test(strip), strip);
  check("both tasks are Verified in the graph (icon, word and colour)", (await ev(`[...document.querySelectorAll('.dash-node')].every(n => n.dataset.standing === 'verified' && /Verified/.test(n.textContent))`)) && (await ev(`document.querySelectorAll('.dash-node').length`)) === 2);
  check("the dependency of task-2 on task-1 is drawn", (await ev(`document.querySelectorAll('.dash-edge').length`)) === 1);
  check("the dashboard is dark like the rest of the app", (await ev(`getComputedStyle(document.querySelector('.dash-panel')).backgroundImage.includes('rgb(29, 33, 39)') || getComputedStyle(document.querySelector('.dash-panel')).backgroundColor !== 'rgb(255, 255, 255)'`)));
}

console.log("-- 1b: Dashboard -> View latest Final Review");
{
  const agentsBefore = names().length;
  await click(".dash-final-review"); await sleep(900);
  const card = (await txt(".hist-panel .hist-final")) ?? "";
  check("View latest Final Review opens straight on the pinned verdict", /Latest Final Review/.test(card) && /Approved/.test(card), card.slice(0, 200));
  check("it is over the dashboard and can be used", await ev(`(()=>{const r=document.querySelector('.hist-final-copy').getBoundingClientRect(); return !!document.elementFromPoint(r.left+r.width/2, r.top+r.height/2)?.closest('.hist-panel')})()`));
  const kinds = await ev(`[...new Set([...document.querySelectorAll('.hist-kind')].map(e => e.textContent.trim()))].join()`);
  check("the steps are told apart: Architecture, Planning, Implementation, Task Review, Final Review", ["Architecture", "Planning", "Implementation", "Task Review", "Final Review"].every(k => kinds.includes(k)), kinds);
  const titles = await ev(`[...document.querySelectorAll('.hist-step-name')].map(e => e.textContent).join(' | ')`);
  check("tasks are named by their titles", titles.includes("Build the catalog") && titles.includes("Build the checkout"), titles);
  check("the newest step is first (the Final Review)", (await ev(`document.querySelector('.hist-step .hist-kind').textContent.trim()`)) === "Final Review");
  await shot("final-review");
  await click(".hist-close"); await sleep(400);
  check("closing the history returns to the dashboard; no agent was asked", (await exists(".dash-panel")) && !(await exists(".hist-panel")) && names().length === agentsBefore, `${names().length}/${agentsBefore}`);
}

console.log("-- 2: inspect a stage, a task, an agent, a memory entry, the Blueprint: no agent is ever asked");
{
  const calls0 = names().length;
  await click(stageNode("Execute"));
  let t = await inspect();
  check("a stage shows its state and its tasks", /Execute/.test(t) && /Done/.test(t), t.slice(0, 160));
  await click(stageNode("Verify"));
  t = await inspect();
  check("Verify shows the verified count and the evidence", /2 of 2 task\(s\) verified/.test(t), t.slice(0, 200));
  await click('.dash-node[data-task="task-1"]');
  t = await inspect();
  check("a task shows what it IS and why, its criteria, its dependents and its memory entries", /task-1/.test(t) && /Verified/.test(t) && /Approved by the Reviewer/.test(t) && /needed by/i.test(t) && /acceptance criteria/i.test(t) && /memory/i.test(t), t.slice(0, 260));
  check("the dependent is a link: click task-2 from the inspector", await (async () => { await click('.dash-inspect .dash-chipbtn[data-task="task-2"]'); return /task-2/.test((await txt(".dash-inspect h3")) ?? ""); })());
  await click(".dash-center");
  t = await inspect();
  check("the Blueprint at the centre: the revision and what it is", /Project Blueprint/.test(t) && /Revision \d+/.test(t), t.slice(0, 200));
  if (await exists(".dash-agent")) { await click(".dash-agent"); check("an agent can be inspected (idle when nothing runs)", /Idle|Working/.test(await inspect()), (await inspect()).slice(0, 120)); }
  await tab("memory");
  check("the memory lists its entries, each with a status", (await ev(`document.querySelectorAll('.dash-mem').length`)) > 0 && (await ev(`[...document.querySelectorAll('.dash-mem')].some(m => m.dataset.status === 'verified')`)));
  await click(".dash-mem");
  t = await inspect();
  check("a memory entry shows its layer, source, status and text", /Verified|Assumed|Approved|Proposed|Outdated/.test(t) && /source/.test(t), t.slice(0, 200));
  await click('.dash-filter[data-filter="Outdated"]');
  check("the memory filter hides what does not match", (await ev(`document.querySelectorAll('.dash-mem').length`)) === 0);
  await tab("blueprint");
  check("the Blueprint tab lists requirements and a revision history", (await ev(`document.querySelectorAll('.dash-req').length`)) >= 2 && (await ev(`document.querySelectorAll('.dash-revision').length`)) >= 1);
  await tab("safety");
  check("the Safety tab is the existing checkpoints and evidence (with the Restore control and its confirmation)", (await exists(".proj-checkpoints")) && (await ev(`document.querySelectorAll('.proj-checkpoint').length`)) >= 2 && (await exists(".proj-restore")));
  await click(".proj-restore");
  check("Restore asks for the typed id and does nothing by itself", (await exists(".proj-restore-confirm")) && (await disabled(".proj-restore-go")) === true && names().length === calls0);
  await click(".proj-restore-cancel");
  await tab("tasks");
  check("browsing the dashboard made no agent call", names().length === calls0, `${names().length}/${calls0}`);
}

console.log("-- 3: cost: every credit once, per task, with the overhead apart");
{
  await tab("cost");
  const tiles = (await txt(".dash-tiles")) ?? "";
  check("the tiles: total, per verified task, spend on tasks not verified, overhead", /total/i.test(tiles) && /per verified task/i.test(tiles) && /not verified/i.test(tiles) && /overhead/i.test(tiles), tiles.replace(/\s+/g, " ").slice(0, 200));
  check("one row per task, none for anything else", (await ev(`document.querySelectorAll('.dash-costrow').length`)) === 2);
  await click('.dash-costrow[data-task="task-2"]');
  check("a cost row selects its task", /task-2/.test((await txt(".dash-inspect h3")) ?? ""));
  await tab("tasks");
}

console.log("-- 4: the Project Chat and the requests are in the dashboard; a bug cycle is seen live");
{
  check("the chat and the request form are docked", (await exists(".dash-col-dock .proj-chat")) && (await exists(".dash-col-dock .proj-steer")));
  const before = names().length, devA = count("DEVA");
  const answer = await ask("what is the progress?");
  check("the chat answers from the stored data in the dashboard (no agent call)", /task|Completed|complete/i.test(answer ?? "") && names().length === before, (answer ?? "").slice(-160));
  await report2("Bug", "The catalog page shows no prices", "task-1");
  check("the report is analysed at once: the Change stage needs you and is the active stage", await waitFor(async () => (await segState("Change")) === "needsyou", 30) && (await exists(`${stageNode("Change")}.is-active`)), String(await segState("Change")));
  await shot("planned");
  await tab("changes");
  check("the Changes tab shows the planned change; the dependent task-2 is At risk in the graph", (await exists('.proj-change[data-id="CH1"][data-status="Planned"]')));
  await tab("tasks");
  check("task-2 (the dependent) is At risk, task-1 is still Verified (nothing is touched before the approval)", (await ev(`document.querySelector('.dash-node[data-task="task-2"]').dataset.standing`)) === "atrisk" && (await ev(`document.querySelector('.dash-node[data-task="task-1"]').dataset.standing`)) === "verified");
  await tab("changes");
  await click(".proj-change-approve");
  check("approved: the touched task is Outdated while its fix runs, Execute is the active stage, Iteration 2", await waitFor(async () => (await txt(".dash-strip") ?? "").includes("Iteration 2"), 60), (await txt(".dash-strip") ?? "").slice(0, 120));
  await waitFor(async () => count("DEVA") === devA + 1, 180);
  check("(the corrective task ran: only the touched task's Developer)", count("DEVA") === devA + 1);
  check("the project completes again; the change is Verified and the five states are back to Verified", await waitFor(async () => (await txt(".dash-strip") ?? "").includes("Completed") && (await ev(`[...document.querySelectorAll('.dash-node')].every(n => n.dataset.standing === 'verified')`)), 180), (await txt(".dash-strip") ?? "").slice(0, 160));
  check("the corrective task is folded into task-1's cost, not a row of its own", (await (async () => { await tab("cost"); return await ev(`document.querySelectorAll('.dash-costrow').length === 2 && /includes task-3/.test(document.querySelector('.dash-costrow[data-task="task-1"]')?.innerText ?? '')`); })()));
  await tab("tasks");
}

console.log("-- 4b: the history of the bug cycle is grouped by iteration");
{
  await click(".dash-final-review"); await sleep(900);
  const groups = await ev(`[...document.querySelectorAll('.hist-iteration')].map(e => e.textContent.trim()).join(' | ')`);
  check("iteration 2 (the bug fix) above iteration 1", /Iteration 2 · Bug CH1[^|]*\|.*Iteration 1 · Initial build/.test(groups), groups);
  check("the corrective work is shown as a Correction", await ev(`[...document.querySelectorAll('.hist-kind')].some(e => e.textContent.trim() === 'Correction')`));
  await click(".hist-close"); await sleep(400);
}

console.log("-- 5: an unverified change: the project is not Completed; accepting it from the dashboard");
{
  await dashClose();
  await click(".proj-close");
  // the stored state of a change whose fix could not be verified again: the project needs attention, the dependent is still At risk
  const dir = path.join(TDIR, "dash"); const file = path.join(dir, fs.readdirSync(dir).find(f => f.endsWith(".json")));
  const b = JSON.parse(fs.readFileSync(file, "utf8"));
  const ch = b.project.changes[0];
  Object.assign(b.project, { status: "NeedsAttention", phase: "Execution", completedAt: null, message: "CH1: task-1 cannot be verified again - a required test was not carried over and passed." });
  Object.assign(ch, { status: "Fixing", note: null, settled: false, reVerified: [], notReVerified: ["task-1"] });
  ch.atRisk = [{ taskId: "task-2", state: "At risk", why: "the fix touched what it depends on" }];
  fs.writeFileSync(file, JSON.stringify(b));
  await fresh(); await loadFile("dash"); await click(".proj-open"); await sleep(1200);
  await dashOpen();
  const before = names().length;
  const strip = (await txt(".dash-strip")) ?? "";
  const why = (await txt(".dash-situation")) ?? "";
  check("the strip says Needs attention (not Completed) and the report names why", /Needs attention/.test(strip) && !/Completed/.test(strip) && /cannot be verified again/.test(why) && /Review the unverified change/.test(why), strip.slice(0, 200) + " :: " + why.slice(0, 400));
  check("the dependent shows At risk (not Verified); the other task is Verified", (await ev(`document.querySelector('.dash-node[data-task="task-2"]').dataset.standing`)) === "atrisk" && (await ev(`document.querySelector('.dash-node[data-task="task-1"]').dataset.standing`)) !== "atrisk");
  await tab("changes");
  check("the unverified change offers the person's decision", await exists(".proj-change-accept"), (await txt(".proj-changes")) ?? "");
  await shot("attention");
  await click(".proj-change-accept");
  check("accepted: the project goes on to Completed by itself", await waitFor(async () => (await txt(".dash-strip") ?? "").includes("Completed"), 90), (await txt(".dash-strip") ?? "").slice(0, 160));
  check("no agent ran for it", names().length === before, `${names().length}/${before}`);
  const after = JSON.parse(fs.readFileSync(file, "utf8"));
  check("stored as Accepted (never Verified), settled, still At risk", after.project.changes[0].status === "Accepted" && after.project.changes[0].settled === true && after.project.changes[0].atRisk[0].state === "At risk" && after.project.status === "Completed", JSON.stringify(after.project.changes[0].status));
  await tab("tasks");
  check("task-2 stays At risk after the project completed: Accepted work is not shown as Verified", (await ev(`document.querySelector('.dash-node[data-task="task-2"]').dataset.standing`)) === "atrisk");
  check("the strip shows the At risk count", /At risk/.test((await txt(".dash-strip")) ?? ""));
}

console.log("-- 6: a narrow screen: one column, nothing cut off");
{
  await send("Emulation.setDeviceMetricsOverride", { width: 760, height: 1100, deviceScaleFactor: 1, mobile: false });
  await sleep(600);
  const cols = await ev(`getComputedStyle(document.querySelector('.dash-grid')).gridTemplateColumns.split(' ').length`);
  const fits = await ev(`(()=>{const r=document.querySelector('.dash-panel').getBoundingClientRect(); return r.left >= 0 && r.right <= window.innerWidth + 1})()`);
  check("a single column, the panel fits the screen, the ring is still there", cols === 1 && fits && (await exists(".dash-ring")), `${cols} ${fits}`);
  check("the chat is still reachable", await exists(".dash-col-dock .proj-chat"));
  await send("Emulation.setDeviceMetricsOverride", { width: 1500, height: 1700, deviceScaleFactor: 1, mobile: false });
}

ws.close();
process.exit(process.exitCode ?? 0);
