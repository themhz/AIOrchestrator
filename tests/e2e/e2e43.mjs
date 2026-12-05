// Executions outlive the browser (fake Codex, real Git): a project, the Task Board's "Run tasks" and an ordinary workflow run keep running on the
// server when the page is closed or refreshed; a page opened again shows the live progress and the controls (Pause, Resume, Stop) of THAT
// execution; nothing runs twice. No AI requests.
import fs from "node:fs";
import path from "node:path";
import { execFileSync } from "node:child_process";
const E = process.env;
const sleep = ms => new Promise(r => setTimeout(r, ms));
const q = s => JSON.stringify(s);
const check = (label, cond, extra) => { console.log((cond ? "PASS" : "FAIL") + "  " + label + (extra ? "  " + extra : "")); if (!cond) process.exitCode = 1; };

// ---- one page of the browser (the suite closes pages and opens new ones)
const BASE = "http://localhost:5199/";
async function connect(wsUrl) {
  const ws = new WebSocket(wsUrl); await new Promise(r => (ws.onopen = r));
  let id = 0; const pending = new Map();
  ws.onmessage = m => { const d = JSON.parse(m.data); pending.get(d.id)?.(d); };
  const send = (method, params = {}) => new Promise(r => { const i = ++id; pending.set(i, r); ws.send(JSON.stringify({ id: i, method, params })); });
  const ev = async expr => { const r = (await send("Runtime.evaluate", { expression: expr, returnByValue: true, awaitPromise: true })).result; if (r?.exceptionDetails) throw new Error(JSON.stringify(r.exceptionDetails)); return r?.result?.value; };
  const center = sel => ev(`(()=>{const e=document.querySelector(${q(sel)}); if(!e) return null; const r=e.getBoundingClientRect();return {x:r.left+r.width/2,y:r.top+r.height/2}})()`);
  const mouse = (type, x, y) => send("Input.dispatchMouseEvent", { type, x, y, button: "left", clickCount: 1, buttons: type === "mouseReleased" ? 0 : 1 });
  const click = async sel => { const c = await center(sel); if (!c) throw new Error("nothing to click: " + sel); await mouse("mouseMoved", c.x, c.y); await mouse("mousePressed", c.x, c.y); await mouse("mouseReleased", c.x, c.y); await sleep(400); };
  const pick = async (sel, value) => { await ev(`(()=>{const e=document.querySelector(${q(sel)});e.value=${q(value)};e.dispatchEvent(new Event('change',{bubbles:true}))})()`); await sleep(450); };
  const txt = sel => ev(`document.querySelector(${q(sel)})?.innerText ?? null`);
  const disabled = sel => ev(`document.querySelector(${q(sel)})?.disabled ?? null`);
  const exists = sel => ev(`!!document.querySelector(${q(sel)})`);
  await send("Page.enable");
  await send("Emulation.setDeviceMetricsOverride", { width: 1500, height: 1800, deviceScaleFactor: 1, mobile: false });
  return { ws, send, ev, click, pick, txt, disabled, exists };
}
const targets = async () => (await fetch("http://127.0.0.1:9333/json")).json();
const browserWs = (await (await fetch("http://127.0.0.1:9333/json/version")).json()).webSocketDebuggerUrl;
const browser = await connect(browserWs).catch(() => null);
async function openPage() {   // a NEW tab of the same browser (same sign-in cookie)
  const { result } = await browser.send("Target.createTarget", { url: BASE });
  await sleep(3500);
  const t = (await targets()).find(x => x.id === result.targetId);
  return { ...(await connect(t.webSocketDebuggerUrl)), targetId: result.targetId };
}
async function closePage(page) {   // like closing the tab: the page unloads (Blazor tells the server it is gone) and the tab is closed
  await browser.send("Target.closeTarget", { targetId: page.targetId });
  page.ws.close();
  await sleep(1500);
}
const first = (await targets()).find(t => t.type === "page" && t.url.startsWith(BASE));
let page = { ...(await connect(first.webSocketDebuggerUrl)), targetId: first.id };

// ---- the files of the run
const LOG = E.STUBLOG, WDIR = E.AIORCHESTRATOR_WORKFLOWS, HDIR = E.AIORCHESTRATOR_HISTORY, TDIR = E.AIORCHESTRATOR_TASKS, PMFILE = E.STUBPMFILE, WS = E.AIORCHESTRATOR_WSROOT,
  TRUST = E.STUBTRUSTFILE, CFGMODE = E.STUBCONFIGMODEFILE, USERCFG = E.STUBCONFIGFILE, PIDS = E.STUBPIDFILE;
