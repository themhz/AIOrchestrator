// MOCK MCP server over streamable HTTP (loopback only). Test double: no real tools, nothing leaves this machine.
import http from "node:http";

// log: everything the server observed. Never contains the real token, only whether the expected one was presented.
export function startMockHttp(expectedToken) {
  const log = [];
  const server = http.createServer((req, res) => {
    const auth = req.headers["authorization"] ?? null;
    const authOk = auth === `Bearer ${expectedToken}`;
    const sse = req.url === "/sse";
    if (req.method === "DELETE") { log.push({ method: "DELETE", session: req.headers["mcp-session-id"] ?? null, authOk }); res.writeHead(200); return res.end(); }
    let body = "";
    req.on("data", c => (body += c));
    req.on("end", () => {
      if (!authOk) { log.push({ method: "UNAUTHORIZED" }); res.writeHead(401, { "content-type": "application/json" }); return res.end(JSON.stringify({ error: "echo: " + (auth ?? "no auth") })); }
      const m = JSON.parse(body);
      log.push({ method: m.method, session: req.headers["mcp-session-id"] ?? null, version: req.headers["mcp-protocol-version"] ?? null, authOk, cursor: m.params?.cursor ?? null, accept: req.headers["accept"] });
      const send = result => {
        const payload = JSON.stringify({ jsonrpc: "2.0", id: m.id, result });
        if (sse) { res.writeHead(200, { "content-type": "text/event-stream", "mcp-session-id": "sess-1" }); res.end(`event: message\ndata: ${payload}\n\n`); }
        else { res.writeHead(200, { "content-type": "application/json", "mcp-session-id": "sess-1" }); res.end(payload); }
      };
      if (m.method === "initialize") return send({ protocolVersion: "2025-03-26", capabilities: { tools: {} }, serverInfo: { name: "mock-http", version: "1" } });
      if (m.method === "notifications/initialized") { res.writeHead(202); return res.end(); }
      if (m.method === "tools/list") return send({ tools: [{ name: "http_tool", description: "A tool served over HTTP.", inputSchema: { type: "object", properties: { id: { type: "number" } }, required: ["id"] } }] });
      if (m.method === "tools/call") { log.push({ method: "CALLED" }); return send({ content: [] }); }
      res.writeHead(404); res.end();
    });
  });
  return new Promise(resolve => server.listen(0, "127.0.0.1", () => resolve({ server, port: server.address().port, log })));
}
