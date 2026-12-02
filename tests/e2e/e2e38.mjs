// Git worktree isolation for the tasks of a Task Board, with REAL Git in a throw-away repository and the fake Codex: every task in its own worktree and branch, up to 3 at once, dependencies, review in the task's own worktree, integration into a dedicated branch before a task is Completed, conflicts, nothing merged into the workspace's own branch, no hooks, sequential mode still available. No AI requests.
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
const pick = async (sel, value) => { await ev(`(()=>{const e=document.querySelector(${q(sel)});e.value=${q(value)};e.dispatchEvent(new Event('change',{bubbles:true}))})()`); await sleep(450); };
const check = (label, cond, extra) => { console.log((cond ? "PASS" : "FAIL") + "  " + label + (extra ? "  " + extra : "")); if (!cond) process.exitCode = 1; };
const txt = sel => ev(`document.querySelector(${q(sel)})?.innerText ?? null`);
const disabled = sel => ev(`document.querySelector(${q(sel)})?.disabled ?? null`);

import fs from "node:fs";
import path from "node:path";
import { execFileSync } from "node:child_process";
const E = process.env;
const EXECLOG = E.STUBEXECLOG, LOG = E.STUBLOG, WDIR = E.AIORCHESTRATOR_WORKFLOWS, HDIR = E.AIORCHESTRATOR_HISTORY, TDIR = E.AIORCHESTRATOR_TASKS, PMFILE = E.STUBPMFILE, WS = E.AIORCHESTRATOR_WSROOT;
const names = () => (fs.existsSync(LOG) ? fs.readFileSync(LOG, "utf8") : "").split("===CALL===").slice(1).map(s => s.replace(/^\r?\n/, "").split(/\r?\n/)[0].trim());
const times = () => (fs.existsSync(LOG + ".times") ? fs.readFileSync(LOG + ".times", "utf8") : "").split("\n").filter(Boolean).map(l => JSON.parse(l));
const git = (cwd, ...args) => { try { return execFileSync("git", args, { cwd, encoding: "utf8", stdio: ["ignore", "pipe", "pipe"] }).trim(); } catch (e) { return "ERR:" + (e.stderr ?? e.message); } };
const fresh = async () => { await send("Page.navigate", { url: "http://localhost:5199/" }); await sleep(3500); };
const loadFile = async name => { await click(".wfbar .wf-load-btn"); await sleep(500); const pt = await ev(`(()=>{const r=[...document.querySelectorAll('.wf-row')].find(r=>r.querySelector('.wf-row-name').innerText===${q(name)});const b=r?.querySelector('.wf-load');if(!b)return null;const x=b.getBoundingClientRect();return{x:x.left+x.width/2,y:x.top+x.height/2}})()`); if (!pt) throw new Error("not listed: " + name); await clickAt(pt.x, pt.y); await sleep(800); if (await ev(`!!document.querySelector(".wf-confirm")`)) { await click(".wf-confirm"); await sleep(700); } };
const cards = () => ev(`JSON.stringify([...document.querySelectorAll('.task-card')].map(c=>({id:c.dataset.task,col:c.closest('.task-col').dataset.state,text:c.innerText})))`).then(JSON.parse);
const card = async tid => (await cards()).find(c => c.id === tid);
const reports = () => ev(`JSON.stringify([...document.querySelectorAll('.task-report')].map(p=>p.innerText))`).then(JSON.parse);
const boardPath = () => { const d = path.join(TDIR, "wt-flow"); return path.join(d, fs.readdirSync(d).find(f => f.endsWith(".json"))); };
const board = () => JSON.parse(fs.readFileSync(boardPath(), "utf8"));
const taskOf = tid => board().tasks.find(t => t.id === tid);
const plan = tasks => fs.writeFileSync(PMFILE, JSON.stringify({ tasks }));
const T = (key, title, agent, dependsOn = []) => ({ key, title, description: "d", priority: "Medium", acceptanceCriteria: ["it works"], dependsOn, agent });
const waitIdle = async (seconds = 180) => { for (let i = 0; i < seconds * 5; i++) { await sleep(200); if (!(await ev(`!!document.querySelector('.task-running')`)) && (await disabled(".task-stop")) === true) { await sleep(400); return true; } } return false; };
const generate = async () => { await click(".task-plan"); await sleep(600); return waitIdle(60); };
const runTasks = async () => { await click(".task-run"); await sleep(800); return waitIdle(240); };
const records = () => fs.readdirSync(HDIR).filter(f => f.endsWith(".json")).sort().map(f => JSON.parse(fs.readFileSync(path.join(HDIR, f), "utf8")));
const overlap = (a, b) => a.start < b.end && b.start < a.end;

