// Waterfall projects with plan approval (fake Codex, NO Git): the plan waits for the person before anything reaches the backlog, a rejection goes back to the
// Architect with the feedback, approved tasks run one at a time in the project folder, the running agent shows its last 5 events, and the Task Board always
// shows the board of the workflow that is loaded (also while a run is in progress). No AI requests.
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

console.log("-- 1: the Task Board shows the loaded workflow's board, also while a run is in progress");
{
  const slow = { id: "agent-1", type: "agent", x: 460, y: 100, slot: 1, name: "Slow", instructions: "SLOW\nSTUBHANG 20\nSTUBFINAL ok" };
  const wire = [{ from: "requirements", to: "agent-1" }];
  wf("board-a", folder("board-a"), [Rq, slow], wire);
  wf("board-b", folder("board-b"), [Rq, slow], wire);
  await fresh(); await loadFile("board-a");
  await click(".task-open"); await sleep(800);
  check("the board of the first workflow is shown", /Workflow 'board-a'/.test((await txt(".task-board-id")) ?? ""), await txt(".task-board-id"));
  await click(".task-close"); await sleep(400);
  await loadFile("board-b");
  await click(".run-row button"); await sleep(1500);
  check("the second workflow runs", await exists(".canvas.running"));
  await click(".task-open"); await sleep(800);
  check("its Task Board is its own, not the one opened before", /Workflow 'board-b'/.test((await txt(".task-board-id")) ?? ""), await txt(".task-board-id"));
  await click(".task-close"); await sleep(300);
  await click(".stop-btn");
  check("the run stopped", await waitFor(async () => !(await exists(".canvas.running")), 60));
}

