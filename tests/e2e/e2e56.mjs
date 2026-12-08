// Autonomous repair through the page (fake Codex and fake command sandbox, no AI requests): the person saves the verification commands and authorizes the repair,
// then (1) a rejected final review and a failing test are repaired, verified and reviewed again until the project is Completed with nobody's help, and (2) a
// project whose problem never goes away stops at the authorized number of rounds and says why.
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
const boardOf = wf => { const d = path.join(TDIR, wf); return JSON.parse(fs.readFileSync(path.join(d, fs.readdirSync(d).find(f => f.endsWith(".json"))), "utf8")); };
const waitFor = async (cond, seconds = 120) => { for (let i = 0; i < seconds * 5; i++) { if (await cond()) return true; await sleep(200); } return false; };
const idle = async (seconds = 240) => waitFor(async () => !(await exists(".proj-running")) && (await disabled(".proj-stop")) === true, seconds);
const status = () => txt(".proj-status-text");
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

// the Reviewer answers its n-th run with the n-th line: task review, final review, task review, final review, ...
const setup = async (name, reviews) => {
  const dir = path.join(WS, name); fs.mkdirSync(dir, { recursive: true });
  const answers = path.join(WS, name + "-reviews.jsonl"); fs.writeFileSync(answers, reviews.join("\n"));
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
  return dir;
};
const authorize = async rounds => {
  await open(".proj-repair"); await sleep(300);
  await click(".rp-on"); await sleep(400);
  await change(".rp-rounds", String(rounds));
  await click(".rp-save"); await sleep(700);
};

console.log("-- 1: authorize, start, and the project repairs itself until it is complete");
{
  await setup("selfrepair", [approve, reject, approve, fixed]);
  await open(".proj-repair"); await sleep(300);
  await click(".rp-on"); await sleep(400);
  await click(".rp-save"); await sleep(600);
  check("it cannot be authorized without verification commands", /verification commands/i.test((await txt(".rp-error")) ?? ""), await txt(".proj-repair"));
  await open(".proj-verification"); await change(".vf-commands", "test: stubtest src/shop.js shop-v1"); await click(".vf-save"); await sleep(700);
  check("the commands are saved", boardOf("selfrepair").project?.verifyCommands?.length === 1, await txt(".proj-verification"));
  check("the form proposes 3 rounds, 120 credits and a 12,000 token maximum", (await ev(`[".rp-rounds",".rp-credits",".rp-context"].map(s=>document.querySelector(s).value).join()`)) === "3,120,12000");
  check("nothing is authorized until it is saved", !boardOf("selfrepair").project?.repair);
  await click(".rp-save"); await sleep(700);
  const p = boardOf("selfrepair").project;
  check("saving authorizes it and says what was authorized", p?.repair?.enabled === true && p.repair.maxRounds === 3 && p.repair.maxCredits === 120 && p.contextCeiling === 12000 && /3 repair round/.test((await txt(".rp-notice")) ?? ""), await txt(".proj-repair"));
  await click(".proj-start");
  const done = await waitFor(async () => boardOf("selfrepair").project?.status === "Completed", 240);
  check("the project ends Completed", done, J([boardOf("selfrepair").project?.status, boardOf("selfrepair").project?.message]));
  await idle(30);
  const b = boardOf("selfrepair");
  check("with one repair task the app planned, approved and had reviewed", b.tasks.length === 2 && b.tasks[1].title.startsWith("Repair 1: Stale stock") && /Autonomous repair/.test(b.project.changes?.[0]?.approvedBy ?? "") && b.project.changes[0].status === "Verified", J([b.tasks.map(t => t.title), b.project.changes]));
  check("two final reviews: the rejected one and the one after the repair", count("REV") === 4 && count("DEV") === 2, J(names()));
  check("the issue is resolved, in one round", b.project.issues?.length === 1 && b.project.issues[0].status === "Resolved" && b.project.repairState?.rounds?.length === 1, J(b.project.issues));
  const ran = fs.readFileSync(E.STUBWRITELOG, "utf8");
  check("the app ran the authorized command itself, in the sandbox", ran.includes('"sandbox":"stubtest src/shop.js shop-v1"'), ran.slice(0, 600));
  check("the panel shows what was used", /1 round/.test((await txt(".rp-used")) ?? ""), await txt(".proj-repair"));
  await click(".proj-dashboard"); await sleep(1200);
  const view = (await txt(".dash-repair")) ?? "";
  check("the dashboard shows the round, the costs and the verified features", (await txt(".dash-rounds")) === "1 of 3 used, 2 left" && /of 120 estimated credits/.test((await txt(".dash-repair-cost")) ?? "") && /estimated credits/.test((await txt(".dash-total-cost")) ?? "") && (await txt(".dash-features-count")) === "1 of 1", view);
  check("the resolved problem is listed by its title, and nothing remains or asks for you", /Resolved \(1\)/.test(view) && /Remaining problems \(0\)/.test(view) && !(await exists(".dash-need")), view);
  await open(".dash-resolved"); await sleep(300);
  check("with the requirement it serves", /Stale stock/.test((await txt(".dash-resolved")) ?? "") && /Users buy from the shop/.test((await txt(".dash-resolved")) ?? ""), await txt(".dash-resolved"));
  await shot("dash-done");
  await click(".dash-close"); await sleep(500);
}

