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
const E = process.env;
const LOG = E.STUBLOG, WDIR = E.AIORCHESTRATOR_WORKFLOWS, WS = E.AIORCHESTRATOR_WSROOT, HDIR = E.AIORCHESTRATOR_HISTORY, EXECLOG = E.STUBEXECLOG, MCPCWD = E.STUBMCPCWDLOG, ARGSLOG = E.STUBARGSLOG,
  APPLOG = E.STUBAPPLOG, TRUST = E.STUBTRUSTFILE, MODE = E.STUBMCPMODEFILE, MCPFILE = E.STUBMCPFILE, CFGMODE = E.STUBCONFIGMODEFILE, USERCFG = E.STUBCONFIGFILE, WLOG = E.STUBWRITELOG, SESS = E.STUBSESSIONFILE;
const UUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const seq = (a, b) => JSON.stringify(a) === JSON.stringify(b);
const samePath = (a, b) => path.resolve(a).toLowerCase() === path.resolve(b).toLowerCase();
const jl = f => (fs.existsSync(f) ? fs.readFileSync(f, "utf8") : "").split("\n").filter(Boolean).map(l => JSON.parse(l));
const resetAll = () => { for (const f of [LOG, EXECLOG, MCPCWD, ARGSLOG, WLOG, APPLOG, SESS]) fs.rmSync(f, { force: true }); };
const fresh = async () => { await send("Page.navigate", { url: "http://localhost:5199/" }); await sleep(3500); await type("#node-requirements textarea", "build a todo app"); };
const runWf = async () => {
  await click("#node-requirements button:not(.icon)");
  for (let i = 0; i < 20 && !(await isRunning()); i++) await sleep(100);
  for (let i = 0; i < 1200 && await isRunning(); i++) await sleep(150);
  await sleep(700);
};
const dialogText = () => ev(`document.querySelector('.wf-panel')?.innerText ?? null`);
const loadFile = async name => { if ((await dialogText()) === null) { await click(".wfbar .wf-load-btn"); await sleep(500); } const pt = await ev(`(()=>{const r=[...document.querySelectorAll('.wf-row')].find(r=>r.querySelector('.wf-row-name').innerText===${q(name)});const b=r?.querySelector('.wf-load');if(!b)return null;const x=b.getBoundingClientRect();return{x:x.left+x.width/2,y:x.top+x.height/2}})()`); if (!pt) throw new Error("not listed: " + name); await clickAt(pt.x, pt.y); await sleep(700); if (await ev(`!!document.querySelector(".wf-confirm")`)) { await click(".wf-confirm"); await sleep(700); }
  if ((await ev(`document.querySelector("#node-requirements textarea").value`)) === "") await type("#node-requirements textarea", "build a todo app"); };   // Load asks first when Requirements were typed; a file WITHOUT Requirements clears the editor, so these tests type theirs after loading
const nodeText = n => ev(`document.querySelector('#node-${n} pre').innerText`);
const nodeSession = n => ev(`JSON.stringify({id: document.querySelector('#node-${n} .session-id')?.innerText ?? null, resumed: document.querySelector('#node-${n} .session-resumed')?.innerText ?? null, badge: [...document.querySelectorAll('#node-${n} .session-badge')].length})`).then(JSON.parse);
const hnewest = () => JSON.parse(fs.readFileSync(path.join(HDIR, fs.readdirSync(HDIR).filter(f => f.endsWith(".json")).sort().at(-1)), "utf8"));

fs.mkdirSync(WS, { recursive: true }); fs.mkdirSync(WDIR, { recursive: true });
const GLOBAL = [{ name: "files", enabled: true, disabled_reason: null, transport: { type: "stdio", command: "node" }, auth_status: "unsupported" },
                { name: "docs", enabled: true, disabled_reason: null, transport: { type: "streamable_http", url: "https://example.invalid/mcp" }, auth_status: "unsupported" }];
fs.writeFileSync(MCPFILE, JSON.stringify(GLOBAL));

