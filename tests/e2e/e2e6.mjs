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
const LOG = process.env.STUBLOG;
const COUNTER = path.join(process.env.TEMP, "stub-review-count.txt");
const calls = () => (fs.existsSync(LOG) ? fs.readFileSync(LOG, "utf8") : "").split("===CALL===").slice(1).map(s => s.replace(/^\r?\n/, ""));
const marker = c => { const l = c.split(/\r?\n/)[0].trim(); return l.startsWith("REVIEW") ? "REV" : l; };
const seq = () => calls().map(marker).join(",");
const loopText = () => ev(`document.querySelector('#node-loop .iteration')?.innerText ?? null`);
const loopStatus = () => ev(`document.querySelector('#node-loop .status')?.innerText ?? null`);
const ifText = () => ev(`document.querySelector('#node-if-1 .iteration')?.innerText ?? null`);
const ifStatus = () => ev(`document.querySelector('#node-if-1 .status')?.innerText ?? null`);
const edgeInfo = () => ev(`JSON.stringify([...document.querySelectorAll('path.edge')].map(e=>e.dataset.from+(e.dataset.port?':'+e.dataset.port:'')+'>'+e.dataset.to+(e.classList.contains('followed')?'*':'')))`).then(JSON.parse);
const allEdges = async () => (await edgeInfo()).map(x => x.replace(/\*$/, ""));
const followed = async () => (await edgeInfo()).filter(x => x.endsWith("*")).map(x => x.slice(0, -1));
const dragSel = async (a, b) => dragXY(await center(a), await center(b));
const setSelect = sel => v => ev(`(()=>{const s=document.querySelector(${q(sel)});s.value=${q(v)};s.dispatchEvent(new Event('change',{bubbles:true}))})()`).then(() => sleep(300));
const toolbarDisabled = label => ev(`[...document.querySelectorAll('.toolbar button')].find(b=>b.innerText.includes(${q(label)})).disabled`);
const run = async () => {
  if (fs.existsSync(LOG)) fs.unlinkSync(LOG);
  fs.rmSync(COUNTER, { force: true });
  await click("#node-requirements button:not(.icon)");
  const followedCounts = [], loops = [];
  for (let i = 0; i < 400 && (i < 3 || await isRunning()); i++) {
    const n = (await followed()).length; if (followedCounts.at(-1) !== n) followedCounts.push(n);
    const l = `${await loopStatus()}|${await loopText()}`; if (loops.at(-1) !== l) loops.push(l);
    await sleep(150);
  }
  const l = `${await loopStatus()}|${await loopText()}`; if (loops.at(-1) !== l) loops.push(l);
  return { followedCounts, loops };
};
const same2 = (a, b) => JSON.stringify([...a].sort()) === JSON.stringify([...b].sort());
const STATUSES = ["agent-1", "agent-2", "agent-3", "agent-4"];

await send("Page.enable");
await send("Emulation.setDeviceMetricsOverride", { width: 1300, height: 1400, deviceScaleFactor: 1, mobile: false });
await send("Page.navigate", { url: "http://localhost:5199/" });
await sleep(4000);
await type("#node-requirements textarea", "build a todo app");

console.log("-- 1: the IF node");
await click(".toolbar > button:nth-last-child(3)"); // + Add IF
check("IF node appears with default condition approved equals true", (await center("#node-if-1")) !== null &&
  (await ev(`document.querySelector('#node-if-1 .cond-field').value`)) === "approved" &&
  (await ev(`document.querySelector('#node-if-1 select').value`)) === "equals" &&
  (await ev(`document.querySelector('#node-if-1 .cond-value').value`)) === "true");
const pin = await center("#node-if-1 .port.in"), pt = await center('#node-if-1 .port.out[data-port="true"]'), pf = await center('#node-if-1 .port.out[data-port="false"]');
check("one input port and two outputs: True above False, on the right edge", !!pin && !!pt && !!pf && pt.y < pf.y && pt.x > pin.x + 200, JSON.stringify({ pin, pt, pf }));
check("output ports are labelled True / False", (await ev(`[...document.querySelectorAll('#node-if-1 .port.out em')].map(e=>e.innerText).join(',')`)) === "True,False");
check("unconnected IF => Run disabled, reason names it", (await runDisabled()) && /IF 1/.test(await hint()), await hint());

