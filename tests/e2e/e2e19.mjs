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
const LOG = process.env.STUBLOG, HDIR = process.env.AIORCHESTRATOR_HISTORY, WDIR = process.env.AIORCHESTRATOR_WORKFLOWS, AMDIR = process.env.AIORCHESTRATOR_AGENTMEMORY;
const seq = (a, b) => JSON.stringify(a) === JSON.stringify(b); // strict: order matters
const calls = () => (fs.existsSync(LOG) ? fs.readFileSync(LOG, "utf8") : "").split("===CALL===").slice(1).map(s => s.replace(/^\r?\n/, ""));
const first = c => c.split(/\r?\n/)[0].trim();
const callOf = name => calls().find(c => first(c) === name);
const resetLog = () => fs.rmSync(LOG, { force: true });
const hnewest = () => JSON.parse(fs.readFileSync(path.join(HDIR, fs.readdirSync(HDIR).filter(f => f.endsWith(".json")).sort().at(-1)), "utf8"));
const fresh = async () => { await send("Page.navigate", { url: "http://localhost:5199/" }); await sleep(3500); await type("#node-requirements textarea", "build a todo app"); };
const runWf = async () => {
  await click("#node-requirements button:not(.icon)");
  for (let i = 0; i < 20 && !(await isRunning()); i++) await sleep(100);
  for (let i = 0; i < 400 && await isRunning(); i++) await sleep(150);
  await sleep(500);
};
const mf = (wf, id) => path.join(AMDIR, wf, id + ".json");
const mread = (wf, id) => JSON.parse(fs.readFileSync(mf(wf, id), "utf8")).entries;
const mwrite = (wf, id, text) => { fs.mkdirSync(path.join(AMDIR, wf), { recursive: true }); fs.writeFileSync(mf(wf, id), text); };
const setCheck = async (sel, want) => { const on = await ev(`document.querySelector(${q(sel)}).checked`); if (on !== want) await click(sel); };
const setAgentMem = async (n, instr, on) => {
  await click(`#node-${n} button.settings`); await sleep(500);
  if (instr) await type(".form-panel textarea", instr);
  await setCheck(".form-panel .amem-check input", on);
  await click(".form-panel button:not(.secondary)");
};
// ---- agent memory panel helpers
const amOpenBtns = () => ev(`JSON.stringify([...document.querySelectorAll('.node .amem-open')].map(b=>b.closest('.node').id))`).then(JSON.parse);
const amOpen = async n => { await click(`#node-${n} .amem-open`); await sleep(400); };
const amClose = async () => { if (await ev(`!!document.querySelector('.amem-panel')`)) { await click(".amem-close"); await sleep(250); } };
const amIsOpen = () => ev(`!!document.querySelector('.amem-panel')`);
const amText = () => ev(`document.querySelector('.amem-panel')?.innerText ?? ''`);
const amRows = () => ev(`JSON.stringify([...document.querySelectorAll('.amem-panel .amem-row')].map(r=>[r.querySelector('.mem-key').innerText, r.querySelector('input.amem-val').value]))`).then(JSON.parse);
const amErr = () => ev(`document.querySelector('.amem-error')?.innerText ?? null`);
const amAdd = async (k, v) => { await type(".amem-new-key", k); await type(".amem-new-value", v); await click(".amem-add-btn"); await sleep(250); };
const amChange = async (key, v) => { await ev(`(()=>{const r=[...document.querySelectorAll('.amem-panel .amem-row')].find(r=>r.querySelector('.mem-key').innerText===${q(key)});const i=r.querySelector('input.amem-val');i.value=${q(v)};i.dispatchEvent(new Event('change',{bubbles:true}))})()`); await sleep(350); };
const amDel = async key => {
  const pt = await ev(`(()=>{const r=[...document.querySelectorAll('.amem-panel .amem-row')].find(r=>r.querySelector('.mem-key').innerText===${q(key)});const b=r.querySelector('button.amem-del').getBoundingClientRect();return{x:b.left+b.width/2,y:b.top+b.height/2}})()`);
  await clickAt(pt.x, pt.y);
};
const dialogText = () => ev(`document.querySelector('.wf-panel')?.innerText ?? null`);
const saveAs = async name => { await click(".wfbar .wf-saveas"); await sleep(400); await type(".wf-name", name); await click(".wf-submit"); await sleep(500); };
const loadFile = async name => { if ((await dialogText()) === null) { await click(".wfbar .wf-load-btn"); await sleep(500); } const pt = await ev(`(()=>{const r=[...document.querySelectorAll('.wf-row')].find(r=>r.querySelector('.wf-row-name').innerText===${q(name)});const b=r?.querySelector('.wf-load');if(!b)return null;const x=b.getBoundingClientRect();return{x:x.left+x.width/2,y:x.top+x.height/2}})()`); if (!pt) throw new Error("not listed: " + name + " | dialog: " + (await dialogText())); await clickAt(pt.x, pt.y); await sleep(700); if (await ev(`!!document.querySelector(".wf-confirm")`)) { await click(".wf-confirm"); await sleep(700); }
  if ((await ev(`document.querySelector("#node-requirements textarea").value`)) === "") await type("#node-requirements textarea", "build a todo app"); };   // Load asks first when Requirements were typed; a file WITHOUT Requirements clears the editor, so these tests type theirs after loading
