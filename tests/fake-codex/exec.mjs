// TEST STUB for `codex exec` (no network, no AI). With --json it prints JSON Lines events like `codex exec --json`.
// Directives it understands inside the prompt (the agent's instructions):
//   STUBTOOL <server> <tool> <seconds> [fail]   emit an mcp_tool_call item (started, then completed/failed after <seconds>)
//   STUBERROR <text>                            emit a `turn.failed` event and exit 1
//   STUBNOFINAL                                 finish without an agent_message
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { spawn } from "node:child_process";
import { applyOverrides, merge, projectServers, trusted } from "./mcpcore.mjs";

const argv = process.argv.slice(2);
const json = argv.includes("--json");
// The prompt arrives as RAW BYTES. Like the real Codex ("Failed to read prompt from stdin: input is not valid UTF-8 (invalid byte at offset N)."),
// anything that is not valid UTF-8 is refused. The bytes are logged (STUBSTDINLOG) so tests can compare them exactly; a BOM is reported.
const rawStdin = fs.readFileSync(0);
const badUtf8At = b => { for (let i = 0; i < b.length;) { const c = b[i]; const n = c < 0x80 ? 1 : c >= 0xC2 && c <= 0xDF ? 2 : c >= 0xE0 && c <= 0xEF ? 3 : c >= 0xF0 && c <= 0xF4 ? 4 : 0; if (!n || i + n > b.length) return i; for (let k = 1; k < n; k++) if ((b[i + k] & 0xC0) !== 0x80) return i; i += n; } return -1; };
const invalidAt = badUtf8At(rawStdin);
if (process.env.STUBSTDINLOG) fs.appendFileSync(process.env.STUBSTDINLOG, JSON.stringify({ args: process.argv.slice(2), bytes: rawStdin.toString("base64"), invalidAt, bom: rawStdin[0] === 0xEF && rawStdin[1] === 0xBB && rawStdin[2] === 0xBF }) + "\n");
if (invalidAt >= 0) { console.error(`Failed to read prompt from stdin: input is not valid UTF-8 (invalid byte at offset ${invalidAt}).`); process.exit(1); }
const stdin = rawStdin.toString("utf8");
const stderrFail = /^STUBSTDERRFAIL (.*)$/m.exec(stdin.split("\n\nRequirements:")[0]); // STUBSTDERRFAIL <text>: print <text> (UTF-8) on stderr and exit 3
if (stderrFail) { process.stderr.write(stderrFail[1] + "\n"); process.exit(3); }
if (process.env.STUBLOG) fs.appendFileSync(process.env.STUBLOG, "===CALL===\n" + stdin);
const sleep = ms => new Promise(r => setTimeout(r, ms));
const T = process.env.STUBLOG ? process.env.STUBLOG + ".times" : null; // when each fake agent ran (for the parallel tests)
const t0 = Date.now();
process.on("exit", () => T && fs.appendFileSync(T, JSON.stringify({ agent: stdin.split("\n")[0].trim(), start: t0, end: Date.now() }) + "\n"));
const emit = o => process.stdout.write(JSON.stringify(o) + "\n");

await sleep(1500);
const extraSleep = /^STUBSLEEP ([\d.]+)/m.exec(stdin.split("\n\nRequirements:")[0]); // STUBSLEEP <seconds>: make this fake agent slower
if (extraSleep) await sleep(Number(extraSleep[1]) * 1000);

