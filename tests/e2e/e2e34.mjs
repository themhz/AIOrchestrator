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
const LOG = E.STUBLOG, WDIR = E.AIORCHESTRATOR_WORKFLOWS, HDIR = E.AIORCHESTRATOR_HISTORY, EXECLOG = E.STUBEXECLOG, APPLOG = E.STUBAPPLOG, PIDS = E.STUBPIDFILE, FAILS = E.STUBFAILFILE, WSROOT = E.AIORCHESTRATOR_WSROOT,
  TRUST = E.STUBTRUSTFILE, MCPFILE = E.STUBMCPFILE, CFGMODE = E.STUBCONFIGMODEFILE, USERCFG = E.STUBCONFIGFILE, SESS = E.STUBSESSIONFILE;
const seq = (a, b) => JSON.stringify(a) === JSON.stringify(b);
const jl = f => (fs.existsSync(f) ? fs.readFileSync(f, "utf8") : "").split("\n").filter(Boolean).map(l => JSON.parse(l));
const resetAll = () => { for (const f of [LOG, EXECLOG, E.STUBARGSLOG, E.STUBWRITELOG, APPLOG, SESS, PIDS, FAILS]) fs.rmSync(f, { force: true }); };
const waitFor = async (cond, ms = 60000, step = 150) => { for (let t = 0; t < ms; t += step) { if (await cond()) return true; await sleep(step); } return false; };
const fresh = async () => { await send("Page.navigate", { url: "http://localhost:5199/" }); await sleep(3500); await type("#node-requirements textarea", "build a todo app"); };
const dialogText = () => ev(`document.querySelector('.wf-panel')?.innerText ?? null`);
const loadFile = async name => { if ((await dialogText()) === null) { await click(".wfbar .wf-load-btn"); await sleep(500); } const pt = await ev(`(()=>{const r=[...document.querySelectorAll('.wf-row')].find(r=>r.querySelector('.wf-row-name').innerText===${q(name)});const b=r?.querySelector('.wf-load');if(!b)return null;const x=b.getBoundingClientRect();return{x:x.left+x.width/2,y:x.top+x.height/2}})()`); if (!pt) throw new Error("not listed: " + name); await clickAt(pt.x, pt.y); await sleep(700); if (await ev(`!!document.querySelector(".wf-confirm")`)) { await click(".wf-confirm"); await sleep(700); }
  if ((await ev(`document.querySelector("#node-requirements textarea").value`)) === "") await type("#node-requirements textarea", "build a todo app"); };   // Load asks first when Requirements were typed; a file WITHOUT Requirements clears the editor, so these tests type theirs after loading
const nodeText = n => ev(`document.querySelector('#node-${n} pre').innerText`);
const st = n => ev(`document.querySelector('#node-${n} .status')?.innerText ?? null`);
const ctl = () => ev(`(()=>{const g=s=>document.querySelector('#node-requirements '+s); const run=[...document.querySelectorAll('#node-requirements button')].find(b=>/Run/.test(b.innerText)); return JSON.stringify({run:run.innerText, runDisabled:run.disabled, retry:g('.retry-btn')?.disabled, pause:g('.pause-btn')?.disabled, resume:g('.resume-btn')?.disabled, stop:g('.stop-btn')?.disabled, note:g('.retry-note')?.innerText ?? null})})()`).then(JSON.parse);
const txt = sel => ev(`(document.querySelector(${q(sel)})?.innerText ?? null)`).then(t => t && t.replace(/\s+/g, " ").trim());
const hfiles = () => fs.readdirSync(HDIR).filter(f => f.endsWith(".json")).sort();
const hnewest = () => JSON.parse(fs.readFileSync(path.join(HDIR, hfiles().at(-1)), "utf8"));
const calls = () => (fs.existsSync(LOG) ? fs.readFileSync(LOG, "utf8") : "").split("===CALL===").slice(1).map(s => s.replace(/^\r?\n/, ""));
const execAgents = () => jl(EXECLOG).map(x => x.agent);
const count = name => execAgents().filter(a => a === name).length;
const settled = async () => !(await ctl()).run.includes("Running");