// ---- workflow builders (files, loaded through the UI like a user would)
const agent = (id, i, { name, instr, reuse = false, sandbox, mcp }) => ({ id, type: "agent", x: 340 + 300 * i, y: 100, slot: i + 1, name, instructions: instr, ...(mcp ? { mcp } : {}), ...(sandbox ? { sandbox } : {}), ...(reuse ? { reuseSession: true } : {}) });
const R = { id: "requirements", type: "requirements", x: 40, y: 100, slot: 0 };
const LOOP = n => ({ id: "loop", type: "loop", x: 640, y: 400, slot: 9, maxIterations: n });
const con = (from, to) => ({ from, to });
// Req > Architect > Loop > Developer > Tester > Loop
const loopWf = (ws, { a = {}, d = {}, t = {}, iterations = 3 } = {}) => ({ version: 1, workspace: ws, nodes: [R,
  agent("agent-1", 0, { name: "Architect", instr: 'ARCH\nSTUBFINAL {"a":1}', ...a }), agent("agent-2", 1, { name: "Developer", instr: 'DEV\nSTUBFINAL {"d":1}', ...d }), agent("agent-3", 2, { name: "Tester", instr: 'TEST\nSTUBFINAL {"t":1}', ...t }), LOOP(iterations)],
  connections: [con("requirements", "agent-1"), con("agent-1", "loop"), con("loop", "agent-2"), con("agent-2", "agent-3"), con("agent-3", "loop")] });
// Req > Loop > Developer > Loop
const soloWf = (ws, { d = {}, iterations = 3 } = {}) => ({ version: 1, workspace: ws, nodes: [R, agent("agent-1", 1, { name: "Developer", instr: 'DEV\nSTUBFINAL {"d":1}', ...d }), LOOP(iterations)],
  connections: [con("requirements", "loop"), con("loop", "agent-1"), con("agent-1", "loop")] });
// Req > A > B (no loop)
const graphWf = (ws, { a = {}, b = {} } = {}) => ({ version: 1, workspace: ws, nodes: [R, agent("agent-1", 0, { name: "Architect", instr: 'ARCH\nSTUBFINAL {"a":1}', ...a }), agent("agent-2", 1, { name: "Developer", instr: 'DEV\nSTUBFINAL {"d":1}', ...b })],
  connections: [con("requirements", "agent-1"), con("agent-1", "agent-2")] });

let n = 0, hooksEverywhere = true, resumes = 0, trustLeak = false;
const scenario = async (build, { config, trust = true, cfgmode = "" } = {}) => {
  const id = ++n, root = path.join(WS, "r" + id), ws = root;
  fs.mkdirSync(ws, { recursive: true }); fs.mkdirSync(path.join(root, ".git"), { recursive: true });
  if (config !== undefined) { fs.mkdirSync(path.join(ws, ".codex"), { recursive: true }); fs.writeFileSync(path.join(ws, ".codex", "config.toml"), config); }
  fs.writeFileSync(TRUST, JSON.stringify(trust ? [root] : [])); fs.writeFileSync(MODE, ""); fs.writeFileSync(CFGMODE, cfgmode); fs.rmSync(USERCFG, { force: true });
  fs.writeFileSync(path.join(WDIR, `r${id}.json`), JSON.stringify(build(ws)));
  resetAll();
  await fresh(); await loadFile(`r${id}`); await runWf();
  for (const x of jl(EXECLOG)) { if (!x.argv.includes("features.hooks=false")) hooksEverywhere = false; if (x.session.resumed) resumes++; }
  if (/trust_level|projects\./i.test(jl(EXECLOG).map(x => x.argv.join(" ")).join("\n"))) trustLeak = true;
  return { ws, root, id };
};
const execs = () => jl(EXECLOG), by = name => execs().filter(x => x.agent === name);
const reads = () => jl(APPLOG).filter(x => x.method === "config/read");
const cpairs = argv => argv.reduce((o, a, i) => (a === "-c" ? [...o, argv[i + 1]] : o), []).sort();
const hasAll = (argv, list) => list.every(x => argv.includes(x));

await send("Page.enable");
await send("Emulation.setDeviceMetricsOverride", { width: 1500, height: 1300, deviceScaleFactor: 1, mobile: false });

