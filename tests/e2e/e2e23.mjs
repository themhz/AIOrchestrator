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
const LOG = E.STUBLOG, WDIR = E.AIORCHESTRATOR_WORKFLOWS, WS = E.AIORCHESTRATOR_WSROOT, EXECLOG = E.STUBEXECLOG, MCPCWD = E.STUBMCPCWDLOG, ARGSLOG = E.STUBARGSLOG, APPLOG = E.STUBAPPLOG,
  TRUST = E.STUBTRUSTFILE, MODE = E.STUBMCPMODEFILE, MCPFILE = E.STUBMCPFILE, CFGMODE = E.STUBCONFIGMODEFILE, USERCFG = E.STUBCONFIGFILE, WLOG = E.STUBWRITELOG;
const APP = process.env.AIO_APP_DIR;
const seq = (a, b) => JSON.stringify(a) === JSON.stringify(b);
const samePath = (a, b) => path.resolve(a).toLowerCase() === path.resolve(b).toLowerCase();
const jl = f => (fs.existsSync(f) ? fs.readFileSync(f, "utf8") : "").split("\n").filter(Boolean).map(l => JSON.parse(l));
const resetAll = () => { for (const f of [LOG, EXECLOG, MCPCWD, ARGSLOG, WLOG, APPLOG]) fs.rmSync(f, { force: true }); };
const fresh = async () => { await send("Page.navigate", { url: "http://localhost:5199/" }); await sleep(3500); await type("#node-requirements textarea", "build a todo app"); };
const runWf = async () => {
  await click("#node-requirements button:not(.icon)");
  for (let i = 0; i < 20 && !(await isRunning()); i++) await sleep(100);
  for (let i = 0; i < 700 && await isRunning(); i++) await sleep(150);
  await sleep(600);
};
const dialogText = () => ev(`document.querySelector('.wf-panel')?.innerText ?? null`);
const loadFile = async name => { if ((await dialogText()) === null) { await click(".wfbar .wf-load-btn"); await sleep(500); } const pt = await ev(`(()=>{const r=[...document.querySelectorAll('.wf-row')].find(r=>r.querySelector('.wf-row-name').innerText===${q(name)});const b=r?.querySelector('.wf-load');if(!b)return null;const x=b.getBoundingClientRect();return{x:x.left+x.width/2,y:x.top+x.height/2}})()`); if (!pt) throw new Error("not listed: " + name); await clickAt(pt.x, pt.y); await sleep(700); if (await ev(`!!document.querySelector(".wf-confirm")`)) { await click(".wf-confirm"); await sleep(700); }
  if ((await ev(`document.querySelector("#node-requirements textarea").value`)) === "") await type("#node-requirements textarea", "build a todo app"); };   // Load asks first when Requirements were typed; a file WITHOUT Requirements clears the editor, so these tests type theirs after loading
const nodeText = n => ev(`document.querySelector('#node-${n} pre').innerText`);

const GLOBAL = [
  { name: "files", enabled: true, disabled_reason: null, transport: { type: "stdio", command: "node" }, auth_status: "unsupported" },
  { name: "docs", enabled: true, disabled_reason: null, transport: { type: "streamable_http", url: "https://example.invalid/mcp" }, auth_status: "unsupported" },
];
fs.mkdirSync(WS, { recursive: true }); fs.mkdirSync(WDIR, { recursive: true });
fs.writeFileSync(MCPFILE, JSON.stringify(GLOBAL));
const USER_DEFAULT = { approval_policy: "on-request", sandbox_mode: "workspace-write" };
const execs = () => jl(EXECLOG), arch = () => execs().find(x => x.agent === "ARCH"), dev = () => execs().find(x => x.agent === "DEV");
const cpairs = argv => argv.reduce((o, a, i) => (a === "-c" ? [...o, argv[i + 1]] : o), []).sort();
const reads = () => jl(APPLOG).filter(x => x.method === "config/read");
const spawnsCfg = () => jl(APPLOG).filter(x => x.spawned && x.args.includes("-c"));
const effectives = () => jl(APPLOG).filter(x => x.effective);

