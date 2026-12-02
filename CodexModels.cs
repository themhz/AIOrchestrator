using System.Text.Json;
using System.Text.RegularExpressions;

// A model Codex offers, with the reasoning efforts IT supports (from `codex app-server`, request model/list).
public sealed record ModelOption(string Model, string DisplayName, bool IsDefault, IReadOnlyList<string> Efforts);

// Model and reasoning effort selection of an agent. null = "Default": nothing is passed and Codex uses its own configuration, exactly as
// before. A selection is applied as runtime `-c` overrides of ONE run (the global Codex configuration is never written), and it is
// validated against what Codex lists as available: an unknown model or an unsupported effort is an error, never replaced by a default.
public static class CodexModels
{
    // These values end up on a cmd.exe command line: only plain names are accepted, whatever the source.
    private static readonly Regex ModelName = new(@"\A[A-Za-z0-9][A-Za-z0-9._-]{0,63}\z");
    private static readonly Regex EffortName = new(@"\A[a-z][a-z0-9_-]{0,31}\z");
    private const int MaxPages = 10;

    public static string? ValidateModelName(string? model) => model is null || ModelName.IsMatch(model) ? null : "The model name is not valid (letters, digits, '.', '_' or '-').";
    public static string? ValidateEffortName(string? effort) => effort is null || EffortName.IsMatch(effort) ? null : "The reasoning effort is not valid (lower-case letters, digits, '_' or '-').";

    // The shape of a selection, without asking Codex: an effort needs a model (the efforts a model supports are per model).
    public static string? ValidateSelection(string? model, string? effort) =>
        ValidateModelName(model) ?? ValidateEffortName(effort) ?? (effort is not null && model is null ? "A reasoning effort can only be chosen together with a model." : null);

    // The models Codex offers (hidden ones are not listed by Codex unless asked for), following the paging cursor.
    public static async Task<IReadOnlyList<ModelOption>> ListAsync(CancellationToken ct = default)
    {
        var models = new List<ModelOption>();
        string? cursor = null;
        for (var page = 0; page < MaxPages; page++)
        {
            var request = cursor is null ? """{"limit":100}""" : $$"""{"limit":100,"cursor":{{JsonSerializer.Serialize(cursor)}}}""";
            var result = await CodexAppServer.RequestAsync("model/list", request, "list its models", ct: ct);
            if (result.ValueKind != JsonValueKind.Object || !result.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
                throw new InvalidOperationException("Codex returned no model list.");
            foreach (var m in data.EnumerateArray())
            {
                if (m.ValueKind != JsonValueKind.Object || Text(m, "model") is not { } slug || ValidateModelName(slug) is not null) continue; // a name we could not pass on safely is not offered
                if (m.TryGetProperty("hidden", out var hidden) && hidden.ValueKind == JsonValueKind.True) continue;
                var efforts = m.TryGetProperty("supportedReasoningEfforts", out var list) && list.ValueKind == JsonValueKind.Array
                    ? list.EnumerateArray().Select(e => Text(e, "reasoningEffort")).Where(e => e is not null && ValidateEffortName(e) is null).Select(e => e!).Distinct().ToList() : [];
                models.Add(new ModelOption(slug, Text(m, "displayName") ?? slug, m.TryGetProperty("isDefault", out var d) && d.ValueKind == JsonValueKind.True, efforts));
            }
            cursor = Text(result, "nextCursor");
            if (cursor is null) return models;
        }
        return models;
    }

    // null = the selection is available; otherwise why not (nothing is substituted).
    public static string? Validate(IReadOnlyList<ModelOption> available, string? model, string? effort)
    {
        if (ValidateSelection(model, effort) is { } shape) return shape;
        if (model is null) return null;
        var option = available.FirstOrDefault(m => m.Model == model);
        if (option is null) return $"The model '{model}' is not available in Codex.";
        if (effort is not null && !option.Efforts.Contains(effort))
            return $"The model '{model}' does not support the reasoning effort '{effort}' (supported: {(option.Efforts.Count == 0 ? "none" : string.Join(", ", option.Efforts))}).";
        return null;
    }

    // The runtime overrides of a (validated) selection.
    public static string Overrides(string? model, string? effort) =>
        string.Join(' ', new[] { model is null ? null : $"-c model={model}", effort is null ? null : $"-c model_reasoning_effort={effort}" }.Where(s => s is not null));

    private static string? Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