let final;
const fixed = /^STUBFINAL (.*)$/m.exec(stdin.split("\n\nRequirements:")[0].split("\n\nShared workflow memory")[0]); // STUBFINAL <text>: the final response (from the agent's own instructions)
const approveAt = /^STUBAPPROVEAT (\d+)/m.exec(stdin.split("\n\nRequirements:")[0]); // STUBAPPROVEAT <n>: a reviewer that approves from its n-th run on (counted per agent in STUBFAILFILE, which the tests reset); earlier runs reject with "review #<run>"
// The Project Manager (its instructions start with "Project Manager") answers with the content of the file in STUBPMFILE (the tests write the plan there);
// the word FAIL in that file makes it fail like a broken Codex run.
const pmFile = stdin.split("\n")[0].trim() === "Project Manager" && process.env.STUBPMFILE && fs.existsSync(process.env.STUBPMFILE) ? fs.readFileSync(process.env.STUBPMFILE, "utf8") : null;
if (pmFile !== null && pmFile.trim() === "FAIL") { console.error("[stub] project manager failed"); process.exit(3); }
// The Impact Analyst (what a change request concerns, when its words do not say) answers with the content of the file in STUBIMPACTFILE; without one it finds nothing.
const analyst = stdin.split("\n")[0].trim() === "Impact Analyst";
const impactFile = process.env.STUBIMPACTFILE;
if (pmFile !== null) final = pmFile;
else if (analyst) final = impactFile && fs.existsSync(impactFile) ? fs.readFileSync(impactFile, "utf8") : '{"features":[],"newWork":false,"reason":"nothing in the list matches","criteria":[]}';
else if (fixed) final = fixed[1];
else if (approveAt && process.env.STUBFAILFILE) {
  const file = process.env.STUBFAILFILE, key = stdin.split("\n")[0].trim() + "#approve";
  const counts = (() => { try { return JSON.parse(fs.readFileSync(file, "utf8")); } catch { return {}; } })();
  const run = counts[key] = (counts[key] ?? 0) + 1; fs.writeFileSync(file, JSON.stringify(counts));
  final = JSON.stringify({ approved: run >= +approveAt[1], notes: `review #${run}` });
}
else if (stdin.includes("FAILME") || stdin.includes("previous agent (Loopfail)")) { console.error("[stub] simulated failure"); process.exit(3); }
else if (stdin.includes("REVIEW_ALWAYS")) final = '{"approved": true, "notes": "looks good"}';
else if (stdin.includes("REVIEW_NEVER")) final = '{"approved": false, "notes": "needs work"}';
else if (stdin.includes("REVIEW_BAD")) final = "this is definitely not json";
else if (stdin.includes("REVIEW_SECOND")) {
  const counter = path.join(os.tmpdir(), "stub-review-count.txt");
  if (fs.existsSync(counter)) final = '{"approved": true, "notes": "looks good"}';
  else { fs.writeFileSync(counter, "x"); final = '{"approved": false, "notes": "needs work"}'; }
} else final = `[stub] args: ${argv.join(" ")}\n[stub] stdin:\n${stdin}`;

// Contract tests (counted per agent in STUBFAILFILE, which the tests reset):
//   STUBRAWONCE <text>   the FIRST run of these instructions answers <text> exactly - never filled, even without STUBSTRICT; later runs answer as usual
//   STUBANSWERS <file>   the n-th run of these instructions answers the n-th line of <file> (JSON lines; the last line once they run out)
let raw = false;
{
  const head = stdin.split("\n\nRequirements:")[0], agentName = stdin.split("\n")[0].trim();
  const count = suffix => {
    const file = process.env.STUBFAILFILE;
    if (!file) return 1;
    const counts = (() => { try { return JSON.parse(fs.readFileSync(file, "utf8")); } catch { return {}; } })();
    const run = counts[agentName + suffix] = (counts[agentName + suffix] ?? 0) + 1; fs.writeFileSync(file, JSON.stringify(counts));
    return run;
  };
  const rawOnce = /^STUBRAWONCE (.*)$/m.exec(head), answers = /^STUBANSWERS (.*)$/m.exec(head);
  if (rawOnce && count("#rawonce") === 1) { final = rawOnce[1]; raw = true; }
  else if (answers) {
    const lines = fs.readFileSync(answers[1].trim(), "utf8").split(/\r?\n/).filter(l => l.trim());
    final = lines[Math.min(count("#answers"), lines.length) - 1];
  }
}

if (!json) { process.stdout.write(final + "\n"); process.exit(0); }