// ---- the repository: a real one, with hooks that would leave a marker if Git ever ran them
const REPO = path.join(WS, "wt-repo"), MARK = path.join(WS, "wt-hook-marker.txt");
fs.rmSync(REPO, { recursive: true, force: true }); fs.rmSync(REPO + ".aio-worktrees", { recursive: true, force: true }); fs.rmSync(MARK, { force: true });
fs.mkdirSync(path.join(REPO, "src"), { recursive: true });
git(REPO, "init", "-b", "main"); git(REPO, "config", "user.name", "Test"); git(REPO, "config", "user.email", "t@example.com");
fs.writeFileSync(path.join(REPO, "README.md"), "hello\n"); fs.writeFileSync(path.join(REPO, "src", "app.txt"), "line1\nline2\nline3\n");
git(REPO, "add", "-A"); git(REPO, "commit", "-m", "first");
for (const hook of ["pre-commit", "commit-msg", "pre-merge-commit", "post-merge", "post-checkout"]) fs.writeFileSync(path.join(REPO, ".git", "hooks", hook), `#!/bin/sh\necho ran >> "${MARK.replace(/\\/g, "/")}"\nexit 0\n`);
git(REPO, "commit", "--allow-empty", "-m", "sanity");   // proves the hooks DO run for a plain git
const hooksWork = fs.existsSync(MARK); fs.rmSync(MARK, { force: true });
const MAIN_HEAD = git(REPO, "rev-parse", "HEAD");
const mainState = () => [git(REPO, "rev-parse", "HEAD"), git(REPO, "symbolic-ref", "--short", "HEAD"), git(REPO, "status", "--porcelain"), fs.readFileSync(path.join(REPO, "src", "app.txt"), "utf8"), fs.readFileSync(path.join(REPO, "README.md"), "utf8")].join("|");
const MAIN_BEFORE = mainState();
const PLAIN = path.join(WS, "wt-plain"); fs.mkdirSync(PLAIN, { recursive: true });

// ---- the workflow: four workers (workspace-write, each writes its own file), a reviewer; two more workers that both edit src/app.txt
const Rq = { id: "requirements", type: "requirements", x: 40, y: 100, slot: 0 };
const W = (n, i, name, file, text) => ({ id: "agent-" + n, type: "agent", x: 340 + 300 * (i % 3), y: 100 + 160 * Math.floor(i / 3), slot: i + 1, name, instructions: `${name.toUpperCase().replace(/ /g, "")}\nSTUBFINAL implemented ${file}\nSTUBWRITE ${file} ${text}`, sandbox: "workspace-write" });
const nodes = [Rq, W(1, 0, "DevA", "a.txt", "alpha"), W(2, 1, "DevB", "b.txt", "bravo"), W(4, 2, "DevC", "c.txt", "charlie"), W(5, 3, "DevD", "d.txt", "delta"), W(6, 4, "EditOne", "src/app.txt", "one"), W(7, 5, "EditTwo", "src/app.txt", "two"),
  { id: "agent-3", type: "agent", x: 340, y: 600, slot: 7, name: "Reviewer", instructions: 'REV\nSTUBFINAL {"approved": true}' }];
const wf = (name, workspace) => fs.writeFileSync(path.join(WDIR, name + ".json"), JSON.stringify({ version: 1, requirements: "build a small project", workspace, nodes, connections: [{ from: "requirements", to: "agent-1" }] }));
fs.mkdirSync(WDIR, { recursive: true });
wf("wt-flow", REPO);
wf("wt-nogit", PLAIN);

await send("Page.enable");
await send("Emulation.setDeviceMetricsOverride", { width: 1500, height: 1500, deviceScaleFactor: 1, mobile: false });
await fresh(); await loadFile("wt-flow");
await click(".task-open"); await sleep(600);
const P = ".task-panel";

