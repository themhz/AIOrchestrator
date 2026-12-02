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
const E = process.env;
const LOG = E.STUBLOG, WDIR = E.AIORCHESTRATOR_WORKFLOWS, HDIR = E.AIORCHESTRATOR_HISTORY, EXECLOG = E.STUBEXECLOG, APPLOG = E.STUBAPPLOG, PIDS = E.STUBPIDFILE, FAILS = E.STUBFAILFILE, WSROOT = E.AIORCHESTRATOR_WSROOT,
  TRUST = E.STUBTRUSTFILE, MCPFILE = E.STUBMCPFILE, CFGMODE = E.STUBCONFIGMODEFILE, USERCFG = E.STUBCONFIGFILE, SESS = E.STUBSESSIONFILE;
const seq = (a, b) => JSON.stringify(a) === JSON.stringify(b);
const jl = f => (fs.existsSync(f) ? fs.readFileSync(f, "utf8") : "").split("\n").filter(Boolean).map(l => JSON.parse(l));
const resetAll = () => { for (const f of [LOG, EXECLOG, E.STUBARGSLOG, E.STUBWRITELOG, APPLOG, SESS, PIDS, FAILS]) fs.rmSync(f, { force: true }); };
const waitFor = async (cond, ms = 60000, step = 150) => { for (let t = 0; t < ms; t += step) { if (await cond()) return true; await sleep(step); } return false; };
const fresh = async () => { await send("Page.navigate", { url: "http://localhost:5199/" }); await sleep(3500); await type("#node-requirements textarea", "build a todo app"); };
const dialogText = () => ev(`document.querySelector('.wf-panel')?.innerText ?? null`);
const loadFile = async name => { if ((await dialogText()) === null) { await click(".wfbar .wf-load-btn"); await sleep(500); } const pt = await ev(`(()=>{const r=[...document.querySelectorAll('.wf-row')].find(r=>r.querySelector('.wf-row-name').innerText===${q(name)});const b=r?.querySelector('.wf-load');if(!b)return null;const x=b.getBoundingClientRect();return{x:x.left+x.width/2,y:x.top+x.height/2}})()`); if (!pt) throw new Error("not listed: " + name); await clickAt(pt.x, pt.y); await sleep(700); if (await ev(`!!document.querySelector(".wf-confirm")`)) { await click(".wf-confirm"); await sleep(700); }
  if ((await ev(`document.querySelector("#node-requirements textarea").value`)) === "") await type("#node-requirements textarea", "build a todo app"); };   // Load asks first when Requirements were typed; a file WITHOUT Requirements clears the editor, so these tests type theirs after loading
const nodeText = n => ev(`document.querySelector('#node-${n} pre').innerText`);
const st = n => ev(`document.querySelector('#node-${n} .status')?.innerText ?? null`);
const ctl = () => ev(`(()=>{const g=s=>document.querySelector('#node-requirements '+s); const run=[...document.querySelectorAll('#node-requirements button')].find(b=>/Run/.test(b.innerText)); return JSON.stringify({run:run.innerText, runDisabled:run.disabled, retry:g('.retry-btn')?.disabled, pause:g('.pause-btn')?.disabled, resume:g('.resume-btn')?.disabled, stop:g('.stop-btn')?.disabled, note:g('.retry-note')?.innerText ?? null})})()`).then(JSON.parse);
const txt = sel => ev(`(document.querySelector(${q(sel)})?.innerText ?? null)`).then(t => t && t.replace(/\s+/g, " ").trim());
const hfiles = () => fs.readdirSync(HDIR).filter(f => f.endsWith(".json")).sort();
const hnewest = () => JSON.parse(fs.readFileSync(path.join(HDIR, hfiles().at(-1)), "utf8"));
const calls = () => (fs.existsSync(LOG) ? fs.readFileSync(LOG, "utf8") : "").split("===CALL===").slice(1).map(s => s.replace(/^\r?\n/, ""));
const execAgents = () => jl(EXECLOG).map(x => x.agent);
const count = name => execAgents().filter(a => a === name).length;
const settled = async () => !(await ctl()).run.includes("Running");

