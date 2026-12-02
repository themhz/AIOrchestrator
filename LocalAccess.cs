using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

// Who may use the application (H2 of the v1.0 security audit). The app starts agents that change files, changes the shared Codex configuration
// and merges into the user's Git branch, so only the person who started it, on this computer, may use it:
//   - It listens on the loopback interface only: any other address in the configuration stops it before it starts, and what was really bound is
//     checked again once it listens.
//   - Every request must come from a loopback address, name this app in its Host header (localhost, 127.0.0.1 or [::1] with the port it listens on)
//     and - when the browser says where it comes from (Origin, Sec-Fetch-Site) - come from this app's own page. This defeats DNS rebinding (a web page
//     whose name points to 127.0.0.1 sends ITS name as Host) and cross-site requests, also on the Blazor / SignalR connection, whose WebSocket
//     handshake carries both headers.
//   - Every request - pages, scripts, styles, the Blazor connection - needs the session cookie. The browser gets it from the sign-in link
//     http://localhost:<port>/auth#<token>: the token is in the fragment, which browsers never send to a server (so it never appears in a request
//     line or a log); the /auth page posts it once, and the answer is an HttpOnly, SameSite=Strict cookie holding an HMAC of the token, not the token.
//   - The token is random and new at every start, kept in memory only. A launcher (the test runners) may choose it through AIORCHESTRATOR_ACCESS_TOKEN,
//     which is removed from this process's environment at once, so agents, Git and MCP servers never inherit it. The token is never written to the
//     console, a log or Git; the sign-in link is opened in the default browser and kept in a shortcut in the user's own LocalAppData folder (deleted
//     when the app stops) so that it can be opened again.
public sealed partial class LocalAccess
{
    public const string TokenVariable = "AIORCHESTRATOR_ACCESS_TOKEN";
    public const string NoBrowserVariable = "AIORCHESTRATOR_NO_BROWSER";
    private const string AuthPath = "/auth";

    private readonly string token;
    private readonly byte[] tokenHash;
    private readonly string session;     // the cookie's value: HMAC-SHA256(token, "aio-session-v1"), the same for every start with the same token

    // true when a launcher gave the token (then no shortcut is written: the launcher has the link)
    public bool FromLauncher { get; }
    // the shortcut holding the sign-in link (null: none was written)
    public string? ShortcutPath { get; private set; }

    private LocalAccess(string token, bool fromLauncher)
    {
        this.token = token;
        tokenHash = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        session = Base64Url(HMACSHA256.HashData(Encoding.UTF8.GetBytes(token), "aio-session-v1"u8));
        FromLauncher = fromLauncher;
    }

