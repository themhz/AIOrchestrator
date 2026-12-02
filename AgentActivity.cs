using System.Text;
using System.Text.RegularExpressions;

// Live agent activity: what Codex REPORTED an agent doing, taken from the JSON Lines of `codex exec --json` while it runs
// (agent messages, commands, file changes, MCP tool calls, plan updates, ...). Only events that were really observed are ever shown:
// nothing is guessed or made up, and a gap in the stream is shown as nothing.
//
// What is deliberately NOT read: the text of reasoning items, the OUTPUT of commands, and the arguments and results of tool calls.
// What is read is cleaned first (see ActivityText: credentials and tokens are redacted, texts are cut) and only a limited number of
// events is kept (ActivityLog.MaxEvents), both on screen and in the Execution History.

public enum ActivityKind { Session, Turn, Message, Reasoning, Command, FileChange, Tool, Plan, Search, Error, Other }

// Info = a point-in-time fact, Running = observed started and not yet finished, Completed / Failed = as reported by Codex,
// Cancelled = the user stopped the run while it was running, Interrupted = the run ended (failed) while it was still running.
public enum ActivityStatus { Info, Running, Completed, Failed, Cancelled, Interrupted }

// One observed event. Id is the item id Codex gave it (events with the same id are updates of one another: started -> completed).
public sealed record ActivityEvent(string Id, ActivityKind Kind, string Text, ActivityStatus Status, DateTime At, DateTime? EndedAt = null, string? Detail = null)
{
    public TimeSpan? Duration => EndedAt is { } end ? end - At : null;
}

// The events of ONE run of ONE agent, newest last. Thread safe (the events arrive on another thread than the one that reads them).
// An event with a known id replaces its earlier state (so a command goes Running -> Completed in place); at most MaxEvents are kept:
// when there are more, the oldest ones are dropped and counted.
public sealed class ActivityLog
{
    public const int MaxEvents = 200;

    private const int RememberedDrops = 5000; // ids of dropped events that are remembered (so a late update of one is not shown as a new event)

    private readonly object gate = new();
    private readonly List<ActivityEvent> events = [];
    private readonly HashSet<string> droppedIds = [];
    private int dropped;

    public int Dropped { get { lock (gate) return dropped; } }
    public int Count { get { lock (gate) return events.Count; } }

    public void Apply(ActivityEvent e)
    {
        lock (gate)
        {
            var i = events.FindLastIndex(x => x.Id == e.Id);
            if (i >= 0) { events[i] = e; return; }
            if (droppedIds.Contains(e.Id)) return; // the update of an event that was already dropped: it is not added again at the end
            events.Add(e);
            if (events.Count > MaxEvents)
            {
                if (droppedIds.Count < RememberedDrops) droppedIds.Add(events[0].Id);
                events.RemoveAt(0);
                dropped++;
            }
        }
    }

    public List<ActivityEvent> Snapshot() { lock (gate) return [.. events]; }

    public void Clear() { lock (gate) { events.Clear(); droppedIds.Clear(); dropped = 0; } }

    // What the agent is doing right now: the latest event that is still Running, else the latest one (null: nothing observed yet).
    public ActivityEvent? Current { get { lock (gate) return events.LastOrDefault(e => e.Status == ActivityStatus.Running) ?? events.LastOrDefault(); } }

    // The run is over (stopped, failed or finished): whatever is still Running did not finish, and is shown as what really happened.
    public void CloseRunning(ActivityStatus to, DateTime now)
    {
        lock (gate)
            for (var i = 0; i < events.Count; i++)
                if (events[i].Status == ActivityStatus.Running) events[i] = events[i] with { Status = to, EndedAt = now };
    }
}

// An event as saved in the Execution History: plain strings and numbers.
public sealed class ActivityRecord
{
    public string Kind { get; set; } = "";
    public string Text { get; set; } = "";
    public string? Detail { get; set; }
    public string Status { get; set; } = "";
    public DateTime At { get; set; }
    public long? DurationMs { get; set; }

    public static ActivityRecord From(ActivityEvent e) => new()
    {
        Kind = e.Kind.ToString(), Text = ExecutionStore.Clean(e.Text) ?? "", Detail = ExecutionStore.Clean(e.Detail), Status = e.Status.ToString(), At = e.At,
        DurationMs = e.Duration is { } d ? (long)d.TotalMilliseconds : null,
    };
}

