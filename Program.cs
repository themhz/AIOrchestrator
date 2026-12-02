using AIOrchestrator.Components;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

// Before anything is started: every process this app starts ends with it, also when it crashes or is killed (see ProcessJob.cs).
if (ProcessJob.Enter() is { } jobProblem) { Console.Error.WriteLine(jobProblem); return 1; }

var builder = WebApplication.CreateBuilder(args);

// This computer only, and only the browser that opened the sign-in link (see LocalAccess.cs): checked before anything starts.
if (LocalAccess.CheckConfiguredUrls(builder.Configuration) is { } urlProblem) { Console.Error.WriteLine(urlProblem); return 1; }
LocalAccess access;
try { access = LocalAccess.Create(); }
catch (InvalidOperationException ex) { Console.Error.WriteLine(ex.Message); return 1; }

builder.Services.AddRazorComponents().AddInteractiveServerComponents()
    // Every keystroke in the Requirements box sends its whole text: the default limit (32 KB) would drop the connection on a long text.
    .AddHubOptions(options => options.MaximumReceiveMessageSize = 512 * 1024);

var app = builder.Build();
app.Use((context, next) => access.HandleAsync(context, next));   // first: every request (pages, files, the Blazor connection) is checked
app.UseAntiforgery();
app.MapStaticAssets();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();

await app.StartAsync();
// what was really bound must be this computer only as well
var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()?.Addresses ?? [];
if (LocalAccess.CheckBoundAddresses(addresses) is { } bindProblem)
{
    Console.Error.WriteLine(bindProblem);
    await app.StopAsync();
    return 1;
}
access.Announce(addresses, app.Lifetime);   // opens the sign-in link in the default browser (never prints the token)
await app.WaitForShutdownAsync();
return 0;
