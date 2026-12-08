using System.Text.Json;
using System.Text.RegularExpressions;

// Browser Testing (Part 3): the spec an agent writes to REQUEST a browser check, the project's settings, and the policy that decides where a browser
// may go. Pure C#: nothing here starts a browser or a process.
//
// An agent never runs a browser. It writes .aio/browser/<task-id>*.json in the workspace; the Orchestrator reads it as UNTRUSTED data (strict shape, size
// and count limits, every URL checked against the authorized origins, every text redacted) and only then runs it (BrowserRunner.cs).
//
//   {"version":1, "covers":["AC6"], "viewports":[1440,390],
//    "steps":[ {"op":"goto","url":"/"}, {"op":"click","selector":"a.nav-products"}, {"op":"fill","selector":"#q","value":"laptop"},
//              {"op":"press","selector":"#q","value":"Enter"}, {"op":"expect","kind":"text","selector":"h1","value":"Products"},
//              {"op":"expect","kind":"count","selector":".product-card","count":12}, {"op":"screenshot","name":"catalogue"} ]}
//
//   ops: goto (url) | click (selector) | fill (selector, value) | press (selector, value = a key) | expect (kind: text | visible | count | url) | screenshot (name)
//   viewports are optional (the project's are used); covers are the acceptance criteria the check is evidence for.
public sealed class BrowserSettings
{
    public const int MinViewport = 320, MaxViewport = 3840, MaxViewports = 3, MinTimeout = 10, MaxTimeout = 300;

    public bool Enabled { get; set; }
    public string BaseUrl { get; set; } = "http://127.0.0.1:8000";   // the app under test; its origin is always authorized
    public List<string> Origins { get; set; } = [];                    // further authorized origins (scheme://host[:port]), e.g. an API on another port
    public string? StartCommand { get; set; }                          // run by the Orchestrator in the workspace before a browser run; only the person can set it
    public string ReadyPath { get; set; } = "/";                       // answered with a non-error status when the app is up
    public List<int> Viewports { get; set; } = [1440, 768, 390];       // desktop, tablet, mobile
    public int TimeoutSeconds { get; set; } = 60;                      // one whole browser run (all viewports)

    public static string Origin(Uri u) => $"{u.Scheme}://{u.Host.ToLowerInvariant()}:{u.Port}";

    // null = fine. Tidies the values (trim, no trailing slash) the way AlertStore does.
    public string? Validate()
    {
        BaseUrl = (BaseUrl ?? "").Trim();
        StartCommand = string.IsNullOrWhiteSpace(StartCommand) ? null : StartCommand.Trim();
        ReadyPath = string.IsNullOrWhiteSpace(ReadyPath) ? "/" : ReadyPath.Trim();
        Origins = [.. (Origins ?? []).Select(o => o.Trim()).Where(o => o.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)];
        Viewports = [.. (Viewports ?? []).Distinct()];
        if (!TryOrigin(BaseUrl, out _, out var baseProblem)) return "The base URL " + baseProblem;
        foreach (var o in Origins)
        {
            if (!TryOrigin(o, out var uri, out var problem)) return $"The origin \"{o}\" " + problem;
            if (uri!.AbsolutePath.Length > 1) return $"The origin \"{o}\" must not have a path.";
        }
        if (Origins.Count > 10) return "At most 10 further origins can be authorized.";
        if (StartCommand is { } c && (c.Length > 300 || c.Contains('\n') || c.Contains('\r'))) return "The start command must be one line of at most 300 characters.";
        if (!ReadyPath.StartsWith('/') || ReadyPath.Length > 200 || ReadyPath.Contains("//") || ReadyPath.Any(char.IsWhiteSpace)) return "The ready path must start with / (for example /).";
        if (Viewports.Count is < 1 or > MaxViewports) return $"Use 1 to {MaxViewports} viewport widths.";
        if (Viewports.Any(v => v < MinViewport || v > MaxViewport)) return $"A viewport width must be between {MinViewport} and {MaxViewport} pixels.";
        if (TimeoutSeconds < MinTimeout || TimeoutSeconds > MaxTimeout) return $"The timeout must be between {MinTimeout} and {MaxTimeout} seconds.";
        return null;
    }

    private static bool TryOrigin(string text, out Uri? uri, out string problem)
    {
        problem = "";
        if (!Uri.TryCreate(text, UriKind.Absolute, out uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)) { problem = "must be an http or https address."; return false; }
        if (uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0) { problem = "must not contain credentials, a query or a fragment."; return false; }
        return true;
    }
}

