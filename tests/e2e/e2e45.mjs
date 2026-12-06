// The project memory in the Project panel (fake Codex, NO Git): after a waterfall project the "Blueprint and memory" section shows the requirements
// captured from the Requirements text (R1, R2: extracted, Assumed) and the approved plan (Approved) and completed tasks (Verified); it is read back after a
// reload, and its file lives in the app data, never in the project folder. A page that shows a running project shows its memory as it grows, also
// after a reload. No AI requests.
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

const Rq = { id: "requirements", type: "requirements", x: 40, y: 100, slot: 0 };
const wf = (name, workspace, ns, connections = [], requirements = "build a small shop") => fs.writeFileSync(path.join(WDIR, name + ".json"), JSON.stringify({ version: 1, requirements, workspace, nodes: ns, connections }));
const folder = name => { const d = path.join(WS, name); fs.mkdirSync(d, { recursive: true }); return d; };
fs.mkdirSync(WDIR, { recursive: true });

await send("Page.enable");
await send("Emulation.setDeviceMetricsOverride", { width: 1500, height: 1700, deviceScaleFactor: 1, mobile: false });

// the "Blueprint and memory" section as shown: its summary, the requirements and the entries of two layers (status class | text)
const memory = async () => {
  if (!(await exists("details.proj-memory"))) return null;
  await ev(`document.querySelector('details.proj-memory').open = true`); await sleep(300);
  return ev(`(()=>{const d=document.querySelector('details.proj-memory');const layer=l=>[...d.querySelectorAll('.proj-layer[data-layer="'+l+'"] .proj-entry')].map(e=>e.querySelector('.proj-entry-status')?.className+'|'+e.innerText);
    return {summary:d.querySelector('summary').innerText, reqs:[...d.querySelectorAll('.proj-req')].map(r=>r.innerText), task:layer('Task'), arch:layer('Architecture')}})()`);
};

const SHOP = folder("shop");
console.log("-- 1: a waterfall project fills the project memory, shown read-only in the Project panel");
{
  wf("shop", SHOP, [Rq,
    { id: "agent-1", type: "agent", x: 460, y: 100, slot: 1, name: "Architect", instructions: "ARCH\nSTUBFINAL PLAN: the catalog first, then the checkout" },
    { id: "agent-2", type: "agent", x: 460, y: 700, slot: 2, name: "Developer", instructions: "DEV\nSTUBFILE add src/a.js\nSTUBFINAL implemented", sandbox: "workspace-write" },
    { id: "agent-3", type: "agent", x: 900, y: 100, slot: 3, name: "Reviewer", instructions: 'REV\nSTUBFINAL {"approved": true}', sandbox: "workspace-write" }],
    [], "- Users browse the catalog\n- Users pay at checkout");
  fs.writeFileSync(PMFILE, JSON.stringify({ tasks: [
    { key: "a", title: "Build the catalog", description: "d", priority: "Medium", acceptanceCriteria: ["lists products"], dependsOn: [], agent: "agent-2" },
    { key: "b", title: "Build the checkout", description: "d", priority: "Medium", acceptanceCriteria: ["takes payment"], dependsOn: [], agent: "agent-2" }] }));
  await fresh(); await loadFile("shop");
  await click(".proj-open"); await sleep(1200);
  await pick(".proj-architect", "agent-1"); await pick(".proj-reviewer", "agent-3"); await click('.proj-dev-check[data-agent="agent-2"]'); await sleep(400);
  await click(".proj-start");
  check("the plan waits for approval", await waitFor(async () => (await disabled(".proj-approve-plan")) === false, 60), await status());
  await click(".proj-approve-plan");
  check("the project is Completed", await waitFor(async () => (await status()) === "Completed", 180), await status());

  const shown = await memory();
  check("the panel has a Blueprint and memory section", shown !== null);
  check("its summary counts the requirements", /2 requirements/.test(shown?.summary ?? ""), shown?.summary);
  check("the requirements carry stable IDs, in order", shown?.reqs.length === 2 && /^R1\b/.test(shown.reqs[0]) && /catalog/.test(shown.reqs[0]) && /^R2\b/.test(shown.reqs[1]), JSON.stringify(shown?.reqs));
  check("extracted requirements are shown as Assumed, not verified", shown?.reqs.every(r => /Assumed/i.test(r)), JSON.stringify(shown?.reqs));
  check("both completed tasks are Verified task entries", shown?.task.length === 2 && shown.task.every(t => /status-verified/.test(t)), JSON.stringify(shown?.task));
  check("the approved plan is an Approved architecture entry (approval is never verification)", shown?.arch.length === 1 && /status-approved/.test(shown.arch[0]) && /the catalog first/.test(shown.arch[0]), JSON.stringify(shown?.arch));

  await fresh(); await loadFile("shop");
  await click(".proj-open"); await sleep(1200);
  const again = await memory();
  check("after a reload the same memory is shown", again?.summary === shown?.summary && JSON.stringify(again?.reqs) === JSON.stringify(shown?.reqs) && again?.task.length === 2, again?.summary);
  const stores = fs.existsSync(path.join(TDIR, "shop", "project")) ? fs.readdirSync(path.join(TDIR, "shop", "project")).filter(f => f.endsWith(".json") && !f.endsWith(".checkpoints.json")) : [];
  const inWorkspace = fs.readdirSync(SHOP, { recursive: true }).filter(f => String(f).endsWith(".json"));
  check("its file is in the app's data, not in the project folder", stores.length === 1 && inWorkspace.length === 0, JSON.stringify({ stores, inWorkspace }));

  // the person moves task-1 back to Pending outside any project run: the panel must not keep calling it Verified
  const shopDir = path.join(TDIR, "shop"), boardFile = path.join(shopDir, fs.readdirSync(shopDir).find(f => f.endsWith(".json")));
  const b = JSON.parse(fs.readFileSync(boardFile, "utf8"));
  b.tasks.find(t => t.id === "task-1").state = "Pending";
  fs.writeFileSync(boardFile, JSON.stringify(b));
  await fresh(); await loadFile("shop");
  await click(".proj-open"); await sleep(1200);
  const moved = await memory();
  check("a task moved back to Pending is shown Outdated at once; the other stays Verified", moved?.task.filter(t => /status-outdated/.test(t)).length === 1 && moved.task.filter(t => /status-verified/.test(t)).length === 1, JSON.stringify(moved?.task));
}

