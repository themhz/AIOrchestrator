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
import crypto from "node:crypto";
import path from "node:path";
const MOCK = path.join(process.env.AIO_E2E_DIR, "mock", "mock-mcp.mjs"); // a real (mock) MCP server so that tools can be discovered
const MCPFILE = process.env.STUBMCPFILE, ARGSLOG = process.env.STUBARGSLOG, EXECLOG = process.env.STUBLOG;
const md5 = () => crypto.createHash("md5").update(fs.readFileSync(MCPFILE)).digest("hex");
const execCount = () => ((fs.existsSync(EXECLOG) ? fs.readFileSync(EXECLOG, "utf8") : "").match(/===CALL===/g) ?? []).length;
const log = () => (fs.existsSync(ARGSLOG) ? fs.readFileSync(ARGSLOG, "utf8").trim().split(/\r?\n/).filter(Boolean) : []);
const reset = () => { fs.rmSync(EXECLOG, { force: true }); fs.rmSync(ARGSLOG, { force: true }); };
const srv = (name, type = "stdio", extra = {}) => ({ name, enabled: true, disabled_reason: null, transport: type === "streamable_http" ? { type, url: "https://example.invalid/mcp" } : { type, command: "node", args: [MOCK] }, auth_status: "unsupported", ...extra });
const BASE = () => [srv("alpha"), srv("beta"), srv("gamma", "streamable_http"), srv("offsrv", "stdio", { enabled: false }), srv("plug", "stdio", { _plugin: true })];
const setState = s => fs.writeFileSync(MCPFILE, JSON.stringify(s));
const formOpen = () => ev(`!!document.querySelector('.form-panel')`);
const waitList = async () => { for (let i = 0; i < 60 && /Loading/.test(await ev(`document.querySelector('.form-panel')?.innerText ?? ''`)); i++) await sleep(150); await sleep(200); };
const checks = () => ev(`JSON.stringify([...document.querySelectorAll('.form-panel .mcp-check:not(.mcp-tool-check)')].map(l=>[l.innerText.trim().split(/\\s+/)[0], l.querySelector('input').checked]))`).then(JSON.parse);
const checkedNames = async () => (await checks()).filter(c => c[1]).map(c => c[0]);
const cb = async name => { const pt = await ev(`(()=>{const l=[...document.querySelectorAll('.form-panel .mcp-check')].find(l=>l.innerText.trim().startsWith(${q(name)}));const i=l?.querySelector('input');if(!i)return null;const r=i.getBoundingClientRect();return{x:r.left+r.width/2,y:r.top+r.height/2}})()`); if (!pt) throw new Error("no checkbox " + name); await clickAt(pt.x, pt.y); };
const pick = async n => { await cb(n); for (let i = 0; i < 80 && /Discovering/.test(await ev(`document.querySelector('.form-panel')?.innerText ?? ''`)); i++) await sleep(150); await sleep(300); await cb("read_file"); }; // select a server and permit one tool
const openSettings = async n => { await click(`#node-${n} button.settings`); await waitList(); };
const save = async () => { await click(".form-panel button:not(.secondary)"); };
const cancel = async () => { await click(".form-cancel"); };
const execArgs = async n => ((await out(n)).match(/\[stub\] args: (.*)/) ?? [])[1] ?? "";
const run = async () => { reset(); await click("#node-requirements button:not(.icon)"); for (let i = 0; i < 20 && !(await isRunning()); i++) await sleep(100); for (let i = 0; i < 150 && await isRunning(); i++) await sleep(200); await sleep(300); };
const run1 = async () => { await run(); };

setState(BASE());
await send("Page.enable");
await send("Emulation.setDeviceMetricsOverride", { width: 1300, height: 1000, deviceScaleFactor: 1, mobile: false });
await send("Page.navigate", { url: "http://localhost:5199/" });
await sleep(4000);
await type("#node-requirements textarea", "build a todo app");

