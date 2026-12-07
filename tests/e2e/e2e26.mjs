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
const LOG = E.STUBLOG, WDIR = E.AIORCHESTRATOR_WORKFLOWS, HDIR = E.AIORCHESTRATOR_HISTORY, EXECLOG = E.STUBEXECLOG, APPLOG = E.STUBAPPLOG,
  TRUST = E.STUBTRUSTFILE, MODE = E.STUBMCPFILE, MCPFILE = E.STUBMCPFILE, CFGMODE = E.STUBCONFIGMODEFILE, USERCFG = E.STUBCONFIGFILE, SESS = E.STUBSESSIONFILE;
const jl = f => (fs.existsSync(f) ? fs.readFileSync(f, "utf8") : "").split("\n").filter(Boolean).map(l => JSON.parse(l));
const resetAll = () => { for (const f of [LOG, EXECLOG, E.STUBARGSLOG, E.STUBWRITELOG, APPLOG, SESS]) fs.rmSync(f, { force: true }); };
const fresh = async () => { await send("Page.navigate", { url: "http://localhost:5199/" }); await sleep(3500); await type("#node-requirements textarea", "build a todo app"); };
const runWf = async () => {
  await click("#node-requirements button:not(.icon)");
  for (let i = 0; i < 20 && !(await isRunning()); i++) await sleep(100);
  for (let i = 0; i < 1200 && await isRunning(); i++) await sleep(150);
  await sleep(700);
};
const dialogText = () => ev(`document.querySelector('.wf-panel')?.innerText ?? null`);
const loadFile = async name => { if ((await dialogText()) === null) { await click(".wfbar .wf-load-btn"); await sleep(500); } const pt = await ev(`(()=>{const r=[...document.querySelectorAll('.wf-row')].find(r=>r.querySelector('.wf-row-name').innerText===${q(name)});const b=r?.querySelector('.wf-load');if(!b)return null;const x=b.getBoundingClientRect();return{x:x.left+x.width/2,y:x.top+x.height/2}})()`); if (!pt) throw new Error("not listed: " + name); await clickAt(pt.x, pt.y); await sleep(700); if (await ev(`!!document.querySelector(".wf-confirm")`)) { await click(".wf-confirm"); await sleep(700); }
  if ((await ev(`document.querySelector("#node-requirements textarea").value`)) === "") await type("#node-requirements textarea", "build a todo app"); };   // Load asks first when Requirements were typed; a file WITHOUT Requirements clears the editor, so these tests type theirs after loading
const hnewest = () => JSON.parse(fs.readFileSync(path.join(HDIR, fs.readdirSync(HDIR).filter(f => f.endsWith(".json")).sort().at(-1)), "utf8"));
const txt = (sel) => ev(`(document.querySelector(${q(sel)})?.innerText ?? null)`).then(t => t && t.replace(/\s+/g, " ").trim());
const near = (a, b) => Math.abs(a - b) < 1e-9;

fs.mkdirSync(WDIR, { recursive: true });
fs.writeFileSync(MCPFILE, "[]");

// ---- workflows: Architect > Developer (graph) and a single Developer in a loop; usage per run comes from STUBUSAGE directives
const R = { id: "requirements", type: "requirements", x: 40, y: 100, slot: 0 };
const ag = (id, i, name, instr) => ({ id, type: "agent", x: 340 + 300 * i, y: 100, slot: i + 1, name, instructions: instr });
const con = (from, to) => ({ from, to });
const graph = (a, d) => ({ version: 1, nodes: [R, ag("agent-1", 0, "Architect", `ARCH\nSTUBFINAL {"a":1}\n${a}`), ag("agent-2", 1, "Developer", `DEV\nSTUBFINAL {"d":1}\n${d}`)], connections: [con("requirements", "agent-1"), con("agent-1", "agent-2")] });
const loop = (u, n = 3) => ({ version: 1, nodes: [R, ag("agent-1", 1, "Developer", `DEV\nSTUBFINAL {"d":1}\n${u}`), { id: "loop", type: "loop", x: 640, y: 400, slot: 9, maxIterations: n }], connections: [con("requirements", "loop"), con("loop", "agent-1"), con("agent-1", "loop")] });
const U1 = "STUBUSAGE 1000000 400000 50000", U2 = "STUBUSAGE 200000 0 10000";   // 1M input of which 400k cached + 50k output; 200k input + 10k output