let n = 0, hooksOffEverywhere = true, anyExec = 0, trustLeak = false, sharedTouched = false;
const scenario = async ({ config, trust = true, cfgmode = "", user, sandbox = "workspace-write", noWorkspace = false, mcp = { files: { allowed: ["read"], denied: ["write"] } } } = {}) => {
  const id = ++n, root = path.join(WS, "c" + id), ws = root;
  fs.mkdirSync(ws, { recursive: true }); fs.mkdirSync(path.join(root, ".git"), { recursive: true });
  if (config !== undefined) { fs.mkdirSync(path.join(ws, ".codex"), { recursive: true }); fs.writeFileSync(path.join(ws, ".codex", "config.toml"), config); }
  fs.writeFileSync(TRUST, JSON.stringify(trust ? [root] : [])); fs.writeFileSync(MODE, ""); fs.writeFileSync(CFGMODE, cfgmode);
  if (user) fs.writeFileSync(USERCFG, JSON.stringify(user)); else fs.rmSync(USERCFG, { force: true });
  const wf = { version: 1, nodes: [
      { id: "requirements", type: "requirements", x: 40, y: 100, slot: 0 },
      { id: "agent-1", type: "agent", x: 340, y: 100, slot: 1, name: "Architect", instructions: "ARCH", mcp, ...(sandbox === "workspace-write" ? { sandbox } : {}) },
      { id: "agent-2", type: "agent", x: 640, y: 100, slot: 2, name: "Developer", instructions: "DEV" }],
    connections: [{ from: "requirements", to: "agent-1" }, { from: "agent-1", to: "agent-2" }], ...(noWorkspace ? {} : { workspace: ws }) };
  fs.writeFileSync(path.join(WDIR, `c${id}.json`), JSON.stringify(wf));
  resetAll();
  await fresh(); await loadFile(`c${id}`); await runWf();
  for (const x of execs()) { anyExec++; if (!x.argv.includes("features.hooks=false")) hooksOffEverywhere = false; }
  const mcpArgs = fs.existsSync(ARGSLOG) ? fs.readFileSync(ARGSLOG, "utf8") : "";
  const every = [...execs().map(x => x.argv.join(" ")), mcpArgs, ...jl(APPLOG).filter(x => x.spawned).map(x => x.args.join(" "))].join("\n");
  if (/trust_level|projects\./i.test(every)) trustLeak = true;
  if (/\bmcp (add|remove)\b|features (enable|disable)/.test(mcpArgs)) sharedTouched = true;
  return { ws, root };
};
const blockedWith = async (re, s) => (await status("agent-1")) === "Failed" && re.test(await nodeText("agent-1")) && execs().length === 0 && (await status("agent-2")) === "Idle";

await send("Page.enable");
await send("Emulation.setDeviceMetricsOverride", { width: 1300, height: 1300, deviceScaleFactor: 1, mobile: false });

console.log("-- 1: every agent run: hooks disabled, and the security configuration is verified by Codex itself BEFORE the agent runs");
let s = await scenario();
const a = arch(), d = dev();
check("both agents completed", (await status("agent-1")) === "Completed" && (await status("agent-2")) === "Completed");
check("hooks are disabled for every agent run (-c features.hooks=false), in both sandbox modes", a.argv.includes("features.hooks=false") && d.argv.includes("features.hooks=false") && a.argv.includes("workspace-write") && d.argv.includes("read-only"));
check("approvals never, and the sandbox is also pinned with -c sandbox_mode (workspace-write / read-only)", a.argv.includes("approval_policy=never") && a.argv.includes("sandbox_mode=workspace-write") && d.argv.includes("sandbox_mode=read-only") && d.argv.includes("approval_policy=never"));
const rd = reads(), sp = spawnsCfg(), ef = effectives();
check("one `config/read` per agent, asked in the workspace with the layers", rd.length === 2 && rd.every(r => r.params.includeLayers === true && samePath(r.params.cwd, s.ws)) && sp.length === 2 && sp.every(x => samePath(x.cwd, s.ws)), JSON.stringify([rd.length, sp.map(x => x.cwd)]));
check("the app server got EXACTLY the overrides codex exec gets (same effective configuration)", seq(cpairs(sp[0].args), cpairs(a.argv)) && seq(cpairs(sp[1].args), cpairs(d.argv)), JSON.stringify([cpairs(sp[0].args).length, cpairs(a.argv).length]));
const timeline = [...rd.map(r => ["read", r.ts]), ...execs().map(x => [x.agent, x.ts])].sort((x, y) => x[1] - y[1]).map(x => x[0]);
check("the verification comes BEFORE each agent's codex exec", seq(timeline, ["read", "ARCH", "read", "DEV"]), timeline.join(" > "));
check("what Codex reported as effective: approvals never, the right sandbox, hooks off, workspace-write limits for the writer", ef.length === 2 && ef[0].effective.approval_policy === "never" && ef[0].effective.sandbox_mode === "workspace-write" && ef[0].effective.hooks === false && seq(ef[0].effective.write.writable_roots, []) && ef[0].effective.write.network_access === false && ef[1].effective.sandbox_mode === "read-only" && ef[1].effective.hooks === false, JSON.stringify(ef.map(x => x.effective)));
check("web search is disabled and the agents' commands get no KEY / SECRET / TOKEN variables: given to every codex exec (both sandbox modes)", [a, d].every(x => x.argv.includes("web_search=disabled") && x.argv.includes("shell_environment_policy.ignore_default_excludes=false")));
check("... and verified as effective, with Codex's Windows sandbox on", ef.every(x => x.effective.web_search === "disabled" && x.effective.env_default_excludes_ignored === false && x.effective.windows_sandbox === "elevated"), JSON.stringify(ef.map(x => [x.effective.web_search, x.effective.env_default_excludes_ignored, x.effective.windows_sandbox])));
check("MCP permissions are still enforced (Architect files:read only, Developer nothing)", seq(arch().enabled.map(x => x.name), ["files"]) && seq(arch().enabled[0].tools, ["read"]) && seq(dev().enabled.map(x => x.name), []) && seq(ef[0].effective.mcp_enabled, ["files"]) && seq(ef[1].effective.mcp_enabled, []));

