// Drives the real page via CDP with real mouse events. Uses the stub codex on PATH: no AI requests.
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
const click = async sel => { const { x, y } = await center(sel); await clickAt(x, y); };
const type = async (sel, text) => { await ev(`(()=>{const e=document.querySelector(${q(sel)});e.value=${q(text)};e.dispatchEvent(new Event('input',{bubbles:true}))})()`); await sleep(300); };
const check = (label, cond, extra) => { console.log((cond ? "PASS" : "FAIL") + "  " + label + (extra ? "  " + extra : "")); if (!cond) process.exitCode = 1; };
const dragXY = async (a, b) => { await mouse("mouseMoved", a.x, a.y); await mouse("mousePressed", a.x, a.y);
  for (let i = 1; i <= 6; i++) await mouse("mouseMoved", a.x + (b.x - a.x) * i / 6, a.y + (b.y - a.y) * i / 6);
  await mouse("mouseReleased", b.x, b.y); await sleep(500); };
const dragPorts = async (from, to) => dragXY(await center(`#node-${from} .port.out`), await center(`#node-${to} .port.in`));
const edges = () => ev(`JSON.stringify([...document.querySelectorAll('path.edge')].map(e=>e.dataset.from+'>'+e.dataset.to))`).then(JSON.parse);
const edgePoint = (from, to) => ev(`(()=>{const hit=document.querySelector('path.edge-hit[data-from="${from}"][data-to="${to}"]');const len=hit.getTotalLength();
  for(let t=0.05;t<=0.95;t+=0.005){const p=hit.getPointAtLength(len*t);const r=hit.ownerSVGElement.getBoundingClientRect();const x=p.x+r.left,y=p.y+r.top;
    if(document.elementFromPoint(x,y)===hit) return {x,y};} return null})()`);
const delEdge = async (from, to) => { const pt = await edgePoint(from, to); if (!pt) throw new Error(`no clickable point for ${from}>${to}; edges=${JSON.stringify(await edges())}; pos=${await ev("JSON.stringify([...document.querySelectorAll('.node')].map(n=>n.id+':'+Math.round(n.getBoundingClientRect().left)+','+Math.round(n.getBoundingClientRect().top)+','+Math.round(n.getBoundingClientRect().bottom)))")}`); await clickAt(pt.x, pt.y); await click(".toolbar > button:first-child"); };
const runDisabled = () => ev(`[...document.querySelectorAll('#node-requirements button')].find(b=>/Run/.test(b.innerText)).disabled`);
const hint = () => ev(`document.querySelector('.hint')?.innerText ?? null`);
const status = n => ev(`document.querySelector('#node-${n} .status')?.innerText ?? null`);
const out = n => ev(`document.querySelector('#node-${n} pre').innerText`);
const isRunning = () => ev(`[...document.querySelectorAll('#node-requirements button')].some(b=>b.innerText.includes('Running'))`);
const addAgent = async (name, instr) => { await click(".toolbar > button:last-child"); await type(".form-panel input", name); await type(".form-panel textarea", instr); await click(".form-panel button:not(.secondary)"); };
const editAgent = async (n, name, instr) => { await click(`#node-${n} button.settings`); if (name) await type(".form-panel input", name); if (instr) await type(".form-panel textarea", instr); await click(".form-panel button:not(.secondary)"); };
const same = (a, b) => JSON.stringify([...a].sort()) === JSON.stringify([...b].sort());
const waitDone = async () => { for (let i = 0; i < 80 && await isRunning(); i++) await sleep(250); };

import fs from "node:fs";
import path from "node:path";
import { spawn } from "node:child_process";
const E = process.env;
const LOG = E.STUBLOG, WDIR = E.AIORCHESTRATOR_WORKFLOWS, HDIR = E.AIORCHESTRATOR_HISTORY, EXECLOG = E.STUBEXECLOG, APPLOG = E.STUBAPPLOG, PIDS = E.STUBPIDFILE,
  TRUST = E.STUBTRUSTFILE, MCPFILE = E.STUBMCPFILE, CFGMODE = E.STUBCONFIGMODEFILE, USERCFG = E.STUBCONFIGFILE, SESS = E.STUBSESSIONFILE;
