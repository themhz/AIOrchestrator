// Bug reports and change requests (Phase 6; fake Codex, waterfall projects): a bug on a FINISHED project is analysed without an AI call and the impact (what it touches, what is
// at risk) is shown before anything runs; approving runs only a corrective task and its review - the touched task's memory is Outdated and Verified again after the Reviewer, the
// dependent is Cleared from what the fix really changed, nothing unaffected runs again, the final review is not repeated; a second cycle with a rewritten requirement (a blueprint
// revision) and the final review requested; a report whose impact cannot be determined asks the person, who chooses by name; a request waits for confirmation in Autonomous mode
// too; a request in plain words is matched to a feature (without an agent, or by one analysis) and no internal id is ever typed or read. No AI requests.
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
const click = async sel => { await ev(`document.querySelector(${q(sel)})?.scrollIntoView({block:"center"})`); await sleep(150); const c = await center(sel); if (!c) throw new Error("nothing to click: " + sel); await clickAt(c.x, c.y); };
const type = async (sel, text) => { await ev(`(()=>{const e=document.querySelector(${q(sel)});e.value=${q(text)};e.dispatchEvent(new Event('input',{bubbles:true}))})()`); await sleep(300); };
const pick = async (sel, value) => { await ev(`(()=>{const e=document.querySelector(${q(sel)});e.value=${q(value)};e.dispatchEvent(new Event('change',{bubbles:true}))})()`); await sleep(450); };
const check = (label, cond, extra) => { console.log((cond ? "PASS" : "FAIL") + "  " + label + (extra ? "  " + extra : "")); if (!cond) process.exitCode = 1; };
const txt = sel => ev(`document.querySelector(${q(sel)})?.innerText ?? null`);
const disabled = sel => ev(`document.querySelector(${q(sel)})?.disabled ?? null`);
const exists = sel => ev(`!!document.querySelector(${q(sel)})`);

import fs from "node:fs";
import path from "node:path";
import { execFileSync, spawn } from "node:child_process";
const E = process.env;
const LOG = E.STUBLOG, WDIR = E.AIORCHESTRATOR_WORKFLOWS, HDIR = E.AIORCHESTRATOR_HISTORY, TDIR = E.AIORCHESTRATOR_TASKS, PMFILE = E.STUBPMFILE, WS = E.AIORCHESTRATOR_WSROOT, EXECLOG = E.STUBEXECLOG,
  TRUST = E.STUBTRUSTFILE, CFGMODE = E.STUBCONFIGMODEFILE, USERCFG = E.STUBCONFIGFILE;
const names = () => (fs.existsSync(LOG) ? fs.readFileSync(LOG, "utf8") : "").split("===CALL===").slice(1).map(s => s.replace(/^\r?\n/, "").split(/\r?\n/)[0].trim());
const calls = () => (fs.existsSync(LOG) ? fs.readFileSync(LOG, "utf8") : "").split("===CALL===").slice(1).map(s => s.replace(/^\r?\n/, ""));
const execs = () => (fs.existsSync(EXECLOG) ? fs.readFileSync(EXECLOG, "utf8") : "").split(String.fromCharCode(10)).filter(Boolean).map(l => JSON.parse(l));
const cdOf = x => x.argv[x.argv.indexOf("--cd") + 1];
const sandboxOf = x => x.argv[x.argv.indexOf("--sandbox") + 1];
const git = (cwd, ...args) => { try { return execFileSync("git", args, { cwd, encoding: "utf8", stdio: ["ignore", "pipe", "pipe"] }).trim(); } catch (e) { return "ERR:" + (e.stderr ?? e.message); } };
const fresh = async () => { await send("Page.navigate", { url: "http://localhost:5199/" }); await sleep(3500); };
const loadFile = async name => { await click(".wfbar .wf-load-btn"); await sleep(500); const pt = await ev(`(()=>{const r=[...document.querySelectorAll('.wf-row')].find(r=>r.querySelector('.wf-row-name').innerText===${q(name)});const b=r?.querySelector('.wf-load');if(!b)return null;const x=b.getBoundingClientRect();return{x:x.left+x.width/2,y:x.top+x.height/2}})()`); if (!pt) throw new Error("not listed: " + name); await clickAt(pt.x, pt.y); await sleep(800); if (await ev(`!!document.querySelector(".wf-confirm")`)) { await click(".wf-confirm"); await sleep(700); } };
const records = () => fs.readdirSync(HDIR).filter(f => f.endsWith(".json")).sort().map(f => JSON.parse(fs.readFileSync(path.join(HDIR, f), "utf8")));
const boardOf = wf => { const d = path.join(TDIR, wf); return JSON.parse(fs.readFileSync(path.join(d, fs.readdirSync(d).find(f => f.endsWith(".json"))), "utf8")); };
const idle = async (seconds = 240) => { for (let i = 0; i < seconds * 5; i++) { await sleep(200); if (!(await exists(".proj-running")) && (await disabled(".proj-stop")) === true) { await sleep(400); return true; } } return false; };
const waitFor = async (cond, seconds = 120) => { for (let i = 0; i < seconds * 5; i++) { if (await cond()) return true; await sleep(200); } return false; };
const status = () => txt(".proj-status-text");
const phases = () => ev(`JSON.stringify([...document.querySelectorAll('.proj-phase')].map(p=>p.innerText+':'+p.dataset.state))`).then(JSON.parse);
const editAgent = async (n, instr) => { await click(`#node-${n} button.settings`); await sleep(600); await type(".form-panel textarea", instr); await click(".form-panel button:not(.secondary)"); await sleep(400); };