// Where a browser may go: http(s) only, no credentials in the address, and only the base URL's origin or an origin the person listed.
public static class BrowserPolicy
{
    public static bool Allows(Uri url, BrowserSettings s)
    {
        if (!url.IsAbsoluteUri || (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps) || url.UserInfo.Length > 0) return false;
        var origin = BrowserSettings.Origin(url);
        if (Uri.TryCreate(s.BaseUrl, UriKind.Absolute, out var b) && string.Equals(BrowserSettings.Origin(b), origin, StringComparison.OrdinalIgnoreCase)) return true;
        foreach (var o in s.Origins)
            if (Uri.TryCreate(o, UriKind.Absolute, out var ou) && string.Equals(BrowserSettings.Origin(ou), origin, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    public static bool Allows(string url, BrowserSettings s) => Uri.TryCreate(url, UriKind.Absolute, out var u) && Allows(u, s);
}

// Status (a goto only): the error status the page is meant to answer with (an error page under test). Without it any 4xx / 5xx is reported.
public sealed record BrowserStep(string Op, string? Url, string? Selector, string? Value, string? Kind, int? Count, string? Name, int? Status = null);
public sealed record BrowserSpec(IReadOnlyList<string> Covers, IReadOnlyList<int> Viewports, IReadOnlyList<BrowserStep> Steps)
{
    public const int MaxBytes = 100_000, MaxSteps = 30, MaxText = 500, MaxSelector = 300, MaxCovers = 20;

    private static readonly string[] Ops = ["goto", "click", "fill", "press", "expect", "screenshot"];
    private static readonly string[] Kinds = ["text", "visible", "count", "url"];
    private static readonly HashSet<string> Known = ["version", "covers", "viewports", "steps", "op", "url", "selector", "value", "kind", "count", "name", "status"];
    private static readonly Regex AcId = new(@"\AAC\d{1,4}\z"), ShotName = new(@"\A[A-Za-z0-9_-]{1,40}\z");

    // Every problem is listed (the agent gets them all at once). Texts are redacted; relative URLs are resolved against the base URL.
    public static (BrowserSpec? Spec, IReadOnlyList<string> Errors) Parse(string json, BrowserSettings settings)
    {
        var errors = new List<string>();
        if (json.Length > MaxBytes) return (null, [$"The spec is larger than {MaxBytes} characters."]);
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 8 }); }
        catch (JsonException ex) { return (null, ["The spec is not valid JSON: " + Alert.Clean(ex.Message, 160)]); }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return (null, ["The spec must be one JSON object."]);
            foreach (var p in root.EnumerateObject()) if (!Known.Contains(p.Name) || p.Name is "op" or "url" or "selector" or "value" or "kind" or "count" or "name" or "status") errors.Add($"Unknown property \"{Alert.Clean(p.Name, 40)}\".");
            if (!root.TryGetProperty("version", out var v) || v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out var version) || version != 1) errors.Add("version must be 1.");

            var covers = new List<string>();
            if (root.TryGetProperty("covers", out var cv))
            {
                if (cv.ValueKind != JsonValueKind.Array || cv.GetArrayLength() > MaxCovers) errors.Add($"covers must be a list of at most {MaxCovers} acceptance criteria ids.");
                else foreach (var c in cv.EnumerateArray())
                    if (c.ValueKind == JsonValueKind.String && AcId.IsMatch(c.GetString()!)) covers.Add(c.GetString()!); else errors.Add("covers: each id looks like AC6.");
            }

            var viewports = new List<int>();
            if (root.TryGetProperty("viewports", out var vp))
            {
                if (vp.ValueKind != JsonValueKind.Array || vp.GetArrayLength() is < 1 or > BrowserSettings.MaxViewports) errors.Add($"viewports must be 1 to {BrowserSettings.MaxViewports} widths.");
                else foreach (var w in vp.EnumerateArray())
                    if (w.ValueKind == JsonValueKind.Number && w.TryGetInt32(out var n) && n is >= BrowserSettings.MinViewport and <= BrowserSettings.MaxViewport) viewports.Add(n);
                    else errors.Add($"a viewport width must be {BrowserSettings.MinViewport} to {BrowserSettings.MaxViewport}.");
            }

