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
const SP = path.dirname(process.env.STUBLOG);
const DIR = process.env.AIORCHESTRATOR_WORKFLOWS;
const MCPFILE = process.env.STUBMCPFILE, EXECLOG = process.env.STUBLOG;
const MOCK = path.join(process.env.AIO_E2E_DIR, "mock", "mock-mcp.mjs");
fs.writeFileSync(MCPFILE, JSON.stringify([{ name: "files", enabled: true, disabled_reason: null, transport: { type: "stdio", command: "node", args: [MOCK], env: { MOCK_SECRET: "stdio-secret-777" }, env_vars: [] }, auth_status: "unsupported" }]));
const fileOf = n => path.join(DIR, n + ".json");
const readFile = n => JSON.parse(fs.readFileSync(fileOf(n), "utf8"));
const rawFile = n => fs.readFileSync(fileOf(n), "utf8");

const positions = () => ev(`JSON.stringify(Object.fromEntries([...document.querySelectorAll('.canvas .node')].map(n=>[n.id.replace('node-',''),[n.offsetLeft,n.offsetTop]])))`).then(JSON.parse);
const edgeList = () => ev(`JSON.stringify([...document.querySelectorAll('path.edge')].map(e=>e.dataset.from+(e.dataset.port?':'+e.dataset.port:'')+'>'+e.dataset.to))`).then(JSON.parse);
const title = () => ev(`document.querySelector('.wf-title')?.innerText ?? null`);
const msg = () => ev(`document.querySelector('.wf-msg')?.innerText ?? null`);
const wfBtn = cls => ev(`(()=>{const b=document.querySelector('.wfbar .${cls}');return b?{disabled:b.disabled}:null})()`);
const dialogText = () => ev(`document.querySelector('.wf-panel')?.innerText ?? null`);
const barClick = async cls => { await click(`.wfbar .${cls}`); await sleep(500); };
const formText = () => ev(`document.querySelector('.form-panel:not(.wf-panel)')?.innerText ?? ''`);
const waitForm = async () => { for (let i = 0; i < 80 && /Loading|Discovering/.test(await formText()); i++) await sleep(150); await sleep(250); };
const clickLabel = async (cls, name) => {
  const pt = await ev(`(()=>{const l=[...document.querySelectorAll('.form-panel ${cls}')].find(l=>l.innerText.trim().startsWith(${q(name)}));const i=l?.querySelector('input');if(!i)return null;const r=i.getBoundingClientRect();return{x:r.left+r.width/2,y:r.top+r.height/2}})()`);
  if (!pt) throw new Error("no checkbox " + name); await clickAt(pt.x, pt.y);
};
const checkedNames = sel => ev(`JSON.stringify([...document.querySelectorAll('.form-panel ${sel}')].filter(l=>l.querySelector('input').checked).map(l=>l.innerText.trim().split(/\\s+/)[0]))`).then(JSON.parse);
const dragSel = async (a, b) => dragXY(await center(a), await center(b));
const saveAs = async name => { await barClick("wf-saveas"); await type(".wf-name", name); await click(".wf-submit"); await sleep(500); };
const loadFile = async name => { if ((await dialogText()) === null) await barClick("wf-load-btn"); const pt = await ev(`(()=>{const r=[...document.querySelectorAll('.wf-row')].find(r=>r.querySelector('.wf-row-name').innerText===${q(name)});const b=r?.querySelector('.wf-load');if(!b)return null;const x=b.getBoundingClientRect();return{x:x.left+x.width/2,y:x.top+x.height/2}})()`); if (!pt) throw new Error("not listed: " + name); await clickAt(pt.x, pt.y); await sleep(700); };
const fresh = async () => { await send("Page.navigate", { url: "http://localhost:5199/" }); await sleep(3500); await type("#node-requirements textarea", "build a todo app"); };
const agentInfo = async n => ({ name: await ev(`document.querySelector('#node-${n} .node-header span').innerText`), tip: await ev(`document.querySelector('#node-${n} .node-header').title`) });

await send("Page.enable");
await send("Emulation.setDeviceMetricsOverride", { width: 1300, height: 1300, deviceScaleFactor: 1, mobile: false });
await fresh();

