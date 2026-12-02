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
import crypto from "node:crypto";
import { startMockHttp } from "./mock/mock-http.mjs";
const SP = path.dirname(process.env.STUBLOG);
const MCPFILE = process.env.STUBMCPFILE, ARGSLOG = process.env.STUBARGSLOG, EXECLOG = process.env.STUBLOG;
const MOCK = path.join(process.env.AIO_E2E_DIR, "mock", "mock-mcp.mjs");
const SECRETS = ["stdio-secret-777", "tok-abc123", "from-env-value", "sk-leak-check"];
const md5 = () => crypto.createHash("md5").update(fs.readFileSync(MCPFILE)).digest("hex");
const readLog = f => (fs.existsSync(f) ? fs.readFileSync(f, "utf8").trim().split(/\r?\n/).filter(Boolean).map(l => JSON.parse(l)) : []);
const alive = pid => { try { process.kill(pid, 0); return true; } catch { return false; } };

const http = await startMockHttp("tok-abc123");
const L = name => path.join(SP, `mock-${name}.log`);
const stdio = (name, mode = "normal", extra = {}) => ({ name, enabled: true, disabled_reason: null,
  transport: { type: "stdio", command: "node", args: [MOCK], env: { MOCK_LOG: L(name), MOCK_SECRET: "stdio-secret-777", MOCK_MODE: mode }, env_vars: ["MOCK_FROM_ENV"], cwd: null, ...extra }, auth_status: "unsupported" });
const remote = (name, urlPath, tokenVar) => ({ name, enabled: true, disabled_reason: null, transport: { type: "streamable_http", url: `http://127.0.0.1:${http.port}${urlPath}`, bearer_token_env_var: tokenVar }, auth_status: "bearer_token" });
const STATE = [
  stdio("mockstdio"), stdio("mockerr", "error"), stdio("mockcrash", "crash"), stdio("mockempty", "empty"), stdio("mockhang", "hang"),
  { ...stdio("nostart"), transport: { type: "stdio", command: "definitely-not-a-real-command-xyz", args: [], env: { MOCK_SECRET: "stdio-secret-777" }, env_vars: [] } },
  remote("mockhttp", "/mcp", "MOCK_TOKEN"), remote("mocksse", "/sse", "MOCK_TOKEN"), remote("mockauth", "/mcp", "NOT_SET_ANYWHERE"),
  { ...stdio("offsrv"), enabled: false },
];
for (const s of STATE) fs.rmSync(L(s.name), { force: true });
fs.writeFileSync(MCPFILE, JSON.stringify(STATE));
const stateHash = md5();

const panelHtml = () => ev(`document.querySelector('.mcp-panel')?.innerText ?? ''`);
const waitTools = async (max = 60) => { for (let i = 0; i < max * 5 && /Querying the server/.test(await panelHtml()); i++) await sleep(200); await sleep(200); };
const rowBtn = async (name, cls) => {
  const pt = await ev(`(()=>{const r=[...document.querySelectorAll('.mcp-table tbody tr')].find(r=>r.children[0].innerText===${q(name)});const b=r?.querySelector(${q(cls)});if(!b)return null;const x=b.getBoundingClientRect();return{x:x.left+x.width/2,y:x.top+x.height/2}})()`);
  if (!pt) throw new Error(`no ${cls} on ${name}`); await clickAt(pt.x, pt.y);
};
const hasBtn = (name, cls) => ev(`!![...document.querySelectorAll('.mcp-table tbody tr')].find(r=>r.children[0].innerText===${q(name)})?.querySelector(${q(cls)})`);
const toolsOf = async name => { await rowBtn(name, ".mcp-tools"); await waitTools(); };
const tools = () => ev(`JSON.stringify([...document.querySelectorAll('.mcp-tool')].map(t=>({name:t.querySelector('.mcp-tool-name').innerText, desc:t.querySelector('.mcp-tool-desc')?.innerText ?? null, schema:t.querySelector('.mcp-tool-schema').textContent})))`).then(JSON.parse);
const toolsError = () => ev(`document.querySelector('.mcp-tools-error')?.innerText ?? null`);
const noSecretsOnPage = () => ev(`(()=>{const h=document.documentElement.outerHTML+document.body.innerText; return ${JSON.stringify(SECRETS)}.filter(s=>h.includes(s))})()`);

await send("Page.enable");
await send("Emulation.setDeviceMetricsOverride", { width: 1300, height: 1000, deviceScaleFactor: 1, mobile: false });
await send("Page.navigate", { url: "http://localhost:5199/" });
await sleep(4000);
await click(".toolbar > button:nth-last-child(4)"); await sleep(2500);

console.log("-- 1: Tools button");
check("every enabled server has a Tools button", (await Promise.all(STATE.filter(s => s.enabled).map(s => hasBtn(s.name, ".mcp-tools")))).every(Boolean));
check("a disabled server has none", !(await hasBtn("offsrv", ".mcp-tools")));
check("tools panel is hidden until requested", (await ev(`!!document.querySelector('.mcp-tools-panel')`)) === false);

