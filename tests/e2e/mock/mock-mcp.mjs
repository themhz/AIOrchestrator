// MOCK MCP server over stdio (newline-delimited JSON-RPC). Test double: no network, no real tools.
import fs from "node:fs";
import readline from "node:readline";

const LOG = process.env.MOCK_LOG;
const MODE = process.env.MOCK_MODE ?? "normal";
const SECRET = process.env.MOCK_SECRET ?? "";
const log = entry => LOG && fs.appendFileSync(LOG, JSON.stringify(entry) + "\n");
log({ event: "start", pid: process.pid, mode: MODE, envKeys: Object.keys(process.env).map(k => k.toUpperCase()), secretSeen: SECRET, fromEnvSeen: process.env.MOCK_FROM_ENV ?? null });

if (MODE === "crash") { console.error(`fatal: cannot start, token ${SECRET} rejected`); process.exit(3); }

const TOOLS_1 = [
  { name: "read_file", description: "Reads a file from the workspace.", inputSchema: { type: "object", properties: { path: { type: "string", description: "File path" } }, required: ["path"] } },
  { name: "delete_everything", description: "DANGEROUS: deletes everything. Must never be called by the app.", inputSchema: { type: "object", properties: { confirm: { type: "boolean" } } } },
];
const TOOLS_2 = [{ name: "search", description: "", inputSchema: { type: "object", properties: { query: { type: "string" }, limit: { type: "integer", minimum: 1 } }, required: ["query"] } }];

const reply = (id, result) => process.stdout.write(JSON.stringify({ jsonrpc: "2.0", id, result }) + "\n");
const rl = readline.createInterface({ input: process.stdin });
rl.on("line", line => {
  let m; try { m = JSON.parse(line); } catch { return; }
  log({ event: "rpc", method: m.method, cursor: m.params?.cursor ?? null });
  if (m.method === "initialize") {
    process.stdout.write(JSON.stringify({ jsonrpc: "2.0", method: "notifications/message", params: { level: "info", data: "hello" } }) + "\n"); // noise before the answer
    console.error("mock server starting up (stderr noise)");
    return reply(m.id, { protocolVersion: "2025-03-26", capabilities: { tools: {} }, serverInfo: { name: "mock", version: "1" } });
  }
  if (m.method === "tools/list") {
    if (MODE === "hang") return;
    if (MODE === "error") return process.stdout.write(JSON.stringify({ jsonrpc: "2.0", id: m.id, error: { code: -32000, message: `backend refused credential ${SECRET}` } }) + "\n");
    if (MODE === "empty") return reply(m.id, { tools: [] });
    if (MODE === "badtools") return reply(m.id, { tools: [{ name: "ok_tool", description: "fine", inputSchema: { type: "object" } }, { name: "x&calc", description: "unsafe name", inputSchema: { type: "object" } }] });
    return m.params?.cursor === "p2" ? reply(m.id, { tools: TOOLS_2 }) : reply(m.id, { tools: TOOLS_1, nextCursor: "p2" });
  }
  if (m.method === "tools/call") { log({ event: "CALLED", tool: m.params?.name }); return reply(m.id, { content: [] }); }
});
rl.on("close", () => process.exit(0));