const STUBDIR = E.AIO_STUB_DIR;
const UUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const seq = (a, b) => JSON.stringify(a) === JSON.stringify(b);
const jl = f => (fs.existsSync(f) ? fs.readFileSync(f, "utf8") : "").split("\n").filter(Boolean).map(l => JSON.parse(l));
const resetAll = () => { for (const f of [LOG, EXECLOG, E.STUBARGSLOG, E.STUBWRITELOG, APPLOG, SESS, PIDS]) fs.rmSync(f, { force: true }); };
const alive = pid => { try { process.kill(pid, 0); return true; } catch { return false; } };
const waitFor = async (cond, ms = 30000, step = 100) => { for (let t = 0; t < ms; t += step) { if (await cond()) return true; await sleep(step); } return false; };
const fresh = async () => { await send("Page.navigate", { url: "http://localhost:5199/" }); await sleep(3500); await type("#node-requirements textarea", "build a todo app"); };
const dialogText = () => ev(`document.querySelector('.wf-panel')?.innerText ?? null`);
const loadFile = async name => { if ((await dialogText()) === null) { await click(".wfbar .wf-load-btn"); await sleep(500); } const pt = await ev(`(()=>{const r=[...document.querySelectorAll('.wf-row')].find(r=>r.querySelector('.wf-row-name').innerText===${q(name)});const b=r?.querySelector('.wf-load');if(!b)return null;const x=b.getBoundingClientRect();return{x:x.left+x.width/2,y:x.top+x.height/2}})()`); if (!pt) throw new Error("not listed: " + name); await clickAt(pt.x, pt.y); await sleep(700); if (await ev(`!!document.querySelector(".wf-confirm")`)) { await click(".wf-confirm"); await sleep(700); }
  if ((await ev(`document.querySelector("#node-requirements textarea").value`)) === "") await type("#node-requirements textarea", "build a todo app"); };   // Load asks first when Requirements were typed; a file WITHOUT Requirements clears the editor, so these tests type theirs after loading
const nodeText = n => ev(`document.querySelector('#node-${n} pre').innerText`);
const nodeStatus = n => ev(`JSON.stringify({text: document.querySelector('#node-${n} .status')?.innerText ?? null, cls: document.querySelector('#node-${n} .status')?.className ?? ''})`).then(JSON.parse);
const stopBtn = () => ev(`(()=>{const b=document.querySelector('#node-requirements .stop-btn'); return b?JSON.stringify({text:b.innerText, disabled:b.disabled}):null})()`).then(v => v && JSON.parse(v));
const runBtn = () => ev(`(()=>{const b=[...document.querySelectorAll('#node-requirements button')].find(b=>/Run/.test(b.innerText)); return JSON.stringify({text:b.innerText, disabled:b.disabled})})()`).then(JSON.parse);
const hnewest = () => JSON.parse(fs.readFileSync(path.join(HDIR, fs.readdirSync(HDIR).filter(f => f.endsWith(".json")).sort().at(-1)), "utf8"));
const txt = sel => ev(`(document.querySelector(${q(sel)})?.innerText ?? null)`).then(t => t && t.replace(/\s+/g, " ").trim());

// ---- decoys: processes that are NOT started by the app (an unrelated node, and two unrelated fake Codex sessions: `exec` waiting for its prompt and `app-server`)
const decoys = [
  spawn(process.execPath, ["-e", "setInterval(()=>{},1000)"], { stdio: "ignore" }),
  spawn(process.execPath, [path.join(STUBDIR, "exec.mjs"), "exec", "--json", "-"], { stdio: ["pipe", "ignore", "ignore"], env: { ...process.env, STUBLOG: "", STUBPIDFILE: "" } }),
  spawn("cmd.exe", ["/c", "codex", "app-server"], { stdio: ["pipe", "ignore", "ignore"], env: { ...process.env, STUBAPPLOG: "" } }),
];
const decoyPids = decoys.map(d => d.pid);
const decoysAlive = () => decoyPids.every(alive);

