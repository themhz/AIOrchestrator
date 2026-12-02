// OPT-IN ONLY. Runs read-only commands of the real Codex CLI.
// Nothing here runs unless the person running it explicitly sets AIORCHESTRATOR_LIVE_TESTS=1 (see tests/README.md).
if (Environment.GetEnvironmentVariable("AIORCHESTRATOR_LIVE_TESTS") != "1")
{
    Console.Error.WriteLine("This is a LIVE test: it uses the REAL Codex CLI (read-only commands, no AI request).");
    Console.Error.WriteLine("It is skipped unless you opt in: set AIORCHESTRATOR_LIVE_TESTS=1 (see tests/README.md).");
    Environment.Exit(2);
}

// Runs the permission logic against the REAL installed codex. Only read-only `codex mcp list/get --json [-c ...]`
// commands are executed: no AI request, no configuration change.
McpPermission P(params string[] allowed) => new(allowed, ["denied_one"]);
var cases = new (string, Dictionary<string, McpPermission>)[]
{
    ("nothing permitted", new()),
    ("node_repl: tools a,b.c (config-defined server)", new() { ["node_repl"] = P("a", "b.c") }),
    ("node_repl with no allowed tool", new() { ["node_repl"] = new McpPermission([], []) }),
    ("cua_repl: tool a (plugin-defined server)", new() { ["cua_repl"] = P("a") }),
    ("cua_repl: tool js (allowed by the plugin itself)", new() { ["cua_repl"] = P("js") }),
    ("unsafe tool name", new() { ["node_repl"] = P("a&calc") }),
    ("unknown server", new() { ["nope"] = P("a") }),
};
foreach (var (title, permissions) in cases)
{
    try { Console.WriteLine($"[{title}] => OK: {await McpServers.IsolateAsync(permissions)}"); }
    catch (Exception ex) { Console.WriteLine($"[{title}] => FAILED SAFELY: {ex.Message.Replace("\n", " ")}"); }
}
