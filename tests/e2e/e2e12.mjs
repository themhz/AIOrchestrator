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
const MCPFILE = process.env.STUBMCPFILE, EXECLOG = process.env.STUBLOG;
// Never shown: tool arguments / results / errors, the OUTPUT of commands (SECRET-COMMAND-111) and the text of the reasoning. The command LINE itself ("bash -lc ls")
// used to be on this list; since Live Agent Activity (e2e34) it is shown on purpose, redacted, so it is not a secret any more.
const SECRETS = ["SECRET-ARG-123", "SECRET-RESULT-456", "SECRET-ERR-789", "SECRET-COMMAND-111", "SECRET-REASONING-000", "/etc/secret"];
const srv = (name, type = "stdio") => ({ name, enabled: true, disabled_reason: null, transport: type === "stdio" ? { type, command: "node" } : { type, url: "https://example.invalid/mcp" }, auth_status: "unsupported" });
fs.writeFileSync(MCPFILE, JSON.stringify([srv("files"), srv("docs", "streamable_http")]));

const rows = n => ev(`JSON.stringify([...document.querySelectorAll('#node-${n} .activity-row')].map(r=>r.innerText.replace(/\\s+/g,' ').trim()))`).then(JSON.parse);
const parse = t => { const m = /^(\S+) (\S+) (Running|Completed|Failed) ([\d.]+) (ms|s)$/.exec(t); return m && { server: m[1], tool: m[2], status: m[3], seconds: Number(m[4]) / (m[5] === "ms" ? 1000 : 1), text: t }; };
const leaks = () => ev(`(()=>{const h=document.documentElement.outerHTML+document.body.innerText; return ${JSON.stringify(SECRETS)}.filter(s=>h.includes(s))})()`);
const panelText = n => ev(`document.querySelector('#node-${n} .activity')?.innerText ?? null`);
const setInstr = async (n, text) => { await click(`#node-${n} button.settings`); for (let i = 0; i < 40 && /Loading/.test(await ev(`document.querySelector('.form-panel')?.innerText ?? ''`)); i++) await sleep(150); await sleep(200); await type(".form-panel textarea", text); await click(".form-panel button:not(.secondary)"); };
const selectMcp = async (n, name) => { await click(`#node-${n} button.settings`); for (let i = 0; i < 40 && /Loading/.test(await ev(`document.querySelector('.form-panel')?.innerText ?? ''`)); i++) await sleep(150); await sleep(200);
  const pt = await ev(`(()=>{const l=[...document.querySelectorAll('.form-panel .mcp-check')].find(l=>l.innerText.trim().startsWith(${q(name)}));const r=l.querySelector('input').getBoundingClientRect();return{x:r.left+r.width/2,y:r.top+r.height/2}})()`);
  await clickAt(pt.x, pt.y); await click(".form-panel button:not(.secondary)"); };
const execArgs = async n => ((await out(n)).match(/\[stub\] args: (.*)/) ?? [])[1] ?? "";
const startRun = async () => { fs.rmSync(EXECLOG, { force: true }); await click("#node-requirements button:not(.icon)"); for (let i = 0; i < 20 && !(await isRunning()); i++) await sleep(100); };
const finishRun = async () => { for (let i = 0; i < 200 && await isRunning(); i++) await sleep(150); await sleep(300); };

await send("Page.enable");
await send("Emulation.setDeviceMetricsOverride", { width: 1300, height: 1000, deviceScaleFactor: 1, mobile: false });
await send("Page.navigate", { url: "http://localhost:5199/" });
await sleep(4000);
await type("#node-requirements textarea", "build a todo app");

console.log("-- 1: Activity panel on every agent node");
check("both agent nodes have an Activity panel that starts empty", (await panelText("agent-1")) && /^ACTIVITY[\s\S]*No MCP tool calls$/i.test(await panelText("agent-1")) && /No MCP tool calls/.test(await panelText("agent-2")), await panelText("agent-1"));
await setInstr("agent-1", "ARCH\nSTUBTOOL files read_file 1.2\nSTUBTOOL docs search 0.7 fail");
await selectMcp("agent-1", "files");
await setInstr("agent-2", "DEV");
await ev(`1`);

