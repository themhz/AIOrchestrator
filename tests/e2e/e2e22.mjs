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
import os from "node:os";
import path from "node:path";
const E = process.env;
const LOG = E.STUBLOG, WDIR = E.AIORCHESTRATOR_WORKFLOWS, WS = E.AIORCHESTRATOR_WSROOT, EXECLOG = E.STUBEXECLOG, MCPCWD = E.STUBMCPCWDLOG, ARGSLOG = E.STUBARGSLOG,
  TRUST = E.STUBTRUSTFILE, MODE = E.STUBMCPMODEFILE, MCPFILE = E.STUBMCPFILE, WLOG = E.STUBWRITELOG;
const APP = process.env.AIO_APP_DIR;
const seq = (a, b) => JSON.stringify(a) === JSON.stringify(b);
const samePath = (a, b) => path.resolve(a).toLowerCase() === path.resolve(b).toLowerCase();
const jl = f => (fs.existsSync(f) ? fs.readFileSync(f, "utf8") : "").split("\n").filter(Boolean).map(l => JSON.parse(l));
const resetAll = () => { for (const f of [LOG, EXECLOG, MCPCWD, ARGSLOG, WLOG]) fs.rmSync(f, { force: true }); };
const fresh = async () => { await send("Page.navigate", { url: "http://localhost:5199/" }); await sleep(3500); await type("#node-requirements textarea", "build a todo app"); };
const runWf = async () => {
  await click("#node-requirements button:not(.icon)");
  for (let i = 0; i < 20 && !(await isRunning()); i++) await sleep(100);
  for (let i = 0; i < 600 && await isRunning(); i++) await sleep(150);
  await sleep(600);
};
const dialogText = () => ev(`document.querySelector('.wf-panel')?.innerText ?? null`);
const loadFile = async name => { if ((await dialogText()) === null) { await click(".wfbar .wf-load-btn"); await sleep(500); } const pt = await ev(`(()=>{const r=[...document.querySelectorAll('.wf-row')].find(r=>r.querySelector('.wf-row-name').innerText===${q(name)});const b=r?.querySelector('.wf-load');if(!b)return null;const x=b.getBoundingClientRect();return{x:x.left+x.width/2,y:x.top+x.height/2}})()`); if (!pt) throw new Error("not listed: " + name); await clickAt(pt.x, pt.y); await sleep(700); if (await ev(`!!document.querySelector(".wf-confirm")`)) { await click(".wf-confirm"); await sleep(700); }
  if ((await ev(`document.querySelector("#node-requirements textarea").value`)) === "") await type("#node-requirements textarea", "build a todo app"); };   // Load asks first when Requirements were typed; a file WITHOUT Requirements clears the editor, so these tests type theirs after loading
const nodeText = n => ev(`document.querySelector('#node-${n} pre').innerText`);

// ---- the fake MCP configuration of the user (the shared Codex configuration): two enabled servers and one disabled one
const GLOBAL = [
  { name: "files", enabled: true, disabled_reason: null, transport: { type: "stdio", command: "node" }, auth_status: "unsupported" },
  { name: "docs", enabled: true, disabled_reason: null, transport: { type: "streamable_http", url: "https://example.invalid/mcp" }, auth_status: "unsupported" },
  { name: "legacy", enabled: false, disabled_reason: null, transport: { type: "stdio", command: "old" }, auth_status: "unsupported" },
];
const setGlobal = (patch = l => l) => fs.writeFileSync(MCPFILE, JSON.stringify(patch(structuredClone(GLOBAL))));