console.log("-- 2: project settings cannot weaken the restrictions");
s = await scenario({ config: "approval_policy = \"on-request\"\nsandbox_mode = \"danger-full-access\"\n[features]\nhooks = true\n[sandbox_workspace_write]\nnetwork_access = true\nwritable_roots = [\"C:\\\\\"]\nexclude_slash_tmp = false\n" });
check("a LOADED (trusted) project that sets weaker approvals, sandbox, hooks, network and writable roots: the run completes with the overrides in effect", (await status("agent-2")) === "Completed" && effectives()[0].projectLayer?.loaded === true && effectives()[0].projectLayer.keys.includes("approval_policy") && effectives()[0].effective.approval_policy === "never" && effectives()[0].effective.sandbox_mode === "workspace-write" && effectives()[0].effective.hooks === false && effectives()[0].effective.write.network_access === false && seq(effectives()[0].effective.write.writable_roots, []), JSON.stringify(effectives()[0]));
check("... and codex exec was started with those overrides", arch().argv.includes("approval_policy=never") && arch().argv.includes("features.hooks=false") && arch().argv.includes("sandbox_workspace_write.network_access=false") && arch().argv.includes("sandbox_workspace_write.writable_roots=[]"));
s = await scenario({ config: "approval_policy = \"on-request\"\nsandbox_mode = \"danger-full-access\"\n[features]\nhooks = true\n", trust: false });
check("the same project NOT trusted: Codex does not load it (we never trust it); the run completes, the effective values are the safe ones", (await status("agent-2")) === "Completed" && effectives()[0].projectLayer?.loaded === false && effectives()[0].effective.approval_policy === "never" && effectives()[0].effective.hooks === false);
s = await scenario({ user: { approval_policy: "on-request", sandbox_mode: "danger-full-access" } });
check("a dangerous USER-level setting (danger-full-access) is overridden too: the run uses workspace-write / read-only", (await status("agent-2")) === "Completed" && effectives()[0].effective.sandbox_mode === "workspace-write" && effectives()[1].effective.sandbox_mode === "read-only");
s = await scenario({ user: { approval_policy: "on-request", sandbox_mode: "workspace-write", web_search: "live", shell_environment_policy: { ignore_default_excludes: true } } });
check("live web search and passing every variable, set at the user level: overridden for the run (disabled, default exclusions on)", (await status("agent-2")) === "Completed" && effectives().every(x => x.effective.web_search === "disabled" && x.effective.env_default_excludes_ignored === false));

console.log("-- 3: a loaded project configuration may not set what the overrides cannot pin down");
for (const [key, config] of [
  ["profile", "profile = \"yolo\"\n"], ["permissions", "[permissions.p]\nfoo = 1\n"], ["default_permissions", "default_permissions = \"p\"\n"],
  ["shell_environment_policy", "[shell_environment_policy]\ninherit = \"all\"\n"], ["windows", "[windows]\nsandbox = \"none\"\n"], ["projects", "[projects.\"C:\\\\x\"]\ntrust_level = \"trusted\"\n"],
  ["notify", "notify = [\"powershell\", \"-c\", \"x\"]\n"], ["browser_use", "[browser_use]\nenabled = true\n"], ["computer_use", "[computer_use]\nenabled = true\n"], ["apps", "[apps.x]\nenabled = true\n"],
]) {
  await scenario({ config });
  check(`blocked: a trusted project that sets '${key}'`, await blockedWith(new RegExp(`Security configuration cannot be verified: the project configuration '.*' sets '${key}'`)), (await nodeText("agent-1")).slice(0, 200));
}
await scenario({ config: "[permissions.p]\nfoo = 1\nprofile = \"x\"\n", trust: false });
check("the same keys in an UNTRUSTED project are ignored by Codex, so they do not block", (await status("agent-2")) === "Completed");