fs.mkdirSync(WSROOT, { recursive: true }); fs.mkdirSync(WDIR, { recursive: true });
fs.writeFileSync(MCPFILE, "[]"); fs.writeFileSync(TRUST, "[]"); fs.writeFileSync(CFGMODE, ""); fs.rmSync(USERCFG, { force: true });
// ---- Live Agent Activity -------------------------------------------------------------------------------------------------------------
// What Codex REPORTS while an agent runs (messages, commands, file changes, plan, web search, MCP calls) is shown live per agent: the current
// activity with the elapsed time, and an expandable, scrollable list. Only observed events; credentials redacted; at most 200 events kept;
// everything is kept in the Execution History.
const R = { id: "requirements", type: "requirements", x: 40, y: 100, slot: 0 };
const ag = (id, i, name, instr, extra = {}) => ({ id, type: "agent", x: 340 + 330 * (i % 3), y: 100 + 450 * Math.floor(i / 3), slot: i + 1, name, instructions: instr, ...extra });
const con = (from, to, port) => (port ? { from, to, port } : { from, to });
let n = 0;
const load = async wf => { const name = "live" + (++n); fs.writeFileSync(path.join(WDIR, name + ".json"), JSON.stringify(wf)); resetAll(); await fresh(); await loadFile(name); return name; };
const startRun = async () => { await click("#node-requirements button:not(.icon):not(.stop-btn):not(.pause-btn):not(.resume-btn):not(.retry-btn):not(.continue-btn)"); await waitFor(async () => !(await settled()), 10000); };
const finish = async () => { await waitFor(settled, 120000); await sleep(700); };
const run = async () => { await startRun(); await finish(); };
const doRetry = async () => { await click("#node-requirements .retry-btn"); await waitFor(async () => !(await settled()), 10000); await finish(); };
const secs = t => { const m = /^([\d.]+) (ms|s)$/.exec((t ?? "").trim()); return m ? Number(m[1]) / (m[2] === "ms" ? 1000 : 1) : null; };
// the live-activity state of one agent node, read from the page
const live = n => ev(`(()=>{const nd=document.querySelector('#node-${n}'); const now=nd.querySelector('.live-now'); const d=nd.querySelector('.live-activity'); const ul=nd.querySelector('.live-log');
  return JSON.stringify({ now: now ? { state: now.querySelector('.live-state').textContent.trim(), cls: now.querySelector('.live-state').className, text: now.querySelector('.live-text').textContent.trim(), elapsed: now.querySelector('.live-elapsed').textContent.trim() } : null,
    summary: nd.querySelector('.live-activity > summary')?.textContent.trim() ?? null, open: d?.open ?? null,
    scroll: ul ? { top: ul.scrollTop, height: ul.scrollHeight, client: ul.clientHeight, overflowY: getComputedStyle(ul).overflowY, stick: ul.dataset.stick ?? null } : null,
    rows: [...nd.querySelectorAll('.live-log .live-ev')].map(li => ({ kind: li.querySelector('.live-k').textContent.trim(), text: li.querySelector('.live-x').textContent.trim(), detail: li.querySelector('.live-d')?.textContent.trim() ?? null, status: li.querySelector('.live-s').textContent.trim(), cls: li.className, t: li.querySelector('.live-t').textContent.trim() })) })})()`).then(JSON.parse);
const mcpRows = n => ev(`JSON.stringify([...document.querySelectorAll('#node-${n} .activity-row')].map(r=>r.innerText.replace(/\\s+/g,' ').trim()))`).then(JSON.parse);
const openLive = async n => { const o = await ev(`document.querySelector('#node-${n} .live-activity')?.open`); if (!o) await click(`#node-${n} .live-activity > summary`); await sleep(300); };
const pageText = () => ev(`document.documentElement.outerHTML + "\\n" + document.body.innerText`);
// things that must never appear on the page or in a history file: the OUTPUT of commands, reasoning text, tool arguments and results
const NEVER = ["SECRET-CMDOUT-222", "SECRET-COMMAND-111", "SECRET-REASONING-000", "SECRET-ARG-123", "SECRET-RESULT-456", "SECRET-ERR-789", "/etc/secret"];
const leaks = async () => { const t = await pageText(); return NEVER.filter(s => t.includes(s)); };
const historyFiles = () => hfiles().map(f => fs.readFileSync(path.join(HDIR, f), "utf8"));
const hStep = (name, i = 0) => hnewest().steps.filter(s => s.type === "agent" && s.name === name)[i];

