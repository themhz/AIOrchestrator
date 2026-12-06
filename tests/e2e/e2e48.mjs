// Checkpoints, restore and undo in a waterfall project (fake Codex, Git available): one checkpoint after each approved task plus the initial one, listed in
// the panel; a secret file the Developer made (.env) is in none of them; a file edited outside the app is listed and needs a SECOND confirmation before a
// restore overwrites it; the restore (typed checkpoint id) brings back the files, the board and stops the project; Undo returns to the later state, the
// outside edit included. No AI requests.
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

console.log("-- 1: two approved tasks leave the initial checkpoint and one per task; the secret file is in none");
const SHOP = folder("cp");
wf("cp", SHOP, [Rq,
  { id: "agent-1", type: "agent", x: 460, y: 100, slot: 1, name: "Architect", instructions: "ARCH\nSTUBFINAL " + J(ARCH) },
  { id: "agent-2", type: "agent", x: 40, y: 700, slot: 2, name: "DevA", instructions: "DEVA\nSTUBFINAL " + J(report("catalog built", ["src/catalog.js"], [], "")) + "\nSTUBWRITE src/catalog.js catalog-v1\nSTUBWRITE .env SECRET=1", sandbox: "workspace-write" },
  { id: "agent-4", type: "agent", x: 460, y: 700, slot: 3, name: "DevB", instructions: "DEVB\nSTUBFINAL " + J(report("checkout built", ["src/checkout.js"], [], "")) + "\nSTUBWRITE src/checkout.js checkout-v1", sandbox: "workspace-write" },
  { id: "agent-3", type: "agent", x: 900, y: 100, slot: 4, name: "Reviewer", instructions: "REV\nSTUBFINAL {\"approved\":true}" }],
  [], "- Users browse the catalog\n- Users pay at checkout");
fs.writeFileSync(PMFILE, J({ tasks: [task("a", "Build the catalog", "agent-2", ["R1"], ["C1"], []), task("b", "Build the checkout", "agent-4", ["R2"], ["C2"], ["a"])], deferred: [] }));
for (const f of [LOG, EXECLOG, E.STUBFAILFILE]) fs.rmSync(f, { force: true });

await fresh(); await loadFile("cp");
await click(".proj-open"); await sleep(1200);
await pick(".proj-architect", "agent-1"); await pick(".proj-reviewer", "agent-3");
await click('.proj-dev-check[data-agent="agent-2"]'); await click('.proj-dev-check[data-agent="agent-4"]'); await sleep(400);
await click(".proj-start");
check("the plan waits for approval", await waitFor(async () => (await disabled(".proj-approve-plan")) === false, 90), await status());
await click(".proj-approve-plan");
check("the project is Completed", await waitFor(async () => (await status()) === "Completed", 240), await status());
await sleep(1500);
await openPanel();
const rows = async () => ev(`JSON.stringify([...document.querySelectorAll('.proj-checkpoint')].map(r=>[r.dataset.id,r.children[1].innerText,r.dataset.kind]))`).then(JSON.parse);
const listed = await rows();
check("the panel lists three checkpoints: the initial one and one per approved task", listed.length === 3 && listed.some(r => r[1] === "initial") && listed.some(r => r[1] === "task-1") && listed.some(r => r[1] === "task-2"), JSON.stringify(listed));
const idOf = t => listed.find(r => r[1] === t)?.[0];
const [C0, C1, C2] = [idOf("initial"), idOf("task-1"), idOf("task-2")];
check("the Developer's files are in the workspace, and so is its secret", read(SHOP, "src/catalog.js") === "catalog-v1" && read(SHOP, "src/checkout.js") === "checkout-v1" && read(SHOP, ".env") === "SECRET=1");
const shadow = shadowOf();
check("the shadow repository lives in the app data, not in the workspace", !!shadow && !shadow.startsWith(SHOP) && !fs.existsSync(path.join(SHOP, ".git")), shadow);
const lastTree = shadow ? git(shadow, "--git-dir", shadow, "ls-tree", "-r", "--name-only", "HEAD") : "";
check("a checkpoint holds the source files and never the .env", /src\/checkout\.js/.test(lastTree) && !/\.env/.test(lastTree), lastTree.replace(/\n/g, " "));
check("the checkpoints' board and memory copies exist next to the index", fs.readdirSync(path.dirname(shadow)).some(n => n.endsWith(".checkpoints")));