fs.mkdirSync(WSROOT, { recursive: true }); fs.mkdirSync(WDIR, { recursive: true });
fs.writeFileSync(MCPFILE, "[]"); fs.writeFileSync(TRUST, "[]"); fs.writeFileSync(CFGMODE, ""); fs.rmSync(USERCFG, { force: true });
const R = { id: "requirements", type: "requirements", x: 40, y: 100, slot: 0 };
const ag = (id, i, name, instr, extra = {}) => ({ id, type: "agent", x: 340 + 330 * (i % 3), y: 100 + 450 * Math.floor(i / 3), slot: i + 1, name, instructions: instr, ...extra });
const con = (from, to) => ({ from, to });
const ins = (tag, out, usage = "STUBUSAGE 100 0 10", extra = "") => `${tag}\nSTUBFINAL ${out}\n${usage}${extra ? "\n" + extra : ""}`;
let n = 0;
const load = async wf => { const name = "retry" + (++n); fs.writeFileSync(path.join(WDIR, name + ".json"), JSON.stringify(wf)); resetAll(); await fresh(); await loadFile(name); return name; };
const run = async () => { await click("#node-requirements button:not(.icon):not(.stop-btn):not(.pause-btn):not(.resume-btn):not(.retry-btn)"); await waitFor(async () => !(await settled()), 10000); await waitFor(settled, 120000); await sleep(600); };
const doRetry = async () => { await click("#node-requirements .retry-btn"); await waitFor(async () => !(await settled()), 10000); await waitFor(settled, 120000); await sleep(600); };
const chain3 = (a, b, c, extra = {}) => ({ version: 1, ...extra, nodes: [R, ag("agent-1", 0, "Architect", a.i, a.x), ag("agent-2", 1, "Developer", b.i, b.x), ag("agent-3", 2, "Tester", c.i, c.x)], connections: [con("requirements", "agent-1"), con("agent-1", "agent-2"), con("agent-2", "agent-3")] });

await send("Page.enable");
await send("Emulation.setDeviceMetricsOverride", { width: 1500, height: 1300, deviceScaleFactor: 1, mobile: false });

