// TEST STUB for `codex mcp ...`: keeps the "configuration" in the JSON file STUBMCPFILE. Never touches the real Codex config.
// The project layer (.codex/config.toml, trusted projects only) is shown by `mcp list/get` only when the STUBMCPMODEFILE says "list": the
// real codex does not show it there (observed), but `codex exec` does load it (see exec.mjs).
import fs from "node:fs";
import { applyOverrides as apply, merge, projectServers } from "./mcpcore.mjs";
const argv = process.argv.slice(2);
const mode = () => { try { return fs.readFileSync(process.env.STUBMCPMODEFILE, "utf8").trim(); } catch { return ""; } };
const projectListed = () => mode() === "list"; // file-controlled: does `mcp list/get` show the project layer?
if (process.env.STUBARGSLOG) fs.appendFileSync(process.env.STUBARGSLOG, argv.join(" ") + "\n");
if (process.env.STUBMCPCWDLOG) fs.appendFileSync(process.env.STUBMCPCWDLOG, JSON.stringify({ args: argv.slice(0, 2).join(" "), cwd: process.cwd() }) + "\n");
const file = process.env.STUBMCPFILE;
const fail = (msg, code = 1) => { console.error(msg); process.exit(code); };
if (!file || !fs.existsSync(file)) fail("simulated mcp failure", 2);
const text = fs.readFileSync(file, "utf8");
const [, cmd, name, flag, url] = argv;

const base = () => projectListed() ? merge(JSON.parse(text), projectServers(process.cwd())) : JSON.parse(text);
const applyOverrides = list => apply(list, argv, fail, mode() !== "nodummy");

if (cmd === "list") {
  if (!argv.includes("-c") && !projectListed()) { process.stdout.write(text); process.exit(0); }
  process.stdout.write(JSON.stringify(applyOverrides(base()))); process.exit(0);
}

if (cmd === "get") {
  const s = applyOverrides(base()).find(x => x.name === name);
  if (!s) fail("No MCP server named '" + name + "' found.");
  process.stdout.write(JSON.stringify({ name: s.name, enabled: s.enabled, disabled_reason: s.disabled_reason ?? null, transport: s.transport,
    enabled_tools: s.enabled_tools ?? null, disabled_tools: s.disabled_tools ?? null, startup_timeout_sec: 10, tool_timeout_sec: 60 }));
  process.exit(0);
}

const servers = JSON.parse(text);
if (cmd === "add") {
  if (argv.length !== 5 || flag !== "--url") fail("bad add arguments: " + argv.join(" "));
  if (name === "failadd") fail("simulated add failure");
  if (servers.some(s => s.name === name)) fail(`MCP server '${name}' already exists`);
  servers.push({ name, enabled: true, disabled_reason: null, transport: { type: "streamable_http", url, bearer_token_env_var: null }, auth_status: "unsupported" });
  fs.writeFileSync(file, JSON.stringify(servers));
  console.log(`Added global MCP server '${name}'.`);
} else if (cmd === "remove") {
  if (argv.length !== 3) fail("bad remove arguments: " + argv.join(" "));
  if (name === "failremove") fail("simulated remove failure");
  if (!servers.some(s => s.name === name)) fail(`No MCP server named '${name}' found.`);
  fs.writeFileSync(file, JSON.stringify(servers.filter(s => s.name !== name)));
  console.log(`Removed global MCP server '${name}'.`);
} else fail("unknown command " + cmd);
