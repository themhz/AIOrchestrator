// Drives the real page via CDP with real mouse events. Uses the stub codex on PATH: no AI requests.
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
const click = async sel => { const { x, y } = await center(sel); await clickAt(x, y); };
const type = async (sel, text) => { await ev(`(()=>{const e=document.querySelector(${q(sel)});e.value=${q(text)};e.dispatchEvent(new Event('input',{bubbles:true}))})()`); await sleep(300); };
const check = (label, cond, extra) => { console.log((cond ? "PASS" : "FAIL") + "  " + label + (extra ? "  " + extra : "")); if (!cond) process.exitCode = 1; };
const dragXY = async (a, b) => { await mouse("mouseMoved", a.x, a.y); await mouse("mousePressed", a.x, a.y);
  for (let i = 1; i <= 6; i++) await mouse("mouseMoved", a.x + (b.x - a.x) * i / 6, a.y + (b.y - a.y) * i / 6);
  await mouse("mouseReleased", b.x, b.y); await sleep(500); };
const dragPorts = async (from, to) => dragXY(await center(`#node-${from} .port.out`), await center(`#node-${to} .port.in`));
const edges = () => ev(`JSON.stringify([...document.querySelectorAll('path.edge')].map(e=>e.dataset.from+'>'+e.dataset.to))`).then(JSON.parse);
const edgePoint = (from, to) => ev(`(()=>{const hit=document.querySelector('path.edge-hit[data-from="${from}"][data-to="${to}"]');const len=hit.getTotalLength();
  for(let t=0.05;t<=0.95;t+=0.005){const p=hit.getPointAtLength(len*t);const r=hit.ownerSVGElement.getBoundingClientRect();const x=p.x+r.left,y=p.y+r.top;
    if(document.elementFromPoint(x,y)===hit) return {x,y};} return null})()`);
const delEdge = async (from, to) => { const pt = await edgePoint(from, to); if (!pt) throw new Error(`no clickable point for ${from}>${to}; edges=${JSON.stringify(await edges())}; pos=${await ev("JSON.stringify([...document.querySelectorAll('.node')].map(n=>n.id+':'+Math.round(n.getBoundingClientRect().left)+','+Math.round(n.getBoundingClientRect().top)+','+Math.round(n.getBoundingClientRect().bottom)))")}`); await clickAt(pt.x, pt.y); await click(".toolbar > button:first-child"); };
const runDisabled = () => ev(`[...document.querySelectorAll('#node-requirements button')].find(b=>/Run/.test(b.innerText)).disabled`);
const hint = () => ev(`document.querySelector('.hint')?.innerText ?? null`);
const status = n => ev(`document.querySelector('#node-${n} .status')?.innerText ?? null`);
const out = n => ev(`document.querySelector('#node-${n} pre').innerText`);
const isRunning = () => ev(`[...document.querySelectorAll('#node-requirements button')].some(b=>b.innerText.includes('Running'))`);
const addAgent = async (name, instr) => { await click(".toolbar > button:last-child"); await type(".form-panel input", name); await type(".form-panel textarea", instr); await click(".form-panel button:not(.secondary)"); };
const editAgent = async (n, name, instr) => { await click(`#node-${n} button.settings`); if (name) await type(".form-panel input", name); if (instr) await type(".form-panel textarea", instr); await click(".form-panel button:not(.secondary)"); };
const same = (a, b) => JSON.stringify([...a].sort()) === JSON.stringify([...b].sort());
const waitDone = async () => { for (let i = 0; i < 80 && await isRunning(); i++) await sleep(250); };