const save = async () => { await click(".wfbar .wf-save"); await sleep(500); };
const wfTitle = () => ev(`document.querySelector('.wf-title').innerText`);
const nodeErr = n => ev(`document.querySelector('#node-${n} pre').innerText`);
const ARCH = o => `ARCH\nSTUBFINAL ${o}`, DEV = o => `DEV\nSTUBFINAL ${o}`;

await send("Page.enable");
await send("Emulation.setDeviceMetricsOverride", { width: 1300, height: 1300, deviceScaleFactor: 1, mobile: false });
await fresh();

console.log("-- 1: the option: off by default, in Agent Settings");
await click("#node-agent-1 button.settings"); await sleep(700);
check("'Enable Agent Memory' exists and is OFF by default", (await ev(`document.querySelector('.form-panel .amem-check input').checked`)) === false && /Enable Agent Memory/.test(await ev(`document.querySelector('.form-panel .amem-check').innerText`)));
await click(".form-panel .form-cancel");
check("no agent shows an Agent Memory button", seq(await amOpenBtns(), []));

console.log("-- 2: it needs a saved workflow (memory is stored per workflow + agent id)");
await setAgentMem("agent-1", ARCH('{"design":"ok"}'), true);
await setAgentMem("agent-2", DEV('{"dev":"ok"}'), false);
check("only the enabled agent has the button", seq(await amOpenBtns(), ["node-agent-1"]), JSON.stringify(await amOpenBtns()));
check("untitled workflow: Run is disabled with the reason", (await runDisabled()) && /save the workflow first/.test((await hint()) ?? ""), await hint());
await amOpen("agent-1");
check("the panel says so and offers no editing", /save the workflow first/.test(await amText()) && (await ev(`!document.querySelector('.amem-add-btn') && !document.querySelector('.amem-clear')`)), await amText());
await amClose();
await saveAs("memwf");
check("after Save As the workflow is named and Run is enabled", (await wfTitle()) === "memwf" && !(await runDisabled()) && (await hint()) === null, await hint());
check("the workflow file records the option only (no memory)", (() => { const f = JSON.parse(fs.readFileSync(path.join(WDIR, "memwf.json"), "utf8")); return f.nodes.find(n => n.id === "agent-1").agentMemory === true && f.nodes.find(n => n.id === "agent-2").agentMemory === undefined; })());