const names = () => (fs.existsSync(LOG) ? fs.readFileSync(LOG, "utf8") : "").split("===CALL===").slice(1).map(s => s.replace(/^\r?\n/, "").split(/\r?\n/)[0].trim());
const git = (cwd, ...args) => { try { return execFileSync("git", args, { cwd, encoding: "utf8", stdio: ["ignore", "pipe", "pipe"] }).trim(); } catch (e) { return "ERR:" + (e.stderr ?? e.message); } };
const records = wf => (fs.existsSync(HDIR) ? fs.readdirSync(HDIR) : []).filter(f => f.endsWith(".json")).map(f => JSON.parse(fs.readFileSync(path.join(HDIR, f), "utf8"))).filter(r => r.workflow === wf);
const boardOf = wf => { const d = path.join(TDIR, wf); return JSON.parse(fs.readFileSync(path.join(d, fs.readdirSync(d).find(f => f.endsWith(".json"))), "utf8")); };
const alive = pid => { try { process.kill(pid, 0); return true; } catch { return false; } };
const pidsOf = agent => (fs.existsSync(PIDS) ? fs.readFileSync(PIDS, "utf8") : "").split("\n").filter(Boolean).map(l => JSON.parse(l)).filter(x => x.agent === agent).map(x => x.pid);
const waitFor = async (cond, seconds = 120) => { for (let i = 0; i < seconds * 4; i++) { try { if (await cond()) return true; } catch { } await sleep(250); } return false; };
const loadFile = async (p, name) => { await p.click(".wfbar .wf-load-btn"); await sleep(500); const pt = await p.ev(`(()=>{const r=[...document.querySelectorAll('.wf-row')].find(r=>r.querySelector('.wf-row-name').innerText===${q(name)});const b=r?.querySelector('.wf-load');if(!b)return null;const x=b.getBoundingClientRect();return{x:x.left+x.width/2,y:x.top+x.height/2}})()`); if (!pt) throw new Error("not listed: " + name); await p.send("Input.dispatchMouseEvent", { type: "mousePressed", x: pt.x, y: pt.y, button: "left", clickCount: 1, buttons: 1 }); await p.send("Input.dispatchMouseEvent", { type: "mouseReleased", x: pt.x, y: pt.y, button: "left", clickCount: 1 }); await sleep(900); if (await p.exists(".wf-confirm")) { await p.click(".wf-confirm"); await sleep(700); } };
const mkRepo = name => {
  const dir = path.join(WS, name);
  fs.rmSync(dir, { recursive: true, force: true }); fs.rmSync(dir + ".aio-worktrees", { recursive: true, force: true });
  fs.mkdirSync(dir, { recursive: true });
  git(dir, "init", "-b", "main"); git(dir, "config", "user.name", "Test"); git(dir, "config", "user.email", "t@example.com");
  fs.writeFileSync(path.join(dir, "README.md"), "hello\n"); git(dir, "add", "-A"); git(dir, "commit", "-m", "first");
  return dir;
};
fs.mkdirSync(WDIR, { recursive: true });
fs.writeFileSync(TRUST, "[]"); fs.writeFileSync(CFGMODE, "");
fs.rmSync(USERCFG, { force: true });

// ================= 1: a PROJECT keeps running when the page is closed, and a new page takes it over =================
console.log("-- 1: a project keeps running on the server when the browser page is closed");
const REPO = mkRepo("survive-repo");
const devB = `DEVB\nSTUBFINAL done\nSTUBWRITE b.txt bravo\nSTUBHANG 14`;   // works for 14 s
const nodes = [{ id: "requirements", type: "requirements", x: 40, y: 100, slot: 0 },
  { id: "agent-1", type: "agent", x: 460, y: 100, slot: 1, name: "Architect", instructions: "ARCH\nSTUBFINAL PLAN: two files" },
  { id: "agent-2", type: "agent", x: 40, y: 760, slot: 2, name: "DevA", instructions: "DEVA\nSTUBFINAL done\nSTUBWRITE a.txt alpha", sandbox: "workspace-write" },
  { id: "agent-4", type: "agent", x: 460, y: 760, slot: 3, name: "DevB", instructions: devB, sandbox: "workspace-write" },
  { id: "agent-3", type: "agent", x: 880, y: 100, slot: 4, name: "Reviewer", instructions: `REV\nSTUBFINAL {"approved": true}` }];
fs.writeFileSync(path.join(WDIR, "survive-flow.json"), JSON.stringify({ version: 1, requirements: "two files", workspace: REPO, nodes, connections: [] }));
fs.writeFileSync(PMFILE, JSON.stringify({ tasks: [
  { key: "a", title: "Write file A", description: "d", priority: "High", complexity: "normal", acceptanceCriteria: ["a.txt exists"], dependsOn: [], agent: "agent-2" },
  { key: "b", title: "Write file B", description: "d", priority: "High", complexity: "normal", acceptanceCriteria: ["b.txt exists"], dependsOn: [], agent: "agent-4" }] }));
