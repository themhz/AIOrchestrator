// TEST HELPER for the in-process fake agents (the same rules as tests/fake-codex/exec.mjs): when a run is given an --output-schema, Codex makes
// the agent's final message fit the schema. The fakes behave like a COOPERATIVE model with that enforcement, so the fixtures written before the
// contracts keep working:
//   - a JSON object keeps its known values (case-insensitive enum values are matched), unknown ones are dropped, a legacy "notes" becomes "feedback";
//   - missing properties are filled: "" / [] / false / the first enum value / an object filled the same way;
//   - a non-JSON answer becomes the filled object with its first 2,000 characters in "summary" (only a contract that has a summary; anything
//     else stays as it was, and is a mismatch, like an invalid answer before);
//   - review: missing criteria / tests are taken from the [AC<n>] / [T<n>] IDs of the prompt, met / passed when the answer approves;
//   - plan: a task without requirements gets every ID of the prompt's "Mandatory requirements:" line.
// strict (every contract test): the answer is returned exactly as given - nothing is filled.
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

public static class StructuredOutput
{
    public static string Fit(string? schemaPath, string output, string prompt, bool strict = false)
    {
        if (schemaPath is null || strict || !File.Exists(schemaPath)) return output;
        var schema = JsonNode.Parse(File.ReadAllText(schemaPath))!.AsObject();
        var kind = Path.GetFileName(schemaPath).Split('-')[0];
        JsonObject? given = null;
        var (start, end) = (output.IndexOf('{'), output.LastIndexOf('}'));
        if (start >= 0 && end > start)
            try { given = JsonNode.Parse(output[start..(end + 1)]) as JsonObject; } catch (JsonException) { }
        var props = schema["properties"]!.AsObject();
        if (given is null)
        {
            if (!props.ContainsKey("summary")) return output;
            given = new JsonObject { ["summary"] = output.Length <= 2000 ? output : output[..2000] };
        }
        if (props.ContainsKey("feedback") && !given.ContainsKey("feedback") && given["notes"] is JsonValue notes) given["feedback"] = notes.ToString();
        var approved = given["approved"] is JsonValue a && (a.ToString().Equals("true", StringComparison.OrdinalIgnoreCase));
        if (kind == "review")
        {
            given["approved"] = approved;
            if (!given.ContainsKey("criteria"))
                given["criteria"] = new JsonArray([.. Ids(prompt, "AC").Select(id => (JsonNode)new JsonObject { ["id"] = id, ["met"] = approved, ["details"] = "" })]);
            if (!given.ContainsKey("tests"))
                given["tests"] = new JsonArray([.. Ids(prompt, "T").Select(id => (JsonNode)new JsonObject { ["id"] = id, ["result"] = approved ? "passed" : "not-run", ["details"] = "" })]);
        }
        if (kind == "plan" && given["tasks"] is JsonArray tasks)
        {
            var mandatory = Regex.Match(prompt, @"Mandatory requirements: ([R0-9, ]+)") is { Success: true } m
                ? m.Groups[1].Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : [];
            foreach (var t in tasks.OfType<JsonObject>())
                if (!t.ContainsKey("requirements")) t["requirements"] = new JsonArray([.. mandatory.Select(r => (JsonNode)r)]);
        }
        return Fill(schema, given)!.ToJsonString();
    }

    private static IEnumerable<string> Ids(string prompt, string prefix) =>
        Regex.Matches(prompt, $@"\[({prefix}[1-9][0-9]*)\]").Select(m => m.Groups[1].Value).Distinct();

    private static JsonNode? Fill(JsonNode schema, JsonNode? value)
    {
        switch (schema["type"]!.GetValue<string>())
        {
            case "object":
                var result = new JsonObject();
                foreach (var (name, child) in schema["properties"]!.AsObject())
                    result[name] = Fill(child!, value is JsonObject o && o.TryGetPropertyValue(name, out var v) ? v : null);
                return result;
            case "array":
                return new JsonArray([.. (value as JsonArray ?? []).Select(item => Fill(schema["items"]!, item))]);
            case "boolean":
                return value is JsonValue b && b.ToString().Equals("true", StringComparison.OrdinalIgnoreCase);
            default:
                var text = value is JsonValue s && s.TryGetValue<string>(out var str) ? str : "";
                if (schema["enum"] is JsonArray choices)
                {
                    var values = choices.Select(c => c!.GetValue<string>()).ToList();
                    return values.FirstOrDefault(c => c.Equals(text, StringComparison.OrdinalIgnoreCase)) ?? values[0];
                }
                return text;
        }
    }
}