// ---- workflows
fs.mkdirSync(E.AIORCHESTRATOR_WSROOT, { recursive: true }); fs.mkdirSync(WDIR, { recursive: true });
fs.writeFileSync(MCPFILE, "[]"); fs.writeFileSync(TRUST, "[]"); fs.writeFileSync(CFGMODE, ""); fs.rmSync(USERCFG, { force: true });
const R = { id: "requirements", type: "requirements", x: 40, y: 100, slot: 0 };
const ag = (id, i, name, instr, extra = {}) => ({ id, type: "agent", x: 340 + 330 * (i % 3), y: 100 + 450 * Math.floor(i / 3), slot: i + 1, name, instructions: instr, ...extra });
const con = (from, to) => ({ from, to });
const HANG = (partial, usage = "STUBUSAGE 1000 400 50") => `STUBPARTIAL ${partial}\n${usage}\nSTUBHANG 60\nSTUBCHILD`;
let n = 0;
const load = async wf => { const name = "stop" + (++n); fs.writeFileSync(path.join(WDIR, name + ".json"), JSON.stringify(wf)); resetAll(); await fresh(); await loadFile(name); };
const startRun = async () => { await click("#node-requirements button:not(.icon):not(.stop-btn)"); await waitFor(async () => (await runBtn()).text.includes("Running"), 10000); };
const pidLines = () => jl(PIDS);
const treeDead = lines => lines.every(l => !alive(l.pid) && !alive(l.ppid) && (l.child === null || !alive(l.child)));

await send("Page.enable");
await send("Emulation.setDeviceMetricsOverride", { width: 1500, height: 1300, deviceScaleFactor: 1, mobile: false });
check("the decoys (unrelated node + unrelated fake Codex exec + app-server) are running", decoysAlive(), JSON.stringify(decoyPids));