console.log("-- 1: it is optional and off by default; it needs a Git repository");
check("(the test hooks do run for a plain git, so 'no hook ran' below means something)", hooksWork);
check("the controls exist: 'Isolated Git worktrees' (off) and 'Tasks at once' (disabled until it is on)", (await ev(`document.querySelector('.task-worktrees').checked`)) === false && (await disabled(".task-parallel")) === true && (await ev(`document.querySelector('.task-parallel').value`)) === "3");
await pick(".task-reviewer", "agent-3");
await click(".task-worktrees"); await sleep(1500);
check("switching it on is saved with the board and Git is asked about the workspace", board().useWorktrees === true && board().parallelTasks === 3 && (await disabled(".task-parallel")) === false);
check("it says what Git found: the branch and commit of the workspace", new RegExp(`Git repository on main at ${MAIN_HEAD.slice(0, 8)}`).test((await txt(".task-git")) ?? ""), await txt(".task-git"));

console.log("-- 2: three independent tasks at once, a fourth that depends on two of them");
plan([T("a", "Add file A", "agent-1"), T("b", "Add file B", "agent-2"), T("c", "Add file C", "agent-4"), T("d", "Add file D (needs A and B)", "agent-5", ["a", "b"])]);
check("the Project Manager planned four tasks", await generate() && (await cards()).length === 4);
fs.rmSync(LOG, { force: true }); fs.rmSync(LOG + ".times", { force: true }); fs.rmSync(EXECLOG, { force: true });
check("the run finished", await runTasks());
const tm = times();
const t = n => tm.find(x => x.agent === n);
check("the three independent tasks ran AT THE SAME TIME", !!t("DEVA") && !!t("DEVB") && !!t("DEVC") && overlap(t("DEVA"), t("DEVB")) && overlap(t("DEVB"), t("DEVC")) && overlap(t("DEVA"), t("DEVC")), JSON.stringify(tm.map(x => [x.agent, x.start % 100000, x.end % 100000])));
check("the dependent task started only after both of its dependencies had finished", t("DEVD").start >= Math.max(t("DEVA").end, t("DEVB").end));
check("all four tasks are Completed (each after its merge)", ["task-1", "task-2", "task-3", "task-4"].every(i => taskOf(i).state === "Completed" && taskOf(i).integration === "Merged" && /^[0-9a-f]{40}$/.test(taskOf(i).integratedCommit)), JSON.stringify(board().tasks.map(x => [x.id, x.state, x.integration])));
const b = board();
check("the board recorded the integration branch and each task's branch and worktree", /^aio\/wt-flow-[0-9a-f]{6}\/integration$/.test(b.integrationBranch) && b.baseCommit === MAIN_HEAD && b.baseBranch === "main" && b.tasks.every(x => x.branch === `aio/${b.integrationBranch.split("/")[1]}/${x.id}` && x.worktree === `${REPO}.aio-worktrees\\${b.integrationBranch.split("/")[1]}\\${x.id}`), JSON.stringify([b.integrationBranch, b.tasks[0].branch, b.tasks[0].worktree]));
const IB = b.integrationBranch, IP = b.integrationPath;
check("real Git agrees: one branch per task and the integration branch exist", git(REPO, "branch", "--list", "aio/*", "--format=%(refname:short)").split("\n").length === 5);
check("the integration branch has one merge commit per task, 'Integrate task-N: …'", git(REPO, "log", "--merges", "--format=%s", IB).split("\n").filter(s => /^Integrate task-\d: /.test(s)).length === 4);
check("their files are in the integration branch's worktree", ["a.txt", "b.txt", "c.txt", "d.txt"].every(f => fs.existsSync(path.join(IP, f))) && git(IP, "status", "--porcelain") === "");
check("the dependent task's own worktree already contained the dependencies' files (it started from the integrated work)", fs.existsSync(path.join(taskOf("task-4").worktree, "a.txt")) && fs.existsSync(path.join(taskOf("task-4").worktree, "b.txt")) && !fs.existsSync(path.join(taskOf("task-3").worktree, "a.txt")));
check("the agents ran inside the task worktrees: each worktree has its own task's file and its branch is checked out there", ["task-1", "task-2", "task-3", "task-4"].every((i, n) => fs.existsSync(path.join(taskOf(i).worktree, ["a", "b", "c", "d"][n] + ".txt")) && git(taskOf(i).worktree, "symbolic-ref", "--short", "HEAD") === taskOf(i).branch));
check("NOTHING was merged into the workspace: its branch, commit, files and status are exactly as before", mainState() === MAIN_BEFORE && !fs.existsSync(path.join(REPO, "a.txt")));
check("no remote exists and nothing was pushed", git(REPO, "remote") === "");
check("no Git hook ran (the orchestrator started every Git command with hooks disabled)", !fs.existsSync(MARK));
check("the board shows the branch, the worktree and the integration of each task", /Branch: aio\/.*\/task-1/.test((await card("task-1")).text) && /Worktree: .*aio-worktrees/.test((await card("task-1")).text) && /Integration: merged \([0-9a-f]{8}\)/.test((await card("task-1")).text), (await card("task-1")).text);
check("and the integration branch with its counters", (await txt(`${P} .task-integration-branch`)) === IB && /4 merged/.test(await txt(`${P} .task-merged-count`)) && /0 in conflict/.test(await txt(`${P} .task-conflict-count`)));
const rec = records().find(r => r.steps.some(s => s.taskPhase === "implement"));
check("the history has the merges as steps, and the agent steps with their tasks", rec.steps.filter(s => s.type === "integration" && s.status === "Completed").length === 4 && rec.steps.filter(s => s.type === "agent").length === 8 && rec.status === "Completed", JSON.stringify(rec.steps.map(s => s.type + ":" + s.taskPhase)));
const execs = (fs.existsSync(EXECLOG) ? fs.readFileSync(EXECLOG, "utf8") : "").split(String.fromCharCode(10)).filter(Boolean).map(l => JSON.parse(l));
const cdOf = x => x.argv[x.argv.indexOf("--cd") + 1];
check("every agent run, the four reviews included, was started with --cd inside a task worktree; none in the workspace itself", execs.length === 8 && execs.every(x => x.argv.includes("--cd") && cdOf(x).includes(".aio-worktrees") && cdOf(x).toLowerCase() !== REPO.toLowerCase()) && execs.filter(x => x.agent === "REV").length === 4, JSON.stringify(execs.map(x => [x.agent, x.argv.includes("--cd") ? cdOf(x) : null])));
check("they used the usual security overrides and workspace-write only inside those folders", execs.every(x => x.argv.join(" ").includes("approval_policy") && !x.argv.join(" ").includes("danger-full-access")));