console.log("-- 1: the workflow bar");
check("buttons New, Save, Save As, Load, Delete exist", (await Promise.all(["wf-new", "wf-save", "wf-saveas", "wf-load-btn", "wf-delete"].map(wfBtn))).every(b => b !== null));
check("a new session is 'Untitled'; Delete is disabled until a workflow is saved", (await title()) === "Untitled" && (await wfBtn("wf-delete")).disabled);
await barClick("wf-load-btn");
check("Load with nothing saved: friendly message", /No saved workflows yet/.test(await dialogText()), await dialogText());
await click(".wf-cancel");

console.log("-- 2: design a rich workflow (and run once, so there are outputs that must NOT be saved)");
await click("#node-requirements button:not(.icon)");
for (let i = 0; i < 20 && !(await isRunning()); i++) await sleep(100);
for (let i = 0; i < 150 && await isRunning(); i++) await sleep(200);
check("(a run produced outputs and statuses)", (await status("agent-1")) === "Completed" && /\[stub\]/.test(await out("agent-1")));
await editAgent("agent-2", "Coder", "DEV-instructions: write the code\nsecond line");
await addAgent("Tester", "TEST-instructions: run the tests");
await click("#node-agent-3 button.settings"); await waitForm();
await clickLabel(".mcp-check:not(.mcp-tool-check)", "files"); await waitForm();
await clickLabel(".mcp-tool-check", "read_file"); await clickLabel(".mcp-tool-check", "search"); await sleep(300);
await click(".form-panel button:not(.secondary)");
await click(".toolbar > button:nth-last-child(3)"); await sleep(1200);   // + Add IF
await type("#node-if-1 .cond-field", "status");
await ev(`(()=>{const s=document.querySelector('#node-if-1 select');s.value='not equals';s.dispatchEvent(new Event('change',{bubbles:true}))})()`); await sleep(300);
await type("#node-if-1 .cond-value", "done");
await click(".toolbar > button:nth-last-child(2)"); await sleep(1200);   // + Add Loop
await type("#node-loop input", "5");
await delEdge("agent-1", "agent-2");
await dragPorts("agent-1", "loop"); await dragPorts("loop", "agent-2"); await dragPorts("agent-2", "agent-3"); await dragPorts("agent-3", "if-1");
await dragSel('#node-if-1 .port.out[data-port="false"]', "#node-loop .port.in");
// move a few nodes by dragging their headers
const hdr = id => center(`#node-${id} .node-header`);
let h = await hdr("agent-1"); await dragXY(h, { x: h.x + 60, y: h.y + 40 });
h = await hdr("requirements"); await dragXY(h, { x: h.x + 10, y: h.y + 200 });
h = await hdr("agent-3"); await dragXY(h, { x: h.x - 20, y: h.y + 30 });
const designPositions = await positions();
const designEdges = (await edgeList()).sort();
check("(designed) valid graph: Run enabled", !(await runDisabled()), await hint());
console.log("   edges:", JSON.stringify(designEdges));

console.log("-- 3: Save As (name validation, then a file on disk)");
await barClick("wf-saveas");
const badNames = ["", "../evil", "a/b", "a\\b", "CON", "nul.txt", "x.", "a".repeat(65), "what?", "a:b", "x\"y"];
let allRejected = true;
for (const n of badNames) { await type(".wf-name", n); if (!(await ev(`document.querySelector('.wf-submit').disabled`))) { allRejected = false; console.log("   accepted:", JSON.stringify(n)); } }
check(`${badNames.length} unsafe or invalid workflow names are rejected (Save disabled)`, allRejected);
await type(".wf-name", "demo flow-1");
check("a valid name enables Save", !(await ev(`document.querySelector('.wf-submit').disabled`)));
await click(".wf-submit"); await sleep(600);
check("file written, named after the workflow", fs.existsSync(fileOf("demo flow-1")) && (await title()) === "demo flow-1" && /Saved 'demo flow-1'/.test(await msg() ?? ""), String(await msg()));
check("no temporary file is left behind", fs.readdirSync(DIR).every(f => f.endsWith(".json")), fs.readdirSync(DIR).join());
check("Delete is enabled now", !(await wfBtn("wf-delete")).disabled);