import fs from "node:fs";
import path from "node:path";
const E = process.env;
const WDIR = E.AIORCHESTRATOR_WORKFLOWS, MCPFILE = E.STUBMCPFILE, TRUST = E.STUBTRUSTFILE, CFGMODE = E.STUBCONFIGMODEFILE;
const waitFor = async (cond, ms = 60000, step = 150) => { for (let t = 0; t < ms; t += step) { if (await cond()) return true; await sleep(step); } return false; };
const fresh = async () => { await send("Page.navigate", { url: "http://localhost:5199/" }); await sleep(3500); };
const dialogText = () => ev(`document.querySelector('.wf-panel')?.innerText ?? null`);
const setReq = async text => { await ev(`(()=>{const e=document.querySelector('#node-requirements textarea');e.value=${q(text)};e.dispatchEvent(new Event('input',{bubbles:true}))})()`); await sleep(350); };
const saveAs = async name => { await click(".wfbar .wf-saveas"); await sleep(400); await type(".wf-name", name); await click(".wf-submit"); await sleep(600); };
const newBtn = async () => { await click(".wfbar .wf-new"); await sleep(600); };
const askedFirst = async () => /unsaved changes/.test((await dialogText()) ?? "");
const loadFile = async name => { if ((await dialogText()) === null) { await click(".wfbar .wf-load-btn"); await sleep(500); } const pt = await ev(`(()=>{const r=[...document.querySelectorAll('.wf-row')].find(r=>r.querySelector('.wf-row-name').innerText===${q(name)});const b=r?.querySelector('.wf-load').getBoundingClientRect();return b?{x:b.left+b.width/2,y:b.top+b.height/2}:null})()`); if (!pt) throw new Error("no saved workflow " + name); await clickAt(pt.x, pt.y); await sleep(700); };
const loadConfirm = async name => { await loadFile(name); if (await askedFirst()) { await click(".wf-confirm"); await sleep(700); } };
const file = name => JSON.parse(fs.readFileSync(path.join(WDIR, name + ".json"), "utf8"));

// ---- helpers for the connector paths
const wpApi = () => ev(`JSON.stringify(orchestratorCanvas.getWaypoints())`).then(JSON.parse);
const wpKey = w => `${w.from}>${w.to}${w.port ? ":" + w.port : ""}`;
const dOf = (from, to) => ev(`document.querySelector('path.edge[data-from="${from}"][data-to="${to}"]')?.getAttribute('d') ?? null`);
const segs = d => (d?.match(/ C /g) ?? []).length;
const handles = () => ev(`JSON.stringify([...document.querySelectorAll('.wps .wp')].map(c=>({x:+c.getAttribute('cx'),y:+c.getAttribute('cy')})))`).then(JSON.parse);
const nodeRects = () => ev(`JSON.stringify([...document.querySelectorAll('.canvas .node')].map(n=>{const c=document.querySelector('.canvas').getBoundingClientRect(),r=n.getBoundingClientRect();return{id:n.id,l:r.left-c.left,r:r.right-c.left,t:r.top-c.top,b:r.bottom-c.top}}))`).then(JSON.parse);
// sample points of an edge in canvas coordinates
const samples = (from, to, n = 60) => ev(`(()=>{const p=document.querySelector('path.edge[data-from="${from}"][data-to="${to}"]');const len=p.getTotalLength();const out=[];for(let i=0;i<=${n};i++){const q=p.getPointAtLength(len*i/${n});out.push({x:q.x,y:q.y})}return JSON.stringify(out)})()`).then(JSON.parse);
// how many samples of the middle part of the path run through a node (the ends are inside the source / target node's border area)
const crossings = async (from, to) => {
  const [rects, pts] = [await nodeRects(), await samples(from, to)];
  return pts.slice(6, -6).filter(p => rects.some(r => p.x > r.l + 1 && p.x < r.r - 1 && p.y > r.t + 1 && p.y < r.b - 1)).map(p => Math.round(p.x) + "," + Math.round(p.y)).join(" ");
};
// a clickable point of a connection near the given fraction of its length (not on a waypoint handle)
const edgePointAt = (from, to, frac) => ev(`(()=>{const hit=document.querySelector('path.edge-hit[data-from="${from}"][data-to="${to}"]');const len=hit.getTotalLength();const r=hit.ownerSVGElement.getBoundingClientRect();
  for(let k=0;k<400;k++){for(const sgn of [1,-1]){const t=${frac}+sgn*k*0.001;if(t<0.02||t>0.98)continue;const p=hit.getPointAtLength(len*t);const x=p.x+r.left,y=p.y+r.top;if(document.elementFromPoint(x,y)===hit)return {x,y};}} return null})()`);