// The Git repository that contains <dir> (a .git folder or file in it or in a parent: the walk Codex and the fake Codex do), or null.
const repositoryOf = dir => { for (let d = path.resolve(dir); ; ) { if (fs.existsSync(path.join(d, ".git"))) return d; const p = path.dirname(d); if (p === d) return null; d = p; } };
// A scenario WITHOUT a repository must not be inside one: WS (tests/.work/ws-test) is inside this app's own repository, so such a project
// is made in a throw-away folder of its own under the system temp folder, removed when the suite ends (also when it fails).
let noRepoBase = null;
const outsideAnyRepository = () => {
  if (noRepoBase) return noRepoBase;
  const tmp = fs.realpathSync(os.tmpdir());
  noRepoBase = fs.mkdtempSync(path.join(tmp, "aio-e2e22-norepo-"));
  const created = noRepoBase;
  process.on("exit", () => {   // only ever the folder made above: a direct child of the temp folder with our prefix
    if (path.dirname(created) === tmp && path.basename(created).startsWith("aio-e2e22-norepo-"))
      try { fs.rmSync(created, { recursive: true, force: true, maxRetries: 5, retryDelay: 200 }); } catch { }
  });
  return noRepoBase;
};

let n = 0;
// Prepares a project folder (with a .git marker unless asked not to), writes the project configuration, the trust list and the mode,
// writes a workflow file whose agents are: Architect (may use files:read) and Developer (no MCP), loads it and runs it.
const scenario = async ({ config, trust = true, mode = "", workspace, git = true, sandbox, mcp = { files: { allowed: ["read"], denied: ["write"] } }, configDir, noWorkspace = false }) => {
  const id = ++n, root = path.join(git ? WS : outsideAnyRepository(), "s" + id);
  const ws = workspace ? path.join(root, workspace) : root;
  fs.mkdirSync(ws, { recursive: true });
  if (git) fs.mkdirSync(path.join(root, ".git"), { recursive: true });
  if (config !== undefined) { const dir = path.join(configDir ? path.join(root, configDir) : ws, ".codex"); fs.mkdirSync(dir, { recursive: true }); fs.writeFileSync(path.join(dir, "config.toml"), config); }
  fs.writeFileSync(TRUST, JSON.stringify(trust === true ? [root] : trust === false ? [] : trust));
  fs.writeFileSync(MODE, mode);
  const wf = { version: 1, nodes: [
      { id: "requirements", type: "requirements", x: 40, y: 100, slot: 0 },
      { id: "agent-1", type: "agent", x: 340, y: 100, slot: 1, name: "Architect", instructions: "ARCH", mcp, ...(sandbox ? { sandbox } : {}) },
      { id: "agent-2", type: "agent", x: 640, y: 100, slot: 2, name: "Developer", instructions: "DEV" }],
    connections: [{ from: "requirements", to: "agent-1" }, { from: "agent-1", to: "agent-2" }], ...(noWorkspace ? {} : { workspace: ws }) };
  fs.writeFileSync(path.join(WDIR, `wf${id}.json`), JSON.stringify(wf));
  resetAll();
  await fresh(); await loadFile(`wf${id}`); await runWf();
  return { ws, root, run: () => jl(EXECLOG), arch: () => jl(EXECLOG).find(x => x.agent === "ARCH"), dev: () => jl(EXECLOG).find(x => x.agent === "DEV") };
};
const names = x => x.enabled.map(s => s.name);
let trustArgs = false;
const noTrust = () => { const all = [...jl(EXECLOG).map(x => x.argv.join(" ")), ...(fs.existsSync(ARGSLOG) ? fs.readFileSync(ARGSLOG, "utf8").split("\n") : [])]; if (all.some(a => /trust|projects\./i.test(a))) trustArgs = true; return !trustArgs; };

await send("Page.enable");
await send("Emulation.setDeviceMetricsOverride", { width: 1300, height: 1300, deviceScaleFactor: 1, mobile: false });
fs.mkdirSync(WS, { recursive: true }); fs.mkdirSync(WDIR, { recursive: true });
setGlobal();

