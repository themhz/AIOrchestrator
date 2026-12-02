// Drives the real page via Chrome DevTools Protocol with real mouse events. Uses the stub codex on PATH: no AI requests.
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

// drag from one point to another through intermediate moves (real pointer events)
const dragXY = async (a, b) => { await mouse("mouseMoved", a.x, a.y); await mouse("mousePressed", a.x, a.y);
  for (let i = 1; i <= 6; i++) await mouse("mouseMoved", a.x + (b.x - a.x) * i / 6, a.y + (b.y - a.y) * i / 6);
  await mouse("mouseReleased", b.x, b.y); await sleep(500); };
const dragPorts = async (from, to) => dragXY(await center(`#node-${from} .port.out`), await center(`#node-${to} .port.in`));

const edges = () => ev(`JSON.stringify([...document.querySelectorAll('path.edge')].map(e=>e.dataset.from+'>'+e.dataset.to+(e.getAttribute('d')?'':'(NO d)')))`).then(JSON.parse);
const hits = () => ev(`document.querySelectorAll('path.edge-hit').length`);
// a point on the connection that is actually clickable (not covered by a node)
const edgePoint = (from, to) => ev(`(()=>{const hit=document.querySelector('path.edge-hit[data-from="${from}"][data-to="${to}"]');const len=hit.getTotalLength();
  for(let t=0.05;t<=0.95;t+=0.02){const p=hit.getPointAtLength(len*t);const r=hit.ownerSVGElement.getBoundingClientRect();const x=p.x+r.left,y=p.y+r.top;
    if(document.elementFromPoint(x,y)===hit) return {x,y};} return null})()`);
const runDisabled = () => ev(`[...document.querySelectorAll('#node-requirements button')].find(b=>/Run/.test(b.innerText)).disabled`);
const has = sel => ev(`!!document.querySelector(${q(sel)})`);
const addAgent = async (name, instr) => { await click(".toolbar > button:last-child"); await type(".form-panel input", name); await type(".form-panel textarea", instr); await click(".form-panel button:not(.secondary)"); };
const same = (a, b) => JSON.stringify([...a].sort()) === JSON.stringify([...b].sort());

await send("Page.enable");
await send("Emulation.setDeviceMetricsOverride", { width: 1300, height: 900, deviceScaleFactor: 1, mobile: false });
await send("Page.navigate", { url: "http://localhost:5199/" });
await sleep(4000);

console.log("-- 1: ports and initial connections");
check("initial connections drawn, stored by id", same(await edges(), ["requirements>agent-1", "agent-1>agent-2"]), JSON.stringify(await edges()));
check("every connection has a clickable hit path", (await hits()) === 2);
check("Requirements node has only an output port", (await has("#node-requirements .port.out")) && !(await has("#node-requirements .port.in")));
check("each Agent node has an input and an output port", await ev(`[...document.querySelectorAll('[id^=node-agent-]')].every(n=>n.querySelector('.port.in')&&n.querySelector('.port.out'))`));
await type("#node-requirements textarea", "build a todo app");
check("Run enabled for the supported graph", !(await runDisabled()));

console.log("-- 2: adding an agent creates no automatic connection");
await addAgent("Tester", "You are a QA engineer.");
check("new agent has no connections", same(await edges(), ["requirements>agent-1", "agent-1>agent-2"]));
check("Run disabled (extra agent => unsupported graph)", await runDisabled());

console.log("-- 3: create a connection by dragging port to port");
await dragPorts("agent-1", "agent-3");
check("drag Architect out -> Tester in creates agent-1>agent-3", same(await edges(), ["requirements>agent-1", "agent-1>agent-2", "agent-1>agent-3"]), JSON.stringify(await edges()));
check("the new connection is drawn", !(await edges()).some(e => e.includes("NO d")));

console.log("-- 4: invalid connections are rejected");
const n0 = (await edges()).length;
await dragPorts("agent-1", "agent-3");
check("duplicate connection prevented", (await edges()).length === n0);
await dragPorts("agent-3", "agent-3");
check("self-connection prevented", (await edges()).length === n0);
await dragXY(await center("#node-agent-1 .port.out"), await center("#node-agent-2 .port.out"));
check("dropping on an output port does nothing", (await edges()).length === n0);
await dragXY(await center("#node-agent-1 .port.out"), { x: 640, y: 700 });
check("dropping on empty canvas does nothing", (await edges()).length === n0);
await dragXY(await center("#node-agent-2 .port.out"), await center("#node-requirements .node-header"));
check("dropping on a node (not a port) does nothing", (await edges()).length === n0);
// preview line while dragging
const a = await center("#node-agent-2 .port.out");
await mouse("mouseMoved", a.x, a.y); await mouse("mousePressed", a.x, a.y); await mouse("mouseMoved", a.x - 150, a.y + 200); await sleep(200);
check("a preview line follows the cursor while dragging", await ev(`!!document.querySelector('.preview').getAttribute('d') && document.querySelector('.canvas').classList.contains('connecting')`));
await mouse("mouseReleased", a.x - 150, a.y + 200); await sleep(300);
check("preview removed after release", await ev(`!document.querySelector('.preview').getAttribute('d') && !document.querySelector('.canvas').classList.contains('connecting')`));