console.log("-- 4: what the file contains");
const f = readFile("demo flow-1"), raw = rawFile("demo flow-1");
const nodeBy = id => f.nodes.find(n => n.id === id);
check("version and node ids/types: requirements, 3 agents, IF, loop", f.version === 1 && JSON.stringify(f.nodes.map(n => `${n.id}:${n.type}`)) === JSON.stringify(["requirements:requirements", "agent-1:agent", "agent-2:agent", "agent-3:agent", "if-1:if", "loop:loop"]), JSON.stringify(f.nodes.map(n => `${n.id}:${n.type}`)));
check("positions equal the nodes' places on the canvas (including the dragged ones)", f.nodes.every(n => designPositions[n.id] && designPositions[n.id][0] === n.x && designPositions[n.id][1] === n.y), JSON.stringify(f.nodes.map(n => [n.id, n.x, n.y])));
check("agent names and instructions", nodeBy("agent-2").name === "Coder" && nodeBy("agent-2").instructions === "DEV-instructions: write the code\nsecond line" && nodeBy("agent-3").name === "Tester" && nodeBy("agent-1").name === "Architect");
check("MCP permissions (server -> allowed / denied tools) of the Tester", JSON.stringify(nodeBy("agent-3").mcp) === JSON.stringify({ files: { allowed: ["read_file", "search"], denied: ["delete_everything"] } }) && Object.keys(nodeBy("agent-1").mcp).length === 0, JSON.stringify(nodeBy("agent-3").mcp));
check("IF settings", nodeBy("if-1").field === "status" && nodeBy("if-1").operator === "not equals" && nodeBy("if-1").value === "done");
check("Loop settings", nodeBy("loop").maxIterations === 5);
check("connections, including the IF output port", JSON.stringify(f.connections.map(c => `${c.from}${c.port ? ":" + c.port : ""}>${c.to}`).sort()) === JSON.stringify(designEdges), JSON.stringify(f.connections));
check("no outputs, statuses, activity or credentials in the file (the Requirements are in it)", f.requirements === "build a todo app" && !/Completed|Running|Failed|Idle|\[stub\]|Activity|response|output|sk-leak-check|tok-abc123|stdio-secret-777|token|secret/i.test(raw), raw.length + " bytes");

console.log("-- 5: New (no unsaved changes => no question) and Load");
await barClick("wf-new");
check("New: back to the starting workflow, untitled, no confirmation needed (nothing changed since saving)", (await title()) === "Untitled" && (await dialogText()) === null && JSON.stringify((await edgeList()).sort()) === JSON.stringify(["agent-1>agent-2", "requirements>agent-1"]) && (await center("#node-agent-3")) === null && (await center("#node-loop")) === null);
check("New: outputs are gone and the node positions are back to the defaults", (await out("agent-1")) === "" && (await status("agent-1")) === "Idle" && JSON.stringify((await positions())["agent-1"]) === "[460,100]" && JSON.stringify((await positions()).requirements) === "[40,100]", JSON.stringify(await positions()));
await loadFile("demo flow-1");
check("Load: title shows the workflow", (await title()) === "demo flow-1" && /Loaded 'demo flow-1'/.test(await msg() ?? ""));
const p2 = await positions();
check("Load: every node is back where it was saved", JSON.stringify(p2) === JSON.stringify(designPositions), JSON.stringify(p2));
check("Load: connections restored", JSON.stringify((await edgeList()).sort()) === JSON.stringify(designEdges));
const a1 = await agentInfo("agent-1"), a2 = await agentInfo("agent-2"), a3 = await agentInfo("agent-3");
check("Load: agent names and instructions restored", a2.name === "Coder Agent" && a2.tip === "DEV-instructions: write the code\nsecond line" && a3.name === "Tester Agent" && a3.tip === "TEST-instructions: run the tests" && a1.name === "Architect Agent", JSON.stringify([a1, a2, a3]));
check("Load: IF settings restored", (await ev(`document.querySelector('#node-if-1 .cond-field').value`)) === "status" && (await ev(`document.querySelector('#node-if-1 select').value`)) === "not equals" && (await ev(`document.querySelector('#node-if-1 .cond-value').value`)) === "done");
check("Load: Loop settings restored", (await ev(`document.querySelector('#node-loop input').value`)) === "5");
await click("#node-agent-3 button.settings"); await waitForm();
check("Load: MCP permissions restored (files selected with read_file and search allowed)", JSON.stringify(await checkedNames(".mcp-check:not(.mcp-tool-check)")) === '["files"]' && JSON.stringify(await checkedNames(".mcp-tool-check")) === '["read_file","search"]', JSON.stringify(await checkedNames(".mcp-tool-check")));
await click(".form-cancel");
check("Load: no outputs, statuses or activity", (await Promise.all(["agent-1", "agent-2", "agent-3"].map(async n => (await out(n)) === "" && (await status(n)) === "Idle" && /No MCP tool calls/.test(await ev(`document.querySelector('#node-${n} .activity').innerText`))))).every(Boolean));
check("Load: the workflow is runnable as designed (Run enabled)", !(await runDisabled()), await hint());
await addAgent("Fifth", "x");
await click(".toolbar > button:nth-last-child(3)"); await sleep(800);
check("ids continue after the loaded ones (agent-4, if-2); no id is reused", (await center("#node-agent-4")) !== null && (await center("#node-if-2")) !== null);