// ---- sessions, like `codex exec` / `codex exec resume <id>`: a new run gets a UUID; resume needs a known id and takes no --sandbox / --cd / --color
//   directives (agent instructions): STUBNOTHREAD (no thread.started), STUBBADTHREAD (an id that is not a UUID), STUBFORGET (the session is not saved:
//   resuming it fails), STUBRESUMEOTHER (a resumed run reports ANOTHER session id)
const sessionFile = process.env.STUBSESSIONFILE;
const sessions = (() => { try { return JSON.parse(fs.readFileSync(sessionFile, "utf8")); } catch { return {}; } })();
const isResume = argv[0] === "exec" && argv[1] === "resume";
const directives = stdin.split("\n\nRequirements:")[0];
let sessionId, turn = 1;
if (isResume) {
  for (const bad of ["--sandbox", "--cd", "--color"]) if (argv.includes(bad)) { console.error(`error: unexpected argument '${bad}' found`); process.exit(2); }
  const id = argv.find(a => /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(a));
  if (!id || !sessions[id]) { const message = `No saved session found with ID ${id}`; emit({ type: "error", message }); emit({ type: "turn.failed", error: { message } }); process.exit(1); }
  turn = ++sessions[id].turns;
  sessionId = directives.includes("STUBRESUMEOTHER") ? crypto.randomUUID() : id;
} else {
  sessionId = crypto.randomUUID();
  if (!directives.includes("STUBFORGET")) sessions[sessionId] = { agent: stdin.split("\n")[0].trim(), turns: 1 };
}
if (sessionFile) fs.writeFileSync(sessionFile, JSON.stringify(sessions));
const reportedId = directives.includes("STUBBADTHREAD") ? "not-a-uuid" : sessionId;
if (!directives.includes("STUBNOTHREAD")) emit({ type: "thread.started", thread_id: reportedId });
console.error("WARN stub: some log line on stderr");
process.stdout.write("this line is not JSON and must be ignored\n");
emit({ type: "turn.started" });
emit({ type: "item.completed", item: { id: "item_0", type: "reasoning", text: "thinking about SECRET-REASONING-000" } });
emit({ type: "item.started", item: { id: "item_c", type: "command_execution", command: "bash -lc ls", status: "in_progress" } });
emit({ type: "item.completed", item: { id: "item_c", type: "command_execution", command: "bash -lc ls", aggregated_output: "SECRET-COMMAND-111", exit_code: 0, status: "completed" } });

const instr = stdin.split("\n\nRequirements:")[0]; // directives come from the agent's own instructions, not from echoed earlier output
let n = 0;
for (const m of instr.matchAll(/^STUBTOOL (\S+) (\S+) ([\d.]+)( fail)?\s*$/gm)) {
  const [, server, tool, seconds, fail] = m;
  const id = `item_t${++n}`;
  const call = { id, type: "mcp_tool_call", server, tool, arguments: { token: "SECRET-ARG-123", path: "/etc/secret" } };
  emit({ type: "item.started", item: { ...call, status: "in_progress" } });
  await sleep(Number(seconds) * 1000);
  emit({ type: "item.completed", item: fail
    ? { ...call, error: { message: "SECRET-ERR-789" }, status: "failed" }
    : { ...call, result: { content: [{ type: "text", text: "SECRET-RESULT-456" }] }, status: "completed" } });
}

// Live agent activity tests (events the app shows while the agent runs), emitted in the order of the directives:
//   STUBMSG <text>                an agent_message that is not the final response
//   STUBCMD <seconds> <exit> <command line>   a command_execution that runs for <seconds> and ends with that exit code. Its OUTPUT is the marker
//                                 SECRET-CMDOUT-222: the app must never show it (a Stop during the sleep leaves the command running)
//   STUBFILE <add|update|delete> <path>       a file_change   STUBPLAN <done> <total>   a todo_list   STUBSEARCH <query>   a web_search
//   STUBMANY <n>                  n short agent_messages (to test the limit on the number of events kept)
//   STUBSECRETCMD                 a command whose line contains credentials (they must be redacted by the app)
{
  let a = 0;
  for (const m of instr.matchAll(/^(STUBMSG|STUBCMD|STUBFILE|STUBPLAN|STUBSEARCH|STUBMANY|STUBSECRETCMD)(?: (.*))?$/gm)) {
    const [, d, arg = ""] = m, id = `item_a${++a}`;
    if (d === "STUBMSG") emit({ type: "item.completed", item: { id, type: "agent_message", text: arg } });
    else if (d === "STUBCMD") {
      const [sec, code, ...rest] = arg.split(" "), command = rest.join(" ");
      emit({ type: "item.started", item: { id, type: "command_execution", command, aggregated_output: "", exit_code: null, status: "in_progress" } });
      await sleep(Number(sec) * 1000);
      emit({ type: "item.completed", item: { id, type: "command_execution", command, aggregated_output: "SECRET-CMDOUT-222", exit_code: Number(code), status: Number(code) === 0 ? "completed" : "failed" } });
    }
    else if (d === "STUBFILE") {
      const [kind, ...p] = arg.split(" ");
      emit({ type: "item.completed", item: { id, type: "file_change", changes: [{ path: p.join(" "), kind }], status: "completed" } });
    }
    else if (d === "STUBPLAN") {
      const [done, total] = arg.split(" ").map(Number);
      emit({ type: "item.updated", item: { id, type: "todo_list", items: Array.from({ length: total }, (_, i) => ({ text: `step ${i + 1}`, completed: i < done })) } });
    }
    else if (d === "STUBSEARCH") emit({ type: "item.completed", item: { id, type: "web_search", query: arg } });
    else if (d === "STUBMANY") for (let i = 1; i <= Number(arg); i++) emit({ type: "item.completed", item: { id: `${id}-${i}`, type: "agent_message", text: `message ${i}` } });
    else if (d === "STUBSECRETCMD") {
      const command = "curl -H 'Authorization: Bearer abcdefghijklmnopqrstuvwxyz0123456789' --token=hunter2secret https://user:p4ssw0rd@example.com/x MY_API_KEY=topsecretvalue123";
      emit({ type: "item.started", item: { id, type: "command_execution", command, status: "in_progress" } });
      emit({ type: "item.completed", item: { id, type: "command_execution", command, aggregated_output: "SECRET-CMDOUT-222", exit_code: 0, status: "completed" } });
    }
  }
}