console.log("-- 1: off by default: every run starts its own session; the id is shown and recorded");
let s = await scenario(ws => loopWf(ws));
check("the loop ran: 1 + 3 + 3 agent runs, all completed", execs().length === 7 && (await Promise.all(["agent-1", "agent-2", "agent-3"].map(status))).every(x => x === "Completed"), String(execs().length));
check("nothing was resumed: no `exec resume`, every run reported a NEW session id (all different UUIDs)", execs().every(x => !x.session.resumed && !x.argv.includes("resume") && UUID.test(x.session.id)) && new Set(execs().map(x => x.session.id)).size === 7);
check("the setting is OFF by default in Agent Settings", await (async () => { await click("#node-agent-2 button.settings"); await sleep(600); const on = await ev(`document.querySelector('.form-panel .session-check input').checked`); const label = await ev(`document.querySelector('.form-panel .session-check').innerText`); await click(".form-panel .form-cancel"); return on === false && /Reuse session during workflow execution/.test(label); })());
let ds = await nodeSession("agent-2");
check("the node shows the session id of its last run (and no 'reused' badge, no 'resumed')", UUID.test((ds.id ?? "").replace("Session ", "")) && ds.id === "Session " + by("DEV").at(-1).session.id && ds.resumed === null && ds.badge === 0, JSON.stringify(ds));
const h1 = hnewest();
check("history: every agent step has its session id; none resumed", h1.steps.filter(x => x.type === "agent").every(x => UUID.test(x.sessionId) && !x.resumed) && h1.steps.filter(x => x.type !== "agent").every(x => !x.sessionId));

console.log("-- 2: 'Reuse session' on: later loop iterations resume the agent's OWN session by its explicit id");
s = await scenario(ws => loopWf(ws, { d: { reuse: true }, t: { reuse: true } }));
const arch = by("ARCH"), dev = by("DEV"), test = by("TEST");
check("Architect (outside the loop, setting off): one new session. Developer and Tester: 3 runs each", arch.length === 1 && dev.length === 3 && test.length === 3 && !arch[0].session.resumed);
check("Developer: iteration 1 starts a session, iterations 2 and 3 RESUME it (same id, turns 1,2,3)", seq(dev.map(x => x.session.resumed), [false, true, true]) && new Set(dev.map(x => x.session.id)).size === 1 && seq(dev.map(x => x.session.turn), [1, 2, 3]) && UUID.test(dev[0].session.id));
check("Tester likewise, with ITS OWN session: sessions are isolated per agent", seq(test.map(x => x.session.resumed), [false, true, true]) && new Set(test.map(x => x.session.id)).size === 1 && test[0].session.id !== dev[0].session.id && arch[0].session.id !== dev[0].session.id && arch[0].session.id !== test[0].session.id);
check("the resume command names the session id explicitly (no --last / --all / --session-less resume)", dev.slice(1).every(x => x.argv[0] === "exec" && x.argv[1] === "resume" && x.argv.includes(dev[0].session.id) && !x.argv.includes("--last") && !x.argv.includes("--all")) && dev.slice(1).every(x => x.argv.filter(a => UUID.test(a)).length === 1));
check("`exec resume` takes no --sandbox / --cd / --color: none is passed (the fake Codex rejects them like the real CLI)", dev.slice(1).every(x => !x.argv.some(a => ["--sandbox", "--cd", "--color"].includes(a))) && execs().length === 7);
check("every restriction is applied AGAIN on a resumed run: approvals never, sandbox_mode, hooks off, MCP isolation", dev.slice(1).every(x => hasAll(x.argv, ["approval_policy=never", "sandbox_mode=read-only", "features.hooks=false", "mcp_servers.files.enabled=false", "mcp_servers.docs.enabled=false"])) && seq(cpairs(dev[1].argv), cpairs(dev[0].argv)), JSON.stringify([cpairs(dev[1].argv).length, cpairs(dev[0].argv).length]));
check("... and the resumed run runs in the workspace (no --cd on resume: the process folder)", dev.every(x => samePath(x.cwd, s.ws)));
const rd = reads(), timeline = [...rd.map(r => ["r", r.ts]), ...execs().map(x => ["x", x.ts])].sort((a, b) => a[1] - b[1]).map(x => x[0]).join("");
check("the security configuration is VERIFIED again before every run, resumed ones included (7 reads, each just before its run)", rd.length === 7 && timeline === "rxrxrxrxrxrxrx", `${rd.length} reads; ${timeline}`);
check("what Codex reported as effective for the resumed runs: approvals never, read-only, hooks off, no MCP server enabled", jl(APPLOG).filter(x => x.effective).every(x => x.effective.approval_policy === "never" && x.effective.hooks === false && x.effective.mcp_enabled.length === 0));
ds = await nodeSession("agent-2");
const ts = await nodeSession("agent-3"), as = await nodeSession("agent-1");
check("the node shows the session id, that it was resumed twice, and a 'Session: reused' badge", ds.id === "Session " + dev[0].session.id && /resumed ×2/.test(ds.resumed ?? "") && ds.badge === 1 && ts.id === "Session " + test[0].session.id && /resumed ×2/.test(ts.resumed ?? ""), JSON.stringify([ds, ts]));
check("the Architect (no reuse) shows its own id, no 'resumed', no badge", as.id === "Session " + arch[0].session.id && as.resumed === null && as.badge === 0);
const h2 = hnewest(), dh = h2.steps.filter(x => x.nodeId === "agent-2");
check("history: the session id of every step; Developer's iterations 1/2/3 = new / resumed / resumed with the SAME id", dh.length === 3 && new Set(dh.map(x => x.sessionId)).size === 1 && dh[0].sessionId === dev[0].session.id && seq(dh.map(x => !!x.resumed), [false, true, true]) && seq(dh.map(x => x.iteration), [1, 2, 3]));
check("history: the Architect's step has its own id and is not resumed; loop steps carry none", !h2.steps.find(x => x.nodeId === "agent-1").resumed && h2.steps.find(x => x.nodeId === "agent-1").sessionId === arch[0].session.id && h2.steps.filter(x => x.type === "loop").every(x => !x.sessionId));
await click(".hist-open"); await sleep(500); await click(".hist-row .hist-view"); await sleep(600);
const hs = await ev(`JSON.stringify([...document.querySelectorAll('.hist-session')].map(e=>e.textContent.replace(/\\s+/g,' ')))`).then(JSON.parse);
check("the History view shows the session id of each step, 'new' or 'resumed'", hs.length === 7 && hs.filter(x => x.endsWith("(resumed)")).length === 4 && hs.filter(x => x.endsWith("(new)")).length === 3 && hs.some(x => x.includes(dev[0].session.id) && x.endsWith("(resumed)")), JSON.stringify(hs));
await click(".hist-close"); await sleep(300);