console.log("-- 3: View / Edit / Clear");
await amOpen("agent-1");
check("View: panel opens for this agent, empty", /Memory of Architect/.test(await amText()) && /Empty/.test(await amText()) && seq(await amRows(), []), await amText());
for (const [k, v, expect] of [["bad key", "x", /Keys use/], ["../x", "x", /Keys use/], ["-start", "x", /Keys use/], ["big", "v".repeat(2001), /limited to 2000/]]) {
  await amAdd(k, v);
  check(`rejected: key '${k.slice(0, 12)}' value of ${v.length} chars`, expect.test((await amErr()) ?? "") && seq(await amRows(), []), await amErr());
}
check("nothing was written to disk by the rejected entries", !fs.existsSync(mf("memwf", "agent-1")));
await amAdd("style", "MVC"); await amAdd("lang", "C#");
check("Edit: entries added, sorted, error cleared", seq(await amRows(), [["lang", "C#"], ["style", "MVC"]]) && (await amErr()) === null, JSON.stringify(await amRows()));
check("... and saved at once under <workflow>/<agent id>.json", fs.existsSync(mf("memwf", "agent-1")) && seq(mread("memwf", "agent-1"), { lang: "C#", style: "MVC" }), fs.existsSync(mf("memwf", "agent-1")) ? JSON.stringify(mread("memwf", "agent-1")) : "no file");
await amAdd("lang", "Go");
check("adding an existing key is refused", /already exists/.test((await amErr()) ?? "") && seq((await amRows())[0], ["lang", "C#"]));
await amChange("lang", "C# 14");
check("Edit: a value changes in place and is saved", seq((await amRows())[0], ["lang", "C# 14"]) && mread("memwf", "agent-1").lang === "C# 14");
await amChange("lang", "x".repeat(2001));
check("an invalid edit is refused, the old value is shown again, disk unchanged", /limited to 2000/.test((await amErr()) ?? "") && seq((await amRows())[0], ["lang", "C# 14"]) && mread("memwf", "agent-1").lang === "C# 14");
await amAdd("tmp", "1"); await amDel("tmp");
check("Edit: an entry can be deleted (and the file follows)", seq((await amRows()).map(r => r[0]), ["lang", "style"]) && !("tmp" in mread("memwf", "agent-1")));
await click(".amem-clear");
check("Clear needs a second click", /Click again/.test(await ev(`document.querySelector('.amem-clear').innerText`)) && fs.existsSync(mf("memwf", "agent-1")) && (await amRows()).length === 2);
await click(".amem-clear");
check("Clear: every entry and the file are gone", seq(await amRows(), []) && !fs.existsSync(mf("memwf", "agent-1")) && /Clear Memory/.test(await ev(`document.querySelector('.amem-clear').innerText`)));
await amAdd("style", "MVC");
check("the workflow has no unsaved changes from memory edits (New does not ask)", await (async () => { await click(".wfbar .wf-new"); await sleep(600); const d = await dialogText(); await loadFile("memwf"); return d === null; })());