console.log("-- 2: a page that shows a running project shows its memory as it grows, also after a reload");
{
  const LIVE = folder("live");
  wf("live", LIVE, [Rq,
    { id: "agent-1", type: "agent", x: 460, y: 100, slot: 1, name: "Architect", instructions: "ARCH\nSTUBFINAL PLAN: first the list, then the export" },
    { id: "agent-2", type: "agent", x: 40, y: 700, slot: 2, name: "Quick", instructions: "QUICK\nSTUBFINAL implemented", sandbox: "workspace-write" },
    { id: "agent-4", type: "agent", x: 460, y: 700, slot: 3, name: "Slow", instructions: "SLOW\nSTUBFINAL implemented\nSTUBHANG 30", sandbox: "workspace-write" },
    { id: "agent-3", type: "agent", x: 900, y: 100, slot: 4, name: "Reviewer", instructions: 'REV\nSTUBFINAL {"approved": true}', sandbox: "workspace-write" }],
    [], "- Users see the list\n- Users export the list");
  fs.writeFileSync(PMFILE, JSON.stringify({ tasks: [
    { key: "a", title: "Build the list", description: "d", priority: "Medium", acceptanceCriteria: ["lists"], dependsOn: [], agent: "agent-2" },
    { key: "b", title: "Build the export", description: "d", priority: "Medium", acceptanceCriteria: ["exports"], dependsOn: [], agent: "agent-4" }] }));
  fs.rmSync(LOG, { force: true });
  await fresh(); await loadFile("live");
  await click(".proj-open"); await sleep(1200);
  await pick(".proj-architect", "agent-1"); await pick(".proj-reviewer", "agent-3");
  await click('.proj-dev-check[data-agent="agent-2"]'); await click('.proj-dev-check[data-agent="agent-4"]'); await sleep(400);
  await click(".proj-start");
  check("(the plan waits for approval)", await waitFor(async () => (await disabled(".proj-approve-plan")) === false, 60), await status());
  await click(".proj-approve-plan");
  check("(task-1 is done and the slow task-2 runs)", await waitFor(() => boardOf("live").tasks.find(t => t.id === "task-1")?.state === "Completed" && names().includes("SLOW"), 60), JSON.stringify(boardOf("live").tasks.map(t => t.state)));
  // (read without opening the section: its content is in the page either way)
  const task1Shown = () => ev(`[...document.querySelectorAll('details.proj-memory .proj-layer[data-layer="Task"] .proj-entry')].some(e => e.querySelector('.status-verified') && e.textContent.includes('task-1'))`);
  const growing = await waitFor(task1Shown, 10);
  check("while the project runs, the page shows task-1's completion in the memory", growing && (await exists(".proj-running")), JSON.stringify((await memory())?.task));
  await send("Page.reload"); await sleep(4000);
  check("(after a reload the page takes the running project over)", await waitFor(() => exists(".proj-running"), 20));
  const adopted = await memory();
  check("... and shows its current memory at once: R1, R2, the approved plan and task-1", adopted?.reqs.length === 2 && adopted.arch.some(a => /status-approved/.test(a)) && adopted.task.some(t => /status-verified/.test(t) && /task-1/.test(t)), JSON.stringify(adopted));
  check("(the project completes)", await waitFor(async () => (await status()) === "Completed", 120), await status());
}

ws.close();
process.exit(process.exitCode ?? 0);