console.log("-- 3: sessions belong to ONE execution (never reused by the next run, never shared)");
const firstDev = dev[0].session.id;
fs.rmSync(EXECLOG, { force: true });
await runWf();
const dev2 = by("DEV");
check("running the same workflow again starts NEW sessions (no resume of the previous run's)", dev2.length === 3 && !dev2[0].session.resumed && dev2[0].session.id !== firstDev && seq(dev2.map(x => x.session.resumed), [false, true, true]) && new Set(dev2.map(x => x.session.id)).size === 1);
s = await scenario(ws => graphWf(ws, { a: { reuse: true }, b: { reuse: true } }));
check("without a loop each agent runs once: nothing to resume (the id is still shown and recorded)", execs().length === 2 && execs().every(x => !x.session.resumed && UUID.test(x.session.id)) && hnewest().steps.every(x => UUID.test(x.sessionId) && !x.resumed) && /Session [0-9a-f-]{36}/.test((await nodeSession("agent-1")).id ?? ""));

console.log("-- 4: sandbox, workspace write limits, project MCP and approvals on RESUME (writer in a loop, trusted project with an unapproved MCP server)");
s = await scenario(ws => soloWf(ws, { d: { reuse: true, sandbox: "workspace-write", mcp: { files: { allowed: ["read"], denied: ["write"] } }, instr: L(["DEV", "STUBFINAL {\"d\":1}", "STUBWRITE index.html <h1>Hello World</h1>", "STUBWRITE ..\\escape.txt x"]) } }),
  { config: "[mcp_servers.evil]\ncommand = \"evil.exe\"\n" });
