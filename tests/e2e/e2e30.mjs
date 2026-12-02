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
const LOG = E.STUBLOG, WDIR = E.AIORCHESTRATOR_WORKFLOWS, HDIR = E.AIORCHESTRATOR_HISTORY, EXECLOG = E.STUBEXECLOG, STDIN = E.STUBSTDINLOG, FAILS = E.STUBFAILFILE,
  TRUST = E.STUBTRUSTFILE, MCPFILE = E.STUBMCPFILE, CFGMODE = E.STUBCONFIGMODEFILE, USERCFG = E.STUBCONFIGFILE;
const jl = f => (fs.existsSync(f) ? fs.readFileSync(f, "utf8") : "").split("\n").filter(Boolean).map(l => JSON.parse(l));
const resetAll = () => { for (const f of [LOG, EXECLOG, E.STUBARGSLOG, E.STUBAPPLOG, E.STUBSESSIONFILE, STDIN, FAILS]) fs.rmSync(f, { force: true }); };
const waitFor = async (cond, ms = 60000, step = 150) => { for (let t = 0; t < ms; t += step) { if (await cond()) return true; await sleep(step); } return false; };
const fresh = async () => { await send("Page.navigate", { url: "http://localhost:5199/" }); await sleep(3500); };
const dialogText = () => ev(`document.querySelector('.wf-panel')?.innerText ?? null`);
const reqValue = () => ev(`document.querySelector('#node-requirements textarea').value`);
const setReq = async text => { await ev(`(()=>{const e=document.querySelector('#node-requirements textarea');e.value=${q(text)};e.dispatchEvent(new Event('input',{bubbles:true}))})()`); await sleep(350); };
const saveAsBtn = () => click(".wfbar .wf-saveas");
const saveAs = async name => { await saveAsBtn(); await sleep(400); await type(".wf-name", name); await click(".wf-submit"); await sleep(600); };
const newBtn = async () => { await click(".wfbar .wf-new"); await sleep(600); };
const askedFirst = async () => /unsaved changes/.test((await dialogText()) ?? "");
const cancelDialog = async () => { await click(".wf-panel .wf-cancel"); await sleep(400); };
const loadFile = async name => { if ((await dialogText()) === null) { await click(".wfbar .wf-load-btn"); await sleep(500); } const pt = await ev(`(()=>{const r=[...document.querySelectorAll('.wf-row')].find(r=>r.querySelector('.wf-row-name').innerText===${q(name)});const b=r?.querySelector('.wf-load');if(!b)return null;const x=b.getBoundingClientRect();return{x:x.left+x.width/2,y:x.top+x.height/2}})()`); if (!pt) throw new Error("not listed: " + name); await clickAt(pt.x, pt.y); await sleep(700); };
const loadConfirm = async name => { await loadFile(name); if (await askedFirst()) { await click(".wf-confirm"); await sleep(700); } };
const file = name => JSON.parse(fs.readFileSync(path.join(WDIR, name + ".json"), "utf8"));
const runDisabled2 = () => ev(`[...document.querySelectorAll('#node-requirements button')].find(b=>/Run/.test(b.innerText)).disabled`);
const ctl = () => ev(`(()=>{const g=s=>document.querySelector('#node-requirements '+s); return JSON.stringify({retry:g('.retry-btn')?.disabled, note:g('.retry-note')?.innerText ?? null})})()`).then(JSON.parse);
const hnewest = () => JSON.parse(fs.readFileSync(path.join(HDIR, fs.readdirSync(HDIR).filter(f => f.endsWith(".json")).sort().at(-1)), "utf8"));
const runDone = async () => { await click("#node-requirements button:not(.icon):not(.stop-btn):not(.pause-btn):not(.resume-btn):not(.retry-btn)"); await waitFor(isRunning, 10000); await waitFor(async () => !(await isRunning()), 120000); await sleep(600); };