let k = 0;
const scenario = async (wf, userCfg) => {
  const name = "cost" + (++k);
  fs.writeFileSync(path.join(WDIR, name + ".json"), JSON.stringify(wf));
  fs.writeFileSync(TRUST, "[]"); fs.writeFileSync(CFGMODE, "");
  if (userCfg === undefined) fs.rmSync(USERCFG, { force: true }); else fs.writeFileSync(USERCFG, JSON.stringify({ approval_policy: "on-request", sandbox_mode: "workspace-write", ...userCfg }));
  resetAll();
  await fresh(); await loadFile(name); await runWf();
};
const node = async n => ({ model: await txt(`#node-${n} .model-info`), cost: await txt(`#node-${n} .cost`), credits: await txt(`#node-${n} .cost-credits`), usd: await txt(`#node-${n} .cost-usd`), partial: await txt(`#node-${n} .cost-partial`) });
const wfl = async () => ({ model: await txt("#node-requirements .wf-usage .model-info"), cost: await txt("#node-requirements .wf-usage .cost"), credits: await txt("#node-requirements .wf-usage .cost-credits"), usd: await txt("#node-requirements .wf-usage .cost-usd"), partial: await txt("#node-requirements .wf-usage .cost-partial"), note: await txt("#node-requirements .wf-usage .cost-note") });

await send("Page.enable");
await send("Emulation.setDeviceMetricsOverride", { width: 1500, height: 1300, deviceScaleFactor: 1, mobile: false });

console.log("-- 1: two models (one per agent), Standard speed: per-agent and workflow cost, cached and uncached input priced separately");
await scenario(graph(U1, U2), { model: ["gpt-6.2-sol", "gpt-6.2-astra"], model_reasoning_effort: ["high", "low"], service_tier: "default" });
let a = await node("agent-1"), d = await node("agent-2"), w = await wfl();
check("Architect: the model, reasoning effort and speed Codex reported for its run", a.model === "Model gpt-6.2-sol · reasoning high · Standard", a.model);
check("Developer: its own model / effort", d.model === "Model gpt-6.2-astra · reasoning low · Standard", d.model);
// Architect on GPT-6.2 Sol: 600,000 uncached x 50 + 400,000 cached x 2.5 + 50,000 output x 250 (credits per 1M) = 30 + 1 + 12.5 = 43.5 credits; 25 credits = $1
check("Architect cost = uncached input at the input rate + cached input at the CACHED rate + output: 43.50 credits ≈ $1.74", a.credits === "43.50 credits" && a.usd === "$1.74", JSON.stringify(a));
// Developer on GPT-6.2 Astra: 200,000 x 200 + 10,000 x 1000 = 40 + 10 = 50 credits = $2.00
check("Developer cost on another model: 50.00 credits ≈ $2.00", d.credits === "50.00 credits" && d.usd === "$2.00", JSON.stringify(d));
check("workflow total: both models listed, 93.50 credits ≈ $3.74, nothing unpriced", /gpt-6\.2-sol · reasoning high · Standard; gpt-6\.2-astra · reasoning low · Standard/.test(w.model) && w.credits === "93.50 credits" && w.usd === "$3.74" && w.partial === null, JSON.stringify(w));
check("it says ESTIMATED everywhere and 'not your actual subscription charges' (label + note + tooltip)", /^Estimated cost ≈/.test(a.cost) && /Estimates only: not your actual subscription charges/.test(w.note) && /NOT your actual subscription charge/.test(await ev(`document.querySelector('#node-agent-1 .cost').title`)) && (await ev(`document.querySelector('#node-agent-1 .cost').title`)).includes("https://learn.chatgpt.com/docs/pricing"));
check("the token counts are still shown as before (input / cached / output)", /Input 1,000,000/.test((await txt("#node-agent-1 .usage")) ?? "") && /Cached 400,000/.test((await txt("#node-agent-1 .usage")) ?? ""));
let h = hnewest(), s1 = h.steps.find(x => x.nodeId === "agent-1"), s2 = h.steps.find(x => x.nodeId === "agent-2");
check("history: each step keeps model, effort, speed, credits and USD-equivalent (an estimate)", s1.cost.model === "gpt-6.2-sol" && s1.cost.effort === "high" && s1.cost.speed === "default" && near(s1.cost.credits, 43.5) && near(s1.cost.usd, 1.74) && s1.cost.unavailable === undefined && s2.cost.model === "gpt-6.2-astra" && near(s2.cost.credits, 50) && near(s2.cost.usd, 2), JSON.stringify([s1.cost, s2.cost]));
check("history: the execution total (93.5 credits, $3.74, 2 priced, 0 unpriced) and its basis (source, date, 'NOT your actual subscription charge')", near(h.cost.credits, 93.5) && near(h.cost.usd, 3.74) && h.cost.pricedRuns === 2 && h.cost.unpricedRuns === 0 && /learn\.chatgpt\.com\/docs\/pricing/.test(h.cost.basis) && /2026-12-01/.test(h.cost.basis) && /NOT your actual subscription charge/.test(h.cost.basis), JSON.stringify(h.cost));
await click(".hist-open"); await sleep(500); await click(".hist-row .hist-view"); await sleep(600);
const ht = await txt(".hist-cost-total");
const hsteps = await ev(`JSON.stringify([...document.querySelectorAll('.hist-step-cost')].map(e=>e.textContent.replace(/\\s+/g,' ').trim()))`).then(JSON.parse);
check("the History view shows the total and each step's model and estimated cost, with the 'not an actual charge' note", /93\.50 credits/.test(ht) && /\$3\.74/.test(ht) && /NOT your actual subscription charge/.test(ht) && hsteps.length === 2 && /gpt-6\.2-sol/.test(hsteps[1]) && /43\.50 credits/.test(hsteps[1]) && /gpt-6\.2-astra/.test(hsteps[0]), JSON.stringify([ht.slice(0, 160), hsteps]));
await click(".hist-close"); await sleep(300);