console.log("-- 1: a sequential workflow: the failed agent is retried, the pending one continues, nothing that completed runs again");
await load(chain3({ i: ins("ARCH", '{"memory":{"note":"from-A"}}', "STUBUSAGE 100 0 10"), x: { writesMemory: true } }, { i: ins("DEV", '{"d":1}', "STUBUSAGE 200 0 20", "STUBFAILN 1"), x: { readsMemory: true } }, { i: ins("TEST", '{"t":1}', "STUBUSAGE 50 0 5") }));
let c = await ctl();
check("before any run the Retry button exists and is disabled", c.retry === true && c.note === null, JSON.stringify(c));
await run();
check("the Developer failed; the Tester never started", (await st("agent-1")) === "Completed" && (await st("agent-2")) === "Failed" && (await st("agent-3")) === "Idle" && seq(execAgents(), ["ARCH", "DEV"]), JSON.stringify(await Promise.all(["agent-1", "agent-2", "agent-3"].map(st))));
c = await ctl();
check("Retry is now enabled and says what it will run again (and that completed agents are not repeated)", c.retry === false && /Retry runs again: Developer, then continues\. Completed agents are not repeated\./.test(c.note ?? ""), JSON.stringify(c));
const idBefore = hfiles().at(-1), filesBefore = hfiles().length;
const h0 = hnewest();
check("history after the failure: Failed, the failed attempt recorded (with its tokens), no retries yet", h0.status === "Failed" && h0.retryCount === undefined && h0.steps.length === 2 && h0.steps[1].status === "Failed" && h0.steps[1].usage.inputTokens === 200 && h0.steps[1].attempt === undefined);
await sleep(4500);
check("there is NO automatic retry: after 4.5 s nothing new has started", seq(execAgents(), ["ARCH", "DEV"]) && (await settled()));
await doRetry();
check("Retry ran the failed Developer again and the Tester after it: Architect 1x, Developer 2x, Tester 1x", seq(execAgents(), ["ARCH", "DEV", "DEV", "TEST"]), JSON.stringify(execAgents()));
check("everything is Completed; Retry is disabled again and its note is gone", (await Promise.all(["agent-1", "agent-2", "agent-3"].map(st))).every(s => s === "Completed") && (c = await ctl()).retry === true && c.note === null && c.runDisabled === false, JSON.stringify(c));
check("the Architect's output was preserved (not recomputed)", (await nodeText("agent-1")) === '{"memory":{"note":"from-A"}}');
const cs = calls();
check("the shared memory written by the Architect before the failure is still there for the retried Developer (both its prompts have it)", cs[1].includes('note = "from-A"') && cs[2].includes('note = "from-A"'), cs[2].slice(-200));
check("usage is kept AND includes the failed attempt: workflow input 100 + 200 + 200 + 50 = 550; the Developer 400", /Input 550/.test((await txt("#node-requirements .wf-usage .usage")) ?? "") && /Input 400/.test((await txt("#node-agent-2 .usage")) ?? ""), `${await txt("#node-requirements .wf-usage .usage")} | ${await txt("#node-agent-2 .usage")}`);
const h1 = hnewest();
check("history: the SAME execution record is updated (same id, same number of files)", hfiles().at(-1) === idBefore && hfiles().length === filesBefore && h1.id === h0.id, `${idBefore} ${hfiles().at(-1)}`);
check("history: Completed, retryCount 1; steps = Architect, Developer attempt 1 (Failed), Developer attempt 2 (Completed), Tester", h1.status === "Completed" && h1.retryCount === 1 && seq(h1.steps.map(s => [s.name, s.attempt ?? 1, s.status]), [["Architect", 1, "Completed"], ["Developer", 1, "Failed"], ["Developer", 2, "Completed"], ["Tester", 1, "Completed"]]), JSON.stringify(h1.steps.map(s => [s.name, s.attempt, s.status])));
check("history: tokens per attempt (200 + 200) and of the retry attempts alone (retryUsage 200 / 20); total 550 / 55", h1.steps[1].usage.inputTokens === 200 && h1.steps[2].usage.inputTokens === 200 && h1.retryUsage.inputTokens === 200 && h1.retryUsage.outputTokens === 20 && h1.usage.inputTokens === 550 && h1.usage.outputTokens === 55, JSON.stringify([h1.retryUsage, h1.usage]));
check("history: the duration counts the time it ran, not the 4.5 s of waiting before the retry", h1.durationMs + 3500 < new Date(h1.endedAt) - new Date(h1.startedAt), `${h1.durationMs} ms of ${new Date(h1.endedAt) - new Date(h1.startedAt)}`);
check("every run, the retried one included, was verified again (4 config/read) and kept every restriction", jl(APPLOG).filter(x => x.method === "config/read").length === 4 && jl(EXECLOG).every(x => x.argv.includes("approval_policy=never") && x.argv.includes("features.hooks=false") && x.argv.includes("sandbox_mode=read-only")));
await click(".hist-open"); await sleep(500); await click(".hist-row .hist-view"); await sleep(600);
const hv = await txt(".hist-panel");
const rows = await ev(`document.querySelectorAll('.hist-row').length`);
check("the History view shows 'Retries: 1', the retry tokens and 'attempt 2' on the retried step", /Retries: 1 · tokens of the retry attempts: Input 200, Cached 0, Output 20/.test(hv) && /attempt 2/.test(hv), hv.slice(0, 300));
await click(".hist-close"); await sleep(300);