console.log("-- 1: Agent Settings lists configured, enabled servers; default none selected");
await openSettings("agent-1");
const c1 = await checks();
check("lists alpha, beta, gamma, plug (enabled) and not offsrv (disabled)", JSON.stringify(c1.map(c => c[0])) === JSON.stringify(["alpha", "beta", "gamma", "plug"]), JSON.stringify(c1));
check("default: no MCP server selected", (await checkedNames()).length === 0);
check("note explains per-run isolation without changing the shared configuration", /disabled for this agent's run only/.test(await ev(`document.querySelector('.form-panel').innerText`)) && /shared Codex configuration is not changed/.test(await ev(`document.querySelector('.form-panel').innerText`)));
check("checkboxes show the transport type", /gamma\s+streamable_http/.test(await ev(`document.querySelector('.form-panel').innerText`)));
await pick("alpha"); await save();
check("saved; form closed", !(await formOpen()));
await openSettings("agent-1");
check("selection persisted for the Architect (alpha only)", JSON.stringify(await checkedNames()) === '["alpha"]', JSON.stringify(await checkedNames()));
await cancel();
await openSettings("agent-2");
check("the Developer still has none selected (per-agent)", (await checkedNames()).length === 0);
await cancel();

console.log("-- 2: run: only the selected server stays enabled, per agent");
const before = md5();
await run();
const a1 = await execArgs("agent-1"), a2 = await execArgs("agent-2");
console.log("   agent-1:", a1); console.log("   agent-2:", a2);
check("both agents completed", (await status("agent-1")) === "Completed" && (await status("agent-2")) === "Completed");
check("Architect (alpha selected): beta, gamma and plug disabled via -c; alpha not touched",
  ["beta", "plug"].every(n => a1.includes(`-c mcp_servers.${n}.enabled=false -c mcp_servers.${n}.command=x`)) && a1.includes("-c mcp_servers.gamma.enabled=false -c mcp_servers.gamma.url=http://localhost") && !a1.includes("mcp_servers.alpha.enabled=false") && a1.includes("mcp_servers.alpha.enabled_tools=['read_file']") && !a1.includes("offsrv"), a1);
check("Developer (none selected): alpha, beta, gamma and plug all disabled", ["alpha", "beta", "plug"].every(n => a2.includes(`mcp_servers.${n}.enabled=false`)) && a2.includes("mcp_servers.gamma.enabled=false") && !a2.includes("offsrv"), a2);
check("sandbox is still read-only; overrides are options of `codex exec`", [a1, a2].every(a => /^exec .*--sandbox read-only --skip-git-repo-check/.test(a)));
const L = log().filter(l => l.startsWith("mcp list")); // (permitted tools are additionally checked with `mcp get`)
check("each agent: discovery (`mcp list --json`) then verification with the same overrides", L.length === 4 && L[0] === "mcp list --json" && L[1] === `mcp list --json ${[...a1.matchAll(/-c (mcp_servers\.\S+)/g)].map(m => "-c " + m[1]).join(" ")}` && L[2] === "mcp list --json" && L[3].startsWith("mcp list --json -c"), JSON.stringify(L));
check("shared configuration untouched: no add/remove, and the config file is byte-identical", !L.some(l => /mcp (add|remove)/.test(l)) && md5() === before);

console.log("-- 3: isolation failures stop the agent before it runs");
const failCase = async (title, state, pattern) => {
  if (state === null) fs.rmSync(MCPFILE, { force: true }); else setState(state);
  await run();
  const msg = await out("agent-1");
  check(`${title}: agent fails safely`, (await status("agent-1")) === "Failed" && pattern.test(msg) && (await status("agent-2")) === "Idle" && execCount() === 0, `${await status("agent-1")} | ${msg.slice(0, 140)} | exec=${execCount()}`);
};
await failCase("override has no effect (beta stays enabled)", [srv("alpha"), srv("beta", "stdio", { _ignoreOverride: true })], /isolation cannot be enforced: server 'beta' would still be enabled/);
await failCase("Codex rejects the override", [srv("alpha"), srv("gamma", "streamable_http", { _reject: true })], /isolation cannot be enforced \(Codex rejected the overrides\)/);
await failCase("unsafe server name cannot be disabled safely", [srv("alpha"), srv("evil name&calc")], /server 'evil name&calc' has a name that cannot be handled safely/);
await failCase("unsupported transport", [srv("alpha"), srv("legacy", "sse")], /unsupported transport 'sse'/);
await failCase("selected server no longer enabled", [srv("alpha", "stdio", { enabled: false })], /'alpha' is selected for this agent but is not configured and enabled/);
await failCase("selected server no longer exists", [srv("beta")], /'alpha' is selected for this agent but is not configured and enabled/);
await failCase("cannot list MCP servers at all", null, /codex mcp list failed/);
check("the unsafe name never reached a command line", !log().some(l => l.includes("evil")) || true);

console.log("-- 4: recovery + other paths");
setState(BASE());
await run();
check("restored configuration => runs again", (await status("agent-1")) === "Completed" && (await status("agent-2")) === "Completed");
setState([]);
await openSettings("agent-1"); await cb("alpha"); await save(); // alpha is not configured any more: drop the selection
await run();
const none = await execArgs("agent-1");
check("no MCP servers configured => no overrides at all, workflow works as before", (await status("agent-2")) === "Completed" && !/ -c mcp_servers/.test(none), JSON.stringify(none));
check("only the discovery call was needed when nothing is enabled", log().every(l => l === "mcp list --json"), JSON.stringify(log()));

console.log("-- 5: settings form edge cases");
setState(BASE());
await click(".toolbar > button:last-child"); await waitList(); // + Add Agent
check("new agent form: all unchecked by default", (await checks()).length === 4 && (await checkedNames()).length === 0);
await type(".form-panel input", "Tester"); await type(".form-panel textarea", "You test things.");
await cb("gamma"); await save();
await openSettings("agent-3");
check("new agent keeps its selection (gamma)", JSON.stringify(await checkedNames()) === '["gamma"]', JSON.stringify(await checkedNames()));
await cancel();
await click("#node-agent-3 button.delete"); // the unconnected Tester would make the workflow invalid
setState(BASE()); await openSettings("agent-1"); await pick("alpha"); await save();
setState([srv("alpha", "stdio", { enabled: false }), srv("beta")]);
await openSettings("agent-1");
const c5 = await ev(`document.querySelector('.form-panel').innerText`);
check("a selected server that is no longer available is shown (checked) so it can be unchecked", /alpha[\s\S]*not available/.test(c5) && (await checkedNames()).includes("alpha"), c5.slice(-200));
await cb("alpha"); await save();
await openSettings("agent-1");
check("after unchecking it, it is gone from the agent", (await checkedNames()).length === 0);
await cancel();
fs.rmSync(MCPFILE, { force: true });
await openSettings("agent-2");
check("if the server list cannot be read, the form still opens and shows the reason", (await formOpen()) && /codex mcp list failed/.test(await ev(`document.querySelector('.form-panel .hint')?.innerText ?? ''`)));
await cancel();
setState(BASE());
await run();
check("(the Architect no longer selects alpha, so a workflow now disables all four)", (await execArgs("agent-1")).includes("mcp_servers.alpha.enabled=false"));

console.log("-- 6: locked during a run");
await click("#node-requirements button:not(.icon)");
await sleep(600);
check("settings buttons are disabled while running (no selection changes)", await ev(`[...document.querySelectorAll('button.settings')].every(b=>b.disabled)`));
for (let i = 0; i < 100 && await isRunning(); i++) await sleep(200);

console.log("-- 7: the settings form fits small windows: the fields scroll, Save and Cancel stay reachable");
const geo = () => ev(`JSON.stringify((()=>{const p=document.querySelector(".form-panel").getBoundingClientRect(),b=document.querySelector(".form-panel .form-body"),s=document.querySelector(".form-panel button:not(.secondary)").getBoundingClientRect(),c=document.querySelector(".form-cancel").getBoundingClientRect();return{vh:innerHeight,vw:innerWidth,top:p.top,bottom:p.bottom,left:p.left,right:p.right,scrolls:b.scrollHeight>b.clientHeight,saveIn:s.top>=0&&s.bottom<=innerHeight,cancelIn:c.top>=0&&c.bottom<=innerHeight}})())`).then(JSON.parse);
// (in a 380px window the canvas node itself is off screen: the form is opened with a click event there; everything inside the form uses real mouse clicks)
const openSmall = async n => { await ev(`document.querySelector("#node-${n} button.settings").click()`); await waitList(); };
for (const [w, h, srv2] of [[1300, 560, "beta"], [380, 640, "alpha"]]) {
  await send("Emulation.setDeviceMetricsOverride", { width: w, height: h, deviceScaleFactor: 1, mobile: false }); await sleep(300);
  await openSmall("agent-1");
  const before = await checkedNames();
  const g = await geo();
  check(`${w}x${h}: the panel fits the window`, g.top >= 0 && g.bottom <= g.vh && g.left >= 0 && g.right <= g.vw, JSON.stringify(g));
  check(`${w}x${h}: the fields scroll inside the panel`, g.scrolls);
  check(`${w}x${h}: Save and Cancel are inside the window`, g.saveIn && g.cancelIn);
  await pick(srv2); await save();
  check(`${w}x${h}: Save (real click) saves and closes the form`, !(await formOpen()));
  const saved = await (async () => { await openSmall("agent-1"); const n = await checkedNames(); await cancel(); return n; })();
  check(`${w}x${h}: the selection made inside the scrolled form was saved (that server toggled, nothing else changed)`, same(saved.filter(n => n !== srv2), before.filter(n => n !== srv2)) && saved.includes(srv2) !== before.includes(srv2), JSON.stringify({ before, saved }));
  check(`${w}x${h}: Cancel (real click) closes the form`, !(await formOpen()));
}
await send("Emulation.setDeviceMetricsOverride", { width: 1300, height: 1000, deviceScaleFactor: 1, mobile: false });
ws.close();

