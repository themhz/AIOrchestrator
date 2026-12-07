// Browser Testing (Part 3; fake Codex, waterfall project, real headless Chromium only for the failing-target case): the per-project settings (validation, save, nothing saved when invalid), a browser check whose TARGET
// cannot be reached is a test-ENVIRONMENT failure: the Developer is not run again, the independent task goes on, the wait panel offers Retry / Continue without browser evidence, nothing is marked verified; waiving lets the
// task finish, still not Verified; the dashboard has a Browser tab and the live chip. No AI requests.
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
const memoryOf = name => { const dir = path.join(TDIR, name, "project"); const f = fs.readdirSync(dir).filter(x => x.endsWith(".json") && !x.endsWith(".checkpoints.json") && !x.endsWith(".chat.json") && !x.endsWith(".browser.json"))[0]; return JSON.parse(fs.readFileSync(path.join(dir, f), "utf8")); };
const completionOf = (name, taskId) => memoryOf(name).entries.filter(e => e.key.startsWith("done:") && e.taskId === taskId).at(-1);
const finalReviews = () => calls().filter(c => c.startsWith("REV") && c.includes("Final review")).length;
const report2 = async (kind, text, hints) => { await pick(".proj-req-kind", kind); await type(".proj-chg-hints", hints ?? ""); await type(".proj-req-text", text); await click(".proj-req-send"); };
const ask = async question => { await type(".proj-chat-input", question); await click(".proj-chat-send"); return await txt(".proj-chat-log"); };
const openChanges = async () => { await ev(`document.querySelector('.proj-changes')?.setAttribute('open','')`); await sleep(300); };

const shot = async n => { if (E.AIO_SHOT) fs.writeFileSync(E.AIO_SHOT + "-" + n + ".png", Buffer.from((await send("Page.captureScreenshot", { format: "png" })).result.data, "base64")); };
const tab = async name => { await click(`.dash-tab[data-tab="${name}"]`); await sleep(400); };
const inspect = () => ev(`document.querySelector('.dash-inspect')?.innerText ?? ''`);
const segState = stage => ev(`document.querySelector('.dash-seg[data-stage="${stage}"]')?.dataset.state ?? null`);
const stageNode = stage => `.dash-seg[data-stage="${stage}"]`;

const SPEC = J({ version: 1, covers: ["AC1"], viewports: [1280], steps: [{ op: "goto", url: "/" }, { op: "expect", kind: "text", selector: "h1", value: "Catalog" }] });
const dashOpen = async () => { await click(".proj-dashboard"); await waitFor(async () => await exists(".dash-panel"), 20); await sleep(500); };
const dashClose = async () => { await click(".dash-close"); await sleep(500); };
const openBrowser = async () => { await ev(`document.querySelector('.proj-browser')?.setAttribute('open','')`); await sleep(300); };

console.log("-- 1: the settings: validation, nothing saved when invalid, saved and tidied when valid");
const dir = await setup("brw", [task("a", "Build the catalog", "agent-2", ["R1"], ["C1"], []), task("b", "Build the checkout", "agent-4", ["R2"], ["C2"], [])], "Autonomous",
  "");
{
  await openBrowser();
  check("the panel starts off, with the Chromium state and no Browser Testing for an existing project", /\(off\)/.test(await txt(".proj-browser summary")) && /Chromium:/.test(await txt(".bw-status")), await txt(".proj-browser summary"));
  await ev(`document.querySelector('.bw-enabled').click()`); await sleep(300);
  await pick(".bw-base", "ftp://evil.example/"); await click(".bw-save");
  check("a non-http address is refused with the reason", /http/i.test((await txt(".bw-error")) ?? "") && !(await exists(".bw-notice")), await txt(".bw-error"));
  await pick(".bw-base", "http://127.0.0.1:1"); await pick(".bw-viewports", "1280, abc"); await click(".bw-save");
  check("a viewport that is not a number is refused", /abc/.test((await txt(".bw-error")) ?? ""), await txt(".bw-error"));
  await pick(".bw-viewports", "1280"); await pick(".bw-origins", "http://user:pw@127.0.0.1:2"); await click(".bw-save");
  check("an origin with credentials is refused", !!(await txt(".bw-error")), await txt(".bw-error"));
  const f = fs.readdirSync(path.join(TDIR, "brw")).find(x => x.endsWith(".json"));
  const unsavedYet = !(fs.existsSync(path.join(TDIR, "brw")) && fs.readdirSync(path.join(TDIR, "brw")).some(x => x.endsWith(".json") && (JSON.parse(fs.readFileSync(path.join(TDIR, "brw", x), "utf8")).project?.browser?.enabled === true)));
  check("nothing invalid was saved", unsavedYet);
  await pick(".bw-origins", ""); await click(".bw-save");
  check("valid settings: Saved.", /Saved/.test((await txt(".bw-notice")) ?? "") && !(await exists(".bw-error")), (await txt(".bw-notice")) + (await txt(".bw-error")));
  check("the summary says on, and the board holds the settings", /\(on\)/.test(await txt(".proj-browser summary")) && boardOf("brw").project.browser?.enabled === true && boardOf("brw").project.browser?.baseUrl === "http://127.0.0.1:1" && JSON.stringify(boardOf("brw").project.browser?.viewports) === "[1280]", JSON.stringify(boardOf("brw").project.browser));
}