const Rq = { id: "requirements", type: "requirements", x: 40, y: 100, slot: 0 };
const wf = (name, workspace, ns, connections = [], requirements = "build a small shop") => fs.writeFileSync(path.join(WDIR, name + ".json"), JSON.stringify({ version: 1, requirements, workspace, nodes: ns, connections }));
const folder = name => { const d = path.join(WS, name); fs.mkdirSync(d, { recursive: true }); return d; };
fs.mkdirSync(WDIR, { recursive: true });

await send("Page.enable");
await send("Emulation.setDeviceMetricsOverride", { width: 1500, height: 1700, deviceScaleFactor: 1, mobile: false });


const J = o => JSON.stringify(o);
const ARCH = { summary: "PLAN: the catalog first, then the checkout",
  components: [{ name: "CatalogPage", responsibility: "lists the products", requirements: ["R1"], files: ["src/catalog.js"] },
               { name: "CheckoutFlow", responsibility: "takes the payment", requirements: ["R2"], files: ["src/checkout.js"] }],
  interfaces: [], dataModel: [], decisions: [{ decision: "Prices are integer cents", reason: "no rounding errors", requirements: ["R2"] }],
  constraints: [{ constraint: "Never store card numbers", kind: "security" }], commands: { build: "", test: "", run: "" }, risks: [], order: ["CatalogPage", "CheckoutFlow"] };
const report = (summary, files, openIssues, notesForNext) => ({ status: "done", summary, filesChanged: files, commands: [], decisions: [], limitations: [], openIssues, notesForNext });
const task = (key, title, agent, requirements, components, dependsOn) => ({ key, title, description: "d", priority: "Medium", complexity: "normal",
  acceptanceCriteria: [title + " works"], dependsOn, agent, requirements, components, files: [], tests: [], risk: "low", deliverables: [] });


const read = (d, f) => (fs.existsSync(path.join(d, f)) ? fs.readFileSync(path.join(d, f), "utf8") : null);
const shadowOf = () => { const all = []; const walk = d => { for (const e of fs.readdirSync(d, { withFileTypes: true })) { const p = path.join(d, e.name); if (e.isDirectory()) { if (e.name.endsWith(".shadow")) all.push(p); else if (!e.name.endsWith(".checkpoints")) walk(p); } } }; walk(TDIR); return all[0]; };
const openPanel = async () => { await ev(`document.querySelector('.proj-checkpoints')?.setAttribute('open','')`); await sleep(300); };