console.log("-- 2: build Requirements > Architect > Loop > Developer > Reviewer > IF (True > Publisher, False > Loop)");
await addAgent("Reviewer", "REVIEW_SECOND"); await addAgent("Publisher", "PUB");
await editAgent("agent-1", null, "ARCH"); await editAgent("agent-2", null, "DEV");
await click(".toolbar > button:nth-last-child(2)"); // + Add Loop
check("Loop node added", (await center("#node-loop")) !== null);
await delEdge("agent-1", "agent-2");
await dragPorts("agent-1", "loop"); await dragPorts("loop", "agent-2"); await dragPorts("agent-2", "agent-3"); await dragPorts("agent-3", "if-1");
await dragSel('#node-if-1 .port.out[data-port="true"]', "#node-agent-4 .port.in");
await dragSel('#node-if-1 .port.out[data-port="false"]', "#node-loop .port.in");
const expectEdges = ["requirements>agent-1", "agent-1>loop", "loop>agent-2", "agent-2>agent-3", "agent-3>if-1", "if-1:true>agent-4", "if-1:false>loop"];
check("connections stored with the IF port", same2(await allEdges(), expectEdges), JSON.stringify(await allEdges()));
check("valid graph => Run enabled, no hint", !(await runDisabled()) && (await hint()) === null, await hint());
check("no edge is highlighted before a run", (await followed()).length === 0);

console.log("-- 3: run A: Reviewer rejects, then approves in iteration 2 (max 3)");
const A = await run();
console.log("   loop:", A.loops.join("  "), " followed-edge counts:", A.followedCounts.join(","));
check("calls: ARCH, DEV, REV, DEV, REV, PUB (False repeated the Loop, True exited to Publisher)", seq() === "ARCH,DEV,REV,DEV,REV,PUB", seq());
check("Loop exited early: Completed at Iteration 2/3", A.loops.at(-1) === "Completed|Iteration 2/3", A.loops.at(-1));
check("IF shows its last result", (await ifStatus()) === "Completed" && /approved equals true → True/.test(await ifText()), await ifText());
check("Publisher got the Reviewer's JSON + requirements", /previous agent \(Reviewer\)/.test(calls()[5]) && calls()[5].includes('"approved": true') && calls()[5].includes("build a todo app"));
check("DEV in iteration 2 got the Reviewer's rejection", calls()[3].includes("previous agent (Reviewer)") && calls()[3].includes('"approved": false'));
check("both branches were selected at some point => all connections highlighted", same2(await followed(), expectEdges), JSON.stringify(await followed()));
check("highlighting appears progressively during the run", A.followedCounts.length >= 5 && A.followedCounts[0] <= 1, A.followedCounts.join(","));
check("every agent Completed", (await Promise.all(STATUSES.map(status))).every(s => s === "Completed"));
check("sandbox stays read-only for the agents that echo it", (await out("agent-1")).includes("--sandbox read-only"));

console.log("-- 4: run B: approved at once => only the True branch");
await editAgent("agent-3", null, "REVIEW_ALWAYS");
const B = await run();
check("calls: ARCH, DEV, REV, PUB", seq() === "ARCH,DEV,REV,PUB", seq());
check("Loop Completed at Iteration 1/3", B.loops.at(-1) === "Completed|Iteration 1/3", B.loops.at(-1));
check("only the selected (True) connection is highlighted; False is not", same2(await followed(), ["requirements>agent-1", "agent-1>loop", "loop>agent-2", "agent-2>agent-3", "agent-3>if-1", "if-1:true>agent-4"]), JSON.stringify(await followed()));