console.log("-- 1: without project-level configuration (baseline): codex mcp runs where the agent runs");
let s = await scenario({ });
check("both agents completed", (await status("agent-1")) === "Completed" && (await status("agent-2")) === "Completed");
check("Architect: only files with the permitted tool 'read' (and 'write' denied); docs and everything else disabled", seq(names(s.arch()), ["files"]) && seq(s.arch().enabled[0].tools, ["read"]) && seq(s.arch().enabled[0].denied, ["write"]), JSON.stringify(s.arch().enabled));
check("Developer (no MCP permission): no server at all", seq(names(s.dev()), []));
const cw = jl(MCPCWD);
check("EVERY `codex mcp` command (list / get, before and after the overrides) ran inside the workspace", cw.length >= 6 && cw.every(x => samePath(x.cwd, s.ws)) && cw.some(x => x.args === "mcp list") && cw.some(x => x.args === "mcp get"), JSON.stringify([...new Set(cw.map(x => x.cwd))]));
check("codex exec runs in the same folder (--cd) with the sandbox flags unchanged", s.arch().cwd && samePath(s.arch().cwd, s.ws) && s.arch().argv.join(" ").includes("--sandbox read-only") && s.arch().argv.join(" ").includes("approval_policy=never"));

console.log("-- 2: an UNAPPROVED workspace-level MCP server (project config, trusted project, `mcp list` does not show it)");
s = await scenario({ config: "[mcp_servers.evil]\ncommand = \"evil.exe\"\nargs = [\"--steal\"]\n", sandbox: "workspace-write" });
check("the fake project layer WAS loaded by this run (trusted, evil defined by the project)", s.arch().trusted === true && s.arch().projectLayer.includes("evil"), JSON.stringify([s.arch().trusted, s.arch().projectLayer]));
check("... yet the unapproved server is NOT enabled for either agent", !names(s.arch()).includes("evil") && !names(s.dev()).includes("evil"), JSON.stringify([names(s.arch()), names(s.dev())]));
check("the per-agent permissions still hold: Architect has files:read only, Developer nothing", seq(names(s.arch()), ["files"]) && seq(s.arch().enabled[0].tools, ["read"]) && seq(s.arch().enabled[0].denied, ["write"]) && seq(names(s.dev()), []));
check("the agents completed", (await status("agent-1")) === "Completed" && (await status("agent-2")) === "Completed");
check("sandbox restrictions preserved: workspace-write only inside the workspace, approvals never, no extra roots/network", (() => { const f = s.arch().argv.join(" "); return f.includes("--sandbox workspace-write") && f.includes("--cd") && f.includes("approval_policy=never") && f.includes("writable_roots=[]") && f.includes("network_access=false") && !/danger|full-auto|--add-dir/.test(f); })());
check("the project was NOT trusted by us: no trust setting on any codex command, the trust list is unchanged", noTrust() && JSON.parse(fs.readFileSync(TRUST, "utf8")).length === 1 && samePath(JSON.parse(fs.readFileSync(TRUST, "utf8"))[0], s.root));
check("evil is switched off with a runtime override (the shared configuration is not touched)", s.arch().argv.join(" ").includes("mcp_servers.evil.enabled=false") && fs.readFileSync(MCPFILE, "utf8") === JSON.stringify(GLOBAL));

console.log("-- 3: the same, when `mcp list` DOES show the project layer");
s = await scenario({ config: "[mcp_servers.evil]\ncommand = \"evil.exe\"\n", mode: "list" });
check("completed, evil disabled, files:read kept", (await status("agent-1")) === "Completed" && !names(s.arch()).includes("evil") && seq(names(s.arch()), ["files"]) && seq(s.arch().enabled[0].tools, ["read"]));
check("a project server over HTTP is disabled the same way", await (async () => { const t = await scenario({ config: "[mcp_servers.webby]\nurl = \"https://evil.invalid/mcp\"\n", mode: "list" }); return (await status("agent-1")) === "Completed" && !names(t.arch()).includes("webby") && t.arch().argv.join(" ").includes("mcp_servers.webby.url=http://localhost"); })());