console.log("-- 5: select and delete a connection");
let pt = await edgePoint("agent-1", "agent-3");
check("found a clickable point on the connection", !!pt);
await clickAt(pt.x, pt.y);
check("clicking a connection selects it", await ev(`document.querySelectorAll('path.edge.selected').length===1 && document.querySelector('path.edge.selected').dataset.to==='agent-3'`));
check("Delete Connection button appears", await ev(`[...document.querySelectorAll('.toolbar button')].some(b=>b.innerText==='Delete Connection')`));
await clickAt(640, 780);
check("clicking empty canvas deselects", !(await has("path.edge.selected")) && !(await ev(`[...document.querySelectorAll('.toolbar button')].some(b=>b.innerText==='Delete Connection')`)));
pt = await edgePoint("agent-1", "agent-3"); await clickAt(pt.x, pt.y);
await click(".toolbar > button:first-child");
check("Delete Connection removes only that connection", same(await edges(), ["requirements>agent-1", "agent-1>agent-2"]), JSON.stringify(await edges()));

console.log("-- 6: deleting a node removes its connections");
await dragPorts("agent-2", "agent-3"); await dragPorts("requirements", "agent-3");
check("two connections to Tester created", (await edges()).length === 4);
await click("#node-agent-3 button.delete");
check("Tester deleted with all its connections", same(await edges(), ["requirements>agent-1", "agent-1>agent-2"]) && (await hits()) === 2, JSON.stringify(await edges()));

console.log("-- 7: Run depends on the connection graph");
check("graph restored => Run enabled", !(await runDisabled()));
await dragPorts("requirements", "agent-2");
check("extra connection (Requirements > Developer) is a valid parallel branch => Run enabled, no hint", !(await runDisabled()) && !(await has(".hint")));
pt = await edgePoint("requirements", "agent-2"); await clickAt(pt.x, pt.y); await click(".toolbar > button:first-child");
check("removed again => Run enabled", !(await runDisabled()));
pt = await edgePoint("requirements", "agent-1"); await clickAt(pt.x, pt.y); await click(".toolbar > button:first-child");
check("missing connection => Run disabled", (await runDisabled()) && same(await edges(), ["agent-1>agent-2"]));
await dragPorts("requirements", "agent-1");
check("recreated by dragging => Run enabled", !(await runDisabled()));

console.log("-- 8: connections are independent of list order; editing disabled while running (stub codex)");
await click("#node-agent-1 button.delete");
check("deleting Architect removed its connections", same(await edges(), []), JSON.stringify(await edges()));
await addAgent("Architect", "You are the NEW architect.");          // list order is now [Developer, Architect]
check("setup: list order is [Developer, Architect] (agent-2, agent-4)", await ev(`[...document.querySelectorAll('[id^=node-agent-]')].map(n=>n.id).join()`) === "node-agent-2,node-agent-4");
await dragPorts("requirements", "agent-4"); await dragPorts("agent-4", "agent-2");
check("wired Requirements > Architect > Developer by id", same(await edges(), ["requirements>agent-4", "agent-4>agent-2"]), JSON.stringify(await edges()));
check("Run enabled even though the Developer comes first in the list", !(await runDisabled()));
pt = await edgePoint("agent-4", "agent-2");
await click("#node-requirements button:not(.icon)");               // Run (stub codex)
await sleep(700);
check("canvas is marked running", await has(".canvas.running"));
await dragPorts("requirements", "agent-2");
check("cannot create a connection while running", same(await edges(), ["requirements>agent-4", "agent-4>agent-2"]));
await clickAt(pt.x, pt.y);
check("cannot select a connection while running", !(await has("path.edge.selected")));
check("no Delete Connection button while running", !(await ev(`[...document.querySelectorAll('.toolbar button')].some(b=>b.innerText==='Delete Connection')`)));
for (let i = 0; i < 40 && await ev(`[...document.querySelectorAll('#node-requirements button')].some(b=>b.innerText.includes('Running'))`); i++) await sleep(500);
const arch = await ev(`document.querySelector('#node-agent-4 pre').innerText`);
const dev = await ev(`document.querySelector('#node-agent-2 pre').innerText`);
check("workflow ran Architect (agent-4) with its instructions", arch.includes("You are the NEW architect.") && arch.includes("build a todo app") && arch.includes("--sandbox read-only"), JSON.stringify(arch.slice(0, 120)));
check("workflow ran Developer (agent-2) after the Architect", dev.includes("[stub] args:") && dev.includes("build a todo app"));
await dragPorts("requirements", "agent-2");
check("connection editing works again after the run", (await edges()).length === 3 && !(await runDisabled()));
ws.close();
