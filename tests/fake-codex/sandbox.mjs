// TEST STUB for `codex sandbox`: it NEVER runs the command it is given. It reads the script the app wrote and answers like a small test runner:
//   echo ok                      the app's probe: succeeds
//   echo x> "<path outside>"     the app's probe of the confinement: refused
//   stubtest <file> [<word>]     passes when <file> exists in the folder (and contains <word>), fails otherwise
//   stubslow <release file>      prints a line on each stream, then waits until that file exists (at most 2 minutes), then prints a last line and succeeds
//   anything else                succeeds
import fs from "node:fs";

const script = process.argv[process.argv.length - 1];
const line = fs.readFileSync(script, "utf8").split(/\r?\n/).find(l => l.startsWith("call ")) ?? "";
const command = line.slice(5).trim();
if (process.env.STUBWRITELOG) fs.appendFileSync(process.env.STUBWRITELOG, JSON.stringify({ sandbox: command }) + "\n");
console.log("AIO-NETWORK-BLOCKED");   // what the script's own check prints first in a sandbox that refuses connections; without it the app runs nothing
if (command.startsWith("echo x>")) { console.error("Access is denied."); process.exit(1); }
const test = /^stubtest (\S+)(?: (\S+))?$/.exec(command);
if (test) {
  const [, file, word] = test;
  const ok = fs.existsSync(file) && (!word || fs.readFileSync(file, "utf8").includes(word));
  console.log(ok ? "Tests: 1 passed" : `Tests: 1 failed - ${file} is not as expected`);
  process.exit(ok ? 0 : 1);
}
const slow = /^stubslow (\S+)$/.exec(command);
if (slow) {
  console.log("step one: compiling, password=hunter2hunter2");
  console.error("step two: a warning on the error stream");
  for (let i = 0; i < 600 && !fs.existsSync(slow[1]); i++) await new Promise(r => setTimeout(r, 200));
  console.log("step three: built");
  process.exit(0);
}
console.log("ok");