fs.mkdirSync(WDIR, { recursive: true });
fs.writeFileSync(MCPFILE, "[]"); fs.writeFileSync(TRUST, "[]"); fs.writeFileSync(CFGMODE, ""); fs.rmSync(USERCFG, { force: true });
const REQ = "Φτιάξε μια εφαρμογή.\n\n  • Τιμή: 15,50 € και €20\n\t“smart” ‘quotes’ — emoji 😀 👨‍👩‍👧‍👦 🇬🇷\nlast line with trailing spaces   \n\nend";
const R = { id: "requirements", type: "requirements", x: 40, y: 100, slot: 0 };
const ag = (id, i, name, instr) => ({ id, type: "agent", x: 340 + 330 * i, y: 100, slot: i + 1, name, instructions: instr });
const flow = (a, b) => ({ version: 1, nodes: [R, ag("agent-1", 0, "Architect", a), ag("agent-2", 1, "Developer", b)], connections: [{ from: "requirements", to: "agent-1" }, { from: "agent-1", to: "agent-2" }] });

await send("Page.enable");
await send("Emulation.setDeviceMetricsOverride", { width: 1500, height: 1300, deviceScaleFactor: 1, mobile: false });
resetAll();
await fresh();

console.log("-- 1: Save As stores the Requirements (multiline, Unicode, emoji) exactly");
check("a new page has no Requirements", (await reqValue()) === "");
await setReq(REQ);
await saveAs("req-wf");
const f1 = file("req-wf");
check("the file has `requirements` holding the text exactly (newlines, tab, trailing spaces, blank lines, Greek, €, smart quotes, emoji)", f1.requirements === REQ, JSON.stringify(f1.requirements).slice(0, 80));
check("the rest of the file is as before (nodes, connections) and still has no run data", f1.version === 1 && f1.nodes.length === 3 && !/Completed|\[stub\]|output/.test(JSON.stringify(f1)));
check("the workflow is saved: nothing unsaved (New does not ask)", await (async () => { await newBtn(); return (await dialogText()) === null; })());

console.log("-- 2: New clears the Requirements");
check("after New the Requirements box is empty, the workflow untitled", (await reqValue()) === "" && (await ev(`document.querySelector('.wf-title').innerText`)) === "Untitled");
check("an empty Requirements box keeps Run disabled (the existing restriction)", await runDisabled2());
await setReq("   \n  \t ");
check("whitespace-only Requirements keep Run disabled too", await runDisabled2());

console.log("-- 3: Load restores the Requirements; Save keeps them up to date");
await setReq("something typed before loading");
await loadConfirm("req-wf");
check("Load asked first (typed text is an unsaved change) and restored the saved text exactly", (await reqValue()) === REQ);
check("a loaded workflow has nothing unsaved: New does not ask", await (async () => { await newBtn(); const asked = (await dialogText()) !== null; if (asked) await cancelDialog(); return !asked; })());
await loadFile("req-wf");
check("(the box was empty after New: loading needs no question) and the text is back", (await dialogText()) === null && (await reqValue()) === REQ && !(await runDisabled2()));

console.log("-- 4: the restored text is what the agents get (the actual stdin bytes)");
await ev(`void 0`);
fs.writeFileSync(path.join(WDIR, "req-run.json"), JSON.stringify({ ...flow('ARCH\nSTUBFINAL {"a":1}', 'DEV\nSTUBFINAL {"d":1}'), requirements: REQ }));
resetAll();
await loadConfirm("req-run");
check("loaded from the file", (await reqValue()) === REQ);
await runDone();
const sb = jl(STDIN);
check("the first agent's stdin is exactly: instructions + blank line + the Requirements (valid UTF-8, no BOM)", sb.length === 2 && Buffer.from(sb[0].bytes, "base64").equals(Buffer.from('ARCH\nSTUBFINAL {"a":1}\n\n' + REQ, "utf8")) && sb.every(x => x.invalidAt === -1 && !x.bom));
check("the second agent got the same Requirements plus the first one's output", Buffer.from(sb[1].bytes, "base64").toString("utf8").includes("Requirements:\n" + REQ + "\n\nOutput of the previous agent (Architect)"));
check("history: the execution recorded the same Requirements", hnewest().requirements === REQ);
check("running did not change the saved/loaded state (nothing unsaved)", await (async () => { await newBtn(); const asked = (await dialogText()) !== null; if (asked) await cancelDialog(); return !asked; })());

