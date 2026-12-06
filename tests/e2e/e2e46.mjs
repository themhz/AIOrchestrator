// Agent contracts in a waterfall project (fake Codex, NO Git, every agent STUBSTRICT): every Codex run gets its contract's schema file; the plan
// shown for approval names the Architect's components and the requirement the Project Manager deferred, with its reason; a Developer's plain-text
// answer gets one read-only reformat run (its prompt holds that answer whole) and the task completes; a Reviewer's approval that leaves out the
// required test T1 is corrected once, then sent back naming T1; the next approval reports it and the card shows it passed, with the observed exit 0.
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
const click = async sel => { const c = await center(sel); if (!c) throw new Error("nothing to click: " + sel); await clickAt(c.x, c.y); };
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

// every agent answers its contract EXACTLY as written (STUBSTRICT: the fake fills nothing in)
const J = o => JSON.stringify(o);
const ANSWERS = path.join(path.dirname(TDIR), "e2e46-review-answers.jsonl");
const met = ids => ids.map(id => ({ id, met: true, details: "" }));
fs.writeFileSync(ANSWERS, [
  // task-1 (the catalog): approved, AC1 met
  J({ approved: true, criteria: met(["AC1"]), tests: [], problems: [], feedback: "" }),
  // task-2 (the checkout): an approval that leaves out the required test T1, twice (the answer and its correction) -> sent back
  J({ approved: true, criteria: met(["AC1"]), tests: [], problems: [], feedback: "" }),
  J({ approved: true, criteria: met(["AC1"]), tests: [], problems: [], feedback: "" }),
  // task-2, round 2: T1 reported passed
  J({ approved: true, criteria: met(["AC1"]), tests: [{ id: "T1", result: "passed", details: "npm test passed" }], problems: [], feedback: "" }),
  // the final review of the application
  J({ approved: true, problems: [], feedback: "" })].join("\n") + "\n");

const ARCH = { summary: "PLAN: the catalog first, then the checkout",
  components: [{ name: "CatalogPage", responsibility: "lists the products", requirements: ["R1"], files: ["src/catalog.js"] },
               { name: "CheckoutFlow", responsibility: "takes the payment", requirements: ["R2"], files: ["src/checkout.js"] }],
  interfaces: [], dataModel: [], decisions: [], constraints: [], commands: { build: "", test: "npm test", run: "" }, risks: [], order: ["CatalogPage", "CheckoutFlow"] };
const report = (summary, commands) => ({ status: "done", summary, filesChanged: [], commands, decisions: [], limitations: [], openIssues: [], notesForNext: "" });
const RAW = "I built the catalog page; it lists the products.";
const task = (key, title, criterion, agent, requirements, tests, dependsOn) => ({ key, title, description: "d", priority: "Medium", complexity: "normal",
  acceptanceCriteria: [criterion], dependsOn, agent, requirements, components: [], files: [], tests, risk: "low", deliverables: [] });

