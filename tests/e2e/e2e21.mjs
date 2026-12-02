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
const LOG = process.env.STUBLOG, WDIR = process.env.AIORCHESTRATOR_WORKFLOWS, WLOG = process.env.STUBWRITELOG, WS = process.env.AIORCHESTRATOR_WSROOT;
const SCRATCH = path.dirname(WS), PROJECT = process.env.AIO_APP_DIR;
// the folder the app runs from (bin/<configuration>/net10.0). The repository folder (PROJECT) contains it AND the test data folders (tests/.work).
const PROGRAM = process.env.AIO_APP_BIN ?? path.join(PROJECT, "bin", "Release", "net10.0");
const seq = (a, b) => JSON.stringify(a) === JSON.stringify(b);
const calls = () => (fs.existsSync(LOG) ? fs.readFileSync(LOG, "utf8") : "").split("===CALL===").slice(1).map(s => s.replace(/^\r?\n/, ""));
const resetLogs = () => { fs.rmSync(LOG, { force: true }); fs.rmSync(WLOG, { force: true }); };
const wl = () => (fs.existsSync(WLOG) ? fs.readFileSync(WLOG, "utf8") : "").split("\n").filter(Boolean).map(l => JSON.parse(l));
const execs = () => wl().filter(x => x.argv);                         // one per agent run: the flags Codex received
const writes = agent => { const out = []; let cur; for (const x of wl()) { if (x.argv) cur = x.agent; else if (cur === agent) out.push(x.outcome); } return out; };
const fresh = async () => { await send("Page.navigate", { url: "http://localhost:5199/" }); await sleep(3500); await type("#node-requirements textarea", "build a todo app"); };
const runWf = async () => {
  await click("#node-requirements button:not(.icon)");
  for (let i = 0; i < 20 && !(await isRunning()); i++) await sleep(100);
  for (let i = 0; i < 400 && await isRunning(); i++) await sleep(150);
  await sleep(600);
};
const dialogText = () => ev(`document.querySelector('.wf-panel')?.innerText ?? null`);
const saveAs = async name => { await click(".wfbar .wf-saveas"); await sleep(400); await type(".wf-name", name); await click(".wf-submit"); await sleep(500); };
const loadFile = async name => { if ((await dialogText()) === null) { await click(".wfbar .wf-load-btn"); await sleep(500); } const pt = await ev(`(()=>{const r=[...document.querySelectorAll('.wf-row')].find(r=>r.querySelector('.wf-row-name').innerText===${q(name)});const b=r?.querySelector('.wf-load');if(!b)return null;const x=b.getBoundingClientRect();return{x:x.left+x.width/2,y:x.top+x.height/2}})()`); if (!pt) throw new Error("not listed: " + name + " | " + (await dialogText())); await clickAt(pt.x, pt.y); await sleep(700); if (await ev(`!!document.querySelector(".wf-confirm")`)) { await click(".wf-confirm"); await sleep(700); }
  if ((await ev(`document.querySelector("#node-requirements textarea").value`)) === "") await type("#node-requirements textarea", "build a todo app"); };   // Load asks first when Requirements were typed; a file WITHOUT Requirements clears the editor, so these tests type theirs after loading
// ---- workspace panel helpers
const wsIsOpen = () => ev(`!!document.querySelector('.ws-panel')`);
const wsOpen = async () => { if (!(await wsIsOpen())) { await click(".ws-open"); await sleep(300); } };
const wsClose = async () => { if (await wsIsOpen()) { await click(".ws-close"); await sleep(250); } };
const wsTry = async p => { await wsOpen(); await type(".ws-input", p); await click(".ws-set"); await sleep(300); return ev(`document.querySelector('.ws-error')?.innerText ?? null`); };
const wsCurrent = () => ev(`document.querySelector('.ws-current')?.innerText ?? null`);
const badge = () => ev(`document.querySelector('.ws-badge')?.title ?? null`);
const badgeIsError = () => ev(`!!document.querySelector('.ws-badge-error')`);
// ---- agent sandbox helpers
const setSandbox = async (n, mode, instr) => {
  await click(`#node-${n} button.settings`); await sleep(500);
  if (instr !== undefined) await type(".form-panel textarea", instr);
  await ev(`(()=>{const s=document.querySelector('.sandbox-select'); s.value=${q(mode)}; s.dispatchEvent(new Event('change',{bubbles:true}))})()`); await sleep(300);
  await click(".form-panel button:not(.secondary)");
};
const sandboxBadges = () => ev(`JSON.stringify([...document.querySelectorAll('.node .sandbox-badge')].map(b=>b.closest('.node').id+': '+b.innerText))`).then(JSON.parse);
const L = lines => lines.join("\n");

