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

await send("Page.enable");
await send("Emulation.setDeviceMetricsOverride", { width: 1300, height: 900, deviceScaleFactor: 1, mobile: false });
await send("Page.navigate", { url: "http://localhost:5199/" });
await sleep(4000);
await type("#node-requirements textarea", "build a todo app");

console.log("-- 1: initial state");
check("both agents show status Idle", (await status("agent-1")) === "Idle" && (await status("agent-2")) === "Idle");
check("valid chain => Run enabled, no hint", !(await runDisabled()) && (await hint()) === null);

console.log("-- 2: graph validation rejects bad graphs before execution (Run disabled + reason shown)");
await delEdge("requirements", "agent-1"); await delEdge("agent-1", "agent-2");
check("no connections => rejected", (await runDisabled()) && /not connected to any agent/.test(await hint()), await hint());
await dragPorts("requirements", "agent-1"); await dragPorts("requirements", "agent-2");
check("Requirements with 2 outputs is now a valid parallel start (Run enabled, no hint)", !(await runDisabled()) && (await hint()) === null, await hint());
await delEdge("requirements", "agent-2"); await dragPorts("agent-1", "agent-2");
check("restored chain => Run enabled", !(await runDisabled()) && (await hint()) === null);
await dragPorts("agent-2", "agent-1");
check("cycle => rejected with cycle message", (await runDisabled()) && /cycle/.test(await hint()), await hint());
await delEdge("agent-2", "agent-1");
await addAgent("Tester", "You are a QA engineer.");
await dragXY(await center("#node-agent-3 .node-header span"), { x: 880, y: 560 }); // move it right so its connections are easy to click
check("disconnected agent => rejected, names the agent", (await runDisabled()) && /Disconnected: 'Tester'/.test(await hint()), await hint());
await dragPorts("agent-1", "agent-3");
check("an agent with 2 outputs is now a valid parallel branch (Run enabled, no hint)", !(await runDisabled()) && (await hint()) === null, await hint());
await delEdge("agent-1", "agent-3");
await delEdge("requirements", "agent-1"); await delEdge("agent-1", "agent-2");

console.log("-- 3: executes by connections, not names or list order");
// target chain: Requirements -> Tester(agent-3) -> Architect(agent-1) -> Developer(agent-2); list order is 1,2,3
check("setup: graph is empty", same(await edges(), []), JSON.stringify(await edges()));
await editAgent("agent-1", "Reviewer", null);   // names are not special any more
await dragPorts("requirements", "agent-3"); await dragPorts("agent-3", "agent-1"); await dragPorts("agent-1", "agent-2");
check("chain Tester > Reviewer > Developer built", same(await edges(), ["requirements>agent-3", "agent-3>agent-1", "agent-1>agent-2"]), JSON.stringify(await edges()));
check("valid => Run enabled although no 'Architect' exists and list order differs", !(await runDisabled()) && (await hint()) === null);
await click("#node-requirements button:not(.icon)");
// sample statuses while the stub runs
const seen = []; const runningOrder = [];
for (let i = 0; i < 80 && (i < 3 || await isRunning()); i++) {
  const s = JSON.stringify(await Promise.all(["agent-3", "agent-1", "agent-2"].map(status)));
  if (seen.at(-1) !== s) seen.push(s);
  await sleep(150);
}
await waitDone();
seen.push(JSON.stringify(await Promise.all(["agent-3", "agent-1", "agent-2"].map(status)))); // final state
console.log("   status sequence [Tester, Reviewer, Developer]:", seen.join(" "));
check("statuses progress Idle > Running > Completed in chain order", seen.includes('["Running","Idle","Idle"]') && seen.includes('["Completed","Running","Idle"]') && seen.includes('["Completed","Completed","Running"]') && seen.at(-1) === '["Completed","Completed","Completed"]');
check("never more than one node Running at a time", seen.every(s => (s.match(/Running/g) ?? []).length <= 1));
const tester = await out("agent-3"), reviewer = await out("agent-1"), developer = await out("agent-2");
check("first agent (Tester) received only the requirements", tester.includes("You are a QA engineer.") && tester.includes("build a todo app") && !tester.includes("previous agent"));
check("2nd agent got requirements + Tester's output", reviewer.includes("Requirements:") && reviewer.includes("build a todo app") && reviewer.includes("Output of the previous agent (Tester)") && reviewer.includes("You are a QA engineer."), JSON.stringify(reviewer.slice(0, 80)));
check("3rd agent got requirements + Reviewer's output", developer.includes("build a todo app") && developer.includes("Output of the previous agent (Reviewer)") && developer.includes("Output of the previous agent (Tester)"));
check("all runs used the read-only sandbox", [tester, reviewer, developer].every(o => o.includes("--sandbox read-only")));
check("UI unlocked after the run", !(await runDisabled()) && await ev(`[...document.querySelectorAll('button.settings')].every(b=>!b.disabled)`));

console.log("-- 4: stops on failure");
await editAgent("agent-1", null, "You will FAILME on purpose.");
await click("#node-requirements button:not(.icon)");
await waitDone();
check("Tester Completed", (await status("agent-3")) === "Completed");
check("Reviewer Failed, with the error shown", (await status("agent-1")) === "Failed" && /codex exec failed \(exit 3\)/.test(await out("agent-1")) && /simulated failure/.test(await out("agent-1")), JSON.stringify((await out("agent-1")).slice(0, 80)));
check("Developer never ran: still Idle with no output", (await status("agent-2")) === "Idle" && (await out("agent-2")) === "");
check("failed run releases the UI", !(await runDisabled()) && await ev(`[...document.querySelectorAll('button.settings')].every(b=>!b.disabled)`));

console.log("-- 5: re-run resets statuses");
await editAgent("agent-1", null, "You are a reviewer.");
await click("#node-requirements button:not(.icon)");
await sleep(500);
check("on re-run, previous results are reset (Reviewer + Developer back to Idle)", (await status("agent-1")) === "Idle" && (await status("agent-2")) === "Idle" && (await out("agent-1")) === "");
await waitDone();
check("re-run completes all three", (await Promise.all(["agent-3", "agent-1", "agent-2"].map(status))).every(s => s === "Completed"));
ws.close();
