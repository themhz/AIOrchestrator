// The JSON schemas of the agent contracts as files, for `codex exec --output-schema <file>` (see Contracts.cs). One file per contract and
// version, next to the app's tasks folder: <app data>\schemas\<contract>-v1.json. A file is written (atomically) only when it is missing or
// differs from the built-in schema, so every run reads the same, current schema.
//
// The path goes on a cmd.exe command line in quotes, so it must contain no quote and no cmd.exe metacharacter: the same characters a
// Project Workspace path may use. When it cannot be passed safely, or the file cannot be written, there is no schema file (null): the run
// then goes without --output-schema, the prompt carries the contract's template instead, and the app's validation is exactly as strict.
using System.Text.RegularExpressions;

public static partial class SchemaFiles
{
    public const string Version = "v1";
    private static readonly object gate = new();

    [GeneratedRegex(@"\A[A-Za-z]:\\[\p{L}\p{N} _\-.\\()\[\]+#@~,]+\z")] private static partial Regex SafePath();

    internal static string DefaultRoot => Path.GetDirectoryName(TaskStore.Directory) ?? TaskStore.Directory;

    public static string? PathOf(ContractKind kind) => PathOf(kind, DefaultRoot);

    internal static string? PathOf(ContractKind kind, string root) => Write(root, $"{kind.ToString().ToLowerInvariant()}-{Version}.json", Contracts.Schema(kind));

    // The Reviewer's schema for one task: its own criterion and test ids as the only allowed values (Contracts.ReviewSchema). One file per set of ids
    // (review-<hash>-v1.json); the sets are few (a task has a handful of criteria and tests) and the files are tiny.
    public static string? PathOfReview(IReadOnlyList<string> criterionIds, IReadOnlyList<string> testIds) => PathOfReview(criterionIds, testIds, DefaultRoot);

    internal static string? PathOfReview(IReadOnlyList<string> criterionIds, IReadOnlyList<string> testIds, string root)
    {
        var schema = Contracts.ReviewSchema(criterionIds, testIds);
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(schema)))[..12].ToLowerInvariant();
        return Write(root, $"review-{hash}-{Version}.json", schema);
    }

    private static string? Write(string root, string name, string schema)
    {
        try
        {
            var file = Path.GetFullPath(Path.Combine(root, "schemas", name));
            if (file.Length > 240 || !SafePath().IsMatch(file)) return null;
            lock (gate)
            {
                if (!File.Exists(file) || File.ReadAllText(file) != schema)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                    AtomicFile.WriteAllText(file, schema);
                }
            }
            return file;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;   // no schema file: the run goes without --output-schema (and the prompt carries the template)
        }
    }
}