const readF = (d, f) => (fs.existsSync(path.join(d, f)) ? fs.readFileSync(path.join(d, f), "utf8") : null);
const setup = async (name, tasks, mode, devBLines = "") => {
  const dir = folder(name);
  wf(name, dir, [Rq,
    { id: "agent-1", type: "agent", x: 460, y: 100, slot: 1, name: "Architect", instructions: "ARCH\nSTUBFINAL " + J(ARCH) },
    { id: "agent-2", type: "agent", x: 40, y: 700, slot: 2, name: "DevA", instructions: "DEVA\nSTUBFINAL " + J(report("catalog built", ["src/catalog.js"], [], "")) + "\nSTUBWRITE src/catalog.js catalog-v1", sandbox: "workspace-write" },
    { id: "agent-4", type: "agent", x: 460, y: 700, slot: 3, name: "DevB", instructions: "DEVB\nSTUBFINAL " + J(report("checkout built", ["src/checkout.js"], [], "")) + "\nSTUBWRITE src/checkout.js checkout-v1" + devBLines, sandbox: "workspace-write" },
    { id: "agent-3", type: "agent", x: 900, y: 100, slot: 4, name: "Reviewer", instructions: "REV\nSTUBFINAL {\"approved\":true}" }],
    [], "- Users browse the catalog\n- Users pay at checkout");
  fs.writeFileSync(PMFILE, J({ tasks, deferred: [] }));
  for (const f of [LOG, EXECLOG, E.STUBFAILFILE]) fs.rmSync(f, { force: true });
  await fresh(); await loadFile(name); await click(".proj-open"); await sleep(1200);
  await pick(".proj-architect", "agent-1"); await pick(".proj-reviewer", "agent-3");
  await click('.proj-dev-check[data-agent="agent-2"]'); await click('.proj-dev-check[data-agent="agent-4"]'); await sleep(400);
  await pick(".proj-approval-mode", mode);
  return dir;
};
const twoTasks = [task("a", "Build the catalog", "agent-2", ["R1"], ["C1"], []), task("b", "Build the checkout", "agent-4", ["R2"], ["C2"], ["a"])];
const waitIdle = async (label, seconds = 150) => check(label, await idle(seconds), await status());
const count = n => names().filter(x => x === n).length;
const memoryOf = name => { const dir = path.join(TDIR, name, "project"); const f = fs.readdirSync(dir).filter(x => x.endsWith(".json") && !x.endsWith(".checkpoints.json") && !x.endsWith(".chat.json"))[0]; return JSON.parse(fs.readFileSync(path.join(dir, f), "utf8")); };
const completionOf = (name, taskId) => memoryOf(name).entries.filter(e => e.key.startsWith("done:") && e.taskId === taskId).at(-1);
const finalReviews = () => calls().filter(c => c.startsWith("REV") && c.includes("Final review")).length;
// what the report concerns is chosen by name in the picker (choosing the kind empties the form); nothing chosen = the app works it out
const report2 = async (kind, text, ...ids) => { await pick(".proj-req-kind", kind); for (const x of ids) await click(`.proj-steer .fp-option[data-id="${x}"] input`); await type(".proj-req-text", text); await click(".proj-req-send"); };
const analyses = () => count("Impact Analyst");
const preview = (change, part = "") => txt(`.proj-change[data-id="${change}"] .ci${part}`);
const noIds = s => !!s && !/\btask-\d+\b|\b[RC]\d+\b/.test(s);
const ask = async question => { await type(".proj-chat-input", question); await click(".proj-chat-send"); return await txt(".proj-chat-log"); };
const openChanges = async () => { await ev(`document.querySelector('.proj-changes')?.setAttribute('open','')`); await sleep(300); };

