// The Execution History as a person reads it: the latest Final Review pinned with every finding, newest first by day, plain words before technical detail, filters, search, copy buttons.
// The records are written by the test (no agent runs at all). Drives the real page via CDP with real mouse events.
const target = await (await fetch("http://localhost:9333/json")).json();
const ws = new WebSocket(target.find(t => t.type === "page").webSocketDebuggerUrl);
await new Promise(r => (ws.onopen = r));
let id = 0; const pending = new Map();
ws.onmessage = m => { const d = JSON.parse(m.data); pending.get(d.id)?.(d); };
const send = (method, params = {}) => new Promise(r => { const i = ++id; pending.set(i, r); ws.send(JSON.stringify({ id: i, method, params })); });
const ev = async expr => { const r = (await send("Runtime.evaluate", { expression: expr, returnByValue: true, awaitPromise: true })).result; if (r.exceptionDetails) throw new Error(JSON.stringify(r.exceptionDetails)); return r.result.value; };
const sleep = ms => new Promise(r => setTimeout(r, ms));
const q = s => JSON.stringify(s);
const center = sel => ev(`(()=>{const e=document.querySelector(${q(sel)}); if(!e) return null; e.scrollIntoView({block:'center'}); const r=e.getBoundingClientRect();return {x:r.left+r.width/2,y:r.top+r.height/2}})()`);
const mouse = (type, x, y) => send("Input.dispatchMouseEvent", { type, x, y, button: "left", clickCount: 1, buttons: type === "mouseReleased" ? 0 : 1 });
const click = async sel => { const { x, y } = await center(sel); await mouse("mouseMoved", x, y); await mouse("mousePressed", x, y); await mouse("mouseReleased", x, y); await sleep(500); };
const check = (label, cond, extra) => { console.log((cond ? "PASS" : "FAIL") + "  " + label + (extra && !cond ? "  " + extra : "")); if (!cond) process.exitCode = 1; };
const txt = sel => ev(`document.querySelector(${q(sel)})?.innerText ?? null`);
const count = sel => ev(`document.querySelectorAll(${q(sel)}).length`);
const exists = sel => ev(`!!document.querySelector(${q(sel)})`);
const all = (sel, f = "e.innerText") => ev(`[...document.querySelectorAll(${q(sel)})].map(e => ${f})`);
const type = async (sel, text) => { await ev(`(()=>{const e=document.querySelector(${q(sel)});e.value=${q(text)};e.dispatchEvent(new Event('input',{bubbles:true}))})()`); await sleep(500); };
const pick = async (sel, value) => { await ev(`(()=>{const e=document.querySelector(${q(sel)});e.value=${q(value)};e.dispatchEvent(new Event('change',{bubbles:true}))})()`); await sleep(500); };

import fs from "node:fs";
import path from "node:path";
const E = process.env;
const HDIR = E.AIORCHESTRATOR_HISTORY;
const shot = async n => { if (E.AIO_SHOT) fs.writeFileSync(E.AIO_SHOT + "-" + n + ".png", Buffer.from((await send("Page.captureScreenshot", { format: "png" })).result.data, "base64")); };