const selectEdge = async (from, to) => { const pt = await edgePoint(from, to); if (!pt) throw new Error("no clickable point " + from + ">" + to); await clickAt(pt.x, pt.y); return pt; };
// a real double-click (two clicks, the second with clickCount 2)
const dbl = async (x, y) => { await mouse("mouseMoved", x, y); await mouse("mousePressed", x, y, 1); await mouse("mouseReleased", x, y, 1); await mouse("mousePressed", x, y, 2); await mouse("mouseReleased", x, y, 2); await sleep(500); };
const canvasOrigin = () => ev(`(()=>{const c=document.querySelector('.canvas').getBoundingClientRect();return JSON.stringify({x:c.left,y:c.top})})()`).then(JSON.parse);
const toolbarHas = text => ev(`[...document.querySelectorAll('.toolbar button')].some(b=>b.innerText.trim()===${q(text)})`);
const nearestDist = async (from, to, p) => (await samples(from, to, 400)).reduce((m, s) => Math.min(m, Math.hypot(s.x - p.x, s.y - p.y)), Infinity);
const dragNodeBy = async (n, dx, dy) => { const h = await center(`#node-${n} .node-header`); await dragXY({ x: h.x - 60, y: h.y }, { x: h.x - 60 + dx, y: h.y + dy }); };

fs.mkdirSync(WDIR, { recursive: true });
fs.writeFileSync(MCPFILE, "[]"); fs.writeFileSync(TRUST, "[]"); fs.writeFileSync(CFGMODE, "");
await send("Page.enable");
await send("Emulation.setDeviceMetricsOverride", { width: 1300, height: 900, deviceScaleFactor: 1, mobile: false });
await fresh();
await setReq("build a todo app");

console.log("-- 1: forward connections keep their normal curve; nothing is stored");
check("the default connections are drawn as one smooth curve each", segs(await dOf("requirements", "agent-1")) === 1 && segs(await dOf("agent-1", "agent-2")) === 1, await dOf("agent-1", "agent-2"));
check("no waypoints exist by default", (await wpApi()).length === 0 && (await handles()).length === 0);
check("the Reset Path button only appears for a selected connection", !(await toolbarHas("Reset Path")));

console.log("-- 2: a backward connection is routed around the nodes automatically");
await dragPorts("agent-2", "agent-1");
check("the backward connection agent-2 > agent-1 exists", same(await edges(), ["requirements>agent-1", "agent-1>agent-2", "agent-2>agent-1"]), JSON.stringify(await edges()));
const back = await dOf("agent-2", "agent-1");
check("it is a smooth multi-segment curve (not the plain S-curve)", segs(back) >= 4, back);
check("no custom waypoint was stored for it (the route is automatic)", (await wpApi()).length === 0);
{
  const rects = await nodeRects(), s = await samples("agent-2", "agent-1");
  const top = Math.min(...rects.filter(r => /agent-/.test(r.id)).map(r => r.t)), bottom = Math.max(...rects.filter(r => /agent-/.test(r.id)).map(r => r.b));
  const ys = s.slice(8, -8).map(p => p.y);
  check("it runs clear of the two nodes (above them or below them), inside the canvas", (Math.max(...ys) < top || Math.min(...ys) > bottom) && Math.min(...ys) >= 0, `top=${top} bottom=${bottom} y=${Math.min(...ys)}..${Math.max(...ys)}`);
  check("no part of it crosses a node", (await crossings("agent-2", "agent-1")) === "", await crossings("agent-2", "agent-1"));
}
check("the connection logic is untouched: the cycle is still refused (Run disabled, hint)", (await runDisabled()) && /cycle/i.test((await hint()) ?? ""), await hint());

console.log("-- 3: paths follow the nodes when they move");
const beforeMove = await dOf("agent-2", "agent-1"), fwdBefore = await dOf("requirements", "agent-1");
await dragNodeBy("agent-1", 0, 160);
const afterMove = await dOf("agent-2", "agent-1");
check("the backward path was redrawn for the moved node", afterMove !== beforeMove && segs(afterMove) >= 4);
check("a forward path was redrawn too", (await dOf("requirements", "agent-1")) !== fwdBefore);
check("still no crossing after the move", (await crossings("agent-2", "agent-1")) === "", (await crossings("agent-2", "agent-1")) + " rects=" + JSON.stringify(await nodeRects()));
await dragNodeBy("agent-1", 0, -160);
await selectEdge("agent-2", "agent-1");
await click(".toolbar > button:first-child"); await sleep(300);
check("the backward connection is removed again (Delete Connection)", same(await edges(), ["requirements>agent-1", "agent-1>agent-2"]), JSON.stringify(await edges()));
check("its path state is gone with it", (await wpApi()).length === 0);