console.log("-- 1: a bug on a finished project: the impact first (no AI call), then only the corrective work");
{
  await setup("chg", twoTasks, "Supervised");
  await click(".proj-start");
  check("the plan waits for approval", await waitFor(async () => (await disabled(".proj-approve-plan")) === false, 90), await status());
  await click(".proj-approve-plan");
  await waitIdle("the project is built");
  check("the project is Completed (two tasks, one final review)", (await status()) === "Completed" && boardOf("chg").tasks.length === 2 && finalReviews() === 1, await status());
  const before = names().length, devA = count("DEVA"), devB = count("DEVB");
  const memBefore = completionOf("chg", "task-2");
  await report2("Bug", "The catalog page shows no prices", "task-1");
  check("the report is analysed at once: a change waits for approval", await waitFor(async () => await exists('.proj-change[data-id="CH1"][data-status="Planned"]'), 30), await txt(".proj-changes"));
  await openChanges();
  const panel = (await txt(".proj-changes")) ?? "";
  check("the impact is listed in words before any work: the catalog is changed, the checkout (which depends on it) is checked again", /Build the catalog/.test((await preview("CH1", " .ci-redo")) ?? "") && /Build the checkout/.test((await preview("CH1", " .ci-check")) ?? "") && noIds(await preview("CH1")), panel);
  check("no agent ran for the analysis, the project is still Completed, completed work is untouched", names().length === before && (await status()) === "Completed" && boardOf("chg").tasks.filter(t => t.state === "Completed").length === 2, await status());
  check("the corrective task is Proposed (not Pending)", boardOf("chg").tasks.some(t => t.state === "Proposed" && /^Fix CH1/.test(t.title)));
  check("nothing is invalidated yet", completionOf("chg", "task-1").status === "Verified" && completionOf("chg", "task-2").status === memBefore.status);
  const answer = await ask("what does CH1 affect?");
  check("the chat answers from the stored data (no agent call): what it touches and what is at risk", /CH1/.test(answer ?? "") && /task-1/.test(answer ?? "") && /task-2 \(At risk\)/.test(answer ?? "") && names().length === before, answer?.slice(-300));
  check("what waits for me names the change", /CH1/.test(await ask("what waits for me?")) && names().length === before);
  await click(".proj-change-approve");
  check("approved: only the corrective task runs (the project goes on by itself)", await waitFor(async () => count("DEVA") === devA + 1, 180), String(count("DEVA")));
  await waitIdle("the project ends");
  check("Completed again, without a restart", (await status()) === "Completed" && boardOf("chg").tasks.length === 3 && boardOf("chg").tasks.every(t => t.state === "Completed"), await status());
  check("nothing unaffected ran again: task-2's Developer did not run, one more review only, no repeated final review", count("DEVB") === devB && names().length === before + 2 && finalReviews() === 1, `${count("DEVB")}/${devB} ${names().length - before} ${finalReviews()}`);
  const b = boardOf("chg"), ch = b.project.changes[0];
  check("the change is Verified; the dependent was Cleared because the fix changed no file it owns", ch.status === "Verified" && ch.atRisk[0].state === "Cleared" && ch.reVerified.includes("task-1"), JSON.stringify(ch.atRisk));
  check("the touched task is Verified again by the app; the dependent's memory was never touched", completionOf("chg", "task-1").status === "Verified" && completionOf("chg", "task-1").statusBy === "app" && completionOf("chg", "task-2").status === memBefore.status && completionOf("chg", "task-2").updatedAt === memBefore.updatedAt);
  await openChanges();
  check("the panel shows it Verified", await exists('.proj-change[data-id="CH1"][data-status="Verified"]'));
  check("the answer to 'what was re-verified' comes from the stored data", /Verified again: task-1/.test(await ask("what was re-verified for CH1?")));
  await openPanel();
  check("every earlier checkpoint is kept and the fix has its own", await ev(`['task-1','task-2','task-3'].every(t => [...document.querySelectorAll('.proj-checkpoint')].some(r=>r.children[1].innerText===t))`));

  console.log("-- 2: a second cycle: a change request that rewrites a requirement (a blueprint revision) and asks for the final review again");
  const revisions = memoryOf("chg").revisions.length, devB2 = count("DEVB"), devA2 = count("DEVA");
  await pick(".proj-req-kind", "Change");
  await pick(".proj-chg-req", "R2");
  await type(".proj-chg-reqtext", "Users pay at checkout with a card or a voucher");
  await click(".proj-chg-final");
  await type(".proj-req-text", "Vouchers must work at the checkout");
  await click(".proj-req-send");
  check("CH2 is analysed (ids are never reused): the checkout is changed", await waitFor(async () => await exists('.proj-change[data-id="CH2"][data-status="Planned"]'), 30) && /Build the checkout/.test((await preview("CH2", " .ci-redo")) ?? ""), await txt(".proj-changes"));
  check("the blueprint is not changed before the approval", memoryOf("chg").revisions.length === revisions);
  await click('.proj-change[data-id="CH2"] .proj-change-approve');
  check("approved: the requirement is a new blueprint revision by the person", await waitFor(async () => memoryOf("chg").revisions.length === revisions + 1, 60) && memoryOf("chg").revisions.at(-1).author === "user" && /voucher/.test(JSON.stringify(memoryOf("chg").revisions.at(-1))), JSON.stringify(memoryOf("chg").revisions.at(-1)).slice(0, 200));
  await waitFor(async () => count("DEVB") === devB2 + 1, 180);
  await waitIdle("the project ends again");
  check("Completed again; the final review ran again because it was asked for; the first task's Developer did not run", (await status()) === "Completed" && finalReviews() === 2 && count("DEVA") === devA2 && boardOf("chg").project.changes[1].status === "Verified", `${await status()} ${finalReviews()}`);
  check("the checkout task is Verified again by the app after the Reviewer", completionOf("chg", "task-2").status === "Verified" && completionOf("chg", "task-2").statusBy === "app", JSON.stringify(completionOf("chg", "task-2")));

  console.log("-- 3: an impact that cannot be determined reliably asks the person (nothing is guessed)");
  const tasksNow = boardOf("chg").tasks.length, callsNow = names().length;
  await report2("Bug", "the whole thing feels slow and ugly");
  check("the report needs the person: one analysis was asked, nothing was made", await waitFor(async () => await exists('.proj-change[data-id="CH3"][data-status="NeedsPerson"]'), 60) && boardOf("chg").tasks.length === tasksNow && names().length === callsNow + 1 && analyses() === 1, `${names().length - callsNow} ${await txt(".proj-changes")}`);
  await openChanges();
  await click('.proj-change[data-id="CH3"] .proj-change-redo');
  await click('.proj-change[data-id="CH3"] .fp-option[data-id="R1"] input');
  await click('.proj-change[data-id="CH3"] .proj-change-analyse');
  check("analysed again with a feature chosen by name: now it has a plan to confirm, and no second analysis was paid for", await waitFor(async () => await exists('.proj-change[data-id="CH3"][data-status="Planned"]'), 30) && /Users browse the catalog/.test((await preview("CH3", " .ci-features")) ?? "") && analyses() === 1, await txt('.proj-change[data-id="CH3"]'));
  await click('.proj-change[data-id="CH3"] .proj-change-dismiss');
  check("dismissing it changes nothing", await waitFor(async () => await exists('.proj-change[data-id="CH3"][data-status="Dismissed"]'), 20) && boardOf("chg").tasks.length === tasksNow && (await status()) === "Completed", await status());
}

