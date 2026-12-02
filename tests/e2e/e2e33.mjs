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
const ag = (id, i, name, instr, extra = {}) => ({ id, type: "agent", x: 340 + 330 * (i % 3), y: 100 + 450 * Math.floor(i / 3), slot: i + 1, name, instructions: instr, model: "gpt-6.2-sol", reasoningEffort: "high", ...extra });
const con = (from, to, port) => (port ? { from, to, port } : { from, to });
let n = 0;
const load = async wf => { const name = "cont" + (++n); fs.writeFileSync(path.join(WDIR, name + ".json"), JSON.stringify(wf)); resetAll(); await fresh(); await loadFile(name); return name; };
const waitRun = async () => { await waitFor(async () => !(await settled()), 10000); await waitFor(settled, 120000); await sleep(700); };
const run = async () => { await click("#node-requirements button:not(.icon):not(.stop-btn):not(.pause-btn):not(.resume-btn):not(.retry-btn):not(.continue-btn)"); await waitRun(); };
const doRetry = async () => { await click("#node-requirements .retry-btn"); await waitRun(); };
const doContinue = async extra => { if (extra !== undefined) await type("#node-requirements .continue-extra", String(extra)); await click("#node-requirements .continue-btn"); await waitRun(); };
const ccl = () => ev(`(()=>{const g=s=>document.querySelector('#node-requirements '+s); const b=g('.continue-btn'); const e=g('.continue-extra');
  return JSON.stringify({btn: b ? {disabled: b.disabled, text: b.innerText} : null, extra: e?.value ?? null, extraMax: e?.max ?? null, note: g('.continue-note')?.innerText ?? null, retryDisabled: g('.retry-btn')?.disabled, retryNote: g('.retry-note')?.innerText ?? null, runDisabled: [...document.querySelectorAll('#node-requirements button')].find(x=>/Run/.test(x.innerText))?.disabled})})()`).then(JSON.parse);
const loopText = () => txt("#node-loop .iteration");
const wfCost = async () => parseFloat(((await txt("#node-requirements .wf-usage .cost-credits")) ?? "").replace(/[^0-9.]/g, ""));
const credits = h => h.steps.filter(s => s.type === "agent").reduce((a, s) => a + (s.cost?.credits ?? 0), 0);
const hasAll = (argv, ...kv) => kv.every(x => argv.includes(x));

// Architect -> Loop -> Developer -> Reviewer -> IF approved (False -> back to the Loop). The Architect writes shared memory, the Developer reads it
// and reuses its session; the Reviewer (STUBAPPROVEAT n) approves from its n-th review on. Every agent has a model, so every run has a cost estimate.
const loopWf = (max, approveAt, devExtra = "") => ({ version: 1,
  nodes: [R,
    ag("agent-1", 0, "Architect", 'ARCH\nSTUBFINAL {"memory":{"note":"from-A"}}\nSTUBUSAGE 100 0 10', { writesMemory: true }),
    ag("agent-2", 1, "Developer", `DEV\nSTUBFINAL {"code":"v"}\nSTUBUSAGE 200 0 20${devExtra ? "\n" + devExtra : ""}`, { reuseSession: true, readsMemory: true }),
    ag("agent-3", 2, "Reviewer", `REV\nSTUBAPPROVEAT ${approveAt}\nSTUBUSAGE 50 0 5`),
    { id: "if-1", type: "if", x: 340, y: 550, slot: 5, field: "approved", operator: "equals", value: "true" },
    { id: "loop", type: "loop", x: 700, y: 550, slot: 9, maxIterations: max }],
  connections: [con("requirements", "agent-1"), con("agent-1", "loop"), con("loop", "agent-2"), con("agent-2", "agent-3"), con("agent-3", "if-1"), con("if-1", "loop", "false")] });

await send("Page.enable");
await send("Emulation.setDeviceMetricsOverride", { width: 1500, height: 1300, deviceScaleFactor: 1, mobile: false });