// ---- the stored history: a project over two days, an ordinary run, and a sparse record of an older version
const J = JSON.stringify;
const at = (day, minute) => `2026-12-0${day}T10:${String(minute).padStart(2, "0")}:00Z`;
const step = (day, minute, phase, name, more = {}) => ({ type: "agent", nodeId: name, name, startedAt: at(day, minute), durationMs: 65000, status: "Completed", taskPhase: phase, input: `input of ${name} at ${day}/${minute}`, output: "{}", tools: [], ...more });
const done = J({ status: "done", summary: "Added the cart page" });
const sentBack = J({ approved: false, criteria: [], tests: [], problems: [{ criterion: "AC1", file: "src/cart.js", problem: "Quantities are ignored" }], feedback: "" });
const finalBad = J({ approved: false, problems: [{ requirement: "R2", problem: "Checkout charges twice" }, { requirement: "R3", problem: "No orders page for admins" }, { requirement: "", problem: "The README is empty" }], feedback: "Not ready for customers." });
const cart = "Task task-1: Shopping cart\nPriority: High\nAcceptance criteria:\n- [AC1] the total counts quantities\n";
const project = { version: 1, id: "20261205T100000Z-aaaaaaaa", workflow: "shop", requirements: "- Users browse\n- Users pay\n- Admins see orders", startedAt: at(5, 0), endedAt: at(6, 30), status: "Failed", steps: [
  step(5, 1, "architect", "Architect", { output: J({ summary: "A small web shop" }) }),
  step(5, 2, "plan", "Planner", { decision: "1 task(s) created, 0 duplicate(s) skipped, 0 requirement(s) deferred" }),
  step(5, 3, "implement", "Dev", { taskId: "task-1", taskRound: 0, input: cart, output: done }),
  step(5, 5, "review", "Rev", { taskId: "task-1", input: cart, output: sentBack, decision: "task-1 sent back" }),
  step(6, 7, "implement", "Dev", { taskId: "task-1", taskRound: 1, input: cart, output: done }),
  step(6, 9, "review", "Rev", { taskId: "task-1", input: cart, output: J({ approved: true }), decision: "task-1 approved" }),
  step(6, 11, "final-review", "Rev", { input: "- [R1] Users browse\n- [R2] Users pay at checkout\n- [R3] Admins see orders\n", output: finalBad, decision: "final review: problems found" }),
] };
const plain = { version: 1, id: "20261207T100000Z-bbbbbbbb", workflow: "notes", requirements: "write a note", startedAt: at(7, 0), endedAt: at(7, 2), status: "Completed", steps: [step(7, 1, undefined, "Writer", { output: "A note" })] };
const sparse = { id: "20261201T100000Z-cccccccc", workflow: "old", steps: [{ name: "Someone" }] };
fs.mkdirSync(HDIR, { recursive: true });
const files = [project, plain, sparse].map(r => { const f = path.join(HDIR, r.id + ".json"); fs.writeFileSync(f, J(r)); return f; });
const bytes = () => files.map(f => fs.readFileSync(f, "utf8")).join("\n");
const before = bytes();

await send("Page.enable");
await send("Emulation.setDeviceMetricsOverride", { width: 1300, height: 1400, deviceScaleFactor: 1, mobile: false });
await send("Page.navigate", { url: "http://localhost:5199/" }); await sleep(3500);
// what the copy buttons write is kept where the test can read it
await ev(`window.__copied = null; navigator.clipboard.writeText = t => { window.__copied = t; return Promise.resolve(); }`);
const copied = async () => { await sleep(300); return await ev(`window.__copied`); };

console.log("-- 1: opening the history shows the latest result without scrolling through anything");
await click(".hist-open"); await sleep(700);
check("the latest Final Review is pinned over the list", await ev(`(()=>{const f=document.querySelector('.hist-panel .hist-final'), r=document.querySelector('.hist-panel .hist-row'); return !!f && !!r && f.getBoundingClientRect().top < r.getBoundingClientRect().top})()`));
const card = (await txt(".hist-final")) ?? "";
check("with its verdict, its project and every finding in words", /Problems found/.test(card) && /shop/.test(card) && card.includes("Users pay at checkout") && card.includes("Checkout charges twice") && card.includes("No orders page for admins") && card.includes("The README is empty"), card);
check("each finding is open and can be folded", (await count(".hist-finding")) === 3 && (await count(".hist-finding[open]")) === 3);
check("the executions are under day headings, newest first", (await count(".hist-day")) === 3 && (await all(".hist-row .hist-wf")).join() === "notes,shop,old", (await all(".hist-row .hist-wf")).join());
check("each row has start, end and duration", (await all(".hist-row .hist-end")).every(t => /→/.test(t)) && (await count(".hist-row .hist-dur")) === 3);
await shot("hist-list");

