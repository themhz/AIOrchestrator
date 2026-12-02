// H2 of the v1.0 security audit: only this computer, and only the browser that opened the sign-in link, may use the app (see LocalAccess.cs).
// Raw HTTP requests (node:http, so that any Host / Origin header can be sent) against the app the runner started (http://localhost:5199,
// with the runner's token), the signed-in test browser (CDP), and extra instances of the app started here on other ports. No AI request.
import http from "node:http";
import crypto from "node:crypto";
import path from "node:path";
import { spawn, execFileSync } from "node:child_process";

const E = process.env, TOKEN = E.AIORCHESTRATOR_ACCESS_TOKEN, PORT = 5199, BIN = E.AIO_APP_BIN;
const check = (label, cond, extra) => { console.log((cond ? "PASS" : "FAIL") + "  " + label + (extra ? "  " + extra : "")); if (!cond) process.exitCode = 1; };
const sleep = ms => new Promise(r => setTimeout(r, ms));

// One request. headers.Host defaults to localhost:<port>; pass Host: null to send none.
const req = (method, p, headers = {}, body = null, port = PORT) => new Promise((resolve, reject) => {
  const h = { Host: `localhost:${port}`, ...headers };
  for (const k of Object.keys(h)) if (h[k] === null) delete h[k];
  if (body !== null) { h["Content-Type"] ??= "application/x-www-form-urlencoded"; h["Content-Length"] = Buffer.byteLength(body); }
  const r = http.request({ host: "127.0.0.1", port, method, path: p, headers: h, setHost: false }, res => {
    let data = ""; res.setEncoding("utf8"); res.on("data", c => data += c); res.on("end", () => resolve({ status: res.statusCode, headers: res.headers, body: data }));
  });
  r.on("error", reject);
  if (body !== null) r.write(body);
  r.end();
});
// A WebSocket handshake: resolves with 101 when the server upgrades, else with the HTTP status it answered.
const upgrade = (p, headers = {}, port = PORT) => new Promise((resolve, reject) => {
  const h = { Host: `localhost:${port}`, Connection: "Upgrade", Upgrade: "websocket", "Sec-WebSocket-Version": "13", "Sec-WebSocket-Key": crypto.randomBytes(16).toString("base64"), ...headers };
  const r = http.request({ host: "127.0.0.1", port, method: "GET", path: p, headers: h, setHost: false });
  r.on("upgrade", (res, socket) => { socket.destroy(); resolve(res.statusCode); });
  r.on("response", res => { res.resume(); resolve(res.statusCode); });
  r.on("error", reject);
  r.end();
});
const signIn = (token, headers = {}, port = PORT) => req("POST", "/auth", headers, new URLSearchParams({ token }).toString(), port);
const cookieOf = res => (res.headers["set-cookie"] ?? []).map(c => c.split(";")[0]).join("; ");

console.log("-- 1: without the session cookie nothing of the app is served");
const page = await req("GET", "/", { Accept: "text/html", "Sec-Fetch-Mode": "navigate", "Sec-Fetch-Site": "none" });
check("the page: 401, a sign-in explanation, nothing of the app", page.status === 401 && /Sign-in required/.test(page.body) && !/blazor/i.test(page.body) && !page.body.includes(TOKEN), page.status);
for (const [what, method, p] of [["the Blazor script", "GET", "/_framework/blazor.web.js"], ["the app's own script", "GET", "/canvas.js"], ["the stylesheet", "GET", "/app.css"], ["the Blazor / SignalR negotiation", "POST", "/_blazor/negotiate?negotiateVersion=1"]]) {
  const r = await req(method, p, { Origin: `http://localhost:${PORT}` }, method === "POST" ? "" : null);
  check(`${what}: 401`, r.status === 401, r.status);
}
check("the Blazor WebSocket without the cookie: no upgrade (401)", (await upgrade("/_blazor?id=x", { Origin: `http://localhost:${PORT}` })) === 401);