console.log("-- 1: Stop button and one running agent (partial message, usage, a session and a child process exist when Stop is pressed)");
await load({ version: 1, nodes: [R, ag("agent-1", 0, "Architect", `ARCH\n${HANG("Partial thought: ΑΒΓ € 😀")}`), ag("agent-2", 1, "Developer", 'DEV\nSTUBFINAL {"d":1}')], connections: [con("requirements", "agent-1"), con("agent-1", "agent-2")] });
let sb = await stopBtn();
check("a Stop button is next to Run; it is disabled while nothing runs", sb && sb.text === "Stop" && sb.disabled === true && !(await runBtn()).disabled, JSON.stringify(sb));
await startRun();
check("the agent is running: Stop is enabled, Run is disabled", await waitFor(async () => pidLines().length === 1 && jl(EXECLOG).length === 1, 30000) && (await stopBtn()).disabled === false && (await runBtn()).disabled === true);
await sleep(700);
const lines1 = pidLines();
check("its process tree exists: the cmd.exe, the fake Codex and its child process are all alive before Stop", lines1.length === 1 && alive(lines1[0].pid) && alive(lines1[0].ppid) && alive(lines1[0].child), JSON.stringify(lines1));
const t0 = Date.now();
await click("#node-requirements .stop-btn");
const stopped = await waitFor(async () => !(await runBtn()).text.includes("Running"), 15000);
const took = Date.now() - t0;
check("the run stops promptly (the agent would have run for 60 s)", stopped && took < 10000, `${took} ms`);
let st1 = await nodeStatus("agent-1"), st2 = await nodeStatus("agent-2");
check("the interrupted agent is 'Cancelled' (its own status colour); the agent that never started stays Idle", st1.text === "Cancelled" && /status-cancelled/.test(st1.cls) && st2.text === "Idle", JSON.stringify([st1, st2]));
check("what the agent had written is preserved on its node", (await nodeText("agent-1")) === "Partial thought: ΑΒΓ € 😀", await nodeText("agent-1"));
check("only the first agent was ever started (Developer was not scheduled)", jl(EXECLOG).length === 1 && jl(EXECLOG)[0].agent === "ARCH");
await sleep(500);
check("the whole process tree of THAT agent is gone: cmd.exe, the fake Codex and its child", treeDead(lines1), JSON.stringify(lines1.map(l => [alive(l.pid), alive(l.ppid), alive(l.child)])));
check("unrelated processes are untouched: the other node, the other fake Codex exec, the other fake Codex app-server", decoysAlive(), JSON.stringify(decoyPids.map(alive)));
check("the interface is unlocked: Run enabled, Stop disabled, settings / delete / workflow buttons / toolbar enabled again", (await runBtn()).disabled === false && (await stopBtn()).disabled === true && await ev(`!document.querySelector('#node-agent-1 button.settings').disabled && !document.querySelector('#node-agent-1 button.delete').disabled && !document.querySelector('.wf-save').disabled && !document.querySelector('.wf-load-btn').disabled && ![...document.querySelectorAll('.toolbar button')].find(b=>/Add Agent/.test(b.innerText)).disabled`));
check("tokens reported before the stop are kept (per agent and for the workflow), with the estimate", /Input 1,000/.test((await txt("#node-agent-1 .usage")) ?? "") && /Cached 400/.test((await txt("#node-agent-1 .usage")) ?? "") && /Output 50/.test((await txt("#node-requirements .wf-usage .usage")) ?? ""));
check("the session id Codex reported is kept and shown", UUID.test(((await txt("#node-agent-1 .session-id")) ?? "").replace("Session ", "")));
let h = hnewest();
check("history: the execution is 'Cancelled' ('Cancelled by user.'), not 'Failed'", h.status === "Cancelled" && h.error === "Cancelled by user.", JSON.stringify([h.status, h.error]));
check("history: the interrupted step is kept as 'Cancelled' with its partial output, usage, session id and cost estimate", h.steps.length === 1 && h.steps[0].status === "Cancelled" && h.steps[0].output === "Partial thought: ΑΒΓ € 😀" && h.steps[0].usage.inputTokens === 1000 && h.steps[0].usage.cachedInputTokens === 400 && UUID.test(h.steps[0].sessionId) && h.steps[0].cost && h.steps[0].error === "Cancelled by user.", JSON.stringify(h.steps[0]).slice(0, 300));
check("history: the workflow total usage is saved too", h.usage.inputTokens === 1000 && h.usage.outputTokens === 50);
check("the security restrictions were still in force for the agent that ran (verified before it started)", jl(EXECLOG)[0].argv.includes("approval_policy=never") && jl(EXECLOG)[0].argv.includes("features.hooks=false") && jl(APPLOG).filter(x => x.method === "config/read").length === 1);
await click(".hist-open"); await sleep(500);
const row = await ev(`JSON.stringify({text: document.querySelector('.hist-row .hist-status')?.innerText, cls: document.querySelector('.hist-row .hist-status')?.className})`).then(JSON.parse);
await click(".hist-row .hist-view"); await sleep(600);
const hs = await ev(`JSON.stringify([...document.querySelectorAll('.hist-step summary .act-status')].map(e=>e.innerText))`).then(JSON.parse);
check("the History list and detail show 'Cancelled'", row.text === "Cancelled" && /status-cancelled/.test(row.cls) && hs.includes("Cancelled"), JSON.stringify([row, hs]));
await click(".hist-close"); await sleep(300);
// it can run again right away: make the Architect quick and run
await click("#node-agent-1 button.settings"); await sleep(900);
await type(".form-panel textarea", 'ARCH\nSTUBFINAL {"a":1}'); await click(".form-panel button:not(.secondary)"); await sleep(300);
await startRun(); await waitFor(async () => !(await runBtn()).text.includes("Running"), 60000); await sleep(500);
check("after a cancelled run the same page runs a normal workflow to the end (Completed), and Stop is disabled again", (await nodeStatus("agent-1")).text === "Completed" && (await nodeStatus("agent-2")).text === "Completed" && (await stopBtn()).disabled === true && hnewest().status === "Completed");