console.log("-- 2: a browser check that cannot reach its target is an ENVIRONMENT failure: no Developer loop, the other task goes on, nothing verified");
{
  fs.mkdirSync(path.join(dir, ".aio", "browser"), { recursive: true });
  fs.writeFileSync(path.join(dir, ".aio", "browser", "task-1.json"), SPEC);   // (what the Developer would have written)
  await click(".proj-start");
  check("the project stops for a decision (not Completed, not looping)", await waitFor(async () => await exists(".proj-browser-wait"), 150), await status());
  await idle(60);
  const devA = names().filter(n => n === "DEVA").length, devB = names().filter(n => n === "DEVB").length;
  const b = boardOf("brw"); const t1 = b.tasks.find(t => t.id === "task-1"), t2 = b.tasks.find(t => t.id === "task-2");
  check("task-1 waits on the browser (not Blocked, not Rejected, not verified); the independent task-2 completed", t1.browserHold && !t1.reviewApproved && t1.state !== "Blocked" && t2.state === "Completed", `${t1.state} hold=${t1.browserHold} ${t2.state}`);
  check("the Developer of task-1 was NOT asked again", devA === 1, `DevA ${devA}`);
  check("the Reviewer was not paid for task-1", calls().filter(c => c.startsWith("REV") && c.includes("task-1")).length === 0);
  const wait = (await txt(".proj-browser-wait")) ?? "";
  check("the panel names the task and the cause, and offers Retry and Continue without evidence", /task-1/.test(wait) && /could not run/i.test(wait) && (await exists(".bw-retry")) && (await exists(".bw-waive")), wait.slice(0, 200));
  check("a specific message tells the person what to do (a Developer is not the answer)", /Browser verification of task-1 could not run/.test(await ev(`document.body.innerText`)) && /Retry|Install|Continue/.test(await ev(`document.body.innerText`)));
  await shot("held");
  await openBrowser();
  await dashOpen();
  await tab("browser");
  const dt = (await txt(".dash-panel")) ?? "";
  check("the dashboard Browser tab shows the wait and that nothing is verified by the browser", /task-1/.test(dt) && /could not run|environment|waiting/i.test(dt), dt.slice(0, 300));
  await dashClose();
}

console.log("-- 3: continue without browser evidence: the task finishes after the Review, but is never Verified");
{
  await click(".bw-waive");
  check("the project finishes", await idle(150), await status());
  const t1 = boardOf("brw").tasks.find(t => t.id === "task-1");
  check("task-1 is Completed but waived and NOT review-approved (never Verified)", t1.state === "Completed" && t1.browserWaived === true && t1.reviewApproved === false, `${t1.state} waived=${t1.browserWaived} approved=${t1.reviewApproved}`);
  const e = memoryOf("brw").entries.filter(x => x.taskId === "task-1" && x.key.startsWith("done:")).at(-1);
  check("the project memory records it as Assumed, saying the browser did not verify", e && !/Verified/i.test(e.status ?? "") && /browser/i.test(e.text ?? ""), JSON.stringify(e)?.slice(0, 200));
  check("the wait panel is gone", !(await exists(".proj-browser-wait")));
}

