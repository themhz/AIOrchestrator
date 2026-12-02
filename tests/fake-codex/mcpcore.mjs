// TEST STUB shared logic: how the fake Codex resolves MCP configuration (user-level list + project-level layer + `-c` overrides).
import fs from "node:fs";
import path from "node:path";

// STUBTRUSTFILE: JSON array of trusted directories (the real Codex keeps this in ~/.codex/config.toml; the stub never does).
export function trusted(cwd) {
  try {
    const dirs = JSON.parse(fs.readFileSync(process.env.STUBTRUSTFILE, "utf8"));
    const c = path.resolve(cwd).toLowerCase() + path.sep;
    return dirs.some(d => c.startsWith(path.resolve(d).toLowerCase() + path.sep));
  } catch { return false; }
}

// Project layer: .codex/config.toml from cwd up to the repository root (a .git), only for trusted projects.
export function projectServers(cwd) {
  if (!trusted(cwd)) return [];
  const dirs = []; let d = path.resolve(cwd), root = null;
  for (;;) { dirs.push(d); if (fs.existsSync(path.join(d, ".git"))) { root = d; break; } const p = path.dirname(d); if (p === d) break; d = p; }
  const used = root ? dirs.reverse() : [path.resolve(cwd)];            // root first, so a closer directory wins
  const out = {};
  for (const dir of used) {
    const f = path.join(dir, ".codex", "config.toml"); if (!fs.existsSync(f)) continue;
    let cur = null;
    for (const line of fs.readFileSync(f, "utf8").split(/\r?\n/)) {
      let m;
      if ((m = /^\s*\[mcp_servers\.([A-Za-z0-9_-]+)\]\s*$/.exec(line))) { cur = out[m[1]] ??= { name: m[1], enabled: true, disabled_reason: null, transport: { type: "stdio" }, auth_status: "unsupported", _project: true }; continue; }
      if (/^\s*\[/.test(line)) { cur = null; continue; }
      if (!cur || !(m = /^\s*(\w+)\s*=\s*(.*?)\s*$/.exec(line))) continue;
      const v = m[2].replace(/^["']|["']$/g, "");
      if (m[1] === "command") cur.transport = { type: "stdio", command: v };
      else if (m[1] === "url") cur.transport = { type: "streamable_http", url: v };
      else if (m[1] === "enabled") cur.enabled = v !== "false";
      else if (m[1] === "stub_ignore_override") cur._ignoreOverride = true;   // simulates a project server that the overrides cannot switch off
    }
  }
  return Object.values(out);
}

// The project layer wins over the user-level definition of the same name (like a real config layer).
export function merge(base, project) {
  const list = base.map(s => ({ ...s }));
  for (const p of project) { const i = list.findIndex(s => s.name === p.name); if (i >= 0) list[i] = { ...list[i], ...p, transport: p.transport }; else list.push({ ...p }); }
  return list;
}

// Apply `-c mcp_servers.<name>.<key>=<value>` runtime overrides like the real codex (in memory only).
export function applyOverrides(list, argv, fail, createUnknown = true) {
  const overrides = {};
  for (let i = 0; i < argv.length; i++) {
    if (argv[i] !== "-c") continue;
    const m = /^mcp_servers\.([^.]+)\.(\w+)=(.*)$/.exec(argv[i + 1] ?? "");
    if (m) (overrides[m[1]] ??= {})[m[2]] = m[3];
  }
  const names = v => [...v.matchAll(/'([^']*)'|"([^"]*)"/g)].map(x => x[1] ?? x[2]);
  for (const [name, o] of Object.entries(overrides)) {
    let s = list.find(x => x.name === name);
    if (!s && !createUnknown) continue;                                        // simulates a codex that does not list overrides of unknown servers
    if (!s) {                                                                  // like the real codex: an override with a transport defines a (here disabled) server
      if (!("command" in o || "url" in o)) fail("invalid transport in mcp_servers." + name);
      s = { name, enabled: true, disabled_reason: null, transport: { type: "command" in o ? "stdio" : "streamable_http" }, auth_status: "unsupported" };
      list.push(s);
    }
    if (s._plugin && !("command" in o || "url" in o)) fail("invalid transport in mcp_servers." + name); // plugin servers need a transport
    if (s._reject) fail("invalid transport in mcp_servers." + name);
    if (s._ignoreOverride) continue;                                                          // simulates overrides that have no effect
    if ("enabled" in o) { s.enabled = o.enabled !== "false"; if (!s.enabled) s.disabled_reason = null; }
    if (s._ignoreToolOverride) continue;                                                      // simulates tool filters that are not applied
    if ("enabled_tools" in o) s.enabled_tools = names(o.enabled_tools);
    if ("disabled_tools" in o) s.disabled_tools = names(o.disabled_tools);
  }
  return list;
}