console.log("-- 2: a problem that does not go away stops at the authorized round and says why");
{
  await setup("stuck", [approve, reject, approve, reject, approve, reject]);
  await open(".proj-verification"); await change(".vf-commands", "test: stubtest src/shop.js shop-v1"); await click(".vf-save"); await sleep(700);
  await authorize(1);
  await click(".proj-start");
  const stopped = await waitFor(async () => boardOf("stuck").project?.status === "NeedsAttention", 240);
  await idle(30);
  const b = boardOf("stuck");
  check("one round, then it needs you", stopped && b.tasks.length === 2 && b.project.repairState?.rounds?.length === 1 && b.project.repairState.reason === "RoundLimit", J([b.project?.status, b.project?.message]));
  await open(".proj-repair"); await sleep(300);
  const why = (await txt(".rp-reason")) ?? "";
  check("it says why and names what is still open", /authorized repair round/.test(why) && /Stale stock/.test(why), why);
  check("no third final review was paid for", count("REV") === 4, J(names()));
  await shot("repair-limit");
  await click(".proj-dashboard"); await sleep(1200);
  const need = (await txt(".dash-need")) ?? "";
  check("the dashboard says first why you are needed", /all repair rounds are used|authorized repair round was used/.test(need) && (await exists(".dash-more-round")), need);
  check("the open problem is under Remaining", /Stale stock/.test((await txt(".dash-remaining")) ?? ""), await txt(".dash-remaining"));
  await shot("dash-need");
  await send("Emulation.setDeviceMetricsOverride", { width: 420, height: 1400, deviceScaleFactor: 1, mobile: false }); await sleep(800);
  check("on a narrow screen nothing sticks out of the repair view", await ev(`(()=>{const s=document.querySelector('.dash-repair'); return s.scrollWidth <= s.clientWidth + 1 && s.getBoundingClientRect().right <= window.innerWidth + 1})()`),
    await ev(`(()=>{const s=document.querySelector('.dash-repair'); return JSON.stringify([s.scrollWidth, s.clientWidth, s.getBoundingClientRect().right, window.innerWidth])})()`));
  check("and the rest of the dashboard follows it without overlapping", await ev(`(()=>{const g=document.querySelector('.dash-grid'), r=document.querySelector('.dash-repair'); return g.scrollHeight <= g.clientHeight + 1 && g.getBoundingClientRect().top >= r.getBoundingClientRect().bottom - 1})()`),
    await ev(`(()=>{const g=document.querySelector('.dash-grid'); return JSON.stringify([g.scrollHeight, g.clientHeight])})()`));
  await shot("dash-narrow");
  await send("Emulation.setDeviceMetricsOverride", { width: 1500, height: 1700, deviceScaleFactor: 1, mobile: false }); await sleep(800);
  await click(".dash-more-round"); await sleep(800);
  check("one more round is authorized by the click, and the question is answered", boardOf("stuck").project.repair.maxRounds === 2 && !(await exists(".dash-need .dash-more-round")), J(boardOf("stuck").project.repair));
  await click(".dash-continue");
  const again = await waitFor(async () => boardOf("stuck").project?.repairState?.rounds?.length === 2 && boardOf("stuck").project?.status === "NeedsAttention", 240);
  check("Continue uses exactly that one round and stops again", again && boardOf("stuck").project.repairState.reason !== null, J(boardOf("stuck").project?.repairState));
}

ws.close();
