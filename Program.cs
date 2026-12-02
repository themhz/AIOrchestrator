using AIOrchestrator.Components;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddRazorComponents().AddInteractiveServerComponents()
    // Every keystroke in the Requirements box sends its whole text: the default limit (32 KB) would drop the connection on a long text.
    .AddHubOptions(options => options.MaximumReceiveMessageSize = 512 * 1024);

var app = builder.Build();
app.UseAntiforgery();
app.MapStaticAssets();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
#if DEBUG
// Debug only: open the default browser once, after the server is listening, at the address it actually bound to.
app.Lifetime.ApplicationStarted.Register(() =>
{
    var url = app.Urls.FirstOrDefault()?.Replace("[::]", "localhost").Replace("0.0.0.0", "localhost");
    if (url is not null)
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
});
#endif

app.Run();