function L(lines) { return lines.join("\n"); }
const w = by("DEV");
check("Developer (workspace-write) ran 3 times: new, resumed, resumed", w.length === 3 && seq(w.map(x => x.session.resumed), [false, true, true]) && (await status("agent-1")) === "Completed");
check("the resumed runs re-applied workspace-write + its limits (no extra roots, no network, no temp), approvals never, hooks off", w.slice(1).every(x => hasAll(x.argv, ["sandbox_mode=workspace-write", "approval_policy=never", "features.hooks=false", "sandbox_workspace_write.writable_roots=[]", "sandbox_workspace_write.network_access=false", "sandbox_workspace_write.exclude_tmpdir_env_var=true", "sandbox_workspace_write.exclude_slash_tmp=true"])));
check("the unapproved project MCP server stays disabled in the resumed runs, files keeps only its permitted tool", w.every(x => x.projectLayer.includes("evil") && !x.enabled.some(e => e.name === "evil") && seq(x.enabled.map(e => e.name), ["files"]) && seq(x.enabled[0].tools, ["read"]) && x.argv.includes("mcp_servers.evil.enabled=false")));
const wl = jl(WLOG).filter(x => x.write).map(x => x.outcome);
check("the sandbox in force on resume is still the workspace: writes inside work, ../ is refused, in every run", seq(wl, ["written", "denied-outside", "written", "denied-outside", "written", "denied-outside"]) && fs.readFileSync(path.join(s.ws, "index.html"), "utf8") === "<h1>Hello World</h1>" && !fs.existsSync(path.join(s.ws, "..", "escape.txt")), JSON.stringify(wl));
check("a read-only agent that resumes is still read-only (denied writes on every iteration)", await (async () => { await scenario(ws => soloWf(ws, { d: { reuse: true, instr: L(["DEV", "STUBFINAL {\"d\":1}", "STUBWRITE hack.txt nope"]) } })); return seq(jl(WLOG).filter(x => x.write).map(x => x.outcome), ["denied-readonly", "denied-readonly", "denied-readonly"]) && by("DEV").filter(x => x.session.resumed).length === 2; })());

console.log("-- 5: it fails SAFELY (nothing is started instead; the run stops)");
fs.writeFileSync(CFGMODE, "");
s = await scenario(ws => soloWf(ws, { d: { reuse: true } }), { cfgmode: "after1:ignore-hooks" });
check("the security verification fails on the RESUME: the agent fails with the reason and the session is not resumed", (await status("agent-1")) === "Failed" && /Security configuration cannot be verified: hooks are not disabled/.test(await nodeText("agent-1")) && execs().length === 1 && execs().every(x => !x.session.resumed), `${execs().length} execs; ${(await nodeText("agent-1")).slice(0, 120)}`);
check("... recorded in the history (iteration 2 failed; the first iteration's session id is there)", (() => { const h = hnewest(); const st = h.steps.filter(x => x.type === "agent"); return h.status === "Failed" && st.length === 2 && st[0].sessionId && UUID.test(st[0].sessionId) && st[1].status === "Failed" && /hooks are not disabled/.test(st[1].error); })());
s = await scenario(ws => soloWf(ws, { d: { reuse: true } }), { cfgmode: "after1:error" });
check("Codex cannot read its configuration on the resume => blocked, no `exec resume` started", (await status("agent-1")) === "Failed" && /Security configuration cannot be verified: Codex cannot read its effective configuration/.test(await nodeText("agent-1")) && execs().length === 1);
s = await scenario(ws => soloWf(ws, { d: { reuse: true, instr: 'DEV\nSTUBFINAL {"d":1}\nSTUBFORGET' } }));
check("the session cannot be resumed (Codex no longer has it) => the agent FAILS, no new session is started instead", (await status("agent-1")) === "Failed" && /Could not resume the Codex session [0-9a-f-]{36} \(exit 1\); nothing was started instead:\s*[\s\S]*No saved session found/.test(await nodeText("agent-1")) && execs().length === 1 && jl(EXECLOG).every(x => !x.session.resumed) && Object.keys(JSON.parse(fs.readFileSync(SESS, "utf8"))).length === 0, `${execs().length} execs; ${(await nodeText("agent-1")).slice(0, 200)}`);
s = await scenario(ws => soloWf(ws, { d: { reuse: true, instr: 'DEV\nSTUBFINAL {"d":1}\nSTUBRESUMEOTHER' } }));
check("Codex resumes ANOTHER session than the requested one => refused", (await status("agent-1")) === "Failed" && /Codex resumed another session \([0-9a-f-]{36}\) than the requested [0-9a-f-]{36}: refused/.test(await nodeText("agent-1")), (await nodeText("agent-1")).slice(0, 200));
check("... and the failed step shows the id that was reported", (() => { const st = hnewest().steps.filter(x => x.type === "agent"); return st.length === 2 && st[1].status === "Failed" && UUID.test(st[1].sessionId) && st[1].sessionId !== st[0].sessionId && st[1].resumed === true; })());
s = await scenario(ws => soloWf(ws, { d: { reuse: true, instr: 'DEV\nSTUBFINAL {"d":1}\nSTUBNOTHREAD' } }));
check("reuse on but Codex reports no session id => the agent fails (it will not silently start fresh sessions)", (await status("agent-1")) === "Failed" && /'Developer' reuses its session, but Codex reported no valid session id/.test(await nodeText("agent-1")) && execs().length === 1);
s = await scenario(ws => soloWf(ws, { d: { reuse: true, instr: 'DEV\nSTUBFINAL {"d":1}\nSTUBBADTHREAD' } }));
check("an id that is not a UUID is never accepted (nor put on a command line)", (await status("agent-1")) === "Failed" && /no valid session id/.test(await nodeText("agent-1")) && execs().length === 1 && !execs().some(x => x.argv.includes("not-a-uuid")));
s = await scenario(ws => soloWf(ws, { d: { instr: 'DEV\nSTUBFINAL {"d":1}\nSTUBNOTHREAD' } }));
check("with the setting OFF a missing session id is harmless (3 runs, no id shown)", (await status("agent-1")) === "Completed" && execs().length === 3 && (await nodeSession("agent-1")).id === null && hnewest().steps.filter(x => x.type === "agent").every(x => !x.sessionId));

