using System.Globalization;
using System.Text.Json;

// One usage-limit window of the subscription, exactly as Codex reports it.
public sealed record LimitWindow(string Name, string Window, int UsedPercent, DateTime? ResetsAt);

// Subscription usage limits and reset times from the OFFICIAL Codex interface: `codex app-server` (JSON-RPC over stdio),
// request "account/rateLimits/read". Nothing here is estimated from token counts: if Codex cannot tell, we say so.
// Read-only: no model request is made, no configuration is changed, and an API key is never passed on.
public static class CodexLimits
{
    public static async Task<IReadOnlyList<LimitWindow>> ReadAsync() =>
        Parse(await CodexAppServer.RequestAsync("account/rateLimits/read", null, "report the usage limits"));

    // The windows of every limit bucket (for example "codex"), as reported. Fields that are missing stay missing.
    public static IReadOnlyList<LimitWindow> Parse(JsonElement result)
    {
        var windows = new List<LimitWindow>();
        if (result.ValueKind != JsonValueKind.Object) return windows;

        var buckets = new List<(string? Key, JsonElement Snapshot)>();
        if (result.TryGetProperty("rateLimitsByLimitId", out var byId) && byId.ValueKind == JsonValueKind.Object)
            foreach (var b in byId.EnumerateObject()) buckets.Add((b.Name, b.Value));
        else if (result.TryGetProperty("rateLimits", out var single) && single.ValueKind == JsonValueKind.Object)
            buckets.Add((null, single));

        foreach (var (key, snapshot) in buckets)
        {
            if (snapshot.ValueKind != JsonValueKind.Object) continue;
            var name = Text(snapshot, "limitName") ?? Text(snapshot, "limitId") ?? key ?? "Codex";
            foreach (var slot in new[] { "primary", "secondary" })
            {
                if (!snapshot.TryGetProperty(slot, out var w) || w.ValueKind != JsonValueKind.Object) continue;
                if (!w.TryGetProperty("usedPercent", out var used) || !used.TryGetInt32(out var percent)) continue;
                var minutes = w.TryGetProperty("windowDurationMins", out var d) && d.TryGetInt64(out var m) && m > 0 ? m : (long?)null;
                DateTime? resets = w.TryGetProperty("resetsAt", out var r) && r.TryGetInt64(out var secs) && secs > 0 && secs < 253_402_300_000
                    ? DateTimeOffset.FromUnixTimeSeconds(secs).UtcDateTime : null;
                windows.Add(new LimitWindow(Short(name), WindowLabel(minutes, slot), Math.Clamp(percent, 0, 100), resets));
            }
        }
        return windows;
    }

    private static string WindowLabel(long? minutes, string slot) => minutes switch
    {
        null => slot == "primary" ? "primary window" : "secondary window",
        < 60 => $"{minutes} min window",
        < 1440 when minutes % 60 == 0 => $"{minutes / 60} h window",
        _ when minutes % 1440 == 0 => minutes == 10080 ? "weekly window" : $"{minutes / 1440} day window",
        _ => $"{minutes.Value.ToString(CultureInfo.InvariantCulture)} min window",
    };

    private static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString()) ? v.GetString() : null;

    private static string Short(string text) => text.Length <= 160 ? text : text[..160] + "…";
}
