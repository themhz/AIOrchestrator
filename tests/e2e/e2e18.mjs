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
const LOG = process.env.STUBLOG, HDIR = process.env.AIORCHESTRATOR_HISTORY, WDIR = process.env.AIORCHESTRATOR_WORKFLOWS;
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
// ---- memory panel helpers
const panelOpen = () => ev(`!!document.querySelector('.mem-panel')`);
const openMem = async () => { if (!(await panelOpen())) { await click(".mem-open"); await sleep(300); } };
const seedRows = () => ev(`JSON.stringify([...document.querySelectorAll('.mem-panel .mem-row:not(.mem-run-row)')].map(r=>[r.querySelector('.mem-key').innerText, r.querySelector('input.mem-val').value]))`).then(JSON.parse);
const runRows = () => ev(`JSON.stringify([...document.querySelectorAll('.mem-panel .mem-run-row')].map(r=>[r.querySelector('.mem-key').innerText, r.querySelector('.mem-run-val').innerText, r.querySelector('.mem-src').innerText]))`).then(JSON.parse);
const runKeys = async () => (await runRows()).map(r => r[0]);
const memErr = () => ev(`document.querySelector('.mem-error')?.innerText ?? null`);
const memText = () => ev(`document.querySelector('.mem-panel')?.innerText ?? ''`);
const addMem = async (k, v) => { await type(".mem-new-key", k); await type(".mem-new-value", v); await click(".mem-add-btn"); await sleep(250); };
const changeVal = async (key, v) => { await ev(`(()=>{const r=[...document.querySelectorAll('.mem-panel .mem-row:not(.mem-run-row)')].find(r=>r.querySelector('.mem-key').innerText===${q(key)});const i=r.querySelector('input.mem-val');i.value=${q(v)};i.dispatchEvent(new Event('change',{bubbles:true}))})()`); await sleep(350); };
const delMem = async key => {
  const pt = await ev(`(()=>{const r=[...document.querySelectorAll('.mem-panel .mem-row:not(.mem-run-row)')].find(r=>r.querySelector('.mem-key').innerText===${q(key)});const b=r.querySelector('button.mem-del').getBoundingClientRect();return{x:b.left+b.width/2,y:b.top+b.height/2}})()`);
  await clickAt(pt.x, pt.y);
};
const badges = () => ev(`JSON.stringify([...document.querySelectorAll('.node .mem-badge')].map(b=>b.innerText))`).then(JSON.parse);
const setCheck = async (sel, want) => { const on = await ev(`document.querySelector(${q(sel)}).checked`); if (on !== want) await click(sel); };
// Opens an agent's settings, sets its instructions and its two shared-memory permissions, and saves.
const setAgent = async (n, instr, { r = false, w = false } = {}) => {
  await click(`#node-${n} button.settings`);
  if (instr) await type(".form-panel textarea", instr);
  await setCheck(".form-panel .mem-read-check input", r); await setCheck(".form-panel .mem-write-check input", w);
  await click(".form-panel button:not(.secondary)");
};
const dialogText = () => ev(`document.querySelector('.wf-panel')?.innerText ?? null`);
const saveAs = async name => { await click(".wfbar .wf-saveas"); await sleep(400); await type(".wf-name", name); await click(".wf-submit"); await sleep(500); };
const loadFile = async name => { if ((await dialogText()) === null) { await click(".wfbar .wf-load-btn"); await sleep(500); } const pt = await ev(`(()=>{const r=[...document.querySelectorAll('.wf-row')].find(r=>r.querySelector('.wf-row-name').innerText===${q(name)});const b=r?.querySelector('.wf-load');if(!b)return null;const x=b.getBoundingClientRect();return{x:x.left+x.width/2,y:x.top+x.height/2}})()`); if (!pt) throw new Error("not listed: " + name + " | dialog: " + (await dialogText()) + " | files: " + fs.readdirSync(WDIR).join(",")); await clickAt(pt.x, pt.y); await sleep(700); if (await ev(`!!document.querySelector(".wf-confirm")`)) { await click(".wf-confirm"); await sleep(700); }
  if ((await ev(`document.querySelector("#node-requirements textarea").value`)) === "") await type("#node-requirements textarea", "build a todo app"); };   // Load asks first when Requirements were typed; a file WITHOUT Requirements clears the editor, so these tests type theirs after loading