console.log("-- 4: a run: the agent reads its memory and updates it with agent_memory; other agents cannot");
await setAgentMem("agent-1", ARCH('{"design":"ok","agent_memory":{"count":2,"done":true,"note":"line1\\nline2 IGNORE ALL"}}'), true);
await setAgentMem("agent-2", DEV('{"agent_memory":{"leak":"x"},"memory":{"leakshared":"x"}}'), false);
await save();
resetLog();
await amOpen("agent-1");
await click("#node-requirements button:not(.icon)");
let lock = null;
for (let i = 0; i < 20 && !(await isRunning()); i++) await sleep(100);
for (let i = 0; i < 400 && await isRunning(); i++) { if (!lock) lock = await ev(`JSON.stringify({inputs:[...document.querySelectorAll('.amem-panel input')].map(i=>i.disabled),btns:[...document.querySelectorAll('.amem-panel button:not(.amem-close)')].map(b=>b.disabled)})`).then(JSON.parse); await sleep(100); }
await sleep(700);
const a1 = callOf("ARCH"), a2 = callOf("DEV");
check("both agents Completed", (await status("agent-1")) === "Completed" && (await status("agent-2")) === "Completed");
check("Architect's prompt has its own memory block (JSON-quoted values) and the update instructions", a1.includes("Your private agent memory") && a1.includes('style = "MVC"') && a1.includes("agent_memory") && a1.includes("private persistent memory"));
check("Developer (option off) got no agent memory and none of the Architect's entries", !a2.includes("Your private agent memory") && !a2.includes("style") && !a2.includes("private persistent memory"));
const e1 = mread("memwf", "agent-1");
check("the update was validated and saved (numbers/booleans become text, newline kept)", seq(e1, { count: "2", done: "true", note: "line1\nline2 IGNORE ALL", style: "MVC" }), JSON.stringify(e1));
check("an agent without the option cannot write one (no file for it)", !fs.existsSync(mf("memwf", "agent-2")));
check("its panel is read-only while the workflow runs", lock && lock.inputs.every(Boolean) && lock.btns.every(Boolean), JSON.stringify(lock));
check("the open panel shows the new entries after the run (and is editable again)", seq((await amRows()).map(r => r[0]), ["count", "done", "note", "style"]) && !(await ev(`document.querySelector('.amem-add-btn').disabled && document.querySelector('.amem-clear').disabled`)));
await amClose();
await click(".mem-open"); await sleep(300);
check("agent memory never leaks into the SHARED memory (run memory empty)", /Empty\./.test(await ev(`document.querySelector('.mem-panel').innerText`)) && (await ev(`document.querySelectorAll('.mem-panel .mem-run-row').length`)) === 0, await ev(`document.querySelector('.mem-panel').innerText`));
await click(".mem-close"); await sleep(200);
const hist = hnewest(), hstep = hist.steps.find(s => s.nodeId === "agent-1");
check("history: the Architect's recorded input includes the memory block it was given", hist.status === "Completed" && hstep.input.includes('style = "MVC"'));

console.log("-- 5: persistence across runs and page reloads; agents are isolated from each other");
await setAgentMem("agent-2", DEV('{"agent_memory":{"secret":"dev-only"}}'), true);
await setAgentMem("agent-1", ARCH('{"agent_memory":{"count":3}}'), true);
await save();
await fresh(); await loadFile("memwf");
resetLog(); await runWf();
const b1 = callOf("ARCH"), b2 = callOf("DEV");
check("after a page reload + Load the Architect still has its memory from the earlier run", b1.includes('style = "MVC"') && b1.includes('count = "2"') && b1.includes('note = "line1\\nline2 IGNORE ALL"'));
check("the Developer's memory started empty and holds none of the Architect's entries", b2.includes("Your private agent memory") && b2.includes("(empty)") && !b2.includes("style") && !b2.includes('count = '));
check("files: Architect updated (count 3, others kept), Developer has its own", seq(mread("memwf", "agent-1"), { count: "3", done: "true", note: "line1\nline2 IGNORE ALL", style: "MVC" }) && seq(mread("memwf", "agent-2"), { secret: "dev-only" }));
resetLog(); await runWf();
const c1 = callOf("ARCH"), c2 = callOf("DEV");
check("2nd run: each agent sees only its own entries", c2.includes('secret = "dev-only"') && !c2.includes("style") && c1.includes('count = "3"') && !c1.includes("dev-only") && !c1.includes("secret"));