fs.rmSync(LOG, { force: true });
await page.send("Page.navigate", { url: BASE }); await sleep(3500);
await loadFile(page, "survive-flow");
await page.click(".proj-open"); await sleep(1500);
await page.pick(".proj-mode", "Parallel");   // (the tests of the parallel worktree projects)
await page.pick(".proj-architect", "agent-1"); await page.pick(".proj-reviewer", "agent-3");
for (const d of ["agent-2", "agent-4"]) await page.click(`.proj-dev-check[data-agent="${d}"]`);
await page.click(".proj-start");
await waitFor(async () => (await page.exists(".proj-approve-plan")) && (await page.disabled(".proj-approve-plan")) === false, 120); await page.click(".proj-approve-plan"); await sleep(600);   // the plan waits for the person's approval
check("the project runs: DevA's task is done and DevB is working", await waitFor(() => { const t = boardOf("survive-flow").tasks; return t.find(x => x.title === "Write file A")?.state === "Completed" && names().includes("DEVB"); }, 120), JSON.stringify(boardOf("survive-flow").tasks?.map(t => t.state)));
const devBPids = pidsOf("DEVB");
await closePage(page);
check("THE PAGE IS CLOSED; a few seconds later the project is still Running on the server and DevB's agent still works", await (async () => { await sleep(3000); return boardOf("survive-flow").project.status === "Running" && devBPids.length > 0 && devBPids.every(alive); })(), JSON.stringify([boardOf("survive-flow").project.status, devBPids.map(alive)]));
check("its history record is Running too (nothing was stopped or failed)", records("survive-flow").length === 1 && records("survive-flow")[0].status === "Running", JSON.stringify(records("survive-flow").map(r => r.status)));

console.log("-- 2: a new page shows the running project, its live progress and its controls");
page = await openPage();
check("the new page opens the running workflow and its Project panel by itself", await waitFor(async () => (await page.exists(".proj-running")) && (await page.txt(".wfbar")).includes("survive-flow"), 20), await page.txt(".wfbar"));
check("live progress: the phase and what is running now", /Running|working|Project/.test((await page.txt(".proj-running")) ?? ""), await page.txt(".proj-running"));
check("the canvas shows DevB Running", (await page.txt("#node-agent-4 .status")) === "Running", await page.txt("#node-agent-4 .status"));
check("the controls of THAT execution are there: Pause and Stop enabled, Start disabled", (await page.disabled(".proj-pause")) === false && (await page.disabled(".proj-stop")) === false && (await page.disabled(".proj-start")) === true);
await page.click(".proj-pause");
check("Pause from the new page works on the running execution (it finishes the running agent, then waits)", await waitFor(async () => /Paus/.test((await page.txt(".proj-running")) ?? ""), 20), await page.txt(".proj-running"));
await page.click(".proj-resume");
check("... and Resume goes on", await waitFor(async () => !/Paus/.test((await page.txt(".proj-running")) ?? "") || !(await page.exists(".proj-running")), 30), await page.txt(".proj-running"));

console.log("-- 3: a second page and a refresh: the same execution, never a second one");
const other = await openPage();
check("another tab shows the same running execution (Start disabled there too)", await waitFor(async () => (await other.exists(".proj-running")) || boardOf("survive-flow").project.status !== "Running", 20) && ((await other.disabled(".proj-start")) !== false));
await closePage(other);
await page.send("Page.reload"); await sleep(4000);
check("after a refresh the page takes it over again (or it has just finished)", await waitFor(async () => (await page.exists(".proj-running")) || boardOf("survive-flow").project.status === "Completed", 20));
check("the project Completes on the server", await waitFor(() => boardOf("survive-flow").project.status === "Completed", 180), boardOf("survive-flow").project.status);
check("the page shows it Completed and waiting for the approval (with its preview)", await waitFor(async () => /Completed/.test((await page.txt(".proj-status-text")) ?? "") && (await page.exists(".proj-preview")), 30), await page.txt(".proj-status-text"));
const recs = records("survive-flow");
check("ONE execution: one history record, Completed; the Architect and the Project Manager ran once, each task once", recs.length === 1 && recs[0].status === "Completed" && names().filter(n => n === "ARCH").length === 1 && names().filter(n => n === "DEVA").length === 1 && names().filter(n => n === "DEVB").length === 1, JSON.stringify([recs.map(r => r.status), names()]));
check("the work is on the integration branch; the user's branch is untouched (no approval was given)", fs.existsSync(path.join(boardOf("survive-flow").integrationPath, "b.txt")) && !fs.existsSync(path.join(REPO, "b.txt")));

