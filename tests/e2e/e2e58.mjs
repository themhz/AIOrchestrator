// Live progress of the app's own work (fake Codex and fake command sandbox, no AI requests): a project recovery with a slow build is watched in the project
// panel and in the Live Dashboard - stages, the running command, its output as it arrives, locked settings - survives a refresh of the page, and ends with
// every stage, exit code and the copyable log.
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
const mouse = (type, x, y) => send("Input.dispatchMouseEvent", { type, x, y, button: "left", clickCount: 1, buttons: type === "mouseReleased" ? 0 : 1 });
const clickAt = async (x, y) => { await mouse("mouseMoved", x, y); await mouse("mousePressed", x, y); await mouse("mouseReleased", x, y); await sleep(400); };
const click = async sel => { await ev(`document.querySelector(${q(sel)})?.scrollIntoView({block:"center"})`); await sleep(150); const c = await center(sel); if (!c) throw new Error("nothing to click: " + sel); await clickAt(c.x, c.y); };
const change = async (sel, value) => { await ev(`(()=>{const e=document.querySelector(${q(sel)});e.value=${q(value)};e.dispatchEvent(new Event('change',{bubbles:true}))})()`); await sleep(450); };
const check = (label, cond, extra) => { console.log((cond ? "PASS" : "FAIL") + "  " + label + (extra && !cond ? "  " + extra : "")); if (!cond) process.exitCode = 1; };
const txt = sel => ev(`document.querySelector(${q(sel)})?.innerText ?? null`);
const disabled = sel => ev(`document.querySelector(${q(sel)})?.disabled ?? null`);
const exists = sel => ev(`!!document.querySelector(${q(sel)})`);
const open = sel => ev(`document.querySelector(${q(sel)})?.setAttribute('open','')`);

import fs from "node:fs";
import path from "node:path";
const E = process.env;
const LOG = E.STUBLOG, WDIR = E.AIORCHESTRATOR_WORKFLOWS, TDIR = E.AIORCHESTRATOR_TASKS, PMFILE = E.STUBPMFILE, WS = E.AIORCHESTRATOR_WSROOT, USERCFG = E.STUBCONFIGFILE;
const names = () => (fs.existsSync(LOG) ? fs.readFileSync(LOG, "utf8") : "").split("===CALL===").slice(1).map(s => s.replace(/^\r?\n/, "").split(/\r?\n/)[0].trim());
const count = n => names().filter(x => x === n).length;
const fresh = async () => { await send("Page.navigate", { url: "http://localhost:5199/" }); await sleep(3500); };
const loadFile = async name => { await click(".wfbar .wf-load-btn"); await sleep(500); const pt = await ev(`(()=>{const r=[...document.querySelectorAll('.wf-row')].find(r=>r.querySelector('.wf-row-name').innerText===${q(name)});const b=r?.querySelector('.wf-load');if(!b)return null;const x=b.getBoundingClientRect();return{x:x.left+x.width/2,y:x.top+x.height/2}})()`); if (!pt) throw new Error("not listed: " + name); await clickAt(pt.x, pt.y); await sleep(800); if (await ev(`!!document.querySelector(".wf-confirm")`)) { await click(".wf-confirm"); await sleep(700); } };
const boardFile = wf => { const d = path.join(TDIR, wf); return path.join(d, fs.readdirSync(d).find(f => f.endsWith(".json"))); };
const boardOf = wf => JSON.parse(fs.readFileSync(boardFile(wf), "utf8"));
const waitFor = async (cond, seconds = 120) => { for (let i = 0; i < seconds * 5; i++) { if (await cond()) return true; await sleep(200); } return false; };
const idle = async (seconds = 240) => waitFor(async () => !(await exists(".proj-running")) && (await disabled(".proj-stop")) === true, seconds);
fs.mkdirSync(WDIR, { recursive: true });
fs.writeFileSync(USERCFG, JSON.stringify({ model: "gpt-6.2-sol" }));   // a model the app can price: the repair budget is in estimated credits

await send("Page.enable");
await send("Emulation.setDeviceMetricsOverride", { width: 1500, height: 1700, deviceScaleFactor: 1, mobile: false });
const shot = async n => { if (E.AIO_SHOT) fs.writeFileSync(E.AIO_SHOT + "-" + n + ".png", Buffer.from((await send("Page.captureScreenshot", { format: "png" })).result.data, "base64")); };

const J = JSON.stringify;
const ARCH = { summary: "PLAN: the shop page", components: [{ name: "Shop", responsibility: "sells", requirements: ["R1"], files: ["src/shop.js"] }],
  interfaces: [], dataModel: [], decisions: [], constraints: [], commands: { build: "", test: "", run: "" }, risks: [], order: ["Shop"] };