console.log("-- 3: a merge conflict blocks only that task and keeps its worktree");
plan([T("e", "Edit the app one way", "agent-6"), T("f", "Edit the app another way", "agent-7"), T("g", "Independent file", "agent-1")]);
fs.rmSync(LOG, { force: true });
check("three more tasks were planned", await generate() && (await cards()).length === 7);
check("the run finished", await runTasks());
const [t5, t6, t7] = ["task-5", "task-6", "task-7"].map(taskOf);
const completed = [t5, t6].filter(x => x.state === "Completed"), blocked = [t5, t6].filter(x => x.state === "Blocked");
check("one of the two conflicting tasks was merged, the other is Blocked with a conflict", completed.length === 1 && blocked.length === 1 && blocked[0].integration === "Conflict" && /Merge conflict in src\/app\.txt/.test(blocked[0].note), JSON.stringify([t5.state, t6.state, blocked[0]?.note]));
check("the independent task still completed (the run went on)", t7.state === "Completed" && t7.integration === "Merged");
const bt = blocked[0];
check("the blocked task's worktree and branch are preserved with its committed work", fs.existsSync(bt.worktree) && fs.readFileSync(path.join(bt.worktree, "src", "app.txt"), "utf8").trim() === (bt.id === "task-5" ? "one" : "two") && git(bt.worktree, "status", "--porcelain") === "" && /^[0-9a-f]{40}$/.test(git(REPO, "rev-parse", bt.branch)));
check("the integration worktree is clean, with no half-done merge", git(IP, "status", "--porcelain") === "" && git(IP, "rev-parse", "-q", "--verify", "MERGE_HEAD").startsWith("ERR") && fs.readFileSync(path.join(IP, "src", "app.txt"), "utf8").trim() === (bt.id === "task-5" ? "two" : "one"));
check("the board shows CONFLICT, the files and that the worktree is kept", /Integration: CONFLICT/.test((await card(bt.id)).text) && /src\/app\.txt/.test((await card(bt.id)).text) && (await card(bt.id)).col === "Blocked");
check("the conflict count is shown and the report names the blocked task", /1 in conflict/.test(await txt(`${P} .task-conflict-count`)) && (await reports()).some(r => /1 task\(s\) are Blocked/.test(r)), JSON.stringify(await reports()));
check("the workspace is still untouched", mainState() === MAIN_BEFORE);
const rec2 = records().find(r => r.steps.some(s => s.taskPhase === "implement"));
check("the history has the failed merge (with the conflict) and the execution is Failed", rec2.steps.some(s => s.type === "integration" && s.status === "Failed" && /Merge conflict/.test(s.error)) && rec2.status === "Failed");
check("no hook ran", !fs.existsSync(MARK));