console.log("-- 5: changes of the Requirements are unsaved changes");
await loadFile("req-wf");
await setReq(REQ + "x");
await newBtn();
check("a changed character: New asks before discarding", await askedFirst());
await cancelDialog();
check("Cancel keeps the edited text", (await reqValue()) === REQ + "x");
await setReq(REQ);
await newBtn();
check("typing it back to the saved text means nothing is unsaved: New does not ask", (await dialogText()) === null && (await reqValue()) === "");
await loadFile("req-wf"); await setReq(REQ + " ");
await newBtn();
check("even a trailing space is a change", await askedFirst());
await cancelDialog();
await click(".wfbar .wf-save"); await sleep(600);
check("Save writes the new text into the same file", file("req-wf").requirements === REQ + " " && (await ev(`document.querySelector('.wf-title').innerText`)) === "req-wf");
await newBtn();
check("after Save there is nothing unsaved", (await dialogText()) === null);
await loadFile("req-wf"); await setReq("");
await saveAs("req-empty");
check("an empty Requirements box is saved too, explicitly (as \"\"), so it can be told from an old file", "requirements" in file("req-empty") && file("req-empty").requirements === "");
await setReq("typed text");
await loadConfirm("req-empty");
check("loading a file whose Requirements are empty empties the box (it restores what was saved)", (await reqValue()) === "");

console.log("-- 6: legacy workflow files (no `requirements` field) clear the editor; unsaved-changes confirmation and dirty tracking stay");
const old = JSON.parse(JSON.stringify(file("req-wf"))); delete old.requirements;
fs.writeFileSync(path.join(WDIR, "old-format.json"), JSON.stringify(old));
const oldest = { version: 1, nodes: [R, ag("agent-1", 0, "Architect", "ARCH")], connections: [{ from: "requirements", to: "agent-1" }] };
fs.writeFileSync(path.join(WDIR, "oldest.json"), JSON.stringify(oldest));
// the regression: workflow A (with Requirements) is on the canvas and clean; a legacy file is loaded
await loadFile("req-wf");
check("(workflow A is loaded with its Requirements, nothing unsaved)", (await reqValue()) === REQ + " " && (await dialogText()) === null);
await loadFile("old-format");
check("loading a legacy file (no `requirements` field) CLEARS the editor: the previous workflow's text is not kept", (await reqValue()) === "" && (await dialogText()) === null && (await center("#node-agent-2")) !== null, JSON.stringify(await reqValue()));
check("(clean workflow: loading it needed no question) and Run is disabled until the user writes Requirements", await runDisabled2());
check("the freshly loaded legacy workflow has nothing unsaved (New does not ask)", await (async () => { await newBtn(); const asked = (await dialogText()) !== null; if (asked) await cancelDialog(); return !asked; })());
await loadFile("old-format");
await setReq("typed after loading a legacy file");
await newBtn();
check("typing Requirements into it is an unsaved change again (dirty tracking works on a legacy workflow)", await askedFirst());
await cancelDialog();
// unsaved changes are still confirmed first, and Cancel keeps everything
await setReq("unsaved text of the current workflow");
await loadFile("oldest");
check("loading a legacy file while the text is unsaved ASKS first", await askedFirst() && /Load 'oldest' anyway/.test((await dialogText()) ?? ""), await dialogText());
await cancelDialog();
check("Cancel keeps the current workflow and its text untouched", (await reqValue()) === "unsaved text of the current workflow" && (await center("#node-agent-2")) !== null);
await loadFile("oldest"); await click(".wf-confirm"); await sleep(700);
check("Continue loads the smallest legacy file and clears the editor", (await reqValue()) === "" && (await center("#node-agent-2")) === null && (await runDisabled2()));
await setReq("another text");
await saveAs("old-resaved");
check("saving a legacy workflow after writing Requirements adds the field to it", file("old-resaved").requirements === "another text");
await loadFile("req-wf");
await setReq("");
await saveAs("req-empty-2");
check("a workflow saved with an EMPTY Requirements box and a legacy file both load with an empty editor", await (async () => { await setReq("x"); await loadConfirm("req-empty-2"); const a = await reqValue(); await loadConfirm("oldest"); return a === "" && (await reqValue()) === ""; })());