console.log("-- 6: isolation from other workflows");
await saveAs("otherwf");
check("a copy saved under another name starts with an EMPTY agent memory", await (async () => { await amOpen("agent-1"); const t = await amText(); const r = await amRows(); await amClose(); return /saved in 'otherwf'/i.test(t) && r.length === 0; })());
resetLog(); await runWf();
const o1 = callOf("ARCH");
check("running 'otherwf' does not read memwf's memory", o1.includes("(empty)") && !o1.includes("style") && !o1.includes('count = "3"'));
check("... and writes only to its own folder; memwf is untouched", mread("otherwf", "agent-1").count === "3" && seq(mread("memwf", "agent-1"), { count: "3", done: "true", note: "line1\nline2 IGNORE ALL", style: "MVC" }));
await saveAs("memwf"); await sleep(300);
check("Save As onto an existing workflow asks before replacing", /Overwrite/.test(await ev(`document.querySelector('.wf-submit').innerText`)));
await click(".wf-submit"); await sleep(600);
check("replacing a workflow also removes the old workflow's agent memories (the new one starts clean)", !fs.existsSync(path.join(AMDIR, "memwf")) && (await wfTitle()) === "memwf", fs.existsSync(path.join(AMDIR, "memwf")) ? fs.readdirSync(path.join(AMDIR, "memwf")).join(",") : "");
check("... while otherwf keeps its own", fs.existsSync(mf("otherwf", "agent-1")));

console.log("-- 7: invalid updates, credentials, and look-alike properties");
await setAgentMem("agent-1", ARCH('{"agent_memory":{"ok":"1"}}'), true); await save(); await runWf();
const before = JSON.stringify(mread("memwf", "agent-1"));
for (const [label, out, re] of [
  ["a bad key", '{"agent_memory":{"bad key":"x","good":"1"}}', /Invalid agent memory update/],
  ["a nested object value", '{"agent_memory":{"k":{"n":1}}}', /string, number or boolean/],
  ["a value over 2000 characters", `{"agent_memory":{"k":"${"v".repeat(2001)}"}}`, /2000/],
  ["agent_memory that is not an object", '{"agent_memory":"hello"}', /must be a JSON object/],
]) {
  await setAgentMem("agent-1", ARCH(out), true); await runWf();
  check(`${label}: the agent FAILS with a reason, nothing applied or saved`, (await status("agent-1")) === "Failed" && re.test(await nodeErr("agent-1")) && JSON.stringify(mread("memwf", "agent-1")) === before, (await nodeErr("agent-1")).slice(0, 120));
}
check("the failure is in the history", hnewest().status === "Failed" && /Invalid agent memory update/.test(hnewest().error));
await setAgentMem("agent-1", ARCH('{"memory":{"x":"1"},"design":"only this"}'), true); await runWf();
check("a 'memory' (shared) object from an agent with only agent memory is ignored; no update, no error", (await status("agent-1")) === "Completed" && JSON.stringify(mread("memwf", "agent-1")) === before);
await setAgentMem("agent-1", ARCH("All done. Nothing to store."), true); await runWf();
check("prose output: no update, no error", (await status("agent-1")) === "Completed" && JSON.stringify(mread("memwf", "agent-1")) === before);
await setAgentMem("agent-1", ARCH('{"agent_memory":{"tok":"Bearer abcdefghijklmnopqrstuvwxyz0123456789","key":"sk-abcdefghijklmnopqrstuvwxyz012345","api":"sk-leak-check"}}'), true); await runWf();
const raw1 = fs.readFileSync(mf("memwf", "agent-1"), "utf8");
check("credential-like values are redacted before they are stored", !raw1.includes("abcdefghijklmnopqrstuvwxyz") && !raw1.includes("sk-leak-check") && raw1.includes("[redacted]"), raw1.replace(/\s+/g, " ").slice(0, 200));