console.log("-- 4: add a waypoint (double-click on a connection)");
const origin = await canvasOrigin();
const pt = await selectEdge("requirements", "agent-1");
check("Delete Connection and Reset Path appear for the selected connection", (await toolbarHas("Delete Connection")) && (await toolbarHas("Reset Path")));
await dbl(pt.x, pt.y);
let w = await wpApi();
check("one waypoint was stored for requirements > agent-1, where the user clicked", w.length === 1 && wpKey(w[0]) === "requirements>agent-1" && w[0].points.length === 1
  && Math.abs(w[0].points[0].x - (pt.x - origin.x)) <= 3 && Math.abs(w[0].points[0].y - (pt.y - origin.y)) <= 3, JSON.stringify(w));
check("the path is now drawn through it (two smooth segments)", segs(await dOf("requirements", "agent-1")) === 2);
check("its handle is shown on the selected connection", (await handles()).length === 1);
check("the other connection is unchanged", segs(await dOf("agent-1", "agent-2")) === 1);

console.log("-- 5: drag the waypoint");
const h0 = (await handles())[0], hp = await center(".wps .wp");
await dragXY(hp, { x: hp.x + 40, y: hp.y + 70 });
const h1 = (await handles())[0];
check("the handle moved with the mouse", Math.abs(h1.x - h0.x - 40) <= 2 && Math.abs(h1.y - h0.y - 70) <= 2, JSON.stringify({ h0, h1 }));
w = await wpApi();
check("the stored waypoint moved", w[0].points[0].x === h1.x && w[0].points[0].y === h1.y, JSON.stringify(w));
check("the path passes through the waypoint", (await nearestDist("requirements", "agent-1", h1)) < 2.5, String(await nearestDist("requirements", "agent-1", h1)));
check("dragging a waypoint did not move any node", (await nodeRects()).length === 3);

console.log("-- 6: a second waypoint goes between the right two points; paths stay smooth");
const pt2 = await edgePointAt("requirements", "agent-1", 0.8);
await dbl(pt2.x, pt2.y);
w = await wpApi();
check("two waypoints now, in path order", w[0].points.length === 2, JSON.stringify(w));
check("three smooth segments", segs(await dOf("requirements", "agent-1")) === 3);
{
  const s = await samples("requirements", "agent-1", 200);
  // smooth = no sharp corner: the direction never turns by more than ~100 degrees between neighbouring samples
  let worst = 0;
  for (let i = 2; i < s.length; i++) { const a = Math.atan2(s[i - 1].y - s[i - 2].y, s[i - 1].x - s[i - 2].x), b = Math.atan2(s[i].y - s[i - 1].y, s[i].x - s[i - 1].x); let d = Math.abs(b - a); if (d > Math.PI) d = 2 * Math.PI - d; worst = Math.max(worst, d); }
  check("the curve has no sharp corners", worst < 1.0, "max turn between samples (rad) " + worst.toFixed(2));
}

console.log("-- 7: remove a waypoint (double-click on it)");
const hc = await center(".wps .wp");
await dbl(hc.x, hc.y);
w = await wpApi();
check("one waypoint left", w.length === 1 && w[0].points.length === 1 && (await handles()).length === 1, JSON.stringify(w));
const hc2 = await center(".wps .wp");
await dbl(hc2.x, hc2.y);
check("no waypoints left: the normal curve is back", (await wpApi()).length === 0 && (await handles()).length === 0 && segs(await dOf("requirements", "agent-1")) === 1);

console.log("-- 8: Reset Path");
const pt3 = await selectEdge("requirements", "agent-1");
await dbl(pt3.x, pt3.y);
const pt4 = await edgePoint("requirements", "agent-1");
await dbl(pt4.x, pt4.y);
check("two waypoints added", (await wpApi())[0]?.points.length === 2);
await click(".reset-path");
check("Reset Path removes them all (normal curve again), the connection stays selected", (await wpApi()).length === 0 && segs(await dOf("requirements", "agent-1")) === 1 && (await toolbarHas("Delete Connection")));