await send("Page.enable");
await send("Emulation.setDeviceMetricsOverride", { width: 1500, height: 1300, deviceScaleFactor: 1, mobile: false });

console.log("-- 1: one agent: messages, commands, file changes, plan and search are shown live, with the current activity and the elapsed time");
const ARCH = ["ARCH", "STUBMSG Starting the work", "STUBCMD 3 0 dotnet build", "STUBFILE update src/App.cs", "STUBFILE add docs/notes.md", "STUBPLAN 1 3", "STUBSEARCH dotnet 10 release notes", "STUBFINAL Done: plan ready"].join("\n");
await load({ version: 1, nodes: [R, ag("agent-1", 0, "Architect", ARCH)], connections: [con("requirements", "agent-1")] });
let l = await live("agent-1");
check("before any run there is no activity block (nothing is shown that has not happened)", l.now === null && l.summary === null && l.rows.length === 0, JSON.stringify(l.now));
await startRun();
const snaps = [];
let sawRunning = null, early = null;
for (let i = 0; i < 400 && !(await settled()); i++) {
  const s = await live("agent-1");
  snaps.push(s);
  if (s.now && /^Running command: dotnet build/.test(s.now.text) && !sawRunning) sawRunning = s;
  if (s.now && /^Running command: dotnet build/.test(s.now.text) && !early) early = s;
  await sleep(120);
}
await finish();
check("while the command runs the block says Now: 'Running command: dotnet build', and the agent is still Running", !!sawRunning && sawRunning.now.state === "Now" && /running/.test(sawRunning.now.cls), JSON.stringify(sawRunning?.now));
const elapsed = snaps.filter(s => s.now?.state === "Now").map(s => secs(s.now.elapsed)).filter(x => x !== null);
check("the elapsed time is live: it grows while the agent runs (several distinct, non-decreasing values)", new Set(elapsed).size >= 4 && elapsed.every((x, i) => i === 0 || x >= elapsed[i - 1]), JSON.stringify(elapsed.slice(0, 12)));
const earlyRows = early?.rows.map(r => r.kind + ":" + r.text) ?? [];
check("events appear AS they happen: while the build still runs, the earlier events (reasoning, the first command, the message) are already listed", ["Reasoning:Reasoning", "Command:bash -lc ls", "Message:Starting the work", "Command:dotnet build"].every(x => earlyRows.includes(x)) && !earlyRows.some(x => x.startsWith("Files:") || x.startsWith("Plan:")), JSON.stringify(earlyRows));
check("... and the running command is marked as running in the list", early?.rows.find(r => r.text === "dotnet build")?.status === "running…", JSON.stringify(early?.rows.find(r => r.text === "dotnet build")));
l = await live("agent-1");
const kinds = l.rows.map(r => r.kind);
check("the finished list has exactly the observed events, in order (a started + completed command is ONE row)", seq(kinds, ["Session", "Turn", "Reasoning", "Command", "Message", "Command", "Files", "Files", "Plan", "Web search", "Message"]), JSON.stringify(kinds));
const row = (k, t) => l.rows.find(r => r.kind === k && r.text.startsWith(t));
check("the commands: the line as reported, completed with how long it took (the build ~3 s)", row("Command", "bash -lc ls")?.status !== "running…" && secs(row("Command", "dotnet build")?.status) >= 2.5 && secs(row("Command", "dotnet build")?.status) <= 6, JSON.stringify(row("Command", "dotnet build")));
check("file changes show the kind and the path; the plan shows its progress; the search shows the query", !!row("Files", "update src/App.cs") && !!row("Files", "add docs/notes.md") && row("Plan", "Plan: 1 of 3 steps done")?.detail === "✓ step 1 · step 2 · step 3" && !!row("Web search", "dotnet 10 release notes"), JSON.stringify(l.rows.map(r => [r.kind, r.text, r.detail])));
check("the session and turn events carry what Codex reported (8 characters of the session id; the turn completed with its tokens)", /^Session [0-9a-f]{8}$/.test(l.rows[0].text) && l.rows[1].text === "Turn 1 completed" && /input 1 · cached 0 · output 1/.test(l.rows[1].detail ?? ""), JSON.stringify(l.rows.slice(0, 2)));
check("after the run the block says Last, with the final elapsed time, and the final message is listed", l.now.state === "Last" && secs(l.now.elapsed) >= 3 && l.rows.at(-1).kind === "Message" && l.rows.at(-1).text.includes("Done"), JSON.stringify(l.now));
const e1 = (await live("agent-1")).now.elapsed; await sleep(1300);
check("the elapsed time is frozen once the run is over", (await live("agent-1")).now.elapsed === e1, e1);
check("the existing MCP Activity panel is untouched (no MCP tool calls were made)", /No MCP tool calls/.test(await ev(`document.querySelector('#node-agent-1 .activity').innerText`)));
check("the activity list is collapsed by default (expandable) and the summary counts the events", l.open === false && /^Live activity \(11 events\)$/.test(l.summary), l.summary);
await openLive("agent-1");
l = await live("agent-1");
check("it opens on click and shows the list", l.open === true && l.rows.length === 11 && await ev(`document.querySelector('#node-agent-1 .live-log').offsetHeight > 0`));
check("NEVER shown: the output of commands, the reasoning text (not on the page at all)", (await leaks()).length === 0, JSON.stringify(await leaks()));
const hist = hnewest(), acts = hStep("Architect").activity;
check("the Execution History keeps the activity of the run: the same events, with kind, status and duration", hist.status === "Completed" && acts?.length === 11 && seq(acts.map(a => a.kind), ["Session", "Turn", "Reasoning", "Command", "Message", "Command", "FileChange", "FileChange", "Plan", "Search", "Message"]) && acts.find(a => a.text === "dotnet build").durationMs >= 2500 && acts.every(a => a.status), JSON.stringify(acts?.map(a => [a.kind, a.status])));
check("no history file contains the output of a command, reasoning text or tool data", historyFiles().every(t => NEVER.every(s => !t.includes(s))));
await click(".hist-open"); await sleep(500); await click(".hist-row .hist-view"); await sleep(600);
const hv = await ev(`(()=>{const d=document.querySelector('.hist-panel .hist-activity'); if(!d) return null; return JSON.stringify({summary:d.querySelector('summary').innerText, rows:[...d.querySelectorAll('.live-ev')].map(li=>li.textContent.replace(/\\s+/g,' ').trim())})})()`).then(x => x && JSON.parse(x));
check("the History view shows it too (an expandable Activity list in the step)", hv?.summary === "Activity (11 events)" && hv.rows.length === 11 && hv.rows.some(r => /Command dotnet build/.test(r)) && hv.rows.some(r => /Files update src\/App\.cs/.test(r)), JSON.stringify(hv?.rows?.slice(0, 3)));
await click(".hist-close"); await sleep(300);