console.log("-- 5: run C: never approved, max 2 => stops safely");
await editAgent("agent-3", null, "REVIEW_NEVER");
await type("#node-loop input", "2");
const C = await run();
console.log("   loop:", C.loops.join("  "));
check("calls: ARCH, DEV, REV, DEV, REV and then stops (no Publisher, no 3rd iteration)", seq() === "ARCH,DEV,REV,DEV,REV", seq());
check("Loop Failed: maximum iterations reached without approval", /^Failed\|Iteration 2\/2.*maximum iterations reached without approval/.test(C.loops.at(-1)), C.loops.at(-1));
check("Publisher never ran (Idle, no output)", (await status("agent-4")) === "Idle" && (await out("agent-4")) === "");
check("False connection highlighted, True not", (await followed()).includes("if-1:false>loop") && !(await followed()).includes("if-1:true>agent-4"));
check("UI unlocked after the safe stop", !(await runDisabled()) && !(await ev(`document.querySelector('#node-if-1 .cond-field').disabled`)));

console.log("-- 6: the condition is configurable");
await type("#node-if-1 .cond-value", "false");     // approved equals false  -> True for a rejecting Reviewer
const D = await run();
check("approved equals false => True branch on the rejection: ARCH, DEV, REV, PUB", seq() === "ARCH,DEV,REV,PUB", seq());
await type("#node-if-1 .cond-value", "true"); await setSelect("#node-if-1 select")("not equals");
const E = await run();
check("approved not equals true => True branch on the rejection: ARCH, DEV, REV, PUB", seq() === "ARCH,DEV,REV,PUB" && /not equals true → True/.test(await ifText()), seq() + " " + await ifText());
await setSelect("#node-if-1 select")("equals");
await editAgent("agent-3", null, "REVIEW_ALWAYS");
await type("#node-if-1 .cond-field", "notes"); await type("#node-if-1 .cond-value", "looks good");
await run();
check("another field (notes equals 'looks good') => True: ARCH, DEV, REV, PUB", seq() === "ARCH,DEV,REV,PUB" && /→ True/.test(await ifText()), seq() + " " + await ifText());

console.log("-- 7: stops safely on invalid JSON / missing field");
await type("#node-if-1 .cond-field", "approved"); await type("#node-if-1 .cond-value", "true");
await editAgent("agent-3", null, "REVIEW_BAD");
await run();
check("invalid JSON: IF Failed with the reason, Loop Failed, Publisher not run", (await ifStatus()) === "Failed" && /Invalid JSON from 'Reviewer'/.test(await ifText()) && (await loopStatus()) === "Failed" && (await status("agent-4")) === "Idle" && seq() === "ARCH,DEV,REV", `${await ifStatus()} ${await ifText()} ${seq()}`);
check("UI unlocked after invalid JSON", !(await runDisabled()));
await editAgent("agent-3", null, "REVIEW_ALWAYS"); await type("#node-if-1 .cond-field", "nofield");
await run();
check("missing field: IF Failed with the reason; nothing after it ran", (await ifStatus()) === "Failed" && /'nofield' was not found/.test(await ifText()) && (await status("agent-4")) === "Idle" && seq() === "ARCH,DEV,REV", `${await ifText()} ${seq()}`);
await type("#node-if-1 .cond-field", "");
check("empty field => Run disabled with a reason", (await runDisabled()) && /enter the JSON field/.test(await hint()), await hint());
await type("#node-if-1 .cond-field", "approved");

console.log("-- 8: editing is locked during a run; validation of IF ports");
await click("#node-requirements button:not(.icon)");
await sleep(600);
check("IF controls and Add IF disabled while running", (await ev(`['.cond-field','select','.cond-value','button.delete'].every(s=>document.querySelector('#node-if-1 '+s).disabled)`)) && await toolbarDisabled("Add IF"));
for (let i = 0; i < 200 && await isRunning(); i++) await sleep(250);
await dragSel('#node-if-1 .port.out[data-port="true"]', "#node-loop .port.in");
check("a 2nd connection from the same IF port => rejected with a reason", (await runDisabled()) && /IF 1 has more than one/.test(await hint()), await hint());

console.log("-- 9: delete the IF");
await click("#node-if-1 button.delete");
check("IF removed together with its connections", (await center("#node-if-1")) === null && same2(await allEdges(), ["requirements>agent-1", "agent-1>loop", "loop>agent-2", "agent-2>agent-3"]), JSON.stringify(await allEdges()));
ws.close();