// Simulates the Codex sandbox that the flags select: STUBWRITE <relative path> <text> ({run}: how often this agent wrote) writes a file only when --sandbox is
// workspace-write and the path stays inside --cd; otherwise it is denied. Every call is logged (flags included) in STUBWRITELOG.
const arg = name => argv.includes(name) ? argv[argv.indexOf(name) + 1] : null;
const wlog = o => process.env.STUBWRITELOG && fs.appendFileSync(process.env.STUBWRITELOG, JSON.stringify(o) + "\n");
const cflag = key => { for (let i = 0; i < argv.length - 1; i++) if (argv[i] === "-c" && argv[i + 1].startsWith(key + "=")) return argv[i + 1].slice(key.length + 1); return null; };
const sandboxOf = () => arg("--sandbox") ?? cflag("sandbox_mode");   // `exec resume` has no --sandbox: the sandbox comes from the -c override
const cdOf = () => arg("--cd") ?? (isResume ? process.cwd() : null); // ... and no --cd: it runs in the folder it was started in
wlog({ agent: stdin.split("\n")[0].trim(), argv, sandbox: sandboxOf(), cd: cdOf() });
for (const m of instr.matchAll(/^STUBWRITE (\S+) (.*)$/gm)) {
  const sandbox = sandboxOf(), cd = cdOf();
  let outcome;
  if (sandbox !== "workspace-write") outcome = "denied-readonly";
  else if (!cd) outcome = "denied-nocd";
  else {
    const root = path.resolve(cd), target = path.resolve(root, m[1]);
    if (!target.toLowerCase().startsWith(root.toLowerCase() + path.sep)) outcome = "denied-outside";
    else {
      let text = m[2].trim();
      if (text.includes("{run}") && process.env.STUBFAILFILE) {
        const file = process.env.STUBFAILFILE, key = stdin.split("\n")[0].trim() + "#write";
        const counts = (() => { try { return JSON.parse(fs.readFileSync(file, "utf8")); } catch { return {}; } })();
        counts[key] = (counts[key] ?? 0) + 1; fs.writeFileSync(file, JSON.stringify(counts));
        text = text.replaceAll("{run}", String(counts[key]));
      }
      fs.mkdirSync(path.dirname(target), { recursive: true }); fs.writeFileSync(target, text); outcome = "written";
    }
  }
  wlog({ write: m[1], outcome });
}

// The MCP servers this run would really have: user-level list + the project layer of the folder it runs in (trusted projects only,
// like the real codex) + the `-c mcp_servers...` overrides. Logged in STUBEXECLOG so tests can check what an agent could use.
{
  const where = arg("--cd") ?? process.cwd();
  let list = []; try { list = JSON.parse(fs.readFileSync(process.env.STUBMCPFILE, "utf8")); } catch {}
  list = merge(list, projectServers(where));
  let problem = null; try { applyOverrides(list, argv, m => { throw new Error(m); }); } catch (e) { problem = e.message; }
  const enabled = list.filter(x => x.enabled).map(x => ({ name: x.name, tools: x.enabled_tools ?? null, denied: x.disabled_tools ?? null, project: !!x._project, via: x.transport?.command ?? x.transport?.url ?? null }));
  if (process.env.STUBEXECLOG) fs.appendFileSync(process.env.STUBEXECLOG, JSON.stringify({ ts: Date.now(), agent: stdin.split("\n")[0].trim(), cwd: path.resolve(where), trusted: trusted(where), problem, argv, session: { id: reportedId, resumed: isResume, turn }, enabled, projectLayer: projectServers(where).map(x => x.name) }) + "\n");
}

