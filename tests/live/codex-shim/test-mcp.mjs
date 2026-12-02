// TEMPORARY local MCP test server (stdio, newline-delimited JSON-RPC) with two harmless tools.
// Every request is appended to server-calls.jsonl next to this file: that log is the server-side proof of what ran.
import fs from "node:fs";
import path from "node:path";
import crypto from "node:crypto";
import readline from "node:readline";

const LOG = path.join(path.dirname(new URL(import.meta.url).pathname.replace(/^\//, "")), "server-calls.jsonl");
const log = entry => fs.appendFileSync(LOG, JSON.stringify({ ts: new Date().toISOString(), pid: process.pid, ...entry }) + "\n");
log({ event: "start" });

const schema = { type: "object", properties: {}, additionalProperties: false };
const TOOLS = [
  { name: "get_message", description: "Returns a short harmless test message. Takes no arguments.", inputSchema: schema, annotations: { readOnlyHint: true, destructiveHint: false, idempotentHint: false, openWorldHint: false } },
  { name: "restricted_message", description: "Returns a second harmless test message. Takes no arguments.", inputSchema: schema, annotations: { readOnlyHint: true, destructiveHint: false, idempotentHint: false, openWorldHint: false } },
];
const send = o => process.stdout.write(JSON.stringify(o) + "\n");

readline.createInterface({ input: process.stdin }).on("line", line => {
  let m; try { m = JSON.parse(line); } catch { return; }
  switch (m.method) {
    case "initialize":
      log({ event: "initialize", client: m.params?.clientInfo?.name ?? null });
      return send({ jsonrpc: "2.0", id: m.id, result: { protocolVersion: m.params?.protocolVersion ?? "2025-03-26", capabilities: { tools: {} }, serverInfo: { name: "test-mcp", version: "1.0.0" } } });
    case "tools/list":
      log({ event: "tools/list" });
      return send({ jsonrpc: "2.0", id: m.id, result: { tools: TOOLS } });
    case "tools/call": {
      const tool = m.params?.name;
      const text = tool === "get_message" ? `TESTMSG-${crypto.randomBytes(4).toString("hex")}`
                 : tool === "restricted_message" ? `RESTRICTED-${crypto.randomBytes(4).toString("hex")}` : null;
      log({ event: "tools/call", tool, returned: text });
      return send(text === null
        ? { jsonrpc: "2.0", id: m.id, error: { code: -32602, message: `Unknown tool: ${tool}` } }
        : { jsonrpc: "2.0", id: m.id, result: { content: [{ type: "text", text }], isError: false } });
    }
    case "ping":
      return send({ jsonrpc: "2.0", id: m.id, result: {} });
    default:
      if (m.id !== undefined) send({ jsonrpc: "2.0", id: m.id, error: { code: -32601, message: "Method not found" } });
  }
});