console.log("-- 2: credentials are redacted before anything is shown or stored");
await load({ version: 1, nodes: [R, ag("agent-1", 0, "Architect", "ARCH\nSTUBSECRETCMD\nSTUBMSG my password=hunter2 is long\nSTUBFINAL ok")], connections: [con("requirements", "agent-1")] });
await run();
await openLive("agent-1");
l = await live("agent-1");
const cmd = l.rows.find(r => r.text.startsWith("curl"))?.text ?? "";
const CREDS = ["abcdefghijklmnopqrstuvwxyz0123456789", "hunter2secret", "p4ssw0rd", "topsecretvalue123"];   // in the fake Codex's command: nowhere else
check("a command with a bearer token, --token, a password in a URL and an API key is shown with every credential replaced by [redacted]", cmd.startsWith("curl") && cmd.includes("[redacted]") && cmd.includes("example.com"), cmd);
const page2 = await pageText();
check("the page never contains any of those credentials (not in the list, not anywhere in the page)", CREDS.every(c => !page2.includes(c)));
check("a message with a password is redacted too", l.rows.some(r => r.kind === "Message" && r.text === "my password=[redacted] is long"), JSON.stringify(l.rows.filter(r => r.kind === "Message").map(r => r.text)));
check("nothing stored in the Execution History contains a credential (the agent's own message with a password is redacted in its activity too)", historyFiles().every(t => CREDS.every(c => !t.includes(c))) && hStep("Architect").activity.some(a => a.text.startsWith("curl") && a.text.includes("[redacted]")) && hStep("Architect").activity.every(a => !a.text.includes("hunter2")) && l.rows.every(r => !r.text.includes("hunter2")));