console.log("-- 6: unsaved changes are never lost silently");
check("(the canvas now has unsaved changes)", true);
await barClick("wf-new");
check("New asks first", /unsaved changes/.test(await dialogText() ?? "") && (await center("#node-agent-4")) !== null);
await click(".wf-cancel");
check("Cancel keeps everything", (await dialogText()) === null && (await center("#node-agent-4")) !== null && (await title()) === "demo flow-1");
await loadFile("demo flow-1");
check("Load asks first when there are unsaved changes", /unsaved changes/.test(await dialogText() ?? "") && /Load 'demo flow-1' anyway/.test(await dialogText()));
await click(".wf-confirm"); await sleep(700);
check("Continue loads the saved version (the unsaved agent-4 / if-2 are gone)", (await center("#node-agent-4")) === null && (await center("#node-if-2")) === null && (await title()) === "demo flow-1");

console.log("-- 7: Save overwrites the loaded workflow; Save As asks before replacing another");
await editAgent("agent-2", null, "DEV-instructions: CHANGED");
await barClick("wf-save");
check("Save (no dialog): the file is updated, title unchanged", (await dialogText()) === null && readFile("demo flow-1").nodes.find(n => n.id === "agent-2").instructions === "DEV-instructions: CHANGED" && (await title()) === "demo flow-1" && /Saved/.test(await msg() ?? ""));
await barClick("wf-new");
check("after Save there is nothing unsaved: New does not ask", (await dialogText()) === null && (await title()) === "Untitled");
await barClick("wf-save");
check("Save on an untitled workflow opens Save As", /Save workflow as/.test(await dialogText() ?? ""));
await type(".wf-name", "second"); await click(".wf-submit"); await sleep(500);
check("a second workflow was written", fs.existsSync(fileOf("second")) && (await title()) === "second");
await barClick("wf-saveas"); await type(".wf-name", "demo flow-1"); await click(".wf-submit"); await sleep(400);
check("Save As onto an existing name asks to overwrite first (nothing written yet)", /already exists/.test(await dialogText() ?? "") && readFile("demo flow-1").nodes.find(n => n.id === "agent-2").instructions === "DEV-instructions: CHANGED" && JSON.stringify(readFile("demo flow-1").nodes.map(n => n.id)).includes("loop"));
await click(".wf-submit"); await sleep(500);
check("second click overwrites", (await dialogText()) === null && !JSON.stringify(readFile("demo flow-1").nodes.map(n => n.id)).includes("loop") && (await title()) === "demo flow-1");

console.log("-- 8: Delete");
await barClick("wf-delete");
check("Delete asks for confirmation (file still there)", /Delete the saved workflow 'demo flow-1'/.test(await dialogText() ?? "") && fs.existsSync(fileOf("demo flow-1")));
await click(".wf-cancel");
check("Cancel keeps the file", fs.existsSync(fileOf("demo flow-1")));
await barClick("wf-delete"); await click(".wf-confirm"); await sleep(500);
check("confirmed: the file is gone, the workflow stays on the canvas as untitled", !fs.existsSync(fileOf("demo flow-1")) && (await title()) === "Untitled" && (await center("#node-agent-1")) !== null && fs.existsSync(fileOf("second")));
await barClick("wf-load-btn");
check("the deleted workflow is no longer listed (the other one is)", !/demo flow-1/.test(await dialogText() ?? "") && /second/.test(await dialogText() ?? ""));
await click(".wf-cancel");