console.log("-- 2: parallel branches (A > B | C > D, and E after C): held and pending nodes continue, completed branches are not repeated");
const par = (bx, cx) => ({ version: 1, nodes: [R, ag("agent-1", 0, "Architect", ins("ARCH", '{"a":1}', "STUBUSAGE 100 0 10")), ag("agent-2", 1, "B", ins("B", '{"b":1}', "STUBUSAGE 100 0 10", bx)), ag("agent-3", 2, "C", ins("C", '{"c":1}', "STUBUSAGE 100 0 10", cx)),
    ag("agent-4", 3, "D", ins("D", '{"d":1}', "STUBUSAGE 100 0 10")), ag("agent-5", 4, "E", ins("E", '{"e":1}', "STUBUSAGE 100 0 10"))],
  connections: [con("requirements", "agent-1"), con("agent-1", "agent-2"), con("agent-1", "agent-3"), con("agent-2", "agent-4"), con("agent-3", "agent-4"), con("agent-3", "agent-5")] });
await load(par("STUBFAILN 1", "STUBSLEEP 3"));
await run();
check("B failed fast; C (slower) completed; E (after C) and D (after B and C) did NOT start", (await st("agent-2")) === "Failed" && (await st("agent-3")) === "Completed" && (await st("agent-4")) === "Idle" && (await st("agent-5")) === "Idle" && execAgents().sort().join() === "ARCH,B,C", JSON.stringify(execAgents()));
c = await ctl();
check("Retry is offered for B only", c.retry === false && /Retry runs again: B, then/.test(c.note ?? ""), c.note);
await doRetry();
check("after Retry: B ran again, the held E started, D ran after B; everything Completed", (await Promise.all(["agent-1", "agent-2", "agent-3", "agent-4", "agent-5"].map(st))).every(s => s === "Completed"), JSON.stringify(await Promise.all(["agent-1", "agent-2", "agent-3", "agent-4", "agent-5"].map(st))));
check("counts: Architect 1, B 2, C 1 (NOT repeated), D 1, E 1", count("ARCH") === 1 && count("B") === 2 && count("C") === 1 && count("D") === 1 && count("E") === 1, JSON.stringify(execAgents()));
check("D received both branches' outputs (B's retried output and C's preserved one)", calls().at(-1).includes('{"b":1}') || calls().filter(x => x.startsWith("D")).every(x => x.includes('{"b":1}') && x.includes('{"c":1}')), "");
check("history: Completed with 1 retry; B has attempts 1 (Failed) and 2 (Completed)", (h => h.status === "Completed" && h.retryCount === 1 && seq(h.steps.filter(s => s.name === "B").map(s => [s.attempt ?? 1, s.status]), [[1, "Failed"], [2, "Completed"]]))(hnewest()));
await load(par("STUBFAILN 1", "STUBFAILN 1"));
await run();
check("both parallel branches failed => Retry runs BOTH again", (await st("agent-2")) === "Failed" && (await st("agent-3")) === "Failed" && /Retry runs again: B, C, then/.test((await ctl()).note ?? ""), (await ctl()).note);
await doRetry();
check("... and the workflow completes (B 2x, C 2x, D 1x, E 1x, Architect 1x)", (await Promise.all(["agent-1", "agent-2", "agent-3", "agent-4", "agent-5"].map(st))).every(s => s === "Completed") && count("B") === 2 && count("C") === 2 && count("D") === 1 && count("E") === 1 && count("ARCH") === 1, JSON.stringify(execAgents()));

console.log("-- 3: loops: the failed agent is retried INSIDE the failed iteration; earlier iterations are never repeated");
const loop1 = { version: 1, nodes: [R, ag("agent-1", 1, "Developer", ins("DEV", '{"d":1}', "STUBUSAGE 100 0 10", "STUBFAILRESUME 1"), { reuseSession: true }), { id: "loop", type: "loop", x: 640, y: 400, slot: 9, maxIterations: 3 }],
  connections: [con("requirements", "loop"), con("loop", "agent-1"), con("agent-1", "loop")] };