console.log("-- 3: the list is scrollable, follows the newest event, and only the newest 200 events are kept");
await load({ version: 1, nodes: [R, ag("agent-1", 0, "Architect", "ARCH\nSTUBMANY 260\nSTUBCMD 2 0 long-build\nSTUBFINAL finished")], connections: [con("requirements", "agent-1")] });
await startRun();
await waitFor(async () => /Running command: long-build/.test((await live("agent-1")).now?.text ?? ""), 30000);
await openLive("agent-1");
l = await live("agent-1");
check("while the agent still runs: the list is open, scrollable (own height, overflow-y auto) and already showing the newest event at the bottom", l.open === true && l.scroll.overflowY === "auto" && l.scroll.height > l.scroll.client && l.scroll.top + l.scroll.client >= l.scroll.height - 3, JSON.stringify(l.scroll));
await finish();
l = await live("agent-1");
const m = /^Live activity \((\d+) \+ (\d+) earlier events\)$/.exec(l.summary ?? "");
check("the summary says how many events are kept (200) and how many earlier ones were not kept", !!m && Number(m[1]) === 200 && Number(m[2]) >= 60, l.summary);
check("exactly 200 rows are kept: the NEWEST ones (the first events, such as the session, are gone; the last message is there)", l.rows.length === 200 && !l.rows.some(r => r.kind === "Session") && l.rows.at(-1).kind === "Message" && l.rows.some(r => r.text === "long-build"), JSON.stringify(l.rows.slice(0, 2)));
check("still following the newest event after the run (the bottom of the list is in view)", l.scroll.top + l.scroll.client >= l.scroll.height - 3, JSON.stringify(l.scroll));
await ev(`(()=>{const u=document.querySelector('#node-agent-1 .live-log'); u.scrollTop = 0; })()`); await sleep(400);
await type("#node-requirements textarea", "build a todo app, but different"); await sleep(500);   // a re-render of the page
l = await live("agent-1");
check("when the user scrolls up to read, a re-render does not pull the list back down (the position is kept)", l.scroll.top === 0 && l.scroll.stick === "0", JSON.stringify(l.scroll));
await ev(`(()=>{const u=document.querySelector('#node-agent-1 .live-log'); u.scrollTop = u.scrollHeight; })()`); await sleep(400);
check("scrolling back to the bottom makes it follow again", (await live("agent-1")).scroll.stick === "1");
const stored = hStep("Architect");
check("the history keeps the same 200 events and records how many earlier ones were dropped", stored.activity.length === 200 && stored.activityDropped === Number(m[2]) && stored.activity.at(-1).kind === "Message", `${stored.activity.length} kept, dropped in history ${stored.activityDropped}, shown in the panel ${m[2]}`);
check("the history file stays small (well under 200 KB for this chatty run)", fs.statSync(path.join(HDIR, hfiles().at(-1))).size < 200_000, String(fs.statSync(path.join(HDIR, hfiles().at(-1))).size));