console.log("-- 2: live activity during a run");
await startRun();
const snaps = []; let leaked = [];
for (let i = 0; i < 300 && await isRunning(); i++) {
  const r = await rows("agent-1"); const s = JSON.stringify(r);
  if (snaps.at(-1)?.s !== s) snaps.push({ s, r: r.map(parse) });
  if (i % 3 === 0) leaked = leaked.concat(await leaks());
  await sleep(100);
}
await finishRun();
const fin = (await rows("agent-1")).map(parse);
console.log("   final rows:", JSON.stringify(fin.map(x => x?.text)));
const seq = snaps.flatMap(x => x.r.filter(Boolean).map(y => `${y.tool}:${y.status}`));
const readRunning = snaps.flatMap(x => x.r.filter(y => y?.tool === "read_file" && y.status === "Running"));
check("read_file shown as Running first", seq[0] === "read_file:Running", seq.join(" "));
check("the running duration is live (several different elapsed values)", new Set(readRunning.map(y => y.text)).size >= 2, JSON.stringify(readRunning.map(y => y.text)));
check("then Completed, with its duration (~1.2 s)", fin[0]?.server === "files" && fin[0]?.tool === "read_file" && fin[0]?.status === "Completed" && fin[0].seconds >= 1.0 && fin[0].seconds <= 2.5, fin[0]?.text);
check("second call (docs/search) appears after the first, Running then Failed (~0.7 s)", seq.indexOf("search:Running") > seq.indexOf("read_file:Completed") && fin[1]?.server === "docs" && fin[1]?.tool === "search" && fin[1]?.status === "Failed" && fin[1].seconds >= 0.5 && fin[1].seconds <= 1.8, fin[1]?.text + " | " + seq.join(" "));
check("only MCP tool calls are listed (reasoning/command events ignored): exactly 2 rows", fin.length === 2);
check("a failed tool call does not fail the agent", (await status("agent-1")) === "Completed" && (await status("agent-2")) === "Completed");
check("the Developer made no tool calls", /No MCP tool calls/.test(await panelText("agent-2")));
check("arguments, results and errors of tool calls are never shown (rows are name/status/duration only)", fin.every(x => x && x.text === `${x.server} ${x.tool} ${x.status} ${x.text.split(" ").slice(3).join(" ")}`) && leaked.length === 0 && (await leaks()).length === 0, JSON.stringify([...new Set(leaked), ...(await leaks())]));

console.log("-- 3: final response, authentication, isolation and sandbox are preserved");
const arch = await out("agent-1"), dev = await out("agent-2");
check("final response = the last agent_message (not the raw event stream)", arch.startsWith("[stub] args:") && arch.includes("[stub] stdin:") && arch.includes("ARCH") && !/"type":\s*"(item|thread|turn)/.test(arch) && !arch.includes("this line is not JSON"), arch.slice(0, 80));
check("the next agent got that final response", dev.includes("Output of the previous agent (Architect)") && dev.includes("[stub] stdin:") && dev.includes("build a todo app"));
const a1 = await execArgs("agent-1"), a2 = await execArgs("agent-2");
console.log("   agent-1:", a1);
check("exec uses --json and keeps the read-only sandbox", /^exec .*--json --sandbox read-only --skip-git-repo-check --color never -$/.test(a1) && /--sandbox read-only/.test(a2), a1);
check("MCP isolation still applied: 'docs' (unselected) and 'files' (selected but no tool permitted) are disabled for the Architect", a1.includes("mcp_servers.docs.enabled=false") && a1.includes("mcp_servers.files.enabled=false"));
check("the Developer (none selected) has both disabled", a2.includes("mcp_servers.docs.enabled=false") && a2.includes("mcp_servers.files.enabled=false"));

console.log("-- 4: failures");
await setInstr("agent-2", "DEV\nSTUBTOOL files list_dir 0.3\nSTUBERROR model exploded");
await startRun(); await finishRun();
check("turn.failed event => agent Failed with codex's message (and exit code)", (await status("agent-2")) === "Failed" && /codex exec failed \(exit 1\)/.test(await out("agent-2")) && /model exploded/.test(await out("agent-2")), (await out("agent-2")).slice(0, 120));
check("the Architect still Completed; the failed agent keeps the calls it made", (await status("agent-1")) === "Completed" && /list_dir Completed/.test((await rows("agent-2")).join()), JSON.stringify(await rows("agent-2")));
check("the failure text contains no tool data / raw events", (await leaks()).length === 0 && !/"type"/.test(await out("agent-2")));
await setInstr("agent-2", "DEV\nSTUBNOFINAL");
await startRun(); await finishRun();
check("no final agent_message => Failed with a clear reason", (await status("agent-2")) === "Failed" && /without a final response/.test(await out("agent-2")), await out("agent-2"));
await setInstr("agent-2", "DEV FAILME\nSTUBTOOL files x 0.2");
await startRun(); await finishRun();
check("non-zero exit (stderr) still reported as before", (await status("agent-2")) === "Failed" && /codex exec failed \(exit 3\)/.test(await out("agent-2")) && /simulated failure/.test(await out("agent-2")));

console.log("-- 5: a new run starts with a clean Activity panel");
await setInstr("agent-2", "DEV");
await startRun();
await sleep(300);
check("activity of the previous run is cleared at the start of the run", /No MCP tool calls/.test(await panelText("agent-1")) && /No MCP tool calls/.test(await panelText("agent-2")), await panelText("agent-1"));
await finishRun();
check("and fills again", (await rows("agent-1")).length === 2 && (await status("agent-2")) === "Completed");
check("nothing sensitive anywhere on the page after all runs", (await leaks()).length === 0);
ws.close();