    // The access of this start: the launcher's token (validated, then removed from the environment) or a new random one.
    public static LocalAccess Create()
    {
        var given = Environment.GetEnvironmentVariable(TokenVariable);
        Environment.SetEnvironmentVariable(TokenVariable, null);   // nothing this app starts may inherit it
        if (given is null) return new LocalAccess(Base64Url(RandomNumberGenerator.GetBytes(32)), false);
        if (!TokenShape().IsMatch(given)) throw new InvalidOperationException($"{TokenVariable} must be 32 to 256 characters long: letters, digits, '-' and '_' only. The app was not started.");
        return new LocalAccess(given, true);
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    // ---- loopback only -------------------------------------------------------------------------------------------------------------------

    // http(s)://localhost | 127.0.0.1 | [::1] with an optional port. Anything else (another name, 0.0.0.0, [::], *, +, a unix socket) is not loopback.
    public static bool IsLoopbackUrl(string url)
    {
        var m = UrlShape().Match(url.Trim());
        return m.Success && m.Groups["host"].Value.ToLowerInvariant() is "localhost" or "127.0.0.1" or "[::1]";
    }

    // The addresses the configuration asks for (--urls, ASPNETCORE_URLS, the launch profile, Kestrel endpoints, HTTP(S)_PORTS): null when all are loopback.
    public static string? CheckConfiguredUrls(IConfiguration config)
    {
        var urls = (config["urls"] ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        foreach (var endpoint in config.GetSection("Kestrel:Endpoints").GetChildren())
            urls.Add(endpoint["Url"] ?? "");
        if (urls.Count == 0)
            foreach (var key in new[] { "http_ports", "https_ports" })
                if (!string.IsNullOrWhiteSpace(config[key]))
                    return $"AI Orchestrator only listens on this computer: '{key}' would make it listen on every network interface. Use --urls http://localhost:<port> instead. The app was not started.";
        foreach (var url in urls)
            if (!IsLoopbackUrl(url))
                return $"AI Orchestrator only listens on this computer: '{url}' is not a loopback address. Use http://localhost:<port>, http://127.0.0.1:<port> or http://[::1]:<port>. The app was not started.";
        return null;
    }

    // What the server really bound to: null when every address is loopback.
    public static string? CheckBoundAddresses(ICollection<string> addresses) =>
        addresses.Count == 0 ? "The app could not tell which addresses it listens on, so it cannot make sure it only listens on this computer. It was stopped."
        : addresses.FirstOrDefault(a => !IsLoopbackUrl(a)) is { } other ? $"The app listens on '{other}', which is not only this computer. It was stopped."
        : null;

    // ---- every request ---------------------------------------------------------------------------------------------------------------------

    public async Task HandleAsync(HttpContext ctx, RequestDelegate next)
    {
        var (request, response) = (ctx.Request, ctx.Response);
        response.Headers["X-Frame-Options"] = "DENY";
        response.Headers["X-Content-Type-Options"] = "nosniff";
        response.Headers["Referrer-Policy"] = "no-referrer";
        response.Headers["Content-Security-Policy"] = "frame-ancestors 'none'";

        if (!IsLoopback(ctx.Connection.RemoteIpAddress)) { await Plain(ctx, 403, "AI Orchestrator can only be used on this computer."); return; }
        if (!IsOwnHost(request, ctx.Connection.LocalPort)) { await Plain(ctx, 400, "Unknown host: AI Orchestrator only answers to localhost, 127.0.0.1 or [::1] on its own port."); return; }
        if (!IsOwnOrigin(request)) { await Plain(ctx, 403, "Refused: the request does not come from AI Orchestrator's own page."); return; }

        if (string.Equals(request.Path.Value, AuthPath, StringComparison.OrdinalIgnoreCase))
        {
            if (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method)) await SignInPageAsync(ctx);
            else if (HttpMethods.IsPost(request.Method)) await SignInAsync(ctx);
            else await Plain(ctx, 405, "Method not allowed.");
            return;
        }
        if (!HasSession(ctx)) { await SignInRequiredAsync(ctx); return; }
        await next(ctx);
    }

    private static bool IsLoopback(IPAddress? ip) => ip is not null && IPAddress.IsLoopback(ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip);

    // The Host header must be exactly a loopback name with the port this connection arrived on.
    private static bool IsOwnHost(HttpRequest request, int localPort)
    {
        var m = HostShape().Match(request.Headers.Host.ToString());
        if (!m.Success) return false;
        var port = m.Groups["port"].Success ? int.Parse(m.Groups["port"].Value) : request.IsHttps ? 443 : 80;
        return port == localPort;
    }

    // Origin (sent with every POST, fetch and WebSocket handshake) must be this very app; Sec-Fetch-Site must say same-origin or none (typed /
    // opened by the user). A page elsewhere may still LINK to the app (a top-level GET navigation), but the SameSite=Strict cookie is not sent then.
    private static bool IsOwnOrigin(HttpRequest request)
    {
        var origin = request.Headers.Origin.ToString();
        if (origin.Length > 0 && !string.Equals(origin, $"{request.Scheme}://{request.Headers.Host}", StringComparison.OrdinalIgnoreCase)) return false;
        var site = request.Headers["Sec-Fetch-Site"].ToString();
        if (site.Length == 0 || site is "same-origin" or "none") return true;
        return HttpMethods.IsGet(request.Method) && request.Headers["Sec-Fetch-Mode"].ToString() == "navigate";
    }

    private static string CookieName(HttpContext ctx) => $"aio_session_{ctx.Connection.LocalPort}";   // cookies are not separated by port: one name per port

    private bool HasSession(HttpContext ctx) =>
        ctx.Request.Cookies[CookieName(ctx)] is { } value &&
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(value), Encoding.ASCII.GetBytes(session));

