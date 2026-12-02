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
const LOG = process.env.STUBLOG;
const calls = () => (fs.existsSync(LOG) ? fs.readFileSync(LOG, "utf8") : "").split("===CALL===").slice(1).map(s => s.replace(/^\r?\n/, ""));
const loopInput = () => ev(`document.querySelector('#node-loop input').value`);
const loopText = () => ev(`document.querySelector('#node-loop .iteration')?.innerText ?? null`);
const loopStatus = () => ev(`document.querySelector('#node-loop .status')?.innerText ?? null`);
const addLoopDisabled = () => ev(`[...document.querySelectorAll('.toolbar button')].find(b=>/Add Loop/.test(b.innerText)).disabled`);
const sampleRun = async () => {
  const seen = [];
  for (let i = 0; i < 300 && (i < 3 || await isRunning()); i++) {
    const s = `${await loopStatus()}|${await loopText()}`;
    if (seen.at(-1) !== s) seen.push(s);
    await sleep(150);
  }
  seen.push(`${await loopStatus()}|${await loopText()}`);
  return seen;
};
const marker = c => /ARCH|DEV|TEST|LOOPFAIL/.exec(c)?.[0];

await send("Page.enable");
await send("Emulation.setDeviceMetricsOverride", { width: 1300, height: 900, deviceScaleFactor: 1, mobile: false });
await send("Page.navigate", { url: "http://localhost:5199/" });
await sleep(4000);
await type("#node-requirements textarea", "build a todo app");

console.log("-- 1: add the Loop node");
check("no loop node initially", (await center("#node-loop")) === null);
await click(".toolbar > button:nth-last-child(2)"); // + Add Loop
check("Loop node appears with default max iterations 3", (await center("#node-loop")) !== null && (await loopInput()) === "3");
check("Loop node has input + output ports", !!(await center("#node-loop .port.in")) && !!(await center("#node-loop .port.out")));
check("only one loop per workflow: Add Loop is disabled", await addLoopDisabled());
check("unconnected loop => Run disabled, reason names the Loop", (await runDisabled()) && /Loop/.test(await hint()), await hint());
await dragPorts("loop", "loop");
check("self-connection on the Loop is prevented", same(await edges(), ["requirements>agent-1", "agent-1>agent-2"]), JSON.stringify(await edges()));

console.log("-- 2: build Requirements > Architect > Loop > Developer > Tester > (back to Loop)");
await addAgent("Tester", "TEST");
await editAgent("agent-1", null, "ARCH"); await editAgent("agent-2", null, "DEV");
await delEdge("agent-1", "agent-2");
await dragPorts("agent-1", "loop");
check("Loop without body => rejected", (await runDisabled()) && (await hint()) !== null, await hint());
await dragPorts("loop", "agent-2"); await dragPorts("agent-2", "agent-3");
check("no connection back to the Loop => rejected", (await runDisabled()) && /back to the Loop/.test(await hint()), await hint());
await dragPorts("agent-3", "loop");
check("loop edges", same(await edges(), ["requirements>agent-1", "agent-1>loop", "loop>agent-2", "agent-2>agent-3", "agent-3>loop"]), JSON.stringify(await edges()));
check("valid loop => Run enabled, no hint", !(await runDisabled()) && (await hint()) === null, await hint());

console.log("-- 3: max iterations is bounded");
await type("#node-loop input", "0");
check("0 iterations => rejected", (await runDisabled()) && /between 1 and 10/.test(await hint()), await hint());
await type("#node-loop input", "1000000");
check("1000000 iterations (infinite-ish) => rejected", (await runDisabled()) && /between 1 and 10/.test(await hint()), await hint());
await type("#node-loop input", "3");
check("3 => valid again", !(await runDisabled()));