console.log("-- 2: parallel branches: running agents are stopped, queued and downstream agents are never started");
await load({ version: 1, nodes: [R, ag("agent-1", 0, "Architect", 'ARCH\nSTUBFINAL {"a":1}'),
    ag("agent-2", 1, "B", `B\n${HANG("B partial")}`), ag("agent-3", 2, "C", `C\n${HANG("C partial")}`), ag("agent-4", 3, "D", `D\n${HANG("D partial")}`),
    ag("agent-5", 4, "E", 'E\nSTUBFINAL {"e":1}'), ag("agent-6", 5, "G", 'G\nSTUBFINAL {"g":1}')],
  connections: [con("requirements", "agent-1"), con("agent-1", "agent-2"), con("agent-1", "agent-3"), con("agent-1", "agent-4"), con("agent-1", "agent-5"), con("agent-2", "agent-6")] });
await startRun();
check("B, C and D run in parallel (3 slots); E waits for a free slot", await waitFor(async () => pidLines().filter(l => l.hang).length === 3, 40000), JSON.stringify(pidLines().map(l => l.agent)));
await sleep(500);
const lines2 = pidLines().filter(l => l.hang);
await click("#node-requirements .stop-btn");
await waitFor(async () => !(await runBtn()).text.includes("Running"), 15000); await sleep(800);
const sts = await Promise.all(["agent-1", "agent-2", "agent-3", "agent-4", "agent-5", "agent-6"].map(async i => (await nodeStatus(i)).text));
check("Architect Completed; B, C, D Cancelled; the queued E and the downstream G stay Idle", seq(sts, ["Completed", "Cancelled", "Cancelled", "Cancelled", "Idle", "Idle"]), JSON.stringify(sts));
check("E and G were never started (4 runs in total) — no new agent is scheduled after Stop", jl(EXECLOG).length === 4 && !jl(EXECLOG).some(x => x.agent === "E" || x.agent === "G"), JSON.stringify(jl(EXECLOG).map(x => x.agent)));
check("all three running trees are gone (6 processes + 3 children); the decoys live", lines2.length === 3 && treeDead(lines2) && decoysAlive());
check("partial outputs and the finished Architect's output are preserved", (await nodeText("agent-2")) === "B partial" && (await nodeText("agent-3")) === "C partial" && (await nodeText("agent-4")) === "D partial" && /ARCH|stub|\{"a":1\}/.test(await nodeText("agent-1")));
h = hnewest();
check("history: Cancelled; 4 agent steps (1 Completed, 3 Cancelled with partials); usage of all of them added up", h.status === "Cancelled" && h.steps.filter(x => x.status === "Cancelled").length === 3 && h.steps.filter(x => x.status === "Completed").length === 1 && h.usage.inputTokens === 3000 + 1, JSON.stringify([h.status, h.steps.map(x => x.status), h.usage]));
check("the interface is unlocked again", (await runBtn()).disabled === false && (await stopBtn()).disabled === true);

console.log("-- 3: a loop: the iteration that is running is cancelled, no further iteration starts; the earlier iteration's result stays");
await load({ version: 1, nodes: [R, ag("agent-1", 1, "Developer", `DEV\nSTUBFINAL {"d":1}\nSTUBHANGRESUME 60\nSTUBPARTIAL second partial\nSTUBUSAGE 500 0 20\nSTUBCHILD`, { reuseSession: true }), { id: "loop", type: "loop", x: 640, y: 400, slot: 9, maxIterations: 3 }],
  connections: [con("requirements", "loop"), con("loop", "agent-1"), con("agent-1", "loop")] });
