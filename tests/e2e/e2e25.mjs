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
const LOG = E.STUBLOG, WDIR = E.AIORCHESTRATOR_WORKFLOWS, WS = E.AIORCHESTRATOR_WSROOT, HDIR = E.AIORCHESTRATOR_HISTORY, EXECLOG = E.STUBEXECLOG, APPLOG = E.STUBAPPLOG,
  TRUST = E.STUBTRUSTFILE, MODE = E.STUBMCPMODEFILE, MCPFILE = E.STUBMCPFILE, CFGMODE = E.STUBCONFIGMODEFILE, USERCFG = E.STUBCONFIGFILE, SESS = E.STUBSESSIONFILE, STDIN = E.STUBSTDINLOG;
const jl = f => (fs.existsSync(f) ? fs.readFileSync(f, "utf8") : "").split("\n").filter(Boolean).map(l => JSON.parse(l));
const resetAll = () => { for (const f of [LOG, EXECLOG, E.STUBARGSLOG, E.STUBWRITELOG, APPLOG, SESS, STDIN]) fs.rmSync(f, { force: true }); };
const fresh = async () => { await send("Page.navigate", { url: "http://localhost:5199/" }); await sleep(3500); };
const setRequirements = async text => ev(`(()=>{const e=document.querySelector('#node-requirements textarea');e.value=${q(text)};e.dispatchEvent(new Event('input',{bubbles:true}))})()`).then(() => sleep(300));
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
const hnewest = () => JSON.parse(fs.readFileSync(path.join(HDIR, fs.readdirSync(HDIR).filter(f => f.endsWith(".json")).sort().at(-1)), "utf8"));

// ---- the test texts: Greek (with tonos / dialytika), the euro sign, smart quotes and dashes, emoji (surrogate pairs, ZWJ sequences, flags), CJK
const GREEK = "Καλημέρα κόσμε! Ελληνικά: ά έ ή ί ό ύ ώ ϊ ΐ ϋ ΰ — ΑΒΓΔΕ αβγδε ς";
const EURO = "Τιμή: 15,50 € και €20 (EUR ≠ $)";
const QUOTES = "“smart double” ‘smart single’ „low“ «guillemets» — em–en … ellipsis ’apostrophe’";
const EMOJI = "😀 🚀 👨‍👩‍👧‍👦 🇬🇷 ✅ ❤️ 👍🏽";
const OTHER = "日本語 中文 ñ ü ß é";
const ALL = [GREEK, EURO, QUOTES, EMOJI, OTHER].join(" | ");

fs.mkdirSync(WS, { recursive: true }); fs.mkdirSync(WDIR, { recursive: true });
fs.writeFileSync(MCPFILE, "[]"); fs.writeFileSync(MODE, ""); fs.writeFileSync(CFGMODE, ""); fs.rmSync(USERCFG, { force: true });

const agent = (id, i, { name, instr, reuse = false }) => ({ id, type: "agent", x: 340 + 300 * i, y: 100, slot: i + 1, name, instructions: instr, ...(reuse ? { reuseSession: true } : {}) });
const R = { id: "requirements", type: "requirements", x: 40, y: 100, slot: 0 };
const con = (from, to) => ({ from, to });
const fin = (tag, text) => `${tag}\nSTUBFINAL ${text}`;                       // the agent's instructions (they are part of its stdin) and its final answer
const A_OUT = `Αρχιτέκτονας: ${GREEK} ${EURO}`, D_OUT = `Developer: ${QUOTES} ${EMOJI}`, T_OUT = `Tester: ${OTHER} ${EURO} ${EMOJI}`;
const A_IN = fin(`ARCH ${GREEK}`, A_OUT), D_IN = fin(`DEV ${QUOTES}`, D_OUT), T_IN = fin(`TEST ${EMOJI}`, T_OUT);
const REQ = `Φτιάξε μια εφαρμογή. ${ALL}`;

const run = async (wf, requirements = REQ) => {
  resetAll();
  const name = "u" + (++n);
  fs.writeFileSync(path.join(WDIR, name + ".json"), JSON.stringify(wf));
  await fresh(); await loadFile(name); await setRequirements(requirements); await runWf();
};
let n = 0;
const stdins = () => jl(STDIN).map(x => ({ ...x, buf: Buffer.from(x.bytes, "base64") }));
const exact = (entry, expectedText) => entry.buf.equals(Buffer.from(expectedText, "utf8"));   // the actual bytes, not a decoded string
const firstLine = e => e.buf.toString("utf8").split("\n")[0];