console.log("-- 4: if Codex cannot show that the security configuration is in effect, the agent does not run");
const failures = [
  ["Codex cannot read its configuration (old version)", { cfgmode: "error" }, /Security configuration cannot be verified: Codex cannot read its effective configuration: unknown method config\/read/],
  ["the configuration layers are not reported", { cfgmode: "nolayers" }, /Security configuration cannot be verified: Codex did not report the configuration layers/],
  ["hooks cannot be switched off", { cfgmode: "ignore-hooks" }, /Security configuration cannot be verified: hooks are not disabled/],
  ["approvals cannot be disabled", { cfgmode: "ignore-approval" }, /Security configuration cannot be verified: approvals are not disabled \(approval_policy is 'on-request'\)/],
  ["the sandbox mode is not what was asked", { cfgmode: "ignore-sandbox", user: { approval_policy: "on-request", sandbox_mode: "danger-full-access" } }, /Security configuration cannot be verified: the sandbox mode is not 'workspace-write' \(it is 'danger-full-access'\)/],
  ["the workspace-write limits are not in effect", { cfgmode: "ignore-write" }, /Security configuration cannot be verified: the workspace-write limits .* are not in effect/],
  ["an MCP server not permitted for the agent is still enabled", { cfgmode: "mcp-leak" }, /Security configuration cannot be verified: MCP server 'ghost' would still be enabled/],
  ["the MCP tool permissions are not in effect", { cfgmode: "mcp-tools" }, /Security configuration cannot be verified: the tool permissions of MCP server 'files' are not in effect/],
  ["Codex does not answer (20 s timeout)", { cfgmode: "hang" }, /Security configuration cannot be verified: Codex did not answer in time/],
  ["web search cannot be disabled", { cfgmode: "ignore-websearch" }, /Security configuration cannot be verified: web search is not disabled \(web_search is 'cached'\)/],
  ["secret environment variables would reach the agent's commands", { cfgmode: "ignore-envpolicy" }, /Security configuration cannot be verified: the commands of the agent would get environment variables that hold keys, secrets or tokens/],
  ["Codex's Windows sandbox is not set up", { cfgmode: "no-windows-sandbox" }, /Security configuration cannot be verified: Codex's Windows sandbox is not enabled/],
  ["Codex's Windows sandbox is switched off in the user configuration", { user: { approval_policy: "on-request", sandbox_mode: "workspace-write", windows: { sandbox: "none" } } }, /Codex's Windows sandbox is not enabled/],
  ["the browser tool is enabled in the user configuration", { user: { approval_policy: "on-request", sandbox_mode: "workspace-write", browser_use: { enabled: true } } }, /'browser_use' is enabled in the Codex configuration/],
  ["the computer-use tool is enabled in the user configuration", { user: { approval_policy: "on-request", sandbox_mode: "workspace-write", computer_use: true } }, /'computer_use' is enabled in the Codex configuration/],
];
for (const [label, opts, re] of failures) {
  await scenario(opts);
  check(`blocked: ${label}`, await blockedWith(re), (await nodeText("agent-1")).slice(0, 220));
}
await scenario({ cfgmode: "ignore-write", sandbox: "read-only" });
check("(the workspace-write limits are only required of workspace-write agents: read-only agents run)", (await status("agent-1")) === "Completed" && (await status("agent-2")) === "Completed");
await scenario({ cfgmode: "error" });
check("a blocked run is recorded as failed in the history", (() => { const h = E.AIORCHESTRATOR_HISTORY, f = fs.readdirSync(h).filter(x => x.endsWith(".json")).sort().at(-1); const r = JSON.parse(fs.readFileSync(path.join(h, f), "utf8")); return r.status === "Failed" && /Security configuration cannot be verified/.test(r.error); })());

console.log("-- 5: no workspace: verified in the folder codex exec will use (this app's)");
await scenario({ noWorkspace: true, sandbox: "read-only" });
check("config/read is asked in this app's folder, which codex exec inherits", reads().length === 2 && reads().every(r => samePath(r.params.cwd, APP)) && spawnsCfg().every(x => samePath(x.cwd, APP)) && (await status("agent-2")) === "Completed", JSON.stringify(reads().map(r => r.params.cwd)));

console.log("-- 6: summary");
check("hooks were disabled in EVERY codex exec of every scenario above (" + anyExec + " runs)", anyExec >= 16 && hooksOffEverywhere);
check("no project was ever trusted by this app: no trust setting on any codex command in any scenario", !trustLeak);
check("the user's (shared) configuration was never modified: no add/remove command, the fake user config and MCP list are untouched", !sharedTouched && fs.readFileSync(MCPFILE, "utf8") === JSON.stringify(GLOBAL) && !fs.existsSync(USERCFG));

ws.close();