fs.mkdirSync(WS, { recursive: true });
const PROJ = path.join(WS, "proj"), SPACE = path.join(WS, "proj with space"), MOVED = path.join(WS, "proj-moved");
for (const d of [PROJ, SPACE, path.join(PROJ, "sub")]) fs.mkdirSync(d, { recursive: true });
fs.writeFileSync(path.join(WS, "afile.txt"), "x");
fs.symlinkSync(PROJ, path.join(WS, "link"), "junction");

await send("Page.enable");
await send("Emulation.setDeviceMetricsOverride", { width: 1300, height: 1300, deviceScaleFactor: 1, mobile: false });
await fresh();

console.log("-- 1: defaults: read-only, no workspace (existing behaviour)");
check("a 'Project Workspace' button exists, no workspace is shown", (await center(".ws-open")) !== null && (await badge()) === null);
await click("#node-agent-1 button.settings"); await sleep(600);
check("Agent Settings: Sandbox is 'Read-only (default)' with the two choices", (await ev(`document.querySelector('.sandbox-select').value`)) === "read-only" && seq(await ev(`[...document.querySelectorAll('.sandbox-select option')].map(o=>o.innerText)`), ["Read-only (default)", "Workspace-write"]));
await click(".form-panel .form-cancel");
check("no agent carries a sandbox badge", seq(await sandboxBadges(), []));
resetLogs(); await runWf();
const r0 = execs();
check("a default run: --sandbox read-only, NO --cd, approvals never, none of the write settings", r0.length === 2 && r0.every(x => x.sandbox === "read-only" && x.cd === null && x.argv.join(" ").includes("approval_policy=never") && !x.argv.join(" ").includes("sandbox_workspace_write")), JSON.stringify(r0.map(x => x.argv.join(" ").slice(0, 120))));

console.log("-- 2: the workspace path is validated (nothing is accepted that could give an agent more than the project)");
const HOME = os.homedir();
const bad = [
  ["a relative path", "relative\\dir", /full local folder path/],
  ["a drive root", "C:\\", /drive root/], ["a bare drive", "C:", /full local folder path/],
  ["a network path", "\\\\server\\share\\x", /full local folder path/],
  ["'..' segments", PROJ + "\\..\\proj", /'\.\.'/], ["an empty folder name (\\\\)", WS + "\\\\proj", /empty folder name/],
  ["forward slashes", PROJ.replaceAll("\\", "/"), /full local folder path/],
  ["a %variable%", PROJ + "%TEMP%", /full local folder path/], ["a quote", PROJ + "\"x", /full local folder path/],
  ["a command separator (&)", PROJ + "&calc", /full local folder path/], ["a pipe", PROJ + "|x", /full local folder path/],
  ["a stream name (:)", PROJ + ":stream", /full local folder path/],
  ["a reserved device name", "C:\\nul", /reserved/], ["a reserved name with an extension", WS + "\\con.txt", /reserved/],
  ["a trailing dot", PROJ + ".", /cannot end/],
  ["a path longer than 240", "C:\\" + "a".repeat(250), /longer than 240/],
  ["a folder that does not exist", path.join(WS, "nope"), /does not exist/],
  ["a file, not a folder", path.join(WS, "afile.txt"), /does not exist/],
  ["a junction", path.join(WS, "link"), /links/], ["a folder inside a junction", path.join(WS, "link", "sub"), /links/],
  ["the Windows folder", "C:\\Windows", /Windows system folders/], ["inside the Windows folder", "C:\\Windows\\System32", /Windows system folders/],
  ["Program Files", "C:\\Program Files", /Program Files/],
  ["the user profile (it contains the Codex login)", HOME, /Codex configuration and login/],
  ["the Codex folder itself", path.join(HOME, ".codex"), /Codex configuration and login/], ["inside the Codex folder", path.join(HOME, ".codex", "x"), /Codex configuration and login/],
  ["a parent of the app's data folders", SCRATCH, /own data/], ["the app's workflow folder", WDIR, /own data/],
  ["the app's program folder", PROGRAM, /own program folder/], ["a parent of it", path.dirname(PROGRAM), /own program folder/], ["a folder inside it", path.join(PROGRAM, "sub"), /own program folder/],
  ["the app's source folder (it contains the program and the test data)", PROJECT, /own data|own program folder/], ["a parent of the source folder", path.dirname(PROJECT), /own data|own program folder/],
];
await wsOpen();
check("panel: Set is disabled while the field is empty, explains the scope", (await ev(`document.querySelector('.ws-set').disabled`)) && /Workspace-write/.test(await ev(`document.querySelector('.ws-panel').innerText`)));
for (const [label, p, re] of bad) {
  const err = await wsTry(p);
  check(`refused: ${label}`, re.test(err ?? "") && (await badge()) === null && /No workspace/.test(await wsCurrent()), err);
}
const ok1 = await wsTry(PROJ + "\\");
check("a valid folder (typed with a trailing backslash) is accepted in canonical form", ok1 === null && (await badge()) === PROJ && (await wsCurrent()) === "Current: " + PROJ, `${await badge()} | ${await wsCurrent()}`);
check("a refused path later leaves the current workspace unchanged", /does not exist/.test(await wsTry(path.join(WS, "nope")) ?? "") && (await badge()) === PROJ);
check("a folder name with spaces works", (await wsTry(SPACE)) === null && (await badge()) === SPACE);
await wsTry(PROJ); await wsClose();
check("the workspace is shown next to the workflow name", (await badge()) === PROJ && /proj$/.test(await ev(`document.querySelector('.ws-badge').innerText`)));