await send("Page.enable");
await send("Emulation.setDeviceMetricsOverride", { width: 1500, height: 1300, deviceScaleFactor: 1, mobile: false });

console.log("-- 1: stdin is UTF-8 without a BOM: the ACTUAL bytes Codex receives (graph: Architect > Developer)");
await run({ version: 1, nodes: [R, agent("agent-1", 0, { name: "Architect", instr: A_IN }), agent("agent-2", 1, { name: "Developer", instr: D_IN })], connections: [con("requirements", "agent-1"), con("agent-1", "agent-2")] });
let st = stdins();
check("both fake agents ran and completed", st.length === 2 && (await status("agent-1")) === "Completed" && (await status("agent-2")) === "Completed", String(st.length));
check("every byte stream is valid UTF-8 (the real Codex error was: 'input is not valid UTF-8 (invalid byte at offset N)')", st.every(x => x.invalidAt === -1), JSON.stringify(st.map(x => x.invalidAt)));
check("no BOM: the stream does not start with EF BB BF", st.every(x => !x.bom && !(x.buf[0] === 0xEF && x.buf[1] === 0xBB && x.buf[2] === 0xBF)));
check("Architect's stdin is EXACTLY the UTF-8 bytes of  instructions + blank line + requirements (Greek, euro, quotes, emoji, CJK)", exact(st[0], `${A_IN}\n\n${REQ}`), st[0].buf.toString("utf8").slice(0, 120));
check("the emoji are intact 4-byte sequences (F0 9F 98 80 for the first one), the euro sign is E2 82 AC, Greek letters are 2 bytes", st[0].buf.includes(Buffer.from([0xF0, 0x9F, 0x98, 0x80])) && st[0].buf.includes(Buffer.from([0xE2, 0x82, 0xAC])) && st[0].buf.includes(Buffer.from("Καλημέρα", "utf8")) && !st[0].buf.toString("latin1").includes("????"));
check("Developer's stdin carries the Architect's Unicode OUTPUT unchanged (agent-to-agent), byte for byte", exact(st[1], `${D_IN}\n\nRequirements:\n${REQ}\n\nOutput of the previous agent (Architect):\n${A_OUT}`), st[1].buf.toString("utf8").slice(-160));
check("the answer shown on each node is the same text (decoded stdout)", (await nodeText("agent-1")) === A_OUT && (await nodeText("agent-2")) === D_OUT, JSON.stringify([await nodeText("agent-1")]));
const h = hnewest(), s1 = h.steps.find(x => x.nodeId === "agent-1"), s2 = h.steps.find(x => x.nodeId === "agent-2");
check("the Execution History (JSON file, UTF-8) keeps the same text: requirements, inputs, outputs", h.requirements === REQ && s1.input === REQ && s1.output === A_OUT && s2.output === D_OUT && s2.input === `Requirements:\n${REQ}\n\nOutput of the previous agent (Architect):\n${A_OUT}`);
check("the history file on disk has no BOM", (() => { const f = path.join(HDIR, fs.readdirSync(HDIR).filter(x => x.endsWith(".json")).sort().at(-1)); const b = fs.readFileSync(f); return !(b[0] === 0xEF && b[1] === 0xBB); })());

console.log("-- 2: a LOOP with session reuse: the resumed runs (codex exec resume) keep the Unicode too");
await run({ version: 1, nodes: [R, agent("agent-1", 0, { name: "Architect", instr: A_IN }), agent("agent-2", 1, { name: "Developer", instr: D_IN, reuse: true }), agent("agent-3", 2, { name: "Tester", instr: T_IN, reuse: true }),
    { id: "loop", type: "loop", x: 640, y: 400, slot: 9, maxIterations: 2 }],
  connections: [con("requirements", "agent-1"), con("agent-1", "loop"), con("loop", "agent-2"), con("agent-2", "agent-3"), con("agent-3", "loop")] });
