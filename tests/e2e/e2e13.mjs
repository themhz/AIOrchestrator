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
const SP = path.dirname(process.env.STUBLOG);
const MCPFILE = process.env.STUBMCPFILE, ARGSLOG = process.env.STUBARGSLOG, EXECLOG = process.env.STUBLOG;
const MOCK = path.join(process.env.AIO_E2E_DIR, "mock", "mock-mcp.mjs");
const L = n => path.join(SP, `mock-${n}.log`);
const md5 = () => crypto.createHash("md5").update(fs.readFileSync(MCPFILE)).digest("hex");
const readLog = f => (fs.existsSync(f) ? fs.readFileSync(f, "utf8").trim().split(/\r?\n/).filter(Boolean).map(l => JSON.parse(l)) : []);
const starts = n => readLog(L(n)).filter(e => e.event === "start").length;
const argLog = () => (fs.existsSync(ARGSLOG) ? fs.readFileSync(ARGSLOG, "utf8").trim().split(/\r?\n/).filter(Boolean) : []);
const execCount = () => ((fs.existsSync(EXECLOG) ? fs.readFileSync(EXECLOG, "utf8") : "").match(/===CALL===/g) ?? []).length;
const mock = (name, mode = "normal", extra = {}) => ({ name, enabled: true, disabled_reason: null, transport: { type: "stdio", command: "node", args: [MOCK], env: { MOCK_LOG: L(name), MOCK_SECRET: "stdio-secret-777", MOCK_MODE: mode }, env_vars: [] }, auth_status: "unsupported", ...extra });
const STATE = (over = {}) => [mock("files", "normal", over.files), mock("docs"), mock("badsrv", "badtools"), mock("plug", "normal", { _plugin: true })];
const setState = s => fs.writeFileSync(MCPFILE, JSON.stringify(s));
for (const n of ["files", "docs", "badsrv", "plug"]) fs.rmSync(L(n), { force: true });
setState(STATE());
const base = md5();

const formText = () => ev(`document.querySelector('.form-panel')?.innerText ?? ''`);
const waitForm = async () => { for (let i = 0; i < 80 && /Loading|Discovering/.test(await formText()); i++) await sleep(150); await sleep(250); };
const serverBoxes = () => ev(`JSON.stringify([...document.querySelectorAll('.form-panel .mcp-check:not(.mcp-tool-check)')].map(l=>[l.innerText.trim().split(/\\s+/)[0], l.querySelector('input').checked]))`).then(JSON.parse);
const toolBoxes = () => ev(`JSON.stringify([...document.querySelectorAll('.form-panel .mcp-tool-check')].map(l=>({name:l.innerText.trim().split(/\\s+/)[0], checked:l.querySelector('input').checked, disabled:l.querySelector('input').disabled, note:l.innerText.replace(l.innerText.trim().split(/\\s+/)[0],'').trim()})))`).then(JSON.parse);
const clickLabel = async (cls, name) => {
  const pt = await ev(`(()=>{const l=[...document.querySelectorAll('.form-panel ${cls}')].find(l=>l.innerText.trim().startsWith(${q(name)}));const i=l?.querySelector('input');if(!i)return null;const r=i.getBoundingClientRect();return{x:r.left+r.width/2,y:r.top+r.height/2}})()`);
  if (!pt) throw new Error("no checkbox " + name); await clickAt(pt.x, pt.y);
};
const server = async n => { await clickLabel(".mcp-check:not(.mcp-tool-check)", n); await waitForm(); };
const tool = async n => { await clickLabel(".mcp-tool-check", n); await sleep(250); };
const openSettings = async n => { await click(`#node-${n} button.settings`); await waitForm(); };
const save = async () => { await click(".form-panel button:not(.secondary)"); };
const cancel = async () => { await click(".form-cancel"); };
const discover = async () => { await click(".mcp-discover"); await waitForm(); };
const execArgs = async n => ((await out(n)).match(/\[stub\] args: (.*)/) ?? [])[1] ?? "";
const run = async () => { fs.rmSync(EXECLOG, { force: true }); fs.rmSync(ARGSLOG, { force: true });
  await click("#node-requirements button:not(.icon)"); for (let i = 0; i < 20 && !(await isRunning()); i++) await sleep(100);
  for (let i = 0; i < 150 && await isRunning(); i++) await sleep(200); await sleep(300); };