console.log("-- 9: a path can be set on a backward connection too, starting from its automatic route");
await dragPorts("agent-2", "agent-1");
const autoD = await dOf("agent-2", "agent-1");
const ptb = await selectEdge("agent-2", "agent-1");
await dbl(ptb.x, ptb.y);
w = await wpApi();
const bw = w.find(x => wpKey(x) === "agent-2>agent-1");
check("the automatic route became the starting waypoints (+ the new one)", bw && bw.points.length === 5, JSON.stringify(w));
check("the path is still smooth and passes through the new waypoint", segs(await dOf("agent-2", "agent-1")) >= 5 && (await handles()).length === 5);
await click(".reset-path");
check("Reset Path on it goes back to the automatic route", (await dOf("agent-2", "agent-1")) === autoD && (await wpApi()).length === 0);
await selectEdge("agent-2", "agent-1");
await click(".toolbar > button:first-child"); await sleep(300);
check("backward connection removed again", same(await edges(), ["requirements>agent-1", "agent-1>agent-2"]));

console.log("-- 10: custom paths are saved with the workflow and loaded again");
const pa = await selectEdge("requirements", "agent-1");
await dbl(pa.x, pa.y);
const pb = await selectEdge("agent-1", "agent-2");
await dbl(pb.x, pb.y);
const pb2 = await edgePoint("agent-1", "agent-2");
await dbl(pb2.x, pb2.y);
const savedPaths = await wpApi();
const d1 = await dOf("requirements", "agent-1"), d2 = await dOf("agent-1", "agent-2");
await saveAs("paths1");
const f1 = file("paths1");
const c01 = f1.connections.find(c => c.from === "requirements"), c12 = f1.connections.find(c => c.from === "agent-1");
check("the file has the waypoints of both connections, as whole numbers", c01.waypoints?.length === 1 && c12.waypoints?.length === 2 && [...c01.waypoints, ...c12.waypoints].every(p => Number.isInteger(p.x) && Number.isInteger(p.y)), JSON.stringify(f1.connections));
check("the saved waypoints are the ones on the page", JSON.stringify(c01.waypoints) === JSON.stringify(savedPaths.find(x => x.from === "requirements").points) && JSON.stringify(c12.waypoints) === JSON.stringify(savedPaths.find(x => x.from === "agent-1").points));
check("saving did not change the connections themselves", same(f1.connections.map(c => c.from + ">" + c.to), ["requirements>agent-1", "agent-1>agent-2"]));
await newBtn();
check("(saved, nothing changed since: New does not ask)", !(await askedFirst()));
check("New: the default connections have no waypoints", (await wpApi()).length === 0 && segs(await dOf("requirements", "agent-1")) === 1 && segs(await dOf("agent-1", "agent-2")) === 1);
await loadConfirm("paths1");
check("Load: the waypoints are back", JSON.stringify(await wpApi()) === JSON.stringify(savedPaths), JSON.stringify(await wpApi()));
check("Load: the paths are drawn exactly as before", (await dOf("requirements", "agent-1")) === d1 && (await dOf("agent-1", "agent-2")) === d2);
await selectEdge("agent-1", "agent-2");
check("Load: the handles of a connection are shown when it is selected", (await handles()).length === 2);

console.log("-- 11: a changed path is an unsaved change; reset or saving clears it");
const hh = await center(".wps .wp");
await dragXY(hh, { x: hh.x + 25, y: hh.y - 25 });
await newBtn();
check("dragging a waypoint counts as an unsaved change (New asks first)", await askedFirst());
await click(".wf-panel .wf-cancel"); await sleep(400);
await saveAs("paths1");
await dragNodeBy("agent-2", 0, 0);
await newBtn();
check("after saving, nothing is unsaved", !(await askedFirst()));
await loadConfirm("paths1");
check("the moved waypoint was saved", JSON.stringify(await wpApi()) !== JSON.stringify(savedPaths) && (await wpApi()).length === 2);
await selectEdge("agent-1", "agent-2");
await click(".reset-path");
await newBtn();
check("removing the waypoints counts as an unsaved change too", await askedFirst());
await click(".wf-panel .wf-cancel"); await sleep(400);