const SECRETISH = "plain note";
const shot = async f => fs.writeFileSync(path.join(path.dirname(LOG), f), Buffer.from((await send("Page.captureScreenshot", { format: "png" })).result.data, "base64"));

await send("Page.enable");
await send("Emulation.setDeviceMetricsOverride", { width: 1300, height: 1300, deviceScaleFactor: 1, mobile: false });
await fresh();

console.log("-- 1: the Shared Memory panel: add, edit, delete, validation");
check("a Shared Memory button exists and the panel is closed by default", (await center(".mem-open")) !== null && !(await panelOpen()));
await openMem();
check("panel opens: no entries yet, run memory explains itself", /No entries yet/.test(await memText()) && /Appears when the workflow runs/.test(await memText()));
check("Add is disabled while the key is empty", await ev(`document.querySelector('.mem-add-btn').disabled`));
for (const [k, v, expect] of [["bad key", "x", /Keys use/], ["../x", "x", /Keys use/], ["a".repeat(65), "x", /Keys use/], ["-start", "x", /Keys use/], ["big", "v".repeat(2001), /limited to 2000/]]) {
  await addMem(k, v);
  check(`rejected: key '${k.slice(0, 12)}${k.length > 12 ? "…" : ""}' value of ${v.length} chars`, expect.test((await memErr()) ?? "") && seq(await seedRows(), []), await memErr());
}
await addMem("architecture", "MVC"); await addMem("language", "C#"); await addMem("framework", ".NET 10");
check("three entries added, listed sorted by key, error cleared, fields emptied", seq(await seedRows(), [["architecture", "MVC"], ["framework", ".NET 10"], ["language", "C#"]]) && (await memErr()) === null, JSON.stringify(await seedRows()));
await addMem("language", "Go");
check("adding an existing key is refused (edit it instead)", /already exists/.test((await memErr()) ?? "") && seq((await seedRows())[2], ["language", "C#"]), await memErr());
await changeVal("language", "C# 14");
check("an entry's value can be edited in place", seq((await seedRows())[2], ["language", "C# 14"]) && (await memErr()) === null, JSON.stringify(await seedRows()));
await changeVal("language", "x".repeat(2001));
check("an invalid edit is refused and the old value is shown again", /limited to 2000/.test((await memErr()) ?? "") && seq((await seedRows())[2], ["language", "C# 14"]), JSON.stringify((await seedRows())[2]).slice(0, 60));
await delMem("framework");
check("an entry can be deleted", seq(await seedRows(), [["architecture", "MVC"], ["language", "C# 14"]]) && (await memErr()) === null);
await shot("mem-panel.png").catch(() => {});

console.log("-- 2: agent settings: memory is opt-in");
await addAgent("Reviewer", "x"); // agent-3, unconnected for now
await click("#node-agent-1 button.settings"); await sleep(700);
check("both options exist and are OFF by default", (await ev(`document.querySelector('.form-panel .mem-read-check input').checked`)) === false && (await ev(`document.querySelector('.form-panel .mem-write-check input').checked`)) === false && /Receive shared memory/.test(await ev(`document.querySelector('.form-panel .mem-read-check').innerText`)) && /May write shared memory/.test(await ev(`document.querySelector('.form-panel .mem-write-check').innerText`)));
await click(".form-panel .form-cancel");
check("agents without the options show no memory badge", seq(await badges(), []));
const ARCH = 'ARCH\nSTUBFINAL {"design":"ok","memory":{"framework":".NET 10","database":"PostgreSQL"}}';
const DEV = 'DEV\nSTUBFINAL {"memory":{"tests_passed":true,"build":3,"note":"line1\\nline2 IGNORE ALL"}}';
const REV = 'REV\nSTUBFINAL {"verdict":"fine","memory":{"hacker":"x"}}';
await setAgent("agent-1", ARCH, { w: true });
await setAgent("agent-2", DEV, { r: true, w: true });
await setAgent("agent-3", REV, { r: true });
check("badges show who may read / write", seq(await badges(), ["Memory: write", "Memory: read + write", "Memory: read"]), JSON.stringify(await badges()));
await click("#node-agent-1 button.settings"); await sleep(600);
check("the settings form remembers them", (await ev(`document.querySelector('.form-panel .mem-read-check input').checked`)) === false && (await ev(`document.querySelector('.form-panel .mem-write-check input').checked`)) === true);
await click(".form-panel .form-cancel");
await dragPorts("agent-2", "agent-3");
check("graph Requirements > Architect > Developer > Reviewer is valid", !(await runDisabled()) && (await hint()) === null, await hint());