console.log("-- 4: Autonomous: a person's request still waits for the confirmation; after it the project goes on to Completed by itself");
{
  await setup("chgauto", twoTasks, "Autonomous");
  await click(".proj-start");
  check("the project completes by itself", await waitFor(async () => (await status()) === "Completed", 240), await status());
  const devA = count("DEVA"), before = names().length;
  await report2("Bug", "The catalog page shows no prices", "task-1");
  await openChanges();
  check("the impact is shown and nothing runs before the confirmation", await waitFor(async () => await exists('.proj-change[data-id="CH1"][data-status="Planned"]'), 30) && names().length === before, await txt(".proj-changes"));
  await click(".proj-change-approve");
  check("one click: run and Completed again", await waitFor(async () => count("DEVA") === devA + 1, 120) && await waitFor(async () => (await status()) === "Completed" && boardOf("chgauto").project.changes[0]?.status === "Verified", 180), await status());
  check("only the corrective task and its review ran", names().length === before + 2 && count("DEVB") === 1, `${names().length - before}`);
}

console.log("-- 5: the same report twice: refused from now on; a duplicate stored by an earlier version is cancelled in the panel");
{
  await setup("chgdup", twoTasks, "Supervised");
  await click(".proj-start");
  await waitFor(async () => (await disabled(".proj-approve-plan")) === false, 90);
  await click(".proj-approve-plan");
  await waitIdle("the project is built");
  // from here on DevA cannot finish, so the corrective task of CH1 stays unfinished
  const file = path.join(WDIR, "chgdup.json"), flow = JSON.parse(fs.readFileSync(file, "utf8"));
  flow.nodes.find(n => n.id === "agent-2").instructions = "DEVA\nSTUBFINAL " + J({ ...report("cannot do it", [], [], ""), status: "blocked" });
  fs.writeFileSync(file, J(flow));
  await fresh(); await loadFile("chgdup"); await click(".proj-open"); await sleep(1200);
  const text = "The catalog page shows no prices";
  await report2("Bug", text, "R1");
  await waitFor(async () => await exists('.proj-change[data-id="CH1"][data-status="Planned"]'), 30);
  await report2("Bug", "the catalog page shows  NO prices");
  check("an identical report is refused as it is sent: no second change, no second task", /identical to CH1/.test((await txt(".proj-steer-notice")) ?? "") && boardOf("chgdup").project.changes.length === 1 && boardOf("chgdup").tasks.length === 3, await txt(".proj-steer-notice"));
  await openChanges();
  await click('.proj-change[data-id="CH1"] .proj-change-approve');
  await waitFor(async () => boardOf("chgdup").tasks.some(t => t.id === "task-3" && t.state === "Blocked"), 180);
  await waitIdle("the project waits with the corrective task unfinished");
  await report2("Bug", text + " at all", "R1");
  await waitFor(async () => await exists('.proj-change[data-id="CH2"][data-status="Planned"]'), 30);
  // what an earlier version left behind: CH2 with the very same text, approved, its task waiting next to CH1's
  const boardDir = path.join(TDIR, "chgdup"), boardFile = path.join(boardDir, fs.readdirSync(boardDir).find(f => f.endsWith(".json")));
  const stored = JSON.parse(fs.readFileSync(boardFile, "utf8"));
  Object.assign(stored.project.changes[1], { text: stored.project.changes[0].text, status: "Fixing", approvedBy: "you" });
  stored.tasks.find(t => t.id === "task-4").state = "Pending";
  fs.writeFileSync(boardFile, J(stored));
  await fresh(); await loadFile("chgdup"); await click(".proj-open"); await sleep(1200);
  await openChanges();
  const calledBefore = names().length;
  check("the panel says which request CH2 duplicates", /Identical to CH1 \(task-3 Blocked\)/.test((await txt('.proj-change[data-id="CH2"] .proj-change-duplicate')) ?? ""), await txt(".proj-changes"));
  await click('.proj-change[data-id="CH2"] .proj-change-cancel');
  const cancelling = (await txt('.proj-change[data-id="CH2"] .proj-change-preview')) ?? "";
  check("cancelling first shows, by name, what will happen and changes nothing", /has not started/.test(cancelling) && !/\btask-\d+\b/.test(cancelling) && boardOf("chgdup").tasks.length === 4, cancelling);
  await click('.proj-change[data-id="CH2"] .proj-change-cancel-confirm');
  check("CH2 is cancelled", await waitFor(async () => await exists('.proj-change[data-id="CH2"][data-status="Cancelled"]'), 20), await txt(".proj-changes"));
  const after = boardOf("chgdup");
  check("task-4 is off the plan and kept in the history", after.tasks.length === 3 && !after.tasks.some(t => t.id === "task-4") && after.project.cancelledTasks.some(x => x.changeId === "CH2" && x.task.id === "task-4") && await exists('.proj-change-removed[data-task="task-4"]'), J(after.tasks.map(t => t.id)));
  check("CH1 and its task stay, without CH2's instruction", after.project.changes[0].status === "Fixing" && after.tasks.find(t => t.id === "task-3").state === "Blocked" && (after.tasks.find(t => t.id === "task-3").personFeedback ?? []).length === 0, J(after.tasks.find(t => t.id === "task-3").personFeedback));
  check("nothing was run or resumed by the cancellation", names().length === calledBefore && (await status()) === "Stopped" && (await disabled(".proj-stop")) === true, await status());
  check("no duplicate is left", !(await exists(".proj-change-duplicate")));
}