st = stdins(); const ex = jl(EXECLOG);
check("5 runs: Architect, then Developer + Tester in 2 iterations (2 of them resumed)", st.length === 5 && ex.filter(x => x.session.resumed).length === 2, `${st.length} runs; ${ex.filter(x => x.session.resumed).length} resumed`);
check("every stdin is valid UTF-8 without a BOM, resumed runs included", st.every(x => x.invalidAt === -1 && !x.bom));
const P = (prev, out) => `Requirements:\n${REQ}\n\nOutput of the previous agent (${prev}):\n${out}`;
check("Architect: instructions + requirements, exactly", exact(st[0], `${A_IN}\n\n${REQ}`));
check("Developer #1 (new session) and Tester #1: exactly instructions + the previous agent's Unicode output", exact(st[1], `${D_IN}\n\n${P("Architect", A_OUT)}`) && exact(st[2], `${T_IN}\n\n${P("Developer", D_OUT)}`));
check("Developer #2 (RESUMED) gets the Tester's output with every character intact, byte for byte", exact(st[3], `${D_IN}\n\n${P("Tester", T_OUT)}`) && ex[3].session.resumed === true && ex[3].argv[1] === "resume", st[3].buf.toString("utf8").slice(-140));
check("Tester #2 (RESUMED) gets the Developer's output with every character intact, byte for byte", exact(st[4], `${T_IN}\n\n${P("Developer", D_OUT)}`) && ex[4].session.resumed === true);
const hl = hnewest().steps.filter(x => x.type === "agent");
check("history of the resumed steps holds the same text; the loop completed", hl.length === 5 && hl[3].output === D_OUT && hl[3].input === P("Tester", T_OUT) && hl[4].output === T_OUT && hnewest().status === "Completed");

console.log("-- 3: stderr and Codex's error messages are decoded as UTF-8 too");
const ERR = `Σφάλμα: ${GREEK} ${EURO} ${QUOTES} ${EMOJI}`;
await run({ version: 1, nodes: [R, agent("agent-1", 0, { name: "Architect", instr: `ARCH\nSTUBSTDERRFAIL ${ERR}` })], connections: [con("requirements", "agent-1")] });
check("text a failing codex writes on stderr (UTF-8) reaches the node and the history unchanged", (await status("agent-1")) === "Failed" && (await nodeText("agent-1")).includes(ERR) && hnewest().steps[0].error.includes(ERR), (await nodeText("agent-1")).slice(0, 200));
const ERR2 = `Αποτυχία JSON: ${EURO} ${EMOJI}`;
await run({ version: 1, nodes: [R, agent("agent-1", 0, { name: "Architect", instr: `ARCH\nSTUBERROR ${ERR2}` })], connections: [con("requirements", "agent-1")] });
check("an error event on stdout (JSON, UTF-8) reaches the node unchanged", (await status("agent-1")) === "Failed" && (await nodeText("agent-1")).includes(ERR2), (await nodeText("agent-1")).slice(0, 200));

console.log("-- 4: Unicode in a workflow that also uses memory, the shared memory block and a Greek workspace folder name");
const GWS = path.join(WS, "έργο-ü uro");   // Greek letters, ü and a space: all allowed in a workspace path (letters of any language)
fs.mkdirSync(GWS, { recursive: true });
fs.writeFileSync(TRUST, "[]");
await run({ version: 1, workspace: GWS, memory: { note: `${GREEK} ${EMOJI}` },
  nodes: [R, { ...agent("agent-1", 0, { name: "Architect", instr: A_IN }), readsMemory: true }], connections: [con("requirements", "agent-1")] });
st = stdins();
check("the shared-memory block (JSON-quoted values with Greek and emoji) is valid UTF-8 and intact", st.length === 1 && st[0].invalidAt === -1 && !st[0].bom && st[0].buf.toString("utf8").includes(`note = "${GREEK} ${EMOJI}"`), st[0]?.buf.toString("utf8").slice(-260));
const cfg = jl(APPLOG).find(x => x.method === "config/read");
check("a workspace folder with Greek letters reaches Codex's config/read request unchanged (UTF-8 JSON on the app server's stdin)", cfg && cfg.params.cwd === GWS && jl(APPLOG).find(x => x.spawned && x.args.includes("-c")).cwd === GWS, JSON.stringify(cfg?.params));
check("... and the agent ran in that folder", jl(EXECLOG)[0]?.cwd === GWS && (await status("agent-1")) === "Completed", JSON.stringify(jl(EXECLOG)[0]?.cwd));

console.log("-- 5: summary");
check("plain ASCII workflows are unchanged (the byte stream equals the ASCII text)", await (async () => { await run({ version: 1, nodes: [R, agent("agent-1", 0, { name: "Architect", instr: 'ARCH\nSTUBFINAL ok' })], connections: [con("requirements", "agent-1")] }, "build a todo app"); const x = stdins(); return x.length === 1 && exact(x[0], "ARCH\nSTUBFINAL ok\n\nbuild a todo app") && !x[0].bom; })());

ws.close();
