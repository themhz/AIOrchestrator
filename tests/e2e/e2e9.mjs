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
const CANARY = path.join(SP, "canary.txt");
fs.rmSync(CANARY, { force: true });
const execCalls = () => (fs.existsSync(process.env.STUBLOG) ? fs.readFileSync(process.env.STUBLOG, "utf8") : "");
const log = () => (fs.existsSync(ARGSLOG) ? fs.readFileSync(ARGSLOG, "utf8").trim().split(/\r?\n/).filter(Boolean) : []);
const state = () => JSON.parse(fs.readFileSync(MCPFILE, "utf8")).map(s => s.name);
const panelOpen = () => ev(`!!document.querySelector('.mcp-panel')`);
const rows = () => ev(`JSON.stringify([...document.querySelectorAll('.mcp-table tbody tr')].map(r=>[...r.children].slice(0,3).map(c=>c.innerText)))`).then(JSON.parse);
const names = async () => (await rows()).map(r => r[0]);
const txt = sel => ev(`document.querySelector('.mcp-panel ${sel}')?.innerText ?? null`);
const dis = sel => ev(`document.querySelector('.mcp-panel ${sel}')?.disabled ?? null`);
const panelHtml = () => ev(`document.querySelector('.mcp-panel')?.innerText ?? ''`);
const waitIdle = async () => { for (let i = 0; i < 100 && /Refreshing|Loading|Updating/.test(await panelHtml()); i++) await sleep(150); await sleep(200); };
const openMcp = () => click(".toolbar > button:nth-last-child(4)");
const rowBtn = async (name, cls) => {
  const pt = await ev(`(()=>{const r=[...document.querySelectorAll('.mcp-table tbody tr')].find(r=>r.children[0].innerText===${q(name)});const b=r?.querySelector(${q(cls)});if(!b)return null;const x=b.getBoundingClientRect();return{x:x.left+x.width/2,y:x.top+x.height/2}})()`);
  if (!pt) throw new Error(`no ${cls} button on row ${name}`);
  await clickAt(pt.x, pt.y); await waitIdle();
};
const rowDisabled = (name, cls) => ev(`[...document.querySelectorAll('.mcp-table tbody tr')].find(r=>r.children[0].innerText===${q(name)})?.querySelector(${q(cls)})?.disabled ?? null`);
const fill = async (n, u) => { await type(".mcp-name", n); await type(".mcp-url", u); };
const hints = () => ev(`[...document.querySelectorAll('.mcp-form .hint')].map(h=>h.innerText)`);

const SERVERS = [
  { name: "files", enabled: true, disabled_reason: null, transport: { type: "stdio", command: "npx" }, auth_status: "unsupported" },
  { name: "docs", enabled: false, disabled_reason: null, transport: { type: "streamable_http", url: "https://example.invalid/mcp" }, auth_status: "unsupported" },
  { name: "failremove", enabled: true, transport: { type: "streamable_http", url: "https://example.invalid/x" } },
  { name: "bad name&x", enabled: true, transport: { type: "stdio", command: "x" } },
];
fs.writeFileSync(MCPFILE, JSON.stringify(SERVERS));

await send("Page.enable");
await send("Emulation.setDeviceMetricsOverride", { width: 1300, height: 900, deviceScaleFactor: 1, mobile: false });
await send("Page.navigate", { url: "http://localhost:5199/" });
await sleep(4000);
await type("#node-requirements textarea", "build a todo app");
await openMcp(); await waitIdle();

console.log("-- 1: panel layout");
check("warning about the shared Codex configuration is shown", /shared Codex configuration/.test(await txt(".mcp-warning")) && /every Codex session/.test(await txt(".mcp-warning")), await txt(".mcp-warning"));
check("Add MCP Server, Refresh and Close buttons exist", (await txt(".mcp-add")) === "Add MCP Server" && (await txt(".mcp-refresh")) === "Refresh" && (await txt(".mcp-close")) === "Close");
check("every server row has a Remove button", (await ev(`document.querySelectorAll('.mcp-table .mcp-remove').length`)) === 4);
check("the add form is hidden until requested", (await txt(".mcp-form")) === null);

console.log("-- 2: Add MCP Server: validation (no command may run for invalid input)");
await click(".mcp-add");
check("form shows Name and HTTP URL fields; Add disabled while empty", (await ev(`!!document.querySelector('.mcp-name') && !!document.querySelector('.mcp-url')`)) && (await dis(".mcp-submit")) === true && /Name[\s\S]*HTTP URL/.test(await txt(".mcp-form")));
const badNames = ["bad name", `x & echo pwned > "${CANARY}"`, "a;b", "-rf", "--url", "x|y", "a^b", "%PATH%", 'q"r', "../x", "é", "a".repeat(65)];
for (const n of badNames) { await fill(n, "https://example.com/mcp"); if (!((await dis(".mcp-submit")) === true && (await hints()).length >= 1)) check(`bad name rejected: ${JSON.stringify(n)}`, false); }
check(`${badNames.length} unsafe/invalid names: Add disabled + message shown each time`, !process.exitCode);
const badUrls = ["ftp://example.com/x", "example.com", "javascript:alert(1)", "http://", "https://x.com/a b", "https://x.com/?a=1&b=2", "https://x.com/%41", 'https://x.com/" & calc', "https://x.com/|calc", "https://x.com/<x>", "https://x.com/^", "https://x.com/`x`", "file:///c:/x", "-https://x.com"];
let badUrlOk = true;
for (const u of badUrls) { await fill("okname", u); if (!((await dis(".mcp-submit")) === true && (await hints()).length >= 1)) { badUrlOk = false; check(`bad URL rejected: ${JSON.stringify(u)}`, false); } }
check(`${badUrls.length} unsafe/invalid URLs: Add disabled + message shown each time`, badUrlOk);
await fill("files", "https://example.com/mcp");
check("duplicate name is rejected", (await dis(".mcp-submit")) === true && /already exists/.test((await hints()).join()), (await hints()).join());
check("nothing was sent to codex, and no injected command ran", log().length === 1 && log()[0] === "mcp list --json" && !fs.existsSync(CANARY), JSON.stringify(log()));

