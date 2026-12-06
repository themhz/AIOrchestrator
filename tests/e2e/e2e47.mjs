// The Context Builder in a waterfall project (fake Codex, NO Git): the project's context budget is set in the panel; the second Developer's
// prompt carries the built context - its requirement, the security constraint, the decision and component that concern it, the first task's
// report with its notes and its open issue (labelled as reported / Assumed) - and nothing of the other requirement, no free-text dependency
// block; the Reviewer gets the context without the dependency reports; the panel shows the cost per verified task, the app's estimate apart
// from what Codex reported.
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


const J = o => JSON.stringify(o);
const ARCH = { summary: "PLAN: the catalog first, then the checkout",
  components: [{ name: "CatalogPage", responsibility: "lists the products", requirements: ["R1"], files: ["src/catalog.js"] },
               { name: "CheckoutFlow", responsibility: "takes the payment", requirements: ["R2"], files: ["src/checkout.js"] }],
  interfaces: [], dataModel: [], decisions: [{ decision: "Prices are integer cents", reason: "no rounding errors", requirements: ["R2"] }],
  constraints: [{ constraint: "Never store card numbers", kind: "security" }], commands: { build: "", test: "", run: "" }, risks: [], order: ["CatalogPage", "CheckoutFlow"] };
const report = (summary, files, openIssues, notesForNext) => ({ status: "done", summary, filesChanged: files, commands: [], decisions: [], limitations: [], openIssues, notesForNext });
const task = (key, title, agent, requirements, components, dependsOn) => ({ key, title, description: "d", priority: "Medium", complexity: "normal",
  acceptanceCriteria: [title + " works"], dependsOn, agent, requirements, components, files: [], tests: [], risk: "low", deliverables: [] });

console.log("-- 1: a waterfall project whose prompts are built from the approved blueprint and the memory, within its budget");
{
  const SHOP = folder("context");
  wf("context", SHOP, [Rq,
    { id: "agent-1", type: "agent", x: 460, y: 100, slot: 1, name: "Architect", instructions: "ARCH\nSTUBFINAL " + J(ARCH) },
    { id: "agent-2", type: "agent", x: 40, y: 700, slot: 2, name: "DevA", instructions: "DEVA\nSTUBFINAL " + J(report("catalog built", ["src/catalog.js"], ["no discounts yet"], "NEXT-NOTE: prices are integer cents")), sandbox: "workspace-write" },
    { id: "agent-4", type: "agent", x: 460, y: 700, slot: 3, name: "DevB", instructions: "DEVB\nSTUBFINAL " + J(report("checkout built", ["src/checkout.js"], [], "")), sandbox: "workspace-write" },
    { id: "agent-3", type: "agent", x: 900, y: 100, slot: 4, name: "Reviewer", instructions: "REV\nSTUBFINAL {\"approved\":true}" }],
    [], "- Users browse the catalog\n- Users pay at checkout");
  fs.writeFileSync(PMFILE, J({ tasks: [task("a", "Build the catalog", "agent-2", ["R1"], ["C1"], []), task("b", "Build the checkout", "agent-4", ["R2"], ["C2"], ["a"])], deferred: [] }));
  for (const f of [LOG, EXECLOG, E.STUBFAILFILE]) fs.rmSync(f, { force: true });

  await fresh(); await loadFile("context");
  await click(".proj-open"); await sleep(1200);
  await pick(".proj-architect", "agent-1"); await pick(".proj-reviewer", "agent-3");
  await click('.proj-dev-check[data-agent="agent-2"]'); await click('.proj-dev-check[data-agent="agent-4"]'); await sleep(400);
  check("the context budget field shows the profile's own as its placeholder", (await ev(`document.querySelector('.proj-context')?.placeholder`)) === "3000");
  await pick(".proj-context", "2000");
  check("the project's context budget is saved", boardOf("context").project?.contextTokens === 2000, JSON.stringify(boardOf("context").project?.contextTokens));
  await click(".proj-start");
  check("the plan waits for approval", await waitFor(async () => (await disabled(".proj-approve-plan")) === false, 90), await status());
  await click(".proj-approve-plan");
  check("the project is Completed", await waitFor(async () => (await status()) === "Completed", 240), await status());

  const first = c => c.split(/\r?\n/)[0].trim();
  const devB = calls().filter(c => first(c) === "DEVB");
  const p = devB[0] ?? "", ctx = p.slice(p.indexOf("Context ("));
  check("the second Developer's prompt carries the built context", p.includes("Context (") && /\[R2\] Users pay at checkout/.test(p) && /\[K1\] Never store card numbers \(security\)/.test(p)
        && /\[D1\] Prices are integer cents/.test(p) && /\[C2\] CheckoutFlow/.test(p), ctx.slice(0, 900));
  check("... with the first task's report and notes, labelled as reported", /\[task-1\] Build the catalog \(reported by its Developer; approved by the Reviewer\)/.test(p) && p.includes("NEXT-NOTE: prices are integer cents"), ctx.slice(0, 900));
  check("... and its open issue, as Assumed knowledge", /no discounts yet/.test(p) && /\(Assumed\)/.test(p), ctx.slice(0, 900));
  check("... and nothing of the other requirement, no free-text dependency block", !p.includes("Users browse the catalog") && !p.includes("Completed tasks this one depends on"));
  check("... within the project's budget (2,000 estimated tokens: 8,000 characters, the format instructions included)", ctx.length > 0 && ctx.length <= 8000 && Buffer.byteLength(ctx, "utf8") / 4 <= 2000, String(ctx.length));
  const reviews = calls().filter(c => first(c) === "REV" && c.includes("Task task-2:"));
  check("the Reviewer gets the context, without the dependency reports", reviews.length >= 1 && reviews[0].includes("Context (") && reviews[0].includes("[R2]") && !reviews[0].includes("[task-1]"), reviews[0]?.slice(reviews[0].indexOf("Context ("), reviews[0].indexOf("Context (") + 500));

  const per = await txt(".proj-per-verified");
  check("the panel shows the cost per verified task: the app's estimate apart from what Codex reported", /Per verified task \(2 approved by the Reviewer/.test(per ?? "") && /estimated prompt tokens sent \(the app's estimate\)/.test(per ?? "") && /reported by Codex: \d/.test(per ?? ""), per);
  const t = boardOf("context").tasks;
  check("every task's cost keeps the estimate of its prompts", t.every(x => x.cost?.estimatedPrompt > 0 && x.reviewApproved === true), JSON.stringify(t.map(x => [x.id, x.cost?.estimatedPrompt, x.reviewApproved])));
}

ws.close();
process.exit(process.exitCode ?? 0);