console.log("-- 4: a loop with session reuse: each iteration starts a clean list; the history keeps every iteration's events");
const loopWf = {
  version: 1,
  nodes: [R, ag("agent-1", 0, "Architect", "ARCH\nSTUBMSG architect-note"),
    ag("agent-2", 1, "Developer", "DEV\nSTUBMSG developer-note\nSTUBCMD 2 0 build-step", { reuseSession: true }),
    ag("agent-3", 2, "Reviewer", "REV\nSTUBAPPROVEAT 99"),
    { id: "if-1", type: "if", x: 340, y: 550, slot: 5, field: "approved", operator: "equals", value: "true" },
    { id: "loop", type: "loop", x: 700, y: 550, slot: 9, maxIterations: 2 }],
  connections: [con("requirements", "agent-1"), con("agent-1", "loop"), con("loop", "agent-2"), con("agent-2", "agent-3"), con("agent-3", "if-1"), con("if-1", "loop", "false")],
};
await load(loopWf);
await startRun();
let maxNotes = 0, sawSecondIteration = false, iterationText = "";
for (let i = 0; i < 600 && !(await settled()); i++) {
  const s = await live("agent-2");
  const notes = s.rows.filter(r => r.text === "developer-note").length;
  maxNotes = Math.max(maxNotes, notes);
  iterationText = (await ev(`document.querySelector('#node-loop .iteration')?.innerText ?? ''`)) || iterationText;
  if (/Iteration 2\/2/.test(iterationText) && s.now && /Running command: build-step/.test(s.now.text)) sawSecondIteration = true;
  await sleep(150);
}
await finish();
check("the Developer's list never mixes iterations: at no moment did it show the 'developer-note' of two iterations at once", maxNotes <= 1, String(maxNotes));
check("... and during iteration 2 its own command was shown as Running (the list of iteration 1 was replaced)", sawSecondIteration);
l = await live("agent-2");
check("after the run it shows the events of the LAST iteration only (one note, one build-step)", l.rows.filter(r => r.text === "developer-note").length === 1 && l.rows.filter(r => r.text === "build-step").length === 1, JSON.stringify(l.rows.map(r => r.text)));
const nodeSession = await ev(`document.querySelector('#node-agent-2 .session-id')?.innerText ?? ''`);
check("the resumed run reported its events too, with the SAME session (the session event shows the same 8 characters)", l.rows[0].kind === "Session" && nodeSession.includes(l.rows[0].text.replace("Session ", "")), `${l.rows[0].text} / ${nodeSession}`);
check("an agent outside the loop keeps its events (the Architect's note is still listed)", (await live("agent-1")).rows.some(r => r.text === "architect-note"));
const devSteps = hnewest().steps.filter(s => s.type === "agent" && s.name === "Developer");
check("history: one step per iteration, each with its own activity; the second iteration is a resumed session", devSteps.length === 2 && devSteps.every(s => s.activity.filter(a => a.text === "developer-note").length === 1 && s.activity.some(a => a.text === "build-step" && a.status === "Completed")) && devSteps[0].iteration === 1 && devSteps[1].iteration === 2 && devSteps[1].resumed === true, JSON.stringify(devSteps.map(s => [s.iteration, s.resumed, s.activity.length])));
check("the second run's session event has the id of the first (a resume, not a new session)", devSteps[0].sessionId === devSteps[1].sessionId && devSteps[1].activity[0].text === devSteps[0].activity[0].text, `${devSteps[0].activity[0].text} / ${devSteps[1].activity[0].text}`);