console.log("-- 2: cached input has its own price (all input cached) and Fast speed");
await scenario(graph("STUBUSAGE 1000000 1000000 0", "STUBUSAGE 1000000 0 0"), { model: "gpt-6.2-sol", model_reasoning_effort: "medium", service_tier: "default" });
a = await node("agent-1"); d = await node("agent-2");
check("1M input, ALL cached = 1M x 2.5 credits = 2.50 credits; the same 1M uncached = 50.00 credits (cached is not priced as input)", a.credits === "2.50 credits" && d.credits === "50.00 credits", JSON.stringify([a.credits, d.credits]));
await scenario(graph(U1, U2), { model: "gpt-6.2-sol", model_reasoning_effort: "high", service_tier: "priority" });
a = await node("agent-1"); d = await node("agent-2"); w = await wfl();
check("Fast speed (service tier 'priority') is shown as Fast and priced at the page's 2x credit multiplier: 87.00 / 25.00 credits", a.model === "Model gpt-6.2-sol · reasoning high · Fast" && a.credits === "87.00 credits" && a.usd === "$3.48" && d.credits === "25.00 credits" && d.usd === "$1.00" && w.credits === "112.00 credits" && w.usd === "$4.48", JSON.stringify([a, d, w.credits]));
check("history: the speed is stored as Codex reported it", hnewest().steps.find(x => x.nodeId === "agent-1").cost.speed === "priority");
await scenario(graph(U1, U2), { model: "gpt-5.6-sol", model_reasoning_effort: "high" });
a = await node("agent-1");
check("another row of the price list (GPT-5.6 Sol, 100 / 10 / 500): 60 + 4 + 25 = 89.00 credits ≈ $3.56; no speed reported = Standard", a.credits === "89.00 credits" && a.usd === "$3.56" && a.model === "Model gpt-5.6-sol · reasoning high · Standard", JSON.stringify(a));