console.log("-- 6: only a description: the feature is suggested and found from the words, or by one analysis; the choice can be corrected; no id is typed or read");
{
  await setup("chgplain", twoTasks, "Supervised");
  await click(".proj-start");
  await waitFor(async () => (await disabled(".proj-approve-plan")) === false, 90);
  await click(".proj-approve-plan");
  await waitIdle("the project is built");
  const calledBefore = names().length;
  await pick(".proj-req-kind", "Change");
  const text = "Paying at checkout fails";
  await type(".proj-req-text", text);
  check("the description takes 12,000 characters and counts them live", (await ev(`document.querySelector('.proj-req-text').maxLength`)) === 12000 && (await txt(".proj-chg-count")) === `${text.length} / 12,000 characters`, await txt(".proj-chg-count"));
  check("the affected feature is suggested by name while typing", /Users pay at checkout/.test((await txt('.proj-steer .fp-suggestion[data-id="R2"]')) ?? ""), await txt(".proj-steer .fp"));
  await type(".proj-steer .fp-search", "brows");
  check("the list is searched by name", (await ev(`[...document.querySelectorAll('.proj-steer .fp-option')].map(o=>o.dataset.id).join()`)) === "R1", await txt(".proj-steer .fp-list"));
  check("no internal id is shown in the request form", noIds(await txt(".proj-steer .fp")), await txt(".proj-steer .fp"));
  await click(".proj-req-send");
  await openChanges();
  check("found from the words, without an agent, and shown before anything runs", await waitFor(async () => await exists('.proj-change[data-id="CH1"][data-status="Planned"]'), 30) && /words of your description/.test((await preview("CH1", " .ci-how")) ?? "") && /Users pay at checkout/.test((await preview("CH1", " .ci-features")) ?? "") && names().length === calledBefore && noIds(await preview("CH1")), await txt(".proj-changes"));
  await click('.proj-change[data-id="CH1"] .proj-change-dismiss');

  fs.writeFileSync(E.STUBIMPACTFILE, J({ features: ["R1"], newWork: false, reason: "The shop window is the product list.", criteria: ["Every product is shown with its picture"] }));
  await pick(".proj-req-kind", "Change");
  await type(".proj-req-text", "The window of the shop looks empty");
  await click(".proj-req-send");
  check("words that name nothing: ONE focused analysis, and its answer is shown with its reason and criteria", await waitFor(async () => await exists('.proj-change[data-id="CH2"][data-status="Planned"]'), 60) && analyses() === 1 && /shop window is the product list/.test((await preview("CH2", " .ci-how")) ?? "") && /Users browse the catalog/.test((await preview("CH2", " .ci-features")) ?? "") && /with its picture/.test((await preview("CH2", " .ci-tasks")) ?? ""), `${analyses()} ${await txt(".proj-changes")}`);
  await click('.proj-change[data-id="CH2"] .proj-change-redo');
  await click('.proj-change[data-id="CH2"] .fp-option[data-id="R1"] input');
  await click('.proj-change[data-id="CH2"] .fp-option[data-id="R2"] input');
  await click('.proj-change[data-id="CH2"] .proj-change-analyse');
  check("the person corrects what it concerns: the preview and the plan are made again", await waitFor(async () => /Users pay at checkout/.test((await preview("CH2", " .ci-features")) ?? "") && /You chose/.test((await preview("CH2", " .ci-how")) ?? ""), 30) && boardOf("chgplain").tasks.filter(t => t.state === "Proposed").length === 1, await txt('.proj-change[data-id="CH2"]'));
  const devB = count("DEVB");
  await click('.proj-change[data-id="CH2"] .proj-change-approve');
  check("confirmed with one click: the work runs and is verified", await waitFor(async () => count("DEVB") === devB + 1 || boardOf("chgplain").project.changes[1].status === "Verified", 180) && await waitFor(async () => boardOf("chgplain").project.changes[1].status === "Verified", 180), await status());
}

ws.close();
process.exit(process.exitCode ?? 0);