console.log("-- 4: run (default 3 iterations, 2-agent body)");
if (fs.existsSync(LOG)) fs.unlinkSync(LOG);
await click("#node-requirements button:not(.icon)");
await sleep(600);
check("during the run the loop controls are locked", (await ev(`document.querySelector('#node-loop input').disabled && document.querySelector('#node-loop button.delete').disabled`)) && await addLoopDisabled());
const seen = await sampleRun();
console.log("   loop display:", seen.join("  "));
check("Loop shows iterations 1,2,3 in order while Running", ["Running|Iteration 1/3", "Running|Iteration 2/3", "Running|Iteration 3/3"].every((s, i, a) => seen.indexOf(s) >= 0 && (i === 0 || seen.indexOf(s) > seen.indexOf(a[i - 1]))));
check("Loop ends Completed at Iteration 3/3", seen.at(-1) === "Completed|Iteration 3/3");
const c = calls();
check("exactly 1 + 3*2 = 7 agent calls (bounded)", c.length === 7, String(c.length));
check("call order ARCH, then (DEV, TEST) x3", c.map(marker).join(",") === "ARCH,DEV,TEST,DEV,TEST,DEV,TEST", c.map(marker).join(","));
check("all calls carry the original requirements", c.every(x => x.includes("build a todo app")));
check("1st DEV gets Architect's output", c[1].includes("previous agent (Architect)"));
check("DEV in iterations 2 and 3 gets the last agent's (Tester) output", c[3].includes("previous agent (Tester)") && c[5].includes("previous agent (Tester)"));
check("the Tester output passed back is the previous iteration's output", c[3].includes("[stub] stdin:") && c[3].includes("TEST"));
check("TEST always gets Developer's output", [2, 4, 6].every(i => c[i].includes("previous agent (Developer)")));
check("ARCH (outside the loop) ran once with only the requirements", c.filter(x => marker(x) === "ARCH").length === 1 && !c[0].includes("previous agent"));
check("every agent node Completed", (await Promise.all(["agent-1", "agent-2", "agent-3"].map(status))).every(s => s === "Completed"));
check("sandbox stays read-only", (await Promise.all(["agent-1", "agent-2", "agent-3"].map(out))).every(o => o.includes("--sandbox read-only")));
check("UI unlocked after the run", !(await runDisabled()) && !(await ev(`document.querySelector('#node-loop input').disabled`)));

console.log("-- 5: custom max iterations (2)");
await type("#node-loop input", "2");
fs.unlinkSync(LOG);
await click("#node-requirements button:not(.icon)");
const seen2 = await sampleRun();
check("max 2 => exactly 1 + 2*2 = 5 calls and ends at Iteration 2/2", calls().length === 5 && seen2.at(-1) === "Completed|Iteration 2/2", `${calls().length} ${seen2.at(-1)}`);

console.log("-- 6: stops on agent failure inside the loop (fails in iteration 2)");
await type("#node-loop input", "3");
await editAgent("agent-3", "Loopfail", "LOOPFAIL"); // DEV fails when its previous agent is named Loopfail => iteration 2
fs.unlinkSync(LOG);
await click("#node-requirements button:not(.icon)");
const seen3 = await sampleRun();
console.log("   loop display:", seen3.join("  "));
const c3 = calls();
check("calls: ARCH, DEV, LOOPFAIL, DEV(fails) then nothing more", c3.map(marker).join(",") === "ARCH,DEV,LOOPFAIL,DEV", c3.map(marker).join(","));
check("Loop shows Failed at iteration 2/3", seen3.at(-1) === "Failed|Iteration 2/3" && !seen3.some(s => s.includes("Iteration 3/3")), seen3.at(-1));
check("Developer node Failed with the error", (await status("agent-2")) === "Failed" && /codex exec failed \(exit 3\)/.test(await out("agent-2")));
check("Architect Completed; the later body agent was reset to Idle", (await status("agent-1")) === "Completed" && (await status("agent-3")) === "Idle");
check("failed run releases the UI", !(await runDisabled()) && !(await ev(`document.querySelector('#node-loop input').disabled`)));

console.log("-- 7: delete the Loop");
await click("#node-loop button.delete");
check("Loop node removed with its connections", (await center("#node-loop")) === null && same(await edges(), ["requirements>agent-1", "agent-2>agent-3"]), JSON.stringify(await edges()));
check("Add Loop enabled again", !(await addLoopDisabled()));
ws.close();
