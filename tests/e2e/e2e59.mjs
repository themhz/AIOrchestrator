// The report of the dashboard and its buttons (fake Codex and fake command sandbox, no AI requests): a stopped project is explained in plain words, and every
// button that a warning or a blocker offers opens the right panel, unfolds the section and marks the field - without saving, authorizing or running anything.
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

const J2 = s => J(s);
const boardFile = wf => { const d = path.join(TDIR, wf); return path.join(d, fs.readdirSync(d).find(f => f.endsWith(".json"))); };
const raw = wf => fs.readFileSync(boardFile(wf), "utf8");
const mutate = (wf, change_) => { const b = JSON.parse(raw(wf).replace(/^\uFEFF/, "")); change_(b); fs.writeFileSync(boardFile(wf), J(b)); };
const calls = () => names().length;
const toDash = async wf => { await fresh(); await loadFile(wf); await click(".proj-open"); await sleep(1200); await click(".proj-dashboard"); await sleep(1200); };
const value = sel => ev(`document.querySelector(${q(sel)})?.value ?? null`);
// the place a button leads to: marked, focused, on screen and not folded away
const arrived = async sel => {
  await waitFor(async () => exists(sel + ".nav-hit"), 8); await sleep(300);
  return ev(`(()=>{const e=document.querySelector(${q(sel)}); if(!e) return "not there"; if(!e.classList.contains('nav-hit')) return "not marked: " + (document.querySelector('.nav-hit')?.outerHTML.slice(0,200) ?? "nothing is marked");
    if(document.activeElement!==e) return "not focused"; for(let d=e.parentElement;d;d=d.parentElement) if(d.tagName==='DETAILS'&&!d.open) return "folded";
    const r=e.getBoundingClientRect(); return r.top < innerHeight && r.bottom > 0 && r.width > 0 ? "ok" : "off screen " + J(r)})()`.replace("J(r)", "JSON.stringify(r)"));
};
// one button: it leads to its place, and nothing was saved, authorized or run on the way
const leads = async (label, button, place, wf) => {
  const before = raw(wf), ran = calls(), there = await exists(button);
  if (!there) { check(label, false, "no button " + button + " :: " + (await ev(`[...document.querySelectorAll('.nav-go')].map(b=>b.dataset.nav+':'+b.innerText).join(' | ')`))); return; }
  await click(button);
  const got = await arrived(place);
  check(label, got === "ok", got);
  await sleep(500);
  check(label + " - and changes nothing", raw(wf) === before && calls() === ran, "board changed: " + (raw(wf) !== before) + ", agent calls " + (calls() - ran));
};

console.log("-- 1: a project that stopped at its repair limit says so in plain words and leads to the setting");
{
  await setup("navigate", [approve, reject, approve, reject]);
  await open(".proj-verification"); await change(".vf-commands", "test: stubtest src/shop.js shop-v1"); await click(".vf-save"); await sleep(700);
  await authorize(1);
  await click(".proj-start");
  check("it stops needing the person", await waitFor(async () => boardOf("navigate").project?.status === "NeedsAttention", 240), J(boardOf("navigate").project?.message));
  await idle(30);
  await click(".proj-dashboard"); await sleep(1200);
  const situation = (await txt(".dash-situation")) ?? "";
  check("why it stopped, whether it can be used, what is unfinished, what to do and the limits are shown without opening anything",
    /all repair rounds are used/i.test((await txt(".dash-headline")) ?? "") && /CAN THE APPLICATION BE USED/i.test(situation) && /Yes/.test((await txt(".dash-usable")) ?? "") &&
    /1 problem still blocks delivery/.test((await txt(".dash-unfinished")) ?? "") && /1 of 1 used, none left/.test((await txt(".dash-rounds")) ?? "") && /of 120 estimated credits used/.test((await txt(".dash-repair-cost")) ?? ""), situation);
  check("the report is above the rest of the dashboard", await ev(`document.querySelector('.dash-repair').getBoundingClientRect().top < document.querySelector('.dash-strip').getBoundingClientRect().top`));
  const fields = await ev(`[...document.querySelector('.dash-remaining .dash-problem').querySelectorAll('header, dd')].map(e=>e.innerText.trim())`);
  check("the open problem is expanded, with its title, feature, expected, actual, consequence, correction, check and that it blocks",
    (await ev(`document.querySelector('.dash-remaining').open`)) === true && fields.length === 7 && fields.every(f => f.length > 3) && /Stale stock/.test(fields[0]) && /Blocks delivery/.test(fields[0]), J(fields));
  check("no internal id is part of what is read", !/\b(IS|CH|BE)\d+\b|task-\d/.test(fields.join(" ")), J(fields));
  check("the technical details are folded and keep the evidence", await ev(`(()=>{const d=document.querySelector('.dash-remaining .dash-technical'); return !d.open && /IS1/.test(d.textContent) && /src\\/shop.js/.test(d.textContent)})()`));
  check("the feature is listed by its area with its status and the reason", (await exists('.dash-area[data-area="Shop"] li[data-status="Failed"]')) && /Stale stock/.test((await txt('.dash-area[data-area="Shop"]')) ?? "") && (await txt(".dash-features-count")) === "0 of 1", await txt(".dash-features"));
  check("the strip counts tasks and says so", /tasks verified/.test((await txt(".dash-strip")) ?? ""), await txt(".dash-strip"));
  await shot("nav-stopped");

  await leads("\"Adjust repair rounds\" opens Automatic repair at the rounds field", '.dash-next .nav-go[data-nav="RepairRounds"]', ".project-panel .rp-rounds", "navigate");
  check("the dashboard is closed and the field still holds what was authorized", !(await exists(".dash-panel")) && (await value(".rp-rounds")) === "1" && boardOf("navigate").project.repair.maxRounds === 1);
  await shot("nav-rounds");
  await leads("\"View remaining problems\" in the project panel opens the unresolved findings", '.proj-next .nav-go[data-nav="Problems"]', ".dash-panel .dash-problems", "navigate");
  await leads("a feature's \"View the problem\" marks that problem", '.dash-area .nav-go[data-nav="Problem"]', '.dash-panel [data-issue="IS1"]', "navigate");
  await leads("\"Read the final review\" opens the execution history", '.dash-remaining .nav-go[data-nav="FinalReview"]', ".hist-panel", "navigate");
}