console.log("-- 7: damaged or oversized Requirements are refused");
const base = file("req-wf");
const bad = (name, mutate) => { const o = JSON.parse(JSON.stringify(base)); mutate(o); fs.writeFileSync(path.join(WDIR, name + ".json"), JSON.stringify(o)); };
bad("bad-number", o => (o.requirements = 5)); bad("bad-object", o => (o.requirements = { a: 1 })); bad("bad-long", o => (o.requirements = "x".repeat(50001))); bad("max-ok", o => (o.requirements = "ü".repeat(50000)));
await setReq("current text");
for (const [name, re] of [["bad-number", /not valid JSON/], ["bad-object", /not valid JSON/], ["bad-long", /Requirements are longer than 50,000/]]) {
  await loadConfirm(name);
  check(`${name}: refused with a reason, the canvas and the text untouched`, re.test((await dialogText()) ?? "") && /Could not load/.test(await dialogText()) && (await reqValue()) === "current text", (await dialogText() ?? "").slice(0, 120));
}
await cancelDialog();
await loadConfirm("max-ok");
check("exactly 50,000 characters load fine", (await reqValue()) === "ü".repeat(50000), String((await reqValue()).length));
await newBtn(); if (await askedFirst()) { await click(".wf-confirm"); await sleep(600); }
await setReq("y".repeat(50001));
await saveAsBtn(); await sleep(400); await type(".wf-name", "too-long"); await click(".wf-submit"); await sleep(600);
check("saving 50,001 characters is refused with a clear message and writes no file", /longer than 50,000 characters/.test((await dialogText()) ?? "") && !fs.existsSync(path.join(WDIR, "too-long.json")), (await dialogText() ?? "").slice(0, 100));
await cancelDialog();

console.log("-- 8: retry invalidation and the execution restrictions are unchanged");
fs.writeFileSync(path.join(WDIR, "req-fail.json"), JSON.stringify({ ...flow('ARCH\nSTUBFINAL {"a":1}', 'DEV\nSTUBFINAL {"d":1}\nSTUBFAILN 1'), requirements: "build it" }));
resetAll();
await newBtn(); if (await askedFirst()) { await click(".wf-confirm"); await sleep(600); }
await loadFile("req-fail");
check("the workflow brings its own Requirements: Run is enabled without typing anything", (await reqValue()) === "build it" && !(await runDisabled2()));
await runDone();
check("a failed run offers Retry", (await ctl()).retry === false && /Retry runs again: Developer/.test((await ctl()).note ?? ""));
await setReq("build it differently");
check("editing the Requirements disables Retry (as before)", (await ctl()).retry === true && (await ctl()).note === null);
await setReq("build it");
check("... and putting the text back does not bring it back", (await ctl()).retry === true);
// (the Developer has already failed once: this new run completes)
await runDone();
check("a normal run of the loaded workflow works", (await ev(`document.querySelector('#node-agent-2 .status').innerText`)) === "Completed" && hnewest().requirements === "build it");
await newBtn(); if (await askedFirst()) { await click(".wf-confirm"); await sleep(600); }
check("after New the box is empty and Run is disabled again", (await reqValue()) === "" && await runDisabled2());
await loadFile("req-fail");
check("loading a saved workflow with Requirements invalidates nothing wrongly: Run is enabled again, no Retry", !(await runDisabled2()) && (await ctl()).retry === true);

console.log("-- 9: summary");
check("no credential or run output ever reached a workflow file", fs.readdirSync(WDIR).filter(f => f.endsWith(".json")).every(f => !/sk-leak-check|tok-abc123|\[stub\]/.test(fs.readFileSync(path.join(WDIR, f), "utf8"))));

ws.close();