console.log("-- 4: a finished task's worktree can be removed, but never with uncommitted work");
const done = taskOf("task-1");
fs.writeFileSync(path.join(done.worktree, "wip.txt"), "uncommitted");
await click(`.task-card[data-task="task-1"] .task-rm-wt`);
check("with an uncommitted file the removal is refused and nothing is deleted", fs.existsSync(path.join(done.worktree, "wip.txt")) && /Not removed/.test((await txt(".task-notice")) ?? ""), await txt(".task-notice"));
fs.rmSync(path.join(done.worktree, "wip.txt"));
await click(`.task-card[data-task="task-1"] .task-rm-wt`);
check("when clean it is removed; the branch stays and the card no longer lists the worktree", !fs.existsSync(done.worktree) && /^[0-9a-f]{40}$/.test(git(REPO, "rev-parse", done.branch)) && !/Worktree:/.test((await card("task-1")).text) && taskOf("task-1").worktree === undefined);
check("(a Blocked task has no such button: its worktree stays)", !(await ev(`!!document.querySelector('.task-card[data-task="${bt.id}"] .task-rm-wt')`)));

console.log("-- 5: sequential execution is still available");
await click(".task-worktrees"); await sleep(800);
check("turning it off is saved; 'Tasks at once' is disabled again", board().useWorktrees === false && (await disabled(".task-parallel")) === true);
plan([T("h", "Sequential task", "agent-1")]);
check("one more task was planned", await generate() && (await cards()).length === 8);
const branchesBefore = git(REPO, "branch", "--list", "aio/*");
fs.rmSync(LOG, { force: true });
check("the run finished", await runTasks());
check("the task ran in the workspace itself (its file is there), with no branch and no worktree", taskOf("task-8").state === "Completed" && fs.existsSync(path.join(REPO, "a.txt")) && taskOf("task-8").worktree === undefined && git(REPO, "branch", "--list", "aio/*") === branchesBefore);
check("only that task ran (the blocked ones were not retried)", names().join(" ") === "DEVA REV", names().join(" "));

console.log("-- 6: a workspace that is not a Git repository");
await click(".task-close"); await sleep(250);
await fresh(); await loadFile("wt-nogit");
await click(".task-open"); await sleep(600);
await click(".task-worktrees"); await sleep(1500);
check("the board says the workspace is not a Git repository and Run tasks is not offered", /not a Git repository|root folder of the repository/i.test((await txt(".task-git")) ?? "") && (await disabled(".task-run")) === true && /Worktree isolation/.test((await txt(".task-run-hint")) ?? ""), await txt(".task-git"));
check("nothing was created next to the workspace", !fs.existsSync(PLAIN + ".aio-worktrees"));
await click(".task-close"); await sleep(250);

console.log("-- 7: nothing was ever touched in the workspace's own history");
check("the workspace's branch is still main at its original commit, with the original files", git(REPO, "rev-parse", "main") === MAIN_HEAD && git(REPO, "symbolic-ref", "--short", "HEAD") === "main" && fs.readFileSync(path.join(REPO, "src", "app.txt"), "utf8") === "line1\nline2\nline3\n");
check("no hook ran at any point", !fs.existsSync(MARK));
ws.close();