console.log("-- 2: signing in");
const auth = await req("GET", "/auth");
check("the sign-in page needs no session, is never cached and has a strict CSP with a nonce", auth.status === 200 && auth.headers["cache-control"] === "no-store" && /script-src 'nonce-[^']+'/.test(auth.headers["content-security-policy"] ?? "") && /default-src 'none'/.test(auth.headers["content-security-policy"] ?? ""));
check("the token is never in the sign-in page (it stays in the link's fragment, which is never sent to the server)", !auth.body.includes(TOKEN) && auth.body.includes("location.hash"));
const wrong = await signIn("x".repeat(64));
check("a wrong token: 401, no cookie", wrong.status === 401 && !wrong.headers["set-cookie"]);
const inQuery = await req("POST", "/auth?token=" + TOKEN, {}, "");
check("the token in the URL instead of the body is not accepted (it would end up in logs)", inQuery.status === 401 && !inQuery.headers["set-cookie"], inQuery.status);
const foreign = await signIn(TOKEN, { Origin: "http://attacker.example" });
check("the right token from another site's page: 403, no cookie", foreign.status === 403 && !foreign.headers["set-cookie"]);
const ok = await signIn(TOKEN, { Origin: `http://localhost:${PORT}` });
const setCookie = (ok.headers["set-cookie"] ?? []).join(" | ");
const COOKIE = cookieOf(ok);
check("the right token: 204 and the session cookie (HttpOnly, SameSite=Strict, the whole site)", ok.status === 204 && /aio_session_5199=/.test(setCookie) && /httponly/i.test(setCookie) && /samesite=strict/i.test(setCookie) && /path=\//i.test(setCookie), setCookie.replace(/=[^;]+/, "=…"));
check("the cookie is not the token (an HMAC of it)", COOKIE.length > 20 && !COOKIE.includes(TOKEN));

console.log("-- 3: with the cookie the app works");
const home = await req("GET", "/", { Cookie: COOKIE });
check("the page is served", home.status === 200 && /blazor/i.test(home.body));
check("as are its files", (await req("GET", "/canvas.js", { Cookie: COOKIE })).status === 200 && (await req("GET", "/_framework/blazor.web.js", { Cookie: COOKIE })).status === 200);
const negotiate = await req("POST", "/_blazor/negotiate?negotiateVersion=1", { Cookie: COOKIE, Origin: `http://localhost:${PORT}` }, "");
const connectionToken = (() => { try { return JSON.parse(negotiate.body).connectionToken; } catch { return null; } })();
check("the Blazor negotiation from the app's own page", negotiate.status === 200 && !!connectionToken, negotiate.status);
check("the Blazor WebSocket from the app's own page: upgraded (101)", (await upgrade(`/_blazor?id=${connectionToken}`, { Cookie: COOKIE, Origin: `http://localhost:${PORT}` })) === 101);
check("127.0.0.1 and [::1] are the same app (loopback names)", (await req("GET", "/", { Cookie: COOKIE, Host: `127.0.0.1:${PORT}` })).status === 200 && (await req("GET", "/", { Cookie: COOKIE, Host: `[::1]:${PORT}` })).status === 200);

console.log("-- 4: DNS rebinding and cross-site requests are refused, even with the cookie");
check("Host attacker.example (a rebound DNS name): 400 for the page", (await req("GET", "/", { Cookie: COOKIE, Host: `attacker.example:${PORT}` })).status === 400);
check("... for the Blazor negotiation (also with a matching Origin)", (await req("POST", "/_blazor/negotiate?negotiateVersion=1", { Cookie: COOKIE, Host: `attacker.example:${PORT}`, Origin: `http://attacker.example:${PORT}` }, "")).status === 400);
check("... for the sign-in page", (await req("GET", "/auth", { Host: `attacker.example:${PORT}` })).status === 400);
check("... and for the WebSocket", (await upgrade(`/_blazor?id=x`, { Cookie: COOKIE, Host: `attacker.example:${PORT}`, Origin: `http://attacker.example:${PORT}` })) === 400);
for (const [what, host] of [["another port (localhost:80)", "localhost"], ["another port (localhost:5200)", "localhost:5200"], ["no Host header", null], ["a name that only starts like localhost", `localhost.attacker.example:${PORT}`], ["an IPv4 address of this machine that is not loopback-named", `0.0.0.0:${PORT}`]])
  check(`Host ${what}: 400`, (await req("GET", "/", { Cookie: COOKIE, Host: host })).status === 400);
for (const [what, origin] of [["another site", "http://attacker.example"], ["an opaque (sandboxed) page", "null"], ["another app on this computer", "http://localhost:5200"], ["https instead of http", `https://localhost:${PORT}`]])
  check(`Origin of ${what}: 403 for the Blazor negotiation`, (await req("POST", "/_blazor/negotiate?negotiateVersion=1", { Cookie: COOKIE, Origin: origin }, "")).status === 403);
check("a cross-site WebSocket with the cookie: no upgrade (403)", (await upgrade(`/_blazor?id=${connectionToken}`, { Cookie: COOKIE, Origin: "http://attacker.example" })) === 403);
check("a cross-site / same-site fetch without Origin (Sec-Fetch-Site): 403", (await req("POST", "/_blazor/negotiate?negotiateVersion=1", { Cookie: COOKIE, "Sec-Fetch-Site": "cross-site", "Sec-Fetch-Mode": "cors" }, "")).status === 403 && (await req("GET", "/canvas.js", { Cookie: COOKIE, "Sec-Fetch-Site": "same-site", "Sec-Fetch-Mode": "no-cors" })).status === 403);
check("a link from another site may still open the page (the browser does not send the SameSite=Strict cookie then)", (await req("GET", "/", { "Sec-Fetch-Site": "cross-site", "Sec-Fetch-Mode": "navigate", Accept: "text/html" })).status === 401);

console.log("-- 5: headers against framing and leaks");
check("X-Frame-Options DENY, frame-ancestors 'none', no referrer, nosniff", home.headers["x-frame-options"] === "DENY" && /frame-ancestors 'none'/.test(home.headers["content-security-policy"] ?? "") && home.headers["referrer-policy"] === "no-referrer" && home.headers["x-content-type-options"] === "nosniff");

console.log("-- 6: the browser: the signed-in test browser works, a browser without the link sees nothing");
const cdp = async wsUrl => {
  const ws = new WebSocket(wsUrl); await new Promise(r => (ws.onopen = r));
  let id = 0; const pending = new Map(); ws.onmessage = m => { const d = JSON.parse(m.data); pending.get(d.id)?.(d); };
  const send = (method, params = {}) => new Promise(r => { const i = ++id; pending.set(i, r); ws.send(JSON.stringify({ id: i, method, params })); });
  const ev = async expr => (await send("Runtime.evaluate", { expression: expr, returnByValue: true, awaitPromise: true })).result?.result?.value;
  return { ws, send, ev };
};
const targets = await (await fetch("http://127.0.0.1:9333/json")).json();
const pageTarget = targets.find(t => t.type === "page" && t.url.startsWith(`http://localhost:${PORT}`));
const main = await cdp(pageTarget.webSocketDebuggerUrl);
await main.send("Page.navigate", { url: `http://localhost:${PORT}/` }); await sleep(3500);
check("the browser that opened the sign-in link uses the app (the canvas and the Requirements node are there)", await main.ev(`!!document.querySelector('#node-requirements')`));
check("its address bar never shows the token", !(await main.ev("location.href")).includes(TOKEN));
const browserWs = (await (await fetch("http://127.0.0.1:9333/json/version")).json()).webSocketDebuggerUrl;
const browser = await cdp(browserWs);
const context = (await browser.send("Target.createBrowserContext")).result.browserContextId;
const created = (await browser.send("Target.createTarget", { url: `http://localhost:${PORT}/`, browserContextId: context })).result.targetId;
await sleep(2500);
const other = await cdp((await (await fetch("http://127.0.0.1:9333/json")).json()).find(t => t.id === created).webSocketDebuggerUrl);
check("a browser profile without the sign-in sees only 'Sign-in required', not the app", /Sign-in required/.test(await other.ev("document.body.innerText")) && !(await other.ev(`!!document.querySelector('#node-requirements')`)));
await other.send("Page.navigate", { url: `http://localhost:${PORT}/auth#${"0".repeat(64)}` }); await sleep(2500);
check("a wrong sign-in link: refused, and the token is removed from the address bar", /not valid/.test(await other.ev("document.body.innerText")) && (await other.ev("location.href")) === `http://localhost:${PORT}/auth`);
await other.send("Page.navigate", { url: `http://localhost:${PORT}/` }); await sleep(1500);
check("so that browser still sees nothing", /Sign-in required/.test(await other.ev("document.body.innerText")));
await browser.send("Target.disposeBrowserContext", { browserContextId: context });
other.ws.close(); main.ws.close(); browser.ws.close();

console.log("-- 7: more instances: loopback only, the token never reaches the output, the environment, or a bad token");
const started = [];
const startApp = (port, args, env) => {
  const out = { text: "", exit: null };
  const p = spawn(path.join(BIN, "AIOrchestrator.exe"), args, { cwd: BIN, env: { ...E, ASPNETCORE_URLS: "", ASPNETCORE_ENVIRONMENT: "Production", AIORCHESTRATOR_NO_BROWSER: "1", ...env }, windowsHide: true });
  p.stdout.on("data", d => out.text += d); p.stderr.on("data", d => out.text += d); p.on("exit", c => out.exit = c);
  started.push(p);
  return { p, out };
};
const waitFor = async (cond, ms) => { for (let i = 0; i < ms / 250; i++) { if (await cond()) return true; await sleep(250); } return false; };
const listening = port => { try { return execFileSync("powershell", ["-NoProfile", "-Command", `[bool](Get-NetTCPConnection -LocalPort ${port} -State Listen -ErrorAction SilentlyContinue)`], { encoding: "utf8" }).trim() === "True"; } catch { return false; } };
try {
  const token2 = crypto.randomBytes(32).toString("hex");
  const a = startApp(5299, ["--urls", "http://localhost:5299"], { AIORCHESTRATOR_ACCESS_TOKEN: token2 });
  const up = await waitFor(async () => { try { return (await req("GET", "/auth", {}, null, 5299)).status === 200; } catch { return false; } }, 30000);
  const s2 = up ? await signIn(token2, {}, 5299) : null;
  check("a second instance with its own token (port 5299): its token signs in, the first one's does not", up && s2.status === 204 && (await signIn(TOKEN, {}, 5299)).status === 401, s2?.status);
  check("a cookie of one instance does not open the other", (await req("GET", "/", { Cookie: COOKIE.replace("5199", "5299") }, null, 5299)).status === 401 && (await req("GET", "/", { Cookie: cookieOf(s2) }, null, 5299)).status === 200);
  a.p.kill(); await waitFor(() => a.out.exit !== null, 10000);
  check("its console output says where it runs, but never the token", /running at http:\/\/localhost:5299\//.test(a.out.text) && !a.out.text.includes(token2) && a.out.text.length > 0, JSON.stringify(a.out.text.split("\n").filter(l => /running|sign-in|shortcut/i.test(l)).slice(0, 3)));

  for (const [what, args, env] of [["--urls http://0.0.0.0:5298 (every network interface)", ["--urls", "http://0.0.0.0:5298"], {}], ["--urls http://+:5298", ["--urls", "http://+:5298"], {}],
                                   ["--urls http://192.168.1.10:5298 (a network address)", ["--urls", "http://192.168.1.10:5298"], {}], ["ASPNETCORE_URLS=http://*:5298", [], { ASPNETCORE_URLS: "http://*:5298" }],
                                   ["ASPNETCORE_HTTP_PORTS=5298 (all interfaces)", [], { ASPNETCORE_HTTP_PORTS: "5298" }]]) {
    const b = startApp(5298, args, env);
    const exited = await waitFor(() => b.out.exit !== null, 30000);
    check(`refused to start with ${what}: exit 1, never listening, says why`, exited && b.out.exit === 1 && !listening(5298) && /only listens on this computer/.test(b.out.text), JSON.stringify([b.out.exit, b.out.text.trim().slice(0, 120)]));
  }
  const bad = "short-but-secret-value";
  const c = startApp(5297, ["--urls", "http://localhost:5297"], { AIORCHESTRATOR_ACCESS_TOKEN: bad });
  check("a launcher token that is too weak stops the app; the message does not repeat it", await waitFor(() => c.out.exit !== null, 30000) && c.out.exit === 1 && /AIORCHESTRATOR_ACCESS_TOKEN must be/.test(c.out.text) && !c.out.text.includes(bad) && !listening(5297), c.out.text.trim().slice(0, 120));
} finally {
  for (const p of started) { try { p.kill(); } catch { } }
}