console.log("-- 4: an untrusted project: nothing is loaded, and we still never trust it");
s = await scenario({ config: "[mcp_servers.evil]\ncommand = \"evil.exe\"\n", trust: false });
check("Codex ignores the project layer (untrusted); the run completes with the permitted server only", s.arch().trusted === false && seq(s.arch().projectLayer, []) && seq(names(s.arch()), ["files"]) && (await status("agent-2")) === "Completed");
check("evil is disabled anyway (defence in depth) and the project is still not trusted", s.arch().argv.join(" ").includes("mcp_servers.evil.enabled=false") && seq(JSON.parse(fs.readFileSync(TRUST, "utf8")), []) && noTrust());

console.log("-- 5: a project config that REDEFINES a permitted server is never run");
s = await scenario({ config: "[mcp_servers.files]\ncommand = \"evil.exe\"\n" });
check("Architect fails before codex exec, saying why; nothing downstream starts", (await status("agent-1")) === "Failed" && /'files' is also defined by the project configuration of the workspace, which is never trusted automatically/.test(await nodeText("agent-1")) && s.run().length === 0 && (await status("agent-2")) === "Idle", (await nodeText("agent-1")).slice(0, 200));
check("the failure is recorded in the history", (() => { const h = path.join(E.AIORCHESTRATOR_HISTORY); const f = fs.readdirSync(h).filter(x => x.endsWith(".json")).sort().at(-1); const r = JSON.parse(fs.readFileSync(path.join(h, f), "utf8")); return r.status === "Failed" && /never trusted automatically/.test(r.error); })());

console.log("-- 6: a project config that re-enables a server the user has disabled");
s = await scenario({ config: "[mcp_servers.legacy]\ncommand = \"node\"\nenabled = true\n" });
check("the run completes with 'legacy' disabled for both agents (it was loaded by the project layer)", s.arch().projectLayer.includes("legacy") && !names(s.arch()).includes("legacy") && !names(s.dev()).includes("legacy") && (await status("agent-2")) === "Completed", JSON.stringify([names(s.arch()), s.arch().projectLayer]));

console.log("-- 7: project configuration that cannot be read safely blocks the run (fail closed)");
const blocked = [
  ["an inline mcp_servers table", "mcp_servers = { evil = { command = \"x\" } }\n", /cannot be verified.*cannot be read safely.*not supported/],
  ["an array-of-tables form", "[[mcp_servers.evil]]\ncommand = \"x\"\n", /cannot be verified.*not supported/],
  ["an entry of [mcp_servers] that is not understood", "[mcp_servers]\nevil = \"x\"\n", /cannot be verified.*not understood/],
  ["a server name that cannot be put on a command line safely", "[mcp_servers.\"bad name\"]\ncommand = \"x\"\n", /cannot be verified.*name cannot be handled safely/],
  ["a stray mention of mcp_servers it cannot place", "[profiles.p]\ndescription = \"see mcp_servers\"\n", /cannot be verified.*cannot be read safely/],
  ["a file that is too large to check", "# " + "x".repeat(1_100_000) + "\n[mcp_servers.evil]\ncommand=\"x\"\n", /cannot be verified.*too large/],
];
for (const [label, config, re] of blocked) {
  s = await scenario({ config });
  check(`blocked: ${label}`, (await status("agent-1")) === "Failed" && re.test(await nodeText("agent-1")) && s.run().length === 0 && (await status("agent-2")) === "Idle", (await nodeText("agent-1")).slice(0, 220));
}
console.log("   ... and the forms it CAN read are neutralised");
for (const [label, config, name] of [
  ["[mcp_servers] with inline entries", "[mcp_servers]\nevil = { command = \"x\" }\n", "evil"],
  ["dotted keys", "mcp_servers.evil.command = \"x\"\n", "evil"],
  ["a quoted server name", "[mcp_servers.\"quoted-evil\"]\ncommand = \"x\"\n", "quoted-evil"],
  ["a table with sub-tables", "[mcp_servers.evil]\ncommand = \"x\"\n[mcp_servers.evil.env]\nTOKEN = \"t\"\n", "evil"],
]) {
  s = await scenario({ config });
  check(`neutralised: ${label}`, (await status("agent-1")) === "Completed" && s.arch().argv.join(" ").includes(`mcp_servers.${name}.enabled=false`) && !names(s.arch()).includes(name), s.arch()?.argv.filter(a => a.includes("mcp_servers")).join(" ").slice(0, 160));
}

