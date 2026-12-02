// TEST SCAFFOLDING (not part of the app): a `codex` shim that forwards to the REAL Codex CLI unchanged, except that
// for `exec` and `mcp ...` it adds runtime `-c` overrides that DEFINE the temporary test server. That way the app
// (unmodified) sees the test server through `codex mcp list` without anything being written to ~/.codex/config.toml.
// It also records the raw `codex exec --json` event stream to exec-events.jsonl as evidence.
import { spawn } from "node:child_process";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

const here = path.dirname(fileURLToPath(import.meta.url));
const args = process.argv.slice(2);
const real = path.join(process.env.APPDATA, "npm", "node_modules", "@openai", "codex", "bin", "codex.js"); // what the npm shim runs
const overrides = ["-c", "mcp_servers.test_mcp.command=node", "-c", `mcp_servers.test_mcp.args=['${path.join(here, "test-mcp.mjs")}']`];
const final = args[0] === "exec" || args[0] === "mcp" ? [args[0], ...overrides, ...args.slice(1)] : args;
fs.appendFileSync(path.join(here, "wrapper.log"), `${new Date().toISOString()} ${args.filter(a => !a.startsWith("-c") && !a.includes("mcp_servers")).slice(0, 4).join(" ")} (argc=${args.length})\n`);

const isExec = args[0] === "exec";
const child = spawn(process.execPath, [real, ...final], { stdio: isExec ? ["inherit", "pipe", "inherit"] : "inherit", env: process.env });
if (isExec) child.stdout.on("data", d => { process.stdout.write(d); fs.appendFileSync(path.join(here, "exec-events.jsonl"), d); });
child.on("exit", code => process.exit(code ?? 1));