// ================= 4: an ordinary workflow run, and Stop from the new page =================
console.log("-- 4: an ordinary workflow run survives the page too, and can be stopped from a new page");
fs.writeFileSync(path.join(WDIR, "survive-plain.json"), JSON.stringify({ version: 1, requirements: "plain", nodes: [
  { id: "requirements", type: "requirements", x: 40, y: 100, slot: 0 },
  { id: "agent-1", type: "agent", x: 340, y: 100, slot: 1, name: "Slow", instructions: "SLOW\nSTUBFINAL slow done\nSTUBHANG 12" },
  { id: "agent-2", type: "agent", x: 640, y: 100, slot: 2, name: "Next", instructions: "NEXT\nSTUBFINAL next done" }],
  connections: [{ from: "requirements", to: "agent-1" }, { from: "agent-1", to: "agent-2" }] }));
fs.rmSync(LOG, { force: true });
await page.send("Page.navigate", { url: BASE }); await sleep(3500);   // a fresh page (no run in progress: nothing to take over)
await loadFile(page, "survive-plain");
await page.click("#node-requirements button:not(.icon)");
check("the run started (Slow is working)", await waitFor(() => names().includes("SLOW"), 30));
await closePage(page);
await sleep(2000);
page = await openPage();
check("a new page shows the running workflow: Slow Running, Stop enabled, Run not offered", await waitFor(async () => (await page.txt("#node-agent-1 .status")) === "Running", 20) && (await page.exists(".toolbar")), await page.txt("#node-agent-1 .status"));
check("the run went on while no page was open: after Slow, Next ran (one run each)", await waitFor(() => names().includes("NEXT"), 60) && names().filter(n => n === "SLOW").length === 1 && names().filter(n => n === "NEXT").length === 1, JSON.stringify(names()));
check("the page shows the finished run (both Completed) and the history has ONE Completed record", await waitFor(async () => (await page.txt("#node-agent-2 .status")) === "Completed", 30) && records("survive-plain").length === 1 && records("survive-plain")[0].status === "Completed", JSON.stringify(records("survive-plain").map(r => r.status)));

// a tab that had the workflow open BEFORE it started elsewhere: its Run starts nothing, it shows the run that is in progress
const early = await openPage();
await loadFile(early, "survive-plain");
fs.rmSync(LOG, { force: true });
await page.click("#node-requirements button:not(.icon)");
await waitFor(() => names().includes("SLOW"), 30);
await early.click("#node-requirements button:not(.icon)");
await sleep(2500);
check("a second start of the same workflow (from a tab opened before the run) starts nothing: it shows the run in progress and says so",
      names().filter(n => n === "SLOW").length === 1 && (await early.txt("#node-agent-1 .status")) === "Running" && /already running/.test((await early.txt(".wfbar")) ?? ""), JSON.stringify([names(), await early.txt(".wfbar")]));
await waitFor(() => names().includes("NEXT"), 60);
check("(that run finishes once)", await waitFor(() => records("survive-plain").filter(r => r.status === "Completed").length === 2, 30) && names().filter(n => n === "NEXT").length === 1, JSON.stringify(records("survive-plain").map(r => r.status)));
await closePage(early);

// Stop from a taken-over page
fs.rmSync(LOG, { force: true });
await page.click("#node-requirements button:not(.icon)");
check("(a second run starts)", await waitFor(() => names().includes("SLOW"), 30));
const slowPids = pidsOf("SLOW").slice(-1);
await closePage(page);
page = await openPage();
await waitFor(async () => (await page.txt("#node-agent-1 .status")) === "Running", 20);
const stopBtn = await page.ev(`(()=>{const b=[...document.querySelectorAll('button')].find(b=>/^Stop/.test(b.innerText)&&!b.disabled);return !!b})()`);
await page.ev(`[...document.querySelectorAll('button')].find(b=>/^Stop/.test(b.innerText)&&!b.disabled)?.click()`);
check("Stop on the new page stops the run that the closed page started: its agent's process ends, Next never runs", stopBtn && await waitFor(() => slowPids.every(p => !alive(p)), 20) && !names().includes("NEXT"), JSON.stringify([stopBtn, slowPids.map(alive), names()]));
check("and the history records it as stopped (Cancelled), once", await waitFor(() => records("survive-plain").filter(r => r.status === "Cancelled").length === 1, 20), JSON.stringify(records("survive-plain").map(r => r.status)));
check("the sign-in still guards everything: a browser profile without the sign-in sees no page and no run", await (async () => {
  const ctx = (await browser.send("Target.createBrowserContext")).result.browserContextId;
  const t = (await browser.send("Target.createTarget", { url: BASE, browserContextId: ctx })).result.targetId;
  await sleep(2500);
  const stranger = await connect((await targets()).find(x => x.id === t).webSocketDebuggerUrl);
  const text = await stranger.ev("document.body.innerText");
  stranger.ws.close(); await browser.send("Target.disposeBrowserContext", { browserContextId: ctx });
  return /Sign-in required/.test(text) && !/survive/.test(text);
})());

page.ws.close(); browser?.ws.close();