console.log("-- 1: the loop reaches its limit (2 iterations, no approval): Continue Loop appears and finishes the job from the last Reviewer feedback");
await load(loopWf(2, 3));
let c = await ccl();
check("before any run there is no Continue Loop button", c.btn === null && c.note === null, JSON.stringify(c));
await run();
check("the loop ran 2 iterations without approval: Architect 1x, Developer 2x, Reviewer 2x", seq(execAgents(), ["ARCH", "DEV", "REV", "DEV", "REV"]), JSON.stringify(execAgents()));
check("the Loop node shows Failed: maximum iterations reached without approval", (await st("loop")) === "Failed" && /Iteration 2\/2: maximum iterations reached without approval/.test((await loopText()) ?? ""), await loopText());
c = await ccl();
check("Continue Loop appears, enabled, with the default of 3 more iterations and an explanation", c.btn?.text === "Continue Loop" && c.btn.disabled === false && c.extra === "3" && /stopped after 2 iterations without approval/.test(c.note ?? "") && /not repeated/.test(c.note ?? ""), JSON.stringify(c));
check("Retry is NOT offered (no agent failed) and Run stays available", c.retryDisabled === true && c.retryNote === null && c.runDisabled === false, JSON.stringify(c));
const h0 = hnewest(), idBefore = hfiles().at(-1), filesBefore = hfiles().length, costBefore = await wfCost(), usageTextBefore = await txt("#node-requirements .wf-usage .usage");
check("history before: Failed 'Maximum iterations reached without approval (2/2)', 5 agent steps, no continues", h0.status === "Failed" && /Maximum iterations reached without approval \(2\/2\)/.test(h0.error ?? "") && h0.steps.filter(s => s.type === "agent").length === 5 && h0.continueCount === undefined && /Input 600/.test(usageTextBefore ?? ""), `${h0.status} ${h0.error} ${usageTextBefore}`);
check("every run so far has a cost estimate (the stub model is priced)", costBefore > 0 && credits(h0) > 0 && Math.abs(costBefore - credits(h0)) < 0.011, `${costBefore} vs ${credits(h0)}`);
const sessionBefore = jl(EXECLOG).filter(x => x.agent === "DEV")[0].session.id;
await sleep(3000);                                  // waiting before the click is not running time
await doContinue();
const ex = jl(EXECLOG), cs = calls();
check("after Continue Loop: the Architect did NOT run again; Developer + Reviewer ran 1 more iteration and the Reviewer approved: A, D, R, D, R, D, R", seq(execAgents(), ["ARCH", "DEV", "REV", "DEV", "REV", "DEV", "REV"]), JSON.stringify(execAgents()));
check("... the Architect node still shows its original output and status (nothing outside the loop was touched)", (await st("agent-1")) === "Completed" && (await nodeText("agent-1")) === '{"memory":{"note":"from-A"}}');
check("the first run after continuing is the Developer and it received the LAST Reviewer feedback ('review #2') as the previous agent's output", /^DEV/.test(cs[5]) && /Output of the previous agent \(Reviewer\)/.test(cs[5]) && /review #2/.test(cs[5]) && !/review #3/.test(cs[5]), cs[5].slice(-160));
check("the Reviewer after it saw the new Developer output and approved on its 3rd review", /^REV/.test(cs[6]) && /"approved":\s*true/.test(await nodeText("agent-3")) && /review #3/.test(await nodeText("agent-3")), await nodeText("agent-3"));
check("the workflow ends Completed: Developer, Reviewer, IF (True) Completed; the Loop shows iteration 3 (the counter continued from 2, with a maximum now of 5)", (await Promise.all(["agent-1", "agent-2", "agent-3", "if-1", "loop"].map(st))).every(s => s === "Completed") && /Iteration 3\/5/.test((await loopText()) ?? ""), `${await loopText()}`);
check("the Developer's session was preserved: ONE session id in all 3 runs, the runs after the first resumed it (also the one after Continue Loop)", new Set(ex.filter(x => x.agent === "DEV").map(x => x.session.id)).size === 1 && ex.filter(x => x.agent === "DEV")[0].session.id === sessionBefore && seq(ex.filter(x => x.agent === "DEV").map(x => x.session.resumed), [false, true, true]), JSON.stringify(ex.filter(x => x.agent === "DEV").map(x => x.session)));
check("the shared memory was preserved: all 3 Developer prompts have the Architect's note", cs.filter(x => /^DEV/.test(x)).length === 3 && cs.filter(x => /^DEV/.test(x)).every(x => x.includes('note = "from-A"')));
const h1 = hnewest();
check("usage accumulated, not reset: workflow input 100 + 3 x (200 + 50) = 850 (it was 600); the Developer 600", /Input 850/.test((await txt("#node-requirements .wf-usage .usage")) ?? "") && /Input 600/.test((await txt("#node-agent-2 .usage")) ?? ""), `${await txt("#node-requirements .wf-usage .usage")} | ${await txt("#node-agent-2 .usage")}`);
const costAfter = await wfCost();
check("the cost accumulated: the workflow estimate grew (it was " + costBefore + ") and equals the sum of all 7 runs in the history", costAfter > costBefore && Math.abs(costAfter - credits(h1)) < 0.011 && h1.steps.filter(s => s.type === "agent").length === 7, `${costAfter} vs ${credits(h1)}`);
check("... and the 5 earlier steps kept their own cost, tokens and output exactly (nothing re-priced or rewritten)", seq(h1.steps.slice(0, h0.steps.length).filter(s => s.type === "agent").map(s => [s.name, s.iteration, s.cost, s.usage, s.output]), h0.steps.filter(s => s.type === "agent").map(s => [s.name, s.iteration, s.cost, s.usage, s.output])));
check("history: the SAME record was updated (same id, same number of files)", hfiles().at(-1) === idBefore && hfiles().length === filesBefore && h1.id === h0.id, `${idBefore} ${hfiles().at(-1)}`);
check("history: Completed, no error, continueCount 1 and NO retries", h1.status === "Completed" && h1.error === undefined && h1.continueCount === 1 && h1.retryCount === undefined, `${h1.status} ${h1.error} ${h1.continueCount} ${h1.retryCount}`);
check("history: loop iterations 1, 2, 3 (counter continued); the continuation is a step of its own; Iteration 3 follows the 'maximum reached' failure", seq(h1.steps.filter(s => s.type === "loop" && /^Iteration/.test(s.output ?? "")).map(s => s.iteration), [1, 2, 3]) && h1.steps.some(s => s.type === "loop" && /^Continued by the user: 3 more iteration\(s\), new maximum 5/.test(s.output ?? "")) && h1.steps.some(s => s.type === "loop" && s.status === "Failed"), JSON.stringify(h1.steps.filter(s => s.type === "loop").map(s => [s.iteration, s.status, s.output])));
check("history: iterations of the agent steps 1,1,2,2,3,3 and exactly one Architect step", seq(h1.steps.filter(s => s.type === "agent" && s.name !== "Architect").map(s => s.iteration), [1, 1, 2, 2, 3, 3]) && h1.steps.filter(s => s.name === "Architect").length === 1);
check("history: the duration is the time it ran, not the 3 s waiting before Continue Loop", h1.durationMs + 2500 < new Date(h1.endedAt) - new Date(h1.startedAt), `${h1.durationMs} ms of ${new Date(h1.endedAt) - new Date(h1.startedAt)}`);
c = await ccl();
check("Continue Loop is gone after the approval; Run is available again", c.btn === null && c.note === null && c.runDisabled === false, JSON.stringify(c));
const guard = x => hasAll(x.argv, "approval_policy=never", "sandbox_mode=read-only", "features.hooks=false") || (x.argv.includes("approval_policy=never") && x.argv.includes("sandbox_mode=read-only"));
check("security: every run — the continued ones too — kept every restriction (approvals never, read-only sandbox), was resumed by explicit id, and was verified again (7 config/read)", ex.length === 7 && ex.every(guard) && ex.filter(x => x.agent === "DEV").slice(1).every(x => x.argv[1] === "resume") && jl(APPLOG).filter(x => x.method === "config/read").length === 7, `${ex.length} runs, ${jl(APPLOG).filter(x => x.method === "config/read").length} config/read`);
await click(".hist-open"); await sleep(500); await click(".hist-row .hist-view"); await sleep(600);
const hv = await txt(".hist-panel");
check("the History view says the loop was continued once", /Loop continued after reaching its maximum: 1 time\(s\)/.test(hv ?? ""), (hv ?? "").slice(0, 300));
await click(".hist-close"); await sleep(300);

console.log("-- 2: the number of iterations is validated; editing the workflow takes the offer away");
await load(loopWf(1, 99));
await run();
c = await ccl();
check("the loop (max 1) stopped without approval: Continue Loop is offered, at most 10 more", c.btn?.disabled === false && c.extraMax === "10" && /adds up to 10 more/i.test(c.note ?? ""), JSON.stringify(c));
for (const bad of ["0", "-3", "11"]) { await type("#node-requirements .continue-extra", bad); check(`${bad} more iterations: the button is disabled`, (await ccl()).btn.disabled === true); }
await type("#node-requirements .continue-extra", "10");
check("10 more iterations: allowed", (await ccl()).btn.disabled === false);
const execsBefore2 = execAgents().length;
await type("#node-requirements textarea", "build a todo app, but different");
c = await ccl();
check("changing the requirements removes Continue Loop (the kept state belongs to the old workflow); nothing ran", c.btn === null && execAgents().length === execsBefore2, JSON.stringify(c));
await type("#node-requirements textarea", "build a todo app");
check("... and restoring the text does not bring it back", (await ccl()).btn === null);

console.log("-- 3: it can be continued again and again: the record stays Failed until the loop is approved");
await load(loopWf(1, 4));
await run();
const id3 = hfiles().at(-1);
await doContinue(1);
c = await ccl();
check("+1 iteration: ran iteration 2, not approved: Continue Loop is offered again ('after 2 iterations'), Failed again", /stopped after 2 iterations/.test(c.note ?? "") && c.btn?.disabled === false && (await st("loop")) === "Failed" && hnewest().status === "Failed" && hnewest().continueCount === 1, JSON.stringify(c));
check("... the Architect still ran once; Developer 2, Reviewer 2", count("ARCH") === 1 && count("DEV") === 2 && count("REV") === 2, JSON.stringify(execAgents()));
await doContinue(2);
const h3 = hnewest();
check("+2 more: iterations 3 and 4; the Reviewer approved at its 4th review: Completed; Architect 1x, Developer 4x, Reviewer 4x", (await st("loop")) === "Completed" && /Iteration 4\/4/.test((await loopText()) ?? "") && count("ARCH") === 1 && count("DEV") === 4 && count("REV") === 4, `${await loopText()} ${JSON.stringify(execAgents())}`);
check("history: the same record (continueCount 2, Completed, no error), iterations 1..4 counted on", hfiles().at(-1) === id3 && h3.status === "Completed" && h3.error === undefined && h3.continueCount === 2 && seq(h3.steps.filter(s => s.type === "loop" && /^Iteration/.test(s.output ?? "")).map(s => s.iteration), [1, 2, 3, 4]), `${h3.status} ${h3.error} ${h3.continueCount}`);
check("... the one Developer session ran through all 4 iterations (resumed every time after the first)", new Set(jl(EXECLOG).filter(x => x.agent === "DEV").map(x => x.session.id)).size === 1 && seq(jl(EXECLOG).filter(x => x.agent === "DEV").map(x => x.session.resumed), [false, true, true, true]));
check("... usage 100 + 4 x 250 = 1100 input", /Input 1,?100\b/.test((await txt("#node-requirements .wf-usage .usage")) ?? ""), await txt("#node-requirements .wf-usage .usage"));

console.log("-- 4: Stop during a continued run: that execution cannot be continued again (a stopped run never can); the record is Cancelled");
await load(loopWf(1, 99, "STUBHANGRESUME 60"));
await run();
check("(the loop stopped at its limit: Continue Loop offered)", (await ccl()).btn?.disabled === false);
await click("#node-requirements .continue-btn");
await waitFor(async () => jl(EXECLOG).length === 4, 40000); await sleep(600);
await click("#node-requirements .stop-btn"); await waitFor(settled, 15000); await sleep(700);
c = await ccl();
const h4 = hnewest();
check("Stop cancelled the resumed Developer of the continued iteration; no Continue Loop and no Retry afterwards", (await st("agent-2")) === "Cancelled" && c.btn === null && c.retryDisabled === true, JSON.stringify(c));
check("history: Cancelled (the earlier 'maximum reached' failure is settled by the continuation), continueCount 1", h4.status === "Cancelled" && h4.continueCount === 1 && h4.steps.at(-1).status === "Cancelled", `${h4.status} ${h4.error} ${h4.continueCount}`);

console.log("-- 5: security is revalidated when the loop is continued");
await load(loopWf(1, 2));
await run();
fs.writeFileSync(CFGMODE, "error");
const execsBefore5 = jl(EXECLOG).length;
await doContinue(1);
c = await ccl();
check("the configuration cannot be verified => the continued Developer FAILS before codex exec starts (no new exec), with the reason", (await st("agent-2")) === "Failed" && /Security configuration cannot be verified/.test(await nodeText("agent-2")) && jl(EXECLOG).length === execsBefore5, `${jl(EXECLOG).length} vs ${execsBefore5}`);
check("... the failure is an agent failure now: Retry is offered for the Developer (and Continue Loop is not)", c.btn === null && c.retryDisabled === false && /Retry runs again: Developer/.test(c.retryNote ?? ""), JSON.stringify(c));
fs.writeFileSync(CFGMODE, "");
await doRetry();
const h5 = hnewest();
check("once Codex can verify it again, Retry completes the continued iteration with the CONTINUED maximum: iteration 2 approved; Architect 1x, Developer 2x, Reviewer 2x", (await st("loop")) === "Completed" && /Iteration 2\/2/.test((await loopText()) ?? "") && seq(execAgents(), ["ARCH", "DEV", "REV", "DEV", "REV"]), `${await loopText()} ${JSON.stringify(execAgents())}`);
check("history: one record, Completed, continueCount 1 and retryCount 1; the Developer has attempts 1 (iteration 1), 1 (failed, iteration 2) and 2", h5.status === "Completed" && h5.continueCount === 1 && h5.retryCount === 1 && seq(h5.steps.filter(s => s.name === "Developer").map(s => [s.iteration, s.attempt ?? 1, s.status]), [[1, 1, "Completed"], [2, 1, "Failed"], [2, 2, "Completed"]]), JSON.stringify(h5.steps.filter(s => s.name === "Developer").map(s => [s.iteration, s.attempt ?? 1, s.status])));
check("every run that did start kept the restrictions", jl(EXECLOG).every(guard));

ws.close();
