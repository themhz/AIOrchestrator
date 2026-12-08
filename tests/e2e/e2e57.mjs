// Recovery of a project that stopped at a rejected final review before the app kept a list of issues (fake Codex and fake command sandbox, no AI requests): the
// preview reads only and says what is missing, the person saves the verification commands and the repair authorization and confirms, no agent runs and no work
// is lost, and Continue repairs the finding without paying again for a review of unchanged code.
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

const name = "oldshop";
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

console.log("-- the preview reads only and says what is missing");
await open(".proj-repair"); await sleep(300);
check("recovery is offered", await exists(".rc-look"), await txt(".proj-repair"));
await click(".rc-look"); await sleep(900);
check("it lists the open finding of the stored review", /The stock goes stale/.test((await txt(".rc-open")) ?? ""), await txt(".proj-repair"));
check("it asks for the verification commands first, and offers no confirmation", /verification commands/i.test((await txt(".rc-blocker")) ?? "") && !(await exists(".rc-confirm")), await txt(".proj-repair"));
check("nothing was written", !boardOf(name).project.issues?.length && J(boardOf(name).tasks) === tasksBefore);

await open(".proj-verification"); await change(".vf-commands", "test: stubtest src/shop.js shop-v1"); await click(".vf-save"); await sleep(900);
check("with the commands saved it asks for the repair authorization", /repair settings/i.test((await txt(".rc-blocker")) ?? ""), await txt(".proj-repair"));
await open(".proj-repair"); await click(".rp-on"); await sleep(400); await click(".rp-save"); await sleep(900);
check("then it can be confirmed", (await exists(".rc-confirm")) && !(await exists(".rc-blocker")), await txt(".proj-repair"));
await shot("recovery-preview");

console.log("-- the confirmation: no agent, no lost work");
await click(".rc-confirm");
await waitFor(async () => /Recovered/.test((await txt(".rc-notice")) ?? ""), 120);
const after = boardOf(name);
check("it says what it did", /Recovered from 1 final review/.test((await txt(".rc-notice")) ?? "") && /Verification passed/.test((await txt(".rc-notice")) ?? ""), await txt(".proj-repair"));
check("the finding is an open issue and the project waits for Continue", after.project.status === "Stopped" && after.project.issues?.length === 1 && after.project.issues[0].status === "Open", J([after.project.status, after.project.issues]));
check("no agent ran and the finished task is as it was", count("REV") === 2 && count("DEV") === 1 && J(after.tasks) === tasksBefore, J(names()));
check("the app ran the command itself", fs.readFileSync(E.STUBWRITELOG, "utf8").includes('"sandbox":"stubtest src/shop.js shop-v1"'));
check("it is not offered twice", !(await exists(".rc-look")), await txt(".proj-repair"));
await sleep(2500);
check("the result stays on the page that ran it", /Recovered from 1 final review/.test((await txt(".rc-notice")) ?? ""), await txt(".proj-repair"));

console.log("-- Continue repairs at once: unchanged code is not reviewed again first");
const from = names().length;
await click(".proj-continue");
const done = await waitFor(async () => boardOf(name).project?.status === "Completed", 240);
await idle(30);
const end = boardOf(name);
check("the project ends Completed", done, J([end.project?.status, end.project?.message]));
check("the first agent run after the recovery is the developer", names()[from] === "DEV", J(names()));
check("in all: the repair's task review and one new final review", count("REV") === 4 && count("DEV") === 2, J(names()));
check("the issue is resolved and the earlier task is still there", end.project.issues[0].status === "Resolved" && end.tasks.length === 2 && end.tasks[0].title === "Build the shop", J([end.project.issues, end.tasks.map(t => t.title)]));

ws.close();