console.log("-- 2: stdio server: tools/list (with pagination)");
await toolsOf("mockstdio");
const t = await tools();
check("shows tools from both pages, in order", JSON.stringify(t.map(x => x.name)) === '["read_file","delete_everything","search"]', JSON.stringify(t.map(x => x.name)));
check("shows each tool's description", t[0].desc === "Reads a file from the workspace." && /DANGEROUS/.test(t[1].desc) && t[2].desc === null);
const schema = JSON.parse(t[0].schema);
check("shows each tool's input schema (full JSON Schema)", schema.type === "object" && schema.properties.path.type === "string" && schema.required[0] === "path" && JSON.parse(t[2].schema).properties.limit.minimum === 1, t[0].schema.replace(/\s+/g, " "));
check("schema is behind an 'Input schema' disclosure", (await ev(`document.querySelectorAll('.mcp-tool details summary').length`)) === 3 && /Tools of 'mockstdio'/.test(await panelHtml()));
const log1 = readLog(L("mockstdio"));
const rpc = log1.filter(e => e.event === "rpc");
check("protocol: initialize, notifications/initialized, tools/list (+ next page by cursor)", JSON.stringify(rpc.map(e => e.method + (e.cursor ? ":" + e.cursor : ""))) === '["initialize","notifications/initialized","tools/list","tools/list:p2"]', JSON.stringify(rpc));
check("NO tool was executed (no tools/call, not even the dangerous one)", !log1.some(e => e.event === "CALLED"));
const start = log1.find(e => e.event === "start");
check("server got its configured env + env_vars", start.secretSeen === "stdio-secret-777" && start.fromEnvSeen === "from-env-value");
check("server did NOT get the app's other environment (OPENAI_API_KEY, STUB*, MOCK_TOKEN)", !start.envKeys.some(k => /OPENAI|STUB|MOCK_TOKEN/.test(k)), start.envKeys.filter(k => /KEY|TOKEN|SECRET|STUB/.test(k)).join());
await sleep(500);
check("server process was stopped afterwards", !alive(start.pid), String(start.pid));
check("no credential appears anywhere on the page", (await noSecretsOnPage()).length === 0, JSON.stringify(await noSecretsOnPage()));

console.log("-- 3: streamable HTTP server (JSON + SSE responses), bearer token from the environment");
await toolsOf("mockhttp");
let th = await tools();
check("HTTP/JSON: tool name, description and schema shown", th.length === 1 && th[0].name === "http_tool" && th[0].desc === "A tool served over HTTP." && JSON.parse(th[0].schema).required[0] === "id", JSON.stringify(th));
const h1 = http.log.filter(e => e.method !== "UNAUTHORIZED").slice();
check("HTTP protocol: initialize > initialized > tools/list > DELETE session", JSON.stringify(h1.map(e => e.method)) === '["initialize","notifications/initialized","tools/list","DELETE"]', JSON.stringify(h1.map(e => e.method)));
check("the configured bearer token was presented on every request", h1.every(e => e.authOk));
check("session id and protocol version were carried over", h1[2].session === "sess-1" && h1[2].version === "2025-03-26");
check("Accept advertises JSON and event-stream", /application\/json/.test(h1[0].accept) && /text\/event-stream/.test(h1[0].accept));
http.log.length = 0;
await toolsOf("mocksse");
th = await tools();
check("HTTP/SSE: response in an event stream is read", th.length === 1 && th[0].name === "http_tool");
check("no tool executed over HTTP either", !http.log.some(e => e.method === "CALLED"));
check("no credential appears on the page (bearer token included)", (await noSecretsOnPage()).length === 0);

console.log("-- 4: failures are explained, secrets are redacted");
await toolsOf("mockauth");
check("missing credentials => HTTP 401 explained, with the OAuth limitation", /HTTP 401/.test(await toolsError()) && /OAuth/.test(await toolsError()), await toolsError());
check("(the 401 body that echoed the Authorization header is not displayed)", !/echo/.test(await panelHtml()));
await toolsOf("mockerr");
check("JSON-RPC error shown, the credential in it masked", /backend refused credential \*\*\*/.test(await toolsError()) && !(await toolsError()).includes("stdio-secret-777"), await toolsError());
await toolsOf("mockcrash");
check("server that dies: reported, its stderr shown with the secret masked", /closed the connection/.test(await toolsError()) && /token \*\*\*/.test(await toolsError()) && !(await toolsError()).includes("stdio-secret-777"), await toolsError());
await toolsOf("nostart");
check("command that cannot be started: reported", /Could not query the server/.test(await toolsError()), await toolsError());
await toolsOf("mockempty");
check("server without tools: friendly message", /does not advertise any tools/.test(await panelHtml()));
check("no credential on the page after all the error cases", (await noSecretsOnPage()).length === 0, JSON.stringify(await noSecretsOnPage()));
await rowBtn("mockempty", ".mcp-tools"); // (re-query is fine)
await waitTools();
await click(".mcp-tools-close");
check("Hide tools closes the panel", (await ev(`!!document.querySelector('.mcp-tools-panel')`)) === false);

console.log("-- 5: timeout");
const t0 = Date.now();
await toolsOf("mockhang");
check("a server that never answers is abandoned after 20 s, and stopped", /did not answer within 20 seconds/.test(await toolsError()) && Date.now() - t0 < 30000, `${await toolsError()} (${Date.now() - t0} ms)`);
await sleep(500);
const hang = readLog(L("mockhang")).find(e => e.event === "start");
check("the hanging process was killed", !alive(hang.pid));

console.log("-- 6: nothing changed");
const argLog = (fs.existsSync(ARGSLOG) ? fs.readFileSync(ARGSLOG, "utf8") : "").trim().split(/\r?\n/).filter(Boolean);
check("Codex configuration untouched: no add/remove, state file byte-identical", argLog.every(l => l.startsWith("mcp list")) && md5() === stateHash, JSON.stringify([...new Set(argLog)]));
check("no AI request: codex exec never called", !fs.existsSync(EXECLOG) || fs.readFileSync(EXECLOG, "utf8") === "");
check("no tool was called on any stdio mock", STATE.filter(s => s.transport.type === "stdio").every(s => !readLog(L(s.name)).some(e => e.event === "CALLED")));
http.server.close();
ws.close();