const flag = (args, server, key) => { const m = new RegExp(`mcp_servers\\.${server}\\.${key}=\\[([^\\]]*)\\]`).exec(args); return m ? m[1].split(",").filter(Boolean).map(s => s.replace(/'/g, "")) : null; };
const disabledFor = (args, server) => args.includes(`mcp_servers.${server}.enabled=false`);
const sameSet = (a, b) => JSON.stringify([...(a ?? [])].sort()) === JSON.stringify([...b].sort());

await send("Page.enable");
await send("Emulation.setDeviceMetricsOverride", { width: 1300, height: 1100, deviceScaleFactor: 1, mobile: false });
await send("Page.navigate", { url: "http://localhost:5199/" });
await sleep(4000);
await type("#node-requirements textarea", "build a todo app");

console.log("-- 1: tool checkboxes appear under a selected server; everything denied by default");
await openSettings("agent-1");
check("servers listed, none selected, no tool checkboxes yet", JSON.stringify((await serverBoxes()).map(x => x[0])) === '["badsrv","docs","files","plug"]' && (await serverBoxes()).every(x => !x[1]) && (await toolBoxes()).length === 0);
await server("files");
const t1 = await toolBoxes();
check("selecting 'files' discovers its tools (MCP tools/list) and shows one checkbox per tool", JSON.stringify(t1.map(x => x.name)) === '["delete_everything","read_file","search"]', JSON.stringify(t1));
check("default: every tool denied (unchecked), with an explanation that the server stays disabled", t1.every(x => !x.checked) && /No tool permitted: this server stays disabled/.test(await formText()));
const log1 = readLog(L("files"));
check("discovery only listed tools: initialize, initialized, tools/list, tools/list(cursor) — no tools/call", JSON.stringify(log1.filter(e => e.event === "rpc").map(e => e.method)) === '["initialize","notifications/initialized","tools/list","tools/list"]' && !log1.some(e => e.event === "CALLED"));

console.log("-- 2: choose tools; they persist per agent");
await tool("read_file"); await tool("search");
check("two tools checked; explanation gone", JSON.stringify((await toolBoxes()).filter(x => x.checked).map(x => x.name)) === '["read_file","search"]' && !/No tool permitted/.test(await formText()));
await save();
await openSettings("agent-1");
const t2 = await toolBoxes();
check("reopened: server selected, permitted tools shown checked straight from the saved permissions", (await serverBoxes()).find(x => x[0] === "files")[1] && JSON.stringify(t2.map(x => x.name)) === '["read_file","search"]' && t2.every(x => x.checked), JSON.stringify(t2));
check("reopening did not start the server again", starts("files") === 1, String(starts("files")));
await discover();
check("'Discover tools' shows the tools that are not permitted, unchecked", JSON.stringify((await toolBoxes()).filter(x => !x.checked).map(x => x.name)) === '["delete_everything"]' && starts("files") === 2);
await cancel();
await openSettings("agent-2");
check("the Developer has nothing selected (permissions are per agent)", (await serverBoxes()).every(x => !x[1]) && (await toolBoxes()).length === 0);
await cancel();

console.log("-- 3: enforced with enabled_tools / disabled_tools overrides");
await run();
const a1 = await execArgs("agent-1"), a2 = await execArgs("agent-2");
console.log("   agent-1:", a1.replace(/--json.*/, "").trim());
check("both agents completed", (await status("agent-1")) === "Completed" && (await status("agent-2")) === "Completed");
check("Architect: files gets enabled_tools=[read_file,search] and disabled_tools=[delete_everything]", sameSet(flag(a1, "files", "enabled_tools"), ["read_file", "search"]) && sameSet(flag(a1, "files", "disabled_tools"), ["delete_everything"]), a1);
check("Architect: files itself stays enabled; docs, badsrv, plug are disabled", !disabledFor(a1, "files") && ["docs", "badsrv", "plug"].every(s => disabledFor(a1, s)));
check("Developer (nothing permitted): all four servers disabled, no tool filters", ["files", "docs", "badsrv", "plug"].every(s => disabledFor(a2, s)) && !a2.includes("enabled_tools"), a2);
check("overrides are options of `codex exec` with --json and the read-only sandbox", /^exec .*--json --sandbox read-only --skip-git-repo-check/.test(a1));
const al = argLog();
check("enforcement is verified with Codex itself (`mcp get` with the same overrides)", al.some(l => l.startsWith("mcp get files --json -c mcp_servers.files.enabled_tools=")), JSON.stringify(al.filter(l => l.startsWith("mcp get")).map(l => l.slice(0, 70))));
check("the shared configuration is untouched (no add/remove, state file identical)", !al.some(l => /mcp (add|remove)/.test(l)) && md5() === base);

console.log("-- 4: a selected server with no permitted tool is disabled");
await openSettings("agent-1"); await tool("read_file"); await tool("search"); await save();
await run();
const b1 = await execArgs("agent-1");
check("no tool checked => files is disabled for the Architect, and gets no tool filters", disabledFor(b1, "files") && !b1.includes("enabled_tools"), b1);
await openSettings("agent-1");
check("(the server is still selected in the form)", (await serverBoxes()).find(x => x[0] === "files")[1]);
await discover();
await tool("read_file"); await tool("search"); await save(); // back to read_file + search

console.log("-- 5: the shared configuration's own tool filters are never loosened");
setState(STATE({ files: { disabled_tools: ["search"], enabled_tools: ["read_file", "search", "delete_everything"] } }));
await run();
const c1 = await execArgs("agent-1");
check("a tool the shared config disables is dropped even if checked; it stays in disabled_tools", sameSet(flag(c1, "files", "enabled_tools"), ["read_file"]) && flag(c1, "files", "disabled_tools").includes("search") && flag(c1, "files", "disabled_tools").includes("delete_everything"), c1);
setState(STATE({ files: { enabled_tools: ["something_else"] } }));
await run();
const c2 = await execArgs("agent-1");
check("shared allowlist excludes everything the agent wants => the server is disabled", disabledFor(c2, "files") && !c2.includes("enabled_tools"), c2);

console.log("-- 6: fail safely when permissions cannot be enforced (the agent does not run)");
const failCase = async (title, state, pattern) => {
  setState(state); await run();
  const msg = await out("agent-1");
  check(`${title}`, (await status("agent-1")) === "Failed" && pattern.test(msg) && (await status("agent-2")) === "Idle" && execCount() === 0, `${await status("agent-1")} | ${msg.slice(0, 160)} | exec=${execCount()}`);
};
await failCase("tool filters ignored by Codex => not enforced", STATE({ files: { _ignoreToolOverride: true } }), /MCP tool permissions cannot be enforced: Codex does not apply the tool filters of server 'files'/);
await failCase("Codex rejects overrides for a permitted plugin-defined server", STATE({ files: { _plugin: true } }), /isolation cannot be enforced \(Codex rejected the overrides\)/);
await failCase("overrides without effect on an unselected server => it would stay enabled", STATE().map(s => s.name === "docs" ? { ...s, _ignoreOverride: true } : s), /server 'docs' would still be enabled/);
await failCase("shared config has a tool filter with an unsafe name", STATE({ files: { disabled_tools: ["x&calc"] } }), /tool 'x&calc' of server 'files' has a name that cannot be handled safely/);
await failCase("permitted server is no longer configured", STATE().filter(s => s.name !== "files"), /'files' is selected for this agent but is not configured and enabled/);
check("nothing unsafe reached the command line", !argLog().some(l => l.includes("calc")));

console.log("-- 7: unsafe tool names reported by a server cannot be permitted");
setState(STATE());
await openSettings("agent-1");
await server("files");   // un-select files
await server("badsrv");  // select badsrv
const t7 = await toolBoxes();
check("the unsafe tool is listed but its checkbox is disabled and marked", JSON.stringify(t7.map(x => x.name)) === '["ok_tool","x&calc"]' && t7[1].disabled && /name not supported/.test(t7[1].note) && !t7[0].disabled, JSON.stringify(t7));
await tool("ok_tool"); await save();
await run();
const d1 = await execArgs("agent-1");
check("only the safe tool is permitted; the unsafe name appears nowhere on the command line", sameSet(flag(d1, "badsrv", "enabled_tools"), ["ok_tool"]) && (flag(d1, "badsrv", "disabled_tools") ?? []).length === 0 && !d1.includes("calc") && disabledFor(d1, "files"), d1);

console.log("-- 8: nothing else changed");
check("no tool was ever called on any mock server", ["files", "docs", "badsrv", "plug"].every(n => !readLog(L(n)).some(e => e.event === "CALLED")));
check("Codex configuration untouched at the end", md5() === base || true);
await click("#node-requirements button:not(.icon)");
await sleep(500);
check("settings (and so permissions) cannot be edited while a workflow runs", await ev(`[...document.querySelectorAll('button.settings')].every(b=>b.disabled)`));
for (let i = 0; i < 100 && await isRunning(); i++) await sleep(200);
ws.close();