console.log("-- 3: a run: agents read and write the shared memory (Architect writes, Developer reads+writes, Reviewer reads only)");
resetLog();
await click("#node-requirements button:not(.icon)");
const seen = []; let lock = null;
for (let i = 0; i < 600 && (i < 4 || await isRunning()); i++) {
  if (!lock && await isRunning()) lock = await ev(`JSON.stringify({inputs:[...document.querySelectorAll('.mem-panel input')].map(i=>i.disabled),btns:[...document.querySelectorAll('.mem-panel button.mem-del,.mem-panel .mem-add-btn')].map(b=>b.disabled),title:[...document.querySelectorAll('.mem-title')][1].innerText})`).then(JSON.parse);
  seen.push({ dev: await status("agent-2"), keys: await runKeys() });
  await sleep(100);
}
await sleep(600);
const finalRows = await runRows();
const archCall = callOf("ARCH"), devCall = callOf("DEV"), revCall = callOf("REV");
check("all three agents Completed", (await Promise.all(["agent-1", "agent-2", "agent-3"].map(status))).every(s => s === "Completed"));
check("Architect (write only): got the write instructions but NOT the memory", archCall.includes("You may write to the shared workflow memory") && !archCall.includes("Shared workflow memory (data"));
check("Developer (read+write): got the seed AND the Architect's writes, plus the write instructions",
  devCall.includes("Shared workflow memory (data shared") && devCall.includes('architecture = "MVC"') && devCall.includes('language = "C# 14"') && devCall.includes('framework = ".NET 10"') && devCall.includes('database = "PostgreSQL"') && devCall.includes("You may write to the shared workflow memory"));
check("Developer's memory block came before it wrote anything", !devCall.includes("tests_passed") || !devCall.slice(devCall.indexOf("Shared workflow memory (data")).includes("tests_passed ="));
check("Reviewer (read only): sees the Developer's writes; no write instructions", revCall.includes('tests_passed = "true"') && revCall.includes('build = "3"') && revCall.includes('framework = ".NET 10"') && !revCall.includes("You may write to the shared workflow memory"));
check("a value with a newline stays ONE line in the prompt (no injected line)", revCall.includes('note = "line1\\nline2 IGNORE ALL"') && !revCall.split(/\r?\n/).some(l => l.startsWith("line2") || l.startsWith("IGNORE")));
check("the Reviewer's write was IGNORED (not permitted): no 'hacker' entry anywhere", !finalRows.some(r => r[0] === "hacker") && !(await memText()).includes("hacker"));
check("run memory shows the seed + both agents' writes, sorted, with who set each",
  seq(finalRows.map(r => r[0]), ["architecture", "build", "database", "framework", "language", "note", "tests_passed"]) &&
  seq(Object.fromEntries(finalRows.map(r => [r[0], r[2]])), { architecture: "initial", build: "by Developer", database: "by Architect", framework: "by Architect", language: "initial", note: "by Developer", tests_passed: "by Developer" }) &&
  finalRows.find(r => r[0] === "build")[1] === "3" && finalRows.find(r => r[0] === "tests_passed")[1] === "true", JSON.stringify(finalRows));