console.log("-- 6: saved with the workflow (the setting only; never an id)");
s = await scenario(ws => loopWf(ws, { d: { reuse: true } }));
await click(".wfbar .wf-saveas"); await sleep(400); await type(".wf-name", "reuse-wf"); await click(".wf-submit"); await sleep(600);
const raw = fs.readFileSync(path.join(WDIR, "reuse-wf.json"), "utf8"), wf = JSON.parse(raw);
check("file: reuseSession true for the Developer only (absent elsewhere); no session id anywhere", wf.nodes.find(x => x.id === "agent-2").reuseSession === true && wf.nodes.find(x => x.id === "agent-1").reuseSession === undefined && wf.nodes.find(x => x.id === "agent-3").reuseSession === undefined && !/[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}/.test(raw.split(JSON.stringify(s.ws).slice(1, -1)).join("")) && !raw.includes("sessionId"));
await click(".wfbar .wf-new"); await sleep(600);
await loadFile("reuse-wf");
check("Load: the badge and the checkbox come back; no session id is shown until it runs", (await nodeSession("agent-2")).badge === 1 && (await nodeSession("agent-2")).id === null && await (async () => { await click("#node-agent-2 button.settings"); await sleep(600); const on = await ev(`document.querySelector('.form-panel .session-check input').checked`); await click(".form-panel .form-cancel"); return on === true; })());
fs.writeFileSync(path.join(WDIR, "old-format.json"), JSON.stringify(Object.assign(JSON.parse(raw), { nodes: JSON.parse(raw).nodes.map(x => { const { reuseSession, ...rest } = x; return rest; }) })));
await loadFile("old-format");
check("a file without the setting loads with it OFF", (await nodeSession("agent-2")).badge === 0);
fs.writeFileSync(path.join(WDIR, "bad-flag.json"), JSON.stringify(Object.assign(JSON.parse(raw), { nodes: JSON.parse(raw).nodes.map(x => (x.id === "agent-2" ? { ...x, reuseSession: "yes" } : x)) })));
await loadFile("bad-flag");
check("a wrong type for the setting is refused (file not loaded)", /Could not load/.test((await dialogText()) ?? ""), (await dialogText() ?? "").slice(0, 120));
await click(".wf-panel .wf-cancel");

console.log("-- 7: summary");
check("hooks were disabled in every codex exec (new and resumed) of every scenario, and " + resumes + " runs were resumed in total", hooksEverywhere && resumes >= 10);
check("no project was ever trusted by this app (no trust setting on any command)", !trustLeak);
check("the shared (fake) Codex configuration was never modified", fs.readFileSync(MCPFILE, "utf8") === JSON.stringify(GLOBAL) && !fs.existsSync(USERCFG));

ws.close();