console.log("-- 3: Add MCP Server: success");
await fill("docs2", "https://example.com/mcp?x=1");
check("valid input => Add enabled", (await dis(".mcp-submit")) === false);
await click(".mcp-submit"); await waitIdle();
check("official command used: `codex mcp add <name> --url <url>`", log().includes("mcp add docs2 --url https://example.com/mcp?x=1"), JSON.stringify(log()));
check("list refreshed right after the change", log().at(-1) === "mcp list --json" && log().indexOf("mcp add docs2 --url https://example.com/mcp?x=1") === log().length - 2, JSON.stringify(log()));
check("new server shown (streamable_http, enabled) with a success notice", JSON.stringify((await rows()).find(r => r[0] === "docs2")) === JSON.stringify(["docs2", "streamable_http", "enabled"]) && (await txt(".mcp-notice")) === "Added 'docs2'.");
check("add form closed after success", (await txt(".mcp-form")) === null);

console.log("-- 4: Add MCP Server: codex failure");
await click(".mcp-add"); await fill("failadd", "https://example.com/mcp"); await click(".mcp-submit"); await waitIdle();
check("error shown with codex's message; values not echoed", /codex mcp add failed \(exit 1\)/.test(await txt(".mcp-error")) && /simulated add failure/.test(await txt(".mcp-error")) && !(await txt(".mcp-error")).includes("example.com"), await txt(".mcp-error"));
check("list refreshed after the failed attempt too", log().at(-1) === "mcp list --json" && log().at(-2) === "mcp add failadd --url https://example.com/mcp", JSON.stringify(log().slice(-3)));
await click(".mcp-form button.secondary");

console.log("-- 5: Remove with confirmation");
const before = log().length;
await rowBtn("docs2", ".mcp-remove");
check("Remove asks for confirmation first (nothing removed yet)", /Remove from the shared configuration\?/.test(await panelHtml()) && log().length === before && state().includes("docs2"));
await rowBtn("docs2", "button.secondary");
check("Cancel keeps the server and sends nothing", (await names()).includes("docs2") && log().length === before && (await rowDisabled("docs2", ".mcp-remove")) === false);
await rowBtn("docs2", ".mcp-remove"); await rowBtn("docs2", ".mcp-confirm");
check("official command used: `codex mcp remove <name>`", log().includes("mcp remove docs2"), JSON.stringify(log().slice(-3)));
check("list refreshed; server gone; success notice", log().at(-1) === "mcp list --json" && !(await names()).includes("docs2") && !state().includes("docs2") && (await txt(".mcp-notice")) === "Removed 'docs2'.");
await rowBtn("failremove", ".mcp-remove"); await rowBtn("failremove", ".mcp-confirm");
check("remove failure => error shown, list still refreshed", /codex mcp remove failed \(exit 1\)/.test(await txt(".mcp-error")) && log().at(-1) === "mcp list --json" && (await names()).includes("failremove"), await txt(".mcp-error"));
const n2 = log().length;
await rowBtn("bad name&x", ".mcp-remove"); await rowBtn("bad name&x", ".mcp-confirm");
check("a server whose name is unsafe is never passed to the shell", /cannot be removed from here/.test(await txt(".mcp-error")) && !log().some(l => l.includes("remove bad")) && log().slice(n2).every(l => l === "mcp list --json") && !fs.existsSync(CANARY), JSON.stringify(log().slice(n2)));

console.log("-- 6: configuration changes are disabled during workflow execution");
fs.writeFileSync(MCPFILE, JSON.stringify([SERVERS[0]])); // agents now refuse to run next to a server whose name cannot be disabled safely
await click(".mcp-close");
await click("#node-requirements button:not(.icon)");
await sleep(600);
await openMcp(); await waitIdle();
check("while running: Add MCP Server and every Remove button are disabled, with an explanation", (await dis(".mcp-add")) === true && (await ev(`[...document.querySelectorAll('.mcp-table .mcp-remove')].every(b=>b.disabled)`)) && /disabled while a workflow is running/.test(await panelHtml()));
check("Refresh (read-only) still works during a run", (await dis(".mcp-refresh")) === false);
const n3 = log().length;
await click(".mcp-close");
for (let i = 0; i < 100 && await isRunning(); i++) await sleep(250);
check("the workflow finished normally", (await status("agent-1")) === "Completed" && (await status("agent-2")) === "Completed");
await openMcp(); await waitIdle();
check("after the run, changes are possible again", (await dis(".mcp-add")) === false && (await rowDisabled("files", ".mcp-remove")) === false);
check("no add/remove was sent while running", log().slice(n3 - 1).every(l => l === "mcp list --json" || l.startsWith("mcp list")), JSON.stringify(log().slice(n3 - 1)));

console.log("-- 7: nothing else was touched");
check("no AI request from the MCP panel: the only `exec` calls are the 2 agents of the workflow run", (execCalls().match(/===CALL===/g) ?? []).length === 2);
ws.close();