console.log("-- 1: a waterfall project whose agents answer their contracts strictly");
{
  const SHOP = folder("contracts");
  wf("contracts", SHOP, [Rq,
    { id: "agent-1", type: "agent", x: 460, y: 100, slot: 1, name: "Architect", instructions: "ARCH\nSTUBSTRICT\nSTUBFINAL " + J(ARCH) },
    { id: "agent-2", type: "agent", x: 40, y: 700, slot: 2, name: "DevA", instructions: "DEVA\nSTUBSTRICT\nSTUBRAWONCE " + RAW + "\nSTUBFINAL " + J(report(RAW, [])), sandbox: "workspace-write" },
    { id: "agent-4", type: "agent", x: 460, y: 700, slot: 3, name: "DevB", instructions: "DEVB\nSTUBSTRICT\nSTUBCMD 0 0 npm test\nSTUBFINAL " + J(report("built the checkout", [{ command: "npm test", outcome: "passed", note: "" }])), sandbox: "workspace-write" },
    { id: "agent-3", type: "agent", x: 900, y: 100, slot: 4, name: "Reviewer", instructions: "REV\nSTUBSTRICT\nSTUBANSWERS " + ANSWERS, sandbox: "workspace-write" }],
    [], "- Users browse the catalog\n- Users pay at checkout\n- Users export their orders");
  // the Project Manager's complete plan: R1 and R2 are covered by tasks, R3 is deferred with a reason
  fs.writeFileSync(PMFILE, J({ tasks: [
    task("a", "Build the catalog", "lists products", "agent-2", ["R1"], [], []),
    task("b", "Build the checkout", "takes payment", "agent-4", ["R2"], ["npm test"], ["a"])],
    deferred: [{ requirement: "R3", reason: "the export comes after the launch" }] }));
  for (const f of [LOG, EXECLOG, E.STUBFAILFILE]) fs.rmSync(f, { force: true });

  await fresh(); await loadFile("contracts");
  await click(".proj-open"); await sleep(1200);
  await pick(".proj-architect", "agent-1"); await pick(".proj-reviewer", "agent-3");
  await click('.proj-dev-check[data-agent="agent-2"]'); await click('.proj-dev-check[data-agent="agent-4"]'); await sleep(400);
  await click(".proj-start");
  check("the plan waits for approval", await waitFor(async () => (await disabled(".proj-approve-plan")) === false, 90), await status());
  const planText = await txt(".proj-plan-text");
  check("the plan shown for approval names the Architect's components", /CatalogPage/.test(planText ?? "") && /CheckoutFlow/.test(planText ?? ""), planText);
  const coverage = await txt("p.proj-coverage");
  check("the coverage line lists the deferred requirement with its text and reason", /R3 \(Users export their orders\) - the export comes after the launch/.test(coverage ?? ""), coverage);
  const refs = await txt(".proj-proposed-refs");
  check("a proposed task names what it covers", /R1 \(Users browse the catalog\)/.test(refs ?? ""), refs);
  await click(".proj-approve-plan");
  check("the project is Completed", await waitFor(async () => (await status()) === "Completed", 240), await status());

  // every Codex run of the project was given its contract's schema file (in the app's data, next to the tasks folder)
  const runs = execs();
  const schemaOf = x => x.argv.includes("--output-schema") ? x.argv[x.argv.indexOf("--output-schema") + 1] : null;
  const missing = runs.filter(x => !schemaOf(x) || !fs.existsSync(schemaOf(x)) || !path.resolve(schemaOf(x)).startsWith(path.resolve(path.dirname(TDIR), "schemas")));
  check("every Codex run has --output-schema with an existing schema file in the app data", runs.length >= 8 && missing.length === 0, JSON.stringify({ runs: runs.length, missing: missing.map(x => x.agent + " " + schemaOf(x)) }));

  // Developer A answered plain text first: one read-only reformat run, whose prompt holds that answer whole, and the task completes
  const devA = calls().filter(c => c.split(/\r?\n/)[0].trim() === "DEVA");
  const devARuns = runs.filter(x => x.agent === "DEVA");
  check("Developer A's non-JSON answer gets ONE more run, whose prompt contains the first answer", devA.length === 2 && (devA[1].split(/Your previous answer:\r?\n/)[1] ?? "").startsWith(RAW), JSON.stringify(devA.map(c => (c.split(/Your previous answer:\r?\n/)[1] ?? "(no previous answer)").slice(0, 120))));
  check("... and that run is read-only", devARuns.length === 2 && sandboxOf(devARuns[1]) === "read-only", JSON.stringify(devARuns.map(sandboxOf)));
  const board = boardOf("contracts");
  const t1 = board.tasks.find(t => t.id === "task-1"), t2 = board.tasks.find(t => t.id === "task-2");
  check("Developer A's task completes", t1?.state === "Completed", t1?.state);

  // the Reviewer's approval without the required test T1 (and its correction) is not accepted: the task is sent back, naming T1
  const devB = calls().filter(c => c.split(/\r?\n/)[0].trim() === "DEVB");
  check("the approval that leaves out T1 is sent back (Rounds >= 1)", (t2?.rounds ?? 0) >= 1 && devB.length >= 2, JSON.stringify({ rounds: t2?.rounds, devB: devB.length }));
  check("... with feedback naming T1", devB.length >= 2 && /not accepted/.test(devB[1]) && /\bT1\b/.test(devB[1]), devB[1]?.slice(devB[1].indexOf("not accepted") - 200, devB[1].indexOf("not accepted") + 300));
  check("the next approval reports T1 and the task completes", t2?.state === "Completed" && t2.testResults?.some(r => r.id === "T1" && r.reported === "passed" && r.observedExit === 0), JSON.stringify(t2?.testResults));

  await fresh(); await loadFile("contracts");
  await click(".task-open"); await sleep(1000);
  const line = await txt('.task-card[data-task="task-2"] .task-test-result');
  check("the task card shows T1 passed with the observed exit code", /^T1\b/.test(line ?? "") && /passed \(observed: exit 0\)/.test(line ?? ""), line);
}

ws.close();
process.exit(process.exitCode ?? 0);