// Retry tests. STUBFAILN <n>: this agent (by the first line of its instructions) fails its first <n> runs; STUBFAILRESUME <n>: its first <n> RESUMED runs.
// A failing run still reports the tokens it used (the STUBUSAGE numbers) and then ends with an error, like Codex failing after some work.
// The counts live in STUBFAILFILE, which the test deletes between scenarios.
{
  const key = stdin.split("\n")[0].trim();
  const spec = (isResume ? /^STUBFAILRESUME (\d+)/m.exec(instr) : null) ?? /^STUBFAILN (\d+)/m.exec(instr);
  const file = process.env.STUBFAILFILE;
  if (spec && file) {
    const resumeSpec = isResume && /^STUBFAILRESUME (\d+)/m.test(instr);
    const counts = (() => { try { return JSON.parse(fs.readFileSync(file, "utf8")); } catch { return {}; } })();
    const k = key + (resumeSpec ? "#resume" : "");
    if ((counts[k] ?? 0) < +spec[1]) {
      counts[k] = (counts[k] ?? 0) + 1; fs.writeFileSync(file, JSON.stringify(counts));
      const u = /^STUBUSAGE (\d+) (\d+) (\d+)\s*$/m.exec(instr);
      emit({ type: "turn.completed", usage: u ? { input_tokens: +u[1], cached_input_tokens: +u[2], output_tokens: +u[3] } : { input_tokens: 1, cached_input_tokens: 0, output_tokens: 1 } });
      const message = `simulated failure of ${key} (attempt ${counts[k]})`;
      emit({ type: "error", message }); emit({ type: "turn.failed", error: { message } }); process.exit(1);
    }
  }
}

// Stop tests. STUBHANG <s> (every run) / STUBHANGRESUME <s> (only a resumed run): write what it has so far (STUBPARTIAL <text> as a complete message + a
// completed turn with the STUBUSAGE numbers) and then stay busy for <s> seconds, as a slow agent would. STUBCHILD starts a child process of its own.
// Every run notes its pids (this process, its parent cmd.exe, the child) in STUBPIDFILE, so a test can check that the whole tree is stopped.
{
  const hang = /^STUBHANG ([\d.]+)/m.exec(instr) ?? (isResume ? /^STUBHANGRESUME ([\d.]+)/m.exec(instr) : null);
  const child = hang && instr.includes("STUBCHILD") ? spawn(process.execPath, ["-e", "setInterval(()=>{},1000)"], { stdio: "ignore" }) : null;
  if (process.env.STUBPIDFILE) fs.appendFileSync(process.env.STUBPIDFILE, JSON.stringify({ agent: stdin.split("\n")[0].trim(), pid: process.pid, ppid: process.ppid, child: child?.pid ?? null, hang: !!hang }) + "\n");
  if (hang) {
    const partial = /^STUBPARTIAL (.*)$/m.exec(instr);
    if (partial) emit({ type: "item.completed", item: { id: "item_p", type: "agent_message", text: partial[1] } });
    const u = /^STUBUSAGE (\d+) (\d+) (\d+)\s*$/m.exec(instr);
    emit({ type: "turn.completed", usage: u ? { input_tokens: +u[1], cached_input_tokens: +u[2], output_tokens: +u[3] } : { input_tokens: 1, cached_input_tokens: 0, output_tokens: 1 } });
    await sleep(Number(hang[1]) * 1000);
  }
}