// Cleaning of everything that is shown or stored from the event stream.
public static partial class ActivityText
{
    public const int MaxText = 400;     // characters of one text (a command, a message, a file list)
    public const int MaxDetail = 300;

    // Single line, no control characters, credentials replaced, cut to 'max' characters (with an ellipsis).
    public static string Clean(string? text, int max = MaxText)
    {
        if (string.IsNullOrEmpty(text)) return "";
        text = ExecutionStore.Clean(text) ?? ""; // the API keys of this machine's environment, sk- keys and Bearer tokens
        foreach (var (pattern, replacement) in Rules) text = pattern.Replace(text, replacement);
        var sb = new StringBuilder(Math.Min(text.Length, max + 8));
        var space = false;
        foreach (var c in text)
        {
            if (char.IsControl(c) || char.IsWhiteSpace(c)) { space = sb.Length > 0; continue; } // newlines, tabs and the Unicode line separators become one space
            if (space) { sb.Append(' '); space = false; }
            sb.Append(c);
            if (sb.Length > max + 8) break;
        }
        var line = sb.ToString().TrimEnd();
        return line.Length <= max ? line : line[..max] + "…";
    }

    // What the user sees as "Now": the latest running event described in words.
    public static string Describe(ActivityEvent e) => e.Kind switch
    {
        ActivityKind.Command => (e.Status == ActivityStatus.Running ? "Running command: " : "Command: ") + e.Text,
        ActivityKind.Reasoning => e.Status == ActivityStatus.Running ? "Reasoning" : "Reasoned",
        ActivityKind.Tool => (e.Status == ActivityStatus.Running ? "Calling tool " : "Tool ") + e.Text,
        ActivityKind.FileChange => (e.Status == ActivityStatus.Running ? "Changing files: " : "Changed files: ") + e.Text,
        ActivityKind.Search => (e.Status == ActivityStatus.Running ? "Searching the web: " : "Searched the web: ") + e.Text,
        ActivityKind.Message => "Message: " + e.Text,
        _ => e.Text,
    };

    // The patterns of credentials. Conservative on purpose: a harmless value that merely LOOKS secret is also replaced.
    private static readonly (Regex Pattern, string Replacement)[] Rules =
    [
        (PrivateKey(), "[redacted]"),
        (Jwt(), "[redacted]"),
        (KnownTokens(), "[redacted]"),
        (AuthorizationHeader(), "$1authorization: [redacted]"),
        (UrlCredentials(), "$1[redacted]@"),
        (SecretOption(), "$1$2[redacted]"),
        (SecretAssignment(), "$1$2[redacted]"),
    ];

    [GeneratedRegex("""-----BEGIN [A-Z ]*PRIVATE KEY-----.*?(?:-----END [A-Z ]*PRIVATE KEY-----|$)""", RegexOptions.Singleline)]
    private static partial Regex PrivateKey();

    [GeneratedRegex("""\beyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{4,}""")]
    private static partial Regex Jwt();

    [GeneratedRegex("""\b(?:ghp|gho|ghu|ghs|ghr)_[A-Za-z0-9]{20,}|\bgithub_pat_[A-Za-z0-9_]{20,}|\bxox[abprs]-[A-Za-z0-9-]{10,}|\bAKIA[0-9A-Z]{16}\b|\bAIza[0-9A-Za-z_-]{30,}""")]
    private static partial Regex KnownTokens();

    [GeneratedRegex("""(?i)\b(proxy-)?authorization\s*[:=]\s*(?:bearer|basic|token)?\s*\S+""")]
    private static partial Regex AuthorizationHeader();

    [GeneratedRegex("""(?i)(\w+://)[^/\s:@]+:[^/\s@]+@""")]
    private static partial Regex UrlCredentials();

    // --token abc, --password=abc, -p...: an option whose name says it is a secret
    [GeneratedRegex("""(?i)(--?(?:token|password|passwd|pwd|secret|api[-_]?key|access[-_]?key|auth[-_]?token|client[-_]?secret|bearer))([=\s]+)\S+""")]
    private static partial Regex SecretOption();

    // MY_API_KEY=abc, "password": "abc", secret: abc ...: a name that says it is a secret, followed by its value
    [GeneratedRegex("""(?i)\b([\w.-]*(?:token|secret|passw(?:or)?d|api[_-]?key|credential|private[_-]?key)[\w.-]*"?)(\s*[=:]\s*)(?:"[^"]*"|'[^']*'|\S+)""")]
    private static partial Regex SecretAssignment();
}
