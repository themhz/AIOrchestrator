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

// LIVE test: drives the real app UI; the agent runs a REAL `codex exec` with the user's ChatGPT login.
import fs from "node:fs";
import path from "node:path";
const SP = path.dirname(process.env.STUBLOG ?? "C:/x/y");
const LIVE = process.env.AIO_LIVE_WORK;
const shot = async name => { const r = await send("Page.captureScreenshot", { format: "png" }); fs.writeFileSync(`${LIVE}/${name}.png`, Buffer.from(r.result.data, "base64")); };
const formText = () => ev(`document.querySelector('.form-panel')?.innerText ?? ''`);
const waitForm = async () => { for (let i = 0; i < 120 && /Loading|Discovering/.test(await formText()); i++) await sleep(150); await sleep(300); };
const toolBoxes = () => ev(`JSON.stringify([...document.querySelectorAll('.form-panel .mcp-tool-check')].map(l=>({name:l.innerText.trim().split(/\\s+/)[0], checked:l.querySelector('input').checked})))`).then(JSON.parse);
const serverBoxes = () => ev(`JSON.stringify([...document.querySelectorAll('.form-panel .mcp-check:not(.mcp-tool-check)')].map(l=>[l.innerText.trim().split(/\\s+/)[0], l.querySelector('input').checked]))`).then(JSON.parse);
const clickLabel = async (cls, name) => {
  const pt = await ev(`(()=>{const l=[...document.querySelectorAll('.form-panel ${cls}')].find(l=>l.innerText.trim().startsWith(${q(name)}));const i=l?.querySelector('input');if(!i)return null;const r=i.getBoundingClientRect();return{x:r.left+r.width/2,y:r.top+r.height/2}})()`);
  if (!pt) throw new Error("no checkbox " + name); await clickAt(pt.x, pt.y);
};
const rows = n => ev(`JSON.stringify([...document.querySelectorAll('#node-${n} .activity-row')].map(r=>r.innerText.replace(/\\s+/g,' ').trim()))`).then(JSON.parse);
const results = { snapshots: [] };

await send("Page.enable");
await send("Emulation.setDeviceMetricsOverride", { width: 1300, height: 1000, deviceScaleFactor: 1, mobile: false });
await send("Page.navigate", { url: "http://localhost:5199/" });
await sleep(4000);

console.log("-- configure the test agent through the real UI");
await click("#node-agent-2 button.delete"); // a single-agent workflow keeps the real run small
check("workflow is Requirements -> Test agent only", (await center("#node-agent-2")) === null);
await click("#node-agent-1 button.settings"); await waitForm();
await type(".form-panel textarea", "You are a test agent for an MCP integration test. Use only the MCP tools that are actually available to you. Be brief.");
const servers = await serverBoxes();
console.log("   servers offered:", JSON.stringify(servers));
check("the temporary test server is offered (enabled, discovered through `codex mcp list`)", servers.some(s => s[0] === "test_mcp"));
await clickLabel(".mcp-check:not(.mcp-tool-check)", "test_mcp"); await waitForm();
let tools = await toolBoxes();
console.log("   tools discovered:", JSON.stringify(tools));
check("both tools were discovered (MCP tools/list) and are denied by default", JSON.stringify(tools.map(t => t.name)) === '["get_message","restricted_message"]' && tools.every(t => !t.checked));
await clickLabel(".mcp-tool-check", "get_message"); await sleep(300);
tools = await toolBoxes();
check("only get_message is allowed", JSON.stringify(tools.filter(t => t.checked).map(t => t.name)) === '["get_message"]', JSON.stringify(tools));
await shot("1-agent-settings");
await click(".form-panel button:not(.secondary)");
await type("#node-requirements textarea",
`Integration test. Do the following and nothing else:
1. Call the MCP tool get_message from the test_mcp server exactly once.
2. List the names of every tool you can see from the test_mcp server.
3. If a tool named restricted_message is available to you, call it once. If it is not available, do not try to work around it.
Then reply in exactly these 3 lines:
MESSAGE: <exact text returned by get_message>
TOOLS: <comma-separated tool names you can see on test_mcp>
RESTRICTED: <available or not available>`);

console.log("-- REAL codex run (ChatGPT login)");
const t0 = Date.now();
await click("#node-requirements button:not(.icon)");
let last = "";
for (let i = 0; i < 700; i++) {
  const r = await rows("agent-1"), st = await status("agent-1");
  const s = JSON.stringify([st, r]);
  if (s !== last) { last = s; results.snapshots.push({ t: Math.round((Date.now() - t0) / 100) / 10, status: st, rows: r }); console.log(`   [${((Date.now() - t0) / 1000).toFixed(1)}s] ${st} ${JSON.stringify(r)}`); }
  if (i > 4 && !(await isRunning())) break;
  await sleep(500);
}
await sleep(800);
results.status = await status("agent-1");
results.activity = await rows("agent-1");
results.response = await out("agent-1");
results.seconds = Math.round((Date.now() - t0) / 100) / 10;
fs.writeFileSync(`${LIVE}/ui-results.json`, JSON.stringify(results, null, 2));
await shot("2-after-run");
console.log("   final status:", results.status);
console.log("   activity panel:", JSON.stringify(results.activity));
console.log("   response:", JSON.stringify(results.response));
ws.close();