const report = { status: "done", summary: "the shop is built", filesChanged: ["src/shop.js"], commands: [], decisions: [], limitations: [], openIssues: [], notesForNext: "" };
const task = { key: "a", title: "Build the shop", description: "d", priority: "Medium", complexity: "normal", acceptanceCriteria: ["the shop works"], dependsOn: [], agent: "agent-2",
  requirements: ["R1"], components: ["C1"], files: [], tests: [], risk: "low", deliverables: [] };
const approve = J({ approved: true });
// a final review closes an issue only when it names it and says what shows the fix
const fixed = J({ approved: true, problems: [], resolved: [{ issue: "IS1", evidence: "The code was read: the stock is read again inside the order.", files: ["src/shop.js"] }], feedback: "" });
const reject = J({ approved: false, feedback: "", problems: [{ requirement: "R1", problem: "The stock goes stale after an order", title: "Stale stock", severity: "high", category: "defect", violates: "requirement", files: ["src/shop.js"], issue: "", pattern: "" }] });

const name = "slowshop";
{
  const dir = path.join(WS, name); fs.mkdirSync(dir, { recursive: true });
  const answers = path.join(WS, name + "-reviews.jsonl"); fs.writeFileSync(answers, [approve, reject, approve, fixed].join("\n"));
  fs.writeFileSync(path.join(WDIR, name + ".json"), J({ version: 1, requirements: "- Users buy from the shop", workspace: dir, connections: [], nodes: [
    { id: "requirements", type: "requirements", x: 40, y: 100, slot: 0 },
    { id: "agent-1", type: "agent", x: 460, y: 100, slot: 1, name: "Architect", instructions: "ARCH\nSTUBFINAL " + J(ARCH) },
    { id: "agent-2", type: "agent", x: 40, y: 700, slot: 2, name: "Dev", instructions: "DEV\nSTUBFINAL " + J(report) + "\nSTUBWRITE src/shop.js shop-v1 edit-{run}", sandbox: "workspace-write" },
    { id: "agent-3", type: "agent", x: 900, y: 100, slot: 3, name: "Reviewer", instructions: "REV\nSTUBANSWERS " + answers }] }));
  fs.writeFileSync(PMFILE, J({ tasks: [task], deferred: [] }));
  for (const f of [LOG, E.STUBFAILFILE, E.STUBWRITELOG]) fs.rmSync(f, { force: true });
  await fresh(); await loadFile(name); await click(".proj-open"); await sleep(1200);
  await change(".proj-architect", "agent-1"); await change(".proj-reviewer", "agent-3");
  await click('.proj-dev-check[data-agent="agent-2"]'); await sleep(400);
  await change(".proj-approval-mode", "Autonomous");
}

console.log("-- a project as the previous version left it: stopped at a rejected final review, with no list of issues");
await click(".proj-start");
const stopped = await waitFor(async () => boardOf(name).project?.status === "NeedsAttention", 240);
await idle(30);
check("the final review rejected it", stopped && count("REV") === 2 && count("DEV") === 1, J([boardOf(name).project?.status, names()]));
{
  const board = boardOf(name);
  delete board.project.issues; delete board.project.finalKey; delete board.project.finalVerdict;
  fs.writeFileSync(boardFile(name), J(board));
}
await fresh(); await loadFile(name); await click(".proj-open"); await sleep(1200);
const tasksBefore = J(boardOf(name).tasks);

const release = path.join(WS, "release-the-build");
await open(".proj-verification"); await change(".vf-commands", "build: stubslow " + release + "\ntest: stubtest src/shop.js shop-v1"); await click(".vf-save"); await sleep(900);
await open(".proj-repair"); await click(".rp-on"); await sleep(400); await click(".rp-save"); await sleep(900);
await click(".rc-look"); await sleep(900);
const PANEL = '.project-panel .op[data-op="Recovery"]';
const stage = (root, id) => ev(`document.querySelector(${q(root)} + ' [data-stage="${id}"]')?.dataset.status ?? null`);
const outcome = root => ev(`document.querySelector(${q(root)})?.dataset.outcome ?? null`);