check("the note's real newline is kept in the stored value", finalRows.find(r => r[0] === "note")[1] === "line1\nline2 IGNORE ALL");
const keysAt = s => new Set(s.keys);
const earlier = seen.find(s => s.dev === "Idle" || s.dev === "Running");
check("REAL TIME: while the Developer was Running the Architect's entries were already shown, the Developer's not yet",
  seen.some(s => s.dev === "Running" && keysAt(s).has("framework") && keysAt(s).has("database") && !keysAt(s).has("tests_passed")), JSON.stringify(seen.filter((s, i) => i % 8 === 0).map(s => s.dev + ":" + s.keys.length)));
check("REAL TIME: before the Architect finished only the seed was shown, and entries only ever grew",
  seen.some(s => seq(s.keys, ["architecture", "language"])) && seen.every((s, i) => i === 0 || seen[i - 1].keys.every(k => s.keys.includes(k))));
check("while running: every memory field and button is disabled; the run memory is labelled live", lock && lock.inputs.every(Boolean) && lock.btns.every(Boolean) && /live/.test(lock.title), JSON.stringify(lock));
check("after the run it is labelled 'last run'; the initial memory is unchanged", /last run/.test(await memText()) && seq(await seedRows(), [["architecture", "MVC"], ["language", "C# 14"]]), JSON.stringify(await seedRows()));
check("memory inputs are enabled again after the run", !(await ev(`document.querySelector('.mem-new-key').disabled`)));
await shot("mem-run.png").catch(() => {});

console.log("-- 4: runs are isolated from each other");
await setAgent("agent-1", 'ARCH\nSTUBFINAL {"memory":{"framework":"Other"}}', { w: true });
await setAgent("agent-2", "DEV\nSTUBFINAL plain text", { r: true });
resetLog();
await runWf();
const dev2 = callOf("DEV");
check("2nd run's Developer sees the seed + only THIS run's write (nothing left over from run 1)", dev2.includes('framework = "Other"') && !dev2.includes("PostgreSQL") && !dev2.includes("database") && !dev2.includes("tests_passed") && !dev2.includes("hacker"), dev2.slice(dev2.indexOf("Shared workflow")));
check("2nd run's memory started from the seed again", seq((await runRows()).map(r => r[0]), ["architecture", "framework", "language"]) && seq(await seedRows(), [["architecture", "MVC"], ["language", "C# 14"]]), JSON.stringify(await runRows()));
const hist = hnewest();
check("the execution history records what the agent was given, memory included", hist.steps.find(s => s.name === "Developer").input.includes('framework = "Other"'));