            var steps = new List<BrowserStep>();
            if (!root.TryGetProperty("steps", out var st) || st.ValueKind != JsonValueKind.Array) errors.Add("steps must be a list.");
            else if (st.GetArrayLength() is 0 or > MaxSteps) errors.Add($"steps must have 1 to {MaxSteps} steps.");
            else
            {
                var i = 0;
                foreach (var s in st.EnumerateArray())
                {
                    i++;
                    var step = ParseStep(s, i, settings, errors);
                    if (step is not null) steps.Add(step);
                }
                if (steps.Count > 0 && steps[0].Op != "goto") errors.Add("The first step must be a goto.");
            }
            if (errors.Count > 0) return (null, errors);
            return (new BrowserSpec(covers, viewports.Count > 0 ? viewports : [.. settings.Viewports], steps), []);
        }
    }

    private static BrowserStep? ParseStep(JsonElement s, int n, BrowserSettings settings, List<string> errors)
    {
        var where = $"step {n}: ";
        if (s.ValueKind != JsonValueKind.Object) { errors.Add(where + "must be an object."); return null; }
        var before = errors.Count;
        string? Str(string name) => s.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;
        foreach (var p in s.EnumerateObject()) if (p.Name is "version" or "covers" or "viewports" or "steps" || !Known.Contains(p.Name)) errors.Add(where + $"unknown property \"{Alert.Clean(p.Name, 40)}\".");
        var op = Str("op");
        if (op is null || !Ops.Contains(op)) { errors.Add(where + "op must be one of " + string.Join(", ", Ops) + "."); return null; }
        string? selector = Str("selector"), value = Str("value"), kind = Str("kind"), name = Str("name"), url = Str("url");
        int? count = s.TryGetProperty("count", out var c) && c.ValueKind == JsonValueKind.Number && c.TryGetInt32(out var cn) && cn is >= 0 and <= 10_000 ? cn : null;
        if (selector is not null && (selector.Length == 0 || selector.Length > MaxSelector)) errors.Add(where + $"selector must be 1 to {MaxSelector} characters.");
        if (value is not null && value.Length > MaxText) errors.Add(where + $"value is longer than {MaxText} characters.");
        int? status = null;
        if (s.TryGetProperty("status", out var sv))
        {
            if (op == "goto" && sv.ValueKind == JsonValueKind.Number && sv.TryGetInt32(out var code) && code is >= 400 and <= 499) status = code;
            else errors.Add(where + "status is only for a goto of a page meant to answer with an error: a number from 400 to 499.");
        }
        switch (op)
        {
            case "goto":
                if (url is null) { errors.Add(where + "goto needs a url."); break; }
                var resolved = Resolve(url, settings);
                if (resolved is null) errors.Add(where + $"the url \"{Alert.Clean(url, 80)}\" is not an authorized address (only the project's base URL and its authorized origins).");
                else url = resolved;
                break;
            case "click": if (selector is null) errors.Add(where + "click needs a selector."); break;
            case "fill": if (selector is null || value is null) errors.Add(where + "fill needs a selector and a value."); break;
            case "press": if (selector is null || value is null) errors.Add(where + "press needs a selector and a key as value."); break;
            case "expect":
                if (kind is null || !Kinds.Contains(kind)) { errors.Add(where + "expect needs a kind: " + string.Join(", ", Kinds) + "."); break; }
                if (kind != "url" && selector is null) errors.Add(where + $"expect {kind} needs a selector.");
                if (kind is "text" or "url" && value is null) errors.Add(where + $"expect {kind} needs a value.");
                if (kind == "count" && count is null) errors.Add(where + "expect count needs a count (0 to 10000).");
                break;
            case "screenshot": if (name is null || !ShotName.IsMatch(name)) errors.Add(where + "screenshot needs a name of 1 to 40 letters, digits, _ or -."); break;
        }
        if (errors.Count > before) return null;
        return new BrowserStep(op, url, selector is null ? null : Redaction.Redact(selector), value is null ? null : Redaction.Redact(value), kind, count, name, status);
    }

    // A path ("/products") is resolved against the base URL; an absolute address must be authorized. null = refused.
    public static string? Resolve(string url, BrowserSettings settings)
    {
        if (url.Length is 0 or > 500 || url.Any(char.IsControl)) return null;
        if (!Uri.TryCreate(settings.BaseUrl, UriKind.Absolute, out var b)) return null;
        Uri? target;
        if (url.StartsWith('/') && !url.StartsWith("//") && !url.StartsWith("/\\")) Uri.TryCreate(b, url, out target);
        else Uri.TryCreate(url, UriKind.Absolute, out target);
        return target is not null && BrowserPolicy.Allows(target, settings) ? target.AbsoluteUri : null;
    }
}

// Finds what an agent wrote for a task: .aio/browser/<task-id>.json or <task-id>-<anything>.json inside the workspace. Plain files only (no link or
// reparse point), at most 5 per task, each read with the size limit.
public static class BrowserSpecFiles
{
    public const string Folder = ".aio/browser";

    public static IReadOnlyList<(string Name, string Json)> Find(string workspace, string taskId)
    {
        var found = new List<(string, string)>();
        try
        {
            var dir = Path.Combine(workspace, ".aio", "browser");
            if (!Directory.Exists(dir) || new DirectoryInfo(dir).Attributes.HasFlag(FileAttributes.ReparsePoint)) return found;
            foreach (var path in Directory.EnumerateFiles(dir, "*.json").OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                var name = Path.GetFileName(path);
                if (!(name.Equals(taskId + ".json", StringComparison.OrdinalIgnoreCase) || name.StartsWith(taskId + "-", StringComparison.OrdinalIgnoreCase))) continue;
                var info = new FileInfo(path);
                if (info.Attributes.HasFlag(FileAttributes.ReparsePoint) || info.Length > BrowserSpec.MaxBytes) { found.Add((name, new string('x', BrowserSpec.MaxBytes + 1))); continue; }   // too large (or a link): Parse refuses it
                found.Add((name, File.ReadAllText(path)));
                if (found.Count >= 5) break;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return found;
    }
}