await load(loop1);
await run();
check("iteration 1 completed; iteration 2 (a resumed session) failed: the Loop shows Failed at 'Iteration 2/3'", (await st("agent-1")) === "Failed" && (await st("loop")) === "Failed" && /Iteration 2\/3/.test((await txt("#node-loop .iteration")) ?? "") && execAgents().length === 2, JSON.stringify([await st("loop"), await txt("#node-loop .iteration")]));
const firstSession = jl(EXECLOG)[0].session.id;
await doRetry();
const ex3 = jl(EXECLOG);
check("Retry re-ran iteration 2 and then iteration 3: 4 runs in all (it.1, it.2 failed, it.2 retry, it.3); the Loop completed at 3/3", ex3.length === 4 && (await st("loop")) === "Completed" && /Iteration 3\/3/.test((await txt("#node-loop .iteration")) ?? "") && (await st("agent-1")) === "Completed", JSON.stringify([ex3.length, await st("loop")]));
check("the SAME Codex session continued through the failure and the retry (one session id, runs resumed from iteration 2)", new Set(ex3.map(x => x.session.id)).size === 1 && ex3[0].session.id === firstSession && seq(ex3.map(x => x.session.resumed), [false, true, true, true]), JSON.stringify(ex3.map(x => [x.session.resumed, x.session.id.slice(0, 8)])));
const h3 = hnewest(), as3 = h3.steps.filter(s => s.type === "agent");
check("history: iterations 1, 2, 2 (retry), 3; attempts 1, 1, 2, 1; the loop has 3 iteration steps (the retry did NOT start a new iteration)", seq(as3.map(s => [s.iteration, s.attempt ?? 1, s.status]), [[1, 1, "Completed"], [2, 1, "Failed"], [2, 2, "Completed"], [3, 1, "Completed"]]) && h3.steps.filter(s => s.type === "loop").length === 3 && h3.status === "Completed" && h3.retryCount === 1, JSON.stringify(as3.map(s => [s.iteration, s.attempt, s.status])));
check("history: usage of every attempt counts (4 x 100 input); the retry attempt's own tokens are 100", h3.usage.inputTokens === 400 && h3.retryUsage.inputTokens === 100);
const loop2 = { version: 1, nodes: [R, ag("agent-1", 0, "Architect", ins("ARCH", '{"a":1}')), ag("agent-2", 1, "Developer", ins("DEV", '{"d":1}')), ag("agent-3", 2, "Tester", ins("TEST", '{"t":1}', "STUBUSAGE 100 0 10", "STUBFAILN 1")), { id: "loop", type: "loop", x: 640, y: 400, slot: 9, maxIterations: 2 }],
  connections: [con("requirements", "agent-1"), con("agent-1", "loop"), con("loop", "agent-2"), con("agent-2", "agent-3"), con("agent-3", "loop")] };
await load(loop2);
await run();
check("a two-agent loop: the Tester failed in iteration 1 after the Developer completed", (await st("agent-2")) === "Completed" && (await st("agent-3")) === "Failed" && seq(execAgents(), ["ARCH", "DEV", "TEST"]), JSON.stringify(execAgents()));
await doRetry();
check("Retry re-ran ONLY the Tester (not the Architect, not the Developer of iteration 1), then iteration 2 ran: Architect 1, Developer 2, Tester 3", count("ARCH") === 1 && count("DEV") === 2 && count("TEST") === 3 && (await st("loop")) === "Completed", JSON.stringify(execAgents()));
check("the Tester's retry received the Developer's iteration-1 output", calls()[3].includes("Output of the previous agent (Developer)") && calls()[3].includes('{"d":1}'));