console.log("-- while the recovery runs, the page says what it is doing");
await click(".rc-confirm");
const started = await waitFor(async () => /step two/.test((await txt(PANEL + " .op-log")) ?? ""), 90);
check("the build's output appears while it still runs", started && !/step three/.test((await txt(PANEL + " .op-log")) ?? ""), await txt(PANEL));
check("both streams are shown, and the password is redacted", /step one/.test((await txt(PANEL + " .op-log")) ?? "") && !/hunter2/.test((await txt(PANEL)) ?? "") && (await exists(PANEL + " .op-line.is-err")), await txt(PANEL + " .op-log"));
check("each stage says where it is", (await stage(PANEL, "checkpoint")) === "Passed" && (await stage(PANEL, "sandbox")) === "Passed" && (await stage(PANEL, "build")) === "Running" && (await stage(PANEL, "test")) === "Pending" && (await stage(PANEL, "complete")) === "Pending", await txt(PANEL));
check("finished and total stages, with an indeterminate bar", /2 of 8 stages finished/.test((await txt(PANEL)) ?? "") && (await ev(`document.querySelector(${q(PANEL)} + ' progress').hasAttribute('value')`)) === false, await txt(PANEL));
const current = (await txt(PANEL + " .op-current")) ?? "";
check("the current command with its start, elapsed time, last output and time limit", /stubslow/.test(current) && /started \d\d:\d\d:\d\d/.test(current) && /running for/.test(current) && /last output .* ago/.test(current) && /time limit 10 min/.test(current), current);
const first = (await txt(PANEL + " .op-state")) ?? ""; await sleep(2500);
check("the elapsed time moves", first !== ((await txt(PANEL + " .op-state")) ?? ""), first);
check("the settings are locked meanwhile", (await disabled(".vf-save")) === true && (await disabled(".rp-save")) === true && (await disabled(".rc-look")) === true);
check("the progress is brought into view, wherever Confirm was pressed", await ev(`(()=>{const p=document.querySelector(".project-panel").getBoundingClientRect(), o=document.querySelector(${q(PANEL)}).getBoundingClientRect(); return o.top >= p.top - 2 && o.top < p.bottom - 80})()`));
check("the project cannot be continued meanwhile", (await disabled(".proj-continue")) === true);
await shot("recovery-running");

console.log("-- the dashboard shows the same, and going there and back interrupts nothing");
await click(".proj-dashboard"); await sleep(1200);
const DASH = '.dash-panel .op[data-op="Recovery"]';
check("the Live Dashboard shows the running recovery and its output", (await outcome(DASH)) === "Running" && /step two/.test((await txt(DASH + " .op-log")) ?? "") && (await stage(DASH, "build")) === "Running", await txt(DASH));
check("nor from the dashboard", (await disabled(".dash-continue")) === true);
await shot("recovery-dashboard");
await click(".dash-close"); await sleep(900);
check("back in the project it still runs", (await outcome(PANEL)) === "Running", await txt(PANEL));

console.log("-- a refreshed page finds it, and cannot start it again");
await fresh(); await loadFile(name); await click(".proj-open"); await sleep(1500);
check("the new page shows the recovery that is going on", (await outcome(PANEL)) === "Running" && (await stage(PANEL, "build")) === "Running" && /step one/.test((await txt(PANEL + " .op-log")) ?? ""), await txt(".project-panel"));
await open(".proj-repair"); await sleep(300);
check("its settings are locked and recovery cannot be started twice", (await disabled(".vf-save")) === true && (await disabled(".rc-look")) === true && !(await exists(".rc-confirm")), await txt(".proj-repair"));

console.log("-- the end: every stage says how it ended");
fs.writeFileSync(release, "go");
const ended = await waitFor(async () => (await outcome(PANEL)) === "Done", 120);
check("it finished, although the page that started it is gone", ended && boardOf(name).project.status === "Stopped" && boardOf(name).project.issues?.length === 1, J([await outcome(PANEL), boardOf(name).project.status]));
const all = await ev(`[...document.querySelectorAll(${q(PANEL)} + ' [data-stage]')].map(e => e.dataset.stage + '=' + e.dataset.status).join(',')`);
check("every stage is final", all === "checkpoint=Passed,sandbox=Passed,build=Passed,test=Passed,browser=Skipped,findings=Passed,evidence=Passed,complete=Passed", all);
check("with the summary", /Recovered from 1 final review/.test((await txt(PANEL + " .op-message")) ?? ""), await txt(PANEL));
check("and each command's exit code", /stubslow[^\n]*\t\d\d:\d\d:\d\d\t[^\t]*\t0\tPassed/.test((await txt(PANEL + " .op-commands")) ?? ""), await txt(PANEL + " .op-commands"));
const copy = await ev(`(()=>{const b=document.querySelector(${q(PANEL)} + ' button[data-copy]'); return document.getElementById(b.dataset.copy).textContent})()`);
check("Copy logs gives the stages, the commands and the output, redacted", /\[Passed\] Creating checkpoint/.test(copy) && /exit 0/.test(copy) && /step three/.test(copy) && !/hunter2/.test(copy), copy.slice(0, 800));
await click(PANEL + " button[data-copy]"); await sleep(300);
check("the button reports the copy", await exists(PANEL + " button.is-copied, " + PANEL + " button.is-copy-failed"));
const unlocked = await waitFor(async () => (await disabled(".vf-save")) === false, 20);
check("the new page reads the recovered project and unlocks", unlocked && !(await exists(".rc-look")), await txt(".proj-repair"));
check("no agent ran", count("REV") === 2 && count("DEV") === 1, J(names()));
check("and it can be continued again", (await disabled(".proj-continue")) === false);
await shot("recovery-finished");

ws.close();