console.log("-- 4: the Developer reports blocked while only verification is pending: sent to verification, the Developer is not run again; intended error pages are asked about, not treated as defects");
{
  const http = await import("node:http");
  const pages = http.createServer((req, res) => {
    const gone = req.url === "/missing";
    res.writeHead(gone ? 404 : 200, { "content-type": "text/html" });
    res.end("<html><head><link rel='icon' href='data:,'></head><body><main><h1>" + (gone ? "Not found" : "Catalog") + "</h1></main></body></html>");
  });
  await new Promise(r => pages.listen(0, "127.0.0.1", r));
  const dir4 = await setup("brwhand", [task("a", "Build the catalog", "agent-2", ["R1", "R2"], ["C1", "C2"], [])], "Autonomous");
  const flow = JSON.parse(fs.readFileSync(path.join(WDIR, "brwhand.json"), "utf8"));
  const blocked = { ...report("catalog built; browser verification and the final review are pending", ["src/catalog.js"], ["browser verification is pending"], ""), status: "blocked" };
  flow.nodes.find(n => n.id === "agent-2").instructions = "DEVA\nSTUBFINAL " + J(blocked) + "\nSTUBWRITE src/catalog.js catalog-v1";
  fs.writeFileSync(path.join(WDIR, "brwhand.json"), J(flow));
  await fresh(); await loadFile("brwhand"); await click(".proj-open"); await sleep(1200);   // (the team chosen by setup is kept on the board)
  await openBrowser();
  await ev(`document.querySelector('.bw-enabled').click()`); await sleep(300);
  await pick(".bw-base", "http://127.0.0.1:" + pages.address().port); await pick(".bw-viewports", "1280"); await click(".bw-save");
  fs.mkdirSync(path.join(dir4, ".aio", "browser"), { recursive: true });
  fs.writeFileSync(path.join(dir4, ".aio", "browser", "task-1.json"), J({ version: 1, covers: ["AC1"], viewports: [1280], steps: [{ op: "goto", url: "/" }, { op: "expect", kind: "text", selector: "h1", value: "Catalog" }, { op: "goto", url: "/missing" }, { op: "expect", kind: "text", selector: "h1", value: "Not found" }] }));
  for (const f of [LOG, EXECLOG]) fs.rmSync(f, { force: true });
  await click(".proj-start");
  check("the blocked report stops the project and offers verification", await waitFor(async () => await exists(".proj-verify"), 150), await status());
  await idle(60);
  check("the panel names the task and says the Developer is not run again", /task-1/.test((await txt(".proj-verify")) ?? "") && /not run again/i.test((await txt(".proj-verify")) ?? ""), (await txt(".proj-verify"))?.slice(0, 200));
  await click(".vf-run"); await sleep(600);
  check("sent to verification: In Review, nothing verified yet", boardOf("brwhand").tasks[0].state === "InReview" && !boardOf("brwhand").tasks[0].reviewApproved && !(await exists(".proj-verify")), boardOf("brwhand").tasks[0].state);
  await click(".proj-continue");
  check("the browser check runs and asks about the 404 page instead of calling it a defect or an environment failure", await waitFor(async () => await exists(".proj-browser-status"), 150), await status());
  await idle(60);
  const ask4 = (await txt(".proj-browser-status")) ?? "";
  check("the question names the page and its status", /404 GET .*\/missing/.test(ask4) && !/could not run/i.test(ask4) && (await exists(".bw-expected")) && (await exists(".bw-defect")), ask4.slice(0, 300));
  await shot("status");
  await click(".bw-expected");
  check("after 'intended' the project finishes", await waitFor(async () => boardOf("brwhand").project.status === "Completed", 150), await status());
  const t4 = boardOf("brwhand").tasks[0];
  check("task-1 is reviewed and verified by the browser; the Developer ran exactly once", t4.state === "Completed" && t4.reviewApproved === true && /browser-verified AC1/.test(t4.browserNote ?? "") && count("DEVA") === 1, `${t4.state} ${t4.reviewApproved} ${t4.browserNote} DevA ${count("DEVA")}`);
  pages.close();
}

ws.close();
process.exit(process.exitCode ?? 0);
