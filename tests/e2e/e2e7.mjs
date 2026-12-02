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
const MCPFILE = process.env.STUBMCPFILE, ARGSLOG = process.env.STUBARGSLOG;
const execCalls = () => (fs.existsSync(process.env.STUBLOG) ? fs.readFileSync(process.env.STUBLOG, "utf8") : "");
const mcpCalls = () => (fs.existsSync(ARGSLOG) ? fs.readFileSync(ARGSLOG, "utf8").trim().split(/\r?\n/).filter(Boolean) : []);
const panelOpen = () => ev(`!!document.querySelector('.mcp-panel')`);
const rows = () => ev(`JSON.stringify([...document.querySelectorAll('.mcp-table tbody tr')].map(r=>[...r.children].slice(0,3).map(c=>c.innerText)))`).then(JSON.parse);
const headers = () => ev(`[...document.querySelectorAll('.mcp-table th')].map(c=>c.innerText).join('|')`);
const panelText = sel => ev(`document.querySelector('.mcp-panel ${sel}')?.innerText ?? null`);
const openMcp = () => click(".toolbar > button:nth-last-child(4)");
const refresh = () => click(".mcp-refresh");
const mcpBtnText = () => ev(`document.querySelector('.toolbar > button:nth-last-child(4)').innerText`);
const waitIdle = async () => { for (let i = 0; i < 80 && /Refreshing|Loading/.test((await ev(`document.querySelector('.mcp-panel')?.innerText ?? ''`))); i++) await sleep(150); };

const SERVERS = [
  { name: "files", enabled: true, disabled_reason: null, transport: { type: "stdio", command: "npx", args: ["-y", "fs-server"], env: { SECRET_TOKEN: "super-secret-value" }, env_vars: [], cwd: null }, startup_timeout_sec: 10, tool_timeout_sec: 60, auth_status: "unsupported" },
  { name: "docs", enabled: false, disabled_reason: "disabled in config", transport: { type: "streamable_http", url: "https://example.invalid/mcp", bearer_token_env_var: null }, auth_status: "not_logged_in" },
];
fs.writeFileSync(MCPFILE, JSON.stringify(SERVERS));

await send("Page.enable");
await send("Emulation.setDeviceMetricsOverride", { width: 1300, height: 900, deviceScaleFactor: 1, mobile: false });
await send("Page.navigate", { url: "http://localhost:5199/" });
await sleep(4000);

console.log("-- 1: open the panel");
check("toolbar has an MCP Servers button", (await mcpBtnText()) === "MCP Servers");
check("panel is closed initially and nothing has been requested from Codex", !(await panelOpen()) && mcpCalls().length === 0);
await openMcp(); await waitIdle();
check("panel opens", await panelOpen());
check("codex is called once, only as `mcp list --json`", mcpCalls().length === 1 && mcpCalls()[0].trim() === "mcp list --json", JSON.stringify(mcpCalls()));
check("columns: Name | Transport | Status", (await headers()) === "Name|Transport|Status|", await headers());
const r1 = await rows();
check("shows each server's name, transport type and status", JSON.stringify(r1) === JSON.stringify([["files", "stdio", "enabled"], ["docs", "streamable_http", "disabled (disabled in config)"]]), JSON.stringify(r1));
check("secret env values are never displayed", !(await ev(`document.body.innerText.includes('super-secret-value') || document.body.innerHTML.includes('super-secret-value')`)));

console.log("-- 2: Refresh re-reads the configuration");
fs.writeFileSync(MCPFILE, JSON.stringify([...SERVERS, { name: "search", enabled: true, transport: { type: "stdio", command: "x" } }]));
await refresh(); await waitIdle();
check("Refresh made a second `codex mcp list --json` call", mcpCalls().length === 2 && mcpCalls()[1].trim() === "mcp list --json", JSON.stringify(mcpCalls()));
const r2 = await rows();
check("new server appears after Refresh", r2.length === 3 && r2[2][0] === "search" && r2[2][2] === "enabled", JSON.stringify(r2));
fs.writeFileSync(MCPFILE, "[]");
await refresh(); await waitIdle();
check("empty configuration => friendly message, no table", (await panelText(".mcp-empty")) === "No MCP servers are configured in Codex." && (await rows()).length === 0, await panelText(".mcp-empty"));

console.log("-- 3: errors are shown, not thrown");
fs.rmSync(MCPFILE);
await refresh(); await waitIdle();
check("codex failure => message shown in the panel", /codex mcp list failed \(exit 2\)/.test(await panelText(".mcp-error")) && /simulated mcp failure/.test(await panelText(".mcp-error")), await panelText(".mcp-error"));
fs.writeFileSync(MCPFILE, "not json at all");
await refresh(); await waitIdle();
check("no JSON => empty list, no crash", (await panelOpen()) && (await rows()).length === 0);
fs.writeFileSync(MCPFILE, "[ {oops");
await refresh(); await waitIdle();
check("malformed JSON => readable error", /Could not read the output/.test(await panelText(".mcp-error")), await panelText(".mcp-error"));
fs.writeFileSync(MCPFILE, JSON.stringify(SERVERS));
await refresh(); await waitIdle();
check("recovers after a good Refresh", (await rows()).length === 2 && (await panelText(".mcp-error")) === null);

console.log("-- 4: close + nothing else changed");
await click(".mcp-panel .mcp-close");
check("Close hides the panel", !(await panelOpen()));
await openMcp(); await waitIdle();
await clickAt(40, 600); // backdrop
check("clicking the backdrop closes it too", !(await panelOpen()));
check("no AI request: codex `exec` was never called", execCalls() === "");
check("canvas, nodes and Run button are unchanged", (await center("#node-agent-1")) !== null && (await center("#node-agent-2")) !== null && (await center("#node-requirements")) !== null &&
  (await ev(`[...document.querySelectorAll('.toolbar button')].map(b=>b.innerText).join('|')`)) === "Shared Memory|Execution History|Usage Limits|MCP Servers|+ Add IF|+ Add Loop|+ Add Agent");
await type("#node-requirements textarea", "build a todo app");
check("graph still valid and Run enabled", !(await runDisabled()) && (await hint()) === null);

console.log("-- 5: still works while a workflow runs");
await click("#node-requirements button:not(.icon)");
await sleep(500);
await openMcp(); await waitIdle();
check("panel opens during a run and lists servers", (await panelOpen()) && (await rows()).length === 2);
await click(".mcp-panel .mcp-close");
for (let i = 0; i < 80 && await isRunning(); i++) await sleep(250);
check("the run completed normally", (await status("agent-1")) === "Completed" && (await status("agent-2")) === "Completed");
ws.close();