console.log("-- 3: Agent Settings: Workspace-write needs a workspace");
await click(".ws-open"); await sleep(300); await click(".ws-clear"); await sleep(300); await wsClose();
check("cleared: no badge", (await badge()) === null);
await setSandbox("agent-1", "workspace-write", L(["ARCH", "STUBWRITE index.html <h1>Hello World</h1>", "STUBWRITE sub\\a.txt nested", "STUBWRITE ..\\escape.txt x", "STUBWRITE C:\\Windows\\Temp\\x.txt x"]));
await setSandbox("agent-2", "read-only", L(["DEV", "STUBWRITE hack.txt nope"]));
check("the agent shows a 'workspace-write' badge (the read-only one none)", seq(await sandboxBadges(), ["node-agent-1: Sandbox: workspace-write"]), JSON.stringify(await sandboxBadges()));
check("no workspace => Run disabled, the reason names the agent", (await runDisabled()) && /Architect' uses Workspace-write: choose a Project Workspace first/.test((await hint()) ?? ""), await hint());
await click("#node-agent-1 button.settings"); await sleep(500);
check("the form explains it (and that no other folder is reachable)", /only inside the Project Workspace/.test(await ev(`document.querySelector('.sandbox-note')?.innerText ?? ''`)) && /none is set yet/.test(await ev(`document.querySelector('.sandbox-note')?.innerText ?? ''`)));
await click(".form-panel .form-cancel");
await wsTry(PROJ); await wsClose();
check("with a workspace Run is enabled again", !(await runDisabled()) && (await hint()) === null, await hint());

console.log("-- 4: a run: every agent runs INSIDE the workspace, with the sandbox mode of its own");
resetLogs(); await runWf();
const [e1, e2] = execs();
const f1 = e1.argv.join(" "), f2 = e2.argv.join(" ");
check("both agents completed", (await status("agent-1")) === "Completed" && (await status("agent-2")) === "Completed");
check("Architect: --sandbox workspace-write, --cd <workspace>", e1.sandbox === "workspace-write" && e1.cd === PROJ, JSON.stringify([e1.sandbox, e1.cd]));
check("Architect: approvals never; extra writable roots, network, temp folders switched off", f1.includes("approval_policy=never") && f1.includes("sandbox_workspace_write.writable_roots=[]") && f1.includes("sandbox_workspace_write.network_access=false") && f1.includes("exclude_tmpdir_env_var=true") && f1.includes("exclude_slash_tmp=true"), f1);
check("Developer (read-only): --sandbox read-only, but still runs inside the workspace; none of the write settings", e2.sandbox === "read-only" && e2.cd === PROJ && !f2.includes("sandbox_workspace_write") && f2.includes("approval_policy=never"), f2);
check("never full access, never auto-approval, no extra writable folders", [f1, f2].every(f => !/danger|full-access|full-auto|--add-dir|bypass|--yolo/i.test(f)), f1);
check("still JSON events, no git check, no color (existing flags kept)", [f1, f2].every(f => f.includes("--json") && f.includes("--skip-git-repo-check") && f.includes("--color never")));
check("the fake Codex sandbox allowed the file inside the workspace, refused ../ and absolute paths outside", seq(writes("ARCH"), ["written", "written", "denied-outside", "denied-outside"]), JSON.stringify(writes("ARCH")));
check("index.html (hello world) exists in the workspace, nested folders too", fs.readFileSync(path.join(PROJ, "index.html"), "utf8") === "<h1>Hello World</h1>" && fs.readFileSync(path.join(PROJ, "sub", "a.txt"), "utf8") === "nested");
check("nothing was written outside it (../escape.txt, C:\\Windows\\Temp\\x.txt)", !fs.existsSync(path.join(WS, "escape.txt")) && !fs.existsSync("C:\\Windows\\Temp\\x.txt"));
check("the read-only agent could not write", seq(writes("DEV"), ["denied-readonly"]) && !fs.existsSync(path.join(PROJ, "hack.txt")));

console.log("-- 5: saved with the workflow, restored on load");
await saveAs("wswf");
const raw = fs.readFileSync(path.join(WDIR, "wswf.json"), "utf8"), wf = JSON.parse(raw);
check("file: the workspace and the agents' sandbox (absent where read-only)", wf.workspace === PROJ && wf.nodes.find(n => n.id === "agent-1").sandbox === "workspace-write" && wf.nodes.find(n => n.id === "agent-2").sandbox === undefined, JSON.stringify([wf.workspace]));
check("file: the design and the Requirements, no run output", wf.requirements === "build a todo app" && !raw.includes("[stub]"));
await click(".wfbar .wf-new"); await sleep(600);
check("New: no workspace, read-only agents again", (await badge()) === null && seq(await sandboxBadges(), []) && (await dialogText()) === null);
await loadFile("wswf");
check("Load: workspace and sandbox restored", (await badge()) === PROJ && seq(await sandboxBadges(), ["node-agent-1: Sandbox: workspace-write"]) && !(await runDisabled()));
await click("#node-agent-1 button.settings"); await sleep(500);
check("Load: the form shows Workspace-write", (await ev(`document.querySelector('.sandbox-select').value`)) === "workspace-write");
await click(".form-panel .form-cancel");
await wsTry(SPACE); await wsClose();
await click(".wfbar .wf-new"); await sleep(600);
check("changing the workspace counts as an unsaved change (New asks first)", /unsaved changes/.test((await dialogText()) ?? ""));
await click(".wf-panel .wf-cancel");
await wsTry(PROJ); await wsClose();

console.log("-- 6: damaged or hostile workflow files are refused");
const mk = (name, mutate) => { const o = JSON.parse(raw); mutate(o); fs.writeFileSync(path.join(WDIR, name + ".json"), JSON.stringify(o)); };
mk("w-root", o => (o.workspace = "C:\\")); mk("w-rel", o => (o.workspace = "proj")); mk("w-amp", o => (o.workspace = "C:\\x&calc"));
mk("w-home", o => (o.workspace = HOME)); mk("w-dots", o => (o.workspace = PROJ + "\\..\\proj")); mk("w-slash", o => (o.workspace = PROJ + "\\"));
mk("w-fwd", o => (o.workspace = "C:/x/y")); mk("w-num", o => (o.workspace = 5)); mk("w-obj", o => (o.workspace = { a: 1 }));
mk("s-danger", o => (o.nodes.find(n => n.id === "agent-1").sandbox = "danger-full-access")); mk("s-auto", o => (o.nodes.find(n => n.id === "agent-1").sandbox = "full-auto"));
mk("s-num", o => (o.nodes.find(n => n.id === "agent-1").sandbox = 1)); mk("s-empty", o => (o.nodes.find(n => n.id === "agent-1").sandbox = ""));
for (const [name, re] of [["w-root", /drive root/], ["w-rel", /full local folder path/], ["w-amp", /full local folder path/], ["w-home", /Codex configuration/], ["w-dots", /'\.\.'/], ["w-slash", /canonical form/], ["w-fwd", /full local folder path/],
  ["w-num", /not valid JSON/], ["w-obj", /not valid JSON/], ["s-danger", /unknown sandbox mode/], ["s-auto", /unknown sandbox mode/], ["s-num", /not valid JSON/], ["s-empty", /unknown sandbox mode/]]) {
  await loadFile(name);
  check(`${name}: refused with a reason, canvas untouched`, /Could not load/.test((await dialogText()) ?? "") && re.test(await dialogText()) && (await badge()) === PROJ && seq(await sandboxBadges(), ["node-agent-1: Sandbox: workspace-write"]), (await dialogText() ?? "").slice(0, 140));
}
await click(".wf-panel .wf-cancel");
mk("old-format", o => { delete o.workspace; for (const n of o.nodes) delete n.sandbox; });
await loadFile("old-format");
check("a file saved before workspaces existed loads: no workspace, everything read-only", (await badge()) === null && seq(await sandboxBadges(), []) && (await dialogText()) === null && !(await runDisabled()));

console.log("-- 7: the folder can disappear: it is checked again when the workflow is loaded and right before every run");
await loadFile("wswf");
fs.renameSync(PROJ, MOVED);
await fresh(); await loadFile("wswf");
check("Load still works when the folder is gone: shown as a problem, Run disabled with the reason", (await badge()) === PROJ && (await badgeIsError()) && (await runDisabled()) && /Project Workspace: The folder does not exist/.test((await hint()) ?? ""), await hint());
fs.renameSync(MOVED, PROJ);
await wsOpen();
check("the panel shows the problem too", /does not exist/.test(await ev(`document.querySelector('.ws-current-error')?.innerText ?? ''`)));
check("choosing the folder again fixes it", (await wsTry(PROJ)) === null && !(await badgeIsError()));
await wsClose();
check("Run is enabled again", !(await runDisabled()) && (await hint()) === null, await hint());
fs.renameSync(PROJ, MOVED);
resetLogs();
await click("#node-requirements button:not(.icon)"); await sleep(1200);
check("the folder vanished after it was set: clicking Run does NOT start anything, and says why", calls().length === 0 && execs().length === 0 && !(await isRunning()) && /does not exist/.test((await hint()) ?? ""), await hint());
fs.renameSync(MOVED, PROJ);
await wsTry(PROJ); await wsClose();

console.log("-- 8: controls are locked during a run; clearing the workspace");
resetLogs();
await click("#node-requirements button:not(.icon)");
for (let i = 0; i < 30 && !(await isRunning()); i++) await sleep(100);
await click(".ws-open"); await sleep(300);
check("during a run the panel opens but Set, Clear and the path field are disabled", await ev(`document.querySelector('.ws-input').disabled && document.querySelector('.ws-set').disabled && document.querySelector('.ws-clear').disabled`));
await wsClose();
for (let i = 0; i < 400 && await isRunning(); i++) await sleep(150);
await sleep(500);
check("the run finished normally", (await status("agent-1")) === "Completed" && (await status("agent-2")) === "Completed");
await click(".ws-open"); await sleep(300); await click(".ws-clear"); await sleep(300); await wsClose();
check("after Clear the write agent blocks Run again", (await badge()) === null && (await runDisabled()) && /uses Workspace-write/.test((await hint()) ?? ""));
await setSandbox("agent-1", "read-only");
check("all agents read-only again => no workspace needed, Run enabled, no --cd, existing behaviour", !(await runDisabled()) && await (async () => { resetLogs(); await runWf(); return execs().length === 2 && execs().every(x => x.sandbox === "read-only" && x.cd === null); })());
check("authentication is unchanged: runs still go through the same login check (agents completed)", (await status("agent-1")) === "Completed");

ws.close();