console.log("-- 3: 'Not available' when the model, the price or the usage is unknown (never a guess)");
await scenario(graph(U1, U2), { model: "gpt-9-mystery", model_reasoning_effort: "high", service_tier: "default" });
a = await node("agent-1"); w = await wfl();
check("a model that is not on the price list: the model is shown, the cost is 'Not available' with the reason", a.model === "Model gpt-9-mystery · reasoning high · Standard" && a.cost === "Estimated cost: Not available (no official price for model 'gpt-9-mystery')" && a.credits === null && w.cost.startsWith("Estimated cost: Not available"), JSON.stringify([a.cost, w.cost]));
h = hnewest();
check("history: no invented numbers — the step records why, the execution has no cost total", h.steps.filter(x => x.type === "agent").every(x => x.cost.credits === undefined && x.cost.usd === undefined && /no official price for model/.test(x.cost.unavailable)) && h.cost === undefined);
await scenario(graph(U1, U2), { model_reasoning_effort: "high" });
a = await node("agent-1");
check("model not reported by Codex: 'Model: Not available' and 'Estimated cost: Not available (the model is not known)'", a.model === "Model: Not available" && a.cost === "Estimated cost: Not available (the model is not known)", JSON.stringify(a));
await scenario(graph(U1, U2), { model: "gpt-5.6-sol", service_tier: "priority" });
a = await node("agent-1");
check("a speed the price list has no multiplier for (Fast on GPT-5.6 Sol): Not available", a.cost === "Estimated cost: Not available (no official price for Fast speed of gpt-5.6-sol)" && a.model === "Model gpt-5.6-sol · reasoning n/a · Fast", JSON.stringify(a));
await scenario(graph(U1, U2), { model: "gpt-6.2-sol", service_tier: "ultrafast" });
a = await node("agent-1");
check("an unknown speed ('ultrafast'): shown as reported, cost Not available", a.cost === "Estimated cost: Not available (no official price for ultrafast speed of gpt-6.2-sol)" && /· ultrafast$/.test(a.model), JSON.stringify(a));
await scenario(graph("STUBNOUSAGE", U2), { model: "gpt-6.2-sol", model_reasoning_effort: "high" });
a = await node("agent-1"); d = await node("agent-2"); w = await wfl();
check("no token usage reported: Not available for that agent (the other is priced); the workflow total counts what could be priced and says '1 run(s) not priced'", a.cost === "Estimated cost: Not available (Codex reported no token usage)" && d.credits === "12.50 credits" && w.credits === "12.50 credits" && w.partial === "· 1 run(s) not priced", JSON.stringify([a.cost, d.credits, w.credits, w.partial]));
await scenario(graph(U1, U2), { model: ["gpt-6.2-sol", "gpt-9-x"], model_reasoning_effort: "high" });
a = await node("agent-1"); d = await node("agent-2"); w = await wfl();
check("partial pricing: Architect priced, Developer's model unknown => total = priced part, '1 run(s) not priced'", a.credits === "43.50 credits" && /Not available/.test(d.cost) && w.credits === "43.50 credits" && w.partial === "· 1 run(s) not priced", JSON.stringify([a.credits, d.cost, w.credits, w.partial]));
h = hnewest();
check("history: pricedRuns 1, unpricedRuns 1", h.cost.pricedRuns === 1 && h.cost.unpricedRuns === 1 && near(h.cost.credits, 43.5));

console.log("-- 4: a loop: the cost of every iteration is added up per agent and per workflow");
await scenario(loop("STUBUSAGE 100000 0 10000", 3), { model: "gpt-6.2-sol", model_reasoning_effort: "low", service_tier: "default" });
a = await node("agent-1"); w = await wfl();
check("3 iterations x (100,000 x 50 + 10,000 x 250 per 1M = 7.50 credits) = 22.50 credits ≈ $0.90, for the agent and the workflow; the same model is listed once", a.credits === "22.50 credits" && a.usd === "$0.9000" && w.credits === "22.50 credits" && w.usd === "$0.9000" && a.model === "Model gpt-6.2-sol · reasoning low · Standard", JSON.stringify([a, w.credits]));
h = hnewest();
check("history: three steps of 7.5 credits and a total of 22.5", h.steps.filter(x => x.type === "agent").length === 3 && h.steps.filter(x => x.type === "agent").every(x => near(x.cost.credits, 7.5)) && near(h.cost.credits, 22.5) && h.cost.pricedRuns === 3);

console.log("-- 5: nothing else changed");
check("token usage and durations are still shown for the workflow (existing usage monitoring)", /Input/.test((await txt("#node-requirements .wf-usage .usage")) ?? "") && /(ms|s)$/.test((await txt("#node-requirements .wf-usage .u-time")) ?? ""));
check("security verification still ran for every agent run (config/read before each run) and cost estimates never used the usage limits", jl(APPLOG).filter(x => x.method === "config/read").length === 3 && !jl(APPLOG).some(x => x.method === "account/rateLimits/read"));
fs.rmSync(USERCFG, { force: true });

ws.close();