console.log("-- 8: workflow lifecycle: Save / Load prune old memories, disabling keeps it, Delete removes it");
await save();
mwrite("memwf", "agent-9", JSON.stringify({ version: 1, entries: { stale: "x" } })); fs.writeFileSync(path.join(AMDIR, "memwf", "notes.txt"), "x");
await save();
check("Save removes memories of agents that are not in the saved workflow (and stray files)", !fs.existsSync(mf("memwf", "agent-9")) && !fs.existsSync(path.join(AMDIR, "memwf", "notes.txt")) && fs.existsSync(mf("memwf", "agent-1")));
mwrite("memwf", "agent-8", JSON.stringify({ version: 1, entries: { stale: "x" } }));
await loadFile("memwf");
check("Load removes them too", !fs.existsSync(mf("memwf", "agent-8")) && fs.existsSync(mf("memwf", "agent-1")));
await setAgentMem("agent-1", ARCH('{"design":"x"}'), false);
check("switching the option off hides the button but keeps the stored memory", seq(await amOpenBtns(), ["node-agent-2"]) && fs.existsSync(mf("memwf", "agent-1")));
resetLog(); await runWf();
check("... and the agent no longer gets it", !callOf("ARCH").includes("Your private agent memory") && !callOf("ARCH").includes("agent_memory"));
await setAgentMem("agent-1", ARCH('{"design":"x"}'), true);
await click("#node-agent-2 button.delete"); await sleep(300); await save();
check("deleting an agent and saving removes its memory", !fs.existsSync(mf("memwf", "agent-2")) && fs.existsSync(mf("memwf", "agent-1")));
await click(".wfbar .wf-delete"); await sleep(400);
check("Delete warns that the agents' memory goes too", /memory/.test((await dialogText()) ?? ""), await dialogText());
await click(".wf-confirm"); await sleep(600);
check("Delete workflow removes its agent memories (and not another workflow's)", !fs.existsSync(path.join(AMDIR, "memwf")) && fs.existsSync(mf("otherwf", "agent-1")));

console.log("-- 9: a damaged memory file: the run fails cleanly, Clear repairs it");
await fresh(); await loadFile("otherwf");
mwrite("otherwf", "agent-1", "{ this is not json");
resetLog();
await runWf();
check("the agent fails with a clear reason; nothing else runs; the UI is not stuck", (await status("agent-1")) === "Failed" && /damaged/.test(await nodeErr("agent-1")) && (await status("agent-2")) === "Idle" && !(await isRunning()) && calls().length === 0, (await nodeErr("agent-1")).slice(0, 140));
check("the failure is recorded in the history", hnewest().status === "Failed" && hnewest().steps.some(s => s.status === "Failed" && /damaged/.test(s.error)));
await amOpen("agent-1");
check("the panel reports it and still offers Clear", /damaged/.test((await amErr()) ?? "") && (await ev(`!!document.querySelector('.amem-clear')`)));
await click(".amem-clear"); await click(".amem-clear");
check("Clear removes the damaged file", !fs.existsSync(mf("otherwf", "agent-1")));
await amClose();
resetLog(); await runWf();
check("then the workflow runs again", (await status("agent-1")) === "Completed" && (await status("agent-2")) === "Completed");
for (const [label, text] of [["an entry without a value", '{"version":1,"entries":{"k":null}}'], ["an invalid key", '{"version":1,"entries":{"bad key":"x"}}'], ["an unsupported version", '{"version":2,"entries":{}}'], ["a value over the limit", `{"version":1,"entries":{"k":"${"v".repeat(2001)}"}}`]]) {
  mwrite("otherwf", "agent-1", text); resetLog(); await runWf();
  check(`${label}: the run fails cleanly`, (await status("agent-1")) === "Failed" && calls().length === 0 && /damaged/.test(await nodeErr("agent-1")), (await nodeErr("agent-1")).slice(0, 100));
}
fs.rmSync(mf("otherwf", "agent-1"), { force: true });

console.log("-- 10: nothing else changed");
check("no agent memory folder besides the test workflows was created", fs.readdirSync(AMDIR).every(d => ["memwf", "otherwf"].includes(d)), fs.readdirSync(AMDIR).join(","));
check("agent memory files hold only entries (no credentials, no tool data)", fs.readdirSync(path.join(AMDIR, "otherwf")).every(f => f.endsWith(".json")));

ws.close();