console.log("-- 2: a waterfall project: the plan waits for approval, a rejection goes back to the Architect, then one task at a time in the folder");
{
  const SHOP = folder("shop");
  wf("shop", SHOP, [Rq,
    { id: "agent-1", type: "agent", x: 460, y: 100, slot: 1, name: "Architect", instructions: "ARCH\nSTUBFINAL PLAN: the catalog first, then the cart" },
    { id: "agent-2", type: "agent", x: 460, y: 700, slot: 2, name: "Developer", instructions: "DEV\nSTUBMSG working on it\nSTUBFILE add src/a.js\nSTUBCMD 3 0 npm test\nSTUBFINAL implemented", sandbox: "workspace-write" },
    { id: "agent-3", type: "agent", x: 900, y: 100, slot: 3, name: "Reviewer", instructions: 'REV\nSTUBFINAL {"approved": true}', sandbox: "workspace-write" }]);
  fs.writeFileSync(PMFILE, JSON.stringify({ tasks: [
    { key: "a", title: "Build the catalog", description: "d", priority: "Low", acceptanceCriteria: ["lists products"], dependsOn: [], agent: "agent-2" },
    { key: "b", title: "Build the cart", description: "d", priority: "Critical", acceptanceCriteria: ["adds products"], dependsOn: [], agent: "agent-2" }] }));
  fs.rmSync(LOG, { force: true }); fs.rmSync(EXECLOG, { force: true });
  await fresh(); await loadFile("shop");
  await click(".proj-open"); await sleep(1200);
  check("a new project is a Waterfall by default, and the intro says so", (await ev(`document.querySelector('.proj-mode')?.value`)) === "Waterfall" && /one at a time/.test((await txt(".proj-intro")) ?? ""), await ev(`document.querySelector('.proj-mode')?.value`));
  await pick(".proj-architect", "agent-1"); await pick(".proj-reviewer", "agent-3"); await click('.proj-dev-check[data-agent="agent-2"]'); await sleep(400);
  check("no Git repository is needed: Start Project is enabled", (await disabled(".proj-start")) === false && !fs.existsSync(path.join(SHOP, ".git")), await txt(".proj-hint"));
  await click(".proj-start");
  check("the plan waits for approval", await waitFor(() => exists(".proj-plan-approval"), 60) && (await status()) === "Awaiting your approval", await status());
  check("the plan and its two proposed tasks are shown", (await ev(`document.querySelectorAll('.proj-proposed-task').length`)) === 2 && /the catalog first/.test((await txt(".proj-plan-text")) ?? ""));
  check("the phase tracker shows Plan approval as the current step", (await phases()).some(p => p === "Plan approval:current"), JSON.stringify(await phases()));
  check("no Developer has started", !names().includes("DEV") && names().filter(n => n === "ARCH").length === 1, JSON.stringify(names()));
  await click(".proj-close"); await sleep(300);
  await click(".task-open"); await sleep(800);
  check("the Task Board's columns hold nothing yet, and it says a plan waits for approval", (await ev(`document.querySelectorAll('.task-card').length`)) === 0 && /waiting for your approval/.test((await txt(".task-proposed-notice")) ?? ""));
  check("the board file keeps them as Proposed", boardOf("shop").tasks.every(t => t.state === "Proposed"));
  check("Generate tasks and Run tasks wait for the approval", (await disabled(".task-plan")) === true && (await disabled(".task-run")) === true && /waits for your approval/.test((await txt(".task-run-hint")) ?? ""), await txt(".task-run-hint"));
  await click(".task-close"); await sleep(300);
  await click(".proj-open"); await sleep(800);

  await click(".proj-reject-plan");
  check("sending it back needs feedback", (await disabled(".proj-reject-send")) === true);
  await type(".proj-reject-feedback", "smaller tasks please");
  await click(".proj-reject-send");
  check("the Architect planned again with the feedback", await waitFor(async () => names().filter(n => n === "ARCH").length === 2 && (await exists(".proj-plan-approval")), 60)
        && calls().filter(c => c.startsWith("ARCH")).at(-1).includes("smaller tasks please"));
  check("the new proposal replaced the old one", (await ev(`document.querySelectorAll('.proj-proposed-task').length`)) === 2 && boardOf("shop").tasks.filter(t => t.state === "Proposed").length === 2 && boardOf("shop").tasks.length === 2);

  await click(".proj-approve-plan");
  let most = 0, sawLog = false, logRows = 0, logText = "";
  const watching = waitFor(async () => {
    const b = boardOf("shop");
    most = Math.max(most, b.tasks.filter(t => t.state === "InProgress" || t.state === "InReview").length);
    const rows = await ev(`document.querySelectorAll('#node-agent-2 .live-recent-ev').length`);
    if (rows > 0 && !sawLog) { logRows = rows; logText = await txt("#node-agent-2 .live-recent"); sawLog = /npm test/.test(logText) && /src\/a\.js/.test(logText); }
    return (await status()) === "Completed";
  }, 180);
  check("the project is Completed", await watching, await status());
  check("never more than one task at a time", most === 1, String(most));
  check("while the Developer worked, its node showed its last events (at most 5 lines): the command and the file change", sawLog && logRows <= 5, `${logRows} rows: ${logText}`);
  const order = names().filter(n => n === "DEV" || n === "REV");
  check("each task was built and then reviewed before the next; the final review last", JSON.stringify(order) === JSON.stringify(["DEV", "REV", "DEV", "REV", "REV"]), JSON.stringify(order));
  const devCalls = calls().filter(c => c.startsWith("DEV"));
  check("the plan's order: the catalog (Low) before the cart (Critical)", /Build the catalog/.test(devCalls[0]) && /Build the cart/.test(devCalls[1]));
  const ex = execs();
  check("the Developer worked in the folder itself; the final review was read-only there", ex.filter(x => x.agent === "DEV").every(x => cdOf(x).toLowerCase() === SHOP.toLowerCase() && sandboxOf(x) === "workspace-write")
        && sandboxOf(ex.filter(x => x.agent === "REV").at(-1)) === "read-only" && cdOf(ex.filter(x => x.agent === "REV").at(-1)).toLowerCase() === SHOP.toLowerCase());
  check("no Git: no repository, no worktrees, and no merge approval step", !fs.existsSync(path.join(SHOP, ".git")) && !fs.existsSync(SHOP + ".aio-worktrees") && !(await exists(".proj-phase-approval")) && !(await exists(".proj-approval")));
  check("every task is Completed on the board", boardOf("shop").tasks.every(t => t.state === "Completed"));
  check("the panel says where the finished work is", /work is in the Project Workspace/.test((await txt(".proj-done")) ?? ""), await txt(".proj-done"));
}

ws.close();
process.exit(process.exitCode ?? 0);