console.log("-- 5: parallel branches: each agent shows only its own live activity at the same time");
const par = {
  version: 1,
  nodes: [R, ag("agent-1", 0, "Architect", "ARCH"), ag("agent-2", 1, "Backend", "BACK\nSTUBMSG backend-message\nSTUBCMD 5 0 build-backend"), ag("agent-3", 2, "Frontend", "FRONT\nSTUBMSG frontend-message\nSTUBCMD 5 0 build-frontend"), ag("agent-4", 3, "Tester", "TEST")],
  connections: [con("requirements", "agent-1"), con("agent-1", "agent-2"), con("agent-1", "agent-3"), con("agent-2", "agent-4"), con("agent-3", "agent-4")],
};
await load(par);
await startRun();
let both = null;
for (let i = 0; i < 400 && !(await settled()); i++) {
  const b = await live("agent-2"), f = await live("agent-3");
  if (b.now && f.now && /^Running command: build-backend/.test(b.now.text) && /^Running command: build-frontend/.test(f.now.text) && !both) both = { b, f };
  await sleep(120);
}
await finish();
check("at the same moment the Backend shows its build and the Frontend shows its own", !!both, JSON.stringify(both && [both.b.now.text, both.f.now.text]));
check("... each list holds only its own events (no backend event in the Frontend's list and the other way round)", !!both && both.b.rows.every(r => !/frontend/.test(r.text)) && both.f.rows.every(r => !/backend/.test(r.text)) && both.b.rows.some(r => r.text === "backend-message") && both.f.rows.some(r => r.text === "frontend-message"), JSON.stringify(both && [both.b.rows.map(r => r.text), both.f.rows.map(r => r.text)]));
check("the Tester after the merge starts with its own empty-of-others list", (await live("agent-4")).rows.every(r => !/backend|frontend/.test(r.text)));
check("history: the two parallel steps each recorded their own activity", hStep("Backend").activity.some(a => a.text === "build-backend") && !hStep("Backend").activity.some(a => /frontend/.test(a.text)) && hStep("Frontend").activity.some(a => a.text === "build-frontend") && !hStep("Frontend").activity.some(a => /backend/.test(a.text)));

console.log("-- 6: Stop: what was running is shown as cancelled, the time stops, and the history keeps what was observed");
await load({ version: 1, nodes: [R, ag("agent-1", 0, "Architect", "ARCH\nSTUBMSG about to build\nSTUBCMD 40 0 very-long-build")], connections: [con("requirements", "agent-1")] });
await startRun();
await waitFor(async () => /Running command: very-long-build/.test((await live("agent-1")).now?.text ?? ""), 30000);
await openLive("agent-1");
await click("#node-requirements .stop-btn");
await waitFor(settled, 20000); await sleep(800);
l = await live("agent-1");
check("the agent is Cancelled; the block says Last: 'Command: very-long-build' (no longer 'Running')", (await st("agent-1")) === "Cancelled" && l.now.state === "Last" && l.now.text === "Command: very-long-build", JSON.stringify(l.now));
check("the command that was running is listed as cancelled; the events observed before it are kept", l.rows.find(r => r.text === "very-long-build")?.status === "cancelled" && l.rows.some(r => r.text === "about to build" && r.status !== "cancelled"), JSON.stringify(l.rows.map(r => [r.text, r.status])));
const frozen = l.now.elapsed; await sleep(1300);
check("the elapsed time stopped when the run was stopped", (await live("agent-1")).now.elapsed === frozen && secs(frozen) < 30, frozen);
const stopped = hStep("Architect");
check("history: the step is Cancelled and its activity keeps the cancelled command (with the time it ran)", hnewest().status === "Cancelled" && stopped.status === "Cancelled" && stopped.activity.find(a => a.text === "very-long-build").status === "Cancelled" && stopped.activity.find(a => a.text === "very-long-build").durationMs > 0, JSON.stringify(stopped.activity.map(a => [a.text, a.status])));