console.log("-- 2: one project: summary first, newest first, technical detail folded");
await click(".hist-final-open"); await sleep(700);
check("the Final Review is at the top of the project", await ev(`(()=>{const f=document.querySelector('.hist-panel .hist-final'), s=document.querySelector('.hist-panel .hist-step'); return !!f && f.getBoundingClientRect().top < s.getBoundingClientRect().top})()`));
const kinds = () => all(".hist-step .hist-kind", "e.textContent.trim()");
check("newest first, each kind of step told apart", (await kinds()).join() === "Final Review,Task Review,Correction,Task Review,Implementation,Planning,Architecture", (await kinds()).join());
check("tasks by title", (await all(".hist-step-name", "e.textContent")).filter(t => t === "Shopping cart").length === 4);
const outcomes = await all(".hist-step summary .hist-outcome", "e.textContent.trim()");
check("the verdict is separate from whether the run finished", outcomes.join() === "✗ Problems found,✓ Approved,● Finished,✗ Changes requested,● Finished,● Finished,● Finished" && (await all(".hist-step summary .act-status", "e.textContent")).every(s => s === "Completed"), outcomes.join());
check("every step shows date, start, end and duration", (await all(".hist-step .hist-meta-line", "e.innerText")).every(t => /2026-12-0\d \d\d:\d\d:\d\d → \d\d:\d\d:\d\d/.test(t) && /1 min|1m|65/.test(t)), (await txt(".hist-meta-line")));
check("two day headings", (await count(".hist-day")) === 2);
check("nothing is expanded: no step, no technical detail, not the requirements", (await count(".hist-step[open]")) === 0 && (await count(".hist-tech[open]")) === 0 && (await count(".hist-run-details[open]")) === 0);
await shot("hist-project");

console.log("-- 3: filters and search");
const numbers = async () => (await kinds()).join();
await pick(".hist-f-kind", "TaskReview");
check("by type", (await numbers()) === "Task Review,Task Review", await numbers());
await pick(".hist-f-outcome", "Rejected");
check("and by result", (await numbers()) === "Task Review" && /Showing 1 of 7/.test(await txt(".hist-count")), await numbers());
await click(".hist-clear");
check("clear filters", (await count(".hist-step")) === 7);
await pick(".hist-f-task", "task-1");
check("by task", (await count(".hist-step")) === 4);
await pick(".hist-f-task", "");
await pick(".hist-f-agent", "Planner");
check("by agent", (await numbers()) === "Planning");
await pick(".hist-f-agent", "");
await type(".hist-search", "quantities ARE ignored");
check("search in the reports and outputs, in any case", (await numbers()) === "Task Review", await numbers());
await type(".hist-search", "nothing-like-this");
check("no match says so", (await count(".hist-step")) === 0 && (await exists(".hist-no-match")));
await type(".hist-search", "");
await click(".hist-order");
check("oldest first on request", (await kinds())[0] === "Architecture" && /Oldest first/.test(await txt(".hist-order")));
await click(".hist-order");

console.log("-- 4: copy and technical details");
await click(".hist-final-copy");
const report = (await copied()) ?? "";
check("Copy report copies the whole Final Review", report.includes("Problems found") && report.includes("Checkout charges twice") && report.includes("No orders page for admins") && report.includes("Not ready for customers."), report);
await click(".hist-step summary");
await click(".hist-step[open] .hist-tech > summary");
await click(".hist-step[open] .hist-copy-input");
check("copy an input", ((await copied()) ?? "").includes("[R2] Users pay at checkout"), await copied());
await click(".hist-step[open] .hist-copy-output");
check("copy an output (as stored)", (await copied()) === finalBad, await copied());
await click(".hist-step[open] .hist-copy-report");
check("copy a step's report", ((await copied()) ?? "").startsWith("Final Review: Whole project"), await copied());

console.log("-- 5: old records, and nothing is changed");
await click(".hist-back"); await sleep(500);
await click(".hist-row:last-of-type .hist-view"); await sleep(600);
check("a sparse old record opens", (await count(".hist-step")) === 1 && /Someone/.test(await txt(".hist-panel")) && !(await exists(".hist-final")), await txt(".hist-panel"));
await send("Emulation.setDeviceMetricsOverride", { width: 760, height: 1100, deviceScaleFactor: 1, mobile: false });
await click(".hist-back"); await sleep(500);
await click(".hist-final-open"); await sleep(600);
check("a narrow screen: the panel fits and does not scroll sideways", await ev(`(()=>{const p=document.querySelector('.hist-panel'), r=p.getBoundingClientRect(); return r.left >= 0 && r.right <= window.innerWidth + 1 && p.scrollWidth <= p.clientWidth + 1})()`));
await shot("hist-narrow");
check("the stored records are byte for byte unchanged", bytes() === before);
check("no agent was run", !fs.existsSync(E.STUBLOG));

ws.close();
process.exit(process.exitCode ?? 0);
