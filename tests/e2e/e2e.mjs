// Drives the real page through Chrome DevTools Protocol using real mouse events. Never clicks Run.
const target = await (await fetch("http://localhost:9333/json")).json();
const ws = new WebSocket(target.find(t => t.type === "page").webSocketDebuggerUrl);
await new Promise(r => (ws.onopen = r));
let id = 0; const pending = new Map();
ws.onmessage = m => { const d = JSON.parse(m.data); pending.get(d.id)?.(d); };
const send = (method, params = {}) => new Promise(r => { const i = ++id; pending.set(i, r); ws.send(JSON.stringify({ id: i, method, params })); });
const ev = async expr => (await send("Runtime.evaluate", { expression: expr, returnByValue: true, awaitPromise: true })).result.result.value;
const sleep = ms => new Promise(r => setTimeout(r, ms));
const center = async sel => ev(`(()=>{const r=document.querySelector(${JSON.stringify(sel)}).getBoundingClientRect();return {x:r.left+r.width/2,y:r.top+r.height/2}})()`);
const mouse = (type, x, y) => send("Input.dispatchMouseEvent", { type, x, y, button: "left", clickCount: 1, buttons: type === "mouseReleased" ? 0 : 1 });
const click = async sel => { const {x,y} = await center(sel); await mouse("mouseMoved", x, y); await mouse("mousePressed", x, y); await mouse("mouseReleased", x, y); await sleep(400); };
const type = async (sel, text) => { await ev(`(()=>{const e=document.querySelector(${JSON.stringify(sel)});e.value=${JSON.stringify(text)};e.dispatchEvent(new Event('input',{bubbles:true}))})()`); await sleep(300); };
const state = () => ev(`JSON.stringify({
  nodes:[...document.querySelectorAll('.node')].map(n=>n.id+':'+n.querySelector('.node-header').innerText.replace('×','').trim()),
  edges:[...document.querySelectorAll('.edge')].map(e=>e.dataset.from+'->'+e.dataset.to+(e.getAttribute('d')?'(d)':'(NO d)')),
  runDisabled:[...document.querySelectorAll('#node-requirements button')].find(b=>b.innerText.trim()==='Run').disabled,
  hint:!!document.querySelector('.hint')})`).then(JSON.parse);
const check = (label, cond, extra) => console.log((cond ? "PASS" : "FAIL") + "  " + label + (extra ? "  " + extra : ""));

await send("Page.enable");
await send("Emulation.setDeviceMetricsOverride", { width: 1300, height: 800, deviceScaleFactor: 1, mobile: false });
await send("Page.navigate", { url: "http://localhost:5199/" });
await sleep(4000);

let s = await state(); console.log(JSON.stringify(s));
check("initial: Architect + Developer agents, 2 edges drawn", s.nodes.length === 3 && s.edges.length === 2 && s.edges.every(e => e.endsWith("(d)")));
check("initial: Run disabled while requirements empty", s.runDisabled && !s.hint);

await type("#node-requirements textarea", "build a todo app");
s = await state(); check("requirements typed: Run enabled for supported workflow", !s.runDisabled);

await click(".toolbar > button:last-child");
check("+ Add Agent opens form", await ev(`!!document.querySelector('.form-panel')`));
await type(".form-panel input", "Tester");
await type(".form-panel textarea", "You are a QA engineer.");
await click(".form-panel button:not(.secondary)");
s = await state(); console.log(JSON.stringify(s));
// A new agent is not connected automatically any more (the workflow is a dataflow graph the user wires up): it has no connection yet and an
// unconnected agent makes the workflow unrunnable, with the hint.
check("agent added: 3 agents, no connection added automatically (2 edges, all drawn)", s.nodes.length === 4 && s.edges.length === 2 && s.edges.every(e => e.endsWith("(d)")));
check("agent added: node named 'Tester Agent'", s.nodes.some(n => n.includes("Tester Agent")));
check("agent added: Run disabled + hint shown", s.runDisabled && s.hint);

// connect it by hand (drag from the Developer's output port to the Tester's input port): the connection is drawn and the workflow is runnable again
const from = await center("#node-agent-2 .port.out"), to = await center("#node-agent-3 .port.in");
await mouse("mouseMoved", from.x, from.y); await mouse("mousePressed", from.x, from.y);
for (let i = 1; i <= 6; i++) await mouse("mouseMoved", from.x + (to.x - from.x) * i / 6, from.y + (to.y - from.y) * i / 6);
await mouse("mouseReleased", to.x, to.y); await sleep(500);
s = await state(); console.log(JSON.stringify(s));
check("connected by hand: 3 edges drawn, Tester reached from the Developer", s.edges.length === 3 && s.edges.every(e => e.endsWith("(d)")) && s.edges.includes("agent-2->agent-3(d)"));
check("connected by hand: Run enabled, no hint", !s.runDisabled && !s.hint);

// drag the new node; its connection must follow
const before = await ev(`document.querySelector('.edge[data-to="agent-3"]').getAttribute('d')`);
const h = await center("#node-agent-3 .node-header");
await mouse("mouseMoved", h.x - 60, h.y); await mouse("mousePressed", h.x - 60, h.y);
await mouse("mouseMoved", h.x - 60, h.y + 120); await mouse("mouseMoved", h.x - 60, h.y + 200); await mouse("mouseReleased", h.x - 60, h.y + 200);
await sleep(300);
const topAfter = await ev(`document.querySelector('#node-agent-3').style.top`);
const after = await ev(`document.querySelector('.edge[data-to="agent-3"]').getAttribute('d')`);
check("drag: node moved", parseInt(topAfter) === 100 + 360 * 0 + 200 + 0 || parseInt(topAfter) > 100, "top=" + topAfter);
check("drag: connection followed the node", before !== after);

// re-render must not reset the dragged position
await type(".form-panel textarea", "x").catch(() => {});
await type("#node-requirements textarea", "build a todo app v2");
check("dragged position survives a Blazor re-render", await ev(`document.querySelector('#node-agent-3').style.top`) === topAfter);

await click("#node-agent-3 button.delete");
s = await state(); console.log(JSON.stringify(s));
check("delete (real click on ×): back to 2 agents, 2 edges (the connection of the deleted agent is removed)", s.nodes.length === 3 && s.edges.length === 2);
check("delete: Run enabled again", !s.runDisabled && !s.hint);

await click("#node-agent-1 button.delete");
s = await state(); console.log(JSON.stringify(s));
// Deleting an agent removes its connections: nothing is re-linked behind the user's back, so the remaining agent is unconnected and Run is disabled.
check("delete Architect: 1 agent left, its connections removed (none re-linked), Run disabled + hint", s.nodes.length === 2 && s.edges.length === 0 && s.runDisabled && s.hint);
check("remaining node kept its position (keyed)", await ev(`document.querySelector('#node-agent-2').style.left`) === "880px");
ws.close();