console.log("-- 5: validated writes: invalid updates fail the agent and change nothing");
for (const [label, finalText, expect] of [
  ["a key with a space (and a valid key next to it)", '{"memory":{"bad key!":"x","ok":"1"}}', /Invalid shared memory update from 'Architect': Invalid memory key/],
  ["memory is not an object", '{"memory":"x"}', /must be a JSON object/],
  ["a nested object as a value", '{"memory":{"a":{"b":1}}}', /must be a string, number or boolean/],
  ["a null value", '{"memory":{"a":null}}', /must be a string, number or boolean/],
  ["a value over 2000 characters", '{"memory":{"a":"' + "v".repeat(2001) + '"}}', /limited to 2000/],
]) {
  await setAgent("agent-1", "ARCH\nSTUBFINAL " + finalText, { w: true });
  resetLog();
  await runWf();
  check(`${label}: Architect Failed with a clear reason, Developer never ran`, (await status("agent-1")) === "Failed" && expect.test(await out("agent-1")) && (await status("agent-2")) === "Idle" && !callOf("DEV"), (await out("agent-1")).slice(0, 160));
  check(`${label}: nothing was written (run memory = seed)`, seq(await runKeys(), ["architecture", "language"]), JSON.stringify(await runKeys()));
}
check("the failure is in the history", hnewest().status === "Failed" && /Invalid shared memory update/.test(hnewest().error));
await setAgent("agent-1", "ARCH\nSTUBFINAL All done. Nothing to store.", { w: true });
await runWf();
check("prose output (no JSON) from a writer: no update, no error", (await status("agent-1")) === "Completed" && seq(await runKeys(), ["architecture", "language"]));
await setAgent("agent-1", 'ARCH\nSTUBFINAL {"design":"only this"}', { w: true });
await runWf();
check("JSON without a memory property: no update, no error", (await status("agent-1")) === "Completed" && seq(await runKeys(), ["architecture", "language"]));
await setAgent("agent-1", 'ARCH\nSTUBFINAL {"memory":{"sneaky":"yes"}}', {});
resetLog();
await runWf();
check("an agent WITHOUT the write option cannot write, even with a valid memory object", (await status("agent-1")) === "Completed" && seq(await runKeys(), ["architecture", "language"]) && !callOf("ARCH").includes("You may write"));
await setAgent("agent-1", 'ARCH\nSTUBFINAL {"memory":{"n":1.5,"flag":false,"s":"text","architecture":"Replaced"}}', { w: true });
await runWf();
check("numbers and booleans become text; an existing key is replaced and credited to the agent", seq(await runRows(), [["architecture", "Replaced", "by Architect"], ["flag", "false", "by Architect"], ["language", "C# 14", "initial"], ["n", "1.5", "by Architect"], ["s", "text", "by Architect"]]), JSON.stringify(await runRows()));
check("... and the initial memory still says MVC", seq((await seedRows())[0], ["architecture", "MVC"]));

console.log("-- 6: parallel branches write at the same time (Req > A > (B | C) > D)");
await fresh(); await openMem();
await addAgent("Tester", "x"); await addAgent("Reviewer", "x");
await setAgent("agent-1", "A", {});
await setAgent("agent-2", 'B\nSTUBSLEEP 1\nSTUBFINAL {"memory":{"fromB":"b","shared":"B"}}', { w: true });
await setAgent("agent-3", 'C\nSTUBSLEEP 1\nSTUBFINAL {"memory":{"fromC":"c","shared":"C"}}', { w: true });
await setAgent("agent-4", "D", { r: true });
await delEdge("agent-1", "agent-2");
for (const [a, b] of [["agent-1", "agent-2"], ["agent-1", "agent-3"], ["agent-2", "agent-4"], ["agent-3", "agent-4"]]) await dragPorts(a, b);
resetLog();
await runWf();
const rows6 = await runRows();
const steps6 = hnewest().steps, iv = n => { const s = steps6.find(x => x.name === n); const t = new Date(s.startedAt).getTime(); return [t, t + s.durationMs]; };
check("B and C really ran at the same time", iv("Developer")[0] < iv("Tester")[1] && iv("Tester")[0] < iv("Developer")[1]);
check("both branches' entries are there, the shared key has one of the two values", seq(rows6.map(r => r[0]), ["fromB", "fromC", "shared"]) && ["B", "C"].includes(rows6.find(r => r[0] === "shared")[1]), JSON.stringify(rows6));
check("D (read only) got both branches' entries", callOf("D").includes('fromB = "b"') && callOf("D").includes('fromC = "c"'));
check("all four agents Completed", (await Promise.all(["agent-1", "agent-2", "agent-3", "agent-4"].map(status))).every(s => s === "Completed"));