console.log("-- 2: every other reason leads to its own place (the stored project is set to each situation)");
{
  mutate("navigate", b => { b.project.repairState.reason = "Budget"; });
  await toDash("navigate");
  await leads("repair budget used up: \"Adjust repair budget\"", '.dash-next .nav-go[data-nav="RepairBudget"]', ".project-panel .rp-credits", "navigate");
  check("the amount is not changed", (await value(".rp-credits")) === "120");

  mutate("navigate", b => { b.project.repairState.reason = null; b.project.repairState.text = null; const t = b.tasks.find(t => t.id === "task-2"); t.state = "Blocked"; t.note = "The essential context does not fit in the budget of 8000 estimated tokens."; });
  await toDash("navigate");
  await leads("a blocked task: \"Open blocked task\" opens that task's editor", '.dash-next .nav-go[data-nav="Task"]', ".task-panel .task-title", "navigate");
  check("the editor holds that task", (await value(".task-panel .task-title")) === "Repair 1: Stale stock", await value(".task-panel .task-title"));
  await toDash("navigate");
  await leads("context limit reached: \"Adjust context limit\"", '.dash-next .nav-go[data-nav="ContextBudget"]', ".project-panel .proj-context", "navigate");

  mutate("navigate", b => { const t = b.tasks.find(t => t.id === "task-2"); t.state = "Completed"; delete t.note; b.project.verifyCommands = []; });
  await toDash("navigate");
  await leads("nothing authorized to verify: \"Authorize verification\"", '.dash-next .nav-go[data-nav="Verification"]', ".project-panel .vf-commands", "navigate");
  check("nothing was authorized by going there", boardOf("navigate").project.verifyCommands.length === 0);

  mutate("navigate", b => {
    b.project.browser = { enabled: true, baseUrl: "http://127.0.0.1:8123" };
    Object.assign(b.project.issues[0], { source: "browser", category: "defect", title: "Browser check task-1 failed", problem: "Browser check task-1 failed: BE1", regressionTests: ["browser task-1/task-1.json"] });
  });
  const stem = path.join(path.dirname(boardFile("navigate")), "project", path.basename(boardFile("navigate"), ".json"));
  fs.writeFileSync(stem + ".browser.json", J({ NextNumber: 2, Items: [{ Id: "BE1", TaskId: "task-1", Spec: "task-1.json", Covers: [], Outcome: "Failed", At: new Date().toISOString(), Ms: 10, Shots: [], Expected: [], Files: {},
    Viewports: [{ Width: 390, Passed: false, StepsDone: 1, StepsTotal: 3, Findings: [{ Kind: "step", Text: "waitFor .results: timed out" }] }] }] }));
  await toDash("navigate");
  const card = (await txt(".dash-remaining .dash-problem")) ?? "";
  check("a failed browser check is read as missing verification, not as a confirmed defect", /Verification failed/.test(card) && /could not complete at 390 px: it stopped at step 2 of 3/.test(card) && /browser test is outdated/.test(card) && !/BE1|task-1/.test(card), card);
  await leads("\"View failed test\" opens exactly that browser result", '.dash-remaining .nav-go[data-nav="BrowserResult"]', '.dash-panel .dash-brow[data-id="BE1"]', "navigate");
  await shot("nav-browser");
}

console.log("-- 3: the project budget pauses the run");
{
  await setup("navbudget", [approve, approve]);
  await change(".project-panel .budget-input", "0.0001");
  await click(".proj-start");
  check("the run pauses at the budget", await waitFor(async () => (await disabled(".proj-stop")) === false && /budget/i.test((await txt(".project-panel .budget")) ?? "") && (await disabled(".proj-pause")) === true, 120), await txt(".project-panel"));
  await click(".proj-dashboard"); await sleep(1500);
  const ran = calls();
  await click('.dash-body .nav-go[data-nav="ProjectBudget"]');
  const got = await arrived(".project-panel .budget-input");
  check("project budget used up: \"Adjust project budget\" leads to the budget field", got === "ok", got);
  await sleep(800);
  check("the budget is as it was and the run is still waiting", (await value(".project-panel .budget-input")) === "0.0001" && calls() === ran && (await disabled(".proj-stop")) === false, J([await value(".project-panel .budget-input"), calls() - ran]));
  await click(".proj-stop"); await idle(30);
}

ws.close();