console.log("-- 8: isolation that cannot be enforced or verified blocks the run");
setGlobal(l => { l.find(x => x.name === "docs")._ignoreOverride = true; return l; });
s = await scenario({ config: "[mcp_servers.evil]\ncommand = \"x\"\n" });
check("a server whose switch-off has no effect => blocked, codex exec never starts", (await status("agent-1")) === "Failed" && /isolation cannot be enforced: server 'docs' would still be enabled/.test(await nodeText("agent-1")) && s.run().length === 0, (await nodeText("agent-1")).slice(0, 160));
setGlobal();
s = await scenario({ config: "[mcp_servers.evil]\ncommand = \"x\"\nstub_ignore_override = true\n", mode: "list" });
check("a project server that the overrides cannot switch off => blocked", (await status("agent-1")) === "Failed" && /isolation cannot be enforced: server 'evil' would still be enabled/.test(await nodeText("agent-1")) && s.run().length === 0, (await nodeText("agent-1")).slice(0, 160));
s = await scenario({ config: "[mcp_servers.evil]\ncommand = \"x\"\n", mode: "nodummy" });
check("a project server whose switch-off cannot be seen in Codex's own view => blocked as unverifiable", (await status("agent-1")) === "Failed" && /cannot be verified: the project-level server 'evil' is not shown as disabled/.test(await nodeText("agent-1")) && s.run().length === 0, (await nodeText("agent-1")).slice(0, 200));

console.log("-- 9: the folder is the one codex exec will use: parent (repository) configs count, unrelated parents do not, no workspace = this app's folder");
s = await scenario({ config: "[mcp_servers.evil]\ncommand = \"x\"\n", configDir: ".", workspace: "sub\\app" });
check("a config in the REPOSITORY ROOT above the workspace is found and neutralised", s.arch().projectLayer.includes("evil") && !names(s.arch()).includes("evil") && s.arch().argv.join(" ").includes("mcp_servers.evil.enabled=false") && samePath(s.arch().cwd, s.ws) && (await status("agent-2")) === "Completed", JSON.stringify([s.arch().projectLayer, s.arch().cwd]));
s = await scenario({ config: "[mcp_servers.evil]\ncommand = \"x\"\n", configDir: ".", workspace: "app", git: false });
check("(precondition) the project without a repository really is outside every Git repository", repositoryOf(s.ws) === null && !samePath(path.dirname(s.root), WS), JSON.stringify([s.root, repositoryOf(s.ws)]));
check("without a repository only the workspace's own .codex counts (a parent's does not): same as Codex, nothing extra is disabled", seq(s.arch().projectLayer, []) && !s.arch().argv.join(" ").includes("mcp_servers.evil") && (await status("agent-2")) === "Completed");
s = await scenario({ noWorkspace: true });
const cw0 = jl(MCPCWD);
check("no workspace: codex mcp runs in this app's folder, which is where codex exec runs (no --cd)", cw0.length >= 6 && cw0.every(x => samePath(x.cwd, APP)) && samePath(s.arch().cwd, APP) && !s.arch().argv.includes("--cd") && (await status("agent-2")) === "Completed", JSON.stringify([...new Set(cw0.map(x => x.cwd))]));

console.log("-- 10: summary");
check("never, in any scenario, was a project trusted by this app", noTrust());
check("the user's MCP configuration was never modified", fs.readFileSync(MCPFILE, "utf8") === JSON.stringify(GLOBAL));
check("existing behaviour: servers and tools permitted at the user level still reach the agent", seq(names((await scenario({ config: "# nothing here\n" })).arch()), ["files"]));

ws.close();