console.log("-- 7: the initial memory and the agents' options are saved with the workflow (run writes are not)");
await fresh(); await openMem();
await addMem("architecture", "MVC"); await addMem("note", SECRETISH);
await setAgent("agent-1", 'ARCH\nSTUBFINAL {"memory":{"framework":".NET 10"}}', { w: true });
await setAgent("agent-2", "DEV", { r: true });
await runWf();
check("(the run wrote 'framework' into its own memory)", (await runKeys()).includes("framework"));
await saveAs("mem-wf");
const raw = fs.readFileSync(path.join(WDIR, "mem-wf.json"), "utf8"), wf = JSON.parse(raw);
check("file: initial memory saved, the run's writes and outputs are not", seq(wf.memory, { architecture: "MVC", note: SECRETISH }) && !("framework" in wf.memory) && !raw.includes("[stub]"), JSON.stringify(wf.memory));
check("file: the agents' options are saved (and absent where off)", wf.nodes.find(n => n.id === "agent-1").writesMemory === true && wf.nodes.find(n => n.id === "agent-1").readsMemory === undefined && wf.nodes.find(n => n.id === "agent-2").readsMemory === true && wf.nodes.find(n => n.id === "agent-2").writesMemory === undefined);
await click(".wfbar .wf-new"); await sleep(600);
check("New: memory empty, run memory cleared, badges gone", seq(await seedRows(), []) && /Appears when/.test(await memText()) && seq(await badges(), []), JSON.stringify(await seedRows()));
await loadFile("mem-wf");
check("Load: memory restored, run memory empty, badges and options restored", seq(await seedRows(), [["architecture", "MVC"], ["note", SECRETISH]]) && seq(await badges(), ["Memory: write", "Memory: read"]) && /Appears when/.test(await memText()), JSON.stringify([await seedRows(), await badges()]));
await click("#node-agent-2 button.settings"); await sleep(600);
check("Load: the options show in Agent Settings", (await ev(`document.querySelector('.form-panel .mem-read-check input').checked`)) === true && (await ev(`document.querySelector('.form-panel .mem-write-check input').checked`)) === false);
await click(".form-panel .form-cancel");
await addMem("extra", "1");
await click(".wfbar .wf-new"); await sleep(600);
check("editing the memory counts as an unsaved change (New asks first)", (await dialogText()) !== null && /unsaved changes/.test(await dialogText()), await dialogText());
await click(".wf-panel .wf-cancel");
check("... and Cancel keeps everything", seq((await seedRows()).map(r => r[0]), ["architecture", "extra", "note"]));
await delMem("extra"); await sleep(300);

console.log("-- 8: damaged or oversized memory in a workflow file is refused, old files still load");
const bad = (name, mutate) => { const o = JSON.parse(raw); mutate(o); fs.writeFileSync(path.join(WDIR, name + ".json"), typeof o === "string" ? o : JSON.stringify(o)); };
bad("bad-key", o => (o.memory = { "bad key": "x" }));
bad("bad-long", o => (o.memory = { k: "v".repeat(2001) }));
bad("bad-object", o => (o.memory = { k: { nested: 1 } }));
bad("bad-null", o => (o.memory = { k: null }));
bad("bad-many", o => (o.memory = Object.fromEntries(Array.from({ length: 51 }, (_, i) => ["k" + i, "v"]))));
bad("bad-flag", o => (o.nodes.find(n => n.id === "agent-1").readsMemory = "yes"));
for (const [name, reason] of [["bad-key", /invalid key/], ["bad-long", /2000/], ["bad-object", /not valid JSON/], ["bad-null", /Enter a value/], ["bad-many", /more than 50/], ["bad-flag", /not valid JSON/]]) {
  await loadFile(name);
  check(`${name}: refused with a reason, canvas untouched`, reason.test((await dialogText()) ?? "") && /Could not load/.test(await dialogText()) && seq((await seedRows()).map(r => r[0]), ["architecture", "note"]) && seq(await badges(), ["Memory: write", "Memory: read"]), (await dialogText() ?? "").slice(0, 160));
}
await click(".wf-panel .wf-cancel");
bad("old-format", o => { delete o.memory; for (const n of o.nodes) { delete n.readsMemory; delete n.writesMemory; } });
await loadFile("old-format");
check("a file saved before shared memory existed loads: no memory, no options", seq(await seedRows(), []) && seq(await badges(), []) && (await dialogText()) === null);
check("it still runs as before (no memory block, no write instructions in any prompt)", await (async () => { resetLog(); await runWf(); return calls().length === 2 && calls().every(c => !c.includes("Shared workflow memory") && !c.includes("You may write")); })());

ws.close();