console.log("-- 4: security is revalidated before every retry");
await load(chain3({ i: ins("ARCH", '{"a":1}') }, { i: ins("DEV", '{"d":1}', "STUBUSAGE 100 0 10", "STUBFAILN 1") }, { i: ins("TEST", '{"t":1}') }));
await run();
const readsBefore = jl(APPLOG).filter(x => x.method === "config/read").length;
fs.writeFileSync(CFGMODE, "error");
await doRetry();
check("the configuration cannot be verified at retry time => the retry attempt FAILS before codex exec starts (no new exec), with the reason", (await st("agent-2")) === "Failed" && /Security configuration cannot be verified/.test(await nodeText("agent-2")) && seq(execAgents(), ["ARCH", "DEV"]) && jl(APPLOG).filter(x => x.method === "config/read").length === readsBefore + 1, `${await nodeText("agent-2")} | ${execAgents()}`);
check("... Retry is still available for the same failed agent (the state is kept)", (await ctl()).retry === false && /Retry runs again: Developer/.test((await ctl()).note ?? ""));
const h4 = hnewest();
check("history: attempt 2 recorded as Failed with the security error; retryCount 1; the record is still Failed", h4.status === "Failed" && h4.retryCount === 1 && h4.steps.filter(s => s.name === "Developer").length === 2 && h4.steps.filter(s => s.name === "Developer")[1].attempt === 2 && /cannot be verified/.test(h4.steps.filter(s => s.name === "Developer")[1].error));
fs.writeFileSync(CFGMODE, "");
await doRetry();
check("once Codex can verify it again the next retry (attempt 3) completes the workflow", (await Promise.all(["agent-1", "agent-2", "agent-3"].map(st))).every(s => s === "Completed") && seq(execAgents(), ["ARCH", "DEV", "DEV", "TEST"]) && hnewest().retryCount === 2 && hnewest().status === "Completed", JSON.stringify(execAgents()));
const ws4 = path.join(WSROOT, "retry-ws"), ws4moved = ws4 + "-moved";
fs.mkdirSync(ws4, { recursive: true });
await load({ ...chain3({ i: ins("ARCH", '{"a":1}') }, { i: ins("DEV", '{"d":1}', "STUBUSAGE 100 0 10", "STUBFAILN 1") }, { i: ins("TEST", '{"t":1}') }), workspace: ws4 });
await run();
fs.renameSync(ws4, ws4moved);
const before = execAgents().length;
await click("#node-requirements .retry-btn"); await sleep(1500);
check("the Project Workspace is checked again: its folder is gone => nothing is retried, and the reason is shown", execAgents().length === before && (await settled()) && /Project Workspace: The folder does not exist/.test((await ev(`document.querySelector('.hint')?.innerText ?? ''`))), await ev(`document.querySelector('.hint')?.innerText ?? ''`));
fs.renameSync(ws4moved, ws4);
await sleep(300);
await doRetry();
check("with the folder back the retry completes the workflow", (await Promise.all(["agent-1", "agent-2", "agent-3"].map(st))).every(s => s === "Completed"), JSON.stringify(await Promise.all(["agent-1", "agent-2", "agent-3"].map(st))));

console.log("-- 5: no retry for a stopped (cancelled) workflow, none for failures that cannot be retried");
await load(chain3({ i: `ARCH\nSTUBPARTIAL partial\nSTUBUSAGE 100 0 10\nSTUBHANG 60` }, { i: ins("DEV", '{"d":1}') }, { i: ins("TEST", '{"t":1}') }));
await click("#node-requirements button:not(.icon):not(.stop-btn):not(.pause-btn):not(.resume-btn):not(.retry-btn)");
await waitFor(async () => jl(EXECLOG).length === 1, 40000); await sleep(500);
await click("#node-requirements .stop-btn"); await waitFor(settled, 15000); await sleep(500);
check("a Cancelled execution cannot be retried (Retry disabled, no note)", (await st("agent-1")) === "Cancelled" && (c = await ctl()).retry === true && c.note === null && hnewest().status === "Cancelled", JSON.stringify(c));
await load({ version: 1, nodes: [R, ag("agent-1", 0, "Architect", 'ARCH\nSTUBFINAL this is not json'), { id: "if-1", type: "if", x: 640, y: 100, slot: 2, field: "ok", operator: "equals", value: "true" }, ag("agent-2", 2, "Developer", ins("DEV", '{"d":1}'))],
  connections: [con("requirements", "agent-1"), con("agent-1", "if-1"), { from: "if-1", to: "agent-2", port: "true" }] });