// Agent contracts: with --output-schema <file> the real Codex makes the final message fit the schema. This fake behaves like a COOPERATIVE model
// with that enforcement, so fixtures written before the contracts keep working (the same rules as tests/unit/Shared/StructuredOutput.cs):
// known values kept (enum values matched case-insensitively), unknown ones dropped, a legacy "notes" becomes "feedback", missing ones filled
// ("" / [] / false / first enum value); a non-JSON final goes into "summary" (first 2,000 characters) when the contract has one, else stays as it
// is (a mismatch, like an invalid answer before); review: missing criteria / tests from the prompt's [AC<n>] / [T<n>] IDs, met / passed when
// approved; plan: a task without requirements gets every ID of the prompt's "Mandatory requirements:" line.
// STUBSTRICT (contract tests): the final message is returned exactly as written - nothing is filled.
const schemaPath = arg("--output-schema");
if (schemaPath && !raw && !instr.includes("STUBSTRICT") && fs.existsSync(schemaPath)) {
  const schema = JSON.parse(fs.readFileSync(schemaPath, "utf8"));
  const kind = path.basename(schemaPath).split("-")[0];
  let given = null;
  const s = final.indexOf("{"), e = final.lastIndexOf("}");
  if (s >= 0 && e > s) { try { const v = JSON.parse(final.slice(s, e + 1)); if (v && typeof v === "object" && !Array.isArray(v)) given = v; } catch {} }
  if (!given && "summary" in schema.properties) given = { summary: final.slice(0, 2000) };
  if (given) {
    if ("feedback" in schema.properties && !("feedback" in given) && typeof given.notes === "string") given.feedback = given.notes;
    const approved = String(given.approved).toLowerCase() === "true";
    const ids = p => [...new Set([...stdin.matchAll(new RegExp(`\\[(${p}[1-9][0-9]*)\\]`, "g"))].map(m => m[1]))];
    if (kind === "review") {
      given.approved = approved;
      if (!("criteria" in given)) given.criteria = ids("AC").map(id => ({ id, met: approved, details: "" }));
      if (!("tests" in given)) given.tests = ids("T").map(id => ({ id, result: approved ? "passed" : "not-run", details: "" }));
    }
    if (kind === "plan" && Array.isArray(given.tasks)) {
      const m = /Mandatory requirements: ([R0-9, ]+)/.exec(stdin);
      const mandatory = m ? m[1].split(",").map(x => x.trim()).filter(Boolean) : [];
      for (const t of given.tasks) if (t && typeof t === "object" && !("requirements" in t)) t.requirements = [...mandatory];
    }
    const fill = (sch, v) => {
      if (sch.type === "object") return Object.fromEntries(Object.entries(sch.properties).map(([k, c]) => [k, fill(c, v && typeof v === "object" && !Array.isArray(v) ? v[k] : undefined)]));
      if (sch.type === "array") return (Array.isArray(v) ? v : []).map(x => fill(sch.items, x));
      if (sch.type === "boolean") return String(v).toLowerCase() === "true";
      const text = typeof v === "string" ? v : "";
      return sch.enum ? (sch.enum.find(c => c.toLowerCase() === text.toLowerCase()) ?? sch.enum[0]) : text;
    };
    final = JSON.stringify(fill(schema, given));
  }
}

const err = /^STUBERROR (.*)$/m.exec(instr);
if (err) { emit({ type: "error", message: err[1] }); emit({ type: "turn.failed", error: { message: err[1] } }); process.exit(1); }
if (!instr.includes("STUBNOFINAL")) emit({ type: "item.completed", item: { id: "item_m", type: "agent_message", text: final } });
// STUBUSAGE <input> <cached> <output> (repeatable: one turn.completed each); STUBNOUSAGE: report nothing; default 1/0/1
// The Project Manager has no directives of its own: its usage comes from the file <STUBPMFILE>.usage ("<input> <cached> <output>") when a test writes one.
const pmUsage = pmFile !== null && fs.existsSync(process.env.STUBPMFILE + ".usage") ? /(\d+) (\d+) (\d+)/.exec(fs.readFileSync(process.env.STUBPMFILE + ".usage", "utf8")) : null;
const turns = pmUsage ? [pmUsage] : [...instr.matchAll(/^STUBUSAGE (\d+) (\d+) (\d+)\s*$/gm)];
if (instr.includes("STUBNOUSAGE")) emit({ type: "turn.completed" });
else if (turns.length === 0) emit({ type: "turn.completed", usage: { input_tokens: 1, cached_input_tokens: 0, output_tokens: 1 } });
else for (const t of turns) emit({ type: "turn.completed", usage: { input_tokens: +t[1], cached_input_tokens: +t[2], output_tokens: +t[3] } });