console.log("-- 2: a file edited outside the app needs a second confirmation; the restore brings the first task's state back");
fs.writeFileSync(path.join(SHOP, "src", "catalog.js"), "catalog-EDITED-BY-A-PERSON");
await fresh(); await loadFile("cp"); await click(".proj-open"); await sleep(1500); await openPanel();
check("each checkpoint offers Restore", await exists(`.proj-restore[data-id="${C1}"]`));
await click(`.proj-restore[data-id="${C1}"]`);
check("the typed confirmation is required: Restore is disabled until the id is typed", (await disabled(".proj-restore-go")) === true);
await type(".proj-restore-typed", C1);
check("... and enabled once it is typed", (await disabled(".proj-restore-go")) === false);
await click(".proj-restore-go"); await sleep(2500);
check("the outside edit is listed and a second confirmation asked, nothing changed yet", (await exists(".proj-restore-force")) && /src\/catalog\.js/.test((await txt(".proj-restore-external")) ?? "") && read(SHOP, "src/checkout.js") === "checkout-v1" && read(SHOP, "src/catalog.js") === "catalog-EDITED-BY-A-PERSON", await txt(".proj-restore-external"));
await click(".proj-restore-force"); await sleep(3500);
const res = await txt(".proj-restore-result");
check("the restore reports success and offers Undo", /Restored to/.test(res ?? "") && await exists(".proj-undo"), res);
check("the files are those of the first task: the catalog as the Developer made it, no checkout", read(SHOP, "src/catalog.js") === "catalog-v1" && read(SHOP, "src/checkout.js") === null, read(SHOP, "src/catalog.js") + " / " + read(SHOP, "src/checkout.js"));
check("the secret file was never touched by the restore", read(SHOP, ".env") === "SECRET=1");
let b = boardOf("cp");
check("the board is the first task's: task-2 is not completed, and the project is not running", b.tasks.find(t => t.id === "task-1")?.state !== undefined && b.tasks.find(t => t.id === "task-2")?.state !== "Completed" && b.project?.status !== "Running", JSON.stringify(b.tasks.map(t => [t.id, t.state])) + " " + b.project?.status);
check("a 'before a restore' checkpoint was saved (the Undo)", (await rows()).some(r => r[2] === "PreRestore"), JSON.stringify(await rows()));

console.log("-- 3: Undo returns to the later state, the outside edit included");
await click(".proj-undo"); await sleep(3500);
check("the later files are back: the checkout, and the person's own edit", read(SHOP, "src/checkout.js") === "checkout-v1" && read(SHOP, "src/catalog.js") === "catalog-EDITED-BY-A-PERSON", read(SHOP, "src/catalog.js") + " / " + read(SHOP, "src/checkout.js"));
b = boardOf("cp");
check("the board is the later one: task-2 is Completed again", b.tasks.find(t => t.id === "task-2")?.state === "Completed", JSON.stringify(b.tasks.map(t => [t.id, t.state])));
check("the secret file is still there", read(SHOP, ".env") === "SECRET=1");

console.log("-- 4: no restore while an agent is active; after Stop it is offered again, and Continue resumes without repeating the finished task");
const HOLD = folder("cp-hold");
wf("cp-hold", HOLD, [Rq,
  { id: "agent-1", type: "agent", x: 460, y: 100, slot: 1, name: "Architect", instructions: "ARCH\nSTUBFINAL " + J(ARCH) },
  { id: "agent-2", type: "agent", x: 40, y: 700, slot: 2, name: "DevA", instructions: "DEVA\nSTUBFINAL " + J(report("catalog built", ["src/catalog.js"], [], "")) + "\nSTUBWRITE src/catalog.js catalog-v1", sandbox: "workspace-write" },
  { id: "agent-4", type: "agent", x: 460, y: 700, slot: 3, name: "DevB", instructions: "DEVB\nSTUBFINAL " + J(report("checkout built", ["src/checkout.js"], [], "")) + "\nSTUBWRITE src/checkout.js checkout-v1\nSTUBHANG 40", sandbox: "workspace-write" },
  { id: "agent-3", type: "agent", x: 900, y: 100, slot: 4, name: "Reviewer", instructions: "REV\nSTUBFINAL {\"approved\":true}" }],
  [], "- Users browse the catalog\n- Users pay at checkout");
for (const f of [LOG, EXECLOG, E.STUBFAILFILE]) fs.rmSync(f, { force: true });
await fresh(); await loadFile("cp-hold"); await click(".proj-open"); await sleep(1200);
await pick(".proj-architect", "agent-1"); await pick(".proj-reviewer", "agent-3");
await click('.proj-dev-check[data-agent="agent-2"]'); await click('.proj-dev-check[data-agent="agent-4"]'); await sleep(400);
await click(".proj-start");
await waitFor(async () => (await disabled(".proj-approve-plan")) === false, 90); await click(".proj-approve-plan");
check("the second Developer is working", await waitFor(async () => names().includes("DEVB"), 120) && await exists(".proj-running"), await status());
await openPanel();
check("while it works no Restore is offered as clickable", await ev(`[...document.querySelectorAll('.proj-restore')].every(b=>b.disabled)`));
await click(".proj-stop");
check("Stop ends the run", await idle(120), await status());
await fresh(); await loadFile("cp-hold"); await click(".proj-open"); await sleep(1500); await openPanel();
check("afterwards Restore is offered again", await ev(`[...document.querySelectorAll('.proj-restore')].some(b=>!b.disabled)`));
const before = names().filter(n => n === "DEVA").length;
await click(".proj-continue");
await sleep(1500);
check("the finished first task is not implemented again on Continue", names().filter(n => n === "DEVA").length === before && before === 1, String(before));
await click(".proj-stop").catch(() => {});
await idle(120);

ws.close();
process.exit(process.exitCode ?? 0);