    private bool IsToken(string given) => CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(given)), tokenHash);

    private async Task SignInAsync(HttpContext ctx)
    {
        var (request, response) = (ctx.Request, ctx.Response);
        response.Headers.CacheControl = "no-store";
        if (request.HasFormContentType is false || request.ContentLength is null or > 1024) { await Plain(ctx, 400, "Bad sign-in request."); return; }
        var form = await request.ReadFormAsync(ctx.RequestAborted);
        if (!IsToken(form["token"].ToString()))
        {
            await Task.Delay(300, ctx.RequestAborted);   // guessing is pointless (256 bits), and slow
            await Plain(ctx, 401, "This sign-in link is not valid.");
            return;
        }
        response.Cookies.Append(CookieName(ctx), session, new CookieOptions { HttpOnly = true, SameSite = SameSiteMode.Strict, Path = "/", IsEssential = true, Secure = request.IsHttps });
        response.StatusCode = StatusCodes.Status204NoContent;
    }

    private static async Task SignInPageAsync(HttpContext ctx)
    {
        var nonce = Base64Url(RandomNumberGenerator.GetBytes(16));
        var response = ctx.Response;
        response.Headers.CacheControl = "no-store";
        response.Headers["Content-Security-Policy"] = $"default-src 'none'; script-src 'nonce-{nonce}'; style-src 'nonce-{nonce}'; connect-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
        response.ContentType = "text/html; charset=utf-8";
        await response.WriteAsync($$"""
            <!doctype html>
            <html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><title>AI Orchestrator - sign in</title>
            <style nonce="{{nonce}}">body{font-family:system-ui,sans-serif;max-width:38rem;margin:4rem auto;padding:0 1rem;color:#222}</style></head>
            <body><h1>AI Orchestrator</h1><p id="msg">Signing in...</p>
            <script nonce="{{nonce}}">
            (async () => {
              const msg = document.getElementById("msg");
              const token = decodeURIComponent(location.hash.slice(1));
              history.replaceState(null, "", "/auth");   // the token leaves the address bar and this history entry
              if (!token) { msg.textContent = "Open AI Orchestrator with the sign-in link it opened in your browser when it started."; return; }
              try {
                const r = await fetch("/auth", { method: "POST", body: new URLSearchParams({ token }), credentials: "same-origin", cache: "no-store" });
                if (r.status === 204) { location.replace("/"); return; }
                msg.textContent = "This sign-in link is not valid: it changes every time AI Orchestrator starts. Use the link it opened when it started.";
              } catch { msg.textContent = "AI Orchestrator could not be reached."; }
            })();
            </script></body></html>
            """);
    }

    private async Task SignInRequiredAsync(HttpContext ctx)
    {
        var request = ctx.Request;
        var navigation = request.Headers["Sec-Fetch-Mode"].ToString() == "navigate" || request.Headers.Accept.ToString().Contains("text/html", StringComparison.OrdinalIgnoreCase);
        if (!navigation || !HttpMethods.IsGet(request.Method)) { await Plain(ctx, 401, "Sign-in required."); return; }
        var again = ShortcutPath is null ? "" : $" To open it again, use the shortcut <code>{WebUtility.HtmlEncode(ShortcutPath)}</code>.";
        ctx.Response.StatusCode = 401;
        ctx.Response.Headers.CacheControl = "no-store";
        ctx.Response.Headers["Content-Security-Policy"] = "default-src 'none'; style-src 'unsafe-inline'; frame-ancestors 'none'";
        ctx.Response.ContentType = "text/html; charset=utf-8";
        await ctx.Response.WriteAsync($"""
            <!doctype html>
            <html lang="en"><head><meta charset="utf-8"><title>AI Orchestrator - sign-in required</title></head>
            <body style="font-family:system-ui,sans-serif;max-width:38rem;margin:4rem auto;padding:0 1rem;color:#222">
            <h1>Sign-in required</h1>
            <p>AI Orchestrator only accepts the browser that opened its sign-in link. The link is opened in your default browser when AI Orchestrator starts,
            and it changes every time it starts.{again}</p></body></html>
            """);
    }

    private static async Task Plain(HttpContext ctx, int status, string text)
    {
        ctx.Response.StatusCode = status;
        ctx.Response.Headers.CacheControl = "no-store";
        ctx.Response.ContentType = "text/plain; charset=utf-8";
        await ctx.Response.WriteAsync(text);
    }

    // ---- after the app listens: tell the user where it is (never the token) and open the sign-in link ------------------------------------------

    public void Announce(ICollection<string> addresses, IHostApplicationLifetime lifetime)
    {
        var m = UrlShape().Match(addresses.First().Trim());
        var port = m.Groups["port"].Success ? m.Groups["port"].Value : "80";
        var home = $"{m.Groups["scheme"].Value}://localhost:{port}/";
        var link = $"{home}auth#{token}";
        if (!FromLauncher) WriteShortcut(link, port, lifetime);
        Console.WriteLine($"AI Orchestrator is running at {home} (this computer only).");
        var opened = false;
        if (Environment.GetEnvironmentVariable(NoBrowserVariable) != "1")
            try { Process.Start(new ProcessStartInfo(link) { UseShellExecute = true }); opened = true; } catch (Exception) { /* no default browser */ }
        if (opened) Console.WriteLine("Your browser was opened with its sign-in link (a new link is made every time AI Orchestrator starts).");
        if (ShortcutPath is not null) Console.WriteLine($"To open it again, use the shortcut: {ShortcutPath}");
    }

    private void WriteShortcut(string link, string port, IHostApplicationLifetime lifetime)
    {
        try
        {
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AIOrchestrator");
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, $"Open AI Orchestrator ({port}).url");
            var content = $"[InternetShortcut]\r\nURL={link}\r\n";
            File.WriteAllText(path, content);
            ShortcutPath = path;
            lifetime.ApplicationStopping.Register(() => { try { if (File.Exists(path) && File.ReadAllText(path) == content) File.Delete(path); } catch (Exception) { } });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ShortcutPath = null; }
    }

    [GeneratedRegex(@"\A[A-Za-z0-9_-]{32,256}\z")]
    private static partial Regex TokenShape();

    [GeneratedRegex(@"\A(?<scheme>https?)://(?<host>\[[0-9A-Fa-f:.]+\]|[^:/\[\]]+)(?::(?<port>\d{1,5}))?/?\z", RegexOptions.IgnoreCase)]
    private static partial Regex UrlShape();

    [GeneratedRegex(@"\A(?:localhost|127\.0\.0\.1|\[::1\])(?::(?<port>\d{1,5}))?\z", RegexOptions.IgnoreCase)]
    private static partial Regex HostShape();
}
