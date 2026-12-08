// The Project Chat's history (Part 2, Phase 5): the last 200 messages of one project, kept in ONE small JSON file next to the board and the memory, never in the
// workspace:  <tasks folder>\<workflow>\project\<board key>.chat.json
// Bounded (200 messages, each cut at 4,000 characters, the file at 1 MB), redacted like everything the app stores (Redaction), written atomically, validated on load.
// It is only what the person sees in the chat: it is NEVER put into an agent's context (the Context Builder, the task prompts and "Ask with AI" take their data
// from the board, the blueprint and the memory, not from here).
// A damaged or oversized file is not used and not lost: it is renamed to <name>.damaged and the chat starts again.
using System.Text;
using System.Text.Json;

public sealed record ChatMessage(string Who, string Text, string? Source, DateTime At);

public sealed class ChatStore(string root)
{
    public const int MaxMessages = 200, MaxText = 4_000, MaxSource = 200;
    public const long MaxFileBytes = 1_000_000;
    private static readonly string[] Speakers = ["You", "Project", "Project (AI)"];
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static ChatStore Default { get; } = new(TaskStore.Directory);

    private readonly string root = Path.GetFullPath(root);
    private readonly object gate = new();

    public string PathOf(string workflow, string? workspace)
    {
        if (WorkflowStore.ValidateName(workflow) is { } error) throw new ArgumentException(error);
        var folder = Path.GetFullPath(Path.Combine(root, workflow));
        if (Path.GetDirectoryName(folder) != root) throw new ArgumentException("Invalid workflow name.");   // never leave the folder
        return Path.Combine(folder, "project", TaskStore.KeyOf(workspace) + ".chat.json");
    }

    // The saved messages, oldest first (none when there is no file). A file that cannot be used is set aside and reported in Problem.
    public (IReadOnlyList<ChatMessage> Messages, string? Problem) Load(string workflow, string? workspace)
    {
        lock (gate)
        {
            var path = PathOf(workflow, workspace);
            if (!File.Exists(path)) return ([], null);
            try
            {
                if (new FileInfo(path).Length > MaxFileBytes) throw new InvalidDataException("the file is too large.");
                return (Parse(File.ReadAllText(path, Encoding.UTF8)), null);
            }
            catch (Exception ex) when (ex is InvalidDataException or JsonException or IOException or UnauthorizedAccessException)
            {
                var aside = path + ".damaged";
                try { File.Move(path, aside, overwrite: true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { aside = path; }
                return ([], $"The saved chat history could not be used ({ex.Message.TrimEnd('.')}); it was kept as {aside} and the chat starts again.");
            }
        }
    }

    // Adds one message (redacted and cut) and keeps the last MaxMessages. Returns why it could not be saved, or null.
    public string? Append(string workflow, string? workspace, string who, string text, string? source)
    {
        lock (gate)
        {
            try
            {
                var (existing, _) = Load(workflow, workspace);
                var list = existing.ToList();
                list.Add(Clean(who, text, source, DateTime.Now));
                if (list.Count > MaxMessages) list.RemoveRange(0, list.Count - MaxMessages);
                var path = PathOf(workflow, workspace);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var json = JsonSerializer.Serialize(list, Json);
                while (Encoding.UTF8.GetByteCount(json) > MaxFileBytes && list.Count > 1) { list.RemoveAt(0); json = JsonSerializer.Serialize(list, Json); }   // (200 x 4,000 characters can exceed 1 MB)
                AtomicFile.WriteAllText(path, json);
                return null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return "The chat history could not be saved: " + ex.Message; }
        }
    }

    public static ChatMessage Clean(string who, string text, string? source, DateTime at) =>
        new(Speakers.Contains(who) ? who : "Project", Cut(Redaction.Redact(text ?? ""), MaxText), source is null ? null : Cut(Redaction.Redact(source), MaxSource), at);

    private static string Cut(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    // Validates what was read: a list of at most MaxMessages messages. Everything is cleaned again (a hand-edited file cannot bring in a secret or a huge text).
    private static IReadOnlyList<ChatMessage> Parse(string json)
    {
        var raw = JsonSerializer.Deserialize<List<ChatMessage>>(json) ?? throw new InvalidDataException("it holds no list.");
        if (raw.Count > MaxMessages * 2 || raw.Any(m => m is null || m.Text is null || m.Who is null)) throw new InvalidDataException("it holds invalid messages.");
        return [.. raw.TakeLast(MaxMessages).Select(m => Clean(m.Who, m.Text, m.Source, m.At))];
    }
}