await run();
check("an IF that cannot be evaluated fails the workflow, but evaluating it again would change nothing: no Retry", (await st("if-1")) === "Failed" && (c = await ctl()).retry === true && c.note === null && hnewest().status === "Failed", JSON.stringify(c));

console.log("-- 6: the retry state lives in memory and is invalidated by edits, by loading another workflow and by a new run");
const failing = () => chain3({ i: ins("ARCH", '{"a":1}') }, { i: ins("DEV", '{"d":1}', "STUBUSAGE 100 0 10", "STUBFAILN 1") }, { i: ins("TEST", '{"t":1}') });
await load(failing()); await run();
check("(a failed run: Retry available)", (await ctl()).retry === false);
await type("#node-requirements textarea", "build a todo app, but different");
check("changing the requirements disables Retry...", (await ctl()).retry === true && (await ctl()).note === null);
await type("#node-requirements textarea", "build a todo app");
check("... and restoring the text does not bring it back (the retry state is gone for good)", (await ctl()).retry === true);
await load(failing()); await run();
await click("#node-agent-1 button.settings"); await sleep(700);
await type(".form-panel textarea", ins("ARCH", '{"a":2}')); await click(".form-panel button:not(.secondary)"); await sleep(500);
check("editing an agent (its instructions) invalidates the retry", (await ctl()).retry === true && (await ctl()).note === null);
await load(failing()); await run();
await click(".mem-open"); await sleep(400); await type(".mem-new-key", "k"); await type(".mem-new-value", "v"); await click(".mem-add-btn"); await sleep(400); await click(".mem-close"); await sleep(300);
check("editing the shared memory invalidates the retry", (await ctl()).retry === true);
await load(failing()); await run();
await click("#node-agent-2 button.delete"); await sleep(500);
check("deleting a node invalidates the retry", (await ctl()).retry === true);
await load(failing()); await run();
const other = "retry-other"; fs.writeFileSync(path.join(WDIR, other + ".json"), JSON.stringify(failing()));
await click(".wfbar .wf-new"); await sleep(600); if ((await dialogText()) !== null) { await click(".wf-confirm"); await sleep(600); }
check("New / loading another workflow invalidates the retry", (await ctl()).retry === true && (await ctl()).note === null);
await load(failing()); await run();
check("(failure again: Retry available)", (await ctl()).retry === false);
// a NEW run discards the old retry state: the whole workflow runs again, and a failure of the new run is retried on its own
fs.rmSync(FAILS, { force: true }); // forget that the Developer failed already: its first run in the NEW execution fails again
await run();
check("a new run re-executes everything from the start (Architect again) and its own failure can be retried", count("ARCH") === 2 && count("DEV") === 2 && (await st("agent-2")) === "Failed" && (await ctl()).retry === false && hnewest().retryCount === undefined, JSON.stringify(execAgents()));
await doRetry();
check("... that retry runs only the NEW run's failed Developer (Architect stays at 2 runs; Developer 3 runs; Tester 1)", count("ARCH") === 2 && count("DEV") === 3 && count("TEST") === 1 && (await Promise.all(["agent-1", "agent-2", "agent-3"].map(st))).every(s => s === "Completed") && hnewest().retryCount === 1, JSON.stringify(execAgents()));

console.log("-- 7: the first agent itself fails: nothing completed yet, Retry runs it");
await load({ version: 1, nodes: [R, ag("agent-1", 0, "Architect", ins("ARCH", '{"a":1}', "STUBUSAGE 100 0 10", "STUBFAILN 1"))], connections: [con("requirements", "agent-1")] });
await run(); const f7 = (await st("agent-1")) === "Failed";
await doRetry();
check("a failed single agent is retried and completes; both attempts' tokens (2 x 100) are counted", f7 && (await st("agent-1")) === "Completed" && /Input 200/.test((await txt("#node-requirements .wf-usage .usage")) ?? "") && hnewest().status === "Completed" && hnewest().retryCount === 1, await txt("#node-requirements .wf-usage .usage"));

console.log("-- 8: summary");
check("Retry is disabled when nothing failed", (await ctl()).retry === true);

ws.close();
