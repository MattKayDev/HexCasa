using HexCasa.Components;
using HexCasa.Services;
using Microsoft.AspNetCore.HttpOverrides;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

builder.Services.AddHttpClient("CasaOs", client =>
{
    client.Timeout = TimeSpan.FromSeconds(25);
});

builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton<AppVersionService>();
builder.Services.AddSingleton<RemoteAccessService>();
builder.Services.AddSingleton<HexCasaUserStore>();
builder.Services.AddScoped<CasaOsSessionState>();
builder.Services.AddScoped<CasaOsApiClient>();
builder.Services.AddScoped<SshDriveControlService>();
builder.Services.AddScoped<SshTerminalService>();

var app = builder.Build();

// Support reverse proxies (Cloudflare Tunnel, Nginx, Caddy, Tailscale Serve)
var forwardedHeaders = new ForwardedHeadersOptions
{
    ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto
};
forwardedHeaders.KnownIPNetworks.Clear();
forwardedHeaders.KnownProxies.Clear();
app.UseForwardedHeaders(forwardedHeaders);

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}

app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseAntiforgery();

app.MapGet("/health", (AppVersionService ver) => Results.Ok(new { status = "ok", app = "HexCasa", version = ver.CurrentVersion }));

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();
