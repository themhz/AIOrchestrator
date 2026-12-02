// TEST STUB for `codex app-server` (no network, no account). JSON-RPC lines over stdio, like the real app server.
//  - account/rateLimits/read: behaviour from the file in STUBLIMITSFILE: {"mode":"ok"|"error"|"hang"|"crash", "result":{...}, "message":"..."}; no file = an error.
//  - config/read: the effective configuration with its layers, resolved like the real one from: the user config (STUBCONFIGFILE, JSON), the
//    project layer (.codex/config.toml of the cwd / repository, loaded only for trusted projects: STUBTRUSTFILE) and the session flags (`-c` args
//    given to the app server). Failure modes come from the text file STUBCONFIGMODEFILE:
//      error | hang | nolayers | ignore-hooks | ignore-approval | ignore-sandbox | ignore-write | mcp-leak | mcp-tools
//      | ignore-websearch | ignore-envpolicy (the -c web_search / shell_environment_policy.* overrides have no effect)
//      | no-windows-sandbox (Codex's Windows sandbox is not set up: windows.sandbox is missing; by default it is "elevated", like the real one set up)
import fs from "node:fs";
import path from "node:path";
import readline from "node:readline";
import { applyOverrides, merge, projectServers, trusted } from "./mcpcore.mjs";
const argv = process.argv.slice(2);
const log = o => process.env.STUBAPPLOG && fs.appendFileSync(process.env.STUBAPPLOG, JSON.stringify({ ...o, ts: Date.now() }) + "\n");
log({ spawned: true, pid: process.pid, ppid: process.ppid, args: argv, hasApiKey: !!(process.env.OPENAI_API_KEY || process.env.CODEX_API_KEY), cwd: process.cwd() });
const cfg = (() => { try { return JSON.parse(fs.readFileSync(process.env.STUBLIMITSFILE, "utf8")); } catch { return { mode: "error", message: "stub: not logged in with ChatGPT" }; } })();
const send = o => process.stdout.write(JSON.stringify(o) + "\n");
const mode = () => {
  let text = ""; try { text = fs.readFileSync(process.env.STUBCONFIGMODEFILE, "utf8").trim(); } catch { return ""; }
  const later = /^after1:(.*)$/.exec(text);                     // "after1:<mode>": the mode applies from the SECOND config/read of the test on (a resumed run's verification)
  if (!later) return text;
  const reads = (fs.readFileSync(process.env.STUBAPPLOG, "utf8").match(/"method":"config\/read"/g) ?? []).length;
  return reads >= 2 ? later[1] : "";
};