console.log("-- 12: a workflow with no waypoints (an older file) clears the ones on the canvas");
const legacy = JSON.parse(fs.readFileSync(path.join(WDIR, "paths1.json"), "utf8"));
for (const c of legacy.connections) delete c.waypoints;
fs.writeFileSync(path.join(WDIR, "legacy-paths.json"), JSON.stringify(legacy));
await selectEdge("requirements", "agent-1");
const p5 = await edgePointAt("requirements", "agent-1", 0.5);
await dbl(p5.x, p5.y);
check("(a waypoint exists before loading)", (await wpApi()).length >= 1);
await loadConfirm("legacy-paths");
check("loading a file without waypoints leaves none", (await wpApi()).length === 0 && segs(await dOf("requirements", "agent-1")) === 1 && segs(await dOf("agent-1", "agent-2")) === 1);

console.log("-- 13: invalid waypoints are refused, the canvas stays as it was");
const bad = (name, mutate) => { const f = JSON.parse(fs.readFileSync(path.join(WDIR, "paths1.json"), "utf8")); mutate(f); fs.writeFileSync(path.join(WDIR, name + ".json"), JSON.stringify(f)); };
bad("bad-many", f => { f.connections[0].waypoints = Array.from({ length: 21 }, (_, i) => ({ x: i, y: i })); });
bad("bad-huge", f => { f.connections[0].waypoints = [{ x: 1e9, y: 5 }]; });
bad("bad-null", f => { f.connections[0].waypoints = [null]; });
bad("bad-frac", f => { f.connections[0].waypoints = [{ x: 1.5, y: 2 }]; });
bad("bad-text", f => { f.connections[0].waypoints = [{ x: "a", y: 2 }]; });
const beforeBad = JSON.stringify([await wpApi(), await edges()]);
for (const name of ["bad-many", "bad-huge", "bad-null", "bad-frac", "bad-text"]) {
  await loadFile(name);
  const t = (await dialogText()) ?? "";
  check(`${name}: refused with a reason, nothing loaded`, /invalid|not a valid|path|waypoint|workflow/i.test(t) && (await wpApi()).length === 0 && JSON.stringify([await wpApi(), await edges()]) === beforeBad, t.replace(/\s+/g, " ").slice(0, 160));
}
await click(".wf-panel .wf-cancel").catch(() => {}); await sleep(300);

console.log("-- 14: running: paths cannot be edited, and the workflow runs exactly as before");
await loadConfirm("paths1");
await selectEdge("requirements", "agent-1");
await setReq("build a todo app");
const handlesBefore = (await handles()).length;
check("(handles shown for the selected connection)", handlesBefore === 1);
await click("#node-requirements button:not(.icon):not(.stop-btn):not(.pause-btn):not(.resume-btn):not(.retry-btn)");
await waitFor(isRunning, 10000);
const wBefore = JSON.stringify(await wpApi());
const pr = await edgePoint("agent-1", "agent-2");
if (pr) await dbl(pr.x, pr.y);
const hr = await center(".wps .wp");
if (hr) await dragXY(hr, { x: hr.x + 50, y: hr.y + 50 });
check("while running, double-click and dragging change no path", JSON.stringify(await wpApi()) === wBefore);
await waitFor(async () => !(await isRunning()), 120000); await sleep(700);
check("both agents completed (the paths have no influence on the run)", (await status("agent-1")) === "Completed" && (await status("agent-2")) === "Completed", `${await status("agent-1")} / ${await status("agent-2")}`);
check("the connections taken in the run are highlighted as usual", (await ev(`document.querySelectorAll('path.edge.followed').length`)) >= 1);
check("the waypoints are still there after the run", JSON.stringify(await wpApi()) === wBefore);

console.log("-- 15: a connection deleted takes its waypoints with it");
await selectEdge("agent-1", "agent-2");
await click(".toolbar > button:first-child"); await sleep(300);
check("connection gone, only the other path is kept", same(await edges(), ["requirements>agent-1"]) && (await wpApi()).every(x => x.from === "requirements"), JSON.stringify(await wpApi()));
await dragPorts("agent-1", "agent-2");
check("a connection added again starts with no custom path", segs(await dOf("agent-1", "agent-2")) === 1 && !(await wpApi()).some(x => x.from === "agent-1"));

ws.close();