console.log("-- 7: a failure and a retry: the failed run's events stay until the retry starts; the retry has its own list and its own history step");
await load({ version: 1, nodes: [R, ag("agent-1", 0, "Architect", "ARCH\nSTUBMSG architect says hi"), ag("agent-2", 1, "Developer", "DEV\nSTUBCMD 1 0 first-build\nSTUBFAILN 1")], connections: [con("requirements", "agent-1"), con("agent-1", "agent-2")] });
await run();
l = await live("agent-2");
check("the failed run: the agent is Failed; its list has the command that finished and ONE error event (error + failed turn are the same failure)", (await st("agent-2")) === "Failed" && l.rows.filter(r => r.kind === "Error").length === 1 && /simulated failure/.test(l.rows.find(r => r.kind === "Error")?.text ?? "") && l.rows.find(r => r.kind === "Error").status === "failed" && l.rows.some(r => r.text === "first-build" && /s|ms/.test(r.status)), JSON.stringify(l.rows.map(r => [r.kind, r.text, r.status])));
check("the block says Last and keeps showing what happened", l.now.state === "Last" && secs(l.now.elapsed) > 0);
const failed = hStep("Developer", 0);
check("history: the failed attempt kept its events, including the error", failed.status === "Failed" && failed.activity.some(a => a.kind === "Error" && a.status === "Failed") && failed.activity.some(a => a.text === "first-build"));
await doRetry();
l = await live("agent-2");
check("after Retry the list holds only the new run's events (no error event, the command once)", (await st("agent-2")) === "Completed" && l.rows.filter(r => r.kind === "Error").length === 0 && l.rows.filter(r => r.text === "first-build").length === 1, JSON.stringify(l.rows.map(r => [r.kind, r.text])));
check("the Architect (not retried) kept its events; history has the retry as attempt 2 with its own activity", (await live("agent-1")).rows.some(r => r.text === "architect says hi") && hStep("Developer", 1).attempt === 2 && hStep("Developer", 1).activity.every(a => a.kind !== "Error") && hStep("Developer", 0).activity.some(a => a.kind === "Error"));

console.log("-- 8: the existing MCP activity monitoring is preserved (and the MCP call is part of the live list: name and status only)");
fs.writeFileSync(process.env.STUBMCPFILE, JSON.stringify([{ name: "files", enabled: true, disabled_reason: null, transport: { type: "stdio", command: "node" }, auth_status: "unsupported" }]));
await load({ version: 1, nodes: [R, ag("agent-1", 0, "Architect", "ARCH\nSTUBTOOL files read_file 1.5", { mcp: { files: { allowed: ["read_file"], denied: [] } } })], connections: [con("requirements", "agent-1")] });
await startRun();
let toolRunning = null;
for (let i = 0; i < 300 && !(await settled()); i++) {
  const s = await live("agent-1"), r = await mcpRows("agent-1");
  if (!toolRunning && s.rows.some(x => x.kind === "MCP tool" && x.status === "running…") && r.some(x => /files read_file Running/.test(x))) toolRunning = { s, r };
  await sleep(100);
}
await finish();
l = await live("agent-1");
const mr = await mcpRows("agent-1");
check("while the tool runs BOTH show it as Running: the MCP Activity panel (as before) and the live list ('Calling tool files.read_file')", !!toolRunning && /^Calling tool files\.read_file/.test(toolRunning.s.now.text), JSON.stringify(toolRunning && [toolRunning.s.now.text, toolRunning.r]));
check("afterwards both show it Completed, with its duration", mr.length === 1 && /^files read_file Completed [\d.]+ (ms|s)$/.test(mr[0]) && l.rows.some(r => r.kind === "MCP tool" && r.text === "files.read_file" && secs(r.status) >= 1.0), JSON.stringify([mr, l.rows.filter(r => r.kind === "MCP tool")]));
check("tool arguments, results and errors are shown nowhere (not in the panel, not in the list, not in the history)", (await leaks()).length === 0 && historyFiles().every(t => NEVER.every(s => !t.includes(s))) && hStep("Architect").activity.some(a => a.kind === "Tool" && a.text === "files.read_file"));
check("the history still has the MCP call metadata of the step as before (server, tool, status, duration)", hStep("Architect").tools?.length === 1 && hStep("Architect").tools[0].server === "files" && hStep("Architect").tools[0].tool === "read_file" && hStep("Architect").tools[0].status === "Completed");
fs.writeFileSync(process.env.STUBMCPFILE, "[]");

console.log("-- 9: nothing else changed");
check("the security restrictions of every run are the same as before (approvals never, read-only sandbox, verified configuration)", jl(EXECLOG).length > 0 && jl(EXECLOG).every(x => x.argv.includes("approval_policy=never") && x.argv.includes("sandbox_mode=read-only")));
check("the app never asked Codex for anything new: only `exec` runs and the usual configuration reads (no API key was passed)", jl(APPLOG).every(x => !x.spawned || x.hasApiKey === false));

ws.close();