console.log("-- 9: damaged or malicious files are refused without touching the canvas");
const agent = (id, extra = {}) => ({ id, type: "agent", x: 10, y: 10, slot: 1, name: "A", instructions: "i", ...extra });
const good = { version: 1, nodes: [{ id: "requirements", type: "requirements", x: 40, y: 100 }, agent("agent-1")], connections: [{ from: "requirements", to: "agent-1" }] };
const bads = {
  "bad-json": "{ not json",
  "bad-version": JSON.stringify({ ...good, version: 9 }),
  "bad-conn": JSON.stringify({ ...good, connections: [{ from: "requirements", to: "agent-9" }] }),
  "bad-cycle-port": JSON.stringify({ ...good, connections: [{ from: "agent-1", to: "agent-1" }] }),
  "bad-type": JSON.stringify({ ...good, nodes: [...good.nodes, { id: "x-1", type: "script", x: 0, y: 0 }] }),
  "bad-tool": JSON.stringify({ ...good, nodes: [good.nodes[0], agent("agent-1", { mcp: { files: { allowed: ["x&calc"], denied: [] } } })] }),
  "bad-server": JSON.stringify({ ...good, nodes: [good.nodes[0], agent("agent-1", { mcp: { "a b&c": { allowed: ["t"], denied: [] } } })] }),
  "bad-dup": JSON.stringify({ ...good, nodes: [...good.nodes, agent("agent-1")] }),
  "bad-loops": JSON.stringify({ ...good, nodes: [...good.nodes, { id: "loop", type: "loop", x: 1, y: 1, maxIterations: 3 }, { id: "loop", type: "loop", x: 1, y: 1 }] }),
};
for (const [n, c] of Object.entries(bads)) fs.writeFileSync(fileOf(n), c);
fs.writeFileSync(path.join(DIR, "bad&name.json"), JSON.stringify(good));   // an invalid file name: not even listed
fs.writeFileSync(fileOf("good-one"), JSON.stringify(good));
const before = JSON.stringify([await positions(), await edgeList(), await title()]);
await barClick("wf-load-btn");
check("files with unsafe names are not listed", !/bad&name/.test(await dialogText() ?? "") && /good-one/.test(await dialogText() ?? ""));
let refused = 0, unchanged = true;
for (const n of Object.keys(bads)) {
  await loadFile(n).catch(() => { });
  const t = await dialogText();
  if (t && /Could not load/.test(t)) refused++; else console.log("   NOT refused:", n, t?.slice(0, 80));
  if (JSON.stringify([await positions(), await edgeList(), await title()]) !== before) unchanged = false;
}
check(`all ${Object.keys(bads).length} damaged / malicious files are refused with a reason`, refused === Object.keys(bads).length);
check("the canvas is untouched by the refused loads", unchanged);
console.log("   e.g.:", (await dialogText()).split("\n").find(l => /Could not load/.test(l)));
await loadFile("good-one");
check("(the canvas holds an unsaved design, so loading asks first)", /unsaved changes/.test(await dialogText() ?? ""));
await click(".wf-confirm"); await sleep(700);
check("a valid minimal file loads fine", (await title()) === "good-one" && JSON.stringify((await edgeList())) === '["requirements>agent-1"]' && (await center("#node-agent-2")) === null);

console.log("-- 10: workflow changes are disabled while a workflow runs");
await type("#node-requirements textarea", "build a todo app"); // (New cleared the Requirements; the minimal file loaded above has none)
await click("#node-requirements button:not(.icon)");
await sleep(500);
check("New / Save / Save As / Load / Delete are all disabled during a run", (await Promise.all(["wf-new", "wf-save", "wf-saveas", "wf-load-btn", "wf-delete"].map(wfBtn))).every(b => b.disabled));
for (let i = 0; i < 100 && await isRunning(); i++) await sleep(200);
check("and enabled again afterwards", !(await wfBtn("wf-save")).disabled && !(await wfBtn("wf-load-btn")).disabled);
check("no AI request: the only codex exec calls are the fake agent runs of this test", ((fs.existsSync(EXECLOG) ? fs.readFileSync(EXECLOG, "utf8") : "").match(/===CALL===/g) ?? []).length === 3);
ws.close();