await startRun();
check("iteration 1 completes, iteration 2 (a resumed session) is running", await waitFor(async () => pidLines().length === 2 && pidLines()[1].hang, 60000), JSON.stringify(pidLines()));
await sleep(500);
const lines3 = pidLines();
await click("#node-requirements .stop-btn");
await waitFor(async () => !(await runBtn()).text.includes("Running"), 15000); await sleep(800);
const dev = await nodeStatus("agent-1"), lp = await nodeStatus("loop");
check("Developer Cancelled with its partial message; the Loop node is Cancelled at 'Iteration 2/3: cancelled'", dev.text === "Cancelled" && (await nodeText("agent-1")) === "second partial" && lp.text === "Cancelled" && /Iteration 2\/3: cancelled/.test((await txt("#node-loop .iteration")) ?? ""), JSON.stringify([dev, lp, await txt("#node-loop .iteration")]));
check("no iteration 3 was started (2 runs), the cancelled run was the resumed one; its processes are gone", jl(EXECLOG).length === 2 && jl(EXECLOG)[1].session.resumed === true && treeDead(lines3) && decoysAlive());
h = hnewest();
const agentSteps = h.steps.filter(x => x.type === "agent");
check("history: Cancelled; iteration 1 Completed (output kept), iteration 2 Cancelled (resumed, same session id, partial kept)", h.status === "Cancelled" && agentSteps.length === 2 && agentSteps[0].status === "Completed" && agentSteps[0].output === '{"d":1}' && agentSteps[1].status === "Cancelled" && agentSteps[1].resumed === true && agentSteps[1].sessionId === agentSteps[0].sessionId && agentSteps[1].output === "second partial" && agentSteps[1].iteration === 2, JSON.stringify(agentSteps.map(x => [x.status, x.iteration, x.sessionId?.slice(0, 8)])));
check("history: usage of both iterations (500 + 500 input) is in the total", h.usage.inputTokens === 1000 && h.usage.outputTokens === 40);

console.log("-- 4: Stop while Codex is still being verified (before any agent runs)");
await load({ version: 1, nodes: [R, ag("agent-1", 0, "Architect", 'ARCH\nSTUBFINAL {"a":1}')], connections: [con("requirements", "agent-1")] });
fs.writeFileSync(CFGMODE, "hang");
await startRun();
check("the security verification (app server, config/read) is waiting for Codex", await waitFor(async () => jl(APPLOG).some(x => x.spawned && x.args.includes("-c")) && jl(APPLOG).some(x => x.method === "config/read"), 30000));
const appPid = jl(APPLOG).find(x => x.spawned && x.args.includes("-c")).pid;
check("that app server is alive before Stop", alive(appPid));
const t1 = Date.now();
await click("#node-requirements .stop-btn");
const stopped4 = await waitFor(async () => !(await runBtn()).text.includes("Running"), 15000);
check("the run stops at once (not after the 20 s timeout) and the agent is Cancelled", stopped4 && Date.now() - t1 < 8000 && (await nodeStatus("agent-1")).text === "Cancelled" && (await nodeText("agent-1")) === "Cancelled by user.", `${Date.now() - t1} ms; ${await nodeText("agent-1")}`);
await sleep(500);
check("the app server that was started for it is gone; codex exec was never started; the decoys (incl. the unrelated app-server) live", !alive(appPid) && jl(EXECLOG).length === 0 && decoysAlive());
h = hnewest();
check("history: Cancelled with one Cancelled step (nothing had run: no output, no usage)", h.status === "Cancelled" && h.steps.length === 1 && h.steps[0].status === "Cancelled" && h.steps[0].usage === undefined);
fs.writeFileSync(CFGMODE, "");

console.log("-- 5: summary");
check("Stop is disabled when nothing runs (after every case above)", (await stopBtn()).disabled === true);
check("the other (unrelated) processes survived every Stop of this test", decoysAlive());
for (const d of decoys) { try { d.kill(); } catch { /* gone */ } }

ws.close();