// ---- configuration pieces ----------------------------------------------------------------------------------------------------
const parseValue = raw => {
  const v = raw.trim();
  if (v === "true") return true; if (v === "false") return false;
  if (/^-?\d+(\.\d+)?$/.test(v)) return Number(v);
  if (v.startsWith("[")) return [...v.matchAll(/'([^']*)'|"([^"]*)"/g)].map(x => x[1] ?? x[2]);
  return v.replace(/^["']|["']$/g, "");
};
const setPath = (obj, keys, value) => { let o = obj; for (const k of keys.slice(0, -1)) o = (o[k] ??= {}); o[keys.at(-1)] = value; };
const deepMerge = (a, b) => { const out = { ...a }; for (const [k, v] of Object.entries(b ?? {})) out[k] = v && typeof v === "object" && !Array.isArray(v) && out[k] && typeof out[k] === "object" && !Array.isArray(out[k]) ? deepMerge(out[k], v) : v; return out; };

// -c key=value pairs of the command line -> nested object (the "sessionFlags" layer)
function sessionFlags() {
  const out = {}; const m = mode();
  for (let i = 0; i < argv.length; i++) {
    if (argv[i] !== "-c") continue;
    const eq = (argv[i + 1] ?? "").indexOf("="); if (eq < 0) continue;
    const key = argv[i + 1].slice(0, eq), value = argv[i + 1].slice(eq + 1);
    if (m === "ignore-hooks" && key === "features.hooks") continue;
    if (m === "ignore-approval" && key === "approval_policy") continue;
    if (m === "ignore-sandbox" && key === "sandbox_mode") continue;
    if (m === "ignore-write" && key.startsWith("sandbox_workspace_write.")) continue;
    if (m === "ignore-model" && (key === "model" || key === "model_reasoning_effort")) continue;
    if (m === "ignore-websearch" && key === "web_search") continue;
    if (m === "ignore-envpolicy" && key.startsWith("shell_environment_policy.")) continue;
    setPath(out, key.split("."), parseValue(value));
  }
  return out;
}

// the project layer of cwd: nearest .codex/config.toml up to the repository root; loaded only for trusted projects
function projectLayer(cwd) {
  let d = path.resolve(cwd);
  const chain = []; let root = null;
  for (;;) { chain.push(d); if (fs.existsSync(path.join(d, ".git"))) { root = d; break; } const p = path.dirname(d); if (p === d) break; d = p; }
  for (const dir of root ? chain : [path.resolve(cwd)]) {
    const f = path.join(dir, ".codex", "config.toml"); if (!fs.existsSync(f)) continue;
    const config = {}; let table = [];
    for (const line of fs.readFileSync(f, "utf8").split(/\r?\n/)) {
      let m;
      if ((m = /^\s*\[\[?\s*([^\]]+?)\s*\]\]?\s*$/.exec(line))) { table = m[1].split(".").map(x => x.replace(/^["']|["']$/g, "")); continue; }
      if ((m = /^\s*([A-Za-z0-9_.-]+)\s*=\s*(.*)$/.exec(line))) setPath(config, [...table, ...m[1].split(".")], parseValue(m[2]));
    }
    return { folder: path.join(dir, ".codex"), config, loaded: trusted(cwd) };
  }
  return null;
}

function configRead(cwd) {
  const m = mode();
  let user = { approval_policy: "on-request", sandbox_mode: "workspace-write" };
  try { user = JSON.parse(fs.readFileSync(process.env.STUBCONFIGFILE, "utf8")); } catch {}
  const project = projectLayer(cwd);
  const flags = sessionFlags();
  let effective = deepMerge(deepMerge(user, project?.loaded ? project.config : {}), flags);

  // model / model_reasoning_effort / service_tier: an ARRAY in the fake user config is cycled per config/read (one value per agent run of a test)
  const readsSoFar = (fs.readFileSync(process.env.STUBAPPLOG, "utf8").match(/"method":"config\/read"/g) ?? []).length;
  for (const k of ["model", "model_reasoning_effort", "service_tier"]) if (Array.isArray(effective[k])) effective[k] = effective[k][(readsSoFar - 1) % effective[k].length];

  // MCP servers as the effective configuration has them: user list + loaded project servers, with the overrides applied
  let list = [];
  try { list = JSON.parse(fs.readFileSync(process.env.STUBMCPFILE, "utf8")); } catch {}
  list = merge(list, projectServers(cwd));
  let bad = null; try { applyOverrides(list, argv, msg => { throw new Error(msg); }); } catch (e) { bad = e.message; }
  if (bad) return { error: bad };
  const servers = {};
  for (const s of list) servers[s.name] = { enabled: s.enabled, ...(s.enabled_tools ? { enabled_tools: s.enabled_tools } : {}), ...(s.disabled_tools ? { disabled_tools: s.disabled_tools } : {}), command: s.transport?.command ?? null, url: s.transport?.url ?? null };
  if (m === "mcp-leak") servers.ghost = { enabled: true, command: "ghost" };
  if (m === "mcp-tools") for (const s of Object.values(servers)) if (s.enabled && s.enabled_tools) s.enabled_tools = ["something-else"];
  effective.mcp_servers = servers;
  effective.features = { hooks: true, ...(effective.features ?? {}) };   // the real default: hooks are on
  effective.web_search ??= "cached";                                      // the real default: web search on (cached)
  effective.windows = { sandbox: "elevated", ...(effective.windows ?? {}) };   // Codex's Windows sandbox, set up (the real one reports it from config.toml)
  if (m === "no-windows-sandbox") delete effective.windows.sandbox;

  const layers = [{ name: { type: "sessionFlags" }, config: flags }];
  if (project) layers.push({ name: { type: "project", dotCodexFolder: project.folder }, config: project.config, ...(project.loaded ? {} : { disabledReason: "To load project-local config, hooks, and exec policies, add this folder as a trusted project in the user config.toml." }) });
  layers.push({ name: { type: "user", file: "stub-user-config.toml" }, config: user }, { name: { type: "system", file: "stub-system-config.toml" }, config: {} });
  log({ effective: { model: effective.model ?? null, effort: effective.model_reasoning_effort ?? null, approval_policy: effective.approval_policy, sandbox_mode: effective.sandbox_mode, hooks: effective.features.hooks, write: effective.sandbox_workspace_write ?? null, web_search: effective.web_search, env_default_excludes_ignored: effective.shell_environment_policy?.ignore_default_excludes ?? null, windows_sandbox: effective.windows.sandbox ?? null, mcp_enabled: Object.entries(servers).filter(([, v]) => v.enabled).map(([k]) => k) }, projectLayer: project ? { loaded: project.loaded, keys: Object.keys(project.config) } : null, cwd: path.resolve(cwd) });
  return { result: { config: effective, origins: {}, ...(m === "nolayers" ? {} : { layers }) } };
}

const eff = (...r) => r.map(x => ({ reasoningEffort: x, description: x }));
const DEFAULT_MODELS = [   // what the fake Codex offers (model/list); STUBMODELSFILE can replace it: {"pageSize": n, "models": [...]}
  { id: "stub-fast", model: "stub-fast", displayName: "Stub Fast", isDefault: true, hidden: false, defaultReasoningEffort: "medium", supportedReasoningEfforts: eff("low", "medium", "high") },
  { id: "stub-pro", model: "stub-pro", displayName: "Stub Pro", isDefault: false, hidden: false, defaultReasoningEffort: "high", supportedReasoningEfforts: eff("medium", "high", "xhigh") },
  { id: "stub-hidden", model: "stub-hidden", displayName: "Stub Hidden", isDefault: false, hidden: true, defaultReasoningEffort: "low", supportedReasoningEfforts: eff("low") },
  { id: "gpt-6.2-sol", model: "gpt-6.2-sol", displayName: "GPT-6.2-Sol", isDefault: false, hidden: false, defaultReasoningEffort: "medium", supportedReasoningEfforts: eff("low", "medium", "high", "xhigh") },
];

// ---- JSON-RPC -------------------------------------------------------------------------------------------------------------------
let initialized = false, sawInit = false;
const rl = readline.createInterface({ input: process.stdin });
rl.on("line", line => {
  let m; try { m = JSON.parse(line); } catch { return; }
  log({ method: m.method, id: m.id, params: m.params });
  send({ method: "stub/notification", params: { ignore: "me" } });   // a notification in between: must be skipped
  if (m.method === "initialize") { sawInit = true; send({ id: m.id, result: { userAgent: "stub/1.0" } }); }
  else if (m.method === "initialized") initialized = true;
  else if (m.method === "config/read") {
    if (!sawInit || !initialized) return send({ id: m.id, error: { code: -32002, message: "Not initialized" } });
    const md = mode();
    if (md === "hang") return;
    if (md === "error") return send({ id: m.id, error: { code: -32601, message: "unknown method config/read (stub: old Codex)" } });
    const r = configRead(m.params?.cwd ?? process.cwd());
    send({ id: m.id, ...r });
  } else if (m.method === "model/list") {
    if (!sawInit || !initialized) return send({ id: m.id, error: { code: -32002, message: "Not initialized" } });
    const mm = (() => { try { return fs.readFileSync(process.env.STUBMODELSMODE, "utf8").trim(); } catch { return ""; } })();
    if (mm === "hang") return;
    if (mm === "error") return send({ id: m.id, error: { code: -32601, message: "model/list is not available (stub)" } });
    const cfgM = (() => { try { return JSON.parse(fs.readFileSync(process.env.STUBMODELSFILE, "utf8")); } catch { return {}; } })();
    const all = cfgM.models ?? DEFAULT_MODELS, size = cfgM.pageSize ?? 2;
    const start = m.params?.cursor ? Number(String(m.params.cursor).replace("page:", "")) : 0;
    const items = all.slice(start, start + size);
    send({ id: m.id, result: { data: items, nextCursor: start + size < all.length ? "page:" + (start + size) : null } });
  } else if (m.method === "account/rateLimits/read") {
    if (!sawInit || !initialized) return send({ id: m.id, error: { code: -32002, message: "Not initialized" } });
    if (cfg.mode === "crash") { console.error(cfg.message ?? "stub crash"); process.exit(1); }
    if (cfg.mode === "hang") return;
    if (cfg.mode === "error") return send({ id: m.id, error: { code: -32603, message: cfg.message ?? "failed" } });
    send({ id: m.id, result: cfg.result });
  }
});
rl.on("close", () => process.exit(0));
